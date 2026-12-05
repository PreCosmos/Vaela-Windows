// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Vaela
{
    // Previews of the control kit ("--render"). A rendered preview has no pointer or keyboard, so the
    // hover, pressed, focused and open states are drawn by setting the template parts their triggers
    // change; popups (menu, drop-down list, tool tip) are drawn inline in their panel.
    static class UiKitPreviews
    {
        // Every control in its states.
        [VaelaPreview("core-controls", 760, 980)]
        public static FrameworkElement ControlSheet()
        {
            var page = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };

            // Buttons: kinds, states, icon buttons.
            page.Children.Add(Caption("Buttons", 0));
            var disabled = Ui.Button("Disabled", "undo", ButtonKind.Normal); disabled.IsEnabled = false;
            var disabledAccent = Ui.Button("Disabled", null, ButtonKind.Accent); disabledAccent.IsEnabled = false;
            page.Children.Add(Line(8, Ui.Button("Apply", "configure", ButtonKind.Normal), Ui.Button("Save", "check", ButtonKind.Accent),
                                   Ui.Button("Cancel", null, ButtonKind.Flat), Ui.Button("Remove", "edit-delete", ButtonKind.Danger), disabled, disabledAccent));
            page.Children.Add(Line(8, Layer(Ui.Button("Hover", null, ButtonKind.Normal), "Hover"), Layer(Ui.Button("Pressed", null, ButtonKind.Normal), "Press"),
                                   Layer(Ui.Button("Hover", null, ButtonKind.Accent), "Hover"), Layer(Ui.Button("Pressed", null, ButtonKind.Accent), "Press"),
                                   Layer(Ui.Button("Flat hover", null, ButtonKind.Flat), "Hover"), Layer(Ui.Button("Danger", "edit-delete", ButtonKind.Danger), "Hover"),
                                   Ring(Ui.Button("Focused", null, ButtonKind.Normal), "Vaela.FocusVisual")));
            // A tool tip cannot be placed in a panel; its look is a ContentControl style.
            var tip = new ContentControl { Content = "Use these backgrounds on every workspace", VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10, 0, 0, 0) };
            var tipStyle = Ui.FindStyle("Vaela.ToolTipLook"); if (tipStyle != null) tip.Style = tipStyle;
            page.Children.Add(Line(6, Ui.IconButton("edit-copy", "Copy"), Layer(Ui.IconButton("more", "More"), "Hover"), Layer(Ui.IconButton("window-close", "Close"), "Press"),
                                   Ui.Button(null, "list-add", ButtonKind.Normal), Ui.Button(null, "view-refresh", ButtonKind.Accent),
                                   Ring(Ui.IconButton("edit-delete", "Remove"), "Vaela.FocusVisual"), tip));

            // Two columns.
            var cols = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var left = new StackPanel();
            var right = new StackPanel();
            Grid.SetColumn(right, 2);
            cols.Children.Add(left);
            cols.Children.Add(right);
            page.Children.Add(cols);

            left.Children.Add(Caption("Segment bars", 0));
            left.Children.Add(Ui.SegmentBar(Segments(1, -1, "Float|window", "Auto Tiling|view-grid", "Scrollable|view-split-left-right")));
            var second = Ui.SegmentBar(Segments(0, 2, "Primary", "All monitors", "Chosen"));
            second.Margin = new Thickness(0, 8, 0, 0);
            left.Children.Add(second);

            left.Children.Add(Caption("Switches", 14));
            var swOffDisabled = Labeled(Ui.Switch(false), "Disabled"); swOffDisabled.IsEnabled = false;
            var swOnDisabled = Labeled(Ui.Switch(true), "Disabled"); swOnDisabled.IsEnabled = false;
            var swHover = Ui.Switch(false); Layer(swHover, "Glow", 0.08);
            left.Children.Add(Line(16, Labeled(Ui.Switch(false), "Off"), Labeled(Ui.Switch(true), "On"), Labeled(swHover, "Hover")));
            left.Children.Add(Line(16, swOffDisabled, swOnDisabled, Ring(Ui.Switch(true), "Vaela.FocusVisualPill"), Ui.Text("Focused")));

            left.Children.Add(Caption("Check boxes", 4));
            var cbDisabled = Ui.CheckBox("Disabled", true); cbDisabled.IsEnabled = false;
            var cbMixed = Ui.CheckBox("Mixed", false); cbMixed.IsThreeState = true; cbMixed.IsChecked = null;
            left.Children.Add(Line(18, Ui.CheckBox("Off", false), Ui.CheckBox("On", true), cbMixed, cbDisabled));

            left.Children.Add(Caption("Menu", 4));
            left.Children.Add(MenuSample());

            right.Children.Add(Caption("Text boxes", 0));
            var focused = Ui.TextBox("UnrealEditor", null); Outline(focused, Theme.AccentBrush);
            var focusedEmpty = Ui.TextBox("", "app IDs"); Outline(focusedEmpty, Theme.AccentBrush);
            var hovered = Ui.TextBox("Workspace 2", null); Outline(hovered, Theme.BorderStrongBrush);
            var off = Ui.TextBox("Read only", null); off.IsEnabled = false;
            right.Children.Add(Pair(Ui.TextBox("", "Search commands…"), Ui.TextBox("Firefox, Blender", null)));
            right.Children.Add(Spaced(Pair(focused, focusedEmpty), 8));
            right.Children.Add(Spaced(Pair(hovered, off), 8));

            right.Children.Add(Caption("Combo box", 14));
            var fits = new[] { Kv("fill", "Fill"), Kv("fit", "Fit"), Kv("stretch", "Stretch"), Kv("center", "Center") };
            var closed = Ui.Combo(fits, "fill");
            var open = Ui.Combo(fits, "fit");
            OpenLook(open);
            right.Children.Add(Pair(closed, open));
            var list = new StackPanel();
            foreach (var kv in fits)
            {
                var item = new ComboBoxItem { Content = kv.Value, Tag = kv.Key, IsSelected = kv.Key == "fit" };
                var st = Ui.FindStyle("VaelaComboItem"); if (st != null) item.Style = st;
                list.Children.Add(item);
                if (kv.Key == "stretch") Fill(item, "Bg", Theme.SurfaceHoverBrush);
            }
            var drop = Ui.PopupPanel(list);
            var dropHost = new Grid { Margin = new Thickness(0, 4, 0, 0) };
            dropHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            dropHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            dropHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(drop, 2);
            dropHost.Children.Add(drop);
            var scrollDemo = ScrollDemo();
            dropHost.Children.Add(scrollDemo);
            right.Children.Add(dropHost);

            right.Children.Add(Caption("Sliders", 14));
            var lines = new StackPanel();
            lines.Children.Add(SliderLine(0, "0 px", null));
            lines.Children.Add(SliderLine(60, "hover", "hover"));
            lines.Children.Add(SliderLine(85, "dragged", "drag"));
            lines.Children.Add(SliderLine(100, "100 %", null));
            lines.Children.Add(SliderLine(40, "disabled", "disabled"));
            // An upright one (the implicit style's vertical template).
            var upright = Ui.Slider(0, 100, 1, 65);
            upright.Orientation = Orientation.Vertical;
            upright.Width = 24;
            upright.Height = 124;
            upright.HorizontalAlignment = HorizontalAlignment.Right;
            upright.VerticalAlignment = VerticalAlignment.Top;
            upright.Margin = new Thickness(0, 0, 8, 0);
            var sliders = new Grid();
            sliders.Children.Add(lines);
            sliders.Children.Add(upright);
            right.Children.Add(sliders);

            // A settings card with rows.
            var card = Ui.Card("Window layout", "Applies to the current workspace in this activity.", CardBody());
            card.Margin = new Thickness(0, 14, 0, 0);
            page.Children.Add(card);

            return new Border { Background = Theme.PanelBrush, Child = page };
        }

        // The Settings window frame with sample cards.
        [VaelaPreview("core-window", 712, 520, Backdrop = true)]
        public static FrameworkElement WindowFrame()
        {
            var w = new VaelaWindow("Vaela Settings", "Layouts, gestures and shortcuts", "vaela") { DesiredWidth = 680, DesiredHeight = 488 };
            w.Body = Ui.Scroll(SettingsSample());
            var c = (UIElement)w.Content;
            w.Content = null;
            var host = new Grid();
            host.Children.Add(c);
            return host;
        }

        // Confirm's look.
        [VaelaPreview("core-dialog", 432, 230, Backdrop = true)]
        public static FrameworkElement ConfirmDialog()
        {
            var w = Dialogs.BuildConfirm("Remove workspace?", "Workspace 3 and its background are removed. Its windows move to workspace 2.", "Remove", null);
            var c = (UIElement)w.Content;
            w.Content = null;
            var host = new Grid();
            host.Children.Add(c);
            return host;
        }

        // ----- sample content -----

        static FrameworkElement CardBody()
        {
            var body = new StackPanel();
            body.Children.Add(Ui.SliderRow("Gap between windows", Ui.Slider(0, 40, 1, 8), delegate (double v) { return v + " px"; }));
            body.Children.Add(Ui.Row("Animate windows when the layout changes", Ui.Switch(true)));
            body.Children.Add(Ui.Row("Layout for new workspaces", Ui.Combo(new[] { Kv("float", "Float"), Kv("tile", "Auto Tiling"), Kv("scroll", "Scrollable") }, "tile")));
            var keys = Line(6, Ui.KeyCap("Win"), Ui.KeyCap("Ctrl"), Ui.KeyCap("Space"));
            keys.Margin = new Thickness(0);
            body.Children.Add(Ui.Row("Switch layout", keys));
            return body;
        }

        static FrameworkElement SettingsSample()
        {
            var stack = new StackPanel();
            var layout = new StackPanel();
            layout.Children.Add(Ui.SegmentBar(Segments(1, -1, "Float|window", "Auto Tiling|view-grid", "Scrollable|view-split-left-right")));
            var gap = Ui.SliderRow("Gap between windows", Ui.Slider(0, 40, 1, 8), delegate (double v) { return v + " px"; });
            gap.Margin = new Thickness(0, 10, 0, 0);
            layout.Children.Add(gap);
            stack.Children.Add(Ui.Card("Window layout", "Applies to the current workspace in this activity.", layout));

            var gestures = new StackPanel();
            gestures.Children.Add(Ui.Row("Right-button gestures and radial menu", Ui.Switch(true)));
            var apps = Ui.TextBox("", "app IDs"); apps.Width = 200;
            gestures.Children.Add(Ui.Row("Apps that keep the right button (comma-separated)", apps));
            gestures.Children.Add(Ui.SliderRow("Stroke length before a gesture starts", Ui.Slider(12, 120, 1, 40), delegate (double v) { return v + " px"; }));
            gestures.Children.Add(Ui.SliderRow("Hold time before the radial menu opens", Ui.Slider(150, 2000, 50, 450), delegate (double v) { return (v / 1000).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " s"; }));
            stack.Children.Add(Ui.Card("Mouse gestures", "Hold the right button still for the radial menu, move onto an item and release to open it. Draw with the right button for gestures.", gestures));

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var strokes = new[] { "↑", "↓", "←", "→" };
            var actions = new[] { Kv("max", "Maximize window"), Kv("min", "Minimize window"), Kv("prev", "Previous workspace"), Kv("next", "Next workspace") };
            for (int i = 0; i < strokes.Length; i++)
            {
                if (i % 2 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var cap = Ui.KeyCap(strokes[i]); cap.Width = 52; cap.Margin = new Thickness(0, 0, 8, 0);
                var combo = Ui.Combo(actions, actions[i].Key); combo.MinWidth = 0;
                var cell = new DockPanel { Margin = new Thickness(0, i < 2 ? 0 : 8, 0, 0) };
                DockPanel.SetDock(cap, Dock.Left);
                cell.Children.Add(cap);
                cell.Children.Add(combo);
                Grid.SetRow(cell, i / 2);
                Grid.SetColumn(cell, i % 2 == 0 ? 0 : 2);
                grid.Children.Add(cell);
            }
            stack.Children.Add(Ui.Card("Gesture actions", "Choose what each stroke does.", grid));
            return stack;
        }

        static FrameworkElement MenuSample()
        {
            var items = new StackPanel { MinWidth = 168 };
            Grid.SetIsSharedSizeScope(items, true);
            var open = Ui.MenuItem("Open background…", "document-open", null); open.InputGestureText = "Ctrl+O";
            var pin = Ui.MenuItem("Show on all monitors", null, null); pin.IsCheckable = true; pin.IsChecked = true;
            var move = Ui.MenuItem("Move to workspace", "workspaces", null); move.Items.Add(Ui.MenuItem("Workspace 1", null, null));
            var disabledItem = Ui.MenuItem("Rename", "edit", null); disabledItem.IsEnabled = false;
            var remove = Ui.MenuItem("Remove workspace", "edit-delete", null); remove.Foreground = Theme.DangerBrush;
            items.Children.Add(open);
            items.Children.Add(pin);
            items.Children.Add(move);
            items.Children.Add(MenuSeparator());
            items.Children.Add(disabledItem);
            items.Children.Add(remove);
            Fill(open, "Bg", Theme.SurfaceHoverBrush);
            var panel = Ui.PopupPanel(items);
            panel.HorizontalAlignment = HorizontalAlignment.Left;
            return panel;
        }

        static Separator MenuSeparator()
        {
            var s = new Separator();
            var app = Application.Current;
            var style = app != null ? app.TryFindResource(MenuItem.SeparatorStyleKey) as Style : null;
            if (style != null) s.Style = style;
            return s;
        }

        static FrameworkElement ScrollDemo()
        {
            var lines = new StackPanel { Margin = new Thickness(10, 6, 4, 6) };
            foreach (var n in new[] { "Konsole", "Firefox", "Dolphin", "Spectacle", "Blender", "Krita", "Kate", "Okular", "Gwenview" })
            {
                var t = Ui.Text(n); t.Margin = new Thickness(0, 3, 0, 3);
                lines.Children.Add(t);
            }
            var sv = Ui.Scroll(lines);
            // The bar as it looks under the pointer: wider and brighter.
            sv.ApplyTemplate();
            var bar = sv.Template != null ? sv.Template.FindName("PART_VerticalScrollBar", sv) as ScrollBar : null;
            if (bar != null)
            {
                bar.ApplyTemplate();
                var thumb = bar.Template != null ? bar.Template.FindName("Thumb", bar) as Thumb : null;
                if (thumb != null) { thumb.Margin = new Thickness(1, 2, 1, 2); Layer(thumb, "Bar", 1); }
            }
            return new Border
            {
                Background = Theme.SurfaceBrush, BorderBrush = Theme.BorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                Height = 138, Padding = new Thickness(0, 2, 2, 2), Child = sv, VerticalAlignment = VerticalAlignment.Top
            };
        }

        // ----- helpers -----

        static KeyValuePair<string, string> Kv(string k, string v) { return new KeyValuePair<string, string>(k, v); }

        static TextBlock Caption(string text, double top)
        {
            var t = Ui.Text(text.ToUpperInvariant(), TextKind.Faint);
            t.FontWeight = FontWeights.SemiBold;
            t.Margin = new Thickness(0, top, 0, 8);
            return t;
        }

        static StackPanel Line(double gap, params UIElement[] items)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            for (int i = 0; i < items.Length; i++)
            {
                var fe = items[i] as FrameworkElement;
                if (fe != null)
                {
                    if (i > 0) fe.Margin = new Thickness(fe.Margin.Left + gap, fe.Margin.Top, fe.Margin.Right, fe.Margin.Bottom);
                    if (fe.VerticalAlignment == VerticalAlignment.Stretch) fe.VerticalAlignment = VerticalAlignment.Center;
                }
                p.Children.Add(items[i]);
            }
            return p;
        }

        static FrameworkElement Spaced(FrameworkElement e, double top)
        {
            e.Margin = new Thickness(e.Margin.Left, top, e.Margin.Right, e.Margin.Bottom);
            return e;
        }

        static Grid Pair(FrameworkElement a, FrameworkElement b)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            a.MinWidth = 0; b.MinWidth = 0;
            Grid.SetColumn(b, 2);
            g.Children.Add(a);
            g.Children.Add(b);
            return g;
        }

        static IList<ToggleButton> Segments(int checkedIndex, int hoverIndex, params string[] specs)
        {
            var list = new List<ToggleButton>();
            for (int i = 0; i < specs.Length; i++)
            {
                var parts = specs[i].Split('|');
                var s = Ui.Segment(parts[0], parts.Length > 1 ? parts[1] : null);
                s.IsChecked = i == checkedIndex;
                if (i == hoverIndex) Layer(s, "Hover");
                list.Add(s);
            }
            return list;
        }

        static CheckBox Labeled(CheckBox c, string text) { c.Content = text; return c; }

        static FrameworkElement SliderLine(double value, string note, string state)
        {
            var s = Ui.Slider(0, 100, 1, value);
            s.Width = 220;
            if (state == "disabled") s.IsEnabled = false;
            if (state == "hover" || state == "drag")
            {
                s.ApplyTemplate();
                var thumb = s.Template != null ? s.Template.FindName("Thumb", s) as Thumb : null;
                if (thumb != null)
                {
                    thumb.ApplyTemplate();
                    var dot = thumb.Template != null ? thumb.Template.FindName("Dot", thumb) as Ellipse : null;
                    var halo = thumb.Template != null ? thumb.Template.FindName("Halo", thumb) as Ellipse : null;
                    double d = state == "hover" ? 10 : 6;
                    if (dot != null) { dot.Width = d; dot.Height = d; }
                    if (halo != null) { halo.Opacity = 1; if (state == "drag") halo.Margin = new Thickness(-6); }
                }
            }
            var t = Ui.Text(note, TextKind.Muted);
            t.Margin = new Thickness(12, 0, 0, 0);
            t.VerticalAlignment = VerticalAlignment.Center;
            var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2) };
            line.Children.Add(s);
            line.Children.Add(t);
            return line;
        }

        static T Part<T>(Control c, string name) where T : class
        {
            c.ApplyTemplate();
            return c.Template != null ? c.Template.FindName(name, c) as T : null;
        }

        // Shows a state layer of a template (the hover or press overlay) as its trigger would.
        static T Layer<T>(T c, string part) where T : Control { return Layer(c, part, 1); }

        static T Layer<T>(T c, string part, double opacity) where T : Control
        {
            var e = Part<UIElement>(c, part);
            if (e != null) e.Opacity = opacity;
            return c;
        }

        static void Fill(Control c, string part, Brush brush)
        {
            var b = Part<Border>(c, part);
            if (b != null) b.Background = brush;
        }

        static void Outline(TextBox t, Brush brush)
        {
            var b = Part<Border>(t, "Outline");
            if (b != null) b.BorderBrush = brush;
        }

        // The combo box field as it looks while its list is open.
        static void OpenLook(ComboBox c)
        {
            var toggle = Part<ToggleButton>(c, "Toggle");
            if (toggle == null) return;
            toggle.ApplyTemplate();
            var outline = toggle.Template.FindName("Outline", toggle) as Border;
            var chevron = toggle.Template.FindName("Chevron", toggle) as Path;
            if (outline != null) outline.BorderBrush = Theme.AccentBrush;
            if (chevron != null) { chevron.Stroke = Theme.AccentBrush; chevron.RenderTransform = new RotateTransform(180); }
        }

        // A control with the keyboard focus ring drawn around it.
        static FrameworkElement Ring(FrameworkElement control, string styleKey)
        {
            var g = new Grid { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
            g.Children.Add(control);
            var style = Ui.FindStyle(styleKey);
            if (style != null) g.Children.Add(new Control { Style = style, Focusable = false, IsHitTestVisible = false });
            return g;
        }
    }

    // Self-tests of the control kit. Pure: nothing is shown; windows are built but never opened.
    static class UiKitTests
    {
        static readonly Dictionary<string, Type> keyedStyles = new Dictionary<string, Type> {
            { "VaelaButton", typeof(Button) }, { "VaelaAccentButton", typeof(Button) }, { "VaelaFlatButton", typeof(Button) },
            { "VaelaDangerButton", typeof(Button) }, { "VaelaIconButton", typeof(Button) }, { "VaelaSegment", typeof(ToggleButton) },
            { "VaelaToggleButton", typeof(ToggleButton) }, { "VaelaSwitch", typeof(CheckBox) }, { "VaelaCheckBox", typeof(CheckBox) },
            { "VaelaSlider", typeof(Slider) }, { "VaelaCombo", typeof(ComboBox) }, { "VaelaComboItem", typeof(ComboBoxItem) },
            { "VaelaTextBox", typeof(TextBox) }, { "VaelaContextMenu", typeof(ContextMenu) }, { "VaelaMenuItem", typeof(MenuItem) },
            { "VaelaScrollViewer", typeof(ScrollViewer) }, { "VaelaList", typeof(ListBox) }, { "VaelaListItem", typeof(ListBoxItem) },
            { "Vaela.SegmentBar", typeof(Border) }, { "Vaela.Card", typeof(Border) }, { "Vaela.KeyCap", typeof(Border) },
            { "Vaela.PopupShadow", typeof(Border) }, { "Vaela.PopupBorder", typeof(Border) }, { "Vaela.ScrollBar", typeof(ScrollBar) } };

        static readonly Type[] implicitStyles = {
            typeof(Button), typeof(ToggleButton), typeof(CheckBox), typeof(Slider), typeof(ComboBox), typeof(ComboBoxItem), typeof(TextBox),
            typeof(ContextMenu), typeof(MenuItem), typeof(ScrollBar), typeof(ListBox), typeof(ListBoxItem), typeof(ToolTip) };

        [VaelaTest]
        public static void StylesDefineEveryKey()
        {
            var d = Ui.LoadStyles();
            Check.That(d != null, "Styles.xaml is embedded as Vaela.Styles.xaml");
            foreach (var kv in keyedStyles)
            {
                var s = d[kv.Key] as Style;
                Check.That(s != null, kv.Key + " is a style");
                Check.That(s.TargetType == kv.Value, kv.Key + " targets " + kv.Value.Name + ", not " + s.TargetType.Name);
            }
            foreach (var t in implicitStyles)
            {
                var s = d[t] as Style;
                Check.That(s != null && s.TargetType == t, "implicit style for " + t.Name);
            }
            Check.That(d[MenuItem.SeparatorStyleKey] is Style, "menu separator style");
            Check.That(d[SystemParameters.FocusVisualStyleKey] is Style, "focus ring style");
            foreach (var k in new[] { "Vaela.FocusVisual", "Vaela.FocusVisualPill", "Vaela.FocusVisualSmall" }) Check.That(d[k] is Style, k + " is a style");
            Check.That(d["Vaela.Font"] is FontFamily, "Vaela.Font");
        }

        [VaelaTest]
        public static void StylesFollowXamlRules()
        {
            string xaml;
            using (var s = typeof(Ui).Assembly.GetManifestResourceStream("Vaela.Styles.xaml"))
            using (var r = new System.IO.StreamReader(s, Encoding.UTF8)) xaml = r.ReadToEnd();
            Check.That(!Regex.IsMatch(xaml, @"\sx:Class\s*="), "no x:Class");
            Check.That(xaml.IndexOf("clr-namespace:Vaela", StringComparison.OrdinalIgnoreCase) < 0, "no Vaela types");
            Check.That(xaml.TrimStart('﻿').StartsWith("<!-- SPDX-License-Identifier: GPL-2.0-or-later -->", StringComparison.Ordinal), "the file starts with the licence line");
            var handler = Regex.Match(xaml, @"\s(Click|Loaded|Checked|Unchecked|MouseEnter|MouseLeave|MouseDown|KeyDown|TextChanged|SelectionChanged|ValueChanged)\s*=\s*""");
            Check.That(!handler.Success, "no event handlers (" + handler.Value.Trim() + ")");
            Check.That(xaml.IndexOf("DynamicResource", StringComparison.Ordinal) < 0, "StaticResource only, so a missing key fails at load");
            Check.That(xaml.IndexOf("<EventTrigger", StringComparison.Ordinal) < 0, "no EventTriggers in templates (they throw before the template is applied)");
        }

        [VaelaTest]
        public static void PaletteMatchesTheme()
        {
            var d = Ui.LoadStyles();
            var pairs = new Dictionary<string, Color> {
                { "Vaela.Panel", Theme.Panel }, { "Vaela.Surface", Theme.Surface }, { "Vaela.SurfaceHover", Theme.SurfaceHover },
                { "Vaela.SurfacePressed", Theme.SurfacePressed }, { "Vaela.SurfaceActive", Theme.SurfaceActive }, { "Vaela.Border", Theme.Border },
                { "Vaela.BorderStrong", Theme.BorderStrong }, { "Vaela.Text", Theme.Text }, { "Vaela.Muted", Theme.Muted }, { "Vaela.Faint", Theme.Faint },
                { "Vaela.Accent", Theme.Accent }, { "Vaela.AccentHover", Theme.AccentHover }, { "Vaela.AccentPressed", Theme.AccentPressed },
                { "Vaela.AccentSoft", Theme.AccentSoft }, { "Vaela.Danger", Theme.Danger }, { "Vaela.DangerSoft", Theme.DangerSoft },
                { "Vaela.Shade", Theme.Shade }, { "Vaela.DangerHover", Theme.Mix(Theme.SurfaceHover, Theme.Danger, 0.16) },
                { "Vaela.DangerPressed", Theme.Mix(Theme.SurfaceHover, Theme.Danger, 0.24) }, { "Vaela.FocusRing", Theme.WithAlpha(Theme.Accent, 0.85) } };
            foreach (var kv in pairs)
            {
                var b = d[kv.Key] as SolidColorBrush;
                Check.That(b != null, kv.Key + " is a brush");
                Check.Equal(kv.Value, b.Color, kv.Key + " matches Theme");
            }
            var hl = d[SystemColors.HighlightBrushKey] as SolidColorBrush;
            Check.That(hl != null && hl.Color == Theme.Accent, "system highlight is the accent");
            var win = d[SystemColors.WindowBrushKey] as SolidColorBrush;
            Check.That(win != null && win.Color == Theme.Surface, "system window colour is the surface");
        }

        // Builds every styled control from the parsed dictionary (no Application) and lays it out, so a
        // broken template, a missing StaticResource or a misnamed part fails here rather than on screen.
        [VaelaTest]
        public static void TemplatesApply()
        {
            var d = Ui.LoadStyles();
            Try(d, "VaelaButton", new Button { Content = "OK" }, "Hover", "Press");
            Try(d, "VaelaAccentButton", new Button { Content = "OK" }, "Hover", "Press");
            Try(d, "VaelaFlatButton", new Button { Content = "OK" }, "Hover");
            Try(d, "VaelaDangerButton", new Button { Content = "OK" }, "Hover", "Press");
            Try(d, "VaelaIconButton", new Button { Content = new Border() }, "Hover");
            Try(d, "VaelaSegment", new ToggleButton { Content = "Float", IsChecked = true }, "Active", "Hover");
            Try(d, "VaelaToggleButton", new ToggleButton { Content = "On" }, "Active");
            Try(d, "VaelaSwitch", new CheckBox { IsChecked = true }, "Knob", "On", "Label");
            Try(d, "VaelaCheckBox", new CheckBox { Content = "Run in a terminal", IsChecked = null, IsThreeState = true }, "Tick", "Dash");
            Try(d, "VaelaSlider", new Slider { Minimum = 0, Maximum = 10, Value = 4 }, "PART_Track", "Thumb");
            var upright = new Slider { Orientation = Orientation.Vertical, Minimum = 0, Maximum = 10, Value = 4 };
            Try(d, "VaelaSlider", upright, "PART_Track", "Thumb");
            Check.That(upright.Template == d["Vaela.VerticalSliderTemplate"], "an upright slider gets the upright template");
            var combo = new ComboBox();
            combo.Items.Add(new ComboBoxItem { Content = "Fill", Tag = "fill" });
            combo.SelectedIndex = 0;
            Try(d, "VaelaCombo", combo, "PART_Popup", "PART_EditableTextBox", "Toggle", "Selection");
            Try(d, "VaelaComboItem", new ComboBoxItem { Content = "Fit", IsSelected = true }, "Bg", "Mark");
            var text = new TextBox { Text = "" };
            Placeholder.SetText(text, "app IDs");
            Try(d, "VaelaTextBox", text, "PART_ContentHost", "Placeholder", "Outline");
            Pump();
            var ph = (TextBlock)text.Template.FindName("Placeholder", text);
            Check.Equal("app IDs", ph.Text, "the placeholder shows Placeholder.Text");
            var menu = new ContextMenu();
            menu.Items.Add(new MenuItem { Header = "Open", Style = (Style)d["VaelaMenuItem"] });
            Try(d, "VaelaContextMenu", menu);
            Try(d, "VaelaMenuItem", new MenuItem { Header = "Copy", InputGestureText = "Ctrl+C" }, "Bg", "IconBox", "Keys");
            var sub = new MenuItem { Header = "Move to" };
            sub.Items.Add(new MenuItem { Header = "Workspace 1" });
            Try(d, "VaelaMenuItem", sub, "PART_Popup", "Arrow");
            Try(d, "VaelaScrollViewer", new ScrollViewer { Content = new Border { Height = 600 } }, "PART_ScrollContentPresenter", "PART_VerticalScrollBar");
            Try(d, "VaelaList", new ListBox { ItemsSource = new[] { "a", "b" } });
            Try(d, "VaelaListItem", new ListBoxItem { Content = "a", IsSelected = true }, "Bg", "Mark");
            // A state change before the template is applied must not throw (as an EventTrigger would).
            foreach (var key in new[] { "VaelaSegment", "VaelaToggleButton", "VaelaSwitch", "VaelaCheckBox" })
            {
                ToggleButton early = key.Contains("Segment") || key.Contains("Toggle") ? new ToggleButton() : (ToggleButton)new CheckBox();
                early.Style = (Style)d[key];
                early.IsChecked = true;
                early.IsChecked = false;
                Lay(early);
                early.IsChecked = true;
            }
            var tip = new ToolTip { Content = "A tip long enough to wrap at the panel's width when it has to, which this one has." };
            tip.Style = (Style)d[typeof(ToolTip)];
            Lay(tip);
            Check.Equal(-6.0, tip.HorizontalOffset, "a tip's offset takes back its shadow margin");
            Check.Equal(-2.0, tip.VerticalOffset, "a tip's offset takes back its shadow margin");
            var bar = new ScrollBar { Orientation = Orientation.Horizontal, Maximum = 10, ViewportSize = 2 };
            Try(d, "Vaela.ScrollBar", bar, "PART_Track", "Thumb");
            Check.Equal(10.0, bar.Height, "a horizontal scrollbar is 10 high");
        }

        static void Try(ResourceDictionary d, string key, Control c, params string[] parts)
        {
            c.Style = (Style)d[key];
            Lay(c);
            Check.That(c.Template != null, key + " has a template");
            foreach (var p in parts) Check.That(c.Template.FindName(p, c) != null, key + " template has part " + p);
        }

        // Lets queued bindings and layout run (this thread has no message loop during tests).
        static void Pump()
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                new Action(delegate { frame.Continue = false; }));
            System.Windows.Threading.Dispatcher.PushFrame(frame);
        }

        static void Lay(Control c)
        {
            c.ApplyTemplate();
            c.Measure(new Size(320, 200));
            c.Arrange(new Rect(0, 0, 320, Math.Min(200, Math.Max(1, c.DesiredSize.Height))));
            c.UpdateLayout();
        }

        [VaelaTest]
        public static void ShadesFollowQt()
        {
            // Values Qt.lighter / Qt.darker give for upstream's colours (VButton.qml).
            Near(Color.FromRgb(0xff, 0x74, 0x58), Theme.AccentHover, 1, "Qt.lighter(accent, 1.08)");
            Near(Color.FromRgb(0xd0, 0x5c, 0x45), Theme.AccentPressed, 1, "Qt.darker(accent, 1.15)");
            Near(Color.FromRgb(0x43, 0x44, 0x51), Theme.SurfaceActive, 1, "Qt.lighter(surfacePressed, 1.15)");
            Near(Color.FromRgb(0xc0, 0xc0, 0xc0), Theme.Lighter(Color.FromRgb(0x80, 0x80, 0x80), 1.5), 1, "lighter grey");
            Near(Color.FromRgb(0x40, 0x40, 0x40), Theme.Darker(Color.FromRgb(0x80, 0x80, 0x80), 2), 1, "darker grey");
            Check.Equal(Theme.Darker(Theme.Accent, 2), Theme.Lighter(Theme.Accent, 0.5), "a lighter factor below 1 darkens");
            Check.Equal((byte)0xff, Theme.Lighter(Colors.White, 3).R, "white stays white");
            Check.Equal(Theme.Accent.A, Theme.AccentHover.A, "alpha kept");
            Check.Equal(Color.FromArgb(0x80, 0x80, 0x80, 0x80), Theme.Mix(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(0xff, 0xff, 0xff, 0xff), 0.5), "mix halfway");
            Check.Equal(Theme.Surface, Theme.Mix(Theme.Surface, Theme.Text, -1), "mix clamps t");
            Check.Equal((byte)46, Theme.WithAlpha(Theme.Accent, 0.18).A, "accent at 18% is accentSoft's alpha");
        }

        static void Near(Color expected, Color actual, int tolerance, string what)
        {
            bool ok = Math.Abs(expected.R - actual.R) <= tolerance && Math.Abs(expected.G - actual.G) <= tolerance && Math.Abs(expected.B - actual.B) <= tolerance;
            Check.That(ok, what + ": expected about " + expected + " but got " + actual);
        }

        [VaelaTest]
        public static void WindowRectsAreCentredInPhysicalPixels()
        {
            var wa = RECT.FromXYWH(0, 0, 1920, 1040);
            Check.Equal(RECT.FromXYWH(604, 260, 712, 520), VaelaWindow.CenteredRect(wa, 712, 520, 1.0), "100 %");
            Check.Equal(RECT.FromXYWH(426, 130, 1068, 780), VaelaWindow.CenteredRect(wa, 712, 520, 1.5), "150 %: size times scale");
            var left = RECT.FromXYWH(-2560, -200, 2560, 1400);
            Check.Equal(RECT.FromXYWH(-1725, 175, 890, 650), VaelaWindow.CenteredRect(left, 712, 520, 1.25), "monitor left of and above the primary");
            Check.Equal(RECT.FromXYWH(100, 50, 800, 600), VaelaWindow.CenteredRect(RECT.FromXYWH(100, 50, 800, 600), 712, 520, 2.0), "no larger than the work area");
            Check.Equal(VaelaWindow.CenteredRect(wa, 712, 520, 1.0), VaelaWindow.CenteredRect(wa, 712, 520, double.NaN), "a bad scale counts as 100 %");
            Check.Equal(VaelaWindow.CenteredRect(wa, 712, 520, 1.0), VaelaWindow.CenteredRect(wa, 712, 520, 0), "zero scale counts as 100 %");
        }

        [VaelaTest]
        public static void PlaceholderReachesTheTemplate()
        {
            var t = new TextBox();
            Placeholder.SetText(t, "app IDs");
            Check.Equal("app IDs", AutomationProperties.GetHelpText(t), "Placeholder.Text is mirrored to HelpText");
            Placeholder.SetText(t, null);
            Check.Equal("", AutomationProperties.GetHelpText(t), "clearing it clears HelpText");
            var u = Ui.TextBox("", "Search commands…");
            Check.Equal("Search commands…", Placeholder.GetText(u), "Ui.TextBox sets the placeholder");
            Check.Equal("Search commands…", AutomationProperties.GetHelpText(u), "and HelpText");
        }

        [VaelaTest]
        public static void FactoriesBuildTheirParts()
        {
            var save = Ui.Button("Save", "check", ButtonKind.Accent);
            var row = save.Content as DockPanel;
            Check.That(row != null && row.Children.Count == 2, "icon and text");
            Check.Equal("Save", ((TextBlock)row.Children[1]).Text, "button text");
            Check.Equal("Save", AutomationProperties.GetName(save), "accessible name");
            var square = Ui.Button(null, "list-add", ButtonKind.Normal);
            Check.That(square.Content is Viewbox, "an icon-only button holds just the icon");
            Check.Equal(new Thickness(0), square.Padding, "an icon-only button is square");
            Check.Equal("Remove", AutomationProperties.GetName(Ui.IconButton("edit-delete", "Remove")), "icon button name from its tool tip");

            var segs = new List<ToggleButton> { Ui.Segment("Float", "window"), Ui.Segment("Auto Tiling", "view-grid"), Ui.Segment("Scrollable", null) };
            var bar = Ui.SegmentBar(segs) as Border;
            Check.That(bar != null, "the segment bar is a pill");
            var grid = bar.Child as UniformGrid;
            Check.That(grid != null && grid.Columns == 3 && grid.Children.Count == 3, "segments side by side");
            Check.That(Ui.SegmentBar(new List<ToggleButton>()) != null, "an empty bar");

            var content = new Border();
            var card = Ui.Card("Window layout", "Applies to the current workspace.", content);
            Check.Equal(Theme.SurfaceBrush, card.Background, "a card is a surface");
            Check.Equal(new CornerRadius(Theme.Radius), card.CornerRadius, "card radius");
            var stack = (StackPanel)card.Child;
            Check.Equal(3, stack.Children.Count, "title, subtitle and content");
            Check.Equal(14.0, ((TextBlock)stack.Children[0]).FontSize, "card title size");
            Check.Equal(2, ((StackPanel)Ui.Card("Only a title", null, new Border()).Child).Children.Count, "no subtitle row");

            var slider = Ui.Slider(0, 40, 1, 8);
            var sliderRow = (Grid)Ui.SliderRow("Gap", slider, delegate (double v) { return v + " px"; });
            var right = (StackPanel)sliderRow.Children[1];
            var value = (TextBlock)right.Children[1];
            Check.Equal("8 px", value.Text, "value text");
            slider.Value = 12;
            Check.Equal("12 px", value.Text, "value text follows the slider");
            Check.Equal("Gap", AutomationProperties.GetName(slider), "slider named by its row");
            var bad = (Grid)Ui.SliderRow("Bad", Ui.Slider(0, 1, 1, 0), delegate (double v) { throw new InvalidOperationException("test"); });
            Check.That(bad != null, "a failing format does not break the row");

            var cap = Ui.KeyCap("Ctrl");
            Check.Equal("Ctrl", ((TextBlock)cap.Child).Text, "key cap text");
            var combo = Ui.Combo(new[] { new KeyValuePair<string, string>("a", "Alpha"), new KeyValuePair<string, string>("b", "Beta") }, "b");
            Check.Equal("b", combo.SelectedValue as string, "combo selection by value");
            var sw = Ui.Switch(true);
            Check.Equal(true, sw.IsChecked == true, "switch on");
            Check.That(Ui.PopupPanel(new Border()) is Grid, "popup panel");
        }

        [VaelaTest]
        public static void IconNamesLeadToDrawings()
        {
            foreach (var a in Icons.AliasNames) Check.That(Icons.Draws(a), "alias " + a + " leads to a drawing");
            foreach (var n in Icons.Names)
            {
                Check.That(Icons.Draws(n), n + " draws");
                Check.That(Icons.Create(n, 16, Theme.TextBrush) != null, n + " as an element");
                Check.That(Icons.CreateBound(n, 16) != null, n + " bound to the text colour");
                var img = Icons.Image(n, Colors.White);
                Check.That(img != null && Math.Abs(img.Width - 24) < 0.01, n + " as a 24 x 24 image");
            }
            foreach (var n in new[] { "dialog-warning", "help", "zoom-fit-best", "zoom-original", "transform-scale", "applications-games", "system-run", "dialog-scripts", "media-playback-start", "user-trash" })
                Check.That(Icons.Draws(n), n + " is drawn");
            Check.That(!Icons.Draws("no-such-icon"), "an unknown name does not count as drawn");
        }

        [VaelaTest]
        public static void WindowFrameAndDialogs()
        {
            var w = new VaelaWindow("Quick Commands", "Type to filter", "search");
            Check.That(w.Content is Grid, "frame root");
            Check.Equal("Quick Commands", w.Heading, "heading");
            w.Subtitle = null;
            Check.Equal("", w.Subtitle, "subtitle cleared");
            var body = new Border();
            w.Body = body;
            Check.That(w.Body == body, "body");
            Check.Equal(680.0, w.DesiredWidth, "default width");

            var confirm = Dialogs.BuildConfirm("Remove workspace?", "Its windows move to workspace 2.", "Remove", null);
            Check.That(confirm.DesiredHeight >= 150 && confirm.DesiredHeight <= 260, "confirm sized to its content: " + confirm.DesiredHeight);
            var buttons = Buttons(confirm);
            Check.Equal(2, buttons.Count, "two buttons");
            Check.That(buttons[0].IsDefault, "OK first, and the default");
            Check.Equal("Remove", AutomationProperties.GetName(buttons[0]), "OK text");
            Check.Equal("Cancel", AutomationProperties.GetName(buttons[1]), "then Cancel");

            var prompt = Dialogs.BuildPrompt("Rename workspace", "Name", "", null);
            var ok = Buttons(prompt)[0];
            Check.That(!ok.IsEnabled, "OK waits for text");
            var box = FindBox(prompt.Body);
            Check.That(box != null, "prompt has a text box");
            box.Text = "  Work ";
            Check.That(ok.IsEnabled, "OK enabled by text");
            box.Text = "   ";
            Check.That(!ok.IsEnabled, "blank text does not count");
        }

        // An edge panel's overlay refuses to close (a WM_CLOSE from another program, Alt+F4) until
        // its owner turns KeepOpen off; other overlays close as before.
        [VaelaTest]
        public static void OverlayKeepOpenRefusesClose()
        {
            int closed = 0;
            var kept = new OverlayWindow { Title = "Edge panel", KeepOpen = true };
            kept.Closed += delegate { closed++; };
            kept.Close();
            Check.Equal(0, closed, "refused while KeepOpen");
            kept.KeepOpen = false;
            kept.Close();
            Check.Equal(1, closed, "closes once KeepOpen is off");
            var plain = new OverlayWindow { Title = "Gesture trail" };
            Check.That(!plain.KeepOpen, "off by default");
            plain.Closed += delegate { closed++; };
            plain.Close();
            Check.Equal(2, closed, "an overlay without it closes at once");
        }

        static List<Button> Buttons(VaelaWindow w)
        {
            var g = (Grid)w.Body;
            var row = (StackPanel)g.Children[1];
            return row.Children.OfType<Button>().ToList();
        }

        static TextBox FindBox(UIElement e)
        {
            var t = e as TextBox;
            if (t != null) return t;
            var p = e as Panel;
            if (p != null)
                foreach (UIElement c in p.Children) { var f = FindBox(c); if (f != null) return f; }
            return null;
        }
    }
}
