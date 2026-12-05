// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Vaela.Backgrounds
{
    // Pictures through WPF imaging (WIC): every codec Windows has. PNG, JPEG, BMP, TIFF, ICO and GIF
    // are built in; WebP, HEIC, AVIF and JPEG XL work once their extensions from the Store are there.
    internal static class BgImaging
    {
        // The picture in a file, placed in a w x h area (fill/fit/stretch), opaque over black.
        public static int[] LoadPicture(string path, int w, int h, BgFill fill)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16))
            {
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
                if (decoder.Frames.Count == 0) throw new InvalidDataException("The file has no picture");
                var frame = decoder.Frames[0];
                return Render(frame, Orientation(frame), w, h, fill);
            }
        }

        // Crops (fill), scales with WIC and places the picture (only the part that shows is scaled,
        // and the decoder may shrink while decoding, as DecodePixelWidth would).
        public static int[] Render(BitmapSource source, int orientation, int w, int h, BgFill fill)
        {
            var output = new int[w * h];
            BgPixels.Fill(output, BgPixels.Black);
            var oriented = Orient(source, orientation);
            int ow = oriented.PixelWidth, oh = oriented.PixelHeight;
            RECT src, dst;
            BgFit.Map(ow, oh, w, h, fill, out src, out dst);
            if (src.IsEmpty || dst.IsEmpty) return output;
            BitmapSource part = oriented;
            if (src.Left != 0 || src.Top != 0 || src.Width != ow || src.Height != oh)
                part = new CroppedBitmap(oriented, new Int32Rect(src.Left, src.Top, src.Width, src.Height));
            double sx = (double)dst.Width / src.Width, sy = (double)dst.Height / src.Height;
            if (Math.Abs(sx - 1) > 1e-9 || Math.Abs(sy - 1) > 1e-9) part = new TransformedBitmap(part, new ScaleTransform(sx, sy));
            var converted = new FormatConvertedBitmap(part, PixelFormats.Pbgra32, null, 0);
            int cw = converted.PixelWidth, ch = converted.PixelHeight;
            if (cw <= 0 || ch <= 0) return output;
            var tmp = new int[cw * ch];
            converted.CopyPixels(tmp, cw * 4, 0);
            // Rounding may leave the scaled picture a pixel short: repeat its last column / row.
            int n = Math.Min(cw, dst.Width);
            for (int y = 0; y < dst.Height; y++)
            {
                int row = Math.Min(ch - 1, y) * cw, o = (dst.Top + y) * w + dst.Left;
                Array.Copy(tmp, row, output, o, n);
                for (int x = n; x < dst.Width; x++) output[o + x] = tmp[row + cw - 1];
            }
            BgPixels.Opaque(output);   // premultiplied over black
            return output;
        }

        // EXIF orientation (1 = as stored).
        public static int Orientation(BitmapFrame frame)
        {
            try
            {
                var md = frame.Metadata as BitmapMetadata;
                if (md == null) return 1;
                object v = null;
                try { v = md.GetQuery("System.Photo.Orientation"); } catch (Exception) { }
                if (v == null) { try { v = md.GetQuery("/app1/ifd/{ushort=274}"); } catch (Exception) { } }
                int o = v != null ? Convert.ToInt32(v) : 1;
                return o >= 1 && o <= 8 ? o : 1;
            }
            catch (Exception) { return 1; }
        }

        public static BitmapSource Orient(BitmapSource s, int orientation)
        {
            Transform t;
            switch (orientation)
            {
                case 2: t = new ScaleTransform(-1, 1); break;
                case 3: t = new RotateTransform(180); break;
                case 4: t = new ScaleTransform(1, -1); break;
                case 5: t = Group(new ScaleTransform(-1, 1), new RotateTransform(270)); break;
                case 6: t = new RotateTransform(90); break;
                case 7: t = Group(new ScaleTransform(-1, 1), new RotateTransform(90)); break;
                case 8: t = new RotateTransform(270); break;
                default: return s;
            }
            try { return new TransformedBitmap(s, t); }
            catch (Exception) { return s; }
        }

        static Transform Group(Transform a, Transform b)
        {
            var g = new TransformGroup();
            g.Children.Add(a);
            g.Children.Add(b);
            return g;
        }

        // A log message for a picture that would not open.
        public static string Explain(string path, Exception e, string described)
        {
            string ext = "";
            try { ext = System.IO.Path.GetExtension(path).ToLowerInvariant(); } catch (ArgumentException) { }
            bool codec = e is NotSupportedException || e is FileFormatException || e is System.Runtime.InteropServices.COMException;
            if (codec && (ext == ".webp" || ext == ".heic" || ext == ".heif" || ext == ".avif" || ext == ".jxl"))
                return described + " (this picture type needs its codec, from the Microsoft Store)";
            if (ext == ".svg" || ext == ".svgz")
                return described + " (SVG drawings cannot be backgrounds yet: Windows has no decoder for them; save it as a PNG)";
            return described;
        }
    }

    // A still picture: decoded once at the monitor's size; a blur change re-blurs the kept pixels,
    // a fill change decodes again. Dim is the window's alpha over the host's black backing. One
    // worker at a time per picture: changes that arrive while it works (a slider being dragged) are
    // folded into its next round, so only the latest one is drawn.
    internal sealed class BgPictureLayer : BgLayer
    {
        readonly object gate = new object();
        int[] placed;          // decoded and placed, not blurred
        BgFill placedFill;
        int requested, handled;
        bool running, broken;

        public BgPictureLayer(BgSceneMonitor s, IBgSurface window, Action<Action> post) : base(s, window, post) { }

        public override void Start(long resumeHns) { Request(); }

        public override void Update(BgSceneMonitor s)
        {
            var old = Spec;
            base.Update(s);
            if (s.Fill != old.Fill || s.Blur != old.Blur || Math.Abs(s.Scale - old.Scale) > 0.001) Request();
        }

        void Request()
        {
            lock (gate)
            {
                if (broken) return;
                requested++;
                if (running) return;
                running = true;
            }
            BgWorker.Start("background picture", Work);
        }

        bool Stale(int id)
        {
            lock (gate) return Disposed || requested != id;
        }

        void Work()
        {
            try
            {
                while (true)
                {
                    int id; int[] basePx; BgFill baseFill;
                    lock (gate)
                    {
                        if (Disposed || handled == requested) { running = false; return; }
                        id = requested; basePx = placed; baseFill = placedFill;
                    }
                    var s = Spec;
                    int w = Window.Width, h = Window.Height;
                    if (basePx == null || baseFill != s.Fill)
                    {
                        basePx = BgImaging.LoadPicture(Path, w, h, s.Fill);
                        lock (gate) { if (!Disposed) { placed = basePx; placedFill = s.Fill; } }
                    }
                    if (Stale(id)) continue;
                    var px = basePx;
                    double sigma = BgBlur.Sigma(BgBlur.RadiusPx(s.Blur, s.Scale));
                    if (sigma > 0)
                    {
                        px = (int[])basePx.Clone();
                        BgPixels.Blur(px, w, h, sigma);
                    }
                    if (Stale(id)) continue;
                    if (Window.Write(px, w, h)) SignalReady();
                    lock (gate) handled = id;
                }
            }
            catch (Exception e)
            {
                lock (gate) { running = false; broken = true; placed = null; }
                if (!Disposed) SignalFailed(BgImaging.Explain(Path, e, Describe(e)));
            }
        }

        protected override void StopWork()
        {
            lock (gate) placed = null;
        }
    }
}
