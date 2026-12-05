// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Vaela
{
    // Marks a public static parameterless method as a self-test, run by "Vaela.exe --selftest <report>".
    // Tests must be pure: no hooks, no windows of other programs, no real settings (Paths.Data points
    // at a scratch folder during tests). Throw (e.g. through Check) to fail.
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class VaelaTestAttribute : Attribute { }

    // Marks a public static parameterless method returning a FrameworkElement as a UI preview,
    // rendered to <dir>\<Name>.png by "Vaela.exe --render <dir> [filter]". Build the same visual tree
    // your window shows, with sample data, without touching live services. Width/Height in DIPs.
    // Backdrop: draw a desktop-like background behind it (for transparent overlays).
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class VaelaPreviewAttribute : Attribute
    {
        public readonly string Name;
        public readonly double Width, Height;
        public bool Backdrop { get; set; }
        public VaelaPreviewAttribute(string name, double width, double height) { Name = name; Width = width; Height = height; }
    }

    public sealed class CheckFailedException : Exception
    {
        public CheckFailedException(string message) : base(message) { }
    }

    public static class Check
    {
        public static void That(bool condition, string message)
        {
            if (!condition) throw new CheckFailedException(message);
        }

        public static void Equal<T>(T expected, T actual, string what)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new CheckFailedException(what + ": expected <" + expected + "> but got <" + actual + ">");
        }

        public static void Near(double expected, double actual, double tolerance, string what)
        {
            if (double.IsNaN(actual) || Math.Abs(expected - actual) > tolerance)
                throw new CheckFailedException(what + ": expected " + expected + " ± " + tolerance + " but got " + actual);
        }
    }

    static class SelfTest
    {
        static IEnumerable<MethodInfo> Marked<T>() where T : Attribute
        {
            return typeof(SelfTest).Assembly.GetTypes()
                .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                .Where(m => m.GetCustomAttributes(typeof(T), false).Length > 0 && m.GetParameters().Length == 0)
                .OrderBy(m => m.DeclaringType.FullName).ThenBy(m => m.Name);
        }

        public static int Run(string reportPath)
        {
            var scratch = Path.Combine(Path.GetTempPath(), "vaela-selftest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            Paths.OverrideDataDirectory(scratch);
            var sb = new StringBuilder();
            int pass = 0, fail = 0;
            foreach (var m in Marked<VaelaTestAttribute>())
            {
                var name = m.DeclaringType.Name + "." + m.Name;
                try
                {
                    // Every test starts from default settings.
                    if (File.Exists(Paths.ConfigFile)) File.Delete(Paths.ConfigFile);
                    Config.Load();
                    m.Invoke(null, null);
                    sb.AppendLine("PASS " + name);
                    pass++;
                }
                catch (TargetInvocationException e)
                {
                    var inner = e.InnerException ?? e;
                    sb.AppendLine("FAIL " + name + ": " + (inner is CheckFailedException ? inner.Message : inner.ToString()));
                    fail++;
                }
                catch (Exception e)
                {
                    sb.AppendLine("FAIL " + name + ": " + e);
                    fail++;
                }
            }
            sb.AppendLine(string.Format("{0} passed, {1} failed", pass, fail));
            try { Directory.Delete(scratch, true); } catch { }
            if (!string.IsNullOrEmpty(reportPath)) File.WriteAllText(reportPath, sb.ToString(), Encoding.UTF8);
            return fail == 0 ? 0 : 1;
        }

        static void DoEvents()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                new DispatcherOperationCallback(f => { ((DispatcherFrame)f).Continue = false; return null; }), frame);
            Dispatcher.PushFrame(frame);
        }

        public static int Render(string dir, string filter)
        {
            var scratch = Path.Combine(Path.GetTempPath(), "vaela-render-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            Paths.OverrideDataDirectory(scratch);
            Config.Load();
            Directory.CreateDirectory(dir);
            var log = new StringBuilder();
            log.AppendLine(Ui.LoadError == null ? "Styles.xaml: loaded" : "Styles.xaml: FAILED " + Ui.LoadError);
            int failures = Ui.LoadError == null ? 0 : 1;
            const double scale = 1.5;
            foreach (var m in Marked<VaelaPreviewAttribute>())
            {
                var a = (VaelaPreviewAttribute)m.GetCustomAttributes(typeof(VaelaPreviewAttribute), false)[0];
                if (!string.IsNullOrEmpty(filter) && a.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                try
                {
                    var element = m.Invoke(null, null) as FrameworkElement;
                    if (element == null) throw new InvalidOperationException("preview returned no FrameworkElement");
                    var host = new Grid { Width = a.Width, Height = a.Height };
                    if (a.Backdrop)
                        host.Background = new LinearGradientBrush(Color.FromRgb(0x3b, 0x4a, 0x6b), Color.FromRgb(0x6b, 0x4a, 0x5b), 45);
                    host.Children.Add(element);
                    host.Measure(new Size(a.Width, a.Height));
                    host.Arrange(new Rect(0, 0, a.Width, a.Height));
                    host.UpdateLayout();
                    DoEvents();
                    host.UpdateLayout();
                    var bmp = new RenderTargetBitmap((int)Math.Ceiling(a.Width * scale), (int)Math.Ceiling(a.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                    bmp.Render(host);
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(bmp));
                    var file = Path.Combine(dir, a.Name + ".png");
                    using (var fs = File.Create(file)) enc.Save(fs);
                    log.AppendLine("OK   " + a.Name + " -> " + file);
                }
                catch (Exception e)
                {
                    failures++;
                    var inner = e is TargetInvocationException && e.InnerException != null ? e.InnerException : e;
                    log.AppendLine("FAIL " + a.Name + ": " + inner);
                }
            }
            File.WriteAllText(Path.Combine(dir, "render.txt"), log.ToString(), Encoding.UTF8);
            try { Directory.Delete(scratch, true); } catch { }
            return failures == 0 ? 0 : 1;
        }
    }

    // Core self-tests.
    static class CoreTests
    {
        // Every icon with its name, to check the drawings.
        [VaelaPreview("core-icons", 760, 560)]
        public static FrameworkElement IconSheet()
        {
            var wrap = new WrapPanel { Margin = new Thickness(12) };
            foreach (var name in Icons.Names.OrderBy(n => n))
            {
                var cell = new StackPanel { Width = 104, Margin = new Thickness(0, 0, 0, 10) };
                cell.Children.Add(Icons.Create(name, 28, Theme.TextBrush));
                var t = Ui.Text(name, TextKind.Faint);
                t.TextAlignment = TextAlignment.Center;
                cell.Children.Add(t);
                wrap.Children.Add(cell);
            }
            return new Border { Background = Theme.PanelBrush, Child = wrap };
        }

        [VaelaTest]
        public static void KeyComboRoundTrips()
        {
            foreach (var text in new[] { "F2", "Win+Ctrl+S", "Win+Ctrl+Space", "Win+Alt+Left", "Win+Ctrl+Alt+Right", "Win+Plus", "Win+Minus", "Ctrl+Shift+VK_E2" })
            {
                KeyCombo c;
                Check.That(KeyCombo.TryParse(text, out c), "parses " + text);
                Check.Equal(text, c.ToString(), "round trip of " + text);
            }
            Check.Equal("Win+Plus", KeyCombo.Normalize("Meta++"), "Meta++ is Win+Plus");
            Check.Equal("Win+Minus", KeyCombo.Normalize("Meta+-"), "Meta+- is Win+Minus");
            Check.Equal("Win+Ctrl+S", KeyCombo.Normalize("ctrl+meta+s"), "modifier order is canonical");
            Check.Equal("", KeyCombo.Normalize("none"), "none is empty");
            Check.Equal("", KeyCombo.Normalize("Win+Bogus"), "unknown key");
        }

        [VaelaTest]
        public static void KeyComboMatching()
        {
            var plus = KeyCombo.Parse("Win+Plus");
            Check.That(plus.Matches(0xBB, Mods.Win), "Win and = key");
            Check.That(plus.Matches(0xBB, Mods.Win | Mods.Shift), "Win+Shift and = key (+)");
            Check.That(plus.Matches(0x6B, Mods.Win), "numpad +");
            Check.That(!plus.Matches(0xBB, Mods.Win | Mods.Ctrl), "not with Ctrl");
            var s = KeyCombo.Parse("Win+Ctrl+S");
            Check.That(s.Matches('S', Mods.Win | Mods.Ctrl), "exact");
            Check.That(!s.Matches('S', Mods.Win | Mods.Ctrl | Mods.Alt), "extra modifier");
        }

        [VaelaTest]
        public static void MouseSideButtonsAreKeys()
        {
            foreach (var text in new[] { "MouseBack", "MouseForward", "Win+MouseBack", "Ctrl+Shift+MouseForward" })
                Check.Equal(text, KeyCombo.Normalize(text), "round trip of " + text);
            Check.Equal("MouseBack", KeyCombo.Normalize("XButton1"), "XButton1");
            Check.Equal("MouseBack", KeyCombo.Normalize("mouse4"), "Mouse4");
            Check.Equal("Win+MouseForward", KeyCombo.Normalize("meta+XButton2"), "XButton2");
            Check.Equal("MouseForward", KeyCombo.Normalize("Mouse5"), "Mouse5");
            Check.Equal("MouseBack", KeyCombo.Normalize("VK_05"), "by code");
            Check.That(KeyCombo.Parse("Alt+MouseBack").IsMouseButton, "a side button");
            Check.That(!KeyCombo.Parse("Win+F1").IsMouseButton, "a key");
            Check.That(KeyCombo.Parse("MouseForward").Matches(KeyCombo.MouseForwardVk, Mods.None), "matches its button");
            Check.That(!KeyCombo.Parse("MouseForward").Matches(KeyCombo.MouseForwardVk, Mods.Win), "not with Win held");
        }

        [VaelaTest]
        public static void NumberedWorkspaceActions()
        {
            Check.Equal("workspace-3", Catalog.SwitchToWorkspaceAction(3), "switch");
            Check.Equal("send-to-workspace-9", Catalog.SendToWorkspaceAction(9), "send");
            Check.Equal(3, Catalog.SwitchToWorkspaceNumber("workspace-3"), "switch number");
            Check.Equal(12, Catalog.SwitchToWorkspaceNumber("workspace-12"), "past 9 too");
            Check.Equal(9, Catalog.SendToWorkspaceNumber("send-to-workspace-9"), "send number");
            foreach (var bad in new[] { null, "", "workspace-", "workspace-0", "workspace-01", "workspace-x", "workspace-3a",
                                        "workspace--1", "workspace-1000", "Workspace-1", "send-to-workspace-1", "next" })
                Check.Equal(0, Catalog.SwitchToWorkspaceNumber(bad), "not a switch: " + (bad ?? "null"));
            Check.Equal(0, Catalog.SendToWorkspaceNumber("workspace-1"), "not a send");
            for (int i = 1; i <= Catalog.NumberedWorkspaces; i++)
            {
                var sw = Catalog.FindShortcut("Switch to Workspace " + i);
                var send = Catalog.FindShortcut("Move Window to Workspace " + i);
                Check.That(sw != null && send != null, "shortcuts for workspace " + i);
                Check.Equal("Win+F" + i, sw.DefaultKeys, "switch keys " + i);
                Check.Equal("Win+Shift+F" + i, send.DefaultKeys, "send keys " + i);
                Check.Equal(i, Catalog.SwitchToWorkspaceNumber(sw.Action), "switch action " + i);
                Check.Equal(i, Catalog.SendToWorkspaceNumber(send.Action), "send action " + i);
                Check.That(!sw.IsLayoutKey && !send.IsLayoutKey, "they work in every layout " + i);
            }
            var back = Catalog.FindShortcut("mouse-focus-previous");
            var forward = Catalog.FindShortcut("mouse-focus-next");
            Check.That(back != null && forward != null, "mouse shortcuts");
            Check.Equal("focus-previous|MouseBack|Scrollable", back.Action + "|" + back.DefaultKeys + "|" + back.LayoutNote, "Back");
            Check.Equal("focus-next|MouseForward|Scrollable", forward.Action + "|" + forward.DefaultKeys + "|" + forward.LayoutNote, "Forward");
            Check.Equal(Catalog.Shortcuts.Length, Catalog.Shortcuts.Select(x => x.Id).Distinct().Count(), "ids are unique");
            Check.Equal(Catalog.Shortcuts.Length, Catalog.Shortcuts.Select(x => x.Label).Distinct().Count(), "labels are unique (clash questions name them)");
            Check.Equal(Catalog.Shortcuts.Length, Catalog.Shortcuts.Select(x => x.DefaultKeys).Distinct().Count(), "no two defaults share keys");
            foreach (var x in Catalog.Shortcuts) Check.That(!string.IsNullOrEmpty(x.Group), "a group for " + x.Id);
        }

        [VaelaTest]
        public static void DefaultsMatchUpstream()
        {
            Check.Equal("previous", Config.Binding("L"), "L");
            Check.Equal("close", Config.Binding("DR"), "DR");
            Check.Equal("send-previous", Config.Binding("LU"), "LU");
            Check.Equal(11, Catalog.Strokes.Length, "stroke count");
            foreach (var s in Catalog.Strokes) Check.That(Config.Binding(s.Stroke) != "", "default binding for " + s.Stroke);
            Check.Equal("F2", Config.ShortcutKeys("Quick Commands"), "Quick Commands key");
            Check.Equal(8, Config.RadialEntries().Count, "radial items");
            Check.Equal(3, Config.Current.Workspaces.Count, "workspaces");
            Check.Equal(8, Config.Current.Gap, "gap");
            Check.Equal(28, Config.Current.Threshold, "threshold");
            Check.Equal(500, Config.Current.RadialDelay, "radial delay");
            foreach (var c in Catalog.Commands) if (c.Icon != "") Check.That(Icons.Has(c.Icon), "icon " + c.Icon);
            foreach (var p in Catalog.SystemPages) Check.That(Icons.Has(p.Icon), "icon " + p.Icon);
            foreach (var s in Catalog.Shortcuts) Check.That(KeyCombo.Normalize(s.DefaultKeys) == s.DefaultKeys, "canonical default " + s.DefaultKeys);
        }

        [VaelaTest]
        public static void ShortcutClashes()
        {
            Check.Equal("Vaela: Quick Commands", ShortcutStore.VaelaConflict("Vaela Settings", "F2"), "clash");
            ShortcutStore.Assign("Vaela Settings", "F2", true);
            Check.Equal("", Config.ShortcutKeys("Quick Commands"), "taken over");
            Check.Equal("F2", Config.ShortcutKeys("Vaela Settings"), "assigned");
            ShortcutStore.Reset("Vaela Settings");
            ShortcutStore.Reset("Quick Commands");
            Check.Equal("Win+Ctrl+S", Config.ShortcutKeys("Vaela Settings"), "reset");
        }

        [VaelaTest]
        public static void ConfigRoundTrip()
        {
            Config.Update(s => { s.Gap = 99; s.Bindings["L"] = ""; }, "Gap");
            Check.Equal(40, Config.Current.Gap, "gap clamped");
            Config.Load();
            Check.Equal(40, Config.Current.Gap, "gap saved");
            Check.Equal("", Config.Binding("L"), "disabled binding saved");
            var ws = Config.Current.Workspaces[1].Id;
            Config.SetBackgroundOption(ws, "speed", 150);
            Config.CopyBackgroundOptions(ws);
            Check.Equal(150, Config.OptionsFor(Config.Current.Workspaces[2].Id).Speed, "copied options");
            Check.That(Config.IsListed("UnrealEditor", "foo, unrealeditor.exe"), "listed");
            Check.That(!Config.IsListed("chrome", "foo, unrealeditor"), "not listed");
        }

        // The parked-window record survives a round trip; a record whose handle names no window
        // (handle 0) is never acted on, and RestoreAll forgets it as stale. (A record of another boot
        // whose handle names a window is kept instead: CoreSafetyTests.ParkedRecordsSettle.) No real
        // window is involved.
        [VaelaTest]
        public static void ParkedWindowsRecord()
        {
            ParkedWindows.Save(new List<ParkedWindows.Record> {
                new ParkedWindows.Record { Hwnd = 0, Pid = 1, Class = "Vaela.Test", Boot = "2000-01-01T00:00", X = -5000, Y = 20, W = 300, H = 200 } });
            Check.That(File.Exists(Paths.ParkedFile), "saved");
            var back = ParkedWindows.Load();
            Check.Equal(1, back.Count, "records");
            Check.Equal("Vaela.Test", back[0].Class, "class");
            Check.Equal(-5000, back[0].X, "x");
            Check.Equal(300, back[0].W, "width");
            Check.Equal("2000-01-01T00:00", back[0].Boot, "an explicit boot stamp is kept");
            Check.Equal(0, ParkedWindows.RestoreAll(), "nothing moved");
            Check.That(!File.Exists(Paths.ParkedFile), "forgotten after RestoreAll");

            ParkedWindows.Save(new List<ParkedWindows.Record> { new ParkedWindows.Record { Class = "Vaela.Test" } });
            Check.That(!string.IsNullOrEmpty(ParkedWindows.Load()[0].Boot), "boot stamped");
            ParkedWindows.Save(new List<ParkedWindows.Record>());
            Check.That(!File.Exists(Paths.ParkedFile), "an empty list deletes the record");
            ParkedWindows.Clear();
            Check.Equal(0, ParkedWindows.Load().Count, "nothing on disk");
        }

        [VaelaTest]
        public static void ParkedWindowsComeBackCentred()
        {
            var work = new RECT(0, 0, 1920, 1040);
            Check.Equal(RECT.FromXYWH(560, 220, 800, 600), ParkedWindows.Centred(RECT.FromXYWH(-5000, 0, 800, 600), work), "centred");
            Check.Equal(RECT.FromXYWH(860, 445, 200, 150), ParkedWindows.Centred(RECT.FromXYWH(0, 0, 10, 10), work), "at least 200 x 150");
            Check.Equal(work, ParkedWindows.Centred(RECT.FromXYWH(0, 0, 5000, 4000), work), "at most the work area");
            var second = new RECT(1920, 0, 3840, 1080);
            Check.Equal(RECT.FromXYWH(2480, 240, 800, 600), ParkedWindows.Centred(RECT.FromXYWH(0, 0, 800, 600), second), "on another monitor");
        }

        // Monitors.Changed is raised only when the setup really changed.
        [VaelaTest]
        public static void MonitorSetupComparison()
        {
            Func<MonitorInfo> one = delegate
            {
                return new MonitorInfo
                {
                    Handle = new IntPtr(1), Device = @"\\.\DISPLAY1", Id = "id", Label = "Display", Primary = true, Index = 0,
                    Bounds = new RECT(0, 0, 1920, 1080), WorkArea = new RECT(0, 0, 1920, 1040), Scale = 1
                };
            };
            var a = new List<MonitorInfo> { one() };
            Check.That(Monitors.SameSetup(a, new List<MonitorInfo> { one() }), "same");
            Check.That(Monitors.SameSetup(new List<MonitorInfo>(), new MonitorInfo[0]), "both empty");
            Check.That(!Monitors.SameSetup(a, new List<MonitorInfo> { one(), one() }), "count");
            var b = one(); b.WorkArea = new RECT(0, 0, 1920, 1080);
            Check.That(!Monitors.SameSetup(a, new List<MonitorInfo> { b }), "work area (taskbar)");
            var c = one(); c.Scale = 1.5;
            Check.That(!Monitors.SameSetup(a, new List<MonitorInfo> { c }), "scale");
            var d = one(); d.Handle = new IntPtr(2);
            Check.That(!Monitors.SameSetup(a, new List<MonitorInfo> { d }), "handle");
        }

        sealed class RecordingNotifier : INotifier
        {
            public readonly List<string> Seen = new List<string>();
            public void Notify(string title, string text) { Seen.Add(title + ": " + text); }
        }

        // A notification sent before the Shell starts reaches the first real notifier, once.
        [VaelaTest]
        public static void EarlyNotificationsAreKept()
        {
            try
            {
                Services.Notifier = null;   // a fresh stand-in
                Services.Notify("Early", "before the tray");
                var first = new RecordingNotifier();
                Services.Notifier = first;   // no UI dispatcher in tests: replayed at once
                Check.Equal(1, first.Seen.Count, "replayed");
                Check.Equal("Early: before the tray", first.Seen[0], "text");
                var second = new RecordingNotifier();
                Services.Notifier = second;
                Check.Equal(0, second.Seen.Count, "only the stand-in's notifications are replayed");
                Services.Notify("Later", "now");
                Check.Equal(1, second.Seen.Count, "delivered directly");
                Check.Equal(1, first.Seen.Count, "the first one got it once");
            }
            finally { Services.Notifier = null; }
        }
    }
}
