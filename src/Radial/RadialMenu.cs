// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Vaela.Radial
{
    // The radial menu module: the menu around the pointer (IRadialMenu) and its editor.
    public sealed class RadialModule : IVaelaModule
    {
        RadialService service;

        public int Order { get { return 40; } }
        public string Name { get { return "Radial"; } }

        public void Start()
        {
            try
            {
                var s = new RadialService(new RadialCoreLauncher());
                s.Start();
                service = s;
                Services.Radial = s;
            }
            catch (Exception e) { Log.Error("Radial module failed to start", e); }
        }

        public void Stop()
        {
            try
            {
                if (service == null) return;
                if (Services.Radial == service) Services.Radial = null;
                service.Stop();
                service = null;
            }
            catch (Exception e) { Log.Error("Radial module failed to stop", e); }
        }
    }

    // The menu's window: a transparent, topmost surface that never takes focus.
    sealed class RadialMenuWindow : OverlayWindow
    {
        public readonly RadialMenuView View;

        public RadialMenuWindow()
        {
            Title = "Vaela Radial Menu";
            Focusable = false;
            View = new RadialMenuView { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            Content = View;
        }
    }

    // While the menu waits for a left click: an invisible (alpha 1/255) but clickable layer over the
    // menu's monitor, just below the menu, so a click anywhere else closes the menu. It takes the
    // whole click: the press closes the menu (Clicked), and the layer itself goes once every button
    // is up, so the release never reaches the window below (a lone right release would open that
    // app's context menu, a lone X button release would make Explorer or a browser go back). Only
    // SafeClose closes it (KeepOpen). It closes itself within half a second once the menu is no
    // longer open, or once the click's buttons are up and the release did not come here, and 2 s
    // after the press at the latest, so it can never be left behind eating clicks.
    sealed class RadialBackdrop : OverlayWindow
    {
        static readonly Stopwatch clock = Stopwatch.StartNew();
        static readonly int[] buttons = { Native.VK_LBUTTON, Native.VK_RBUTTON, Native.VK_MBUTTON, Native.VK_XBUTTON1, Native.VK_XBUTTON2 };
        readonly DispatcherTimer watchdog;
        readonly Func<bool> wanted;
        bool closed, closing;
        long pressedAt = -1;   // when the press that closed the menu came; -1 before it

        public event Action Clicked;

        public RadialBackdrop(Func<bool> wanted)
        {
            this.wanted = wanted;
            Title = "Vaela Radial Menu Backdrop";
            Focusable = false;
            KeepOpen = true;
            Content = new Border { Background = Theme.Freeze(Color.FromArgb(1, 0, 0, 0)) };
            PreviewMouseDown += delegate (object s, MouseButtonEventArgs e) { e.Handled = true; OnPress(); };
            PreviewMouseUp += delegate (object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                Services.Safe(delegate { OnRelease(e); }, "Radial backdrop release");
            };
            // Without the capture the release may land elsewhere: nothing is left to wait for.
            LostMouseCapture += delegate { if (pressedAt >= 0) SafeClose(); };
            PreviewMouseWheel += delegate (object s, MouseWheelEventArgs e) { e.Handled = true; };
            watchdog = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
            watchdog.Tick += delegate
            {
                bool keep = false;
                try
                {
                    bool clicking = pressedAt >= 0;
                    keep = RadialBackdropRules.Keep(clock.ElapsedMilliseconds, pressedAt, clicking && AnyButtonDown(), !clicking && wanted != null && wanted());
                }
                catch (Exception e) { Log.Error("Radial backdrop check", e); }
                if (!keep) SafeClose();
            };
            Closed += delegate { closed = true; watchdog.Stop(); };
        }

        public bool IsClosed { get { return closed || closing; } }

        public void Begin(RECT bounds)
        {
            ShowAt(bounds);
            watchdog.Start();
        }

        // The first press closes the menu (Clicked, whose handler lets go of this layer first); the
        // layer stays for the click's release.
        void OnPress()
        {
            if (pressedAt >= 0 || IsClosed) return;
            pressedAt = clock.ElapsedMilliseconds;
            // So the release comes here even if the pointer leaves the monitor meanwhile.
            try { CaptureMouse(); }
            catch (Exception e) { Log.Error("Radial backdrop capture", e); }
            try
            {
                var h = Clicked;
                if (h != null) h();
            }
            catch (Exception e) { Log.Error("Radial backdrop click", e); }
        }

        void OnRelease(MouseButtonEventArgs e)
        {
            if (pressedAt < 0) return;   // the press went to the menu
            if (e.LeftButton == MouseButtonState.Pressed || e.RightButton == MouseButtonState.Pressed || e.MiddleButton == MouseButtonState.Pressed
                || e.XButton1 == MouseButtonState.Pressed || e.XButton2 == MouseButtonState.Pressed) return;
            SafeClose();
        }

        static bool AnyButtonDown()
        {
            foreach (var vk in buttons)
                if ((Native.GetAsyncKeyState(vk) & 0x8000) != 0) return true;
            return false;
        }

        public void SafeClose()
        {
            if (closed || closing) return;
            closing = true;
            try { watchdog.Stop(); } catch { }
            KeepOpen = false;
            try { Close(); }
            catch (Exception e)
            {
                Log.Error("Closing the radial backdrop", e);
                try { Hide(); } catch { }
            }
        }
    }

    // IRadialMenu. Every call may come from any thread and runs on the UI thread; IsOpen may be
    // read anywhere. Coordinates are physical screen pixels.
    sealed class RadialService : IRadialMenu
    {
        static readonly Stopwatch clock = Stopwatch.StartNew();
        readonly RadialMenuState state = new RadialMenuState();
        readonly IRadialLauncher launcher;
        RadialMenuWindow window;
        RadialBackdrop backdrop;
        RECT surface, backdropBounds;
        MonitorInfo monitor;
        DispatcherTimer poll;
        IntPtr stickyForeground;
        long backdropTriedAt;    // clock time of the last attempt to show the backdrop
        int backdropRetries;     // the poll's attempts since the menu began waiting for a click
        volatile bool isOpen;
        IWindowManager wm;
        RadialEditorWindow editor;
        RadialEditModel editModel;

        public RadialService(IRadialLauncher launcher)
        {
            this.launcher = launcher ?? new RadialCoreLauncher();
        }

        public bool IsOpen { get { return isOpen; } }

        public void Start()
        {
            Config.Changed += OnConfigChanged;
            Services.PausedChanged += OnPausedChanged;
            Monitors.Changed += OnMonitorsChanged;
            wm = Services.Wm;
            try { wm.Changed += OnWmChanged; } catch (Exception e) { Log.Error("Radial: window manager events", e); }
            try { Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch; } catch (Exception e) { Log.Error("Radial: session events", e); }
            RadialShellIcons.Resume();
            Services.Safe(delegate { state.SetEntries(Config.RadialEntries()); }, "Radial entries");
            Services.Safe(Prefetch, "Radial icons");
            // Create the window now (hidden), so the first hold opens the menu without a delay.
            Services.Safe(delegate { EnsureWindow(); }, "Radial window");
        }

        public void Stop()
        {
            Services.Safe(CloseMenu, "Radial close");
            Config.Changed -= OnConfigChanged;
            Services.PausedChanged -= OnPausedChanged;
            Monitors.Changed -= OnMonitorsChanged;
            try { if (wm != null) wm.Changed -= OnWmChanged; } catch { }
            try { Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch; } catch { }
            Services.Safe(delegate
            {
                if (poll != null) poll.Stop();
                var w = window;
                window = null;
                if (w != null) w.Close();
            }, "Radial window close");
            Services.Safe(delegate
            {
                var e = editor;
                editor = null;
                if (e != null) e.Close();
            }, "Radial editor close");
            RadialShellIcons.Stop();
        }

        // Runs a on the UI thread; returns true when it was posted there (the caller then returns).
        static bool Posted(Action a)
        {
            var d = Services.Ui;
            if (d == null || d.CheckAccess()) return false;
            Services.OnUi(a);
            return true;
        }

        // ---- IRadialMenu ------------------------------------------------------------------------

        public void Open(int x, int y, bool sticky)
        {
            if (Posted(delegate { Open(x, y, sticky); })) return;
            try { DoOpen(x, y, sticky); }
            catch (Exception e)
            {
                Log.Error("Opening the radial menu", e);
                Services.Safe(CloseMenu, "Radial close");
            }
        }

        public void Hover(int x, int y)
        {
            if (Posted(delegate { Hover(x, y); })) return;
            Services.Safe(delegate
            {
                if (!isOpen) return;
                var d = RadialMath.FromCenter(x, y, surface);
                if (state.HoverAt(d.X, d.Y)) UpdateView();
            }, "Radial hover");
        }

        public void Release(int x, int y)
        {
            if (Posted(delegate { Release(x, y); })) return;
            Services.Safe(delegate
            {
                if (!isOpen) return;
                var d = RadialMath.FromCenter(x, y, surface);
                RadialEntry entry;
                var outcome = state.Release(d.X, d.Y, out entry);
                Apply(outcome, entry);
            }, "Radial release");
        }

        public void Dismiss()
        {
            if (Posted(Dismiss)) return;
            Services.Safe(CloseMenu, "Radial dismiss");
        }

        public void OpenEditor()
        {
            if (Posted(OpenEditor)) return;
            Services.Safe(delegate { ShowEditor(null, null); }, "Radial editor");
        }

        // ---- Opening and closing ------------------------------------------------------------------

        void DoOpen(int x, int y, bool sticky)
        {
            if (isOpen) CloseMenu();
            var m = Monitors.FromPoint(x, y);
            if (!Monitors.Covers(m))
            {
                // Vaela does not run on that monitor: open in the middle of one it does (upstream homeOutput()).
                var home = Monitors.HomeMonitor();
                if (home != null && (m == null || home.Handle != m.Handle))
                {
                    m = home;
                    var c = m.WorkArea.Center;
                    x = c.X;
                    y = c.Y;
                }
            }
            if (m == null) m = Monitors.Primary;
            if (m == null) return;
            monitor = m;
            state.SetEntries(Config.RadialEntries());
            state.Open(sticky);
            var w = EnsureWindow();
            var v = w.View;
            v.PrepareToShow();
            v.SetItems(state.PageItems, RadialIconView.MenuPixels);
            UpdateView();
            surface = RadialMath.Place(x, y, m.WorkArea, m.Scale);
            w.Monitor = m;
            isOpen = true;
            w.ShowAt(surface);
            if (sticky) EnterSticky();
            StartPoll();
            v.PlayOpen();
        }

        void CloseMenu()
        {
            bool wasOpen = isOpen;
            isOpen = false;
            state.Close();
            try { if (poll != null) poll.Stop(); } catch (Exception e) { Log.Error("Radial poll stop", e); }
            CloseBackdrop();
            var w = window;
            if (w == null) return;
            try
            {
                if (w.IsVisible) w.Hide();
                if (wasOpen) w.View.ResetAfterHide();
            }
            catch (Exception e) { Log.Error("Hiding the radial menu", e); }
        }

        RadialMenuWindow EnsureWindow()
        {
            if (window != null) return window;
            var w = new RadialMenuWindow();
            var v = w.View;
            v.PreviousPage += delegate { if (isOpen && state.PreviousPage()) Repage(); };
            v.NextPage += delegate { if (isOpen && state.NextPage()) Repage(); };
            v.Customize += delegate
            {
                var where = monitor;
                CloseMenu();
                ShowEditor(where, null);
            };
            v.MouseMove += OnViewMouseMove;
            v.MouseLeave += OnViewMouseLeave;
            v.MouseLeftButtonDown += OnViewLeftDown;
            v.MouseLeftButtonUp += OnViewLeftUp;
            v.MouseWheel += OnViewWheel;
            w.KeyDown += delegate (object s, KeyEventArgs e) { if (e.Key == Key.Escape) { e.Handled = true; Dismiss(); } };
            w.Closed += delegate
            {
                if (window != w) return;
                window = null;
                isOpen = false;
                state.Close();
                CloseBackdrop();
            };
            var handle = w.Handle;   // creates the (hidden) native window now
            window = w;
            return w;
        }

        // Applies what the state machine decided.
        void Apply(RadialOutcome outcome, RadialEntry entry)
        {
            switch (outcome)
            {
                case RadialOutcome.Launch:
                    CloseMenu();
                    Launch(entry);
                    break;
                case RadialOutcome.Dismiss:
                    CloseMenu();
                    break;
                case RadialOutcome.Sticky:
                    EnterSticky();
                    UpdateView();
                    break;
                case RadialOutcome.Changed:
                    UpdateView();
                    break;
            }
        }

        // The right button was released away from the items, or the menu came from the keyboard:
        // it now waits for a left click.
        void EnterSticky()
        {
            stickyForeground = Native.GetForegroundWindow();
            ClearAsyncPresses();
            backdropRetries = 0;
            ShowBackdrop();
        }

        // Every way to a new backdrop ends here, with the menu put back above it: showing it puts
        // the backdrop at the top of the topmost windows, and a menu below it would get no pointer
        // moves, and a click on an item would close it without launching.
        void ShowBackdrop()
        {
            CloseBackdrop();
            if (monitor == null) return;
            backdropTriedAt = clock.ElapsedMilliseconds;
            try
            {
                var b = new RadialBackdrop(delegate { return isOpen && state.Sticky; });
                b.Clicked += delegate { OnBackdropClicked(b); };
                b.Monitor = monitor;
                backdropBounds = monitor.Bounds;
                backdrop = b;
                b.Begin(backdropBounds);
                var w = window;
                if (w != null && w.IsVisible)
                    Native.SetWindowPos(w.Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            }
            catch (Exception e)
            {
                Log.Error("Showing the radial menu backdrop", e);
                CloseBackdrop();
            }
        }

        // A click away from the menu closes it. The backdrop stays for that click's release and then
        // closes itself, so it is let go of first: CloseMenu would close it in the middle of the click.
        void OnBackdropClicked(RadialBackdrop b)
        {
            if (backdrop != b) return;   // an old one on its way out
            backdrop = null;
            backdropBounds = new RECT();
            CloseMenu();
        }

        void CloseBackdrop()
        {
            var b = backdrop;
            backdrop = null;
            backdropBounds = new RECT();
            if (b != null) b.SafeClose();
        }

        void Repage()
        {
            var w = window;
            if (w == null) return;
            w.View.SetItems(state.PageItems, RadialIconView.MenuPixels);
            UpdateView();
        }

        // Brings the hub, the page arrows and the hovered item up to date with the state.
        void UpdateView()
        {
            var w = window;
            if (w == null) return;
            var v = w.View;
            v.SetCenter(state.Center(LayoutName()));
            v.SetPaging(RadialPaging.ShowArrows(state.Total), RadialPaging.CanGoBack(state.Page), RadialPaging.CanGoForward(state.Page, state.Total));
            v.SetHot(state.Hot, true);
        }

        static string LayoutName()
        {
            try
            {
                var m = Services.Wm;
                return Layouts.Name(m.GetLayout(m.Current));
            }
            catch (Exception e)
            {
                Log.Error("Radial: current layout", e);
                return "";
            }
        }

        // Closes the menu first (done by the caller), then starts the item once the hidden window is
        // off the screen, so a screenshot never shows it.
        void Launch(RadialEntry entry)
        {
            if (entry == null) return;
            var e = entry.Clone();
            Action run = delegate
            {
                Log.Info("Radial menu: " + RadialTypes.Normalize(e.Type) + " \"" + e.Label + "\"");
                bool ok = false;
                try { ok = RadialLaunch.Dispatch(e, launcher); }
                catch (Exception ex) { Log.Error("Radial launch " + e.Label, ex); }
                // Upstream reopens the editor with the error when an item cannot be started.
                if (!ok && RadialTypes.Normalize(e.Type) != RadialTypes.Builtin)
                    ShowEditor(monitor, "“" + e.Label + "” could not be started. Edit the item or remove it.");
            };
            var d = Services.Ui;
            if (d == null) { Services.Safe(run, "Radial launch"); return; }
            d.BeginInvoke(DispatcherPriority.Background, new Action(delegate { Services.Safe(run, "Radial launch"); }));
        }

        // ---- Pointer on the menu (WPF) -----------------------------------------------------------

        Vector ViewPoint(MouseEventArgs e)
        {
            var p = e.GetPosition(window.View);
            return new Vector(p.X - RadialMath.Center, p.Y - RadialMath.Center);
        }

        void OnViewMouseMove(object sender, MouseEventArgs e)
        {
            Services.Safe(delegate
            {
                if (!isOpen || window == null) return;
                var d = ViewPoint(e);
                if (state.HoverAt(d.X, d.Y)) UpdateView();
            }, "Radial mouse move");
        }

        void OnViewMouseLeave(object sender, MouseEventArgs e)
        {
            Services.Safe(delegate
            {
                if (isOpen && state.ClearHot()) UpdateView();
            }, "Radial mouse leave");
        }

        void OnViewLeftDown(object sender, MouseButtonEventArgs e)
        {
            Services.Safe(delegate
            {
                if (!isOpen || window == null) return;
                e.Handled = true;
                var d = ViewPoint(e);
                Apply(state.LeftDown(d.X, d.Y), null);
            }, "Radial left press");
        }

        void OnViewLeftUp(object sender, MouseButtonEventArgs e)
        {
            Services.Safe(delegate
            {
                if (!isOpen || window == null) return;
                e.Handled = true;
                var d = ViewPoint(e);
                RadialEntry entry;
                var outcome = state.LeftUp(d.X, d.Y, out entry);
                Apply(outcome, entry);
            }, "Radial left release");
        }

        // The wheel turns the pages (a small addition: upstream pages with the arrows only).
        void OnViewWheel(object sender, MouseWheelEventArgs e)
        {
            Services.Safe(delegate
            {
                if (!isOpen) return;
                e.Handled = true;
                bool changed = e.Delta < 0 ? state.NextPage() : state.PreviousPage();
                if (changed) Repage();
            }, "Radial wheel");
        }

        // ---- While open: Esc, focus changes and clicks on other monitors --------------------------

        void StartPoll()
        {
            if (poll == null)
            {
                poll = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
                poll.Tick += OnPoll;
            }
            Pressed(Native.VK_ESCAPE);   // forget an Esc from before the menu opened
            poll.Start();
        }

        void OnPoll(object sender, EventArgs args)
        {
            try
            {
                if (!isOpen)
                {
                    poll.Stop();
                    CloseBackdrop();
                    return;
                }
                // The Input module sends Dismiss on Esc too; this covers the menu while input is paused.
                if (Pressed(Native.VK_ESCAPE)) { CloseMenu(); return; }
                if (!state.Sticky) return;
                var fg = Native.GetForegroundWindow();
                if (fg != IntPtr.Zero && fg != stickyForeground && !WindowUtil.IsOwnProcess(fg)) { CloseMenu(); return; }
                // The backdrop covers the menu's monitor; a click on another one closes the menu too.
                bool clicked = Pressed(Native.VK_LBUTTON) | Pressed(Native.VK_RBUTTON) | Pressed(0x04);
                if (clicked)
                {
                    POINT p;
                    Native.GetCursorPos(out p);
                    if (!surface.Contains(p) && !backdropBounds.Contains(p)) { CloseMenu(); return; }
                }
                // A backdrop that failed to show is tried again, a few times at most: without one,
                // a click anywhere off the menu reaches the window there and closes the menu (above).
                if ((backdrop == null || backdrop.IsClosed) && RadialBackdropRules.ShouldRetry(clock.ElapsedMilliseconds, backdropTriedAt, backdropRetries))
                {
                    backdropRetries++;
                    ShowBackdrop();
                }
            }
            catch (Exception e)
            {
                Log.Error("Radial menu poll", e);
                Services.Safe(CloseMenu, "Radial close");
            }
        }

        // Down now, or pressed since the last check.
        static bool Pressed(int vk)
        {
            return (Native.GetAsyncKeyState(vk) & 0x8001) != 0;
        }

        static void ClearAsyncPresses()
        {
            Pressed(Native.VK_LBUTTON);
            Pressed(Native.VK_RBUTTON);
            Pressed(0x04);
            Pressed(Native.VK_ESCAPE);
        }

        // ---- Events -------------------------------------------------------------------------------

        void OnConfigChanged(string key)
        {
            if (key != "Radial" && key != "*") return;
            Services.Safe(delegate
            {
                state.SetEntries(Config.RadialEntries());
                Prefetch();
                if (isOpen) Repage();
                var m = editModel;
                if (m != null && !m.IsSaving) m.Reload();
            }, "Radial config");
        }

        void OnPausedChanged()
        {
            if (Services.Paused && isOpen) Services.Safe(CloseMenu, "Radial pause");
        }

        void OnMonitorsChanged()
        {
            RadialIconView.ResetScale();
            if (isOpen) Services.Safe(CloseMenu, "Radial monitors");
        }

        void OnWmChanged()
        {
            Services.Safe(delegate { if (isOpen && state.Hot < 0) UpdateView(); }, "Radial layout name");
        }

        void OnSessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
        {
            Services.OnUi(delegate { if (isOpen) CloseMenu(); });
        }

        static void Prefetch()
        {
            RadialIconView.Prefetch(Config.RadialEntries(), RadialIconView.MenuPixels);
        }

        // ---- The editor -----------------------------------------------------------------------------

        void ShowEditor(MonitorInfo where, string error)
        {
            if (editor == null)
            {
                var model = new RadialEditModel(new RadialConfigStore());
                var w = new RadialEditorWindow(model, RadialApps.Session);
                w.Closed += delegate
                {
                    if (editor == w) { editor = null; editModel = null; }
                    w.View.ForgetIcons();
                };
                editModel = model;
                editor = w;
                // List the installed apps in the background now, so "Add Application" opens with them.
                Services.Safe(delegate { RadialApps.Session.Refresh(); }, "Radial app list");
            }
            else editor.View.ShowMenu();
            if (!string.IsNullOrEmpty(error)) editModel.Fail(error);
            editor.ShowOn(where);
        }
    }
}
