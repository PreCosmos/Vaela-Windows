// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Vaela.Input
{
    // What else answers to a key combination: Windows' own keys (a fixed table) or another
    // program's global hotkey (probed with RegisterHotKey). Vaela's own clashes are
    // ShortcutStore.VaelaConflict's job.
    public static class InputConflicts
    {
        static readonly Dictionary<string, string> reserved = new Dictionary<string, string>(StringComparer.Ordinal);
        static int probeId;

        static void R(string keys, string what)
        {
            var n = KeyCombo.Normalize(keys);
            if (n == "") throw new InvalidOperationException("Bad reserved combination " + keys);
            if (!reserved.ContainsKey(n)) reserved[n] = what;
        }

        static InputConflicts()
        {
            // Never reach any program, Vaela included.
            R("Win+L", "Lock the PC (always handled by Windows)");
            R("Ctrl+Alt+Delete", "Security options (always handled by Windows)");
            // Windows shell (Windows 11)
            R("Win+D", "Show the desktop");
            R("Win+E", "Open File Explorer");
            R("Win+R", "Run");
            R("Win+I", "Open Settings");
            R("Win+A", "Quick Settings");
            R("Win+N", "Notifications");
            R("Win+S", "Search");
            R("Win+Q", "Search");
            R("Win+X", "Quick Link menu");
            R("Win+V", "Clipboard history");
            R("Win+Period", "Emoji panel");
            R("Win+Semicolon", "Emoji panel");
            R("Win+Tab", "Task View");
            R("Win+Left", "Snap the window left");
            R("Win+Right", "Snap the window right");
            R("Win+Up", "Maximize the window");
            R("Win+Down", "Restore or minimize the window");
            R("Win+Shift+Left", "Move the window to the monitor on the left");
            R("Win+Shift+Right", "Move the window to the monitor on the right");
            R("Win+Shift+Up", "Stretch the window to the top and bottom of the screen");
            R("Win+Shift+Down", "Restore or minimize the window vertically");
            R("Win+Alt+Up", "Snap the window to the top half");
            R("Win+Alt+Down", "Snap the window to the bottom half");
            R("Win+Z", "Snap layouts");
            R("Win+Home", "Minimize all but the active window");
            R("Win+M", "Minimize all windows");
            R("Win+Shift+M", "Restore minimized windows");
            R("Win+Comma", "Peek at the desktop");
            R("Win+Ctrl+Left", "Previous virtual desktop");
            R("Win+Ctrl+Right", "Next virtual desktop");
            R("Win+Ctrl+D", "New virtual desktop");
            R("Win+Ctrl+F4", "Close the virtual desktop");
            R("Win+Plus", "Magnifier: zoom in");
            R("Win+NumPlus", "Magnifier: zoom in");
            R("Win+Minus", "Magnifier: zoom out");
            R("Win+NumMinus", "Magnifier: zoom out");
            R("Win+Esc", "Close Magnifier");
            R("Win+Shift+S", "Snipping Tool");
            R("Win+PrintScreen", "Save a screenshot");
            R("PrintScreen", "Snipping Tool");
            R("Alt+PrintScreen", "Screenshot of the active window");
            R("Win+G", "Game Bar");
            R("Win+Alt+R", "Game Bar: record");
            R("Win+Alt+G", "Game Bar: record what happened");
            R("Win+Alt+PrintScreen", "Game Bar: screenshot");
            R("Win+Alt+B", "Turn HDR on or off");
            R("Win+Alt+K", "Mute the microphone in calls");
            R("Win+Alt+D", "Date and time");
            R("Win+H", "Voice typing");
            R("Win+K", "Cast");
            R("Win+P", "Project to a display");
            R("Win+U", "Accessibility settings");
            R("Win+W", "Widgets");
            R("Win+B", "Focus the notification area");
            R("Win+T", "Cycle through the taskbar");
            R("Win+C", "Copilot");
            R("Win+F", "Feedback Hub");
            R("Win+O", "Lock the screen orientation");
            R("Win+Pause", "System information");
            R("Win+Space", "Switch the input language");
            R("Win+Ctrl+Space", "Switch to the previous input language");
            R("Win+Ctrl+Enter", "Narrator");
            R("Win+Ctrl+O", "On-screen keyboard");
            R("Win+Ctrl+C", "Color filters");
            R("Win+Ctrl+N", "Narrator settings");
            R("Win+Ctrl+Shift+B", "Restart the graphics driver");
            R("Win+Ctrl+Q", "Quick Assist");
            for (int i = 1; i <= 9; i++)
            {
                R("Win+" + i, "Open taskbar app " + i);
                R("Win+Shift+" + i, "New window of taskbar app " + i);
                R("Win+Ctrl+" + i, "Last window of taskbar app " + i);
                R("Win+Alt+" + i, "Jump list of taskbar app " + i);
            }
            R("Ctrl+Shift+Esc", "Task Manager");
            R("Ctrl+Esc", "Start");
            R("Alt+Tab", "Switch windows");
            R("Alt+Shift+Tab", "Switch windows");
            R("Ctrl+Alt+Tab", "Switch windows");
            R("Alt+Esc", "Cycle through windows");
            R("Alt+F4", "Close the active window");
            R("Alt+Space", "Window menu");
            R("Shift+F10", "Context menu");
        }

        // "Windows: <what>" when Windows reserves the combination, else null.
        public static string Reserved(string combo)
        {
            var n = KeyCombo.Normalize(combo);
            if (n == "") return null;
            string what;
            return reserved.TryGetValue(n, out what) ? "Windows: " + what : null;
        }

        public static IEnumerable<string> ReservedCombos { get { return reserved.Keys; } }

        // IInput.ExternalConflict (UI thread): Windows' keys first, then probes whether another
        // program holds the combination as a global hotkey by registering it for an instant.
        public static string External(string combo)
        {
            KeyCombo c;
            if (!KeyCombo.TryParse(combo, out c) || c.IsEmpty) return null;
            var r = Reserved(combo);
            if (r != null) return r;
            // F12 is reserved for debuggers: RegisterHotKey refuses it whoever is running.
            if (c.Vk == 0x7B && c.Mods == Mods.None) return null;
            // A mouse button can't be a global hotkey, so no program can hold it that way.
            if (c.IsMouseButton) return null;
            int id = 0x7A00 + (System.Threading.Interlocked.Increment(ref probeId) & 0xFF);
            try
            {
                if (!Native.RegisterHotKey(IntPtr.Zero, id, c.HotkeyModifiers | Native.MOD_NOREPEAT, (uint)c.Vk))
                {
                    Log.Info("Input: " + c + " is taken (RegisterHotKey error " + Marshal.GetLastWin32Error() + ")");
                    return "Used by another app";
                }
                Native.UnregisterHotKey(IntPtr.Zero, id);
            }
            catch (Exception e) { Log.Error("Input: probing " + c, e); }
            return null;
        }
    }
}
