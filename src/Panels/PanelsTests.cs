// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;

namespace Vaela.Panels
{
    // Self-tests and previews of the workspace bar, the layout switch and Quick Commands. Pure: plain
    // numbers and unshown visual trees; no window is shown and no service is called.
    public static class PanelsTests
    {
        // ---- Helpers ------------------------------------------------------------------------

        static RECT R(int left, int top, int right, int bottom) { return new RECT(left, top, right, bottom); }

        static string Show(RECT r) { return "(" + r.Left + ", " + r.Top + ", " + r.Right + ", " + r.Bottom + ")"; }

        static void Same(RECT expected, RECT actual, string what)
        {
            Check.That(expected.Left == actual.Left && expected.Top == actual.Top && expected.Right == actual.Right && expected.Bottom == actual.Bottom,
                what + ": expected " + Show(expected) + " but got " + Show(actual));
        }

        static void SameList(IList<string> expected, IList<string> actual, string what)
        {
            Check.That(expected.SequenceEqual(actual), what + ": expected [" + string.Join(", ", expected) + "] but got [" + string.Join(", ", actual) + "]");
        }

        static List<string> Labels(IEnumerable<PanelsCommandEntry> list) { return list.Select(x => x.Label).ToList(); }

        static MonitorInfo Monitor(string label, RECT bounds, RECT work, double scale)
        {
            return new MonitorInfo { Label = label, Bounds = bounds, WorkArea = work, Scale = scale, Id = label, Device = label };
        }

        // Monitor layouts the placement tests go through.
        static List<MonitorInfo> SampleMonitors()
        {
            return new List<MonitorInfo>
            {
                Monitor("1080p at 100 %", R(0, 0, 1920, 1080), R(0, 0, 1920, 1032), 1),
                Monitor("1440p at 125 %", R(0, 0, 2560, 1440), R(0, 0, 2560, 1392), 1.25),
                Monitor("a second monitor at 150 %", R(1920, 0, 4800, 1620), R(1920, 0, 4800, 1548), 1.5),
                Monitor("4K at 175 % with the taskbar on top", R(0, 0, 3840, 2160), R(0, 84, 3840, 2160), 1.75),
                Monitor("4K at 200 % above the primary", R(-3840, -2160, 0, 0), R(-3840, -2160, 0, -96), 2),
                Monitor("1080p with the taskbar on the right", R(0, 0, 1920, 1080), R(0, 0, 1872, 1080), 1),
            };
        }

        // Lays a visual tree out at a size (in DIPs) and returns where part ended up.
        static Rect Place(FrameworkElement root, FrameworkElement part, double width, double height)
        {
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
            var at = part.TranslatePoint(new Point(0, 0), root);
            return new Rect(at, new Size(part.ActualWidth, part.ActualHeight));
        }

        // Three workspaces, the second current (upstream's defaults, with windows).
        static List<WorkspaceInfo> SampleWorkspaces(bool workHasBackground)
        {
            var main = new WorkspaceInfo { Index = 0, Id = "a", Name = "Main", Layout = LayoutMode.Scrollable };
            main.WindowTitles.Add("Documents - File Explorer");
            main.WindowTitles.Add("Inbox - Outlook");
            var work = new WorkspaceInfo { Index = 1, Id = "b", Name = "Work", Layout = LayoutMode.Tiling, Current = true };
            work.WindowTitles.Add("Windows PowerShell");
            work.WindowTitles.Add("Panels.cs - Visual Studio Code");
            work.WindowTitles.Add("Vaela - Microsoft Edge");
            if (workHasBackground) work.Background = @"C:\Users\Public\Pictures\mountains.jpg";
            var play = new WorkspaceInfo { Index = 2, Id = "c", Name = "Play", Layout = LayoutMode.Float };
            play.WindowTitles.Add("Spotify Premium");
            return new List<WorkspaceInfo> { main, work, play };
        }

        // ---- Workspace bar placement --------------------------------------------------------

        [VaelaTest]
        public static void BarHeightFormula()
        {
            Check.Equal(316.0, PanelsGeometry.BarHeight(1080, 3), "3 workspaces");
            Check.Equal(170.0, PanelsGeometry.BarHeight(1080, 0), "no workspaces: the minimum");
            Check.Equal(184.0, PanelsGeometry.BarHeight(1080, 1), "1 workspace");
            Check.Equal(170.0, PanelsGeometry.BarHeight(1080, -2), "a negative count");
            Check.Equal(960.0, PanelsGeometry.BarHeight(1080, 20), "20 workspaces: the monitor's height - 120");
            Check.Equal(778.0, PanelsGeometry.BarHeight(1440, 10), "10 workspaces on 1440");
            Check.Equal(480.0, PanelsGeometry.BarHeight(600, 10), "10 workspaces on 600");
        }

        [VaelaTest]
        public static void BarPlacementPrimary()
        {
            var bounds = R(0, 0, 1920, 1080);
            var work = R(0, 0, 1920, 1032);
            var bar = PanelsGeometry.BarRect(bounds, work, 1, 3);
            Same(R(1644, 382, 1920, 698), bar, "bar");
            Same(R(1654, 392, 1912, 688), PanelsGeometry.BarPanelRect(bar, 1), "panel inside it");
            Same(bar, PanelsGeometry.BarKeepRect(bounds, bar), "kept open over itself");
            Same(R(1644, 349, 1920, 731), PanelsGeometry.BarRect(bounds, work, 1, 4), "4 workspaces, still centred");
            Same(R(1644, 60, 1920, 1020), PanelsGeometry.BarRect(bounds, work, 1, 30), "30 workspaces");
        }

        [VaelaTest]
        public static void BarPlacementScaledSecondMonitor()
        {
            var bar = PanelsGeometry.BarRect(R(1920, 0, 5760, 2160), R(1920, 0, 5760, 2088), 1.5, 3);
            Same(R(5346, 843, 5760, 1317), bar, "4K at 150 %: 414 x 474 px");
            Same(R(5361, 858, 5748, 1302), PanelsGeometry.BarPanelRect(bar, 1.5), "panel at 150 %");
            Same(R(2215, 522, 2560, 917), PanelsGeometry.BarRect(R(0, 0, 2560, 1440), R(0, 0, 2560, 1392), 1.25, 3), "1440p at 125 %");
        }

        [VaelaTest]
        public static void BarPlacementTaskbarRight()
        {
            var bounds = R(0, 0, 1920, 1080);
            var bar = PanelsGeometry.BarRect(bounds, R(0, 0, 1872, 1080), 1, 3);
            Same(R(1596, 382, 1872, 698), bar, "beside the taskbar");
            Same(R(1596, 382, 1920, 698), PanelsGeometry.BarKeepRect(bounds, bar), "kept open over the taskbar too");
            Same(R(1918, 382, 1920, 698), PanelsGeometry.EdgeZone(bounds, bar, 2), "revealed at the monitor's edge");
            Same(R(1644, 100, 1920, 1060), PanelsGeometry.BarRect(bounds, R(0, 100, 1920, 1080), 1, 30), "pushed below a tall top taskbar");
        }

        [VaelaTest]
        public static void BarPlacementNegativeCoordinates()
        {
            Same(R(-276, 149, 0, 531), PanelsGeometry.BarRect(R(-1920, -200, 0, 880), R(-1920, -200, 0, 832), 1, 4), "a monitor to the left, higher up");
            Same(R(3288, -1396, 3840, -764), PanelsGeometry.BarRect(R(0, -2160, 3840, 0), R(0, -2160, 3840, -96), 2, 3), "a monitor above at 200 %");
        }

        [VaelaTest]
        public static void EdgeZoneAndNeighbours()
        {
            var bounds = R(0, 0, 1920, 1080);
            var bar = PanelsGeometry.BarRect(bounds, R(0, 0, 1920, 1032), 1, 3);
            Check.Equal(2, PanelsGeometry.ZoneWidth(bounds, bar, new RECT[0], 1), "alone");
            Check.Equal(2, PanelsGeometry.ZoneWidth(bounds, bar, null, 1), "no list");
            Check.Equal(6, PanelsGeometry.ZoneWidth(bounds, bar, new[] { R(1920, 0, 3840, 1080) }, 1), "a monitor to the right");
            Check.Equal(9, PanelsGeometry.ZoneWidth(bounds, bar, new[] { R(1920, 0, 3840, 1080) }, 1.5), "a monitor to the right, at 150 %");
            Check.Equal(2, PanelsGeometry.ZoneWidth(bounds, bar, new[] { R(-1920, 0, 0, 1080) }, 1), "a monitor to the left");
            Check.Equal(2, PanelsGeometry.ZoneWidth(bounds, bar, new[] { R(1920, 700, 3840, 1780) }, 1), "a monitor to the right, below the bar");
            Check.Equal(6, PanelsGeometry.ZoneWidth(bounds, bar, new[] { R(1920, 600, 3840, 1680) }, 1), "a monitor to the right, beside part of the bar");
            var zone = PanelsGeometry.EdgeZone(bounds, bar, 2);
            Same(R(1918, 382, 1920, 698), zone, "zone");
            Same(R(1914, 382, 1920, 698), PanelsGeometry.EdgeZone(bounds, bar, 6), "wider zone");
            Check.That(zone.Contains(new POINT(1919, 500)), "the pointer against the edge");
            Check.That(!zone.Contains(new POINT(1919, 300)), "against the edge above the bar");
            Check.That(!zone.Contains(new POINT(1917, 500)), "3 px from the edge");
            Check.That(PanelsGeometry.Near(zone, 1900, 500, 80) && !PanelsGeometry.Near(zone, 1700, 500, 80), "near the zone");
        }

        // ---- Edge trigger -------------------------------------------------------------------

        static PanelsEdgeTrigger Opened(int reveal, int collapse)
        {
            var t = new PanelsEdgeTrigger(reveal, collapse);
            t.Update(0, true, false, false, false);
            t.Update(reveal, true, false, false, false);
            Check.That(t.IsOpen, "opened");
            return t;
        }

        [VaelaTest]
        public static void EdgeTriggerRevealsAfterDwell()
        {
            var t = new PanelsEdgeTrigger(150, 250);
            Check.Equal(PanelsEdgeState.Collapsed, t.State, "starts collapsed");
            Check.That(!t.Update(1000, true, false, false, false), "not at once");
            Check.Equal(PanelsEdgeState.Arming, t.State, "arming");
            Check.That(!t.Update(1100, true, false, false, false), "not after 100 ms");
            Check.That(t.Update(1150, true, false, false, false), "after 150 ms");
            Check.Equal(PanelsEdgeState.Open, t.State, "open");
            Check.That(!t.Update(1200, false, true, false, false), "stays open over the panel");
        }

        [VaelaTest]
        public static void EdgeTriggerNeedsContinuousDwell()
        {
            var t = new PanelsEdgeTrigger(150, 250);
            t.Update(0, true, false, false, false);
            t.Update(100, false, false, false, false);
            Check.Equal(PanelsEdgeState.Collapsed, t.State, "leaving the zone cancels");
            t.Update(120, true, false, false, false);
            Check.That(!t.Update(200, true, false, false, false), "the wait starts again");
            Check.That(!t.Update(269, true, false, false, false), "149 ms after coming back");
            Check.That(t.Update(270, true, false, false, false), "150 ms after coming back");
        }

        [VaelaTest]
        public static void EdgeTriggerIgnoresHeldButtons()
        {
            var t = new PanelsEdgeTrigger(150, 250);
            Check.That(!t.Update(0, true, false, true, false), "dragging against the edge");
            Check.That(!t.Update(500, true, false, true, false), "still dragging");
            Check.Equal(PanelsEdgeState.Collapsed, t.State, "never arms with a button held");
            t.Update(600, true, false, false, false);
            Check.Equal(PanelsEdgeState.Arming, t.State, "released: arms");
            t.Update(700, true, false, true, false);
            Check.Equal(PanelsEdgeState.Collapsed, t.State, "a press while arming cancels");
            t.Update(800, true, false, false, false);
            Check.That(t.Update(950, true, false, false, false), "opens 150 ms after the release");
            Check.That(!t.Update(1000, false, true, true, false), "a press on the open panel");
            Check.That(t.IsOpen, "keeps it open");
        }

        [VaelaTest]
        public static void EdgeTriggerCollapsesAfterLeaving()
        {
            var t = Opened(150, 250);
            Check.That(!t.Update(200, false, true, false, false), "over the panel");
            Check.That(!t.Update(300, false, false, false, false), "just left: still open");
            Check.Equal(PanelsEdgeState.Leaving, t.State, "leaving");
            Check.That(t.IsOpen, "open while leaving");
            Check.That(!t.Update(400, false, true, false, false), "back over the panel");
            Check.Equal(PanelsEdgeState.Open, t.State, "open again");
            t.Update(500, false, false, false, false);
            Check.That(!t.Update(749, false, false, false, false), "249 ms after leaving");
            Check.That(t.Update(750, false, false, false, false), "250 ms after leaving");
            Check.Equal(PanelsEdgeState.Collapsed, t.State, "collapsed");
            Check.That(!t.Update(760, false, false, false, false), "stays collapsed");
        }

        [VaelaTest]
        public static void EdgeTriggerHoldKeepsOpen()
        {
            var t = Opened(150, 250);
            for (int ms = 200; ms <= 5000; ms += 100)
                Check.That(!t.Update(ms, false, false, false, true), "held open at " + ms + " ms");
            Check.Equal(PanelsEdgeState.Open, t.State, "open while its menu is");
            t.Update(5100, false, false, false, false);
            Check.Equal(PanelsEdgeState.Leaving, t.State, "menu closed, pointer away");
            Check.That(t.Update(5350, false, false, false, false), "closes 250 ms later");
            t = Opened(150, 250);
            t.Update(1000, false, false, false, false);
            Check.That(!t.Update(1200, false, false, false, true), "held while leaving");
            Check.Equal(PanelsEdgeState.Open, t.State, "stays open");
            t.Reset();
            Check.Equal(PanelsEdgeState.Collapsed, t.State, "reset");
        }

        [VaelaTest]
        public static void SwitchTriggerOpensImmediately()
        {
            var t = new PanelsEdgeTrigger(0, 300);
            Check.That(t.Update(0, true, false, false, false), "opens on the first sample");
            Check.That(!t.Update(30, false, true, false, false), "over the pill");
            t.Update(60, false, false, false, false);
            Check.That(!t.Update(359, false, false, false, false), "299 ms after leaving");
            Check.That(t.Update(360, false, false, false, false), "300 ms after leaving");
            var held = new PanelsEdgeTrigger(0, 300);
            Check.That(!held.Update(0, true, false, true, false), "not while dragging along the top edge");
            Check.Equal(0, held.RevealDelay, "reveal delay");
            Check.Equal(300, held.CollapseDelay, "collapse delay");
        }

        [VaelaTest]
        public static void PollOnlyWhilePanelsCanShow()
        {
            Check.That(PanelsPoll.Runs(true, false, 2), "running with panels");
            Check.That(PanelsPoll.Runs(true, false, 1), "one panel is enough");
            Check.That(!PanelsPoll.Runs(true, true, 2), "paused: no poll, no full-screen checks");
            Check.That(!PanelsPoll.Runs(true, false, 0), "no panels");
            Check.That(!PanelsPoll.Runs(false, false, 2), "stopped");
        }

        // ---- Layout switch placement --------------------------------------------------------

        [VaelaTest]
        public static void SwitchPlacementScales()
        {
            const double pill = 371.3;
            Check.Equal(380.0, PanelsGeometry.SwitchWidth(pill), "window width: the pill and its inset");
            Check.Equal(160.0, PanelsGeometry.SwitchWidth(90), "never narrower than the strip");
            var b = R(0, 0, 1920, 1080);
            var w = R(0, 0, 1920, 1032);
            Same(R(1610, 0, 1770, 6), PanelsGeometry.SwitchStrip(b, w, 1), "strip at 100 %");
            var win = PanelsGeometry.SwitchRect(b, w, 1, pill);
            Same(R(1390, 0, 1770, 38), win, "window at 100 %");
            Same(R(1394, 4, 1766, 34), PanelsGeometry.PillRect(win, 1, pill), "pill at 100 %");
            b = R(0, 0, 2560, 1440);
            w = R(0, 0, 2560, 1392);
            Same(R(2172, 0, 2372, 8), PanelsGeometry.SwitchStrip(b, w, 1.25), "strip at 125 %");
            Same(R(1897, 0, 2372, 48), PanelsGeometry.SwitchRect(b, w, 1.25, pill), "window at 125 %");
            b = R(1920, 0, 4800, 1620);
            w = R(1920, 0, 4800, 1548);
            Same(R(4335, 0, 4575, 9), PanelsGeometry.SwitchStrip(b, w, 1.5), "strip at 150 %, second monitor");
            win = PanelsGeometry.SwitchRect(b, w, 1.5, pill);
            Same(R(4005, 0, 4575, 57), win, "window at 150 %");
            Same(R(4011, 6, 4569, 51), PanelsGeometry.PillRect(win, 1.5, pill), "pill at 150 %");
            b = R(-3840, -2160, 0, 0);
            Same(R(-620, -2160, -300, -2148), PanelsGeometry.SwitchStrip(b, b, 2), "strip at 200 %, above and left");
        }

        [VaelaTest]
        public static void SwitchPlacementTopTaskbar()
        {
            var b = R(0, 0, 1920, 1080);
            var top = R(0, 48, 1920, 1080);
            Same(R(1610, 48, 1770, 54), PanelsGeometry.SwitchStrip(b, top, 1), "below a top taskbar");
            Same(R(1390, 48, 1770, 86), PanelsGeometry.SwitchRect(b, top, 1, 371.3), "window below a top taskbar");
            Same(R(1562, 0, 1722, 6), PanelsGeometry.SwitchStrip(b, R(0, 0, 1872, 1080), 1), "clear of a right taskbar");
            Same(R(1610, 0, 1770, 6), PanelsGeometry.SwitchStrip(b, new RECT(), 1), "no work area: the monitor");
        }

        // The handle sits in the middle of the strip, 1 DIP below the top; the pill hangs 4 DIP in
        // from the window's top right; both stay put on every monitor and scale.
        [VaelaTest]
        public static void SwitchHandleAndPillPlacement()
        {
            var v = new PanelsSwitchView();
            double pill = v.MeasurePill();
            Check.That(pill > 100, "the pill has a width: " + pill);
            double w = PanelsGeometry.SwitchWidth(pill), h = PanelsGeometry.SwitchHeight;
            var handle = Place(v.Root, v.HandleElement, w, h);
            Check.Near(56, handle.Width, 0.01, "handle width");
            Check.Near(4, handle.Height, 0.01, "handle height");
            Check.Near(w - 80 - 28, handle.X, 1, "handle centred in the strip at the top right");
            Check.Near(1, handle.Y, 0.7, "handle 1 below the top");
            v.SetOpen(true);
            var pr = Place(v.Root, v.PillElement, w, h);
            Check.Near(w - 4, pr.Right, 1, "pill 4 in from the right");
            Check.Near(4, pr.Y, 0.7, "pill 4 below the top");
            Check.Near(30, pr.Height, 0.01, "pill height");
            Check.Near(pill, pr.Width, 1, "pill as wide as measured");
            foreach (var m in SampleMonitors())
            {
                var strip = PanelsGeometry.SwitchStrip(m.Bounds, m.WorkArea, m.Scale);
                var win = PanelsGeometry.SwitchRect(m.Bounds, m.WorkArea, m.Scale, pill);
                Check.That(win.Right == strip.Right && win.Top == strip.Top, "the strip at the window's top right on " + m.Label);
                Check.Equal(PanelsGeometry.Usable(m.Bounds, m.WorkArea).Right - PanelsGeometry.Px(150, m.Scale), strip.Right, "150 in from the right on " + m.Label);
                double handleMiddle = win.Left + (handle.X + handle.Width / 2) * m.Scale;
                Check.Near((strip.Left + strip.Right) / 2.0, handleMiddle, m.Scale + 0.5, "handle over the strip's middle on " + m.Label);
                double handleTop = win.Top + handle.Y * m.Scale;
                Check.That(handleTop >= strip.Top && handleTop + 4 * m.Scale <= strip.Bottom + 1, "handle inside the strip on " + m.Label);
                var p = PanelsGeometry.PillRect(win, m.Scale, pill);
                Check.That(p.Left >= win.Left && p.Right <= win.Right && p.Top >= win.Top && p.Bottom <= win.Bottom, "pill inside the window on " + m.Label);
                Check.Near(win.Left + pr.Left * m.Scale, p.Left, m.Scale + 1, "pill where the view puts it on " + m.Label);
            }
        }

        // The collapsed bar's handle: 4x56, 3 in from the right edge, vertically centred; the open
        // panel inset 10 / 10 / 8 / 10.
        [VaelaTest]
        public static void BarHandleAndPanelPlacement()
        {
            var v = new PanelsBarView();
            double w = PanelsGeometry.BarWidth, h = PanelsGeometry.BarHeight(1080, 3);
            v.SetSize(w, h);
            v.Update(SampleWorkspaces(false));
            var handle = Place(v.Root, v.HandleElement, w, h);
            Check.Near(4, handle.Width, 0.01, "handle width");
            Check.Near(56, handle.Height, 0.01, "handle height");
            Check.Near(w - 3, handle.Right, 1, "handle 3 in from the right");
            Check.Near((h - 56) / 2, handle.Y, 1, "handle vertically centred");
            v.SetOpen(true, false);
            var panel = Place(v.Root, v.PanelElement, w, h);
            Check.Near(10, panel.X, 0.7, "panel left");
            Check.Near(10, panel.Y, 0.7, "panel top");
            Check.Near(w - 8, panel.Right, 0.7, "panel right");
            Check.Near(h - 10, panel.Bottom, 0.7, "panel bottom");
            foreach (var m in SampleMonitors())
            {
                var bar = PanelsGeometry.BarRect(m.Bounds, m.WorkArea, m.Scale, 3);
                var area = PanelsGeometry.Usable(m.Bounds, m.WorkArea);
                Check.Equal(area.Right, bar.Right, "flush with the right edge on " + m.Label);
                Check.That(bar.Top >= area.Top && bar.Bottom <= area.Bottom, "inside the work area on " + m.Label);
                Check.Near((m.Bounds.Top + m.Bounds.Bottom) / 2.0, (bar.Top + bar.Bottom) / 2.0, 1, "centred on " + m.Label);
                Check.Near(bar.Width, w * m.Scale, 0.5, "276 DIP wide on " + m.Label);
                var pr = PanelsGeometry.BarPanelRect(bar, m.Scale);
                Check.Near(bar.Left + panel.X * m.Scale, pr.Left, m.Scale + 0.5, "panel left on " + m.Label);
                Check.Near(bar.Top + panel.Y * m.Scale, pr.Top, m.Scale + 0.5, "panel top on " + m.Label);
                Check.Near(bar.Left + panel.Right * m.Scale, pr.Right, m.Scale + 0.5, "panel right on " + m.Label);
                double handleRight = bar.Left + handle.Right * m.Scale;
                Check.Near(bar.Right - 3 * m.Scale, handleRight, m.Scale + 0.5, "handle 3 DIP in on " + m.Label);
                var zone = PanelsGeometry.EdgeZone(m.Bounds, bar, 2);
                Check.That(zone.Right == m.Bounds.Right && zone.Top == bar.Top && zone.Bottom == bar.Bottom, "zone at the monitor's edge on " + m.Label);
            }
        }

        [VaelaTest]
        public static void MenuPlacementStaysInside()
        {
            var area = new Size(258, 296);
            var menu = new Size(200, 100);
            var p = PanelsGeometry.MenuOrigin(new Point(230, 134), menu, area, 4);
            Check.Near(54, p.X, 0.001, "pushed left to fit");
            Check.Near(134, p.Y, 0.001, "below the click");
            p = PanelsGeometry.MenuOrigin(new Point(230, 250), menu, area, 4);
            Check.Near(150, p.Y, 0.001, "above the click when there is no room below");
            p = PanelsGeometry.MenuOrigin(new Point(20, 10), menu, area, 4);
            Check.That(p.X == 20 && p.Y == 10, "at the click when it fits");
            p = PanelsGeometry.MenuOrigin(new Point(1, 1), menu, area, 4);
            Check.That(p.X == 4 && p.Y == 4, "kept off the edge");
            p = PanelsGeometry.MenuOrigin(new Point(100, 150), new Size(200, 400), area, 4);
            Check.That(p.X == 54 && p.Y == 4, "taller than the panel: from the top");
        }

        // ---- Quick Commands -----------------------------------------------------------------

        [VaelaTest]
        public static void CommandListMatchesCatalog()
        {
            var all = PanelsCommandList.Build();
            var commands = Catalog.QuickCommands.ToList();
            Check.Equal(24, commands.Count, "quick commands");
            Check.Equal(36, all.Count, "commands, then system pages");
            for (int i = 0; i < commands.Count; i++)
            {
                Check.Equal(commands[i].Label, all[i].Label, "label " + i);
                Check.Equal(commands[i].Action, all[i].Action, "action " + i);
                Check.That(!all[i].IsPage, "row " + i + " is a command");
                Check.That(Icons.Has(all[i].Icon), "icon " + all[i].Icon);
            }
            for (int i = 0; i < Catalog.SystemPages.Length; i++)
            {
                var row = all[commands.Count + i];
                Check.That(row.IsPage && row.Page == Catalog.SystemPages[i], "page " + i);
                Check.Equal(Catalog.SystemPages[i].Label, row.Label, "page label " + i);
                Check.That(Icons.Has(row.Icon), "icon " + row.Icon);
                Check.Equal(row.Page.Target.StartsWith("vaela:", StringComparison.Ordinal) ? "Vaela Settings" : "Windows Settings", row.Hint, "hint of " + row.Label);
            }
            Check.That(all.All(x => x.Label != "Disabled" && x.Label.Length > 0), "no Disabled row");
            Check.Equal("Move column left", all[0].Label, "first row");
            Check.Equal("All Settings", all[all.Count - 1].Label, "last row");
        }

        [VaelaTest]
        public static void CommandFilterWork()
        {
            SameList(new[] { "Send window to next workspace", "Send window to previous workspace", "Previous workspace", "Next workspace" },
                Labels(PanelsCommandList.Filter(PanelsCommandList.Build(), "work")), "work");
        }

        [VaelaTest]
        public static void CommandFilterCaseAndTerms()
        {
            var all = PanelsCommandList.Build();
            Check.Equal(36, PanelsCommandList.Filter(all, "").Count, "empty: everything");
            Check.Equal(36, PanelsCommandList.Filter(all, "   ").Count, "blank: everything");
            Check.Equal(36, PanelsCommandList.Filter(all, null).Count, "null: everything");
            SameList(new[] { "Send window to next workspace", "Next workspace" }, Labels(PanelsCommandList.Filter(all, "WORK  next")), "every word, any case, any order");
            SameList(new[] { "Quick Commands" }, Labels(PanelsCommandList.Filter(all, "quick")), "quick");
            SameList(new[] { "Vaela Settings", "Windows Settings", "All Settings" }, Labels(PanelsCommandList.Filter(all, "Settings")), "commands before pages");
            SameList(new[] { "Task View" }, Labels(PanelsCommandList.Filter(all, "activities")), "upstream's name finds Task View");
            SameList(new[] { "Shortcuts" }, Labels(PanelsCommandList.Filter(all, "shortcut")), "a Vaela Settings page");
            SameList(new[] { "Displays & HDR" }, Labels(PanelsCommandList.Filter(all, "hdr")), "a Windows Settings page");
            SameList(new[] { "Widen window / column" }, Labels(PanelsCommandList.Filter(all, "widen / col")), "punctuation is text");
            Check.Equal(0, PanelsCommandList.Filter(all, "zzz").Count, "nothing");
        }

        [VaelaTest]
        public static void CommandShortcutKeys()
        {
            Check.Equal("F2", PanelsCommandList.KeysFor("commands"), "Quick Commands");
            Check.Equal("Win+Ctrl+S", PanelsCommandList.KeysFor("settings"), "Vaela Settings");
            Check.Equal("Win+Ctrl+Space", PanelsCommandList.KeysFor("cycle-layout"), "Cycle layout");
            Check.Equal("Win+Ctrl+Alt+Right", PanelsCommandList.KeysFor("widen"), "a global shortcut before a layout key");
            Check.Equal("Win+Ctrl+Left", PanelsCommandList.KeysFor("column-left"), "a layout key");
            Check.Equal("Win+Alt+Right", PanelsCommandList.KeysFor("focus-next"), "Scroll to Next Window");
            Check.Equal("", PanelsCommandList.KeysFor("terminal"), "no keys");
            Check.Equal("", PanelsCommandList.KeysFor(""), "no action");
            var all = PanelsCommandList.Build();
            Check.Equal("F2", all.First(x => x.Action == "commands").Keys, "the row's keys");
            Check.That(all.Where(x => x.IsPage).All(x => x.Keys == ""), "pages have no keys");
        }

        [VaelaTest]
        public static void CommandShortcutKeysFollowConfig()
        {
            ShortcutStore.Assign("Widen Vaela Window", "", false);
            Check.Equal("Win+Plus", PanelsCommandList.KeysFor("widen"), "the layout key once the global shortcut is removed");
            ShortcutStore.Assign("Quick Commands", "Ctrl+Alt+Q", false);
            Check.Equal("Ctrl+Alt+Q", PanelsCommandList.KeysFor("commands"), "reassigned");
            ShortcutStore.Assign("Quick Commands", "", false);
            Check.Equal("", PanelsCommandList.KeysFor("commands"), "removed");
            ShortcutStore.Reset("Quick Commands");
            Check.Equal("F2", PanelsCommandList.KeysFor("commands"), "reset");
            // Focus has a global shortcut, a layout key and a mouse button: keys come before the mouse.
            ShortcutStore.Assign("Scroll to Next Window", "", false);
            Check.Equal("Win+Right", PanelsCommandList.KeysFor("focus-next"), "the layout key");
            ShortcutStore.Assign("focus-next", "", false);
            Check.Equal("MouseForward", PanelsCommandList.KeysFor("focus-next"), "then the mouse button");
            ShortcutStore.Reset("focus-next");
            ShortcutStore.Reset("Scroll to Next Window");
            ShortcutStore.Reset("Widen Vaela Window");
        }

        [VaelaTest]
        public static void KeyCapParts()
        {
            SameList(new[] { "Win", "Ctrl", "Alt", "\u2192" }, PanelsCommandList.KeyCaps("Win+Ctrl+Alt+Right"), "an arrow");
            SameList(new[] { "Win", "+" }, PanelsCommandList.KeyCaps("Win+Plus"), "plus");
            SameList(new[] { "Win", "-" }, PanelsCommandList.KeyCaps("Win+Minus"), "minus");
            SameList(new[] { "F2" }, PanelsCommandList.KeyCaps("F2"), "one key");
            SameList(new[] { "Win", "Ctrl", "Space" }, PanelsCommandList.KeyCaps("Win+Ctrl+Space"), "space");
            SameList(new[] { "Ctrl", "Shift", "VK_E2" }, PanelsCommandList.KeyCaps("Shift+Ctrl+VK_E2"), "canonical order");
            SameList(new[] { "Mouse Back" }, PanelsCommandList.KeyCaps("MouseBack"), "a side button");
            SameList(new[] { "Win", "Mouse Forward" }, PanelsCommandList.KeyCaps("Win+MouseForward"), "a side button with Win");
            Check.Equal(0, PanelsCommandList.KeyCaps("").Count, "no keys");
            Check.Equal(0, PanelsCommandList.KeyCaps("none").Count, "removed");
        }

        [VaelaTest]
        public static void NavigationModel()
        {
            var n = new PanelsListNav();
            n.Reset(5);
            Check.Equal(0, n.Current, "the first row after a change");
            Check.That(!n.Move(PanelsNavKey.Up, 8), "no wrapping at the top");
            Check.Equal(0, n.Current, "still the first");
            Check.That(n.Move(PanelsNavKey.Down, 8), "down");
            Check.Equal(1, n.Current, "the second");
            n.Move(PanelsNavKey.Down, 8);
            n.Move(PanelsNavKey.Down, 8);
            n.Move(PanelsNavKey.Down, 8);
            Check.Equal(4, n.Current, "the last");
            Check.That(!n.Move(PanelsNavKey.Down, 8), "no wrapping at the bottom");
            Check.That(n.Move(PanelsNavKey.PageUp, 3), "page up");
            Check.Equal(1, n.Current, "three up");
            Check.That(n.Move(PanelsNavKey.PageUp, 3), "page up again");
            Check.Equal(0, n.Current, "stops at the top");
            Check.That(n.Move(PanelsNavKey.PageDown, 3), "page down");
            Check.Equal(3, n.Current, "three down");
            Check.That(n.Move(PanelsNavKey.PageDown, 3), "page down again");
            Check.Equal(4, n.Current, "stops at the bottom");
            Check.That(n.Move(PanelsNavKey.Home, 3), "Home");
            Check.Equal(0, n.Current, "Home: first");
            Check.That(n.Move(PanelsNavKey.End, 3), "End");
            Check.Equal(4, n.Current, "End: last");
            Check.That(!n.Move(PanelsNavKey.End, 3), "End again does nothing");
            n.Move(PanelsNavKey.PageUp, 0);
            Check.Equal(3, n.Current, "a page is at least one row");
            n.Select(99);
            Check.Equal(4, n.Current, "selecting past the end");
            n.Select(-5);
            Check.Equal(0, n.Current, "selecting before the start");
            n.Select(2);
            n.Reset(3);
            Check.Equal(0, n.Current, "filtering selects the first match");
            Check.Equal(3, n.Count, "count");
        }

        [VaelaTest]
        public static void NavigationEmptyList()
        {
            var n = new PanelsListNav();
            Check.Equal(-1, n.Current, "nothing at first");
            n.Reset(0);
            Check.Equal(-1, n.Current, "no rows");
            foreach (PanelsNavKey k in Enum.GetValues(typeof(PanelsNavKey)))
                Check.That(!n.Move(k, 8), "no move with " + k);
            n.Select(3);
            Check.Equal(-1, n.Current, "nothing to select");
            n.Reset(1);
            Check.Equal(0, n.Current, "one row");
            Check.That(!n.Move(PanelsNavKey.Down, 8) && !n.Move(PanelsNavKey.End, 8) && !n.Move(PanelsNavKey.Up, 8), "one row: nowhere to go");
        }

        // The keys as Quick Commands' window hands them to the list (an unshown view).
        [VaelaTest]
        public static void CommandsViewKeys()
        {
            var v = new PanelsCommandsView();
            PanelsCommandEntry ran = null;
            v.RunRequested += delegate (PanelsCommandEntry x) { ran = x; };
            v.Load(PanelsCommandList.Build());
            Check.Equal(36, v.Shown.Count, "everything listed");
            Check.Equal(0, v.Current, "the first row selected");
            Check.That(v.HandleKey(Key.Down, ModifierKeys.None), "Down moves in the list");
            Check.Equal(1, v.Current, "the second row");
            Check.That(v.HandleKey(Key.End, ModifierKeys.None), "End");
            Check.Equal(35, v.Current, "the last row");
            Check.That(!v.HandleKey(Key.End, ModifierKeys.Shift), "Shift+End selects text instead");
            Check.That(v.HandleKey(Key.PageUp, ModifierKeys.None), "PageUp");
            Check.Equal(27, v.Current, "a page up (8 rows before layout)");
            Check.That(v.HandleKey(Key.Home, ModifierKeys.None), "Home");
            Check.Equal(0, v.Current, "the first row again");
            Check.That(!v.HandleKey(Key.A, ModifierKeys.None), "letters go to the search field");
            Check.That(!v.HandleKey(Key.Escape, ModifierKeys.None), "Esc goes to the window, which closes");
            Check.That(v.HandleKey(Key.Tab, ModifierKeys.None), "Tab stays in the search field");
            Check.That(ran == null, "nothing run yet");
            v.SetQuery("work");
            Check.Equal(4, v.Shown.Count, "filtered as typed");
            Check.Equal(0, v.Current, "the first match selected");
            v.HandleKey(Key.Down, ModifierKeys.None);
            v.HandleKey(Key.Down, ModifierKeys.None);
            Check.That(v.HandleKey(Key.Enter, ModifierKeys.None), "Enter");
            Check.That(ran != null && ran.Action == "previous", "Enter runs the selected row");
            ran = null;
            v.SetQuery("zzz");
            Check.Equal(-1, v.Current, "no match, no selection");
            v.HandleKey(Key.Enter, ModifierKeys.None);
            Check.That(ran == null, "Enter with no match runs nothing");
            v.Load(PanelsCommandList.Build());
            Check.That(v.Search.Text == "" && v.Shown.Count == 36 && v.Current == 0, "opening again starts from an empty search");
        }

        [VaelaTest]
        public static void TabTexts()
        {
            Check.Equal("Scrollable \u00b7 0 windows", PanelsText.TabDetail(LayoutMode.Scrollable, 0), "none");
            Check.Equal("Float \u00b7 1 window", PanelsText.TabDetail(LayoutMode.Float, 1), "one");
            Check.Equal("Auto Tiling \u00b7 3 windows", PanelsText.TabDetail(LayoutMode.Tiling, 3), "three");
            Check.Equal("Empty workspace", PanelsText.TabTooltip(new List<string>()), "no windows");
            Check.Equal("Empty workspace", PanelsText.TabTooltip(null), "no list");
            Check.Equal("Terminal\nUntitled window\nEdge", PanelsText.TabTooltip(new[] { "Terminal", " ", "Edge " }), "one title per line");
            Check.Equal("1", PanelsText.Number(0), "numbered from 1");
            Check.Equal("12", PanelsText.Number(11), "two digits");
        }

        // ---- Previews -----------------------------------------------------------------------

        [VaelaPreview("panels-workspace-bar", 276, 316, Backdrop = true)]
        public static FrameworkElement WorkspaceBarPreview()
        {
            var v = new PanelsBarView();
            v.SetSize(276, 316);
            v.Update(SampleWorkspaces(false));
            v.SetOpen(true, false);
            return v.Root;
        }

        [VaelaPreview("panels-workspace-menu", 276, 316, Backdrop = true)]
        public static FrameworkElement WorkspaceMenuPreview()
        {
            var v = new PanelsBarView();
            v.SetSize(276, 316);
            v.Update(SampleWorkspaces(true));
            v.SetOpen(true, false);
            Place(v.Root, v.PanelElement, 276, 316);
            v.ShowMenu("b", v.MenuAnchor("b"));
            return v.Root;
        }

        // The top right of a monitor: the switch's window ends 150 in from the right edge.
        static FrameworkElement AtTopRight(PanelsSwitchView v)
        {
            v.Root.Width = PanelsGeometry.SwitchWidth(v.MeasurePill());
            v.Root.Height = PanelsGeometry.SwitchHeight;
            v.Root.HorizontalAlignment = HorizontalAlignment.Right;
            v.Root.VerticalAlignment = VerticalAlignment.Top;
            v.Root.Margin = new Thickness(0, 0, PanelsGeometry.SwitchRightMargin, 0);
            return v.Root;
        }

        [VaelaPreview("panels-layout-handle", 640, 40, Backdrop = true)]
        public static FrameworkElement LayoutHandlePreview()
        {
            var v = new PanelsSwitchView();
            v.SetMode(LayoutMode.Tiling);
            return AtTopRight(v);
        }

        [VaelaPreview("panels-layout-switch", 640, 48, Backdrop = true)]
        public static FrameworkElement LayoutSwitchPreview()
        {
            var v = new PanelsSwitchView();
            v.SetMode(LayoutMode.Tiling);
            v.SetOpen(true);
            return AtTopRight(v);
        }

        // The Quick Commands window's content (panel, header and list) without showing the window.
        static FrameworkElement CommandsPreview(string query)
        {
            var w = new PanelsQuickCommandsWindow();
            w.View.Load(PanelsCommandList.Build());
            w.View.SetQuery(query);
            w.View.ShowFocusLook(true);
            var content = (FrameworkElement)w.Content;
            w.Content = null;
            return content;
        }

        [VaelaPreview("panels-quick-commands", 608, 528, Backdrop = true)]
        public static FrameworkElement QuickCommandsPreview() { return CommandsPreview(""); }

        [VaelaPreview("panels-quick-commands-search", 608, 528, Backdrop = true)]
        public static FrameworkElement QuickCommandsSearchPreview() { return CommandsPreview("work"); }

        // Commands and system pages together (a page shows where it opens instead of keys).
        [VaelaPreview("panels-quick-commands-pages", 608, 528, Backdrop = true)]
        public static FrameworkElement QuickCommandsPagesPreview() { return CommandsPreview("settings"); }
    }
}
