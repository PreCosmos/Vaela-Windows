// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Vaela.SettingsUi
{
    // The decisions behind Vaela Settings, free of Win32 and WPF so the self-tests can cover them.

    // ---- Sections ----------------------------------------------------------------------------------
    internal static class SettingsSections
    {
        // The cards in the order Settings shows them (upstream Main.qml), by the ids ISettingsUi.Show
        // takes. "gesture-actions" is the second card of the gestures section; "startup" is new on Windows.
        public static readonly string[] Ids = {
            "layout", "backgrounds", "gestures", "gesture-actions", "radial", "monitors",
            "window-management", "shortcuts", "system", "startup" };

        static readonly Dictionary<string, string> titles = new Dictionary<string, string> {
            { "layout", "Window layout" }, { "backgrounds", "Backgrounds" }, { "gestures", "Mouse gestures" },
            { "gesture-actions", "Gesture actions" }, { "radial", "Radial menu" }, { "monitors", "Monitors" },
            { "window-management", "Window management" }, { "shortcuts", "Keyboard shortcuts" },
            { "system", "System" }, { "startup", "Startup" } };

        static readonly Dictionary<string, string> aliases = new Dictionary<string, string> {
            { "layouts", "layout" }, { "window-layout", "layout" }, { "gap", "layout" },
            { "background", "backgrounds" }, { "wallpaper", "backgrounds" }, { "wallpapers", "backgrounds" },
            { "gesture", "gestures" }, { "mouse", "gestures" }, { "mouse-gestures", "gestures" },
            { "strokes", "gesture-actions" }, { "bindings", "gesture-actions" }, { "gestureactions", "gesture-actions" },
            { "radial-menu", "radial" }, { "radialmenu", "radial" },
            { "monitor", "monitors" }, { "displays", "monitors" }, { "screens", "monitors" },
            { "windowmanagement", "window-management" }, { "tilers", "window-management" }, { "window-manager", "window-management" },
            { "shortcut", "shortcuts" }, { "keys", "shortcuts" }, { "keyboard", "shortcuts" },
            { "keyboard-shortcuts", "shortcuts" }, { "hotkeys", "shortcuts" },
            { "system-pages", "system" }, { "windows-settings", "system" },
            { "start", "startup" }, { "sign-in", "startup" }, { "about", "startup" }, { "version", "startup" }, { "exit", "startup" } };

        // The canonical id for a section name ("Shortcuts", "vaela:shortcuts", "window management"),
        // or null for none or an unknown name.
        public static string Normalize(string section)
        {
            if (string.IsNullOrWhiteSpace(section)) return null;
            var s = section.Trim().ToLowerInvariant();
            if (s.StartsWith("vaela:")) s = s.Substring(6);
            s = s.Replace(' ', '-').Replace('_', '-');
            while (s.Contains("--")) s = s.Replace("--", "-");
            s = s.Trim('-');
            if (titles.ContainsKey(s)) return s;
            string id;
            return aliases.TryGetValue(s, out id) ? id : null;
        }

        public static string Title(string id)
        {
            string t;
            return id != null && titles.TryGetValue(id, out t) ? t : null;
        }
    }

    // ---- Slider ranges, steps and value labels ----------------------------------------------------
    internal sealed class SettingsRange
    {
        public readonly int Min, Max, Step;

        public SettingsRange(int min, int max, int step)
        {
            Min = min; Max = Math.Max(min, max); Step = Math.Max(1, step);
        }

        // Clamped to the range and rounded to the nearest step from Min (a half step rounds up).
        public int Snap(double value)
        {
            if (double.IsNaN(value)) return Min;
            double v = Math.Max(Min, Math.Min(Max, value));
            int steps = (int)Math.Floor((v - Min) / Step + 0.5);
            int r = Min + steps * Step;
            while (r > Max) r -= Step;
            return r;
        }

        // Upstream's sliders (Main.qml); the limits match Config.Normalize.
        public static readonly SettingsRange Gap = new SettingsRange(0, 40, 1);
        public static readonly SettingsRange Threshold = new SettingsRange(12, 120, 1);
        public static readonly SettingsRange RadialDelay = new SettingsRange(150, 2000, 50);
        public static readonly SettingsRange Transition = new SettingsRange(0, 2000, 100);
        public static readonly SettingsRange Volume = new SettingsRange(0, 100, 5);
        public static readonly SettingsRange Speed = new SettingsRange(25, 200, 25);
        public static readonly SettingsRange Dim = new SettingsRange(0, 80, 5);
        public static readonly SettingsRange Blur = new SettingsRange(0, 100, 5);
    }

    // The value labels next to the sliders, as upstream writes them ("8 px", "0.50 s", "1.00×").
    internal static class SettingsFormat
    {
        static readonly CultureInfo C = CultureInfo.InvariantCulture;
        public static string Pixels(int v) { return v.ToString(C) + " px"; }
        public static string Percent(int v) { return v.ToString(C) + " %"; }
        public static string Seconds(int ms) { return (ms / 1000.0).ToString("0.00", C) + " s"; }      // hold time
        public static string ShortSeconds(int ms) { return (ms / 1000.0).ToString("0.0", C) + " s"; }  // crossfade
        public static string Speed(int percent) { return (percent / 100.0).ToString("0.00", C) + "×"; }
        public static string Resolution(int w, int h) { return w.ToString(C) + " × " + h.ToString(C); }
    }

    // ---- Monitors -----------------------------------------------------------------------------------
    // A monitor as Settings lists it: MonitorInfo without the Win32 parts, so tests and previews can make them.
    internal sealed class SettingsMonitor
    {
        public string Id = "", Device = "", Label = "";
        public bool Primary;
        public int Width, Height;

        // What Config.Monitors stores for it: the stable id, or the GDI name if the id could not sit in a comma list.
        public string Key { get { return !string.IsNullOrEmpty(Id) && Id.IndexOf(',') < 0 ? Id : Device; } }

        // Monitors.Covers accepts either the stable id or the GDI name.
        public bool Matches(string id) { return !string.IsNullOrEmpty(id) && (id == Id || id == Device); }

        public static SettingsMonitor From(MonitorInfo m)
        {
            return new SettingsMonitor
            {
                Id = m.Id ?? "", Device = m.Device ?? "", Label = m.Label ?? "", Primary = m.Primary,
                Width = m.Bounds.Width, Height = m.Bounds.Height
            };
        }
    }

    // Upstream's monitor rules: Main.qml monitorChoice / toggleMonitor and plugin.cpp covers().
    internal static class SettingsMonitorRules
    {
        public const string Primary = "primary", All = "all", Chosen = "chosen";

        public static string Mode(string setting)
        {
            if (string.IsNullOrWhiteSpace(setting) || setting == Primary) return Primary;
            return setting == All ? All : Chosen;
        }

        public static List<string> ListedIds(string setting)
        {
            if (Mode(setting) != Chosen) return new List<string>();
            return setting.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        }

        // The same answer Monitors.Covers gives for this setting: a list naming no connected monitor
        // falls back to the primary one.
        public static bool Covers(string setting, IList<SettingsMonitor> all, SettingsMonitor m)
        {
            if (m == null) return false;
            var mode = Mode(setting);
            if (mode == All) return true;
            if (mode == Primary) return m.Primary;
            var ids = ListedIds(setting);
            if (all == null || !all.Any(o => ids.Any(o.Matches))) return m.Primary;
            return ids.Any(m.Matches);
        }

        public static List<SettingsMonitor> Covered(string setting, IList<SettingsMonitor> all)
        {
            if (all == null) return new List<SettingsMonitor>();
            return all.Where(m => Covers(setting, all, m)).ToList();
        }

        // The setting after a click on Primary, All or Chosen monitors. Choosing starts from the
        // monitors in use now; clicking Chosen again keeps the list.
        public static string Choose(string mode, string setting, IList<SettingsMonitor> all)
        {
            if (mode == Primary || mode == All) return mode;
            if (mode != Chosen || Mode(setting) == Chosen) return setting;
            var keys = Covered(setting, all).Select(m => m.Key).Where(k => !string.IsNullOrEmpty(k)).ToList();
            return keys.Count > 0 ? string.Join(",", keys) : setting;
        }

        // The setting after a monitor's switch is turned on or off, or null when that would leave Vaela
        // on no connected monitor (upstream never saves an empty list). Ids of monitors that are not
        // connected now stay in the list, so they come back when the monitor does.
        public static string Toggle(string setting, IList<SettingsMonitor> all, SettingsMonitor m, bool on)
        {
            if (m == null || all == null) return null;
            List<string> keys;
            if (Mode(setting) == Chosen)
            {
                keys = ListedIds(setting);
                // A list naming no connected monitor runs on the primary one: start from that.
                if (!all.Any(o => keys.Any(o.Matches))) keys.AddRange(Covered(setting, all).Select(o => o.Key));
            }
            else keys = Covered(setting, all).Select(o => o.Key).ToList();
            keys = keys.Where(k => !m.Matches(k)).ToList();
            if (on) keys.Add(m.Key);
            keys = keys.Where(k => !string.IsNullOrEmpty(k)).Distinct().ToList();
            if (!all.Any(o => keys.Any(o.Matches))) return null;
            return string.Join(",", keys);
        }

        // Whether a monitor's switch can be flipped: only with chosen monitors, and never the last one on.
        public static bool CanToggle(string setting, IList<SettingsMonitor> all, SettingsMonitor m)
        {
            if (m == null || Mode(setting) != Chosen) return false;
            return !(Covers(setting, all, m) && Covered(setting, all).Count == 1);
        }

        // "DELL U2720Q  ·  3840 × 2160  ·  primary"; the GDI name is added when two monitors share a label.
        public static string Label(SettingsMonitor m, IList<SettingsMonitor> all)
        {
            if (m == null) return "";
            var parts = new List<string>();
            parts.Add(string.IsNullOrEmpty(m.Label) ? "Display" : m.Label);
            if (all != null && all.Count(o => o.Label == m.Label) > 1 && !string.IsNullOrEmpty(m.Device))
                parts.Add(m.Device.StartsWith(@"\\.\") ? m.Device.Substring(4) : m.Device);
            if (m.Width > 0 && m.Height > 0) parts.Add(SettingsFormat.Resolution(m.Width, m.Height));
            if (m.Primary) parts.Add("primary");
            return string.Join("  ·  ", parts);
        }
    }

    // ---- Keyboard shortcuts --------------------------------------------------------------------------
    internal sealed class SettingsQuestion
    {
        public readonly string Title, Message, Ok;
        public SettingsQuestion(string title, string message, string ok) { Title = title; Message = message; Ok = ok; }
    }

    // What a finished recording (or a reset) asks for.
    internal sealed class SettingsShortcutPlan
    {
        public string Id;
        public string Keys = "";       // canonical keys for the shortcut; "" removes it
        public bool Cancelled;         // Esc, or nothing usable was recorded
        public bool Unchanged;         // the shortcut has these keys already
        public string VaelaClash;      // "Vaela: <label>" when another Vaela shortcut has the keys
        public string ExternalClash;   // Windows' own keys or another program's hotkey (never Windows' for a layout key)
        public bool BlocksTyping;      // no Ctrl, Alt or Win: the keys would stop typing or editing text everywhere
        public bool Replace { get { return VaelaClash != null; } }
        public bool Acts { get { return !Cancelled && !Unchanged; } }
    }

    internal static class SettingsShortcuts
    {
        public const string RecordingHint = "Press keys…  Esc cancels, Backspace removes";
        // How IInput.ExternalConflict names a key combination Windows itself answers to.
        public const string WindowsKeyPrefix = "Windows: ";

        // recorded: KeyCombo text, "" (Backspace: remove the shortcut) or null (Esc: cancel).
        public static SettingsShortcutPlan Plan(string id, string recorded, string currentKeys,
            Func<string, string, string> vaelaConflict, Func<string, string> externalConflict)
        {
            var plan = new SettingsShortcutPlan { Id = id };
            if (recorded == null || string.IsNullOrEmpty(id)) { plan.Cancelled = true; return plan; }
            var current = KeyCombo.Normalize(currentKeys);
            if (recorded.Trim().Length == 0)
            {
                plan.Keys = "";
                plan.Unchanged = current == "";
                return plan;
            }
            var keys = KeyCombo.Normalize(recorded);
            if (keys == "") { plan.Cancelled = true; return plan; }
            plan.Keys = keys;
            if (keys == current) { plan.Unchanged = true; return plan; }
            plan.BlocksTyping = BlocksTyping(keys) || TakesSideButton(id, keys);
            if (vaelaConflict != null) plan.VaelaClash = vaelaConflict(id, keys);
            if (externalConflict != null) plan.ExternalClash = ExternalClash(id, externalConflict(keys));
            return plan;
        }

        // Layout keys take over Windows' own keys in their layouts on purpose: their defaults are
        // Windows' Snap, virtual desktop and Magnifier keys (upstream's conflict() does not check
        // layout keys against the system's shortcuts at all). So for them only another program's
        // hotkey is a clash worth asking about.
        static string ExternalClash(string id, string found)
        {
            if (found == null) return null;
            var def = Catalog.FindShortcut(id);
            bool windowsKey = found.StartsWith(WindowsKeyPrefix, StringComparison.Ordinal);
            return def != null && def.IsLayoutKey && windowsKey ? null : found;
        }

        // What to ask before acting, in order; every answer must be yes. Messages stay within two lines
        // of Vaela's confirmation dialog.
        public static List<SettingsQuestion> Questions(SettingsShortcutPlan plan)
        {
            var list = new List<SettingsQuestion>();
            if (plan == null || !plan.Acts || plan.Keys == "") return list;
            var keys = Readable(plan.Keys);
            if (plan.BlocksTyping)
                list.Add(new SettingsQuestion("No modifier keys",
                    keys + " alone would stop " + keys + " from working in every app while Vaela runs. Use it anyway?", "Use " + keys));
            if (plan.VaelaClash != null)
                list.Add(new SettingsQuestion("Shortcut in use", "Take over " + keys + " from " + plan.VaelaClash + "?", "Take over"));
            if (plan.ExternalClash != null)
                list.Add(new SettingsQuestion("Shortcut in use", keys + " is used by " + plan.ExternalClash + ". Take over from it?", "Take over"));
            return list;
        }

        // Asks the questions, then assigns the keys through ShortcutStore (taking them from another Vaela
        // shortcut when that was agreed). Returns whether the shortcut changed.
        public static bool Apply(SettingsShortcutPlan plan, Func<SettingsQuestion, bool> ask)
        {
            if (plan == null || !plan.Acts) return false;
            foreach (var q in Questions(plan))
                if (ask == null || !ask(q)) return false;
            ShortcutStore.Assign(plan.Id, plan.Keys, plan.Replace);
            return true;
        }

        // Key cap labels: "Win+Ctrl+Alt+Left" -> Win, Ctrl, Alt, ←; "MouseBack" -> Mouse Back.
        // Empty for no keys.
        public static List<string> Caps(string keys)
        {
            var list = new List<string>();
            var n = KeyCombo.Normalize(keys);
            if (n == "") return list;
            foreach (var p in n.Split('+'))
            {
                switch (p)
                {
                    case "Left": list.Add("←"); break;
                    case "Right": list.Add("→"); break;
                    case "Up": list.Add("↑"); break;
                    case "Down": list.Add("↓"); break;
                    case "MouseBack": list.Add("Mouse Back"); break;
                    case "MouseForward": list.Add("Mouse Forward"); break;
                    default: list.Add(p); break;
                }
            }
            return list;
        }

        // Canonical keys as the questions name them: the side buttons get their space back.
        public static string Readable(string keys)
        {
            return (keys ?? "").Replace("MouseBack", "Mouse Back").Replace("MouseForward", "Mouse Forward");
        }

        // A side button without Ctrl, Alt or Win for a shortcut that works everywhere: it would no
        // longer go back or forward in any app. (A layout key takes it only in its layouts.)
        static bool TakesSideButton(string id, string keys)
        {
            KeyCombo c;
            if (!KeyCombo.TryParse(keys, out c) || !c.IsMouseButton) return false;
            if ((c.Mods & (Mods.Win | Mods.Ctrl | Mods.Alt)) != 0) return false;
            var def = Catalog.FindShortcut(id);
            return def != null && !def.IsLayoutKey;
        }

        // Keys without Ctrl, Alt or Win that type or edit text (letters, digits, punctuation, Space,
        // Enter, Tab, arrows, Home/End...). Vaela's hook would swallow them in every app.
        public static bool BlocksTyping(string keys)
        {
            KeyCombo c;
            if (!KeyCombo.TryParse(keys, out c) || c.IsEmpty) return false;
            if ((c.Mods & (Mods.Win | Mods.Ctrl | Mods.Alt)) != 0) return false;
            int vk = c.Vk;
            if (vk >= 0x41 && vk <= 0x5A) return true;   // A-Z
            if (vk >= 0x30 && vk <= 0x39) return true;   // 0-9
            if (vk >= 0x60 && vk <= 0x6F) return true;   // numpad
            if (vk >= 0xBA && vk <= 0xC0) return true;   // ; = , - . / `
            if (vk >= 0xDB && vk <= 0xDF) return true;   // [ \ ] ' and OEM 8
            if (vk == 0xE2) return true;                 // the extra key of ISO keyboards
            switch (vk)
            {
                case 0x08: case 0x09: case 0x0D: case 0x20:                       // Backspace, Tab, Enter, Space
                case 0x21: case 0x22: case 0x23: case 0x24:                       // PageUp, PageDown, End, Home
                case 0x25: case 0x26: case 0x27: case 0x28: case 0x2D: case 0x2E: // arrows, Insert, Delete
                    return true;
            }
            return false;
        }
    }

    // ---- Gesture actions ------------------------------------------------------------------------------
    internal static class SettingsGestures
    {
        // Bindings keep only what differs from the defaults ("" = Disabled), so the file stays small
        // and a stroke set back to its default follows future defaults.
        public static void Apply(IDictionary<string, string> bindings, string stroke, string action)
        {
            if (bindings == null || string.IsNullOrEmpty(stroke)) return;
            action = action ?? "";
            if (action == Catalog.DefaultBinding(stroke)) bindings.Remove(stroke);
            else bindings[stroke] = action;
        }

        // Every stroke Settings lists goes back to its default action.
        public static void ResetAll(IDictionary<string, string> bindings)
        {
            if (bindings == null) return;
            foreach (var s in Catalog.Strokes) bindings.Remove(s.Stroke);
        }

        public static bool AllDefault(IDictionary<string, string> bindings)
        {
            if (bindings == null) return true;
            foreach (var s in Catalog.Strokes)
            {
                string v;
                if (bindings.TryGetValue(s.Stroke, out v) && (v ?? "") != Catalog.DefaultBinding(s.Stroke)) return false;
            }
            return true;
        }

        // The choices for a stroke: every command, Disabled included, as (action, label).
        public static List<KeyValuePair<string, string>> Choices()
        {
            return Catalog.Commands.Select(c => new KeyValuePair<string, string>(c.Action, c.Label)).ToList();
        }

        // "Down, then right" for "DR" (tooltips and screen readers).
        public static string Describe(string stroke)
        {
            if (string.IsNullOrEmpty(stroke)) return "";
            var words = new List<string>();
            foreach (var ch in stroke)
            {
                switch (char.ToUpperInvariant(ch))
                {
                    case 'L': words.Add("left"); break;
                    case 'R': words.Add("right"); break;
                    case 'U': words.Add("up"); break;
                    case 'D': words.Add("down"); break;
                }
            }
            if (words.Count == 0) return stroke;
            var s = string.Join(", then ", words);
            return char.ToUpperInvariant(s[0]) + s.Substring(1);
        }
    }

    // ---- App lists ("Apps that keep the right button") ------------------------------------------------
    internal static class SettingsAppList
    {
        // Trims the names, drops empty and repeated ones (".exe" or not), reduces pasted paths to the
        // program's file name, and joins them with ", ".
        public static string Normalize(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var names = new List<string>();
            foreach (var raw in text.Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var p = raw.Trim().Trim('"').Trim();
                int slash = Math.Max(p.LastIndexOf('\\'), p.LastIndexOf('/'));
                if (slash >= 0) p = p.Substring(slash + 1).Trim();
                if (p.Length == 0) continue;
                var key = p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? p.Substring(0, p.Length - 4) : p;
                if (key.Length == 0 || !seen.Add(key)) continue;
                names.Add(p);
            }
            return string.Join(", ", names);
        }
    }

    // ---- Workspace backgrounds --------------------------------------------------------------------------
    internal static class SettingsMedia
    {
        public static readonly string[] VideoExtensions = { "mp4", "m4v", "mov", "wmv", "avi", "mkv", "webm" };
        public static readonly string[] ImageExtensions = { "png", "jpg", "jpeg", "bmp", "gif", "tif", "tiff", "webp", "heic", "avif", "jxl" };
        public const string NoBackground = "Windows wallpaper";

        // "video", "image", or "" for none or an unknown kind of file.
        public static string Kind(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            var p = path.Trim();
            int dot = p.LastIndexOf('.');
            int slash = Math.Max(p.LastIndexOf('\\'), p.LastIndexOf('/'));
            if (dot < 0 || dot < slash) return "";
            var ext = p.Substring(dot + 1).ToLowerInvariant();
            if (VideoExtensions.Contains(ext)) return "video";
            if (ImageExtensions.Contains(ext)) return "image";
            return "";
        }

        static string Patterns(IEnumerable<string> extensions)
        {
            return string.Join(";", extensions.Select(e => "*." + e));
        }

        // The file picker's filter (Ui.PickFile), as upstream's name filters.
        public static string Filter
        {
            get
            {
                return "Videos and pictures|" + Patterns(VideoExtensions.Concat(ImageExtensions)) +
                       "|Videos|" + Patterns(VideoExtensions) +
                       "|Pictures|" + Patterns(ImageExtensions) +
                       "|All files|*.*";
            }
        }

        // The file's name, or "Windows wallpaper" for a workspace without a background.
        public static string FileLabel(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return NoBackground;
            var p = path.Trim().TrimEnd('\\', '/');
            int slash = Math.Max(p.LastIndexOf('\\'), p.LastIndexOf('/'));
            return slash >= 0 ? p.Substring(slash + 1) : p;
        }

        // The workspace whose options Settings shows: the one picked, else the current one, else the first.
        public static WorkspaceInfo Target(IList<WorkspaceInfo> list, string pickedId)
        {
            if (list == null || list.Count == 0) return null;
            WorkspaceInfo w = null;
            if (!string.IsNullOrEmpty(pickedId)) w = list.FirstOrDefault(x => x != null && x.Id == pickedId);
            return w ?? list.FirstOrDefault(x => x != null && x.Current) ?? list.FirstOrDefault(x => x != null);
        }
    }

    // ---- Radial menu summary -------------------------------------------------------------------------------
    internal static class SettingsRadial
    {
        public const int ItemsPerPage = 8;

        // The image file an entry's icon names, or null.
        public static string ImagePath(RadialEntry e)
        {
            var icon = e == null ? "" : (e.Icon ?? "").Trim();
            if (icon.Length < 3) return null;
            bool path = icon[1] == ':' || icon.StartsWith(@"\\") || icon.StartsWith("/");
            return path ? icon : null;
        }

        // The line icon to draw for an entry, or null when it shows an image file or its app's own icon.
        public static string IconName(RadialEntry e)
        {
            if (e == null) return "app";
            var icon = (e.Icon ?? "").Trim();
            if (icon.StartsWith("icon:", StringComparison.OrdinalIgnoreCase))
            {
                var name = icon.Substring(5).Trim();
                return Icons.Has(name) ? name : "app";
            }
            if (icon.Length > 0) return ImagePath(e) != null ? null : (Icons.Has(icon) ? icon : "app");
            if (e.Type == "builtin")
            {
                var c = Catalog.Command(e.Target);
                return c != null && c.Icon != "" ? c.Icon : "app";
            }
            if (e.Type == "command") return "utilities-terminal";
            return null;
        }

        // As upstream's editor labels them.
        public static string TypeLabel(RadialEntry e)
        {
            if (e == null) return "";
            if (e.Type == "app") return "Application";
            if (e.Type == "command") return "Command";
            return "Desktop action";
        }

        // "12 items on 2 pages" once the menu needs more than one page, else "".
        public static string PagesNote(int count)
        {
            if (count <= ItemsPerPage) return "";
            int pages = (count + ItemsPerPage - 1) / ItemsPerPage;
            return count + " items on " + pages + " pages of the menu";
        }
    }
}
