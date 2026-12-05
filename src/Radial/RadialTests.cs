// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Vaela.Radial
{
    // Records what the radial menu would start, instead of starting it.
    sealed class RadialFakeLauncher : IRadialLauncher
    {
        public readonly List<string> Calls = new List<string>();
        public bool Result = true;
        public bool RunAction(string action) { Calls.Add("action:" + action); return Result; }
        public bool OpenApp(string target) { Calls.Add("app:" + target); return Result; }
        public bool RunCommand(string command, bool terminal) { Calls.Add("command:" + command + (terminal ? " [terminal]" : "")); return Result; }
    }

    // A store whose disk is "full".
    sealed class RadialFailingStore : IRadialStore
    {
        public List<RadialEntry> Load() { return Catalog.DefaultRadial(); }
        public void Save(List<RadialEntry> entries) { throw new IOException("The disk is full."); }
        public void Reset() { throw new IOException("The disk is full."); }
    }

    static class RadialTests
    {
        static RadialEntry Entry(string type, string label, string target, string icon)
        {
            return new RadialEntry { Id = Guid.NewGuid().ToString("N"), Type = type, Label = label, Target = target, Icon = icon };
        }

        static List<RadialEntry> Numbered(int count)
        {
            var list = new List<RadialEntry>();
            for (int i = 0; i < count; i++) list.Add(Entry("command", "Item " + (i + 1), "echo " + (i + 1), "icon:utilities-terminal"));
            return list;
        }

        // A point at an angle (0 = up, clockwise) and a distance from the centre.
        static Vector At(double degrees, double distance)
        {
            double a = degrees * Math.PI / 180;
            return new Vector(distance * Math.Sin(a), -distance * Math.Cos(a));
        }

        static int HotAt(double degrees, double distance, int count)
        {
            var v = At(degrees, distance);
            return RadialMath.Hot(v.X, v.Y, count);
        }

        // ---- Hit-testing ----------------------------------------------------------------------------

        [VaelaTest]
        public static void HitRingBounds()
        {
            Check.Equal(-1, RadialMath.Hot(0, 0, 8), "the centre is the hub");
            Check.Equal(-1, RadialMath.Hot(0, -71.9, 8), "inside the hub");
            Check.Equal(0, RadialMath.Hot(0, -72, 8), "the ring starts at 72");
            Check.Equal(0, RadialMath.Hot(0, -145, 8), "the item circle");
            Check.Equal(0, RadialMath.Hot(0, -214, 8), "the ring ends at 214");
            Check.Equal(-1, RadialMath.Hot(0, -214.1, 8), "outside the disc");
            Check.Equal(-1, RadialMath.Hot(300, 300, 8), "far outside");
            Check.Equal(2, RadialMath.Hot(100, 0, 8), "right of the centre");
            Check.Equal(4, RadialMath.Hot(0, 100, 8), "below the centre");
            Check.Equal(6, RadialMath.Hot(-100, 0, 8), "left of the centre");
            Check.Equal(-1, RadialMath.Hot(0, -145, 0), "an empty page has no items");
            Check.Equal(-1, RadialMath.Hot(double.NaN, -145, 8), "NaN");
            Check.Equal(-1, RadialMath.Hot(double.PositiveInfinity, 0, 8), "infinity");
            // The diagonal: 100 * sqrt(2) = 141.4 from the centre, at 45 degrees.
            Check.Equal(1, RadialMath.Hot(100, -100, 8), "upper right diagonal");
            Check.Equal(7, RadialMath.Hot(-100, -100, 8), "upper left diagonal");
        }

        [VaelaTest]
        public static void HitSectorsForEveryCount()
        {
            for (int n = 1; n <= 8; n++)
            {
                double sector = 360.0 / n;
                for (int i = 0; i < n; i++)
                {
                    foreach (var r in new[] { 72.5, 100, 145, 200, 213.9 })
                        foreach (var off in new[] { 0, 0.49, -0.49, 0.25, -0.25 })
                        {
                            double deg = i * sector + off * sector;
                            Check.Equal(i, HotAt(deg, r, n), "count " + n + ", item " + i + " at " + deg.ToString("0.##") + " deg, r " + r);
                        }
                }
            }
        }

        [VaelaTest]
        public static void HitBoundaryAngles()
        {
            const double eps = 0.01;
            // Eight items: boundaries half way between items, every 45 degrees from 22.5.
            for (int i = 0; i < 8; i++)
            {
                double boundary = 22.5 + 45 * i;
                Check.Equal(i, HotAt(boundary - eps, 145, 8), "before boundary " + boundary);
                Check.Equal((i + 1) % 8, HotAt(boundary + eps, 145, 8), "after boundary " + boundary);
            }
            // Wrapping round the top: just left of straight up is still item 0.
            Check.Equal(0, HotAt(360 - eps, 145, 8), "just left of the top");
            Check.Equal(0, HotAt(eps, 145, 8), "just right of the top");
            Check.Equal(0, RadialMath.Hot(-0.0001, -100, 8), "a hair left of the top");
            // Three items: boundaries at 60, 180 and 300 degrees.
            Check.Equal(0, HotAt(60 - eps, 150, 3), "3: before 60");
            Check.Equal(1, HotAt(60 + eps, 150, 3), "3: after 60");
            Check.Equal(1, HotAt(180 - eps, 150, 3), "3: before 180");
            Check.Equal(2, HotAt(180 + eps, 150, 3), "3: after 180");
            Check.Equal(2, HotAt(300 - eps, 150, 3), "3: before 300");
            Check.Equal(0, HotAt(300 + eps, 150, 3), "3: after 300");
            // One item owns the whole ring.
            foreach (var deg in new[] { 0.0, 90, 179.99, 180, 270, 359.99 }) Check.Equal(0, HotAt(deg, 150, 1), "1 item at " + deg);
        }

        [VaelaTest]
        public static void HitRoundsLikeJavaScript()
        {
            Check.Equal(1.0, RadialMath.JsRound(0.5), "0.5 rounds up");
            Check.Equal(3.0, RadialMath.JsRound(2.5), "2.5 rounds up (Math.Round would give 2)");
            Check.Equal(0.0, RadialMath.JsRound(-0.5), "-0.5 rounds towards +infinity");
            Check.Equal(-1.0, RadialMath.JsRound(-1.5), "-1.5 rounds towards +infinity");
            Check.Equal(1.0, RadialMath.JsRound(1.49), "1.49");
            Check.Equal(8.0, RadialMath.JsRound(7.9999), "7.9999");
        }

        [VaelaTest]
        public static void HitConvertsPixelsToDips()
        {
            // A 150 % monitor: the 440 DIP surface is 660 pixels.
            var surface = RECT.FromXYWH(1000, 500, 660, 660);
            var c = RadialMath.FromCenter(1330, 830, surface);
            Check.Near(0, c.X, 1e-9, "centre x");
            Check.Near(0, c.Y, 1e-9, "centre y");
            var up = RadialMath.FromCenter(1330, 830 - 217, surface);
            Check.Near(-144.667, up.Y, 0.001, "217 px up is 144.7 DIP");
            Check.Equal(0, RadialMath.Hot(up.X, up.Y, 8), "the top item");
            // 100 px from the centre is inside the hub at 150 % (66.7 DIP) but on the ring at 100 %.
            var near = RadialMath.FromCenter(1330, 830 - 100, surface);
            Check.Equal(-1, RadialMath.Hot(near.X, near.Y, 8), "100 px is the hub at 150 %");
            var plain = RECT.FromXYWH(0, 0, 440, 440);
            var p = RadialMath.FromCenter(220, 120, plain);
            Check.Equal(0, RadialMath.Hot(p.X, p.Y, 8), "100 px is the ring at 100 %");
            // A 200 % monitor.
            var big = RECT.FromXYWH(-880, 0, 880, 880);
            var q = RadialMath.FromCenter(-440 + 2 * 145, 440, big);
            Check.Near(145, q.X, 1e-9, "200 %: x");
            Check.Equal(2, RadialMath.Hot(q.X, q.Y, 8), "200 %: the right item");
        }

        [VaelaTest]
        public static void PlaceCentresAndClamps()
        {
            var wa = new RECT(0, 0, 1920, 1040);
            Check.Equal(RECT.FromXYWH(740, 300, 440, 440), RadialMath.Place(960, 520, wa, 1), "centred on the point");
            Check.Equal(RECT.FromXYWH(0, 0, 440, 440), RadialMath.Place(10, 10, wa, 1), "top left corner");
            Check.Equal(RECT.FromXYWH(1480, 600, 440, 440), RadialMath.Place(1915, 1035, wa, 1), "bottom right corner");
            Check.Equal(RECT.FromXYWH(0, 0, 660, 660), RadialMath.Place(100, 100, wa, 1.5), "150 %: 660 px");
            Check.Equal(RECT.FromXYWH(1260, 380, 660, 660), RadialMath.Place(1900, 1000, wa, 1.5), "150 %: clamped");
            Check.Equal(RECT.FromXYWH(855, 409, 550, 550), RadialMath.Place(1130, 684, wa, 1.25), "125 %: 550 px");
            var right = new RECT(1920, 0, 3840, 1080);
            Check.Equal(1920, RadialMath.Place(1925, 500, right, 1).Left, "second monitor's left edge");
            var tiny = new RECT(100, 100, 400, 400);
            var r = RadialMath.Place(250, 250, tiny, 1);
            Check.Equal(100, r.Left, "work area smaller than the menu: left edge");
            Check.Equal(100, r.Top, "work area smaller than the menu: top edge");
            Check.Equal(440, RadialMath.Place(0, 0, wa, double.NaN).Width, "bad scale means 100 %");
        }

        [VaelaTest]
        public static void ItemPositionsMatchUpstream()
        {
            // Main.qml: x = 220 + 145 sin(a) - 55, y = 220 - 145 cos(a) - 32.
            var o = RadialMath.ItemOrigin(0, 8);
            Check.Near(165, o.X, 1e-9, "item 0 x");
            Check.Near(43, o.Y, 1e-9, "item 0 y");
            o = RadialMath.ItemOrigin(2, 8);
            Check.Near(310, o.X, 1e-9, "item 2 x");
            Check.Near(188, o.Y, 1e-9, "item 2 y");
            o = RadialMath.ItemOrigin(4, 8);
            Check.Near(165, o.X, 1e-9, "item 4 x");
            Check.Near(333, o.Y, 1e-9, "item 4 y");
            var c = RadialMath.ItemCenter(6, 8);
            Check.Near(75, c.X, 1e-9, "item 6 centre x");
            Check.Near(220, c.Y, 1e-9, "item 6 centre y");
            c = RadialMath.ItemCenter(0, 1);
            Check.Near(220, c.X, 1e-9, "a single item sits at the top");
            Check.Near(75, c.Y, 1e-9, "a single item sits at the top (y)");
            // Every item's own centre hit-tests to itself.
            for (int n = 1; n <= 8; n++)
                for (int i = 0; i < n; i++)
                {
                    var p = RadialMath.ItemCenter(i, n);
                    Check.Equal(i, RadialMath.Hot(p.X - RadialMath.Center, p.Y - RadialMath.Center, n), "centre of item " + i + " of " + n);
                }
        }

        // ---- Paging ---------------------------------------------------------------------------------

        [VaelaTest]
        public static void PagingEightPerPage()
        {
            Check.Equal(1, RadialPaging.PageCount(0), "empty: one page");
            Check.Equal(1, RadialPaging.PageCount(8), "8");
            Check.Equal(2, RadialPaging.PageCount(9), "9");
            Check.Equal(2, RadialPaging.PageCount(12), "12");
            Check.Equal(2, RadialPaging.PageCount(16), "16");
            Check.Equal(3, RadialPaging.PageCount(17), "17");
            var all = Numbered(12);
            Check.Equal(8, RadialPaging.Slice(all, 0).Count, "first page");
            var second = RadialPaging.Slice(all, 1);
            Check.Equal(4, second.Count, "second page");
            Check.Equal("Item 9", second[0].Label, "second page starts at item 9");
            Check.Equal(0, RadialPaging.Slice(all, 2).Count, "past the end");
            Check.Equal(0, RadialPaging.Slice<RadialEntry>(null, 0).Count, "null list");
            Check.That(!RadialPaging.ShowArrows(8), "no arrows for 8");
            Check.That(RadialPaging.ShowArrows(9), "arrows for 9");
            Check.That(!RadialPaging.CanGoBack(0), "no previous page on page 0");
            Check.That(RadialPaging.CanGoBack(1), "previous page on page 1");
            Check.That(RadialPaging.CanGoForward(0, 12), "next page from 0 of 12");
            Check.That(!RadialPaging.CanGoForward(1, 12), "no next page from 1 of 12");
            Check.That(!RadialPaging.CanGoForward(0, 8), "no next page with 8");
            Check.Equal(1, RadialPaging.Clamp(5, 12), "clamped to the last page");
            Check.Equal(0, RadialPaging.Clamp(-1, 3), "clamped to the first page");
            Check.Equal(0, RadialPaging.Clamp(1, 0), "empty");
        }

        [VaelaTest]
        public static void StatePagesAndHitTestsThePage()
        {
            var s = new RadialMenuState();
            s.SetEntries(Numbered(12));
            s.Open(false);
            Check.Equal(8, s.PageItems.Count, "first page");
            Check.That(s.HoverAt(0, -145), "hover item 1");
            Check.That(!s.PreviousPage(), "no page before the first");
            Check.That(s.NextPage(), "next page");
            Check.Equal(-1, s.Hot, "turning the page clears the hovered item");
            Check.Equal(1, s.Page, "page 1");
            Check.Equal(4, s.PageItems.Count, "four items on page 1");
            Check.That(!s.NextPage(), "no page after the last");
            // Four items each own 90 degrees: the boundary between the first two is at 45 degrees.
            var v = At(40, 145);
            s.HoverAt(v.X, v.Y);
            Check.Equal("Item 9", s.HotEntry.Label, "40 degrees on a page of four");
            v = At(50, 145);
            s.HoverAt(v.X, v.Y);
            Check.Equal("Item 10", s.HotEntry.Label, "50 degrees on a page of four");
            // Fewer entries: the page is clamped (Main.qml onEntriesChanged).
            s.SetEntries(Numbered(3));
            Check.Equal(0, s.Page, "page clamped");
            Check.Equal(-1, s.Hot, "hot cleared");
            Check.That(s.IsOpen, "still open");
            s.Open(false);
            Check.Equal(0, s.Page, "opening starts on the first page");
        }

        // ---- The centre ------------------------------------------------------------------------------

        [VaelaTest]
        public static void CenterTextRules()
        {
            var terminal = Catalog.DefaultRadial()[0];
            var t = RadialCenter.For(terminal, 8, false, "Float");
            Check.That(t.ShowTitle && !t.ShowMark, "hovered: title, no mark");
            Check.Equal("Terminal", t.Title, "hovered title");
            Check.Equal("Release to open", t.Subtitle, "held: release hint");
            t = RadialCenter.For(terminal, 8, true, "Float");
            Check.Equal("Click to open", t.Subtitle, "sticky: click hint");
            t = RadialCenter.For(null, 8, false, "Auto Tiling");
            Check.That(t.ShowMark && !t.ShowTitle, "nothing hovered: the mark");
            Check.Equal("Auto Tiling", t.Subtitle, "nothing hovered: the layout");
            t = RadialCenter.For(null, 0, false, "Float");
            Check.That(t.ShowTitle && !t.ShowMark, "empty: title, no mark");
            Check.Equal("Empty menu", t.Title, "empty title");
            Check.Equal("Add items with \u2699", t.Subtitle, "empty hint with the gear");
            t = RadialCenter.For(null, 3, false, null);
            Check.Equal("", t.Subtitle, "no layout name");
            Check.Equal(Layouts.Name(LayoutMode.Float), RadialCenter.For(null, 1, false, Layouts.Name(Services.Wm.GetLayout(Services.Wm.Current))).Subtitle, "the window manager's layout");
            var s = new RadialMenuState();
            s.SetEntries(Catalog.DefaultRadial());
            s.Open(false);
            s.HoverAt(0, -145);
            Check.Equal("Terminal", s.Center("Float").Title, "state: hovered item");
            s.SetEntries(new RadialEntry[0]);
            Check.Equal("Empty menu", s.Center("Float").Title, "state: empty");
        }

        // ---- The state machine -----------------------------------------------------------------------

        [VaelaTest]
        public static void StateReleaseOverItemLaunches()
        {
            var s = new RadialMenuState();
            s.SetEntries(Catalog.DefaultRadial());
            s.Open(false);
            Check.That(s.IsOpen && !s.Sticky, "held");
            Check.That(s.HoverAt(100, 0), "hover Files");
            Check.Equal(2, s.Hot, "Files is item 2");
            Check.That(!s.HoverAt(110, 5), "same item: no change");
            RadialEntry launch;
            Check.Equal(RadialOutcome.Launch, s.Release(0, -150, out launch), "release over Terminal");
            Check.Equal("Terminal", launch.Label, "launches the item under the release point");
            Check.That(!s.IsOpen, "closed after launching");
            Check.Equal(RadialOutcome.None, s.Release(0, -150, out launch), "closed: nothing");
            Check.That(launch == null, "closed: no launch");
        }

        [VaelaTest]
        public static void StateReleaseElsewhereBecomesSticky()
        {
            var s = new RadialMenuState();
            s.SetEntries(Catalog.DefaultRadial());
            foreach (var where in new[] { new Vector(0, 0), new Vector(0, -30), new Vector(400, 0), new Vector(-215, 0) })
            {
                s.Open(false);
                RadialEntry launch;
                Check.Equal(RadialOutcome.Sticky, s.Release(where.X, where.Y, out launch), "release at " + where);
                Check.That(launch == null, "nothing launched at " + where);
                Check.That(s.IsOpen && s.Sticky, "open and sticky after releasing at " + where);
            }
            // A second release (another right click) away from the items changes nothing.
            RadialEntry none;
            Check.Equal(RadialOutcome.None, s.Release(0, 0, out none), "second release in the hub");
            Check.That(s.IsOpen, "still open");
            // Sticky: hovering highlights, a left click on an item launches it.
            Check.That(s.HoverAt(-100, 0), "hover Screenshot");
            Check.Equal(RadialOutcome.None, s.LeftDown(-100, 0), "press");
            RadialEntry launch2;
            Check.Equal(RadialOutcome.Launch, s.LeftUp(-100, 0, out launch2), "click");
            Check.Equal("Screenshot", launch2.Label, "launches Screenshot");
            Check.That(!s.IsOpen, "closed");
        }

        [VaelaTest]
        public static void StateStickyClicks()
        {
            var s = new RadialMenuState();
            s.SetEntries(Catalog.DefaultRadial());
            s.Open(true);
            Check.That(s.Sticky, "opened from the keyboard: sticky");
            RadialEntry launch;
            // Press on one item, release on another: nothing.
            s.LeftDown(0, -145);
            Check.Equal(RadialOutcome.Changed, s.LeftUp(145, 0, out launch), "dragged to another item");
            Check.That(launch == null && s.IsOpen, "no launch, still open");
            // A click in the hub does nothing (the press clears the hovered item, the release changes nothing).
            Check.Equal(RadialOutcome.Changed, s.LeftDown(0, 0), "press in the hub");
            Check.Equal(RadialOutcome.None, s.LeftUp(0, 0, out launch), "release in the hub");
            Check.That(launch == null && s.IsOpen, "hub click keeps the menu");
            // Release without a press (the press was on the backdrop): nothing.
            s.HoverAt(0, -145);
            Check.Equal(RadialOutcome.None, s.LeftUp(0, -145, out launch), "release without a press");
            Check.That(launch == null, "no launch without a press");
            // A press on the rim of the disc is a press in the ring: it keeps the menu.
            Check.That(s.LeftDown(0, -214) != RadialOutcome.Dismiss, "a press on the rim of the disc");
            Check.That(s.IsOpen, "the rim keeps the menu");
            // A click outside the disc (on the menu's shadow) closes it on the release, so the menu
            // window is still there to take the release; the press alone changes nothing.
            Check.That(s.LeftDown(0, -215) != RadialOutcome.Dismiss, "a press outside the disc");
            Check.That(s.IsOpen, "still open while the button is down");
            Check.Equal(RadialOutcome.Dismiss, s.LeftUp(-215, 5, out launch), "released outside the disc");
            Check.That(!s.IsOpen && launch == null, "dismissed, nothing launched");
            Check.Equal(RadialOutcome.None, s.LeftDown(0, -145), "closed: ignored");
            Check.Equal(RadialOutcome.None, s.LeftUp(0, -145, out launch), "closed: release ignored");

            // Pressed outside, released over an item: neither a dismissal nor a launch.
            s.Open(true);
            s.LeftDown(0, -300);
            Check.That(s.LeftUp(0, -145, out launch) != RadialOutcome.Dismiss && launch == null, "dragged in from outside");
            Check.That(s.IsOpen, "still open");
            // Pressed on an item, released outside: nothing either.
            s.LeftDown(0, -145);
            Check.That(s.LeftUp(0, -300, out launch) != RadialOutcome.Dismiss && launch == null, "dragged out of the disc");
            Check.That(s.IsOpen, "still open after dragging out");
            // A press the state has forgotten (the items changed meanwhile) does not dismiss on its release.
            s.LeftDown(0, -300);
            s.SetEntries(Catalog.DefaultRadial());
            Check.That(s.LeftUp(0, -300, out launch) != RadialOutcome.Dismiss, "a forgotten press does not dismiss");
        }

        // The sticky menu's backdrop: it stays while the menu waits for a click, then for that click's
        // release (at most 2 s); one that failed to show is tried again every 500 ms, three times.
        [VaelaTest]
        public static void BackdropLifetime()
        {
            Check.That(RadialBackdropRules.Keep(10000, -1, false, true), "kept while the menu waits");
            Check.That(!RadialBackdropRules.Keep(10000, -1, true, false), "gone once the menu is not waiting");
            Check.That(RadialBackdropRules.Keep(1400, 1000, true, false), "kept while the dismissing click's button is down");
            Check.That(RadialBackdropRules.Keep(2999, 1000, true, false), "up to 2 s");
            Check.That(!RadialBackdropRules.Keep(3000, 1000, true, true), "never longer than 2 s after the press");
            Check.That(!RadialBackdropRules.Keep(1100, 1000, false, true), "gone once every button is up");
            Check.That(!RadialBackdropRules.ShouldRetry(1499, 1000, 0), "not within 500 ms of the last try");
            Check.That(RadialBackdropRules.ShouldRetry(1500, 1000, 0), "after 500 ms");
            Check.That(RadialBackdropRules.ShouldRetry(1500, 1000, 2), "a third retry");
            Check.That(!RadialBackdropRules.ShouldRetry(100000, 1000, 3), "not a fourth");
        }

        [VaelaTest]
        public static void StateShowsOnlyLaunchableEntries()
        {
            var list = new List<RadialEntry> {
                Entry("builtin", "Terminal", "terminal", ""),
                Entry("app", "", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", ""),      // no name
                Entry("command", "Nothing", "  ", ""),                                       // no command
                Entry("widget", "Clock", "clock", ""),                                       // unknown type
                null,
                Entry("application", "Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "") };
            var s = new RadialMenuState();
            s.SetEntries(list);
            Check.Equal(2, s.Total, "two launchable entries");
            Check.Equal("Calculator", s.Entries[1].Label, "upstream's \"application\" type is accepted");
            list[0].Label = "Changed";
            Check.Equal("Terminal", s.Entries[0].Label, "the state keeps copies");
            Check.That(RadialTypes.IsLaunchable(list[0]), "launchable");
            Check.That(!RadialTypes.IsLaunchable(null), "null");
            Check.Equal("app", RadialTypes.Normalize("Application"), "normalize application");
            Check.Equal("builtin", RadialTypes.Normalize(" BUILTIN "), "normalize builtin");
            Check.Equal("", RadialTypes.Normalize("widget"), "unknown type");
            Check.Equal("Desktop action", RadialTypes.Describe("builtin"), "describe builtin");
            Check.Equal("Application", RadialTypes.Describe("app"), "describe app");
            Check.Equal("Command", RadialTypes.Describe("command"), "describe command");
        }

        // ---- Launching -------------------------------------------------------------------------------

        [VaelaTest]
        public static void LaunchDispatchesByType()
        {
            var fake = new RadialFakeLauncher();
            Check.That(RadialLaunch.Dispatch(Entry("builtin", "Terminal", "terminal", ""), fake), "builtin");
            Check.That(RadialLaunch.Dispatch(Entry("app", "Calculator", @"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", ""), fake), "app");
            Check.That(RadialLaunch.Dispatch(Entry("application", "Notepad", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", ""), fake), "application");
            var cmd = Entry("command", "Build", "msbuild all.sln", "");
            cmd.Terminal = true;
            Check.That(RadialLaunch.Dispatch(cmd, fake), "command in a terminal");
            Check.That(RadialLaunch.Dispatch(Entry("command", "Sync", " robocopy a b ", ""), fake), "command");
            Check.Equal(5, fake.Calls.Count, "five calls");
            Check.Equal("action:terminal", fake.Calls[0], "builtin runs the action");
            Check.Equal(@"app:shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", fake.Calls[1], "app opens the target");
            Check.Equal("app:Microsoft.WindowsNotepad_8wekyb3d8bbwe!App", fake.Calls[2], "application opens the target");
            Check.Equal("command:msbuild all.sln [terminal]", fake.Calls[3], "command with terminal");
            Check.Equal("command: robocopy a b ", fake.Calls[4], "the command line is passed as written");
            Check.That(!RadialLaunch.Dispatch(Entry("widget", "Clock", "clock", ""), fake), "unknown type");
            Check.That(!RadialLaunch.Dispatch(Entry("app", "Nothing", "  ", ""), fake), "empty target");
            Check.That(!RadialLaunch.Dispatch(null, fake), "no entry");
            Check.That(!RadialLaunch.Dispatch(Entry("builtin", "Terminal", "terminal", ""), null), "no launcher");
            Check.Equal(5, fake.Calls.Count, "nothing else was started");
            fake.Result = false;
            Check.That(!RadialLaunch.Dispatch(Entry("app", "Gone", "C:\\gone.exe", ""), fake), "a failed start is reported");
        }

        [VaelaTest]
        public static void ServiceIgnoresCallsWhileClosed()
        {
            var fake = new RadialFakeLauncher();
            var service = new RadialService(fake);
            Check.That(!service.IsOpen, "closed");
            service.Hover(100, 100);
            service.Release(100, 100);
            service.Dismiss();
            Check.That(!service.IsOpen, "still closed");
            Check.Equal(0, fake.Calls.Count, "nothing started");
        }

        [VaelaTest]
        public static void ModuleContract()
        {
            var modules = typeof(RadialModule).Assembly.GetTypes()
                .Where(t => t.Namespace == "Vaela.Radial" && typeof(IVaelaModule).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface).ToList();
            Check.Equal(1, modules.Count, "one module class");
            Check.That(modules[0].IsPublic && modules[0].GetConstructor(Type.EmptyTypes) != null, "public with a parameterless constructor");
            var m = new RadialModule();
            Check.Equal(40, m.Order, "order");
            Check.Equal("Radial", m.Name, "name");
            m.Stop();   // stopping a module that never started is harmless
        }

        // ---- Editing ---------------------------------------------------------------------------------

        [VaelaTest]
        public static void EditsRoundTripThroughConfig()
        {
            var model = new RadialEditModel(new RadialConfigStore());
            Check.Equal(8, model.Entries.Count, "starts with the defaults");
            var target = RadialApps.TargetFor("Microsoft.WindowsNotepad_8wekyb3d8bbwe!App");
            Check.That(model.AddApp("Notepad", target), "add an app: " + model.Error);
            Check.That(Config.Current.Radial != null, "saved to the settings");
            var saved = Config.RadialEntries();
            Check.Equal(9, saved.Count, "nine items");
            var app = saved[8];
            Check.Equal("app", app.Type, "type");
            Check.Equal("Notepad", app.Label, "label");
            Check.Equal(target, app.Target, "target");
            Check.Equal("", app.Icon, "icon follows the app");
            Check.That(!string.IsNullOrEmpty(app.Id), "has an id");

            Config.Load();   // read vaela.json back
            saved = Config.RadialEntries();
            Check.Equal(9, saved.Count, "nine items after reloading");
            Check.Equal(target, saved[8].Target, "target after reloading");
            Check.Equal(app.Id, saved[8].Id, "id after reloading");
            model.Reload();

            Check.That(model.Move(app.Id, -1), "move up");
            saved = Config.RadialEntries();
            Check.Equal(app.Id, saved[7].Id, "moved up");
            Check.Equal("builtin-commands", saved[8].Id, "swapped with its neighbour");
            Check.That(model.Move("builtin-terminal", 1), "move down");
            Check.Equal("builtin-browser", Config.RadialEntries()[0].Id, "Web is first now");

            Check.That(model.AddCommand("Build", "msbuild all.sln", "utilities-terminal", true), "add a command: " + model.Error);
            var cmd = Config.RadialEntries().Last();
            Check.Equal("command", cmd.Type, "command type");
            Check.Equal("Build", cmd.Label, "command label");
            Check.Equal("msbuild all.sln", cmd.Target, "command line");
            Check.Equal("icon:utilities-terminal", cmd.Icon, "icon");
            Check.That(cmd.Terminal, "in a terminal");

            Check.That(model.Update(cmd.Id, " Build all ", "", "msbuild /m all.sln", false, null), "edit the command: " + model.Error);
            cmd = Config.RadialEntries().Last();
            Check.Equal("Build all", cmd.Label, "edited label (trimmed)");
            Check.Equal("msbuild /m all.sln", cmd.Target, "edited command");
            Check.That(!cmd.Terminal, "not in a terminal");
            Check.Equal("", cmd.Icon, "automatic icon");

            var calc = RadialApps.TargetFor("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App");
            Check.That(model.Update(app.Id, "Calculator", "icon:edit", null, false, calc), "point the app item at another app");
            var edited = Config.RadialEntries().First(e => e.Id == app.Id);
            Check.Equal(calc, edited.Target, "new app");
            Check.Equal("icon:edit", edited.Icon, "new icon");
            Check.That(model.Update(app.Id, "Calculator", "icon:edit", null, false, null), "keep the app");
            Check.Equal(calc, Config.RadialEntries().First(e => e.Id == app.Id).Target, "app kept");
            Check.That(model.Update("builtin-files", "Explorer", "", null, false, "terminal"), "change a desktop action");
            var files = Config.RadialEntries().First(e => e.Id == "builtin-files");
            Check.Equal("terminal", files.Target, "new action");
            Check.Equal("Explorer", files.Label, "new name");

            Check.That(model.Remove(app.Id), "remove");
            saved = Config.RadialEntries();
            Check.Equal(9, saved.Count, "eight defaults and the command");
            Check.That(saved.All(e => e.Id != app.Id), "removed");
            Check.Equal(saved.Count, model.Entries.Count, "the model matches the settings");

            model.ResetToDefaults();
            Check.That(Config.Current.Radial == null, "reset stores \"the defaults\"");
            Check.Equal(8, Config.RadialEntries().Count, "eight defaults");
            Check.Equal(8, model.Entries.Count, "the model has the defaults");
            Check.Equal("builtin-terminal", model.Entries[0].Id, "Terminal first again");
            Check.Equal("", model.Error, "no error");
        }

        [VaelaTest]
        public static void EditsValidate()
        {
            var model = new RadialEditModel(new RadialMemoryStore(null));
            int changes = 0;
            model.Changed += delegate { changes++; };
            Check.That(!model.AddCommand("", "echo hi", "", false), "no name");
            Check.Equal("Enter a name and a command.", model.Error, "no name message");
            Check.That(!model.AddCommand("Hello", "   ", "", false), "no command");
            Check.That(!model.AddApp("Gone", " "), "no app");
            Check.That(model.Error.StartsWith("That application is no longer available"), "app message: " + model.Error);
            Check.That(!model.Update("missing", "Name", "", "x", false, null), "unknown item");
            Check.Equal("That menu item no longer exists.", model.Error, "unknown item message");
            Check.That(!model.Update("builtin-terminal", " ", "", null, false, null), "an item needs a name");
            Check.That(!model.AddCommand("Hello", "echo hi", "no-such-icon-xyz", false), "unknown icon");
            Check.That(model.Error.Contains("no-such-icon-xyz"), "unknown icon message: " + model.Error);
            Check.That(!model.Move("builtin-terminal", -1), "the first item cannot move up");
            Check.That(!model.Move("builtin-commands", 1), "the last item cannot move down");
            Check.That(!model.Move("builtin-browser", 2), "moves one step at a time");
            Check.That(!model.Remove("missing"), "removing an unknown item");
            Check.Equal(8, model.Entries.Count, "nothing changed");
            Check.That(changes >= 5, "errors are reported through Changed");
            model.ClearError();
            Check.Equal("", model.Error, "cleared");
            int before = changes;
            model.ClearError();
            Check.Equal(before, changes, "clearing no error raises nothing");
            Check.That(model.AddCommand("Hello", "echo hi", "icon:folder", false), "valid command");
            Check.Equal("", model.Error, "success clears the error");
            Check.Equal("icon:folder", model.Entries.Last().Icon, "prefixed icon name");
            Check.That(model.AddCommand("Hello 2", "echo hi", "system-search", false), "an upstream icon name");
            Check.Equal("icon:system-search", model.Entries.Last().Icon, "bare icon names are stored with the prefix");

            var failing = new RadialEditModel(new RadialFailingStore());
            Check.That(!failing.AddApp("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"), "save failure");
            Check.That(failing.Error.StartsWith("Could not save"), "save failure message: " + failing.Error);
            Check.Equal(8, failing.Entries.Count, "a failed save changes nothing");
            failing.ResetToDefaults();   // logs, does not throw
        }

        [VaelaTest]
        public static void EditsRepairIds()
        {
            var store = new RadialMemoryStore(new[] {
                new RadialEntry { Id = "a", Type = "builtin", Label = "Terminal", Target = "terminal", Icon = "" },
                new RadialEntry { Id = "a", Type = "app", Label = "Calculator", Target = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", Icon = null },
                new RadialEntry { Id = null, Type = "command", Label = null, Target = null, Icon = null } });
            var model = new RadialEditModel(store);
            Check.Equal(3, model.Entries.Count, "three items");
            Check.Equal("a", model.Entries[0].Id, "the first keeps its id");
            Check.Equal(3, model.Entries.Select(e => e.Id).Distinct().Count(), "ids are unique");
            Check.That(model.Entries.All(e => !string.IsNullOrEmpty(e.Id)), "ids are set");
            Check.Equal("", model.Entries[2].Label, "null label");
            Check.Equal("", model.Entries[1].Icon, "null icon");
            Check.That(model.Remove(model.Entries[1].Id), "the repaired item can be removed");
            Check.Equal(2, store.Load().Count, "saved");
            Check.Equal(32, RadialEditModel.NewId().Length, "new ids are GUIDs");
        }

        // ---- Icons -----------------------------------------------------------------------------------

        static void WritePng(string path, int w, int h)
        {
            var pixels = new byte[w * h * 4];
            for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = 0x4f; pixels[i + 1] = 0x6a; pixels[i + 2] = 0xef; pixels[i + 3] = 255; }
            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using (var fs = File.Create(path)) enc.Save(fs);
        }

        [VaelaTest]
        public static void IconImportCopiesImages()
        {
            string stored, error;
            Check.That(RadialIconImport.Import("", out stored, out error) && stored == "", "empty: automatic");
            Check.That(RadialIconImport.Import("  ", out stored, out error) && stored == "", "blank: automatic");
            Check.That(RadialIconImport.Import("folder", out stored, out error), "an icon name");
            Check.Equal("icon:folder", stored, "icon name stored with the prefix");
            Check.That(RadialIconImport.Import("icon:view-grid", out stored, out error), "a prefixed icon name");
            Check.Equal("icon:view-grid", stored, "prefixed name kept");
            Check.That(!RadialIconImport.Import("icon:no-such-icon", out stored, out error), "an unknown icon");
            Check.That(error != null && error.Contains("no-such-icon"), "unknown icon message");

            int before = Directory.GetFiles(Paths.RadialIcons).Length;
            var source = Path.Combine(Paths.Data, "my icon.png");
            WritePng(source, 4, 4);
            Check.That(RadialIconImport.Import(source, out stored, out error), "a PNG: " + error);
            Check.That(RadialIconImport.IsInside(stored, Paths.RadialIcons), "copied into radial-icons: " + stored);
            Check.That(File.Exists(stored), "the copy exists");
            Check.That(!string.Equals(stored, source, StringComparison.OrdinalIgnoreCase), "not the original");
            Check.Equal(".png", Path.GetExtension(stored), "extension kept");
            File.Delete(source);
            Check.That(File.Exists(stored), "the copy survives the original");

            string again;
            Check.That(RadialIconImport.Import(stored, out again, out error), "an image already imported");
            Check.Equal(stored, again, "kept where it is");
            Check.Equal(before + 1, Directory.GetFiles(Paths.RadialIcons).Length, "not copied twice");

            WritePng(source, 2, 2);
            Check.That(RadialIconImport.Import("\"" + source + "\"", out stored, out error), "a quoted path: " + error);
            Check.That(RadialIconImport.Import(new Uri(source).AbsoluteUri, out stored, out error), "a file: URL: " + error);
            Check.That(RadialIconImport.IsInside(stored, Paths.RadialIcons), "URL copied too");

            var fake = Path.Combine(Paths.Data, "fake.png");
            File.WriteAllText(fake, "not a picture");
            Check.That(!RadialIconImport.Import(fake, out stored, out error), "not an image");
            Check.That(error.Contains("readable"), "not an image message: " + error);
            Check.That(!RadialIconImport.Import(Path.Combine(Paths.Data, "missing.png"), out stored, out error), "missing file");

            Check.Equal("folder", RadialIconImport.DisplayText("icon:folder"), "display an icon name");
            Check.Equal("", RadialIconImport.DisplayText(""), "display automatic");
            Check.Equal(@"C:\x.png", RadialIconImport.DisplayText(@"C:\x.png"), "display a path");
            Check.That(RadialIconImport.IsInside(Path.Combine(Paths.RadialIcons, "a.png"), Paths.RadialIcons + "\\"), "inside");
            Check.That(!RadialIconImport.IsInside(Paths.RadialIcons + "-other\\a.png", Paths.RadialIcons), "a sibling folder is not inside");
        }

        [VaelaTest]
        public static void IconFilesAreNotLocked()
        {
            var file = Path.Combine(Paths.Data, "locked.png");
            WritePng(file, 8, 8);
            var src = new RadialIconSource { Kind = RadialIconKind.File, Value = file, Glyph = "app" };
            var b = RadialShellIcons.Load(src, 48);
            Check.That(b != null, "loaded");
            Check.Equal(48, b.PixelHeight, "decoded at the size asked for");
            Check.That(b.IsFrozen, "frozen, so any thread can draw it");
            File.Delete(file);
            Check.That(!File.Exists(file), "the image file is not kept open");
            Check.That(RadialShellIcons.Load(src, 48) == null, "a missing file loads nothing");
            var ico = Path.Combine(Paths.Data, "fake.ico");
            File.WriteAllText(ico, "nope");
            Check.That(RadialShellIcons.Load(new RadialIconSource { Kind = RadialIconKind.File, Value = ico, Glyph = "app" }, 48) == null, "a broken image loads nothing");
        }

        [VaelaTest]
        public static void IconSourceRules()
        {
            var r = RadialIconRules.Resolve(Entry("builtin", "Terminal", "terminal", ""));
            Check.Equal(RadialIconKind.BuiltinApp, r.Kind, "Terminal uses the real app's icon");
            Check.Equal("terminal", r.Value, "Terminal action");
            Check.Equal("utilities-terminal", r.Glyph, "Terminal stand-in glyph");
            Check.Equal("BuiltinApp:terminal", r.Key, "cache key");
            r = RadialIconRules.Resolve(Entry("builtin", "Layout", "cycle-layout", ""));
            Check.Equal(RadialIconKind.Glyph, r.Kind, "other actions use their command icon");
            Check.Equal("view-refresh", r.Value, "Cycle layout's icon");
            r = RadialIconRules.Resolve(Entry("builtin", "Layout", "cycle-layout", "icon:view-grid"));
            Check.Equal(RadialIconKind.Glyph, r.Kind, "icon: names");
            Check.Equal("view-grid", r.Value, "the chosen icon");
            Check.Equal("radial", RadialIconRules.Resolve(Entry("builtin", "Radial", "radial", "")).Value, "the radial action");
            Check.Equal("app", RadialIconRules.Resolve(Entry("builtin", "?", "frobnicate", "")).Value, "an unknown action");

            r = RadialIconRules.Resolve(Entry("app", "Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", ""));
            Check.Equal(RadialIconKind.Shell, r.Kind, "apps use their own icon");
            Check.Equal(@"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", r.Value, "AUMID under AppsFolder");
            Check.Equal("app", r.Glyph, "app stand-in glyph");
            r = RadialIconRules.Resolve(Entry("app", "Tool", @"C:\Tools\tool.exe", ""));
            Check.Equal(@"C:\Tools\tool.exe", r.Value, "an exe path");
            r = RadialIconRules.Resolve(Entry("app", "Link", "\"C:\\Users\\me\\Desktop\\Tool.lnk\"", ""));
            Check.Equal(@"C:\Users\me\Desktop\Tool.lnk", r.Value, "a quoted lnk path");
            r = RadialIconRules.Resolve(Entry("application", "Explorer", @"shell:AppsFolder\Microsoft.Windows.Explorer", ""));
            Check.Equal(@"shell:AppsFolder\Microsoft.Windows.Explorer", r.Value, "an AppsFolder target");

            r = RadialIconRules.Resolve(Entry("command", "Build", "msbuild", ""));
            Check.Equal(RadialIconKind.Glyph, r.Kind, "commands: a glyph");
            Check.Equal("utilities-terminal", r.Value, "commands: the terminal icon");
            r = RadialIconRules.Resolve(Entry("command", "Build", "msbuild", @"C:\pics\a.png"));
            Check.Equal(RadialIconKind.File, r.Kind, "an image file");
            Check.Equal(@"C:\pics\a.png", r.Value, "the image path");
            Check.Equal("utilities-terminal", r.Glyph, "image stand-in glyph");
            r = RadialIconRules.Resolve(Entry("command", "Build", "msbuild", "file:///C:/pics/a%20b.png"));
            Check.Equal(@"C:\pics\a b.png", r.Value, "a file: URL");
            r = RadialIconRules.Resolve(Entry("command", "Build", "msbuild", @"%SystemRoot%\x.png"));
            Check.Equal(RadialIconKind.File, r.Kind, "environment variables");
            Check.That(!r.Value.Contains("%"), "expanded: " + r.Value);
            r = RadialIconRules.Resolve(Entry("app", "Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "folder"));
            Check.Equal(RadialIconKind.Glyph, r.Kind, "a bare icon name");
            Check.Equal("folder", r.Value, "bare name");
            r = RadialIconRules.Resolve(Entry("app", "Search", "x", "system-search"));
            Check.Equal("system-search", r.Value, "upstream icon names work through aliases");
            r = RadialIconRules.Resolve(Entry("command", "Build", "msbuild", "icon:no-such-icon"));
            Check.Equal("utilities-terminal", r.Value, "an unknown icon falls back to the derived one");
            r = RadialIconRules.Resolve(Entry("app", "Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", "no-such-icon"));
            Check.Equal(RadialIconKind.Shell, r.Kind, "an unknown bare name falls back to the app's icon");
            Check.Equal("app", RadialIconRules.Resolve(null).Value, "no entry");
        }

        [VaelaTest]
        public static void DefaultsUseRealAppIcons()
        {
            var defaults = Catalog.DefaultRadial();
            var kinds = defaults.ToDictionary(e => e.Target, e => RadialIconRules.Resolve(e));
            foreach (var action in new[] { "terminal", "browser", "files", "screenshot" })
                Check.Equal(RadialIconKind.BuiltinApp, kinds[action].Kind, action + " shows the real app's icon");
            foreach (var action in new[] { "cycle-layout", "settings", "activities", "commands" })
                Check.Equal(RadialIconKind.Glyph, kinds[action].Kind, action + " shows its line icon");
            foreach (var e in defaults)
            {
                Check.That(RadialTypes.IsLaunchable(e), e.Label + " is launchable");
                Check.That(Icons.Has(RadialIconRules.Resolve(e).Glyph), e.Label + " has a stand-in glyph");
            }
            var files = RadialIconRules.BuiltinCandidates("files").ToList();
            Check.Equal(@"shell:AppsFolder\Microsoft.Windows.Explorer", files[0], "File Explorer's AppsFolder item first");
            Check.That(files[1].EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase), "then explorer.exe");
            Check.That(RadialIconRules.BuiltinCandidates("screenshot").First().Contains("Microsoft.ScreenSketch_8wekyb3d8bbwe!App"), "Snipping Tool");
            Check.That(RadialIconRules.BuiltinCandidates("terminal").Last().EndsWith("powershell.exe", StringComparison.OrdinalIgnoreCase), "PowerShell as the last resort");
            Check.Equal(0, RadialIconRules.BuiltinCandidates("settings").Count(), "no app behind other actions");
        }

        [VaelaTest]
        public static void ShellNamesForTargets()
        {
            Check.Equal(@"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", RadialIconRules.ShellName("Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"), "bare AUMID");
            Check.Equal(@"shell:AppsFolder\MSEdge", RadialIconRules.ShellName("MSEdge"), "bare desktop app id");
            Check.Equal(@"shell:AppsFolder\X!App", RadialIconRules.ShellName(@"shell:AppsFolder\X!App"), "already a shell name");
            Check.Equal(@"C:\Tools\tool.exe", RadialIconRules.ShellName(@" C:\Tools\tool.exe "), "a path");
            Check.Equal(@"\\server\share\tool.exe", RadialIconRules.ShellName(@"\\server\share\tool.exe"), "a UNC path");
            Check.That(RadialIconRules.ShellName("  ") == null, "nothing");
            Check.That(RadialIconRules.IsPath(@"C:\x"), "drive path");
            Check.That(!RadialIconRules.IsPath("folder"), "a name is not a path");
            Check.That(RadialIconRules.AsPath("folder") == null, "AsPath of a name");
        }

        [VaelaTest]
        public static void AppsFolderTargets()
        {
            Check.Equal(@"shell:AppsFolder\Microsoft.WindowsTerminal_8wekyb3d8bbwe!App", RadialApps.TargetFor("Microsoft.WindowsTerminal_8wekyb3d8bbwe!App"), "Store app");
            Check.Equal(@"shell:AppsFolder\{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\cmd.exe", RadialApps.TargetFor(@"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\cmd.exe"), "known folder path");
            Check.Equal(@"shell:AppsFolder\C:\Users\me\AppData\Local\Viber\Viber.exe", RadialApps.TargetFor(@"C:\Users\me\AppData\Local\Viber\Viber.exe"), "absolute path");
            Check.Equal(@"shell:AppsFolder\Microsoft.Windows.Explorer", RadialApps.TargetFor(" Microsoft.Windows.Explorer "), "trimmed");
            Check.Equal("", RadialApps.TargetFor(""), "empty");
            Check.Equal("", RadialApps.TargetFor(null), "null");
            foreach (var id in new[] { "MSEdge", "Microsoft.ScreenSketch_8wekyb3d8bbwe!App", @"{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}\Steam\Steam.exe", "Microsoft.Office.WINWORD.EXE.15" })
                Check.Equal(id, RadialApps.ParsingName(RadialApps.TargetFor(id)), "round trip " + id);
            Check.Equal("X!App", RadialApps.ParsingName(@"shell:appsfolder\X!App"), "case-insensitive prefix");
            Check.Equal("X!App", RadialApps.ParsingName(@"shell:::{4234d49b-0245-4df3-b780-3893943456e1}\X!App"), "CLSID form");
            Check.That(RadialApps.ParsingName(@"C:\Tools\tool.exe") == null, "not an AppsFolder target");
            Check.That(RadialApps.ParsingName(null) == null, "null");
            var calc = new RadialApp { Id = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", Label = "Calculator" };
            Check.Equal(@"shell:AppsFolder\Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", calc.Target, "RadialApp.Target");
        }

        [VaelaTest]
        public static void AppsFolderDescriptions()
        {
            Check.Equal("Store app", RadialApps.Describe("Microsoft.WindowsNotepad_8wekyb3d8bbwe!App"), "AUMID with !");
            Check.Equal("Desktop app", RadialApps.Describe("MSEdge"), "registered desktop app");
            Check.Equal("Desktop app", RadialApps.Describe("Microsoft.Office.WINWORD.EXE.15"), "Office");
            Check.Equal(@"System32\cmd.exe", RadialApps.Describe(@"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\cmd.exe"), "System32");
            Check.Equal(@"Windows\regedit.exe", RadialApps.Describe(@"{F38BF404-1D43-42F2-9305-67DE0B28FC23}\regedit.exe"), "Windows");
            Check.Equal(@"Program Files (x86)\Steam\Steam.exe", RadialApps.Describe(@"{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}\Steam\Steam.exe"), "Program Files (x86)");
            Check.Equal(@"{00000000-0000-0000-0000-000000000000}\x.exe", RadialApps.Describe(@"{00000000-0000-0000-0000-000000000000}\x.exe"), "unknown folder");
            Check.Equal(@"C:\Users\me\AppData\Local\Viber\Viber.exe", RadialApps.Describe(@"C:\Users\me\AppData\Local\Viber\Viber.exe"), "absolute path");
            Check.Equal("", RadialApps.Describe(""), "empty");
        }

        [VaelaTest]
        public static void AppsFolderListing()
        {
            Check.That(!RadialApps.IsListed("Steam Support Center", "http://support.steampowered.com/"), "web links are not apps");
            Check.That(!RadialApps.IsListed("Read me", @"{6D809377-6AF0-444B-8957-A3773F02200E}\App\readme.txt"), "documents are not apps");
            Check.That(!RadialApps.IsListed("Help", @"C:\Program Files\App\help.html"), "web pages are not apps");
            Check.That(RadialApps.IsListed("Word", "Microsoft.Office.WINWORD.EXE.15"), "Office app ids look like file names but are apps");
            Check.That(RadialApps.IsListed("Viber", @"C:\Users\me\AppData\Local\Viber\Viber.exe"), "programs");
            Check.That(RadialApps.IsListed("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"), "Store apps");
            Check.That(!RadialApps.IsListed("", "X!App"), "no name");
            Check.That(!RadialApps.IsListed("X", " "), "no id");
            var apps = RadialApps.Build(new[] {
                new KeyValuePair<string, string>("Notepad", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App"),
                new KeyValuePair<string, string>("calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
                new KeyValuePair<string, string>("Notepad (again)", "microsoft.windowsnotepad_8wekyb3d8bbwe!app"),
                new KeyValuePair<string, string>("Steam Support Center", "http://support.steampowered.com/"),
                new KeyValuePair<string, string>(" Command Prompt ", @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\cmd.exe"),
                new KeyValuePair<string, string>("", "Nameless!App") });
            Check.Equal(3, apps.Count, "duplicates, links and nameless items dropped");
            Check.Equal("calculator", apps[0].Label, "sorted by name, ignoring case");
            Check.Equal("Command Prompt", apps[1].Label, "trimmed");
            Check.Equal("Notepad", apps[2].Label, "the first of a duplicate is kept");
            Check.Equal(@"System32\cmd.exe", apps[1].Description, "description");
            Check.Equal(@"shell:AppsFolder\{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\cmd.exe", apps[1].Target, "target");
            Check.Equal(1, RadialApps.Filter(apps, "NOTE").Count, "search by name");
            Check.Equal("Command Prompt", RadialApps.Filter(apps, "system32")[0].Label, "search by description");
            Check.Equal(2, RadialApps.Filter(apps, "store").Count, "Store apps");
            Check.Equal(3, RadialApps.Filter(apps, "  ").Count, "empty search lists everything");
            Check.Equal(0, RadialApps.Filter(null, "x").Count, "no list");
            var fixedSource = new RadialFixedAppSource(apps);
            fixedSource.Refresh();
            Check.Equal(3, fixedSource.Apps.Count, "fixed source");
            Check.That(new RadialFixedAppSource(null).Apps == null, "a source still loading has no list");
        }

        // Reads this PC's Start menu apps (read-only). The list may be empty where there is no shell.
        [VaelaTest]
        public static void AppsFolderEnumerates()
        {
            var apps = RadialApps.Enumerate();
            Check.That(apps != null, "a list");
            Check.Equal(apps.Count, apps.Select(a => a.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count(), "no duplicates");
            foreach (var a in apps)
            {
                Check.That(!string.IsNullOrWhiteSpace(a.Label) && !string.IsNullOrWhiteSpace(a.Id), "named: " + a.Id);
                Check.That(a.Target.StartsWith(RadialApps.Prefix) && RadialApps.ParsingName(a.Target) == a.Id, "target of " + a.Label);
                Check.That(a.Id.IndexOf("://", StringComparison.Ordinal) < 0, "no web links: " + a.Id);
            }
            for (int i = 1; i < apps.Count; i++)
                Check.That(string.Compare(apps[i - 1].Label, apps[i].Label, StringComparison.CurrentCultureIgnoreCase) <= 0, "sorted at " + apps[i].Label);
        }

        [VaelaTest]
        public static void IconPixelFormats()
        {
            Check.That(RadialIconPixels.Classify(new byte[16]) == null, "an empty bitmap");
            Check.That(RadialIconPixels.Classify(null) == null, "no bitmap");
            var opaque = new byte[] { 10, 20, 30, 0, 40, 50, 60, 0 };
            Check.Equal(PixelFormats.Bgra32, RadialIconPixels.Classify(opaque).Value, "no alpha: opaque");
            Check.Equal((byte)255, opaque[3], "alpha filled in");
            Check.Equal((byte)255, opaque[7], "alpha filled in (2)");
            var premultiplied = new byte[] { 10, 20, 30, 128, 0, 0, 0, 0, 255, 255, 255, 255 };
            Check.Equal(PixelFormats.Pbgra32, RadialIconPixels.Classify(premultiplied).Value, "premultiplied");
            var straight = new byte[] { 200, 20, 30, 128, 0, 0, 0, 0 };
            Check.Equal(PixelFormats.Bgra32, RadialIconPixels.Classify(straight).Value, "straight alpha");
        }

        [VaelaTest]
        public static void IconPixelSizes()
        {
            Check.Equal(48, RadialIconRules.Pixels(36 * RadialMath.HotScale, 1), "menu at 100 %");
            Check.Equal(72, RadialIconRules.Pixels(36 * RadialMath.HotScale, 1.5), "menu at 150 %");
            Check.Equal(96, RadialIconRules.Pixels(36 * RadialMath.HotScale, 2), "menu at 200 %");
            Check.Equal(40, RadialIconRules.Pixels(36, 1), "list at 100 %");
            Check.Equal(64, RadialIconRules.Pixels(36, 1.5), "list at 150 %");
            Check.Equal(256, RadialIconRules.Pixels(500, 1), "the largest size");
            Check.Equal(40, RadialIconRules.Pixels(36, double.NaN), "a bad scale means 100 %");
            Check.Equal(16, RadialIconRules.Pixels(1, 1), "the smallest size");
        }

        // ---- The views (built, never shown) -----------------------------------------------------------

        [VaelaTest]
        public static void MenuViewBuilds()
        {
            var v = new RadialMenuView { Animate = false };
            var page = Numbered(8);
            v.SetItems(page, 48);
            Check.Equal(8, v.ItemCount, "eight bubbles");
            v.SetHot(3, true);
            v.SetHot(9, true);    // out of range: nothing hovered
            v.SetCenter(RadialCenter.For(page[3], 8, false, "Float"));
            v.SetPaging(true, false, true);
            v.PrepareToShow();
            v.PlayOpen();
            Check.Near(1, v.Opacity, 1e-9, "without animations the menu shows at once");
            v.ResetAfterHide();
            Check.Near(0, v.Opacity, 1e-9, "hidden");
            v.SetItems(null, 48);
            Check.Equal(0, v.ItemCount, "no items");
            v.Measure(new Size(RadialMath.Size, RadialMath.Size));
            v.Arrange(new Rect(0, 0, RadialMath.Size, RadialMath.Size));
        }

        [VaelaTest]
        public static void EditorViewNavigates()
        {
            bool sync = RadialShellIcons.Synchronous;
            RadialShellIcons.Synchronous = true;
            try
            {
                var store = new RadialMemoryStore(new[] {
                    Entry("builtin", "Layout", "cycle-layout", "icon:view-grid"),
                    Entry("app", "Missing", @"shell:AppsFolder\Vaela.SelfTest.Missing_0000000000000!App", "icon:app"),
                    Entry("command", "Build", "msbuild all.sln", "icon:utilities-terminal") });
                var model = new RadialEditModel(store);
                var apps = new RadialFixedAppSource(new[] {
                    new RadialApp { Id = "Vaela.SelfTest.Missing_0000000000000!App", Label = "Missing app", Description = "Store app" } });
                var view = new RadialEditorView(model, apps, null);
                Check.Equal(RadialEditorView.MenuPage, view.Page, "starts on the item list");
                view.PreviewAppPicker("missing");
                Check.Equal(RadialEditorView.AppsPage, view.Page, "the app picker");
                view.BeginEdit(model.Entries[2]);
                Check.Equal(RadialEditorView.ItemPage, view.Page, "editing the command");
                Check.Equal(model.Entries[2].Id, view.EditingId, "the edited item");
                view.BeginEdit(model.Entries[1]);
                view.BeginEdit(model.Entries[0]);
                view.ShowMenu();
                Check.Equal(RadialEditorView.MenuPage, view.Page, "back to the list");
                view.PreviewNewCommand("Hello", "echo hi", "folder", true);
                Check.Equal("", view.EditingId, "a new command");
                model.Fail("Something went wrong.");
                model.ClearError();
                model.Remove(model.Entries[0].Id);
                Check.Equal(2, store.Load().Count, "the list follows the model");
                view.Detach();
            }
            finally { RadialShellIcons.Synchronous = sync; }
        }
    }
}
