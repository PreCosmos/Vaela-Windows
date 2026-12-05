// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Vaela
{
    // Per-workspace background options (upstream: fill, muted, volume, speed, dim, blur).
    public sealed class BackgroundOptions
    {
        public string Fill { get; set; }   // "fill" (crop), "fit" (letterbox), "stretch"
        public bool Muted { get; set; }    // videos start muted
        public int Volume { get; set; }    // 0..100 step 5
        public int Speed { get; set; }     // percent, 25..200 step 25
        public int Dim { get; set; }       // percent darkening, 0..80 step 5
        public int Blur { get; set; }      // 0..100 step 5 (radius scale)

        public BackgroundOptions() { Fill = "fill"; Muted = true; Volume = 50; Speed = 100; Dim = 0; Blur = 0; }
        public BackgroundOptions Clone() { return (BackgroundOptions)MemberwiseClone(); }
        public void Normalize()
        {
            if (Fill != "fill" && Fill != "fit" && Fill != "stretch") Fill = "fill";
            Volume = Clamp(Volume, 0, 100); Speed = Clamp(Speed, 25, 200); Dim = Clamp(Dim, 0, 80); Blur = Clamp(Blur, 0, 100);
        }
        static int Clamp(int v, int lo, int hi) { return v < lo ? lo : v > hi ? hi : v; }
    }

    public sealed class WorkspaceConfig
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Layout { get; set; }            // "Float", "Auto Tiling", "Scrollable"
        public string Background { get; set; }        // file path or ""
        public BackgroundOptions Options { get; set; } // null: use Settings.BackgroundDefaults
        public WorkspaceConfig() { Id = Guid.NewGuid().ToString("N"); Name = "Workspace"; Layout = "Float"; Background = ""; }
    }

    // One radial menu item. Type "builtin": Target is an action id (Catalog.Commands);
    // "app": Target is an AppsFolder id (AUMID or path, see AppsFolder parsing in the Radial module)
    // or an .exe/.lnk path; "command": Target is a command line run by cmd.exe (Terminal: in a terminal).
    // Icon: "" (derive from the target), an Icons name ("icon:folder"), or an image file path.
    public sealed class RadialEntry
    {
        public string Id { get; set; }
        public string Type { get; set; }
        public string Label { get; set; }
        public string Target { get; set; }
        public string Icon { get; set; }
        public bool Terminal { get; set; }
        public RadialEntry Clone() { return (RadialEntry)MemberwiseClone(); }
    }

    public sealed class Settings
    {
        public int Version { get; set; }
        // Window layout
        public int Gap { get; set; }                     // 0..40 px (DIP), default 8
        // Mouse gestures
        public bool Gestures { get; set; }               // right-button gestures and radial menu
        public int Threshold { get; set; }               // stroke length before a gesture starts, 12..120, default 28
        public int RadialDelay { get; set; }             // hold time in ms, 150..2000 step 50, default 500
        public string RightButtonApps { get; set; }      // "Apps that keep the right button" (comma list of exe names)
        public string ViewportApps { get; set; }         // "Apps whose 3D view keeps the right button" (default UnrealEditor)
        public bool ShowGestureTrail { get; set; }       // Windows addition: draw the stroke while gesturing
        // Monitors: "primary", "all", or a comma list of Monitors ids
        public string Monitors { get; set; }
        // Window management: leave arranging to another running tiler (komorebi, GlazeWM, ...)
        public bool SuspendOtherTilers { get; set; }
        // Keyboard: F2 still renames in File Explorer and on the desktop
        public bool ExplorerKeepsF2 { get; set; }
        // Startup (mirrors the Run key, which the Shell module owns)
        public bool StartAtSignIn { get; set; }
        // Backgrounds, all workspaces
        public int BackgroundTransition { get; set; }    // crossfade ms, 0..2000 step 100, default 600
        public bool PauseWhenCovered { get; set; }       // default true
        public bool PauseWhenWindows { get; set; }       // default false
        public bool KeepAudible { get; set; }            // default true: an audible video keeps playing behind windows
        public bool PauseOnBattery { get; set; }         // default true
        public BackgroundOptions BackgroundDefaults { get; set; }
        // Bindings and shortcuts. Missing keys mean "use the default".
        public Dictionary<string, string> Bindings { get; set; }   // stroke ("L", "DR", ...) -> action id; "" = Disabled
        public Dictionary<string, string> Shortcuts { get; set; }  // shortcut id -> KeyCombo text, "none" = removed
        public List<RadialEntry> Radial { get; set; }              // null = defaults
        public Dictionary<string, double> ScrollableWidths { get; set; } // app id -> share of the work area width
        public List<WorkspaceConfig> Workspaces { get; set; }
        public string SavedWallpaper { get; set; }       // set only by older builds, which could replace the wallpaper; now only logged, never applied
        public Dictionary<string, string> Extra { get; set; }      // free-form module state, key "<Module>.<name>"

        public Settings()
        {
            Version = 1; Gap = 8; Gestures = true; Threshold = 28; RadialDelay = 500;
            RightButtonApps = ""; ViewportApps = "UnrealEditor"; ShowGestureTrail = false;
            Monitors = "primary"; SuspendOtherTilers = true; ExplorerKeepsF2 = true; StartAtSignIn = true;
            BackgroundTransition = 600; PauseWhenCovered = true; PauseWhenWindows = false; KeepAudible = true; PauseOnBattery = true;
            BackgroundDefaults = new BackgroundOptions();
            Bindings = new Dictionary<string, string>(); Shortcuts = new Dictionary<string, string>();
            Radial = null; ScrollableWidths = new Dictionary<string, double>();
            Workspaces = DefaultWorkspaces(); SavedWallpaper = ""; Extra = new Dictionary<string, string>();
        }

        // Upstream ships three workspaces: Main, Work, Play.
        public static List<WorkspaceConfig> DefaultWorkspaces()
        {
            return new List<WorkspaceConfig> {
                new WorkspaceConfig { Name = "Main" }, new WorkspaceConfig { Name = "Work" }, new WorkspaceConfig { Name = "Play" } };
        }
    }

    // Loads and saves %APPDATA%\Vaela\vaela.json. Change settings only on the UI thread, through
    // Update(), which saves and raises Changed. Code on other threads (the input hook thread) must
    // not read the dictionaries or lists directly: copy what it needs when Changed fires.
    public static class Config
    {
        static Settings current = new Settings();
        public static Settings Current { get { return current; } }

        // Raised after Update/Load with the key that changed ("Gap", "Bindings", "Workspaces", ...,
        // or "*" for everything). Raised on the thread that made the change (the UI thread).
        public static event Action<string> Changed;

        // Set while vaela.json exists but could not be read (another program holds it, say) or not be
        // kept: Vaela then runs on defaults and saves nothing, so the user's file is never replaced
        // by them. A later successful Load clears it.
        static bool saveBlocked;
        public static bool SavingBlocked { get { return saveBlocked; } }

        // How often and how long apart Load tries to read a file another program holds (self-tests shorten it).
        internal static int ReadAttempts = 5, ReadRetryMs = 200;

        public static void Load()
        {
            var file = Paths.ConfigFile;
            Settings s = null;
            saveBlocked = false;
            if (File.Exists(file))
            {
                string text = null;
                Exception readError = null;
                for (int attempt = 1; attempt <= Math.Max(1, ReadAttempts); attempt++)
                {
                    try { text = File.ReadAllText(file, Encoding.UTF8); readError = null; break; }
                    catch (IOException e) { readError = e; }
                    catch (UnauthorizedAccessException e) { readError = e; }
                    if (attempt < ReadAttempts) Thread.Sleep(Math.Max(0, ReadRetryMs));
                }
                if (text == null)
                {
                    saveBlocked = true;
                    Log.Error("Could not read the settings file; running on defaults and saving nothing until it can be read", readError);
                    Services.Notify("Vaela settings could not be read", "Vaela runs with its default settings and does not save changes until it is restarted. " + file);
                }
                else
                {
                    try { s = new JavaScriptSerializer().Deserialize<Settings>(text); }
                    catch (Exception e)
                    {
                        s = null;
                        Log.Error("Settings file is not valid JSON; starting from defaults and keeping a copy", e);
                        if (!KeepBrokenCopy(file)) saveBlocked = true;
                    }
                    if (s != null)
                    {
                        try { Normalize(s); }
                        catch (Exception e)
                        {
                            // Unexpected content: never let it stop Vaela, and never write over it.
                            Log.Error("Settings file has unexpected content; running on defaults and saving nothing", e);
                            s = null;
                            saveBlocked = true;
                        }
                    }
                }
            }
            current = s ?? new Settings();
            Normalize(current);
            if (s == null && !saveBlocked) Save();
            Raise("*");
        }

        // A copy of a settings file that cannot be used, before it is replaced. False when it failed.
        static bool KeepBrokenCopy(string file)
        {
            try
            {
                File.Copy(file, file + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture), true);
                return true;
            }
            catch (Exception e) { Log.Error("Could not keep a copy of the settings file; it is left as it is", e); return false; }
        }

        // Applies change to the live settings, saves, and raises Changed(key).
        public static void Update(Action<Settings> change, string key)
        {
            change(current);
            Normalize(current);
            Save();
            Raise(key ?? "*");
        }

        public static void Save()
        {
            if (saveBlocked) { Log.Warn("Settings not saved: the settings file could not be read when Vaela started"); return; }
            try
            {
                var json = Pretty(new JavaScriptSerializer().Serialize(current));
                var file = Paths.ConfigFile;
                var tmp = file + ".tmp";
                File.WriteAllText(tmp, json, new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
            }
            catch (Exception e) { Log.Error("Saving settings failed", e); }
        }

        static void Raise(string key)
        {
            var h = Changed;
            if (h == null) return;
            foreach (Action<string> d in h.GetInvocationList())
            {
                try { d(key); } catch (Exception e) { Log.Error("Config.Changed handler", e); }
            }
        }

        static int Clamp(int v, int lo, int hi) { return v < lo ? lo : v > hi ? hi : v; }

        public static void Normalize(Settings s)
        {
            s.Gap = Clamp(s.Gap, 0, 40);
            s.Threshold = Clamp(s.Threshold, 12, 120);
            s.RadialDelay = Clamp(s.RadialDelay, 150, 2000);
            s.BackgroundTransition = Clamp(s.BackgroundTransition, 0, 2000);
            if (string.IsNullOrWhiteSpace(s.Monitors)) s.Monitors = "primary";
            if (s.RightButtonApps == null) s.RightButtonApps = "";
            if (s.ViewportApps == null) s.ViewportApps = "";
            if (s.BackgroundDefaults == null) s.BackgroundDefaults = new BackgroundOptions();
            s.BackgroundDefaults.Normalize();
            if (s.Bindings == null) s.Bindings = new Dictionary<string, string>();
            if (s.Shortcuts == null) s.Shortcuts = new Dictionary<string, string>();
            if (s.ScrollableWidths == null) s.ScrollableWidths = new Dictionary<string, double>();
            if (s.Extra == null) s.Extra = new Dictionary<string, string>();
            if (s.SavedWallpaper == null) s.SavedWallpaper = "";
            if (s.Workspaces != null) s.Workspaces.RemoveAll(w => w == null);   // "null" entries in a hand-edited file
            if (s.Workspaces == null || s.Workspaces.Count == 0) s.Workspaces = Settings.DefaultWorkspaces();
            var seen = new HashSet<string>();
            foreach (var w in s.Workspaces)
            {
                if (string.IsNullOrEmpty(w.Id) || !seen.Add(w.Id)) { w.Id = Guid.NewGuid().ToString("N"); seen.Add(w.Id); }
                if (string.IsNullOrWhiteSpace(w.Name)) w.Name = "Workspace";
                w.Layout = Layouts.Name(Layouts.Parse(w.Layout));
                if (w.Background == null) w.Background = "";
                if (w.Options != null) w.Options.Normalize();
            }
            if (s.Radial != null)
            {
                s.Radial.RemoveAll(e => e == null || string.IsNullOrEmpty(e.Type));
                foreach (var e in s.Radial)
                {
                    if (string.IsNullOrEmpty(e.Id)) e.Id = Guid.NewGuid().ToString("N");
                    if (e.Label == null) e.Label = "";
                    if (e.Target == null) e.Target = "";
                    if (e.Icon == null) e.Icon = "";
                }
            }
        }

        // ---- Helpers ------------------------------------------------------------------------

        // The action a stroke runs: the user's binding, else the default; "" means Disabled.
        public static string Binding(string stroke)
        {
            string v;
            if (current.Bindings.TryGetValue(stroke, out v)) return v ?? "";
            return Catalog.DefaultBinding(stroke);
        }

        // The keys of a shortcut id (KeyCombo text), or "" when removed.
        public static string ShortcutKeys(string id)
        {
            string v;
            if (current.Shortcuts.TryGetValue(id, out v)) return v == "none" || v == null ? "" : v;
            var def = Catalog.FindShortcut(id);
            return def != null ? def.DefaultKeys : "";
        }

        public static WorkspaceConfig Workspace(string id)
        {
            return current.Workspaces.FirstOrDefault(w => w.Id == id);
        }

        // A workspace's effective background options: its own, else the shared defaults.
        public static BackgroundOptions OptionsFor(string workspaceId)
        {
            var w = Workspace(workspaceId);
            return (w != null && w.Options != null ? w.Options : current.BackgroundDefaults).Clone();
        }

        // path "" removes the workspace's background.
        public static void SetBackground(string workspaceId, string path)
        {
            Update(s => { var w = Workspace(workspaceId); if (w != null) w.Background = path ?? ""; }, "Backgrounds");
        }

        // key: "fill" (string), "muted" (bool), "volume", "speed", "dim", "blur" (int).
        public static void SetBackgroundOption(string workspaceId, string key, object value)
        {
            Update(s =>
            {
                var w = Workspace(workspaceId);
                if (w == null) return;
                var o = w.Options != null ? w.Options : s.BackgroundDefaults.Clone();
                switch (key)
                {
                    case "fill": o.Fill = Convert.ToString(value); break;
                    case "muted": o.Muted = Convert.ToBoolean(value); break;
                    case "volume": o.Volume = Convert.ToInt32(value); break;
                    case "speed": o.Speed = Convert.ToInt32(value); break;
                    case "dim": o.Dim = Convert.ToInt32(value); break;
                    case "blur": o.Blur = Convert.ToInt32(value); break;
                    default: return;
                }
                w.Options = o;
            }, "Backgrounds");
        }

        // "Use on every workspace": gives every workspace this workspace's options.
        public static void CopyBackgroundOptions(string workspaceId)
        {
            var o = OptionsFor(workspaceId);
            Update(s => { foreach (var w in s.Workspaces) w.Options = o.Clone(); }, "Backgrounds");
        }

        // The radial menu items (copies): the user's, else the defaults.
        public static List<RadialEntry> RadialEntries()
        {
            var src = current.Radial ?? Catalog.DefaultRadial();
            return src.Select(e => e.Clone()).ToList();
        }

        public static void SaveRadial(List<RadialEntry> entries)
        {
            var copy = entries.Select(e => e.Clone()).ToList();
            Update(s => s.Radial = copy, "Radial");
        }

        public static string GetExtra(string key)
        {
            string v;
            return current.Extra.TryGetValue(key, out v) ? v : null;
        }

        public static void SetExtra(string key, string value)
        {
            Update(s => { if (value == null) s.Extra.Remove(key); else s.Extra[key] = value; }, "Extra");
        }

        // Whether appId (an exe name like "UnrealEditor", with or without ".exe") is in a comma list.
        public static bool IsListed(string appId, string list)
        {
            if (string.IsNullOrEmpty(appId) || string.IsNullOrEmpty(list)) return false;
            var id = StripExe(appId.Trim());
            foreach (var part in list.Split(','))
            {
                var p = StripExe(part.Trim());
                if (p.Length > 0 && string.Equals(p, id, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        static string StripExe(string s)
        {
            return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s.Substring(0, s.Length - 4) : s;
        }

        // Indents compact JSON so the file is readable and editable by hand.
        public static string Pretty(string json)
        {
            var sb = new StringBuilder();
            int indent = 0; bool inString = false, escape = false;
            foreach (var c in json)
            {
                if (inString)
                {
                    sb.Append(c);
                    if (escape) escape = false;
                    else if (c == '\\') escape = true;
                    else if (c == '"') inString = false;
                    continue;
                }
                switch (c)
                {
                    case '"': inString = true; sb.Append(c); break;
                    case '{': case '[': sb.Append(c); indent++; sb.Append('\n').Append(' ', indent * 2); break;
                    case '}': case ']': indent--; sb.Append('\n').Append(' ', indent * 2).Append(c); break;
                    case ',': sb.Append(c).Append('\n').Append(' ', indent * 2); break;
                    case ':': sb.Append(": "); break;
                    default: sb.Append(c); break;
                }
            }
            // Collapse empty containers written as "{\n  }".
            return System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"([\[{])\s+([\]}])", "$1$2");
        }
    }
}
