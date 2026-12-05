// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;

namespace Vaela.Input
{
    public enum KeyEffectKind
    {
        RunAction,       // Action
        SuppressStart,   // inject an unassigned key so a Win (or Alt) release opens nothing
        RadialDismiss,
        RecordDone,      // Text: canonical keys, "" = remove the shortcut, null = cancelled
    }

    public struct KeyEffect
    {
        public KeyEffectKind Kind;
        public string Action;
        public string Text;

        public override string ToString()
        {
            if (Kind == KeyEffectKind.RunAction) return "RunAction(" + Action + ")";
            if (Kind == KeyEffectKind.RecordDone) return "RecordDone(" + (Text == null ? "null" : "\"" + Text + "\"") + ")";
            return Kind.ToString();
        }
    }

    public interface IKeyProbe
    {
        string ForegroundClass();     // window class of the foreground window, "" if none
        bool ForegroundCovered();     // the foreground window is on a monitor Vaela runs on
    }

    // Which modifiers are held. Windows' own key state is the truth for modifier presses that
    // reached it (so a release the hook never saw, on the lock screen or over an elevated window,
    // cannot leave a modifier stuck); presses Vaela swallowed while recording only Vaela knows.
    public sealed class InputModTracker
    {
        readonly Func<int, bool> systemDown;
        readonly bool[] swallowed = new bool[256];

        public InputModTracker(Func<int, bool> systemDown) { this.systemDown = systemDown; }

        // The left-hand code for the generic modifier codes some injected input carries.
        static int Canonical(int vk)
        {
            switch (vk)
            {
                case Native.VK_SHIFT: return Native.VK_LSHIFT;
                case Native.VK_CONTROL: return Native.VK_LCONTROL;
                case Native.VK_MENU: return Native.VK_LMENU;
                default: return vk & 0xFF;
            }
        }

        // Windows already has this key down (its press reached it).
        public bool SystemDown(int vk) { return systemDown(Canonical(vk)); }

        public void Swallowed(int vk) { if (KeyCombo.IsModifierVk(vk)) swallowed[Canonical(vk)] = true; }
        public void Released(int vk) { if (KeyCombo.IsModifierVk(vk)) swallowed[Canonical(vk)] = false; }
        public void Clear() { Array.Clear(swallowed, 0, swallowed.Length); }

        // The modifiers held, not counting the key being processed.
        public Mods Held(int except)
        {
            int ex = Canonical(except);
            var m = Mods.None;
            if (Down(Native.VK_LWIN, ex) || Down(Native.VK_RWIN, ex)) m |= Mods.Win;
            if (Down(Native.VK_LCONTROL, ex) || Down(Native.VK_RCONTROL, ex)) m |= Mods.Ctrl;
            if (Down(Native.VK_LMENU, ex) || Down(Native.VK_RMENU, ex)) m |= Mods.Alt;
            if (Down(Native.VK_LSHIFT, ex) || Down(Native.VK_RSHIFT, ex)) m |= Mods.Shift;
            return m;
        }

        bool Down(int vk, int except)
        {
            if (vk == except) return false;
            return swallowed[vk] || systemDown(vk);
        }
    }

    // Vaela's keys, as upstream's plugin.cpp keyboardKey handles them, as a pure state machine:
    // recording a shortcut, Esc for the radial menu, layout keys (before Windows' own keys, only
    // in the layouts that use them) and the global shortcuts. Keys Vaela takes have their release
    // swallowed too (upstream capturedKeys). Each call returns whether to swallow the key and
    // leaves the work for the hook thread in Effects.
    public sealed class InputKeyboard
    {
        // A press of a key Vaela already took is its auto-repeat if it comes this soon after the
        // last one; later, its release must have been lost and it is a new press.
        public const int RepeatWindow = 1500;

        sealed class Taken
        {
            public string Action;   // "" for keys that only had to be swallowed
            public bool Repeats;    // layout keys run again while held
            public uint Last;
        }

        readonly Dictionary<int, Taken> captured = new Dictionary<int, Taken>();
        readonly List<KeyEffect> effects = new List<KeyEffect>();
        readonly IKeyProbe probe;
        readonly InputModTracker mods;

        public InputSnapshot Settings = new InputSnapshot();

        public InputKeyboard(IKeyProbe probe, InputModTracker mods)
        {
            this.probe = probe;
            this.mods = mods;
        }

        public IList<KeyEffect> Effects { get { return effects; } }
        public int CapturedCount { get { return captured.Count; } }
        public bool IsCaptured(int keyId) { return captured.ContainsKey(keyId); }

        // The physical key (scan code and extended flag), or the virtual key for injected input
        // that has no scan code.
        public static int KeyId(int vk, int scan, bool extended)
        {
            return scan != 0 ? 0x1000000 | ((scan & 0xFFFF) << 1) | (extended ? 1 : 0) : vk & 0xFF;
        }

        static KeyEffect Run(string action) { return new KeyEffect { Kind = KeyEffectKind.RunAction, Action = action }; }

        // A key went down (or repeats). recording: Settings waits for a shortcut. radialOpen: the
        // radial menu is showing. Returns true to swallow it.
        public bool Down(int vk, int keyId, uint time, bool recording, bool radialOpen)
        {
            effects.Clear();
            // The side buttons' codes come from the mouse hook (ButtonDown), never from a keyboard.
            if (KeyCombo.IsMouseVk(vk)) return false;
            bool modifier = KeyCombo.IsModifierVk(vk);
            var held = mods.Held(vk);

            // The auto-repeat of a press Windows already has (held since before recording began,
            // or before its layout took the key): taking it now would swallow its release and
            // leave the key stuck down in the app.
            if (!captured.ContainsKey(keyId) && mods.SystemDown(vk)) return false;

            if (recording)
            {
                // Every key is Vaela's while recording; modifiers alone do not finish it.
                captured[keyId] = new Taken { Action = "", Last = time };
                if (modifier) { mods.Swallowed(vk); return true; }
                string text;
                if (vk == Native.VK_ESCAPE && held == Mods.None) text = null;          // Esc cancels
                else if (vk == Native.VK_BACK && held == Mods.None) text = "";         // Backspace removes
                else text = new KeyCombo(held, vk).ToString();
                effects.Add(new KeyEffect { Kind = KeyEffectKind.RecordDone, Text = text });
                if ((held & (Mods.Win | Mods.Alt)) != 0) effects.Add(new KeyEffect { Kind = KeyEffectKind.SuppressStart });
                return true;
            }

            Taken taken;
            if (captured.TryGetValue(keyId, out taken))
            {
                if (unchecked(time - taken.Last) <= RepeatWindow)
                {
                    taken.Last = time;
                    if (taken.Repeats && !Settings.Paused && taken.Action.Length > 0) effects.Add(Run(taken.Action));
                    return true;
                }
                captured.Remove(keyId);
            }

            if (Settings.Paused || modifier) return false;

            // Esc closes the radial menu (upstream's overlay has the keyboard focus).
            if (vk == Native.VK_ESCAPE && radialOpen && (held & (Mods.Ctrl | Mods.Alt | Mods.Win)) == 0)
            {
                captured[keyId] = new Taken { Action = "", Last = time };
                effects.Add(new KeyEffect { Kind = KeyEffectKind.RadialDismiss });
                return true;
            }

            var match = Match(vk, held);
            if (match == null || KeepsF2(match)) return false;
            captured[keyId] = new Taken { Action = match.Def.Action, Repeats = match.Def.IsLayoutKey, Last = time };
            // Windows opens Start when Win goes up after no other key, and a menu bar after a lone Alt.
            if ((held & (Mods.Win | Mods.Alt)) != 0) effects.Add(new KeyEffect { Kind = KeyEffectKind.SuppressStart });
            effects.Add(Run(match.Def.Action));
            return true;
        }

        // A key went up. Returns true to swallow it (its press was Vaela's).
        public bool Up(int vk, int keyId)
        {
            effects.Clear();
            mods.Released(vk);
            return captured.Remove(keyId);
        }

        // The ids of the mouse's side buttons among the keys Vaela holds (apart from every key id).
        public static int ButtonId(int vk) { return 0x2000000 | (vk & 0xFF); }

        // A side button of the mouse went down (KeyCombo.MouseBackVk or MouseForwardVk): a key like
        // any other for the shortcuts and for recording one. Returns true to swallow it.
        public bool ButtonDown(int vk, uint time, bool recording)
        {
            effects.Clear();
            if (!KeyCombo.IsMouseVk(vk)) return false;
            int id = ButtonId(vk);
            captured.Remove(id);   // buttons never repeat: an earlier press lost its release
            var held = mods.Held(0);
            bool winOrAlt = (held & (Mods.Win | Mods.Alt)) != 0;
            if (recording)
            {
                captured[id] = new Taken { Action = "", Last = time };
                effects.Add(new KeyEffect { Kind = KeyEffectKind.RecordDone, Text = new KeyCombo(held, vk).ToString() });
                if (winOrAlt) effects.Add(new KeyEffect { Kind = KeyEffectKind.SuppressStart });
                return true;
            }
            if (Settings.Paused) return false;
            var match = Match(vk, held);
            if (match == null) return false;
            captured[id] = new Taken { Action = match.Def.Action, Last = time };
            if (winOrAlt) effects.Add(new KeyEffect { Kind = KeyEffectKind.SuppressStart });
            effects.Add(Run(match.Def.Action));
            return true;
        }

        // A side button went up. Returns true to swallow it (its press was Vaela's).
        public bool ButtonUp(int vk)
        {
            effects.Clear();
            return KeyCombo.IsMouseVk(vk) && captured.Remove(ButtonId(vk));
        }

        // Session locked: forget held keys (upstream clears capturedKeys on lock).
        public void Reset()
        {
            effects.Clear();
            captured.Clear();
            mods.Clear();
        }

        // The shortcut a key press triggers, or null. Layout keys come first (upstream runs them
        // before KGlobalAccel, so they win over Windows' Snap, virtual desktop and Magnifier keys
        // in their layouts) and only while the focused window is on a monitor Vaela runs on.
        public InputShortcut Match(int vk, Mods held)
        {
            var s = Settings;
            bool tiled = s.Layout == LayoutMode.Tiling, scroll = s.Layout == LayoutMode.Scrollable;
            if (tiled || scroll)
            {
                foreach (var e in s.Shortcuts)
                {
                    if (!e.Def.IsLayoutKey) continue;
                    if (!((tiled && e.Def.Tiled) || (scroll && e.Def.Scrollable))) continue;
                    if (!e.Combo.Matches(vk, held)) continue;
                    if (probe.ForegroundCovered()) return e;
                    break;
                }
            }
            foreach (var e in s.Shortcuts)
                if (!e.Def.IsLayoutKey && e.Combo.Matches(vk, held)) return e;
            return null;
        }

        // "F2 still renames in File Explorer and on the desktop": a plain-key Quick Commands
        // shortcut passes through to them.
        bool KeepsF2(InputShortcut match)
        {
            if (match.Def.Id != "Quick Commands" || !Settings.ExplorerKeepsF2 || match.Combo.Mods != Mods.None) return false;
            var cls = probe.ForegroundClass() ?? "";
            return cls == "CabinetWClass" || cls == "ExploreWClass" || cls == "Progman" || cls == "WorkerW";
        }
    }
}
