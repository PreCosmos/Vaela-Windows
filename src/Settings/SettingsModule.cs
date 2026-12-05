// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Linq;
using System.Windows;
using System.Windows.Threading;

namespace Vaela.SettingsUi
{
    // Vaela Settings (upstream: the "settings" view of the shell's overlay, Meta+Ctrl+S). Publishes
    // Services.Settings; the window is made on first use and hides instead of closing.
    public sealed class SettingsUiModule : IVaelaModule
    {
        SettingsService service;

        public int Order { get { return 60; } }
        public string Name { get { return "Settings"; } }

        public void Start()
        {
            try
            {
                var s = new SettingsService();
                s.Start();
                service = s;
                Services.Settings = s;
            }
            catch (Exception e) { Log.Error("Settings module failed to start", e); }
        }

        public void Stop()
        {
            var s = service;
            service = null;
            if (s == null) return;
            try { s.Stop(); }
            catch (Exception e) { Log.Error("Settings module failed to stop", e); }
            if (ReferenceEquals(Services.Settings, s)) Services.Settings = null;
        }
    }

    // The Settings window: a standard Vaela panel (656 x 636 DIP: upstream's 680 x 660 overlay less its
    // 12 px margins) wearing the Vaela mark.
    internal sealed class SettingsWindow : VaelaWindow
    {
        public readonly SettingsPanel Panel;

        public SettingsWindow(SettingsSource source)
            : base("Vaela Settings", "Layouts, gestures and shortcuts", "vaela")
        {
            HideOnClose = true;
            DesiredWidth = 656;
            DesiredHeight = 636;
            Panel = new SettingsPanel(source, this);
            Body = Panel.Root;   // VaelaWindow draws the plain mark tile for "vaela" itself
        }
    }

    internal sealed class SettingsService : ISettingsUi
    {
        SettingsWindow window;
        IWindowManager hookedWm;
        Dispatcher dispatcher;
        bool refreshQueued, stopped;

        public void Start()
        {
            dispatcher = Services.Ui ?? Dispatcher.CurrentDispatcher;
            Config.Changed += OnConfigChanged;
            Monitors.Changed += OnSomethingChanged;
            HookWm();
        }

        public void Stop()
        {
            stopped = true;
            Config.Changed -= OnConfigChanged;
            Monitors.Changed -= OnSomethingChanged;
            UnhookWm();
            var w = window;
            window = null;
            if (w == null) return;
            Services.Safe(w.Panel.Close, "Settings: closing the panel");
            Services.Safe(delegate { w.HideOnClose = false; w.Close(); }, "Settings: closing the window");
        }

        // ---- ISettingsUi --------------------------------------------------------------------------------
        public void Show(string section)
        {
            if (!OnUiThread(delegate { Show(section); })) return;
            Services.Safe(delegate { ShowCore(section); }, "Settings.Show");
        }

        public void ChooseBackground(int workspaceIndex)
        {
            if (!OnUiThread(delegate { ChooseBackground(workspaceIndex); })) return;
            Services.Safe(delegate
            {
                var id = WorkspaceIdAt(workspaceIndex);
                var w = ShowCore("backgrounds");
                if (w == null || id == null) return;
                w.Panel.SelectBackground(id);
                // Once the window is up, so the picker sits on top of it.
                w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(delegate
                {
                    Services.Safe(delegate { if (w.IsVisible && window == w) w.Panel.PickBackground(id); }, "Settings: background picker");
                }));
            }, "Settings.ChooseBackground");
        }

        // ---- Showing -------------------------------------------------------------------------------------
        bool OnUiThread(Action again)
        {
            var d = dispatcher ?? Services.Ui;
            if (d == null || d.CheckAccess()) return true;
            d.BeginInvoke(new Action(delegate { Services.Safe(again, "Settings"); }));
            return false;
        }

        SettingsWindow ShowCore(string section)
        {
            if (stopped || AppHost.ShuttingDown) return null;
            HookWm();
            var w = EnsureWindow();
            var home = Monitors.HomeMonitor() ?? Monitors.Primary;
            if (!w.IsVisible)
            {
                w.Panel.Refresh();
                w.ShowOn(home);
            }
            else if (home != null && (w.ShownOn == null || w.ShownOn.Device != home.Device)) w.ShowOn(home);
            else
            {
                WindowUtil.Activate(w.Handle);
                w.Activate();
            }
            var id = SettingsSections.Normalize(section);
            if (id != null) w.Panel.ScrollTo(id, true);
            return w;
        }

        SettingsWindow EnsureWindow()
        {
            if (window != null) return window;
            var w = new SettingsWindow(SettingsSource.CreateLive());
            w.IsVisibleChanged += delegate (object s, DependencyPropertyChangedEventArgs e)
            {
                var visible = (bool)e.NewValue;
                Services.Safe(delegate { if (visible) w.Panel.OnShown(); else w.Panel.OnHidden(); }, "Settings: shown or hidden");
            };
            w.Deactivated += delegate { Services.Safe(w.Panel.OnDeactivated, "Settings: deactivated"); };
            window = w;
            return w;
        }

        // The id of the workspace ChooseBackground(index) means: the window manager's, else the configured one.
        internal static string WorkspaceIdAt(int index)
        {
            try
            {
                var list = Services.Wm.Workspaces;
                if (list != null)
                {
                    var w = list.FirstOrDefault(x => x != null && x.Index == index);
                    if (w == null && index >= 0 && index < list.Count) w = list[index];
                    if (w != null && !string.IsNullOrEmpty(w.Id)) return w.Id;
                }
            }
            catch (Exception e) { Log.Error("Settings: finding workspace " + index, e); }
            var ws = Config.Current.Workspaces;
            return index >= 0 && index < ws.Count ? ws[index].Id : null;
        }

        // ---- Following changes while open ------------------------------------------------------------------
        void HookWm()
        {
            var wm = Services.Wm;
            if (ReferenceEquals(wm, hookedWm)) return;
            UnhookWm();
            try
            {
                wm.Changed += OnSomethingChanged;
                wm.WorkspaceSwitched += OnWorkspaceSwitched;
                hookedWm = wm;
            }
            catch (Exception e) { Log.Error("Settings: following the window manager", e); }
        }

        void UnhookWm()
        {
            var wm = hookedWm;
            hookedWm = null;
            if (wm == null) return;
            try
            {
                wm.Changed -= OnSomethingChanged;
                wm.WorkspaceSwitched -= OnWorkspaceSwitched;
            }
            catch (Exception e) { Log.Error("Settings: leaving the window manager", e); }
        }

        void OnConfigChanged(string key) { OnSomethingChanged(); }
        void OnWorkspaceSwitched(int from, int to) { OnSomethingChanged(); }

        // Refreshes the open window once the current burst of changes is over; a hidden one refreshes when shown.
        void OnSomethingChanged()
        {
            var w = window;
            if (w == null || !w.IsVisible || refreshQueued) return;
            refreshQueued = true;
            try
            {
                (dispatcher ?? w.Dispatcher).BeginInvoke(DispatcherPriority.Background, new Action(delegate
                {
                    refreshQueued = false;
                    var current = window;
                    if (current != null && current.IsVisible) Services.Safe(current.Panel.Refresh, "Settings refresh");
                }));
            }
            catch (Exception e) { refreshQueued = false; Log.Error("Settings: scheduling a refresh", e); }
        }
    }
}
