// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;

namespace Vaela.Input
{
    // Answers the state machines' questions with whatever a test sets. No system calls.
    sealed class InputFakeProbe : IRightProbe, IKeyProbe
    {
        public PressContext Context = App(0x1234);
        public bool ConstrainedNow;
        public bool ButtonDownNow;   // Windows' own view of the right button (InputRightSim keeps it)
        public string Foreground = "Notepad";
        public bool ForegroundOnCovered = true;
        public int Probes, ForegroundAsks;

        public PressContext Probe(int x, int y) { Probes++; return Context; }
        public bool Constrained() { return ConstrainedNow; }
        public bool ButtonDown() { return ButtonDownNow; }
        public string ForegroundClass() { ForegroundAsks++; return Foreground; }
        public bool ForegroundCovered() { ForegroundAsks++; return ForegroundOnCovered; }

        public static PressContext App(long hwnd)
        {
            return new PressContext { Root = new IntPtr(hwnd), Covered = true, AppWindow = true };
        }
    }

    // Drives InputRightButton like the hook thread does and keeps every effect in order.
    sealed class InputRightSim
    {
        public readonly InputFakeProbe Probe = new InputFakeProbe();
        public readonly InputRightButton M;
        public readonly List<RightEffect> Log = new List<RightEffect>();
        public uint T = 100000;
        public bool Shift, RadialOpen;

        // What the application under the pointer has seen of the right button.
        public int AppDowns, AppUps;

        public InputRightSim()
        {
            M = new InputRightButton(Probe);
            M.Settings = InputSnapshot.Defaults();
        }

        public InputSnapshot Settings { get { return M.Settings; } }

        // Windows has the right button down (one bit for every device, as GetAsyncKeyState): after
        // a press or an injected down it got, until a release or an injected up it got.
        public bool WindowsDown { get { return Probe.ButtonDownNow; } }

        void Take()
        {
            foreach (var e in M.Effects)
            {
                Log.Add(e);
                if (e.Kind == RightEffectKind.InjectDown) { AppDowns++; Probe.ButtonDownNow = true; }
                if (e.Kind == RightEffectKind.InjectClick) { AppDowns++; AppUps++; Probe.ButtonDownNow = false; }
            }
        }

        public bool Press(int x, int y)
        {
            T += 10;
            bool swallow = M.Press(x, y, T, Shift, RadialOpen);
            if (!swallow) { AppDowns++; Probe.ButtonDownNow = true; }
            Take();
            return swallow;
        }

        // A press or release that went past the hooks (the pointer over an elevated window, a hook
        // Windows removed): Windows has it, the state machine never hears of it, and neither does
        // the app the counts above are about.
        public void UnseenPress() { T += 10; Probe.ButtonDownNow = true; }
        public void UnseenRelease() { T += 10; Probe.ButtonDownNow = false; }

        public void Move(int x, int y) { Move(x, y, 10); }
        public void Move(int x, int y, uint dt)
        {
            T += dt;
            M.Move(x, y, T, Shift);
            Take();
        }

        public bool Release(int x, int y)
        {
            T += 10;
            bool swallow = M.Release(x, y, T);
            if (!swallow) { AppUps++; Probe.ButtonDownNow = false; }
            Take();
            return swallow;
        }

        public void Hold() { T += (uint)Settings.Delay; M.HoldElapsed(M.PressId); Take(); }
        public void Flush(uint dt) { T += dt; M.HoverFlush(T); Take(); }
        public void ShiftDown() { M.ShiftPressed(); Take(); }
        public void EscCloses() { M.RadialClosedByKey(); Take(); }
        public void Reset() { M.Reset(); Take(); }
        public void PressLost() { M.PressLost(); Take(); }
        // The hook call for the last press ended too late: the press it had withheld goes to the
        // app after all (the hook returns without swallowing it).
        public void PressPassed()
        {
            bool withheld = M.State == RightState.Down;
            M.PressPassed();
            if (withheld) { AppDowns++; Probe.ButtonDownNow = true; }
            Take();
        }
        // The UI thread hid the menu after the last InjectDownLater and posted back.
        public void MenuGone()
        {
            int id = M.PressId;
            for (int i = Log.Count - 1; i >= 0; i--) if (Log[i].Kind == RightEffectKind.InjectDownLater) { id = Log[i].PressId; break; }
            M.MenuGone(id);
            Take();
        }

        // A pen's barrel button or a touch press-and-hold (the hook thread's PenPress path).
        public bool PenPress()
        {
            T += 10;
            bool swallow = M.PenPress();
            if (!swallow) { AppDowns++; Probe.ButtonDownNow = true; }
            Take();
            return swallow;
        }

        public bool PenRelease()
        {
            T += 10;
            bool swallow = M.PenRelease();
            if (!swallow) { AppUps++; Probe.ButtonDownNow = false; }
            Take();
            return swallow;
        }

        public void Clear() { Log.Clear(); }

        public int Count(RightEffectKind kind) { return Log.Count(e => e.Kind == kind); }

        public RightEffect First(RightEffectKind kind)
        {
            foreach (var e in Log) if (e.Kind == kind) return e;
            throw new CheckFailedException("no " + kind + " in " + Trace);
        }

        public RightEffect LastOf(RightEffectKind kind)
        {
            for (int i = Log.Count - 1; i >= 0; i--) if (Log[i].Kind == kind) return Log[i];
            throw new CheckFailedException("no " + kind + " in " + Trace);
        }

        public string Trace { get { return Log.Count == 0 ? "(nothing)" : string.Join(" ", Log.Select(e => e.ToString()).ToArray()); } }
        public string Kinds { get { return string.Join(" ", Log.Select(e => e.Kind.ToString()).ToArray()); } }

        // The app saw as many releases as presses, and never a release before its press.
        public void CheckBalanced(string what)
        {
            Check.Equal(AppDowns, AppUps, what + ": app presses vs releases (" + Trace + ")");
        }
    }

    // Drives InputKeyboard like the hook thread does, with a fake of Windows' own key state:
    // keys whose press passed through are down there until their release passes.
    sealed class InputKeySim
    {
        public readonly InputFakeProbe Probe = new InputFakeProbe();
        public readonly HashSet<int> SystemKeys = new HashSet<int>();
        public readonly InputModTracker Mods;
        public readonly InputKeyboard K;
        public readonly List<KeyEffect> Log = new List<KeyEffect>();
        public bool Recording, RadialOpen;
        public uint T = 500000;

        public InputKeySim()
        {
            Mods = new InputModTracker(delegate (int vk) { return SystemKeys.Contains(vk); });
            K = new InputKeyboard(Probe, Mods);
            K.Settings = InputSnapshot.Defaults();
        }

        public InputSnapshot Settings { get { return K.Settings; } set { K.Settings = value; } }

        public static int Id(int vk) { return InputKeyboard.KeyId(vk, vk + 1, false); }

        static int Canonical(int vk)
        {
            if (vk == Native.VK_SHIFT) return Native.VK_LSHIFT;
            if (vk == Native.VK_CONTROL) return Native.VK_LCONTROL;
            if (vk == Native.VK_MENU) return Native.VK_LMENU;
            return vk;
        }

        public bool Down(int vk) { return Down(vk, 30); }
        public bool Down(int vk, uint dt)
        {
            T += dt;
            bool swallow = K.Down(vk, Id(vk), T, Recording, RadialOpen);
            Log.AddRange(K.Effects);
            if (!swallow) SystemKeys.Add(Canonical(vk));
            return swallow;
        }

        public bool Up(int vk)
        {
            T += 30;
            bool swallow = K.Up(vk, Id(vk));
            Log.AddRange(K.Effects);
            if (!swallow) SystemKeys.Remove(Canonical(vk));
            return swallow;
        }

        // A mouse side button, as the mouse hook hands it over (Windows' key state never sees it).
        public bool ButtonDown(int vk)
        {
            T += 30;
            bool swallow = K.ButtonDown(vk, T, Recording);
            Log.AddRange(K.Effects);
            return swallow;
        }

        public bool ButtonUp(int vk)
        {
            T += 30;
            bool swallow = K.ButtonUp(vk);
            Log.AddRange(K.Effects);
            return swallow;
        }

        // Returns whether the press was swallowed; checks its release went the same way.
        public bool Click(int vk)
        {
            bool down = ButtonDown(vk);
            bool up = ButtonUp(vk);
            Check.Equal(down, up, "the release of button " + vk + " goes where its press went");
            return down;
        }

        // Presses the keys in order and releases them in reverse. Returns whether the last key's
        // press was swallowed.
        public bool Tap(params int[] keys)
        {
            bool last = false;
            for (int i = 0; i < keys.Length; i++) last = Down(keys[i]);
            for (int i = keys.Length - 1; i >= 0; i--) Up(keys[i]);
            return last;
        }

        public int Count(KeyEffectKind kind) { return Log.Count(e => e.Kind == kind); }
        public string Actions { get { return string.Join(",", Log.Where(e => e.Kind == KeyEffectKind.RunAction).Select(e => e.Action).ToArray()); } }
        public string Trace { get { return Log.Count == 0 ? "(nothing)" : string.Join(" ", Log.Select(e => e.ToString()).ToArray()); } }
        public void Clear() { Log.Clear(); }

        // A snapshot whose shortcuts are the defaults with some replaced: "id=keys" ("id=" removes).
        public static InputSnapshot With(LayoutMode layout, params string[] overrides)
        {
            var s = InputSnapshot.Defaults();
            s.Layout = layout;
            var map = new Dictionary<string, string>();
            foreach (var o in overrides) { int i = o.IndexOf('='); map[o.Substring(0, i)] = o.Substring(i + 1); }
            var list = new List<InputShortcut>();
            foreach (var def in Catalog.Shortcuts)
            {
                string keys;
                if (!map.TryGetValue(def.Id, out keys)) keys = def.DefaultKeys;
                KeyCombo c;
                if (KeyCombo.TryParse(keys, out c)) list.Add(new InputShortcut(def, c));
            }
            s.Shortcuts = list.ToArray();
            return s;
        }
    }
}
