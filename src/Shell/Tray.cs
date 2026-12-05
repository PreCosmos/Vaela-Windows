// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Vaela.Shell
{
    // The notification-area icon: Vaela's icon (grey while paused), the tooltip "Vaela" or
    // "Vaela (paused)", a left click for Vaela Settings, a right click for the menu, and the balloons
    // the notifier shows. Created, used and destroyed on the UI thread.
    sealed class ShellTray
    {
        Forms.NotifyIcon icon;
        Drawing.Icon normalIcon, pausedIcon;
        int iconSize;
        readonly ShellMenuHost menu = new ShellMenuHost();

        public event Action BalloonClicked;

        public bool IsVisible { get { return icon != null && icon.Visible; } }

        public void Create()
        {
            LoadIcons(ShellAppIcon.TraySize());
            icon = new Forms.NotifyIcon();
            icon.MouseClick += OnMouseClick;
            icon.BalloonTipClicked += OnBalloonClicked;
            UpdateState();
            icon.Visible = true;
            Services.PausedChanged += OnPausedChanged;
            Monitors.Changed += OnDisplayChanged;
        }

        public void Destroy()
        {
            Services.PausedChanged -= OnPausedChanged;
            Monitors.Changed -= OnDisplayChanged;
            try { menu.Dispose(); } catch (Exception e) { Log.Error("Shell: closing the tray menu", e); }
            if (icon != null)
            {
                try { icon.Visible = false; } catch (Exception e) { Log.Error("Shell: removing the tray icon", e); }
                icon.MouseClick -= OnMouseClick;
                icon.BalloonTipClicked -= OnBalloonClicked;
                icon.Dispose();
                icon = null;
            }
            if (normalIcon != null) { normalIcon.Dispose(); normalIcon = null; }
            if (pausedIcon != null) { pausedIcon.Dispose(); pausedIcon = null; }
        }

        // Takes the icon out of the notification area from any thread (the process is dying), so
        // no ghost icon stays behind until the pointer passes over it.
        public void HideFromAnyThread()
        {
            var i = icon;
            if (i == null) return;
            try { i.Visible = false; } catch { }
        }

        public void ShowBalloon(string title, string text)
        {
            if (icon == null || !icon.Visible) return;
            icon.ShowBalloonTip(5000, title ?? "", text, Forms.ToolTipIcon.None);
        }

        // Normal and paused icons at the notification area's icon size: the exe's own icon, else
        // the mark drawn now; the paused one is always drawn.
        void LoadIcons(int size)
        {
            Drawing.Icon normal = null, paused = null;
            string source = "drawn";
            try
            {
                Drawing.Bitmap picture = null;
                try
                {
                    var frames = ShellAppIcon.EmbeddedFrames();
                    if (frames.Count > 0) picture = ShellAppIcon.Render(frames, size);
                    if (picture != null) source = "the exe's icon";
                }
                catch (Exception e) { Log.Error("Shell: the exe's icon", e); }
                if (picture == null) picture = ShellIconArt.Draw(size, false);
                using (picture) normal = ShellIconArt.ToIcon(picture);
                using (var grey = ShellIconArt.Draw(size, true)) paused = ShellIconArt.ToIcon(grey);
            }
            catch (Exception e) { Log.Error("Shell: drawing the tray icon", e); }
            if (normal == null) { normal = (Drawing.Icon)Drawing.SystemIcons.Application.Clone(); source = "Windows' default"; }
            if (paused == null) paused = (Drawing.Icon)normal.Clone();
            Drawing.Icon oldNormal = normalIcon, oldPaused = pausedIcon;
            normalIcon = normal;
            pausedIcon = paused;
            iconSize = size;
            if (icon != null) UpdateState();
            if (oldNormal != null) oldNormal.Dispose();
            if (oldPaused != null) oldPaused.Dispose();
            Log.Info("Shell: tray icon " + size + " px from " + source);
        }

        void UpdateState()
        {
            bool paused = Services.Paused;
            icon.Icon = paused ? pausedIcon : normalIcon;
            icon.Text = ShellTrayMenuModel.Tooltip(paused);
        }

        void OnPausedChanged()
        {
            if (!Services.IsUiThread && Services.Ui != null) { Services.OnUi(OnPausedChanged); return; }
            Services.Safe(delegate { if (icon != null) UpdateState(); }, "Shell: paused icon");
        }

        // The display scale may have changed: redraw the icons if the tray's icon size did.
        void OnDisplayChanged()
        {
            Services.Safe(delegate
            {
                if (icon == null) return;
                int size = ShellAppIcon.TraySize();
                if (size != iconSize) LoadIcons(size);
            }, "Shell: tray icon size");
        }

        void OnMouseClick(object sender, Forms.MouseEventArgs e)
        {
            Services.Safe(delegate
            {
                if (e.Button == Forms.MouseButtons.Left) { menu.Close(); Actions.Run("settings", IntPtr.Zero); }
                else if (e.Button == Forms.MouseButtons.Right) ShowMenu();
            }, "Shell: tray click");
        }

        void OnBalloonClicked(object sender, EventArgs e)
        {
            var h = BalloonClicked;
            if (h != null) Services.Safe(h, "Shell: notification clicked");
        }

        void ShowMenu()
        {
            var entries = ShellTrayMenuModel.Build(Services.Paused,
                ShellTrayMenuModel.IsAvailable(Services.Settings), ShellTrayMenuModel.IsAvailable(Services.Commands),
                Config.ShortcutKeys("Vaela Settings"), Config.ShortcutKeys("Quick Commands"));
            POINT p;
            Native.GetCursorPos(out p);
            menu.Show(ShellTrayMenu.Build(entries, Run), p.X, p.Y);
        }

        // Runs a menu choice once the menu has closed.
        static void Run(string id)
        {
            Services.OnUi(delegate
            {
                switch (id)
                {
                    case ShellTrayMenuModel.Settings: Actions.Run("settings", IntPtr.Zero); break;
                    case ShellTrayMenuModel.Commands: Actions.Run("commands", IntPtr.Zero); break;
                    case ShellTrayMenuModel.Pause: Services.Paused = true; break;
                    case ShellTrayMenuModel.Resume: Services.Paused = false; break;
                    case ShellTrayMenuModel.ShowAll:
                        Services.Wm.ShowAllWindows();
                        HiddenWindows.RestoreAll();
                        break;
                    case ShellTrayMenuModel.Exit: AppHost.Exit(); break;
                }
            });
        }
    }

    // Shows a ContextMenu at a screen point (physical pixels) for the tray. A WPF menu only closes on
    // a click elsewhere while its app is in the foreground, and a tray click does not make it so;
    // hence a hidden 1-pixel helper window at the pointer is activated first and anchors the menu,
    // and the menu closes when the helper loses activation.
    sealed class ShellMenuHost
    {
        Window anchor;
        ContextMenu current;

        public bool IsOpen { get { return current != null && current.IsOpen; } }

        public void Show(ContextMenu menu, int x, int y)
        {
            Close();
            var a = Anchor();
            var h = new WindowInteropHelper(a).EnsureHandle();
            Native.SetWindowPos(h, Native.HWND_TOPMOST, x, y, 1, 1, Native.SWP_NOACTIVATE);
            if (!a.IsVisible) a.Show();
            Native.SetWindowPos(h, Native.HWND_TOPMOST, x, y, 1, 1, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            WindowUtil.Activate(h);
            a.Activate();
            current = menu;
            menu.Closed += delegate
            {
                if (current != menu) return;
                current = null;
                HideAnchor();
            };
            // Above the pointer, the way tray menus open; WPF moves it below or aside when it does not fit.
            menu.PlacementTarget = a;
            menu.Placement = PlacementMode.Top;
            menu.IsOpen = true;
            menu.Focus();
        }

        public void Close()
        {
            var m = current;
            current = null;
            if (m != null && m.IsOpen) m.IsOpen = false;
            HideAnchor();
        }

        public void Dispose()
        {
            Close();
            if (anchor != null)
            {
                anchor.Close();
                anchor = null;
            }
        }

        void HideAnchor()
        {
            if (anchor != null && anchor.IsVisible) anchor.Hide();
        }

        Window Anchor()
        {
            if (anchor != null) return anchor;
            var w = new Window
            {
                Title = "Vaela menu", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                ShowInTaskbar = false, Topmost = true, ResizeMode = ResizeMode.NoResize, ShowActivated = true,
                Width = 1, Height = 1, FontFamily = Theme.Font
            };
            w.SourceInitialized += delegate
            {
                // A tool window: never in Alt+Tab.
                var h = new WindowInteropHelper(w).Handle;
                Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, new IntPtr(Native.ExStyle(h) | Native.WS_EX_TOOLWINDOW));
            };
            w.Deactivated += delegate
            {
                Services.Safe(delegate { if (current != null && current.IsOpen) current.IsOpen = false; }, "Shell: tray menu");
            };
            anchor = w;
            return w;
        }
    }
}
