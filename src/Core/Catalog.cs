// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;

namespace Vaela
{
    public sealed class CommandInfo
    {
        public string Label, Action, Icon;
        public CommandInfo(string label, string action, string icon) { Label = label; Action = action; Icon = icon; }
    }

    public sealed class StrokeInfo
    {
        public string Stroke, Arrows;
        public StrokeInfo(string stroke, string arrows) { Stroke = stroke; Arrows = arrows; }
    }

    public sealed class SystemPage
    {
        public string Label, Icon, Target;   // Target: an ms-settings: URI, or "vaela:<section>" for Vaela's own Settings
        public SystemPage(string label, string icon, string target) { Label = label; Icon = icon; Target = target; }
    }

    public sealed class ShortcutDef
    {
        public string Id, Label, DefaultKeys, Action;
        public string Group;          // the heading Settings lists it under
        public bool IsLayoutKey;      // only active in the layouts below, and takes priority over Windows' own keys there
        public bool Tiled, Scrollable;
        public string LayoutNote { get { return !IsLayoutKey ? null : Tiled ? "Auto Tiling and Scrollable" : "Scrollable"; } }
    }

    // Upstream's fixed lists (src/Main.qml, src/plugin.cpp, src/shortcuts.h, src/radialmenu.cpp),
    // with Windows equivalents where Plasma's had no meaning on Windows.
    public static class Catalog
    {
        // Commands for Quick Commands and the gesture action choosers (Main.qml "commands").
        // "Disabled" (action "") is only offered for gestures.
        public static readonly CommandInfo[] Commands = {
            new CommandInfo("Move column left", "column-left", "go-previous"),
            new CommandInfo("Move column right", "column-right", "go-next"),
            new CommandInfo("Widen window / column", "widen", "zoom-in"),
            new CommandInfo("Narrow window / column", "narrow", "zoom-out"),
            new CommandInfo("Increase row height", "taller", "go-down"),
            new CommandInfo("Decrease row height", "shorter", "go-up"),
            new CommandInfo("Disabled", "", ""),
            new CommandInfo("Send window to next workspace", "send-next", "go-next"),
            new CommandInfo("Send window to previous workspace", "send-previous", "go-previous"),
            new CommandInfo("Quick Commands", "commands", "search"),
            new CommandInfo("New terminal", "terminal", "utilities-terminal"),
            new CommandInfo("Files", "files", "folder"),
            new CommandInfo("Web browser", "browser", "globe"),
            new CommandInfo("Screenshot", "screenshot", "camera-photo"),
            new CommandInfo("Previous workspace", "previous", "go-previous"),
            new CommandInfo("Next workspace", "next", "go-next"),
            new CommandInfo("Maximize / restore window", "maximize", "window-maximize"),
            new CommandInfo("Minimize window", "minimize", "window-minimize"),
            new CommandInfo("Close window", "close", "window-close"),
            new CommandInfo("Cycle layout", "cycle-layout", "view-refresh"),
            new CommandInfo("Focus next window", "focus-next", "go-next"),
            new CommandInfo("Focus previous window", "focus-previous", "go-previous"),
            new CommandInfo("Task View", "activities", "activities"),      // upstream: Activities
            new CommandInfo("Vaela Settings", "settings", "configure"),
            new CommandInfo("Windows Settings", "system", "settings-all"), // upstream: System Settings
        };

        public static IEnumerable<CommandInfo> QuickCommands { get { return Commands.Where(c => c.Action != ""); } }

        public static CommandInfo Command(string action)
        {
            return Commands.FirstOrDefault(c => c.Action == (action ?? ""));
        }

        // Main.qml "strokes": the strokes Settings lists, in order.
        public static readonly StrokeInfo[] Strokes = {
            new StrokeInfo("L", "←"), new StrokeInfo("R", "→"), new StrokeInfo("U", "↑"), new StrokeInfo("D", "↓"),
            new StrokeInfo("DR", "↓ →"), new StrokeInfo("UD", "↑ ↓"), new StrokeInfo("DU", "↓ ↑"),
            new StrokeInfo("UL", "↑ ←"), new StrokeInfo("UR", "↑ →"), new StrokeInfo("RU", "→ ↑"),
            new StrokeInfo("LU", "← ↑"),
        };

        // plugin.cpp runGesture(): the default action of each stroke.
        static readonly Dictionary<string, string> defaultBindings = new Dictionary<string, string> {
            { "L", "previous" }, { "R", "next" }, { "U", "maximize" }, { "D", "close" }, { "DR", "close" },
            { "UD", "cycle-layout" }, { "DU", "terminal" }, { "UL", "activities" }, { "UR", "commands" },
            { "RU", "send-next" }, { "LU", "send-previous" } };

        public static string DefaultBinding(string stroke)
        {
            string v;
            return stroke != null && defaultBindings.TryGetValue(stroke, out v) ? v : "";
        }

        // Main.qml "systemPages", pointed at Windows Settings.
        public static readonly SystemPage[] SystemPages = {
            new SystemPage("Displays & HDR", "display", "ms-settings:display"),
            new SystemPage("Sound", "sound", "ms-settings:sound"),
            new SystemPage("Printers", "printer", "ms-settings:printers"),
            new SystemPage("Power", "power", "ms-settings:powersleep"),
            new SystemPage("Keyboard", "keyboard", "ms-settings:typing"),
            new SystemPage("Mouse", "mouse", "ms-settings:mousetouchpad"),
            new SystemPage("Touchpad", "touchpad", "ms-settings:devices-touchpad"),
            new SystemPage("Shortcuts", "keyboard", "vaela:shortcuts"),
            new SystemPage("Night Light", "night-light", "ms-settings:nightlight"),
            new SystemPage("Themes", "themes", "ms-settings:themes"),
            new SystemPage("System Info", "info", "ms-settings:about"),
            new SystemPage("All Settings", "settings-all", "ms-settings:"),
        };

        // radialmenu.cpp defaults(). Icon "" lets the Radial module use the real app's icon
        // (Windows Terminal, the default browser, File Explorer, Snipping Tool).
        public static List<RadialEntry> DefaultRadial()
        {
            var items = new[] {
                new[] { "Terminal", "terminal", "" }, new[] { "Web", "browser", "" },
                new[] { "Files", "files", "" }, new[] { "Layout", "cycle-layout", "icon:view-grid" },
                new[] { "Settings", "settings", "icon:configure" }, new[] { "Task View", "activities", "icon:activities" },
                new[] { "Screenshot", "screenshot", "" }, new[] { "Commands", "commands", "icon:search" } };
            return items.Select(i => new RadialEntry { Id = "builtin-" + i[1], Type = "builtin", Label = i[0], Target = i[1], Icon = i[2] }).ToList();
        }

        // plugin.cpp shortcut(...) globals and shortcuts.h layoutKeys(), Meta = Win; then this
        // port's own: Win+F1-F9 and Win+Shift+F1-F9 for workspaces 1-9, and the mouse's side
        // buttons for focus in Scrollable workspaces.
        public const string GeneralGroup = "General", WorkspacesGroup = "Workspaces",
                            LayoutKeysGroup = "Layout keys", MouseGroup = "Mouse buttons";
        public const int NumberedWorkspaces = 9;

        public static readonly ShortcutDef[] Shortcuts = BuildShortcuts();

        static ShortcutDef[] BuildShortcuts()
        {
            var list = new List<ShortcutDef> {
                G("Quick Commands", "F2", "commands"),
                G("Vaela Settings", "Win+Ctrl+S", "settings"),
                G("Cycle Vaela Layout", "Win+Ctrl+Space", "cycle-layout"),
                G("Vaela Radial Menu", "Win+Ctrl+M", "radial"),
                G("Scroll to Previous Window", "Win+Alt+Left", "focus-previous"),
                G("Scroll to Next Window", "Win+Alt+Right", "focus-next"),
                G("Widen Vaela Window", "Win+Ctrl+Alt+Right", "widen"),
                G("Narrow Vaela Window", "Win+Ctrl+Alt+Left", "narrow"),
                G("Grow Vaela Row", "Win+Ctrl+Alt+Down", "taller"),
                G("Shrink Vaela Row", "Win+Ctrl+Alt+Up", "shorter"),
            };
            for (int i = 1; i <= NumberedWorkspaces; i++)
            {
                var g = G("Switch to Workspace " + i, "Win+F" + i, SwitchToWorkspaceAction(i));
                g.Group = WorkspacesGroup;
                list.Add(g);
            }
            for (int i = 1; i <= NumberedWorkspaces; i++)
            {
                var g = G("Move Window to Workspace " + i, "Win+Shift+F" + i, SendToWorkspaceAction(i));
                g.Group = WorkspacesGroup;
                list.Add(g);
            }
            list.Add(L("widen", "Widen the active column", "Win+Plus", true, true));
            list.Add(L("narrow", "Narrow the active column", "Win+Minus", true, true));
            list.Add(L("focus-previous", "Focus the window to the left", "Win+Left", true, true));
            list.Add(L("focus-next", "Focus the window to the right", "Win+Right", true, true));
            list.Add(L("column-left", "Move the column left", "Win+Ctrl+Left", false, true));
            list.Add(L("column-right", "Move the column right", "Win+Ctrl+Right", false, true));
            // Layout keys on the mouse: in Scrollable workspaces Back and Forward move the focus
            // instead of going back and forward in the app.
            list.Add(M("mouse-focus-previous", "Focus the window to the left (mouse)", "MouseBack", "focus-previous"));
            list.Add(M("mouse-focus-next", "Focus the window to the right (mouse)", "MouseForward", "focus-next"));
            return list.ToArray();
        }

        static ShortcutDef G(string label, string keys, string action)
        {
            return new ShortcutDef { Id = label, Label = label, DefaultKeys = keys, Action = action, Group = GeneralGroup };
        }
        static ShortcutDef L(string id, string label, string keys, bool tiled, bool scrollable)
        {
            return new ShortcutDef { Id = id, Label = label, DefaultKeys = keys, Action = id, Group = LayoutKeysGroup, IsLayoutKey = true, Tiled = tiled, Scrollable = scrollable };
        }
        static ShortcutDef M(string id, string label, string keys, string action)
        {
            return new ShortcutDef { Id = id, Label = label, DefaultKeys = keys, Action = action, Group = MouseGroup, IsLayoutKey = true, Tiled = false, Scrollable = true };
        }

        // Actions for numbered workspaces (from 1; the window manager ignores a workspace that does
        // not exist). Not in Commands: eighteen more entries would crowd Quick Commands.
        const string SwitchPrefix = "workspace-", SendPrefix = "send-to-workspace-";

        public static string SwitchToWorkspaceAction(int number) { return SwitchPrefix + number; }
        public static string SendToWorkspaceAction(int number) { return SendPrefix + number; }

        // The workspace number in a "workspace-N" action, else 0.
        public static int SwitchToWorkspaceNumber(string action) { return NumberAfter(action, SwitchPrefix); }
        // The workspace number in a "send-to-workspace-N" action, else 0.
        public static int SendToWorkspaceNumber(string action) { return NumberAfter(action, SendPrefix); }

        static int NumberAfter(string action, string prefix)
        {
            if (action == null || !action.StartsWith(prefix, StringComparison.Ordinal)) return 0;
            var digits = action.Substring(prefix.Length);
            if (digits.Length == 0 || digits.Length > 3 || digits[0] == '0') return 0;
            foreach (var c in digits) if (c < '0' || c > '9') return 0;
            return int.Parse(digits, System.Globalization.CultureInfo.InvariantCulture);
        }

        public static ShortcutDef FindShortcut(string id)
        {
            return Shortcuts.FirstOrDefault(s => s.Id == id);
        }
    }
}
