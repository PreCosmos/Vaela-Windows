// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace Vaela.Radial
{
    // Geometry of the radial menu, from upstream Main.qml: a 440 x 440 DIP surface with a 428 DIP
    // disc, items centred on a circle of radius 145 (item 0 at the top, then clockwise), a 132 DIP
    // hub, and a hot ring from 72 to 214 DIP around the centre. Pure; no Win32 or WPF state.
    public static class RadialMath
    {
        public const double Size = 440, Center = 220;
        public const double DiscDiameter = 428, RingDiameter = 290, HubDiameter = 132;
        public const double ItemRadius = 145, ItemWidth = 110, ItemHeight = 98, BubbleSize = 64, HotScale = 1.22;
        public const double HotInner = 72, HotOuter = 214;

        // Main.qml radialHot(): the item under a point given relative to the centre (DIPs), or -1 for
        // the hub, outside the ring, or an empty page.
        public static int Hot(double dx, double dy, int count)
        {
            if (count <= 0 || double.IsNaN(dx) || double.IsNaN(dy) || double.IsInfinity(dx) || double.IsInfinity(dy)) return -1;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            if (distance < HotInner || distance > HotOuter) return -1;
            // Same operations in the same order as the JavaScript, so boundaries fall the same way.
            double v = (Math.Atan2(dx, -dy) + 2 * Math.PI) / (2 * Math.PI / count);
            long index = (long)JsRound(v);
            return (int)(((index % count) + count) % count);
        }

        // JavaScript's Math.round: halves go up (towards +infinity), unlike Math.Round's banker's rounding.
        public static double JsRound(double v)
        {
            double f = Math.Floor(v);
            return v - f >= 0.5 ? f + 1 : f;
        }

        // An item's angle: 0 at the top, clockwise.
        public static double Angle(int index, int count)
        {
            return index * 2 * Math.PI / Math.Max(1, count);
        }

        // The centre of an item's bubble, in surface DIPs.
        public static Point ItemCenter(int index, int count)
        {
            double a = Angle(index, count);
            return new Point(Center + ItemRadius * Math.Sin(a), Center - ItemRadius * Math.Cos(a));
        }

        // The top-left corner of an item's 110 x 98 box (the bubble on top, the label below it).
        public static Point ItemOrigin(int index, int count)
        {
            var c = ItemCenter(index, count);
            return new Point(c.X - ItemWidth / 2, c.Y - BubbleSize / 2);
        }

        // Where the surface goes on screen: centred on (x, y) and kept inside the work area, in
        // physical pixels (upstream Bridge::layer clamps the same way). Size = 440 DIP x scale.
        public static RECT Place(int x, int y, RECT workArea, double scale)
        {
            if (double.IsNaN(scale) || scale <= 0) scale = 1;
            int size = (int)Math.Round(Size * scale);
            int left = Clamp(x - size / 2, workArea.Left, Math.Max(workArea.Left, workArea.Right - size));
            int top = Clamp(y - size / 2, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - size));
            return RECT.FromXYWH(left, top, size, size);
        }

        // A physical screen point as DIPs from the centre of a surface placed at the given rectangle.
        public static Vector FromCenter(int x, int y, RECT surface)
        {
            double s = surface.Width > 0 ? surface.Width / Size : 1;
            return new Vector((x - surface.Left) / s - Center, (y - surface.Top) / s - Center);
        }

        public static double Distance(double dx, double dy) { return Math.Sqrt(dx * dx + dy * dy); }

        static int Clamp(int v, int lo, int hi) { return v < lo ? lo : v > hi ? hi : v; }
    }

    // Eight items per page; a menu with more gets pages (Main.qml radialItems / radialPage).
    public static class RadialPaging
    {
        public const int PerPage = 8;

        public static int PageCount(int total) { return total <= 0 ? 1 : (total + PerPage - 1) / PerPage; }

        public static int Clamp(int page, int total) { return Math.Max(0, Math.Min(page, PageCount(total) - 1)); }

        public static List<T> Slice<T>(IList<T> all, int page)
        {
            var result = new List<T>();
            if (all == null) return result;
            int start = Math.Max(0, page) * PerPage;
            for (int i = start; i < all.Count && i < start + PerPage; i++) result.Add(all[i]);
            return result;
        }

        // The arrows beside the gear show only for more than eight items.
        public static bool ShowArrows(int total) { return total > PerPage; }
        public static bool CanGoBack(int page) { return page > 0; }
        public static bool CanGoForward(int page, int total) { return (page + 1) * PerPage < total; }
    }

    // Entry types. Config stores "builtin", "app" and "command"; upstream's "application" is read as "app".
    public static class RadialTypes
    {
        public const string Builtin = "builtin", App = "app", Command = "command";

        public static string Normalize(string type)
        {
            var t = (type ?? "").Trim().ToLowerInvariant();
            if (t == "application") return App;
            return t == Builtin || t == App || t == Command ? t : "";
        }

        // The second line of an editor row (RadialEditor.qml).
        public static string Describe(string type)
        {
            switch (Normalize(type))
            {
                case App: return "Application";
                case Command: return "Command";
                case Builtin: return "Desktop action";
                default: return "Unknown item";
            }
        }

        // Whether the menu can show and run an entry: a known type, a name and a target.
        public static bool IsLaunchable(RadialEntry e)
        {
            return e != null && Normalize(e.Type) != "" && !string.IsNullOrWhiteSpace(e.Label) && !string.IsNullOrWhiteSpace(e.Target);
        }
    }

    // What the hub in the middle shows (Main.qml hub column).
    public sealed class RadialCenterText
    {
        public bool ShowMark;          // the Vaela mark (nothing hovered, items exist)
        public bool ShowTitle;         // the hovered item's name, or "Empty menu"
        public string Title = "";
        public string Subtitle = "";   // "Release to open", the layout's name, or "Add items with ⚙"
    }

    public static class RadialCenter
    {
        public const string ReleaseHint = "Release to open";
        public const string ClickHint = "Click to open";
        public const string EmptyTitle = "Empty menu";
        public const string EmptyHint = "Add items with ⚙";

        // sticky: the menu is waiting for a left click (opened from the keyboard, or the right button
        // was released away from the items), where "Release to open" would not be true.
        public static RadialCenterText For(RadialEntry hot, int total, bool sticky, string layoutName)
        {
            var t = new RadialCenterText();
            if (hot != null)
            {
                t.ShowTitle = true;
                t.Title = hot.Label ?? "";
                t.Subtitle = sticky ? ClickHint : ReleaseHint;
            }
            else if (total > 0)
            {
                t.ShowMark = true;
                t.Subtitle = layoutName ?? "";
            }
            else
            {
                t.ShowTitle = true;
                t.Title = EmptyTitle;
                t.Subtitle = EmptyHint;
            }
            return t;
        }
    }

    public enum RadialOutcome { None, Changed, Launch, Dismiss, Sticky }

    // The menu's state machine (Main.qml open()/radial-hover/radial-release plus the item clicks).
    // Coordinates are DIPs relative to the surface's centre.
    //   held:   opened by holding the right button; Hover follows the pointer; releasing over an item
    //           launches it, releasing anywhere else keeps the menu open (it becomes sticky).
    //   sticky: opened from the keyboard or released away from the items; hovering highlights, a left
    //           click on an item launches it, a click outside the disc closes it.
    // Clicks act on the release, so the menu is still there to take it: a window closed during the
    // press would leave the release to the window below.
    public sealed class RadialMenuState
    {
        List<RadialEntry> entries = new List<RadialEntry>();
        int pressed = -1;
        bool pressedOutside;   // the left press was outside the disc

        public RadialMenuState() { Hot = -1; }

        public bool IsOpen { get; private set; }
        public bool Sticky { get; private set; }
        public int Hot { get; private set; }     // index on the current page, -1 for none
        public int Page { get; private set; }

        public IList<RadialEntry> Entries { get { return entries.AsReadOnly(); } }
        public int Total { get { return entries.Count; } }
        public List<RadialEntry> PageItems { get { return RadialPaging.Slice(entries, Page); } }

        public RadialEntry HotEntry
        {
            get
            {
                var items = PageItems;
                return Hot >= 0 && Hot < items.Count ? items[Hot] : null;
            }
        }

        // The items the menu shows: only launchable ones. Keeps the page when it still exists (upstream onEntriesChanged).
        public void SetEntries(IEnumerable<RadialEntry> list)
        {
            entries = (list ?? Enumerable.Empty<RadialEntry>()).Where(RadialTypes.IsLaunchable).Select(e => e.Clone()).ToList();
            Hot = -1;
            ForgetPress();
            Page = RadialPaging.Clamp(Page, entries.Count);
        }

        public void Open(bool sticky)
        {
            IsOpen = true;
            Sticky = sticky;
            Hot = -1;
            Page = 0;
            ForgetPress();
        }

        public void Close()
        {
            IsOpen = false;
            Sticky = false;
            Hot = -1;
            ForgetPress();
        }

        void ForgetPress()
        {
            pressed = -1;
            pressedOutside = false;
        }

        // Returns whether the hovered item changed.
        public bool HoverAt(double dx, double dy)
        {
            if (!IsOpen) return false;
            int h = RadialMath.Hot(dx, dy, PageItems.Count);
            if (h == Hot) return false;
            Hot = h;
            return true;
        }

        public bool ClearHot()
        {
            if (Hot < 0) return false;
            Hot = -1;
            return true;
        }

        // The right button was released at a point.
        public RadialOutcome Release(double dx, double dy, out RadialEntry launch)
        {
            launch = null;
            if (!IsOpen) return RadialOutcome.None;
            bool changed = HoverAt(dx, dy);
            var e = HotEntry;
            if (e != null)
            {
                launch = e;
                Close();
                return RadialOutcome.Launch;
            }
            if (!Sticky)
            {
                Sticky = true;
                return RadialOutcome.Sticky;
            }
            return changed ? RadialOutcome.Changed : RadialOutcome.None;
        }

        // A left button press: remembers the item under it, or that it was outside the disc.
        public RadialOutcome LeftDown(double dx, double dy)
        {
            if (!IsOpen) return RadialOutcome.None;
            bool changed = HoverAt(dx, dy);
            pressedOutside = RadialMath.Distance(dx, dy) > RadialMath.HotOuter;
            pressed = pressedOutside ? -1 : Hot;
            return changed ? RadialOutcome.Changed : RadialOutcome.None;
        }

        // A left button release: launches the item when it is the one the press started on; a click
        // outside the disc (pressed and released there) closes the menu.
        public RadialOutcome LeftUp(double dx, double dy, out RadialEntry launch)
        {
            launch = null;
            if (!IsOpen) return RadialOutcome.None;
            bool outside = pressedOutside && RadialMath.Distance(dx, dy) > RadialMath.HotOuter;
            if (outside)
            {
                Close();
                return RadialOutcome.Dismiss;
            }
            bool changed = HoverAt(dx, dy);
            int p = pressed;
            ForgetPress();
            var e = HotEntry;
            if (p >= 0 && p == Hot && e != null)
            {
                launch = e;
                Close();
                return RadialOutcome.Launch;
            }
            return changed ? RadialOutcome.Changed : RadialOutcome.None;
        }

        public bool NextPage()
        {
            if (!RadialPaging.CanGoForward(Page, Total)) return false;
            Page++;
            Hot = -1;
            ForgetPress();
            return true;
        }

        public bool PreviousPage()
        {
            if (!RadialPaging.CanGoBack(Page)) return false;
            Page--;
            Hot = -1;
            ForgetPress();
            return true;
        }

        public RadialCenterText Center(string layoutName)
        {
            return RadialCenter.For(HotEntry, Total, Sticky, layoutName);
        }
    }

    // When the sticky menu's backdrop (the layer that catches a click away from the menu) goes, and
    // when the menu's poll brings back one that is missing. Times are milliseconds from any
    // monotonic clock.
    public static class RadialBackdropRules
    {
        // A backdrop that took a press stays for that click's release, but never longer than this.
        public const long ClickLimitMs = 2000;
        // A missing backdrop is tried again at most this often, and at most this many times while
        // the menu waits for a click (every try builds a window; one that keeps failing is given up).
        public const long RetryEveryMs = 500;
        public const int MaxRetries = 3;

        // The watchdog's question. pressedAt: when the press that closed the menu came, or -1 for
        // none; anyButtonDown: a mouse button is still held; wanted: the menu is open and sticky.
        public static bool Keep(long now, long pressedAt, bool anyButtonDown, bool wanted)
        {
            if (pressedAt >= 0) return anyButtonDown && now - pressedAt < ClickLimitMs;
            return wanted;
        }

        // Whether the poll should show the missing backdrop again now. lastTry: when it was last
        // shown or tried; retries: the poll's tries since the menu began waiting for a click.
        public static bool ShouldRetry(long now, long lastTry, int retries)
        {
            return retries < MaxRetries && now - lastTry >= RetryEveryMs;
        }
    }

    // Runs entries. Injectable so the dispatch can be tested without starting anything.
    public interface IRadialLauncher
    {
        bool RunAction(string action);                  // builtin: an action id (Catalog.Commands, "radial")
        bool OpenApp(string target);                    // app: shell:AppsFolder\<id>, an AUMID, or an .exe / .lnk path
        bool RunCommand(string command, bool terminal); // command: a cmd.exe command line
    }

    public static class RadialLaunch
    {
        // Returns false when nothing could be started (unknown type, empty target, or the launcher failed).
        public static bool Dispatch(RadialEntry e, IRadialLauncher launcher)
        {
            if (e == null || launcher == null) return false;
            var target = (e.Target ?? "").Trim();
            if (target.Length == 0) return false;
            switch (RadialTypes.Normalize(e.Type))
            {
                case RadialTypes.Builtin: return launcher.RunAction(target);
                case RadialTypes.App: return launcher.OpenApp(target);
                case RadialTypes.Command: return launcher.RunCommand(e.Target, e.Terminal);
            }
            return false;
        }
    }

    // The real launcher: Core's Actions and Launcher.
    public sealed class RadialCoreLauncher : IRadialLauncher
    {
        public bool RunAction(string action)
        {
            AllowForeground();
            Actions.Run(action, IntPtr.Zero);
            return true;
        }

        public bool OpenApp(string target)
        {
            AllowForeground();
            return Launcher.OpenApp(target);
        }

        public bool RunCommand(string command, bool terminal)
        {
            AllowForeground();
            return Launcher.RunCommand(command, terminal);
        }

        // The menu never takes focus, so pass on the right to come to the front (ASFW_ANY) to what
        // Vaela starts; otherwise a launched app may open behind the active one.
        static void AllowForeground()
        {
            try { Native.AllowSetForegroundWindow(-1); } catch { }
        }
    }
}
