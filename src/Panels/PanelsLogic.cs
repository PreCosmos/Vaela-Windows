// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;

namespace Vaela.Panels
{
    // ---------------------------------------------------------------------------------------------
    // The decisions behind the workspace bar, the layout switch and Quick Commands. Nothing here
    // calls Win32 or shows a window: the self-tests drive it with plain numbers.
    // ---------------------------------------------------------------------------------------------

    // Where the edge panels go. Rectangles are physical pixels; sizes in DIPs are multiplied by the
    // monitor's Scale (upstream's logical pixels are DIPs here).
    public static class PanelsGeometry
    {
        // Workspace bar (Main.qml tabsWindow): 276 wide when open; its panel is inset 10, 8 on the right.
        public const double BarWidth = 276;
        public const double BarInsetLeft = 10, BarInsetTop = 10, BarInsetRight = 8, BarInsetBottom = 10;
        // The collapsed bar's handle: 4x56, 3 in from the right edge, vertically centred.
        public const double BarHandleWidth = 4, BarHandleHeight = 56, BarHandleInset = 3;
        // The pointer reveals the bar when it is pushed against the monitor's right edge: within
        // this many pixels of it...
        public const int EdgeZonePx = 2;
        // ...or within this many DIPs when another monitor continues to the right, where the
        // pointer does not stop at the edge.
        public const double NeighbourZoneDip = 6;

        // Layout switch (Main.qml topWindow, shell.cpp Bridge::layer): a 160x6 strip on the top edge
        // whose right side is 150 in from the right edge (clear of a maximized window's caption
        // buttons), with a 56x4 handle 1 below the top. Open: a 30-high pill inset 4 from the right
        // and the top of a 38-high window that grows leftwards from the same anchor.
        public const double StripWidth = 160, StripHeight = 6, SwitchRightMargin = 150;
        public const double HandleWidth = 56, HandleHeight = 4, HandleTop = 1;
        public const double SwitchHeight = 38, PillHeight = 30, PillInset = 4;

        public static int Px(double dip, double scale)
        {
            return (int)Math.Round(dip * (scale > 0 ? scale : 1), MidpointRounding.AwayFromZero);
        }

        // The part of the monitor the panels keep to: the work area (without the taskbar), else the
        // whole monitor.
        public static RECT Usable(RECT bounds, RECT work)
        {
            var w = work.Intersect(bounds);
            return w.IsEmpty ? bounds : w;
        }

        // Upstream: min(Screen.height - 120, max(170, count * 66 + 118)), in DIPs.
        public static double BarHeight(double monitorHeightDip, int count)
        {
            return Math.Min(monitorHeightDip - 120, Math.Max(170, Math.Max(0, count) * 66 + 118));
        }

        // The open bar's window: flush with the right edge of the work area (the taskbar may be on
        // the right), vertically centred on the monitor, kept inside the work area.
        public static RECT BarRect(RECT bounds, RECT work, double scale, int count)
        {
            if (scale <= 0) scale = 1;
            var area = Usable(bounds, work);
            int w = Math.Max(1, Math.Min(Px(BarWidth, scale), area.Width));
            int h = Px(BarHeight(bounds.Height / scale, count), scale);
            h = Math.Max(1, Math.Min(h, area.Height));
            int top = bounds.Top + (bounds.Height - h) / 2;
            if (top + h > area.Bottom) top = area.Bottom - h;
            if (top < area.Top) top = area.Top;
            return new RECT(area.Right - w, top, area.Right, top + h);
        }

        // The panel inside the bar's window (without its transparent margins).
        public static RECT BarPanelRect(RECT bar, double scale)
        {
            return new RECT(bar.Left + Px(BarInsetLeft, scale), bar.Top + Px(BarInsetTop, scale),
                            bar.Right - Px(BarInsetRight, scale), bar.Bottom - Px(BarInsetBottom, scale));
        }

        // Where resting the pointer reveals the bar: the last pixels before the monitor's right edge
        // (where the pointer is pushed against it), level with the bar.
        public static RECT EdgeZone(RECT bounds, RECT bar, int zonePx)
        {
            return new RECT(bounds.Right - Math.Max(1, zonePx), bar.Top, bounds.Right, bar.Bottom);
        }

        // The width of the reveal zone: EdgeZonePx, or wider when another monitor touches the right
        // edge level with the bar (others: the other monitors' bounds).
        public static int ZoneWidth(RECT bounds, RECT bar, IEnumerable<RECT> others, double scale)
        {
            if (others != null)
                foreach (var o in others)
                    if (Math.Abs(o.Left - bounds.Right) <= 1 && o.Top < bar.Bottom && o.Bottom > bar.Top)
                        return Math.Max(EdgeZonePx, Px(NeighbourZoneDip, scale));
            return EdgeZonePx;
        }

        // Where the pointer keeps the open bar open: the bar, plus the strip between it and the
        // monitor's edge when a taskbar on the right lies in between.
        public static RECT BarKeepRect(RECT bounds, RECT bar)
        {
            return new RECT(bar.Left, bar.Top, Math.Max(bar.Right, bounds.Right), bar.Bottom);
        }

        // The right side of the layout switch: 150 in from the right edge of the work area, which is
        // where a maximized window's caption buttons end.
        static int SwitchRight(RECT area, double scale) { return area.Right - Px(SwitchRightMargin, scale); }

        // The collapsed switch: the strip the pointer hovers to open it.
        public static RECT SwitchStrip(RECT bounds, RECT work, double scale)
        {
            var area = Usable(bounds, work);
            int right = SwitchRight(area, scale);
            return new RECT(right - Px(StripWidth, scale), area.Top, right, area.Top + Math.Max(1, Px(StripHeight, scale)));
        }

        // The open switch's width in DIPs: the pill and its inset (upstream implicitWidth + 8), never
        // narrower than the strip.
        public static double SwitchWidth(double pillWidthDip)
        {
            return Math.Max(StripWidth, Math.Ceiling(Math.Max(0, pillWidthDip)) + 2 * PillInset);
        }

        // The switch's window (open size; collapsed it shows only the handle at its top right).
        public static RECT SwitchRect(RECT bounds, RECT work, double scale, double pillWidthDip)
        {
            var area = Usable(bounds, work);
            int right = SwitchRight(area, scale);
            return new RECT(right - Px(SwitchWidth(pillWidthDip), scale), area.Top, right, area.Top + Px(SwitchHeight, scale));
        }

        // The pill inside the open switch's window.
        public static RECT PillRect(RECT window, double scale, double pillWidthDip)
        {
            int right = window.Right - Px(PillInset, scale);
            int top = window.Top + Px(PillInset, scale);
            return new RECT(right - Px(Math.Ceiling(pillWidthDip), scale), top, right, top + Px(PillHeight, scale));
        }

        // Whether (x, y) is within margin pixels of r: the pointer is getting close, so poll faster.
        public static bool Near(RECT r, int x, int y, int margin)
        {
            return x >= r.Left - margin && x < r.Right + margin && y >= r.Top - margin && y < r.Bottom + margin;
        }

        // An in-panel menu (upstream Menu.popup(): at the pointer, kept inside its window): the top
        // left corner at the click, pushed inside the area with a margin, above the click when there
        // is no room below.
        public static Point MenuOrigin(Point click, Size menu, Size area, double margin)
        {
            double x = click.X, y = click.Y;
            if (x + menu.Width > area.Width - margin) x = area.Width - margin - menu.Width;
            if (x < margin) x = margin;
            if (y + menu.Height > area.Height - margin) y = click.Y - menu.Height;
            if (y + menu.Height > area.Height - margin) y = area.Height - margin - menu.Height;
            if (y < margin) y = margin;
            return new Point(x, y);
        }
    }

    public enum PanelsEdgeState { Collapsed, Arming, Open, Leaving }

    // Opens a panel when the pointer rests in its trigger zone and closes it a moment after the
    // pointer leaves (upstream: the HoverHandler and collapse Timer of the bar and the switch).
    // Fed one pointer sample at a time; times are milliseconds from any monotonic clock.
    public sealed class PanelsEdgeTrigger
    {
        readonly int revealDelay, collapseDelay;
        PanelsEdgeState state;
        long since;

        // revealDelayMs: how long the pointer must rest in the zone with no button held (0: at once).
        // collapseDelayMs: how long after the pointer leaves the panel it closes.
        public PanelsEdgeTrigger(int revealDelayMs, int collapseDelayMs)
        {
            revealDelay = Math.Max(0, revealDelayMs);
            collapseDelay = Math.Max(0, collapseDelayMs);
        }

        public PanelsEdgeState State { get { return state; } }
        public bool IsOpen { get { return state == PanelsEdgeState.Open || state == PanelsEdgeState.Leaving; } }
        public int RevealDelay { get { return revealDelay; } }
        public int CollapseDelay { get { return collapseDelay; } }

        // One sample. inZone: the pointer is in the trigger zone; over: it is over the open panel;
        // button: a mouse button is held (a drag, a gesture), which never opens the panel; hold:
        // something keeps the panel open (its menu, a rename). Returns whether IsOpen changed.
        public bool Update(long now, bool inZone, bool over, bool button, bool hold)
        {
            bool was = IsOpen;
            switch (state)
            {
                case PanelsEdgeState.Collapsed:
                    if (inZone && !button)
                    {
                        state = PanelsEdgeState.Arming;
                        since = now;
                        if (revealDelay == 0) state = PanelsEdgeState.Open;
                    }
                    break;
                case PanelsEdgeState.Arming:
                    if (!inZone || button) state = PanelsEdgeState.Collapsed;
                    else if (now - since >= revealDelay) state = PanelsEdgeState.Open;
                    break;
                case PanelsEdgeState.Open:
                    if (!hold && !over) { state = PanelsEdgeState.Leaving; since = now; }
                    break;
                case PanelsEdgeState.Leaving:
                    if (hold || over) state = PanelsEdgeState.Open;
                    else if (now - since >= collapseDelay) state = PanelsEdgeState.Collapsed;
                    break;
            }
            return was != IsOpen;
        }

        // Back to collapsed at once (the panel was hidden: full screen, paused, monitors changed).
        public void Reset() { state = PanelsEdgeState.Collapsed; }
    }

    // Whether the edge panels' pointer poll (and with it the full-screen checks) runs: only while a
    // panel can show, so not while Vaela is paused (the panels are hidden then), nor without panels.
    public static class PanelsPoll
    {
        public static bool Runs(bool running, bool paused, int panels)
        {
            return running && !paused && panels > 0;
        }
    }

    // The keys that move through the Quick Commands list.
    public enum PanelsNavKey { Up, Down, PageUp, PageDown, Home, End }

    // The selected row of a list driven from the keyboard (upstream ListView currentIndex): the
    // first row after every change of the list, clamped at both ends (no wrapping), -1 when empty.
    public sealed class PanelsListNav
    {
        int count, current = -1;

        public int Count { get { return count; } }
        public int Current { get { return current; } }

        public void Reset(int newCount)
        {
            count = Math.Max(0, newCount);
            current = count > 0 ? 0 : -1;
        }

        public void Select(int index)
        {
            current = count == 0 ? -1 : Math.Max(0, Math.Min(count - 1, index));
        }

        // Returns whether the selection moved. pageSize: rows that fit in the list (at least 1).
        public bool Move(PanelsNavKey key, int pageSize)
        {
            if (count == 0) return false;
            int page = Math.Max(1, pageSize), old = current, next = current < 0 ? 0 : current;
            switch (key)
            {
                case PanelsNavKey.Up: next = current < 0 ? 0 : current - 1; break;
                case PanelsNavKey.Down: next = current < 0 ? 0 : current + 1; break;
                case PanelsNavKey.PageUp: next -= page; break;
                case PanelsNavKey.PageDown: next += page; break;
                case PanelsNavKey.Home: next = 0; break;
                case PanelsNavKey.End: next = count - 1; break;
            }
            Select(next);
            return current != old;
        }
    }

    // One row of Quick Commands: a command (Action) or a system page (Page).
    public sealed class PanelsCommandEntry
    {
        public string Label = "", Icon = "", Action = "", Keys = "", Hint = "";
        public SystemPage Page;
        public string Haystack = "";   // what the search matches: the label (and the action id), lower case
        public bool IsPage { get { return Page != null; } }
        public override string ToString() { return Label; }
    }

    // The Quick Commands list (Main.qml: root.commands without "Disabled", filtered by the label),
    // followed by the system pages (Windows Settings pages, Vaela's own shortcuts page).
    public static class PanelsCommandList
    {
        public static List<PanelsCommandEntry> Build()
        {
            var list = new List<PanelsCommandEntry>();
            foreach (var c in Catalog.QuickCommands)
                list.Add(new PanelsCommandEntry
                {
                    Label = c.Label, Icon = string.IsNullOrEmpty(c.Icon) ? "go-next" : c.Icon, Action = c.Action,
                    Keys = KeysFor(c.Action), Hint = "",
                    // The action id too, so upstream's names still find renamed commands
                    // ("activities" finds Task View, "system" finds Windows Settings).
                    Haystack = (c.Label + " " + c.Action.Replace('-', ' ')).ToLowerInvariant()
                });
            foreach (var p in Catalog.SystemPages)
                list.Add(new PanelsCommandEntry
                {
                    Label = p.Label, Icon = p.Icon, Page = p, Action = "", Keys = "",
                    Hint = p.Target.StartsWith("vaela:", StringComparison.Ordinal) ? "Vaela Settings" : "Windows Settings",
                    Haystack = p.Label.ToLowerInvariant()
                });
            return list;
        }

        // The keys that run an action, for the key caps: a global shortcut first, else a layout
        // key; "" when it has none (or the user removed them).
        public static string KeysFor(string action)
        {
            if (string.IsNullOrEmpty(action)) return "";
            foreach (var layoutKeys in new[] { false, true })
                foreach (var s in Catalog.Shortcuts)
                {
                    if (s.IsLayoutKey != layoutKeys || s.Action != action) continue;
                    var keys = KeyCombo.Normalize(Config.ShortcutKeys(s.Id));
                    if (keys != "") return keys;
                }
            return "";
        }

        // Upstream keeps the commands whose label contains the search text (any case), in catalogue
        // order. Here every word typed must appear, in any order.
        public static List<PanelsCommandEntry> Filter(IEnumerable<PanelsCommandEntry> all, string query)
        {
            var terms = (query ?? "").ToLowerInvariant().Split(new[] { ' ', '\t', '\u00a0' }, StringSplitOptions.RemoveEmptyEntries);
            return all.Where(e => e != null && terms.All(t => (e.Haystack ?? "").Contains(t))).ToList();
        }

        // One cap per key of a combination: "Win+Ctrl+Left" -> Win, Ctrl, ←.
        public static List<string> KeyCaps(string combo)
        {
            var caps = new List<string>();
            KeyCombo c;
            if (!KeyCombo.TryParse(combo, out c)) return caps;
            if ((c.Mods & Mods.Win) != 0) caps.Add("Win");
            if ((c.Mods & Mods.Ctrl) != 0) caps.Add("Ctrl");
            if ((c.Mods & Mods.Alt) != 0) caps.Add("Alt");
            if ((c.Mods & Mods.Shift) != 0) caps.Add("Shift");
            caps.Add(KeyLabel(KeyCombo.KeyName(c.Vk)));
            return caps;
        }

        static string KeyLabel(string name)
        {
            switch (name)
            {
                case "Left": return "←";
                case "Right": return "→";
                case "Up": return "↑";
                case "Down": return "↓";
                case "Plus": return "+";
                case "Minus": return "-";
                case "MouseBack": return "Mouse Back";
                case "MouseForward": return "Mouse Forward";
                default: return name;
            }
        }
    }

    // Texts the workspace bar shows (Main.qml tabs).
    public static class PanelsText
    {
        // "Scrollable · 0 windows", "Float · 1 window".
        public static string TabDetail(LayoutMode mode, int windows)
        {
            return Layouts.Name(mode) + " · " + windows.ToString(CultureInfo.InvariantCulture) + (windows == 1 ? " window" : " windows");
        }

        // The tab's tooltip: its window titles, one per line, or "Empty workspace".
        public static string TabTooltip(IList<string> titles)
        {
            if (titles == null || titles.Count == 0) return "Empty workspace";
            return string.Join("\n", titles.Select(t => string.IsNullOrWhiteSpace(t) ? "Untitled window" : t.Trim()));
        }

        // The number in a tab's circle (upstream: the desktop's 1-based number).
        public static string Number(int index) { return (index + 1).ToString(CultureInfo.InvariantCulture); }
    }
}
