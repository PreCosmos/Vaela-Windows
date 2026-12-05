// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Vaela.Wm
{
    internal sealed partial class WmManager
    {
        // Event ranges (each range is one hook): foreground, move/size, minimize, destroy/show/hide,
        // location/name, cloak/uncloak.
        static readonly uint[][] HookRanges = {
            new[] { Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND },
            new[] { Native.EVENT_SYSTEM_MOVESIZESTART, Native.EVENT_SYSTEM_MOVESIZEEND },
            new[] { Native.EVENT_SYSTEM_MINIMIZESTART, Native.EVENT_SYSTEM_MINIMIZEEND },
            new[] { Native.EVENT_OBJECT_DESTROY, Native.EVENT_OBJECT_HIDE },
            new[] { Native.EVENT_OBJECT_LOCATIONCHANGE, Native.EVENT_OBJECT_NAMECHANGE },
            new[] { Native.EVENT_OBJECT_CLOAKED, Native.EVENT_OBJECT_UNCLOAKED },
        };

        readonly List<IntPtr> hooks = new List<IntPtr>();
        WinEventProc hookProc; // kept referenced for as long as the hooks live

        void InstallHooks()
        {
            hookProc = OnWinEvent;
            foreach (var r in HookRanges)
            {
                var h = Native.SetWinEventHook(r[0], r[1], IntPtr.Zero, hookProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS);
                if (h == IntPtr.Zero) Log.Warn("Wm: SetWinEventHook 0x" + r[0].ToString("X") + " failed (" + Marshal.GetLastWin32Error() + "); relying on the periodic check");
                else hooks.Add(h);
            }
        }

        void RemoveHooks()
        {
            foreach (var h in hooks)
            {
                try { Native.UnhookWinEvent(h); } catch (Exception e) { Log.Error("Wm: UnhookWinEvent", e); }
            }
            hooks.Clear();
        }

        // Out-of-context WinEvents arrive on the UI thread through its message loop. Location changes
        // come constantly (the pointer is one), so filter first and keep the rest cheap.
        void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (!started || hwnd == IntPtr.Zero) return;
            try
            {
                switch (evt)
                {
                    case Native.EVENT_OBJECT_LOCATIONCHANGE:
                        if (idObject == Native.OBJID_WINDOW && idChild == Native.CHILDID_SELF) OnLocation(hwnd);
                        break;
                    case Native.EVENT_OBJECT_NAMECHANGE:
                        if (idObject == Native.OBJID_WINDOW && idChild == Native.CHILDID_SELF) OnName(hwnd);
                        break;
                    case Native.EVENT_SYSTEM_FOREGROUND:
                        OnForeground(hwnd);
                        break;
                    case Native.EVENT_OBJECT_SHOW:
                        if (idObject == Native.OBJID_WINDOW && idChild == Native.CHILDID_SELF) OnShow(hwnd);
                        break;
                    case Native.EVENT_OBJECT_HIDE:
                        if (idObject == Native.OBJID_WINDOW && idChild == Native.CHILDID_SELF) OnHide(hwnd);
                        break;
                    case Native.EVENT_OBJECT_DESTROY:
                        if (idObject == Native.OBJID_WINDOW && idChild == Native.CHILDID_SELF) OnDestroy(hwnd);
                        break;
                    case Native.EVENT_SYSTEM_MINIMIZESTART:
                    case Native.EVENT_SYSTEM_MINIMIZEEND:
                        OnMinimize(hwnd);
                        break;
                    case Native.EVENT_SYSTEM_MOVESIZESTART:
                        OnMoveSizeStart(hwnd);
                        break;
                    case Native.EVENT_SYSTEM_MOVESIZEEND:
                        OnMoveSizeEnd(hwnd);
                        break;
                    case Native.EVENT_OBJECT_CLOAKED:
                    case Native.EVENT_OBJECT_UNCLOAKED:
                        if (idObject == Native.OBJID_WINDOW) OnCloak(hwnd, evt == Native.EVENT_OBJECT_CLOAKED);
                        break;
                }
            }
            catch (Exception e) { LogError("event 0x" + evt.ToString("X"), e); }
        }

        // ---- Tracking ------------------------------------------------------------------------

        // Starts tracking an application window: it joins the current workspace.
        WmWindow TryTrack(IntPtr h, bool announce)
        {
            WmWindow w;
            if (h == IntPtr.Zero) return null;
            if (windows.TryGetValue(h, out w)) return w;
            if (followerOwner.ContainsKey(h) || !WindowUtil.IsAppWindow(h)) return null;
            w = new WmWindow(h) { Pid = WindowUtil.ProcessId(h), Class = WindowUtil.ClassName(h), Title = WindowUtil.Title(h) };
            w.AppId = SafeAppId(h);
            w.Elevated = WmNative.Outranks(w.Pid);
            windows[h] = w;
            candidates.Remove(h);
            model.Join(h, IsSticky(w));
            if (w.Elevated)
                LogOnce("elevated:" + w.Pid, "Wm: " + Describe(w) + " runs as administrator, so Vaela cannot move or hide it; it stays on every workspace");
            if (announce)
            {
                QueueChanged();
                QueueWindowsChanged();
                ScheduleArrange();
            }
            return w;
        }

        void Untrack(IntPtr h)
        {
            WmWindow w;
            if (!windows.TryGetValue(h, out w)) return;
            windows.Remove(h);
            model.Leave(h);
            lastTargets.Remove(h);
            candidates.Remove(h);
            if (HiddenWindows.IsHidden(h)) HiddenWindows.Forget(h);
            foreach (var f in w.Followers)
            {
                followerOwner.Remove(f);
                // An owned window that outlived its owner is shown again.
                if (!HiddenWindows.IsHidden(f)) continue;
                if (Native.IsWindow(f)) HiddenWindows.Show(f); else HiddenWindows.Forget(f);
            }
            w.Followers.Clear();
            if (lastActive == h) lastActive = IntPtr.Zero;
            if (interacting == h) interacting = IntPtr.Zero;
            if (w.Parked) { w.Parked = false; SaveParked(); }
            QueueChanged();
            QueueWindowsChanged();
            ScheduleArrange();
        }

        // A window that was shown may only become an application window a moment later (a title,
        // a style or an uncloak still to come): look at it again for a few seconds.
        void AddCandidate(IntPtr h)
        {
            if (candidates.ContainsKey(h) || candidates.Count > 200 || !Native.IsWindowVisible(h) || WindowUtil.IsOwnProcess(h)) return;
            if (WindowUtil.IsShellClass(WindowUtil.ClassName(h))) return;
            candidates[h] = DateTime.UtcNow.AddSeconds(3);
            StartMaintenance();
        }

        // A window Vaela or its app had hidden became visible on its own: it joins the current
        // workspace, and the owned windows Vaela hid with it come back too (Windows does not show
        // them with their owner).
        void JoinCurrent(WmWindow w)
        {
            var h = w.Hwnd;
            // A show goes after Vaela's hide in case its app has not got to it yet, or got to it just
            // before Vaela heard of this show (Windows hid a hung app's window behind a ghost, say):
            // forgetting the record then would leave the window hidden with none. The record goes
            // either way, unless the show could not even be posted (ShowMany keeps it then).
            int step = JoinRecord(HiddenWindows.IsHidden(h), Native.IsWindowVisible(h), w.HideSeen);
            if (step == JoinShowLate) w.LateHideUntil = DateTime.UtcNow.AddSeconds(LateHideSeconds);
            if (step == JoinShow || step == JoinShowLate) HiddenWindows.ShowMany(new[] { h });
            else if (step == JoinForget) HiddenWindows.Forget(h);
            w.HidePending = false;
            var back = w.Followers.Where(HiddenWindows.IsHidden).ToList();
            foreach (var f in w.Followers) followerOwner.Remove(f);
            w.Followers.Clear();
            if (back.Count > 0) HiddenWindows.ShowMany(back);
            model.JoinCurrent(h, IsSticky(w));
            QueueChanged();
            QueueWindowsChanged();
            ScheduleArrange();
        }

        static string SafeAppId(IntPtr h)
        {
            try { return WindowUtil.AppId(h) ?? ""; }
            catch { return ""; }
        }

        // Store apps' frames find their app's process only once its content is attached.
        string AppIdOf(WmWindow w)
        {
            if (w.AppId.Length == 0 || string.Equals(w.AppId, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
            {
                var id = SafeAppId(w.Hwnd);
                if (id.Length > 0) w.AppId = id;
            }
            return w.AppId;
        }

        // How the log names a window: its application, not its title (titles name documents).
        static string Describe(WmWindow w)
        {
            return "a window of " + (w.AppId.Length > 0 ? w.AppId : "class " + w.Class);
        }

        // ---- Event handlers ------------------------------------------------------------------

        void OnShow(IntPtr h)
        {
            WmWindow w;
            if (windows.TryGetValue(h, out w))
            {
                QueueWindowsChanged();
                var now = DateTime.UtcNow;
                bool late = now < w.LateHideUntil;
                w.LateHideUntil = DateTime.MinValue;
                if (now < w.ExpectShowUntil || late)
                {
                    // Vaela showed it: a switch, or the show it posted behind a hide a busy app got to
                    // late (a hide event of an earlier switch may have marked it app-hidden).
                    w.ExpectShowUntil = DateTime.MinValue;
                    if (w.AppHidden) { w.AppHidden = false; QueueChanged(); }
                    // Late: it may have left the current workspace meanwhile.
                    if (late && !HiddenWindows.IsHidden(h) && !model.IsShown(h)) JoinCurrent(w);
                    // Showing is asynchronous: an arrange since the switch may have left it out.
                    ScheduleArrange();
                    return;
                }
                if (HiddenWindows.IsHidden(h) || w.AppHidden)
                {
                    // Shown by its app (from its tray icon, say) while hidden: it joins the current workspace.
                    w.AppHidden = false;
                    JoinCurrent(w);
                }
                return;
            }
            IntPtr owner;
            if (followerOwner.TryGetValue(h, out owner))
            {
                // An owned window Vaela hid with its owner came back on its own: let it go.
                if (HiddenWindows.IsHidden(h)) HiddenWindows.Forget(h);
                followerOwner.Remove(h);
                WmWindow o;
                if (windows.TryGetValue(owner, out o)) o.Followers.Remove(h);
                return;
            }
            if (Native.GetAncestor(h, Native.GA_ROOT) != h) return;
            if (TryTrack(h, true) == null) AddCandidate(h);
        }

        void OnHide(IntPtr h)
        {
            WmWindow w;
            if (!windows.TryGetValue(h, out w)) return;
            QueueWindowsChanged();
            var now = DateTime.UtcNow;
            bool recorded = HiddenWindows.IsHidden(h);
            if (recorded && !Native.IsHungAppWindow(h)) { w.HideSeen = true; w.UnhideableCount = 0; }
            // Vaela hid it, or this is the hide of a switch that Vaela has already undone, or one a
            // busy app got to late with Vaela's show right behind it.
            if (HiddenByVaela(recorded, now, w.ExpectHideUntil, w.ExpectShowUntil, w.LateHideUntil)) { w.HidePending = false; return; }
            if (w.AppHidden || Native.IsWindowVisible(h)) return;
            // Its app hid it (to the tray, say): out of layouts until it is shown again.
            w.AppHidden = true;
            QueueChanged();
            ScheduleArrange();
        }

        void OnDestroy(IntPtr h)
        {
            candidates.Remove(h);
            if (windows.ContainsKey(h)) { Untrack(h); return; }
            IntPtr owner;
            if (followerOwner.TryGetValue(h, out owner))
            {
                followerOwner.Remove(h);
                WmWindow o;
                if (windows.TryGetValue(owner, out o)) o.Followers.Remove(h);
                HiddenWindows.Forget(h);
            }
        }

        void OnMinimize(IntPtr h)
        {
            if (!windows.ContainsKey(h)) return;
            QueueWindowsChanged();
            ScheduleArrange();
        }

        void OnForeground(IntPtr h)
        {
            QueueWindowsChanged();
            ScheduleArrange(); // upstream re-arranges on every activation
            WmWindow w;
            if (!windows.TryGetValue(h, out w))
            {
                if (Native.GetAncestor(h, Native.GA_ROOT) != h) return;
                w = TryTrack(h, true);
                if (w == null) return;
            }
            if (w.AppHidden || HiddenWindows.IsHidden(h)) return;
            // A dialog must not replace its parent's column as the strip's focus.
            if (IsTransientWindow(h)) return;
            lastActive = h;
            model.Touch(h);
            var m = model.Get(h);
            if (m != null && !m.Sticky && m.Workspace == model.CurrentId)
            {
                var mon = HomeOf(w);
                if (mon != null) focused[Key(model.CurrentId, mon.Id)] = h;
            }
        }

        void OnName(IntPtr h)
        {
            WmWindow w;
            if (windows.TryGetValue(h, out w))
            {
                var t = WindowUtil.Title(h);
                if (t != w.Title) { w.Title = t; QueueChanged(); }
                return;
            }
            if (candidates.ContainsKey(h) && TryTrack(h, true) != null) candidates.Remove(h);
        }

        void OnLocation(IntPtr h)
        {
            WmWindow w;
            if (!windows.TryGetValue(h, out w)) return;
            QueueWindowsChanged();
            if (h == interacting) { InteractionStep(w); return; }
            var now = DateTime.UtcNow;
            if (now < w.RestoreUntil && !Native.IsZoomed(h))
            {
                // It left the maximized state Vaela took it out of: now its tile can be applied.
                w.RestoreUntil = DateTime.MinValue;
                ScheduleArrange();
                return;
            }
            if (now < w.ExpectMoveUntil)
            {
                // Vaela's own move settling, unless the window went to another monitor than the one
                // Vaela sent it to: Win+Shift+arrow right after an arrange is the user's move.
                if (w.Applied.HasValue && !w.AppHidden && !w.Cloaked && !Native.IsIconic(h) && !HiddenWindows.IsHidden(h))
                {
                    var moved = WindowUtil.Bounds(h);
                    var to = MonitorShowing(moved);
                    if (LeftForOtherMonitor(IdOf(to), IdOf(MonitorShowing(w.Applied.Value)), IdOf(MonitorShowing(w.BeforeApply)), w.Home, w.Parked))
                    {
                        w.Settled = moved; // Settle must not put it back before the arrange
                        Rehome(w, to);
                        ScheduleArrange();
                    }
                }
                return;
            }
            if (w.AppHidden || w.Cloaked || Native.IsIconic(h) || HiddenWindows.IsHidden(h)) return;
            // Going full screen (or back to its tile) takes a window out of the layout or back into
            // it (upstream fullScreenChanged).
            bool fs = LooksFullscreen(w);
            if (fs != w.WasFullscreen) { w.WasFullscreen = fs; ScheduleArrange(); }
            var b = WindowUtil.Bounds(h);
            if (w.Applied.HasValue && WmLayout.Near(b, w.Applied.Value, 2))
            {
                // Where Vaela put it. One Vaela gave up on got there after all (its app was busy):
                // it can be moved, so it is laid out again.
                if (w.Unmovable && !w.Elevated)
                {
                    w.Unmovable = false;
                    w.MoveFailures = 0;
                    w.UnmovableCount = 0;
                    QueueChanged();
                    ScheduleArrange();
                }
                return;
            }
            // Moved onto another monitor by something other than Vaela or a drag (Win+Shift+arrow,
            // the app itself): it joins that monitor's layout (upstream outputChanged).
            var mon = MonitorShowing(b);
            if (mon != null && w.Home != null && mon.Id != w.Home && !w.Parked)
            {
                Rehome(w, mon);
                ScheduleArrange();
            }
        }

        void OnMoveSizeStart(IntPtr h)
        {
            if (!windows.ContainsKey(h)) return;
            interacting = h;
            interactStart = WindowUtil.Bounds(h);
            interactResized = false;
            interactSince = DateTime.UtcNow;
        }

        void OnMoveSizeEnd(IntPtr h)
        {
            WmWindow w;
            if (!windows.TryGetValue(h, out w)) return;
            QueueWindowsChanged();
            if (h != interacting) { ScheduleArrange(); return; }
            interacting = IntPtr.Zero;
            EndInteraction(w);
        }

        // While the user drags a tiled window's edge, its neighbours follow (upstream
        // interactiveMoveResizeStepped); the window itself is left alone until the drag ends.
        void InteractionStep(WmWindow w)
        {
            var b = WindowUtil.Bounds(w.Hwnd);
            bool dw = Math.Abs(b.Width - interactStart.Width) > 2, dh = Math.Abs(b.Height - interactStart.Height) > 2;
            // A window dragged onto a monitor with another scale changes size too: that is a move.
            if ((dw || dh) && !interactResized && MonitorShowing(b) != MonitorShowing(interactStart)) return;
            if (dw || dh) interactResized = true;
            if (!interactResized || CurrentMode() == LayoutMode.Float) return;
            RememberResize(w, dw ? b.Width : double.NaN, dh ? b.Height : double.NaN);
            ScheduleArrange();
        }

        void OnCloak(IntPtr h, bool cloaked)
        {
            WmWindow w;
            if (windows.TryGetValue(h, out w))
            {
                if (w.Cloaked == cloaked) return;
                w.Cloaked = cloaked;
                // Back from another Windows virtual desktop while its Vaela workspace is hidden.
                if (!cloaked) HideIfElsewhere(w);
                QueueChanged();
                QueueWindowsChanged();
                ScheduleArrange();
                return;
            }
            if (cloaked || Native.GetAncestor(h, Native.GA_ROOT) != h) return;
            if (TryTrack(h, true) == null) AddCandidate(h);
        }

        void HideIfElsewhere(WmWindow w)
        {
            var m = model.Get(w.Hwnd);
            if (m == null || m.Sticky || m.Workspace == model.CurrentId) return;
            var plan = new WmPlan();
            plan.Hide.Add(w.Hwnd);
            Execute(plan);
        }

        // Every 2.5 s: forget dead windows and pick up whatever the events missed.
        void Sweep()
        {
            var now = DateTime.UtcNow;
            foreach (var h in windows.Keys.ToList()) if (!Native.IsWindow(h)) Untrack(h);
            foreach (var f in followerOwner.Keys.ToList()) if (!Native.IsWindow(f)) OnDestroy(f);
            if (interacting != IntPtr.Zero && (!Native.IsWindow(interacting) || (now - interactSince).TotalMinutes > 5)) interacting = IntPtr.Zero;
            foreach (var w in windows.Values.ToList())
            {
                var h = w.Hwnd;
                bool visible = Native.IsWindowVisible(h), hidden = HiddenWindows.IsHidden(h);
                if (visible && (w.AppHidden || (hidden && !w.HidePending && now > w.ExpectHideUntil)))
                {
                    w.AppHidden = false;
                    JoinCurrent(w); // shown again without an event Vaela saw
                }
                else if (!visible && !w.AppHidden && !HiddenByVaela(hidden, now, w.ExpectHideUntil, w.ExpectShowUntil, w.LateHideUntil))
                {
                    w.AppHidden = true;
                    QueueChanged();
                    ScheduleArrange();
                }
                bool cloaked = WindowUtil.IsCloaked(h);
                if (cloaked != w.Cloaked) OnCloak(h, cloaked);
                var title = WindowUtil.Title(h);
                if (title.Length > 0 && title != w.Title) { w.Title = title; QueueChanged(); }
            }
            foreach (var h in WindowUtil.TopLevelWindows())
            {
                if (windows.ContainsKey(h) || followerOwner.ContainsKey(h) || !Native.IsWindowVisible(h)) continue;
                TryTrack(h, true);
            }
        }

        // ---- Is a window's thread answering? -------------------------------------------------

        // Asks the window's thread a question that does nothing (WmNative.Probe) on a pool thread;
        // the answer comes back on the UI thread and wakes the follow-up checks. One at a time.
        void StartProbe(WmWindow w)
        {
            if (w.Probing || !started) return;
            w.Probing = true;
            w.ProbeSentAt = DateTime.UtcNow;
            var h = w.Hwnd;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    int answer = WmNative.ProbeNoAnswer;
                    try { answer = WmNative.Probe(h, ProbeTimeoutMs); }
                    catch (Exception e) { Log.Error("Wm: asking a window whether it answers", e); }
                    Services.OnUi(delegate
                    {
                        w.Probing = false;
                        w.ProbeResult = answer;
                        w.ProbeDoneAt = DateTime.UtcNow;
                        StartMaintenance();
                    });
                }
                catch (Exception e) { Log.Error("Wm: passing on a window's answer", e); }
            });
        }

        // The newest probe that tells about a request Vaela made at `request` (ProbeNone when none
        // was sent since, ProbeInFlight, or its answer), and how long ago its answer came back.
        static int ProbeFor(WmWindow w, DateTime request, DateTime now, out double since)
        {
            since = (now - w.ProbeDoneAt).TotalMilliseconds;
            if (w.Probing) return ProbeInFlight;
            if (w.ProbeSentAt < request) return ProbeNone;
            return w.ProbeResult;
        }

        // ---- Other tiling managers -----------------------------------------------------------

        // Process name -> display name. Upstream suspends Karousel; on Windows these are the tilers
        // that would fight Vaela over the same windows. Vaela never touches them.
        static readonly string[][] Tilers = {
            new[] { "komorebi", "komorebi" }, new[] { "glazewm", "GlazeWM" }, new[] { "FancyWM", "FancyWM" },
            new[] { "workspacer", "workspacer" }, new[] { "Whim", "Whim" }, new[] { "Whim.Runner", "Whim" } };

        HashSet<string> runningTilers = new HashSet<string>();
        readonly HashSet<string> notifiedTilers = new HashSet<string>();
        bool tilerScanRunning, tilerChecked, tilerSuspended;

        void CheckTilers()
        {
            if (!started || tilerScanRunning) return;
            tilerScanRunning = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                HashSet<string> found = null;
                try { found = ScanTilers(); }
                catch (Exception e) { Log.Error("Wm: looking for other tiling managers", e); }
                Services.OnUi(delegate
                {
                    tilerScanRunning = false;
                    ApplyTilers(found ?? runningTilers);
                });
            });
        }

        static HashSet<string> ScanTilers()
        {
            var found = new HashSet<string>();
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    string name;
                    try { name = p.ProcessName; } catch { continue; }
                    foreach (var t in Tilers)
                        if (string.Equals(name, t[0], StringComparison.OrdinalIgnoreCase)) found.Add(t[1]);
                }
            }
            return found;
        }

        // Pure decision, shared with the tests: which tilers to announce now, and whether to pause.
        public static bool DecideTilers(ICollection<string> running, HashSet<string> notified, bool optionOn, List<string> announce)
        {
            notified.RemoveWhere(n => !running.Contains(n));
            if (!optionOn) return false;
            foreach (var name in running.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
                if (notified.Add(name) && announce != null) announce.Add(name);
            return running.Count > 0;
        }

        void ApplyTilers(HashSet<string> found)
        {
            if (!started) return;
            bool first = !tilerChecked;
            tilerChecked = true;
            runningTilers = found;
            EvaluateSuspension();
            if (first) ScheduleArrange();
        }

        void EvaluateSuspension()
        {
            var announce = new List<string>();
            bool suspend = DecideTilers(runningTilers, notifiedTilers, Config.Current.SuspendOtherTilers, announce);
            foreach (var name in announce) Services.Notify("Vaela", "Tiling is paused while " + name + " is running");
            if (suspend == tilerSuspended) return;
            tilerSuspended = suspend;
            if (suspend)
            {
                Log.Info("Wm: tiling paused while " + string.Join(", ", runningTilers.ToArray()) + " runs");
                UnparkAll();
            }
            else
            {
                Log.Info("Wm: tiling resumed");
                ScheduleArrange();
            }
        }

        // ---- Settings, monitors, pause -------------------------------------------------------

        Dictionary<string, double> knownWidths = new Dictionary<string, double>();

        void OnConfigChanged(string key)
        {
            if (!started) return;
            try
            {
                switch (key)
                {
                    case "*":
                        SyncWorkspaces();
                        ReseedChangedWidths();
                        EvaluateSuspension();
                        ScheduleArrange();
                        QueueChanged();
                        break;
                    case "Workspaces":
                        SyncWorkspaces();
                        ScheduleArrange();
                        QueueChanged();
                        break;
                    case "Gap":
                    case "Monitors":
                        ScheduleArrange();
                        QueueWindowsChanged();
                        break;
                    case "ScrollableWidths":
                        if (selfWidthUpdate) knownWidths = new Dictionary<string, double>(Config.Current.ScrollableWidths);
                        else { ReseedChangedWidths(); ScheduleArrange(); }
                        break;
                    case "SuspendOtherTilers":
                        EvaluateSuspension();
                        break;
                    case "Backgrounds":
                        QueueChanged();
                        break;
                }
            }
            catch (Exception e) { LogError("settings change " + key, e); }
        }

        // Remembered widths edited outside Vaela's own resizing: windows of the apps whose width
        // changed take the new one (others keep their own, as upstream seeds each column once).
        void ReseedChangedWidths()
        {
            var now = Config.Current.ScrollableWidths ?? new Dictionary<string, double>();
            var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in knownWidths) { double v; if (!now.TryGetValue(kv.Key, out v) || v != kv.Value) changed.Add(kv.Key); }
            foreach (var kv in now) { double v; if (!knownWidths.TryGetValue(kv.Key, out v) || v != kv.Value) changed.Add(kv.Key); }
            knownWidths = new Dictionary<string, double>(now);
            if (changed.Count == 0) return;
            foreach (var w in windows.Values) if (changed.Contains(w.AppId)) w.ScrollWidthDip = 0;
        }

        void OnMonitorsChanged()
        {
            if (!started) return;
            try
            {
                // Windows whose monitor went away are arranged where they land.
                var ids = new HashSet<string>(Monitors.All.Select(m => m.Id));
                foreach (var w in windows.Values) if (w.Home != null && !ids.Contains(w.Home)) w.Home = null;
                ScheduleArrange();
                QueueWindowsChanged();
            }
            catch (Exception e) { LogError("monitor change", e); }
        }

        void OnPausedChanged()
        {
            if (!started) return;
            try
            {
                // Paused: windows stay where they are, but parked columns come back on screen.
                if (Services.Paused) UnparkAll(); else ScheduleArrange();
            }
            catch (Exception e) { LogError("pause", e); }
        }

        // Last words on a crash: parked columns come back on screen (HiddenWindows restores the rest).
        void OnCrash(object sender, UnhandledExceptionEventArgs e)
        {
            if (!e.IsTerminating) return;
            try { UnparkAll(); } catch { }
        }
    }
}
