// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Windows.Threading;

namespace Vaela.Shell
{
    // The Shell module: the notification-area icon and its menu, notifications (INotifier), the
    // first-run hint, and the start-at-sign-in entry. install.ps1, uninstall.ps1,
    // tools\test-scripts.ps1 (checks both scripts without running them) and tools\make-icon.ps1
    // (assets\vaela.ico) belong to it too.
    public sealed class ShellModule : IVaelaModule
    {
        ShellTray tray;
        ShellNotifier notifier;
        ShellStartupSync startup;
        DispatcherTimer welcome;
        UnhandledExceptionEventHandler onCrash;
        EventHandler onProcessExit;

        public int Order { get { return 70; } }
        public string Name { get { return "Shell"; } }

        public void Start()
        {
            try
            {
                notifier = new ShellNotifier();
                Services.Notifier = notifier;
            }
            catch (Exception e) { Log.Error("Shell: notifications", e); }

            try
            {
                tray = new ShellTray();
                tray.BalloonClicked += OnBalloonClicked;
                tray.Create();
                if (notifier != null) notifier.Attach(tray);
            }
            catch (Exception e) { Log.Error("Shell: tray icon", e); }

            try
            {
                // A dying process takes its icon out of the notification area first.
                onCrash = delegate (object s, UnhandledExceptionEventArgs e) { if (e.IsTerminating && tray != null) tray.HideFromAnyThread(); };
                onProcessExit = delegate { if (tray != null) tray.HideFromAnyThread(); };
                AppDomain.CurrentDomain.UnhandledException += onCrash;
                AppDomain.CurrentDomain.ProcessExit += onProcessExit;
            }
            catch (Exception e) { Log.Error("Shell: exit handlers", e); }

            try
            {
                startup = new ShellStartupSync();
                startup.Start();
            }
            catch (Exception e) { Log.Error("Shell: start at sign-in", e); }

            try { ScheduleWelcome(); }
            catch (Exception e) { Log.Error("Shell: first-run notification", e); }
        }

        public void Stop()
        {
            try
            {
                if (welcome != null) { welcome.Stop(); welcome = null; }
            }
            catch (Exception e) { Log.Error("Shell: stopping the first-run notification", e); }
            try
            {
                if (startup != null) { startup.Stop(); startup = null; }
            }
            catch (Exception e) { Log.Error("Shell: stopping start at sign-in", e); }
            try
            {
                if (notifier != null)
                {
                    notifier.Stop();
                    if (Services.Notifier == notifier) Services.Notifier = null;   // back to Core's log-only notifier
                    notifier = null;
                }
            }
            catch (Exception e) { Log.Error("Shell: stopping notifications", e); }
            try
            {
                if (tray != null)
                {
                    tray.BalloonClicked -= OnBalloonClicked;
                    tray.Destroy();
                    tray = null;
                }
            }
            catch (Exception e) { Log.Error("Shell: removing the tray icon", e); }
            try
            {
                if (onCrash != null) AppDomain.CurrentDomain.UnhandledException -= onCrash;
                if (onProcessExit != null) AppDomain.CurrentDomain.ProcessExit -= onProcessExit;
                onCrash = null;
                onProcessExit = null;
            }
            catch (Exception e) { Log.Error("Shell: exit handlers", e); }
        }

        // The first time Vaela runs, one notification says how to use it and where its icon is.
        void ScheduleWelcome()
        {
            if (!string.IsNullOrEmpty(Config.GetExtra(ShellWelcome.ExtraKey))) return;
            welcome = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            welcome.Tick += delegate
            {
                Services.Safe(delegate
                {
                    if (welcome == null) return;
                    welcome.Stop();
                    welcome = null;
                    if (tray == null || !tray.IsVisible) return;   // try again next time
                    var m = ShellWelcome.Message(Config.ShortcutKeys("Quick Commands"), Config.Current.Gestures);
                    Services.Notify(m.Title, m.Text);
                    Config.SetExtra(ShellWelcome.ExtraKey, "1");
                }, "Shell: first-run notification");
            };
            welcome.Start();
        }

        // Clicking the first-run notification opens Vaela Settings.
        void OnBalloonClicked()
        {
            if (notifier != null && notifier.LastShown != null && notifier.LastShown.Title == ShellWelcome.Title)
                Actions.Run("settings", IntPtr.Zero);
        }
    }
}
