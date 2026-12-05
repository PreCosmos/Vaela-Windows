// SPDX-License-Identifier: GPL-2.0-or-later
using System;

namespace Vaela.Input
{
    // The right button's state machine (upstream plugin.cpp pointerButton / pointerMotion and
    // tests/mouse.cpp), with the hook thread's probes faked.
    static class InputRightButtonTests
    {
        static readonly IntPtr Window = new IntPtr(0x1234);

        [VaelaTest]
        public static void QuickClickReplaysOnRelease()
        {
            var s = new InputRightSim();
            Check.That(s.Press(100, 100), "the press is withheld");
            Check.Equal(RightState.Down, s.M.State, "down");
            Check.Equal(Window, s.First(RightEffectKind.Activate).Target, "activates the window under the press");
            Check.Equal(500, s.First(RightEffectKind.StartHold).Ms, "hold timer at the default 0.5 s");
            s.Move(103, 102);
            Check.Equal(0, s.Count(RightEffectKind.StopHold), "jitter keeps the hold");
            Check.That(s.Release(103, 102), "the release is withheld too");
            Check.Equal(1, s.Count(RightEffectKind.InjectClick), "replayed as the app's own click");
            Check.Equal(1, s.Count(RightEffectKind.StopHold), "the hold stops");
            Check.Equal(0, s.Count(RightEffectKind.RunAction) + s.Count(RightEffectKind.RadialOpen), "nothing else");
            Check.Equal(RightState.Idle, s.M.State, "idle");
            s.CheckBalanced("quick click");
        }

        [VaelaTest]
        public static void HoldOpensRadialHoverAndRelease()
        {
            var s = new InputRightSim();
            s.Press(200, 300);
            s.Hold();
            Check.Equal(RightState.Radial, s.M.State, "radial");
            var open = s.First(RightEffectKind.RadialOpen);
            Check.Equal(200, open.X, "opens where the button went down (x)");
            Check.Equal(300, open.Y, "opens where the button went down (y)");
            Check.That(s.M.RadialShowing, "showing");
            s.Move(260, 300, 20);
            Check.Equal(260, s.LastOf(RightEffectKind.RadialHover).X, "hover follows the pointer");
            s.Move(262, 301, 5);
            s.Move(265, 302, 5);
            Check.Equal(1, s.Count(RightEffectKind.RadialHover), "throttled to ~60 per second");
            Check.Equal(1, s.Count(RightEffectKind.HoverFlushLater), "one flush is scheduled");
            s.Flush(6);
            var last = s.LastOf(RightEffectKind.RadialHover);
            Check.Equal(265, last.X, "the flush delivers the last position (x)");
            Check.Equal(302, last.Y, "the flush delivers the last position (y)");
            s.Flush(5);
            Check.Equal(2, s.Count(RightEffectKind.RadialHover), "nothing pending, nothing flushed");
            Check.That(s.Release(270, 305), "release swallowed");
            var rel = s.First(RightEffectKind.RadialRelease);
            Check.Equal(270, rel.X, "release position");
            Check.Equal(0, s.Count(RightEffectKind.InjectClick), "no context click after the menu");
            Check.Equal(RightState.Idle, s.M.State, "idle");
            s.CheckBalanced("radial");
        }

        [VaelaTest]
        public static void HoverEveryIntervalWithoutFlush()
        {
            var s = new InputRightSim();
            s.Press(0, 0);
            s.Hold();
            for (int i = 1; i <= 5; i++) s.Move(i * 3, 0, 20);
            Check.Equal(5, s.Count(RightEffectKind.RadialHover), "slow moves all reach the menu");
            Check.Equal(0, s.Count(RightEffectKind.HoverFlushLater), "no flush needed");
        }

        [VaelaTest]
        public static void StrokeRunsBindingOnTheWindowUnderTheStart()
        {
            var s = new InputRightSim();
            s.Probe.Context = InputFakeProbe.App(0x777);
            s.Press(0, 0);
            s.Probe.Context = InputFakeProbe.App(0x999);   // another window under the end of the stroke
            s.Move(0, 40);
            Check.Equal(1, s.Count(RightEffectKind.StopHold), "moving cancels the hold");
            s.Move(0, 80);
            s.Move(40, 80);
            s.Hold();
            Check.Equal(0, s.Count(RightEffectKind.RadialOpen), "no radial after moving");
            Check.That(s.Release(40, 80), "release swallowed");
            var run = s.First(RightEffectKind.RunAction);
            Check.Equal("close", run.Action, "DR closes");
            Check.Equal(new IntPtr(0x777), run.Target, "the window under the stroke's start");
            Check.Equal(1, s.Probe.Probes, "asked once, at the press");
            Check.Equal(0, s.Count(RightEffectKind.InjectClick), "no context click");
            s.CheckBalanced("stroke");
        }

        [VaelaTest]
        public static void DefaultStrokeActions()
        {
            foreach (var st in Catalog.Strokes)
            {
                var s = new InputRightSim();
                int x = 500, y = 500;
                s.Press(x, y);
                foreach (char c in st.Stroke)
                    for (int i = 0; i < 5; i++)
                    {
                        if (c == 'L') x -= 10; else if (c == 'R') x += 10; else if (c == 'U') y -= 10; else y += 10;
                        s.Move(x, y);
                    }
                s.Release(x, y);
                Check.Equal(Catalog.DefaultBinding(st.Stroke), s.First(RightEffectKind.RunAction).Action, "stroke " + st.Arrows);
            }
        }

        [VaelaTest]
        public static void DisabledBindingDoesNothing()
        {
            var s = new InputRightSim();
            s.Settings.Bindings["L"] = "";
            s.Press(100, 100);
            s.Move(60, 100);
            Check.That(s.Release(60, 100), "still swallowed");
            Check.Equal(0, s.Count(RightEffectKind.RunAction), "Disabled runs nothing");
            Check.Equal(0, s.Count(RightEffectKind.InjectClick), "and opens no context menu");
            s.CheckBalanced("disabled");
        }

        [VaelaTest]
        public static void UnboundStrokeDoesNothing()
        {
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Move(140, 100);
            s.Move(100, 100);
            s.Move(140, 100);
            Check.Equal("RLR", s.M.Gesture.Directions, "stroke");
            s.Release(140, 100);
            Check.Equal(0, s.Count(RightEffectKind.RunAction) + s.Count(RightEffectKind.InjectClick), "nothing for an unbound stroke");
        }

        [VaelaTest]
        public static void CustomBindingForAnyStroke()
        {
            var s = new InputRightSim();
            s.Settings.Bindings["RL"] = "minimize";
            s.Press(100, 100);
            s.Move(140, 100);
            s.Move(100, 100);
            s.Release(100, 100);
            Check.Equal("minimize", s.First(RightEffectKind.RunAction).Action, "a stroke outside the list can be bound in the file");
        }

        [VaelaTest]
        public static void SmallMoveStillClicks()
        {
            // Past 8 px the hold is gone, but no stroke yet: upstream still sends the context click.
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Move(112, 100);
            Check.Equal(1, s.Count(RightEffectKind.StopHold), "hold cancelled");
            s.Hold();
            Check.Equal(0, s.Count(RightEffectKind.RadialOpen), "no radial");
            s.Release(112, 100);
            Check.Equal(1, s.Count(RightEffectKind.InjectClick), "context click");
            s.CheckBalanced("small move");
        }

        [VaelaTest]
        public static void StaleHoldTimerIgnored()
        {
            var s = new InputRightSim();
            s.Press(10, 10);
            int first = s.M.PressId;
            s.Release(10, 10);
            s.Press(10, 10);
            s.M.HoldElapsed(first);
            Check.Equal(0, s.M.Effects.Count, "the old press's timer does nothing");
            Check.Equal(RightState.Down, s.M.State, "still down");
            s.Hold();
            Check.Equal(1, s.Count(RightEffectKind.RadialOpen), "the current press's timer opens the menu");
        }

        [VaelaTest]
        public static void HoldDelayFromSettings()
        {
            var s = new InputRightSim();
            s.Settings.Delay = 1200;
            s.Press(0, 0);
            Check.Equal(1200, s.First(RightEffectKind.StartHold).Ms, "custom delay");
            s.Release(0, 0);
            s.Settings.Delay = 20;
            s.Press(0, 0);
            Check.Equal(150, s.LastOf(RightEffectKind.StartHold).Ms, "at least 150 ms");
            s.Release(0, 0);
            s.Settings.Delay = 99999;
            s.Press(0, 0);
            Check.Equal(2000, s.LastOf(RightEffectKind.StartHold).Ms, "at most 2 s");
        }

        [VaelaTest]
        public static void ThresholdFromSettings()
        {
            var s = new InputRightSim();
            s.Settings.Threshold = 60;
            s.Press(0, 0);
            s.Move(40, 0);
            Check.Equal("", s.M.Gesture.Directions, "40 px is short of 60");
            s.Move(65, 0);
            Check.Equal("R", s.M.Gesture.Directions, "65 px makes R");
        }

        [VaelaTest]
        public static void ShiftHeldAtPressPassesTheDrag()
        {
            var s = new InputRightSim();
            s.Shift = true;
            Check.That(!s.Press(100, 100), "the press reaches the app");
            Check.Equal(RightState.Passthrough, s.M.State, "passthrough");
            Check.Equal(0, s.Probe.Probes, "nothing to look up");
            s.Shift = false;   // released first: the drag stays the app's
            s.Move(140, 100);
            s.Move(180, 100);
            s.Hold();
            Check.That(!s.Release(180, 100), "the release reaches the app");
            Check.Equal(0, s.Log.Count, "Vaela does nothing: " + s.Trace);
            s.CheckBalanced("shift first");
        }

        [VaelaTest]
        public static void ShiftDuringHoldHandsThePressBack()
        {
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Move(104, 100);
            s.ShiftDown();
            var inject = s.First(RightEffectKind.InjectDown);
            Check.Equal(104, inject.X, "pressed where the pointer is");
            Check.Equal(1, s.Count(RightEffectKind.StopHold), "no radial");
            Check.Equal(RightState.Passthrough, s.M.State, "passthrough");
            s.Shift = true;
            s.Move(140, 110);
            s.Shift = false;
            s.Move(180, 120);
            Check.That(!s.Release(180, 120), "the release reaches the app");
            Check.Equal(0, s.Count(RightEffectKind.RunAction) + s.Count(RightEffectKind.InjectClick), "no gesture, no extra click");
            s.CheckBalanced("shift after right");
        }

        [VaelaTest]
        public static void ShiftAfterStrokeHandsThePressBack()
        {
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Move(135, 100);
            Check.Equal("R", s.M.Gesture.Directions, "a stroke has begun");
            s.ShiftDown();
            Check.Equal(1, s.Count(RightEffectKind.InjectDown), "press handed to the app");
            s.Release(135, 100);
            Check.Equal(0, s.Count(RightEffectKind.RunAction), "the stroke is the app's");
            s.CheckBalanced("shift after stroke");
        }

        [VaelaTest]
        public static void ShiftAfterRadialOpenedClosesIt()
        {
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Hold();
            s.ShiftDown();
            Check.Equal("Activate StartHold RadialOpen RadialDismiss InjectDownLater", s.Kinds, "effects");
            Check.Equal(1, s.Count(RightEffectKind.RadialDismiss), "menu closed");
            Check.Equal(s.M.PressId, s.First(RightEffectKind.InjectDownLater).PressId, "for this press");
            Check.Equal(0, s.AppDowns, "not while the menu's window may still be under the pointer");
            Check.Equal(RightState.Passthrough, s.M.State, "the drag is the app's");
            Check.That(s.M.OwesDown && s.M.Withholds, "the app is owed the press");
            s.MenuGone();
            Check.Equal(1, s.Count(RightEffectKind.InjectDown), "press handed to the app once the menu is gone");
            Check.That(!s.M.OwesDown && !s.M.Withholds, "nothing owed");
            s.MenuGone();
            Check.Equal(1, s.Count(RightEffectKind.InjectDown), "only once");
            Check.That(!s.Release(100, 100), "release to the app");
            Check.Equal(0, s.Count(RightEffectKind.RadialRelease), "the menu hears nothing more");
            s.CheckBalanced("shift with radial");
        }

        [VaelaTest]
        public static void ReleaseBeforeTheMenuIsGoneGivesTheAppNothing()
        {
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Hold();
            s.ShiftDown();
            Check.That(s.Release(100, 100), "the app never had the press, so not its release either");
            Check.Equal(RightState.Idle, s.M.State, "idle");
            s.MenuGone();
            Check.Equal(0, s.Count(RightEffectKind.InjectDown), "nothing injected after the release");
            Check.Equal(0, s.AppDowns + s.AppUps, "the app saw nothing");
            Check.That(!s.Release(100, 100), "a later release is not swallowed");
            Check.Equal(1, s.AppUps, "(a stray one, as any)");
        }

        [VaelaTest]
        public static void ShiftAfterEscWaitsForTheMenuToo()
        {
            // Esc closed the menu a moment ago: its Dismiss is posted, the window may still be there.
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Hold();
            s.EscCloses();
            s.ShiftDown();
            Check.Equal(0, s.Count(RightEffectKind.RadialDismiss), "Esc already closed it");
            Check.Equal(1, s.Count(RightEffectKind.InjectDownLater), "the press waits for the menu");
            s.MenuGone();
            Check.Equal(1, s.Count(RightEffectKind.InjectDown), "then goes to the app");
            Check.That(!s.Release(100, 100), "with its release");
            s.CheckBalanced("esc then shift");
        }

        [VaelaTest]
        public static void StaleMenuGoneIsIgnored()
        {
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Hold();
            s.ShiftDown();
            int handed = s.M.PressId;
            s.Press(300, 300);   // its release never came; a new press
            s.M.MenuGone(handed);
            Check.Equal(0, s.M.Effects.Count, "the old press's turn is over");
            s.Hold();
            s.ShiftDown();
            s.M.MenuGone(handed);
            Check.Equal(0, s.M.Effects.Count, "another press's id does nothing");
            Check.That(s.M.OwesDown, "the new press still waits for its own");
        }

        [VaelaTest]
        public static void LockWhileHandingOverSwallowsTheRelease()
        {
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Hold();
            s.ShiftDown();
            s.Reset();
            Check.That(s.M.SwallowsNextRelease, "the app never had the press");
            s.MenuGone();
            Check.Equal(0, s.Count(RightEffectKind.InjectDown), "nothing after the lock");
            Check.That(s.Release(100, 100), "its release is swallowed");
            s.CheckBalanced("lock while handing over");
        }

        [VaelaTest]
        public static void PressLostFromDownInjectsNothing()
        {
            // The release went past the hooks (an elevated window under the pointer, a removed hook).
            var s = new InputRightSim();
            s.Settings.Trail = true;
            s.Press(100, 100);
            s.Move(140, 100);
            Check.That(s.M.Withholds && s.M.Watched, "withheld and watched");
            s.Clear();
            s.PressLost();
            Check.Equal("TrailEnd(now)", s.Trace, "only the trail goes");
            Check.Equal(RightState.Idle, s.M.State, "idle");
            Check.That(!s.M.Watched, "nothing left to watch");
            s.ShiftDown();
            s.Move(160, 100);
            Check.Equal(0, s.Count(RightEffectKind.InjectDown) + s.Count(RightEffectKind.InjectClick) + s.Count(RightEffectKind.RunAction),
                "Shift injects nothing afterwards: " + s.Trace);
            Check.That(s.Release(160, 100), "should the release still come, it is swallowed");
            s.CheckBalanced("lost from down");
        }

        [VaelaTest]
        public static void PressLostDuringTheHoldStopsIt()
        {
            var s = new InputRightSim();
            s.Press(100, 100);
            s.PressLost();
            Check.Equal(1, s.Count(RightEffectKind.StopHold), "the hold stops");
            s.Hold();
            Check.Equal(0, s.Count(RightEffectKind.RadialOpen), "no menu for a press that is gone");
        }

        [VaelaTest]
        public static void PressLostFromRadialClosesTheMenu()
        {
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Hold();
            s.PressLost();
            Check.Equal(1, s.Count(RightEffectKind.RadialDismiss), "menu closed");
            Check.That(!s.M.RadialShowing, "not showing");
            s.ShiftDown();
            Check.Equal(0, s.Count(RightEffectKind.InjectDown) + s.Count(RightEffectKind.InjectDownLater), "Shift injects nothing");
            Check.That(s.Release(100, 100), "swallowed");
            Check.Equal(0, s.Count(RightEffectKind.RadialRelease), "the menu hears nothing");
            s.CheckBalanced("lost from radial");
        }

        [VaelaTest]
        public static void PressLostTwiceStaysBalanced()
        {
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Hold();
            s.PressLost();
            s.Reset();
            s.PressLost();
            Check.Equal(1, s.Count(RightEffectKind.RadialDismiss), "closed once");
            Check.That(s.M.SwallowsNextRelease, "still owed");
            Check.That(s.Release(100, 100), "swallowed");
            Check.That(!s.Release(100, 100), "a second release passes");
            Check.That(s.Press(100, 100), "the next press is handled as usual");
            Check.That(s.Release(100, 100), "and its release");
            Check.Equal(1, s.Count(RightEffectKind.InjectClick), "replayed");
            Check.Equal(1, s.AppUps - s.AppDowns, "only the one stray release");
        }

        [VaelaTest]
        public static void PressLostEndsASharedPressWithoutItsStroke()
        {
            var s = new InputRightSim();
            s.Settings.Trail = true;
            s.Probe.Context.Viewport = true;
            s.Press(0, 0);
            Check.That(s.M.Watched && !s.M.Withholds, "the app has a shared press; Vaela watches it");
            s.Move(40, 0);
            s.Move(80, 0);
            s.PressLost();
            Check.Equal(RightState.Idle, s.M.State, "idle");
            Check.That(!s.LastOf(RightEffectKind.TrailEnd).Fade, "the trail goes at once");
            Check.That(!s.M.SwallowsNextRelease, "the app had the press: its release is not Vaela's");
            Check.That(!s.Release(80, 0), "a late release passes");
            Check.Equal(0, s.Count(RightEffectKind.RunAction), "no stroke");
            s.CheckBalanced("lost shared");
        }

        [VaelaTest]
        public static void PressHandledTooLateGoesToTheApp()
        {
            // The press's hook call ended so late that Windows may have passed the press on already.
            var s = new InputRightSim();
            s.Settings.Trail = true;
            Check.That(s.Press(100, 100), "withheld at first");
            s.PressPassed();
            Check.Equal(RightState.Passthrough, s.M.State, "the press is the app's");
            Check.Equal(1, s.AppDowns, "the app has it");
            Check.Equal(1, s.Count(RightEffectKind.StopHold), "the hold stops");
            Check.That(!s.M.Withholds && !s.M.Watched, "nothing withheld or watched");
            s.Hold();
            s.Move(160, 100);
            s.ShiftDown();
            Check.Equal(0, s.Count(RightEffectKind.RadialOpen) + s.Count(RightEffectKind.InjectDown) + s.Count(RightEffectKind.InjectDownLater) +
                s.Count(RightEffectKind.InjectClick) + s.Count(RightEffectKind.TrailBegin), "Vaela adds nothing: " + s.Trace);
            Check.That(!s.Release(160, 100), "the release is the app's too");
            Check.Equal(0, s.Count(RightEffectKind.RunAction), "no stroke");
            s.CheckBalanced("press passed");
            // A lock in between: the app had the press, so its release is not swallowed.
            var r = new InputRightSim();
            r.Press(100, 100);
            r.PressPassed();
            r.Reset();
            Check.That(!r.M.SwallowsNextRelease, "nothing owed");
            Check.That(!r.Release(100, 100), "the release passes");
            r.CheckBalanced("press passed, then a lock");
            // Only a press the machine withholds is passed on.
            var v = new InputRightSim();
            v.Probe.Context.Viewport = true;
            v.Press(0, 0);
            v.PressPassed();
            Check.Equal(RightState.Shared, v.M.State, "a shared press stays shared");
            Check.Equal(0, v.Log.Count, "and nothing happens: " + v.Trace);
        }

        [VaelaTest]
        public static void PenPressIsNeverWithheld()
        {
            var s = new InputRightSim();
            s.Settings.Trail = true;
            Check.That(!s.PenPress(), "the pen's press reaches the app");
            Check.Equal(RightState.Passthrough, s.M.State, "passthrough");
            Check.That(!s.M.Watched, "nothing to watch");
            s.Hold();
            Check.That(!s.PenRelease(), "and its release");
            Check.Equal(RightState.Idle, s.M.State, "idle");
            Check.Equal(0, s.Log.Count, "no activation, hold, menu or replay: " + s.Trace);
            Check.Equal(0, s.Probe.Probes, "nothing looked up");
            s.CheckBalanced("pen");
        }

        [VaelaTest]
        public static void PenPressLeavesAMousePressAlone()
        {
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Move(140, 100);
            Check.That(!s.PenPress(), "the pen passes");
            Check.That(!s.PenRelease(), "both ways");
            Check.Equal(RightState.Down, s.M.State, "the mouse stroke goes on");
            s.Release(140, 100);
            Check.Equal("next", s.First(RightEffectKind.RunAction).Action, "and runs");
            s.CheckBalanced("pen during a stroke");
        }

        [VaelaTest]
        public static void PenPressBetweenALockedPressAndItsRelease()
        {
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Reset();
            s.PenPress();
            Check.That(s.M.SwallowsNextRelease, "the mouse release is still owed");
            Check.That(s.Release(100, 100), "the mouse release is swallowed");
            Check.That(!s.PenRelease(), "the pen's release passes");
            s.CheckBalanced("pen between");
        }

        [VaelaTest]
        public static void ShiftOnMotionHandsThePressBack()
        {
            // upstream pointerMotion: a move with Shift held passes the drag even if the key press was missed.
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Shift = true;
            s.Move(110, 100);
            Check.Equal(1, s.Count(RightEffectKind.InjectDown), "handed back");
            s.Shift = false;
            Check.That(!s.Release(110, 100), "release to the app");
            s.CheckBalanced("shift on motion");
        }

        [VaelaTest]
        public static void ViewportAppSharesTheButton()
        {
            var s = new InputRightSim();
            s.Probe.Context.Viewport = true;
            Check.That(!s.Press(0, 0), "the app has the press at once");
            Check.Equal(RightState.Shared, s.M.State, "shared");
            Check.Equal(0, s.Count(RightEffectKind.StartHold) + s.Count(RightEffectKind.Activate), "no hold, no activation");
            s.Move(40, 0);
            s.Move(80, 0);
            s.Hold();
            Check.Equal(0, s.Count(RightEffectKind.RadialOpen), "never the radial menu");
            Check.That(!s.Release(80, 0), "and the release");
            var run = s.First(RightEffectKind.RunAction);
            Check.Equal("next", run.Action, "the drawn stroke still runs");
            Check.Equal(Window, run.Target, "on the app's window");
            s.CheckBalanced("viewport");
        }

        [VaelaTest]
        public static void ViewportClickIsTheAppsAlone()
        {
            var s = new InputRightSim();
            s.Probe.Context.Viewport = true;
            s.Press(0, 0);
            s.Release(0, 0);
            Check.Equal(0, s.Log.Count, "nothing beyond the app's own click: " + s.Trace);
            s.CheckBalanced("viewport click");
        }

        [VaelaTest]
        public static void ViewportSteeringIsTheAppsAlone()
        {
            var s = new InputRightSim();
            s.Probe.Context.Viewport = true;
            s.Press(0, 0);
            s.Probe.ConstrainedNow = true;      // the 3D view hid and confined the pointer
            s.Move(40, 0);
            s.Probe.ConstrainedNow = false;     // and let it go again before the end
            s.Move(80, 0);
            s.Move(120, 0);
            s.Release(120, 0);
            Check.Equal(0, s.Count(RightEffectKind.RunAction), "a steering drag runs no gesture");
        }

        [VaelaTest]
        public static void ViewportConstrainedAtRelease()
        {
            var s = new InputRightSim();
            s.Probe.Context.Viewport = true;
            s.Press(0, 0);
            s.Move(40, 0);
            s.Probe.ConstrainedNow = true;
            s.Release(40, 0);
            Check.Equal(0, s.Count(RightEffectKind.RunAction), "constrained at the release");
        }

        [VaelaTest]
        public static void ViewportShiftIsTheAppsAlone()
        {
            var s = new InputRightSim();
            s.Probe.Context.Viewport = true;
            s.Press(0, 0);
            s.Shift = true;
            s.Move(40, 0);
            s.Shift = false;
            s.Move(80, 0);
            s.Release(80, 0);
            Check.Equal(0, s.Count(RightEffectKind.RunAction), "Shift during the drag (motion)");
            var k = new InputRightSim();
            k.Probe.Context.Viewport = true;
            k.Press(0, 0);
            k.ShiftDown();
            k.Move(40, 0);
            k.Release(40, 0);
            Check.Equal(0, k.Count(RightEffectKind.RunAction), "Shift during the drag (key)");
            Check.Equal(0, k.Count(RightEffectKind.InjectDown), "the app already has the press");
        }

        static void CheckPassesThrough(InputRightSim s, string what)
        {
            Check.That(!s.Press(100, 100), what + ": press passes");
            Check.Equal(RightState.Passthrough, s.M.State, what + ": passthrough");
            s.Move(140, 100);
            s.Move(180, 100);
            s.Hold();
            Check.That(!s.Release(180, 100), what + ": release passes");
            Check.Equal(0, s.Log.Count, what + ": Vaela does nothing: " + s.Trace);
            s.CheckBalanced(what);
        }

        [VaelaTest]
        public static void FullScreenWindowIsLeftAlone()
        {
            var s = new InputRightSim();
            s.Probe.Context.Fullscreen = true;
            CheckPassesThrough(s, "full screen");
        }

        [VaelaTest]
        public static void UncoveredMonitorIsLeftAlone()
        {
            var s = new InputRightSim();
            s.Probe.Context.Covered = false;
            CheckPassesThrough(s, "uncovered monitor");
        }

        [VaelaTest]
        public static void OwnWindowsKeepTheirClicks()
        {
            var s = new InputRightSim();
            s.Probe.Context.OwnWindow = true;
            CheckPassesThrough(s, "Vaela's window");
        }

        [VaelaTest]
        public static void ListedAppKeepsTheRightButton()
        {
            var s = new InputRightSim();
            s.Probe.Context.KeepsRightButton = true;
            CheckPassesThrough(s, "keeps the right button");
            var v = new InputRightSim();
            v.Probe.Context.KeepsRightButton = true;
            v.Probe.Context.Viewport = true;
            CheckPassesThrough(v, "listed in both lists");
        }

        [VaelaTest]
        public static void ElevatedWindowIsLeftAlone()
        {
            var s = new InputRightSim();
            s.Probe.Context.Elevated = true;
            CheckPassesThrough(s, "elevated");
        }

        [VaelaTest]
        public static void ShellUiKeepsItsMenus()
        {
            var s = new InputRightSim();
            s.Probe.Context.AppWindow = false;   // the taskbar, a menu, a popup
            CheckPassesThrough(s, "shell UI");
        }

        [VaelaTest]
        public static void GesturesOffPassesAndNoRadial()
        {
            var s = new InputRightSim();
            s.Settings.Gestures = false;
            CheckPassesThrough(s, "gestures off");
            Check.Equal(0, s.Probe.Probes, "nothing looked up");
        }

        [VaelaTest]
        public static void PausedPassesEverything()
        {
            var s = new InputRightSim();
            s.Settings.Paused = true;
            s.RadialOpen = true;
            CheckPassesThrough(s, "paused");
            Check.Equal(0, s.Probe.Probes, "nothing looked up");
        }

        [VaelaTest]
        public static void DesktopGesturesHaveNoTarget()
        {
            var s = new InputRightSim();
            s.Probe.Context = new PressContext { Root = new IntPtr(0x55), Covered = true, Desktop = true };
            Check.That(s.Press(100, 100), "withheld on the desktop");
            Check.Equal(0, s.Count(RightEffectKind.Activate), "the desktop is not activated");
            s.Move(60, 100);
            s.Release(60, 100);
            var run = s.First(RightEffectKind.RunAction);
            Check.Equal("previous", run.Action, "L");
            Check.Equal(IntPtr.Zero, run.Target, "no target: the last active window");
            var c = new InputRightSim();
            c.Probe.Context = new PressContext { Root = new IntPtr(0x55), Covered = true, Desktop = true };
            c.Press(5, 5);
            c.Release(5, 5);
            Check.Equal(1, c.Count(RightEffectKind.InjectClick), "the desktop's own menu on a quick click");
        }

        [VaelaTest]
        public static void PressWithRadialOpenDismissesFirst()
        {
            // Sticky menu (from the keyboard, or released on its hub); a right press elsewhere.
            var s = new InputRightSim();
            s.RadialOpen = true;
            Check.That(s.Press(100, 100), "then handled as usual");
            Check.Equal(RightEffectKind.RadialDismiss, s.Log[0].Kind, "the menu goes first: " + s.Kinds);
            Check.Equal(1, s.Count(RightEffectKind.StartHold), "a new hold");
            s.RadialOpen = false;
            s.Release(100, 100);
            Check.Equal(1, s.Count(RightEffectKind.InjectClick), "a quick click");
        }

        [VaelaTest]
        public static void PressOnTheMenuItselfKeepsIt()
        {
            var s = new InputRightSim();
            s.RadialOpen = true;
            s.Probe.Context.OwnWindow = true;
            CheckPassesThrough(s, "on the menu");
            Check.Equal(0, s.Count(RightEffectKind.RadialDismiss), "the menu stays");
        }

        [VaelaTest]
        public static void ShiftPressWithRadialOpenStillDismisses()
        {
            var s = new InputRightSim();
            s.RadialOpen = true;
            s.Shift = true;
            Check.That(!s.Press(100, 100), "Shift passes the press");
            Check.Equal(1, s.Count(RightEffectKind.RadialDismiss), "the app under it gets the click, the menu closes");
        }

        [VaelaTest]
        public static void EscClosesTheMenuWhileHeld()
        {
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Hold();
            s.EscCloses();
            Check.That(!s.M.RadialShowing, "closed");
            s.Move(150, 100, 50);
            Check.Equal(0, s.Count(RightEffectKind.RadialHover), "no hover for a closed menu");
            Check.That(s.Release(150, 100), "the release is still Vaela's");
            Check.Equal(0, s.Count(RightEffectKind.RadialRelease) + s.Count(RightEffectKind.InjectClick), "and does nothing");
            s.CheckBalanced("esc");
        }

        [VaelaTest]
        public static void EscDuringStrokeChangesNothing()
        {
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Move(140, 100);
            s.EscCloses();
            Check.Equal(RightState.Down, s.M.State, "the stroke goes on");
            s.Release(140, 100);
            Check.Equal("next", s.First(RightEffectKind.RunAction).Action, "and runs");
        }

        [VaelaTest]
        public static void LockWhileWithheldSwallowsTheRelease()
        {
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Reset();
            Check.Equal(RightState.Idle, s.M.State, "idle");
            Check.Equal(1, s.Count(RightEffectKind.StopHold), "hold stopped");
            Check.That(s.M.SwallowsNextRelease, "release still owed");
            Check.That(s.Release(100, 100), "the app never had the press, so not its release either");
            Check.Equal(0, s.Count(RightEffectKind.InjectClick), "no click after a lock");
            Check.That(!s.Release(100, 100), "a second release passes");
            Check.Equal(1, s.AppUps, "one stray release reached the app");
        }

        [VaelaTest]
        public static void SecondResetKeepsTheReleaseOwed()
        {
            // Locking raises both the session switch and the desktop switch.
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Reset();
            s.Reset();
            Check.That(s.M.SwallowsNextRelease, "still owed after two resets");
            Check.That(s.Release(100, 100), "swallowed");
            s.CheckBalanced("two resets");
            var r = new InputRightSim();
            r.Press(100, 100);
            r.Hold();
            r.Reset();
            r.Reset();
            Check.Equal(1, r.Count(RightEffectKind.RadialDismiss), "the menu is closed once");
            Check.That(r.Release(100, 100), "swallowed");
            r.CheckBalanced("two resets with the menu");
        }

        [VaelaTest]
        public static void LockWhilePassedLetsTheReleaseThrough()
        {
            var s = new InputRightSim();
            s.Shift = true;
            s.Press(100, 100);
            s.Shift = false;
            s.Reset();
            Check.That(!s.M.SwallowsNextRelease, "nothing owed");
            Check.That(!s.Release(100, 100), "the app gets its release");
            s.CheckBalanced("lock while passed");
        }

        [VaelaTest]
        public static void LockWithRadialOpenDismissesIt()
        {
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Hold();
            s.Reset();
            Check.Equal(1, s.Count(RightEffectKind.RadialDismiss), "menu closed");
            Check.That(s.Release(100, 100), "release swallowed");
            Check.Equal(0, s.Count(RightEffectKind.RadialRelease), "the menu hears nothing");
            s.CheckBalanced("lock with radial");
        }

        [VaelaTest]
        public static void NewPressAfterLostReleaseStartsOver()
        {
            var s = new InputRightSim();
            s.Press(100, 100);
            int first = s.M.PressId;
            s.Clear();
            Check.That(s.Press(300, 300), "the new press is handled");
            Check.Equal("StopHold Activate StartHold", s.Kinds, "the old hold stops, a new one starts");
            Check.That(s.M.PressId != first, "a new press id");
            s.Release(300, 300);
            Check.Equal(1, s.Count(RightEffectKind.InjectClick), "a quick click");
        }

        [VaelaTest]
        public static void NewPressAfterLockIsNormal()
        {
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Reset();
            s.Press(100, 100);
            Check.That(!s.M.SwallowsNextRelease, "the owed release is forgotten");
            Check.That(s.Release(100, 100), "swallowed as usual");
            Check.Equal(1, s.Count(RightEffectKind.InjectClick), "and replayed");
            s.CheckBalanced("after lock");
        }

        [VaelaTest]
        public static void LostReleaseInRadialClosesIt()
        {
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Hold();
            s.RadialOpen = true;
            s.Press(400, 400);
            Check.Equal(1, s.Count(RightEffectKind.RadialDismiss), "closed once, not twice: " + s.Kinds);
            Check.Equal(RightState.Down, s.M.State, "the new press is down");
        }

        [VaelaTest]
        public static void TrailFollowsTheStroke()
        {
            var s = new InputRightSim();
            s.Settings.Trail = true;
            s.Press(100, 100);
            s.Move(104, 100);
            Check.Equal(0, s.Count(RightEffectKind.TrailBegin), "no trail for a click");
            s.Move(115, 100);
            var begin = s.First(RightEffectKind.TrailBegin);
            Check.Equal(100, begin.X, "the trail starts at the press");
            Check.Equal(1, s.Count(RightEffectKind.TrailPoint), "and reaches the pointer");
            s.Move(140, 100);
            Check.Equal(2, s.Count(RightEffectKind.TrailPoint), "points follow");
            s.Release(140, 100);
            Check.That(s.LastOf(RightEffectKind.TrailEnd).Fade, "fades out after the release");
            Check.Equal(1, s.Count(RightEffectKind.TrailBegin), "one trail");
        }

        [VaelaTest]
        public static void TrailOffByDefault()
        {
            Check.That(!Config.Current.ShowGestureTrail, "off in the defaults");
            Check.That(!InputSnapshot.FromConfig().Trail, "and in the snapshot");
            var s = new InputRightSim();
            s.Press(100, 100);
            s.Move(160, 100);
            s.Release(160, 100);
            Check.Equal(0, s.Count(RightEffectKind.TrailBegin) + s.Count(RightEffectKind.TrailPoint) + s.Count(RightEffectKind.TrailEnd), "no trail");
        }

        [VaelaTest]
        public static void TrailEndsAtOnceWhenTheAppTakesOver()
        {
            var s = new InputRightSim();
            s.Settings.Trail = true;
            s.Press(100, 100);
            s.Move(140, 100);
            s.ShiftDown();
            Check.That(!s.LastOf(RightEffectKind.TrailEnd).Fade, "gone at once with Shift");
            var v = new InputRightSim();
            v.Settings.Trail = true;
            v.Probe.Context.Viewport = true;
            v.Press(0, 0);
            v.Move(40, 0);
            Check.Equal(1, v.Count(RightEffectKind.TrailBegin), "viewport strokes are drawn too");
            v.Probe.ConstrainedNow = true;
            v.Move(60, 0);
            Check.That(!v.LastOf(RightEffectKind.TrailEnd).Fade, "gone at once when the app steers");
            v.Release(60, 0);
            Check.Equal(1, v.Count(RightEffectKind.TrailEnd), "ended once");
        }

        [VaelaTest]
        public static void AppAlwaysGetsBalancedClicks()
        {
            // Random presses (some handled too late to withhold), moves, holds, Shift, Esc, locks,
            // lost releases, pen clicks and the menu going away: whatever happens, the app under
            // the pointer never sees a release without its press or a press without its release.
            var rnd = new Random(1234);
            var kinds = new[] { "app", "viewport", "full", "keeps", "own", "desktop", "shell", "uncovered", "elevated" };
            for (int round = 0; round < 3000; round++)
            {
                var s = new InputRightSim();
                s.Settings.Trail = rnd.Next(2) == 0;
                s.Settings.Gestures = rnd.Next(8) != 0;
                s.RadialOpen = rnd.Next(5) == 0;
                var ctx = InputFakeProbe.App(0x100 + round);
                switch (kinds[rnd.Next(kinds.Length)])
                {
                    case "viewport": ctx.Viewport = true; break;
                    case "full": ctx.Fullscreen = true; break;
                    case "keeps": ctx.KeepsRightButton = true; break;
                    case "own": ctx.OwnWindow = true; break;
                    case "desktop": ctx.AppWindow = false; ctx.Desktop = true; break;
                    case "shell": ctx.AppWindow = false; break;
                    case "uncovered": ctx.Covered = false; break;
                    case "elevated": ctx.Elevated = true; break;
                }
                s.Probe.Context = ctx;
                s.Shift = rnd.Next(6) == 0;
                int x = 500, y = 500;
                s.Press(x, y);
                if (rnd.Next(10) == 0) s.PressPassed();
                int steps = rnd.Next(12);
                for (int i = 0; i < steps; i++)
                {
                    switch (rnd.Next(12))
                    {
                        case 0: s.Hold(); break;
                        case 1: s.ShiftDown(); break;
                        case 2: s.EscCloses(); break;
                        case 3: if (rnd.Next(4) == 0) s.Reset(); break;
                        case 4: s.Flush((uint)rnd.Next(30)); break;
                        case 5: s.Probe.ConstrainedNow = !s.Probe.ConstrainedNow; break;
                        case 6: s.MenuGone(); break;
                        case 7: if (rnd.Next(4) == 0) s.PressLost(); break;
                        case 8: s.PenPress(); s.PenRelease(); break;
                        default:
                            x += rnd.Next(-50, 51); y += rnd.Next(-50, 51);
                            s.Shift = rnd.Next(10) == 0;
                            s.Move(x, y, (uint)rnd.Next(1, 40));
                            break;
                    }
                    Check.That(s.AppUps <= s.AppDowns, "round " + round + ": release before press: " + s.Trace);
                }
                s.Release(x, y);
                s.CheckBalanced("round " + round);
                Check.Equal(RightState.Idle, s.M.State, "round " + round + ": idle after the release");
            }
        }

        [VaelaTest]
        public static void OwedReleaseOfAPressWindowsSawGoesThrough()
        {
            // A withheld press is dropped (the pointer went over an elevated window) and released
            // there, past the hooks. The next press is made over that window too (Windows has it,
            // Vaela never hears of it) and released over another one: that release is Windows'.
            var s = new InputRightSim();
            s.Press(100, 100);
            s.PressLost();
            Check.That(s.M.SwallowsNextRelease, "the dropped press's release is owed");
            s.UnseenRelease();
            s.UnseenPress();
            Check.That(!s.Release(300, 100), "the release of the press Windows saw passes");
            Check.That(!s.WindowsDown, "the button is up in Windows too");
            Check.That(!s.M.SwallowsNextRelease, "nothing owed any more");
            Check.Equal(0, s.Count(RightEffectKind.InjectDown) + s.Count(RightEffectKind.InjectClick), "nothing injected");
            // The dropped press's own release, Windows having the button up: still swallowed.
            var r = new InputRightSim();
            r.Press(100, 100);
            r.PressLost();
            Check.That(r.Release(100, 100), "swallowed: the app never had the press");
            Check.Equal(0, r.AppUps, "no stray release");
            Check.That(!r.M.SwallowsNextRelease, "paid");
        }

        [VaelaTest]
        public static void WindowsNeverKeepsTheButtonDown()
        {
            // Press after press, some of whose presses or releases go past the hooks (the pointer
            // over an elevated window, a hook Windows removed; the watchdogs then drop a watched
            // press), with holds, Shift, Esc, locks, late presses and the menu going away between.
            // Whatever happens, once the button is up it is up in Windows too (nothing stuck), and
            // Vaela never passes a release Windows had no press for.
            var rnd = new Random(4321);
            var kinds = new[] { "app", "viewport", "keeps", "desktop", "shell", "elevated" };
            for (int round = 0; round < 3000; round++)
            {
                var s = new InputRightSim();
                s.Settings.Trail = rnd.Next(2) == 0;
                int presses = 1 + rnd.Next(4);
                for (int p = 0; p < presses; p++)
                {
                    string at = "round " + round + ", press " + p;
                    var ctx = InputFakeProbe.App(0x100 + p);
                    switch (kinds[rnd.Next(kinds.Length)])
                    {
                        case "viewport": ctx.Viewport = true; break;
                        case "keeps": ctx.KeepsRightButton = true; break;
                        case "desktop": ctx.AppWindow = false; ctx.Desktop = true; break;
                        case "shell": ctx.AppWindow = false; break;
                        case "elevated": ctx.Elevated = true; break;
                    }
                    s.Probe.Context = ctx;
                    int x = 500, y = 500;
                    if (rnd.Next(4) == 0) s.UnseenPress();
                    else
                    {
                        s.Shift = rnd.Next(8) == 0;
                        s.Press(x, y);
                        s.Shift = false;
                        if (rnd.Next(10) == 0) s.PressPassed();
                    }
                    int steps = rnd.Next(8);
                    for (int i = 0; i < steps; i++)
                    {
                        switch (rnd.Next(8))
                        {
                            case 0: s.Hold(); break;
                            case 1: s.ShiftDown(); break;
                            case 2: s.EscCloses(); break;
                            case 3: s.MenuGone(); break;
                            case 4: if (rnd.Next(3) == 0) s.Reset(); else s.PressLost(); break;
                            default:
                                x += rnd.Next(-50, 51); y += rnd.Next(-50, 51);
                                s.Move(x, y, (uint)rnd.Next(1, 40));
                                break;
                        }
                    }
                    if (rnd.Next(3) == 0)
                    {
                        s.UnseenRelease();
                        if (s.M.Watched) s.PressLost();
                    }
                    else
                    {
                        bool had = s.WindowsDown;
                        if (!s.Release(x, y)) Check.That(had, at + ": a release passed that Windows had no press for: " + s.Trace);
                    }
                    if (rnd.Next(3) == 0) s.MenuGone();   // late, after the release
                    Check.That(!s.WindowsDown, at + ": the button is up, but not in Windows: " + s.Trace);
                }
            }
        }
    }
}
