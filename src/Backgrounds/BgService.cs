// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using Microsoft.Win32;

namespace Vaela.Backgrounds
{
    // The UI-thread side of the module: listens to settings, workspaces, windows, monitors, power
    // and the session, decides what each covered monitor shows and whether it moves (BgPlanner),
    // and hands that to the desktop thread (BgRenderer). The Windows wallpaper is never changed:
    // while backgrounds cannot be drawn behind the icons it simply shows, the user hears of it once,
    // and the desktop thread keeps trying.
    internal sealed class BgService
    {
        public const string CannotDrawNotice = "Vaela can't show workspace backgrounds on this desktop right now.";

        IWindowManager wm;
        BgRenderer renderer;
        bool running, rendererBroken, noticeShown;
        bool locked, disconnected, onBattery;
        string currentId = "";
        bool readWorkspace = true, queued;
        string lastSignature;

        public void Start()
        {
            running = true;
            onBattery = ReadBattery();
            Config.Changed += OnConfigChanged;
            wm = Services.Wm;
            wm.WorkspaceSwitched += OnWorkspaceSwitched;
            wm.Changed += OnWmChanged;
            wm.WindowsChanged += OnWindowsChanged;
            Monitors.Changed += OnMonitorsChanged;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.SessionSwitch += OnSessionSwitch;
            var saved = Config.Current.SavedWallpaper;
            if (!string.IsNullOrEmpty(saved))
                Log.Info("Backgrounds: an earlier version noted the wallpaper " + saved + "; Vaela no longer changes the wallpaper, so it is left as it is");
            Refresh();
        }

        public void Stop()
        {
            if (!running) return;
            running = false;
            Config.Changed -= OnConfigChanged;
            if (wm != null)
            {
                wm.WorkspaceSwitched -= OnWorkspaceSwitched;
                wm.Changed -= OnWmChanged;
                wm.WindowsChanged -= OnWindowsChanged;
            }
            Monitors.Changed -= OnMonitorsChanged;
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.SessionSwitch -= OnSessionSwitch;
            var r = renderer;
            renderer = null;
            if (r != null) r.Shutdown(TimeSpan.FromSeconds(3));
        }

        public void Reload()
        {
            if (!running) return;
            readWorkspace = true;
            lastSignature = null;
            var r = renderer;
            if (r != null) r.Reload();
            Refresh();
        }

        // ---- Events (UI thread; the system ones are marshalled there) ------------------------------

        void OnConfigChanged(string key)
        {
            if (BgPlanner.Ignores(key)) return;
            readWorkspace = true;
            Queue();
        }

        void OnWorkspaceSwitched(int from, int to) { readWorkspace = true; Queue(); }

        void OnWmChanged() { readWorkspace = true; Queue(); }

        void OnWindowsChanged()
        {
            if (BgPlanner.NeedsWindows(Config.Current, currentId)) Queue();
        }

        void OnMonitorsChanged()
        {
            Queue();
            var r = renderer;
            if (r != null) r.Revalidate();
        }

        void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            var mode = e.Mode;
            Services.OnUi(delegate
            {
                if (!running) return;
                onBattery = ReadBattery();
                var r = renderer;
                if (mode == PowerModes.Resume && r != null) r.Revalidate();
                Queue();
            });
        }

        void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
        {
            var reason = e.Reason;
            Services.OnUi(delegate
            {
                if (!running) return;
                switch (reason)
                {
                    case SessionSwitchReason.SessionLock: locked = true; break;
                    case SessionSwitchReason.SessionUnlock: locked = false; break;
                    case SessionSwitchReason.ConsoleDisconnect:
                    case SessionSwitchReason.RemoteDisconnect: disconnected = true; break;
                    case SessionSwitchReason.ConsoleConnect:
                    case SessionSwitchReason.RemoteConnect: disconnected = false; break;
                }
                Queue();
            });
        }

        static bool ReadBattery()
        {
            try { return System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Offline; }
            catch (Exception) { return false; }
        }

        // ---- What to show ------------------------------------------------------------------------

        void Queue()
        {
            if (queued || !running) return;
            queued = true;
            Services.OnUi(delegate { queued = false; Refresh(); });
        }

        void Refresh()
        {
            if (!running) return;
            if (readWorkspace) { readWorkspace = false; currentId = ReadCurrentWorkspace(); }
            var s = Config.Current;
            var env = new BgEnvironment
            {
                Locked = locked || disconnected, OnBattery = onBattery,
                Windows = BgPlanner.NeedsWindows(s, currentId) ? CollectWindows() : null
            };
            var scene = BgPlanner.Build(s, currentId, Monitors.Covered, env);
            var signature = scene.Signature();
            if (signature == lastSignature) return;
            lastSignature = signature;
            if (scene.Wanted && renderer == null && !rendererBroken)
            {
                try { renderer = BgRenderer.Start(OnCannotDraw, OnDrawingAgain); }
                catch (Exception e)
                {
                    rendererBroken = true;
                    Log.Error("Backgrounds: starting the desktop thread", e);
                    OnCannotDraw(e.Message);
                    return;
                }
            }
            var r = renderer;
            if (r != null) r.Show(scene);
        }

        static string ReadCurrentWorkspace()
        {
            try
            {
                var w = Services.Wm;
                var list = w.Workspaces;
                int i = w.Current;
                if (list != null && i >= 0 && i < list.Count && list[i] != null && !string.IsNullOrEmpty(list[i].Id)) return list[i].Id;
            }
            catch (Exception e) { Log.Error("Backgrounds: reading the current workspace", e); }
            var ws = Config.Current.Workspaces;
            return ws != null && ws.Count > 0 && ws[0] != null ? ws[0].Id : "";
        }

        // Visible, not minimized, not cloaked application windows (click-through overlays do not count).
        static List<RECT> CollectWindows()
        {
            var list = new List<RECT>();
            foreach (var h in WindowUtil.TopLevelWindows())
            {
                try
                {
                    if (!WindowUtil.IsAppWindow(h) || WindowUtil.IsMinimized(h)) continue;
                    if ((Native.ExStyle(h) & Native.WS_EX_TRANSPARENT) != 0) continue;
                    var r = WindowUtil.Bounds(h);
                    if (!r.IsEmpty) list.Add(r);
                }
                catch (Exception) { }
            }
            return list;
        }

        // ---- When nothing can be drawn behind the icons (UI thread) -----------------------------

        // The desktop thread keeps failing (it goes on trying): the Windows wallpaper shows as it is.
        void OnCannotDraw(string reason)
        {
            if (!running) return;
            Log.Warn("Backgrounds: workspace backgrounds cannot be shown (" + reason + "); the Windows wallpaper shows instead");
            if (noticeShown) return;
            noticeShown = true;   // once a session; the log has every time
            Services.Notify("Vaela", CannotDrawNotice);
        }

        void OnDrawingAgain()
        {
            if (!running) return;
            Log.Info("Backgrounds: drawing behind the desktop icons again");
        }
    }
}
