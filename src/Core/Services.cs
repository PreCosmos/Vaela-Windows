// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Windows.Threading;

namespace Vaela
{
    // The service registry. Each property starts as a harmless no-op implementation, so callers
    // never need null checks; a module replaces it in its Start().
    public static class Services
    {
        static IWindowManager wm = new NullWm();
        static IInput input = new NullInput();
        static IRadialMenu radial = new NullRadial();
        static IQuickCommands commands = new NullCommands();
        static ISettingsUi settings = new NullSettings();
        static IBackgrounds backgrounds = new NullBackgrounds();
        static INotifier notifier = new NullNotifier();

        public static IWindowManager Wm { get { return wm; } set { wm = value ?? new NullWm(); } }
        public static IInput Input { get { return input; } set { input = value ?? new NullInput(); } }
        public static IRadialMenu Radial { get { return radial; } set { radial = value ?? new NullRadial(); } }
        public static IQuickCommands Commands { get { return commands; } set { commands = value ?? new NullCommands(); } }
        public static ISettingsUi Settings { get { return settings; } set { settings = value ?? new NullSettings(); } }
        public static IBackgrounds Backgrounds { get { return backgrounds; } set { backgrounds = value ?? new NullBackgrounds(); } }

        // Modules that start before the Shell (which brings the real notifier) may still have something
        // to say, such as the input hooks failing: the stand-in keeps the last few of those, and the
        // first real notifier gets them once, after the module that set it has finished starting.
        public static INotifier Notifier
        {
            get { return notifier; }
            set
            {
                var early = notifier as NullNotifier;
                notifier = value ?? new NullNotifier();
                if (early == null || value == null) return;
                var pending = early.TakePending();
                if (pending.Count > 0) OnUi(delegate { foreach (var p in pending) Notify(p.Key, p.Value); });
            }
        }

        // The UI thread's dispatcher (WPF). Set by Program before modules start.
        public static Dispatcher Ui { get; set; }

        public static bool IsUiThread { get { return Ui != null && Ui.CheckAccess(); } }

        // Runs a on the UI thread soon (always asynchronously). Exceptions are logged, not thrown.
        public static void OnUi(Action a)
        {
            if (a == null) return;
            var d = Ui;
            if (d == null) { Safe(a, "OnUi"); return; }
            d.BeginInvoke(DispatcherPriority.Normal, new Action(delegate { Safe(a, "OnUi"); }));
        }

        public static void Safe(Action a, string what)
        {
            try { a(); }
            catch (Exception e) { Log.Error(what, e); }
        }

        public static void Notify(string title, string text)
        {
            Safe(delegate { Notifier.Notify(title, text); }, "Notify");
        }

        // "Pause Vaela" from the tray: input hooks pass everything through, edge handles hide and
        // the window manager stops arranging (windows stay where they are). Workspaces still work.
        static bool paused;
        public static event Action PausedChanged;
        public static bool Paused
        {
            get { return paused; }
            set
            {
                if (paused == value) return;
                paused = value;
                var h = PausedChanged;
                if (h != null) Safe(h, "PausedChanged");
            }
        }

        // ---- No-op implementations -----------------------------------------------------------
        sealed class NullWm : IWindowManager
        {
            public event Action Changed { add { } remove { } }
            public event Action<int, int> WorkspaceSwitched { add { } remove { } }
            public event Action WindowsChanged { add { } remove { } }
            public IList<WorkspaceInfo> Workspaces
            {
                get
                {
                    var list = new List<WorkspaceInfo>();
                    var ws = Config.Current.Workspaces;
                    for (int i = 0; i < ws.Count; i++)
                        list.Add(new WorkspaceInfo { Index = i, Id = ws[i].Id, Name = ws[i].Name, Layout = Layouts.Parse(ws[i].Layout), Current = i == 0, Background = ws[i].Background ?? "" });
                    return list;
                }
            }
            public int Current { get { return 0; } }
            public void SwitchTo(int index) { }
            public int Add(string name) { return 0; }
            public void Remove(int index) { }
            public void Rename(int index, string name) { }
            public LayoutMode GetLayout(int index) { return LayoutMode.Float; }
            public void SetLayout(int index, LayoutMode mode) { }
            public void SendToWorkspace(IntPtr hwnd, int index) { }
            public bool Run(string action, IntPtr target) { return false; }
            public void Arrange() { }
            // No window manager runs, so any parked-window record is left over from one that died.
            public void ShowAllWindows() { HiddenWindows.RestoreAll(); ParkedWindows.RestoreAll(); }
        }
        sealed class NullInput : IInput
        {
            public void BeginRecording(Action<string> done) { if (done != null) OnUi(delegate { done(null); }); }
            public void CancelRecording() { }
            public bool IsRecording { get { return false; } }
            public string ExternalConflict(string combo) { return null; }
            public bool GestureActive { get { return false; } }
        }
        sealed class NullRadial : IRadialMenu
        {
            public bool IsOpen { get { return false; } }
            public void Open(int x, int y, bool sticky) { }
            public void Hover(int x, int y) { }
            public void Release(int x, int y) { }
            public void Dismiss() { }
            public void OpenEditor() { }
        }
        sealed class NullCommands : IQuickCommands
        {
            public bool IsOpen { get { return false; } }
            public void Show() { }
            public void Hide() { }
        }
        sealed class NullSettings : ISettingsUi
        {
            public void Show(string section) { }
            public void ChooseBackground(int workspaceIndex) { }
        }
        sealed class NullBackgrounds : IBackgrounds { public void Reload() { } }

        // Logs, and keeps the last 5 notifications of the last 60 s for the real notifier. Any thread.
        sealed class NullNotifier : INotifier
        {
            const int Keep = 5;
            static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(60);
            readonly List<Tuple<DateTime, string, string>> pending = new List<Tuple<DateTime, string, string>>();

            public void Notify(string title, string text)
            {
                Log.Info("Notify: " + title + ": " + text);
                lock (pending)
                {
                    pending.Add(Tuple.Create(DateTime.UtcNow, title, text));
                    if (pending.Count > Keep) pending.RemoveAt(0);
                }
            }

            public List<KeyValuePair<string, string>> TakePending()
            {
                var result = new List<KeyValuePair<string, string>>();
                lock (pending)
                {
                    var since = DateTime.UtcNow - MaxAge;
                    foreach (var p in pending) if (p.Item1 >= since) result.Add(new KeyValuePair<string, string>(p.Item2, p.Item3));
                    pending.Clear();
                }
                return result;
            }
        }
    }
}
