// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Vaela.Backgrounds
{
    // One frame of an animated GIF as stored: a patch of the logical screen.
    internal struct BgGifFrame
    {
        public RECT Rect;
        public int DelayCs;
        public int Disposal;
    }

    internal static class BgGifReader
    {
        public static int Query(BitmapMetadata md, string query, int fallback)
        {
            if (md == null) return fallback;
            try
            {
                var v = md.GetQuery(query);
                return v != null ? Convert.ToInt32(v) : fallback;
            }
            catch (Exception) { return fallback; }
        }

        public static BgGifFrame Describe(BitmapFrame f)
        {
            var md = f.Metadata as BitmapMetadata;
            return new BgGifFrame
            {
                Rect = RECT.FromXYWH(Query(md, "/imgdesc/Left", 0), Query(md, "/imgdesc/Top", 0), f.PixelWidth, f.PixelHeight),
                DelayCs = Query(md, "/grctlext/Delay", 0),
                Disposal = Query(md, "/grctlext/Disposal", 0)
            };
        }

        // The logical screen; else the union of the frames.
        public static void ScreenSize(BitmapDecoder decoder, IList<BgGifFrame> frames, out int w, out int h)
        {
            BitmapMetadata md = null;
            try { md = decoder.Metadata; } catch (Exception) { }
            w = Query(md, "/logscrdesc/Width", 0);
            h = Query(md, "/logscrdesc/Height", 0);
            if (w > 0 && h > 0) return;
            w = 0; h = 0;
            foreach (var f in frames) { w = Math.Max(w, f.Rect.Right); h = Math.Max(h, f.Rect.Bottom); }
            w = Math.Max(1, w); h = Math.Max(1, h);
        }

        // Straight BGRA pixels of one frame.
        public static int[] Pixels(BitmapSource frame)
        {
            int[] px = null;
            return Pixels(frame, ref px);
        }

        // The same into buffer, which grows when it is too small (the frame's rows come first).
        public static int[] Pixels(BitmapSource frame, ref int[] buffer)
        {
            BitmapSource s = frame;
            if (s.Format != PixelFormats.Bgra32) s = new FormatConvertedBitmap(s, PixelFormats.Bgra32, null, 0);
            var px = BgBlurScratch.Fit(ref buffer, s.PixelWidth * s.PixelHeight);
            s.CopyPixels(px, s.PixelWidth * 4, 0);
            return px;
        }
    }

    // An animated GIF, frame by frame on a thread of its own: each frame is composited on the GIF's
    // canvas (disposal handled; small animations only once, then kept), blurred at the GIF's own
    // size, and scaled smoothly into the monitor's bitmap (BgWic). Pauses with videos (the last frame
    // stays). Speed applies to the frame delays. Frames advance on time; a frame that looks like the
    // one shown is not drawn again, and drawing is throttled (BgGifTiming.NextDrawAt).
    internal sealed class BgGifLayer : BgLayer
    {
        Thread thread;
        readonly AutoResetEvent wake = new AutoResetEvent(false);   // closed by the animation thread when it ends
        volatile bool stop;
        volatile bool playing;
        int version;

        public BgGifLayer(BgSceneMonitor s, IBgSurface window, Action<Action> post) : base(s, window, post) { playing = s.Playing; }

        public override void Start(long resumeHns)
        {
            thread = BgWorker.Start("background animation", Run);
        }

        public override void Update(BgSceneMonitor s)
        {
            base.Update(s);
            playing = s.Playing;
            Interlocked.Increment(ref version);
            Wake();
        }

        void Wake()
        {
            try { wake.Set(); }
            catch (ObjectDisposedException) { }   // the animation thread has ended
        }

        protected override void StopWork()
        {
            stop = true;
            Wake();
            Join(thread, 250, "an animation");
        }

        void Run()
        {
            try
            {
                Animate();
            }
            finally
            {
                BgWic.ReleaseThread();
                try { wake.Close(); } catch (Exception) { }
            }
        }

        void Animate()
        {
            try
            {
                var data = File.ReadAllBytes(Path);
                using (var stream = new MemoryStream(data, false))
                {
                    var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
                    int count = decoder.Frames.Count;
                    if (count == 0) throw new InvalidDataException("The file has no frames");
                    var frames = new List<BgGifFrame>();
                    for (int i = 0; i < count; i++) frames.Add(BgGifReader.Describe(decoder.Frames[i]));
                    int cw, ch;
                    BgGifReader.ScreenSize(decoder, frames, out cw, out ch);
                    Loop(decoder, frames, cw, ch);
                }
            }
            catch (Exception e)
            {
                if (!stop) SignalFailed(BgImaging.Explain(Path, e, Describe(e)));
            }
        }

        void Loop(BitmapDecoder decoder, List<BgGifFrame> frames, int cw, int ch)
        {
            var canvas = new BgGifCanvas(cw, ch);
            int n = canvas.Width * canvas.Height;
            bool animated = frames.Count > 1;
            // A small animation is composed once: from its second loop on, frames are only drawn.
            var composed = animated && BgGifTiming.Cacheable(frames.Count, canvas.Width, canvas.Height) ? new int[frames.Count][] : null;
            bool cached = false;
            int[] picture = null;          // the frame to show, over black (null: copy the canvas)
            var current = new int[n];      // the canvas over black, when frames are not kept
            var shown = new int[n];        // the frame last drawn (before blurring)
            int[] blurred = null, patch = null;
            var scratch = new BgBlurScratch();
            int ww = Window.Width, wh = Window.Height;
            RECT lastPlace = new RECT();
            int next = 0, shownVersion = -1;
            bool first = true, wasPlaying = false, dirty = false;
            var clock = Stopwatch.StartNew();
            long due = 0, drawAt = 0;
            while (!stop)
            {
                bool isPlaying = playing;
                long now = clock.ElapsedMilliseconds;
                if (isPlaying && !wasPlaying) due = now;   // resumed: no catching up
                wasPlaying = isPlaying;
                // Advance every frame that is due (cheap: at the GIF's own size, or composed already).
                for (int guard = 0; first ? guard < 1 : (isPlaying && animated && now >= due && guard < frames.Count); guard++)
                {
                    int i = next;
                    var f = frames[i];
                    if (cached) picture = composed[i];
                    else
                    {
                        if (i == 0) canvas.Reset();
                        canvas.Draw(BgGifReader.Pixels(decoder.Frames[i], ref patch), f.Rect, f.Disposal);
                        picture = null;
                        if (composed != null)
                        {
                            var c = new int[n];
                            canvas.CopyOpaque(c);
                            composed[i] = picture = c;
                            if (i == frames.Count - 1) cached = true;
                        }
                    }
                    next = (i + 1) % frames.Count;
                    due = Math.Max(due + BgGifTiming.IntervalMs(BgGifTiming.DelayMs(f.DelayCs), Spec.Speed), now - 1000);
                    dirty = true;
                    if (first) break;
                }
                int v = Volatile.Read(ref version);
                if (first || v != shownVersion || (dirty && now >= drawAt))
                {
                    if (picture == null) { canvas.CopyOpaque(current); picture = current; }
                    if (first || v != shownVersion || !BgPixels.Same(picture, shown, n))
                    {
                        long started = clock.ElapsedMilliseconds;
                        var s = Spec;
                        Array.Copy(picture, shown, n);
                        var px = picture;
                        var place = BgFit.Place(canvas.Width, canvas.Height, ww, wh, s.Fill);
                        double sigma = BgBlur.Sigma(BgBlur.RadiusPx(s.Blur, s.Scale));
                        if (sigma > 0 && place.Width > 0)
                        {
                            px = BgBlurScratch.Fit(ref blurred, n);
                            Array.Copy(picture, px, n);
                            BgPixels.Blur(px, canvas.Width, canvas.Height, sigma * canvas.Width / place.Width, scratch);
                        }
                        bool clear = !place.Equals(lastPlace);   // fit: the bars around it are black
                        lastPlace = place;
                        if (stop || !Window.Draw(px, canvas.Width, canvas.Height, place, clear)) return;
                        Window.Present();
                        drawAt = BgGifTiming.NextDrawAt(started, clock.ElapsedMilliseconds);
                        shownVersion = v;
                        if (first) { first = false; SignalReady(); }
                    }
                    dirty = false;
                }
                // Sleep until the next frame is due, or until a frame that waits to be drawn may be.
                long until = long.MaxValue;
                if (playing && animated) until = due;
                if (dirty) until = Math.Min(until, drawAt);
                long wait = until == long.MaxValue ? 1000 : Math.Max(1, Math.Min(1000, until - clock.ElapsedMilliseconds));
                wake.WaitOne((int)wait);
            }
        }
    }
}
