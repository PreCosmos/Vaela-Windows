// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using System.Windows.Threading;

namespace Vaela.Backgrounds
{
    // How decoded video frames map onto a host window. Media Foundation scales every frame to the
    // requested size (keeping the aspect ratio inside it, with black bars: fit; or with non-square
    // pixels: stretch); the frames are then copied 1:1 into the window (fill: centred, cropped).
    // Blurred frames are decoded smaller (BgVideoBlur), blurred there with box passes chosen for the
    // size that actually arrives, and enlarged back smoothly (BgWic); so are frames that arrive
    // smaller than the window needs (larger ones, when Media Foundation would not scale, go to GDI).
    internal struct BgVideoLayout
    {
        public int RequestW, RequestH;
        public bool Stretch;
        public BgFill Fill;
        public RECT Dest;          // where the frames go in the window (fill: larger than it)
        public double Sigma;       // the blur in window pixels; 0: not blurred
        public double Reduction;   // blurred frames are asked this many times smaller; 1: not blurred

        public static BgVideoLayout For(int videoW, int videoH, int winW, int winH, BgFill fill, double sigmaPx)
        {
            var l = new BgVideoLayout();
            l.Fill = fill;
            l.Dest = fill == BgFill.Fill ? BgFit.Place(videoW, videoH, winW, winH, BgFill.Fill) : new RECT(0, 0, winW, winH);
            l.Stretch = fill == BgFill.Stretch;
            l.Reduction = BgVideoBlur.Reduction(sigmaPx, (long)Math.Max(1, winW) * Math.Max(1, winH));
            l.Sigma = l.Reduction > 1 ? sigmaPx : 0;
            // Never decode much more than the monitor shows (very wide or tall videos in fill mode).
            double cap = Math.Sqrt(Math.Max(1.0, (double)l.Dest.Width * l.Dest.Height / (4.0 * Math.Max(1, winW) * Math.Max(1, winH))));
            l.RequestW = Math.Max(2, (int)Math.Round(l.Dest.Width / (l.Reduction * cap)));
            l.RequestH = Math.Max(2, (int)Math.Round(l.Dest.Height / (l.Reduction * cap)));
            return l;
        }

        // Where frames go: Dest, or, when Media Foundation would not scale (frames at the video's own
        // size, without bars), the video placed in the window by the mode.
        public RECT Target(bool scaled, int sourceW, int sourceH, int winW, int winH)
        {
            return scaled ? Dest : BgFit.Place(sourceW, sourceH, winW, winH, Fill);
        }

        // Frames of about the target's size (Media Foundation rounds to even sizes) are copied as they are.
        public static bool Direct(int frameW, int frameH, RECT target)
        {
            return Math.Abs(frameW - target.Width) <= 2 && Math.Abs(frameH - target.Height) <= 2;
        }

        // Unblurred frames that go to the window straight from Media Foundation's buffer with GDI: those
        // of about the target's size, and larger ones (when Media Foundation would not scale), which GDI
        // shrinks by dropping pixels: cheap, where copying a large frame out to scale it smoothly costs
        // several milliseconds a frame. Smaller ones are enlarged smoothly (BgWic): GDI would repeat pixels.
        public static bool ByGdi(bool blurred, int frameW, int frameH, RECT target)
        {
            if (blurred) return false;
            return Direct(frameW, frameH, target) || (frameW >= target.Width && frameH >= target.Height);
        }

        // The box passes for frames that arrive frameW wide and are enlarged to targetW: the blur
        // that scaling adds counts towards Sigma (BgVideoBlur.Boxes).
        public void Boxes(int targetW, int frameW, out int radius, out int passes)
        {
            radius = 0; passes = 0;
            if (Sigma <= 0 || frameW <= 0 || targetW <= 0) return;
            BgVideoBlur.Boxes(Sigma, Math.Max(1.0, (double)targetW / frameW), out radius, out passes);
        }

        public bool SameAs(BgVideoLayout o)
        {
            return RequestW == o.RequestW && RequestH == o.RequestH && Stretch == o.Stretch && Fill == o.Fill && Dest.Equals(o.Dest) && Sigma == o.Sigma;
        }
    }

    // A video: decoded on a thread of its own with Media Foundation (CPU, scaled by Media Foundation's
    // video processor) and painted into the surface on time (BgMediaClock). The clock leads, as the
    // sound does: frames decoded too late are not drawn, and far behind the video seeks ahead
    // (BgVideoPacing). Loops (the last frame stays for its duration first); speed changes the clock;
    // paused it keeps its last frame. Sound comes from a WPF MediaPlayer on the desktop thread, only
    // on the monitor that plays sound, kept within 0.3 s of the clock.
    internal sealed class BgVideoLayer : BgLayer
    {
        public const string MissingMediaFoundation = "Media Foundation is not available (on Windows N editions, add the Media Feature Pack)";

        Thread thread;
        readonly AutoResetEvent wake = new AutoResetEvent(false);   // closed by the video thread when it ends
        volatile bool stop;
        volatile bool playing;
        int version;
        long position;        // 100 ns units, the last frame shown
        long duration;        // 100 ns units, 0 while unknown (for the sound)
        BgMediaClock shared;  // a copy of the video thread's clock, for the sound (replaced, never changed)
        int[] frame;          // video thread only: a frame copied out of Media Foundation's buffer
        readonly BgBlurScratch scratch = new BgBlurScratch();   // video thread only

        MediaPlayer audio;    // desktop thread only
        DispatcherTimer audioSync;
        bool audioOpen, audioOff, audioPlaying;
        double audioShare = 1;

        public BgVideoLayer(BgSceneMonitor s, IBgSurface window, Action<Action> post) : base(s, window, post) { playing = s.Playing; }

        public override long Position { get { return Interlocked.Read(ref position); } }

        public static bool IsMissingMediaFoundation(string why)
        {
            return why != null && why.StartsWith(MissingMediaFoundation, StringComparison.Ordinal);
        }

        public override void Start(long resumeHns)
        {
            Interlocked.Exchange(ref position, Math.Max(0, resumeHns));
            var t = new Thread(Run) { IsBackground = true, Name = "Vaela background video", Priority = ThreadPriority.BelowNormal };
            t.SetApartmentState(ApartmentState.MTA);
            thread = t;
            t.Start();
            UpdateAudio();
        }

        public override void Update(BgSceneMonitor s)
        {
            base.Update(s);
            playing = s.Playing;
            Interlocked.Increment(ref version);
            Wake();
            UpdateAudio();
        }

        public override void SetAudioFade(double share)
        {
            audioShare = Math.Max(0, Math.Min(1, share));
            ApplyAudio();
        }

        void Wake()
        {
            try { wake.Set(); }
            catch (ObjectDisposedException) { }   // the video thread has ended
        }

        protected override void StopWork()
        {
            stop = true;
            Wake();
            CloseAudio();
            // The thread checks the surface under its lock and stops at the next frame at the latest.
            Join(thread, 250, "a video");
        }

        // ---- Picture (video thread) --------------------------------------------------------------

        void Run()
        {
            BgVideoReader reader = null;
            bool mf = false;
            try
            {
                try { BgMf.Startup(); mf = true; }
                catch (Exception e)
                {
                    if (!stop) SignalFailed(MissingMediaFoundation + " (" + Describe(e) + ")");
                    return;
                }
                reader = new BgVideoReader(Path);
                Play(reader);
            }
            catch (Exception e)
            {
                if (!stop) SignalFailed(Explain(e));
            }
            finally
            {
                if (reader != null) { try { reader.Dispose(); } catch (Exception) { } }
                if (mf) BgMf.Shutdown();
                BgWic.ReleaseThread();
                try { wake.Close(); } catch (Exception) { }
            }
        }

        // Milliseconds on a clock every thread reads alike (the video thread times frames with it,
        // the desktop thread places the sound with it).
        static double WallMs { get { return Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency; } }

        // Video thread: hands the sound a copy of the clock as it is now.
        void Publish(BgMediaClock clock) { Volatile.Write(ref shared, clock.Copy()); }

        void Play(BgVideoReader reader)
        {
            int ww = Window.Width, wh = Window.Height;
            long start = Interlocked.Read(ref position);
            if (reader.DurationHns > 0) start %= reader.DurationHns;
            if (start > 0) reader.Seek(start);
            Interlocked.Exchange(ref position, start);
            Interlocked.Exchange(ref duration, Math.Max(0, reader.DurationHns));
            var clock = new BgMediaClock();
            var layout = new BgVideoLayout();
            int configured = -1, emptyLoops = 0, undrawable = 0;
            bool first = true, needFrame = true, restart = true, clear = true, decodedThisLoop = false;
            long skipUntil = start, lastTs = -1, lastGap = 0;
            double shownAt = WallMs, caughtUpAt = double.MinValue;
            var skipClock = Stopwatch.StartNew();
            while (!stop)
            {
                int v = Volatile.Read(ref version);
                var s = Spec;
                if (v != configured)
                {
                    // Sound plays in real time: decoding then keeps up first when the computer is busy.
                    var priority = s.Volume > 0.001 ? ThreadPriority.Normal : ThreadPriority.BelowNormal;
                    if (Thread.CurrentThread.Priority != priority) Thread.CurrentThread.Priority = priority;
                    clock.SetSpeed(Speed(s), WallMs);
                    var l = BgVideoLayout.For(reader.SourceWidth, reader.SourceHeight, ww, wh, s.Fill, BgBlur.Sigma(BgBlur.RadiusPx(s.Blur, s.Scale)));
                    if (configured < 0 || !l.SameAs(layout))
                    {
                        reader.Configure(l.RequestW, l.RequestH, l.Stretch);
                        layout = l;
                        clear = true;
                        if (configured >= 0)
                        {
                            // Show the current frame again in the new look (also while paused).
                            long at = Interlocked.Read(ref position);
                            reader.Seek(at);
                            skipUntil = at;
                            skipClock.Restart();
                            needFrame = true;
                            restart = true;
                        }
                    }
                    configured = v;
                    Publish(clock);
                }
                bool isPlaying = playing;
                if (!isPlaying && !needFrame)
                {
                    if (clock.Running) { clock.Pause(Interlocked.Read(ref position)); Publish(clock); }
                    wake.WaitOne(500);
                    continue;
                }
                bool paced = isPlaying && !first && !needFrame && !restart;   // else the frame shows at once
                if (paced && !clock.Running)
                {
                    clock.Start(Interlocked.Read(ref position), WallMs);   // playing again after a pause
                    Publish(clock);
                }
                var lay = layout;
                bool clr = clear, drawn = false, skipped = false;
                var step = BgFrameStep.Show;
                double frameMs = (lastGap > 0 ? lastGap : 333333) / 10000.0 / clock.Speed;
                long skipTo = skipUntil > 0 && skipClock.ElapsedMilliseconds < 2000 ? skipUntil : -1;
                long previous = lastTs;
                long ts;
                bool got = reader.Read(out ts, delegate (long t, IntPtr scan0, int pitch)
                {
                    if (t + 1 < skipTo) { skipped = true; return; }   // before the point to resume from
                    if (paced)
                    {
                        double at = WallMs;
                        step = BgVideoPacing.Decide(clock.DueInMs(t, at), frameMs, previous >= 0 && t < previous, at - shownAt, at - caughtUpAt);
                        if (step == BgFrameStep.Skip || step == BgFrameStep.CatchUp) { skipped = true; return; }   // late: not drawn
                    }
                    drawn = DrawFrame(lay, reader, ww, wh, scan0, pitch, clr);
                });
                if (!got)
                {
                    // The end: the last frame stays for its duration, then the video starts over.
                    if (decodedThisLoop) emptyLoops = 0;
                    else if (++emptyLoops >= 3) throw new InvalidDataException("The video has no frames");
                    decodedThisLoop = false;
                    if (isPlaying && !needFrame && lastTs >= 0 && clock.Running)
                        WaitUntil(clock, lastTs + BgMediaClock.LastFrameHns(reader.LastFrameDurationHns, lastGap), v);
                    if (stop) return;
                    reader.Seek(0);
                    skipUntil = 0;
                    lastTs = -1;
                    restart = true;
                    continue;
                }
                decodedThisLoop = true;
                if (lastTs >= 0 && ts > lastTs) lastGap = ts - lastTs;
                if (step == BgFrameStep.Skip || step == BgFrameStep.CatchUp)
                {
                    lastTs = ts;
                    if (step == BgFrameStep.CatchUp)
                    {
                        // Far behind the clock: go to where it will be once the decoder is there.
                        long target = clock.MediaAt(WallMs + BgVideoPacing.SeekAheadMs);
                        long d = reader.DurationHns;
                        if (d > 0 && target >= d) { target %= d; clock.Start(target, WallMs + BgVideoPacing.SeekAheadMs); Publish(clock); }
                        reader.Seek(target);
                        skipUntil = target;
                        skipClock.Restart();
                        lastTs = -1;
                        caughtUpAt = WallMs;
                    }
                    if (stop || !Window.Alive) return;
                    continue;
                }
                if (!drawn)
                {
                    if (stop || !Window.Alive) return;
                    if (!skipped && ++undrawable > 30) throw new InvalidOperationException("The video's frames could not be drawn");
                    continue;
                }
                undrawable = 0;
                skipUntil = 0;
                clear = false;
                double now = WallMs;
                if (!paced || step == BgFrameStep.Restart)
                {
                    // Shown at once; the clock goes on from this frame (it starts over only after a
                    // seek, a loop, a new look, or timestamps that jumped).
                    if (isPlaying) clock.Start(ts, now); else clock.Pause(ts);
                    Publish(clock);
                    restart = false;
                }
                else if (clock.DueInMs(ts, now) > 1) WaitUntil(clock, ts, v);
                if (stop) return;
                Window.Present();
                shownAt = WallMs;
                lastTs = ts;
                Interlocked.Exchange(ref position, ts);
                needFrame = false;
                if (first) { first = false; SignalReady(); }
            }
        }

        // Waits until the clock reaches media time ts; returns early when stopped, paused or changed
        // (the frame then shows a little early).
        void WaitUntil(BgMediaClock clock, long ts, int v)
        {
            while (!stop && playing && Volatile.Read(ref version) == v)
            {
                double due = clock.DueInMs(ts, WallMs);
                if (due <= 1) return;
                wake.WaitOne((int)Math.Min(Math.Ceiling(due), 200));
            }
        }

        static double Speed(BgSceneMonitor s) { return Math.Max(0.25, Math.Min(2.0, s.Speed / 100.0)); }

        // Video thread: draws a decoded frame (rows pitch bytes apart; negative: bottom-up) into the
        // surface, shown on Present. An unblurred frame of the target's size (or larger) goes to GDI as
        // it is (BgVideoLayout.ByGdi); a blurred one (decoded smaller) is blurred and enlarged smoothly,
        // as is a smaller one.
        bool DrawFrame(BgVideoLayout l, BgVideoReader reader, int winW, int winH, IntPtr scan0, int pitch, bool clear)
        {
            int w = reader.Width, h = reader.Height;
            if (w <= 0 || h <= 0 || pitch == 0) return false;
            var target = l.Target(reader.Scaled, reader.SourceWidth, reader.SourceHeight, winW, winH);
            if (target.IsEmpty) return false;
            if (BgVideoLayout.ByGdi(l.Sigma > 0, w, h, target))
            {
                bool bottomUp = pitch < 0;
                var lowest = bottomUp ? BgNative.Offset(scan0, (long)(h - 1) * pitch) : scan0;
                return Window.Draw(lowest, w, h, Math.Abs(pitch) / 4, bottomUp, target, clear);
            }
            var px = BgBlurScratch.Fit(ref frame, w * h);
            // Opaque before anything scales it: the shrinking below and the enlarging in Window.Draw
            // both go through WIC, which would leave pixels whose undefined fourth byte is 0 black.
            BgPixels.CopyInOpaque(scan0, pitch, w, h, px);
            if (l.Sigma > 0)
            {
                // Media Foundation did not scale: shrink to the planned size first (box passes at the
                // video's own size would cost far more).
                int sw = Math.Max(1, (int)Math.Round(target.Width / l.Reduction)), sh = Math.Max(1, (int)Math.Round(target.Height / l.Reduction));
                if (w > sw * 3 / 2 && h > sh * 3 / 2)
                {
                    var small = BgBlurScratch.Fit(ref scratch.Small, sw * sh);
                    if (!BgWic.Scale(px, w, h, small, sw, sh, new RECT(0, 0, sw, sh)))
                        small = BgPixels.Downscale(px, w, h, Math.Max(2, w / sw), scratch, out sw, out sh);
                    px = small; w = sw; h = sh;
                }
                int radius, passes;
                l.Boxes(target.Width, w, out radius, out passes);
                if (passes > 0) { BgPixels.BoxBlur(px, w, h, radius, passes, scratch); return Window.Draw(px, w, h, target, clear); }
            }
            return Window.Draw(px, w, h, target, clear);   // opaque: copied in so, and WIC or Downscale keep that
        }

        static string Explain(Exception e)
        {
            if (e is DllNotFoundException || e is EntryPointNotFoundException) return MissingMediaFoundation;
            var c = e as COMException;
            if (c != null)
            {
                uint hr = unchecked((uint)c.ErrorCode);
                if (hr == 0x80070002 || hr == 0x80070003) return c.Message + "; the file was not found";
                if (hr == 0xC00D36C4) return c.Message + "; Windows cannot open this type of video file";   // MF_E_UNSUPPORTED_BYTESTREAM_TYPE
                return c.Message + "; the video's codec may be missing (VP9, AV1 and HEVC come from the Microsoft Store)";
            }
            return Describe(e);
        }

        // ---- Sound (desktop thread) --------------------------------------------------------------

        void UpdateAudio()
        {
            try
            {
                if (Spec.Volume <= 0.001 || audioOff || Disposed) { CloseAudio(); return; }
                if (audio == null)
                {
                    var player = new MediaPlayer();
                    player.MediaOpened += delegate
                    {
                        Services.Safe(delegate
                        {
                            if (audio != player) return;
                            if (!player.HasAudio) { audioOff = true; CloseAudio(); return; }   // a silent video
                            audioOpen = true;
                            player.Position = TimeSpan.FromTicks(ClockNow());
                            ApplyAudio();
                        }, "Backgrounds sound");
                    };
                    player.MediaEnded += delegate
                    {
                        Services.Safe(delegate { if (audio != player) return; player.Position = TimeSpan.Zero; if (audioPlaying) player.Play(); }, "Backgrounds sound");
                    };
                    player.MediaFailed += delegate (object sender, ExceptionEventArgs e)
                    {
                        Services.Safe(delegate
                        {
                            if (audio != player) return;
                            Log.Warn("Backgrounds: no sound for " + Path + ": " + (e.ErrorException != null ? e.ErrorException.Message : "unknown error"));
                            audioOff = true;
                            CloseAudio();
                        }, "Backgrounds sound");
                    };
                    audio = player;
                    audioOpen = false;
                    audioPlaying = false;
                    player.Volume = 0;
                    player.Open(new Uri(Path, UriKind.Absolute));
                    audioSync = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
                    audioSync.Tick += delegate { Services.Safe(SyncAudio, "Backgrounds sound sync"); };
                    audioSync.Start();
                }
                ApplyAudio();
            }
            catch (Exception e)
            {
                Log.Error("Backgrounds: sound for " + Path, e);
                audioOff = true;
                CloseAudio();
            }
        }

        void ApplyAudio()
        {
            var a = audio;
            if (a == null) return;
            var s = Spec;
            a.Volume = BgRules.PlayerVolume(s.Volume, audioShare);
            if (!audioOpen) return;
            double ratio = Speed(s);
            if (Math.Abs(a.SpeedRatio - ratio) > 1e-6) a.SpeedRatio = ratio;
            bool want = playing && IsReady && !Disposed;
            if (want == audioPlaying) return;
            audioPlaying = want;
            if (want) { a.Position = TimeSpan.FromTicks(ClockNow()); a.Play(); }
            else a.Pause();
        }

        // Where the picture's clock is now, within the video (the last frame shown before it runs).
        long ClockNow()
        {
            var c = Volatile.Read(ref shared);
            long d = Interlocked.Read(ref duration);
            long at = c != null ? c.MediaAt(WallMs) : Position;
            if (d > 0) at = ((at % d) + d) % d;
            return Math.Max(0, at);
        }

        // The sound follows the clock, not the frames: a picture that cannot keep up drops frames
        // while the sound plays on.
        void SyncAudio()
        {
            var a = audio;
            if (a == null || !audioOpen) return;
            ApplyAudio();
            if (!audioPlaying) return;
            var c = Volatile.Read(ref shared);
            if (c == null || !c.Running) return;
            long at = ClockNow();
            if (Math.Abs(BgMediaClock.DriftMs(a.Position.Ticks, at, Interlocked.Read(ref duration))) > 300) a.Position = TimeSpan.FromTicks(at);
        }

        void CloseAudio()
        {
            if (audioSync != null) { audioSync.Stop(); audioSync = null; }
            var a = audio;
            audio = null;
            audioOpen = false;
            audioPlaying = false;
            if (a == null) return;
            try { a.Stop(); a.Close(); }
            catch (Exception e) { Log.Error("Backgrounds: closing sound", e); }
        }
    }
}
