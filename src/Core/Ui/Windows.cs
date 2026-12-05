// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Vaela
{
    // A Vaela panel window (Settings, Quick Commands, editors, dialogs): dark rounded panel with a
    // header (icon tile, title, subtitle, close button) and a body (upstream Main.qml's overlay card).
    // Positioned in physical pixels on a chosen monitor, sized in DIPs times that monitor's scale.
    // Esc and the close button dismiss it; dragging the header moves it.
    public class VaelaWindow : Window
    {
        const double ShadowMargin = 16;
        const long DeactivateGraceMs = 400;   // upstream: focus lost this soon after showing is ignored
        static readonly Stopwatch clock = Stopwatch.StartNew();
        readonly ContentControl bodyHost;
        readonly TextBlock titleText, subtitleText;
        readonly Border frame;
        readonly WindowPlacer placer;
        long shownAt = -DeactivateGraceMs;
        int holdOpen;
        bool dismissing;

        public double DesiredWidth { get; set; }    // the panel's size in DIPs (the shadow margin is extra)
        public double DesiredHeight { get; set; }
        public bool HideOnClose { get; set; }       // Esc and the close button hide instead of closing
        public bool CloseOnDeactivate { get; set; } // dismissed when it loses focus (Quick Commands)
        public MonitorInfo ShownOn { get; private set; }
        // Raised when the window is dismissed: Esc, the close button, Dismiss(), Alt+F4, losing focus
        // with CloseOnDeactivate, or a Close() from elsewhere (not while Vaela shuts down).
        public event Action Dismissed;

        public VaelaWindow(string title, string subtitle, string icon)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = true;
            Title = title;
            FontFamily = Theme.Font;
            FontSize = Theme.FontSize;
            Foreground = Theme.TextBrush;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            // The window itself takes keyboard focus when nothing inside has it, so Esc always works.
            Focusable = true;
            IsTabStop = false;
            FocusVisualStyle = null;
            DesiredWidth = 680; DesiredHeight = 660;
            placer = new WindowPlacer(this);

            // Header: 38 px tile, title (20) over subtitle (12), close button; 12 apart.
            var header = new Grid { Background = Brushes.Transparent };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.Children.Add(Tile(icon));
            var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titleText = Ui.Text(title, TextKind.Title);
            titleText.TextWrapping = TextWrapping.NoWrap;
            titleText.TextTrimming = TextTrimming.CharacterEllipsis;
            subtitleText = Ui.Text(subtitle, TextKind.Muted);
            subtitleText.TextWrapping = TextWrapping.NoWrap;
            subtitleText.TextTrimming = TextTrimming.CharacterEllipsis;
            subtitleText.Margin = new Thickness(0, 1, 0, 0);
            if (string.IsNullOrEmpty(subtitle)) subtitleText.Visibility = Visibility.Collapsed;
            titles.Children.Add(titleText);
            titles.Children.Add(subtitleText);
            Grid.SetColumn(titles, 1);
            header.Children.Add(titles);
            var close = Ui.IconButton("window-close", "Close");
            close.Width = 32; close.Height = 32;
            close.VerticalAlignment = VerticalAlignment.Center;
            close.Margin = new Thickness(12, 0, 0, 0);
            close.Click += delegate { Services.Safe(Dismiss, "Closing " + Title); };
            Grid.SetColumn(close, 2);
            header.Children.Add(close);
            header.MouseLeftButtonDown += delegate (object s, MouseButtonEventArgs e)
            {
                if (e.ButtonState != MouseButtonState.Pressed || e.ClickCount > 1) return;
                try { DragMove(); }
                catch (InvalidOperationException) { }
                catch (Exception ex) { Log.Error("Moving " + Title, ex); }
            };

            bodyHost = new ContentControl { Margin = new Thickness(0, 16, 0, 0), IsTabStop = false, Focusable = false };
            var layout = new Grid { Margin = new Thickness(22) };
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            layout.Children.Add(header);
            Grid.SetRow(bodyHost, 1);
            layout.Children.Add(bodyHost);

            frame = new Border
            {
                Background = Theme.PanelBrush, BorderBrush = Theme.BorderBrush, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.RadiusLarge), Child = layout, SnapsToDevicePixels = true
            };
            // The shadow is its own element, so changing the body never re-renders the blur, and it is
            // cut away under the panel, which keeps the panel's slight translucency.
            var shadow = new Border { Background = Theme.PanelBrush, CornerRadius = new CornerRadius(Theme.RadiusLarge), Effect = Ui.Shadow() };
            var shadowHost = new Grid { IsHitTestVisible = false };
            shadowHost.Children.Add(shadow);
            shadowHost.SizeChanged += delegate (object s, SizeChangedEventArgs e) { shadowHost.Clip = OutsideOf(e.NewSize, Theme.RadiusLarge, ShadowMargin * 2); };

            var root = new Grid { Margin = new Thickness(ShadowMargin) };
            // The look does not depend on the window, so the frame renders the same outside one (previews).
            TextElement.SetFontFamily(root, Theme.Font);
            TextElement.SetFontSize(root, Theme.FontSize);
            TextElement.SetForeground(root, Theme.TextBrush);
            root.Children.Add(shadowHost);
            root.Children.Add(frame);
            Content = root;
        }

        // The icon tile: the Vaela mark on a surface tile for "vaela" (upstream gives Vaela Settings the
        // plain mark), otherwise the accent icon on an accentSoft tile.
        static Border Tile(string icon)
        {
            bool mark = string.IsNullOrEmpty(icon) || string.Equals(icon, "vaela", StringComparison.OrdinalIgnoreCase);
            var glyph = mark ? Icons.Create("vaela", 28, Theme.TextBrush) : Icons.Create(icon, 20, Theme.AccentBrush);
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            glyph.VerticalAlignment = VerticalAlignment.Center;
            return new Border
            {
                Width = 38, Height = 38, CornerRadius = new CornerRadius(11), Background = mark ? Theme.SurfacePressedBrush : Theme.AccentSoftBrush,
                Child = glyph, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0)
            };
        }

        // Everything around a rounded rectangle of the given size, out to reach (a clip that keeps a shadow).
        static Geometry OutsideOf(Size size, double radius, double reach)
        {
            var outside = new RectangleGeometry(new Rect(-reach, -reach, size.Width + 2 * reach, size.Height + 2 * reach));
            var inside = new RectangleGeometry(new Rect(0, 0, size.Width, size.Height), radius, radius);
            var g = new CombinedGeometry(GeometryCombineMode.Exclude, outside, inside);
            g.Freeze();
            return g;
        }

        public UIElement Body { get { return bodyHost.Content as UIElement; } set { bodyHost.Content = value; } }
        public string Heading { get { return titleText.Text; } set { titleText.Text = value ?? ""; Title = value ?? ""; } }
        public string Subtitle
        {
            get { return subtitleText.Text; }
            set { subtitleText.Text = value ?? ""; subtitleText.Visibility = string.IsNullOrEmpty(value) ? Visibility.Collapsed : Visibility.Visible; }
        }

        public IntPtr Handle { get { return new WindowInteropHelper(this).EnsureHandle(); } }

        // The window's rectangle in physical pixels: size (DIPs, shadow margin included) times scale,
        // centred on the work area and no larger than it.
        internal static RECT CenteredRect(RECT workArea, double width, double height, double scale)
        {
            if (!(scale > 0) || double.IsInfinity(scale)) scale = 1;
            int w = (int)Math.Round(Math.Max(0, width) * scale), h = (int)Math.Round(Math.Max(0, height) * scale);
            w = Math.Max(1, Math.Min(w, Math.Max(1, workArea.Width)));
            h = Math.Max(1, Math.Min(h, Math.Max(1, workArea.Height)));
            int x = workArea.Left + (workArea.Width - w) / 2, y = workArea.Top + (workArea.Height - h) / 2;
            return RECT.FromXYWH(x, y, w, h);
        }

        RECT RectOn(MonitorInfo m)
        {
            return CenteredRect(m.WorkArea, DesiredWidth + 2 * ShadowMargin, DesiredHeight + 2 * ShadowMargin, m.Scale);
        }

        // Centres the window on a monitor's work area (Monitors.HomeMonitor() if null), shows and activates it.
        public void ShowOn(MonitorInfo m)
        {
            if (m == null) m = Monitors.HomeMonitor() ?? Monitors.Primary;
            var h = Handle;
            shownAt = clock.ElapsedMilliseconds;
            if (m != null)
            {
                ShownOn = m;
                placer.Place(RectOn(m), Native.HWND_TOP, Native.SWP_NOACTIVATE, 0, delegate { if (!IsVisible) Show(); });
            }
            else if (!IsVisible) Show();
            WindowUtil.Activate(h);
            Activate();
            FocusSelf();
        }

        // Sizes and centres the window on m without showing it (dialogs, before ShowDialog).
        internal void PlaceOn(MonitorInfo m)
        {
            if (m == null) return;
            ShownOn = m;
            shownAt = clock.ElapsedMilliseconds;
            placer.Place(RectOn(m), Native.HWND_TOP, Native.SWP_NOACTIVATE, Native.SWP_NOACTIVATE, null);
        }

        // Keyboard focus goes to the window itself when nothing inside has it (after activation settles).
        void FocusSelf()
        {
            if (!IsKeyboardFocusWithin) Focus();
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate
            {
                Services.Safe(delegate { if (IsVisible && IsActive && !IsKeyboardFocusWithin) Focus(); }, "Focusing " + Title);
            }));
        }

        // While held (a file dialog of this window is open), losing focus does not dismiss it.
        internal void HoldOpen(bool hold)
        {
            holdOpen = Math.Max(0, holdOpen + (hold ? 1 : -1));
        }

        public void Dismiss()
        {
            if (dismissing) return;
            dismissing = true;
            try { if (HideOnClose) Hide(); else Close(); }
            finally { dismissing = false; }
            RaiseDismissed();
        }

        void RaiseDismissed()
        {
            var d = Dismissed;
            if (d != null) Services.Safe(d, "Dismissed");
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!e.Handled && e.Key == Key.Escape) { e.Handled = true; Services.Safe(Dismiss, "Closing " + Title); }
        }

        protected override void OnDeactivated(EventArgs e)
        {
            base.OnDeactivated(e);
            try
            {
                if (!CanDismissOnDeactivate()) return;
                long age = clock.ElapsedMilliseconds - shownAt;
                if (age >= DeactivateGraceMs) { Dismiss(); return; }
                // Just shown (a view that hides and reshows this window loses focus right after):
                // check again once the grace period is over.
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(DeactivateGraceMs - age) };
                t.Tick += delegate
                {
                    t.Stop();
                    Services.Safe(delegate { if (CanDismissOnDeactivate() && !IsActive) Dismiss(); }, "Deactivating " + Title);
                };
                t.Start();
            }
            catch (Exception ex) { Log.Error("Deactivating " + Title, ex); }
        }

        bool CanDismissOnDeactivate()
        {
            return CloseOnDeactivate && IsVisible && holdOpen == 0 && OwnedWindows.Count == 0;
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (e.Cancel) return;
            if (HideOnClose && !AppHost.ShuttingDown)
            {
                e.Cancel = true;
                Hide();
                if (!dismissing) RaiseDismissed();   // Alt+F4 or a Close() from elsewhere
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            base.OnClosed(e);
            if (!dismissing && !AppHost.ShuttingDown) RaiseDismissed();
        }
    }

    // A borderless, transparent, topmost surface that does not take focus (radial menu, workspace
    // bar, layout switch, gesture trail). Positioned in physical pixels.
    public class OverlayWindow : Window
    {
        bool noActivate = true, clickThrough;
        readonly WindowPlacer placer;

        public OverlayWindow()
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            ShowActivated = false;
            ResizeMode = ResizeMode.NoResize;
            FontFamily = Theme.Font;
            FontSize = Theme.FontSize;
            Foreground = Theme.TextBrush;
            UseLayoutRounding = true;
            placer = new WindowPlacer(this);
            SourceInitialized += delegate { ApplyStyles(); };
        }

        public IntPtr Handle { get { return new WindowInteropHelper(this).EnsureHandle(); } }
        public MonitorInfo Monitor { get; set; }

        // Clicks do not activate it (default true). Turn off for an overlay that needs keyboard focus.
        public bool NoActivate { get { return noActivate; } set { noActivate = value; ApplyStyles(); } }
        // Mouse input passes through to the windows below (the gesture trail).
        public bool ClickThrough { get { return clickThrough; } set { clickThrough = value; ApplyStyles(); } }
        // For an overlay that must stay until Vaela itself closes it (the edge panels): while on,
        // closing is refused, except while Vaela shuts down, so a WM_CLOSE from another program
        // (taskkill without /f, a "close all windows" tool) or Alt+F4 leaves it alone. Turn it
        // off before calling Close().
        public bool KeepOpen { get; set; }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (KeepOpen && !AppHost.ShuttingDown) e.Cancel = true;
        }

        void ApplyStyles()
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero) return;
            long ex = Native.ExStyle(h) | Native.WS_EX_TOOLWINDOW;
            ex = noActivate ? ex | Native.WS_EX_NOACTIVATE : ex & ~Native.WS_EX_NOACTIVATE;
            ex = clickThrough ? ex | Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED : ex & ~Native.WS_EX_TRANSPARENT;
            Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, new IntPtr(ex));
        }

        // Shows (without activating) or moves the overlay to a physical-pixel rectangle. It keeps that
        // rectangle when the move crosses to a monitor with another scale.
        public void ShowAt(RECT r)
        {
            new WindowInteropHelper(this).EnsureHandle();
            ApplyStyles();
            placer.Place(r, Native.HWND_TOPMOST, Native.SWP_NOACTIVATE, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW,
                         delegate { if (!IsVisible) Show(); });
        }
    }

    // Puts a window at a rectangle in physical pixels and keeps it there while Windows and WPF react
    // to a DPI change: a move onto a monitor with another scale sends WM_DPICHANGED, whose suggested
    // size would scale the size (already right for that monitor) a second time. While placing, the
    // window answers WM_GETDPISCALEDSIZE with the chosen size and any other move or resize is turned
    // into the chosen rectangle; once the dispatcher has settled the rectangle is checked once more.
    sealed class WindowPlacer
    {
        const int WM_WINDOWPOSCHANGING = 0x0046, WM_GETDPISCALEDSIZE = 0x02E4;

        [StructLayout(LayoutKind.Sequential)]
        struct WINDOWPOS { public IntPtr hwnd, hwndInsertAfter; public int x, y, cx, cy; public uint flags; }

        readonly Window window;
        HwndSource source;
        RECT target;
        bool placing;
        DispatcherOperation settle;

        public WindowPlacer(Window w) { window = w; }

        // first: SetWindowPos flags before show runs; final: after it (show may be null).
        public void Place(RECT r, IntPtr insertAfter, uint first, uint final, Action show)
        {
            var h = new WindowInteropHelper(window).EnsureHandle();
            Attach(h);
            target = r;
            placing = true;
            try
            {
                Native.SetWindowPos(h, insertAfter, r.Left, r.Top, r.Width, r.Height, first);
                if (show != null) show();
                Native.SetWindowPos(h, insertAfter, r.Left, r.Top, r.Width, r.Height, final);
                Correct(h);
            }
            finally
            {
                if (settle != null) settle.Abort();
                settle = window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate
                {
                    settle = null;
                    try { Correct(h); }
                    catch (Exception e) { Log.Error("Placing " + window.Title, e); }
                    finally { placing = false; }
                }));
            }
        }

        void Correct(IntPtr h)
        {
            RECT now;
            if (!Native.IsWindow(h) || !Native.GetWindowRect(h, out now) || now.Equals(target)) return;
            Native.SetWindowPos(h, IntPtr.Zero, target.Left, target.Top, target.Width, target.Height, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }

        void Attach(IntPtr h)
        {
            if (source != null) return;
            source = HwndSource.FromHwnd(h);
            if (source != null) source.AddHook(Filter);
        }

        IntPtr Filter(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (!placing || lParam == IntPtr.Zero) return IntPtr.Zero;
            try
            {
                if (msg == WM_WINDOWPOSCHANGING)
                {
                    const uint keep = Native.SWP_NOMOVE | Native.SWP_NOSIZE;
                    var pos = (WINDOWPOS)Marshal.PtrToStructure(lParam, typeof(WINDOWPOS));
                    if ((pos.flags & keep) != keep)
                    {
                        pos.x = target.Left; pos.y = target.Top; pos.cx = target.Width; pos.cy = target.Height;
                        pos.flags &= ~keep;
                        Marshal.StructureToPtr(pos, lParam, false);
                    }
                }
                else if (msg == WM_GETDPISCALEDSIZE)
                {
                    Marshal.WriteInt32(lParam, 0, target.Width);
                    Marshal.WriteInt32(lParam, 4, target.Height);
                    handled = true;
                    return new IntPtr(1);
                }
            }
            catch (Exception e) { Log.Error("Window placement", e); }
            return IntPtr.Zero;
        }
    }

    // Small modal dialogs in Vaela's look: the message (or a text box), then [OK] [Cancel] on the
    // right. Enter is OK, Esc cancels. Sized to their content, centred on the owner's monitor.
    // While one is open the owner and Vaela's other open panels are disabled, but the overlays (edge
    // panels, the radial menu) keep working.
    public static class Dialogs
    {
        const double DialogWidth = 400;

        [DllImport("user32.dll")] static extern bool EnableWindow(IntPtr hwnd, bool enable);

        static VaelaWindow Make(string title)
        {
            return new VaelaWindow(title, null, "vaela") { DesiredWidth = DialogWidth, DesiredHeight = 190 };
        }

        // The panel: content above, buttons below, extra height between them.
        static UIElement Layout(UIElement content, Button ok, Button cancel)
        {
            var g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.Children.Add(content);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
            ok.MinWidth = 84; cancel.MinWidth = 84;
            cancel.Margin = new Thickness(8, 0, 0, 0);
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            Grid.SetRow(buttons, 1);
            g.Children.Add(buttons);
            return g;
        }

        // The panel's height for its content at DialogWidth (DIPs), within limits.
        static void FitHeight(VaelaWindow w)
        {
            var root = w.Content as FrameworkElement;
            if (root == null) return;
            root.Measure(new Size(DialogWidth + 32, double.PositiveInfinity));
            double h = Math.Ceiling(root.DesiredSize.Height - 32);
            if (h > 0) w.DesiredHeight = Math.Max(150, Math.Min(560, h));
        }

        // Confirm's window, not shown. done(true) after OK; Esc or Cancel just close it.
        internal static VaelaWindow BuildConfirm(string title, string message, string okText, Action done)
        {
            var w = Make(title);
            var text = Ui.Text(message, TextKind.Body);
            text.Foreground = Theme.MutedBrush;
            var ok = Ui.Button(string.IsNullOrEmpty(okText) ? "OK" : okText, null, ButtonKind.Accent);
            var cancel = Ui.Button("Cancel", null, ButtonKind.Flat);
            ok.IsDefault = true;
            ok.Click += delegate { if (done != null) Services.Safe(done, "Dialog " + title); w.Close(); };
            cancel.Click += delegate { w.Close(); };
            w.Body = Layout(text, ok, cancel);
            w.Loaded += delegate { ok.Focus(); };
            FitHeight(w);
            return w;
        }

        // Prompt's window, not shown. done(text) after OK with the trimmed, non-empty text.
        internal static VaelaWindow BuildPrompt(string title, string label, string initial, Action<string> done)
        {
            var w = Make(title);
            var stack = new StackPanel();
            if (!string.IsNullOrEmpty(label))
            {
                var l = Ui.Text(label, TextKind.Muted);
                l.Margin = new Thickness(0, 0, 0, 8);
                stack.Children.Add(l);
            }
            var box = Ui.TextBox(initial ?? "", label);
            stack.Children.Add(box);
            var ok = Ui.Button("OK", null, ButtonKind.Accent);
            var cancel = Ui.Button("Cancel", null, ButtonKind.Flat);
            ok.IsDefault = true;
            ok.IsEnabled = (box.Text ?? "").Trim().Length > 0;
            box.TextChanged += delegate { ok.IsEnabled = (box.Text ?? "").Trim().Length > 0; };
            ok.Click += delegate
            {
                var t = (box.Text ?? "").Trim();
                if (t.Length == 0) return;
                if (done != null) Services.Safe(delegate { done(t); }, "Dialog " + title);
                w.Close();
            };
            cancel.Click += delegate { w.Close(); };
            w.Body = Layout(stack, ok, cancel);
            w.Loaded += delegate { box.Focus(); box.SelectAll(); };
            FitHeight(w);
            return w;
        }

        static MonitorInfo Where(Window owner)
        {
            if (owner != null && owner.IsVisible) return Monitors.FromWindow(new WindowInteropHelper(owner).Handle);
            var vw = owner as VaelaWindow;
            if (vw != null && vw.ShownOn != null) return vw.ShownOn;
            return Monitors.HomeMonitor() ?? Monitors.Primary;
        }

        public static bool Confirm(Window owner, string title, string message, string okText)
        {
            bool result = false;
            try
            {
                var w = BuildConfirm(title, message, okText, delegate { result = true; });
                ShowModal(w, owner);
            }
            catch (Exception e) { Log.Error("Confirm dialog", e); }
            return result;
        }

        public static string Prompt(Window owner, string title, string label, string initial)
        {
            string result = null;
            try
            {
                var w = BuildPrompt(title, label, initial, delegate (string t) { result = t; });
                ShowModal(w, owner);
            }
            catch (Exception e) { Log.Error("Prompt dialog", e); }
            return result;
        }

        static void ShowModal(VaelaWindow w, Window owner)
        {
            var owning = owner as VaelaWindow;
            if (owner != null && owner.IsVisible) w.Owner = owner;
            if (owning != null) owning.HoldOpen(true);
            try
            {
                w.PlaceOn(Where(owner));
                w.ContentRendered += delegate { Services.Safe(delegate { WindowUtil.Activate(w.Handle); }, "Dialog activation"); };
                KeepOverlaysEnabled(w, owner);
                w.ShowDialog();
            }
            finally { if (owning != null) owning.HoldOpen(false); }
        }

        // ShowDialog disables every visible window of the thread until the dialog closes, Vaela's
        // overlays included: an edge panel that slides out meanwhile would take clicks and do
        // nothing with them (Windows only beeps), and they would not reach the window below either.
        // The overlays answer to no window's question, so they are turned back on as soon as the
        // dialog's message loop runs: the operation is queued here, before ShowDialog disables them.
        // The owner and Vaela's other open panels stay disabled (Ui.PickFile refuses to open a picker
        // over one, whose closing would enable it). ShowDialog's own re-enabling when the dialog
        // closes then finds the overlays enabled already.
        static void KeepOverlaysEnabled(Window dialog, Window owner)
        {
            var handles = OverlaysToKeepEnabled(owner);
            if (handles.Count == 0) return;
            dialog.Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(delegate
            {
                Services.Safe(delegate
                {
                    foreach (var h in handles)
                        if (Native.IsWindow(h) && WindowUtil.IsOwnProcess(h) && !Native.IsWindowEnabled(h)) EnableWindow(h, true);
                }, "Dialog: keeping the overlays usable");
            }));
        }

        // The overlays ShowDialog is about to disable (visible and enabled now), never the owner.
        static List<IntPtr> OverlaysToKeepEnabled(Window owner)
        {
            var handles = new List<IntPtr>();
            var app = Application.Current;
            if (app == null) return handles;
            foreach (Window x in app.Windows)
            {
                var o = x as OverlayWindow;
                if (o == null || o == owner || !o.IsVisible) continue;
                var h = new WindowInteropHelper(o).Handle;
                if (h != IntPtr.Zero && Native.IsWindowEnabled(h)) handles.Add(h);
            }
            return handles;
        }
    }
}
