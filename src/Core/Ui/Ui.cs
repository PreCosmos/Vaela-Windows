// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace Vaela
{
    public enum ButtonKind { Normal, Accent, Flat, Danger }
    public enum TextKind { Body, Muted, Faint, Small, Heading, Title }

    // Vaela's control kit. Every module builds its UI from these so all surfaces look alike.
    // The look comes from Styles.xaml (implicit styles plus the keyed ones named in comments);
    // the factories only pick a style and fill in content. Keep these signatures stable.
    // Without an Application (self-tests) no style is found and controls keep WPF's own look.
    public static class Ui
    {
        static bool initialized;

        // Why Styles.xaml did not load, or null when it did (shown in --render's render.txt).
        public static string LoadError { get; private set; }

        // Loads Styles.xaml (embedded resource "Vaela.Styles.xaml") into the application resources.
        public static void Initialize(Application app)
        {
            if (initialized || app == null) return;
            initialized = true;
            try
            {
                var dict = LoadStyles();
                if (dict != null) app.Resources.MergedDictionaries.Add(dict);
                else { LoadError = "Styles.xaml resource not found"; Log.Warn(LoadError + "; using default WPF look"); }
            }
            catch (Exception e) { LoadError = e.ToString(); Log.Error("Loading Styles.xaml", e); }
        }

        // Parses a fresh copy of Styles.xaml, or returns null if the resource is missing. Throws on
        // a XAML error. Initialize uses it; self-tests use it to check the styles without an Application.
        internal static ResourceDictionary LoadStyles()
        {
            using (var s = typeof(Ui).Assembly.GetManifestResourceStream("Vaela.Styles.xaml"))
                return s == null ? null : (ResourceDictionary)XamlReader.Load(s);
        }

        // A style (or other resource) from Styles.xaml by key ("VaelaButton", "Vaela.Card", ...), or
        // null when the styles are not loaded.
        public static Style FindStyle(string key)
        {
            var app = Application.Current;
            if (app == null || string.IsNullOrEmpty(key)) return null;
            try { return app.TryFindResource(key) as Style; }
            catch (Exception e) { Log.Error("Style " + key, e); return null; }
        }

        static Style Find(string key) { return FindStyle(key); }

        static void Apply(FrameworkElement e, string key)
        {
            var s = Find(key);
            if (s != null) e.Style = s;
        }

        // Content: an optional icon then text, 8 apart (upstream VButton). The text trims with an
        // ellipsis when the control is too narrow. An icon alone is returned as is.
        static object Content(string text, string icon, double iconSize)
        {
            bool hasIcon = !string.IsNullOrEmpty(icon), hasText = !string.IsNullOrEmpty(text);
            if (hasIcon && !hasText)
            {
                var only = Icons.CreateBound(icon, iconSize);
                only.VerticalAlignment = VerticalAlignment.Center;
                return only;
            }
            var row = new DockPanel { LastChildFill = true, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
            if (hasIcon)
            {
                var i = Icons.CreateBound(icon, iconSize);
                i.VerticalAlignment = VerticalAlignment.Center;
                i.Margin = new Thickness(0, 0, 8, 0);
                DockPanel.SetDock(i, Dock.Left);
                row.Children.Add(i);
            }
            row.Children.Add(new TextBlock { Text = text ?? "", VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            return row;
        }

        // Styles: "VaelaButton", "VaelaAccentButton", "VaelaFlatButton", "VaelaDangerButton".
        // 34 high, 12 px to the sides; with an icon and no text it is a 34 x 34 square.
        public static Button Button(string text, string icon, ButtonKind kind)
        {
            var b = new Button { Content = Content(text, icon, 16), Cursor = Cursors.Hand };
            switch (kind)
            {
                case ButtonKind.Accent: Apply(b, "VaelaAccentButton"); break;
                case ButtonKind.Flat: Apply(b, "VaelaFlatButton"); break;
                case ButtonKind.Danger: Apply(b, "VaelaDangerButton"); break;
                default: Apply(b, "VaelaButton"); break;
            }
            if (string.IsNullOrEmpty(text) && !string.IsNullOrEmpty(icon)) b.Padding = new Thickness(0);
            if (!string.IsNullOrEmpty(text)) AutomationProperties.SetName(b, text);
            return b;
        }

        public static Button Button(string text) { return Button(text, null, ButtonKind.Normal); }

        // A square flat button with only an icon (32 x 32). Style "VaelaIconButton".
        public static Button IconButton(string icon, string tooltip) { return IconButton(icon, tooltip, 16); }

        // The same with another icon size (upstream VButton iconSize); set Width / Height to resize the button.
        public static Button IconButton(string icon, string tooltip, double iconSize)
        {
            var b = new Button { Content = Icons.CreateBound(icon, iconSize), Cursor = Cursors.Hand, ToolTip = string.IsNullOrEmpty(tooltip) ? null : tooltip };
            Apply(b, "VaelaIconButton");
            AutomationProperties.SetName(b, string.IsNullOrEmpty(tooltip) ? (icon ?? "") : tooltip);
            return b;
        }

        // One option of a segmented control (Float / Auto Tiling / Scrollable). Checked = selected:
        // accentSoft fill, accent edge, accent text and icon. Style "VaelaSegment".
        public static ToggleButton Segment(string text, string icon)
        {
            var t = new ToggleButton { Content = Content(text, icon, 16), Cursor = Cursors.Hand };
            Apply(t, "VaelaSegment");
            if (!string.IsNullOrEmpty(text)) AutomationProperties.SetName(t, text);
            t.Checked += delegate { Fade(t, "Active", true); };
            t.Unchecked += delegate { Fade(t, "Active", false); };
            return t;
        }

        // A stand-alone toggle button (upstream VButton with "active"), checked drawn like a selected
        // segment. Style "VaelaToggleButton".
        public static ToggleButton ToggleButton(string text, string icon)
        {
            var t = new ToggleButton { Content = Content(text, icon, 16), Cursor = Cursors.Hand };
            Apply(t, "VaelaToggleButton");
            if (!string.IsNullOrEmpty(text)) AutomationProperties.SetName(t, text);
            t.Checked += delegate { Fade(t, "Active", true); };
            t.Unchecked += delegate { Fade(t, "Active", false); };
            return t;
        }

        // Lays segments out side by side with equal widths in one rounded bar (style "Vaela.SegmentBar").
        public static FrameworkElement SegmentBar(IList<ToggleButton> segments)
        {
            int n = segments != null ? segments.Count : 0;
            var grid = new UniformGrid { Rows = 1, Columns = Math.Max(1, n) };
            for (int i = 0; i < n; i++)
            {
                segments[i].Margin = new Thickness(i == 0 ? 0 : 1.5, 0, i == n - 1 ? 0 : 1.5, 0);
                grid.Children.Add(segments[i]);
            }
            var bar = new Border { Child = grid, SnapsToDevicePixels = true };
            var s = Find("Vaela.SegmentBar");
            if (s != null) bar.Style = s;
            else
            {
                bar.Background = Theme.SurfaceHoverBrush; bar.BorderBrush = Theme.BorderBrush; bar.BorderThickness = new Thickness(1);
                bar.CornerRadius = new CornerRadius(11); bar.Padding = new Thickness(2);
            }
            return bar;
        }

        // A toggle switch: a 36 x 20 pill, accent when on. Style "VaelaSwitch" (a CheckBox template).
        public static CheckBox Switch(bool on)
        {
            var c = new CheckBox { IsChecked = on, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
            Apply(c, "VaelaSwitch");
            c.Checked += delegate { Slide(c, true); };
            c.Unchecked += delegate { Slide(c, false); };
            return c;
        }

        // The transitions between the steady states Styles.xaml draws. Done here rather than with
        // EventTriggers in the templates, which throw when the state changes before the template is
        // applied; nothing animates for a control that is not on screen.
        static T Part<T>(Control c, string name) where T : class
        {
            if (!c.IsLoaded || c.Template == null) return null;
            return c.Template.FindName(name, c) as T;
        }

        static void Fade(Control c, string part, bool show)
        {
            try
            {
                var e = Part<UIElement>(c, part);
                if (e == null) return;
                e.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(show ? 0 : 1, show ? 1 : 0, Theme.Fast) { FillBehavior = FillBehavior.Stop });
            }
            catch (Exception ex) { Log.Error("Animating " + part, ex); }
        }

        // The switch knob slides the 16 px between its ends while the accent track fades in or out.
        static void Slide(CheckBox c, bool on)
        {
            try
            {
                var knob = Part<FrameworkElement>(c, "Knob");
                if (knob == null) return;
                var move = knob.RenderTransform as TranslateTransform;
                if (move == null || move.IsFrozen) knob.RenderTransform = move = new TranslateTransform();
                move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(on ? -16 : 16, 0, Theme.Fast)
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
                });
                Fade(c, "On", on);
                Fade(c, "KnobOn", on);
            }
            catch (Exception ex) { Log.Error("Animating a switch", ex); }
        }

        // A plain check box with a label. Style "VaelaCheckBox".
        public static CheckBox CheckBox(string text, bool on)
        {
            var c = new CheckBox { IsChecked = on, Content = string.IsNullOrEmpty(text) ? null : text, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
            Apply(c, "VaelaCheckBox");
            return c;
        }

        // Style "VaelaSlider". A click on the track jumps to that value.
        public static Slider Slider(double min, double max, double step, double value)
        {
            var s = new Slider { Minimum = min, Maximum = max, SmallChange = step, LargeChange = step, TickFrequency = step,
                                 IsSnapToTickEnabled = true, Value = value, Width = 200, VerticalAlignment = VerticalAlignment.Center };
            Apply(s, "VaelaSlider");
            return s;
        }

        // Style "VaelaCombo" (items get "VaelaComboItem" through the style's ItemContainerStyle).
        // Items: (value, label). SelectedValue / SelectedValuePath = "Tag".
        public static ComboBox Combo(IEnumerable<KeyValuePair<string, string>> items, string selected)
        {
            var c = new ComboBox { SelectedValuePath = "Tag", VerticalAlignment = VerticalAlignment.Center, MinWidth = 180 };
            Apply(c, "VaelaCombo");
            if (items != null)
                foreach (var kv in items) c.Items.Add(new ComboBoxItem { Tag = kv.Key, Content = kv.Value });
            c.SelectedValue = selected;
            return c;
        }

        // Style "VaelaTextBox". The placeholder shows while the box is empty.
        public static TextBox TextBox(string text, string placeholder)
        {
            var t = new TextBox { Text = text ?? "", VerticalContentAlignment = VerticalAlignment.Center };
            Apply(t, "VaelaTextBox");
            if (!string.IsNullOrEmpty(placeholder))
            {
                Placeholder.SetText(t, placeholder);
                AutomationProperties.SetName(t, placeholder);
            }
            return t;
        }

        public static TextBlock Text(string text, TextKind kind)
        {
            var t = new TextBlock { Text = text ?? "", TextWrapping = TextWrapping.Wrap, FontFamily = Theme.Font };
            switch (kind)
            {
                case TextKind.Title: t.FontSize = 20; t.FontWeight = FontWeights.SemiBold; t.Foreground = Theme.TextBrush; t.FontFamily = Theme.DisplayFont; break;
                case TextKind.Heading: t.FontSize = 15; t.FontWeight = FontWeights.SemiBold; t.Foreground = Theme.TextBrush; break;
                case TextKind.Muted: t.FontSize = 12; t.Foreground = Theme.MutedBrush; break;
                case TextKind.Faint: t.FontSize = 11; t.Foreground = Theme.FaintBrush; break;
                case TextKind.Small: t.FontSize = 11; t.Foreground = Theme.MutedBrush; break;
                default: t.FontSize = 13; t.Foreground = Theme.TextBrush; break;
            }
            return t;
        }

        public static TextBlock Text(string text) { return Text(text, TextKind.Body); }

        // A settings section (upstream Main.qml Card): a rounded surface with a 14 px title, an optional
        // 12 px subtitle 2 below it, then the content 12 below. 12 apart from the next card.
        public static Border Card(string title, string subtitle, UIElement content)
        {
            var stack = new StackPanel();
            bool hasTitle = !string.IsNullOrEmpty(title), hasSubtitle = !string.IsNullOrEmpty(subtitle);
            if (hasTitle)
            {
                var t = Text(title, TextKind.Heading);
                t.FontSize = 14;
                stack.Children.Add(t);
            }
            if (hasSubtitle)
            {
                var s = Text(subtitle, TextKind.Muted);
                s.Margin = new Thickness(0, hasTitle ? 2 : 0, 0, 0);
                stack.Children.Add(s);
            }
            if (content != null)
            {
                var host = new ContentControl { Content = content, Margin = new Thickness(0, hasTitle || hasSubtitle ? 12 : 0, 0, 0), IsTabStop = false, Focusable = false };
                stack.Children.Add(host);
            }
            return new Border
            {
                Background = Theme.SurfaceBrush, BorderBrush = Theme.BorderBrush, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.Radius), Padding = new Thickness(16), Child = stack, Margin = new Thickness(0, 0, 0, 12),
                SnapsToDevicePixels = true
            };
        }

        // A label on the left (wrapping) and a control on the right, 12 apart.
        public static FrameworkElement Row(string label, UIElement control)
        {
            var g = new Grid { Margin = new Thickness(0, 3, 0, 3), MinHeight = 32 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var t = Text(label); t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(0, 0, 12, 0);
            g.Children.Add(t);
            if (control != null)
            {
                var fe = control as FrameworkElement;
                if (fe != null && fe.VerticalAlignment == VerticalAlignment.Stretch) fe.VerticalAlignment = VerticalAlignment.Center;
                if (!string.IsNullOrEmpty(label) && string.IsNullOrEmpty(AutomationProperties.GetName(control))) AutomationProperties.SetName(control, label);
                Grid.SetColumn(control, 1);
                g.Children.Add(control);
            }
            return g;
        }

        // A label, a slider and its value ("8 px", 12 px muted, right-aligned in 44) on the right.
        public static FrameworkElement SliderRow(string label, Slider slider, Func<double, string> format)
        {
            var value = Text(FormatValue(format, slider.Value), TextKind.Muted);
            value.MinWidth = 44; value.TextAlignment = TextAlignment.Right; value.VerticalAlignment = VerticalAlignment.Center;
            value.TextWrapping = TextWrapping.NoWrap; value.Margin = new Thickness(12, 0, 0, 0);
            slider.ValueChanged += delegate { value.Text = FormatValue(format, slider.Value); };
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(slider);
            right.Children.Add(value);
            if (!string.IsNullOrEmpty(label)) AutomationProperties.SetName(slider, label);
            return Row(label, right);
        }

        static string FormatValue(Func<double, string> format, double v)
        {
            if (format == null) return v.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture);
            try { return format(v) ?? ""; }
            catch (Exception e) { Log.Error("Slider value text", e); return ""; }
        }

        // A keyboard key cap (upstream KeyCap): 24 high, radius 6, 12 px text.
        public static Border KeyCap(string text)
        {
            var t = new TextBlock
            {
                Text = text ?? "", FontSize = 12, FontFamily = Theme.MonoFont, Foreground = Theme.TextBrush,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
            };
            var cap = new Border { Child = t, VerticalAlignment = VerticalAlignment.Center };
            var s = Find("Vaela.KeyCap");
            if (s != null) cap.Style = s;
            else
            {
                cap.Background = Theme.SurfacePressedBrush; cap.BorderBrush = Theme.BorderBrush; cap.BorderThickness = new Thickness(1);
                cap.CornerRadius = new CornerRadius(6); cap.MinHeight = 24; cap.Padding = new Thickness(8, 0, 8, 0);
            }
            return cap;
        }

        // The floating-panel look of menus and drop-down lists (dark rounded panel over a soft shadow),
        // for a module's own popups. Leave about 8 px around it for the shadow.
        public static FrameworkElement PopupPanel(UIElement content)
        {
            var g = new Grid();
            var shadow = new Border { IsHitTestVisible = false };
            var panel = new Border { Child = content };
            var s1 = Find("Vaela.PopupShadow");
            var s2 = Find("Vaela.PopupBorder");
            if (s1 != null) shadow.Style = s1;
            else { shadow.Background = Theme.PanelBrush; shadow.CornerRadius = new CornerRadius(10); shadow.Effect = Shadow(); }
            if (s2 != null) panel.Style = s2;
            else
            {
                panel.Background = Theme.PanelBrush; panel.BorderBrush = Theme.BorderBrush; panel.BorderThickness = new Thickness(1);
                panel.CornerRadius = new CornerRadius(10); panel.Padding = new Thickness(4);
            }
            g.Children.Add(shadow);
            g.Children.Add(panel);
            return g;
        }

        public static ContextMenu Menu()
        {
            var m = new ContextMenu();
            var s = Find("VaelaContextMenu"); if (s != null) m.Style = s;
            return m;
        }

        public static MenuItem MenuItem(string text, string icon, Action onClick)
        {
            var mi = new MenuItem { Header = text };
            if (!string.IsNullOrEmpty(icon)) mi.Icon = Icons.CreateBound(icon, 16);
            if (onClick != null) mi.Click += delegate { Services.Safe(onClick, "Menu " + text); };
            var s = Find("VaelaMenuItem"); if (s != null) mi.Style = s;
            return mi;
        }

        public static ScrollViewer Scroll(UIElement content)
        {
            var sv = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
            var s = Find("VaelaScrollViewer"); if (s != null) sv.Style = s;
            return sv;
        }

        public static Border Separator()
        {
            return new Border { Height = 1, Background = Theme.BorderBrush, Margin = new Thickness(0, 8, 0, 8), SnapsToDevicePixels = true };
        }

        // Drop shadow for floating panels: soft, a little below (upstream Shadow.qml).
        public static Effect Shadow()
        {
            var e = new DropShadowEffect { Color = Colors.Black, Opacity = 0.5, BlurRadius = 16, ShadowDepth = 3, Direction = 270 };
            e.Freeze();
            return e;
        }

        // A modal question in Vaela's look. Returns true for okText.
        public static bool Confirm(Window owner, string title, string message, string okText)
        {
            return Dialogs.Confirm(owner, title, message, okText);
        }

        // A modal one-line text prompt. Returns the trimmed text, or null if cancelled.
        public static string Prompt(Window owner, string title, string label, string initial)
        {
            return Dialogs.Prompt(owner, title, label, initial);
        }

        // An open-file dialog. filter like "Videos and pictures|*.mp4;*.png|All files|*.*". Null if cancelled.
        public static string PickFile(Window owner, string title, string filter)
        {
            return PickFile(owner, title, filter, null);
        }

        // The same, starting in initialDirectory when it exists. A VaelaWindow owner that closes when it
        // loses focus stays open while the dialog is up. Nothing is picked (null) while the owner is
        // disabled because a question (Confirm, Prompt) is open: the edge panels stay usable then and
        // may ask for a picker, whose closing would give the owner its input back, under the question.
        public static string PickFile(Window owner, string title, string filter, string initialDirectory)
        {
            var vw = owner as VaelaWindow;
            if (vw != null) vw.HoldOpen(true);
            try
            {
                bool owned = owner != null && owner.IsVisible;
                if (owned && !Native.IsWindowEnabled(new WindowInteropHelper(owner).Handle))
                {
                    Log.Info("File dialog: \"" + owner.Title + "\" is disabled until a question is answered");
                    return null;
                }
                var d = new Microsoft.Win32.OpenFileDialog { Title = title ?? "", CheckFileExists = true };
                d.Filter = string.IsNullOrEmpty(filter) ? "All files|*.*" : filter;
                if (!string.IsNullOrEmpty(initialDirectory) && Directory.Exists(initialDirectory)) d.InitialDirectory = initialDirectory;
                var ok = owned ? d.ShowDialog(owner) : d.ShowDialog();
                return ok == true ? d.FileName : null;
            }
            catch (Exception e) { Log.Error("File dialog", e); return null; }
            finally { if (vw != null) vw.HoldOpen(false); }
        }
    }

    // Placeholder text for a TextBox. The VaelaTextBox template shows it while the box is empty; it
    // reads the stock AutomationProperties.HelpText (Styles.xaml can name only stock types), which
    // this property keeps in step, so screen readers announce it too.
    public static class Placeholder
    {
        public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached("Text", typeof(string), typeof(Placeholder), new FrameworkPropertyMetadata("", OnTextChanged));
        public static string GetText(DependencyObject o) { return (string)o.GetValue(TextProperty); }
        public static void SetText(DependencyObject o, string v) { o.SetValue(TextProperty, v); }

        static void OnTextChanged(DependencyObject o, DependencyPropertyChangedEventArgs e)
        {
            try { AutomationProperties.SetHelpText(o, (e.NewValue as string) ?? ""); }
            catch (Exception ex) { Log.Error("Placeholder text", ex); }
        }
    }
}
