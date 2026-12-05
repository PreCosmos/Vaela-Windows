// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Vaela.Wm
{
    // "wm-layouts": the rectangles WmLayout computes, drawn to scale (sample data only).
    internal static class WmPreviews
    {
        [VaelaPreview("wm-layouts", 1100, 680)]
        public static FrameworkElement LayoutsPreview()
        {
            var c = new Canvas { Width = 1100, Height = 680, Background = Theme.PanelBrush, ClipToBounds = true };
            Put(c, Ui.Text("Vaela window layouts", TextKind.Title), 24, 14);
            Put(c, Ui.Text("Rectangles computed by WmLayout for a 1920 × 1080 work area with the default 8 px gap", TextKind.Muted), 24, 46);

            // Auto Tiling: one to five windows, then five after widening the first column twice.
            var area = new RECT(0, 0, 1920, 1080);
            Put(c, Ui.Text("Auto Tiling", TextKind.Heading), 24, 78);
            const double ts = 1.0 / 9;
            for (int k = 0; k < 6; k++)
            {
                int n = k < 5 ? k + 1 : 5;
                var tracks = new WmTracks();
                string caption = n == 1 ? "1 window" : n + " windows";
                if (k == 5)
                {
                    double w = WmLayout.Grid(area, 5, 8, tracks)[0].Width;
                    for (int step = 0; step < 2; step++) w = WmLayout.Grow(w, WmLayout.WidthStepDip, WmLayout.MinColumnDip, 1, 1);
                    WmLayout.GridResize(tracks, area, 8, 5, 0, w, double.NaN, 1);
                    caption = "5 windows, first column widened twice";
                }
                var rects = WmLayout.Grid(area, n, 8, tracks);
                double x = 24 + (k % 3) * 236, y = 106 + (k / 3) * 156;
                Screen(c, x, y, ts, area, null);
                for (int i = 0; i < n; i++)
                    Tile(c, x, y, ts, rects[i], (i + 1).ToString(), rects[i].Width + " × " + rects[i].Height, i == 0, 1);
                Put(c, Ui.Text(caption, TextKind.Small), x, y + area.Height * ts + 5);
            }

            // Scrollable on two monitors: columns that would show on the other monitor are parked.
            Put(c, Ui.Text("Scrollable on two displays", TextKind.Heading), 744, 78);
            const double ps = 1.0 / 16;
            double ox = 806, oy = 124;
            var a = area;
            var b = new RECT(1920, 0, 3840, 1080);
            var mons = new List<RECT> { a, b };
            var vs = new RECT(0, 0, 3840, 1080);
            Screen(c, ox, oy, ps, a, null);
            Screen(c, ox, oy, ps, b, null);
            var strip = WmLayout.Strip(a, 8, Enumerable.Repeat(WmLayout.StoredWidthDip(0, 1920), 4).ToList(), 1, -1, 0);
            for (int i = 0; i < strip.Length; i++)
            {
                if (WmLayout.MustPark(strip[i], mons, 0))
                {
                    Ghost(c, ox, oy, ps, strip[i], null, Theme.FaintBrush, 0.9);
                    var parked = WmLayout.Park(strip[i], mons, 0, vs, strip[i].Center.X >= a.Center.X);
                    Ghost(c, ox, oy, ps, parked, Theme.SurfacePressedBrush, Theme.AccentBrush, 0.75);
                }
                else Column(c, ox, oy, ps, strip[i], a, i == 1, null, null);
            }
            Frame(c, ox, oy, ps, a, "Display 1");
            Frame(c, ox, oy, ps, b, "Display 2");
            var note = Ui.Text("Columns that would show on display 2 (dashed) wait off screen below display 1 until they are scrolled to; past the outer edge of the desktop nothing needs to move.", TextKind.Small);
            note.Width = 330;
            Put(c, note, 744, oy + 2344 * ps + 10);

            // Scrollable: five windows with the default width, focus on the middle one.
            Put(c, Ui.Text("Scrollable", TextKind.Heading), 24, 414);
            const double ss = 1.0 / 6;
            var cols = WmLayout.Strip(area, 8, Enumerable.Repeat(WmLayout.StoredWidthDip(0, 1920), 5).ToList(), 2, -1, 0);
            double span = (cols[cols.Length - 1].Right - cols[0].Left) * ss;
            double sx = (1100 - span) / 2 - cols[0].Left * ss, sy = 446;
            Screen(c, sx, sy, ss, area, null);
            for (int i = 0; i < cols.Length; i++)
                Column(c, sx, sy, ss, cols[i], area, i == 2, (i + 1).ToString(), cols[i].Width + " × " + cols[i].Height);
            Frame(c, sx, sy, ss, area, "Monitor");
            Put(c,Ui.Text("Five windows at the default width (65 % of the work area). The focused column stays centred; the others continue off screen.", TextKind.Small), 24, sy + area.Height * ss + 8);
            return c;
        }

        static void Put(Canvas c, UIElement e, double x, double y)
        {
            Canvas.SetLeft(e, x);
            Canvas.SetTop(e, y);
            c.Children.Add(e);
        }

        static void Screen(Canvas c, double x0, double y0, double s, RECT r, string label)
        {
            var screen = new Rectangle
            {
                Width = r.Width * s, Height = r.Height * s, RadiusX = 6, RadiusY = 6,
                Fill = Theme.SurfaceBrush, Stroke = Theme.BorderBrush, StrokeThickness = 1
            };
            Put(c, screen, x0 + r.Left * s, y0 + r.Top * s);
            if (label != null) Put(c, Ui.Text(label, TextKind.Faint), x0 + r.Left * s + 2, y0 + r.Top * s - 18);
        }

        // A monitor's outline, drawn over the windows so its edges stay visible.
        static void Frame(Canvas c, double x0, double y0, double s, RECT r, string label)
        {
            var outline = new Rectangle
            {
                Width = r.Width * s + 4, Height = r.Height * s + 4, RadiusX = 7, RadiusY = 7,
                Fill = Theme.TransparentBrush, Stroke = Theme.MutedBrush, StrokeThickness = 1.5
            };
            Put(c, outline, x0 + r.Left * s - 2, y0 + r.Top * s - 2);
            if (label != null) Put(c, Ui.Text(label, TextKind.Faint), x0 + r.Left * s + 2, y0 + r.Top * s - 20);
        }

        // A window: its index and size, the focused one in the accent colour.
        static void Tile(Canvas c, double x0, double y0, double s, RECT r, string title, string size, bool focused, double opacity)
        {
            double w = Math.Max(1, r.Width * s), h = Math.Max(1, r.Height * s);
            var g = new Grid { Width = w, Height = h, Opacity = opacity };
            g.Children.Add(new Rectangle { RadiusX = 4, RadiusY = 4, Fill = Theme.SurfacePressedBrush });
            g.Children.Add(new Rectangle
            {
                RadiusX = 4, RadiusY = 4, StrokeThickness = 1,
                Fill = focused ? Theme.AccentSoftBrush : Theme.TransparentBrush,
                Stroke = focused ? Theme.AccentBrush : Theme.FaintBrush
            });
            if (title != null && w >= 18 && h >= 18)
            {
                var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                var t = Ui.Text(title, TextKind.Heading);
                t.TextWrapping = TextWrapping.NoWrap;
                t.HorizontalAlignment = HorizontalAlignment.Center;
                stack.Children.Add(t);
                if (size != null && w >= 64 && h >= 40)
                {
                    var sz = Ui.Text(size, TextKind.Small);
                    sz.TextWrapping = TextWrapping.NoWrap;
                    sz.HorizontalAlignment = HorizontalAlignment.Center;
                    if (focused) sz.Foreground = Theme.TextBrush;
                    stack.Children.Add(sz);
                }
                g.Children.Add(stack);
            }
            Put(c, g, x0 + r.Left * s, y0 + r.Top * s);
        }

        // A Scrollable column: faded where it is off the monitor, labelled where it shows.
        static void Column(Canvas c, double x0, double y0, double s, RECT r, RECT screen, bool focused, string title, string size)
        {
            var visible = r.Intersect(screen);
            if (visible.IsEmpty) { Tile(c, x0, y0, s, r, title, size, focused, 0.35); return; }
            if (!visible.Equals(r)) Tile(c, x0, y0, s, r, null, null, focused, 0.35);
            Tile(c, x0, y0, s, visible, title, visible.Equals(r) ? size : null, focused, 1);
        }

        // A dashed outline: where a parked column would show, or where it waits.
        static void Ghost(Canvas c, double x0, double y0, double s, RECT r, Brush fill, Brush stroke, double opacity)
        {
            var rect = new Rectangle
            {
                Width = Math.Max(1, r.Width * s), Height = Math.Max(1, r.Height * s), RadiusX = 3, RadiusY = 3,
                Fill = fill ?? Theme.TransparentBrush, Stroke = stroke, StrokeThickness = 1, Opacity = opacity,
                StrokeDashArray = new DoubleCollection(new double[] { 3, 2 })
            };
            Put(c, rect, x0 + r.Left * s, y0 + r.Top * s);
        }
    }
}
