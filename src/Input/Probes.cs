// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Vaela.Input
{
    // The questions the state machines ask about the live desktop. Hook thread only: every call
    // is a quick system call (no messages sent to other programs, no file IO, no Config access).
    sealed class InputProbes : IRightProbe, IKeyProbe
    {
        static readonly int monitorInfoSize = Marshal.SizeOf(typeof(MONITORINFOEX));
        static readonly int cursorInfoSize = Marshal.SizeOf(typeof(CURSORINFO));

        readonly Func<InputSnapshot> snapshot;
        readonly uint ownPid = Native.GetCurrentProcessId();
        readonly InputElevation elevation = new InputElevation();

        public InputProbes(Func<InputSnapshot> snapshot) { this.snapshot = snapshot; }

        public PressContext Probe(int x, int y)
        {
            var s = snapshot();
            var c = new PressContext { Covered = s.CoversPoint(x, y) };
            var w = Native.WindowFromPoint(new POINT(x, y));
            var root = w == IntPtr.Zero ? IntPtr.Zero : Native.GetAncestor(w, Native.GA_ROOT);
            if (root == IntPtr.Zero) root = w;
            c.Root = root;
            if (root == IntPtr.Zero) return c;   // nothing there: not an app, not the desktop -> passes
            uint pid = WindowUtil.ProcessId(root);
            c.OwnWindow = pid == ownPid;
            if (c.OwnWindow) return c;
            var cls = WindowUtil.ClassName(root);
            c.Desktop = cls == "Progman" || cls == "WorkerW";
            if (c.Desktop) return c;
            c.Fullscreen = WindowUtil.IsFullscreen(root);   // no Monitors: safe on this thread
            c.AppWindow = WindowUtil.IsAppWindow(root);
            var app = WindowUtil.AppId(root);
            c.KeepsRightButton = Config.IsListed(app, s.RightButtonApps);
            c.Viewport = Config.IsListed(app, s.ViewportApps);
            c.Elevated = elevation.IsHigher(pid);
            return c;
        }

        static bool MonitorRect(IntPtr hmon, out RECT bounds)
        {
            bounds = new RECT();
            if (hmon == IntPtr.Zero) return false;
            var info = new MONITORINFOEX { cbSize = monitorInfoSize };
            if (!Native.GetMonitorInfo(hmon, ref info)) return false;
            bounds = info.rcMonitor;
            return true;
        }

        // The pointer is confined to less than the whole desktop, or hidden (a 3D view steering).
        public bool Constrained()
        {
            RECT clip;
            if (Native.GetClipCursor(out clip))
            {
                int vx = Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN), vy = Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN);
                int vw = Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN), vh = Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN);
                if (vw > 0 && vh > 0 && (clip.Left > vx || clip.Top > vy || clip.Right < vx + vw || clip.Bottom < vy + vh)) return true;
            }
            var ci = new CURSORINFO { cbSize = cursorInfoSize };
            if (Native.GetCursorInfo(ref ci))
            {
                bool suppressed = (ci.flags & InputNative.CURSOR_SUPPRESSED) != 0;   // touch or pen, not an app
                if (!suppressed && ((ci.flags & Native.CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero)) return true;
            }
            return false;
        }

        public string ForegroundClass()
        {
            var fg = Native.GetForegroundWindow();
            return fg == IntPtr.Zero ? "" : WindowUtil.ClassName(fg);
        }

        // Upstream: layout keys act on the focused window's monitor, wherever the pointer is.
        public bool ForegroundCovered()
        {
            var s = snapshot();
            var fg = Native.GetForegroundWindow();
            IntPtr hmon;
            if (fg != IntPtr.Zero) hmon = Native.MonitorFromWindow(fg, Native.MONITOR_DEFAULTTONEAREST);
            else
            {
                POINT p;
                Native.GetCursorPos(out p);
                hmon = Native.MonitorFromPoint(p, Native.MONITOR_DEFAULTTONEAREST);
            }
            RECT b;
            if (!MonitorRect(hmon, out b)) return false;
            return s.CoversMonitor(hmon, b);
        }

        // ---- For the watchdogs (InputHooks) ----------------------------------------------------------
        // The window under the pointer, or its top-level window, runs at a higher integrity level:
        // UIPI hides input aimed there from the hooks, so a release there never reaches them.
        public bool ElevatedAtPointer()
        {
            POINT p;
            if (!Native.GetCursorPos(out p)) return false;
            var w = Native.WindowFromPoint(p);
            if (w == IntPtr.Zero) return false;
            uint pid = WindowUtil.ProcessId(w);
            if (Elevated(pid)) return true;
            // A child window another process put into an elevated window: asked about too.
            var root = Native.GetAncestor(w, Native.GA_ROOT);
            if (root == IntPtr.Zero || root == w) return false;
            uint rootPid = WindowUtil.ProcessId(root);
            return rootPid != pid && Elevated(rootPid);
        }

        // The focused window runs at a higher integrity level: its keys never reach the hooks.
        public bool ElevatedForeground()
        {
            var fg = Native.GetForegroundWindow();
            return fg != IntPtr.Zero && Elevated(WindowUtil.ProcessId(fg));
        }

        bool Elevated(uint pid)
        {
            return pid != 0 && pid != ownPid && elevation.IsHigher(pid);
        }

        // The logical right button is down in Windows (IRightProbe). The hooks report buttons after
        // swapping and GetAsyncKeyState reads the physical ones, so a left-handed mouse asks for
        // the left one. Should Windows answer 0 (another desktop), the button counts as up.
        public bool ButtonDown()
        {
            int vk = Native.GetSystemMetrics(Native.SM_SWAPBUTTON) != 0 ? Native.VK_LBUTTON : Native.VK_RBUTTON;
            return (Native.GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        // Neither mouse button is down in Windows. Only meaningful for a press Windows had (one
        // Vaela let through); both buttons are asked, as GetAsyncKeyState reads the physical ones.
        public static bool ButtonsUp()
        {
            return (Native.GetAsyncKeyState(Native.VK_RBUTTON) & 0x8000) == 0 && (Native.GetAsyncKeyState(Native.VK_LBUTTON) & 0x8000) == 0;
        }

        // Whether the input desktop is one Vaela can open: not the secure desktop of the lock
        // screen, Ctrl+Alt+Del or UAC, whose input the hooks never see.
        public static bool InputDesktopReachable()
        {
            var d = InputNative.OpenInputDesktop(0, false, InputNative.DESKTOP_SWITCHDESKTOP);
            if (d == IntPtr.Zero) return false;
            InputNative.CloseDesktop(d);
            return true;
        }
    }

    // Whether a process runs at a higher integrity level than Vaela (an elevated app when Vaela is
    // not). Windows (UIPI) blocks input Vaela injects into its windows, so a withheld press could
    // never be given back: Vaela leaves the right button alone there. Cached per process id and
    // start time, since Windows hands the ids of ended processes to new ones. Hook thread only.
    sealed class InputElevation
    {
        struct Entry { public bool Higher; public long Created; public uint Time; }

        const uint MaxAge = 30000;
        readonly Dictionary<uint, Entry> cache = new Dictionary<uint, Entry>();
        int ownLevel = -1;

        public int CachedCount { get { return cache.Count; } }

        public bool IsHigher(uint pid)
        {
            if (pid == 0) return false;
            uint now = unchecked((uint)Environment.TickCount);
            var hp = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            // Not cached: by the next call the id may belong to another process.
            if (hp == IntPtr.Zero) return Marshal.GetLastWin32Error() == InputNative.ERROR_ACCESS_DENIED;   // protected or system: hands off
            try
            {
                long created = CreationTime(hp);
                Entry e;
                // Only the entry of the process that has this id now, started at the same time.
                if (created != 0 && cache.TryGetValue(pid, out e) && e.Created == created && unchecked(now - e.Time) < MaxAge) return e.Higher;
                if (ownLevel < 0)
                {
                    ownLevel = LevelOf(InputNative.GetCurrentProcess());
                    if (ownLevel < 0) ownLevel = InputNative.SECURITY_MANDATORY_MEDIUM_RID;
                }
                int level = LevelOf(hp);
                bool higher = level < 0 || level > ownLevel;   // a token Vaela may not read is not one it can send input to
                if (created != 0) Remember(pid, created, higher);
                return higher;
            }
            finally { Native.CloseHandle(hp); }
        }

        // Caches the answer for the process with this id that started at created (FILETIME).
        public void Remember(uint pid, long created, bool higher)
        {
            if (cache.Count > 256) cache.Clear();
            cache[pid] = new Entry { Higher = higher, Created = created, Time = unchecked((uint)Environment.TickCount) };
        }

        // When the process started (FILETIME), or 0 if Windows does not say.
        static long CreationTime(IntPtr process)
        {
            long created, exited, kernel, user;
            return InputNative.GetProcessTimes(process, out created, out exited, out kernel, out user) ? created : 0;
        }

        public static long CreationTime(uint pid)
        {
            var hp = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hp == IntPtr.Zero) return 0;
            try { return CreationTime(hp); }
            finally { Native.CloseHandle(hp); }
        }

        // The mandatory integrity RID of a process's token (0x2000 medium, 0x3000 high, ...), or -1.
        static int LevelOf(IntPtr process)
        {
            IntPtr token;
            if (!InputNative.OpenProcessToken(process, InputNative.TOKEN_QUERY, out token)) return -1;
            IntPtr buffer = IntPtr.Zero;
            try
            {
                int needed;
                InputNative.GetTokenInformation(token, InputNative.TokenIntegrityLevel, IntPtr.Zero, 0, out needed);
                if (needed <= 0 || needed > 4096) return -1;
                buffer = Marshal.AllocHGlobal(needed);
                if (!InputNative.GetTokenInformation(token, InputNative.TokenIntegrityLevel, buffer, needed, out needed)) return -1;
                var sid = Marshal.ReadIntPtr(buffer);   // TOKEN_MANDATORY_LABEL.Label.Sid
                if (sid == IntPtr.Zero) return -1;
                int count = Marshal.ReadByte(InputNative.GetSidSubAuthorityCount(sid));
                if (count <= 0) return -1;
                return Marshal.ReadInt32(InputNative.GetSidSubAuthority(sid, (uint)(count - 1)));
            }
            finally
            {
                if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                Native.CloseHandle(token);
            }
        }
    }
}
