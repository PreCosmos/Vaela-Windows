// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Vaela.Wm
{
    // Win32 calls the window manager needs beyond Core's Native.
    internal static class WmNative
    {
        const uint TOKEN_QUERY = 0x0008;
        const int TokenIntegrityLevel = 25;
        const uint SMTO_BLOCK = 0x0001;
        const int WPF_RESTORETOMAXIMIZED = 0x0002, WPF_ASYNCWINDOWPLACEMENT = 0x0004;

        [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length, out int returned);
        [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
        [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();

        static int own = -2;

        // The mandatory integrity level of this process (0x2000 medium, 0x3000 high...).
        public static int OwnIntegrity
        {
            get
            {
                if (own == -2) own = TokenIntegrity(GetCurrentProcess());
                return own;
            }
        }

        // The integrity level of another process, or -1 when it cannot be read. Read afresh every
        // time (it is only asked for a window that is new to Vaela, or one that would not move):
        // a cache keyed by process id would hand a reused id the old process's level.
        public static int IntegrityOf(uint pid)
        {
            if (pid == 0) return -1;
            int level = -1;
            var hp = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hp != IntPtr.Zero)
            {
                try { level = TokenIntegrity(hp); }
                finally { Native.CloseHandle(hp); }
            }
            return level;
        }

        // Whether User Interface Privilege Isolation keeps Vaela from moving or hiding this
        // process's windows: it runs at a higher integrity level (as administrator, say).
        public static bool Outranks(uint pid)
        {
            int theirs = IntegrityOf(pid), mine = OwnIntegrity;
            return theirs > 0 && mine > 0 && theirs > mine;
        }

        static int TokenIntegrity(IntPtr process)
        {
            IntPtr token;
            if (!OpenProcessToken(process, TOKEN_QUERY, out token)) return -1;
            IntPtr buffer = IntPtr.Zero;
            try
            {
                int size;
                GetTokenInformation(token, TokenIntegrityLevel, IntPtr.Zero, 0, out size);
                if (size <= 0 || size > 4096) return -1;
                buffer = Marshal.AllocHGlobal(size);
                if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, size, out size)) return -1;
                var sid = Marshal.ReadIntPtr(buffer); // TOKEN_MANDATORY_LABEL.Label.Sid
                if (sid == IntPtr.Zero) return -1;
                int count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
                if (count <= 0) return -1;
                return Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
            }
            catch { return -1; }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                Native.CloseHandle(token);
            }
        }

        // ---- Is a window's thread answering? -------------------------------------------------

        public const int ProbeAnswered = 1, ProbeNoAnswer = 2, ProbeRefused = 3;

        // Sends the window a message that does nothing (WM_NULL) and waits up to timeoutMs for its
        // thread to take it: ProbeAnswered, ProbeNoAnswer (busy, hung, or gone) or ProbeRefused
        // (Windows would not deliver it: a more privileged process, UIPI). Blocks for up to
        // timeoutMs, so never call it on the UI thread.
        public static int Probe(IntPtr h, uint timeoutMs)
        {
            IntPtr result;
            if (Native.SendMessageTimeout(h, Native.WM_NULL, IntPtr.Zero, IntPtr.Zero, Native.SMTO_ABORTIFHUNG | SMTO_BLOCK, timeoutMs, out result) != IntPtr.Zero)
                return ProbeAnswered;
            return Marshal.GetLastWin32Error() == Native.ERROR_ACCESS_DENIED ? ProbeRefused : ProbeNoAnswer;
        }

        // ---- Where a minimized window comes back --------------------------------------------

        // A minimized window comes back where its restore rectangle (WINDOWPLACEMENT.rcNormalPosition)
        // says. Moves that to target (screen coordinates, physical pixels) on monitor mon and leaves
        // the window minimized and inactive. Returns whether the restore rectangle now lies on one
        // of monitors. A hung window is left alone (false), and the placement is asynchronous for
        // the rest, so a busy app never holds up the caller.
        public static bool MoveRestoreRect(IntPtr h, RECT target, MonitorInfo mon, IList<RECT> monitors)
        {
            if (h == IntPtr.Zero || mon == null || !Native.IsWindow(h) || Native.IsHungAppWindow(h)) return false;
            bool tool = (Native.ExStyle(h) & Native.WS_EX_TOOLWINDOW) != 0;
            var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf(typeof(WINDOWPLACEMENT)) };
            if (!Native.GetWindowPlacement(h, ref wp)) return false;
            wp.rcNormalPosition = WmLayout.ToWorkspace(target, mon.Bounds, mon.WorkArea, tool);
            wp.showCmd = Native.SW_SHOWMINNOACTIVE;
            // A window that was maximized before it was minimized comes back maximized, now on mon.
            wp.flags = (wp.flags & WPF_RESTORETOMAXIMIZED) | WPF_ASYNCWINDOWPLACEMENT;
            if (!Native.SetWindowPlacement(h, ref wp)) return false;
            var check = new WINDOWPLACEMENT { length = Marshal.SizeOf(typeof(WINDOWPLACEMENT)) };
            if (!Native.GetWindowPlacement(h, ref check)) return false;
            var now = WmLayout.FromWorkspace(check.rcNormalPosition, mon.Bounds, mon.WorkArea, tool);
            foreach (var m in monitors) if (m.Intersects(now)) return true;
            return false;
        }

        // Whether a window's restore rectangle lies on none of monitors (it would come back off the
        // desktop when restored). False when it cannot be read.
        public static bool RestoreRectOffscreen(IntPtr h, IList<MonitorInfo> monitors)
        {
            var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf(typeof(WINDOWPLACEMENT)) };
            if (monitors == null || monitors.Count == 0 || !Native.GetWindowPlacement(h, ref wp)) return false;
            bool tool = (Native.ExStyle(h) & Native.WS_EX_TOOLWINDOW) != 0;
            foreach (var m in monitors)
                if (WmLayout.FromWorkspace(wp.rcNormalPosition, m.Bounds, m.WorkArea, tool).Intersects(m.Bounds)) return false;
            return true;
        }
    }
}
