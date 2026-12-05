// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;

namespace Vaela.Wm
{
    // The track sizes of one Auto Tiling grid (one workspace on one monitor), in physical pixels.
    // A null array means equal shares. Upstream keeps the same three hashes (columns, rows, lastRows).
    internal sealed class WmTracks
    {
        public double[] Columns, Rows, LastRow;
    }

    // The geometry of Vaela's layouts, with no Win32 calls: every input is an argument, so all of it
    // is covered by self-tests. Rectangles are physical pixels. Constants named *Dip are upstream's
    // logical pixels and are multiplied by the monitor's scale by the callers.
    internal static class WmLayout
    {
        public const double MinColumnDip = 120, MinRowDip = 100;     // plugin.cpp rememberResize / widen
        public const double WidthStepDip = 80, HeightStepDip = 60;   // widen / narrow, taller / shorter
        public const double DefaultWidthDip = 240, DefaultShare = 0.65; // storedWidth()
        public const int ParkMargin = 200;                           // parked columns stay this far off the desktop

        // ---- layout.h ------------------------------------------------------------------------

        // Layout::sizes: weights scaled to sum to total; weights of the wrong length mean equal shares.
        public static double[] Sizes(double[] weights, int count, double total)
        {
            if (count <= 0) return new double[0];
            double[] w;
            if (weights == null || weights.Length != count)
            {
                w = new double[count];
                for (int i = 0; i < count; i++) w[i] = 1;
            }
            else w = (double[])weights.Clone();
            double sum = 0;
            foreach (var x in w) sum += x;
            if (!(sum > 0) || double.IsInfinity(sum))
            {
                for (int i = 0; i < count; i++) w[i] = 1;
                sum = count;
            }
            for (int i = 0; i < count; i++) w[i] = total * w[i] / sum;
            return w;
        }

        // Layout::resize: the resized track keeps its requested size, the others share the rest
        // proportionally to their old sizes, and every track keeps at least minimum.
        public static double[] Resize(double[] tracks, int index, double requested, double minimum)
        {
            if (tracks == null) return null;
            var t = (double[])tracks.Clone();
            int n = t.Length;
            if (n < 2 || index < 0 || index >= n || double.IsNaN(requested)) return t;
            double total = 0;
            foreach (var x in t) total += x;
            minimum = Math.Min(minimum, total / n);
            requested = Clamp(requested, minimum, total - minimum * (n - 1));
            if (Math.Abs(requested - t[index]) < 0.5) return t;
            double remaining = total - requested, others = total - t[index];
            for (int i = 0; i < n; i++)
            {
                if (i == index) continue;
                // Upstream divides by the old size of the others; guard the degenerate case.
                double part = others > 0 ? t[i] / others : 1.0 / (n - 1);
                t[i] = minimum + (remaining - minimum * (n - 1)) * part;
            }
            t[index] = requested;
            return t;
        }

        // ---- Auto Tiling ---------------------------------------------------------------------

        public static int GridColumns(int n) { return n <= 0 ? 0 : (int)Math.Ceiling(Math.Sqrt(n)); }
        public static int GridRows(int n) { int c = GridColumns(n); return c == 0 ? 0 : (n + c - 1) / c; }

        // n windows in workspace order, row-major, cols = ceil(sqrt(n)), rows = ceil(n / cols). The gap
        // surrounds the grid and separates the tiles. An incomplete last row spreads its windows over
        // the whole width (its own track sizes, tracks.LastRow).
        public static RECT[] Grid(RECT area, int n, double gap, WmTracks tracks)
        {
            if (n <= 0) return new RECT[0];
            if (tracks == null) tracks = new WmTracks();
            int cols = GridColumns(n), rows = (n + cols - 1) / cols;
            var widths = Sizes(tracks.Columns, cols, area.Width - gap * (cols + 1));
            var heights = Sizes(tracks.Rows, rows, area.Height - gap * (rows + 1));
            int last = n - (rows - 1) * cols;
            var lastWidths = last < cols ? Sizes(tracks.LastRow, last, area.Width - gap * (last + 1)) : null;
            var xs = new double[cols];
            double total = gap;
            for (int i = 0; i < cols; i++) { xs[i] = total; total += widths[i] + gap; }
            var ys = new double[rows];
            double y = gap;
            for (int i = 0; i < rows; i++) { ys[i] = y; y += heights[i] + gap; }
            var result = new RECT[n];
            for (int i = 0; i < n; i++)
            {
                int c = i % cols, r = i / cols;
                double x = xs[c], width = widths[c];
                if (lastWidths != null && r == rows - 1)
                {
                    x = gap;
                    for (int k = 0; k < c; k++) x += lastWidths[k] + gap;
                    width = lastWidths[c];
                }
                result[i] = Box(area.Left + x, area.Top + ys[r], width, heights[r]);
            }
            return result;
        }

        // plugin.cpp rememberResize() for Auto Tiling: window index of n asks for width x height
        // (NaN leaves that axis alone). Its column (or its share of an incomplete last row) and its
        // row take the size; the neighbours share the moved boundary.
        public static void GridResize(WmTracks tracks, RECT area, double gap, int n, int index, double width, double height, double scale)
        {
            if (tracks == null || n <= 0 || index < 0 || index >= n) return;
            int nc = GridColumns(n), nr = (n + nc - 1) / nc;
            int last = n - (nr - 1) * nc;
            if (!double.IsNaN(width))
            {
                if (index / nc == nr - 1 && last < nc)
                    tracks.LastRow = Resize(Sizes(tracks.LastRow, last, area.Width - gap * (last + 1)), index % nc, width, MinColumnDip * scale);
                else
                    tracks.Columns = Resize(Sizes(tracks.Columns, nc, area.Width - gap * (nc + 1)), index % nc, width, MinColumnDip * scale);
            }
            if (!double.IsNaN(height))
                tracks.Rows = Resize(Sizes(tracks.Rows, nr, area.Height - gap * (nr + 1)), index / nc, height, MinRowDip * scale);
        }

        // ---- Scrollable ----------------------------------------------------------------------

        // One full-height column per window (widths in pixels), separated by the gap. The focused
        // column sits in the middle of the area. While the user drags the edge of column anchor, that
        // column stays where the user has it (its left edge at anchorLeft) and the others follow.
        public static RECT[] Strip(RECT area, double gap, IList<double> widths, int focus, int anchor, double anchorLeft)
        {
            int n = widths == null ? 0 : widths.Count;
            if (n == 0) return new RECT[0];
            var xs = new double[n];
            double total = gap;
            for (int i = 0; i < n; i++) { xs[i] = total; total += widths[i] + gap; }
            focus = Clamp(focus, 0, n - 1);
            double offset = xs[focus] - (area.Width - widths[focus]) / 2;
            if (anchor >= 0 && anchor < n) offset = area.Left + xs[anchor] - anchorLeft;
            double height = area.Height - 2 * gap;
            var result = new RECT[n];
            for (int i = 0; i < n; i++) result[i] = Box(area.Left + xs[i] - offset, area.Top + gap, widths[i], height);
            return result;
        }

        // storedWidth(): an application's remembered share of the area width, clamped to
        // [120, 2 x area]; without one, 65 % of the area but at least 240. In DIPs.
        public static double StoredWidthDip(double share, double areaDip)
        {
            if (share > 0 && !double.IsInfinity(share)) return ClampColumnDip(share * areaDip, areaDip);
            return Math.Max(DefaultWidthDip, areaDip * DefaultShare);
        }

        // A column width the user asked for, clamped like rememberResize() does: [120, 2 x area].
        public static double ClampColumnDip(double widthDip, double areaDip)
        {
            return Clamp(widthDip, MinColumnDip, Math.Max(MinColumnDip, areaDip * 2));
        }

        // Windows cannot be clipped to a monitor the way upstream's vaelaclip effect does, so a column
        // that would show on ANOTHER monitor is parked off the desktop. So is a column that would not
        // show on its own monitor at all: parked, it is recorded (wm-parked.json), so exit, pause, a
        // crash or the next start bring it back on screen. A column that still shows on its own
        // monitor and only reaches past the outer edge of the whole desktop stays where it is.
        public static bool MustPark(RECT column, IList<RECT> monitors, int home)
        {
            if (monitors == null) return false;
            for (int i = 0; i < monitors.Count; i++)
                if (i != home && monitors[i].Intersects(column)) return true;
            return home >= 0 && home < monitors.Count && !monitors[home].Intersects(column);
        }

        // Where a parked column waits: fully outside the virtual screen, and placed so that its own
        // monitor is still the nearest one (so per-monitor-DPI apps are not rescaled while parked).
        // Columns right of the monitor's middle prefer the right side, others the left.
        public static RECT Park(RECT column, IList<RECT> monitors, int home, RECT virtualScreen, bool right)
        {
            int w = Math.Max(1, column.Width), h = Math.Max(1, column.Height);
            var homeRect = monitors != null && home >= 0 && home < monitors.Count ? monitors[home] : virtualScreen;
            int cx = homeRect.Left + (homeRect.Width - w) / 2;
            var r = RECT.FromXYWH(virtualScreen.Right + ParkMargin, column.Top, w, h);
            var l = RECT.FromXYWH(virtualScreen.Left - ParkMargin - w, column.Top, w, h);
            var below = RECT.FromXYWH(cx, virtualScreen.Bottom + ParkMargin, w, h);
            var above = RECT.FromXYWH(cx, virtualScreen.Top - ParkMargin - h, w, h);
            var order = right ? new[] { r, below, above, l } : new[] { l, below, above, r };
            if (monitors != null && home >= 0 && home < monitors.Count)
                foreach (var c in order) if (Nearest(c, monitors) == home) return c;
            return order[0];
        }

        // The monitor strictly nearest to r (squared pixel distance between the rectangles), or -1
        // when two are equally near.
        public static int Nearest(RECT r, IList<RECT> monitors)
        {
            int best = -1;
            long bestDistance = long.MaxValue;
            bool tie = false;
            for (int i = 0; i < monitors.Count; i++)
            {
                var m = monitors[i];
                long dx = Math.Max(0, Math.Max(m.Left - r.Right + 1, r.Left - m.Right + 1));
                long dy = Math.Max(0, Math.Max(m.Top - r.Bottom + 1, r.Top - m.Bottom + 1));
                if (r.Intersects(m)) { dx = 0; dy = 0; }
                long d = dx * dx + dy * dy;
                if (d < bestDistance) { bestDistance = d; best = i; tie = false; }
                else if (d == bestDistance) tie = true;
            }
            return tie ? -1 : best;
        }

        // ---- Focus and column order ----------------------------------------------------------

        // focus-next / focus-previous: the next index from index. From outside the list (-1) the
        // first window is next and the last one previous. The Scrollable strip stops at its ends;
        // the other layouts wrap around.
        public static int Step(int count, int index, int delta, bool clamp)
        {
            if (count <= 0) return -1;
            if (index < 0 || index >= count) return delta >= 0 ? 0 : count - 1;
            int next = index + delta;
            return clamp ? Clamp(next, 0, count - 1) : ((next % count) + count) % count;
        }

        // previous / next / send-*: workspace indices wrap around.
        public static int Wrap(int index, int count)
        {
            if (count <= 0) return 0;
            return ((index % count) + count) % count;
        }

        // column-left / column-right: the neighbour to swap with, or -1 at the ends.
        public static int Neighbour(int count, int index, int delta)
        {
            if (index < 0 || index >= count) return -1;
            int n = index + delta;
            return n >= 0 && n < count ? n : -1;
        }

        // Float windows have no layout order: left to right, then top to bottom.
        public static List<int> SpatialOrder(IList<RECT> rects)
        {
            var idx = Enumerable.Range(0, rects.Count).ToList();
            return idx.OrderBy(i => rects[i].Left).ThenBy(i => rects[i].Top).ThenBy(i => i).ToList();
        }

        // The tile containing the point, other than exclude, or -1.
        public static int TileAt(IList<RECT> rects, int x, int y, int exclude)
        {
            for (int i = 0; i < rects.Count; i++)
                if (i != exclude && rects[i].Contains(x, y)) return i;
            return -1;
        }

        // ---- Resizing ------------------------------------------------------------------------

        // widen / narrow / taller / shorter: size plus or minus a step, never below the minimum.
        public static double Grow(double size, double stepDip, double minDip, double scale, int direction)
        {
            return Math.Max(minDip * scale, size + direction * stepDip * scale);
        }

        // An untiled window grows up to its monitor's width or height inside the gaps, and moves back
        // onto the monitor if growing pushed it past an edge (plugin.cpp, Float branch of action()).
        public static RECT FitInside(RECT r, double width, double height, RECT area, double gap)
        {
            double il = area.Left + gap, it = area.Top + gap, ir = area.Right - gap, ib = area.Bottom - gap;
            double w = Math.Max(1, Math.Min(width, ir - il)), h = Math.Max(1, Math.Min(height, ib - it));
            double x = r.Left, y = r.Top;
            if (x + w > ir) x = ir - w;
            if (y + h > ib) y = ib - h;
            if (x < il) x = il;
            if (y < it) y = it;
            return Box(x, y, w, h);
        }

        // A tiled window that ends up on a monitor Vaela does not cover gets its old size back; if
        // that old rectangle lies elsewhere, it is centred where the window is now (it was dropped there).
        public static RECT RestoreOnUncovered(RECT saved, RECT monitor, RECT current)
        {
            var c = saved.Center;
            if (monitor.Contains(c.X, c.Y)) return saved;
            var now = current.Center;
            return RECT.FromXYWH(now.X - saved.Width / 2, now.Y - saved.Height / 2, saved.Width, saved.Height);
        }

        // A window brought back from a parked position: its float rectangle when that is on a monitor,
        // otherwise its size (at most the work area) centred in its monitor's work area.
        public static RECT Rescue(RECT? floatRect, RECT size, RECT workArea, IList<RECT> monitors)
        {
            if (floatRect.HasValue && monitors != null && monitors.Any(m => m.Intersects(floatRect.Value))) return floatRect.Value;
            int w = Math.Min(Math.Max(size.Width, 200), workArea.Width), h = Math.Min(Math.Max(size.Height, 150), workArea.Height);
            return RECT.FromXYWH(workArea.Left + (workArea.Width - w) / 2, workArea.Top + (workArea.Height - h) / 2, w, h);
        }

        // WINDOWPLACEMENT keeps a top-level window's restore rectangle in workspace coordinates,
        // which are relative to the work area of the window's monitor (a taskbar at the top or on
        // the left shifts them); a tool window's are screen coordinates.
        public static RECT ToWorkspace(RECT screen, RECT monitor, RECT workArea, bool toolWindow)
        {
            if (toolWindow) return screen;
            int dx = workArea.Left - monitor.Left, dy = workArea.Top - monitor.Top;
            return new RECT(screen.Left - dx, screen.Top - dy, screen.Right - dx, screen.Bottom - dy);
        }

        public static RECT FromWorkspace(RECT workspace, RECT monitor, RECT workArea, bool toolWindow)
        {
            if (toolWindow) return workspace;
            int dx = workArea.Left - monitor.Left, dy = workArea.Top - monitor.Top;
            return new RECT(workspace.Left + dx, workspace.Top + dy, workspace.Right + dx, workspace.Bottom + dy);
        }

        // ---- Helpers -------------------------------------------------------------------------

        // Rounds both edges the same way (half up), so neighbours keep exact integer gaps.
        public static RECT Box(double x, double y, double w, double h)
        {
            return new RECT(R(x), R(y), R(x + w), R(y + h));
        }

        static int R(double v) { return (int)Math.Floor(v + 0.5); }

        public static bool Near(RECT a, RECT b, int tolerance)
        {
            return Math.Abs(a.Left - b.Left) <= tolerance && Math.Abs(a.Top - b.Top) <= tolerance &&
                   Math.Abs(a.Right - b.Right) <= tolerance && Math.Abs(a.Bottom - b.Bottom) <= tolerance;
        }

        public static double Clamp(double v, double lo, double hi) { return v < lo ? lo : v > hi ? hi : v; }
        public static int Clamp(int v, int lo, int hi) { return v < lo ? lo : v > hi ? hi : v; }
    }
}
