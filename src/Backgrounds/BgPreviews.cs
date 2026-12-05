// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Vaela.Backgrounds
{
    // Previews: backgrounds composed as a host shows them, from generated pictures. The picture goes
    // through the same pipeline as a layer's (placed at the monitor's physical size, blurred), and
    // the host's windows are stacked with the same constant alphas: the Windows wallpaper, the
    // black backing, the outgoing and the incoming layer. Nothing touches the desktop.
    public static class BgPreviews
    {
        const double Scale = 1.5;   // previews render at 150%: one bitmap pixel per rendered pixel

        // A workspace background with dim 30 and blur 20 on a 150% monitor.
        [VaelaPreview("backgrounds-layer", 640, 360)]
        public static FrameworkElement Layer()
        {
            return Compose(640, 360, null, 0, Shown(Landscape(1200, 800), 640, 360, BgFill.Fill, 20), 30, 1);
        }

        // fill, fit and stretch of a portrait picture on a landscape monitor.
        [VaelaPreview("backgrounds-modes", 792, 200)]
        public static FrameworkElement Modes()
        {
            var picture = Landscape(500, 700);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12) };
            foreach (var fill in new[] { BgFill.Fill, BgFill.Fit, BgFill.Stretch })
            {
                var cell = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
                cell.Children.Add(Compose(240, 135, null, 0, Shown(picture, 240, 135, fill, 0), 0, 1));
                var label = Ui.Text(fill.ToString().ToLowerInvariant() + "  (" + BgFit.StretchFor(fill) + ")", TextKind.Small);
                label.Margin = new Thickness(0, 6, 0, 0);
                cell.Children.Add(label);
                row.Children.Add(cell);
            }
            return new Border { Background = Theme.PanelBrush, Child = row };
        }

        // Crossfades at 0, 25, 50, 75 and 100% of the transition (eased as upstream).
        [VaelaPreview("backgrounds-crossfade", 792, 270)]
        public static FrameworkElement Crossfade()
        {
            var a = Shown(Landscape(800, 450), 140, 79, BgFill.Fill, 0);
            var b = Shown(Night(800, 450), 140, 79, BgFill.Fill, 0);
            var rows = new StackPanel { Margin = new Thickness(12) };
            rows.Children.Add(Strip("Workspace switch: a (dim 30) to b", a, 30, b, 0));
            rows.Children.Add(Strip("To a workspace without background: the Windows wallpaper shows", b, 0, null, 0));
            return new Border { Background = Theme.PanelBrush, Child = rows };
        }

        static FrameworkElement Strip(string title, BitmapSource from, int dimFrom, BitmapSource to, int dimTo)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            panel.Children.Add(Ui.Text(title, TextKind.Small));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            foreach (var p in new[] { 0, 0.25, 0.5, 0.75, 1 })
            {
                var cell = new StackPanel { Margin = new Thickness(0, 0, 12, 0) };
                cell.Children.Add(Compose(140, 79, from, dimFrom, to, dimTo, BgFade.Ease(p)));
                var label = Ui.Text((int)Math.Round(p * 100) + "%", TextKind.Faint);
                label.Margin = new Thickness(0, 4, 0, 0);
                cell.Children.Add(label);
                row.Children.Add(cell);
            }
            panel.Children.Add(row);
            return panel;
        }

        // The picture as a layer's surface holds it: placed at the monitor's physical size, blurred.
        static BitmapSource Shown(BitmapSource picture, double wDip, double hDip, BgFill fill, int blur)
        {
            int w = (int)Math.Round(wDip * Scale), h = (int)Math.Round(hDip * Scale);
            var px = BgImaging.Render(picture, 1, w, h, fill);
            double sigma = BgBlur.Sigma(BgBlur.RadiusPx(blur, Scale));
            if (sigma > 0) BgPixels.Blur(px, w, h, sigma);
            var bmp = BitmapSource.Create(w, h, 96 * Scale, 96 * Scale, PixelFormats.Bgra32, null, px, w * 4);
            bmp.Freeze();
            return bmp;
        }

        // A host's windows, bottom to top: the Windows wallpaper, the black backing, the outgoing and
        // the incoming layer, each with the constant alpha (in bytes) that BgFade.Alphas gives it.
        static FrameworkElement Compose(double wDip, double hDip, BitmapSource from, int dimFrom, BitmapSource to, int dimTo, double eased)
        {
            double wIn, wOut, wWall, aIn, aOut, beta;
            BgFade.Weights(from != null, dimFrom, to != null, dimTo, eased, out wIn, out wOut, out wWall);
            BgFade.Alphas(wIn, wOut, wWall, out aIn, out aOut, out beta);
            var grid = new Grid { Width = wDip, Height = hDip, ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left };
            grid.Children.Add(new Rectangle { Fill = Wallpaper() });
            if (BgFade.NeedsBacking(wIn, wOut, wWall)) grid.Children.Add(new Rectangle { Fill = Brushes.Black, Opacity = BgFade.ToByte(beta) / 255.0 });
            if (from != null) grid.Children.Add(Surface(from, aOut));
            if (to != null) grid.Children.Add(Surface(to, aIn));
            return grid;
        }

        static Image Surface(BitmapSource s, double alpha)
        {
            var img = new Image { Source = s, Stretch = Stretch.Fill, Opacity = BgFade.ToByte(alpha) / 255.0 };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            return img;
        }

        // Stands for the Windows wallpaper below the hosts.
        static Brush Wallpaper()
        {
            var b = new LinearGradientBrush(Color.FromRgb(0x12, 0x3f, 0x7a), Color.FromRgb(0x6f, 0xb2, 0xe6), 35);
            b.Freeze();
            return b;
        }

        static int Rgb(double r, double g, double b)
        {
            return BgPixels.Black | ((int)Clamp(r) << 16) | ((int)Clamp(g) << 8) | (int)Clamp(b);
        }

        static double Clamp(double c) { return c < 0 ? 0 : c > 255 ? 255 : c; }

        static BitmapSource Bitmap(int[] px, int w, int h)
        {
            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
            bmp.Freeze();
            return bmp;
        }

        // A generated landscape: sky, a sun with its glow, two rows of hills and a lake: soft areas
        // and sharp edges, so that blur and scaling show.
        static BitmapSource Landscape(int w, int h)
        {
            var px = new int[w * h];
            double sunR = 0.08 * Math.Min(w, h);
            for (int y = 0; y < h; y++)
            {
                double v = (double)y / h;
                for (int x = 0; x < w; x++)
                {
                    double u = (double)x / w;
                    double r = 70 + 150 * v, g = 120 + 95 * v, b = 215 - 25 * v;
                    double dx = (u - 0.7) * w, dy = (v - 0.27) * h, d = Math.Sqrt(dx * dx + dy * dy);
                    if (d < sunR) { r = 255; g = 230; b = 160; }
                    else if (d < sunR * 2.4)
                    {
                        double k = 1 - (d - sunR) / (sunR * 1.4);
                        r += (255 - r) * 0.4 * k; g += (230 - g) * 0.4 * k; b += (160 - b) * 0.25 * k;
                    }
                    double far = 0.55 + 0.06 * Math.Sin(u * 7 + 1.3) + 0.025 * Math.Sin(u * 23);
                    double near = 0.67 + 0.05 * Math.Sin(u * 5 + 4) + 0.02 * Math.Sin(u * 31 + 2);
                    if (v > far) { r = 96 - 30 * (v - far); g = 122; b = 156; }
                    if (v > near) { r = 44; g = 100 - 60 * (v - near); b = 62; }
                    if (v > 0.82)
                    {
                        double ripple = 0.5 + 0.5 * Math.Sin(y * 0.8 + 3 * Math.Sin(x * 0.04));
                        r = 52 + 34 * ripple; g = 96 + 40 * ripple; b = 150 + 50 * ripple;
                    }
                    px[y * w + x] = Rgb(r, g, b);
                }
            }
            return Bitmap(px, w, h);
        }

        // A generated city at night: a dark sky with stars and a skyline with lit windows.
        static BitmapSource Night(int w, int h)
        {
            var px = new int[w * h];
            for (int y = 0; y < h; y++)
            {
                double v = (double)y / h;
                int c = Rgb(18 + 70 * v, 16 + 34 * v, 52 + 60 * v);
                for (int x = 0; x < w; x++) px[y * w + x] = c;
            }
            var rnd = new Random(11);
            int u = Math.Max(1, w / 400);   // windows stay visible when the picture is shown small
            for (int i = 0; i < w * h / 900; i++)
            {
                int sx = rnd.Next(w - u), sy = rnd.Next(h / 2);
                for (int y = sy; y < sy + u; y++)
                    for (int x = sx; x < sx + u; x++) px[y * w + x] = Rgb(250, 248, 230);
            }
            int left = 0;
            while (left < w)
            {
                int bw = rnd.Next(w / 24, w / 9), bh = rnd.Next(h / 5, (int)(h * 0.62)), top = h - bh;
                int wall = Rgb(22 + rnd.Next(10), 24 + rnd.Next(10), 36 + rnd.Next(14));
                for (int y = top; y < h; y++)
                    for (int x = left; x < Math.Min(w, left + bw); x++)
                    {
                        int cx = (x - left) % (9 * u), cy = (y - top) % (12 * u);
                        bool window = cx >= 3 * u && cx < 7 * u && cy >= 4 * u && cy < 9 * u && x - left < bw - 2 * u;
                        bool lit = window && (((x - left) / (9 * u) * 7 + (y - top) / (12 * u) * 13 + left) % 4 == 0);
                        px[y * w + x] = lit ? Rgb(255, 214, 128) : wall;
                    }
                left += bw + rnd.Next(1, Math.Max(2, w / 50));
            }
            return Bitmap(px, w, h);
        }
    }
}
