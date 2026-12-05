// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;

namespace Vaela.Input
{
    // One shortcut with its keys parsed.
    public sealed class InputShortcut
    {
        public readonly ShortcutDef Def;
        public readonly KeyCombo Combo;
        public InputShortcut(ShortcutDef def, KeyCombo combo) { Def = def; Combo = combo; }
    }

    // Everything the hook thread needs to decide, copied on the UI thread whenever the settings,
    // monitors, workspaces or the pause state change, and published through a volatile field.
    // Never changed after it is published, so the hook thread reads it without locks and never
    // touches Config's dictionaries.
    public sealed class InputSnapshot
    {
        public bool Paused;
        public bool Gestures = true;
        public bool Trail;
        public bool ExplorerKeepsF2 = true;
        public int Threshold = 28;                 // px, 12..120
        public int Delay = 500;                    // radial hold, ms, 150..2000
        public string RightButtonApps = "";
        public string ViewportApps = "UnrealEditor";
        public LayoutMode Layout = LayoutMode.Float;   // the current workspace's
        public RECT[] Covered = new RECT[0];           // bounds of the monitors Vaela runs on
        public IntPtr[] CoveredHandles = new IntPtr[0];
        public Dictionary<string, string> Bindings = new Dictionary<string, string>(StringComparer.Ordinal);
        public InputShortcut[] Shortcuts = new InputShortcut[0];

        // The action a stroke runs ("" = disabled or unbound).
        public string BindingFor(string stroke)
        {
            string v;
            return stroke != null && Bindings.TryGetValue(stroke, out v) ? (v ?? "") : "";
        }

        public bool CoversPoint(int x, int y)
        {
            foreach (var r in Covered) if (r.Contains(x, y)) return true;
            return false;
        }

        public bool CoversMonitor(IntPtr handle, RECT bounds)
        {
            foreach (var h in CoveredHandles) if (h == handle && h != IntPtr.Zero) return true;
            foreach (var r in Covered) if (r.Equals(bounds)) return true;
            return false;
        }

        public static int Clamp(int v, int lo, int hi) { return v < lo ? lo : v > hi ? hi : v; }

        // A snapshot with the default settings and every stroke and shortcut at its default (tests).
        public static InputSnapshot Defaults()
        {
            var s = new InputSnapshot();
            foreach (var st in Catalog.Strokes) s.Bindings[st.Stroke] = Catalog.DefaultBinding(st.Stroke);
            var list = new List<InputShortcut>();
            foreach (var def in Catalog.Shortcuts)
            {
                KeyCombo k;
                if (KeyCombo.TryParse(def.DefaultKeys, out k)) list.Add(new InputShortcut(def, k));
            }
            s.Shortcuts = list.ToArray();
            return s;
        }

        // UI thread: copies the live settings.
        public static InputSnapshot FromConfig()
        {
            var c = Config.Current;
            var s = new InputSnapshot();
            s.Paused = Services.Paused;
            s.Gestures = c.Gestures;
            s.Trail = c.ShowGestureTrail;
            s.ExplorerKeepsF2 = c.ExplorerKeepsF2;
            s.Threshold = Clamp(c.Threshold, 12, 120);
            s.Delay = Clamp(c.RadialDelay, 150, 2000);
            s.RightButtonApps = c.RightButtonApps ?? "";
            s.ViewportApps = c.ViewportApps ?? "";

            var bindings = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var st in Catalog.Strokes) bindings[st.Stroke] = Config.Binding(st.Stroke);
            if (c.Bindings != null)
                foreach (var kv in c.Bindings) if (!string.IsNullOrEmpty(kv.Key)) bindings[kv.Key] = kv.Value ?? "";
            s.Bindings = bindings;

            var list = new List<InputShortcut>();
            foreach (var def in Catalog.Shortcuts)
            {
                KeyCombo k;
                if (KeyCombo.TryParse(Config.ShortcutKeys(def.Id), out k)) list.Add(new InputShortcut(def, k));
            }
            s.Shortcuts = list.ToArray();

            try { var wm = Services.Wm; s.Layout = wm.GetLayout(wm.Current); }
            catch (Exception e) { Log.Error("Input: reading the current layout", e); }
            try
            {
                var covered = Monitors.Covered;
                s.Covered = covered.Select(m => m.Bounds).ToArray();
                s.CoveredHandles = covered.Select(m => m.Handle).ToArray();
            }
            catch (Exception e) { Log.Error("Input: reading the covered monitors", e); }
            return s;
        }
    }
}
