// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;

namespace Vaela
{
    [Flags]
    public enum Mods { None = 0, Win = 1, Ctrl = 2, Alt = 4, Shift = 8 }

    // A key with modifiers, written "Win+Ctrl+Alt+Shift+Key" (always in that order).
    // Key names: A-Z, 0-9, F1-F24, Left, Right, Up, Down, Space, Enter, Tab, Esc, Backspace,
    // Delete, Insert, Home, End, PageUp, PageDown, Plus, Minus, Num0-Num9, NumPlus, NumMinus,
    // NumMultiply, NumDivide, NumDecimal, Comma, Period, Slash, Semicolon, Backtick, LeftBracket,
    // Backslash, RightBracket, Quote, PrintScreen, Pause, CapsLock, ScrollLock, NumLock, Apps,
    // and VK_XX (hex) for anything else. The mouse's side buttons count as keys too: MouseBack
    // (XButton1) and MouseForward (XButton2).
    public struct KeyCombo
    {
        public Mods Mods;
        public int Vk;

        public KeyCombo(Mods mods, int vk) { Mods = mods; Vk = vk; }
        public bool IsEmpty { get { return Vk == 0; } }

        static readonly Dictionary<int, string> names = new Dictionary<int, string>();
        static readonly Dictionary<string, int> codes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        static KeyCombo()
        {
            for (int c = 'A'; c <= 'Z'; c++) Add(c, ((char)c).ToString());
            for (int c = '0'; c <= '9'; c++) Add(c, ((char)c).ToString());
            for (int i = 1; i <= 24; i++) Add(0x70 + i - 1, "F" + i);
            for (int i = 0; i <= 9; i++) Add(0x60 + i, "Num" + i);
            Add(0x25, "Left"); Add(0x26, "Up"); Add(0x27, "Right"); Add(0x28, "Down");
            Add(0x20, "Space"); Add(0x0D, "Enter"); Add(0x09, "Tab"); Add(0x1B, "Esc"); Add(0x08, "Backspace");
            Add(0x2E, "Delete"); Add(0x2D, "Insert"); Add(0x24, "Home"); Add(0x23, "End"); Add(0x21, "PageUp"); Add(0x22, "PageDown");
            Add(0xBB, "Plus"); Add(0xBD, "Minus"); Add(0x6B, "NumPlus"); Add(0x6D, "NumMinus"); Add(0x6A, "NumMultiply");
            Add(0x6F, "NumDivide"); Add(0x6E, "NumDecimal"); Add(0xBC, "Comma"); Add(0xBE, "Period"); Add(0xBF, "Slash");
            Add(0xBA, "Semicolon"); Add(0xC0, "Backtick"); Add(0xDB, "LeftBracket"); Add(0xDC, "Backslash");
            Add(0xDD, "RightBracket"); Add(0xDE, "Quote"); Add(0x2C, "PrintScreen"); Add(0x13, "Pause"); Add(0x14, "CapsLock");
            Add(0x91, "ScrollLock"); Add(0x90, "NumLock"); Add(0x5D, "Apps");
            Add(0xAD, "VolumeMute"); Add(0xAE, "VolumeDown"); Add(0xAF, "VolumeUp"); Add(0xB0, "MediaNext");
            Add(0xB1, "MediaPrevious"); Add(0xB2, "MediaStop"); Add(0xB3, "MediaPlayPause");
            Add(MouseBackVk, "MouseBack"); Add(MouseForwardVk, "MouseForward");
            // Accepted spellings
            codes["Escape"] = 0x1B; codes["Return"] = 0x0D; codes["Del"] = 0x2E; codes["Ins"] = 0x2D;
            codes["PgUp"] = 0x21; codes["PgDown"] = 0x22; codes["PgDn"] = 0x22; codes["="] = 0xBB; codes["Equal"] = 0xBB;
            codes["-"] = 0xBD; codes["Menu"] = 0x5D; codes["Print"] = 0x2C;
            codes["XButton1"] = MouseBackVk; codes["Mouse4"] = MouseBackVk; codes["MouseBackward"] = MouseBackVk;
            codes["XButton2"] = MouseForwardVk; codes["Mouse5"] = MouseForwardVk;
        }

        static void Add(int vk, string name) { names[vk] = name; codes[name] = vk; }

        // The side buttons' virtual-key codes (VK_XBUTTON1, VK_XBUTTON2).
        public const int MouseBackVk = 0x05, MouseForwardVk = 0x06;

        public static bool IsMouseVk(int vk) { return vk == MouseBackVk || vk == MouseForwardVk; }

        // A mouse side button rather than a key: only the input hooks can see it (RegisterHotKey can't).
        public bool IsMouseButton { get { return IsMouseVk(Vk); } }

        public static string KeyName(int vk)
        {
            string n;
            return names.TryGetValue(vk, out n) ? n : "VK_" + vk.ToString("X2");
        }

        public static bool IsModifierVk(int vk)
        {
            return vk == 0x10 || vk == 0x11 || vk == 0x12 || vk == 0x5B || vk == 0x5C || (vk >= 0xA0 && vk <= 0xA5);
        }

        public override string ToString()
        {
            if (IsEmpty) return "";
            var parts = new List<string>();
            if ((Mods & Mods.Win) != 0) parts.Add("Win");
            if ((Mods & Mods.Ctrl) != 0) parts.Add("Ctrl");
            if ((Mods & Mods.Alt) != 0) parts.Add("Alt");
            if ((Mods & Mods.Shift) != 0) parts.Add("Shift");
            parts.Add(KeyName(Vk));
            return string.Join("+", parts);
        }

        // Parses "Win+Ctrl+S", "F2", "Win++" (Plus), "Win+-" (Minus), "Meta+Ctrl+Space" (Meta = Win).
        public static bool TryParse(string text, out KeyCombo combo)
        {
            combo = new KeyCombo();
            if (string.IsNullOrWhiteSpace(text) || text.Trim().Equals("none", StringComparison.OrdinalIgnoreCase)) return false;
            var s = text.Trim();
            string keyPart;
            if (s.EndsWith("++")) { keyPart = "Plus"; s = s.Substring(0, s.Length - 2); }
            else if (s == "+") { keyPart = "Plus"; s = ""; }
            else
            {
                int i = s.LastIndexOf('+');
                keyPart = i >= 0 ? s.Substring(i + 1) : s;
                s = i >= 0 ? s.Substring(0, i) : "";
            }
            var mods = Mods.None;
            foreach (var raw in s.Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var m = raw.Trim().ToLowerInvariant();
                if (m == "win" || m == "meta" || m == "super" || m == "windows") mods |= Mods.Win;
                else if (m == "ctrl" || m == "control") mods |= Mods.Ctrl;
                else if (m == "alt") mods |= Mods.Alt;
                else if (m == "shift") mods |= Mods.Shift;
                else return false;
            }
            keyPart = keyPart.Trim();
            int vk;
            if (codes.TryGetValue(keyPart, out vk)) { combo = new KeyCombo(mods, vk); return true; }
            if (keyPart.StartsWith("VK_", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(keyPart.Substring(3), System.Globalization.NumberStyles.HexNumber, null, out vk) && vk > 0 && vk < 256)
            { combo = new KeyCombo(mods, vk); return true; }
            return false;
        }

        public static KeyCombo Parse(string text)
        {
            KeyCombo c;
            return TryParse(text, out c) ? c : new KeyCombo();
        }

        // Canonical text of any accepted spelling ("" if it does not parse).
        public static string Normalize(string text)
        {
            KeyCombo c;
            return TryParse(text, out c) ? c.ToString() : "";
        }

        // For display in Settings: "None" for no keys.
        public static string Display(string text)
        {
            var n = Normalize(text);
            return n == "" ? "None" : n;
        }

        // Whether a key press (vk with the modifiers currently held) triggers this combination.
        // Plus also answers to the numpad + key and ignores Shift (+ shares the = key);
        // Minus also answers to the numpad - key.
        public bool Matches(int vk, Mods held)
        {
            if (IsEmpty) return false;
            if (Vk == 0xBB && (Mods & Mods.Shift) == 0)
                return (vk == 0xBB || vk == 0x6B) && (held & ~Mods.Shift) == Mods;
            if (Vk == 0xBD)
                return (vk == 0xBD || vk == 0x6D) && held == Mods;
            return vk == Vk && held == Mods;
        }

        // RegisterHotKey modifier flags for this combination.
        public uint HotkeyModifiers
        {
            get
            {
                uint m = 0;
                if ((Mods & Mods.Alt) != 0) m |= Native.MOD_ALT;
                if ((Mods & Mods.Ctrl) != 0) m |= Native.MOD_CONTROL;
                if ((Mods & Mods.Shift) != 0) m |= Native.MOD_SHIFT;
                if ((Mods & Mods.Win) != 0) m |= Native.MOD_WIN;
                return m;
            }
        }
    }

    // Vaela's own shortcut assignments (Config.Shortcuts) and clashes between them.
    public static class ShortcutStore
    {
        // "Vaela: <label>" if another Vaela shortcut already uses combo, else null.
        public static string VaelaConflict(string id, string combo)
        {
            var c = KeyCombo.Normalize(combo);
            if (c == "") return null;
            foreach (var s in Catalog.Shortcuts)
                if (s.Id != id && KeyCombo.Normalize(Config.ShortcutKeys(s.Id)) == c) return "Vaela: " + s.Label;
            return null;
        }

        // Sets a shortcut's keys ("" removes it). With replace, any other Vaela shortcut using the
        // same keys loses them. Does not check other programs (see IInput.ExternalConflict).
        public static void Assign(string id, string combo, bool replace)
        {
            var def = Catalog.FindShortcut(id);
            if (def == null) return;
            var c = KeyCombo.Normalize(combo);
            Config.Update(s =>
            {
                if (replace && c != "")
                    foreach (var other in Catalog.Shortcuts)
                        if (other.Id != id && KeyCombo.Normalize(Config.ShortcutKeys(other.Id)) == c) s.Shortcuts[other.Id] = "none";
                if (c == KeyCombo.Normalize(def.DefaultKeys)) s.Shortcuts.Remove(id);
                else s.Shortcuts[id] = c == "" ? "none" : c;
            }, "Shortcuts");
        }

        public static void Reset(string id)
        {
            Config.Update(s => s.Shortcuts.Remove(id), "Shortcuts");
        }

        public static bool IsDefault(string id)
        {
            return !Config.Current.Shortcuts.ContainsKey(id);
        }
    }
}
