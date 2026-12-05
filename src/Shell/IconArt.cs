// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace Vaela.Shell
{
    // One image of an .ico file or of an exe's icon resource.
    public sealed class ShellIcoFrame
    {
        public int Width, Height, BitCount;
        public byte[] Data;   // a PNG file, or a DIB: BITMAPINFOHEADER, colour bits, then the AND mask
        public bool IsPng { get { return ShellIconArt.HasPngSignature(Data); } }
    }

    // The Vaela app icon, drawn with System.Drawing, plus .ico reading and writing.
    //
    // The picture follows upstream's data/icons/vaela*.svg: the mark of Icons "vaela" (the stars of
    // the Sail forming a V, the lowest one coral; src/vaela-mark.svg, the same geometry Core draws on
    // a 24 grid) on a rounded tile in the panel colour. Like upstream, small sizes use simpler
    // drawings so they stay crisp: up to 24 px a bold V with a coral dot (vaela-16.svg), up to 40 px
    // fewer, larger stars (vaela-32.svg), from 48 px the full mark, with vaela.svg's faint background
    // stars from 64 px. The paused variant (tray icon) is the same picture in grey.
    //
    // Self-contained on purpose (System and System.Drawing only): tools\make-icon.ps1 compiles this
    // file with Add-Type to write assets\vaela.ico, and the tray draws with it at runtime, so the two
    // cannot drift apart. Coordinates are in a 100 x 100 tile, as in upstream's SVGs.
    public static class ShellIconArt
    {
        // The sizes assets\vaela.ico holds (tray: 16 / 20 / 24 / 32 px at 100 / 125 / 150 / 200 %).
        public static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };

        // Images at least this wide are stored PNG-compressed, smaller ones as 32-bit DIBs.
        public const int PngFrom = 128;

        // Theme colours (Core Ui\Theme.cs; a self-test keeps them equal).
        public static readonly Color Tile = Color.FromArgb(0x1c, 0x1d, 0x23);          // Theme.Panel, opaque
        public static readonly Color TileEdge = Color.FromArgb(0x2c, 0x2d, 0x36);      // upstream's tile outline
        public static readonly Color Light = Color.FromArgb(0xec, 0xed, 0xf2);         // Theme.Text
        public static readonly Color Accent = Color.FromArgb(0xef, 0x6a, 0x4f);        // Theme.Accent
        public static readonly Color PausedLight = Color.FromArgb(0x9b, 0x9d, 0xaa);   // Theme.Muted
        public static readonly Color PausedAccent = Color.FromArgb(0x6e, 0x70, 0x7d);  // Theme.Faint

        static readonly PointF[] VPoints = { new PointF(20, 20), new PointF(34, 46), new PointF(50, 70), new PointF(66, 46), new PointF(80, 20) };

        // 0: the bold V (up to 24 px), 1: fewer, larger stars (up to 40 px), 2: the full mark.
        public static int Detail(int size)
        {
            return size <= 24 ? 0 : size < 48 ? 1 : 2;
        }

        // The icon at size x size pixels (32-bit ARGB, transparent outside the tile).
        public static Bitmap Draw(int size, bool paused)
        {
            if (size < 1 || size > 1024) throw new ArgumentOutOfRangeException("size");
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(0, 0, 0, 0));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.CompositingMode = CompositingMode.SourceOver;
                g.ScaleTransform(size / 100f, size / 100f);
                var light = paused ? PausedLight : Light;
                var accent = paused ? PausedAccent : Accent;
                int detail = Detail(size);
                using (var tile = RoundedRect(0.5f, 0.5f, 99f, 99f, 23f))
                {
                    using (var fill = new SolidBrush(Tile)) g.FillPath(fill, tile);
                    if (detail > 0)
                        using (var edge = new Pen(TileEdge, 1f)) g.DrawPath(edge, tile);
                }
                if (detail == 0) DrawBold(g, light, accent);
                else if (detail == 1) DrawMedium(g, light, accent);
                else DrawFull(g, light, accent, size >= 64);
            }
            return bmp;
        }

        // vaela-16.svg: the V and its coral star as one bold stroke and a dot.
        static void DrawBold(Graphics g, Color light, Color accent)
        {
            using (var pen = new Pen(light, 10f))
            {
                pen.LineJoin = LineJoin.Round;
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                g.DrawLines(pen, new[] { new PointF(22, 22), new PointF(50, 70), new PointF(78, 22) });
            }
            using (var b = new SolidBrush(accent)) g.FillEllipse(b, 36f, 56f, 28f, 28f);
        }

        // vaela-32.svg: the V, its two top stars and a larger coral star.
        static void DrawMedium(Graphics g, Color light, Color accent)
        {
            using (var pen = new Pen(Color.FromArgb(140, light), 5f))
            {
                pen.LineJoin = LineJoin.Round;
                g.DrawLines(pen, VPoints);
            }
            using (var b = new SolidBrush(light))
            {
                Dot(g, b, 20, 20, 7f);
                Dot(g, b, 80, 20, 7f);
            }
            using (var b = new SolidBrush(accent))
                g.FillPolygon(b, Points(50, 54, 55, 65, 66, 70, 55, 75, 50, 86, 45, 75, 34, 70, 45, 65));
        }

        // vaela-mark.svg (Icons "vaela" x 3 + 14): the V at half opacity, four stars, the coral star.
        static void DrawFull(Graphics g, Color light, Color accent, bool backgroundStars)
        {
            if (backgroundStars)
                using (var b = new SolidBrush(Color.FromArgb(89, light)))
                {
                    Dot(g, b, 30, 84, 1.2f); Dot(g, b, 74, 82, 1.2f); Dot(g, b, 86, 58, 1.2f); Dot(g, b, 13, 50, 1.2f);
                }
            using (var pen = new Pen(Color.FromArgb(128, light), 2.5f))
            {
                pen.LineJoin = LineJoin.Round;
                g.DrawLines(pen, VPoints);
            }
            using (var b = new SolidBrush(light))
            {
                Dot(g, b, 20, 20, 4.5f); Dot(g, b, 34, 46, 4.5f); Dot(g, b, 66, 46, 4.5f); Dot(g, b, 80, 20, 4.5f);
            }
            using (var b = new SolidBrush(accent))
                g.FillPolygon(b, Points(50, 57, 54, 66, 63, 70, 54, 74, 50, 83, 46, 74, 37, 70, 46, 66));
        }

        static void Dot(Graphics g, Brush b, float cx, float cy, float r)
        {
            g.FillEllipse(b, cx - r, cy - r, 2 * r, 2 * r);
        }

        static PointF[] Points(params float[] xy)
        {
            var p = new PointF[xy.Length / 2];
            for (int i = 0; i < p.Length; i++) p[i] = new PointF(xy[2 * i], xy[2 * i + 1]);
            return p;
        }

        static GraphicsPath RoundedRect(float x, float y, float w, float h, float r)
        {
            var p = new GraphicsPath();
            float d = 2 * r;
            p.AddArc(x, y, d, d, 180, 90);
            p.AddArc(x + w - d, y, d, d, 270, 90);
            p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            p.AddArc(x, y + h - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // ---- .ico files -----------------------------------------------------------------------

        // A multi-image .ico of the icon at these sizes.
        public static byte[] BuildIco(int[] sizes, bool paused)
        {
            var images = new List<Bitmap>();
            try
            {
                foreach (var s in sizes) images.Add(Draw(s, paused));
                return BuildIco(images);
            }
            finally
            {
                foreach (var b in images) b.Dispose();
            }
        }

        // An .ico holding these images (1 to 256 px each): PNG from PngFrom px, 32-bit DIBs below.
        public static byte[] BuildIco(IList<Bitmap> images)
        {
            if (images == null || images.Count == 0 || images.Count > 255) throw new ArgumentException("An icon holds 1 to 255 images.");
            var blobs = new List<byte[]>();
            foreach (var b in images)
            {
                if (b == null || b.Width < 1 || b.Height < 1 || b.Width > 256 || b.Height > 256)
                    throw new ArgumentException("Icon images are 1 to 256 pixels wide and high.");
                blobs.Add(b.Width >= PngFrom ? Png(b) : Dib(b));
            }
            using (var ms = new MemoryStream())
            {
                var w = new BinaryWriter(ms);
                w.Write((ushort)0);              // reserved
                w.Write((ushort)1);              // type: icon
                w.Write((ushort)images.Count);
                int offset = 6 + 16 * images.Count;
                for (int i = 0; i < images.Count; i++)
                {
                    w.Write((byte)(images[i].Width >= 256 ? 0 : images[i].Width));
                    w.Write((byte)(images[i].Height >= 256 ? 0 : images[i].Height));
                    w.Write((byte)0);            // colours in the palette
                    w.Write((byte)0);            // reserved
                    w.Write((ushort)1);          // planes
                    w.Write((ushort)32);         // bits per pixel
                    w.Write(blobs[i].Length);
                    w.Write(offset);
                    offset += blobs[i].Length;
                }
                foreach (var blob in blobs) w.Write(blob);
                w.Flush();
                return ms.ToArray();
            }
        }

        // The images of an .ico file. Throws InvalidDataException for anything else.
        public static List<ShellIcoFrame> ReadIco(byte[] data)
        {
            if (data == null || data.Length < 6 || U16(data, 0) != 0 || U16(data, 2) != 1 || U16(data, 4) == 0)
                throw new InvalidDataException("This is not an icon file.");
            int count = U16(data, 4);
            if (data.Length < 6 + 16 * count) throw new InvalidDataException("The icon file is cut short.");
            var frames = new List<ShellIcoFrame>();
            for (int i = 0; i < count; i++)
            {
                int e = 6 + 16 * i;
                long size = U32(data, e + 8), offset = U32(data, e + 12);
                if (size <= 0 || offset < 6 + 16 * count || offset + size > data.Length)
                    throw new InvalidDataException("Image " + (i + 1) + " of the icon file lies outside it.");
                var blob = new byte[size];
                Buffer.BlockCopy(data, (int)offset, blob, 0, (int)size);
                frames.Add(new ShellIcoFrame
                {
                    Width = data[e] == 0 ? 256 : data[e],
                    Height = data[e + 1] == 0 ? 256 : data[e + 1],
                    BitCount = U16(data, e + 6),
                    Data = blob
                });
            }
            return frames;
        }

        // One image as a 32-bit ARGB bitmap, or null if it cannot be read.
        public static Bitmap Decode(ShellIcoFrame f)
        {
            if (f == null || f.Data == null || f.Data.Length == 0) return null;
            if (f.IsPng)
            {
                using (var ms = new MemoryStream(f.Data, false))
                using (var img = new Bitmap(ms))
                    return FromPixels(Pixels(img), img.Width, img.Height);
            }
            var dib = DecodeDib32(f.Data);
            if (dib != null) return dib;
            // Other colour depths: System.Drawing reads those.
            using (var ms = new MemoryStream(SingleImageIco(f)))
            using (var icon = new Icon(ms, f.Width, f.Height))
                return icon.ToBitmap();
        }

        // A 32-bit DIB with alpha (or, when the alpha channel is empty, with its AND mask).
        static Bitmap DecodeDib32(byte[] d)
        {
            if (d.Length < 40) return null;
            int header = I32(d, 0), w = I32(d, 4), h2 = I32(d, 8), bits = U16(d, 14), compression = I32(d, 16);
            if (header < 40 || bits != 32 || compression != 0 || w < 1 || w > 256 || h2 < 2 || h2 % 2 != 0 || h2 / 2 > 256) return null;
            int h = h2 / 2, rowBytes = w * 4, maskStride = (w + 31) / 32 * 4;
            if (d.Length < header + rowBytes * h) return null;
            var px = new byte[rowBytes * h];
            for (int y = 0; y < h; y++) Buffer.BlockCopy(d, header + (h - 1 - y) * rowBytes, px, y * rowBytes, rowBytes);
            bool alpha = false;
            for (int i = 3; i < px.Length && !alpha; i += 4) alpha = px[i] != 0;
            if (!alpha)
            {
                int mask = header + rowBytes * h;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int m = mask + (h - 1 - y) * maskStride + (x >> 3);
                        bool clear = m < d.Length && (d[m] & (0x80 >> (x & 7))) != 0;
                        px[(y * w + x) * 4 + 3] = clear ? (byte)0 : (byte)255;
                    }
            }
            return FromPixels(px, w, h);
        }

        // An .ico file holding just this image, as stored (no re-encoding).
        public static byte[] SingleImageIco(ShellIcoFrame f)
        {
            using (var ms = new MemoryStream())
            {
                var w = new BinaryWriter(ms);
                w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)1);
                w.Write((byte)(f.Width >= 256 ? 0 : f.Width));
                w.Write((byte)(f.Height >= 256 ? 0 : f.Height));
                w.Write((byte)0); w.Write((byte)0);
                w.Write((ushort)1); w.Write((ushort)f.BitCount);
                w.Write(f.Data.Length); w.Write(22);
                w.Write(f.Data);
                w.Flush();
                return ms.ToArray();
            }
        }

        // An Icon (HICON) of one bitmap, at the bitmap's own size.
        public static Icon ToIcon(Bitmap b)
        {
            using (var ms = new MemoryStream(BuildIco(new[] { b })))
                return new Icon(ms, b.Width, b.Height);
        }

        // A high-quality resample to size x size.
        public static Bitmap Resize(Bitmap src, int size)
        {
            var dst = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(dst))
            using (var attributes = new ImageAttributes())
            {
                g.Clear(Color.FromArgb(0, 0, 0, 0));
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.SmoothingMode = SmoothingMode.HighQuality;
                attributes.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(src, new Rectangle(0, 0, size, size), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, attributes);
            }
            return dst;
        }

        public static bool HasPngSignature(byte[] d)
        {
            return d != null && d.Length >= 8 && d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47 &&
                   d[4] == 0x0D && d[5] == 0x0A && d[6] == 0x1A && d[7] == 0x0A;
        }

        // ---- Pixels ---------------------------------------------------------------------------

        // Non-premultiplied BGRA bytes, top row first, 4 bytes per pixel and no padding.
        public static byte[] Pixels(Bitmap b)
        {
            int w = b.Width, h = b.Height;
            var px = new byte[w * h * 4];
            var data = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < h; y++)
                    Marshal.Copy(new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), px, y * w * 4, w * 4);
            }
            finally { b.UnlockBits(data); }
            return px;
        }

        public static Bitmap FromPixels(byte[] px, int w, int h)
        {
            var b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var data = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < h; y++)
                    Marshal.Copy(px, y * w * 4, new IntPtr(data.Scan0.ToInt64() + (long)y * data.Stride), w * 4);
            }
            finally { b.UnlockBits(data); }
            return b;
        }

        static byte[] Png(Bitmap b)
        {
            using (var ms = new MemoryStream())
            {
                b.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }

        // BITMAPINFOHEADER (height doubled for the mask), BGRA rows bottom-up, then the AND mask
        // (1 = transparent) for programs that ignore alpha.
        static byte[] Dib(Bitmap b)
        {
            int w = b.Width, h = b.Height, rowBytes = w * 4, maskStride = (w + 31) / 32 * 4;
            var px = Pixels(b);
            using (var ms = new MemoryStream())
            {
                var bw = new BinaryWriter(ms);
                bw.Write(40); bw.Write(w); bw.Write(2 * h);
                bw.Write((ushort)1); bw.Write((ushort)32);
                bw.Write(0); bw.Write(rowBytes * h + maskStride * h);
                bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);
                for (int y = h - 1; y >= 0; y--) bw.Write(px, y * rowBytes, rowBytes);
                var mask = new byte[maskStride];
                for (int y = h - 1; y >= 0; y--)
                {
                    Array.Clear(mask, 0, mask.Length);
                    for (int x = 0; x < w; x++)
                        if (px[(y * w + x) * 4 + 3] == 0) mask[x >> 3] |= (byte)(0x80 >> (x & 7));
                    bw.Write(mask);
                }
                bw.Flush();
                return ms.ToArray();
            }
        }

        static int U16(byte[] d, int i) { return d[i] | (d[i + 1] << 8); }
        static long U32(byte[] d, int i) { return (long)(uint)(d[i] | (d[i + 1] << 8) | (d[i + 2] << 16) | (d[i + 3] << 24)); }
        static int I32(byte[] d, int i) { return d[i] | (d[i + 1] << 8) | (d[i + 2] << 16) | (d[i + 3] << 24); }
    }
}
