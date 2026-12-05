// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using Microsoft.Win32;

namespace Vaela.Input
{
    // Right-button gestures, the radial menu hold and Vaela's keyboard shortcuts (upstream
    // plugin.cpp's input filters), through low-level hooks on a dedicated thread.
    public sealed class InputModule : IVaelaModule
    {
        InputService service;

        public int Order { get { return 30; } }
        public string Name { get { return "Input"; } }

        public void Start()
        {
            try
            {
                service = new InputService();
                service.Start();
                Services.Input = service;
            }
            catch (Exception e) { Log.Error("Input module failed to start", e); }
        }

        public void Stop()
        {
            try { if (service != null) service.Stop(); }
            catch (Exception e) { Log.Error("Input module failed to stop", e); }
            finally
            {
                if (service != null && Services.Input == service) Services.Input = null;
                service = null;
            }
        }
    }

    // IInput, and the UI-thread side of the module: keeps the hook thread's snapshot current and
    // draws the gesture trail. (The hook thread reads Services.Radial.IsOpen itself.)
    sealed class InputService : IInput
    {
        readonly InputTrailBuffer trailBuffer = new InputTrailBuffer();
        readonly InputTrail trail;
        readonly InputHooks hooks;
        IWindowManager wm;
        Action<string> onConfig;
        Action onMonitors, onWm, onPaused;
        Action<int, int> onSwitched;
        SessionSwitchEventHandler onSession;

        public InputService()
        {
            trail = new InputTrail(trailBuffer);
            hooks = new InputHooks(trailBuffer,
                delegate (int g) { Services.Safe(delegate { trail.Begin(g); }, "Trail begin"); },
                delegate (int g, bool fade) { Services.Safe(delegate { trail.End(g, fade); }, "Trail end"); });
        }

        public void Start()
        {
            Refresh();
            onConfig = delegate { Refresh(); };
            onMonitors = Refresh;
            onWm = Refresh;
            onPaused = Refresh;
            onSwitched = delegate { Refresh(); };
            Config.Changed += onConfig;
            Monitors.Changed += onMonitors;
            Services.PausedChanged += onPaused;
            wm = Services.Wm;
            wm.Changed += onWm;
            wm.WorkspaceSwitched += onSwitched;
            onSession = delegate (object sender, SessionSwitchEventArgs e)
            {
                if (e.Reason == SessionSwitchReason.SessionLock || e.Reason == SessionSwitchReason.SessionLogoff ||
                    e.Reason == SessionSwitchReason.ConsoleDisconnect || e.Reason == SessionSwitchReason.RemoteDisconnect)
                {
                    hooks.PostReset();
                    Services.OnUi(delegate { hooks.CancelRecording(); });
                }
            };
            try { SystemEvents.SessionSwitch += onSession; }
            catch (Exception e) { Log.Error("Input: session notifications", e); onSession = null; }

            if (!hooks.Start())
            {
                Log.Error("Input: no input hooks; gestures, the radial hold and Vaela's shortcuts are off", null);
                Services.Notify("Vaela", "Mouse gestures and keyboard shortcuts could not be started.");
            }
        }

        public void Stop()
        {
            if (onConfig != null) Config.Changed -= onConfig;
            if (onMonitors != null) Monitors.Changed -= onMonitors;
            if (onPaused != null) Services.PausedChanged -= onPaused;
            if (wm != null)
            {
                if (onWm != null) wm.Changed -= onWm;
                if (onSwitched != null) wm.WorkspaceSwitched -= onSwitched;
            }
            if (onSession != null) { try { SystemEvents.SessionSwitch -= onSession; } catch { } }
            hooks.Stop();
            trail.Close();
        }

        // Publishes a fresh snapshot to the hook thread.
        void Refresh()
        {
            try { hooks.Snapshot = InputSnapshot.FromConfig(); }
            catch (Exception e) { Log.Error("Input: settings snapshot", e); }
        }

        public void BeginRecording(Action<string> done) { hooks.BeginRecording(done); }
        public void CancelRecording() { hooks.CancelRecording(); }
        public bool IsRecording { get { return hooks.IsRecording; } }
        public bool GestureActive { get { return hooks.GestureActive; } }
        public string ExternalConflict(string combo) { return InputConflicts.External(combo); }
    }
}
