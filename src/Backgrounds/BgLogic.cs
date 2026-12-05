// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Vaela.Backgrounds
{
    // Pure decisions of the Backgrounds module: no windows, no threads, no I/O. Self-tested (BgTests).

    internal enum BgKind { None, Picture, Animated, Video }

    internal enum BgFill { Fill, Fit, Stretch }

    internal static class BgKinds
    {
        // Containers Media Foundation opens (the codecs inside may still be missing, e.g. VP9/AV1/HEVC
        // without the Store extensions; then the layer fails and the workspace shows the wallpaper).
        static readonly HashSet<string> videos = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            ".mp4", ".m4v", ".mov", ".wmv", ".asf", ".avi", ".mkv", ".webm", ".mpg", ".mpeg", ".mpe", ".m2v",
            ".ts", ".m2ts", ".mts", ".3gp", ".3g2", ".ogv", ".flv", ".vob", ".wtv" };

        // A background as typed or stored: trimmed, without quotes, file:// URLs (upstream stores URLs)
        // turned into paths, %VARIABLES% expanded. "" for none.
        public static string Normalize(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            var p = path.Trim();
            if (p.Length >= 2 && p[0] == '"' && p[p.Length - 1] == '"') p = p.Substring(1, p.Length - 2).Trim();
            if (p.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                Uri u;
                if (Uri.TryCreate(p, UriKind.Absolute, out u) && u.IsFile) p = u.LocalPath;
            }
            if (p.IndexOf('%') >= 0)
            {
                try { p = Environment.ExpandEnvironmentVariables(p); }
                catch (Exception) { }
            }
            return p;
        }

        // By extension, like upstream's MIME check: .gif animates, video containers play, everything
        // else is a picture (PNG, JPEG, BMP, TIFF, ICO built in; WebP, HEIC, AVIF, JPEG XL with codecs).
        public static BgKind FromPath(string path)
        {
            var p = Normalize(path);
            if (p.Length == 0) return BgKind.None;
            string ext;
            try { ext = Path.GetExtension(p); }
            catch (ArgumentException) { return BgKind.None; }
            if (string.Equals(ext, ".gif", StringComparison.OrdinalIgnoreCase)) return BgKind.Animated;
            if (!string.IsNullOrEmpty(ext) && videos.Contains(ext)) return BgKind.Video;
            return BgKind.Picture;
        }

        public static bool Moves(BgKind kind) { return kind == BgKind.Video || kind == BgKind.Animated; }
    }

    // ---- Pause rules (upstream background.cpp playing()) ------------------------------------------

    internal struct BgPauseInput
    {
        public bool HasSource;   // a video or animation is shown
        public bool Locked;      // session locked or disconnected
        public bool OnBattery;
        public bool Audible;     // this monitor's video plays sound
        public bool Occluded;    // app windows cover at least 85% of the monitor
        public bool HasWindows;  // any app window on the monitor
    }

    internal struct BgPauseSettings
    {
        public bool PauseWhenCovered, PauseWhenWindows, KeepAudible, PauseOnBattery;

        public static BgPauseSettings From(Settings s)
        {
            return new BgPauseSettings
            {
                PauseWhenCovered = s.PauseWhenCovered, PauseWhenWindows = s.PauseWhenWindows,
                KeepAudible = s.KeepAudible, PauseOnBattery = s.PauseOnBattery
            };
        }
    }

    internal static class BgRules
    {
        public const int CoveredPercent = 85;

        // Videos pause under the lock screen, on battery and behind windows as the settings ask,
        // except that a video with its sound on keeps playing behind windows unless told otherwise.
        public static bool ShouldPlay(BgPauseInput i, BgPauseSettings s)
        {
            if (!i.HasSource || i.Locked) return false;
            if (i.OnBattery && s.PauseOnBattery) return false;
            if (i.Audible && s.KeepAudible) return true;
            if (i.Occluded && s.PauseWhenCovered) return false;
            if (i.HasWindows && s.PauseWhenWindows) return false;
            return true;
        }

        // Area of the union of rects, each clipped to clip (coordinate compression; long math).
        public static long UnionArea(IList<RECT> rects, RECT clip)
        {
            if (rects == null || clip.IsEmpty) return 0;
            var parts = new List<RECT>();
            foreach (var r in rects)
            {
                var c = clip.Intersect(r);
                if (!c.IsEmpty) parts.Add(c);
            }
            if (parts.Count == 0) return 0;
            var xs = parts.SelectMany(r => new[] { r.Left, r.Right }).Distinct().OrderBy(x => x).ToList();
            var spans = new List<KeyValuePair<int, int>>();
            long total = 0;
            for (int i = 0; i + 1 < xs.Count; i++)
            {
                int x0 = xs[i], x1 = xs[i + 1];
                spans.Clear();
                foreach (var r in parts)
                    if (r.Left <= x0 && r.Right >= x1) spans.Add(new KeyValuePair<int, int>(r.Top, r.Bottom));
                if (spans.Count == 0) continue;
                spans.Sort((a, b) => a.Key.CompareTo(b.Key));
                long covered = 0;
                int start = spans[0].Key, end = spans[0].Value;
                for (int j = 1; j < spans.Count; j++)
                {
                    if (spans[j].Key > end) { covered += end - start; start = spans[j].Key; end = spans[j].Value; }
                    else if (spans[j].Value > end) end = spans[j].Value;
                }
                covered += end - start;
                total += covered * (x1 - x0);
            }
            return total;
        }

        // Upstream occluded(): the union of the windows covers at least 85% of the monitor.
        public static bool IsCovered(IList<RECT> windows, RECT monitor)
        {
            long area = (long)monitor.Width * monitor.Height;
            if (windows == null || area <= 0) return false;
            return UnionArea(windows, monitor) * 100 >= area * CoveredPercent;
        }

        // Upstream hasWindows(): any window overlaps the monitor (touching edges do not count).
        public static bool HasWindows(IList<RECT> windows, RECT monitor)
        {
            if (windows == null) return false;
            foreach (var r in windows) if (!monitor.Intersect(r).IsEmpty) return true;
            return false;
        }

        // Only one monitor plays sound; there: muted ? 0 : volume / 100 (upstream volume()).
        public static double Volume(BackgroundOptions o, bool audioMonitor)
        {
            if (o == null || !audioMonitor || o.Muted) return 0;
            return Math.Max(0, Math.Min(100, o.Volume)) / 100.0;
        }

        // What the sound player is set to: upstream squares the level, since loudness follows its
        // square more closely; share fades it with a crossfade.
        public static double PlayerVolume(double volume, double share)
        {
            double v = Math.Max(0, Math.Min(1, volume)), s = Math.Max(0, Math.Min(1, share));
            return v * v * s;
        }

        // The monitor that plays sound: the primary one if covered, else the first covered one from
        // the left (then the top), as KWin's output order. Returns an index into covered, or -1.
        public static int AudioMonitor(IList<MonitorInfo> covered)
        {
            int best = -1;
            if (covered == null) return best;
            for (int i = 0; i < covered.Count; i++)
            {
                var m = covered[i];
                if (m == null) continue;
                if (best < 0 || Before(m, covered[best])) best = i;
            }
            return best;
        }

        static bool Before(MonitorInfo a, MonitorInfo b)
        {
            if (a.Primary != b.Primary) return a.Primary;
            if (a.Bounds.Left != b.Bounds.Left) return a.Bounds.Left < b.Bounds.Left;
            return a.Bounds.Top < b.Bounds.Top;
        }
    }

    // ---- Scaling ----------------------------------------------------------------------------------

    internal static class BgFit
    {
        public static BgFill Parse(string fill)
        {
            if (string.Equals(fill, "fit", StringComparison.OrdinalIgnoreCase)) return BgFill.Fit;
            if (string.Equals(fill, "stretch", StringComparison.OrdinalIgnoreCase)) return BgFill.Stretch;
            return BgFill.Fill;
        }

        // The WPF equivalent of each mode (upstream Image.fillMode): fill = PreserveAspectCrop,
        // fit = PreserveAspectFit (black bars), stretch = Stretch.
        public static System.Windows.Media.Stretch StretchFor(BgFill fill)
        {
            switch (fill)
            {
                case BgFill.Fit: return System.Windows.Media.Stretch.Uniform;
                case BgFill.Stretch: return System.Windows.Media.Stretch.Fill;
                default: return System.Windows.Media.Stretch.UniformToFill;
            }
        }

        public static System.Windows.Media.Stretch StretchFor(string fill) { return StretchFor(Parse(fill)); }

        // Where a srcW x srcH picture goes in a dstW x dstH area, centred. Fill covers the area (the
        // result may extend past it: cropped), fit fits inside it (bars), stretch is the area itself.
        public static RECT Place(int srcW, int srcH, int dstW, int dstH, BgFill mode)
        {
            if (dstW <= 0 || dstH <= 0) return new RECT(0, 0, Math.Max(0, dstW), Math.Max(0, dstH));
            if (srcW <= 0 || srcH <= 0 || mode == BgFill.Stretch) return new RECT(0, 0, dstW, dstH);
            double sx = (double)dstW / srcW, sy = (double)dstH / srcH;
            double s = mode == BgFill.Fill ? Math.Max(sx, sy) : Math.Min(sx, sy);
            int w = (int)Math.Round(srcW * s), h = (int)Math.Round(srcH * s);
            if (mode == BgFill.Fill) { w = Math.Max(w, dstW); h = Math.Max(h, dstH); }
            else { w = Math.Max(1, Math.Min(w, dstW)); h = Math.Max(1, Math.Min(h, dstH)); }
            int x = (int)Math.Floor((dstW - w) / 2.0), y = (int)Math.Floor((dstH - h) / 2.0);
            return RECT.FromXYWH(x, y, w, h);
        }

        // The visible part: which source pixels (src) land where in the area (dst).
        public static void Map(int srcW, int srcH, int dstW, int dstH, BgFill mode, out RECT src, out RECT dst)
        {
            var place = Place(srcW, srcH, dstW, dstH, mode);
            dst = place.Intersect(new RECT(0, 0, dstW, dstH));
            if (dst.IsEmpty || place.IsEmpty || srcW <= 0 || srcH <= 0) { src = new RECT(); return; }
            double kx = (double)srcW / place.Width, ky = (double)srcH / place.Height;
            int l = (int)Math.Floor((dst.Left - place.Left) * kx + 1e-9), t = (int)Math.Floor((dst.Top - place.Top) * ky + 1e-9);
            int r = (int)Math.Ceiling((dst.Right - place.Left) * kx - 1e-9), b = (int)Math.Ceiling((dst.Bottom - place.Top) * ky - 1e-9);
            src = new RECT(Math.Max(0, l), Math.Max(0, t), Math.Min(srcW, Math.Max(l + 1, r)), Math.Min(srcH, Math.Max(t + 1, b)));
        }
    }

    // ---- Blur -------------------------------------------------------------------------------------

    internal static class BgBlur
    {
        // Upstream Layer.qml: MultiEffect { blurMax: 64; blur: option / 100 } in logical pixels.
        public const double MaxRadius = 64;

        // The blur radius in physical pixels on a monitor with this scale (DPI / 96).
        public static double RadiusPx(int blur, double scale)
        {
            int b = Math.Max(0, Math.Min(100, blur));
            if (double.IsNaN(scale) || scale <= 0) scale = 1;
            return b / 100.0 * MaxRadius * scale;
        }

        // The Gaussian the radius stands for: it fades out at the radius (three sigmas), as WPF's
        // BlurEffect and Qt's blur do.
        public static double Sigma(double radiusPx) { return radiusPx > 0 ? radiusPx / 3.0 : 0; }

        // Box radius for three box passes with that sigma (n boxes of width w: variance n(w^2-1)/12).
        public static int BoxRadius(double sigma)
        {
            if (sigma <= 0) return 0;
            double w = Math.Sqrt(4 * sigma * sigma + 1);
            return Math.Max(1, (int)Math.Round((w - 1) / 2));
        }

        // Pictures and animations: shrink by this factor before blurring, then scale back up smoothly.
        public static int Reduction(double sigma)
        {
            if (sigma < 4) return 1;
            return Math.Max(1, Math.Min(16, (int)Math.Floor(sigma / 2)));
        }
    }

    // Videos: blurred frames are decoded smaller by Media Foundation (its shrinking averages, which
    // blurs too), blurred there with a few box passes and enlarged back smoothly (bilinear, which
    // blurs a little more). Every step's share is counted (as a variance), so the whole comes close
    // to the asked sigma, small blurs included. Blurring at full size would cost too much per frame.
    internal static class BgVideoBlur
    {
        // Below this, shrinking and enlarging alone would blur far more than asked: not blurred.
        public const double MinSigma = 0.75;

        public const double MaxReduction = 16;   // as pictures (BgBlur.Reduction)

        // On large monitors the box passes run on about this many pixels at most (their cost).
        public const int WorkPixels = 1 << 20;

        // How many times smaller blurred frames are decoded (1: not blurred). Normally sigma / 1.5,
        // where three box passes of radius 1 make up the rest; when that is too little to shrink
        // (at least 2 times, and more on large monitors), two or one pass, or the scaling alone.
        public static double Reduction(double sigma, long monitorPixels)
        {
            if (double.IsNaN(sigma) || sigma < MinSigma) return 1;
            double lower = Math.Max(2, Math.Sqrt(Math.Max(1.0, monitorPixels / (double)WorkPixels)));
            foreach (var k in new[] { 1.5, 1.258, 0.957 })   // sigma / f of three, two, one pass(es) of radius 1
                if (sigma / k >= lower) return Math.Min(MaxReduction, sigma / k);
            return Math.Max(2, Math.Min(MaxReduction, 2 * sigma));   // the scaling alone (no box work)
        }

        // The blur (a variance, in full-size pixels squared) that shrinking f times (averaging) and
        // enlarging back (bilinear) add on their own.
        public static double ScalingVariance(double f)
        {
            return f <= 1 ? 0 : (f * f - 1) / 12 + f * f / 6;
        }

        // The sigma (full-size pixels) of the whole: scaling by f and passes boxes of radius at the
        // reduced size (each adds r(r+1)/3 there).
        public static double Result(double f, int radius, int passes)
        {
            if (double.IsNaN(f) || f < 1) f = 1;
            return Math.Sqrt(ScalingVariance(f) + Math.Max(0, passes) * Math.Max(0, radius) * (radius + 1) / 3.0 * f * f);
        }

        // The box passes at the reduced size (f times smaller than the monitor) that bring the whole
        // closest to sigma: none to three, preferring more passes (closer to a Gaussian).
        public static void Boxes(double sigma, double f, out int radius, out int passes)
        {
            radius = 0; passes = 0;
            if (double.IsNaN(sigma) || sigma <= 0) return;
            double best = Score(sigma, f, 0, 0);
            for (int n = 1; n <= 3; n++)
                for (int r = 1; r <= 127; r++)
                {
                    double s = Score(sigma, f, r, n);
                    if (s < best) { best = s; radius = r; passes = n; }
                    if (Result(f, r, n) > 2 * sigma) break;
                }
        }

        static double Score(double sigma, double f, int radius, int passes)
        {
            return Math.Abs(Result(f, radius, passes) - sigma) / sigma - 0.05 * passes;
        }
    }

    // ---- Animated GIF timing ----------------------------------------------------------------------

    internal static class BgGifTiming
    {
        // /grctlext/Delay is in hundredths of a second; 0 and 1 mean "as fast as possible", which
        // browsers (and Qt) show at 100 ms.
        public static int DelayMs(int centiseconds) { return centiseconds <= 1 ? 100 : centiseconds * 10; }

        // At the workspace's speed (percent, 25..200).
        public static int IntervalMs(int delayMs, int speedPercent)
        {
            int sp = Math.Max(25, Math.Min(200, speedPercent));
            return Math.Max(10, (int)Math.Round(delayMs * 100.0 / sp));
        }

        // At most this many drawings a second (one every MinDrawMs), and the time between two at least
        // DutyFactor times what the last one took: a large, fast animation uses about a quarter of a
        // processor core at most (its frames still advance on time; some are just not drawn).
        public const int MinDrawMs = 33, DutyFactor = 3;

        // When the next drawing may start, after one that started at startedMs and ended at doneMs.
        public static long NextDrawAt(long startedMs, long doneMs)
        {
            long cost = Math.Max(0, doneMs - startedMs);
            return Math.Max(startedMs + MinDrawMs, Math.Max(startedMs, doneMs) + DutyFactor * cost);
        }

        // Composed frames are kept (each composed once, then only drawn) up to this much memory.
        public const long CacheBytes = 32L << 20;

        public static bool Cacheable(int frames, int width, int height)
        {
            return frames > 0 && width > 0 && height > 0 && (long)frames * width * height * 4 <= CacheBytes;
        }
    }

    // ---- Video timing -----------------------------------------------------------------------------

    // Media time (100 ns units) against a wall clock (ms) at a playback speed; frozen while paused.
    internal sealed class BgMediaClock
    {
        long baseMedia;
        double baseWall, speed = 1;

        public bool Running { get; private set; }
        public double Speed { get { return speed; } }

        public void Start(long media, double wallMs) { baseMedia = media; baseWall = wallMs; Running = true; }

        public void Pause(long media) { baseMedia = media; Running = false; }

        public void SetSpeed(double s, double wallMs)
        {
            if (double.IsNaN(s) || s <= 0) s = 1;
            if (Running) { baseMedia = MediaAt(wallMs); baseWall = wallMs; }
            speed = s;
        }

        public long MediaAt(double wallMs)
        {
            return Running ? baseMedia + (long)Math.Round((wallMs - baseWall) * 10000.0 * speed) : baseMedia;
        }

        // Wall time until media time reaches media (negative: late).
        public double DueInMs(long media, double wallMs) { return (media - MediaAt(wallMs)) / (10000.0 * speed); }

        // A copy, for another thread to read (the sound follows the picture's clock).
        public BgMediaClock Copy()
        {
            var c = new BgMediaClock();
            c.baseMedia = baseMedia; c.baseWall = baseWall; c.speed = speed;
            c.Running = Running;
            return c;
        }

        // How far the sound (at audioHns) is ahead of the clock (at clockHns), in ms; within a loop of
        // durationHns (when known) the shorter way round counts.
        public static double DriftMs(long audioHns, long clockHns, long durationHns)
        {
            long d = audioHns - clockHns;
            if (durationHns > 0)
            {
                d = ((d % durationHns) + durationHns) % durationHns;
                if (d > durationHns / 2) d -= durationHns;
            }
            return d / 10000.0;
        }

        // How long the last frame of a loop stays: its duration, else the gap to the frame before it,
        // else 1/30 s.
        public static long LastFrameHns(long durationHns, long gapHns)
        {
            if (durationHns > 0) return Math.Min(durationHns, 10000000);
            if (gapHns > 0) return Math.Min(gapHns, 10000000);
            return 333333;
        }
    }

    internal enum BgFrameStep { Show, Skip, CatchUp, Restart }

    // What a video does with a decoded frame, against its clock. The clock (as the sound, which plays
    // in real time) leads: a frame decoded late is not drawn; one far behind makes the video seek to
    // where the clock is; only a frame far ahead, or timestamps that went back, start the clock over.
    internal static class BgVideoPacing
    {
        public const double JumpMs = 2000;          // this early: the timestamps jumped
        public const double CatchUpMs = 1000;       // this late: seek ahead instead of decoding every frame
        public const double CatchUpEveryMs = 3000;  // at most one such seek this often (each decodes from a key frame)
        public const double SeekAheadMs = 500;      // it goes this far past the clock (the decoder needs the time)
        public const double MaxHiddenMs = 250;      // late frames are still shown this often

        // dueMs: when the frame is due (negative: late); frameMs: how long a frame lasts; jumpedBack:
        // its timestamp is before the previous frame's; sinceShownMs: since a frame was last shown;
        // sinceCatchUpMs: since the last seek ahead. Early frames are shown when due (waited for).
        public static BgFrameStep Decide(double dueMs, double frameMs, bool jumpedBack, double sinceShownMs, double sinceCatchUpMs)
        {
            if (jumpedBack || dueMs > JumpMs) return BgFrameStep.Restart;
            if (!(dueMs < -Math.Max(frameMs, 20))) return BgFrameStep.Show;
            if (dueMs < -CatchUpMs && sinceCatchUpMs >= CatchUpEveryMs) return BgFrameStep.CatchUp;
            return sinceShownMs < MaxHiddenMs ? BgFrameStep.Skip : BgFrameStep.Show;
        }
    }

    // ---- Crossfade --------------------------------------------------------------------------------

    internal static class BgFade
    {
        public static double Progress(double elapsedMs, int durationMs)
        {
            if (durationMs <= 0) return 1;
            if (elapsedMs <= 0) return 0;
            return Math.Min(1, elapsedMs / durationMs);
        }

        // Easing.InOutQuad, as upstream's opacity animation.
        public static double Ease(double p)
        {
            p = Math.Max(0, Math.Min(1, p));
            return p < 0.5 ? 2 * p * p : 1 - (-2 * p + 2) * (-2 * p + 2) / 2;
        }

        // What each source contributes at eased progress a of a transition from outgoing to incoming
        // (either may be absent: the Windows wallpaper then shows instead). Upstream fades the incoming
        // layer in over the outgoing one, each with its own dim rectangle (black at dim / 100).
        public static void Weights(bool hasOutgoing, int dimOutgoing, bool hasIncoming, int dimIncoming, double a,
                                   out double wIncoming, out double wOutgoing, out double wWallpaper)
        {
            a = Math.Max(0, Math.Min(1, a));
            double dOut = Math.Max(0, Math.Min(100, dimOutgoing)) / 100.0, dIn = Math.Max(0, Math.Min(100, dimIncoming)) / 100.0;
            wIncoming = hasIncoming ? a * (1 - dIn) : 0;
            wOutgoing = hasOutgoing ? (1 - a) * (1 - dOut) : 0;
            wWallpaper = (hasIncoming ? 0 : a) + (hasOutgoing ? 0 : 1 - a);
        }

        // The windows of a host, bottom to top: a black backing, the outgoing layer, the incoming
        // layer, each with a constant alpha (SetLayeredWindowAttributes), over the wallpaper. Solves
        // incoming*I + (1-incoming)*(outgoing*O + (1-outgoing)*(backing*black + (1-backing)*wallpaper))
        // for the wanted weights; the rest is black. So dim costs nothing per frame.
        public static void Alphas(double wIncoming, double wOutgoing, double wWallpaper,
                                  out double incoming, out double outgoing, out double backing)
        {
            incoming = Clamp01(wIncoming);
            double rest = 1 - incoming;
            outgoing = rest > 1e-9 ? Clamp01(wOutgoing / rest) : 0;
            double rest2 = rest * (1 - outgoing);
            backing = rest2 > 1e-9 ? Clamp01(1 - wWallpaper / rest2) : 1;
        }

        // Whether the black backing shows at all.
        public static bool NeedsBacking(double wIncoming, double wOutgoing, double wWallpaper)
        {
            return 1 - wIncoming - wOutgoing - wWallpaper > 0.5 / 255;
        }

        public static byte ToByte(double a) { return (byte)Math.Max(0, Math.Min(255, Math.Round(a * 255))); }

        // Where a fade reversed at progress p starts again (the eased curve is symmetric, so the
        // picture does not jump).
        public static double ReversedOffsetMs(double p, int durationMs) { return (1 - Math.Max(0, Math.Min(1, p))) * Math.Max(0, durationMs); }

        static double Clamp01(double v) { return double.IsNaN(v) ? 0 : Math.Max(0, Math.Min(1, v)); }
    }

    // ---- Embedding behind the desktop icons -------------------------------------------------------

    internal sealed class BgDesktopNode
    {
        public IntPtr Handle;
        public string Class = "";
        public bool Visible;
        public BgDesktopNode() { }
        public BgDesktopNode(IntPtr handle, string cls, bool visible) { Handle = handle; Class = cls ?? ""; Visible = visible; }
    }

    // A description of the desktop's window tree (BgDesktop.Snapshot reads the real one).
    internal sealed class BgDesktopTree
    {
        public IntPtr Progman;
        public long ProgmanExStyle;
        public int Build;                                                  // Windows build number
        public List<BgDesktopNode> ProgmanChildren = new List<BgDesktopNode>(); // top of the z-order first
        public IntPtr DefView;                                             // SHELLDLL_DefView (the icons)
        public IntPtr DefViewParent;                                       // Progman, or a top-level WorkerW
        public List<BgDesktopNode> TopLevel = new List<BgDesktopNode>();   // top-level windows, z-order
    }

    internal enum BgEmbedMode { None, Raised, Legacy }

    internal sealed class BgEmbedPlan
    {
        public BgEmbedMode Mode;
        public IntPtr Parent;       // the window the hosts become children of
        public IntPtr InsertAfter;  // the topmost host goes right below this sibling (IntPtr.Zero: top)
        public IntPtr DefView;
        public IntPtr Wallpaper;    // the WorkerW that shows the wallpaper (the hosts stay above it)
        public string Reason = "";
    }

    internal static class BgEmbed
    {
        public const int RaisedDesktopBuild = 26100; // Windows 11 24H2

        public static BgEmbedPlan Decide(BgDesktopTree t)
        {
            if (t == null || t.Progman == IntPtr.Zero) return None("the desktop window (Progman) was not found");
            if (t.DefView == IntPtr.Zero) return None("the desktop icon view (SHELLDLL_DefView) was not found");
            if (t.DefViewParent == t.Progman)
            {
                // Windows 11 24H2+: icons and wallpaper are both children of Progman, which has no
                // redirection bitmap. The hosts go between them: below SHELLDLL_DefView, above WorkerW.
                BgDesktopNode worker = null, anyWorker = null;
                bool afterDefView = false;
                foreach (var c in t.ProgmanChildren)
                {
                    if (c.Handle == t.DefView) { afterDefView = true; continue; }
                    if (c.Class != "WorkerW") continue;
                    if (afterDefView) { worker = c; break; }
                    if (anyWorker == null) anyWorker = c;
                }
                if (worker == null) worker = anyWorker;
                bool raised = (t.ProgmanExStyle & Native.WS_EX_NOREDIRECTIONBITMAP) != 0 || worker != null || t.Build >= RaisedDesktopBuild;
                if (!raised) return None("the desktop did not create a wallpaper layer behind the icons");
                return new BgEmbedPlan
                {
                    Mode = BgEmbedMode.Raised, Parent = t.Progman, InsertAfter = t.DefView, DefView = t.DefView,
                    Wallpaper = worker != null ? worker.Handle : IntPtr.Zero,
                    Reason = "inside Progman, between the icons (SHELLDLL_DefView) and the wallpaper (WorkerW)"
                };
            }
            // Before 24H2: message 0x052C moved the icons into a top-level WorkerW; the WorkerW right
            // behind it shows the wallpaper. The hosts become children of that one.
            int index = t.TopLevel.FindIndex(n => n.Handle == t.DefViewParent);
            if (index < 0) return None("the window holding the desktop icons is not a top-level window");
            BgDesktopNode hidden = null;
            for (int i = index + 1; i < t.TopLevel.Count; i++)
            {
                var n = t.TopLevel[i];
                if (n.Class != "WorkerW") continue;
                if (n.Visible)
                {
                    return new BgEmbedPlan
                    {
                        Mode = BgEmbedMode.Legacy, Parent = n.Handle, InsertAfter = IntPtr.Zero, DefView = t.DefView, Wallpaper = n.Handle,
                        Reason = "in the WorkerW behind the desktop icons"
                    };
                }
                if (hidden == null) hidden = n;
            }
            return None(hidden != null ? "the wallpaper layer behind the icons (WorkerW) is hidden" : "no wallpaper layer (WorkerW) was found behind the icons");
        }

        public static BgEmbedPlan None(string reason) { return new BgEmbedPlan { Mode = BgEmbedMode.None, Reason = reason ?? "" }; }

        // The windows Explorer is asked to paint again once the hosts are gone (the wallpaper is never
        // set again: that would flatten per-monitor wallpapers and slideshows). The hosts are layered
        // children composed from their own bitmaps, so this is only a precaution.
        public static List<IntPtr> RepaintTargets(BgEmbedPlan plan)
        {
            var list = new List<IntPtr>();
            if (plan == null || plan.Mode == BgEmbedMode.None) return list;
            if (plan.Parent != IntPtr.Zero) list.Add(plan.Parent);   // with its children: the wallpaper and the icons
            if (plan.Wallpaper != IntPtr.Zero && !list.Contains(plan.Wallpaper)) list.Add(plan.Wallpaper);
            return list;
        }

        // After a run that ended without removing its hosts (a crash): every window that may have held
        // them, Progman and the top-level WorkerW windows (before 24H2 the wallpaper's).
        public static List<IntPtr> LeftBehind(BgDesktopTree t)
        {
            var list = new List<IntPtr>();
            if (t == null) return list;
            if (t.Progman != IntPtr.Zero) list.Add(t.Progman);
            foreach (var n in t.TopLevel)
                if (n.Class == "WorkerW" && n.Handle != IntPtr.Zero && !list.Contains(n.Handle)) list.Add(n.Handle);
            return list;
        }
    }

    // When to ask the desktop again after embedding behind the icons failed, or a window inside it
    // could not be made. Nothing gives up for good: after Vaela starts (it may start before Explorer
    // at sign-in) and after Explorer restarts, a desktop that is not ready is asked every few seconds
    // for a while; after that, failures are tried again later and later (up to once a minute), and
    // the user hears of it once it keeps failing. Meanwhile the Windows wallpaper simply shows.
    internal sealed class BgRetry
    {
        public const int GraceMs = 30000, GraceStepMs = 2000;
        public const int FirstBackoffMs = 5000, MaxBackoffMs = 60000;
        public const int ReportAfter = 3;      // failures in a row (outside a grace period) before the user hears
        public const int StableMs = 30000;     // working this long: earlier failures are forgotten
        public const int PokeMs = 1000;

        double graceUntil = double.MinValue, workingSince = -1, lastFailedAt = double.MinValue;
        int failures, backoffMs;
        bool waited, reported;

        public int Failures { get { return failures; } }
        public bool Reported { get { return reported; } }
        public bool InGrace(double nowMs) { return nowMs < graceUntil; }

        // Vaela started, or Explorer restarted: the desktop may take a while to be ready.
        public void Grace(double nowMs)
        {
            graceUntil = nowMs + GraceMs;
            workingSince = -1;
        }

        // Reload: start afresh.
        public void Reset()
        {
            failures = 0; backoffMs = 0; waited = false; reported = false;
            workingSince = -1; lastFailedAt = double.MinValue;
        }

        // Embedding, or a window inside the desktop, failed: returns when to try again. report: the
        // user should hear of it now (once, until it works again).
        public double Failed(double nowMs, out bool report)
        {
            report = false;
            Settle(nowMs);
            workingSince = -1;
            lastFailedAt = nowMs;
            if (nowMs < graceUntil) { waited = true; return nowMs + GraceStepMs; }
            failures++;
            backoffMs = backoffMs == 0 ? FirstBackoffMs : Math.Min(MaxBackoffMs, backoffMs * 2);
            if (!reported && (waited || failures >= ReportAfter)) { reported = true; report = true; }
            waited = false;
            return nowMs + backoffMs;
        }

        // The hosts are on the desktop. True when that ends a failure the user heard of.
        public bool Working(double nowMs)
        {
            if (workingSince < 0) workingSince = nowMs;
            waited = false;
            if (!reported) return false;
            reported = false;
            return true;
        }

        // The desktop windows changed under the hosts, without an Explorer restart Vaela heard of.
        // True: count it as a failure (it worked only briefly, so it keeps happening); false: the
        // desktop gets the grace period, as after a restart.
        public bool Lost(double nowMs)
        {
            bool brief = workingSince >= 0 && nowMs - workingSince < StableMs;
            Settle(nowMs);
            workingSince = -1;
            if (brief) return true;
            Grace(nowMs);
            return false;
        }

        // Something happened that may let embedding work now (a display change, resume): when to try,
        // soon but no sooner than FirstBackoffMs after the last failure.
        public double Poke(double nowMs)
        {
            return Math.Max(nowMs + PokeMs, lastFailedAt + FirstBackoffMs);
        }

        // Working for a while: the failures before no longer count.
        void Settle(double nowMs)
        {
            if (workingSince >= 0 && nowMs - workingSince >= StableMs) { failures = 0; backoffMs = 0; }
        }
    }

    internal static class BgCoords
    {
        // Screen rectangle -> client coordinates of a parent whose client area starts at origin
        // (Progman and WorkerW span the virtual screen, whose origin may be negative).
        public static RECT ToClient(RECT screen, POINT origin)
        {
            return new RECT(screen.Left - origin.X, screen.Top - origin.Y, screen.Right - origin.X, screen.Bottom - origin.Y);
        }
    }

    // ---- What to show where -----------------------------------------------------------------------

    internal sealed class BgSceneMonitor
    {
        public string Key = "";       // stable monitor id
        public RECT Bounds;           // physical pixels
        public double Scale = 1;      // DPI / 96
        public bool Audio;            // the monitor that plays sound
        public string WorkspaceId = "";
        public string Path = "";      // "" = no background: the Windows wallpaper shows
        public BgKind Kind;
        public BgFill Fill;
        public int Dim, Blur, Speed = 100;
        public double Volume;         // 0..1 (only on the audio monitor)
        public bool Playing;          // videos and animations

        public string Signature()
        {
            return string.Join("|", Key, Bounds.ToString(), Scale.ToString("0.###", CultureInfo.InvariantCulture), Audio ? "a" : "-",
                WorkspaceId, Path, Kind.ToString(), Fill.ToString(), Dim.ToString(CultureInfo.InvariantCulture),
                Blur.ToString(CultureInfo.InvariantCulture), Speed.ToString(CultureInfo.InvariantCulture),
                Volume.ToString("0.###", CultureInfo.InvariantCulture), Playing ? "p" : "-");
        }
    }

    // A scene is built on the UI thread and handed to the desktop thread; neither side changes it
    // afterwards (a new scene replaces it).
    internal sealed class BgScene
    {
        public List<BgSceneMonitor> Monitors = new List<BgSceneMonitor>();
        public int TransitionMs;
        public bool Wanted;            // some workspace has a background: keep the hosts embedded
        public bool AnyVideo;          // some workspace has a video background

        public string Signature()
        {
            var sb = new StringBuilder();
            sb.Append(Wanted ? "W" : "-").Append(AnyVideo ? "V" : "-").Append(TransitionMs.ToString(CultureInfo.InvariantCulture));
            foreach (var m in Monitors) sb.Append('\n').Append(m.Signature());
            return sb.ToString();
        }

        public BgSceneMonitor Find(string key) { return Monitors.FirstOrDefault(m => m.Key == key); }
    }

    internal sealed class BgEnvironment
    {
        public bool Locked, OnBattery;
        public List<RECT> Windows;     // visible app windows; null when not collected
    }

    internal static class BgPlanner
    {
        // Config keys other modules save that never affect backgrounds (SavedWallpaper: left by
        // earlier builds, which changed the Windows wallpaper; nothing writes it now).
        static readonly HashSet<string> ignoredKeys = new HashSet<string>(StringComparer.Ordinal) {
            "Gap", "Gestures", "Threshold", "RadialDelay", "RightButtonApps", "ViewportApps", "ShowGestureTrail",
            "SuspendOtherTilers", "ExplorerKeepsF2", "StartAtSignIn", "Bindings", "Shortcuts", "Radial",
            "ScrollableWidths", "Extra", "SavedWallpaper" };

        public static bool Ignores(string configKey) { return configKey != null && ignoredKeys.Contains(configKey); }

        public static string MonitorKey(MonitorInfo m)
        {
            return (m.Id ?? "") + "|" + (m.Device ?? "");
        }

        public static WorkspaceConfig Workspace(Settings s, string id)
        {
            if (s == null || s.Workspaces == null) return null;
            return s.Workspaces.FirstOrDefault(w => w != null && w.Id == id);
        }

        public static string PathOf(WorkspaceConfig w)
        {
            return w == null ? "" : BgKinds.Normalize(w.Background);
        }

        public static BackgroundOptions OptionsOf(Settings s, WorkspaceConfig w)
        {
            var o = (w != null && w.Options != null ? w.Options : (s.BackgroundDefaults ?? new BackgroundOptions())).Clone();
            o.Normalize();
            return o;
        }

        // Whether the pause rules need the list of app windows (only for moving backgrounds).
        public static bool NeedsWindows(Settings s, string currentWorkspaceId)
        {
            if (!s.PauseWhenCovered && !s.PauseWhenWindows) return false;
            return BgKinds.Moves(BgKinds.FromPath(PathOf(Workspace(s, currentWorkspaceId))));
        }

        public static BgScene Build(Settings s, string currentWorkspaceId, IList<MonitorInfo> covered, BgEnvironment env)
        {
            var scene = new BgScene { TransitionMs = Math.Max(0, Math.Min(2000, s.BackgroundTransition)) };
            if (env == null) env = new BgEnvironment();
            foreach (var w in s.Workspaces ?? new List<WorkspaceConfig>())
            {
                var p = PathOf(w);
                if (p.Length == 0) continue;
                scene.Wanted = true;
                if (BgKinds.FromPath(p) == BgKind.Video) scene.AnyVideo = true;
            }
            var ws = Workspace(s, currentWorkspaceId);
            var path = PathOf(ws);
            var kind = BgKinds.FromPath(path);
            var o = OptionsOf(s, ws);
            var rules = BgPauseSettings.From(s);
            int audio = BgRules.AudioMonitor(covered);
            var keys = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; covered != null && i < covered.Count; i++)
            {
                var m = covered[i];
                if (m == null || m.Bounds.IsEmpty) continue;
                var key = MonitorKey(m);
                for (int n = 2; !keys.Add(key); n++) key = MonitorKey(m) + "#" + n;
                var sm = new BgSceneMonitor
                {
                    Key = key, Bounds = m.Bounds, Scale = m.Scale > 0 ? m.Scale : 1, Audio = i == audio,
                    WorkspaceId = ws != null ? ws.Id : (currentWorkspaceId ?? ""), Path = kind == BgKind.None ? "" : path, Kind = kind,
                    Fill = BgFit.Parse(o.Fill), Dim = o.Dim, Blur = o.Blur, Speed = o.Speed
                };
                sm.Volume = kind == BgKind.Video ? BgRules.Volume(o, sm.Audio) : 0;
                if (BgKinds.Moves(kind))
                {
                    var input = new BgPauseInput
                    {
                        HasSource = true, Locked = env.Locked, OnBattery = env.OnBattery, Audible = sm.Volume > 0,
                        Occluded = BgRules.IsCovered(env.Windows, m.Bounds), HasWindows = BgRules.HasWindows(env.Windows, m.Bounds)
                    };
                    sm.Playing = BgRules.ShouldPlay(input, rules);
                }
                scene.Monitors.Add(sm);
            }
            return scene;
        }
    }
}
