// SPDX-License-Identifier: GPL-2.0-or-later
using System;

namespace Vaela.Input
{
    // Input Windows has had but the hooks have not: GetLastInputInfo's time newer than the last
    // hook call by more than a tolerance. UIPI hides input aimed at elevated windows from the
    // hooks, and Windows silently removes a hook whose call took longer than LowLevelHooksTimeout.
    // Windows takes the last-input time when an event comes in, before the hooks run, so an event
    // that is merely on its way to the hook thread during one look seems unseen too: a suspicion
    // only becomes certain at a later look that finds the hooks have still seen nothing since,
    // InFlight ms or more after that input came. Pure: the hook thread passes the times in
    // (GetLastInputInfo and Environment.TickCount share one clock).
    sealed class InputUnseenWatch
    {
        // For a held press: the clock's granularity (about 16 ms) plus a busy hook thread.
        public const int PressTolerance = 50;
        // How long an event may take from Windows' last-input time to Vaela's hook call (the hooks
        // of other programs ahead of Vaela's, a busy hook thread). Unseen for longer, it never comes.
        public const int InFlight = 100;
        // A clock tick (about 16 ms) with room: how far an event's time stamp may run ahead of
        // Environment.TickCount.
        public const int Tick = 20;

        readonly int tolerance;
        bool suspect;
        uint since;     // Windows' last-input time when the suspicion arose
        int lookedAt;   // Environment.TickCount at that look

        public InputUnseenWatch(int tolerance) { this.tolerance = tolerance; }

        // A look found unseen input that is not certain yet.
        public bool Pending { get { return suspect; } }
        public void Clear() { suspect = false; }

        // Inside a hook call for an event stamped eventTime, where Windows' last input is that very
        // event and hides what came before. The hooks get events in the order Windows had them, so
        // input a look found unseen (Pending) that the hooks have still not seen (seenBefore:
        // Environment.TickCount at the hook call before this one; seen, the input would have
        // brought it to within a clock tick) has gone past them for good, unless it is this very
        // event, on its way at the look. It is not if this event came well after that input, or
        // after the look itself.
        public bool MissedBefore(int seenBefore, uint eventTime)
        {
            if (!suspect || Unseen(since, seenBefore) <= tolerance) return false;
            return unchecked((int)(eventTime - since)) > tolerance || unchecked((int)(eventTime - (uint)lookedAt)) > Tick;
        }

        // How much newer (ms) Windows' last input is than the last hook call.
        public static int Unseen(uint lastInput, int seen) { return unchecked((int)(lastInput - (uint)seen)); }

        // A look. lastInput: GetLastInputInfo's time; seen: Environment.TickCount at the last hook
        // call; now: Environment.TickCount. True once input the hooks never saw is certain.
        public bool Check(uint lastInput, int seen, int now)
        {
            if (Unseen(lastInput, seen) <= tolerance) { suspect = false; return false; }
            // Nothing seen since, give or take a clock tick: an event's time stamp may run up to a
            // tick ahead of Environment.TickCount at its own hook call.
            if (suspect && Unseen(since, seen) > tolerance)
                return unchecked((int)((uint)now - since)) >= InFlight;
            suspect = true;
            since = lastInput;
            lookedAt = now;
            return false;
        }
    }

    // When to put the hooks back (InputHooks looks every HealthInterval, 1.5 s): once input
    // neither hook saw, more than Unseen ms newer than the last hook call, has outlived a check,
    // and nothing else explains it (the hook thread rules out UIPI and other desktops first).
    // Putting them back tells whether Windows had removed them; a false alarm (both were still
    // there: pen or touch input, which reaches no mouse hook, or a desktop the checks missed)
    // quiets the checks for Quiet ms. Pure: the hook thread passes the times in.
    sealed class InputHookHealth
    {
        public const int Unseen = 1000;
        public const int Quiet = 10000;

        readonly InputUnseenWatch watch = new InputUnseenWatch(Unseen);
        bool quiet, renewed;
        int quietUntil, renewedAt;

        // lastInput: GetLastInputInfo's time; seen: Environment.TickCount at the last hook call;
        // now: Environment.TickCount. True when the hooks should be put back.
        public bool Check(uint lastInput, int seen, int now)
        {
            if (quiet)
            {
                if (unchecked(now - quietUntil) < 0) return false;
                quiet = false;
            }
            // Hooks put back at renewedAt have missed nothing from before.
            if (renewed)
            {
                if (unchecked(renewedAt - seen) > 0) seen = renewedAt;
                else renewed = false;
            }
            return watch.Check(lastInput, seen, now);
        }

        // UIPI or another desktop explains the silence: start over.
        public void Explained() { watch.Clear(); }

        // The hooks were put back at now; anyWasGone: Windows had removed at least one of them.
        public void Renewed(int now, bool anyWasGone)
        {
            watch.Clear();
            renewed = true;
            renewedAt = now;
            quiet = !anyWasGone;
            quietUntil = unchecked(now + Quiet);
        }
    }

    // What a hook call's own data says about its event.
    static class InputSignals
    {
        // ms after its event's time stamp that a hook call may start. Later, Windows may already
        // have stopped waiting (LowLevelHooksTimeout, about 300 ms by default) and passed the event
        // on, and removed the hook.
        public const int LateAfter = 200;

        // Mouse input Windows makes from a pen or touch: MI_WP_SIGNATURE (0xFF515700) in the low
        // 32 bits of dwExtraInfo, touch also sets 0x80. A pen's barrel button and a touch
        // press-and-hold arrive as right-button presses.
        public static bool PenOrTouch(IntPtr extra)
        {
            return (extra.ToInt64() & 0xFFFFFF00L) == 0xFF515700L;
        }

        // The hook was called at now (Environment.TickCount) for an event stamped time
        // (MSLLHOOKSTRUCT.time, the same clock).
        public static bool IsLate(uint time, int now)
        {
            return unchecked((int)((uint)now - time)) > LateAfter;
        }
    }
}
