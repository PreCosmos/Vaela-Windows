// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Vaela.SettingsUi
{
    // Self-tests for Vaela Settings: the pure decisions (sections, slider ranges, monitors, shortcut
    // assignment, gesture bindings, app lists, backgrounds) and the panel built from sample data.
    // Nothing here shows a window, hooks input or starts anything; Config lives in a scratch folder
    // and starts from the defaults in every test.
    internal static class SettingsUiTests
    {
        // ---- Helpers -------------------------------------------------------------------------------------
        static bool Yes(SettingsQuestion q) { return true; }
        static bool No(SettingsQuestion q) { return false; }

        static SettingsShortcutPlan Plan(string id, string recorded)
        {
            return SettingsShortcuts.Plan(id, recorded, Config.ShortcutKeys(id), ShortcutStore.VaelaConflict, null);
        }

        static string Keys(IEnumerable<SettingsMonitor> list)
        {
            return string.Join(",", list.Select(m => m.Key));
        }

        // A panel on the configured workspaces (as without a window manager), the sample monitors and
        // the Monitors setting in Config.
        static SettingsPanel TestPanel()
        {
            var monitors = SettingsSamples.Monitors();
            var source = new SettingsSource
            {
                Live = false,
                Workspaces = delegate { return null; },
                MonitorList = delegate { return monitors; },
                BackgroundOf = delegate (string id) { var w = Config.Workspace(id); return w != null ? w.Background : null; }
            };
            return new SettingsPanel(source, null);
        }

        // Elements under root in document order (logical tree: the panel is never shown).
        static List<T> All<T>(DependencyObject root) where T : DependencyObject
        {
            var found = new List<T>();
            Collect(root, found);
            return found;
        }

        static void Collect<T>(DependencyObject d, List<T> into) where T : DependencyObject
        {
            var t = d as T;
            if (t != null) into.Add(t);
            foreach (var child in LogicalTreeHelper.GetChildren(d))
            {
                var c = child as DependencyObject;
                if (c != null) Collect(c, into);
            }
        }

        static T Named<T>(SettingsPanel p, string name) where T : DependencyObject
        {
            var hit = All<T>(p.Root).FirstOrDefault(e => AutomationProperties.GetName(e) == name);
            Check.That(hit != null, "no " + typeof(T).Name + " named \"" + name + "\"");
            return hit;
        }

        static void Click(ButtonBase b)
        {
            b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        static bool ShowsText(DependencyObject root, string text)
        {
            return All<TextBlock>(root).Any(t => t.Text == text);
        }

        // ---- Sections ------------------------------------------------------------------------------------
        [VaelaTest]
        public static void SectionIdsAndAliases()
        {
            Check.Equal(10, SettingsSections.Ids.Length, "section count");
            foreach (var id in SettingsSections.Ids)
            {
                Check.Equal(id, SettingsSections.Normalize(id), "canonical id " + id);
                Check.Equal(id, SettingsSections.Normalize("vaela:" + id), "vaela: prefix on " + id);
                Check.That(!string.IsNullOrEmpty(SettingsSections.Title(id)), "title for " + id);
                Check.Equal(id, SettingsSections.Normalize(SettingsSections.Title(id)), "the title of " + id + " as a name");
            }
            Check.Equal("shortcuts", SettingsSections.Normalize("Shortcuts"), "capitals");
            Check.Equal("shortcuts", SettingsSections.Normalize("  vaela:Shortcuts "), "prefix and spaces");
            Check.Equal("window-management", SettingsSections.Normalize("window_management"), "underscores");
            Check.Equal("window-management", SettingsSections.Normalize("Window  management"), "two spaces");
            Check.Equal("backgrounds", SettingsSections.Normalize("wallpaper"), "alias wallpaper");
            Check.Equal("gesture-actions", SettingsSections.Normalize("bindings"), "alias bindings");
            Check.Equal("monitors", SettingsSections.Normalize("displays"), "alias displays");
            Check.Equal("startup", SettingsSections.Normalize("about"), "alias about");
            Check.Equal((string)null, SettingsSections.Normalize(null), "null");
            Check.Equal((string)null, SettingsSections.Normalize(""), "empty");
            Check.Equal((string)null, SettingsSections.Normalize("vaela:"), "bare prefix");
            Check.Equal((string)null, SettingsSections.Normalize("printers"), "unknown name");
            Check.Equal((string)null, SettingsSections.Title("printers"), "no title for an unknown name");
        }

        [VaelaTest]
        public static void SystemPagesPointAtSections()
        {
            int own = 0;
            foreach (var p in Catalog.SystemPages)
            {
                Check.That(Icons.Has(p.Icon), "icon for " + p.Label);
                if (!p.Target.StartsWith("vaela:")) continue;
                own++;
                var id = SettingsSections.Normalize(p.Target);
                Check.That(id != null && SettingsSections.Ids.Contains(id), p.Label + " opens a section of Vaela Settings");
            }
            Check.That(own > 0, "a tile opens Vaela's own page");
            Check.Equal("shortcuts", SettingsSections.Normalize(Catalog.SystemPages.First(p => p.Label == "Shortcuts").Target), "the Shortcuts tile");
        }

        // ---- Slider ranges -------------------------------------------------------------------------------
        static void CheckLimits(string what, SettingsRange r, Action<Settings, int> set, Func<Settings, int> get)
        {
            Config.Update(s => set(s, r.Max + 1000), what);
            Check.Equal(r.Max, get(Config.Current), what + " past the slider's end is clamped to it");
            Config.Update(s => set(s, r.Min - 1000), what);
            Check.Equal(r.Min, get(Config.Current), what + " below the slider's start is clamped to it");
        }

        [VaelaTest]
        public static void RangesMatchConfigLimits()
        {
            // Upstream's sliders (Main.qml), which Config.Normalize clamps to as well.
            Check.That(SettingsRange.Gap.Min == 0 && SettingsRange.Gap.Max == 40 && SettingsRange.Gap.Step == 1, "gap 0-40");
            Check.That(SettingsRange.Threshold.Min == 12 && SettingsRange.Threshold.Max == 120, "stroke 12-120");
            Check.That(SettingsRange.RadialDelay.Min == 150 && SettingsRange.RadialDelay.Max == 2000 && SettingsRange.RadialDelay.Step == 50, "hold 150-2000 by 50");
            Check.That(SettingsRange.Volume.Max == 100 && SettingsRange.Volume.Step == 5, "volume 0-100 by 5");
            Check.That(SettingsRange.Speed.Min == 25 && SettingsRange.Speed.Max == 200 && SettingsRange.Speed.Step == 25, "speed 25-200 by 25");
            Check.That(SettingsRange.Dim.Max == 80 && SettingsRange.Dim.Step == 5, "dim 0-80 by 5");
            Check.That(SettingsRange.Blur.Max == 100 && SettingsRange.Blur.Step == 5, "blur 0-100 by 5");

            CheckLimits("Gap", SettingsRange.Gap, (s, v) => s.Gap = v, s => s.Gap);
            CheckLimits("Threshold", SettingsRange.Threshold, (s, v) => s.Threshold = v, s => s.Threshold);
            CheckLimits("RadialDelay", SettingsRange.RadialDelay, (s, v) => s.RadialDelay = v, s => s.RadialDelay);
            CheckLimits("BackgroundTransition", SettingsRange.Transition, (s, v) => s.BackgroundTransition = v, s => s.BackgroundTransition);

            var high = new BackgroundOptions { Volume = 1000, Speed = 1000, Dim = 1000, Blur = 1000 };
            high.Normalize();
            Check.That(high.Volume == SettingsRange.Volume.Max && high.Speed == SettingsRange.Speed.Max &&
                       high.Dim == SettingsRange.Dim.Max && high.Blur == SettingsRange.Blur.Max, "background options clamp to the sliders' ends");
            var low = new BackgroundOptions { Volume = -1000, Speed = -1000, Dim = -1000, Blur = -1000 };
            low.Normalize();
            Check.That(low.Volume == SettingsRange.Volume.Min && low.Speed == SettingsRange.Speed.Min &&
                       low.Dim == SettingsRange.Dim.Min && low.Blur == SettingsRange.Blur.Min, "background options clamp to the sliders' starts");

            // The defaults sit on a step, so a slider shows them exactly.
            var d = new Settings();
            Check.Equal(d.Gap, SettingsRange.Gap.Snap(d.Gap), "default gap");
            Check.Equal(d.Threshold, SettingsRange.Threshold.Snap(d.Threshold), "default stroke length");
            Check.Equal(d.RadialDelay, SettingsRange.RadialDelay.Snap(d.RadialDelay), "default hold time");
            Check.Equal(d.BackgroundTransition, SettingsRange.Transition.Snap(d.BackgroundTransition), "default crossfade");
            var o = new BackgroundOptions();
            Check.Equal(o.Volume, SettingsRange.Volume.Snap(o.Volume), "default volume");
            Check.Equal(o.Speed, SettingsRange.Speed.Snap(o.Speed), "default speed");
        }

        [VaelaTest]
        public static void RangeStepRounding()
        {
            Check.Equal(50, SettingsRange.Volume.Snap(52), "volume 52");
            Check.Equal(55, SettingsRange.Volume.Snap(52.5), "half a step rounds up");
            Check.Equal(55, SettingsRange.Volume.Snap(57.4), "volume 57.4");
            Check.Equal(0, SettingsRange.Volume.Snap(-3), "below the start");
            Check.Equal(100, SettingsRange.Volume.Snap(140), "past the end");
            Check.Equal(25, SettingsRange.Speed.Snap(30), "speed 30 %");
            Check.Equal(50, SettingsRange.Speed.Snap(37.5), "speed 37.5 %");
            Check.Equal(200, SettingsRange.Speed.Snap(199), "speed 199 %");
            Check.Equal(25, SettingsRange.Speed.Snap(0), "speed never below 25 %");
            Check.Equal(150, SettingsRange.RadialDelay.Snap(174), "hold 174 ms");
            Check.Equal(200, SettingsRange.RadialDelay.Snap(175), "hold 175 ms");
            Check.Equal(2000, SettingsRange.RadialDelay.Snap(1990), "hold 1990 ms");
            Check.Equal(7, SettingsRange.Gap.Snap(7.49), "gap 7.49");
            Check.Equal(8, SettingsRange.Gap.Snap(7.5), "gap 7.5");
            Check.Equal(600, SettingsRange.Transition.Snap(640), "crossfade 640 ms");
            Check.Equal(0, SettingsRange.Gap.Snap(double.NaN), "NaN is the start");
            var odd = new SettingsRange(0, 8, 5);   // an end off the steps is never passed
            Check.Equal(5, odd.Snap(8), "an end off the steps");
            Check.Equal(5, odd.Snap(100), "far past an end off the steps");
            var bad = new SettingsRange(10, 5, 0);
            Check.That(bad.Max == 10 && bad.Step == 1, "max below min, step below one");
            Check.Equal(10, bad.Snap(3), "a one-value range");
            // Whatever a slider reports, the value written is a whole step from the start, within the range.
            foreach (var r in new[] { SettingsRange.Gap, SettingsRange.Threshold, SettingsRange.RadialDelay, SettingsRange.Transition,
                                      SettingsRange.Volume, SettingsRange.Speed, SettingsRange.Dim, SettingsRange.Blur })
            {
                for (double v = r.Min - r.Step; v <= r.Max + r.Step; v += r.Step / 3.0)
                {
                    var s = r.Snap(v);
                    Check.That(s >= r.Min && s <= r.Max && (s - r.Min) % r.Step == 0, "snap " + v + " in " + r.Min + "-" + r.Max);
                    Check.That(Math.Abs(s - Math.Max(r.Min, Math.Min(r.Max, v))) <= r.Step / 2.0 + 1e-9, "nearest step for " + v);
                }
            }
        }

        [VaelaTest]
        public static void ValueLabelsIgnoreCulture()
        {
            var saved = Thread.CurrentThread.CurrentCulture;
            try
            {
                Thread.CurrentThread.CurrentCulture = new CultureInfo("de-DE");
                Check.Equal("8 px", SettingsFormat.Pixels(8), "pixels");
                Check.Equal("50 %", SettingsFormat.Percent(50), "percent");
                Check.Equal("0.50 s", SettingsFormat.Seconds(500), "hold time");
                Check.Equal("2.00 s", SettingsFormat.Seconds(2000), "longest hold time");
                Check.Equal("0.6 s", SettingsFormat.ShortSeconds(600), "crossfade");
                Check.Equal("1.00×", SettingsFormat.Speed(100), "normal speed");
                Check.Equal("0.25×", SettingsFormat.Speed(25), "slowest speed");
                Check.Equal("3840 × 2160", SettingsFormat.Resolution(3840, 2160), "resolution");
            }
            finally { Thread.CurrentThread.CurrentCulture = saved; }
        }

        // ---- Monitors ------------------------------------------------------------------------------------
        [VaelaTest]
        public static void MonitorModeSwitching()
        {
            var all = SettingsSamples.Monitors();
            var dell = all[0];
            var laptop = all[1];
            Check.Equal("primary", SettingsMonitorRules.Mode(null), "no setting");
            Check.Equal("primary", SettingsMonitorRules.Mode(""), "empty setting");
            Check.Equal("primary", SettingsMonitorRules.Mode("primary"), "primary");
            Check.Equal("all", SettingsMonitorRules.Mode("all"), "all");
            Check.Equal("chosen", SettingsMonitorRules.Mode(dell.Key), "a list");
            Check.Equal("a|b|c", string.Join("|", SettingsMonitorRules.ListedIds(" a, b,,c ,")), "listed ids");
            Check.Equal(0, SettingsMonitorRules.ListedIds("all").Count, "all lists none");

            // Primary or All -> Chosen starts from the monitors in use; Chosen again keeps the list.
            Check.Equal(dell.Key, SettingsMonitorRules.Choose("chosen", "primary", all), "Chosen after Primary");
            Check.Equal(dell.Key + "," + laptop.Key, SettingsMonitorRules.Choose("chosen", "all", all), "Chosen after All");
            Check.Equal(laptop.Key, SettingsMonitorRules.Choose("chosen", laptop.Key, all), "Chosen again");
            Check.Equal("primary", SettingsMonitorRules.Choose("primary", laptop.Key, all), "back to Primary");
            Check.Equal("all", SettingsMonitorRules.Choose("all", laptop.Key, all), "All");
            Check.Equal(laptop.Key, SettingsMonitorRules.Choose("bogus", laptop.Key, all), "an unknown mode changes nothing");
            Check.Equal("primary", SettingsMonitorRules.Choose("chosen", "primary", new List<SettingsMonitor>()), "Chosen with no monitors known");

            Check.Equal(dell.Key, Keys(SettingsMonitorRules.Covered("primary", all)), "Primary covers the primary monitor");
            Check.Equal(dell.Key + "," + laptop.Key, Keys(SettingsMonitorRules.Covered("all", all)), "All covers both");
            Check.Equal(laptop.Key, Keys(SettingsMonitorRules.Covered(laptop.Key, all)), "Chosen covers the listed one");

            // Whatever was set, a click on a mode saves a setting that covers a monitor.
            foreach (var mode in new[] { "primary", "all", "chosen" })
                foreach (var setting in new[] { "primary", "all", dell.Key, laptop.Key, dell.Key + "," + laptop.Key, "gone" })
                {
                    var next = SettingsMonitorRules.Choose(mode, setting, all);
                    Check.That(!string.IsNullOrWhiteSpace(next), mode + " after " + setting + " saves something");
                    Check.That(SettingsMonitorRules.Covered(next, all).Count > 0, mode + " after " + setting + " covers a monitor");
                }
        }

        [VaelaTest]
        public static void MonitorToggleNeverEmpty()
        {
            var all = SettingsSamples.Monitors();
            var dell = all[0];
            var laptop = all[1];
            string s = dell.Key;
            Check.Equal((string)null, SettingsMonitorRules.Toggle(s, all, dell, false), "the only monitor stays on");
            Check.That(!SettingsMonitorRules.CanToggle(s, all, dell), "the only monitor's switch is locked");
            Check.That(SettingsMonitorRules.CanToggle(s, all, laptop), "another monitor can be added");
            s = SettingsMonitorRules.Toggle(s, all, laptop, true);
            Check.Equal(dell.Key + "," + laptop.Key, s, "laptop added");
            Check.That(SettingsMonitorRules.CanToggle(s, all, dell) && SettingsMonitorRules.CanToggle(s, all, laptop), "either of two can go");
            Check.Equal(s, SettingsMonitorRules.Toggle(s, all, laptop, true), "adding twice changes nothing");
            s = SettingsMonitorRules.Toggle(s, all, dell, false);
            Check.Equal(laptop.Key, s, "dell removed");
            Check.Equal((string)null, SettingsMonitorRules.Toggle(s, all, laptop, false), "the last one stays on");
            // Outside Chosen the switches are locked; a toggle from there starts from the monitors in use.
            Check.That(!SettingsMonitorRules.CanToggle("primary", all, laptop) && !SettingsMonitorRules.CanToggle("all", all, dell), "locked outside Chosen");
            Check.Equal(dell.Key + "," + laptop.Key, SettingsMonitorRules.Toggle("primary", all, laptop, true), "toggle after Primary");
            Check.Equal(laptop.Key, SettingsMonitorRules.Toggle("all", all, dell, false), "toggle after All");
            Check.Equal((string)null, SettingsMonitorRules.Toggle("primary", all, dell, false), "the primary alone stays on");
            Check.Equal((string)null, SettingsMonitorRules.Toggle(s, all, null, true), "no monitor");
            Check.Equal((string)null, SettingsMonitorRules.Toggle(s, null, laptop, true), "no monitor list");
        }

        [VaelaTest]
        public static void MonitorAbsentIdsAndFallback()
        {
            var all = SettingsSamples.Monitors();
            var dell = all[0];
            var laptop = all[1];
            const string gone = @"\\?\DISPLAY#GONE0001#1";
            // A list naming no connected monitor runs on the primary one (upstream covers()).
            Check.That(SettingsMonitorRules.Covers(gone, all, dell), "falls back to the primary monitor");
            Check.That(!SettingsMonitorRules.Covers(gone, all, laptop), "not on the others");
            Check.That(!SettingsMonitorRules.CanToggle(gone, all, dell), "the fallback is locked like a last monitor");
            Check.Equal(gone + "," + dell.Key + "," + laptop.Key, SettingsMonitorRules.Toggle(gone, all, laptop, true), "adding keeps the absent id and the fallback");
            Check.Equal((string)null, SettingsMonitorRules.Toggle(gone, all, dell, false), "the fallback cannot go");
            // An absent monitor stays listed, so it comes back when it is connected again.
            var s = gone + "," + laptop.Key;
            Check.Equal(laptop.Key, Keys(SettingsMonitorRules.Covered(s, all)), "only connected monitors are covered");
            Check.Equal(gone + "," + laptop.Key + "," + dell.Key, SettingsMonitorRules.Toggle(s, all, dell, true), "absent id kept when adding");
            Check.Equal((string)null, SettingsMonitorRules.Toggle(s, all, laptop, false), "an absent id alone is not enough");
            // GDI names count as ids too (Monitors.Covers accepts both).
            Check.That(SettingsMonitorRules.Covers(laptop.Device, all, laptop), "GDI name");
            Check.Equal(laptop.Device + "," + dell.Key, SettingsMonitorRules.Toggle(laptop.Device, all, dell, true), "GDI name kept");
            Check.Equal(dell.Key, SettingsMonitorRules.Toggle(laptop.Device + "," + dell.Key, all, laptop, false), "GDI name removed with its monitor");
            var odd = new SettingsMonitor { Id = "a,b", Device = @"\\.\DISPLAY9", Label = "Odd" };
            Check.Equal(@"\\.\DISPLAY9", odd.Key, "an id with a comma is stored as the GDI name");
            Check.Equal(dell.Id, dell.Key, "the stable id is the key");
        }

        // The rules agree with Monitors.Covers on this machine's monitors (read only).
        [VaelaTest]
        public static void MonitorRulesMatchCore()
        {
            var live = Monitors.All;
            var mine = live.Select(SettingsMonitor.From).ToList();
            var settings = new List<string> { "primary", "all", @"\\?\DISPLAY#GONE0001#1" };
            foreach (var m in mine)
            {
                settings.Add(m.Key);
                settings.Add(m.Device);
                settings.Add(@"\\?\DISPLAY#GONE0001#1," + m.Key);
            }
            if (mine.Count > 1) settings.Add(string.Join(",", mine.Select(m => m.Key)));
            foreach (var setting in settings)
            {
                var value = setting;
                Config.Update(s => s.Monitors = value, "Monitors");
                for (int i = 0; i < live.Count; i++)
                    Check.Equal(Monitors.Covers(live[i]), SettingsMonitorRules.Covers(value, mine, mine[i]), "covers " + live[i].Device + " with \"" + value + "\"");
                if (live.Count > 0) Check.That(SettingsMonitorRules.Covered(value, mine).Count > 0, "\"" + value + "\" covers a monitor");
                if (SettingsMonitorRules.Mode(value) != "chosen")
                    Check.That(mine.All(m => !SettingsMonitorRules.CanToggle(value, mine, m)), "switches locked with \"" + value + "\"");
            }
        }

        [VaelaTest]
        public static void MonitorLabels()
        {
            var all = SettingsSamples.Monitors();
            Check.Equal("DELL U2720Q  ·  3840 × 2160  ·  primary", SettingsMonitorRules.Label(all[0], all), "primary monitor");
            Check.Equal("Built-in display  ·  2560 × 1600", SettingsMonitorRules.Label(all[1], all), "second monitor");
            var twins = new List<SettingsMonitor> {
                new SettingsMonitor { Id = "a", Device = @"\\.\DISPLAY1", Label = "LG HDR 4K", Primary = true, Width = 3840, Height = 2160 },
                new SettingsMonitor { Id = "b", Device = @"\\.\DISPLAY2", Label = "LG HDR 4K", Width = 3840, Height = 2160 } };
            Check.Equal("LG HDR 4K  ·  DISPLAY2  ·  3840 × 2160", SettingsMonitorRules.Label(twins[1], twins), "two of a kind told apart");
            Check.Equal("Display", SettingsMonitorRules.Label(new SettingsMonitor(), null), "no name, no size");
            Check.Equal("", SettingsMonitorRules.Label(null, all), "no monitor");
        }

        // ---- Keyboard shortcuts --------------------------------------------------------------------------
        [VaelaTest]
        public static void ShortcutCancelAndRemove()
        {
            const string id = "Quick Commands";
            var p = Plan(id, null);
            Check.That(p.Cancelled && !p.Acts, "Esc cancels");
            Check.Equal(0, SettingsShortcuts.Questions(p).Count, "nothing to ask after Esc");
            Check.That(!SettingsShortcuts.Apply(p, Yes), "Esc changes nothing");
            Check.Equal("F2", Config.ShortcutKeys(id), "still F2");
            Check.That(Plan(id, "Win+Bogus").Cancelled, "keys that do not parse cancel");
            Check.That(SettingsShortcuts.Plan("", "F3", "", null, null).Cancelled, "no shortcut");
            p = Plan(id, "f2");
            Check.That(p.Unchanged && !p.Acts, "the same keys in any spelling change nothing");
            Check.That(Plan(id, "ctrl+meta+s").Keys == "Win+Ctrl+S", "recorded keys are canonical");

            // Backspace removes the shortcut, without asking.
            p = Plan(id, "");
            Check.That(p.Acts && p.Keys == "" && !p.Replace, "Backspace removes");
            Check.Equal(0, SettingsShortcuts.Questions(p).Count, "removing asks nothing");
            Check.That(SettingsShortcuts.Apply(p, No), "removed");
            Check.Equal("", Config.ShortcutKeys(id), "no keys");
            Check.Equal("none", Config.Current.Shortcuts[id], "stored as none");
            Check.That(!ShortcutStore.IsDefault(id), "removed is not the default");
            Check.That(Plan(id, "").Unchanged, "removing twice changes nothing");
        }

        [VaelaTest]
        public static void ShortcutVaelaClashAsksFirst()
        {
            var p = Plan("Vaela Settings", "F2");
            Check.Equal("Vaela: Quick Commands", p.VaelaClash, "clash found");
            Check.That(p.Replace && !p.BlocksTyping && p.ExternalClash == null, "takes over only on agreement");
            var qs = SettingsShortcuts.Questions(p);
            Check.Equal(1, qs.Count, "one question");
            Check.Equal("Take over F2 from Vaela: Quick Commands?", qs[0].Message, "question");
            Check.Equal("Take over", qs[0].Ok, "answer");

            int asked = 0;
            Check.That(!SettingsShortcuts.Apply(p, q => { asked++; return false; }), "refused");
            Check.Equal(1, asked, "asked once");
            Check.Equal("Win+Ctrl+S", Config.ShortcutKeys("Vaela Settings"), "unchanged after no");
            Check.Equal("F2", Config.ShortcutKeys("Quick Commands"), "the other keeps its keys after no");

            Check.That(SettingsShortcuts.Apply(p, Yes), "agreed");
            Check.Equal("F2", Config.ShortcutKeys("Vaela Settings"), "assigned");
            Check.Equal("", Config.ShortcutKeys("Quick Commands"), "taken over");

            // Free keys need no question.
            p = Plan("Vaela Radial Menu", "Win+Ctrl+K");
            Check.That(p.VaelaClash == null && !p.Replace && SettingsShortcuts.Questions(p).Count == 0, "free keys");
            Check.That(SettingsShortcuts.Apply(p, No), "assigned without asking");
            Check.Equal("Win+Ctrl+K", Config.ShortcutKeys("Vaela Radial Menu"), "free keys assigned");
        }

        [VaelaTest]
        public static void ShortcutExternalClashAndTyping()
        {
            Func<string, string> snipping = combo => combo == "Win+Shift+S" ? "Snipping Tool" : null;
            var p = SettingsShortcuts.Plan("Vaela Radial Menu", "Shift+Win+S", Config.ShortcutKeys("Vaela Radial Menu"), ShortcutStore.VaelaConflict, snipping);
            Check.Equal("Win+Shift+S", p.Keys, "canonical keys");
            Check.Equal("Snipping Tool", p.ExternalClash, "another program has them");
            Check.That(!p.Replace, "no Vaela shortcut loses its keys");
            var qs = SettingsShortcuts.Questions(p);
            Check.Equal(1, qs.Count, "one question");
            Check.Equal("Win+Shift+S is used by Snipping Tool. Take over from it?", qs[0].Message, "question");
            Check.That(!SettingsShortcuts.Apply(p, No), "refused");
            Check.Equal("Win+Ctrl+M", Config.ShortcutKeys("Vaela Radial Menu"), "unchanged after no");
            Check.That(SettingsShortcuts.Apply(p, Yes), "agreed");
            Check.Equal("Win+Shift+S", Config.ShortcutKeys("Vaela Radial Menu"), "assigned");

            // Both kinds of clash: Vaela's question first, and both must be agreed.
            Func<string, string> taken = combo => "Some App";
            p = SettingsShortcuts.Plan("Vaela Settings", "F2", Config.ShortcutKeys("Vaela Settings"), ShortcutStore.VaelaConflict, taken);
            qs = SettingsShortcuts.Questions(p);
            Check.Equal(2, qs.Count, "two questions");
            Check.That(qs[0].Message.Contains("Vaela: Quick Commands") && qs[1].Message.Contains("Some App"), "Vaela's clash first");
            var answers = new Queue<bool>(new[] { true, false });
            Check.That(!SettingsShortcuts.Apply(p, q => answers.Dequeue()), "the second answer refuses");
            Check.Equal("F2", Config.ShortcutKeys("Quick Commands"), "nothing taken after a refusal");
            Check.Equal("Win+Ctrl+S", Config.ShortcutKeys("Vaela Settings"), "nothing assigned after a refusal");

            // Keys without Ctrl, Alt or Win that type or edit text would stop working in every app: asked first.
            p = Plan("Vaela Settings", "Shift+A");
            Check.That(p.BlocksTyping, "Shift+A types");
            Check.Equal("No modifier keys", SettingsShortcuts.Questions(p)[0].Title, "the typing question comes first");
            foreach (var k in new[] { "A", "Shift+A", "5", "Space", "Enter", "Tab", "Left", "Home", "Delete", "Backspace", "Comma", "Num5", "VK_E2" })
                Check.That(SettingsShortcuts.BlocksTyping(k), k + " blocks typing");
            foreach (var k in new[] { "F2", "Shift+F5", "Ctrl+A", "Alt+Left", "Win+Space", "PrintScreen", "Pause", "VolumeUp", "MediaPlayPause", "", "none" })
                Check.That(!SettingsShortcuts.BlocksTyping(k), k + " does not block typing");
        }

        [VaelaTest]
        public static void ShortcutResetUsesClashCheck()
        {
            // Quick Commands takes Win+Ctrl+S from Vaela Settings; then Vaela Settings is reset.
            ShortcutStore.Assign("Quick Commands", "Win+Ctrl+S", true);
            Check.Equal("", Config.ShortcutKeys("Vaela Settings"), "taken");
            var def = Catalog.FindShortcut("Vaela Settings");
            var p = SettingsShortcuts.Plan(def.Id, def.DefaultKeys, Config.ShortcutKeys(def.Id), ShortcutStore.VaelaConflict, null);
            Check.Equal("Vaela: Quick Commands", p.VaelaClash, "the default keys are in use");
            Check.That(!SettingsShortcuts.Apply(p, No), "reset refused");
            Check.Equal("", Config.ShortcutKeys("Vaela Settings"), "still none");
            Check.That(SettingsShortcuts.Apply(p, Yes), "reset agreed");
            Check.Equal("Win+Ctrl+S", Config.ShortcutKeys("Vaela Settings"), "default keys back");
            Check.That(ShortcutStore.IsDefault("Vaela Settings"), "stored as the default");
            Check.Equal("", Config.ShortcutKeys("Quick Commands"), "the other lost them");
            p = SettingsShortcuts.Plan(def.Id, def.DefaultKeys, Config.ShortcutKeys(def.Id), ShortcutStore.VaelaConflict, null);
            Check.That(p.Unchanged, "a shortcut on its default has nothing to reset");
        }

        // Layout keys take over Windows' own keys in their layouts on purpose: Windows' keys are no
        // clash for them (not even their defaults), another program's hotkey and Vaela's own are.
        [VaelaTest]
        public static void LayoutKeysTakeOverWindowsKeys()
        {
            // As Input's ExternalConflict answers: Windows' keys from its table, others by probing.
            Func<string, string> external = delegate (string combo)
            {
                switch (combo)
                {
                    case "Win+Left": return "Windows: Snap the window left";
                    case "Win+Right": return "Windows: Snap the window right";
                    case "Win+Up": return "Windows: Maximize the window";
                    case "Win+Shift+H": return "Used by another app";
                }
                return null;
            };
            foreach (var d in Catalog.Shortcuts.Where(s => s.IsLayoutKey))
                Check.Equal(null, SettingsShortcuts.Plan(d.Id, "Win+Up", "", ShortcutStore.VaelaConflict, external).ExternalClash, d.Id + " takes over a Windows key");

            // A changed layout key goes back to its default (Win+Left, a Windows key) without a question.
            const string id = "focus-previous";
            ShortcutStore.Assign(id, "Win+Alt+H", false);
            var def = Catalog.FindShortcut(id);
            var p = SettingsShortcuts.Plan(def.Id, def.DefaultKeys, Config.ShortcutKeys(def.Id), ShortcutStore.VaelaConflict, external);
            Check.That(p.Acts, "the reset acts");
            Check.That(p.ExternalClash == null && p.VaelaClash == null, "no clash: " + p.ExternalClash);
            Check.Equal(0, SettingsShortcuts.Questions(p).Count, "nothing to ask");
            Check.That(SettingsShortcuts.Apply(p, No), "reset without asking");
            Check.That(ShortcutStore.IsDefault(id), "back on the default");

            // Another Windows key for a layout key: assigned without a question either.
            p = SettingsShortcuts.Plan(id, "Win+Up", Config.ShortcutKeys(id), ShortcutStore.VaelaConflict, external);
            Check.Equal(0, SettingsShortcuts.Questions(p).Count, "Win+Up asks nothing for a layout key");
            Check.That(SettingsShortcuts.Apply(p, No), "assigned");
            Check.Equal("Win+Up", Config.ShortcutKeys(id), "Win+Up assigned");

            // Another program's hotkey is still asked about, and so is another Vaela shortcut's.
            p = SettingsShortcuts.Plan(id, "Win+Shift+H", Config.ShortcutKeys(id), ShortcutStore.VaelaConflict, external);
            Check.Equal("Used by another app", p.ExternalClash, "another program's hotkey");
            Check.Equal(1, SettingsShortcuts.Questions(p).Count, "asked");
            Check.That(!SettingsShortcuts.Apply(p, No), "refused");
            Check.Equal("Win+Up", Config.ShortcutKeys(id), "unchanged after no");
            p = SettingsShortcuts.Plan(id, "Win+Right", Config.ShortcutKeys(id), ShortcutStore.VaelaConflict, external);
            Check.Equal("Vaela: Focus the window to the right", p.VaelaClash, "Vaela's own shortcut");
            Check.That(p.ExternalClash == null, "but not Windows'");
            Check.Equal(1, SettingsShortcuts.Questions(p).Count, "only Vaela's question");

            // A global shortcut works everywhere, so Windows' keys are still asked about for it
            // (Win+Left is free in Vaela now: focus-previous has Win+Up).
            p = SettingsShortcuts.Plan("Vaela Radial Menu", "Win+Left", Config.ShortcutKeys("Vaela Radial Menu"), ShortcutStore.VaelaConflict, external);
            Check.That(p.VaelaClash == null, "no Vaela clash");
            Check.Equal("Windows: Snap the window left", p.ExternalClash, "a global shortcut on a Windows key");
            Check.Equal(1, SettingsShortcuts.Questions(p).Count, "asked");
            Check.That(!SettingsShortcuts.Apply(p, No), "refused");
        }

        [VaelaTest]
        public static void ShortcutKeyCaps()
        {
            Check.Equal("Win|Ctrl|Alt|←", string.Join("|", SettingsShortcuts.Caps("Win+Ctrl+Alt+Left")), "arrows drawn as arrows");
            Check.Equal("Win|↑", string.Join("|", SettingsShortcuts.Caps("meta+up")), "any spelling");
            Check.Equal("F2", string.Join("|", SettingsShortcuts.Caps("F2")), "one key");
            Check.Equal("Win|Plus", string.Join("|", SettingsShortcuts.Caps("Win++")), "plus");
            Check.Equal(0, SettingsShortcuts.Caps("").Count, "no keys");
            Check.Equal(0, SettingsShortcuts.Caps("none").Count, "removed");
            foreach (var d in Catalog.Shortcuts)
            {
                Check.That(!string.IsNullOrEmpty(d.Label), "label for " + d.Id);
                Check.That(SettingsShortcuts.Caps(d.DefaultKeys).Count > 0, "caps for " + d.Id);
            }
            Check.Equal("Press keys…  Esc cancels, Backspace removes", SettingsShortcuts.RecordingHint, "recording hint");
            Check.Equal("Mouse Back", string.Join("|", SettingsShortcuts.Caps("MouseBack")), "a side button");
            Check.Equal("Win|Shift|Mouse Forward", string.Join("|", SettingsShortcuts.Caps("shift+meta+XButton2")), "with modifiers");
            Check.Equal("Win|F1", string.Join("|", SettingsShortcuts.Caps("Win+F1")), "a workspace key");
        }

        [VaelaTest]
        public static void SideButtonShortcuts()
        {
            // A bare side button for a shortcut that works everywhere is asked about, like a typing key.
            var p = SettingsShortcuts.Plan("Quick Commands", "MouseForward", Config.ShortcutKeys("Quick Commands"), ShortcutStore.VaelaConflict, null);
            Check.That(p.BlocksTyping, "Forward would stop working in every app");
            var q = SettingsShortcuts.Questions(p);
            Check.Equal(2, q.Count, "that, and the mouse shortcut that has it: " + string.Join(" / ", q.Select(x => x.Message).ToArray()));
            Check.Equal("No modifier keys", q[0].Title, "the typing question first");
            Check.That(q[0].Message.StartsWith("Mouse Forward alone would stop Mouse Forward", StringComparison.Ordinal), "named readably: " + q[0].Message);
            Check.Equal("Take over Mouse Forward from Vaela: Focus the window to the right (mouse)?", q[1].Message, "Vaela's clash");
            p = SettingsShortcuts.Plan("Quick Commands", "Ctrl+MouseForward", Config.ShortcutKeys("Quick Commands"), ShortcutStore.VaelaConflict, null);
            Check.That(!p.BlocksTyping && p.VaelaClash == null, "with Ctrl nothing to ask");
            Check.Equal(0, SettingsShortcuts.Questions(p).Count, "no question");

            // The mouse layout keys take a side button only in Scrollable: no typing question.
            p = SettingsShortcuts.Plan("mouse-focus-previous", "MouseForward", Config.ShortcutKeys("mouse-focus-previous"), ShortcutStore.VaelaConflict, null);
            Check.That(!p.BlocksTyping, "a layout key");
            Check.Equal("Vaela: Focus the window to the right (mouse)", p.VaelaClash, "but the other button is taken");
            p = SettingsShortcuts.Plan("focus-previous", "MouseBack", Config.ShortcutKeys("focus-previous"), ShortcutStore.VaelaConflict, null);
            Check.Equal("Vaela: Focus the window to the left (mouse)", p.VaelaClash, "a keyboard layout key on Back");

            // Workspaces: Win+F-keys are free, and a removed one comes back with its reset.
            p = SettingsShortcuts.Plan("Switch to Workspace 4", "Win+Shift+F4", Config.ShortcutKeys("Switch to Workspace 4"), ShortcutStore.VaelaConflict, null);
            Check.Equal("Vaela: Move Window to Workspace 4", p.VaelaClash, "Win+Shift+F4 sends to workspace 4");
            Check.That(SettingsShortcuts.Apply(SettingsShortcuts.Plan("Switch to Workspace 4", "", Config.ShortcutKeys("Switch to Workspace 4"), ShortcutStore.VaelaConflict, null), No), "removed");
            Check.Equal("", Config.ShortcutKeys("Switch to Workspace 4"), "no keys");
            ShortcutStore.Reset("Switch to Workspace 4");
            Check.Equal("Win+F4", Config.ShortcutKeys("Switch to Workspace 4"), "reset");
        }

        // ---- Gestures ------------------------------------------------------------------------------------
        [VaelaTest]
        public static void GestureBindingChanges()
        {
            Check.That(SettingsGestures.AllDefault(Config.Current.Bindings), "defaults at the start");
            Config.Update(s => SettingsGestures.Apply(s.Bindings, "L", "next"), "Bindings");
            Check.Equal("next", Config.Binding("L"), "L runs next");
            Check.That(!SettingsGestures.AllDefault(Config.Current.Bindings), "no longer all default");
            Config.Update(s => SettingsGestures.Apply(s.Bindings, "L", "previous"), "Bindings");
            Check.Equal("previous", Config.Binding("L"), "L back to previous");
            Check.That(!Config.Current.Bindings.ContainsKey("L"), "a default is not stored");
            Config.Update(s => SettingsGestures.Apply(s.Bindings, "D", ""), "Bindings");
            Check.Equal("", Config.Binding("D"), "Disabled");
            Check.Equal("", Config.Current.Bindings["D"], "Disabled is stored as empty");
            Config.Update(s => SettingsGestures.Apply(s.Bindings, "UR", null), "Bindings");
            Check.Equal("", Config.Binding("UR"), "no action is Disabled");
            Config.Load();
            Check.Equal("", Config.Binding("D"), "Disabled survives a reload");

            var b = new Dictionary<string, string> { { "L", "previous" }, { "LR", "close" } };
            Check.That(SettingsGestures.AllDefault(b), "a binding written as its default counts as default");
            b["R"] = "close";
            SettingsGestures.ResetAll(b);
            Check.That(!b.ContainsKey("R") && !b.ContainsKey("L"), "listed strokes reset");
            Check.Equal("close", b["LR"], "strokes Settings does not list are left alone");
            Config.Update(s => SettingsGestures.ResetAll(s.Bindings), "Bindings");
            Check.That(SettingsGestures.AllDefault(Config.Current.Bindings), "reset to defaults");
            Check.Equal("close", Config.Binding("D"), "D closes again");
            SettingsGestures.Apply(null, "L", "next");
            SettingsGestures.Apply(b, "", "next");
            Check.That(!b.ContainsKey(""), "no stroke, no binding");
        }

        [VaelaTest]
        public static void GestureChoicesAndNames()
        {
            var choices = SettingsGestures.Choices();
            Check.Equal(Catalog.Commands.Length, choices.Count, "every command is a choice");
            Check.That(choices.Any(c => c.Key == "" && c.Value == "Disabled"), "Disabled offered");
            Check.Equal(11, Catalog.Strokes.Length, "eleven strokes, as upstream");
            foreach (var s in Catalog.Strokes)
            {
                var stroke = s.Stroke;
                Check.That(choices.Any(c => c.Key == Catalog.DefaultBinding(stroke)), "the default of " + stroke + " is offered");
                Check.That(SettingsGestures.Describe(stroke).Length > 0, "description of " + stroke);
            }
            Check.Equal("Down, then right", SettingsGestures.Describe("DR"), "DR");
            Check.Equal("Left", SettingsGestures.Describe("L"), "L");
            Check.Equal("Up, then down", SettingsGestures.Describe("ud"), "lower case");
            Check.Equal("", SettingsGestures.Describe(""), "nothing");
            Check.Equal("XZ", SettingsGestures.Describe("XZ"), "not a stroke");
        }

        [VaelaTest]
        public static void AppListNormalizing()
        {
            Check.Equal("UnrealEditor, blender.exe, krita, Foo.exe, bar",
                SettingsAppList.Normalize("  UnrealEditor , blender.exe,, Blender ; krita\r\n\"C:\\Program Files\\Foo\\Foo.exe\"\nbar,KRITA.EXE"), "tidied");
            Check.Equal("", SettingsAppList.Normalize(null), "null");
            Check.Equal("", SettingsAppList.Normalize(" , ; "), "only separators");
            var list = SettingsAppList.Normalize("UnrealEditor, Blender.exe");
            Check.That(Config.IsListed("blender", list) && Config.IsListed("unrealeditor.exe", list), "Config reads the list");
            Check.Equal(list, SettingsAppList.Normalize(list), "tidying twice changes nothing");
        }

        // ---- Backgrounds and the radial menu ---------------------------------------------------------------
        [VaelaTest]
        public static void BackgroundMediaRules()
        {
            var parts = SettingsMedia.Filter.Split('|');
            Check.Equal(8, parts.Length, "four filters");
            Check.Equal("Videos and pictures", parts[0], "first filter");
            Check.Equal("*.*", parts[7], "all files last");
            var both = new HashSet<string>(parts[1].Split(';'));
            var videos = new HashSet<string>(parts[3].Split(';'));
            var pictures = new HashSet<string>(parts[5].Split(';'));
            foreach (var e in new[] { "mp4", "m4v", "mov", "wmv", "avi", "mkv", "webm" })
            {
                Check.Equal("video", SettingsMedia.Kind(@"C:\Videos\clip." + e.ToUpperInvariant()), e + " is a video");
                Check.That(both.Contains("*." + e) && videos.Contains("*." + e) && !pictures.Contains("*." + e), e + " in the picker");
            }
            foreach (var e in new[] { "png", "jpg", "jpeg", "bmp", "gif", "tif", "tiff", "webp", "heic", "avif", "jxl" })
            {
                Check.Equal("image", SettingsMedia.Kind(@"C:\Pictures\still." + e), e + " is a picture");
                Check.That(both.Contains("*." + e) && pictures.Contains("*." + e) && !videos.Contains("*." + e), e + " in the picker");
            }
            Check.Equal("", SettingsMedia.Kind(@"C:\movies.mp4\notes"), "a dot in a folder name");
            Check.Equal("", SettingsMedia.Kind("readme.txt"), "not media");
            Check.Equal("", SettingsMedia.Kind(""), "nothing");
            Check.Equal("Windows wallpaper", SettingsMedia.FileLabel(""), "no background");
            Check.Equal("Rain.mp4", SettingsMedia.FileLabel(@"C:\Videos\Rain.mp4"), "file name");
            Check.Equal("b.png", SettingsMedia.FileLabel("/a/b.png"), "forward slashes");

            var list = SettingsSamples.Workspaces();
            Check.Equal("Work", SettingsMedia.Target(list, SettingsSamples.WorkId).Name, "the picked workspace");
            Check.Equal("Main", SettingsMedia.Target(list, null).Name, "else the current one");
            Check.Equal("Main", SettingsMedia.Target(list, "gone").Name, "a picked workspace that is gone");
            list[0].Current = false;
            list[2].Current = true;
            Check.Equal("Play", SettingsMedia.Target(list, null).Name, "the current one wherever it is");
            list[2].Current = false;
            Check.Equal("Main", SettingsMedia.Target(list, null).Name, "else the first");
            Check.That(SettingsMedia.Target(new List<WorkspaceInfo>(), null) == null, "no workspaces");
        }

        [VaelaTest]
        public static void ChooseBackgroundFindsWorkspaces()
        {
            // Without a window manager (the inert stand-in) the index is the configured workspace's.
            var ws = Config.Current.Workspaces;
            Check.Equal(ws[1].Id, SettingsService.WorkspaceIdAt(1), "second workspace");
            Check.Equal(ws[0].Id, SettingsService.WorkspaceIdAt(0), "first workspace");
            Check.Equal((string)null, SettingsService.WorkspaceIdAt(ws.Count), "past the last");
            Check.Equal((string)null, SettingsService.WorkspaceIdAt(-1), "negative");
        }

        [VaelaTest]
        public static void RadialSummary()
        {
            foreach (var e in Config.RadialEntries())
            {
                var icon = SettingsRadial.IconName(e);
                Check.That(icon == null || Icons.Has(icon), "icon for " + e.Label);
            }
            Check.Equal("view-grid", SettingsRadial.IconName(new RadialEntry { Type = "builtin", Target = "cycle-layout", Icon = "icon:view-grid" }), "named icon");
            Check.Equal(Catalog.Command("terminal").Icon, SettingsRadial.IconName(new RadialEntry { Type = "builtin", Target = "terminal", Icon = "" }), "a desktop action's icon");
            Check.Equal("app", SettingsRadial.IconName(new RadialEntry { Type = "builtin", Target = "files", Icon = "icon:no-such-icon" }), "unknown icon name");
            Check.Equal("utilities-terminal", SettingsRadial.IconName(new RadialEntry { Type = "command", Target = "ping localhost", Icon = "" }), "command line");
            var picture = new RadialEntry { Type = "app", Target = @"C:\Apps\x.exe", Icon = @"C:\Icons\x.png" };
            Check.Equal((string)null, SettingsRadial.IconName(picture), "an image file is drawn as itself");
            Check.Equal(@"C:\Icons\x.png", SettingsRadial.ImagePath(picture), "image file");
            Check.Equal((string)null, SettingsRadial.IconName(new RadialEntry { Type = "app", Target = "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", Icon = "" }), "an app shows its own icon");
            Check.Equal("Application", SettingsRadial.TypeLabel(picture), "app");
            Check.Equal("Command", SettingsRadial.TypeLabel(new RadialEntry { Type = "command" }), "command");
            Check.Equal("Desktop action", SettingsRadial.TypeLabel(new RadialEntry { Type = "builtin" }), "desktop action");
            Check.Equal("", SettingsRadial.PagesNote(8), "one page");
            Check.Equal("9 items on 2 pages of the menu", SettingsRadial.PagesNote(9), "two pages");
        }

        // ---- The panel -------------------------------------------------------------------------------------
        [VaelaTest]
        public static void ModuleOrderAndName()
        {
            var m = new SettingsUiModule();
            Check.Equal(60, m.Order, "order");
            Check.Equal("Settings", m.Name, "name");
        }

        [VaelaTest]
        public static void PanelBuildsQuietly()
        {
            int writes = 0;
            Action<string> count = delegate { writes++; };
            Config.Changed += count;
            try
            {
                var p = TestPanel();
                p.Refresh();
                p.Refresh();
                Check.Equal(0, writes, "building and refreshing write nothing");
                var column = (StackPanel)p.Scroller.Content;
                int last = -1;
                foreach (var id in SettingsSections.Ids)
                {
                    var card = p.Card(id);
                    Check.That(card != null, "a card for " + id);
                    var at = column.Children.IndexOf(card);
                    Check.That(at > last, id + " comes after the section before it");
                    last = at;
                    Check.Equal(SettingsSections.Title(id), AutomationProperties.GetName(card), "name of the " + id + " card");
                    Check.That(ShowsText(card, SettingsSections.Title(id)), "title of the " + id + " card");
                }
                Check.Equal(SettingsSections.Ids.Length, p.SectionIds.Count(), "no other cards");
                Check.Equal(Catalog.Shortcuts.Length, All<ToggleButton>(p.Card("shortcuts")).Count(t => AutomationProperties.GetName(t).Contains(": ")), "a row per shortcut");
                Check.Equal(Catalog.Strokes.Length, All<ComboBox>(p.Card("gesture-actions")).Count, "a chooser per stroke");
                Check.That(ShowsText(p.Card("radial"), "Terminal") && ShowsText(p.Card("radial"), "Commands"), "radial items listed");
                Check.That(ShowsText(p.Card("startup"), "Vaela for Windows " + AppHost.Version), "version shown");
                foreach (var page in Catalog.SystemPages) Check.That(ShowsText(p.Card("system"), page.Label), "tile " + page.Label);

                var sample = new SettingsPanel(SettingsSamples.Source(), null);   // what the previews draw
                sample.ShowRecordingState("Vaela Settings");
                Check.Equal(0, writes, "previews write nothing");
                NoFailures(p);
                NoFailures(sample);
            }
            finally { Config.Changed -= count; }
        }

        static void NoFailures(SettingsPanel p)
        {
            Check.That(p.Failures == 0, "a refresh or write failed: " + p.LastFailure);
        }

        [VaelaTest]
        public static void PanelControlsWriteSettings()
        {
            var p = TestPanel();
            var gap = Named<Slider>(p, "Gap between windows");
            Check.Near(8, gap.Value, 0.001, "gap shows the setting");
            gap.Value = 13.4;
            Check.Equal(13, Config.Current.Gap, "the slider writes the step it is on");
            Named<Slider>(p, "Hold time before the radial menu opens").Value = 1234;
            Check.Equal(1250, Config.Current.RadialDelay, "hold time in 50 ms steps");

            var trail = Named<CheckBox>(p, "Show the gesture trail");
            Check.That(trail.IsChecked != true, "trail off by default");
            trail.IsChecked = true;
            Check.That(Config.Current.ShowGestureTrail, "switch writes");
            var audible = Named<CheckBox>(p, "Pause videos even when their sound is on");
            Check.That(audible.IsChecked != true, "audible videos keep playing by default");
            audible.IsChecked = true;
            Check.That(!Config.Current.KeepAudible, "the switch is the inverse of KeepAudible");
            Named<CheckBox>(p, "F2 keeps renaming files in File Explorer").IsChecked = false;
            Check.That(!Config.Current.ExplorerKeepsF2, "F2 switch");

            var left = Named<ComboBox>(p, "Stroke Left");
            Check.Equal("previous", left.SelectedValue as string, "chooser shows the binding");
            left.SelectedValue = "next";
            Check.Equal("next", Config.Binding("L"), "chooser writes the binding");
            left.SelectedValue = "";
            Check.Equal("", Config.Binding("L"), "Disabled");
            left.SelectedValue = "previous";
            Check.That(!Config.Current.Bindings.ContainsKey("L"), "back to the default stores nothing");

            var apps = Named<TextBox>(p, "Apps that keep the right button");
            apps.Text = "blender.exe; Blender, krita";
            p.OnHidden();   // hiding saves what was typed
            Check.Equal("blender.exe, krita", Config.Current.RightButtonApps, "typed list saved, tidied");
            Check.Equal("blender.exe, krita", apps.Text, "the box shows the tidied list");

            // Background options go to the workspace whose options show: the current (first) one.
            var ws = Config.Current.Workspaces;
            Named<CheckBox>(p, "Mute").IsChecked = false;
            Check.That(!Config.OptionsFor(ws[0].Id).Muted, "unmuted");
            Named<Slider>(p, "Volume").Value = 72;
            Check.Equal(70, Config.OptionsFor(ws[0].Id).Volume, "volume in 5 % steps");
            Check.Equal(50, Config.OptionsFor(ws[1].Id).Volume, "other workspaces keep theirs");
            Named<Slider>(p, "Playback speed").Value = 140;
            Check.Equal(150, Config.OptionsFor(ws[0].Id).Speed, "speed in 25 % steps");
            Named<Slider>(p, "Crossfade between workspaces").Value = 1260;
            Check.Equal(1300, Config.Current.BackgroundTransition, "crossfade in 100 ms steps");
            Click(Named<Button>(p, "Use these options on every workspace"));
            Check.Equal(70, Config.OptionsFor(ws[2].Id).Volume, "options copied to every workspace");
            Check.That(!Config.OptionsFor(ws[1].Id).Muted, "mute copied too");
            NoFailures(p);
        }

        [VaelaTest]
        public static void PanelFollowsConfig()
        {
            var p = TestPanel();
            Config.Update(s => { s.Gap = 20; s.ShowGestureTrail = true; s.Bindings["DR"] = "minimize"; s.ViewportApps = "Maya"; s.SuspendOtherTilers = false; }, "*");
            int writes = 0;
            Action<string> count = delegate { writes++; };
            Config.Changed += count;
            try { p.Refresh(); }
            finally { Config.Changed -= count; }
            Check.Equal(0, writes, "following Config writes nothing back");
            Check.Near(20, Named<Slider>(p, "Gap between windows").Value, 0.001, "gap follows");
            Check.That(Named<CheckBox>(p, "Show the gesture trail").IsChecked == true, "switch follows");
            Check.That(Named<CheckBox>(p, "Pause Vaela's tiling while another tiling manager runs (komorebi, GlazeWM…)").IsChecked != true, "tiler switch follows");
            Check.Equal("minimize", Named<ComboBox>(p, "Stroke Down, then right").SelectedValue as string, "chooser follows");
            Check.Equal("Maya", Named<TextBox>(p, "Apps whose 3D view keeps the right button").Text, "list follows");
            Check.That(Named<Button>(p, "Reset gestures to defaults").IsEnabled, "reset offered once a stroke differs");

            // A background for the second workspace, then its options picked.
            var work = Config.Current.Workspaces[1];
            Config.SetBackground(work.Id, @"C:\Videos\Rain.mp4");
            p.Refresh();
            Check.That(ShowsText(p.Card("backgrounds"), "Rain.mp4"), "the row shows the file");
            Named<Button>(p, "Remove the background of " + work.Name);
            Check.That(ShowsText(p.Card("backgrounds"), "Options for " + Config.Current.Workspaces[0].Name), "options of the current workspace");
            p.SelectBackground(work.Id);
            Check.That(ShowsText(p.Card("backgrounds"), "Options for " + work.Name), "options of the picked workspace");
            Named<Slider>(p, "Dim").Value = 33;
            Check.Equal(35, Config.OptionsFor(work.Id).Dim, "dim written to the picked workspace");
            Check.Equal(0, Config.OptionsFor(Config.Current.Workspaces[0].Id).Dim, "the first workspace keeps its own");
            Config.SetBackground(work.Id, "");
            p.Refresh();
            Check.That(!ShowsText(p.Card("backgrounds"), "Rain.mp4") && ShowsText(p.Card("backgrounds"), "Windows wallpaper"), "removed");

            // The radial menu summary follows the menu.
            Config.SaveRadial(new List<RadialEntry> { new RadialEntry { Type = "command", Label = "Ping", Target = "ping localhost", Icon = "" } });
            p.Refresh();
            Check.That(ShowsText(p.Card("radial"), "Ping") && !ShowsText(p.Card("radial"), "Terminal"), "radial items follow");
            NoFailures(p);
        }

        [VaelaTest]
        public static void PanelMonitorSwitches()
        {
            var all = SettingsSamples.Monitors();
            var dell = all[0];
            var laptop = all[1];
            var p = TestPanel();
            var primary = Named<ToggleButton>(p, "Primary monitor");
            var chosen = Named<ToggleButton>(p, "Chosen monitors");
            var dellSwitch = Named<CheckBox>(p, SettingsMonitorRules.Label(dell, all));
            var laptopSwitch = Named<CheckBox>(p, SettingsMonitorRules.Label(laptop, all));
            Check.That(primary.IsChecked == true && chosen.IsChecked != true, "Primary by default");
            Check.That(dellSwitch.IsChecked == true && laptopSwitch.IsChecked != true, "switches show the covered monitor");
            Check.That(!dellSwitch.IsEnabled && !laptopSwitch.IsEnabled, "switches locked outside Chosen");

            Click(chosen);
            Check.Equal(dell.Key, Config.Current.Monitors, "Chosen starts from the primary monitor");
            p.Refresh();
            Check.That(chosen.IsChecked == true && primary.IsChecked != true, "Chosen selected");
            Check.That(!dellSwitch.IsEnabled && laptopSwitch.IsEnabled, "the last monitor locked, the other free");

            laptopSwitch.IsChecked = true;
            Check.Equal(dell.Key + "," + laptop.Key, Config.Current.Monitors, "laptop added");
            p.Refresh();
            Check.That(dellSwitch.IsEnabled && laptopSwitch.IsEnabled, "either can go now");
            dellSwitch.IsChecked = false;
            Check.Equal(laptop.Key, Config.Current.Monitors, "dell removed");
            p.Refresh();
            Check.That(!laptopSwitch.IsEnabled && laptopSwitch.IsChecked == true, "laptop is the last one");
            laptopSwitch.IsChecked = false;   // refused: Vaela never runs on no monitor
            Check.Equal(laptop.Key, Config.Current.Monitors, "the last monitor stays");
            p.Refresh();
            Check.That(laptopSwitch.IsChecked == true, "the switch goes back on");

            Click(Named<ToggleButton>(p, "All monitors"));
            Check.Equal("all", Config.Current.Monitors, "All");
            p.Refresh();
            Check.That(dellSwitch.IsChecked == true && laptopSwitch.IsChecked == true, "every monitor on");
            Click(primary);
            Check.Equal("primary", Config.Current.Monitors, "back to Primary");
            NoFailures(p);
        }

        [VaelaTest]
        public static void PanelShortcutRows()
        {
            var p = TestPanel();
            var keys = Named<ToggleButton>(p, "Vaela Settings: Win+Ctrl+S");
            var reset = Named<Button>(p, "Reset Vaela Settings to Win+Ctrl+S");
            Check.Equal("Win|Ctrl|S", string.Join("|", All<TextBlock>(keys).Select(t => t.Text)), "key caps");
            Check.Equal(Visibility.Collapsed, reset.Visibility, "no reset on the default");
            Check.That(ShowsText(p.Card("shortcuts"), "Only in Scrollable") && ShowsText(p.Card("shortcuts"), "Only in Auto Tiling and Scrollable"), "layout notes");

            ShortcutStore.Assign("Vaela Settings", "Win+Ctrl+K", false);
            p.Refresh();
            Check.Equal("Vaela Settings: Win+Ctrl+K", AutomationProperties.GetName(keys), "the row shows the new keys");
            Check.Equal("Win|Ctrl|K", string.Join("|", All<TextBlock>(keys).Select(t => t.Text)), "new key caps");
            Check.Equal(Visibility.Visible, reset.Visibility, "reset offered");

            ShortcutStore.Assign("Vaela Settings", "", false);
            p.Refresh();
            Check.Equal("Vaela Settings: None", AutomationProperties.GetName(keys), "removed");
            Check.That(ShowsText(keys, "None"), "shows None");

            p.ShowRecordingState("Vaela Settings");
            Check.That(keys.IsChecked == true, "the recording row is checked");
            Check.Equal("Vaela Settings: " + SettingsShortcuts.RecordingHint, AutomationProperties.GetName(keys), "the recording row's name");
            Check.That(ShowsText(keys, SettingsShortcuts.RecordingHint), "shows the hint");
            Check.Equal("Vaela Settings", p.RecordingId, "waiting for keys");
            p.OnDeactivated();   // another window took the keyboard (Services.Input is the inert stand-in here)
            Check.Equal((string)null, p.RecordingId, "losing the keyboard cancels the recording");
            Check.That(keys.IsChecked != true && ShowsText(keys, "None"), "the row is back to normal");
            p.ShowRecordingState("Quick Commands");
            p.OnHidden();
            Check.Equal((string)null, p.RecordingId, "hiding cancels the recording");
            Check.That(Named<ToggleButton>(p, "Quick Commands: F2").IsChecked != true, "that row is back to normal too");
            NoFailures(p);
        }

        [VaelaTest]
        public static void PanelScrollsToSections()
        {
            var p = new SettingsPanel(SettingsSamples.Source(), null);
            var root = p.Root;
            root.Measure(new Size(636, 560));
            root.Arrange(new Rect(0, 0, 636, 560));
            root.UpdateLayout();
            double last = -1;
            foreach (var id in SettingsSections.Ids)
            {
                var y = p.OffsetOf(id);
                Check.That(y > last, id + " lies below the section before it");
                last = y;
            }
            var sv = p.Scroller;
            Check.That(sv.ScrollableHeight > 0, "the column is taller than the window");
            p.ScrollTo("vaela:shortcuts", false);
            root.UpdateLayout();
            Check.Near(Math.Min(p.OffsetOf("shortcuts"), sv.ScrollableHeight), sv.VerticalOffset, 1, "scrolled to shortcuts");
            Check.That(sv.VerticalOffset > 0, "scrolled at all");
            p.ScrollTo("Startup", false);
            root.UpdateLayout();
            Check.Near(Math.Min(p.OffsetOf("startup"), sv.ScrollableHeight), sv.VerticalOffset, 1, "scrolled to the end");
            p.ScrollTo("layout", false);
            root.UpdateLayout();
            Check.Near(0, sv.VerticalOffset, 1, "back at the top");
            p.ScrollTo("nonsense", false);
            root.UpdateLayout();
            Check.Near(0, sv.VerticalOffset, 1, "an unknown section changes nothing");
            NoFailures(p);
        }

        // Upstream's Window layout and Monitors rows: separate buttons 6 apart that fill the row, each
        // sized by its own content (a RowLayout of VButtons), not one bar of equal segments.
        [VaelaTest]
        public static void ChoiceRowsAreSeparateButtons()
        {
            var p = new SettingsPanel(SettingsSamples.Source(), null);
            var root = p.Root;
            root.Measure(new Size(612, 560));
            root.Arrange(new Rect(0, 0, 612, 560));
            root.UpdateLayout();
            var rows = new[] { new[] { "Float", "Auto Tiling", "Scrollable" }, new[] { "Primary monitor", "All monitors", "Chosen monitors" } };
            foreach (var names in rows)
            {
                var buttons = names.Select(n => Named<ToggleButton>(p, n)).ToList();
                var row = LogicalTreeHelper.GetParent(buttons[0]) as Panel;
                Check.That(row != null && !(row is UniformGrid) && buttons.All(b => LogicalTreeHelper.GetParent(b) == row), names[0] + ": one row, not equal segments");
                for (int i = 1; i < buttons.Count; i++)
                {
                    var a = buttons[i - 1];
                    double gap = buttons[i].TranslatePoint(new Point(0, 0), row).X - a.TranslatePoint(new Point(a.ActualWidth, 0), row).X;
                    Check.Near(6, gap, 0.5, names[i - 1] + " to " + names[i]);
                }
                var last = buttons[buttons.Count - 1];
                Check.Near(row.ActualWidth, last.TranslatePoint(new Point(last.ActualWidth, 0), row).X - buttons[0].TranslatePoint(new Point(0, 0), row).X, 0.5, names[0] + ": the row is filled");
            }
            Check.That(Named<ToggleButton>(p, "Float").ActualWidth + 20 < Named<ToggleButton>(p, "Auto Tiling").ActualWidth, "Float is narrower than Auto Tiling, as its label is");
            NoFailures(p);
        }
    }
}
