// SPDX-License-Identifier: GPL-2.0-or-later
using System;

namespace Vaela.Input
{
    // The watchdogs' decisions (Watchdog.cs) with made-up clock readings, and what a hook call's
    // own data says. No hooks, no GetLastInputInfo.
    static class InputWatchdogTests
    {
        [VaelaTest]
        public static void SeenInputRaisesNothing()
        {
            var w = new InputUnseenWatch(InputUnseenWatch.PressTolerance);
            for (int i = 0; i < 10; i++)
            {
                int seen = 1000 + i * 40;
                Check.That(!w.Check((uint)(seen - 5), seen, seen + 20), "Windows' last input before the last hook call (" + i + ")");
                Check.That(!w.Check((uint)(seen + 16), seen, seen + 30), "one clock tick later (" + i + ")");
            }
            Check.That(!w.Pending, "nothing pending");
        }

        [VaelaTest]
        public static void UnseenInputNeedsASecondLook()
        {
            var w = new InputUnseenWatch(InputUnseenWatch.PressTolerance);
            // An event was on its way to the hook thread at the first look: seen at the next one.
            Check.That(!w.Check(5000, 4000, 5000), "first look: only a suspicion");
            Check.That(w.Pending, "pending");
            Check.That(!w.Check(5000, 5000, 5150), "the hooks have seen it since");
            Check.That(!w.Pending, "cleared");
            // Input the hooks never see (an elevated window under the pointer, a removed hook).
            Check.That(!w.Check(6000, 5000, 6010), "suspicion");
            Check.That(!w.Check(6040, 5000, 6050), "a second look too soon: it may still be on its way");
            Check.That(w.Pending, "still pending");
            Check.That(w.Check(6040, 5000, 6000 + InputUnseenWatch.InFlight), "nothing seen since, InFlight after it came: certain");
            Check.That(w.Check(6100, 5000, 6140), "and stays so");
            // Seen since the suspicion, but more unseen input after it: a new suspicion, not certainty.
            Check.That(!w.Check(7000, 6500, 7010), "seen after the first, unseen again");
            Check.That(w.Check(7000, 6500, 7120), "certain at a later look");
            w.Clear();
            Check.That(!w.Pending, "Clear forgets");
            Check.That(!w.Check(7000, 6500, 7200), "a suspicion again after Clear");
        }

        [VaelaTest]
        public static void UnseenInputAllowsForClockSkew()
        {
            // An event's time stamp may run a clock tick ahead of Environment.TickCount at its own
            // hook call: seen that way, it still counts as seen.
            var w = new InputUnseenWatch(InputUnseenWatch.PressTolerance);
            Check.That(!w.Check(1080, 1000, 1085), "a look finds the event at 1080 on its way");
            Check.That(!w.Check(1200, 1070, 1205), "the hooks saw it at 1070; the next event, at 1200, is on its way: not certain");
            Check.That(w.Pending, "a new suspicion");
            Check.That(w.Check(1200, 1070, 1300), "certain once that one never comes");
        }

        [VaelaTest]
        public static void UnseenInputBeforeAHookCallIsMissedForGood()
        {
            // Inside a hook call Windows' last input is the event being handled; what a look found
            // unseen before it decides.
            var w = new InputUnseenWatch(InputUnseenWatch.PressTolerance);
            Check.That(!w.MissedBefore(1000, 2000), "no suspicion, nothing missed");
            Check.That(!w.Check(1080, 1000, 1100), "a look at 1100 finds input from 1080 the hooks (last call at 1000) have not seen");
            Check.That(w.MissedBefore(1000, 1200), "a hook call for an event at 1200: the input from 1080 came first, and never came");
            Check.That(!w.MissedBefore(1075, 1200), "the hooks saw it, give or take a clock tick");
            Check.That(!w.MissedBefore(1090, 1200), "or something after it");
            Check.That(!w.MissedBefore(1000, 1080), "the suspicion was about this very event, on its way at the look");
            Check.That(!w.MissedBefore(1000, 1120), "too close to that input and to the look to tell");
            Check.That(w.MissedBefore(1000, 1125), "an event from after the look cannot have been the one it found");
            Check.That(!w.Check(1150, 1150, 1160), "a look that finds everything seen");
            Check.That(!w.MissedBefore(1000, 1300), "clears the suspicion");
            Check.That(!w.Check(1300, 1000, 1310), "suspicion again");
            w.Clear();
            Check.That(!w.MissedBefore(1000, 1500), "Clear forgets it");
            // Across the wrap of both clocks.
            var u = new InputUnseenWatch(InputUnseenWatch.PressTolerance);
            int seen = int.MaxValue - 10;
            Check.That(!u.Check(unchecked((uint)seen + 100), seen, unchecked(seen + 110)), "suspicion across int.MaxValue");
            Check.That(u.MissedBefore(seen, unchecked((uint)seen + 200)), "missed across the wrap");
            Check.That(u.MissedBefore(seen, unchecked((uint)seen + 135)), "after the look, across the wrap");
            Check.That(!u.MissedBefore(seen, unchecked((uint)seen + 125)), "too close, across the wrap");
            Check.That(!u.MissedBefore(unchecked(seen + 95), unchecked((uint)seen + 200)), "seen across the wrap");
        }

        [VaelaTest]
        public static void UnseenInputAcrossTheClockWrap()
        {
            // GetTickCount wraps after 49.7 days, Environment.TickCount turns negative after 24.9.
            var w = new InputUnseenWatch(InputUnseenWatch.PressTolerance);
            int seen = int.MaxValue - 10;
            Check.That(!w.Check(unchecked((uint)seen + 5), seen, unchecked(seen + 5)), "just after, across int.MaxValue");
            Check.That(!w.Check(unchecked((uint)seen + 200), seen, unchecked(seen + 210)), "suspicion across the wrap");
            Check.That(w.Check(unchecked((uint)seen + 240), seen, unchecked(seen + 320)), "certain across the wrap");
            var u = new InputUnseenWatch(InputUnseenWatch.PressTolerance);
            int late = -20;   // uint 0xFFFFFFEC
            Check.That(!u.Check(unchecked((uint)late + 10), late, -5), "seen, across zero");
            Check.Equal(50, InputUnseenWatch.Unseen(30, late), "50 ms newer across zero");
            Check.That(!u.Check(30, late, 35), "within the tolerance across zero");
            Check.That(!u.Check(100, late, 110), "unseen across zero: suspicion");
            Check.That(u.Check(140, late, 200), "certain");
        }

        [VaelaTest]
        public static void HookHealthPutsBackSilentHooks()
        {
            var h = new InputHookHealth();
            int seen = 100000;
            // The user is idle: Windows' last input is the last one the hooks saw.
            Check.That(!h.Check((uint)seen, seen, seen + 60000), "idle for a minute");
            // A removed hook: input goes on, the hooks hear nothing.
            Check.That(!h.Check((uint)seen + 500, seen, seen + 1500), "half a second is not enough");
            Check.That(!h.Check((uint)seen + 1400, seen, seen + 3000), "first look");
            Check.That(h.Check((uint)seen + 2900, seen, seen + 4500), "still nothing seen: put them back");
            h.Renewed(seen + 4500, true);
            // Put back while the user rests: no new alarm, although the hooks have seen nothing yet.
            Check.That(!h.Check((uint)seen + 2900, seen, seen + 6000), "after putting back (1)");
            Check.That(!h.Check((uint)seen + 2900, seen, seen + 7500), "after putting back (2)");
            Check.That(!h.Check((uint)seen + 4400, seen, seen + 9000), "input before the renewal is not held against them");
            // The new hooks work.
            Check.That(!h.Check((uint)seen + 9100, seen + 9100, seen + 10500), "seen again");
            Check.That(!h.Check((uint)seen + 10400, seen + 10450, seen + 12000), "and again");
        }

        [VaelaTest]
        public static void HookHealthDiesAgainAfterARenewal()
        {
            var h = new InputHookHealth();
            h.Renewed(50000, true);
            Check.That(!h.Check(52000, 40000, 52000), "unseen after the renewal: first look");
            Check.That(h.Check(53500, 40000, 53500), "second look: put back again");
        }

        [VaelaTest]
        public static void HookHealthQuietAfterAFalseAlarm()
        {
            var h = new InputHookHealth();
            Check.That(!h.Check(12000, 10000, 12000), "first look");
            Check.That(h.Check(13500, 10000, 13500), "put back");
            h.Renewed(13500, false);   // both were still there (pen input, say)
            Check.That(!h.Check(20000, 10000, 15000), "quiet (1)");
            Check.That(!h.Check(23000, 10000, 23400), "quiet (2)");
            Check.That(!h.Check(25000, 10000, 25000), "after Quiet: a first look again");
            Check.That(h.Check(26500, 10000, 26500), "and a second");
        }

        [VaelaTest]
        public static void HookHealthExplainedStartsOver()
        {
            var h = new InputHookHealth();
            Check.That(!h.Check(12000, 10000, 12000), "first look");
            h.Explained();   // an elevated window has the focus
            Check.That(!h.Check(13500, 10000, 13500), "a first look again");
            Check.That(h.Check(15000, 10000, 15000), "then certain");
        }

        [VaelaTest]
        public static void PenAndTouchSignature()
        {
            Check.That(InputSignals.PenOrTouch(new IntPtr(0xFF515700L)), "pen");
            Check.That(InputSignals.PenOrTouch(new IntPtr(0xFF515780L)), "touch");
            Check.That(InputSignals.PenOrTouch(new IntPtr(0xFF5157FFL)), "any low byte");
            Check.That(InputSignals.PenOrTouch(new IntPtr(0x12345678FF515701L)), "only the low 32 bits count");
            Check.That(!InputSignals.PenOrTouch(Native.VaelaInputMarker), "Vaela's own input");
            Check.That(!InputSignals.PenOrTouch(IntPtr.Zero), "a mouse");
            Check.That(!InputSignals.PenOrTouch(new IntPtr(0xFF515600L)), "a near miss");
            Check.That(!InputSignals.PenOrTouch(new IntPtr(-1)), "all bits set");
        }

        [VaelaTest]
        public static void LateHookCalls()
        {
            Check.That(!InputSignals.IsLate(1000, 1000), "on time");
            Check.That(!InputSignals.IsLate(1000, 1000 + InputSignals.LateAfter), "at the limit");
            Check.That(InputSignals.IsLate(1000, 1001 + InputSignals.LateAfter), "past it");
            Check.That(!InputSignals.IsLate(1100, 1000), "a time stamp from the future is not late");
            Check.That(InputSignals.IsLate(0xFFFFFF00u, 300), "late across the wrap");
            Check.That(!InputSignals.IsLate(0xFFFFFFF0u, 20), "on time across the wrap");
        }
    }
}
