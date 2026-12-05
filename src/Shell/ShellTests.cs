// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Drawing = System.Drawing;

namespace Vaela.Shell
{
    static class ShellTests
    {
        const string Installed = @"C:\Users\Someone\AppData\Local\Programs\Vaela\Vaela.exe";
        const string Quoted = "\"" + Installed + "\"";
        static readonly byte[] DisabledBytes = { 3, 0, 0, 0, 0x10, 0x5e, 0x2a, 0x0c, 0x7b, 0x5a, 0xdb, 0x01 };
        static readonly byte[] EnabledBytes = { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };

        static ShellStartupInput Input(ShellStartupTrigger trigger, bool wanted, string last, string run, byte[] approved)
        {
            return new ShellStartupInput { IsInstalledCopy = true, Trigger = trigger, Wanted = wanted, LastApplied = last, RunValue = run, Approved = approved, InstalledExe = Installed };
        }

        // ---- Module -------------------------------------------------------------------------------

        [VaelaTest]
        public static void ModuleShape()
        {
            var m = new ShellModule();
            Check.Equal(70, m.Order, "order");
            Check.Equal("Shell", m.Name, "name");
            Check.That(typeof(ShellModule).GetConstructor(Type.EmptyTypes) != null, "public parameterless constructor");
            int modules = typeof(ShellModule).Assembly.GetTypes().Count(t => t.Namespace == "Vaela.Shell" && typeof(IVaelaModule).IsAssignableFrom(t));
            Check.Equal(1, modules, "one module class in Vaela.Shell");
        }

        // ---- Start at sign-in -----------------------------------------------------------------------

        [VaelaTest]
        public static void InstalledCopyIsRecognised()
        {
            Check.Equal(@"C:\Local\Programs\Vaela\Vaela.exe", ShellStartupRules.InstalledExe(@"C:\Local"), "installed path");
            Check.That(ShellStartupRules.IsInstalledCopy(Installed, Installed), "same path");
            Check.That(ShellStartupRules.IsInstalledCopy(Installed.ToUpperInvariant(), Installed), "case does not matter");
            Check.That(ShellStartupRules.IsInstalledCopy(@"c:\users\someone\appdata\local\programs\vaela\VAELA.EXE", Installed), "mixed case");
            Check.That(ShellStartupRules.IsInstalledCopy(@"C:\Users\Someone\AppData\Local\Programs\Vaela\..\Vaela\Vaela.exe", Installed), "normalised");
            Check.That(!ShellStartupRules.IsInstalledCopy(@"C:\Users\Someone\VaelaWindows\out\Vaela.exe", Installed), "development build");
            Check.That(!ShellStartupRules.IsInstalledCopy(@"C:\Users\Someone\VaelaWindows\out\check\Shell\Vaela-Shell.exe", Installed), "module check");
            Check.That(!ShellStartupRules.IsInstalledCopy(@"C:\Users\Someone\AppData\Local\Programs\Vaela\Vaela2.exe", Installed), "other file");
            Check.That(!ShellStartupRules.IsInstalledCopy(null, Installed), "no path");
            Check.That(!ShellStartupRules.IsInstalledCopy("", Installed), "empty path");
            Check.That(!ShellStartupRules.IsInstalledCopy("C:\\bad\"path", Installed), "invalid path");
        }

        [VaelaTest]
        public static void RunValueParsing()
        {
            Check.Equal(Quoted, ShellStartupRules.RunCommand(Installed), "quoted");
            Check.That(ShellStartupRules.PointsTo(Quoted, Installed), "quoted path");
            Check.That(ShellStartupRules.PointsTo("  " + Quoted + "  ", Installed), "spaces around");
            Check.That(ShellStartupRules.PointsTo(Installed, Installed), "unquoted path");
            Check.That(ShellStartupRules.PointsTo(Quoted.ToLowerInvariant(), Installed), "other case");
            Check.That(!ShellStartupRules.PointsTo(Quoted + " --settings", Installed), "with arguments");
            Check.That(!ShellStartupRules.PointsTo(Installed + " --settings", Installed), "unquoted with arguments");
            Check.That(!ShellStartupRules.PointsTo("\"C:\\Users\\Someone\\VaelaWindows\\out\\Vaela.exe\"", Installed), "elsewhere");
            Check.That(!ShellStartupRules.PointsTo("\"" + Installed, Installed), "unclosed quote");
            var expanded = Environment.ExpandEnvironmentVariables(@"%SystemRoot%\Vaela\Vaela.exe");
            Check.That(ShellStartupRules.PointsTo("\"%SystemRoot%\\Vaela\\Vaela.exe\"", expanded), "environment variables expanded");
            Check.That(!ShellStartupRules.PointsTo("", Installed), "empty");
            Check.That(!ShellStartupRules.PointsTo(null, Installed), "null");
        }

        [VaelaTest]
        public static void StartupApprovedBytes()
        {
            Check.That(!ShellStartupRules.IsDisabled(null), "no value is enabled");
            Check.That(!ShellStartupRules.IsDisabled(new byte[0]), "empty value is enabled");
            Check.That(!ShellStartupRules.IsDisabled(EnabledBytes), "02 is enabled");
            Check.That(!ShellStartupRules.IsDisabled(new byte[] { 6, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }), "06 is enabled");
            Check.That(ShellStartupRules.IsDisabled(DisabledBytes), "03 + FILETIME is disabled");
            Check.That(ShellStartupRules.IsDisabled(new byte[] { 7, 0, 0, 0 }), "07 is disabled");
            Check.That(ShellStartupRules.IsDisabled(new byte[] { 1 }), "01 is disabled");
            var e = ShellStartupRules.EnabledBytes();
            Check.Equal(12, e.Length, "enabled value length");
            Check.Equal(2, (int)e[0], "enabled flag");
            Check.That(e.Skip(1).All(b => b == 0), "no timestamp when enabled");
            Check.Equal(ShellStartupRules.Off, ShellStartupRules.State(null, DisabledBytes, Installed), "no Run value");
            Check.Equal(ShellStartupRules.Disabled, ShellStartupRules.State(Quoted, DisabledBytes, Installed), "disabled");
            Check.Equal(ShellStartupRules.On, ShellStartupRules.State(Quoted, EnabledBytes, Installed), "on");
            Check.Equal(ShellStartupRules.On, ShellStartupRules.State(Quoted, null, Installed), "on without StartupApproved");
            Check.Equal(ShellStartupRules.Elsewhere, ShellStartupRules.State("\"D:\\Old\\Vaela.exe\"", null, Installed), "elsewhere");
        }

        [VaelaTest]
        public static void DevelopmentBuildNeverTouchesTheRegistry()
        {
            foreach (var trigger in new[] { ShellStartupTrigger.Start, ShellStartupTrigger.OptionChanged })
                foreach (var wanted in new[] { true, false })
                    foreach (var last in new[] { null, "on", "off", "disabled" })
                        foreach (var run in new[] { null, Quoted, "\"D:\\Other\\Vaela.exe\"" })
                            foreach (var approved in new[] { null, EnabledBytes, DisabledBytes })
                            {
                                var i = Input(trigger, wanted, last, run, approved);
                                i.IsInstalledCopy = false;
                                var p = ShellStartupRules.Decide(i);
                                Check.That(p.IsEmpty, "nothing done for a development build (" + trigger + ", " + wanted + ", " + last + ", " + run + ")");
                            }
        }

        [VaelaTest]
        public static void TurningTheOptionOnRegisters()
        {
            var p = ShellStartupRules.Decide(Input(ShellStartupTrigger.OptionChanged, true, "off", null, null));
            Check.Equal(Quoted, p.WriteRun, "Run value written");
            Check.That(!p.DeleteRun && p.WriteApproved == null && !p.DeleteApproved, "nothing else");
            Check.That(!p.SetWanted.HasValue, "setting left alone");
            Check.Equal("on", p.Record, "recorded");

            p = ShellStartupRules.Decide(Input(ShellStartupTrigger.OptionChanged, true, "off", "\"D:\\Old place\\Vaela.exe\" --x", null));
            Check.Equal(Quoted, p.WriteRun, "a value pointing elsewhere is replaced");

            p = ShellStartupRules.Decide(Input(ShellStartupTrigger.OptionChanged, true, "on", Quoted, null));
            Check.That(p.IsEmpty, "already registered: nothing to do");
        }

        [VaelaTest]
        public static void TurningTheOptionOnReenablesATaskManagerDisabledEntry()
        {
            var p = ShellStartupRules.Decide(Input(ShellStartupTrigger.OptionChanged, true, "disabled", Quoted, DisabledBytes));
            Check.That(p.WriteRun == null, "Run value already right");
            Check.That(p.WriteApproved != null && p.WriteApproved.SequenceEqual(EnabledBytes), "re-enabled with 02 00 ...");
            Check.That(!ShellStartupRules.IsDisabled(p.WriteApproved), "the written value reads as enabled");
            Check.Equal("on", p.Record, "recorded");

            p = ShellStartupRules.Decide(Input(ShellStartupTrigger.OptionChanged, true, "on", Quoted, EnabledBytes));
            Check.That(p.WriteApproved == null && !p.DeleteApproved, "an enabled entry is left alone");
        }

        [VaelaTest]
        public static void TurningTheOptionOffUnregisters()
        {
            var p = ShellStartupRules.Decide(Input(ShellStartupTrigger.OptionChanged, false, "on", Quoted, EnabledBytes));
            Check.That(p.DeleteRun, "Run value removed");
            Check.That(p.DeleteApproved, "StartupApproved value removed");
            Check.That(p.WriteRun == null && p.WriteApproved == null, "nothing written");
            Check.Equal("off", p.Record, "recorded");

            p = ShellStartupRules.Decide(Input(ShellStartupTrigger.OptionChanged, false, "on", "\"D:\\Other\\Vaela.exe\"", null));
            Check.That(p.DeleteRun && !p.DeleteApproved, "Vaela's value goes wherever it points");

            p = ShellStartupRules.Decide(Input(ShellStartupTrigger.OptionChanged, false, "off", null, null));
            Check.That(p.IsEmpty, "already off: nothing to do");
        }

        [VaelaTest]
        public static void FirstStartFollowsTheInstaller()
        {
            // install.ps1 wrote the Run value.
            var p = ShellStartupRules.Decide(Input(ShellStartupTrigger.Start, true, null, Quoted, null));
            Check.That(!p.TouchesRegistry, "nothing written");
            Check.That(!p.SetWanted.HasValue, "setting already on");
            Check.Equal("on", p.Record, "recorded");
            // install.ps1 -NoStartup: no Run value, and the setting (default on) follows.
            p = ShellStartupRules.Decide(Input(ShellStartupTrigger.Start, true, null, null, null));
            Check.That(!p.TouchesRegistry, "nothing written for -NoStartup");
            Check.Equal(false, p.SetWanted.GetValueOrDefault(true), "setting turned off");
            Check.Equal("off", p.Record, "recorded");
            // Reinstalled after the user had turned it off: the installer's entry wins.
            p = ShellStartupRules.Decide(Input(ShellStartupTrigger.Start, false, "off", Quoted, null));
            Check.That(!p.TouchesRegistry, "entry kept");
            Check.Equal(true, p.SetWanted.GetValueOrDefault(false), "setting turned on");
        }

        [VaelaTest]
        public static void StartRespectsTaskManager()
        {
            var p = ShellStartupRules.Decide(Input(ShellStartupTrigger.Start, true, "on", Quoted, DisabledBytes));
            Check.That(!p.TouchesRegistry, "the disabled entry is not switched back on");
            Check.Equal(false, p.SetWanted.GetValueOrDefault(true), "the setting shows it is off");
            Check.Equal("disabled", p.Record, "recorded");
            // Next start: in step.
            p = ShellStartupRules.Decide(Input(ShellStartupTrigger.Start, false, "disabled", Quoted, DisabledBytes));
            Check.That(p.IsEmpty, "nothing more to do");
            // Re-enabled in Task Manager later: the setting follows.
            p = ShellStartupRules.Decide(Input(ShellStartupTrigger.Start, false, "disabled", Quoted, EnabledBytes));
            Check.Equal(true, p.SetWanted.GetValueOrDefault(false), "setting turned on");
            Check.That(!p.TouchesRegistry, "nothing written");
            // Removed by another tool.
            p = ShellStartupRules.Decide(Input(ShellStartupTrigger.Start, true, "on", null, null));
            Check.Equal(false, p.SetWanted.GetValueOrDefault(true), "removed elsewhere: setting off");
            Check.That(!p.TouchesRegistry, "not re-created");
        }

        [VaelaTest]
        public static void StartAppliesASettingChangedMeanwhile()
        {
            // Turned off in a development build's Settings, which could not touch the registry.
            var p = ShellStartupRules.Decide(Input(ShellStartupTrigger.Start, false, "on", Quoted, null));
            Check.That(p.DeleteRun, "Run value removed");
            Check.That(!p.SetWanted.HasValue, "setting kept");
            Check.Equal("off", p.Record, "recorded");
            // Turned on meanwhile.
            p = ShellStartupRules.Decide(Input(ShellStartupTrigger.Start, true, "off", null, null));
            Check.Equal(Quoted, p.WriteRun, "Run value written");
            Check.Equal("on", p.Record, "recorded");
            // In step.
            p = ShellStartupRules.Decide(Input(ShellStartupTrigger.Start, true, "on", Quoted, EnabledBytes));
            Check.That(p.IsEmpty, "in step: nothing to do");
            p = ShellStartupRules.Decide(Input(ShellStartupTrigger.Start, false, "off", null, null));
            Check.That(p.IsEmpty, "in step while off");
        }

        [VaelaTest]
        public static void StartRepairsAValuePointingElsewhere()
        {
            var p = ShellStartupRules.Decide(Input(ShellStartupTrigger.Start, true, "on", "\"D:\\Old\\Vaela.exe\"", null));
            Check.Equal(Quoted, p.WriteRun, "repaired");
            Check.That(!p.SetWanted.HasValue, "setting already on");
            Check.That(p.Record == null, "already recorded as on");
            p = ShellStartupRules.Decide(Input(ShellStartupTrigger.Start, false, "off", "\"D:\\Old\\Vaela.exe\"", null));
            Check.Equal(Quoted, p.WriteRun, "repaired");
            Check.Equal(true, p.SetWanted.GetValueOrDefault(false), "setting follows the entry");
        }

        // ---- Notifications ------------------------------------------------------------------------

        static ShellNotification N(string title, string text) { return new ShellNotification { Title = title, Text = text }; }

        [VaelaTest]
        public static void NotificationsAreSpacedOut()
        {
            var l = new ShellNotifyLimiter();
            Check.Equal(ShellNotifyDecision.Show, l.Offer(N("A", "1"), 0), "the first shows at once");
            Check.Equal(ShellNotifyDecision.Queued, l.Offer(N("B", "2"), 100), "the next waits 3 s");
            Check.Equal(3000L, l.NextDue(), "due 3 s after the first");
            Check.That(l.Next(2999) == null, "not before");
            var n = l.Next(3000);
            Check.That(n != null && n.Title == "B", "then it shows");
            Check.Equal(-1L, l.NextDue(), "nothing waits");
            Check.Equal(ShellNotifyDecision.Queued, l.Offer(N("C", "3"), 4000), "1 s later it waits again");
            Check.Equal(6000L, l.NextDue(), "3 s after the last one shown");
            Check.Equal(ShellNotifyDecision.Queued, l.Offer(N("D", "4"), 4100), "queued behind");
            Check.Equal("C", l.Next(6000).Title, "in order");
            Check.That(l.Next(6000) == null, "one per 3 s");
            Check.Equal("D", l.Next(9000).Title, "next turn");
            Check.Equal(ShellNotifyDecision.Show, l.Offer(N("E", "5"), 13000), "a quiet moment later: at once");
        }

        [VaelaTest]
        public static void NotificationQueueHoldsThree()
        {
            var l = new ShellNotifyLimiter();
            l.Offer(N("first", "x"), 0);
            Check.Equal(ShellNotifyDecision.Queued, l.Offer(N("a", "x"), 10), "1st waiting");
            Check.Equal(ShellNotifyDecision.Queued, l.Offer(N("b", "x"), 20), "2nd waiting");
            Check.Equal(ShellNotifyDecision.Queued, l.Offer(N("c", "x"), 30), "3rd waiting");
            Check.Equal(ShellNotifyDecision.Dropped, l.Offer(N("d", "x"), 40), "a 4th is dropped");
            Check.Equal(3, l.Pending, "three wait");
            Check.Equal("a", l.Next(3000).Title, "the earliest first");
            Check.Equal(ShellNotifyDecision.Queued, l.Offer(N("e", "x"), 3100), "room again");
        }

        [VaelaTest]
        public static void RepeatedNotificationsAreDropped()
        {
            var l = new ShellNotifyLimiter();
            Check.Equal(ShellNotifyDecision.Show, l.Offer(N("Could not start", "x.exe"), 0), "first");
            Check.Equal(ShellNotifyDecision.Dropped, l.Offer(N("Could not start", "x.exe"), 5000), "a repeat within 30 s");
            Check.Equal(ShellNotifyDecision.Queued, l.Offer(N("Could not start", "y.exe"), 1000), "a different text is not a repeat");
            Check.Equal(ShellNotifyDecision.Dropped, l.Offer(N("Could not start", "y.exe"), 1500), "a repeat of one waiting");
            Check.Equal(ShellNotifyDecision.Dropped, l.Offer(N("Could not start", "x.exe"), 29999), "still within 30 s");
            Check.Equal("y.exe", l.Next(3000).Text, "the waiting one");
            Check.Equal(ShellNotifyDecision.Show, l.Offer(N("Could not start", "x.exe"), 33000), "after 30 s it shows again");
        }

        [VaelaTest]
        public static void NotificationTextIsTidied()
        {
            var n = ShellNotifyLimiter.Normalize("  Title\r\nsecond line ", "  body  ");
            Check.Equal("Title second line", n.Title, "one-line title");
            Check.Equal("body", n.Text, "trimmed text");
            n = ShellNotifyLimiter.Normalize("Only a title", "");
            Check.Equal("", n.Title, "no title");
            Check.Equal("Only a title", n.Text, "the title becomes the text");
            Check.That(ShellNotifyLimiter.Normalize(" ", null) == null, "nothing to say");
            n = ShellNotifyLimiter.Normalize(new string('t', 100), new string('x', 400));
            Check.Equal(63, n.Title.Length, "title fits");
            Check.Equal(255, n.Text.Length, "text fits");
            Check.That(n.Text.EndsWith("\u2026"), "cut text ends with an ellipsis");
            n = ShellNotifyLimiter.Normalize("", new string('x', 253) + "\U0001F600" + "tail");
            Check.That(!char.IsHighSurrogate(n.Text[n.Text.Length - 2]), "no half emoji");
        }

        [VaelaTest]
        public static void WelcomeMessage()
        {
            var m = ShellWelcome.Message("F2", true);
            Check.Equal("Vaela is running", m.Title, "title");
            Check.Equal("Hold the right mouse button for the radial menu and press F2 for Quick Commands. The Vaela icon in the notification area has Settings and Exit.", m.Text, "text");
            Check.Equal("Vaela is running. Hold the right mouse button for the radial menu and press F2 for Quick Commands. The Vaela icon in the notification area has Settings and Exit.",
                m.Title + ". " + m.Text, "title and text read as the one message");
            Check.That(ShellNotifyLimiter.Normalize(m.Title, m.Text).Text == m.Text, "fits a balloon");
            m = ShellWelcome.Message("", true);
            Check.Equal("Hold the right mouse button for the radial menu. The Vaela icon in the notification area has Settings and Exit.", m.Text, "no Quick Commands keys");
            m = ShellWelcome.Message("ctrl+meta+q", false);
            Check.Equal("Press Win+Ctrl+Q for Quick Commands. The Vaela icon in the notification area has Settings and Exit.", m.Text, "gestures off, other keys");
            Check.Equal(ShellWelcome.Message(Config.ShortcutKeys("Quick Commands"), Config.Current.Gestures).Text, ShellWelcome.Message("F2", true).Text, "defaults");
            Check.That(string.IsNullOrEmpty(Config.GetExtra(ShellWelcome.ExtraKey)), "not welcomed in fresh settings");
        }

        // ---- Tray menu ------------------------------------------------------------------------------

        static string Labels(List<ShellMenuEntry> m) { return string.Join("|", m.Select(e => e.IsSeparator ? "-" : e.Label)); }

        [VaelaTest]
        public static void TrayMenuWhileRunning()
        {
            var m = ShellTrayMenuModel.Build(false, true, true, "Win+Ctrl+S", "F2");
            Check.Equal("Vaela Settings|Quick Commands|-|Pause Vaela|Show all windows|-|Exit Vaela", Labels(m), "items");
            Check.That(m.All(e => e.Enabled), "all enabled");
            Check.Equal("Win+Ctrl+S", m[0].Keys, "Settings keys");
            Check.Equal("F2", m[1].Keys, "Quick Commands keys");
            Check.Equal("pause", m[3].Icon, "pause icon");
            Check.Equal("pause", m[3].Id, "pause action");
            foreach (var e in m) if (!e.IsSeparator) Check.That(Icons.Has(e.Icon), "icon " + e.Icon);
            Check.Equal("Vaela", ShellTrayMenuModel.Tooltip(false), "tooltip");
        }

        [VaelaTest]
        public static void TrayMenuWhilePaused()
        {
            var m = ShellTrayMenuModel.Build(true, true, true, "Win+Ctrl+S", "F2");
            Check.Equal("Vaela Settings|Quick Commands|-|Resume Vaela|Show all windows|-|Exit Vaela", Labels(m), "items");
            Check.That(m.All(e => e.Enabled), "all enabled");
            Check.That(m.All(e => e.Keys == ""), "no keys while the hooks pass everything through");
            Check.Equal("resume", m[3].Id, "resume action");
            Check.Equal("play", m[3].Icon, "resume icon");
            Check.Equal("Vaela (paused)", ShellTrayMenuModel.Tooltip(true), "tooltip");
        }

        [VaelaTest]
        public static void TrayMenuFollowsServicesAndKeys()
        {
            var m = ShellTrayMenuModel.Build(false, false, false, "", "none");
            Check.That(!m[0].Enabled && !m[1].Enabled, "Settings and Quick Commands disabled without their modules");
            Check.That(m[3].Enabled && m[4].Enabled && m[6].Enabled, "pause, show all and exit always work");
            Check.Equal("", m[0].Keys, "removed shortcut");
            Check.Equal("", m[1].Keys, "none");
            m = ShellTrayMenuModel.Build(false, true, true, "meta+ctrl+s", "f2");
            Check.Equal("Win+Ctrl+S", m[0].Keys, "canonical keys");
            Check.Equal("F2", m[1].Keys, "canonical F2");
            Check.That(!ShellTrayMenuModel.IsAvailable(Services.Settings), "Core's stand-in Settings is not a module");
            Check.That(!ShellTrayMenuModel.IsAvailable(Services.Commands), "Core's stand-in Quick Commands");
            Check.That(!ShellTrayMenuModel.IsAvailable(null), "null");
            Check.That(ShellTrayMenuModel.IsAvailable(new ShellNotifier()), "a module's service");
        }

        // ---- Icon -------------------------------------------------------------------------------------

        static bool Near(System.Windows.Media.Color w, Drawing.Color d) { return w.R == d.R && w.G == d.G && w.B == d.B; }

        [VaelaTest]
        public static void IconColoursAreThemeColours()
        {
            Check.That(Near(Theme.Panel, ShellIconArt.Tile), "tile is the panel colour");
            Check.That(Near(Theme.Text, ShellIconArt.Light), "stars are the text colour");
            Check.That(Near(Theme.Accent, ShellIconArt.Accent), "coral accent");
            Check.That(Near(Theme.Muted, ShellIconArt.PausedLight), "paused stars are muted");
            Check.That(Near(Theme.Faint, ShellIconArt.PausedAccent), "paused accent is faint");
        }

        static int Count(byte[] px, Func<int, int, int, int, bool> test)
        {
            int n = 0;
            for (int i = 0; i < px.Length; i += 4) if (test(px[i + 2], px[i + 1], px[i], px[i + 3])) n++;
            return n;
        }

        [VaelaTest]
        public static void IconIsDrawnAtEverySize()
        {
            foreach (var size in ShellIconArt.Sizes)
                foreach (var paused in new[] { false, true })
                    using (var b = ShellIconArt.Draw(size, paused))
                    {
                        var what = size + " px" + (paused ? " paused" : "");
                        Check.Equal(size, b.Width, what + " width");
                        Check.Equal(size, b.Height, what + " height");
                        var px = ShellIconArt.Pixels(b);
                        Check.Equal(0, (int)px[3], what + ": the corner outside the rounded tile is transparent");
                        int c = ((size / 2) * size + size / 2) * 4;
                        Check.Equal(255, (int)px[c + 3], what + ": the tile is opaque");
                        int coral = Count(px, (r, g, bl, a) => a > 200 && r > 200 && g > 80 && g < 130 && bl > 55 && bl < 105);
                        int warm = Count(px, (r, g, bl, a) => a > 0 && r - bl > 40);
                        if (paused) Check.Equal(0, warm, what + ": no colour while paused");
                        else Check.That(coral >= Math.Max(1, size * size / 400), what + ": the coral star shows (" + coral + " px)");
                        int light = Count(px, (r, g, bl, a) => a > 200 && r > 120 && Math.Abs(r - bl) < 20);
                        Check.That(light >= Math.Max(2, size * size / 300), what + ": the V shows (" + light + " px)");
                    }
            Check.Equal(0, ShellIconArt.Detail(16), "bold V at 16");
            Check.Equal(0, ShellIconArt.Detail(24), "bold V at 24");
            Check.Equal(1, ShellIconArt.Detail(32), "fewer stars at 32");
            Check.Equal(1, ShellIconArt.Detail(40), "fewer stars at 40");
            Check.Equal(2, ShellIconArt.Detail(48), "full mark from 48");
        }

        [VaelaTest]
        public static void IcoRoundTrip()
        {
            var bytes = ShellIconArt.BuildIco(ShellIconArt.Sizes, false);
            var frames = ShellIconArt.ReadIco(bytes);
            Check.Equal(ShellIconArt.Sizes.Length, frames.Count, "one image per size");
            for (int i = 0; i < frames.Count; i++)
            {
                var f = frames[i];
                int size = ShellIconArt.Sizes[i];
                Check.Equal(size, f.Width, "width " + size);
                Check.Equal(size, f.Height, "height " + size);
                Check.Equal(32, f.BitCount, "32-bit " + size);
                Check.Equal(size >= ShellIconArt.PngFrom, f.IsPng, "PNG from 128 px, DIB below (" + size + ")");
                using (var drawn = ShellIconArt.Draw(size, false))
                using (var read = ShellIconArt.Decode(f))
                {
                    Check.Equal(size, read.Width, "decoded width " + size);
                    Check.That(ShellIconArt.Pixels(drawn).SequenceEqual(ShellIconArt.Pixels(read)), "lossless at " + size);
                }
            }
            if (!frames[0].IsPng)
            {
                // The DIB header doubles the height for the mask and the mask marks transparent pixels.
                var d = frames[0].Data;
                Check.Equal(40, BitConverter.ToInt32(d, 0), "BITMAPINFOHEADER");
                Check.Equal(32, BitConverter.ToInt32(d, 8), "height doubled");
                int maskStart = 40 + 16 * 16 * 4;
                Check.Equal(40 + 16 * 16 * 4 + 4 * 16, d.Length, "16 mask rows of 4 bytes");
                Check.That((d[maskStart + 15 * 4] & 0x80) != 0, "the top-left corner is masked out");
            }
        }

        [VaelaTest]
        public static void IcoLoadsInSystemDrawing()
        {
            var bytes = ShellIconArt.BuildIco(ShellIconArt.Sizes, false);
            // The whole file, picked from by size. (System.Drawing's best fit reads the stored width 0
            // as 0 rather than 256, so it never picks the 256 px image itself; Windows' loader does.)
            foreach (var size in new[] { 16, 20, 24, 32, 48, 64, 128 })
                using (var ms = new MemoryStream(bytes))
                using (var icon = new Drawing.Icon(ms, size, size))
                {
                    Check.That(icon.Handle != IntPtr.Zero, "Windows accepts the file at " + size + " px");
                    Check.Equal(size, icon.Width, "System.Drawing picks " + size);
                }
            // Every image as stored, through Windows' CreateIconFromResourceEx: DIBs and PNGs alike.
            foreach (var f in ShellIconArt.ReadIco(bytes))
                using (var ms = new MemoryStream(ShellIconArt.SingleImageIco(f)))
                using (var icon = new Drawing.Icon(ms))
                {
                    Check.That(icon.Handle != IntPtr.Zero, "Windows accepts the " + f.Width + " px image");
                    Check.Equal(f.Width, icon.Width, "the " + f.Width + " px image's HICON width");
                    Check.Equal(f.Height, icon.Height, "the " + f.Width + " px image's HICON height");
                }
            using (var b = ShellIconArt.Draw(20, true))
            using (var icon = ShellIconArt.ToIcon(b))
            using (var back = icon.ToBitmap())
            {
                Check.Equal(20, icon.Width, "ToIcon keeps the size");
                Check.Equal(20, back.Width, "the HICON image is 20 px");
                Check.That(ShellIconArt.Pixels(back)[3] == 0, "and transparent outside the tile");
            }
        }

        [VaelaTest]
        public static void IcoReaderRejectsOtherFiles()
        {
            foreach (var bad in new[] { null, new byte[0], new byte[] { 0, 0, 2, 0, 1, 0 }, new byte[] { 0, 0, 1, 0, 1, 0 },
                                        Enumerable.Repeat((byte)0x41, 64).ToArray() })
            {
                bool threw = false;
                try { ShellIconArt.ReadIco(bad); }
                catch (InvalidDataException) { threw = true; }
                Check.That(threw, "rejected: " + (bad == null ? "null" : bad.Length + " bytes"));
            }
            var good = ShellIconArt.BuildIco(new[] { 16 }, false);
            good[6 + 12] = 0xF0;   // image offset beyond the end
            bool cut = false;
            try { ShellIconArt.ReadIco(good); }
            catch (InvalidDataException) { cut = true; }
            Check.That(cut, "an image outside the file is rejected");
        }

        static ShellIcoFrame F(int size, int bits) { return new ShellIcoFrame { Width = size, Height = size, BitCount = bits, Data = new byte[] { 1 } }; }

        [VaelaTest]
        public static void BestImageForASize()
        {
            var frames = new List<ShellIcoFrame> { F(16, 8), F(16, 32), F(32, 32), F(48, 32), F(256, 32) };
            Check.That(ShellAppIcon.Best(frames, 16) == frames[1], "exact, deepest colour");
            Check.That(ShellAppIcon.Best(frames, 20) == frames[2], "scale down from the next larger");
            Check.That(ShellAppIcon.Best(frames, 28) == frames[2], "28 px from 32");
            Check.That(ShellAppIcon.Best(frames, 40) == frames[3], "40 px from 48");
            Check.That(ShellAppIcon.Best(frames, 512) == frames[4], "the largest when none is larger");
            Check.That(ShellAppIcon.Best(new List<ShellIcoFrame>(), 16) == null, "no images");
            Check.That(ShellAppIcon.Best(null, 16) == null, "null");
            var frames2 = ShellIconArt.ReadIco(ShellIconArt.BuildIco(ShellIconArt.Sizes, false));
            using (var b = ShellAppIcon.Render(frames2, 28))
            {
                Check.Equal(28, b.Width, "resampled to 28 px");
                Check.Equal(0, (int)ShellIconArt.Pixels(b)[3], "corner still transparent");
            }
            using (var b = ShellAppIcon.Render(frames2, 24))
            using (var d = ShellIconArt.Draw(24, false))
                Check.That(ShellIconArt.Pixels(b).SequenceEqual(ShellIconArt.Pixels(d)), "an exact size is used as is");
        }

        [VaelaTest]
        public static void IconGroupResource()
        {
            // GRPICONDIR with two entries: 16 px (id 1) and 256 px (id 2, stored as 0).
            var g = new byte[] { 0, 0, 1, 0, 2, 0,
                                 16, 16, 0, 0, 1, 0, 32, 0, 0x68, 4, 0, 0, 1, 0,
                                 0, 0, 0, 0, 1, 0, 32, 0, 0x10, 0x27, 0, 0, 2, 0 };
            var e = ShellAppIcon.ParseGroup(g);
            Check.Equal(2, e.Count, "entries");
            Check.Equal(16, e[0].Width, "16 px");
            Check.Equal(1, e[0].Id, "id 1");
            Check.Equal(256, e[1].Width, "0 means 256");
            Check.Equal(32, e[1].BitCount, "bits");
            Check.Equal(2, e[1].Id, "id 2");
            Check.Equal(0, ShellAppIcon.ParseGroup(null).Count, "null");
            Check.Equal(0, ShellAppIcon.ParseGroup(new byte[] { 0, 0, 2, 0, 1, 0 }).Count, "a cursor group");
            Check.Equal(1, ShellAppIcon.ParseGroup(g.Take(6 + 14 + 5).ToArray()).Count, "cut short");
            // This exe's own icon: none in a module check, assets\vaela.ico in a full build.
            var own = ShellAppIcon.EmbeddedFrames();
            foreach (var f in own)
            {
                Check.That(f.Width > 0 && f.Data != null && f.Data.Length > 0, "embedded image " + f.Width);
                using (var b = ShellIconArt.Decode(f))
                    Check.That(b != null && b.Width == f.Width && b.Height == f.Height, "the embedded " + f.Width + " px image decodes");
            }
            if (own.Count > 0)
                using (var b = ShellAppIcon.Render(own, 20))
                    Check.Equal(20, b.Width, "the tray picture from the embedded icon");
        }

        // ---- Previews ---------------------------------------------------------------------------------

        // The menu as it opens above the notification area, paused.
        [VaelaPreview("shell-tray-menu", 420, 330, Backdrop = true)]
        public static FrameworkElement TrayMenuPaused() { return MenuScene(true); }

        [VaelaPreview("shell-tray-menu-running", 420, 330, Backdrop = true)]
        public static FrameworkElement TrayMenuRunning() { return MenuScene(false); }

        static FrameworkElement MenuScene(bool paused)
        {
            var scene = new Grid();
            scene.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            scene.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });

            // A Windows 11 taskbar corner with Vaela's icon and a clock.
            var taskbar = new Border { Background = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20)) };
            Grid.SetRow(taskbar, 1);
            var tray = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
            using (var b = ShellIconArt.Draw(24, paused)) tray.Children.Add(Pixels(b, 1));
            var clock = Ui.Text("12:00", TextKind.Small);
            clock.Foreground = Brushes.White;
            clock.Margin = new Thickness(18, 0, 0, 0);
            clock.VerticalAlignment = VerticalAlignment.Center;
            tray.Children.Add(clock);
            taskbar.Child = tray;
            scene.Children.Add(taskbar);

            // The menu, its bottom edge at the pointer over the icon.
            var entries = ShellTrayMenuModel.Build(paused, true, true, "Win+Ctrl+S", "F2");
            var menu = Snapshot(ShellTrayMenu.Build(entries, null));
            menu.HorizontalAlignment = HorizontalAlignment.Right;
            menu.VerticalAlignment = VerticalAlignment.Bottom;
            menu.Margin = new Thickness(0, 0, 26, 24);
            Grid.SetRowSpan(menu, 2);
            scene.Children.Add(menu);
            return scene;
        }

        // The Vaela icon at every size of assets\vaela.ico (or the exe's own icon), the paused variant,
        // the tray sizes magnified, and the tray sizes on dark and light taskbars.
        [VaelaPreview("shell-icon", 760, 720)]
        public static FrameworkElement IconSheet()
        {
            string source;
            var frames = PreviewFrames(out source);
            var normal = new Dictionary<int, Drawing.Bitmap>();
            foreach (var f in frames.OrderBy(f => f.Width))
            {
                var b = ShellIconArt.Decode(f);
                if (b != null && !normal.ContainsKey(b.Width)) normal[b.Width] = b;
            }
            var sizes = normal.Keys.OrderBy(s => s).ToList();
            var paused = ShellIconArt.Sizes.ToDictionary(s => s, s => ShellIconArt.Draw(s, true));

            var page = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
            page.Children.Add(Ui.Text("Vaela icon", TextKind.Heading));
            var src = Ui.Text(source, TextKind.Muted);
            src.Margin = new Thickness(0, 2, 0, 0);
            page.Children.Add(src);

            page.Children.Add(Caption("Actual size: " + string.Join(", ", sizes) + " px"));
            page.Children.Add(Row(sizes.Select(s => Pixels(normal[s], 1)), 14));
            page.Children.Add(Caption("Paused (drawn at runtime)"));
            page.Children.Add(Row(ShellIconArt.Sizes.Select(s => Pixels(paused[s], 1)), 14));

            var small = new[] { 16, 20, 24, 32, 40 };
            page.Children.Add(Caption("Tray sizes magnified 3 times, then paused"));
            var zoomed = new List<FrameworkElement>();
            foreach (var s in small) if (normal.ContainsKey(s)) zoomed.Add(Pixels(normal[s], 3));
            foreach (var s in small) zoomed.Add(Pixels(paused[s], 3));
            page.Children.Add(Row(zoomed, 10));

            page.Children.Add(Caption("In the notification area at 100, 125 and 150 %, then paused"));
            var bars = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var bg in new[] { Color.FromRgb(0x20, 0x20, 0x20), Color.FromRgb(0xf3, 0xf3, 0xf3) })
            {
                var icons = new List<FrameworkElement>();
                foreach (var s in new[] { 16, 20, 24 }) if (normal.ContainsKey(s)) icons.Add(Pixels(normal[s], 1));
                foreach (var s in new[] { 16, 20, 24 }) icons.Add(Pixels(paused[s], 1));
                var row = Row(icons, 16);
                row.Margin = new Thickness(0);
                row.VerticalAlignment = VerticalAlignment.Center;
                bars.Children.Add(new Border { Background = new SolidColorBrush(bg), Padding = new Thickness(16, 10, 16, 10), Margin = new Thickness(0, 0, 16, 0), CornerRadius = new CornerRadius(Theme.RadiusSmall), Child = row });
            }
            page.Children.Add(bars);

            foreach (var b in normal.Values) b.Dispose();
            foreach (var b in paused.Values) b.Dispose();
            return new Border { Background = Theme.PanelBrush, Child = page };
        }

        static List<ShellIcoFrame> PreviewFrames(out string source)
        {
            var frames = ShellAppIcon.EmbeddedFrames();
            if (frames.Count > 0) { source = "This exe's embedded icon: " + frames.Count + " images"; return frames; }
            var file = FindAssetIcon();
            if (file != null)
            {
                try
                {
                    frames = ShellIconArt.ReadIco(File.ReadAllBytes(file));
                    source = @"assets\vaela.ico: " + frames.Count + " images, " + new FileInfo(file).Length / 1024 + " KB";
                    return frames;
                }
                catch (Exception e) { source = @"assets\vaela.ico could not be read (" + e.Message + "); drawn instead"; }
            }
            else source = @"No embedded icon and no assets\vaela.ico: drawn at runtime";
            return ShellIconArt.ReadIco(ShellIconArt.BuildIco(ShellIconArt.Sizes, false));
        }

        // assets\vaela.ico next to the build output (out\check\<Module>\ or out\ under the project).
        static string FindAssetIcon()
        {
            var dir = Paths.ExeDirectory;
            for (int i = 0; i < 5 && !string.IsNullOrEmpty(dir); i++)
            {
                var f = Path.Combine(dir, "assets", "vaela.ico");
                if (File.Exists(f)) return f;
                dir = Path.GetDirectoryName(dir);
            }
            return null;
        }

        static TextBlock Caption(string text)
        {
            var t = Ui.Text(text, TextKind.Faint);
            t.Margin = new Thickness(0, 16, 0, 6);
            return t;
        }

        static FrameworkElement Row(IEnumerable<FrameworkElement> items, double gap)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var i in items)
            {
                i.Margin = new Thickness(0, 0, gap, 0);
                i.VerticalAlignment = VerticalAlignment.Bottom;
                row.Children.Add(i);
            }
            return row;
        }

        // A bitmap shown at zoom device pixels per image pixel (previews render at 1.5 x).
        static Image Pixels(Drawing.Bitmap b, double zoom)
        {
            var px = ShellIconArt.Pixels(b);
            var source = BitmapSource.Create(b.Width, b.Height, 96, 96, PixelFormats.Bgra32, null, px, b.Width * 4);
            source.Freeze();
            var img = new Image { Source = source, Width = b.Width * zoom / 1.5, Height = b.Height * zoom / 1.5, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            return img;
        }

        // A ContextMenu lives in a popup and refuses a parent, so the preview shows a picture of it,
        // laid out and drawn the way it opens (1.5 x, like the previews).
        static Image Snapshot(FrameworkElement e)
        {
            e.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            e.Arrange(new Rect(e.DesiredSize));
            e.UpdateLayout();
            int w = Math.Max(1, (int)Math.Ceiling(e.ActualWidth * 1.5)), h = Math.Max(1, (int)Math.Ceiling(e.ActualHeight * 1.5));
            var rtb = new RenderTargetBitmap(w, h, 144, 144, PixelFormats.Pbgra32);
            rtb.Render(e);
            rtb.Freeze();
            var img = new Image { Source = rtb, Width = w / 1.5, Height = h / 1.5, Stretch = Stretch.Fill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            return img;
        }
    }
}
