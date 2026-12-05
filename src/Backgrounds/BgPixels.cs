// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Runtime.InteropServices;

namespace Vaela.Backgrounds
{
    // Pixel work on 32-bit arrays, one int per pixel (0xAARRGGBB, the BGRA byte order of a DIB).
    // No unsafe code: the build has no /unsafe. Pure; self-tested.
    internal static class BgPixels
    {
        public const int Black = unchecked((int)0xFF000000);

        public static void Fill(int[] px, int value)
        {
            for (int i = 0; i < px.Length; i++) px[i] = value;
        }

        // Premultiplied pixels shown over black: the colours stay, alpha becomes opaque.
        public static void Opaque(int[] px)
        {
            for (int i = 0; i < px.Length; i++) px[i] |= Black;
        }

        // The same for the first count pixels.
        public static void Opaque(int[] px, int count)
        {
            count = Math.Min(count, px.Length);
            for (int i = 0; i < count; i++) px[i] |= Black;
        }

        // Whether the first count pixels of a and b are the same.
        public static bool Same(int[] a, int[] b, int count)
        {
            if (a == null || b == null || a.Length < count || b.Length < count) return false;
            for (int i = 0; i < count; i++) if (a[i] != b[i]) return false;
            return true;
        }

        // A straight-alpha pixel shown over black.
        public static int OverBlack(int p)
        {
            uint a = (uint)p >> 24;
            if (a == 255) return p;
            if (a == 0) return Black;
            uint rb = ((((uint)p & 0x00FF00FFu) * a + 0x00800080u) >> 8) & 0x00FF00FFu;
            uint g = ((((uint)p & 0x0000FF00u) * a + 0x00008000u) >> 8) & 0x0000FF00u;
            return (int)(0xFF000000u | rb | g);
        }

        // What DWM shows for a layer of this alpha over black (the host's dim): colour * alpha / 255.
        public static void Scale(int[] px, byte alpha)
        {
            if (alpha == 255) return;
            int a = alpha;
            for (int i = 0; i < px.Length; i++)
            {
                int p = px[i];
                int r = (((p >> 16) & 255) * a + 127) / 255, g = (((p >> 8) & 255) * a + 127) / 255, b = ((p & 255) * a + 127) / 255;
                px[i] = Black | (r << 16) | (g << 8) | b;
            }
        }

        // Linear blend of two pixels, w = 0..256 (weight of b), all four channels.
        public static int Lerp(int a, int b, int w)
        {
            uint ua = (uint)a, ub = (uint)b, wb = (uint)w, wa = 256u - wb;
            uint rb = (((ua & 0x00FF00FFu) * wa + (ub & 0x00FF00FFu) * wb) >> 8) & 0x00FF00FFu;
            uint ag = (((ua >> 8) & 0x00FF00FFu) * wa + ((ub >> 8) & 0x00FF00FFu) * wb) & 0xFF00FF00u;
            return (int)(rb | ag);
        }

        // Draws src (sw x sh) scaled into the rectangle place of dst (dw x dh), clipped to dst:
        // bilinear, after averaging blocks when shrinking to half or less. dst outside place is kept.
        public static void Resample(int[] src, int sw, int sh, int[] dst, int dw, int dh, RECT place)
        {
            if (src == null || dst == null || sw <= 0 || sh <= 0 || place.IsEmpty) return;
            var vis = place.Intersect(new RECT(0, 0, dw, dh));
            if (vis.IsEmpty) return;
            int f = Math.Min(sw / place.Width, sh / place.Height);
            if (f >= 2)
            {
                int nw, nh;
                src = Downscale(src, sw, sh, f, out nw, out nh);
                sw = nw; sh = nh;
            }
            int cols = vis.Width;
            var x0 = new int[cols];
            var x1 = new int[cols];
            var fx = new int[cols];
            double kx = (double)sw / place.Width, ky = (double)sh / place.Height;
            for (int i = 0; i < cols; i++)
            {
                int a, b, w;
                Taps((vis.Left + i - place.Left + 0.5) * kx - 0.5, sw, out a, out b, out w);
                x0[i] = a; x1[i] = b; fx[i] = w;
            }
            var rowA = new int[cols];
            var rowB = new int[cols];
            int rowAIndex = -1, rowBIndex = -1;
            for (int j = 0; j < vis.Height; j++)
            {
                int a, b, w;
                Taps((vis.Top + j - place.Top + 0.5) * ky - 0.5, sh, out a, out b, out w);
                if (rowAIndex != a)
                {
                    if (rowBIndex == a)
                    {
                        var t = rowA; rowA = rowB; rowB = t;
                        int ti = rowAIndex; rowAIndex = rowBIndex; rowBIndex = ti;
                    }
                    else { Row(src, sw, a, x0, x1, fx, rowA); rowAIndex = a; }
                }
                int o = (vis.Top + j) * dw + vis.Left;
                if (w == 0 || b == a) { Array.Copy(rowA, 0, dst, o, cols); continue; }
                if (rowBIndex != b) { Row(src, sw, b, x0, x1, fx, rowB); rowBIndex = b; }
                for (int i = 0; i < cols; i++) dst[o + i] = Lerp(rowA[i], rowB[i], w);
            }
        }

        static void Taps(double u, int size, out int a, out int b, out int w)
        {
            a = (int)Math.Floor(u);
            w = (int)Math.Round((u - a) * 256);
            if (w >= 256) { a++; w = 0; }
            b = a + 1;
            if (a < 0) { a = 0; b = 0; w = 0; }
            if (a >= size - 1) { a = size - 1; b = size - 1; w = 0; }
        }

        static void Row(int[] src, int sw, int row, int[] x0, int[] x1, int[] fx, int[] output)
        {
            int start = row * sw;
            for (int i = 0; i < output.Length; i++)
            {
                int p = src[start + x0[i]];
                int w = fx[i];
                output[i] = w == 0 ? p : Lerp(p, src[start + x1[i]], w);
            }
        }

        // Averages f x f blocks (the last ones may be smaller).
        public static int[] Downscale(int[] src, int w, int h, int f, out int dw, out int dh)
        {
            return Downscale(src, w, h, f, null, out dw, out dh);
        }

        // The same into the scratch's buffers (null: new ones); the result may be longer than dw * dh.
        public static int[] Downscale(int[] src, int w, int h, int f, BgBlurScratch scratch, out int dw, out int dh)
        {
            if (f < 1) f = 1;
            dw = (w + f - 1) / f; dh = (h + f - 1) / f;
            if (scratch == null) scratch = new BgBlurScratch();
            var dst = BgBlurScratch.Fit(ref scratch.Small, dw * dh);
            var sa = BgBlurScratch.Fit(ref scratch.Row0, dw);
            var sr = BgBlurScratch.Fit(ref scratch.Row1, dw);
            var sg = BgBlurScratch.Fit(ref scratch.Row2, dw);
            var sb = BgBlurScratch.Fit(ref scratch.Row3, dw);
            for (int by = 0; by < dh; by++)
            {
                Array.Clear(sa, 0, dw); Array.Clear(sr, 0, dw); Array.Clear(sg, 0, dw); Array.Clear(sb, 0, dw);
                int y0 = by * f, y1 = Math.Min(h, y0 + f);
                for (int y = y0; y < y1; y++)
                {
                    int row = y * w;
                    for (int bx = 0; bx < dw; bx++)
                    {
                        int xs = bx * f, xe = Math.Min(w, xs + f);
                        int a = 0, r = 0, g = 0, b = 0;
                        for (int x = xs; x < xe; x++)
                        {
                            int p = src[row + x];
                            a += (p >> 24) & 255; r += (p >> 16) & 255; g += (p >> 8) & 255; b += p & 255;
                        }
                        sa[bx] += a; sr[bx] += r; sg[bx] += g; sb[bx] += b;
                    }
                }
                int rows = y1 - y0;
                int o = by * dw;
                for (int bx = 0; bx < dw; bx++)
                {
                    int n = rows * (Math.Min(w, bx * f + f) - bx * f);
                    int half = n / 2;
                    dst[o + bx] = (((sa[bx] + half) / n) << 24) | (((sr[bx] + half) / n) << 16) | (((sg[bx] + half) / n) << 8) | ((sb[bx] + half) / n);
                }
            }
            return dst;
        }

        // Box blur passes along rows and columns (edges repeat). The result is opaque.
        public static void BoxBlur(int[] px, int w, int h, int radius, int passes)
        {
            BoxBlur(px, w, h, radius, passes, null);
        }

        // The same with reusable working memory (null: new), for a layer that blurs every frame.
        public static void BoxBlur(int[] px, int w, int h, int radius, int passes, BgBlurScratch scratch)
        {
            if (px == null || radius <= 0 || w <= 0 || h <= 0 || px.Length < w * h) return;
            radius = Math.Min(radius, 127);
            if (scratch == null) scratch = new BgBlurScratch();
            var tmp = BgBlurScratch.Fit(ref scratch.Tmp, w * h);
            var sr = BgBlurScratch.Fit(ref scratch.Col0, w);
            var sg = BgBlurScratch.Fit(ref scratch.Col1, w);
            var sb = BgBlurScratch.Fit(ref scratch.Col2, w);
            for (int pass = 0; pass < passes; pass++)
            {
                BoxRows(px, tmp, w, h, radius);
                BoxColumns(tmp, px, w, h, radius, sr, sg, sb);
            }
        }

        static void BoxRows(int[] src, int[] dst, int w, int h, int r)
        {
            int n = 2 * r + 1;
            int inv = (int)Math.Round(65536.0 / n);
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                int sr = 0, sg = 0, sb = 0;
                for (int k = -r; k <= r; k++)
                {
                    int p = src[row + Math.Max(0, Math.Min(w - 1, k))];
                    sr += (p >> 16) & 255; sg += (p >> 8) & 255; sb += p & 255;
                }
                for (int x = 0; x < w; x++)
                {
                    dst[row + x] = Black | (((sr * inv + 32768) >> 16) << 16) | (((sg * inv + 32768) >> 16) << 8) | ((sb * inv + 32768) >> 16);
                    int add = src[row + Math.Min(w - 1, x + r + 1)], sub = src[row + Math.Max(0, x - r)];
                    sr += ((add >> 16) & 255) - ((sub >> 16) & 255);
                    sg += ((add >> 8) & 255) - ((sub >> 8) & 255);
                    sb += (add & 255) - (sub & 255);
                }
            }
        }

        static void BoxColumns(int[] src, int[] dst, int w, int h, int r, int[] sr, int[] sg, int[] sb)
        {
            int n = 2 * r + 1;
            int inv = (int)Math.Round(65536.0 / n);
            Array.Clear(sr, 0, w); Array.Clear(sg, 0, w); Array.Clear(sb, 0, w);
            for (int k = -r; k <= r; k++)
            {
                int row = Math.Max(0, Math.Min(h - 1, k)) * w;
                for (int x = 0; x < w; x++)
                {
                    int p = src[row + x];
                    sr[x] += (p >> 16) & 255; sg[x] += (p >> 8) & 255; sb[x] += p & 255;
                }
            }
            for (int y = 0; y < h; y++)
            {
                int o = y * w;
                int addRow = Math.Min(h - 1, y + r + 1) * w, subRow = Math.Max(0, y - r) * w;
                for (int x = 0; x < w; x++)
                {
                    dst[o + x] = Black | (((sr[x] * inv + 32768) >> 16) << 16) | (((sg[x] * inv + 32768) >> 16) << 8) | ((sb[x] * inv + 32768) >> 16);
                    int add = src[addRow + x], sub = src[subRow + x];
                    sr[x] += ((add >> 16) & 255) - ((sub >> 16) & 255);
                    sg[x] += ((add >> 8) & 255) - ((sub >> 8) & 255);
                    sb[x] += (add & 255) - (sub & 255);
                }
            }
        }

        // An approximate Gaussian blur of an opaque image: shrink (for large sigmas), three box
        // passes, and back to full size with bilinear filtering.
        public static void Blur(int[] px, int w, int h, double sigma)
        {
            Blur(px, w, h, sigma, null);
        }

        // The same with reusable working memory (null: new), for an animation blurred every frame.
        public static void Blur(int[] px, int w, int h, double sigma, BgBlurScratch scratch)
        {
            if (px == null || w <= 0 || h <= 0 || sigma < 0.3 || px.Length < w * h) return;
            if (scratch == null) scratch = new BgBlurScratch();
            int f = BgBlur.Reduction(sigma);
            if (f <= 1 || w < 2 * f || h < 2 * f) { BoxBlur(px, w, h, BgBlur.BoxRadius(sigma), 3, scratch); return; }
            int sw, sh;
            var small = Downscale(px, w, h, f, scratch, out sw, out sh);
            BoxBlur(small, sw, sh, BgBlur.BoxRadius(sigma / f), 3, scratch);
            Resample(small, sw, sh, px, w, h, RECT.FromXYWH(0, 0, sw * f, sh * f));
        }

        // Copies a frame from unmanaged memory (rows pitch bytes apart; negative: bottom-up).
        public static void CopyIn(IntPtr scan0, int pitch, int w, int h, int[] dst)
        {
            for (int y = 0; y < h; y++) Marshal.Copy(BgNative.Offset(scan0, (long)y * pitch), dst, y * w, w);
        }

        // CopyIn for a decoded video frame, whose fourth byte is undefined (often 0): the copy is
        // opaque, because WIC's scaler (BgWic) takes a pixel whose fourth byte is 0 for transparent
        // and leaves it black.
        public static void CopyInOpaque(IntPtr scan0, int pitch, int w, int h, int[] dst)
        {
            CopyIn(scan0, pitch, w, h, dst);
            Opaque(dst, w * h);
        }
    }

    // Working memory for BgPixels.BoxBlur, Blur and Downscale, kept by a layer that blurs every
    // frame, so that it allocates only when the size grows. One per thread: never shared.
    internal sealed class BgBlurScratch
    {
        internal int[] Tmp, Small, Col0, Col1, Col2, Row0, Row1, Row2, Row3;

        // a, grown to at least n ints (its contents are not kept when it grows).
        internal static int[] Fit(ref int[] a, int n)
        {
            if (a == null || a.Length < n) a = new int[Math.Max(1, n)];
            return a;
        }
    }

    // The frame-by-frame picture of an animated GIF: draws each frame's patch over the previous
    // state, after applying the previous frame's disposal (2: clear its area, 3: restore what was
    // there before it). Pixels are straight BGRA; 0 alpha is transparent (shown as black).
    internal sealed class BgGifCanvas
    {
        public readonly int Width, Height;
        public readonly int[] Pixels;
        int previousDisposal;
        RECT previousRect;
        int[] saved;

        public BgGifCanvas(int width, int height)
        {
            Width = Math.Max(1, width); Height = Math.Max(1, height);
            Pixels = new int[Width * Height];
        }

        // Called before the first frame of every loop.
        public void Reset()
        {
            Array.Clear(Pixels, 0, Pixels.Length);
            previousDisposal = 0;
            saved = null;
        }

        public void Draw(int[] frame, RECT rect, int disposal)
        {
            if (previousDisposal == 2) Clear(previousRect);
            else if (previousDisposal == 3 && saved != null) Array.Copy(saved, Pixels, Pixels.Length);
            if (disposal == 3)
            {
                if (saved == null) saved = new int[Pixels.Length];
                Array.Copy(Pixels, saved, Pixels.Length);
            }
            if (frame != null)
            {
                int fw = rect.Width;
                var clip = rect.Intersect(new RECT(0, 0, Width, Height));
                for (int y = clip.Top; y < clip.Bottom; y++)
                {
                    int src = (y - rect.Top) * fw + (clip.Left - rect.Left), dst = y * Width + clip.Left;
                    for (int x = clip.Left; x < clip.Right; x++, src++, dst++)
                    {
                        if (src < 0 || src >= frame.Length) continue;
                        int p = frame[src];
                        if (((uint)p >> 24) != 0) Pixels[dst] = p;
                    }
                }
            }
            previousDisposal = disposal;
            previousRect = rect;
        }

        void Clear(RECT r)
        {
            var c = r.Intersect(new RECT(0, 0, Width, Height));
            for (int y = c.Top; y < c.Bottom; y++) Array.Clear(Pixels, y * Width + c.Left, c.Width);
        }

        // The canvas over black.
        public void CopyOpaque(int[] dst)
        {
            for (int i = 0; i < Pixels.Length; i++) dst[i] = BgPixels.OverBlack(Pixels[i]);
        }
    }
}
