// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;

namespace Vaela.Input
{
    public enum RightState
    {
        Idle,
        Passthrough,   // the app has the press; every right-button event passes until the release
        Down,          // Vaela withheld the press: a quick click, a hold (radial menu) or a stroke
        Radial,        // the hold opened the radial menu; hover and release go to it
        Shared,        // a viewport app has the press; Vaela only watches the stroke
    }

    public enum RightEffectKind
    {
        InjectDown,      // give the app the withheld press now (Shift pressed during a stroke)
        InjectDownLater, // the same once the radial menu is off the screen (Shift with the menu open):
                         // the UI thread hides the menu first, then the hook thread calls MenuGone(PressId)
        InjectClick,     // replay a quick click as down + up at the pointer
        Activate,        // activate Target, the window under the press
        StartHold,       // start the hold timer: Ms, then HoldElapsed(PressId)
        StopHold,
        RadialOpen,      // X, Y: where the button went down
        RadialHover,     // X, Y
        RadialRelease,   // X, Y
        RadialDismiss,
        RunAction,       // Action on Target
        HoverFlushLater, // call HoverFlush after Ms
        TrailBegin,      // X, Y: the stroke's start
        TrailPoint,      // X, Y
        TrailEnd,        // Fade
    }

    public struct RightEffect
    {
        public RightEffectKind Kind;
        public int X, Y, Ms, PressId;
        public string Action;
        public IntPtr Target;
        public bool Fade;

        public override string ToString()
        {
            switch (Kind)
            {
                case RightEffectKind.RunAction: return "RunAction(" + Action + ", 0x" + Target.ToString("X") + ")";
                case RightEffectKind.StartHold: return "StartHold(" + Ms + ", #" + PressId + ")";
                case RightEffectKind.InjectDownLater: return "InjectDownLater(#" + PressId + ")";
                case RightEffectKind.HoverFlushLater: return "HoverFlushLater(" + Ms + ")";
                case RightEffectKind.TrailEnd: return "TrailEnd(" + (Fade ? "fade" : "now") + ")";
                case RightEffectKind.Activate: return "Activate(0x" + Target.ToString("X") + ")";
                default: return Kind + "(" + X + "," + Y + ")";
            }
        }
    }

    // What lies under the pointer when the right button goes down (answered by the hook thread).
    public sealed class PressContext
    {
        public IntPtr Root;             // the top-level window under the pointer
        public bool Covered;            // the pointer is on a monitor Vaela runs on
        public bool OwnWindow;          // Root is one of Vaela's windows
        public bool Desktop;            // Root is the desktop (gestures work there, with no target)
        public bool AppWindow;          // Root is an application window (WindowUtil.IsAppWindow)
        public bool Fullscreen;
        public bool KeepsRightButton;   // its app is in "Apps that keep the right button"
        public bool Viewport;           // its app is in "Apps whose 3D view keeps the right button"
        public bool Elevated;           // runs at a higher integrity level: injected input would be blocked
    }

    public interface IRightProbe
    {
        PressContext Probe(int x, int y);
        // The pointer is confined (ClipCursor) or hidden: an app is steering with it.
        bool Constrained();
        // Windows has the (logical) right button down: it saw a press, one Vaela let through or
        // never heard of. Inside a hook call this does not yet include the event being handled.
        bool ButtonDown();
    }

    // The right button, as upstream's plugin.cpp pointerButton / pointerMotion handle it, as a
    // pure state machine. Each call returns whether to swallow the event and leaves the work for
    // the hook thread in Effects (cleared at the start of every call). Moves are never
    // swallowed: on Windows that would freeze the cursor (KWin moves the pointer before its
    // filters run).
    public sealed class InputRightButton
    {
        public const int HoverInterval = 16;   // ms: radial hover updates at most ~60 per second

        readonly InputGesture gesture = new InputGesture();
        readonly List<RightEffect> effects = new List<RightEffect>();
        readonly IRightProbe probe;

        RightState state = RightState.Idle;
        bool holdActive, sharedOut, radialDismissed, trailShown, swallowRelease;
        bool downOwed;   // Passthrough: Shift handed over a press the menu was showing for; the app gets it at MenuGone
        bool hovered, hoverPending;
        uint lastHover;
        int pendingX, pendingY, lastX, lastY, pressId;
        IntPtr target;

        // The settings in force; the hook thread sets the current snapshot before every event.
        public InputSnapshot Settings = new InputSnapshot();

        public InputRightButton(IRightProbe probe) { this.probe = probe; }

        public RightState State { get { return state; } }
        public IList<RightEffect> Effects { get { return effects; } }
        public InputGesture Gesture { get { return gesture; } }
        public IntPtr Target { get { return target; } }
        public int PressId { get { return pressId; } }
        // The radial menu this machine opened is showing (and was not closed with Esc).
        public bool RadialShowing { get { return state == RightState.Radial && !radialDismissed; } }
        // A press Vaela withheld lost its state (lock, desktop switch): its release is still swallowed.
        public bool SwallowsNextRelease { get { return swallowRelease; } }
        // A press Vaela withheld waits for its release, and the app has not had it (yet). Windows
        // never saw it either, so GetAsyncKeyState cannot tell whether the button is still down.
        public bool Withholds
        {
            get { return state == RightState.Down || state == RightState.Radial || (state == RightState.Passthrough && downOwed); }
        }
        // The hook thread watches the press for a release that never reaches it (PressLost).
        public bool Watched { get { return Withholds || state == RightState.Shared; } }
        // Shift handed the press to the app, which gets it once the radial menu is gone (MenuGone).
        public bool OwesDown { get { return state == RightState.Passthrough && downOwed; } }

        void Emit(RightEffectKind kind) { effects.Add(new RightEffect { Kind = kind }); }
        void Emit(RightEffectKind kind, int x, int y) { effects.Add(new RightEffect { Kind = kind, X = x, Y = y }); }

        // ---- Right button down -------------------------------------------------------------------
        // radialOpen: the radial menu is open (e.g. sticky, from the keyboard or a release on its hub).
        // Returns true to swallow the press.
        public bool Press(int x, int y, uint time, bool shift, bool radialOpen)
        {
            effects.Clear();
            // A press while not idle: the release of the last one never reached the hook.
            bool dismissed = state != RightState.Idle && Abandon();
            swallowRelease = false;
            lastX = x; lastY = y;
            target = IntPtr.Zero;
            var s = Settings;
            if (s.Paused) { state = RightState.Passthrough; return false; }

            PressContext ctx = null;
            if (radialOpen)
            {
                ctx = probe.Probe(x, y);
                // A press on Vaela's own windows (the menu itself) is theirs. Anywhere else the
                // menu goes, as upstream's overlay closes when it loses focus, and the press
                // continues as usual.
                if (ctx.OwnWindow) { state = RightState.Passthrough; return false; }
                if (!dismissed) Emit(RightEffectKind.RadialDismiss);
            }
            // Shift + right button skips Vaela for the whole drag. With gestures off there is no
            // radial hold either (the setting is "Right-button gestures and radial menu").
            if (shift || !s.Gestures) { state = RightState.Passthrough; return false; }
            if (ctx == null) ctx = probe.Probe(x, y);
            if (ctx.OwnWindow || !ctx.Covered || ctx.Fullscreen || ctx.KeepsRightButton || ctx.Elevated)
            {
                state = RightState.Passthrough;
                return false;
            }
            // A viewport app gets the press at once; Vaela only watches the stroke. No radial here:
            // the app has the press and would get the release on the menu.
            if (ctx.Viewport && ctx.AppWindow)
            {
                state = RightState.Shared;
                sharedOut = false;
                trailShown = false;
                gesture.Begin(x, y);
                target = ctx.Root;
                return false;
            }
            // Shell UI, taskbars, menus and popups handle their own right clicks.
            if (!ctx.AppWindow && !ctx.Desktop) { state = RightState.Passthrough; return false; }

            state = RightState.Down;
            pressId++;
            gesture.Begin(x, y);
            trailShown = false;
            radialDismissed = false;
            hovered = false;
            hoverPending = false;
            if (ctx.AppWindow)
            {
                target = ctx.Root;
                effects.Add(new RightEffect { Kind = RightEffectKind.Activate, Target = target });
            }
            holdActive = true;
            effects.Add(new RightEffect { Kind = RightEffectKind.StartHold, Ms = InputSnapshot.Clamp(s.Delay, 150, 2000), PressId = pressId });
            return true;
        }

        // ---- Pointer motion ------------------------------------------------------------------------
        // shift: Shift is held now. Never swallowed.
        public void Move(int x, int y, uint time, bool shift)
        {
            effects.Clear();
            lastX = x; lastY = y;
            switch (state)
            {
                case RightState.Shared:
                    if (!sharedOut && (shift || probe.Constrained()))
                    {
                        // The app steers (it confined or hid the pointer), or Shift: the stroke is the app's alone.
                        sharedOut = true;
                        EndTrail(false);
                    }
                    if (!sharedOut)
                    {
                        gesture.Update(x, y, Threshold);
                        TrailMove(x, y);
                    }
                    return;
                case RightState.Down:
                    if (shift) { PassDrag(); return; }
                    gesture.Update(x, y, Threshold);
                    if (gesture.Moved && holdActive) { holdActive = false; Emit(RightEffectKind.StopHold); }
                    TrailMove(x, y);
                    return;
                case RightState.Radial:
                    if (shift) { PassDrag(); return; }
                    if (radialDismissed) return;
                    // The pointer stays over the window that had the press, so the menu hears the
                    // position from here (throttled, always ending with the last one).
                    uint elapsed = unchecked(time - lastHover);
                    if (!hovered || elapsed >= HoverInterval)
                    {
                        hovered = true;
                        lastHover = time;
                        hoverPending = false;
                        Emit(RightEffectKind.RadialHover, x, y);
                    }
                    else
                    {
                        pendingX = x; pendingY = y;
                        if (!hoverPending)
                        {
                            hoverPending = true;
                            effects.Add(new RightEffect { Kind = RightEffectKind.HoverFlushLater, Ms = (int)Math.Max(1, HoverInterval - elapsed) });
                        }
                    }
                    return;
            }
        }

        // The flush timer asked for by HoverFlushLater.
        public void HoverFlush(uint time)
        {
            effects.Clear();
            if (state != RightState.Radial || radialDismissed || !hoverPending) return;
            hoverPending = false;
            hovered = true;
            lastHover = time;
            Emit(RightEffectKind.RadialHover, pendingX, pendingY);
        }

        // ---- Right button up -----------------------------------------------------------------------
        // Returns true to swallow the release.
        public bool Release(int x, int y, uint time)
        {
            effects.Clear();
            lastX = x; lastY = y;
            switch (state)
            {
                case RightState.Passthrough:
                    state = RightState.Idle;
                    // Shift handed over a press the menu was showing for, and the button went up
                    // before the menu was gone: the app never had the press, nor gets its release.
                    if (downOwed) { downOwed = false; return true; }
                    // A pen or touch press (PenPress) came between a dropped withheld press and its release.
                    if (swallowRelease) { swallowRelease = false; return true; }
                    return false;
                case RightState.Shared:
                    {
                        state = RightState.Idle;
                        EndTrail(true);
                        var stroke = gesture.Directions;
                        // Posted, so it runs after the app has its release and is not left holding the button.
                        if (!sharedOut && stroke.Length > 0 && !probe.Constrained()) RunStroke(stroke);
                        target = IntPtr.Zero;
                        return false;
                    }
                case RightState.Down:
                    {
                        state = RightState.Idle;
                        if (holdActive) { holdActive = false; Emit(RightEffectKind.StopHold); }
                        EndTrail(true);
                        if (gesture.Directions.Length > 0) RunStroke(gesture.Directions);
                        else Emit(RightEffectKind.InjectClick, x, y);   // the app's own context click, on release
                        target = IntPtr.Zero;
                        return true;
                    }
                case RightState.Radial:
                    state = RightState.Idle;
                    hoverPending = false;
                    if (!radialDismissed) Emit(RightEffectKind.RadialRelease, x, y);
                    return true;
                default:
                    // A release whose press Vaela withheld before it lost track (lock) is swallowed too.
                    // Unless Windows has the button down: then that release went past the hooks, and
                    // this one ends a press Windows saw and Vaela never did (made over an elevated
                    // window, say). Swallowed, it would leave the button down in Windows.
                    if (swallowRelease) { swallowRelease = false; return !probe.ButtonDown(); }
                    return false;
            }
        }

        // ---- Hold timer ----------------------------------------------------------------------------
        public void HoldElapsed(int id)
        {
            effects.Clear();
            if (state != RightState.Down || !holdActive || id != pressId) return;
            holdActive = false;
            if (gesture.Moved) return;
            state = RightState.Radial;
            radialDismissed = false;
            hovered = false;
            hoverPending = false;
            Emit(RightEffectKind.RadialOpen, (int)gesture.StartX, (int)gesture.StartY);
        }

        // ---- Keyboard ------------------------------------------------------------------------------
        // Shift went down: a withheld press goes to the app after all (once the radial menu is off
        // the screen, if it was showing) and the drag passes through until the release (upstream
        // passRightDrag). The hook thread first makes sure the press still looks held.
        public void ShiftPressed()
        {
            effects.Clear();
            if (state == RightState.Down || state == RightState.Radial) PassDrag();
            else if (state == RightState.Shared && !sharedOut) { sharedOut = true; EndTrail(false); }
        }

        // Esc closed the radial menu while the button is still held: its release is swallowed quietly.
        public void RadialClosedByKey()
        {
            effects.Clear();
            if (state == RightState.Radial) { radialDismissed = true; hoverPending = false; }
        }

        // The UI thread has taken the radial menu off the screen after InjectDownLater (id: its
        // PressId): the press Shift handed over goes to the app now, under the pointer, unless its
        // release came first or another press began.
        public void MenuGone(int id)
        {
            effects.Clear();
            if (state != RightState.Passthrough || !downOwed || id != pressId) return;
            downOwed = false;
            Emit(RightEffectKind.InjectDown, lastX, lastY);
        }

        // ---- Pen and touch -------------------------------------------------------------------------
        // Windows' own right click from a pen's barrel button or a touch press-and-hold. It is never
        // withheld, replayed or read as a stroke (upstream has no pen or touch gestures), and it
        // leaves a mouse press in progress alone: another device says nothing about that press's
        // release. Returns false: the press passes.
        public bool PenPress()
        {
            effects.Clear();
            if (state == RightState.Idle) state = RightState.Passthrough;
            return false;
        }

        // Its release, which passes too. Ends what PenPress started and nothing else.
        public bool PenRelease()
        {
            effects.Clear();
            if (state == RightState.Passthrough && !downOwed) state = RightState.Idle;
            return false;
        }

        // ---- Lost presses --------------------------------------------------------------------------
        // Session locked or the input desktop changed (UAC, Ctrl+Alt+Del): back to idle (upstream
        // resets on lock). A withheld press keeps its release swallowed should it still arrive,
        // also through a second reset (a lock raises both the session and the desktop switch).
        public void Reset()
        {
            effects.Clear();
            bool withheld = Withholds;
            Abandon();
            swallowRelease = swallowRelease || withheld;
            target = IntPtr.Zero;
        }

        // The press's release may have gone past the hooks: the pointer is over an elevated window
        // (UIPI hides its input from them), Windows had input they never saw, or a hook was removed.
        // Dropped as Reset does: nothing reaches the app (never InjectDown or InjectClick), the radial
        // menu and the trail go, a withheld press keeps its release swallowed should it still come,
        // and a shared press ends without its stroke.
        public void PressLost() { Reset(); }

        // The press this machine has just withheld goes to the app after all: its hook call ended
        // so late that Windows may have stopped waiting for it (LowLevelHooksTimeout) and passed it
        // on. The whole press is the app's, as with Shift: no hold, menu or stroke, and nothing
        // injected (the app has the press already, or gets it as the hook call returns without
        // swallowing it). Only right after Press.
        public void PressPassed()
        {
            effects.Clear();
            if (state != RightState.Down) return;
            if (holdActive) { holdActive = false; Emit(RightEffectKind.StopHold); }
            EndTrail(false);
            hoverPending = false;
            state = RightState.Passthrough;
            target = IntPtr.Zero;
        }

        // ---- Helpers -------------------------------------------------------------------------------
        double Threshold { get { return InputSnapshot.Clamp(Settings.Threshold, 12, 120); } }

        void PassDrag()
        {
            if (holdActive) { holdActive = false; Emit(RightEffectKind.StopHold); }
            bool menu = state == RightState.Radial;
            if (menu && !radialDismissed) Emit(RightEffectKind.RadialDismiss);
            EndTrail(false);
            state = RightState.Passthrough;
            hoverPending = false;
            target = IntPtr.Zero;
            if (menu)
            {
                // The menu's window (closed by Esc a moment ago, or about to close) may still be
                // under the pointer: injected now, the press would land on it, not on the app.
                downOwed = true;
                effects.Add(new RightEffect { Kind = RightEffectKind.InjectDownLater, X = lastX, Y = lastY, PressId = pressId });
            }
            else Emit(RightEffectKind.InjectDown, lastX, lastY);
        }

        // Drops the current press. Returns whether it dismissed the radial menu.
        bool Abandon()
        {
            if (holdActive) { holdActive = false; Emit(RightEffectKind.StopHold); }
            EndTrail(false);
            bool dismiss = state == RightState.Radial && !radialDismissed;
            if (dismiss) Emit(RightEffectKind.RadialDismiss);
            hoverPending = false;
            downOwed = false;
            state = RightState.Idle;
            return dismiss;
        }

        void RunStroke(string stroke)
        {
            var action = Settings.BindingFor(stroke);
            if (action.Length > 0) effects.Add(new RightEffect { Kind = RightEffectKind.RunAction, Action = action, Target = target });
        }

        void TrailMove(int x, int y)
        {
            if (!Settings.Trail || !gesture.Moved) return;
            if (!trailShown)
            {
                trailShown = true;
                Emit(RightEffectKind.TrailBegin, (int)gesture.StartX, (int)gesture.StartY);
            }
            Emit(RightEffectKind.TrailPoint, x, y);
        }

        void EndTrail(bool fade)
        {
            if (!trailShown) return;
            trailShown = false;
            effects.Add(new RightEffect { Kind = RightEffectKind.TrailEnd, Fade = fade });
        }
    }
}
