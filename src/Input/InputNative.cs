// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Runtime.InteropServices;

namespace Vaela.Input
{
    // Win32 declarations the Input module needs beyond Core's Native.
    internal static class InputNative
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct LASTINPUTINFO
        {
            public uint cbSize;
            public uint dwTime;   // GetTickCount when the session last had input
        }

        public const int WM_TIMER = 0x0113, WM_APP = 0x8000;
        public const uint PM_NOREMOVE = 0;
        public const uint EVENT_SYSTEM_DESKTOPSWITCH = 0x0020;
        public const int CURSOR_SUPPRESSED = 0x2;          // the cursor is not drawn because touch or pen is in use
        public const uint TOKEN_QUERY = 0x0008;
        public const int TokenIntegrityLevel = 25;
        public const int ERROR_ACCESS_DENIED = 5;
        public const int SECURITY_MANDATORY_MEDIUM_RID = 0x2000;
        public const uint DESKTOP_SWITCHDESKTOP = 0x0100;

        // Thread timers (hwnd = NULL): WM_TIMER arrives in the calling thread's queue with wParam = the returned id.
        [DllImport("user32.dll")] public static extern IntPtr SetTimer(IntPtr hwnd, IntPtr id, uint elapse, IntPtr fn);
        [DllImport("user32.dll")] public static extern bool KillTimer(IntPtr hwnd, IntPtr id);

        [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
        [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
        [DllImport("user32.dll")] public static extern bool CloseDesktop(IntPtr desktop);

        [DllImport("kernel32.dll")] public static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel, out long user);
        [DllImport("advapi32.dll", SetLastError = true)] public static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)] public static extern bool GetTokenInformation(IntPtr token, int cls, IntPtr info, int length, out int returned);
        [DllImport("advapi32.dll")] public static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
        [DllImport("advapi32.dll")] public static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);

        // Windows' last-input time (GetTickCount clock), or false.
        public static bool LastInput(out uint time)
        {
            var li = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(LASTINPUTINFO)) };
            bool ok = GetLastInputInfo(ref li);
            time = li.dwTime;
            return ok;
        }
    }
}
