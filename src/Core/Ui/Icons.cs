// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Vaela
{
    // Vaela's monochrome line icons, drawn in one colour (upstream draws Breeze symbolic icons tinted).
    // Drawn on a 24x24 grid with 1.6 px round strokes. Names follow upstream's icon names where it
    // had one; Names lists them all. Unknown names draw the "app" icon.
    public static class Icons
    {
        const double StrokeWidth = 1.6;
        sealed class Part { public Geometry Geometry; public bool Filled; public double Opacity = 1; public bool Accent; public double Stroke = StrokeWidth; }

        static readonly Dictionary<string, List<Part>> defs = new Dictionary<string, List<Part>>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, string> aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { "sliders", "configure" }, { "settings", "configure" }, { "preferences-system", "settings-all" },
            { "internet-web-browser", "globe" }, { "browser", "globe" }, { "web", "globe" },
            { "system-file-manager", "folder" }, { "files", "folder" },
            { "system-search", "search" }, { "commands", "search" },
            { "spectacle", "camera-photo" }, { "screenshot", "camera-photo" },
            { "terminal", "utilities-terminal" }, { "konsole", "utilities-terminal" }, { "layout", "view-grid" }, { "float", "window" },
            { "monitor", "display" }, { "preferences-desktop-display", "display" },
            { "preferences-desktop-sound", "sound" }, { "preferences-system-power-management", "power" },
            { "preferences-desktop-keyboard", "keyboard" }, { "preferences-desktop-keyboard-shortcut", "keyboard" },
            { "preferences-desktop-mouse", "mouse" }, { "input-touchpad", "touchpad" }, { "redshift-status-on", "night-light" },
            { "preferences-desktop-theme-global", "themes" }, { "help-about", "info" }, { "list-remove", "window-minimize" },
            { "document-edit", "edit" }, { "view-list-icons", "radial" }, { "task-view", "activities" },
            { "remove", "edit-delete" }, { "delete", "edit-delete" }, { "copy", "edit-copy" }, { "reset", "undo" },
            { "window-new", "window" }, { "view-more", "more" }, { "add", "list-add" },
            { "overflow-menu", "more" }, { "application-menu", "more" }, { "edit-undo", "undo" }, { "edit-redo", "redo" },
            { "media-playback-start", "play" }, { "media-playback-pause", "pause" }, { "media-playback-stop", "stop" },
            { "preferences-desktop-wallpaper", "image" }, { "wallpaper", "image" }, { "picture", "image" },
            { "application-x-executable", "app" }, { "applications-other", "app" }, { "multimedia-player", "video" }, { "video-x-generic", "video" },
            { "image-x-generic", "image" }, { "text-x-generic", "document" }, { "dialog-ok", "check" }, { "dialog-ok-apply", "check" },
            { "dialog-cancel", "close" }, { "user-trash", "edit-delete" }, { "trash", "edit-delete" }, { "audio-volume-high", "sound" },
            { "audio-volume-medium", "sound" }, { "mute", "audio-volume-muted" }, { "chevron-down", "go-down" }, { "chevron-up", "go-up" },
            { "chevron-left", "go-previous" }, { "chevron-right", "go-next" }, { "warning", "dialog-warning" }, { "dialog-information", "info" },
            { "dialog-question", "help" }, { "help-contents", "help" }, { "question", "help" }, { "games", "applications-games" },
            { "gamepad", "applications-games" }, { "run", "system-run" }, { "script", "dialog-scripts" }, { "fill", "zoom-fit-best" },
            { "fit", "zoom-original" }, { "stretch", "transform-scale" }, { "grid", "apps" }, { "applications-all", "apps" },
            { "window-pin", "pin" }, { "pin-window", "pin" }, { "starred", "star" }, { "bookmark", "star" } };

        static string Circle(double cx, double cy, double r)
        {
            return string.Format(CultureInfo.InvariantCulture, " M{0},{1} A{2},{2} 0 1 1 {3},{1} A{2},{2} 0 1 1 {0},{1} Z", cx - r, cy, r, cx + r);
        }

        static void S(string name, string data) { Add(name, data, false); }
        static void F(string name, string data) { Add(name, data, true); }

        static void Add(string name, string data, bool filled)
        {
            List<Part> parts;
            if (!defs.TryGetValue(name, out parts)) defs[name] = parts = new List<Part>();
            var g = Geometry.Parse(data.Trim());
            g.Freeze();
            parts.Add(new Part { Geometry = g, Filled = filled });
        }

        static Icons()
        {
            S("window", "M3.5,5.5 H20.5 V18.5 H3.5 Z M3.5,9 H20.5");
            F("view-grid", string.Concat(new[] { 6.0, 12, 18 }.SelectMany(y => new[] { 6.0, 12, 18 }.Select(x => Circle(x, y, 1.7)))));
            S("view-split-left-right", "M3.5,5.5 H20.5 V18.5 H3.5 Z M12,5.5 V18.5");
            S("search", Circle(10.5, 10.5, 6) + " M15,15 L20,20");
            S("configure", "M4,8 H11.4 M16.6,8 H20 M4,16 H7.4 M12.6,16 H20" + Circle(14, 8, 2.6) + Circle(10, 16, 2.6));
            S("close", "M6,6 L18,18 M18,6 L6,18");
            S("window-close", "M6,6 L18,18 M18,6 L6,18");
            S("list-add", "M12,5 V19 M5,12 H19");
            F("more", Circle(12, 5.5, 1.8) + Circle(12, 12, 1.8) + Circle(12, 18.5, 1.8));
            F("more-horizontal", Circle(5.5, 12, 1.8) + Circle(12, 12, 1.8) + Circle(18.5, 12, 1.8));
            S("go-previous", "M14.5,5.5 L8,12 L14.5,18.5");
            S("go-next", "M9.5,5.5 L16,12 L9.5,18.5");
            S("go-up", "M5.5,14.5 L12,8 L18.5,14.5");
            S("go-down", "M5.5,9.5 L12,16 L18.5,9.5");
            S("zoom-in", Circle(10.5, 10.5, 6) + " M15,15 L20,20 M10.5,7.8 V13.2 M7.8,10.5 H13.2");
            S("zoom-out", Circle(10.5, 10.5, 6) + " M15,15 L20,20 M7.8,10.5 H13.2");
            S("utilities-terminal", "M3.5,4.5 H20.5 V19.5 H3.5 Z M7,9 L10.5,12 L7,15 M12.5,15.5 H17");
            S("folder", "M3.5,6 H9.5 L11.5,8.5 H20.5 V18.5 H3.5 Z");
            S("globe", Circle(12, 12, 8.5) + " M3.5,12 H20.5 M12,3.5 C8.3,7 8.3,17 12,20.5 C15.7,17 15.7,7 12,3.5 Z");
            S("camera-photo", "M3.5,8 H7.5 L9.5,5.5 H14.5 L16.5,8 H20.5 V18.5 H3.5 Z" + Circle(12, 13, 3.3));
            S("window-maximize", "M5,5 H19 V19 H5 Z");
            S("window-minimize", "M5,12.5 H19");
            S("view-refresh", "M19,12 A7,7 0 1 1 16.95,7.05 M17.5,3.5 V7.5 H13.5");
            S("activities", "M3.5,8.5 H14.5 V19.5 H3.5 Z M8,8.5 V4.5 H20.5 V15.5 H14.5");
            S("edit-copy", "M8.5,8.5 H19.5 V19.5 H8.5 Z M15.5,8.5 V4.5 H4.5 V15.5 H8.5");
            S("edit-delete", "M4.5,7 H19.5 M9.5,7 V4.5 H14.5 V7 M6.5,7 L7.5,19.5 H16.5 L17.5,7 M10.5,10.5 V16 M13.5,10.5 V16");
            S("edit", "M5,19 L5.8,15 L15.8,5 L19,8.2 L9,18.2 Z M13.8,7 L17,10.2");
            S("document-open", "M3.5,6 H9.5 L11.5,8.5 H20.5 V18.5 H3.5 Z M12,16 V11 M9.5,13.5 L12,11 L14.5,13.5");
            S("document", "M6.5,3.5 H14 L18,7.5 V20.5 H6.5 Z M14,3.5 V7.5 H18");
            S("arrow-up", "M12,19.5 V4.5 M6,10.5 L12,4.5 L18,10.5");
            S("arrow-down", "M12,4.5 V19.5 M6,13.5 L12,19.5 L18,13.5");
            S("keyboard", "M2.5,6.5 H21.5 V17.5 H2.5 Z M7,14 H17");
            F("keyboard", Circle(6, 10, 1) + Circle(9, 10, 1) + Circle(12, 10, 1) + Circle(15, 10, 1) + Circle(18, 10, 1));
            S("display", "M3,4.5 H21 V16 H3 Z M8.5,19.5 H15.5 M12,16 V19.5");
            S("sound", "M4,9.5 H7.5 L12,5.5 V18.5 L7.5,14.5 H4 Z M15.5,9 C17,10.5 17,13.5 15.5,15 M18,6.5 C21,9.5 21,14.5 18,17.5");
            S("printer", "M7,9 V3.5 H17 V9 M7,17 H3.5 V9 H20.5 V17 H17 M7,13.5 H17 V20.5 H7 Z");
            S("power", "M12,3.5 V11.5 M7.5,6.5 A7.5,7.5 0 1 0 16.5,6.5");
            S("mouse", "M7,9 A5,5 0 0 1 17,9 V15 A5,5 0 0 1 7,15 Z M12,4 V9");
            S("touchpad", "M3.5,4.5 H20.5 V19.5 H3.5 Z M3.5,15 H20.5 M12,15 V19.5");
            S("night-light", "M19.5,14.5 A8,8 0 1 1 9.5,4.5 A6.5,6.5 0 0 0 19.5,14.5 Z");
            S("themes", "M12,3.5 A8.5,8.5 0 1 0 12,20.5 C13.6,20.5 13.8,19 13,18 C12.2,17 12.8,15.5 14.3,15.5 H16.5 A4,4 0 0 0 20.5,11.5 C20.5,7 16.7,3.5 12,3.5 Z");
            F("themes", Circle(8, 12, 1.3) + Circle(9.5, 8, 1.3) + Circle(14, 7.5, 1.3));
            S("info", Circle(12, 12, 8.5) + " M12,11 V16.5");
            F("info", Circle(12, 7.8, 1.2));
            S("settings-all", Circle(12, 12, 3) + Circle(12, 12, 6.5) + " M12,2.5 V5.5 M12,18.5 V21.5 M2.5,12 H5.5 M18.5,12 H21.5 M5.3,5.3 L7.4,7.4 M16.6,16.6 L18.7,18.7 M5.3,18.7 L7.4,16.6 M16.6,7.4 L18.7,5.3");
            S("pause", "M9,5.5 V18.5 M15,5.5 V18.5");
            F("play", "M7.5,5 L19,12 L7.5,19 Z");
            S("undo", "M9,8 H15 A4.75,4.75 0 0 1 15,17.5 H8 M12,4.5 L8.5,8 L12,11.5");
            S("check", "M5,12.5 L10,17.5 L19.5,7");
            S("image", "M3.5,4.5 H20.5 V19.5 H3.5 Z M3.5,16 L8.5,11 L13,15.5 L15.5,13 L20.5,18");
            F("image", Circle(15.5, 8.5, 1.6));
            S("video", "M3,6 H15.5 V18 H3 Z M15.5,10.5 L21,7.5 V16.5 L15.5,13.5 Z");
            S("radial", Circle(12, 12, 8.5));
            F("radial", Circle(12, 6.5, 1.5) + Circle(17.5, 12, 1.5) + Circle(12, 17.5, 1.5) + Circle(6.5, 12, 1.5));
            S("app", "M4.5,4.5 H19.5 V19.5 H4.5 Z M4.5,8.5 H19.5");
            S("workspaces", "M4,4.5 H20 V9.5 H4 Z M4,14.5 H20 V19.5 H4 Z");
            S("redo", "M15,8 H9 A4.75,4.75 0 0 0 9,17.5 H16 M12,4.5 L15.5,8 L12,11.5");
            F("stop", "M7,6 H17 A1,1 0 0 1 18,7 V17 A1,1 0 0 1 17,18 H7 A1,1 0 0 1 6,17 V7 A1,1 0 0 1 7,6 Z");
            S("audio-volume-muted", "M4,9.5 H7.5 L12,5.5 V18.5 L7.5,14.5 H4 Z M15.5,9.5 L20.5,14.5 M20.5,9.5 L15.5,14.5");
            S("help", Circle(12, 12, 8.5) + " M9.6,9.6 A2.45,2.45 0 1 1 13,11.9 C12.3,12.3 12,12.8 12,13.6");
            F("help", Circle(12, 16.6, 1.1));
            S("dialog-warning", "M12,4 L21,19.5 H3 Z M12,9.8 V14");
            F("dialog-warning", Circle(12, 16.7, 1.05));
            S("applications-games", "M7.5,7.5 H16.5 C19.3,7.5 20.6,9.8 21.1,12.5 L21.7,15.8 C22,17.6 19.9,18.9 18.5,17.7 L16.2,15.5 H7.8 L5.5,17.7 C4.1,18.9 2,17.6 2.3,15.8 L2.9,12.5 C3.4,9.8 4.7,7.5 7.5,7.5 Z M7.5,10 V13.5 M5.75,11.75 H9.25");
            F("applications-games", Circle(15.6, 10.6, 1.05) + Circle(17.7, 12.8, 1.05));
            S("system-run", "M13.5,3 L5.5,13.5 H11.5 L10.5,21 L18.5,10.5 H12.5 Z");
            S("dialog-scripts", "M6.5,3.5 H14 L18,7.5 V20.5 H6.5 Z M14,3.5 V7.5 H18 M10.5,11.5 L8.75,13.75 L10.5,16 M14,11.5 L15.75,13.75 L14,16");
            // Background fit modes: Fill (cover), Fit (whole picture, bars), Stretch.
            S("zoom-fit-best", "M4,9 V4 H9 M15,4 H20 V9 M20,15 V20 H15 M9,20 H4 V15 M8.5,8.5 H15.5 V15.5 H8.5 Z");
            S("zoom-original", "M3.5,5.5 H20.5 V18.5 H3.5 Z M8,5.5 V18.5 M16,5.5 V18.5");
            S("transform-scale", "M3.5,5.5 H20.5 V18.5 H3.5 Z M7,12 H17 M9.5,9.5 L7,12 L9.5,14.5 M14.5,9.5 L17,12 L14.5,14.5");
            S("apps", "M4.5,4.5 H10.5 V10.5 H4.5 Z M13.5,4.5 H19.5 V10.5 H13.5 Z M4.5,13.5 H10.5 V19.5 H4.5 Z M13.5,13.5 H19.5 V19.5 H13.5 Z");
            S("pin", "M9,3.5 H15 M10,3.5 V9 L7,12.5 V14 H17 V12.5 L14,9 V3.5 M12,14 V20.5");
            S("star", "M12,3.8 L14.5,9 L20.2,9.7 L16,13.6 L17.1,19.3 L12,16.5 L6.9,19.3 L8,13.6 L3.8,9.7 L9.5,9 Z");
            // The Vaela mark: the stars of the Sail constellation forming a V, the lowest one coral.
            AddMark();
        }

        // Upstream vaela-mark.svg (viewBox 14 14 72 72) at a third of its size: its line is 2.5 wide there.
        static void AddMark()
        {
            var line = Geometry.Parse("M2,2 L6.67,10.67 L12,18.67 L17.33,10.67 L22,2"); line.Freeze();
            var dots = Geometry.Parse((Circle(2, 2, 1.5) + Circle(6.67, 10.67, 1.5) + Circle(17.33, 10.67, 1.5) + Circle(22, 2, 1.5)).Trim()); dots.Freeze();
            var star = Geometry.Parse("M12,14.33 L13.33,17.33 L16.33,18.67 L13.33,20 L12,23 L10.67,20 L7.67,18.67 L10.67,17.33 Z"); star.Freeze();
            defs["vaela"] = new List<Part> {
                new Part { Geometry = line, Filled = false, Opacity = 0.5, Stroke = 2.5 / 3 },
                new Part { Geometry = dots, Filled = true },
                new Part { Geometry = star, Filled = true, Accent = true } };
        }

        public static IEnumerable<string> Names { get { return defs.Keys.ToList(); } }

        public static bool Has(string name)
        {
            return name != null && (defs.ContainsKey(name) || aliases.ContainsKey(name));
        }

        // Other names for icons (upstream's Breeze names and short forms); a self-test checks that each
        // one leads to a drawing.
        internal static IEnumerable<string> AliasNames { get { return aliases.Keys.ToList(); } }

        // Whether name, after following an alias, has its own drawing (rather than falling back to "app").
        internal static bool Draws(string name)
        {
            if (name == null) return false;
            string target;
            if (aliases.TryGetValue(name, out target)) name = target;
            return defs.ContainsKey(name);
        }

        static List<Part> Find(string name)
        {
            List<Part> parts;
            if (name == null) return defs["app"];
            string target;
            if (aliases.TryGetValue(name, out target)) name = target;
            return defs.TryGetValue(name, out parts) ? parts : defs["app"];
        }

        // An icon element of size x size DIPs drawn in brush.
        public static FrameworkElement Create(string name, double size, Brush brush)
        {
            var canvas = new Canvas { Width = 24, Height = 24, SnapsToDevicePixels = false };
            foreach (var p in Find(name))
            {
                var b = p.Accent ? (Brush)Theme.AccentBrush : brush;
                var path = new Path { Data = p.Geometry, Opacity = p.Opacity };
                if (p.Filled) path.Fill = b;
                else
                {
                    path.Stroke = b; path.StrokeThickness = p.Stroke;
                    path.StrokeLineJoin = PenLineJoin.Round; path.StrokeStartLineCap = PenLineCap.Round; path.StrokeEndLineCap = PenLineCap.Round;
                }
                canvas.Children.Add(path);
            }
            return new Viewbox { Width = size, Height = size, Stretch = Stretch.Uniform, Child = canvas, IsHitTestVisible = false };
        }

        // An icon drawn in the inherited text colour (TextElement.Foreground) of where it is placed,
        // so it follows a button's or menu item's foreground through hover and selection.
        public static FrameworkElement CreateBound(string name, double size)
        {
            var canvas = new Canvas { Width = 24, Height = 24 };
            var follow = new System.Windows.Data.Binding { Path = new PropertyPath(System.Windows.Documents.TextElement.ForegroundProperty), RelativeSource = System.Windows.Data.RelativeSource.Self };
            foreach (var p in Find(name))
            {
                var path = new Path { Data = p.Geometry, Opacity = p.Opacity };
                if (p.Filled)
                {
                    if (p.Accent) path.Fill = Theme.AccentBrush; else path.SetBinding(Shape.FillProperty, follow);
                }
                else
                {
                    if (p.Accent) path.Stroke = Theme.AccentBrush; else path.SetBinding(Shape.StrokeProperty, follow);
                    path.StrokeThickness = p.Stroke;
                    path.StrokeLineJoin = PenLineJoin.Round; path.StrokeStartLineCap = PenLineCap.Round; path.StrokeEndLineCap = PenLineCap.Round;
                }
                canvas.Children.Add(path);
            }
            return new Viewbox { Width = size, Height = size, Stretch = Stretch.Uniform, Child = canvas, IsHitTestVisible = false };
        }

        // The same icon as an ImageSource (for Image elements, menus, rendering to bitmaps).
        public static ImageSource Image(string name, Color color)
        {
            var group = new DrawingGroup();
            var brush = new SolidColorBrush(color); brush.Freeze();
            // Keep the 24x24 frame so icons line up.
            group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 24, 24))));
            foreach (var p in Find(name))
            {
                var b = p.Accent ? (Brush)Theme.AccentBrush : brush;
                GeometryDrawing d;
                if (p.Filled) d = new GeometryDrawing(b, null, p.Geometry);
                else
                {
                    var pen = new Pen(b, p.Stroke) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                    pen.Freeze();
                    d = new GeometryDrawing(null, pen, p.Geometry);
                }
                if (p.Opacity < 1) { var g = new DrawingGroup { Opacity = p.Opacity }; g.Children.Add(d); group.Children.Add(g); }
                else group.Children.Add(d);
            }
            group.Freeze();
            var img = new DrawingImage(group);
            img.Freeze();
            return img;
        }
    }
}
