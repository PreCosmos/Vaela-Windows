// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Vaela.Input
{
    // A shortcut recording in progress: Settings waits for keys.
    sealed class InputRecording
    {
        public readonly Action<string> Done;
        public InputRecording(Action<string> done) { Done = done; }
    }

    // One recording at a time, handed between the UI thread (begin, cancel) and the hook thread
    // (finish) without locks. Every recording gets exactly one done call, on the UI thread.
    sealed class InputRecorder
    {
        InputRecording current;

        public InputRecording Current { get { return Interlocked.CompareExchange(ref current, null, null); } }
        public bool IsRecording { get { return Current != null; } }

        // A new recording ends the one before it with done(null).
        public void Begin(Action<string> done)
        {
            var r = new InputRecording(done ?? (Action<string>)delegate { });
            var old = Interlocked.Exchange(ref current, r);
            if (old != null) Complete(old, null);
        }

        public void Cancel()
        {
            var old = Interlocked.Exchange(ref current, null);
            if (old != null) Complete(old, null);
        }

        // Hook thread: the keys for r arrived. False if r was cancelled or replaced meanwhile.
        public bool Finish(InputRecording r, string text)
        {
            if (r == null || Interlocked.CompareExchange(ref current, null, r) != r) return false;
            Complete(r, text);
            return true;
        }

        static void Complete(InputRecording r, string text)
        {
            Services.OnUi(delegate { r.Done(text); });
        }
    }

    // The input thread: a background thread with its own message loop that owns the low-level
    // mouse and keyboard hooks, the hold and hover timers, the watchdogs and both state machines.
    // Hook callbacks return within microseconds: they read the published snapshot, run a state
    // machine, inject input (marked as Vaela's) and post everything else to the UI thread. Nothing
    // on this thread writes files or waits for other threads: a hook call waits until this thread
    // pumps, and Windows silently removes a hook that keeps it waiting too long.
    //
    // Two watchdogs cover what the hooks may miss:
    // - While the right button holds a press, every WatchInterval: a withheld press whose release
    //   may have gone past the hooks (the pointer over an elevated window, whose input UIPI hides
    //   from them; input Windows had and the hooks did not) is dropped without giving the app
    //   anything (InputRightButton.PressLost). A shared press ends once Windows has the button up.
    //   The same check comes first when the hold would open the radial menu and when Shift hands
    //   the press to the app (CheckPress, PressLostInHook), so no press is ever injected for a
    //   button that may be up already.
    // - Always, every HealthInterval: input neither hook saw for a while, with no elevated window
    //   or other desktop to explain it, puts the hooks back (Windows may have removed them).
    // Besides, a hook call that ends more than InputSignals.LateAfter after its event (this thread
    // was held up) may have outlasted Windows' wait: a right press handled that late goes to the
    // app, and a withheld press seen through such a call is dropped, as its hook may be gone.
    sealed class InputHooks
    {
        const int MsgReset = InputNative.WM_APP + 1;
        const int MsgMenuGone = InputNative.WM_APP + 2;   // wParam: the press id of an InjectDownLater
        const uint WatchInterval = 40;     // ms, while a press is held
        const uint HealthInterval = 1500;  // ms
        // A right press older than this is no hold any more (its release must have been lost):
        // GestureActive ends, and Shift no longer hands it to the app.
        const int MaxHold = 10000;

        // Whether a withheld press is still held (CheckPress).
        enum PressCheck { Held, Unsure, Lost }

        static readonly int mouseDataOffset = (int)Marshal.OffsetOf(typeof(MSLLHOOKSTRUCT), "mouseData");
        static readonly int mouseTimeOffset = (int)Marshal.OffsetOf(typeof(MSLLHOOKSTRUCT), "time");
        static readonly int mouseExtraOffset = (int)Marshal.OffsetOf(typeof(MSLLHOOKSTRUCT), "dwExtraInfo");
        static readonly int keyScanOffset = (int)Marshal.OffsetOf(typeof(KBDLLHOOKSTRUCT), "scanCode");
        static readonly int keyFlagsOffset = (int)Marshal.OffsetOf(typeof(KBDLLHOOKSTRUCT), "flags");
        static readonly int keyTimeOffset = (int)Marshal.OffsetOf(typeof(KBDLLHOOKSTRUCT), "time");
        static readonly int keyExtraOffset = (int)Marshal.OffsetOf(typeof(KBDLLHOOKSTRUCT), "dwExtraInfo");

        readonly InputProbes probes;
        readonly InputModTracker mods;
        readonly InputRightButton right;
        readonly InputKeyboard keys;
        readonly InputTrailBuffer trailBuffer;
        readonly Action<int> trailBegin;          // UI thread: a stroke's trail starts (generation)
        readonly Action<int, bool> trailEnd;      // UI thread: it ends (generation, fade)
        readonly ManualResetEvent started = new ManualResetEvent(false);
        readonly InputUnseenWatch pressWatch = new InputUnseenWatch(InputUnseenWatch.PressTolerance);
        readonly InputHookHealth health = new InputHookHealth();

        Thread thread;
        uint threadId;
        HookProc mouseProc, keyProc;              // referenced for as long as the hooks exist
        WinEventProc desktopProc;
        IntPtr mouseHook, keyHook, desktopHook;
        IntPtr holdTimer, flushTimer, watchTimer, healthTimer, menuGoneTimer;
        int holdPressId, menuGoneId, errors;
        int seen;                                 // Environment.TickCount at the last hook call (this thread)
        int upChecks;                             // WatchPress: checks in a row that found a shared press's button up
        string startProblems;                     // what failed installing the hooks; Start logs it
        int lostNotes, lateNotes, renewNotes, falseAlarmNotes, renewFailureNotes, owedNotes;
        bool renewFailureShown;
        // The hook thread runs, and each hook is in place: false while a hook is missing (not
        // installed, or not put back while it may have been removed) until its next call.
        volatile bool running, mouseAlive, keyAlive;
        // A right press Vaela withheld or watches is in progress (IInput.GestureActive), and when
        // the last right press came: a release that never reached the hooks cannot keep it on.
        volatile bool gesture;
        volatile int gestureSince;
        volatile InputSnapshot snapshot = new InputSnapshot();
        readonly InputRecorder recorder = new InputRecorder();

        public InputHooks(InputTrailBuffer trailBuffer, Action<int> trailBegin, Action<int, bool> trailEnd)
        {
            this.trailBuffer = trailBuffer;
            this.trailBegin = trailBegin;
            this.trailEnd = trailEnd;
            probes = new InputProbes(delegate { return snapshot; });
            mods = new InputModTracker(delegate (int vk) { return (Native.GetAsyncKeyState(vk) & 0x8000) != 0; });
            right = new InputRightButton(probes);
            keys = new InputKeyboard(probes, mods);
        }

        public InputSnapshot Snapshot { get { return snapshot; } set { snapshot = value ?? new InputSnapshot(); } }
        public bool Running { get { return running; } }

        // The right button is held for a stroke or the radial hold (any thread), and the mouse hook
        // is in place. A withheld press is invisible to GetAsyncKeyState; at most MaxHold after the
        // press, in case its release was lost.
        public bool GestureActive
        {
            get { return running && mouseAlive && gesture && unchecked(Environment.TickCount - gestureSince) < MaxHold; }
        }

        static uint Now { get { return unchecked((uint)Environment.TickCount); } }

        // ---- Lifetime (UI thread) ----------------------------------------------------------------
        public bool Start()
        {
            thread = new Thread(Run) { IsBackground = true, Name = "Vaela input hooks", Priority = ThreadPriority.Highest };
            thread.Start();
            if (!started.WaitOne(3000)) { Log.Warn("Input: the hook thread did not start in time"); return false; }
            // Logged here: on the hook thread, file IO would hold up every hook call.
            var problems = startProblems;
            if (problems != null) Log.Warn("Input: " + problems);
            if (running) Log.Info("Input: hooks installed");
            return running;
        }

        public void Stop()
        {
            var t = thread;
            if (t == null) return;
            thread = null;
            if (threadId != 0) Native.PostThreadMessage(threadId, (uint)Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            if (!t.Join(2000)) Log.Warn("Input: the hook thread did not stop in time");
            CancelRecording();
        }

        // Session locked or the like (any thread): back to idle on the hook thread.
        public void PostReset()
        {
            if (threadId != 0 && running) Native.PostThreadMessage(threadId, (uint)MsgReset, IntPtr.Zero, IntPtr.Zero);
        }

        // ---- Recording (UI thread) ---------------------------------------------------------------
        public bool IsRecording { get { return recorder.IsRecording; } }

        public void BeginRecording(Action<string> done)
        {
            recorder.Begin(done);
            if (!running || !keyAlive) recorder.Cancel();   // nothing would ever hear the keys
        }

        public void CancelRecording() { recorder.Cancel(); }

        // ---- The thread ---------------------------------------------------------------------------
        void Run()
        {
            Exception failure = null, cleanup = null;
            try
            {
                MSG msg;
                Native.PeekMessage(out msg, IntPtr.Zero, (uint)Native.WM_USER, (uint)Native.WM_USER, InputNative.PM_NOREMOVE); // creates the queue
                threadId = Native.GetCurrentThreadId();
                mouseProc = MouseProc;
                keyProc = KeyboardProc;
                desktopProc = DesktopSwitched;
                var module = Native.GetModuleHandle(null);
                seen = Environment.TickCount;
                // From the first hook on, nothing may block before the loop pumps (NEW-1): the
                // results are only noted here, Start logs them on the UI thread.
                string problems = null;
                mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, mouseProc, module, 0);
                if (mouseHook == IntPtr.Zero) problems = "the mouse hook failed (error " + Marshal.GetLastWin32Error() + ")";
                keyHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, keyProc, module, 0);
                if (keyHook == IntPtr.Zero) problems = (problems == null ? "" : problems + "; ") + "the keyboard hook failed (error " + Marshal.GetLastWin32Error() + ")";
                mouseAlive = mouseHook != IntPtr.Zero;
                keyAlive = keyHook != IntPtr.Zero;
                desktopHook = Native.SetWinEventHook(InputNative.EVENT_SYSTEM_DESKTOPSWITCH, InputNative.EVENT_SYSTEM_DESKTOPSWITCH,
                    IntPtr.Zero, desktopProc, 0, 0, Native.WINEVENT_OUTOFCONTEXT);
                running = mouseAlive || keyAlive;
                if (running) healthTimer = InputNative.SetTimer(IntPtr.Zero, IntPtr.Zero, HealthInterval, IntPtr.Zero);
                startProblems = problems;
                started.Set();
                while (running)
                {
                    int r = Native.GetMessage(out msg, IntPtr.Zero, 0, 0);
                    if (r == 0 || r == -1) break;
                    if (msg.hwnd == IntPtr.Zero)
                    {
                        if (msg.message == InputNative.WM_TIMER) { OnTimer(msg.wParam); continue; }
                        if (msg.message == MsgReset) { OnReset(); continue; }
                        if (msg.message == MsgMenuGone) { OnMenuGone(msg.wParam.ToInt32()); continue; }
                    }
                    Native.TranslateMessage(ref msg);
                    Native.DispatchMessage(ref msg);
                }
            }
            catch (Exception e) { failure = e; }
            finally
            {
                running = false;
                mouseAlive = keyAlive = false;
                gesture = false;
                try
                {
                    KillTimer(ref holdTimer);
                    KillTimer(ref flushTimer);
                    KillTimer(ref watchTimer);
                    KillTimer(ref healthTimer);
                    KillTimer(ref menuGoneTimer);
                    if (mouseHook != IntPtr.Zero) Native.UnhookWindowsHookEx(mouseHook);
                    if (keyHook != IntPtr.Zero) Native.UnhookWindowsHookEx(keyHook);
                    if (desktopHook != IntPtr.Zero) Native.UnhookWinEvent(desktopHook);
                    mouseHook = keyHook = desktopHook = IntPtr.Zero;
                }
                catch (Exception e) { cleanup = e; }
                started.Set();
                // Logged only now that no hook waits for this thread.
                if (failure != null) Log.Error("Input: hook thread", failure);
                if (cleanup != null) Log.Error("Input: removing the hooks", cleanup);
            }
        }

        static void KillTimer(ref IntPtr timer)
        {
            if (timer == IntPtr.Zero) return;
            InputNative.KillTimer(IntPtr.Zero, timer);
            timer = IntPtr.Zero;
        }

        void OnTimer(IntPtr id)
        {
            try
            {
                if (id == IntPtr.Zero) return;
                if (id == holdTimer)
                {
                    KillTimer(ref holdTimer);   // thread timers repeat; the hold fires once
                    right.Settings = snapshot;
                    // No radial menu for a press that may be over already (its release went past
                    // the hooks): nobody would hold it. Unsure, the hold waits for another look.
                    var check = right.State == RightState.Down ? CheckPress() : PressCheck.Held;
                    if (check == PressCheck.Unsure)
                    {
                        holdTimer = InputNative.SetTimer(IntPtr.Zero, IntPtr.Zero, WatchInterval, IntPtr.Zero);
                        return;
                    }
                    if (check == PressCheck.Lost) LosePress("at the hold");
                    else right.HoldElapsed(holdPressId);
                    ExecuteRight();
                }
                else if (id == menuGoneTimer)
                {
                    KillTimer(ref menuGoneTimer);
                    OnMenuGone(menuGoneId);
                }
                else if (id == flushTimer)
                {
                    KillTimer(ref flushTimer);
                    right.HoverFlush(Now);
                    ExecuteRight();
                }
                else if (id == watchTimer) WatchPress();
                else if (id == healthTimer) WatchHooks();
                else InputNative.KillTimer(IntPtr.Zero, id);
            }
            catch (Exception e) { Report("timer", e); }
        }

        void OnReset()
        {
            try
            {
                right.Reset();
                ExecuteRight();
                keys.Reset();
                // The lock screen, UAC or Ctrl+Alt+Del had the input meanwhile: none of it was for the hooks.
                seen = Environment.TickCount;
                health.Explained();
            }
            catch (Exception e) { Report("reset", e); }
        }

        void DesktopSwitched(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            OnReset();   // the lock screen, UAC or Ctrl+Alt+Del took over: their input never reaches the hooks
        }

        // The UI thread hid the radial menu after an InjectDownLater for press id: the press Shift
        // handed over goes to the app now, if it is still held (unsure, another look a moment later).
        void OnMenuGone(int id)
        {
            try
            {
                if (!right.OwesDown || id != right.PressId) return;   // released meanwhile, or an older press's
                right.Settings = snapshot;
                var check = CheckPress();
                if (check == PressCheck.Unsure)
                {
                    menuGoneId = id;
                    KillTimer(ref menuGoneTimer);
                    menuGoneTimer = InputNative.SetTimer(IntPtr.Zero, IntPtr.Zero, WatchInterval, IntPtr.Zero);
                    return;
                }
                if (check == PressCheck.Lost) LosePress("Shift with the radial menu");
                else right.MenuGone(id);
                ExecuteRight();
            }
            catch (Exception e) { Report("menu gone", e); }
        }

        // ---- Watchdogs -----------------------------------------------------------------------------
        // Before Vaela opens the radial menu for a withheld press or hands it to the app once the
        // menu is gone (timers and messages, not hook calls): whether the press may be over
        // already. Windows never saw it, so GetAsyncKeyState cannot tell. Lost: a press older than
        // any hold, the pointer over an elevated window (UIPI hides the release there from the
        // hooks), or input the hooks never saw (UnseenInput, Unsure while it may be on its way).
        PressCheck CheckPress()
        {
            if (unchecked(Environment.TickCount - gestureSince) > MaxHold) return PressCheck.Lost;
            if (probes.ElevatedAtPointer()) return PressCheck.Lost;
            return UnseenInput();
        }

        // The same inside the hook call for an event stamped time (Shift is about to hand the press
        // to the app), where Windows' last input is that very event and hides what came before it.
        // seenBefore: the hook call before this one. Also lost: a call so late that a hook may have
        // been removed meanwhile, or input a look found unseen before this event, which never
        // reached the hooks (they get events in order; InputUnseenWatch.MissedBefore).
        bool PressLostInHook(uint time, int seenBefore)
        {
            if (unchecked(Environment.TickCount - gestureSince) > MaxHold) return true;
            if (InputSignals.IsLate(time, Environment.TickCount)) return true;
            if (pressWatch.MissedBefore(seenBefore, time)) return true;
            return probes.ElevatedAtPointer();
        }

        // A look for input Windows has had since the last hook call (pressWatch): none beyond the
        // tolerance, Held; Unsure while it may only be on its way to the hooks; Lost once it never came.
        PressCheck UnseenInput()
        {
            uint last;
            if (!InputNative.LastInput(out last)) return PressCheck.Held;
            if (pressWatch.Check(last, seen, Environment.TickCount)) return PressCheck.Lost;
            return pressWatch.Pending ? PressCheck.Unsure : PressCheck.Held;
        }

        void LosePress(string why)
        {
            right.PressLost();
            Note(ref lostNotes, "Input: dropped a right press whose release may never reach the hooks (" + why + ")");
        }

        // Every WatchInterval while the right button holds a press (started and stopped by ExecuteRight).
        void WatchPress()
        {
            if (!right.Watched) { KillTimer(ref watchTimer); return; }
            string why = null;
            if (right.State == RightState.Shared)
            {
                // The app has this press, so Windows knows the button. Up at two checks in a row
                // (another program's hook may hold up the press for a moment) means its release went past.
                upChecks = InputProbes.ButtonsUp() ? upChecks + 1 : 0;
                if (upChecks >= 2) why = "the button is up";
            }
            else
            {
                if (UnseenInput() == PressCheck.Lost) why = "input went past the hooks";
                else if (probes.ElevatedAtPointer()) why = "the pointer is over an elevated window";
            }
            if (why == null) return;
            right.Settings = snapshot;
            LosePress(why);
            ExecuteRight();
        }

        void WatchPressWhileHeld()
        {
            bool want = right.Watched;
            if (want == (watchTimer != IntPtr.Zero)) return;
            if (!want) { KillTimer(ref watchTimer); return; }
            pressWatch.Clear();
            upChecks = 0;
            watchTimer = InputNative.SetTimer(IntPtr.Zero, IntPtr.Zero, WatchInterval, IntPtr.Zero);
        }

        // Every HealthInterval. Windows silently removes a hook whose call took longer than
        // LowLevelHooksTimeout; input it had that neither hook saw, for a whole check, with no
        // elevated window (UIPI) or other desktop to explain it, puts the hooks back.
        void WatchHooks()
        {
            uint last;
            if (!InputNative.LastInput(out last)) return;
            int now = Environment.TickCount;
            if (!health.Check(last, seen, now)) return;
            if (!InputProbes.InputDesktopReachable() || probes.ElevatedForeground() || probes.ElevatedAtPointer())
            {
                health.Explained();
                return;
            }
            Renew(now);
        }

        // Puts both hooks back: each new one goes in before the old one comes out, so no event
        // passes with neither (both call the same procedure, and no call can reach this thread
        // in between). Whether the old one could still be removed tells whether Windows had.
        void Renew(int now)
        {
            var module = Native.GetModuleHandle(null);
            var m = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, mouseProc, module, 0);
            int mouseError = m == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
            var k = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, keyProc, module, 0);
            int keyError = k == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;
            bool mouseWasGone = Swap(ref mouseHook, m), keyWasGone = Swap(ref keyHook, k);
            // An old hook kept for want of a new one may be gone too: alive again at its next call.
            mouseAlive = m != IntPtr.Zero;
            keyAlive = k != IntPtr.Zero;
            health.Renewed(now, mouseWasGone || keyWasGone);
            if (mouseWasGone)
            {
                // Its events went past meanwhile: whatever the right button was doing is over.
                right.Settings = snapshot;
                right.Reset();
                ExecuteRight();
            }
            if (keyWasGone)
            {
                // Releases went past too, and a recording heard nothing.
                keys.Reset();
                recorder.Cancel();
            }

            if (m == IntPtr.Zero || k == IntPtr.Zero)
            {
                Note(ref renewFailureNotes, "Input: could not put back the " +
                    (m == IntPtr.Zero ? "mouse hook (error " + mouseError + ")" : "") +
                    (m == IntPtr.Zero && k == IntPtr.Zero ? " and the " : "") +
                    (k == IntPtr.Zero ? "keyboard hook (error " + keyError + ")" : ""));
                if (!renewFailureShown)
                {
                    renewFailureShown = true;
                    Services.OnUi(delegate { Services.Notify("Vaela", "Mouse gestures or keyboard shortcuts stopped responding and could not be restarted. Restart Vaela if they do not work."); });
                }
            }
            if (mouseWasGone || keyWasGone)
                Note(ref renewNotes, "Input: the " + (mouseWasGone && keyWasGone ? "mouse and keyboard hooks were" : mouseWasGone ? "mouse hook was" : "keyboard hook was") +
                    " gone (Windows removes a hook whose call takes longer than LowLevelHooksTimeout); put back");
            else if (m != IntPtr.Zero && k != IntPtr.Zero)
                Note(ref falseAlarmNotes, "Input: the hooks missed input for a while; renewed them (both were still in place)");
        }

        // A new hook in place of the old one (kept if there is no new one: it may still work).
        // Returns whether the old one was gone already (removed by Windows, or never installed).
        static bool Swap(ref IntPtr hook, IntPtr fresh)
        {
            if (fresh == IntPtr.Zero) return false;
            var old = hook;
            hook = fresh;
            return old == IntPtr.Zero || !Native.UnhookWindowsHookEx(old);
        }

        // ---- Hooks ---------------------------------------------------------------------------------
        IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            bool swallow = false;
            if (nCode >= 0)
            {
                int before = seen, now = Environment.TickCount;
                seen = now;   // every call, Vaela's own input too: the watchdogs compare it with GetLastInputInfo
                mouseAlive = true;
                try
                {
                    int msg = wParam.ToInt32();
                    if (msg == Native.WM_XBUTTONDOWN || msg == Native.WM_XBUTTONUP) swallow = SideButton(msg == Native.WM_XBUTTONDOWN, lParam);
                    bool button = msg == Native.WM_RBUTTONDOWN || msg == Native.WM_RBUTTONUP;
                    bool tracked = msg == Native.WM_MOUSEMOVE && Tracking;
                    // While a press is withheld every call counts: a late one may have cost the hook.
                    if (button || tracked || right.Withholds)
                    {
                        var extra = Marshal.ReadIntPtr(lParam, mouseExtraOffset);
                        if (extra != Native.VaelaInputMarker)
                        {
                            uint time = unchecked((uint)Marshal.ReadInt32(lParam, mouseTimeOffset));
                            right.Settings = snapshot;
                            if (InputSignals.PenOrTouch(extra))
                            {
                                // A pen's barrel button or a touch press-and-hold: Windows' own right
                                // click, never withheld, replayed or read as a stroke. Moves pass
                                // untouched (no state machine call, so nothing to execute either).
                                if (button)
                                {
                                    if (msg == Native.WM_RBUTTONDOWN) right.PenPress();
                                    else right.PenRelease();
                                    ExecuteRight();
                                }
                            }
                            else if (button)
                            {
                                int x = Marshal.ReadInt32(lParam, 0), y = Marshal.ReadInt32(lParam, 4);
                                if (msg == Native.WM_RBUTTONDOWN) swallow = Press(x, y, time, now);
                                else
                                {
                                    bool owed = right.State == RightState.Idle && right.SwallowsNextRelease;
                                    swallow = right.Release(x, y, Now);
                                    if (owed && !swallow) Note(ref owedNotes, "Input: let through a right release whose press went past the hooks (an owed release had gone past them too)");
                                    ExecuteRight();
                                }
                            }
                            else if (tracked)
                            {
                                int x = Marshal.ReadInt32(lParam, 0), y = Marshal.ReadInt32(lParam, 4);
                                bool shift = ShiftHeld;
                                // Shift hands a withheld press to the app: only one that still looks held.
                                if (shift && right.Withholds && PressLostInHook(time, before)) LosePress("Shift while moving");
                                else right.Move(x, y, Now, shift);
                                ExecuteRight();
                            }
                            // Not the right button's own events (Press sees to a late press; a release
                            // ends what was withheld): a call ending this late may have outlasted
                            // Windows' wait, which removes the hook, and the release would never come.
                            if (!button && right.Withholds && InputSignals.IsLate(time, Environment.TickCount))
                            {
                                LosePress("a late mouse hook call");
                                ExecuteRight();
                            }
                        }
                    }
                }
                catch (Exception e) { Report("mouse hook", e); swallow = false; }
            }
            return swallow ? new IntPtr(1) : Native.CallNextHookEx(mouseHook, nCode, wParam, lParam);
        }

        // The mouse's side buttons (Back = XBUTTON1, Forward = XBUTTON2) are keys for the shortcuts:
        // whether to swallow this press or release. Vaela's own input and a pen's pass untouched.
        bool SideButton(bool down, IntPtr lParam)
        {
            var extra = Marshal.ReadIntPtr(lParam, mouseExtraOffset);
            if (extra == Native.VaelaInputMarker || InputSignals.PenOrTouch(extra)) return false;
            int which = (Marshal.ReadInt32(lParam, mouseDataOffset) >> 16) & 0xFFFF;
            int vk = which == 1 ? KeyCombo.MouseBackVk : which == 2 ? KeyCombo.MouseForwardVk : 0;
            if (vk == 0) return false;
            keys.Settings = snapshot;
            if (!down) return keys.ButtonUp(vk);
            var rec = recorder.Current;
            bool swallow = keys.ButtonDown(vk, Now, rec != null);
            ExecuteKeys(rec);
            return swallow;
        }

        // A right press (not a pen's): whether to swallow it. now: Environment.TickCount at the
        // start of the hook call; time: the event's time stamp.
        bool Press(int x, int y, uint time, int now)
        {
            // This late, Windows may have stopped waiting and given the app the press already (and
            // removed the hook): Vaela leaves the whole press to the app, as with Shift.
            bool late = InputSignals.IsLate(time, now);
            bool swallow = right.Press(x, y, Now, late || ShiftHeld, RadialOpen);
            gestureSince = now;
            ExecuteRight();
            // The same when deciding took that long (looking at the window under the pointer): the
            // press withheld a moment ago goes to the app as this call returns, if it has not already.
            if (swallow && InputSignals.IsLate(time, Environment.TickCount))
            {
                right.PressPassed();
                ExecuteRight();
                swallow = false;
                late = true;
            }
            if (late) Note(ref lateNotes, "Input: a right press was handled too late to withhold; it went to the app");
            return swallow;
        }

        // Moves matter only while a press is withheld, shared or showing the radial menu.
        bool Tracking
        {
            get { var s = right.State; return s == RightState.Down || s == RightState.Radial || s == RightState.Shared; }
        }

        bool ShiftHeld { get { return (mods.Held(0) & Mods.Shift) != 0; } }

        // The radial menu is showing: the one this press opened (posted to the UI thread, so maybe
        // not on the screen yet) or any other, as RadialService.IsOpen tells any thread at once.
        bool RadialOpen { get { return right.RadialShowing || Services.Radial.IsOpen; } }

        IntPtr KeyboardProc(int nCode, IntPtr wParam, IntPtr lParam)
        {
            bool swallow = false;
            if (nCode >= 0)
            {
                int before = seen;
                seen = Environment.TickCount;   // every call, Vaela's own input too
                keyAlive = true;
                try
                {
                    if (Marshal.ReadIntPtr(lParam, keyExtraOffset) != Native.VaelaInputMarker)
                    {
                        int msg = wParam.ToInt32();
                        int vk = Marshal.ReadInt32(lParam, 0);
                        int scan = Marshal.ReadInt32(lParam, keyScanOffset);
                        uint flags = unchecked((uint)Marshal.ReadInt32(lParam, keyFlagsOffset));
                        uint time = unchecked((uint)Marshal.ReadInt32(lParam, keyTimeOffset));
                        int id = InputKeyboard.KeyId(vk, scan, (flags & Native.LLKHF_EXTENDED) != 0);
                        var snap = snapshot;
                        right.Settings = snap;
                        keys.Settings = snap;
                        if (msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN)
                        {
                            if (vk == Native.VK_LSHIFT || vk == Native.VK_RSHIFT || vk == Native.VK_SHIFT)
                            {
                                // Shift hands a withheld press to the app: only one that still looks held.
                                if (right.Withholds && PressLostInHook(time, before)) LosePress("Shift");
                                else right.ShiftPressed();
                                ExecuteRight();
                            }
                            var rec = recorder.Current;
                            swallow = keys.Down(vk, id, Now, rec != null, RadialOpen);
                            ExecuteKeys(rec);
                        }
                        else if (msg == Native.WM_KEYUP || msg == Native.WM_SYSKEYUP)
                            swallow = keys.Up(vk, id);
                        // This thread was held up past Windows' wait, which removes a hook whose
                        // call it outlasted: the mouse hook too, if a mouse event waited meanwhile.
                        if (right.Withholds && InputSignals.IsLate(time, Environment.TickCount))
                        {
                            LosePress("a late keyboard hook call");
                            ExecuteRight();
                        }
                    }
                }
                catch (Exception e) { Report("keyboard hook", e); swallow = false; }
            }
            return swallow ? new IntPtr(1) : Native.CallNextHookEx(keyHook, nCode, wParam, lParam);
        }

        // ---- Effects ------------------------------------------------------------------------------
        void ExecuteRight()
        {
            gesture = Tracking;   // every change of the right button's state ends here
            WatchPressWhileHeld();
            if (right.Effects.Count == 0) return;
            var list = new RightEffect[right.Effects.Count];   // a copy: injecting can re-enter the hooks
            right.Effects.CopyTo(list, 0);
            foreach (var e in list)
            {
                switch (e.Kind)
                {
                    case RightEffectKind.InjectDown: SendRight(false); break;
                    case RightEffectKind.InjectDownLater:
                        {
                            // Behind the Dismiss posted just before (or by Esc earlier): the UI thread
                            // runs them in order, so the menu's window is hidden when this posts back,
                            // and the press then lands on the app under the pointer.
                            uint tid = threadId;
                            var id = new IntPtr(e.PressId);
                            Services.OnUi(delegate { Native.PostThreadMessage(tid, (uint)MsgMenuGone, id, IntPtr.Zero); });
                            break;
                        }
                    case RightEffectKind.InjectClick: SendRight(true); break;
                    case RightEffectKind.Activate:
                        {
                            var h = e.Target;
                            Services.OnUi(delegate { WindowUtil.Activate(h); });
                            break;
                        }
                    case RightEffectKind.StartHold:
                        KillTimer(ref holdTimer);
                        holdPressId = e.PressId;
                        holdTimer = InputNative.SetTimer(IntPtr.Zero, IntPtr.Zero, (uint)Math.Max(10, e.Ms), IntPtr.Zero);
                        break;
                    case RightEffectKind.StopHold: KillTimer(ref holdTimer); break;
                    case RightEffectKind.HoverFlushLater:
                        KillTimer(ref flushTimer);
                        flushTimer = InputNative.SetTimer(IntPtr.Zero, IntPtr.Zero, (uint)Math.Max(10, e.Ms), IntPtr.Zero);
                        break;
                    case RightEffectKind.RadialOpen:
                        {
                            int x = e.X, y = e.Y;
                            Services.OnUi(delegate { Services.Radial.Open(x, y, false); });
                            break;
                        }
                    case RightEffectKind.RadialHover:
                        {
                            int x = e.X, y = e.Y;
                            Services.OnUi(delegate { var r = Services.Radial; if (r.IsOpen) r.Hover(x, y); });
                            break;
                        }
                    case RightEffectKind.RadialRelease:
                        {
                            int x = e.X, y = e.Y;
                            Services.OnUi(delegate { var r = Services.Radial; if (r.IsOpen) r.Release(x, y); });
                            break;
                        }
                    case RightEffectKind.RadialDismiss:
                        KillTimer(ref flushTimer);
                        Services.OnUi(delegate { Services.Radial.Dismiss(); });
                        break;
                    case RightEffectKind.RunAction: Actions.Post(e.Action, e.Target); break;
                    case RightEffectKind.TrailBegin:
                        {
                            int g = trailBuffer.Begin(e.X, e.Y);
                            Services.OnUi(delegate { trailBegin(g); });
                            break;
                        }
                    case RightEffectKind.TrailPoint: trailBuffer.Add(e.X, e.Y); break;
                    case RightEffectKind.TrailEnd:
                        {
                            int g = trailBuffer.Generation;
                            bool fade = e.Fade;
                            Services.OnUi(delegate { trailEnd(g, fade); });
                            break;
                        }
                }
            }
        }

        void ExecuteKeys(InputRecording rec)
        {
            if (keys.Effects.Count == 0) return;
            var list = new KeyEffect[keys.Effects.Count];
            keys.Effects.CopyTo(list, 0);
            foreach (var e in list)
            {
                switch (e.Kind)
                {
                    case KeyEffectKind.SuppressStart:
                        Native.Send(Native.KeyInput((ushort)Native.VK_NONAME_DUMMY, false), Native.KeyInput((ushort)Native.VK_NONAME_DUMMY, true));
                        break;
                    case KeyEffectKind.RunAction: Actions.Post(e.Action, IntPtr.Zero); break;
                    case KeyEffectKind.RadialDismiss:
                        right.RadialClosedByKey();
                        Services.OnUi(delegate { Services.Radial.Dismiss(); });
                        break;
                    case KeyEffectKind.RecordDone: recorder.Finish(rec, e.Text); break;
                }
            }
        }

        // The secondary (context) button: the hooks report it after button swapping, SendInput
        // takes physical buttons, so a left-handed mouse replays with the left one.
        static void SendRight(bool click)
        {
            bool swapped = Native.GetSystemMetrics(Native.SM_SWAPBUTTON) != 0;
            var down = Native.MouseInput(swapped ? Native.MOUSEEVENTF_LEFTDOWN : Native.MOUSEEVENTF_RIGHTDOWN);
            if (!click) { Native.Send(down); return; }
            Native.Send(down, Native.MouseInput(swapped ? Native.MOUSEEVENTF_LEFTUP : Native.MOUSEEVENTF_RIGHTUP));
        }

        // Errors inside hooks are logged off the hook thread (file IO) and rate-limited.
        void Report(string what, Exception e)
        {
            int n = Interlocked.Increment(ref errors);
            if (n <= 20 || n % 1000 == 0)
                ThreadPool.QueueUserWorkItem(delegate { Log.Error("Input: " + what + " (error #" + n + ")", e); });
        }

        // What the watchdogs did, logged off the hook thread: the first few of each kind, then every 100th.
        static void Note(ref int count, string text)
        {
            int n = ++count;
            if (n > 5 && n % 100 != 0) return;
            ThreadPool.QueueUserWorkItem(delegate { Log.Info(text + " (#" + n + ")"); });
        }
    }
}
