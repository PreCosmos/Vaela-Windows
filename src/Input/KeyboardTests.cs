// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;

namespace Vaela.Input
{
    // Vaela's keys (upstream plugin.cpp keyboardKey and shortcuts.h), with Windows' key state
    // faked: a key whose press passed through is down in Windows until its release passes.
    static class InputKeyboardTests
    {
        const int Win = Native.VK_LWIN, Ctrl = Native.VK_LCONTROL, Alt = Native.VK_LMENU, Shift = Native.VK_LSHIFT;
        const int F2 = Native.VK_F2, Left = Native.VK_LEFT, Right = Native.VK_RIGHT, Esc = Native.VK_ESCAPE;

        [VaelaTest]
        public static void GlobalShortcutAndItsRelease()
        {
            var k = new InputKeySim();
            Check.That(k.Down(F2), "F2 is Vaela's");
            Check.Equal("commands", k.Actions, "Quick Commands");
            Check.Equal(0, k.Count(KeyEffectKind.SuppressStart), "no Win or Alt involved");
            Check.That(k.K.IsCaptured(InputKeySim.Id(F2)), "held by Vaela");
            Check.That(k.Up(F2), "its release is swallowed too");
            Check.Equal(0, k.K.CapturedCount, "nothing held");
            Check.That(!k.Down('A'), "other keys pass");
            Check.That(!k.Up('A'), "and their releases");
            Check.Equal(0, k.SystemKeys.Count, "Windows has nothing down");
        }

        [VaelaTest]
        public static void WinCombinationSuppressesStart()
        {
            var k = new InputKeySim();
            Check.That(!k.Down(Win), "Win reaches Windows");
            Check.That(!k.Down(Ctrl), "Ctrl too");
            Check.That(k.Down('S'), "Win+Ctrl+S is Vaela's");
            Check.Equal("SuppressStart RunAction(settings)", k.Trace, "Start must not open when Win goes up");
            Check.That(k.Up('S'), "S's release swallowed");
            Check.That(!k.Up(Ctrl), "Ctrl's release reaches Windows");
            Check.That(!k.Up(Win), "Win's release reaches Windows");
            Check.Equal(0, k.SystemKeys.Count, "nothing left down in Windows");
        }

        [VaelaTest]
        public static void AltCombinationsSuppressTheMenuBar()
        {
            var k = new InputKeySim();
            Check.That(k.Tap(Win, Alt, Left), "Win+Alt+Left");
            Check.Equal("SuppressStart RunAction(focus-previous)", k.Trace, "Scroll to Previous Window");
            k.Clear();
            k.Settings = InputKeySim.With(LayoutMode.Float, "Quick Commands=Alt+Q");
            Check.That(k.Tap(Alt, 'Q'), "Alt+Q");
            Check.Equal("SuppressStart RunAction(commands)", k.Trace, "a lone Alt release would focus the menu bar");
            Check.That(!k.Tap(F2), "F2 is free again");
            Check.Equal(0, k.SystemKeys.Count, "nothing stuck");
        }

        [VaelaTest]
        public static void ExtraModifiersDoNotMatch()
        {
            var k = new InputKeySim();
            Check.That(!k.Tap(Shift, F2), "Shift+F2 is not F2");
            Check.That(!k.Tap(Win, Ctrl, Alt, 'S'), "Win+Ctrl+Alt+S is not Win+Ctrl+S");
            Check.That(!k.Tap(Ctrl, 'S'), "Ctrl+S is the app's");
            Check.Equal(0, k.Log.Count, "nothing ran: " + k.Trace);
            Check.Equal(0, k.SystemKeys.Count, "every key went up in Windows");
        }

        [VaelaTest]
        public static void RightHandAndGenericModifiers()
        {
            var k = new InputKeySim();
            Check.That(k.Tap(Native.VK_RWIN, Native.VK_RCONTROL, 'S'), "right Win and right Ctrl");
            Check.That(k.Tap(Win, Native.VK_CONTROL, 'S'), "the generic Ctrl code some injected input has");
            Check.That(k.Tap(Native.VK_RWIN, Ctrl, Native.VK_RMENU, Right), "mixed hands");
            Check.Equal("settings,settings,widen", k.Actions, "all matched");
            Check.Equal(0, k.SystemKeys.Count, "nothing stuck");
        }

        [VaelaTest]
        public static void LayoutKeysOnlyInTheirLayouts()
        {
            var k = new InputKeySim();   // Float
            Check.That(!k.Tap(Win, Left), "Float: Win+Left snaps as usual");
            Check.That(!k.Tap(Win, Native.VK_OEM_PLUS), "Float: Win+Plus is Magnifier's");
            Check.Equal(0, k.Probe.ForegroundAsks, "no layout key, nothing to ask");

            k.Settings = InputKeySim.With(LayoutMode.Tiling);
            Check.That(k.Tap(Win, Left), "Auto Tiling: Win+Left focuses the window to the left");
            Check.That(k.Tap(Win, Right), "and Win+Right the one to the right");
            Check.That(k.Tap(Win, Native.VK_OEM_PLUS), "Win+Plus widens");
            Check.That(k.Tap(Win, Native.VK_OEM_MINUS), "Win+Minus narrows");
            Check.That(!k.Tap(Win, Ctrl, Left), "Auto Tiling: Win+Ctrl+Left still switches virtual desktops");
            Check.Equal("focus-previous,focus-next,widen,narrow", k.Actions, "tiling keys");

            k.Clear();
            k.Settings = InputKeySim.With(LayoutMode.Scrollable);
            Check.That(k.Tap(Win, Ctrl, Left), "Scrollable: Win+Ctrl+Left moves the column");
            Check.That(k.Tap(Win, Ctrl, Right), "and to the right");
            Check.That(k.Tap(Win, Left), "Win+Left focuses");
            Check.Equal("column-left,column-right,focus-previous", k.Actions, "scrollable keys");
            Check.Equal(0, k.SystemKeys.Count, "nothing stuck");
        }

        [VaelaTest]
        public static void LayoutKeysNeedTheFocusOnACoveredMonitor()
        {
            var k = new InputKeySim();
            k.Settings = InputKeySim.With(LayoutMode.Scrollable);
            k.Probe.ForegroundOnCovered = false;
            Check.That(!k.Tap(Win, Left), "the focused window is on a monitor Vaela leaves alone: Windows snaps it");
            Check.Equal(1, k.Probe.ForegroundAsks, "asked once");
            Check.That(k.Tap(Win, Alt, Left), "global shortcuts work everywhere");
            Check.Equal("focus-previous", k.Actions, "only the global one ran");
            Check.Equal(1, k.Probe.ForegroundAsks, "global keys ask nothing");
        }

        [VaelaTest]
        public static void LayoutKeysComeFirst()
        {
            // The same keys for a layout key and a global shortcut: the layout key wins in its layouts.
            var k = new InputKeySim();
            k.Settings = InputKeySim.With(LayoutMode.Tiling, "widen=F2");
            k.Tap(F2);
            k.Settings = InputKeySim.With(LayoutMode.Float, "widen=F2");
            k.Tap(F2);
            k.Probe.ForegroundOnCovered = false;
            k.Settings = InputKeySim.With(LayoutMode.Tiling, "widen=F2");
            k.Tap(F2);
            Check.Equal("widen,commands,commands", k.Actions, "layout key, then the global one");
        }

        [VaelaTest]
        public static void PlusAndMinusVariants()
        {
            var k = new InputKeySim();
            k.Settings = InputKeySim.With(LayoutMode.Tiling);
            Check.That(k.Tap(Win, Native.VK_OEM_PLUS), "Win and the = key");
            Check.That(k.Tap(Win, Shift, Native.VK_OEM_PLUS), "Win+Shift and the = key (+)");
            Check.That(k.Tap(Win, Native.VK_ADD), "Win and numpad +");
            Check.That(k.Tap(Win, Native.VK_OEM_MINUS), "Win and -");
            Check.That(k.Tap(Win, Native.VK_SUBTRACT), "Win and numpad -");
            Check.That(!k.Tap(Win, Ctrl, Native.VK_OEM_PLUS), "not with Ctrl");
            Check.Equal("widen,widen,widen,narrow,narrow", k.Actions, "plus and minus");
        }

        [VaelaTest]
        public static void LayoutKeysRepeatWhileHeld()
        {
            var k = new InputKeySim();
            k.Settings = InputKeySim.With(LayoutMode.Scrollable);
            k.Down(Win);
            Check.That(k.Down(Right), "first press");
            Check.That(k.Down(Right, 500), "auto-repeat after the delay");
            Check.That(k.Down(Right, 33), "auto-repeat");
            Check.Equal("focus-next,focus-next,focus-next", k.Actions, "held: keeps scrolling");
            Check.Equal(1, k.Count(KeyEffectKind.SuppressStart), "Start suppressed once, at the first press");
            Check.That(k.Up(Right), "release swallowed");
            Check.That(!k.Up(Win), "Win goes up in Windows");
            Check.Equal(0, k.SystemKeys.Count, "nothing stuck");
        }

        [VaelaTest]
        public static void GlobalShortcutsDoNotRepeat()
        {
            var k = new InputKeySim();
            k.Down(F2);
            for (int i = 0; i < 20; i++) Check.That(k.Down(F2, 33), "auto-repeat " + i + " swallowed");
            Check.Equal("commands", k.Actions, "Quick Commands opens once");
            Check.That(k.Up(F2), "release swallowed");
            Check.That(k.Down(F2), "a new press");
            Check.Equal("commands,commands", k.Actions, "opens again");
        }

        [VaelaTest]
        public static void LostReleaseHeals()
        {
            // The release of a key Vaela took never arrived (the hook timed out, or the secure desktop had it).
            var k = new InputKeySim();
            k.Down(F2);
            Check.That(k.Down(F2, InputKeyboard.RepeatWindow + 500), "a press long after is a new press");
            Check.Equal("commands,commands", k.Actions, "and runs again");
            Check.Equal(1, k.K.CapturedCount, "one entry for the key");
            Check.That(k.Up(F2), "its release");
            Check.Equal(0, k.K.CapturedCount, "nothing held");
        }

        [VaelaTest]
        public static void KeyHeldBeforeItsLayoutStaysWindows()
        {
            // Win+Right held in Float (Windows snaps), then the layout becomes Scrollable: the
            // auto-repeat and the release stay Windows', or Right would be stuck down.
            var k = new InputKeySim();
            k.Down(Win);
            Check.That(!k.Down(Right), "Float: Windows' Snap");
            k.Settings = InputKeySim.With(LayoutMode.Scrollable);
            Check.That(!k.Down(Right, 500), "the auto-repeat stays Windows'");
            Check.That(!k.Up(Right), "and the release");
            Check.That(k.Down(Right), "the next press is Vaela's");
            Check.Equal("focus-next", k.Actions, "focus next");
        }

        [VaelaTest]
        public static void CustomAndRemovedShortcuts()
        {
            var k = new InputKeySim();
            k.Settings = InputKeySim.With(LayoutMode.Float, "Quick Commands=Ctrl+Space", "Vaela Settings=");
            Check.That(!k.Tap(F2), "F2 is no longer Vaela's");
            Check.That(k.Tap(Ctrl, Native.VK_SPACE), "Ctrl+Space opens Quick Commands");
            Check.That(!k.Tap(Win, Ctrl, 'S'), "a removed shortcut passes");
            Check.That(k.Tap(Win, Ctrl, 'M'), "the others keep their keys");
            Check.Equal("commands,radial", k.Actions, "only the assigned keys");
        }

        [VaelaTest]
        public static void F2RenamesInExplorerAndOnTheDesktop()
        {
            foreach (var cls in new[] { "CabinetWClass", "ExploreWClass", "Progman", "WorkerW" })
            {
                var k = new InputKeySim();
                k.Probe.Foreground = cls;
                Check.That(!k.Tap(F2), cls + ": F2 renames");
                Check.Equal(0, k.Log.Count, cls + ": Quick Commands stays closed");
            }
            var off = new InputKeySim();
            off.Probe.Foreground = "CabinetWClass";
            off.Settings.ExplorerKeepsF2 = false;
            Check.That(off.Tap(F2), "setting off: F2 is Vaela's in File Explorer too");

            var mod = new InputKeySim();
            mod.Probe.Foreground = "CabinetWClass";
            mod.Settings = InputKeySim.With(LayoutMode.Float, "Quick Commands=Ctrl+F2");
            Check.That(mod.Tap(Ctrl, F2), "keys with a modifier are Vaela's everywhere");

            var f3 = new InputKeySim();
            f3.Probe.Foreground = "Progman";
            f3.Settings = InputKeySim.With(LayoutMode.Float, "Quick Commands=F3");
            Check.That(!f3.Tap(F2 + 1), "any plain key for Quick Commands stays File Explorer's");

            var app = new InputKeySim();
            Check.That(app.Tap(F2), "in other apps F2 is Vaela's");
            var other = new InputKeySim();
            other.Probe.Foreground = "CabinetWClass";
            Check.That(other.Tap(Win, Ctrl, 'S'), "only Quick Commands is affected");
        }

        [VaelaTest]
        public static void EscClosesTheRadialMenu()
        {
            var k = new InputKeySim();
            Check.That(!k.Tap(Esc), "Esc is the app's while the menu is closed");
            k.RadialOpen = true;
            Check.That(k.Down(Esc), "Esc closes the open menu");
            Check.Equal("RadialDismiss", k.Trace, "dismiss");
            Check.That(k.Up(Esc), "its release is swallowed");
            k.Clear();
            Check.That(k.Tap(Shift, Esc), "Shift+Esc closes it too");
            k.Clear();
            Check.That(!k.Tap(Ctrl, Esc), "Ctrl+Esc stays Windows' (Start)");
            Check.Equal(0, k.Log.Count, "the menu is left alone");
        }

        [VaelaTest]
        public static void PausedPassesEverything()
        {
            var k = new InputKeySim();
            k.Settings = InputKeySim.With(LayoutMode.Scrollable);
            k.Settings.Paused = true;
            k.RadialOpen = true;
            Check.That(!k.Tap(F2), "F2");
            Check.That(!k.Tap(Win, Ctrl, 'S'), "Win+Ctrl+S");
            Check.That(!k.Tap(Win, Left), "layout keys");
            Check.That(!k.Tap(Esc), "Esc");
            Check.Equal(0, k.Log.Count, "nothing ran");
        }

        [VaelaTest]
        public static void PauseWhileAKeyIsHeld()
        {
            var k = new InputKeySim();
            k.Settings = InputKeySim.With(LayoutMode.Scrollable);
            k.Down(Win);
            k.Down(Right);
            var paused = InputKeySim.With(LayoutMode.Scrollable);
            paused.Paused = true;
            k.Settings = paused;
            Check.That(k.Down(Right, 33), "the held key stays Vaela's");
            Check.Equal("focus-next", k.Actions, "but does not repeat while paused");
            Check.That(k.Up(Right), "and its release is swallowed");
        }

        // ---- Recording a shortcut -----------------------------------------------------------------

        [VaelaTest]
        public static void RecordingTakesTheNextCombination()
        {
            var k = new InputKeySim();
            k.Recording = true;
            Check.That(k.Down(Win), "Win is held for the recording");
            Check.That(k.Down(Ctrl), "Ctrl too");
            Check.Equal(0, k.Log.Count, "modifiers alone do not finish it");
            Check.That(k.Down('K'), "K");
            Check.Equal("RecordDone(\"Win+Ctrl+K\") SuppressStart", k.Trace, "the combination");
            k.Recording = false;   // the hook thread ends the recording
            Check.That(k.Up('K'), "K's release");
            Check.That(k.Up(Ctrl), "Ctrl's release");
            Check.That(k.Up(Win), "Win's release");
            Check.Equal(0, k.SystemKeys.Count, "Windows saw none of it");
            Check.Equal(0, k.K.CapturedCount, "nothing held");
            Check.Equal(Mods.None, k.Mods.Held(0), "no modifier left held");
        }

        [VaelaTest]
        public static void RecordingIgnoresModifiersAlone()
        {
            var k = new InputKeySim();
            k.Recording = true;
            k.Tap(Shift);
            k.Tap(Ctrl);
            k.Tap(Win);
            k.Tap(Alt);
            k.Tap(Native.VK_RMENU);
            Check.Equal(0, k.Log.Count, "still waiting: " + k.Trace);
            Check.That(k.Tap(Shift, 'A'), "Shift+A");
            Check.Equal("RecordDone(\"Shift+A\")", k.Trace, "no stale modifiers");
        }

        [VaelaTest]
        public static void RecordingEscCancelsBackspaceRemoves()
        {
            var k = new InputKeySim();
            k.Recording = true;
            k.Tap(Esc);
            k.Tap(Native.VK_BACK);
            k.Tap(Shift, Esc);
            k.Tap(Ctrl, Native.VK_BACK);
            Check.Equal("RecordDone(null) RecordDone(\"\") RecordDone(\"Shift+Esc\") RecordDone(\"Ctrl+Backspace\")", k.Trace,
                "Esc and Backspace alone are commands, with modifiers they are keys");
        }

        [VaelaTest]
        public static void RecordingWithWinAlreadyHeld()
        {
            // Win went down before Settings started listening: Windows has it, so Start must be stopped.
            var k = new InputKeySim();
            k.Down(Win);
            k.Recording = true;
            Check.That(!k.Down(Win, 33), "Win's auto-repeat stays Windows'");
            Check.That(k.Down('J'), "J");
            Check.Equal("RecordDone(\"Win+J\") SuppressStart", k.Trace, "recorded with Win");
            k.Recording = false;
            Check.That(k.Up('J'), "J's release swallowed");
            Check.That(!k.Up(Win), "Win's release reaches Windows");
            Check.Equal(0, k.SystemKeys.Count, "nothing stuck");
        }

        [VaelaTest]
        public static void RecordingLeavesKeysHeldFromBefore()
        {
            var k = new InputKeySim();
            Check.That(!k.Down('A'), "typing");
            k.Recording = true;
            Check.That(!k.Down('A', 33), "its auto-repeat still types");
            Check.Equal(0, k.Log.Count, "not recorded");
            Check.That(!k.Up('A'), "its release reaches the app");
            Check.That(k.Down('B'), "the next key");
            Check.Equal("RecordDone(\"B\")", k.Trace, "is recorded");
        }

        [VaelaTest]
        public static void RecordingWorksWhilePausedAndBeatsShortcuts()
        {
            var k = new InputKeySim();
            k.Settings.Paused = true;
            k.Recording = true;
            Check.That(k.Tap(F2), "F2");
            k.Settings.Paused = false;
            k.RadialOpen = true;
            Check.That(k.Tap(Win, Ctrl, 'S'), "Win+Ctrl+S");
            Check.That(k.Tap(Esc), "Esc");
            Check.Equal("RecordDone(\"F2\") RecordDone(\"Win+Ctrl+S\") SuppressStart RecordDone(null)", k.Trace,
                "recorded; no shortcut ran and the menu stayed");
        }

        // ---- Numbered workspaces and the mouse's side buttons -----------------------------------------

        const int Back = KeyCombo.MouseBackVk, Forward = KeyCombo.MouseForwardVk, F1 = 0x70;

        [VaelaTest]
        public static void WinFKeysForWorkspaces()
        {
            var k = new InputKeySim();   // Float: they work in every layout
            Check.That(k.Tap(Win, F1), "Win+F1");
            Check.That(k.Tap(Win, F1 + 8), "Win+F9");
            Check.That(k.Tap(Win, Shift, F1 + 2), "Win+Shift+F3");
            Check.That(k.Tap(Native.VK_RWIN, Native.VK_RSHIFT, F1 + 8), "right Win and Shift, F9");
            Check.Equal("workspace-1,workspace-9,send-to-workspace-3,send-to-workspace-9", k.Actions, "switch and send");
            Check.Equal(4, k.Count(KeyEffectKind.SuppressStart), "Start never opens");
            k.Clear();
            Check.That(!k.Tap(F1), "F1 alone is the app's help");
            Check.That(!k.Tap(Shift, F1), "Shift+F1 too");
            Check.That(!k.Tap(Win, Ctrl, F1), "Win+Ctrl+F1 is not Vaela's");
            Check.That(!k.Tap(Win, F1 + 9), "Win+F10 has no workspace shortcut");
            Check.Equal(0, k.Log.Count, "nothing ran: " + k.Trace);
            Check.Equal(0, k.SystemKeys.Count, "nothing stuck");

            k.Settings = InputKeySim.With(LayoutMode.Scrollable, "Switch to Workspace 2=Ctrl+Alt+2", "Move Window to Workspace 1=");
            Check.That(!k.Tap(Win, F1 + 1), "Win+F2 is free once changed");
            Check.That(k.Tap(Ctrl, Alt, '2'), "the new keys");
            Check.That(!k.Tap(Win, Shift, F1), "a removed one passes");
            Check.Equal("workspace-2", k.Actions, "customized");
            Check.Equal(0, k.SystemKeys.Count, "nothing stuck after");
        }

        [VaelaTest]
        public static void SideButtonsFocusInScrollable()
        {
            var k = new InputKeySim();   // Float
            Check.That(!k.Click(Back), "Float: Back stays the app's");
            Check.That(!k.Click(Forward), "and Forward");
            Check.Equal(0, k.Probe.ForegroundAsks, "no layout, nothing to ask");
            k.Settings = InputKeySim.With(LayoutMode.Tiling);
            Check.That(!k.Click(Back) && !k.Click(Forward), "Auto Tiling: the app's too");
            Check.Equal(0, k.Log.Count, "nothing ran: " + k.Trace);

            k.Settings = InputKeySim.With(LayoutMode.Scrollable);
            Check.That(k.ButtonDown(Back), "Scrollable: Back is Vaela's");
            Check.Equal("RunAction(focus-previous)", k.Trace, "the window to the left; no Start to stop");
            Check.That(k.ButtonUp(Back), "its release is swallowed too");
            Check.That(k.Click(Forward), "Forward");
            Check.Equal("focus-previous,focus-next", k.Actions, "the window to the right");
            Check.Equal(0, k.K.CapturedCount, "nothing held");
            Check.That(k.Tap(Win, Left), "the keys still work beside them");
            Check.Equal(0, k.SystemKeys.Count, "nothing stuck");
        }

        [VaelaTest]
        public static void SideButtonsAndModifiers()
        {
            var k = new InputKeySim();
            k.Settings = InputKeySim.With(LayoutMode.Scrollable);
            k.Down(Ctrl);
            Check.That(!k.Click(Back), "Ctrl+Back is not Back");
            k.Up(Ctrl);
            Check.Equal(0, k.Log.Count, "nothing ran: " + k.Trace);

            k.Settings = InputKeySim.With(LayoutMode.Scrollable, "mouse-focus-previous=Win+MouseBack");
            Check.That(!k.Click(Back), "Back alone passes once it needs Win");
            k.Down(Win);
            Check.That(k.ButtonDown(Back), "Win+Back");
            Check.Equal("SuppressStart RunAction(focus-previous)", k.Trace, "Start must not open when Win goes up");
            Check.That(k.ButtonUp(Back), "released");
            Check.That(!k.Up(Win), "Win's release reaches Windows");
            Check.Equal(0, k.SystemKeys.Count, "nothing stuck");
        }

        [VaelaTest]
        public static void SideButtonsOnOtherMonitorsPausedAndCustom()
        {
            var k = new InputKeySim();
            k.Settings = InputKeySim.With(LayoutMode.Scrollable);
            k.Probe.ForegroundOnCovered = false;
            Check.That(!k.Click(Back), "the focused window is on a monitor Vaela leaves alone");
            k.Probe.ForegroundOnCovered = true;
            k.Settings.Paused = true;
            Check.That(!k.Click(Forward), "paused: the app's");
            Check.Equal(0, k.Log.Count, "nothing ran: " + k.Trace);

            // A side button for a global shortcut works in every layout; a removed one passes.
            k.Settings = InputKeySim.With(LayoutMode.Float, "Quick Commands=MouseForward", "mouse-focus-previous=");
            Check.That(k.Click(Forward), "Forward opens Quick Commands");
            k.Settings = InputKeySim.With(LayoutMode.Scrollable, "mouse-focus-previous=");
            Check.That(!k.Click(Back), "removed");
            Check.Equal("commands", k.Actions, "only Quick Commands ran");
        }

        [VaelaTest]
        public static void SideButtonLostReleaseHeals()
        {
            var k = new InputKeySim();
            k.Settings = InputKeySim.With(LayoutMode.Scrollable);
            Check.That(k.ButtonDown(Back), "taken");
            k.Settings = InputKeySim.With(LayoutMode.Float);   // its release never came; now a Float workspace
            Check.That(!k.ButtonDown(Back), "the next press is the app's");
            Check.That(!k.ButtonUp(Back), "and so is its release");
            Check.Equal(0, k.K.CapturedCount, "nothing held");
            Check.That(!k.ButtonUp(Forward), "a release Vaela never took passes");
            Check.That(!k.Down(Back) && !k.Up(Back), "a keyboard event with a button's code is no button");
            Check.That(!k.K.ButtonDown('A', k.T, false), "a key's code is no button");
            Check.Equal("focus-previous", k.Actions, "only the first press ran");
        }

        [VaelaTest]
        public static void RecordingASideButton()
        {
            var k = new InputKeySim();
            k.Settings.Paused = true;   // recording works while paused
            k.Recording = true;
            Check.That(k.ButtonDown(Forward), "Forward");
            Check.Equal("RecordDone(\"MouseForward\")", k.Trace, "recorded");
            k.Recording = false;
            Check.That(k.ButtonUp(Forward), "its release is swallowed");
            k.Clear();
            k.Recording = true;
            Check.That(k.Down(Win), "Win is held for the recording");
            Check.That(k.Down(Shift), "and Shift");
            Check.That(k.ButtonDown(Back), "Back");
            Check.Equal("RecordDone(\"Win+Shift+MouseBack\") SuppressStart", k.Trace, "with the modifiers");
            k.Recording = false;
            Check.That(k.ButtonUp(Back), "released");
            Check.That(k.Up(Shift) && k.Up(Win), "the modifiers' releases too");
            Check.Equal(0, k.SystemKeys.Count, "Windows saw none of it");
            Check.Equal(0, k.K.CapturedCount, "nothing held");
        }

        // ---- Helpers ------------------------------------------------------------------------------

        [VaelaTest]
        public static void ModTrackerCombinesWindowsAndSwallowed()
        {
            var down = new HashSet<int>();
            var m = new InputModTracker(delegate (int vk) { return down.Contains(vk); });
            Check.Equal(Mods.None, m.Held(0), "nothing");
            down.Add(Native.VK_RCONTROL);
            down.Add(Native.VK_LWIN);
            Check.Equal(Mods.Win | Mods.Ctrl, m.Held(0), "from Windows");
            Check.Equal(Mods.Win, m.Held(Native.VK_RCONTROL), "not counting the key being pressed");
            Check.Equal(Mods.Win | Mods.Ctrl, m.Held(Native.VK_LCONTROL), "the other Ctrl still counts");
            Check.That(m.SystemDown(Native.VK_LWIN), "Win is down");
            m.Swallowed(Native.VK_SHIFT);
            Check.Equal(Mods.Win | Mods.Ctrl | Mods.Shift, m.Held(0), "a swallowed Shift (generic code)");
            Check.That(!m.SystemDown(Native.VK_SHIFT), "Windows never saw it");
            m.Swallowed('A');
            m.Released(Native.VK_LSHIFT);
            Check.Equal(Mods.Win | Mods.Ctrl, m.Held(0), "released");
            m.Swallowed(Native.VK_RMENU);
            Check.Equal(Mods.Win | Mods.Ctrl | Mods.Alt, m.Held(0), "right Alt");
            m.Clear();
            Check.Equal(Mods.Win | Mods.Ctrl, m.Held(0), "Clear forgets swallowed keys only");
        }

        [VaelaTest]
        public static void KeyIdIsThePhysicalKey()
        {
            int leftCtrl = InputKeyboard.KeyId(Native.VK_LCONTROL, 0x1D, false);
            int rightCtrl = InputKeyboard.KeyId(Native.VK_RCONTROL, 0x1D, true);
            Check.That(leftCtrl != rightCtrl, "the extended flag tells the two Ctrl keys apart");
            Check.Equal(leftCtrl, InputKeyboard.KeyId(Native.VK_CONTROL, 0x1D, false), "the same key whatever code it reports");
            Check.That(InputKeyboard.KeyId(Left, 0x4B, true) != InputKeyboard.KeyId(0x64, 0x4B, false), "arrow key and numpad 4");
            Check.Equal(InputKeyboard.KeyId(0x64, 0x4B, false), InputKeyboard.KeyId(Left, 0x4B, false), "numpad 4 with Num Lock off is the same key");
            Check.Equal(0x41, InputKeyboard.KeyId(0x41, 0, false), "injected input without a scan code: the virtual key");
            Check.That(InputKeyboard.KeyId(0x41, 0x1E, false) > 0xFF, "physical keys never collide with virtual-key ids");
        }

        [VaelaTest]
        public static void ResetForgetsHeldKeys()
        {
            var k = new InputKeySim();
            k.Down(F2);
            k.Recording = true;
            k.Down(Shift);
            Check.Equal(2, k.K.CapturedCount, "F2 and the recorded Shift");
            Check.Equal(Mods.Shift, k.Mods.Held(0), "Shift held for the recording");
            k.K.Reset();
            Check.Equal(0, k.K.CapturedCount, "forgotten (upstream clears capturedKeys on lock)");
            Check.Equal(Mods.None, k.Mods.Held(0), "the swallowed Shift too");
            k.Recording = false;
            Check.That(!k.Up(F2), "a late release passes");
            Check.That(k.Down(F2), "and F2 works again");
        }
    }
}
