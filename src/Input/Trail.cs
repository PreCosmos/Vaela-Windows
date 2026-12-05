// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Vaela.Input
{
    // The stroke's points: written by the hook thread, read by the UI thread. The lock is only
    // ever held to append or copy points.
    sealed class InputTrailBuffer
    {
        public const int MaxPoints = 4096;
        readonly object gate = new object();
        readonly List<POINT> points = new List<POINT>();
        int generation;

        public int Generation { get { lock (gate) return generation; } }

        // A new stroke starting at (x, y). Returns its generation.
        public int Begin(int x, int y)
        {
            lock (gate)
            {
                generation++;
                points.Clear();
                points.Add(new POINT(x, y));
                return generation;
            }
        }

        public void Add(int x, int y)
        {
            lock (gate)
            {
                if (points.Count == 0 || points.Count >= MaxPoints) return;
                var last = points[points.Count - 1];
                if (last.X == x && last.Y == y) return;
                points.Add(new POINT(x, y));
            }
        }

        // Copies stroke gen's points from index `from` on into `into`. Returns how many points the
        // stroke has now, or -1 if a newer stroke has begun.
        public int CopySince(int gen, int from, List<POINT> into)
        {
            lock (gate)
            {
                if (gen != generation) return -1;
                for (int i = Math.Max(0, from); i < points.Count; i++) into.Add(points[i]);
                return points.Count;
            }
        }
    }

    // The gesture trail (Settings: show the stroke while drawing a gesture; off by default): the
    // stroke as a coral line on a click-through overlay covering the stroke's monitor, redrawn at
    // most ~60 times a second and fading out after the release. UI thread.
    sealed class InputTrail
    {
        public const double LineWidth = 4;     // DIP
        public const double GlowWidth = 12;

        readonly InputTrailBuffer buffer;
        readonly List<POINT> scratch = new List<POINT>();
        OverlayWindow window;
        FrameworkElement content;
        Polyline glow, line;
        DispatcherTimer timer;
        MonitorInfo monitor;
        Matrix fromDevice = Matrix.Identity;
        int gen = -1, consumed;

        public InputTrail(InputTrailBuffer buffer) { this.buffer = buffer; }

        // The overlay's visual tree (shared with the preview).
        public static Canvas CreateVisual(out Polyline glow, out Polyline line)
        {
            var canvas = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
            glow = Stroke(Theme.AccentSoftBrush, GlowWidth);
            line = Stroke(Theme.AccentBrush, LineWidth);
            canvas.Children.Add(glow);
            canvas.Children.Add(line);
            return canvas;
        }

        static Polyline Stroke(Brush brush, double width)
        {
            return new Polyline
            {
                Stroke = brush, StrokeThickness = width, StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Points = new PointCollection(), IsHitTestVisible = false
            };
        }

        void EnsureWindow()
        {
            if (window != null) return;
            content = CreateVisual(out glow, out line);
            // KeepOpen: another program's WM_CLOSE (taskkill without /f, a "close all windows" tool)
            // is refused; Close() below turns it off first.
            var w = new OverlayWindow { Title = "Vaela gesture trail", ClickThrough = true, KeepOpen = true, Content = content };
            w.DpiChanged += delegate
            {
                Services.Safe(delegate { if (window == w && w.IsVisible && monitor != null) { w.ShowAt(monitor.Bounds); UpdateTransform(); } }, "Trail DPI");
            };
            // Should it close anyway (a closed window cannot be shown again), the next stroke makes
            // a new one.
            w.Closed += delegate
            {
                Services.Safe(delegate
                {
                    if (window != w) return;
                    window = null;
                    gen = -1;
                    if (timer != null) timer.Stop();
                }, "Trail closed");
            };
            window = w;
            if (timer == null)
            {
                timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
                timer.Tick += delegate { Services.Safe(Pull, "Trail tick"); };
            }
        }

        void UpdateTransform()
        {
            fromDevice = Matrix.Identity;
            var source = PresentationSource.FromVisual(window);
            if (source != null && source.CompositionTarget != null) fromDevice = source.CompositionTarget.TransformFromDevice;
            else if (monitor != null && monitor.Scale > 0) fromDevice = new Matrix(1 / monitor.Scale, 0, 0, 1 / monitor.Scale, 0, 0);
        }

        // A stroke began (hook thread: buffer.Begin returned g).
        public void Begin(int g)
        {
            scratch.Clear();
            int n = buffer.CopySince(g, 0, scratch);
            if (n < 0 || scratch.Count == 0) return;
            EnsureWindow();
            gen = g;
            consumed = n;
            monitor = Monitors.FromPoint(scratch[0].X, scratch[0].Y);
            if (monitor == null) return;
            content.BeginAnimation(UIElement.OpacityProperty, null);
            content.Opacity = 1;
            glow.Points = new PointCollection();
            line.Points = new PointCollection();
            window.ShowAt(monitor.Bounds);
            window.ShowAt(monitor.Bounds);   // again, after a DPI change on the way there
            UpdateTransform();
            Append(scratch);
            timer.Start();
        }

        void Pull()
        {
            if (gen < 0) { timer.Stop(); return; }
            scratch.Clear();
            int n = buffer.CopySince(gen, consumed, scratch);
            if (n < 0) { timer.Stop(); return; }
            consumed = n;
            Append(scratch);
        }

        void Append(List<POINT> points)
        {
            if (points.Count == 0 || monitor == null) return;
            var b = monitor.Bounds;
            foreach (var p in points)
            {
                var d = fromDevice.Transform(new Point(p.X - b.Left, p.Y - b.Top));
                glow.Points.Add(d);
                line.Points.Add(d);
            }
        }

        // The stroke ended: fade out over ~200 ms, or vanish at once.
        public void End(int g, bool fade)
        {
            if (window == null || g != gen) return;
            Pull();
            timer.Stop();
            if (!fade) { HideNow(); return; }
            int ending = gen;
            var anim = new DoubleAnimation(1, 0, Theme.Normal) { FillBehavior = FillBehavior.HoldEnd };
            anim.Completed += delegate { Services.Safe(delegate { if (gen == ending) HideNow(); }, "Trail fade"); };
            content.BeginAnimation(UIElement.OpacityProperty, anim);
        }

        void HideNow()
        {
            gen = -1;
            if (timer != null) timer.Stop();
            if (window == null) return;
            window.Hide();
            content.BeginAnimation(UIElement.OpacityProperty, null);
            content.Opacity = 1;
            glow.Points = new PointCollection();
            line.Points = new PointCollection();
        }

        public void Close()
        {
            gen = -1;
            if (timer != null) timer.Stop();
            if (window != null) { try { window.KeepOpen = false; window.Close(); } catch (Exception e) { Log.Error("Input: closing the trail", e); } }
            window = null;
        }
    }

    static class InputTrailPreviews
    {
        // A "↓ →" stroke (close the window) as the trail overlay draws it, mid-gesture.
        [VaelaPreview("input-trail", 480, 300, Backdrop = true)]
        public static FrameworkElement Trail()
        {
            Polyline glow, line;
            var canvas = InputTrail.CreateVisual(out glow, out line);
            foreach (var p in SampleStroke())
            {
                glow.Points.Add(p);
                line.Points.Add(p);
            }
            return canvas;
        }

        // A hand-drawn down-then-right stroke with a rounded corner and a little wobble.
        public static List<Point> SampleStroke()
        {
            var list = new List<Point>();
            for (int i = 0; i <= 40; i++)
            {
                double t = i / 40.0;
                list.Add(new Point(140 + 6 * Math.Sin(t * 3.1) + 3 * t, 52 + 150 * t));
            }
            for (int i = 1; i <= 12; i++)
            {
                double a = i / 12.0 * Math.PI / 2;
                list.Add(new Point(143 + 28 - 28 * Math.Cos(a), 202 + 28 * Math.Sin(a)));
            }
            for (int i = 1; i <= 40; i++)
            {
                double t = i / 40.0;
                list.Add(new Point(171 + 190 * t, 230 - 5 * Math.Sin(t * 2.6) - 4 * t));
            }
            return list;
        }
    }
}
