// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;

namespace Vaela.Wm
{
    // What the window manager knows about one application window.
    internal sealed class WmWindow
    {
        public readonly IntPtr Hwnd;
        public WmWindow(IntPtr h) { Hwnd = h; }

        public uint Pid;
        public string Class = "", AppId = "", Title = "";
        public string Home;                 // MonitorInfo.Id of the monitor it is tiled on (upstream homes)
        public RECT? FloatRect;             // where it was before Vaela first arranged it (upstream floating)
        public double ScrollWidthDip;       // its Scrollable column width, 0 until seeded (upstream scrollWidths)

        // Geometry bookkeeping, so Vaela neither fights a window nor loops on its own moves.
        public RECT? Applied;               // the rectangle Vaela last asked for
        public RECT? Settled;               // what the window took in response (null while settling)
        public RECT BeforeApply;
        public DateTime AppliedAt;
        public int SettleRetries, MoveFailures;
        public readonly List<DateTime> Reapplied = new List<DateTime>();
        public DateTime ExpectMoveUntil;    // location changes until then are Vaela's own
        public bool ForceNext;              // put it back even if its target did not change (after a drag)
        public DateTime RestoreUntil;       // asked to leave the maximized state; its bounds follow
        public int RestoreAttempts;

        public bool Parked;                 // a Scrollable column waiting off the desktop (recorded in wm-parked.json)

        // Showing and hiding
        public DateTime ExpectShowUntil, ExpectHideUntil, HideRequestedAt;
        public bool HidePending;
        public bool HideSeen;               // its app carried out Vaela's last hide (not a ghost of a hung app)
        // A show Vaela posted may wait behind a hide it posted earlier (a busy app gets to both
        // late, in order): a hide until then is that late hide, not its app hiding it.
        public DateTime LateHideUntil;
        public readonly List<IntPtr> Followers = new List<IntPtr>(); // owned windows hidden along with it

        public bool Elevated;               // UIPI: runs at a higher integrity level than Vaela
        public bool Unmovable;
        public DateTime UnmovableAt;
        public bool Unhideable;
        public DateTime UnhideableAt;
        public int UnmovableCount, UnhideableCount; // times in a row: each retry waits twice as long
        public bool AppHidden;             // its app hid it: out of layouts until shown again
        public bool Cloaked;                // another Windows virtual desktop, a suspended app...
        public bool WasFullscreen;

        // Is its thread answering? Hides and moves are posted to it and wait until it reads its
        // messages, so only an answer tells "refused" from "busy" (WmNative.Probe, on a pool thread).
        public bool Probing;
        public int ProbeResult;
        public DateTime ProbeSentAt, ProbeDoneAt;
    }

    // Vaela's workspaces and layouts on Windows: tracks application windows through WinEvents,
    // hides and shows them per workspace (always through HiddenWindows), and arranges the current
    // workspace on the monitors Vaela covers. UI thread only.
    internal sealed partial class WmManager : IWindowManager
    {
        public event Action Changed;
        public event Action<int, int> WorkspaceSwitched;
        public event Action WindowsChanged;

        WmModel model = new WmModel(new[] { "default" });
        readonly Dictionary<IntPtr, WmWindow> windows = new Dictionary<IntPtr, WmWindow>();
        readonly Dictionary<IntPtr, IntPtr> followerOwner = new Dictionary<IntPtr, IntPtr>();
        readonly Dictionary<string, WmTracks> tracks = new Dictionary<string, WmTracks>();
        readonly Dictionary<string, IntPtr> focused = new Dictionary<string, IntPtr>(); // per workspace|monitor: the strip's centre
        readonly Dictionary<string, int> focusIndex = new Dictionary<string, int>();     // and its place, for when it closes
        readonly Dictionary<IntPtr, RECT> lastTargets = new Dictionary<IntPtr, RECT>();  // the last arrange's tiles
        readonly Dictionary<IntPtr, DateTime> candidates = new Dictionary<IntPtr, DateTime>(); // shown, maybe app windows soon
        readonly HashSet<string> logged = new HashSet<string>();
        readonly List<DispatcherTimer> oneShots = new List<DispatcherTimer>();

        IntPtr lastActive, interacting;
        RECT interactStart;
        bool interactResized;
        DateTime interactSince;
        bool started, selfWidthUpdate;
        DispatcherTimer arrangeTimer, changedTimer, windowsTimer, maintenanceTimer, sweepTimer, tilerTimer;
        DateTime arrangeFirstRequest;
        int errorBudget = 20;
        DateTime errorWindow;

        public bool IsStarted { get { return started; } }

        // ---- Lifecycle -----------------------------------------------------------------------

        public void Start()
        {
            model = new WmModel(Config.Current.Workspaces.Select(w => w.Id));
            knownWidths = new Dictionary<string, double>(Config.Current.ScrollableWidths ?? new Dictionary<string, double>());
            arrangeTimer = Timer(50, ArrangeNow);
            changedTimer = Timer(60, delegate { changedTimer.Stop(); Raise(Changed, "Wm.Changed"); });
            windowsTimer = Timer(60, delegate { windowsTimer.Stop(); Raise(WindowsChanged, "Wm.WindowsChanged"); });
            maintenanceTimer = Timer(150, Maintenance);
            sweepTimer = Timer(2500, Sweep);
            tilerTimer = Timer(5000, CheckTilers);
            started = true;

            RescueParkedFromFile();
            // Every app window already open joins the current workspace, the most recently used first.
            var z = WindowUtil.TopLevelWindows();
            foreach (var h in z)
            {
                try { TryTrack(h, false); }
                catch (Exception e) { LogError("tracking a window at start", e); }
            }
            for (int i = z.Count - 1; i >= 0; i--) if (windows.ContainsKey(z[i])) model.Touch(z[i]);
            Services.Safe(AdoptParked, "Wm: windows an earlier run left parked");
            var fg = Native.GetForegroundWindow();
            if (windows.ContainsKey(fg) && !IsTransientWindow(fg)) lastActive = fg;
            Log.Info("Wm: " + windows.Count + " window(s) on workspace " + (Current + 1) + " of " + model.Count);

            InstallHooks();
            Config.Changed += OnConfigChanged;
            Monitors.Changed += OnMonitorsChanged;
            Services.PausedChanged += OnPausedChanged;
            AppDomain.CurrentDomain.UnhandledException += OnCrash;
            sweepTimer.Start();
            tilerTimer.Start();
            CheckTilers();
            // If the scan for other tiling managers never answers, arrange anyway.
            After(3000, delegate { if (!tilerChecked) { tilerChecked = true; ScheduleArrange(); } });
            Services.Wm = this;
            ScheduleArrange();
            QueueChanged();
        }

        public void Stop()
        {
            if (!started) return;
            started = false;
            Services.Safe(RemoveHooks, "Wm unhook");
            Config.Changed -= OnConfigChanged;
            Monitors.Changed -= OnMonitorsChanged;
            Services.PausedChanged -= OnPausedChanged;
            AppDomain.CurrentDomain.UnhandledException -= OnCrash;
            foreach (var t in new[] { arrangeTimer, changedTimer, windowsTimer, maintenanceTimer, sweepTimer, tilerTimer })
                if (t != null) t.Stop();
            foreach (var t in oneShots.ToList()) t.Stop();
            oneShots.Clear();
            // Parked columns come back on screen, and every window Vaela hid is shown again.
            Services.Safe(UnparkAll, "Wm unpark");
            Services.Safe(delegate
            {
                var hidden = windows.Keys.Concat(followerOwner.Keys).Where(HiddenWindows.IsHidden).Distinct().ToList();
                if (hidden.Count > 0) HiddenWindows.ShowMany(hidden);
                HiddenWindows.RestoreAll();
            }, "Wm show hidden windows");
            // A window that is not back on screen yet (minimized in a hung app, a move Windows
            // refused) stays recorded, so ParkedWindows.RestoreAll (exit, the next start,
            // --show-all-windows) still brings it back; with none left the record goes.
            Services.Safe(delegate { if (windows.Values.Any(w => w.Parked)) SaveParked(); else DeleteParkedFile(); }, "Wm parked file");
            if (Services.Wm == this) Services.Wm = null;
            Log.Info("Wm stopped");
        }

        // ---- Workspaces ----------------------------------------------------------------------

        public IList<WorkspaceInfo> Workspaces
        {
            get
            {
                var list = new List<WorkspaceInfo>();
                var cfg = Config.Current.Workspaces;
                int current = Current;
                if (started) RefreshSticky();
                var ordered = model.Ordered();
                for (int i = 0; i < cfg.Count; i++)
                {
                    var ws = cfg[i];
                    var info = new WorkspaceInfo
                    {
                        Index = i, Id = ws.Id, Name = ws.Name, Layout = Layouts.Parse(ws.Layout),
                        Current = i == current, Background = ws.Background ?? ""
                    };
                    foreach (var m in ordered)
                    {
                        if (!m.Sticky && m.Workspace != ws.Id) continue;
                        WmWindow w;
                        if (!windows.TryGetValue(m.Hwnd, out w) || !Listed(w)) continue;
                        info.WindowTitles.Add(TitleOf(w));
                    }
                    list.Add(info);
                }
                return list;
            }
        }

        public int Current
        {
            get
            {
                var cfg = Config.Current.Workspaces;
                var id = model.CurrentId;
                for (int i = 0; i < cfg.Count; i++) if (cfg[i].Id == id) return i;
                return Math.Max(0, Math.Min(model.Current, cfg.Count - 1));
            }
        }

        public void SwitchTo(int index)
        {
            if (!started) return;
            SyncWorkspaces();
            RefreshSticky();
            var plan = model.SwitchTo(index, Usable);
            if (!plan.Switched) return;
            Execute(plan);
            if (plan.Activate != IntPtr.Zero) ActivateSoon(plan.Activate);
            AfterSwitch(plan);
        }

        public int Add(string name)
        {
            var clean = CleanName(name) ?? "Workspace";
            Config.Update(s => s.Workspaces.Add(new WorkspaceConfig { Name = clean }), "Workspaces");
            return Config.Current.Workspaces.Count - 1;
        }

        public void Remove(int index)
        {
            var cfg = Config.Current.Workspaces;
            if (cfg.Count <= 1 || index < 0 || index >= cfg.Count) return;
            var removedId = cfg[index].Id;
            if (started)
            {
                SyncWorkspaces();
                RefreshSticky();
                var plan = model.RemoveAt(index, Usable);
                Execute(plan);
                if (plan.Switched)
                {
                    // Switched to the neighbour first; indices are still those of the old list.
                    if (plan.Activate != IntPtr.Zero) ActivateSoon(plan.Activate);
                    RaiseSwitched(plan.From, plan.To);
                }
                foreach (var key in tracks.Keys.Where(k => k.StartsWith(removedId + "|")).ToList()) tracks.Remove(key);
                foreach (var key in focused.Keys.Where(k => k.StartsWith(removedId + "|")).ToList()) focused.Remove(key);
                foreach (var key in focusIndex.Keys.Where(k => k.StartsWith(removedId + "|")).ToList()) focusIndex.Remove(key);
            }
            Config.Update(s => s.Workspaces.RemoveAll(w => w.Id == removedId), "Workspaces");
            ScheduleArrange();
            QueueChanged();
            QueueWindowsChanged();
        }

        public void Rename(int index, string name)
        {
            var clean = CleanName(name);
            var cfg = Config.Current.Workspaces;
            if (clean == null || index < 0 || index >= cfg.Count || cfg[index].Name == clean) return;
            var id = cfg[index].Id;
            Config.Update(s => { var w = s.Workspaces.FirstOrDefault(x => x.Id == id); if (w != null) w.Name = clean; }, "Workspaces");
        }

        public LayoutMode GetLayout(int index)
        {
            var cfg = Config.Current.Workspaces;
            return index >= 0 && index < cfg.Count ? Layouts.Parse(cfg[index].Layout) : LayoutMode.Float;
        }

        public void SetLayout(int index, LayoutMode mode)
        {
            var cfg = Config.Current.Workspaces;
            if (index < 0 || index >= cfg.Count) return;
            var id = cfg[index].Id;
            var name = Layouts.Name(mode);
            if (cfg[index].Layout == name) return;
            Log.Info("Workspace " + (index + 1) + " layout: " + name);
            Config.Update(s => { var w = s.Workspaces.FirstOrDefault(x => x.Id == id); if (w != null) w.Layout = name; }, "Workspaces");
            ScheduleArrange();
            QueueChanged();
        }

        public void SendToWorkspace(IntPtr hwnd, int index)
        {
            if (!started || hwnd == IntPtr.Zero) return;
            // A dialog stands for its main window: the window goes with its dialogs.
            var w = MainOf(TrackedRoot(hwnd));
            if (w == null) return;
            SyncWorkspaces();
            RefreshSticky();
            var h = w.Hwnd;
            var m = model.Get(h);
            if (m == null || index < 0 || index >= model.Count || m.Workspace == model.IdAt(index)) return;
            if (m.Sticky)
            {
                LogOnce("sticky-send:" + h, "Wm: " + Describe(w) + " is shown on every workspace (always on top, or Vaela cannot hide it), so it is not sent anywhere");
                return;
            }
            var fg = Native.GetForegroundWindow();
            bool active = fg == h || lastActive == h || (fg != IntPtr.Zero && Native.GetAncestor(fg, Native.GA_ROOTOWNER) == h);
            var plan = new WmPlan();
            foreach (var d in OwnedMembers(h))
            {
                var p = model.Send(d, index, null);
                plan.Hide.AddRange(p.Hide);
                plan.Show.AddRange(p.Show);
            }
            var main = model.Send(h, index, Usable);
            plan.Hide.AddRange(main.Hide);
            plan.Show.AddRange(main.Show);
            plan.Activate = main.Activate;
            Execute(plan);
            if (active && plan.Hide.Contains(h) && plan.Activate != IntPtr.Zero) ActivateSoon(plan.Activate);
            if (lastActive == h && plan.Hide.Contains(h)) lastActive = IntPtr.Zero;
            Log.Info("Wm: sent " + Describe(w) + " to workspace " + (index + 1));
            ScheduleArrange();
            QueueChanged();
            QueueWindowsChanged();
        }

        public void Arrange() { ScheduleArrange(); }

        // Rescue: every window Vaela hid is shown and joins the current workspace.
        public void ShowAllWindows()
        {
            if (!started) { HiddenWindows.RestoreAll(); ParkedWindows.RestoreAll(); return; }
            RefreshSticky();
            var plan = model.GatherAll();
            Execute(plan);
            var rest = windows.Keys.Concat(followerOwner.Keys).Where(HiddenWindows.IsHidden).Distinct().ToList();
            if (rest.Count > 0) HiddenWindows.ShowMany(rest);
            HiddenWindows.RestoreAll();
            foreach (var w in windows.Values) w.HidePending = false;
            if (!ArrangingAllowed) UnparkAll();
            Log.Info("Wm: showed all windows on workspace " + (Current + 1));
            ScheduleArrange();
            QueueChanged();
            QueueWindowsChanged();
        }

        // ---- Workspace plumbing --------------------------------------------------------------

        // Brings the model's workspace list in line with the settings (they are the authority).
        void SyncWorkspaces()
        {
            var ids = Config.Current.Workspaces.Select(w => w.Id).ToList();
            RefreshSticky();
            var plan = model.Reconcile(ids, Usable);
            if (plan.IsEmpty) return;
            Execute(plan);
            if (plan.Switched)
            {
                if (plan.Activate != IntPtr.Zero) ActivateSoon(plan.Activate);
                AfterSwitch(plan);
            }
        }

        void AfterSwitch(WmPlan plan)
        {
            Log.Info("Workspace " + (plan.From + 1) + " -> " + (plan.To + 1));
            ScheduleArrange();
            RaiseSwitched(plan.From, plan.To);
            QueueChanged();
            QueueWindowsChanged();
        }

        // Hides and shows what a plan says, skipping windows Vaela must leave alone.
        void Execute(WmPlan plan)
        {
            var now = DateTime.UtcNow;
            var hide = new List<IntPtr>();
            foreach (var h in plan.Hide)
            {
                WmWindow w;
                if (!windows.TryGetValue(h, out w) || w.AppHidden || w.Cloaked) continue;
                if (!Native.IsWindow(h) || !Native.IsWindowVisible(h) || HiddenWindows.IsHidden(h)) continue;
                if (w.Elevated || w.Unhideable) { model.SetSticky(h, true); continue; }
                hide.Add(h);
            }
            if (hide.Count > 0)
            {
                var followers = CollectFollowers(new HashSet<IntPtr>(hide));
                foreach (var h in hide)
                {
                    var w = windows[h];
                    w.ExpectHideUntil = now.AddMilliseconds(1500);
                    w.ExpectShowUntil = DateTime.MinValue;
                    w.HidePending = true;
                    w.HideSeen = false;
                    w.HideRequestedAt = now;
                }
                // A window Windows refuses to hide (a more privileged process's) is not left recorded
                // as hidden: it stays on every workspace, like one VerifyHide finds still visible.
                var batch = hide.Concat(followers).ToList();
                var refused = HiddenWindows.HideMany(batch);
                // All of them back can also mean hidden.json could not be written (nothing hidden):
                // then none of them is taken for refused by Windows.
                bool allBack = refused.Count > 0 && refused.Count >= batch.Where(x => Native.IsWindow(x)).Distinct().Count();
                foreach (var h in refused)
                {
                    WmWindow w;
                    if (!windows.TryGetValue(h, out w) || !w.HidePending) continue;
                    // Refused outright while Vaela cannot even read its process's integrity level:
                    // UIPI, a more privileged process. Such a window is never retried.
                    if (!allBack && !w.Elevated && Native.IsWindow(h) && WmNative.IntegrityOf(w.Pid) < 0)
                    {
                        w.Elevated = true;
                        LogOnce("elevated:" + w.Pid, "Wm: Windows refused to hide " + Describe(w) + " (a more privileged process); it stays on every workspace");
                    }
                    CannotHide(w, now, false);
                }
                StartMaintenance();
            }
            var show = new List<IntPtr>();
            foreach (var h in plan.Show)
            {
                WmWindow w;
                if (!windows.TryGetValue(h, out w) || !HiddenWindows.IsHidden(h)) continue;
                // Its hide may still wait in a busy app's queue: this show lands behind it.
                if (w.HidePending && Native.IsWindowVisible(h)) w.LateHideUntil = now.AddSeconds(LateHideSeconds);
                w.ExpectShowUntil = now.AddMilliseconds(1500);
                w.ExpectHideUntil = DateTime.MinValue;
                w.HidePending = false;
                show.Add(h);
                foreach (var f in w.Followers) if (HiddenWindows.IsHidden(f)) show.Add(f);
                foreach (var f in w.Followers) followerOwner.Remove(f);
                w.Followers.Clear();
            }
            if (show.Count > 0) HiddenWindows.ShowMany(show);
        }

        // Owned windows (tool palettes, floating panels) that are not workspace members themselves
        // go with their owner: Windows does not hide them when the owner is hidden.
        List<IntPtr> CollectFollowers(HashSet<IntPtr> owners)
        {
            var result = new List<IntPtr>();
            foreach (var h in WindowUtil.TopLevelWindows())
            {
                if (owners.Contains(h) || windows.ContainsKey(h) || followerOwner.ContainsKey(h)) continue;
                if (!Native.IsWindowVisible(h)) continue;
                var o = Native.GetWindow(h, Native.GW_OWNER);
                IntPtr root = IntPtr.Zero;
                for (int i = 0; i < 8 && o != IntPtr.Zero; i++)
                {
                    if (owners.Contains(o)) { root = o; break; }
                    o = Native.GetWindow(o, Native.GW_OWNER);
                }
                if (root == IntPtr.Zero || WindowUtil.IsOwnProcess(h) || WindowUtil.IsShellClass(WindowUtil.ClassName(h))) continue;
                result.Add(h);
                followerOwner[h] = root;
                windows[root].Followers.Add(h);
            }
            return result;
        }

        // Topmost windows, and windows Vaela cannot hide, are on every workspace.
        void RefreshSticky()
        {
            var now = DateTime.UtcNow;
            foreach (var w in windows.Values)
            {
                // A window that would not hide gets another chance after a minute, twice as long
                // after each failure in a row (never an elevated one).
                if (w.Unhideable && !w.Elevated && (now - w.UnhideableAt).TotalSeconds >= RetrySeconds(w.UnhideableCount)) w.Unhideable = false;
                bool sticky = IsSticky(w);
                // A window Vaela hid stays where it is until it is shown again.
                if (sticky && HiddenWindows.IsHidden(w.Hwnd)) continue;
                model.SetSticky(w.Hwnd, sticky);
            }
        }

        bool IsSticky(WmWindow w) { return w.Elevated || w.Unhideable || WindowUtil.IsTopmost(w.Hwnd); }

        // A window worth activating after a switch.
        bool Usable(IntPtr h)
        {
            WmWindow w;
            if (!windows.TryGetValue(h, out w) || w.AppHidden || w.Cloaked) return false;
            return Native.IsWindow(h) && !Native.IsIconic(h);
        }

        bool Listed(WmWindow w)
        {
            return !w.AppHidden && !w.Cloaked && Native.IsWindow(w.Hwnd) && !IsTransientWindow(w.Hwnd);
        }

        string TitleOf(WmWindow w)
        {
            var t = WindowUtil.Title(w.Hwnd);
            if (t.Length > 0) w.Title = t;
            if (w.Title.Length > 0) return w.Title;
            return w.AppId.Length > 0 ? w.AppId : "Window";
        }

        // The tracked window for a handle: itself, its root, or the window that owns it.
        WmWindow TrackedRoot(IntPtr hwnd)
        {
            WmWindow w;
            var root = Native.GetAncestor(hwnd, Native.GA_ROOT);
            if (root == IntPtr.Zero) root = hwnd;
            if (windows.TryGetValue(root, out w)) return w;
            w = TryTrack(root, true);
            if (w != null) return w;
            var owner = Native.GetAncestor(root, Native.GA_ROOTOWNER);
            if (owner != IntPtr.Zero && windows.TryGetValue(owner, out w)) return w;
            return null;
        }

        // Upstream's transient windows: dialogs and other windows owned by another. An owner that is
        // invisible (and not hidden by Vaela) or has no size is a hidden helper window: the owned
        // window is then the application's main window.
        bool IsTransientWindow(IntPtr h)
        {
            var owner = Native.GetWindow(h, Native.GW_OWNER);
            if (owner == IntPtr.Zero) return false;
            if (!Native.IsWindowVisible(owner) && !HiddenWindows.IsHidden(owner) && !windows.ContainsKey(owner)) return false;
            var r = WindowUtil.RawRect(owner);
            return r.Width > 1 && r.Height > 1;
        }

        // ---- Decisions (pure, shared with the tests) -------------------------------------------

        // How long a window Vaela gave up hiding or moving waits for its next try: a minute, twice
        // as long after each failure in a row, at most half an hour.
        public static double RetrySeconds(int failures)
        {
            double s = 60;
            for (int i = 1; i < failures && s < 1800; i++) s *= 2;
            return Math.Min(s, 1800);
        }

        // Hides and moves are posted to the window's thread, which carries them out (in order) when
        // it next reads its messages: a busy thread gets to them late. A follow-up check waits,
        // asks the thread whether it is answering (WmNative.Probe), or gives up.
        public const int FollowWait = 0, FollowProbe = 1, FollowGiveUp = 2;
        public const int ProbeNone = 0, ProbeInFlight = -1;   // besides WmNative.Probe's answers
        public const double AnswerGraceMs = 500, ReprobeMs = 1000;
        const double HidePatienceMs = 1500, MovePatienceMs = 1000, SettleWaitMs = 10000;
        const uint ProbeTimeoutMs = 2000;
        const int LateHideSeconds = 30;

        // age: ms since the request; patience: how long a responsive window may take; hung:
        // IsHungAppWindow; probe: the newest probe sent since the request (ProbeNone, ProbeInFlight
        // or a WmNative.Probe answer), its answer back `since` ms ago. Vaela gives up only when
        // Windows shields the window from it, or when its thread answered and had time to act; a
        // busy or hung window is waited for, and asked again every second.
        public static int FollowUp(double age, double patience, bool hung, int probe, double since)
        {
            if (age < patience) return FollowWait;
            if (probe == WmNative.ProbeRefused) return FollowGiveUp;
            if (probe == WmNative.ProbeAnswered) return since >= AnswerGraceMs ? FollowGiveUp : FollowWait;
            if (probe == ProbeInFlight || hung) return FollowWait;
            if (probe == WmNative.ProbeNoAnswer && since < ReprobeMs) return FollowWait;
            return FollowProbe;
        }

        // Whether a window that went invisible was hidden by Vaela rather than by its app: Vaela
        // recorded it, or a hide or show of Vaela's may still arrive (a switch moments ago, or a
        // show Vaela posted behind a hide that a busy app got to late).
        public static bool HiddenByVaela(bool recorded, DateTime now, DateTime expectHideUntil, DateTime expectShowUntil, DateTime lateHideUntil)
        {
            return recorded || now < expectHideUntil || now < expectShowUntil || now < lateHideUntil;
        }

        // What JoinCurrent does with Vaela's hidden-window record of a window that joins the current
        // workspace. While Vaela's last hide of it is not seen carried out, that hide may still wait
        // in its app's queue, or may just have run before Vaela heard of the show (a hung app's
        // window that Windows showed again when the app woke up): a show posted now lands behind it,
        // and that hide is Vaela's late one, never its app's. Once Vaela's hide was seen done, a
        // visible window gets the show anyway (harmless) and an invisible one was hidden again by
        // its app: only the record goes.
        public const int JoinNoRecord = 0, JoinShow = 1, JoinShowLate = 2, JoinForget = 3;
        public static int JoinRecord(bool recorded, bool visible, bool hideSeen)
        {
            if (!recorded) return JoinNoRecord;
            if (!hideSeen) return JoinShowLate;
            return visible ? JoinShow : JoinForget;
        }

        // Dropping a dragged window on another tile swaps the two only when the dragged window is a
        // tile itself (the last arrange laid it out): a dialog, a fixed-size window or one Vaela
        // cannot move is no part of the layout.
        public static bool SwapsOnDrop(bool laidOut, bool parked, bool eligible) { return laidOut && !parked && eligible; }

        // While Vaela's own move of a window settles: whether the window went to another monitor
        // than the one Vaela sent it to (and not back to the one it came from), so someone else
        // moved it there (Win+Shift+arrow). Monitor ids, null for a place on no monitor (parking).
        public static bool LeftForOtherMonitor(string to, string sentTo, string cameFrom, string home, bool parked)
        {
            return !parked && to != null && sentTo != null && to != sentTo && to != home && to != cameFrom;
        }

        // Tests only: a made-up window, tracked without asking Windows anything about it.
        internal void AddForTests(WmWindow w) { windows[w.Hwnd] = w; }

        // ---- Small helpers -------------------------------------------------------------------

        // Trimmed, at most 80 characters; null when nothing is left.
        public static string CleanName(string name)
        {
            var s = (name ?? "").Trim();
            if (s.Length == 0) return null;
            return s.Length > 80 ? s.Substring(0, 80).TrimEnd() : s;
        }

        DispatcherTimer Timer(int ms, Action tick)
        {
            var t = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += delegate
            {
                if (!started) { t.Stop(); return; }
                try { tick(); } catch (Exception e) { LogError("timer", e); }
            };
            return t;
        }

        // Runs a once, ms from now, on the UI thread (cancelled by Stop).
        void After(int ms, Action a)
        {
            var t = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += delegate
            {
                t.Stop();
                oneShots.Remove(t);
                if (!started) return;
                try { a(); } catch (Exception e) { LogError("delayed action", e); }
            };
            oneShots.Add(t);
            t.Start();
        }

        // Activates a window once it is visible again (showing is asynchronous).
        void ActivateSoon(IntPtr h)
        {
            After(60, delegate
            {
                if (!Native.IsWindow(h)) return;
                if (Native.IsWindowVisible(h)) { WindowUtil.Activate(h); return; }
                After(150, delegate { if (Native.IsWindow(h) && Native.IsWindowVisible(h)) WindowUtil.Activate(h); });
            });
        }

        void QueueChanged() { if (started && !changedTimer.IsEnabled) changedTimer.Start(); }
        void QueueWindowsChanged() { if (started && !windowsTimer.IsEnabled) windowsTimer.Start(); }

        void RaiseSwitched(int from, int to)
        {
            var h = WorkspaceSwitched;
            if (h == null) return;
            foreach (Action<int, int> d in h.GetInvocationList())
            {
                try { d(from, to); } catch (Exception e) { Log.Error("Wm.WorkspaceSwitched handler", e); }
            }
        }

        static void Raise(Action h, string what)
        {
            if (h == null) return;
            foreach (Action d in h.GetInvocationList())
            {
                try { d(); } catch (Exception e) { Log.Error(what + " handler", e); }
            }
        }

        void LogOnce(string key, string message)
        {
            if (logged.Count > 2000) logged.Clear();
            if (logged.Add(key)) Log.Info(message);
        }

        // Errors in event callbacks are logged, at most 20 a minute.
        void LogError(string what, Exception e)
        {
            var now = DateTime.UtcNow;
            if ((now - errorWindow).TotalMinutes >= 1) { errorWindow = now; errorBudget = 20; }
            if (errorBudget-- > 0) Log.Error("Wm: " + what, e);
        }

        static string Key(string workspace, string monitor) { return workspace + "|" + monitor; }
    }
}
