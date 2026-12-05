// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Vaela
{
    // Questions about other programs' top-level windows, and a few safe ways to act on them.
    // Safe to call from any thread unless noted.
    public static class WindowUtil
    {
        static readonly uint ownPid = Native.GetCurrentProcessId();

        // ProcessPath's cache: a process id's exe, valid only while that id still belongs to the
        // process that started at Created (Windows reuses ids).
        sealed class PathEntry
        {
            public long Created;
            public string Path;
        }
        static readonly Dictionary<uint, PathEntry> pathCache = new Dictionary<uint, PathEntry>();
        static readonly object cacheGate = new object();

        // Top-level classes that belong to the Windows shell, never to an application window.
        static readonly HashSet<string> shellClasses = new HashSet<string>(StringComparer.Ordinal) {
            "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow",
            "TopLevelWindowForOverflowXamlIsland", "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow",
            "MultitaskingViewFrame", "ForegroundStaging", "TaskListThumbnailWnd", "Shell_InputSwitchTopLevelWindow",
            "ApplicationManager_ImmersiveShellWindow", "EdgeUiInputTopWndClass", "EdgeUiInputWndClass", "ImmersiveLauncher",
            "ImmersiveSwitchList", "#32768", "SysShadow", "tooltips_class32", "Xaml_WindowedPopupClass", "IME",
            "MSCTFIME UI", "Windows.Internal.Shell.TabProxyWindow", "PseudoConsoleWindow", "Ghost",
            "Shell_LightDismissOverlay", "CEF-OSC-WIDGET", "DummyDWMListenerWindow", "SnapAssistFlyout",
            "Windows.UI.Composition.DesktopWindowContentBridge", "WindowsDashboard", "ThumbnailDeviceHelperWnd" };

        public static string Title(IntPtr h)
        {
            int n = Native.GetWindowTextLength(h);
            if (n <= 0) return "";
            var sb = new StringBuilder(n + 1);
            Native.GetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string ClassName(IntPtr h)
        {
            var sb = new StringBuilder(256);
            Native.GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        public static uint ProcessId(IntPtr h)
        {
            uint pid;
            Native.GetWindowThreadProcessId(h, out pid);
            return pid;
        }

        public static bool IsOwnProcess(IntPtr h) { return ProcessId(h) == ownPid; }

        // The full path of a process's exe, "" when Windows does not say (the process is gone, say).
        // Cached per process id, but a cached path counts only while the id still belongs to the same
        // process (same creation time); a failed lookup is not cached. A few system calls, no window
        // messages, so the input hook thread may call it.
        public static string ProcessPath(uint pid)
        {
            if (pid == 0) return "";
            var hp = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hp == IntPtr.Zero) return "";
            try
            {
                long created = CreationTime(hp);
                if (created != 0)
                {
                    lock (cacheGate)
                    {
                        PathEntry e;
                        if (pathCache.TryGetValue(pid, out e) && e.Created == created) return e.Path;
                    }
                }
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (!Native.QueryFullProcessImageName(hp, 0, sb, ref size)) return "";
                var path = sb.ToString();
                if (created != 0 && path.Length > 0)
                {
                    lock (cacheGate)
                    {
                        if (pathCache.Count > 512) pathCache.Clear();
                        pathCache[pid] = new PathEntry { Created = created, Path = path };
                    }
                }
                return path;
            }
            finally { Native.CloseHandle(hp); }
        }

        // Whether ProcessPath holds an entry for this id, and planting one (self-tests).
        internal static bool PathCached(uint pid) { lock (cacheGate) return pathCache.ContainsKey(pid); }
        internal static void SeedPathCache(uint pid, long created, string path)
        {
            lock (cacheGate) pathCache[pid] = new PathEntry { Created = created, Path = path };
        }

        // When a process started (a FILETIME: 100 ns units since 1601, UTC), or 0 when Windows does not
        // say. Unlike its id, which Windows hands out again, it names that one process, and no later
        // change of the clock moves it.
        public static long ProcessCreationTime(uint pid)
        {
            if (pid == 0) return 0;
            var hp = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (hp == IntPtr.Zero) return 0;
            try { return CreationTime(hp); }
            finally { Native.CloseHandle(hp); }
        }

        static long CreationTime(IntPtr process)
        {
            long created, exited, kernel, user;
            return Native.GetProcessTimes(process, out created, out exited, out kernel, out user) ? created : 0;
        }

        // The application id used by the app lists and remembered column widths: the exe name
        // without ".exe" ("chrome", "UnrealEditor"). For Store apps hosted in ApplicationFrameHost,
        // the hosted app's exe.
        public static string AppId(IntPtr h)
        {
            var pid = ProcessId(h);
            if (ClassName(h) == "ApplicationFrameWindow")
            {
                uint inner = 0;
                Native.EnumChildWindows(h, delegate (IntPtr c, IntPtr l)
                {
                    if (ClassName(c) == "Windows.UI.Core.CoreWindow") { inner = ProcessId(c); return false; }
                    return true;
                }, IntPtr.Zero);
                if (inner != 0) pid = inner;
            }
            var path = ProcessPath(pid);
            return path == "" ? "" : Path.GetFileNameWithoutExtension(path);
        }

        public static bool IsCloaked(IntPtr h)
        {
            int cloaked;
            return Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0;
        }

        public static bool IsShellClass(string cls) { return shellClasses.Contains(cls); }

        // An application's top-level window as a user sees it: visible, not cloaked, not part of the
        // shell or of Vaela, not a tool window, popup menu or tooltip. Dialogs count (see IsTransient).
        public static bool IsAppWindow(IntPtr h)
        {
            if (h == IntPtr.Zero || !Native.IsWindowVisible(h)) return false;
            if (Native.GetAncestor(h, Native.GA_ROOT) != h) return false;
            var style = Native.Style(h);
            var ex = Native.ExStyle(h);
            if ((style & Native.WS_CHILD) != 0) return false;
            if (IsOwnProcess(h)) return false;
            var cls = ClassName(h);
            if (IsShellClass(cls)) return false;
            bool appWindow = (ex & Native.WS_EX_APPWINDOW) != 0;
            if (!appWindow && (ex & Native.WS_EX_TOOLWINDOW) != 0) return false;
            if (!appWindow && (ex & Native.WS_EX_NOACTIVATE) != 0) return false;
            if (IsCloaked(h)) return false;
            bool framed = (style & (Native.WS_CAPTION | Native.WS_THICKFRAME)) != 0;
            if (!appWindow && !framed && cls != "ApplicationFrameWindow") return false;
            if (!framed && Title(h).Length == 0 && !appWindow) return false;
            RECT r;
            if (!Native.GetWindowRect(h, out r) || r.Width <= 1 || r.Height <= 1) return false;
            return true;
        }

        // A dialog or other window owned by another (KWin: transient). Never arranged.
        public static bool IsTransient(IntPtr h) { return Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero; }
        public static bool IsResizable(IntPtr h) { return (Native.Style(h) & Native.WS_THICKFRAME) != 0; }
        public static bool IsTopmost(IntPtr h) { return (Native.ExStyle(h) & Native.WS_EX_TOPMOST) != 0; }
        public static bool IsMinimized(IntPtr h) { return Native.IsIconic(h); }
        public static bool IsMaximized(IntPtr h) { return Native.IsZoomed(h); }

        // The visible frame (without the invisible resize borders Windows 10/11 add).
        public static RECT Bounds(IntPtr h)
        {
            RECT r;
            if (Native.DwmGetWindowAttribute(h, Native.DWMWA_EXTENDED_FRAME_BOUNDS, out r, System.Runtime.InteropServices.Marshal.SizeOf(typeof(RECT))) == 0 && !r.IsEmpty)
                return r;
            Native.GetWindowRect(h, out r);
            return r;
        }

        public static RECT RawRect(IntPtr h)
        {
            RECT r;
            Native.GetWindowRect(h, out r);
            return r;
        }

        // Moves and sizes a window so that its visible frame is exactly target. Never activates it or
        // changes the stacking order. Async by default, so a hung app cannot block Vaela. Returns
        // false when Windows refused (Marshal.GetLastWin32Error() right after the call tells why;
        // ERROR_ACCESS_DENIED for a window of a more privileged process).
        public static bool SetBounds(IntPtr h, RECT target, bool async)
        {
            var raw = RawRect(h);
            var vis = Bounds(h);
            int l = vis.Left - raw.Left, t = vis.Top - raw.Top, r = raw.Right - vis.Right, b = raw.Bottom - vis.Bottom;
            if (l < 0 || l > 64) l = 0;
            if (t < 0 || t > 64) t = 0;
            if (r < 0 || r > 64) r = 0;
            if (b < 0 || b > 64) b = 0;
            uint flags = Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER | (async ? Native.SWP_ASYNCWINDOWPOS : 0);
            return Native.SetWindowPos(h, IntPtr.Zero, target.Left - l, target.Top - t, target.Width + l + r, target.Height + t + b, flags);
        }

        public static bool SetBounds(IntPtr h, RECT target) { return SetBounds(h, target, true); }

        // ---- Where a minimized window comes back ------------------------------------------------
        // A minimized window keeps the place it is restored to (its normal position) in a
        // WINDOWPLACEMENT. For a top-level window that is not a tool window that is in workspace
        // coordinates: screen coordinates shifted by the top-left corner of the work area of the
        // monitor they fall on (a taskbar at the top or left of it moves them).

        static bool IsToolWindow(IntPtr h) { return (Native.ExStyle(h) & Native.WS_EX_TOOLWINDOW) != 0; }

        // The shift from screen to workspace coordinates for a rectangle: the work area's offset in
        // the monitor it overlaps most (the primary monitor when it overlaps none).
        internal static POINT WorkspaceShift(RECT r, IList<MonitorInfo> monitors)
        {
            MonitorInfo best = null;
            long bestArea = 0;
            foreach (var m in monitors)
            {
                var i = m.Bounds.Intersect(r);
                long a = (long)i.Width * i.Height;
                if (a > bestArea) { bestArea = a; best = m; }
            }
            if (best == null) best = monitors.FirstOrDefault(m => m.Primary) ?? monitors.FirstOrDefault();
            return best == null ? new POINT(0, 0) : new POINT(best.WorkArea.Left - best.Bounds.Left, best.WorkArea.Top - best.Bounds.Top);
        }

        internal static RECT Offset(RECT r, int dx, int dy) { return new RECT(r.Left + dx, r.Top + dy, r.Right + dx, r.Bottom + dy); }

        // Screen rectangle -> the rcNormalPosition that puts a window there, and back.
        internal static RECT ToWorkspace(RECT screen, IList<MonitorInfo> monitors)
        {
            var s = WorkspaceShift(screen, monitors);
            return Offset(screen, -s.X, -s.Y);
        }

        internal static RECT FromWorkspace(RECT workspace, IList<MonitorInfo> monitors)
        {
            // The shift depends on the monitor the screen rectangle is on; the workspace rectangle
            // lies within a taskbar's thickness of it, which picks the same monitor in practice.
            var s = WorkspaceShift(workspace, monitors);
            return Offset(workspace, s.X, s.Y);
        }

        // Where a window comes back when it is restored, in screen coordinates. False when Windows
        // does not say. Reads the window's state without sending it anything.
        public static bool RestoreRect(IntPtr h, IList<MonitorInfo> monitors, out RECT screen)
        {
            screen = new RECT();
            var wp = new WINDOWPLACEMENT { length = System.Runtime.InteropServices.Marshal.SizeOf(typeof(WINDOWPLACEMENT)) };
            if (!Native.GetWindowPlacement(h, ref wp)) return false;
            screen = IsToolWindow(h) ? wp.rcNormalPosition : FromWorkspace(wp.rcNormalPosition, monitors);
            return true;
        }

        // Moves where a minimized window comes back when it is restored to target (screen
        // coordinates; its invisible borders cannot be measured while it is minimized, so target is
        // its whole rectangle), and leaves it minimized and inactive. Asynchronous, so a hung app
        // cannot block Vaela. False when Windows refused.
        public static bool MoveRestoreRect(IntPtr h, RECT target, IList<MonitorInfo> monitors)
        {
            int size = System.Runtime.InteropServices.Marshal.SizeOf(typeof(WINDOWPLACEMENT));
            var wp = new WINDOWPLACEMENT { length = size };
            if (!Native.GetWindowPlacement(h, ref wp)) return false;
            wp.length = size;
            wp.rcNormalPosition = IsToolWindow(h) ? target : ToWorkspace(target, monitors);
            wp.showCmd = Native.SW_SHOWMINNOACTIVE;
            // A window that was maximized when it was minimized still comes back maximized (as the
            // window manager's own WmNative.MoveRestoreRect does), now on target's monitor.
            wp.flags = (wp.flags & Native.WPF_RESTORETOMAXIMIZED) | Native.WPF_ASYNCWINDOWPLACEMENT;
            return Native.SetWindowPlacement(h, ref wp);
        }

        public static bool MoveRestoreRect(IntPtr h, RECT target) { return MoveRestoreRect(h, target, Monitors.All); }

        // The top-level window at a screen point (WindowFromPoint skips hidden and click-through windows).
        public static IntPtr RootAt(int x, int y)
        {
            var w = Native.WindowFromPoint(new POINT(x, y));
            if (w == IntPtr.Zero) return IntPtr.Zero;
            var root = Native.GetAncestor(w, Native.GA_ROOT);
            return root != IntPtr.Zero ? root : w;
        }

        // All top-level windows, topmost first (EnumWindows order is the z-order).
        public static List<IntPtr> TopLevelWindows()
        {
            var list = new List<IntPtr>();
            Native.EnumWindows(delegate (IntPtr h, IntPtr l) { list.Add(h); return true; }, IntPtr.Zero);
            return list;
        }

        // Covers its whole monitor without being maximized: a game, a video player, a browser in F11.
        // Judged by the visible frame: a framed window's invisible resize borders reach past a
        // monitor it only fills. A window with a title bar does not count either (one that fills a
        // monitor whose taskbar hides itself is not full screen); apps take theirs away in full
        // screen. UWP frames (ApplicationFrameWindow) draw their own title bar, so for them the
        // frame alone decides. Does not use Monitors, so the input hook thread may call it too.
        public static bool IsFullscreen(IntPtr h)
        {
            if (h == IntPtr.Zero || !Native.IsWindowVisible(h) || Native.IsIconic(h) || Native.IsZoomed(h)) return false;
            var cls = ClassName(h);
            if (IsShellClass(cls)) return false;
            if ((Native.Style(h) & Native.WS_CAPTION) == Native.WS_CAPTION && cls != "ApplicationFrameWindow") return false;
            var r = Bounds(h);
            if (r.IsEmpty) return false;
            var hmon = Native.MonitorFromRect(ref r, Native.MONITOR_DEFAULTTONEAREST);
            var info = new MONITORINFOEX { cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(MONITORINFOEX)) };
            if (hmon == IntPtr.Zero || !Native.GetMonitorInfo(hmon, ref info)) return false;
            var b = info.rcMonitor;
            return r.Left <= b.Left && r.Top <= b.Top && r.Right >= b.Right && r.Bottom >= b.Bottom;
        }

        // Whether the topmost application window on a monitor is full screen (upstream fullScreen(output)):
        // there Vaela leaves the right button alone and hides its edge handles.
        public static bool MonitorHasFullscreen(MonitorInfo m)
        {
            if (m == null) return false;
            return MonitorHasFullscreen(m, TopLevelWindows());
        }

        // The same with the top-level windows already listed (TopLevelWindows(), topmost first), so
        // a caller checking several monitors enumerates the windows once.
        public static bool MonitorHasFullscreen(MonitorInfo m, IList<IntPtr> zOrder)
        {
            if (m == null || zOrder == null) return false;
            var inside = new RECT(m.Bounds.Left + 1, m.Bounds.Top + 1, m.Bounds.Right - 1, m.Bounds.Bottom - 1);
            foreach (var h in zOrder)
            {
                if (!Native.IsWindowVisible(h) || Native.IsIconic(h) || IsOwnProcess(h)) continue;
                var cls = ClassName(h);
                if (IsShellClass(cls) || IsCloaked(h)) continue;
                var r = RawRect(h);
                if (r.Width <= 1 || r.Height <= 1 || !r.Intersects(inside)) continue;
                // Click-through overlays (game bars, OSDs) do not count as the window on top.
                if ((Native.ExStyle(h) & Native.WS_EX_TRANSPARENT) != 0) continue;
                if (!IsAppWindow(h) && !IsFullscreen(h)) continue;
                return IsFullscreen(h);
            }
            return false;
        }

        // Brings a window to the front and gives it focus, working around Windows' foreground lock.
        // Never waits on another program for long, so a busy or hung app cannot freeze Vaela:
        // everything sent to another thread's window is asynchronous (its app carries it out when it
        // next runs), and Vaela joins the foreground window's input (the way past the lock, which
        // makes the switch wait on that window's thread) only after that thread answered within
        // 100 ms. Returns whether Windows accepted the switch; for another thread's window it
        // completes when that window's app processes it. Call on the UI thread.
        public static bool Activate(IntPtr h) { return Activate(h, ActivationOps.Live); }

        internal const uint ForegroundAnswerMs = 100;

        internal static bool Activate(IntPtr h, ActivationOps os)
        {
            if (h == IntPtr.Zero || !os.IsWindow(h)) return false;
            uint me = os.CurrentThread;
            bool own = os.ThreadOf(h) == me;
            if (os.IsIconic(h))
            {
                if (own) os.Restore(h); else os.RestoreAsync(h);
            }
            if (os.Foreground() == h) return true;
            if (os.SetForeground(h)) return true;
            // A hung window cannot take the focus now anyway: nothing more is worth any risk.
            if (!own && os.IsHung(h)) return false;
            os.RaiseAsync(h);   // to the top now, without activating it

            var fg = os.Foreground();
            uint fgThread = fg != IntPtr.Zero ? os.ThreadOf(fg) : 0;
            if (fgThread != 0 && fgThread != me && !os.IsHung(fg) && os.Answers(fg, ForegroundAnswerMs))
            {
                bool attached = os.Attach(me, fgThread, true);
                try { if (attached && os.SetForeground(h)) return true; }
                finally { if (attached) os.Attach(me, fgThread, false); }
            }
            // A process that just sent input may set the foreground window.
            return os.SetForegroundAfterAlt(h);
        }

        // What Activate does to windows, so a self-test can check its choices without touching any.
        // Each call returns at once except Answers, which waits at most ms (and Restore, for the
        // calling thread's own windows only).
        internal class ActivationOps
        {
            internal static readonly ActivationOps Live = new ActivationOps();

            internal virtual bool IsWindow(IntPtr h) { return Native.IsWindow(h); }
            internal virtual bool IsIconic(IntPtr h) { return Native.IsIconic(h); }
            internal virtual bool IsHung(IntPtr h) { return Native.IsHungAppWindow(h); }
            internal virtual uint CurrentThread { get { return Native.GetCurrentThreadId(); } }
            internal virtual uint ThreadOf(IntPtr h) { uint pid; return Native.GetWindowThreadProcessId(h, out pid); }
            internal virtual IntPtr Foreground() { return Native.GetForegroundWindow(); }
            internal virtual void Restore(IntPtr h) { Native.ShowWindow(h, Native.SW_RESTORE); }
            internal virtual void RestoreAsync(IntPtr h) { Native.ShowWindowAsync(h, Native.SW_RESTORE); }
            internal virtual void RaiseAsync(IntPtr h)
            {
                Native.SetWindowPos(h, Native.HWND_TOP, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_ASYNCWINDOWPOS);
            }
            // Windows starts the switch, or refuses it (the foreground lock); it does not wait for the
            // windows involved unless this thread shares the foreground window's input (Attach).
            internal virtual bool SetForeground(IntPtr h) { return Native.SetForegroundWindow(h); }
            // Whether h's thread handles a message within ms.
            internal virtual bool Answers(IntPtr h, uint ms)
            {
                IntPtr result;
                return Native.SendMessageTimeout(h, Native.WM_NULL, IntPtr.Zero, IntPtr.Zero, Native.SMTO_ABORTIFHUNG | Native.SMTO_BLOCK, ms, out result) != IntPtr.Zero;
            }
            internal virtual bool Attach(uint thread, uint to, bool attach) { return Native.AttachThreadInput(thread, to, attach); }
            // Alt + an unassigned key around the switch, so the Alt release does not open the
            // target's menu bar.
            internal virtual bool SetForegroundAfterAlt(IntPtr h)
            {
                Native.Send(Native.KeyInput((ushort)Native.VK_MENU, false));
                bool ok = Native.SetForegroundWindow(h);
                Native.Send(Native.KeyInput((ushort)Native.VK_NONAME_DUMMY, false), Native.KeyInput((ushort)Native.VK_NONAME_DUMMY, true),
                            Native.KeyInput((ushort)Native.VK_MENU, true));
                return ok;
            }
        }

        public static void Close(IntPtr h) { Native.PostMessage(h, Native.WM_SYSCOMMAND, new IntPtr(Native.SC_CLOSE), IntPtr.Zero); }
        public static void Minimize(IntPtr h) { Native.PostMessage(h, Native.WM_SYSCOMMAND, new IntPtr(Native.SC_MINIMIZE), IntPtr.Zero); }

        public static void ToggleMaximize(IntPtr h)
        {
            if (Native.IsZoomed(h)) Native.ShowWindowAsync(h, Native.SW_RESTORE);
            else Native.ShowWindowAsync(h, Native.SW_MAXIMIZE);
        }
    }
}
