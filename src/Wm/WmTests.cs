// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;

namespace Vaela.Wm
{
    // Self-tests of the layout engine and the workspace model. Pure: no hooks, no windows, no
    // Win32 calls that change anything (the model runs on made-up window handles).
    internal static class WmTests
    {
        static readonly RECT Hd = new RECT(0, 0, 1920, 1080);

        static IntPtr H(int n) { return new IntPtr(n); }

        static void Same<T>(IEnumerable<T> expected, IEnumerable<T> actual, string what)
        {
            var e = expected.ToList();
            var a = actual.ToList();
            Check.That(e.SequenceEqual(a), what + ": expected [" + string.Join(", ", e) + "] but got [" + string.Join(", ", a) + "]");
        }

        static List<double> Widths(int n, double w)
        {
            var list = new List<double>();
            for (int i = 0; i < n; i++) list.Add(w);
            return list;
        }

        // ---- layout.h --------------------------------------------------------------------------

        [VaelaTest]
        public static void TrackSizes()
        {
            Same(new double[] { 100, 100, 100 }, WmLayout.Sizes(null, 3, 300), "equal shares");
            Same(new double[] { 100, 300 }, WmLayout.Sizes(new double[] { 1, 3 }, 2, 400), "weights");
            Same(new double[] { 100, 100, 100 }, WmLayout.Sizes(new double[] { 1, 3 }, 3, 300), "weights of another grid are ignored");
            Same(new double[] { 50, 50 }, WmLayout.Sizes(new double[] { 0, 0 }, 2, 100), "zero weights");
            Check.Equal(0, WmLayout.Sizes(null, 0, 100).Length, "no tracks");
        }

        [VaelaTest]
        public static void TrackResize()
        {
            var t = new double[] { 400, 400, 400 };
            Same(new double[] { 600, 300, 300 }, WmLayout.Resize(t, 0, 600, 100), "the others share the rest");
            Same(new double[] { 400, 400, 400 }, t, "input untouched");
            Same(new double[] { 400, 470, 330 }, WmLayout.Resize(new double[] { 200, 600, 400 }, 0, 400, 50), "in proportion to their sizes");
            Same(new double[] { 1000, 100, 100 }, WmLayout.Resize(t, 0, 1150, 100), "the others keep their minimum");
            Same(new double[] { 100, 550, 550 }, WmLayout.Resize(t, 0, 10, 100), "the track keeps its minimum");
            Same(t, WmLayout.Resize(t, 1, 400.3, 100), "less than half a pixel changes nothing");
            Same(new double[] { 500 }, WmLayout.Resize(new double[] { 500 }, 0, 300, 100), "a single track keeps the whole size");
            Same(t, WmLayout.Resize(t, 0, double.NaN, 100), "NaN changes nothing");
            Same(t, WmLayout.Resize(t, 5, 300, 100), "index out of range");
            var r = WmLayout.Resize(new double[] { 300, 300, 300, 300 }, 2, 700, 120);
            Check.Near(1200, r.Sum(), 1e-9, "total kept");
        }

        // ---- Auto Tiling -----------------------------------------------------------------------

        [VaelaTest]
        public static void GridShapes()
        {
            var expected = new[] { new[] { 1, 1 }, new[] { 2, 1 }, new[] { 2, 2 }, new[] { 2, 2 }, new[] { 3, 2 },
                                   new[] { 3, 2 }, new[] { 3, 3 }, new[] { 3, 3 }, new[] { 3, 3 }, new[] { 4, 3 } };
            for (int n = 1; n <= 10; n++)
            {
                Check.Equal(expected[n - 1][0], WmLayout.GridColumns(n), "columns for " + n);
                Check.Equal(expected[n - 1][1], WmLayout.GridRows(n), "rows for " + n);
            }
            Check.Equal(0, WmLayout.Grid(Hd, 0, 8, null).Length, "no windows");
        }

        [VaelaTest]
        public static void GridOneToTen()
        {
            for (int n = 1; n <= 10; n++)
            {
                var r = WmLayout.Grid(Hd, n, 8, null);
                Check.Equal(n, r.Length, "tiles for " + n);
                int cols = WmLayout.GridColumns(n), rows = WmLayout.GridRows(n);
                for (int i = 0; i < n; i++)
                {
                    Check.That(r[i].Left >= 8 && r[i].Top >= 8 && r[i].Right <= 1912 && r[i].Bottom <= 1072, n + " windows: tile " + i + " " + r[i] + " inside the gap");
                    Check.That(r[i].Width > 0 && r[i].Height > 0, n + " windows: tile " + i + " has a size");
                    for (int j = i + 1; j < n; j++) Check.That(!r[i].Intersects(r[j]), n + " windows: tiles " + i + " and " + j + " overlap");
                }
                for (int row = 0; row < rows; row++)
                {
                    int first = row * cols, last = Math.Min(n, first + cols) - 1;
                    Check.Equal(8, r[first].Left, n + " windows, row " + row + ": left edge");
                    Check.Equal(1912, r[last].Right, n + " windows, row " + row + ": spans the full width");
                    for (int i = first + 1; i <= last; i++)
                    {
                        Check.Equal(8, r[i].Left - r[i - 1].Right, n + " windows, row " + row + ": gap before tile " + i);
                        Check.Equal(r[first].Top, r[i].Top, n + " windows, row " + row + ": aligned tops");
                        Check.Equal(r[first].Bottom, r[i].Bottom, n + " windows, row " + row + ": aligned bottoms");
                        Check.That(Math.Abs(r[i].Width - r[first].Width) <= 1, n + " windows, row " + row + ": equal widths");
                    }
                    if (row > 0) Check.Equal(8, r[first].Top - r[first - cols].Bottom, n + " windows: gap above row " + row);
                }
                Check.Equal(8, r[0].Top, n + " windows: top edge");
                Check.Equal(1072, r[n - 1].Bottom, n + " windows: bottom edge");
            }
        }

        [VaelaTest]
        public static void GridExactRectangles()
        {
            var one = WmLayout.Grid(Hd, 1, 8, null);
            Check.Equal(new RECT(8, 8, 1912, 1072), one[0], "one window");
            var two = WmLayout.Grid(Hd, 2, 8, null);
            Check.Equal(new RECT(8, 8, 956, 1072), two[0], "two windows, left");
            Check.Equal(new RECT(964, 8, 1912, 1072), two[1], "two windows, right");
            var three = WmLayout.Grid(Hd, 3, 8, null);
            Check.Equal(new RECT(8, 8, 956, 536), three[0], "three windows, a");
            Check.Equal(new RECT(964, 8, 1912, 536), three[1], "three windows, b");
            Check.Equal(new RECT(8, 544, 1912, 1072), three[2], "three windows, c spreads over the last row");
            var five = WmLayout.Grid(Hd, 5, 8, null);
            Check.Equal(new RECT(8, 8, 637, 536), five[0], "five windows, 1");
            Check.Equal(new RECT(645, 8, 1275, 536), five[1], "five windows, 2");
            Check.Equal(new RECT(1283, 8, 1912, 536), five[2], "five windows, 3");
            Check.Equal(new RECT(8, 544, 956, 1072), five[3], "five windows, 4 (last row: two halves)");
            Check.Equal(new RECT(964, 544, 1912, 1072), five[4], "five windows, 5");
            var gapless = WmLayout.Grid(Hd, 2, 0, null);
            Check.Equal(new RECT(0, 0, 960, 1080), gapless[0], "no gap");
            var offset = WmLayout.Grid(new RECT(1920, 40, 3840, 1080), 1, 12, null);
            Check.Equal(new RECT(1932, 52, 3828, 1068), offset[0], "a second monitor with its taskbar at the top, gap 12");
        }

        // tests/windows.cpp: 1280 x 800, gap 8, three windows a, b, c.
        [VaelaTest]
        public static void UpstreamTilingScenario()
        {
            var area = new RECT(0, 0, 1280, 800);
            var t = new WmTracks();
            var r = WmLayout.Grid(area, 3, 8, t);
            Check.Equal(628, r[0].Width, "a");
            Check.Equal(628, r[1].Width, "b");
            Check.Equal(1264, r[2].Width, "c spans the last row");
            Check.Equal(388, r[0].Height, "row height");
            double wider = WmLayout.Grow(r[0].Width, WmLayout.WidthStepDip, WmLayout.MinColumnDip, 1, 1);
            WmLayout.GridResize(t, area, 8, 3, 0, wider, double.NaN, 1);
            Same(new double[] { 708, 548 }, t.Columns, "widen a");
            double taller = WmLayout.Grow(r[0].Height, WmLayout.HeightStepDip, WmLayout.MinRowDip, 1, 1);
            WmLayout.GridResize(t, area, 8, 3, 0, double.NaN, taller, 1);
            Same(new double[] { 448, 328 }, t.Rows, "taller a");
            r = WmLayout.Grid(area, 3, 8, t);
            Check.Equal(new RECT(8, 8, 716, 456), r[0], "a after widen and taller");
            Check.Equal(new RECT(724, 8, 1272, 456), r[1], "b shares the boundary");
            Check.Equal(new RECT(8, 464, 1272, 792), r[2], "c");
            Check.Equal(8, r[1].Left - r[0].Right, "column gap");
            Check.Equal(8, r[2].Top - r[0].Bottom, "row gap");
            // Scrollable: 65 % of the area, then narrow.
            double c = WmLayout.StoredWidthDip(0, 1280);
            Check.Near(832, c, 1e-9, "default column width");
            Check.Near(752, WmLayout.ClampColumnDip(WmLayout.Grow(c, WmLayout.WidthStepDip, WmLayout.MinColumnDip, 1, -1), 1280), 1e-9, "narrow c");
            var strip = WmLayout.Strip(area, 8, Widths(3, 832), 2, -1, 0);
            Check.Equal(new RECT(224, 8, 1056, 792), strip[2], "c centred");
            Check.Equal(8, strip[2].Left - strip[1].Right, "gap between columns");
        }

        [VaelaTest]
        public static void GridResizeLastRowAndMinimums()
        {
            var area = new RECT(0, 0, 1280, 800);
            var t = new WmTracks();
            WmLayout.GridResize(t, area, 8, 3, 2, 900, double.NaN, 1);
            Check.Equal(1264, WmLayout.Grid(area, 3, 8, t)[2].Width, "a window alone in the last row keeps the full width");
            Check.That(t.Columns == null, "the full rows are untouched");
            t = new WmTracks();
            WmLayout.GridResize(t, area, 8, 5, 3, 700, double.NaN, 1);
            Same(new double[] { 700, 556 }, t.LastRow, "last row tracks");
            var r = WmLayout.Grid(area, 5, 8, t);
            Check.Equal(new RECT(8, r[3].Top, 708, r[3].Bottom), r[3], "4 in the last row");
            Check.Equal(new RECT(716, r[4].Top, 1272, r[4].Bottom), r[4], "5 takes the rest");
            Check.Equal(416, r[0].Width, "the first row keeps equal columns");
            t = new WmTracks();
            WmLayout.GridResize(t, area, 8, 2, 0, 50, double.NaN, 1.5);
            Same(new double[] { 180, 1076 }, t.Columns, "minimum width 120 x scale");
            t = new WmTracks();
            WmLayout.GridResize(t, area, 8, 4, 0, double.NaN, 20, 1);
            Same(new double[] { 100, 676 }, t.Rows, "minimum height 100");
            // Tracks of a grid with another number of rows fall back to equal shares (layout.h sizes()).
            var seven = WmLayout.Grid(area, 7, 8, t);
            Check.That(Math.Abs(seven[0].Height - seven[3].Height) <= 1, "three rows: equal heights again");
            Check.Equal(100, WmLayout.Grid(area, 4, 8, t)[0].Height, "two rows: the remembered heights");
        }

        // ---- Scrollable ------------------------------------------------------------------------

        [VaelaTest]
        public static void ScrollableWidths()
        {
            Check.Near(1248, WmLayout.StoredWidthDip(0, 1920), 1e-9, "65 % default");
            Check.Near(240, WmLayout.StoredWidthDip(0, 300), 1e-9, "at least 240");
            Check.Near(960, WmLayout.StoredWidthDip(0.5, 1920), 1e-9, "remembered share");
            Check.Near(120, WmLayout.StoredWidthDip(0.01, 1920), 1e-9, "at least 120");
            Check.Near(3840, WmLayout.StoredWidthDip(3, 1920), 1e-9, "at most twice the area");
            Check.Near(1248, WmLayout.StoredWidthDip(double.NaN, 1920), 1e-9, "NaN share");
            Check.Near(1248, WmLayout.StoredWidthDip(-0.5, 1920), 1e-9, "negative share");
            Check.Near(120, WmLayout.ClampColumnDip(100, 1920), 1e-9, "clamp low");
            Check.Near(3840, WmLayout.ClampColumnDip(5000, 1920), 1e-9, "clamp high");
            Check.Near(500, WmLayout.ClampColumnDip(500, 1920), 1e-9, "in range");
            Check.Near(120, WmLayout.ClampColumnDip(500, 40), 1e-9, "tiny area");
        }

        [VaelaTest]
        public static void ScrollableCentring()
        {
            var r = WmLayout.Strip(Hd, 8, Widths(5, 1248), 2, -1, 0);
            Check.Equal(new RECT(336, 8, 1584, 1072), r[2], "focused column centred");
            Check.Equal(new RECT(-920, 8, 328, 1072), r[1], "left neighbour");
            Check.Equal(new RECT(1592, 8, 2840, 1072), r[3], "right neighbour");
            Check.Equal(-2176, r[0].Left, "first column");
            Check.Equal(4096, r[4].Right, "last column");
            for (int i = 1; i < 5; i++) Check.Equal(8, r[i].Left - r[i - 1].Right, "gap before column " + i);
            Check.Equal(336, WmLayout.Strip(Hd, 8, Widths(5, 1248), 0, -1, 0)[0].Left, "the first column centred too");
            Check.Equal(336, WmLayout.Strip(Hd, 8, Widths(5, 1248), 9, -1, 0)[4].Left, "focus clamped to the last column");
            var mixed = WmLayout.Strip(Hd, 8, new List<double> { 500, 800, 300 }, 1, -1, 0);
            Check.Equal(new RECT(52, 8, 552, 1072), mixed[0], "mixed widths, 1");
            Check.Equal(new RECT(560, 8, 1360, 1072), mixed[1], "mixed widths, 2 centred");
            Check.Equal(new RECT(1368, 8, 1668, 1072), mixed[2], "mixed widths, 3");
            var anchored = WmLayout.Strip(Hd, 8, Widths(5, 1248), 2, 1, 100);
            Check.Equal(100, anchored[1].Left, "the column being resized stays where the user has it");
            Check.Equal(1356, anchored[2].Left, "the others follow it");
            var second = WmLayout.Strip(new RECT(1920, 40, 3840, 1080), 8, Widths(5, 1248), 2, -1, 0);
            Check.Equal(new RECT(2256, 48, 3504, 1072), second[2], "on a second monitor below a top taskbar");
            Check.Equal(0, WmLayout.Strip(Hd, 8, new List<double>(), 0, -1, 0).Length, "no columns");
        }

        [VaelaTest]
        public static void ParkingOneMonitor()
        {
            // Columns that still show on the monitor stay; ones wholly off it are parked (and so
            // recorded, and brought back on exit, pause, a crash or the next start).
            var mons = new List<RECT> { Hd };
            var vs = Hd;
            var r = WmLayout.Strip(Hd, 8, Widths(5, 1248), 2, -1, 0);
            Same(new[] { true, false, false, false, true }, r.Select(x => WmLayout.MustPark(x, mons, 0)), "parked columns");
            Check.That(!WmLayout.MustPark(new RECT(1910, 8, 3158, 1072), mons, 0), "ten pixels on screen still show");
            Check.That(WmLayout.MustPark(new RECT(1920, 8, 3168, 1072), mons, 0), "touching the edge from outside does not");
            var right = WmLayout.Park(r[4], mons, 0, vs, r[4].Center.X >= Hd.Center.X);
            Check.Equal(new RECT(2120, 8, 3368, 1072), right, "the right one waits right of the desktop");
            var left = WmLayout.Park(r[0], mons, 0, vs, r[0].Center.X >= Hd.Center.X);
            Check.Equal(new RECT(-1448, 8, -200, 1072), left, "the left one left of it");
            Check.That(!vs.Intersects(right) && !vs.Intersects(left), "both fully off the desktop");
            Check.That(!WmLayout.MustPark(r[1], null, 0), "no monitors: nothing to compare with");
        }

        [VaelaTest]
        public static void ParkingTwoMonitors()
        {
            var a = Hd;
            var b = new RECT(1920, 0, 3840, 1080);
            var mons = new List<RECT> { a, b };
            var vs = new RECT(0, 0, 3840, 1080);
            var r = WmLayout.Strip(a, 8, Widths(4, 1248), 1, -1, 0);
            Same(new[] { -920, 336, 1592, 2848 }, r.Select(x => x.Left), "column positions");
            Check.That(!WmLayout.MustPark(r[0], mons, 0), "crossing the outer edge of the desktop is fine");
            Check.That(!WmLayout.MustPark(r[1], mons, 0), "the focused column");
            Check.That(WmLayout.MustPark(r[2], mons, 0), "a column reaching into the other monitor");
            Check.That(WmLayout.MustPark(r[3], mons, 0), "a column on the other monitor");
            var p = WmLayout.Park(r[2], mons, 0, vs, true);
            Check.Equal(new RECT(336, 1280, 1584, 2344), p, "parked below its own monitor, centred");
            Check.That(!vs.Intersects(p), "fully outside the desktop");
            Check.Equal(0, WmLayout.Nearest(p, mons), "its own monitor stays the nearest");
            // The same strip on the right-hand monitor parks its left neighbour below that monitor.
            var rb = WmLayout.Strip(b, 8, Widths(4, 1248), 1, -1, 0);
            Check.That(WmLayout.MustPark(rb[0], mons, 1), "reaches into the left monitor");
            Check.That(!WmLayout.MustPark(rb[2], mons, 1), "past the right edge of the desktop, still showing");
            Check.That(WmLayout.MustPark(rb[3], mons, 1), "wholly off the desktop: parked, so it is recorded");
            var pb = WmLayout.Park(rb[0], mons, 1, vs, rb[0].Center.X >= b.Center.X);
            Check.Equal(new RECT(2256, 1280, 3504, 2344), pb, "parked below the right-hand monitor");
            Check.Equal(1, WmLayout.Nearest(pb, mons), "nearest to its own monitor");
            var p3 = WmLayout.Park(rb[3], mons, 1, vs, rb[3].Center.X >= b.Center.X);
            Check.Equal(new RECT(4040, 8, 5288, 1072), p3, "right of the desktop");
            Check.Equal(1, WmLayout.Nearest(p3, mons), "still nearest to its own monitor (its DPI stays)");
        }

        [VaelaTest]
        public static void ParkingThreeMonitors()
        {
            var l = new RECT(-1920, 0, 0, 1080);
            var m = Hd;
            var right = new RECT(1920, 0, 3840, 1080);
            var mons = new List<RECT> { l, m, right };
            var vs = new RECT(-1920, 0, 3840, 1080);
            var r = WmLayout.Strip(m, 8, Widths(5, 1248), 2, -1, 0);
            var park = r.Select(x => WmLayout.MustPark(x, mons, 1)).ToList();
            Same(new[] { true, true, false, true, true }, park, "columns that would show on a neighbour");
            for (int i = 0; i < r.Length; i++)
            {
                if (!park[i]) continue;
                var p = WmLayout.Park(r[i], mons, 1, vs, r[i].Center.X >= m.Center.X);
                Check.That(!vs.Intersects(p), "column " + i + " fully off the desktop");
                Check.Equal(1, WmLayout.Nearest(p, mons), "column " + i + " nearest to the middle monitor");
                Check.Equal(new RECT(336, 1280, 1584, 2344), p, "column " + i + " below the middle monitor");
            }
        }

        [VaelaTest]
        public static void ParkingAvoidsOtherMonitors()
        {
            // A monitor below and one to the right: the column waits above its own monitor.
            var a = Hd;
            var below = new RECT(0, 1080, 1920, 2160);
            var right = new RECT(1920, 0, 3840, 1080);
            var mons = new List<RECT> { a, below, right };
            var col = new RECT(1592, 8, 2840, 1072);
            Check.That(WmLayout.MustPark(col, mons, 0), "reaches the right-hand monitor");
            var p = WmLayout.Park(col, mons, 0, new RECT(0, 0, 3840, 2160), true);
            Check.Equal(new RECT(336, -1264, 1584, -200), p, "above, centred");
            Check.Equal(0, WmLayout.Nearest(p, mons), "nearest to its own monitor");
            // A right-hand monitor set higher: still below the home monitor.
            var high = new RECT(1920, -500, 3840, 580);
            var mons2 = new List<RECT> { a, high };
            Check.That(WmLayout.MustPark(col, mons2, 0), "reaches the raised monitor");
            Check.Equal(new RECT(336, 1280, 1584, 2344), WmLayout.Park(col, mons2, 0, new RECT(0, -500, 3840, 1080), true), "below");
            // Equally near to two monitors: no single nearest one.
            Check.Equal(-1, WmLayout.Nearest(new RECT(1820, 1280, 2020, 1380), new List<RECT> { a, right }), "a tie");
        }

        // ---- Focus, columns, sizes -----------------------------------------------------------

        [VaelaTest]
        public static void FocusWrapAndClamp()
        {
            Check.Equal(0, WmLayout.Step(5, 4, 1, false), "next wraps");
            Check.Equal(4, WmLayout.Step(5, 4, 1, true), "the strip stops at its end");
            Check.Equal(4, WmLayout.Step(5, 0, -1, false), "previous wraps");
            Check.Equal(0, WmLayout.Step(5, 0, -1, true), "the strip stops at its start");
            Check.Equal(3, WmLayout.Step(5, 2, 1, true), "next");
            Check.Equal(1, WmLayout.Step(5, 2, -1, false), "previous");
            Check.Equal(0, WmLayout.Step(5, -1, 1, true), "from outside: the first");
            Check.Equal(4, WmLayout.Step(5, -1, -1, false), "from outside: the last");
            Check.Equal(-1, WmLayout.Step(0, 0, 1, false), "nothing to focus");
            Check.Equal(0, WmLayout.Step(1, 0, 1, false), "one window");
            Check.Equal(0, WmLayout.Wrap(3, 3), "next after the last workspace");
            Check.Equal(2, WmLayout.Wrap(-1, 3), "previous before the first");
            Check.Equal(1, WmLayout.Wrap(1, 3), "in range");
            Check.Equal(0, WmLayout.Wrap(5, 0), "no workspaces");
        }

        [VaelaTest]
        public static void ColumnMoves()
        {
            var m = new WmModel(new[] { "a" });
            m.Join(H(1), false); m.Join(H(2), false); m.Join(H(3), false);
            var order = m.WindowsOf("a", false);
            int j = WmLayout.Neighbour(order.Count, order.IndexOf(H(3)), -1);
            Check.Equal(1, j, "left neighbour");
            m.Swap(H(3), order[j]);
            Same(new[] { H(1), H(3), H(2) }, m.WindowsOf("a", false), "column-left");
            Check.Equal(-1, WmLayout.Neighbour(3, 0, -1), "the first column cannot move left");
            Check.Equal(-1, WmLayout.Neighbour(3, 2, 1), "the last column cannot move right");
            Check.Equal(-1, WmLayout.Neighbour(3, -1, 1), "not a column");
            m.Swap(H(1), H(1));
            m.Swap(H(1), H(9));
            Same(new[] { H(1), H(3), H(2) }, m.WindowsOf("a", false), "swapping with itself or a stranger changes nothing");
        }

        [VaelaTest]
        public static void ResizeLimits()
        {
            Check.Near(708, WmLayout.Grow(628, 80, 120, 1, 1), 1e-9, "widen");
            Check.Near(120, WmLayout.Grow(150, 80, 120, 1, -1), 1e-9, "narrow stops at 120");
            Check.Near(180, WmLayout.Grow(150, 80, 120, 1.5, -1), 1e-9, "minimum scales with the monitor");
            Check.Near(328, WmLayout.Grow(388, 60, 100, 1, -1), 1e-9, "shorter");
            Check.Near(100, WmLayout.Grow(120, 60, 100, 1, -1), 1e-9, "shorter stops at 100");
            Check.Near(240, WmLayout.Grow(150, 60, 100, 1.5, 1), 1e-9, "taller, 60 px x 1.5");
            Check.Near(3840, WmLayout.ClampColumnDip(WmLayout.Grow(3800, 80, 120, 1, 1), 1920), 1e-9, "a column is at most twice the area");
        }

        [VaelaTest]
        public static void FloatResizeStaysInside()
        {
            var r = new RECT(1500, 100, 1900, 500);
            Check.Equal(new RECT(1432, 100, 1912, 500), WmLayout.FitInside(r, 480, 400, Hd, 8), "widening past the edge moves it back");
            Check.Equal(new RECT(8, 100, 1912, 500), WmLayout.FitInside(r, 5000, 400, Hd, 8), "at most the work area minus the gap");
            Check.Equal(new RECT(1500, 8, 1900, 1072), WmLayout.FitInside(r, 400, 2000, Hd, 8), "full height");
            Check.Equal(new RECT(100, 8, 500, 408), WmLayout.FitInside(new RECT(100, -50, 500, 350), 400, 400, Hd, 8), "back below the top edge");
            Check.Equal(new RECT(1930, 100, 2410, 500), WmLayout.FitInside(new RECT(1930, 100, 2330, 500), 480, 400, new RECT(1920, 0, 3840, 1080), 8), "second monitor");
        }

        [VaelaTest]
        public static void TilesUnderThePointer()
        {
            var rects = new List<RECT> { new RECT(0, 0, 100, 100), new RECT(100, 0, 200, 100) };
            Check.Equal(1, WmLayout.TileAt(rects, 150, 50, -1), "right tile");
            Check.Equal(1, WmLayout.TileAt(rects, 100, 0, -1), "a shared edge belongs to the right tile");
            Check.Equal(-1, WmLayout.TileAt(rects, 50, 50, 0), "its own tile does not count");
            Check.Equal(0, WmLayout.TileAt(rects, 50, 50, 1), "left tile");
            Check.Equal(-1, WmLayout.TileAt(rects, 300, 50, -1), "between tiles");
            var order = WmLayout.SpatialOrder(new List<RECT> { new RECT(500, 0, 600, 100), new RECT(0, 100, 100, 200), new RECT(0, 0, 100, 100) });
            Same(new[] { 2, 1, 0 }, order, "left to right, then top to bottom");
        }

        [VaelaTest]
        public static void RestoringSizes()
        {
            var saved = new RECT(100, 100, 900, 700);
            Check.Equal(saved, WmLayout.RestoreOnUncovered(saved, Hd, new RECT(10, 10, 500, 500)), "its old rectangle is on this monitor");
            Check.Equal(new RECT(2500, 300, 3300, 900), WmLayout.RestoreOnUncovered(saved, new RECT(1920, 0, 3840, 1080), new RECT(2700, 400, 3100, 800)), "old size, centred where it was dropped");
            var mons = new List<RECT> { Hd };
            var wa = new RECT(0, 0, 1920, 1040);
            Check.Equal(saved, WmLayout.Rescue(saved, new RECT(0, 0, 10, 10), wa, mons), "rescued to where it was");
            Check.Equal(new RECT(560, 220, 1360, 820), WmLayout.Rescue(new RECT(5000, 5000, 5800, 5600), new RECT(5000, 5000, 5800, 5600), wa, mons), "off-screen: centred");
            Check.Equal(new RECT(860, 445, 1060, 595), WmLayout.Rescue(null, new RECT(0, 0, 20, 20), wa, mons), "tiny: at least 200 x 150");
            Check.Equal(wa, WmLayout.Rescue(null, new RECT(0, 0, 4000, 3000), wa, mons), "huge: the work area");
        }

        [VaelaTest]
        public static void Rounding()
        {
            Check.Equal(new RECT(8, 0, 108, 10), WmLayout.Box(7.5, 0, 100, 10), "half up");
            Check.Equal(new RECT(-2, 0, 7, 10), WmLayout.Box(-2.5, 0, 9.6, 10), "negative coordinates");
            var a = WmLayout.Box(0.3, 0, 100.45, 10);
            var b = WmLayout.Box(0.3 + 100.45 + 8, 0, 50, 10);
            Check.Equal(8, b.Left - a.Right, "neighbours keep the exact gap");
            Check.That(WmLayout.Near(new RECT(0, 0, 10, 10), new RECT(2, 1, 12, 9), 2), "near");
            Check.That(!WmLayout.Near(new RECT(0, 0, 10, 10), new RECT(2, 1, 12, 9), 1), "not near");
        }

        // ---- The workspace model -------------------------------------------------------------

        [VaelaTest]
        public static void ModelSwitch()
        {
            var m = new WmModel(new[] { "a", "b", "c" });
            m.Join(H(1), false); m.Join(H(2), false);
            Check.Equal("a", m.CurrentId, "starts on the first workspace");
            var p = m.SwitchTo(1, null);
            Check.That(p.Switched, "switched");
            Check.Equal(0, p.From, "from"); Check.Equal(1, p.To, "to");
            Check.Equal("a", p.FromId, "from id"); Check.Equal("b", p.ToId, "to id");
            Same(new[] { H(1), H(2) }, p.Hide, "the old workspace's windows hide");
            Check.Equal(0, p.Show.Count, "nothing to show");
            Check.Equal(IntPtr.Zero, p.Activate, "an empty workspace leaves the focus alone");
            m.Join(H(3), false);
            Check.Equal("b", m.WorkspaceOf(H(3)), "a new window joins the current workspace");
            m.Touch(H(1));
            p = m.SwitchTo(0, null);
            Same(new[] { H(3) }, p.Hide, "back: hide");
            Same(new[] { H(1), H(2) }, p.Show, "back: show, in window order");
            Check.Equal(H(1), p.Activate, "the most recently active window");
            Check.That(m.SwitchTo(0, null).IsEmpty, "switching to the current workspace");
            Check.That(m.SwitchTo(7, null).IsEmpty && m.SwitchTo(-1, null).IsEmpty, "out of range");
            m.SwitchTo(1, null);
            Check.Equal(H(2), m.SwitchTo(0, h => h != H(1)).Activate, "a window that cannot be activated is skipped");
        }

        [VaelaTest]
        public static void ModelTopmostStays()
        {
            var m = new WmModel(new[] { "a", "b" });
            m.Join(H(1), false);
            m.Join(H(2), true);
            var p = m.SwitchTo(1, null);
            Same(new[] { H(1) }, p.Hide, "only the normal window hides");
            Check.Equal("b", m.WorkspaceOf(H(2)), "the topmost window follows the current workspace");
            Check.That(m.IsShown(H(2)), "and stays visible");
            Check.Equal(IntPtr.Zero, p.Activate, "it is not activated by a switch");
            Check.That(m.Send(H(2), 0, null).IsEmpty, "it is not sent anywhere");
            Check.That(m.WindowsOf("a", true).Contains(H(2)) && !m.WindowsOf("a", false).Contains(H(2)), "listed on every workspace, arranged on none");
            m.SetSticky(H(2), false);
            Check.Equal("b", m.WorkspaceOf(H(2)), "no longer on top: it stays where it is");
            Check.That(m.SwitchTo(0, null).Hide.Contains(H(2)), "and hides with its workspace");
            m.Join(H(1), true);
            Check.That(m.Get(H(1)).Sticky, "joining again only updates the sticky state");
        }

        [VaelaTest]
        public static void ModelRemoveAnother()
        {
            var m = new WmModel(new[] { "a", "b", "c" });
            m.Join(H(1), false);
            m.SwitchTo(2, null); m.Join(H(2), false); m.SwitchTo(0, null);
            var p = m.RemoveAt(2, null);
            Check.That(!p.Switched && p.Hide.Count == 0 && p.Show.Count == 0, "nothing visible changes");
            Same(new[] { "a", "b" }, m.Ids, "ids");
            Check.Equal("b", m.WorkspaceOf(H(2)), "the last workspace's windows go to the one before");
            Check.Equal("a", m.CurrentId, "still current");
            m = new WmModel(new[] { "a", "b", "c" });
            m.SwitchTo(1, null); m.Join(H(3), false); m.SwitchTo(0, null);
            m.RemoveAt(1, null);
            Check.Equal("c", m.WorkspaceOf(H(3)), "a middle workspace's windows go to the next one");
            Same(new[] { "a", "c" }, m.Ids, "ids after removing the middle one");
        }

        [VaelaTest]
        public static void ModelRemoveCurrent()
        {
            var m = new WmModel(new[] { "a", "b", "c" });
            m.Join(H(1), false); m.Touch(H(1));
            m.SwitchTo(1, null); m.Join(H(2), false); m.SwitchTo(0, null);
            var p = m.RemoveAt(0, null);
            Check.That(p.Switched, "switched to the neighbour first");
            Check.Equal(0, p.From, "from (old index)"); Check.Equal(1, p.To, "to (old index)");
            Check.Equal("b", m.CurrentId, "current");
            Check.Equal(0, m.Current, "its new index");
            Same(new[] { H(2) }, p.Show, "the neighbour's windows show");
            Check.Equal(0, p.Hide.Count, "the removed workspace's windows stay visible");
            Check.Equal("b", m.WorkspaceOf(H(1)), "and move to the neighbour");
            Check.Equal(H(1), p.Activate, "most recent window");
            Same(new[] { "b", "c" }, m.Ids, "ids");

            m = new WmModel(new[] { "a", "b" });
            m.Join(H(3), false); m.SwitchTo(1, null); m.Join(H(4), false);
            p = m.RemoveAt(1, null);
            Check.That(p.Switched && p.From == 1 && p.To == 0, "the last workspace falls back to the one before");
            Check.Equal("a", m.WorkspaceOf(H(4)), "its windows too");
            Same(new[] { H(3) }, p.Show, "shown");
            Check.Equal(1, m.Count, "one left");
        }

        [VaelaTest]
        public static void ModelKeepsTheLastWorkspace()
        {
            var m = new WmModel(new[] { "only" });
            m.Join(H(1), false);
            Check.That(m.RemoveAt(0, null).IsEmpty, "the last workspace is not removed");
            Check.Equal(1, m.Count, "count");
            Check.That(m.RemoveAt(5, null).IsEmpty, "out of range");
            Check.Equal("default", new WmModel(new string[0]).CurrentId, "an empty list gets a workspace");
            Check.Equal(1, new WmModel(null).Count, "no list");
            Check.Equal(2, new WmModel(new[] { "a", "a", "", null, "b" }).Count, "duplicates and empty ids dropped");
        }

        [VaelaTest]
        public static void ModelSendWraps()
        {
            var m = new WmModel(new[] { "a", "b", "c" });
            m.Join(H(1), false); m.Join(H(2), false);
            m.Touch(H(2)); m.Touch(H(1));
            var p = m.Send(H(1), WmLayout.Wrap(m.Current + 1, m.Count), null);
            Same(new[] { H(1) }, p.Hide, "send-next hides it");
            Check.Equal(H(2), p.Activate, "the next window of the current workspace is activated");
            Check.Equal("b", m.WorkspaceOf(H(1)), "it is on the next workspace");
            Check.Equal("a", m.CurrentId, "Vaela does not follow it");
            m.SwitchTo(2, null);
            m.Join(H(3), false);
            p = m.Send(H(3), WmLayout.Wrap(m.Current + 1, m.Count), null);
            Check.Equal("a", m.WorkspaceOf(H(3)), "send-next from the last workspace wraps to the first");
            Check.Equal(IntPtr.Zero, p.Activate, "nothing left to activate");
            m.SwitchTo(0, null);
            p = m.Send(H(2), WmLayout.Wrap(m.Current - 1, m.Count), null);
            Check.Equal("c", m.WorkspaceOf(H(2)), "send-previous from the first wraps to the last");
            Check.Equal(H(3), p.Activate, "activates what is left");
            Check.That(m.Send(H(3), 0, null).IsEmpty, "sending to its own workspace");
            Check.That(m.Send(H(9), 1, null).IsEmpty, "an unknown window");
            Same(new[] { H(1) }, m.Send(H(1), 0, null).Show, "sent to the current workspace: shown");
        }

        [VaelaTest]
        public static void ModelReshownWindowJoinsCurrent()
        {
            var m = new WmModel(new[] { "a", "b" });
            m.Join(H(1), false);
            m.SwitchTo(1, null);
            Check.That(!m.IsShown(H(1)), "hidden with its workspace");
            var p = m.JoinCurrent(H(1), false);
            Same(new[] { H(1) }, p.Show, "shown by its app: it joins the current workspace");
            Check.Equal("b", m.WorkspaceOf(H(1)), "membership");
            Check.That(m.IsShown(H(1)), "visible");
            m.JoinCurrent(H(2), false);
            Check.Equal("b", m.WorkspaceOf(H(2)), "a window Vaela did not know yet");
            Check.Equal(2, m.MemberCount, "members");
            Check.That(m.Leave(H(2)) && !m.Contains(H(2)), "a destroyed window is forgotten");
            Check.Equal<string>(null, m.WorkspaceOf(H(2)), "no workspace");
        }

        [VaelaTest]
        public static void ModelFollowsSettings()
        {
            var m = new WmModel(new[] { "a", "b", "c" });
            m.Join(H(1), false);
            m.SwitchTo(2, null); m.Join(H(3), false);
            m.SwitchTo(1, null); m.Join(H(2), false);
            var p = m.Reconcile(new[] { "a", "c" }, null);
            Check.That(p.Switched, "the current workspace was removed elsewhere");
            Check.Equal(1, p.From, "from"); Check.Equal(1, p.To, "to the one now at its place");
            Check.Equal("c", m.CurrentId, "current");
            Check.Equal("c", m.WorkspaceOf(H(2)), "its windows go there too");
            Same(new[] { H(3) }, p.Show, "shown");
            Check.Equal(0, p.Hide.Count, "nothing hides");
            Check.Equal("a", m.WorkspaceOf(H(1)), "others stay");
            p = m.Reconcile(new[] { "a", "c", "d" }, null);
            Check.That(p.IsEmpty, "a workspace added elsewhere changes nothing visible");
            Check.Equal(3, m.Count, "added");
            Check.That(m.Reconcile(new[] { "a", "c", "d" }, null).IsEmpty, "the same list");
            p = m.Reconcile(new[] { "d", "c", "a" }, null);
            Check.That(!p.Switched, "reordered: same current workspace");
            Check.Equal(1, m.Current, "at its new index");
        }

        [VaelaTest]
        public static void ModelGatherAllAndRecency()
        {
            var m = new WmModel(new[] { "a", "b", "c" });
            m.Join(H(1), false);
            m.SwitchTo(1, null); m.Join(H(2), false);
            m.SwitchTo(2, null); m.Join(H(3), false);
            m.SwitchTo(0, null);
            var p = m.GatherAll();
            Same(new[] { H(2), H(3) }, p.Show, "every window comes to the current workspace");
            Check.Equal(0, p.Hide.Count, "nothing hides");
            Check.Equal("a", m.WorkspaceOf(H(3)), "membership");
            m.Touch(H(1));
            Check.Equal(H(1), m.MostRecent("a", IntPtr.Zero, null), "the last activated");
            Check.Equal(H(3), m.MostRecent("a", H(1), null), "then the newest never-activated window");
            Check.Equal(H(2), m.MostRecent("a", H(1), h => h != H(3)), "usable filter");
            Check.Equal(IntPtr.Zero, m.MostRecent("b", IntPtr.Zero, null), "an empty workspace");
        }

        // ---- The manager, without starting it ------------------------------------------------

        [VaelaTest]
        public static void ManagerBasics()
        {
            Check.Equal("Work", WmManager.CleanName("  Work  "), "trimmed");
            Check.Equal<string>(null, WmManager.CleanName("   "), "blank");
            Check.Equal<string>(null, WmManager.CleanName(null), "null");
            Check.Equal(80, WmManager.CleanName(new string('x', 100)).Length, "at most 80 characters");
            Check.Equal(79, WmManager.CleanName(new string('y', 79) + "  tail").Length, "no trailing space after the cut");
            var wm = new WmManager();
            Check.That(!wm.IsStarted, "not started");
            Check.That(!wm.Run("terminal", IntPtr.Zero), "not a window-manager action");
            Check.That(!wm.Run(null, IntPtr.Zero) && !wm.Run("", IntPtr.Zero), "no action");
            foreach (var id in new[] { "previous", "next", "send-next", "send-previous", "cycle-layout", "focus-next", "focus-previous",
                                       "column-left", "column-right", "widen", "narrow", "taller", "shorter", "close", "minimize", "maximize" })
            {
                Check.That(wm.Run(id, IntPtr.Zero), id + " is a window-manager action");
                Check.That(Catalog.Commands.Any(c => c.Action == id), id + " is in Core's command catalog");
            }
            foreach (var c in Catalog.Commands)
                if (!WmManager.IsAction(c.Action)) Check.That(!wm.Run(c.Action, IntPtr.Zero), c.Action + " is left to other modules");
            // Numbered workspaces (Win+F1-F9, Win+Shift+F1-F9): every shortcut's action has a taker.
            foreach (var id in new[] { "workspace-1", "workspace-9", "workspace-12", "send-to-workspace-1", "send-to-workspace-9" })
                Check.That(wm.Run(id, IntPtr.Zero), id + " is a window-manager action");
            foreach (var id in new[] { "workspace-0", "workspace-", "workspace-x", "send-to-workspace-0", "send-to-workspace-01" })
                Check.That(!wm.Run(id, IntPtr.Zero), id + " is no action");
            foreach (var s in Catalog.Shortcuts)
                if (s.Action != "commands" && s.Action != "settings" && s.Action != "radial")
                    Check.That(WmManager.IsAction(s.Action), s.Label + " runs a window-manager action");
            var module = new WmModule();
            Check.Equal(10, module.Order, "module order");
            Check.Equal("Wm", module.Name, "module name");
        }

        [VaelaTest]
        public static void OtherTilers()
        {
            var notified = new HashSet<string>();
            var announce = new List<string>();
            Check.That(WmManager.DecideTilers(new[] { "GlazeWM" }, notified, true, announce), "paused while GlazeWM runs");
            Same(new[] { "GlazeWM" }, announce, "announced");
            announce.Clear();
            Check.That(WmManager.DecideTilers(new[] { "GlazeWM" }, notified, true, announce), "still paused");
            Check.Equal(0, announce.Count, "announced once per start");
            Check.That(!WmManager.DecideTilers(new string[0], notified, true, announce), "resumed when it quits");
            Check.Equal(0, notified.Count, "forgotten");
            Check.That(WmManager.DecideTilers(new[] { "komorebi", "GlazeWM" }, notified, true, announce), "started again");
            Same(new[] { "GlazeWM", "komorebi" }, announce, "announced again, in name order");
            announce.Clear();
            Check.That(!WmManager.DecideTilers(new[] { "komorebi" }, new HashSet<string>(), false, announce), "the option is off");
            Check.Equal(0, announce.Count, "nothing announced");
        }

        // ---- Busy, refusing and late windows ---------------------------------------------------

        // Hides and moves are posted to the window's thread and wait until it reads its messages.
        // Vaela gives up only on a window whose thread answered (or that Windows shields from it);
        // a busy one keeps its hidden-window record (every rescue path still shows it) or its tile.
        [VaelaTest]
        public static void FollowUpWaitsForBusyWindows()
        {
            int wait = WmManager.FollowWait, probe = WmManager.FollowProbe, giveUp = WmManager.FollowGiveUp;
            Check.Equal(wait, WmManager.FollowUp(1000, 1500, false, WmManager.ProbeNone, 0), "a hide 1 s ago: too early to ask");
            Check.Equal(probe, WmManager.FollowUp(1600, 1500, false, WmManager.ProbeNone, 0), "then its thread is asked");
            Check.Equal(wait, WmManager.FollowUp(1700, 1500, false, WmManager.ProbeInFlight, 0), "while the question is out");
            Check.Equal(wait, WmManager.FollowUp(3700, 1500, false, WmNative.ProbeNoAnswer, 300), "no answer: busy, so wait");
            Check.Equal(probe, WmManager.FollowUp(4700, 1500, false, WmNative.ProbeNoAnswer, 1200), "and ask again a second later");
            Check.Equal(wait, WmManager.FollowUp(600000, 1500, false, WmNative.ProbeNoAnswer, 500), "a busy window is never given up on");
            Check.Equal(wait, WmManager.FollowUp(600000, 1500, true, WmManager.ProbeNone, 99999), "nor a hung one (no need to ask it)");
            Check.Equal(wait, WmManager.FollowUp(5000, 1500, false, WmNative.ProbeAnswered, 100), "it answered: a moment to carry out the request");
            Check.Equal(giveUp, WmManager.FollowUp(5000, 1500, false, WmNative.ProbeAnswered, 600), "answered and still not done: it refuses");
            Check.Equal(giveUp, WmManager.FollowUp(5000, 1500, true, WmNative.ProbeAnswered, 600), "an answer since the request counts even if it hangs now");
            Check.Equal(giveUp, WmManager.FollowUp(1600, 1500, false, WmNative.ProbeRefused, 0), "Windows shields it (UIPI)");
            // WM-04: a move to an app busy for 3 s. It used to be marked unmovable after two checks a
            // second apart; now the checks wait until its thread answers, by which time it moved.
            Check.Equal(probe, WmManager.FollowUp(1100, 1000, false, WmManager.ProbeNone, 0), "move: ask after a second");
            Check.Equal(wait, WmManager.FollowUp(2100, 1000, false, WmManager.ProbeInFlight, 0), "move: the thread is still busy");
            Check.Equal(wait, WmManager.FollowUp(3150, 1000, false, WmNative.ProbeNoAnswer, 50), "move: no answer within 2 s");
        }

        [VaelaTest]
        public static void RetriesBackOff()
        {
            Check.Near(60, WmManager.RetrySeconds(0), 1e-9, "never failed");
            Check.Near(60, WmManager.RetrySeconds(1), 1e-9, "after one failure: a minute");
            Check.Near(120, WmManager.RetrySeconds(2), 1e-9, "two in a row");
            Check.Near(240, WmManager.RetrySeconds(3), 1e-9, "three");
            Check.Near(960, WmManager.RetrySeconds(5), 1e-9, "five");
            Check.Near(1800, WmManager.RetrySeconds(6), 1e-9, "at most half an hour");
            Check.Near(1800, WmManager.RetrySeconds(1000), 1e-9, "however often");
        }

        [VaelaTest]
        public static void HidesOfVaelaAndOfApps()
        {
            var t = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);
            var never = DateTime.MinValue;
            Check.That(WmManager.HiddenByVaela(true, t, never, never, never), "recorded: Vaela hid it");
            Check.That(WmManager.HiddenByVaela(false, t, t.AddMilliseconds(200), never, never), "a switch moments ago");
            Check.That(WmManager.HiddenByVaela(false, t, never, t.AddMilliseconds(200), never), "the hide of a switch Vaela already undid");
            Check.That(!WmManager.HiddenByVaela(false, t, t.AddMilliseconds(-1), t.AddMilliseconds(-1), never), "later: its app hid it");
            // SL-1: Vaela gave up hiding a busy window and posted a show behind the hide. When the app
            // gets to both, seconds later, that hide is still Vaela's: the window is not taken for
            // app-hidden (which nothing would ever show again).
            Check.That(WmManager.HiddenByVaela(false, t.AddSeconds(12), t.AddMilliseconds(1500), never, t.AddSeconds(30)), "the late hide of a busy app");
            Check.That(!WmManager.HiddenByVaela(false, t.AddSeconds(31), t.AddMilliseconds(1500), never, t.AddSeconds(30)), "the mark runs out");
        }

        // WM-01/SL-1: a window Vaela had hidden is shown (by its app, or by Windows when a hung app
        // wakes up) and joins the current workspace. If Vaela's hide was not seen carried out yet, it
        // may still be queued, or may have run just before Vaela heard of the show: the window gets
        // a show behind it and the late-hide mark, so it ends visible and is never taken for
        // app-hidden. Only forgetting the record would leave it hidden with no record at all.
        [VaelaTest]
        public static void JoiningShowsAWindowVaelaMayHaveHidden()
        {
            Check.Equal(WmManager.JoinNoRecord, WmManager.JoinRecord(false, true, false), "not hidden by Vaela: no record to settle");
            Check.Equal(WmManager.JoinNoRecord, WmManager.JoinRecord(false, false, true), "nor when it is invisible");
            Check.Equal(WmManager.JoinShowLate, WmManager.JoinRecord(true, true, false), "visible, Vaela's hide not seen done: a show goes behind it");
            Check.Equal(WmManager.JoinShowLate, WmManager.JoinRecord(true, false, false), "invisible again before Vaela heard of the show: Vaela's queued hide ran, so it is shown");
            Check.Equal(WmManager.JoinShow, WmManager.JoinRecord(true, true, true), "visible after Vaela's hide was done: shown (harmless)");
            Check.Equal(WmManager.JoinForget, WmManager.JoinRecord(true, false, true), "its app hid it again after Vaela's hide was done: only the record goes");
        }

        [VaelaTest]
        public static void DropsSwapOnlyTiles()
        {
            Check.That(WmManager.SwapsOnDrop(true, false, true), "a tile dropped on another tile swaps with it");
            Check.That(!WmManager.SwapsOnDrop(false, false, true), "a window the last arrange did not lay out (a dialog) does not");
            Check.That(!WmManager.SwapsOnDrop(true, true, true), "nor a parked column");
            Check.That(!WmManager.SwapsOnDrop(true, false, false), "nor one out of the layout now (fixed size, unmovable, minimized)");
        }

        [VaelaTest]
        public static void MovesToAnotherMonitorWhileSettling()
        {
            Check.That(WmManager.LeftForOtherMonitor("B", "A", "A", "A", false), "Win+Shift+arrow right after an arrange");
            Check.That(!WmManager.LeftForOtherMonitor("A", "A", "A", "A", false), "Vaela's own move");
            Check.That(!WmManager.LeftForOtherMonitor("B", "A", "B", "A", false), "back where it came from (the app put itself back)");
            Check.That(!WmManager.LeftForOtherMonitor("B", "A", "A", "B", false), "its home already");
            Check.That(!WmManager.LeftForOtherMonitor("B", null, "A", "A", false), "Vaela was parking it");
            Check.That(!WmManager.LeftForOtherMonitor(null, "A", "A", "A", false), "off every monitor");
            Check.That(!WmManager.LeftForOtherMonitor("B", "A", "A", "A", true), "a parked column");
        }

        [VaelaTest]
        public static void RestoreRectangleCoordinates()
        {
            var mon = new RECT(0, 0, 1920, 1080);
            var r = new RECT(100, 200, 900, 800);
            Check.Equal(r, WmLayout.ToWorkspace(r, mon, new RECT(0, 0, 1920, 1032), false), "taskbar at the bottom: the same");
            var top = new RECT(0, 48, 1920, 1080);
            Check.Equal(new RECT(100, 152, 900, 752), WmLayout.ToWorkspace(r, mon, top, false), "taskbar at the top: shifted up");
            var second = new RECT(1920, 0, 3840, 1080);
            var leftBar = new RECT(2000, 0, 3840, 1080);
            var s = new RECT(2500, 100, 3300, 700);
            Check.Equal(new RECT(2420, 100, 3220, 700), WmLayout.ToWorkspace(s, second, leftBar, false), "a second monitor, taskbar on the left");
            Check.Equal(s, WmLayout.FromWorkspace(WmLayout.ToWorkspace(s, second, leftBar, false), second, leftBar, false), "and back");
            Check.Equal(r, WmLayout.ToWorkspace(r, mon, top, true), "a tool window's are screen coordinates");
            Check.Equal(r, WmLayout.FromWorkspace(r, mon, top, true), "both ways");
            Check.That(!WmNative.MoveRestoreRect(IntPtr.Zero, r, null, new List<RECT> { mon }), "no window: nothing moved");
        }

        [VaelaTest]
        public static void ParkedRecordReturnsWhenDeleted()
        {
            if (Monitors.All.Count == 0) return; // the record's rectangle needs a monitor
            // SL-7: a second process (--show-all-windows to a Vaela that did not answer in time)
            // deletes wm-parked.json while this one keeps windows parked: the next arrange writes
            // it again. A made-up window, in the scratch data folder; nothing in Windows changes.
            var wm = new WmManager();
            var w = new WmWindow(new IntPtr(0x7FFE1230)) { Pid = 424242, Class = "VaelaTest", Parked = true };
            w.Applied = new RECT(5000, 8, 6248, 1072);
            w.FloatRect = new RECT(100, 100, 900, 700);
            wm.AddForTests(w);
            ParkedWindows.Clear();
            Check.Equal(0, ParkedWindows.Pending, "no record kept back by an earlier test");
            Check.That(!System.IO.File.Exists(Paths.ParkedFile), "deleted, as the second process does");
            wm.KeepParkedRecord(false);
            var saved = ParkedWindows.Load();
            Check.Equal(1, saved.Count, "written again while a window is parked");
            Check.Equal(0x7FFE1230L, saved[0].Hwnd, "the parked window");
            Check.Equal(424242u, saved[0].Pid, "its process");
            Check.Equal("VaelaTest", saved[0].Class, "its class");
            Check.Equal(new RECT(100, 100, 900, 700), RECT.FromXYWH(saved[0].X, saved[0].Y, saved[0].W, saved[0].H), "back where it floated");
            w.Parked = false;
            wm.KeepParkedRecord(false);
            Check.Equal(1, ParkedWindows.Load().Count, "nothing changed: not rewritten");
            wm.KeepParkedRecord(true);
            Check.That(!System.IO.File.Exists(Paths.ParkedFile), "none parked any more: the record goes");
        }

        [VaelaTest]
        public static void NothingParkedWithoutARecord()
        {
            if (Monitors.All.Count == 0) return; // the record's rectangle needs a monitor
            // SL-6: a column is recorded in wm-parked.json before it moves off the desktop; when the
            // file cannot be written, ArrangeNow parks nothing on that pass. A made-up window, in the
            // scratch data folder; nothing in Windows changes.
            var wm = new WmManager();
            var w = new WmWindow(new IntPtr(0x7FFE1240)) { Pid = 424243, Class = "VaelaTest" };
            w.Applied = new RECT(200, 0, 1000, 1000);
            w.FloatRect = new RECT(150, 120, 950, 720);
            wm.AddForTests(w);
            ParkedWindows.Clear();
            Check.Equal(0, ParkedWindows.Pending, "no record kept back by an earlier test");
            var parking = new List<WmWindow> { w };
            Check.That(wm.RecordBeforeParking(new List<WmWindow>()), "nothing to park: nothing to record");
            Check.That(!System.IO.File.Exists(Paths.ParkedFile), "and nothing written");
            Check.That(wm.RecordBeforeParking(parking), "recorded");
            var saved = ParkedWindows.Load();
            Check.Equal(1, saved.Count, "on disk before it moves");
            Check.Equal(0x7FFE1240L, saved[0].Hwnd, "the column about to be parked");
            Check.Equal(new RECT(150, 120, 950, 720), RECT.FromXYWH(saved[0].X, saved[0].Y, saved[0].W, saved[0].H), "back where it floated");
            Check.That(!w.Parked, "recording alone does not park it");
            using (new System.IO.FileStream(Paths.ParkedFile, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.None))
                Check.That(!wm.RecordBeforeParking(parking), "wm-parked.json cannot be written: not parked on this pass");
            ParkedWindows.Clear();
            Check.That(!System.IO.File.Exists(Paths.ParkedFile), "cleaned up");
        }

        [VaelaTest]
        public static void IntegrityIsReadAfresh()
        {
            Check.Equal(-1, WmNative.IntegrityOf(0), "no process");
            Check.Equal(WmNative.OwnIntegrity, WmNative.IntegrityOf(Native.GetCurrentProcessId()), "this process, read through its id");
            Check.That(!WmNative.Outranks(Native.GetCurrentProcessId()), "Vaela does not outrank itself");
        }
    }
}
