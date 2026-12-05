// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace Vaela.SettingsUi
{
    // Sample workspaces, monitors and background pictures for previews and tests (no services, no files).
    internal static class SettingsSamples
    {
        public const string MainId = "sample-main", WorkId = "sample-work", PlayId = "sample-play";
        public const string Video = @"C:\Users\you\Videos\Rain on glass.mp4";
        public const string Picture = @"C:\Users\you\Pictures\Fjord at dusk.jpg";

        public static List<WorkspaceInfo> Workspaces()
        {
            return new List<WorkspaceInfo> {
                new WorkspaceInfo { Index = 0, Id = MainId, Name = "Main", Layout = LayoutMode.Scrollable, Current = true, Background = Video },
                new WorkspaceInfo { Index = 1, Id = WorkId, Name = "Work", Layout = LayoutMode.Tiling, Background = Picture },
                new WorkspaceInfo { Index = 2, Id = PlayId, Name = "Play", Layout = LayoutMode.Float, Background = "" } };
        }

        public static List<SettingsMonitor> Monitors()
        {
            return new List<SettingsMonitor> {
                new SettingsMonitor { Id = @"\\?\DISPLAY#DELA1B2#5&1a2b3c4d&0&UID4352#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}", Device = @"\\.\DISPLAY1",
                                      Label = "DELL U2720Q", Primary = true, Width = 3840, Height = 2160 },
                new SettingsMonitor { Id = @"\\?\DISPLAY#SDC4171#4&2b3c4d5e&0&UID8388688#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}", Device = @"\\.\DISPLAY2",
                                      Label = "Built-in display", Primary = false, Width = 2560, Height = 1600 } };
        }

        // Main has a video, Work a picture, Play none; Vaela runs on the chosen Dell only.
        public static SettingsSource Source()
        {
            var workspaces = Workspaces();
            var monitors = Monitors();
            return new SettingsSource
            {
                Live = false,
                Workspaces = delegate { return workspaces; },
                MonitorList = delegate { return monitors; },
                MonitorSetting = delegate { return monitors[0].Key; },
                BackgroundOf = delegate (string id) { return null; },
                StandInPicture = StandIn
            };
        }

        // A drawn stand-in for a background file: rain on dark glass for videos, a fjord for pictures.
        public static ImageSource StandIn(string path)
        {
            var g = new DrawingGroup();
            var frame = new Rect(0, 0, 224, 126);
            if (SettingsMedia.Kind(path) == "video")
            {
                g.Children.Add(new GeometryDrawing(new LinearGradientBrush(Color.FromRgb(0x12, 0x2b, 0x3f), Color.FromRgb(0x2f, 0x6f, 0x7a), 70), null, new RectangleGeometry(frame)));
                var rnd = new Random(7);
                for (int i = 0; i < 22; i++)
                {
                    var r = 3 + rnd.NextDouble() * 9;
                    var drop = new SolidColorBrush(Color.FromArgb((byte)(40 + rnd.Next(70)), 0xd8, 0xf0, 0xff));
                    g.Children.Add(new GeometryDrawing(drop, null, new EllipseGeometry(new Point(rnd.NextDouble() * 224, rnd.NextDouble() * 126), r, r * 1.15)));
                }
            }
            else
            {
                var sky = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
                sky.GradientStops.Add(new GradientStop(Color.FromRgb(0x3a, 0x2c, 0x5e), 0));
                sky.GradientStops.Add(new GradientStop(Color.FromRgb(0xc8, 0x6a, 0x5a), 0.55));
                sky.GradientStops.Add(new GradientStop(Color.FromRgb(0xf0, 0xb0, 0x70), 0.7));
                g.Children.Add(new GeometryDrawing(sky, null, new RectangleGeometry(frame)));
                g.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0x2a, 0x22, 0x3c)), null,
                    Geometry.Parse("M0,90 L30,52 L52,70 L84,34 L118,74 L140,60 L170,82 L196,48 L224,72 L224,126 L0,126 Z")));
                g.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(0x1b, 0x17, 0x2a)), null,
                    Geometry.Parse("M0,96 L224,96 L224,126 L0,126 Z")));
                g.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromArgb(90, 0xf0, 0xb0, 0x70)), null,
                    Geometry.Parse("M96,98 L128,98 L122,102 L102,102 Z M100,106 L124,106 L118,109 L106,109 Z")));
            }
            g.ClipGeometry = new RectangleGeometry(frame);
            g.Freeze();
            var img = new DrawingImage(g);
            img.Freeze();
            return img;
        }
    }

    // Vaela Settings right after Show(section): the whole panel (656 x 636 plus the shadow margin),
    // scrolled to that section's card, which wears the accent outline Show() flashes on it (drawn
    // still here, as the flash holds it for its first 0.6 s). Compare with docs/screenshots/settings.png.
    public static class SettingsUiPreviews
    {
        const double W = 688, H = 668;

        static FrameworkElement Shown(string section, Action<SettingsPanel> prepare) { return Shown(section, prepare, null); }

        // scrolled: runs once the panel is laid out and scrolled to the section.
        static FrameworkElement Shown(string section, Action<SettingsPanel> prepare, Action<SettingsPanel> scrolled)
        {
            var w = new SettingsWindow(SettingsSamples.Source());
            if (prepare != null) prepare(w.Panel);
            var content = (FrameworkElement)w.Content;
            w.Content = null;
            // What the window hands down to its content.
            TextElement.SetFontFamily(content, Theme.Font);
            TextElement.SetFontSize(content, 13);
            TextElement.SetForeground(content, Theme.TextBrush);
            content.Measure(new Size(W, H));
            content.Arrange(new Rect(0, 0, W, H));
            content.UpdateLayout();
            w.Panel.ScrollTo(section, false);
            content.UpdateLayout();
            if (scrolled != null) { scrolled(w.Panel); content.UpdateLayout(); }
            var card = w.Panel.Card(SettingsSections.Normalize(section));
            if (card != null) card.BorderBrush = Theme.AccentBrush;
            // A refresh that failed would leave controls out of step: fail the preview instead.
            if (w.Panel.Failures > 0) throw new InvalidOperationException("Settings refresh failed: " + w.Panel.LastFailure);
            Settle();
            return content;
        }

        // The look animates switches and toggles into their checked state (0.12 s); the panel was just
        // filled, so let those animations end before the picture is taken.
        static void Settle()
        {
            var d = Dispatcher.CurrentDispatcher;
            var until = DateTime.UtcNow.AddMilliseconds(400);
            while (DateTime.UtcNow < until)
            {
                var frame = new DispatcherFrame();
                d.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate { frame.Continue = false; }));
                Dispatcher.PushFrame(frame);
                Thread.Sleep(15);
            }
        }

        [VaelaPreview("settings-layout", W, H)]
        public static FrameworkElement Layout() { return Shown("layout", null); }

        [VaelaPreview("settings-backgrounds", W, H)]
        public static FrameworkElement Backgrounds() { return Shown("backgrounds", null); }

        [VaelaPreview("settings-gestures", W, H)]
        public static FrameworkElement Gestures() { return Shown("gestures", null); }

        [VaelaPreview("settings-radial", W, H)]
        public static FrameworkElement Radial() { return Shown("radial", null); }

        [VaelaPreview("settings-monitors", W, H)]
        public static FrameworkElement MonitorsSection() { return Shown("monitors", null); }

        [VaelaPreview("settings-window-management", W, H)]
        public static FrameworkElement WindowManagement() { return Shown("window-management", null); }

        // One row waiting for keys.
        [VaelaPreview("settings-shortcuts", W, H)]
        public static FrameworkElement Shortcuts() { return Shown("shortcuts", delegate (SettingsPanel p) { p.ShowRecordingState("Vaela Settings"); }); }

        // The end of the same card: the last workspace keys, the layout keys and the mouse's side buttons.
        [VaelaPreview("settings-shortcuts-end", W, H)]
        public static FrameworkElement ShortcutsEnd()
        {
            return Shown("shortcuts", null, delegate (SettingsPanel p)
            {
                var card = p.Card("shortcuts");
                var sv = p.Scroller;
                if (card == null || sv == null) return;
                sv.ScrollToVerticalOffset(Math.Max(0, p.OffsetOf("shortcuts") + card.ActualHeight - sv.ViewportHeight + 16));
            });
        }

        [VaelaPreview("settings-system", W, H)]
        public static FrameworkElement SystemSection() { return Shown("system", null); }

        [VaelaPreview("settings-startup", W, H)]
        public static FrameworkElement Startup() { return Shown("startup", null); }
    }
}
