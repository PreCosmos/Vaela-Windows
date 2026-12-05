// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Vaela.Panels
{
    // The body of Quick Commands (Main.qml lines 438-484): a search field that filters as you type
    // and selects the first match, and the list of commands (icon, label, the keys that run it, ↵ on
    // the selected row), then the system pages. Up / Down / PageUp / PageDown / Home / End move,
    // Enter or a click runs, the pointer selects what it moves over. Built from data only.
    public sealed class PanelsCommandsView
    {
        public const double RowHeight = 42, RowSpacing = 2;

        public readonly Grid Root;
        public readonly TextBox Search;
        readonly Border searchFrame;
        readonly TextBlock placeholder, empty;
        readonly ScrollViewer scroll;
        readonly StackPanel list;
        readonly PanelsListNav nav = new PanelsListNav();
        readonly List<Row> rows = new List<Row>();
        List<PanelsCommandEntry> all = new List<PanelsCommandEntry>();
        List<PanelsCommandEntry> shown = new List<PanelsCommandEntry>();
        bool focusLook;
        POINT pointerAt;
        bool pointerKnown;

        public event Action<PanelsCommandEntry> RunRequested;

        sealed class Row
        {
            public Border Root, Bar, Icon;
            public TextBlock Enter;
            public bool Hover, Pressed;
        }

        public PanelsCommandsView()
        {
            Root = new Grid();
            PanelsVisuals.Typography(Root);
            Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // The search field: 44 high, radius 12, surface, accent border while focused.
            Search = new TextBox
            {
                Template = BareTextBox(), Background = Theme.TransparentBrush, BorderThickness = new Thickness(0), Padding = new Thickness(0),
                Foreground = Theme.TextBrush, CaretBrush = Theme.TextBrush, SelectionBrush = Theme.AccentBrush, FontSize = 15,
                FontFamily = Theme.Font, VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(Search, "Search commands");
            Search.TextChanged += delegate { Services.Safe(Refilter, "Quick Commands search"); };
            Search.GotKeyboardFocus += delegate { Services.Safe(PaintFrame, "Quick Commands search"); };
            Search.LostKeyboardFocus += delegate { Services.Safe(PaintFrame, "Quick Commands search"); };
            placeholder = PanelsVisuals.Label("Search commands…", 15, Theme.FaintBrush);
            placeholder.Margin = new Thickness(2, 0, 0, 0);
            placeholder.IsHitTestVisible = false;
            var field = new Grid { Margin = new Thickness(10, 0, 0, 0) };
            field.Children.Add(placeholder);
            field.Children.Add(Search);
            var inner = new Grid { Margin = new Thickness(13, 0, 9, 0) };   // 14 and 10 from the edge, inside the border
            inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            inner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var icon = Icons.Create("search", 16, Theme.MutedBrush);
            icon.VerticalAlignment = VerticalAlignment.Center;
            inner.Children.Add(icon);
            Grid.SetColumn(field, 1);
            inner.Children.Add(field);
            searchFrame = new Border
            {
                Height = 44, CornerRadius = new CornerRadius(Theme.Radius), Background = Theme.SurfaceBrush,
                BorderBrush = Theme.BorderBrush, BorderThickness = new Thickness(1), Child = inner, Cursor = Cursors.IBeam
            };
            searchFrame.MouseLeftButtonDown += delegate { Services.Safe(FocusSearch, "Quick Commands search"); };
            Root.Children.Add(searchFrame);

            // The rows take the list's full width; the scroll bar lies over their right edge and
            // shows while the list is pointed at or scrolling (upstream: ScrollBar.vertical).
            list = new StackPanel();
            scroll = Ui.Scroll(list);
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            scroll.ScrollChanged += delegate (object s, ScrollChangedEventArgs e)
            {
                bool moved = e.VerticalChange != 0;
                Services.Safe(delegate
                {
                    SyncBar();
                    if (moved) { scrolledAt = clock.ElapsedMilliseconds; ShowBar(); }
                }, "Quick Commands scroll");
            };
            bar = new ScrollBar
            {
                Orientation = Orientation.Vertical, HorizontalAlignment = HorizontalAlignment.Right, Cursor = Cursors.Arrow,
                Visibility = Visibility.Collapsed, Opacity = 0, SmallChange = RowHeight + RowSpacing, Focusable = false
            };
            bar.Scroll += delegate { Services.Safe(delegate { scroll.ScrollToVerticalOffset(bar.Value); }, "Quick Commands scroll"); };
            barTimer.Tick += delegate { Services.Safe(ShowBar, "Quick Commands scroll bar"); };
            empty = PanelsVisuals.Label("No matching commands", 13, Theme.MutedBrush);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.Visibility = Visibility.Collapsed;
            area = new Grid { Margin = new Thickness(0, 16, 0, 0), Background = Theme.TransparentBrush };
            area.Children.Add(scroll);
            area.Children.Add(bar);
            area.Children.Add(empty);
            area.MouseEnter += delegate { Services.Safe(ShowBar, "Quick Commands scroll bar"); };
            area.MouseLeave += delegate { Services.Safe(ShowBar, "Quick Commands scroll bar"); };
            Grid.SetRow(area, 1);
            Root.Children.Add(area);
        }

        // ---- The overlay scroll bar -----------------------------------------------------------

        static readonly Stopwatch clock = Stopwatch.StartNew();
        readonly Grid area;
        readonly ScrollBar bar;
        readonly DispatcherTimer barTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        long scrolledAt = -10000;
        bool barShown;

        void SyncBar()
        {
            bar.Maximum = Math.Max(0, scroll.ScrollableHeight);
            bar.ViewportSize = scroll.ViewportHeight;
            bar.LargeChange = Math.Max(RowHeight, scroll.ViewportHeight - RowHeight);
            bar.Value = scroll.VerticalOffset;
            bar.Visibility = scroll.ScrollableHeight > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // Fades the bar in while the list is pointed at, being dragged, or scrolled in the last second.
        void ShowBar()
        {
            bool recent = clock.ElapsedMilliseconds - scrolledAt < 1000;
            bool want = scroll.ScrollableHeight > 0 && (area.IsMouseOver || bar.IsMouseCaptureWithin || recent);
            if (recent && !barTimer.IsEnabled) barTimer.Start();
            if (!recent && barTimer.IsEnabled) barTimer.Stop();
            if (want == barShown) return;
            barShown = want;
            bar.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(want ? 1 : 0, want ? Theme.Fast : Theme.Normal));
        }

        // A TextBox with nothing but its text: the field around it draws the frame.
        static ControlTemplate BareTextBox()
        {
            var t = new ControlTemplate(typeof(TextBox));
            var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
            host.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
            host.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
            host.SetValue(UIElement.FocusableProperty, false);
            host.SetValue(Control.PaddingProperty, new Thickness(0));
            host.SetValue(Control.BackgroundProperty, Brushes.Transparent);
            t.VisualTree = host;
            t.Seal();
            return t;
        }

        public IList<PanelsCommandEntry> Shown { get { return shown; } }
        public int Current { get { return nav.Current; } }
        public PanelsCommandEntry CurrentEntry { get { return nav.Current >= 0 && nav.Current < shown.Count ? shown[nav.Current] : null; } }

        // A fresh list and an empty search (upstream clears the search each time it opens).
        public void Load(IEnumerable<PanelsCommandEntry> entries)
        {
            all = (entries ?? Enumerable.Empty<PanelsCommandEntry>()).ToList();
            pointerKnown = Native.GetCursorPos(out pointerAt);
            if (Search.Text.Length > 0) Search.Text = "";   // refilters
            else Refilter();
        }

        // Keeps the search text and the selected entry (the keys changed while open).
        public void Reload(IEnumerable<PanelsCommandEntry> entries)
        {
            var keep = CurrentEntry;
            all = (entries ?? Enumerable.Empty<PanelsCommandEntry>()).ToList();
            Refilter();
            if (keep != null)
            {
                int i = shown.FindIndex(e => e.Label == keep.Label && e.Action == keep.Action && e.IsPage == keep.IsPage);
                if (i >= 0) Select(i, true);
            }
        }

        public void SetQuery(string text) { Search.Text = text ?? ""; }

        // Draws the field as focused (for previews, where nothing has focus).
        public void ShowFocusLook(bool on) { focusLook = on; PaintFrame(); }

        void PaintFrame()
        {
            searchFrame.BorderBrush = focusLook || Search.IsKeyboardFocusWithin ? Theme.AccentBrush : Theme.BorderBrush;
        }

        public void FocusSearch()
        {
            Search.Focus();
            Keyboard.Focus(Search);
            Search.CaretIndex = Search.Text.Length;
        }

        void Refilter()
        {
            placeholder.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            shown = PanelsCommandList.Filter(all, Search.Text);
            list.Children.Clear();
            rows.Clear();
            for (int i = 0; i < shown.Count; i++)
            {
                var r = MakeRow(shown[i], i);
                rows.Add(r);
                list.Children.Add(r.Root);
            }
            nav.Reset(shown.Count);                       // upstream: currentIndex = 0 on every change
            empty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            for (int i = 0; i < rows.Count; i++) Paint(i);
            scroll.ScrollToTop();
        }

        Row MakeRow(PanelsCommandEntry e, int index)
        {
            var r = new Row();
            r.Root = new Border
            {
                Height = RowHeight, CornerRadius = new CornerRadius(Theme.RadiusSmall), Margin = new Thickness(0, 0, 0, RowSpacing),
                Background = Theme.TransparentBrush
            };
            AutomationProperties.SetName(r.Root, e.Label);
            var g = new Grid();
            r.Bar = new Border
            {
                Width = 3, CornerRadius = new CornerRadius(1.5), Background = Theme.AccentBrush, HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(9), Visibility = Visibility.Collapsed
            };
            g.Children.Add(r.Bar);
            var content = new Grid { Margin = new Thickness(18, 0, 14, 0) };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            r.Icon = PanelsVisuals.IconHost(string.IsNullOrEmpty(e.Icon) ? "go-next" : e.Icon, 16, Theme.MutedBrush);
            content.Children.Add(r.Icon);
            var label = PanelsVisuals.Label(e.Label, 14, Theme.TextBrush);
            label.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(label, 1);
            content.Children.Add(label);
            FrameworkElement right = null;
            if (!string.IsNullOrEmpty(e.Keys)) right = PanelsVisuals.KeyCaps(e.Keys);
            else if (!string.IsNullOrEmpty(e.Hint)) right = PanelsVisuals.Label(e.Hint, 12, Theme.FaintBrush);
            if (right != null)
            {
                right.Margin = new Thickness(12, 0, 0, 0);
                Grid.SetColumn(right, 2);
                content.Children.Add(right);
            }
            r.Enter = PanelsVisuals.Label("↵", 14, Theme.MutedBrush);
            r.Enter.Margin = new Thickness(12, 0, 0, 0);
            r.Enter.Visibility = Visibility.Hidden;   // keeps its place so the key caps do not move
            Grid.SetColumn(r.Enter, 3);
            content.Children.Add(r.Enter);
            g.Children.Add(content);
            r.Root.Child = g;

            r.Root.MouseEnter += delegate { r.Hover = true; Services.Safe(delegate { Paint(index); }, "Quick Commands row"); };
            r.Root.MouseLeave += delegate { r.Hover = false; r.Pressed = false; Services.Safe(delegate { Paint(index); }, "Quick Commands row"); };
            // The pointer selects the row it moves over (upstream onEntered), but rows scrolling or
            // refiltering under a resting pointer do not steal the keyboard's selection.
            r.Root.MouseMove += delegate
            {
                Services.Safe(delegate
                {
                    POINT p;
                    if (!Native.GetCursorPos(out p)) return;
                    if (pointerKnown && p.X == pointerAt.X && p.Y == pointerAt.Y) return;
                    pointerAt = p;
                    pointerKnown = true;
                    if (nav.Current != index) Select(index, false);
                }, "Quick Commands row");
            };
            r.Root.MouseLeftButtonDown += delegate (object s, MouseButtonEventArgs ev) { r.Pressed = true; ev.Handled = true; };
            r.Root.MouseLeftButtonUp += delegate (object s, MouseButtonEventArgs ev)
            {
                if (!r.Pressed) return;
                r.Pressed = false;
                ev.Handled = true;
                Services.Safe(delegate { Select(index, false); }, "Quick Commands row");
                Run();
            };
            return r;
        }

        void Paint(int i)
        {
            if (i < 0 || i >= rows.Count) return;
            var r = rows[i];
            bool current = i == nav.Current;
            r.Root.Background = current ? Theme.AccentSoftBrush : r.Hover ? Theme.SurfaceHoverBrush : Theme.TransparentBrush;
            r.Bar.Visibility = current ? Visibility.Visible : Visibility.Collapsed;
            r.Icon.SetValue(TextElement.ForegroundProperty, current ? Theme.AccentBrush : Theme.MutedBrush);
            r.Enter.Visibility = current ? Visibility.Visible : Visibility.Hidden;
        }

        void Select(int index, bool reveal)
        {
            int old = nav.Current;
            nav.Select(index);
            if (old == nav.Current) return;
            Paint(old);
            Paint(nav.Current);
            if (reveal && nav.Current >= 0 && nav.Current < rows.Count) rows[nav.Current].Root.BringIntoView();
        }

        int PageSize()
        {
            double h = scroll.ViewportHeight;
            return h > 0 ? Math.Max(1, (int)Math.Floor((h + RowSpacing) / (RowHeight + RowSpacing))) : 8;
        }

        // Keys for the list; returns whether the key was used (the search field gets the rest).
        public bool HandleKey(Key key, ModifierKeys modifiers)
        {
            PanelsNavKey k;
            switch (key)
            {
                case Key.Up: k = PanelsNavKey.Up; break;
                case Key.Down: k = PanelsNavKey.Down; break;
                case Key.PageUp: k = PanelsNavKey.PageUp; break;
                case Key.PageDown: k = PanelsNavKey.PageDown; break;
                case Key.Home:
                    if ((modifiers & ModifierKeys.Shift) != 0) return false;   // Shift+Home selects text
                    k = PanelsNavKey.Home; break;
                case Key.End:
                    if ((modifiers & ModifierKeys.Shift) != 0) return false;
                    k = PanelsNavKey.End; break;
                case Key.Enter: Run(); return true;
                case Key.Tab: return true;   // focus stays in the search field
                default: return false;
            }
            int old = nav.Current;
            if (nav.Move(k, PageSize()))
            {
                Paint(old);
                Paint(nav.Current);
                rows[nav.Current].Root.BringIntoView();
            }
            return true;
        }

        void Run()
        {
            var e = CurrentEntry;
            if (e == null) return;
            var h = RunRequested;
            if (h != null) Services.Safe(delegate { h(e); }, "Quick Commands");
        }
    }

    // The Quick Commands window: Vaela's panel look (upstream overlay view "commands": 600x520 less
    // its 12 px margins), focused, closed by Esc, by losing focus and after running a command.
    sealed class PanelsQuickCommandsWindow : VaelaWindow
    {
        static readonly Stopwatch clock = Stopwatch.StartNew();
        public readonly PanelsCommandsView View;
        long shownAt;

        public PanelsQuickCommandsWindow()
            : base("Quick Commands", "Type to filter · ↑ ↓ to choose · Enter to run", "search")
        {
            DesiredWidth = 576;
            DesiredHeight = 496;
            HideOnClose = true;
            CloseOnDeactivate = false;   // handled below, with upstream's grace period
            View = new PanelsCommandsView();
            Body = View.Root;
            PreviewKeyDown += delegate (object s, KeyEventArgs e)
            {
                try { if (!e.Handled && View.HandleKey(e.Key, Keyboard.Modifiers)) e.Handled = true; }
                catch (Exception ex) { Log.Error("Quick Commands key", ex); }
            };
            Activated += delegate { Services.Safe(View.FocusSearch, "Quick Commands focus"); };
            Deactivated += delegate { Services.Safe(CheckDeactivated, "Quick Commands deactivated"); };
        }

        public void MarkShown() { shownAt = clock.ElapsedMilliseconds; }

        // Upstream hides the overlay when it loses focus, except within 400 ms of being shown (a view
        // that hides and reshows the overlay loses focus just after). Here such an early loss is
        // checked again once the 400 ms are over.
        void CheckDeactivated()
        {
            if (!IsVisible) return;
            long age = clock.ElapsedMilliseconds - shownAt;
            if (age >= 400) { Dismiss(); return; }
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400 - age) };
            t.Tick += delegate
            {
                t.Stop();
                Services.Safe(delegate { if (IsVisible && !IsActive) Dismiss(); }, "Quick Commands deactivated");
            };
            t.Start();
        }
    }

    // IQuickCommands: one window, reused; opens on Monitors.HomeMonitor() or on the monitor whose
    // layout switch asked. UI thread.
    sealed class PanelsQuickCommands : IQuickCommands
    {
        PanelsQuickCommandsWindow window;

        public bool IsOpen { get { return window != null && window.IsVisible; } }

        public void Show() { ShowOn(null); }

        public void ShowOn(MonitorInfo monitor)
        {
            try
            {
                var m = monitor ?? Monitors.HomeMonitor() ?? Monitors.Primary;
                if (window == null)
                {
                    window = new PanelsQuickCommandsWindow();
                    window.View.RunRequested += Run;
                }
                window.View.Load(PanelsCommandList.Build());
                window.MarkShown();
                window.ShowOn(m);
                window.View.FocusSearch();
                var w = window;
                w.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate
                {
                    Services.Safe(delegate { if (w.IsVisible) w.View.FocusSearch(); }, "Quick Commands focus");
                }));
            }
            catch (Exception e) { Log.Error("Opening Quick Commands", e); }
        }

        public void Hide()
        {
            try { if (window != null && window.IsVisible) window.Hide(); }
            catch (Exception e) { Log.Error("Hiding Quick Commands", e); }
        }

        // The shortcuts changed while the list is open: show the new keys.
        public void RefreshKeys()
        {
            if (IsOpen) Services.Safe(delegate { window.View.Reload(PanelsCommandList.Build()); }, "Quick Commands keys");
        }

        // Upstream run(): hide, then run, so the command acts on the app the user was in (the window
        // manager resolves the last active app window). Quick Commands itself reopens where it was.
        void Run(PanelsCommandEntry e)
        {
            var where = window != null ? window.ShownOn : null;
            Hide();
            Services.OnUi(delegate
            {
                if (e.IsPage) { Log.Info("Quick Commands: " + e.Page.Target); Launcher.OpenSystemPage(e.Page); }
                else if (e.Action == "commands") ShowOn(where);   // upstream reopen(): on the same monitor
                else Actions.Run(e.Action, IntPtr.Zero);
            });
        }

        public void Close()
        {
            try
            {
                if (window == null) return;
                window.HideOnClose = false;
                window.Close();
                window = null;
            }
            catch (Exception e) { Log.Error("Closing Quick Commands", e); }
        }
    }
}
