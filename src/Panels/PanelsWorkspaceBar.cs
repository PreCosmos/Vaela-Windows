// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Vaela.Panels
{
    // The workspace bar's content (Main.qml tabsWindow): a coral handle while collapsed; open, a
    // panel listing the workspaces as tabs, "New workspace", and per tab a ⋮ menu and a rename
    // prompt. Built from data only (no services or Win32), so the previews show what the window shows.
    public sealed class PanelsBarView
    {
        public readonly Grid Root;
        readonly Border handle;
        readonly Grid panelHost;
        readonly TranslateTransform slide = new TranslateTransform();
        readonly TextBlock countText;
        readonly StackPanel tabList;
        readonly Grid menuLayer, renameLayer;
        readonly Canvas menuCanvas;
        readonly List<Tab> tabs = new List<Tab>();
        IList<WorkspaceInfo> workspaces = new List<WorkspaceInfo>();
        double areaWidth = PanelsGeometry.BarWidth, areaHeight = PanelsGeometry.BarHeight(1080, 3);
        bool open;
        string menuFor, renameFor;
        TextBox renameBox;

        public event Action<string> SwitchRequested;            // workspace id
        public event Action AddRequested;
        public event Action<string, string> RenameRequested;   // workspace id, new name
        public event Action<string> BackgroundRequested;
        public event Action<string> RemoveBackgroundRequested;
        public event Action<string> RemoveRequested;
        public event Action RenameStarted;                       // the window must take focus now
        public event Action RenameEnded;                         // ...and may give it back

        public bool IsOpen { get { return open; } }
        public bool MenuOpen { get { return menuFor != null; } }
        public bool Renaming { get { return renameFor != null; } }
        public bool Holding { get { return MenuOpen || Renaming; } }   // keeps the bar open
        public string MenuWorkspace { get { return menuFor; } }
        public FrameworkElement HandleElement { get { return handle; } }   // for the self-tests
        public FrameworkElement PanelElement { get { return panelHost; } }

        sealed class Tab
        {
            public string Id;
            public bool Current, Hover, Pressed;
            public Border Root, Circle, ModeIcon;
            public SolidColorBrush Fill;
            public TextBlock Number, Name, Detail;
            public ToolTip Tip;
            public Button More;
        }

        public PanelsBarView()
        {
            Root = new Grid { Background = null };
            PanelsVisuals.Typography(Root);

            handle = PanelsVisuals.Handle(PanelsGeometry.BarHandleWidth, PanelsGeometry.BarHandleHeight);
            handle.HorizontalAlignment = HorizontalAlignment.Right;
            handle.VerticalAlignment = VerticalAlignment.Center;
            handle.Margin = new Thickness(0, 0, PanelsGeometry.BarHandleInset, 0);
            Root.Children.Add(handle);

            panelHost = new Grid
            {
                Margin = new Thickness(PanelsGeometry.BarInsetLeft, PanelsGeometry.BarInsetTop, PanelsGeometry.BarInsetRight, PanelsGeometry.BarInsetBottom),
                RenderTransform = slide, Visibility = Visibility.Hidden
            };
            slide.X = PanelsGeometry.BarWidth;
            panelHost.Children.Add(PanelsVisuals.OutlineShadow(Theme.RadiusLarge));

            var body = new Grid { Margin = new Thickness(10) };
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new Grid { Margin = new Thickness(4, 0, 0, 0) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var title = PanelsVisuals.Label("Workspaces", 15, Theme.TextBrush);
            title.FontWeight = FontWeights.SemiBold;
            header.Children.Add(title);
            countText = PanelsVisuals.Label("0", 12, Theme.FaintBrush);
            Grid.SetColumn(countText, 1);
            header.Children.Add(countText);
            body.Children.Add(header);

            // Many workspaces scroll with the wheel; upstream's list shows no scroll bar.
            tabList = new StackPanel();
            var scroll = Ui.Scroll(tabList);
            scroll.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            scroll.Margin = new Thickness(0, 8, 0, 8);
            Grid.SetRow(scroll, 1);
            body.Children.Add(scroll);

            var add = Ui.Button("New workspace", "list-add", ButtonKind.Flat);
            add.HorizontalAlignment = HorizontalAlignment.Stretch;
            add.Height = 34;
            add.Focusable = false;
            add.Click += delegate { Raise(AddRequested); };
            Grid.SetRow(add, 2);
            body.Children.Add(add);

            panelHost.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(Theme.RadiusLarge), Background = Theme.PanelBrush, BorderBrush = Theme.BorderBrush,
                BorderThickness = new Thickness(1), Child = body
            });

            // The menu: a click anywhere else on the panel closes it (and does nothing else).
            menuLayer = new Grid { Visibility = Visibility.Collapsed };
            var catcher = new Border { Background = Theme.TransparentBrush, CornerRadius = new CornerRadius(Theme.RadiusLarge) };
            catcher.MouseDown += delegate (object s, MouseButtonEventArgs e) { e.Handled = true; Services.Safe(CloseMenu, "Workspace menu"); };
            menuLayer.Children.Add(catcher);
            menuCanvas = new Canvas();
            menuLayer.Children.Add(menuCanvas);
            panelHost.Children.Add(menuLayer);

            // The rename prompt (upstream: a modal Dialog centred in the bar).
            renameLayer = new Grid { Visibility = Visibility.Collapsed };
            panelHost.Children.Add(renameLayer);

            Root.Children.Add(panelHost);
        }

        // The window's size in DIPs (for placing the menu before layout has run).
        public void SetSize(double widthDip, double heightDip)
        {
            if (widthDip > 0) areaWidth = widthDip;
            if (heightDip > 0) areaHeight = heightDip;
        }

        Size PanelArea()
        {
            double w = panelHost.ActualWidth > 0 ? panelHost.ActualWidth : areaWidth - PanelsGeometry.BarInsetLeft - PanelsGeometry.BarInsetRight;
            double h = panelHost.ActualHeight > 0 ? panelHost.ActualHeight : areaHeight - PanelsGeometry.BarInsetTop - PanelsGeometry.BarInsetBottom;
            return new Size(Math.Max(0, w), Math.Max(0, h));
        }

        // ---- Content -------------------------------------------------------------------------

        public void Update(IList<WorkspaceInfo> list)
        {
            workspaces = list ?? new List<WorkspaceInfo>();
            countText.Text = workspaces.Count.ToString(CultureInfo.InvariantCulture);
            if (tabs.Count != workspaces.Count)
            {
                tabList.Children.Clear();
                tabs.Clear();
                for (int i = 0; i < workspaces.Count; i++)
                {
                    var t = MakeTab();
                    tabs.Add(t);
                    tabList.Children.Add(t.Root);
                }
            }
            for (int i = 0; i < tabs.Count; i++)
            {
                tabs[i].Root.Margin = new Thickness(0, 0, 0, i == tabs.Count - 1 ? 0 : 6);
                Apply(tabs[i], workspaces[i], i);
            }
            if (menuFor != null && Find(menuFor) == null) CloseMenu();
            if (renameFor != null && Find(renameFor) == null) EndRename(false);
        }

        WorkspaceInfo Find(string id)
        {
            return workspaces.FirstOrDefault(w => w != null && w.Id == id);
        }

        Tab MakeTab()
        {
            var t = new Tab { Fill = new SolidColorBrush(Theme.Surface) };
            t.Root = new Border { Height = 60, CornerRadius = new CornerRadius(Theme.Radius), Background = t.Fill, BorderBrush = t.Fill, BorderThickness = new Thickness(1) };
            var row = new Grid { Margin = new Thickness(9, 0, 3, 0) };   // 10 and 4 from the tab's edge, inside its 1 DIP border
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            t.Number = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            t.Circle = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), VerticalAlignment = VerticalAlignment.Center, Child = t.Number };
            row.Children.Add(t.Circle);

            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
            t.Name = PanelsVisuals.Label("", 13, Theme.TextBrush);
            texts.Children.Add(t.Name);
            var detail = new Grid { Margin = new Thickness(0, 3, 0, 0) };
            detail.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            detail.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            t.ModeIcon = new Border { Width = 12, Height = 12, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
            detail.Children.Add(t.ModeIcon);
            t.Detail = PanelsVisuals.Label("", 11, Theme.MutedBrush);
            Grid.SetColumn(t.Detail, 1);
            detail.Children.Add(t.Detail);
            texts.Children.Add(detail);
            Grid.SetColumn(texts, 1);
            row.Children.Add(texts);

            t.More = Ui.IconButton("more", null);
            t.More.Width = 28; t.More.Height = 28; t.More.MinHeight = 0; t.More.MinWidth = 0;
            t.More.VerticalAlignment = VerticalAlignment.Center;
            t.More.Focusable = false;
            AutomationProperties.SetName(t.More, "Workspace options");
            t.More.Click += delegate
            {
                Services.Safe(delegate
                {
                    if (t.Id == null) return;
                    if (menuFor == t.Id) { CloseMenu(); return; }
                    ShowMenu(t.Id, Mouse.GetPosition(panelHost));
                }, "Workspace menu");
            };
            Grid.SetColumn(t.More, 2);
            row.Children.Add(t.More);
            t.Root.Child = row;

            // Hovering a tab lists its windows (upstream ToolTip, 600 ms); it opens to the left, away
            // from the screen edge.
            t.Tip = new ToolTip { Placement = PlacementMode.Left, HorizontalOffset = -6 };
            t.Root.ToolTip = t.Tip;
            ToolTipService.SetInitialShowDelay(t.Root, 600);
            ToolTipService.SetShowDuration(t.Root, 60000);
            ToolTipService.SetPlacement(t.Root, PlacementMode.Left);

            t.Root.MouseEnter += delegate { t.Hover = true; Services.Safe(delegate { Paint(t, true); }, "Workspace tab"); };
            t.Root.MouseLeave += delegate { t.Hover = false; t.Pressed = false; Services.Safe(delegate { Paint(t, true); }, "Workspace tab"); };
            t.Root.MouseLeftButtonDown += delegate { t.Pressed = true; };
            t.Root.MouseLeftButtonUp += delegate
            {
                if (!t.Pressed) return;
                t.Pressed = false;
                if (t.Id != null) Raise(SwitchRequested, t.Id);
            };
            return t;
        }

        void Apply(Tab t, WorkspaceInfo w, int position)
        {
            t.Id = w.Id;
            t.Current = w.Current;
            t.Number.Text = PanelsText.Number(position);
            t.Number.Foreground = w.Current ? Theme.WhiteBrush : Theme.MutedBrush;
            t.Circle.Background = w.Current ? Theme.AccentBrush : Theme.SurfacePressedBrush;
            t.Name.Text = w.Name ?? "";
            t.Name.FontWeight = w.Current ? FontWeights.SemiBold : FontWeights.Normal;
            t.Detail.Text = PanelsText.TabDetail(w.Layout, w.WindowCount);
            t.ModeIcon.Child = Icons.Create(Layouts.Icon(w.Layout), 12, Theme.MutedBrush);
            var tip = PanelsText.TabTooltip(w.WindowTitles);
            if (!Equals(t.Tip.Content, tip)) t.Tip.Content = tip;
            AutomationProperties.SetName(t.Root, (w.Name ?? "") + ", " + t.Detail.Text);
            Paint(t, false);
        }

        // upstream: current ? accentSoft : hovered ? surfaceHover : surface, a 1 DIP accent border on
        // the current tab, colour changes over Theme.Fast.
        static void Paint(Tab t, bool animate)
        {
            var target = t.Current ? Theme.AccentSoft : t.Hover ? Theme.SurfaceHover : Theme.Surface;
            t.Root.BorderBrush = t.Current ? (Brush)Theme.AccentBrush : t.Fill;
            if (animate) t.Fill.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(target, Theme.Fast));
            else { t.Fill.BeginAnimation(SolidColorBrush.ColorProperty, null); t.Fill.Color = target; }
        }

        // ---- Open and collapsed ---------------------------------------------------------------

        // Slides the panel in from the right edge (Theme.Normal), or out and shows the handle again.
        public void SetOpen(bool value, bool animate)
        {
            open = value;
            if (value)
            {
                handle.Visibility = Visibility.Hidden;
                panelHost.Visibility = Visibility.Visible;
            }
            else
            {
                CloseMenu();
            }
            double to = value ? 0 : PanelsGeometry.BarWidth;
            if (!animate)
            {
                slide.BeginAnimation(TranslateTransform.XProperty, null);
                slide.X = to;
                if (!value) Collapsed();
                return;
            }
            var a = new DoubleAnimation(to, Theme.Normal)
            {
                EasingFunction = new CubicEase { EasingMode = value ? EasingMode.EaseOut : EasingMode.EaseIn }
            };
            if (!value) a.Completed += delegate { Services.Safe(delegate { if (!open) Collapsed(); }, "Workspace bar"); };
            slide.BeginAnimation(TranslateTransform.XProperty, a);
        }

        void Collapsed()
        {
            panelHost.Visibility = Visibility.Hidden;
            handle.Visibility = Visibility.Visible;
        }

        // ---- The ⋮ menu -----------------------------------------------------------------------

        // Opens a tab's menu with its top-left corner at a point on the panel (upstream: at the pointer).
        public void ShowMenu(string workspaceId, Point atOnPanel)
        {
            CloseMenu();
            var w = Find(workspaceId);
            if (w == null) return;
            string id = w.Id;
            var items = new List<PanelsMenuItem>
            {
                new PanelsMenuItem("Rename…", true, delegate { BeginRename(id); }),
                new PanelsMenuItem("Background…", true, delegate { Raise(BackgroundRequested, id); })
            };
            if (!string.IsNullOrEmpty(w.Background))
                items.Add(new PanelsMenuItem("Remove background", true, delegate { Raise(RemoveBackgroundRequested, id); }));
            items.Add(new PanelsMenuItem("Remove workspace", workspaces.Count > 1, delegate { Raise(RemoveRequested, id); }));
            var menu = PanelsMenu.Build(items, CloseMenu);
            menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var at = PanelsGeometry.MenuOrigin(atOnPanel, menu.DesiredSize, PanelArea(), 4);
            Canvas.SetLeft(menu, Math.Round(at.X));
            Canvas.SetTop(menu, Math.Round(at.Y));
            menuCanvas.Children.Add(menu);
            menuLayer.Visibility = Visibility.Visible;
            menuFor = id;
        }

        // The point on the panel just below a tab's ⋮ button (for previews and keyboard-less callers).
        public Point MenuAnchor(string workspaceId)
        {
            int i = tabs.FindIndex(t => t.Id == workspaceId);
            if (i < 0) return new Point(0, 0);
            try
            {
                if (tabs[i].More.IsArrangeValid && tabs[i].More.ActualWidth > 0)
                {
                    var p = tabs[i].More.TranslatePoint(new Point(tabs[i].More.ActualWidth / 2, tabs[i].More.ActualHeight / 2), panelHost);
                    return p;
                }
            }
            catch (InvalidOperationException) { }
            // Before layout: the panel's inner margin, the header, then 66 per tab.
            double y = 10 + 20 + 8 + i * 66 + 30;
            return new Point(PanelArea().Width - 10 - 4 - 14, y);
        }

        public void CloseMenu()
        {
            if (menuFor == null) return;
            menuFor = null;
            menuCanvas.Children.Clear();
            menuLayer.Visibility = Visibility.Collapsed;
        }

        // ---- Rename ---------------------------------------------------------------------------

        public void BeginRename(string workspaceId)
        {
            CloseMenu();
            if (renameFor != null) EndRename(false);
            var w = Find(workspaceId);
            if (w == null) return;
            renameFor = w.Id;
            renameBox = Ui.TextBox(w.Name ?? "", "Workspace name");
            renameBox.MaxLength = 80;
            renameBox.Margin = new Thickness(0, 10, 0, 0);
            renameBox.KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.Key == Key.Enter) { e.Handled = true; Services.Safe(delegate { EndRename(true); }, "Rename"); }
                else if (e.Key == Key.Escape) { e.Handled = true; Services.Safe(delegate { EndRename(false); }, "Rename"); }
            };
            var title = PanelsVisuals.Label("Rename workspace", 15, Theme.TextBrush);
            title.FontWeight = FontWeights.SemiBold;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            var cancel = Ui.Button("Cancel", null, ButtonKind.Flat);
            var ok = Ui.Button("OK", null, ButtonKind.Accent);
            ok.Margin = new Thickness(8, 0, 0, 0);
            cancel.Click += delegate { Services.Safe(delegate { EndRename(false); }, "Rename"); };
            ok.Click += delegate { Services.Safe(delegate { EndRename(true); }, "Rename"); };
            buttons.Children.Add(cancel);
            buttons.Children.Add(ok);
            var stack = new StackPanel();
            stack.Children.Add(title);
            stack.Children.Add(renameBox);
            stack.Children.Add(buttons);
            var card = new Grid { Width = 220, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            card.Children.Add(PanelsVisuals.OutlineShadow(Theme.Radius));
            card.Children.Add(new Border
            {
                Background = Theme.PanelBrush, BorderBrush = Theme.BorderBrush, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.Radius), Padding = new Thickness(14), Child = stack
            });
            renameLayer.Children.Clear();
            var dim = new Border { CornerRadius = new CornerRadius(Theme.RadiusLarge), Background = Theme.Freeze(Color.FromArgb(0x8c, 0, 0, 0)) };
            dim.MouseDown += delegate (object s, MouseButtonEventArgs e) { e.Handled = true; };
            renameLayer.Children.Add(dim);
            renameLayer.Children.Add(card);
            renameLayer.Visibility = Visibility.Visible;
            Raise(RenameStarted);
        }

        public void FocusRename()
        {
            var box = renameBox;
            if (box == null) return;
            box.Focus();
            Keyboard.Focus(box);
            box.SelectAll();
        }

        // accept: rename to the text typed (ignored when blank, as upstream).
        public void EndRename(bool accept)
        {
            if (renameFor == null) return;
            string id = renameFor, text = renameBox != null ? (renameBox.Text ?? "").Trim() : "";
            renameFor = null;
            renameBox = null;
            renameLayer.Children.Clear();
            renameLayer.Visibility = Visibility.Collapsed;
            if (accept && text.Length > 0) Raise(RenameRequested, id, text);
            Raise(RenameEnded);
        }

        // ---- Events ---------------------------------------------------------------------------

        static void Raise(Action a) { if (a != null) Services.Safe(a, "Workspace bar"); }
        static void Raise(Action<string> a, string id) { if (a != null) Services.Safe(delegate { a(id); }, "Workspace bar"); }
        static void Raise(Action<string, string> a, string id, string text) { if (a != null) Services.Safe(delegate { a(id, text); }, "Workspace bar"); }
    }

    // One workspace bar window on one monitor: places the view at the right edge, reveals it when
    // the pointer rests against the edge (polled: an always-there strip would block clicks on a
    // maximized window's scrollbar), and connects it to the window manager. Never takes focus,
    // except while a workspace is being renamed. Only Close() closes the window (KeepOpen): a
    // WM_CLOSE from another program would otherwise take the bar away for good. UI thread.
    sealed class PanelsWorkspaceBar
    {
        public readonly MonitorInfo Monitor;
        readonly OverlayWindow window;
        readonly PanelsBarView view;
        readonly PanelsEdgeTrigger trigger = new PanelsEdgeTrigger(150, 250);   // upstream collapse Timer: 250 ms
        readonly List<RECT> others;
        RECT rect, keep, zone, panel;
        int count = -1;
        bool shown, buttonWas;
        IntPtr focusBefore;

        public PanelsWorkspaceBar(MonitorInfo monitor, IEnumerable<MonitorInfo> all)
        {
            Monitor = monitor;
            others = all.Where(m => m != null && m.Handle != monitor.Handle).Select(m => m.Bounds).ToList();
            view = new PanelsBarView();
            window = new OverlayWindow { Monitor = monitor, Title = "Vaela workspace bar", Content = view.Root, KeepOpen = true };
            window.ClickThrough = true;
            window.Deactivated += delegate { Services.Safe(delegate { if (view.Renaming) view.EndRename(false); }, "Workspace bar deactivated"); };

            view.SwitchRequested += delegate (string id) { int i = IndexOf(id); if (i >= 0) Services.Wm.SwitchTo(i); };
            view.AddRequested += delegate { Services.Wm.Add("Workspace"); };
            view.RenameRequested += delegate (string id, string name) { int i = IndexOf(id); if (i >= 0) Services.Wm.Rename(i, name); };
            view.BackgroundRequested += delegate (string id) { int i = IndexOf(id); if (i >= 0) Services.Settings.ChooseBackground(i); };
            view.RemoveBackgroundRequested += delegate (string id) { Config.SetBackground(id, ""); };
            view.RemoveRequested += delegate (string id) { int i = IndexOf(id); if (i >= 0) Services.Wm.Remove(i); };
            view.RenameStarted += TakeFocus;
            view.RenameEnded += GiveBackFocus;
            Place(3);
        }

        public bool IsActive { get { return shown && trigger.State != PanelsEdgeState.Collapsed; } }
        public bool Near(POINT p) { return shown && PanelsGeometry.Near(zone, p.X, p.Y, 80); }

        static int IndexOf(string id)
        {
            var w = Services.Wm.Workspaces.FirstOrDefault(x => x != null && x.Id == id);
            return w != null ? w.Index : -1;
        }

        public void Refresh(IList<WorkspaceInfo> list)
        {
            view.Update(list);
            if (list.Count != count) Place(list.Count);
        }

        void Place(int n)
        {
            count = n;
            rect = PanelsGeometry.BarRect(Monitor.Bounds, Monitor.WorkArea, Monitor.Scale, n);
            keep = PanelsGeometry.BarKeepRect(Monitor.Bounds, rect);
            zone = PanelsGeometry.EdgeZone(Monitor.Bounds, rect, PanelsGeometry.ZoneWidth(Monitor.Bounds, rect, others, Monitor.Scale));
            panel = PanelsGeometry.BarPanelRect(rect, Monitor.Scale);
            view.SetSize(rect.Width / Monitor.Scale, rect.Height / Monitor.Scale);
            if (shown) window.ShowAt(rect);
        }

        public void SetVisible(bool visible)
        {
            if (visible == shown) return;
            if (visible)
            {
                window.ClickThrough = true;
                window.ShowAt(rect);
                shown = true;   // only once it shows: a failure is tried again next time
                return;
            }
            shown = false;
            trigger.Reset();
            view.CloseMenu();
            view.EndRename(false);
            view.SetOpen(false, false);
            window.ClickThrough = true;
            window.Hide();
        }

        // One pointer sample (physical pixels). button: a mouse button is held; escape: Esc is down.
        public void Tick(long now, POINT p, bool button, bool escape)
        {
            if (!shown) return;
            bool pressed = button && !buttonWas;
            buttonWas = button;
            // The menu has no focus of its own: a press outside the panel or Esc closes it. (A press
            // on the panel is handled by the view.) The press itself still reaches its window.
            if (view.MenuOpen && (escape || (pressed && !panel.Contains(p)))) view.CloseMenu();
            if (trigger.Update(now, zone.Contains(p), keep.Contains(p), button, view.Holding)) Apply();
        }

        void Apply()
        {
            bool open = trigger.IsOpen;
            window.ClickThrough = !open;
            if (open) window.ShowAt(rect);   // back above any other always-on-top window
            view.SetOpen(open, true);
        }

        // Renaming needs the keyboard: the bar takes focus until the prompt closes.
        void TakeFocus()
        {
            focusBefore = Native.GetForegroundWindow();
            window.NoActivate = false;
            var h = window.Handle;
            WindowUtil.Activate(h);
            window.Activate();
            view.FocusRename();
            var d = window.Dispatcher;
            if (d != null) d.BeginInvoke(DispatcherPriority.Input, new Action(delegate { Services.Safe(view.FocusRename, "Rename focus"); }));
        }

        void GiveBackFocus()
        {
            window.NoActivate = true;
            var before = focusBefore;
            focusBefore = IntPtr.Zero;
            var h = window.Handle;
            if (before != IntPtr.Zero && before != h && Native.IsWindow(before) && Native.GetForegroundWindow() == h)
                WindowUtil.Activate(before);
        }

        public void Close()
        {
            try
            {
                view.CloseMenu();
                view.EndRename(false);
                window.KeepOpen = false;
                window.Close();
            }
            catch (Exception e) { Log.Error("Closing the workspace bar", e); }
        }
    }
}
