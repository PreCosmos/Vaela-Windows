// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Vaela.Backgrounds
{
    // Self-tests of the media side with real decoders but stand-in surfaces: pictures through WIC
    // (placement, EXIF orientation), GIF frames and their timing metadata, the pixel work, Media
    // Foundation's interop declarations and a whole decode of a small AVI written here, and the
    // layers (picture, GIF, video) reporting back as on the desktop thread. Files go to the
    // self-test's scratch folder (Paths.Data); nothing is shown.
    public static class BgMediaTests
    {
        const int Red = unchecked((int)0xFFFF0000), Blue = unchecked((int)0xFF0000FF), Green = unchecked((int)0xFF00FF00);

        static int A(int p) { return (p >> 24) & 255; }
        static int R(int p) { return (p >> 16) & 255; }
        static int G(int p) { return (p >> 8) & 255; }
        static int B(int p) { return p & 255; }
        static string Hex(int p) { return "#" + ((uint)p).ToString("X8"); }

        static bool IsRed(int p) { return R(p) > 190 && B(p) < 70 && G(p) < 70; }
        static bool IsBlue(int p) { return B(p) > 190 && R(p) < 70 && G(p) < 70; }
        static bool RedTop(int p) { return R(p) > 190 && B(p) < 70; }   // the sample video's top half: green grows by frame

        // w x h: the left half red, the right half blue.
        static BitmapSource Halves(int w, int h)
        {
            var px = new int[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++) px[y * w + x] = x < w / 2 ? Red : Blue;
            var b = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
            b.Freeze();
            return b;
        }

        static int[] PixelsOf(BitmapSource s)
        {
            var c = new FormatConvertedBitmap(s, PixelFormats.Bgra32, null, 0);
            var px = new int[c.PixelWidth * c.PixelHeight];
            c.CopyPixels(px, c.PixelWidth * 4, 0);
            return px;
        }

        static string Scratch(string name) { return System.IO.Path.Combine(Paths.Data, name); }

        static string WriteFile(string name, byte[] data)
        {
            var path = Scratch(name);
            File.WriteAllBytes(path, data);
            return path;
        }

        static string WriteImage(string name, BitmapEncoder encoder)
        {
            var path = Scratch(name);
            using (var f = File.Create(path)) encoder.Save(f);
            return path;
        }

        // ---- Pictures -----------------------------------------------------------------------------

        [VaelaTest]
        public static void PicturesArePlacedLikeUpstream()
        {
            var src = Halves(40, 20);
            var fill = BgImaging.Render(src, 1, 80, 80, BgFill.Fill);
            Check.That(fill.All(p => A(p) == 255), "opaque");
            Check.That(IsRed(fill[0]) && IsBlue(fill[79]) && IsRed(fill[79 * 80]), "fill: the middle of the picture covers it (" + Hex(fill[0]) + ", " + Hex(fill[79]) + ")");
            Check.That(IsRed(fill[40 * 80 + 30]) && IsBlue(fill[40 * 80 + 50]), "fill: the halves meet in the middle");
            var fit = BgImaging.Render(src, 1, 80, 80, BgFill.Fit);
            Check.Equal(BgPixels.Black, fit[0], "fit: a black bar above");
            Check.Equal(BgPixels.Black, fit[79 * 80 + 79], "fit: a black bar below");
            Check.That(IsRed(fit[40 * 80 + 2]) && IsBlue(fit[40 * 80 + 77]), "fit: the whole picture between the bars");
            var stretch = BgImaging.Render(src, 1, 80, 80, BgFill.Stretch);
            Check.That(IsRed(stretch[0]) && IsBlue(stretch[79]) && IsRed(stretch[79 * 80]) && IsBlue(stretch[79 * 80 + 79]), "stretch: corner to corner");
            var turned = BgImaging.Orient(src, 6);
            Check.That(turned.PixelWidth == 20 && turned.PixelHeight == 40, "orientation 6 turns it upright");
            var px = PixelsOf(turned);
            Check.That(IsRed(px[5]) && IsBlue(px[39 * 20 + 5]), "a quarter turn clockwise: left goes up");
            px = PixelsOf(BgImaging.Orient(src, 3));
            Check.That(IsBlue(px[0]) && IsRed(px[39]), "orientation 3 is upside down");
            Check.That(BgImaging.Orient(src, 1) == src, "orientation 1 is as stored");
        }

        [VaelaTest]
        public static void PictureFilesLoad()
        {
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(Halves(40, 20)));
            var path = WriteImage("halves.png", png);
            var px = BgImaging.LoadPicture(path, 80, 40, BgFill.Stretch);
            Check.That(IsRed(px[0]) && IsBlue(px[79]) && IsRed(px[39 * 80]), "a PNG file");
            var md = new BitmapMetadata("jpg");
            md.SetQuery("/app1/ifd/{ushort=274}", (ushort)6);
            var jpeg = new JpegBitmapEncoder { QualityLevel = 95 };
            jpeg.Frames.Add(BitmapFrame.Create(Halves(40, 20), null, md, null));
            path = WriteImage("turned.jpg", jpeg);
            px = BgImaging.LoadPicture(path, 20, 40, BgFill.Stretch);
            Check.That(IsRed(px[2 * 20 + 10]) && IsBlue(px[37 * 20 + 10]), "a camera's EXIF orientation is applied (" + Hex(px[2 * 20 + 10]) + ")");
            string why = null;
            try { BgImaging.LoadPicture(Scratch("missing.png"), 10, 10, BgFill.Fill); }
            catch (Exception e) { why = e.GetType().Name; }
            Check.That(why != null, "a missing file throws (the layer reports it)");
            Check.That(BgImaging.Explain("a.webp", new NotSupportedException("x"), "NotSupportedException: x").Contains("Microsoft Store"), "a missing codec is explained");
            Check.Equal("x", BgImaging.Explain("a.png", new IOException("x"), "x"), "other failures as they are");
            Check.That(BgImaging.Explain(@"C:\Pictures\logo.SVG", new NotSupportedException("x"), "x").Contains("save it as a PNG"), "an SVG drawing is explained");
        }

        // ---- Animated GIF -------------------------------------------------------------------------

        static void Short(List<byte> b, int v) { b.Add((byte)(v & 255)); b.Add((byte)((v >> 8) & 255)); }

        static void ControlExtension(List<byte> b, int disposal, int delayCs, int transparentIndex)
        {
            b.Add(0x21); b.Add(0xF9); b.Add(4);
            b.Add((byte)((disposal << 2) | (transparentIndex >= 0 ? 1 : 0)));
            Short(b, delayCs);
            b.Add((byte)Math.Max(0, transparentIndex));
            b.Add(0);
        }

        // An image block whose LZW data clears the table before every pixel, so every code has 3 bits.
        static void ImageBlock(List<byte> b, int left, int top, int w, int h, byte[] indices)
        {
            b.Add(0x2C); Short(b, left); Short(b, top); Short(b, w); Short(b, h); b.Add(0);
            const int clear = 4, end = 5;
            b.Add(2);   // minimum code size
            var codes = new List<int>();
            foreach (var i in indices) { codes.Add(clear); codes.Add(i); }
            codes.Add(end);
            var data = new List<byte>();
            int acc = 0, bits = 0;
            foreach (var c in codes)
            {
                acc |= c << bits;
                bits += 3;
                while (bits >= 8) { data.Add((byte)(acc & 255)); acc >>= 8; bits -= 8; }
            }
            if (bits > 0) data.Add((byte)(acc & 255));
            for (int i = 0; i < data.Count; i += 255)
            {
                int n = Math.Min(255, data.Count - i);
                b.Add((byte)n);
                b.AddRange(data.GetRange(i, n));
            }
            b.Add(0);
        }

        // 4 x 2, looping: frame 1 all red for 50 ms (kept); frame 2 at (2, 1), 2 x 1, a green pixel and
        // a transparent one, default delay, cleared afterwards.
        static byte[] SampleGif()
        {
            var b = new List<byte>();
            b.AddRange(Encoding.ASCII.GetBytes("GIF89a"));
            Short(b, 4); Short(b, 2);
            b.Add(0xF1); b.Add(0); b.Add(0);                                        // a 4-colour global table
            b.AddRange(new byte[] { 255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255 }); // red, green, blue, white
            b.AddRange(new byte[] { 0x21, 0xFF, 0x0B });
            b.AddRange(Encoding.ASCII.GetBytes("NETSCAPE2.0"));
            b.AddRange(new byte[] { 3, 1, 0, 0, 0 });                              // loop forever
            ControlExtension(b, 1, 5, -1);
            ImageBlock(b, 0, 0, 4, 2, new byte[] { 0, 0, 0, 0, 0, 0, 0, 0 });
            ControlExtension(b, 2, 0, 3);
            ImageBlock(b, 2, 1, 2, 1, new byte[] { 1, 3 });
            b.Add(0x3B);
            return b.ToArray();
        }

        [VaelaTest]
        public static void GifFramesAndDelays()
        {
            using (var stream = new MemoryStream(SampleGif(), false))
            {
                var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
                Check.Equal(2, decoder.Frames.Count, "two frames");
                var f0 = BgGifReader.Describe(decoder.Frames[0]);
                var f1 = BgGifReader.Describe(decoder.Frames[1]);
                Check.Equal(5, f0.DelayCs, "/grctlext/Delay");
                Check.Equal(50, BgGifTiming.DelayMs(f0.DelayCs), "50 ms");
                Check.Equal(1, f0.Disposal, "/grctlext/Disposal");
                Check.Equal(0, f1.DelayCs, "no delay given");
                Check.Equal(100, BgGifTiming.DelayMs(f1.DelayCs), "shown for 100 ms");
                Check.Equal(2, f1.Disposal, "cleared afterwards");
                Check.That(f1.Rect.Equals(new RECT(2, 1, 4, 2)), "/imgdesc position: " + f1.Rect);
                int w, h;
                BgGifReader.ScreenSize(decoder, new List<BgGifFrame> { f0, f1 }, out w, out h);
                Check.That(w == 4 && h == 2, "/logscrdesc size: " + w + "x" + h);
                var p1 = BgGifReader.Pixels(decoder.Frames[1]);
                Check.That(p1.Length == 2 && G(p1[0]) > 200 && A(p1[0]) == 255 && A(p1[1]) == 0, "green, then transparent");
                var canvas = new BgGifCanvas(w, h);
                canvas.Draw(BgGifReader.Pixels(decoder.Frames[0]), f0.Rect, f0.Disposal);
                canvas.Draw(p1, f1.Rect, f1.Disposal);
                Check.That(IsRed(canvas.Pixels[4 + 3]) && G(canvas.Pixels[4 + 2]) > 200 && IsRed(canvas.Pixels[0]), "a transparent pixel keeps what is below it");
            }
            var none = new List<BgGifFrame> { new BgGifFrame { Rect = RECT.FromXYWH(3, 1, 5, 4) } };
            int sw, sh;
            BgGifReader.ScreenSize(null, none, out sw, out sh);
            Check.That(sw == 8 && sh == 5, "no screen size: the union of the frames");
        }

        [VaelaTest]
        public static void GifDisposal()
        {
            var c = new BgGifCanvas(4, 1);
            c.Draw(new[] { Red, Red, Red, Red }, new RECT(0, 0, 4, 1), 0);
            c.Draw(new[] { Green }, new RECT(1, 0, 2, 1), 2);
            Check.Equal(Green, c.Pixels[1], "drawn");
            c.Draw(new[] { Blue }, new RECT(2, 0, 3, 1), 3);
            Check.Equal(0, c.Pixels[1], "disposal 2 cleared the previous frame's area");
            Check.Equal(Blue, c.Pixels[2], "drawn over");
            c.Draw(new[] { -1 }, new RECT(3, 0, 4, 1), 0);
            Check.Equal(Red, c.Pixels[2], "disposal 3 put back what was there before");
            Check.Equal(-1, c.Pixels[3], "then drawn");
            c.Draw(new[] { 0 }, new RECT(0, 0, 1, 1), 0);
            Check.Equal(Red, c.Pixels[0], "transparent pixels draw nothing");
            var o = new int[4];
            c.CopyOpaque(o);
            Check.Equal(BgPixels.Black, o[1], "cleared shows black");
            c.Reset();
            Check.That(c.Pixels.All(p => p == 0), "a new loop starts empty");
            c.Draw(new[] { Red, Red }, new RECT(3, 0, 5, 1), 0);
            Check.Equal(Red, c.Pixels[3], "clipped to the canvas");
        }

        // ---- Pixels -------------------------------------------------------------------------------

        [VaelaTest]
        public static void PixelWork()
        {
            int gray = BgPixels.Lerp(BgPixels.Black, -1, 128);
            Check.That(Math.Abs(R(gray) - 128) <= 1 && A(gray) == 255, "half way between black and white");
            Check.Equal(Red, BgPixels.Lerp(Red, Blue, 0), "weight 0");
            Check.Equal(unchecked((int)0xFF800000), BgPixels.OverBlack(unchecked((int)0x80FF0000)), "half red over black");
            Check.Equal(BgPixels.Black, BgPixels.OverBlack(0x00FFFFFF), "transparent is black");
            var px = new[] { -1, Red };
            BgPixels.Scale(px, 128);
            Check.That(R(px[0]) == 128 && G(px[0]) == 128 && R(px[1]) == 128 && B(px[1]) == 0, "dimmed by the alpha");
            int dw, dh;
            var small = BgPixels.Downscale(new[] { Red, Red, Blue, Blue, Red, Red, Blue, Blue }, 4, 2, 2, out dw, out dh);
            Check.That(dw == 2 && dh == 1 && small[0] == Red && small[1] == Blue, "blocks averaged");
            var big = new int[8 * 8];
            BgPixels.Resample(new[] { Red, Blue, Blue, Red }, 2, 2, big, 8, 8, new RECT(0, 0, 8, 8));
            Check.That(big[0] == Red && big[7] == Blue && big[63] == Red, "corners keep their colours");
            Check.That(R(big[3]) > 0 && B(big[3]) > 0, "blended in between");
            var flat = Enumerable.Repeat(unchecked((int)0xFF336699), 32 * 32).ToArray();
            BgPixels.Blur(flat, 32, 32, 6);
            Check.That(flat.All(p => p == unchecked((int)0xFF336699)), "a flat picture stays flat");
            var edge = new int[64 * 16];
            for (int i = 0; i < edge.Length; i++) edge[i] = i % 64 < 32 ? Red : Blue;
            BgPixels.Blur(edge, 64, 16, 4);
            int mid = edge[8 * 64 + 32];
            Check.That(R(mid) > 40 && B(mid) > 40, "the edge is softened");
            Check.That(IsRed(edge[8 * 64]) && IsBlue(edge[8 * 64 + 63]), "far from the edge the colours stay");
            long sumR = 0, sumB = 0;
            var wide = new int[128 * 64];
            for (int i = 0; i < wide.Length; i++) wide[i] = i % 128 < 64 ? Red : Blue;
            BgPixels.Blur(wide, 128, 64, 20);
            foreach (var p in wide) { sumR += R(p); sumB += B(p); }
            Check.Near(0.5, sumR / (255.0 * wide.Length), 0.05, "a strong blur keeps the amount of red");
            Check.Near(0.5, sumB / (255.0 * wide.Length), 0.05, "and of blue");
        }

        [VaelaTest]
        public static void ReusedBuffersAndNativeScaling()
        {
            // The same blur with working memory kept from frame to frame (grown for a larger frame).
            var scratch = new BgBlurScratch();
            foreach (var size in new[] { new[] { 64, 16 }, new[] { 20, 10 }, new[] { 128, 64 } })
            {
                int w = size[0], h = size[1];
                var a = new int[w * h];
                for (int i = 0; i < a.Length; i++) a[i] = i % w < w / 2 ? Red : Blue;
                var b = (int[])a.Clone();
                var c = (int[])a.Clone();
                var d = (int[])a.Clone();
                BgPixels.BoxBlur(a, w, h, 3, 3);
                BgPixels.BoxBlur(b, w, h, 3, 3, scratch);
                Check.That(a.SequenceEqual(b), "box blur with reused memory, " + w + "x" + h);
                BgPixels.Blur(c, w, h, 9);
                BgPixels.Blur(d, w, h, 9, scratch);
                Check.That(c.SequenceEqual(d), "blur with reused memory, " + w + "x" + h);
            }
            var kept = scratch.Tmp;
            BgPixels.BoxBlur(new int[20 * 10], 20, 10, 2, 1, scratch);
            Check.That(ReferenceEquals(kept, scratch.Tmp), "a smaller frame allocates nothing");
            int dw, dh;
            var s1 = BgPixels.Downscale(new[] { Red, Red, Blue, Blue, Red, Red, Blue, Blue }, 4, 2, 2, scratch, out dw, out dh);
            Check.That(dw == 2 && dh == 1 && s1[0] == Red && s1[1] == Blue, "blocks averaged into reused memory");
            Check.That(BgPixels.Same(new[] { 1, 2, 3 }, new[] { 1, 2, 4 }, 2) && !BgPixels.Same(new[] { 1, 2, 3 }, new[] { 1, 2, 4 }, 3), "frames compared");
            var o = new[] { 0x00123456, 0x00123456 };
            BgPixels.Opaque(o, 1);
            Check.That(o[0] == unchecked((int)0xFF123456) && o[1] == 0x00123456, "the first pixels made opaque");

            // WIC's scaler into a bitmap's memory (pixels only, no window).
            try
            {
                var big = new int[8 * 8];
                Check.That(BgWic.Scale(new[] { Red, Blue, Blue, Red }, 2, 2, big, 8, 8, new RECT(0, 0, 8, 8)), "WIC enlarges");
                Check.That(IsRed(big[0]) && IsBlue(big[7]) && IsRed(big[63]), "corners keep their colours (" + Hex(big[0]) + ", " + Hex(big[7]) + ")");
                Check.That(R(big[3]) > 20 && B(big[3]) > 20 && R(big[3]) < 235, "smoothly, without blocks (" + Hex(big[3]) + ")");
                var halves = new int[16 * 4];
                for (int i = 0; i < halves.Length; i++) halves[i] = i % 16 < 8 ? Red : Blue;
                var shrunk = new int[4];
                Check.That(BgWic.Scale(halves, 16, 4, shrunk, 4, 1, new RECT(0, 0, 4, 1)), "WIC shrinks");
                Check.That(IsRed(shrunk[0]) && IsBlue(shrunk[3]), "averaging (" + Hex(shrunk[0]) + ", " + Hex(shrunk[3]) + ")");
                var part = Enumerable.Repeat(Green, 4 * 4).ToArray();
                Check.That(BgWic.Scale(new[] { Red, Red, Red, Red }, 2, 2, part, 4, 4, new RECT(-2, -2, 2, 2)), "a place partly outside");
                Check.That(IsRed(part[0]) && IsRed(part[5]) && part[2] == Green && part[8] == Green, "only the visible part is drawn; the rest stays");
                var same = new int[4];
                Check.That(BgWic.Scale(new[] { Red, Blue, Blue, Red }, 2, 2, same, 2, 2, new RECT(0, 0, 2, 2)) && same[1] == Blue && same[3] == Red, "the same size is copied");
                // A decoded video frame's fourth byte is undefined (often 0): it is copied in opaque,
                // so the scaler keeps its colours instead of taking it for transparent (black).
                var decoded = Marshal.AllocHGlobal(2 * 2 * 4);
                try
                {
                    for (int i = 0; i < 4; i++) Marshal.WriteInt32(decoded, i * 4, 0x00FF0000);
                    var frame = new int[4];
                    BgPixels.CopyInOpaque(decoded, 8, 2, 2, frame);
                    Check.That(frame.All(p => p == Red), "a decoded frame is copied in opaque (" + Hex(frame[0]) + ")");
                    var shown = new int[8 * 8];
                    Check.That(BgWic.Scale(frame, 2, 2, shown, 8, 8, new RECT(0, 0, 8, 8)), "WIC enlarges the frame");
                    Check.That(IsRed(shown[0]) && IsRed(shown[36]) && IsRed(shown[63]), "in its colours, not black (" + Hex(shown[36]) + ")");
                    var smaller = new int[1];
                    Check.That(BgWic.Scale(frame, 2, 2, smaller, 1, 1, new RECT(0, 0, 1, 1)) && IsRed(smaller[0]), "and shrinks it in its colours (" + Hex(smaller[0]) + ")");
                }
                finally { Marshal.FreeHGlobal(decoded); }
            }
            finally { BgWic.ReleaseThread(); }
        }

        // A blurred video frame through the real steps, in memory: the planned size (BgVideoLayout),
        // shrunk with WIC (as DrawFrame does when Media Foundation did not scale; it stands in for
        // Media Foundation's own shrinking), the planned box passes, and WIC's smooth enlarging (as
        // BgWindow.Draw does). A sharp edge must come out about as soft as the asked Gaussian wherever
        // it falls on the smaller grid, without steps (blocks), in place, opaque, and with the far
        // sides and the borders untouched. BlurMapping checks only the arithmetic of the plan.
        [VaelaTest]
        public static void BlurredVideoKeepsTheAskedBlur()
        {
            const int Black = unchecked((int)0xFF000000), White = -1;
            try
            {
                var scratch = new BgBlurScratch();
                // monitor width, height, blur (0..100), scale (%)
                foreach (var c in new[] { new[] { 1920, 1080, 20, 100 }, new[] { 1920, 1080, 50, 100 }, new[] { 1920, 1080, 100, 100 },
                                          new[] { 2560, 1600, 50, 150 }, new[] { 3840, 2160, 100, 200 },
                                          new[] { 1920, 1080, 5, 100 }, new[] { 2560, 1600, 5, 150 }, new[] { 3840, 2160, 10, 100 } })
                {
                    int w = c[0], blur = c[2];
                    string what = w + "x" + c[1] + " at " + c[3] + "%, blur " + blur;
                    double sigma = BgBlur.Sigma(BgBlur.RadiusPx(blur, c[3] / 100.0));
                    var l = BgVideoLayout.For(w, c[1], w, c[1], BgFill.Stretch, sigma);
                    Check.That(l.Sigma > 0 && l.Reduction > 1, what + ": decoded smaller");
                    int sw = l.RequestW, sh = 8, h = (int)Math.Round(sh * l.Reduction);   // a strip of the monitor
                    int radius, passes;
                    l.Boxes(w, sw, out radius, out passes);
                    double sum = 0, ideal = 255 / (sigma * Math.Sqrt(2 * Math.PI));   // the Gaussian's steepest step
                    const int phases = 4;
                    for (int k = 0; k < phases; k++)
                    {
                        int x0 = w / 2 + (int)Math.Round(k * l.Reduction / phases);
                        var full = new int[w * h];
                        for (int i = 0; i < full.Length; i++) full[i] = i % w < x0 ? Black : White;
                        var small = new int[sw * sh];
                        Check.That(BgWic.Scale(full, w, h, small, sw, sh, new RECT(0, 0, sw, sh)), what + ": shrunk");
                        if (passes > 0) BgPixels.BoxBlur(small, sw, sh, radius, passes, scratch);
                        var shown = new int[w * h];
                        Check.That(BgWic.Scale(small, sw, sh, shown, w, h, new RECT(0, 0, w, h)), what + ": enlarged");
                        double s, center, step;
                        EdgeSpread(shown, w, h / 2, out s, out center, out step);
                        string at = what + ", edge at " + x0;
                        sum += s;
                        // Box passes (blur 15 and more) keep every edge close; the scaling alone (the
                        // smallest blurs) is right on average, an edge 0.58..1.2 times as soft.
                        if (passes > 0) Check.Near(sigma, s, 0.15 * sigma, at + ": as soft as asked");
                        else Check.That(s > 0.5 * sigma && s < 1.4 * sigma, at + ": about as soft as asked (" + s.ToString("0.00") + " for " + sigma.ToString("0.00") + ")");
                        Check.That(step <= 1.5 * ideal + 2, at + ": smooth, no blocks (a step of " + step + ")");
                        Check.Near(x0, center, 1 + 0.1 * l.Reduction, at + ": in place");
                        foreach (var i in new[] { 0, w - 1, (h - 1) * w, h * w - 1, (h / 2) * w + x0 })
                            Check.That(A(shown[i]) == 255, at + ": opaque (" + Hex(shown[i]) + ")");
                        Check.That(G(shown[0]) == 0 && G(shown[(h - 1) * w]) == 0 && G(shown[w - 1]) == 255 && G(shown[h * w - 1]) == 255,
                            at + ": the far sides and the borders keep their colours");
                    }
                    Check.Near(sigma, sum / phases, (passes > 0 ? 0.12 : 0.15) * sigma, what + ": as soft as asked on average");
                }
            }
            finally { BgWic.ReleaseThread(); }
        }

        // How soft a vertical black-to-white edge is along row y: the spread (sigma) of the steps,
        // their centre, and the largest step.
        static void EdgeSpread(int[] px, int w, int y, out double sigma, out double center, out double step)
        {
            int row = y * w;
            double sum = 0, m1 = 0, m2 = 0;
            step = 0;
            for (int x = 1; x < w; x++)
            {
                double d = G(px[row + x]) - G(px[row + x - 1]);
                sum += d; m1 += d * x;
                step = Math.Max(step, Math.Abs(d));
            }
            center = sum > 0 ? m1 / sum : double.NaN;
            for (int x = 1; x < w; x++)
            {
                double d = G(px[row + x]) - G(px[row + x - 1]);
                m2 += d * (x - center) * (x - center);
            }
            sigma = sum > 0 ? Math.Sqrt(m2 / sum) : double.NaN;
        }

        // ---- Media Foundation -----------------------------------------------------------------------

        [VaelaTest]
        public static void MediaFoundationInterop()
        {
            BgMf.Startup();
            IMFAttributes attrs = null;
            IMFMediaType type = null;
            try
            {
                BgMf.Check(BgMf.MFCreateAttributes(out attrs, 4), "MFCreateAttributes");
                var key = BgMf.MF_MT_DEFAULT_STRIDE;
                Check.Equal(0, attrs.SetUINT32(ref key, -128), "SetUINT32");
                int stride;
                Check.Equal(0, attrs.GetUINT32(ref key, out stride), "GetUINT32");
                Check.Equal(-128, stride, "a 32-bit value round trip");
                key = BgMf.MF_MT_FRAME_SIZE;
                Check.Equal(0, attrs.SetUINT64(ref key, BgMf.Pack(1920, 1080)), "SetUINT64");
                long size;
                Check.Equal(0, attrs.GetUINT64(ref key, out size), "GetUINT64");
                Check.That(BgMf.Hi(size) == 1920 && BgMf.Lo(size) == 1080, "a frame size round trip");
                key = BgMf.MF_MT_SUBTYPE;
                var g = BgMf.MFVideoFormat_RGB32;
                Check.Equal(0, attrs.SetGUID(ref key, ref g), "SetGUID");
                Guid back;
                Check.Equal(0, attrs.GetGUID(ref key, out back), "GetGUID");
                Check.Equal(BgMf.MFVideoFormat_RGB32, back, "a GUID round trip");
                int count;
                attrs.GetCount(out count);
                Check.Equal(3, count, "three items");
                key = BgMf.MF_MT_PIXEL_ASPECT_RATIO;
                long missing;
                Check.That(attrs.GetUINT64(ref key, out missing) < 0, "a missing item fails");
                BgMf.Check(BgMf.MFCreateMediaType(out type), "MFCreateMediaType");
                key = BgMf.MF_MT_MAJOR_TYPE;
                g = BgMf.MFMediaType_Video;
                type.SetGUID(ref key, ref g);
                Guid major;
                Check.Equal(0, type.GetMajorType(out major), "GetMajorType");
                Check.Equal(BgMf.MFMediaType_Video, major, "the media type's own methods come after the attributes");
                Check.That(BgMf.Hi(BgMf.Pack(-1, 5)) == -1 && BgMf.Lo(BgMf.Pack(7, -2)) == -2, "packing keeps the sign bits");
            }
            finally
            {
                BgMf.Release(type);
                BgMf.Release(attrs);
                BgMf.Shutdown();
            }
            Check.That(BgVideoLayer.IsMissingMediaFoundation(BgVideoLayer.MissingMediaFoundation + " (DllNotFoundException)"), "a missing Media Foundation is recognised");
            Check.That(!BgVideoLayer.IsMissingMediaFoundation("COMException: no codec"), "other failures are not");
        }

        static void Tag(BinaryWriter o, string fourcc) { o.Write(Encoding.ASCII.GetBytes(fourcc)); }

        static long Hole(BinaryWriter o)
        {
            long at = o.BaseStream.Position;
            o.Write(0);
            return at;
        }

        static void Close(BinaryWriter o, long hole)
        {
            long end = o.BaseStream.Position;
            o.BaseStream.Position = hole;
            o.Write((int)(end - hole - 4));
            o.BaseStream.Position = end;
        }

        // Bottom-up DIB rows: the top half red (green 100 * k), the bottom half blue.
        static byte[] FrameBytes(int w, int h, int stride, int k)
        {
            var b = new byte[stride * h];
            for (int row = 0; row < h; row++)
            {
                int y = h - 1 - row;
                for (int x = 0; x < w; x++)
                {
                    int i = row * stride + x * 3;
                    if (y < h / 2) { b[i] = 0; b[i + 1] = (byte)Math.Min(255, 100 * k); b[i + 2] = 255; }
                    else { b[i] = 255; b[i + 1] = 0; b[i + 2] = 0; }
                }
            }
            return b;
        }

        // An uncompressed AVI (RGB24, 10 frames a second), written byte by byte.
        static byte[] SampleAvi(int w, int h, int frames)
        {
            int stride = (w * 3 + 3) & ~3, size = stride * h;
            using (var ms = new MemoryStream())
            using (var o = new BinaryWriter(ms))
            {
                Tag(o, "RIFF"); long riff = Hole(o); Tag(o, "AVI ");
                Tag(o, "LIST"); long hdrl = Hole(o); Tag(o, "hdrl");
                Tag(o, "avih"); o.Write(56);
                o.Write(100000); o.Write(size * 10); o.Write(0); o.Write(0x10); o.Write(frames); o.Write(0); o.Write(1); o.Write(size);
                o.Write(w); o.Write(h); o.Write(0); o.Write(0); o.Write(0); o.Write(0);
                Tag(o, "LIST"); long strl = Hole(o); Tag(o, "strl");
                Tag(o, "strh"); o.Write(56);
                Tag(o, "vids"); Tag(o, "DIB ");
                o.Write(0); o.Write((short)0); o.Write((short)0); o.Write(0);
                o.Write(1); o.Write(10); o.Write(0); o.Write(frames); o.Write(size); o.Write(-1); o.Write(0);
                o.Write((short)0); o.Write((short)0); o.Write((short)w); o.Write((short)h);
                Tag(o, "strf"); o.Write(40);
                o.Write(40); o.Write(w); o.Write(h); o.Write((short)1); o.Write((short)24); o.Write(0); o.Write(size);
                o.Write(0); o.Write(0); o.Write(0); o.Write(0);
                Close(o, strl);
                Close(o, hdrl);
                Tag(o, "LIST"); long movi = Hole(o); long moviAt = ms.Position; Tag(o, "movi");
                var offsets = new List<int>();
                for (int k = 0; k < frames; k++)
                {
                    offsets.Add((int)(ms.Position - moviAt));
                    Tag(o, "00db"); o.Write(size);
                    o.Write(FrameBytes(w, h, stride, k));
                }
                Close(o, movi);
                Tag(o, "idx1"); o.Write(16 * frames);
                for (int k = 0; k < frames; k++) { Tag(o, "00db"); o.Write(0x10); o.Write(offsets[k]); o.Write(size); }
                Close(o, riff);
                o.Flush();
                return ms.ToArray();
            }
        }

        [VaelaTest]
        public static void VideoReaderDecodesFrames()
        {
            var path = WriteFile("clip.avi", SampleAvi(32, 16, 3));
            BgMf.Startup();
            try
            {
                using (var r = new BgVideoReader(path))
                {
                    Check.That(r.SourceWidth == 32 && r.SourceHeight == 16, "the video's size: " + r.SourceWidth + "x" + r.SourceHeight);
                    Check.Near(3000000, r.DurationHns, 1000001, "three frames at 10 a second");
                    r.Configure(0, 0, false);
                    Check.That(r.Width == 32 && r.Height == 16, "at its own size: " + r.Width + "x" + r.Height);
                    var stamps = new List<long>();
                    var tops = new List<int>();
                    int bottom = 0;
                    long ts;
                    while (stamps.Count < 10 && r.Read(out ts, delegate (long t, IntPtr scan0, int pitch)
                    {
                        tops.Add(Marshal.ReadInt32(scan0));
                        bottom = Marshal.ReadInt32(BgNative.Offset(scan0, (long)(r.Height - 1) * pitch));
                    })) stamps.Add(ts);
                    Check.Equal(3, stamps.Count, "three frames, then the end");
                    for (int k = 0; k < 3; k++)
                    {
                        Check.Near(k * 1000000, stamps[k], 1000, "frame " + k + " on time");
                        Check.That(R(tops[k]) > 200 && B(tops[k]) < 60, "frame " + k + ": red on top, the right way up (" + Hex(tops[k]) + ")");
                        Check.Near(100 * k, G(tops[k]), 24, "frame " + k + " is its own");
                    }
                    Check.That(B(bottom) > 200 && R(bottom) < 60, "blue at the bottom (" + Hex(bottom) + ")");
                    r.Seek(0);
                    Check.That(r.Read(out ts, null) && ts < 500000, "starts over after a seek");
                    Check.That(r.Configure(16, 8, false) && r.Width == 16 && r.Height == 8, "Media Foundation scales: " + r.Width + "x" + r.Height);
                    int top = 0;
                    Check.That(r.Read(out ts, delegate (long t, IntPtr scan0, int pitch) { top = Marshal.ReadInt32(scan0); }), "a scaled frame");
                    Check.That(R(top) > 200 && B(top) < 60, "scaled, still the right way up");
                }
            }
            finally { BgMf.Shutdown(); }
        }

        // ---- Layers ---------------------------------------------------------------------------------

        static BgSceneMonitor Spec(string path, int blur, bool playing, BgFill fill)
        {
            return new BgSceneMonitor
            {
                Key = "T", Bounds = RECT.FromXYWH(0, 0, 64, 32), Scale = 1, WorkspaceId = "w", Path = path, Kind = BgKinds.FromPath(path),
                Fill = fill, Blur = blur, Speed = 100, Playing = playing
            };
        }

        static BgSceneMonitor With(BgSceneMonitor s, int blur, bool playing)
        {
            var c = Spec(s.Path, blur, playing, s.Fill);
            c.Dim = s.Dim;
            return c;
        }

        // Waits until the surface has not changed for quietMs.
        static void Settle(BgTestQueue q, BgFakeSurface s, string what, int quietMs)
        {
            int last = -1, stable = 0;
            for (int i = 0; i < 400 && stable * 20 < quietMs; i++)
            {
                q.RunFor(20);
                int now = s.Count(what);
                if (now == last) stable++; else { stable = 0; last = now; }
            }
        }

        [VaelaTest]
        public static void PictureLayerDrawsTheLatestLook()
        {
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(Halves(40, 20)));
            var path = WriteImage("layer.png", png);
            var q = new BgTestQueue();
            var surface = new BgFakeSurface(RECT.FromXYWH(0, 0, 64, 32), false);
            var spec = Spec(path, 0, false, BgFill.Stretch);
            var layer = BgLayer.Create(spec, surface, q.Post);
            string failed = null;
            layer.Failed = delegate (BgLayer l, string why) { failed = why; };
            try
            {
                Check.That(layer is BgPictureLayer, "a picture layer");
                layer.Start(0);
                Check.That(q.RunUntil(delegate { return layer.IsReady || failed != null; }, 10000), "ready in time");
                Check.That(failed == null, "shown: " + failed);
                Check.That(IsRed(surface.Pixel(0, 0)) && IsBlue(surface.Pixel(63, 31)), "red left, blue right");
                Check.That(IsRed(surface.Pixel(30, 16)) && IsBlue(surface.Pixel(33, 16)), "sharp");
                int before = surface.Count("writes");
                for (int b = 5; b <= 100; b += 5) layer.Update(With(spec, b, false));   // a slider being dragged
                Settle(q, surface, "writes", 300);
                int drawn = surface.Count("writes") - before;
                Check.That(drawn >= 1 && drawn <= 20, "redrawn, without a queue of stale pictures (" + drawn + ")");
                var expected = BgImaging.LoadPicture(path, 64, 32, BgFill.Stretch);
                BgPixels.Blur(expected, 64, 32, BgBlur.Sigma(BgBlur.RadiusPx(100, 1)));
                Check.That(surface.Last != null && surface.Last.SequenceEqual(expected), "the last look wins (blur 100)");
                Check.That(!IsRed(surface.Pixel(30, 16)), "blurred");
                Check.That(!layer.IsFailed && failed == null, "no failure");
            }
            finally { layer.Dispose(); }
            Check.That(surface.Disposed, "the surface goes with the layer");
            var missing = BgLayer.Create(Spec(Scratch("nothing-here.jpg"), 0, false, BgFill.Fill), new BgFakeSurface(RECT.FromXYWH(0, 0, 16, 16), false), q.Post);
            failed = null;
            missing.Failed = delegate (BgLayer l, string why) { failed = why; };
            missing.Start(0);
            Check.That(q.RunUntil(delegate { return failed != null; }, 10000) && missing.IsFailed && !missing.IsReady, "a missing picture fails: " + failed);
            missing.Dispose();
        }

        [VaelaTest]
        public static void GifLayerAnimatesAndPauses()
        {
            var path = WriteFile("anim.gif", SampleGif());
            var q = new BgTestQueue();
            var surface = new BgFakeSurface(RECT.FromXYWH(0, 0, 64, 32), false);
            var spec = Spec(path, 0, true, BgFill.Stretch);
            var layer = BgLayer.Create(spec, surface, q.Post);
            string failed = null;
            layer.Failed = delegate (BgLayer l, string why) { failed = why; };
            try
            {
                Check.That(layer is BgGifLayer, "an animation layer");
                layer.Start(0);
                Check.That(q.RunUntil(delegate { return layer.IsReady || failed != null; }, 10000), "ready in time");
                Check.That(failed == null, "shown: " + failed);
                Check.That(surface.LastW == 4 && surface.LastH == 2, "drawn from the GIF's own size (scaled into the window natively): " + surface.LastW + "x" + surface.LastH);
                bool sawGreen = false, sawRed = false;
                int p0 = surface.Count("presents");
                q.RunUntil(delegate
                {
                    int p = surface.Pixel(2, 1);   // the pixel the second frame turns green
                    if (G(p) > 150 && R(p) < 100) sawGreen = true;
                    if (IsRed(p)) sawRed = true;
                    return false;
                }, 800);
                int frames = surface.Count("presents") - p0;
                Check.That(frames >= 4, "it animates: " + frames + " frames in 0.8 s");
                Check.That(frames <= 26, "at most 30 drawings a second: " + frames + " in 0.8 s");
                Check.That(sawGreen && sawRed, "both frames show (green " + sawGreen + ", red " + sawRed + ")");
                int drawn = surface.Count("draws"), presented = surface.Count("presents");
                Check.That(Math.Abs(drawn - presented) <= 1, "each drawing shown once (" + drawn + " drawn, " + presented + " shown)");
                layer.Update(With(spec, 0, false));
                q.RunFor(250);
                int paused = surface.Count("presents");
                q.RunFor(500);
                Check.Equal(paused, surface.Count("presents"), "paused: the frame stays");
                layer.Update(With(spec, 0, true));
                q.RunFor(500);
                Check.That(surface.Count("presents") > paused, "playing again");
            }
            finally { layer.Dispose(); }
        }

        [VaelaTest]
        public static void VideoLayerPlaysLoopsAndPauses()
        {
            var path = WriteFile("layer.avi", SampleAvi(32, 16, 3));
            var q = new BgTestQueue();
            var surface = new BgFakeSurface(RECT.FromXYWH(0, 0, 64, 32), false);
            var spec = Spec(path, 0, true, BgFill.Fill);
            var layer = BgLayer.Create(spec, surface, q.Post);
            string failed = null;
            layer.Failed = delegate (BgLayer l, string why) { failed = why; };
            try
            {
                Check.That(layer is BgVideoLayer, "a video layer");
                layer.Start(0);
                Check.That(q.RunUntil(delegate { return layer.IsReady || failed != null; }, 15000), "ready in time");
                Check.That(failed == null, "plays: " + failed);
                Check.That(surface.LastW == 64 && surface.LastH == 32, "decoded at the surface's size: " + surface.LastW + "x" + surface.LastH);
                Check.That(RedTop(surface.Pixel(0, 0)) && IsBlue(surface.Pixel(0, 31)), "the right way up (" + Hex(surface.Pixel(0, 0)) + ", " + Hex(surface.Pixel(0, 31)) + ")");
                int p0 = surface.Count("presents");
                q.RunFor(1500);
                int shown = surface.Count("presents") - p0;
                Check.That(shown >= 9 && shown <= 22, "about 10 frames a second while looping: " + shown + " in 1.5 s");
                layer.Update(With(spec, 0, false));
                q.RunFor(300);
                int paused = surface.Count("presents");
                q.RunFor(600);
                Check.Equal(paused, surface.Count("presents"), "paused: the frame stays");
                long at = layer.Position;
                layer.Update(With(spec, 40, false));
                Settle(q, surface, "presents", 300);
                Check.That(surface.Count("presents") > paused, "a new look is drawn while paused");
                Check.That(surface.LastW < 64, "blurred frames are decoded smaller: " + surface.LastW);
                Check.Near(at, layer.Position, 1000001, "at the same place");
                layer.Update(With(spec, 0, true));
                q.RunFor(600);
                Check.That(surface.Count("presents") > paused + 2, "playing again");
                Check.That(failed == null, "no failure: " + failed);
            }
            finally { layer.Dispose(); }
            Check.That(surface.Disposed, "the surface goes with the layer");
        }

        [VaelaTest]
        public static void OneFrameVideoDoesNotSpin()
        {
            var path = WriteFile("still.avi", SampleAvi(16, 8, 1));
            var q = new BgTestQueue();
            var surface = new BgFakeSurface(RECT.FromXYWH(0, 0, 16, 8), false);
            var layer = BgLayer.Create(Spec(path, 0, true, BgFill.Fill), surface, q.Post);
            string failed = null;
            layer.Failed = delegate (BgLayer l, string why) { failed = why; };
            try
            {
                layer.Start(0);
                Check.That(q.RunUntil(delegate { return layer.IsReady || failed != null; }, 15000), "ready in time");
                Check.That(failed == null, "plays: " + failed);
                int p0 = surface.Count("presents");
                q.RunFor(1000);
                int shown = surface.Count("presents") - p0;
                Check.That(shown <= 40, "each loop waits for the frame's duration: " + shown + " in a second");
            }
            finally { layer.Dispose(); }
        }

        [VaelaTest]
        public static void BrokenVideosFail()
        {
            var q = new BgTestQueue();
            var junk = new byte[4096];
            new Random(3).NextBytes(junk);
            foreach (var path in new[] { WriteFile("junk.mp4", junk), Scratch("not-there.mp4") })
            {
                var surface = new BgFakeSurface(RECT.FromXYWH(0, 0, 16, 16), false);
                var layer = BgLayer.Create(Spec(path, 0, true, BgFill.Fill), surface, q.Post);
                string failed = null;
                layer.Failed = delegate (BgLayer l, string why) { failed = why; };
                try
                {
                    layer.Start(0);
                    Check.That(q.RunUntil(delegate { return failed != null || layer.IsReady; }, 15000), "an answer in time for " + path);
                    Check.That(failed != null && layer.IsFailed && !layer.IsReady, "fails: " + System.IO.Path.GetFileName(path));
                    Check.That(failed.Length > 10, "with a reason: " + failed);
                    Check.Equal(0, surface.Count("presents"), "nothing shown");
                }
                finally { layer.Dispose(); }
            }
        }
    }
}
