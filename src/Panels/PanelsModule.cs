// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Threading;

namespace Vaela.Panels
{
    // The Panels module: on every monitor Vaela covers, a workspace bar on the right edge and a
    // layout switch on the top edge (Main.qml tabsWindow and topWindow), plus Quick Commands
    // (IQuickCommands). The edge panels follow the pointer by polling it, hide on a monitor whose
    // top window is full screen and while Vaela is paused (the poll stops then), and never take
    // focus. UI thread.
    public sealed class PanelsModule : IVaelaModule
    {
        // The pointer is polled fast while a panel is arming, open or closing, or the pointer is near
        // one, and slowly otherwise.
        static readonly TimeSpan FastPoll = TimeSpan.FromMilliseconds(30), IdlePoll = TimeSpan.FromMilliseconds(100);
        // Full-screen windows: checked every 500 ms, and soon (at most every 100 ms) after windows change.
        const long FullscreenEvery = 500, FullscreenSoonest = 100;

        readonly Stopwatch clock = new Stopwatch();
        readonly List<MonitorInfo> monitors = new List<MonitorInfo>();
        readonly List<PanelsWorkspaceBar> bars = new List<PanelsWorkspaceBar>();
        readonly List<PanelsLayoutSwitch> switches = new List<PanelsLayoutSwitch>();
        readonly HashSet<IntPtr> fullscreen = new HashSet<IntPtr>();
        PanelsQuickCommands commands;
        IWindowManager wm;
        DispatcherTimer timer;
        string layoutKey = "";
        bool running, refreshQueued, fullscreenDue;
        long lastFullscreenCheck = -FullscreenEvery, lastErrorLog = -60000;
        int mutedErrors;

        public int Order { get { return 50; } }
        public string Name { get { return "Panels"; } }

        public void Start()
        {
            try
            {
                if (running) return;
                running = true;
                clock.Restart();
                commands = new PanelsQuickCommands();
                Services.Commands = commands;
                wm = Services.Wm;
                wm.Changed += OnWorkspacesChanged;
                wm.WorkspaceSwitched += OnWorkspaceSwitched;
                wm.WindowsChanged += OnWindowsChanged;
                Monitors.Changed += OnMonitorsChanged;
                Config.Changed += OnConfigChanged;
                Services.PausedChanged += OnPausedChanged;
                timer = new DispatcherTimer(DispatcherPriority.Input, Services.Ui ?? Dispatcher.CurrentDispatcher) { Interval = IdlePoll };
                timer.Tick += OnTick;
                Rebuild();   // starts the poll unless Vaela is paused
            }
            catch (Exception e) { Log.Error("Panels failed to start", e); }
        }

        public void Stop()
        {
            running = false;
            try
            {
                if (timer != null) { timer.Stop(); timer.Tick -= OnTick; timer = null; }
                if (wm != null)
                {
                    wm.Changed -= OnWorkspacesChanged;
                    wm.WorkspaceSwitched -= OnWorkspaceSwitched;
                    wm.WindowsChanged -= OnWindowsChanged;
                    wm = null;
                }
                Monitors.Changed -= OnMonitorsChanged;
                Config.Changed -= OnConfigChanged;
                Services.PausedChanged -= OnPausedChanged;
            }
            catch (Exception e) { Log.Error("Panels: unsubscribing", e); }
            try { CloseAll(); }
            catch (Exception e) { Log.Error("Panels: closing the edge panels", e); }
            try
            {
                if (commands != null)
                {
                    commands.Close();
                    if (Services.Commands == commands) Services.Commands = null;
                    commands = null;
                }
            }
            catch (Exception e) { Log.Error("Panels: closing Quick Commands", e); }
        }

        // ---- Edge panels --------------------------------------------------------------------

        // One workspace bar and one layout switch per covered monitor.
        void Rebuild()
        {
            CloseAll();
            fullscreen.Clear();
            layoutKey = LayoutKey();
            foreach (var m in Monitors.Covered)
            {
                monitors.Add(m);
                try { bars.Add(new PanelsWorkspaceBar(m, Monitors.All)); }
                catch (Exception e) { Log.Error("Panels: workspace bar on " + m, e); }
                try { switches.Add(new PanelsLayoutSwitch(m, ShowCommandsOn)); }
                catch (Exception e) { Log.Error("Panels: layout switch on " + m, e); }
            }
            Log.Info("Panels on " + monitors.Count + (monitors.Count == 1 ? " monitor" : " monitors"));
            Refresh();
            CheckFullscreen(clock.ElapsedMilliseconds);
            UpdateVisibility();
            UpdatePoll();
        }

        // Starts or stops the pointer poll (PanelsPoll.Runs).
        void UpdatePoll()
        {
            if (timer == null) return;
            bool want = PanelsPoll.Runs(running, Services.Paused, bars.Count + switches.Count);
            if (want == timer.IsEnabled) return;
            if (!want) { timer.Stop(); return; }
            SetPoll(false);
            timer.Start();
        }

        void CloseAll()
        {
            foreach (var b in bars) b.Close();
            foreach (var s in switches) s.Close();
            bars.Clear();
            switches.Clear();
            monitors.Clear();
        }

        // What the edge panels depend on: every monitor's place, work area and scale (the bar looks
        // for neighbours), and which ones Vaela covers. Monitors.Changed and Config.Changed also
        // fire for changes that touch none of that, and rebuilding then would close an open bar.
        static string LayoutKey()
        {
            var sb = new StringBuilder();
            foreach (var m in Monitors.All)
                sb.Append(m.Handle.ToInt64().ToString(CultureInfo.InvariantCulture)).Append(' ')
                  .Append(m.Bounds.Left).Append(',').Append(m.Bounds.Top).Append(',').Append(m.Bounds.Right).Append(',').Append(m.Bounds.Bottom).Append(' ')
                  .Append(m.WorkArea.Left).Append(',').Append(m.WorkArea.Top).Append(',').Append(m.WorkArea.Right).Append(',').Append(m.WorkArea.Bottom).Append(' ')
                  .Append(m.Scale.ToString("R", CultureInfo.InvariantCulture)).Append(Monitors.Covers(m) ? " covered" : "").Append(';');
            return sb.ToString();
        }

        // The workspaces and the current layout, into every bar and switch.
        void Refresh()
        {
            refreshQueued = false;
            if (!running) return;
            var list = Services.Wm.Workspaces ?? new List<WorkspaceInfo>();
            foreach (var b in bars)
            {
                // One by one: a bar that fails must not keep the others out of date.
                try { b.Refresh(list); }
                catch (Exception e) { TickError("Panels: updating the workspace bar on " + b.Monitor, e); }
            }
            var current = list.FirstOrDefault(w => w != null && w.Current);
            var mode = current != null ? current.Layout : Services.Wm.GetLayout(Services.Wm.Current);
            foreach (var s in switches) s.SetMode(mode);
        }

        // Window titles can change many times a second: refresh once things are quiet.
        void QueueRefresh()
        {
            if (refreshQueued || !running) return;
            refreshQueued = true;
            var d = timer != null ? timer.Dispatcher : Services.Ui ?? Dispatcher.CurrentDispatcher;
            d.BeginInvoke(DispatcherPriority.Background, new Action(delegate { Services.Safe(Refresh, "Panels refresh"); }));
        }

        // Panel by panel, so one that fails cannot keep the others shown or hidden.
        void UpdateVisibility()
        {
            bool paused = Services.Paused;
            foreach (var b in bars)
            {
                try { b.SetVisible(!paused && !fullscreen.Contains(b.Monitor.Handle)); }
                catch (Exception e) { TickError("Panels: showing or hiding the workspace bar on " + b.Monitor, e); }
            }
            foreach (var s in switches)
            {
                try { s.SetVisible(!paused && !fullscreen.Contains(s.Monitor.Handle)); }
                catch (Exception e) { TickError("Panels: showing or hiding the layout switch on " + s.Monitor, e); }
            }
        }

        // Upstream fullScreen(screen): the edge panels stay hidden where the top window is full screen.
        // The top-level windows are listed once per check, not once per monitor.
        void CheckFullscreen(long now)
        {
            lastFullscreenCheck = now;
            fullscreenDue = false;
            List<IntPtr> zOrder;
            try { zOrder = WindowUtil.TopLevelWindows(); }
            catch (Exception e) { TickError("Panels: listing windows for the full-screen check", e); return; }   // nothing learned: keep the current state
            foreach (var m in monitors)
            {
                bool full = false;
                try { full = WindowUtil.MonitorHasFullscreen(m, zOrder); }
                catch (Exception e) { TickError("Panels: full-screen check", e); }
                if (full) fullscreen.Add(m.Handle); else fullscreen.Remove(m.Handle);
            }
            // After every check, not only after a change: a panel whose show failed (SetVisible only
            // counts it as shown once ShowAt succeeded) is tried again here, within half a second.
            // A panel already in the wanted state returns at once.
            UpdateVisibility();
        }

        static bool Down(int vk) { return (Native.GetAsyncKeyState(vk) & 0x8000) != 0; }

        void OnTick(object sender, EventArgs e)
        {
            try
            {
                if (!running) return;
                if (Services.Paused) { UpdatePoll(); return; }   // OnPausedChanged stops the poll; this is a safety net
                long now = clock.ElapsedMilliseconds;
                long sinceCheck = now - lastFullscreenCheck;
                if (sinceCheck >= FullscreenEvery || (fullscreenDue && sinceCheck >= FullscreenSoonest)) CheckFullscreen(now);
                POINT p;
                if (!Native.GetCursorPos(out p)) { SetPoll(false); return; }   // another desktop (lock screen, UAC)
                // A held button (a drag, a gesture, a selection) never reveals a panel, nor does
                // the pointer passing the edge while the radial menu is open. A right press the
                // input hooks withheld (a stroke, the radial hold) is invisible to GetAsyncKeyState.
                bool button = Down(Native.VK_LBUTTON) || Down(Native.VK_RBUTTON) || Down(Native.VK_MBUTTON)
                              || Down(Native.VK_XBUTTON1) || Down(Native.VK_XBUTTON2)
                              || Services.Input.GestureActive || Services.Radial.IsOpen;
                bool escape = Down(Native.VK_ESCAPE);
                bool busy = false;
                for (int i = 0; i < bars.Count; i++)
                {
                    var b = bars[i];
                    try
                    {
                        b.Tick(now, p, button, escape);
                        if (b.IsActive || b.Near(p)) busy = true;
                    }
                    catch (Exception ex) { TickError("Panels: workspace bar on " + b.Monitor, ex); }
                }
                for (int i = 0; i < switches.Count; i++)
                {
                    var s = switches[i];
                    try
                    {
                        s.Tick(now, p, button);
                        if (s.IsActive || s.Near(p)) busy = true;
                    }
                    catch (Exception ex) { TickError("Panels: layout switch on " + s.Monitor, ex); }
                }
                SetPoll(busy);
            }
            catch (Exception ex) { TickError("Panels: pointer poll", ex); }
        }

        void SetPoll(bool fast)
        {
            var want = fast ? FastPoll : IdlePoll;
            if (timer != null && timer.Interval != want) timer.Interval = want;
        }

        // A fault that would repeat on every tick is logged once every 10 s.
        void TickError(string what, Exception e)
        {
            long now = clock.ElapsedMilliseconds;
            if (now - lastErrorLog < 10000) { mutedErrors++; return; }
            Log.Error(what + (mutedErrors > 0 ? " (" + mutedErrors + " more errors since the last report)" : ""), e);
            lastErrorLog = now;
            mutedErrors = 0;
        }

        // The layout switch's search button: Quick Commands on that monitor.
        void ShowCommandsOn(MonitorInfo m)
        {
            if (commands != null) commands.ShowOn(m);
        }

        // ---- Events -------------------------------------------------------------------------

        void OnWorkspacesChanged()
        {
            try { QueueRefresh(); }
            catch (Exception e) { Log.Error("Panels: workspaces changed", e); }
        }

        void OnWorkspaceSwitched(int from, int to)
        {
            try { QueueRefresh(); }
            catch (Exception e) { Log.Error("Panels: workspace switched", e); }
        }

        void OnWindowsChanged()
        {
            fullscreenDue = true;
        }

        void OnMonitorsChanged()
        {
            try
            {
                if (!running) return;
                if (LayoutKey() != layoutKey) Rebuild();
                else QueueRefresh();
            }
            catch (Exception e) { Log.Error("Panels: monitors changed", e); }
        }

        void OnConfigChanged(string key)
        {
            try
            {
                if (!running) return;
                if (key == "*" || key == "Monitors") Rebuild();
                else if (key == "Workspaces" || key == "Backgrounds") QueueRefresh();
                if ((key == "*" || key == "Shortcuts") && commands != null) commands.RefreshKeys();
            }
            catch (Exception e) { Log.Error("Panels: settings changed (" + key + ")", e); }
        }

        // Paused: the panels hide and the poll stops. Resumed: which monitors show a full-screen
        // window may have changed meanwhile, so that is checked again before the panels come back.
        void OnPausedChanged()
        {
            try
            {
                if (!running) return;
                if (!Services.Paused) CheckFullscreen(clock.ElapsedMilliseconds);
                UpdateVisibility();
                UpdatePoll();
            }
            catch (Exception e) { Log.Error("Panels: pause", e); }
        }
    }
}
