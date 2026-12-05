// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Vaela
{
    // One connected monitor. All rectangles are physical pixels (the process is per-monitor DPI aware).
    public sealed class MonitorInfo
    {
        public IntPtr Handle;      // HMONITOR (changes when the display setup changes)
        public string Device;      // GDI name, e.g. \\.\DISPLAY1
        public string Id;          // stable id for settings (monitor device path), falls back to Device
        public string Label;       // "DELL U2720Q", "Built-in display", ...
        public bool Primary;
        public RECT Bounds;
        public RECT WorkArea;      // without the taskbar
        public double Scale;       // DPI / 96
        public int Index;          // primary first, then left to right, top to bottom
        public override string ToString() { return Label + " " + Bounds + (Primary ? " primary" : ""); }
    }

    public static class Monitors
    {
        static MonitorInfo[] all = new MonitorInfo[0];
        static readonly object gate = new object();

        // The display setup changed (monitors added/removed, resolution, scale, work area). UI thread.
        // Raised only when something in the list really changed, not for every refresh (Program
        // refreshes on each desktop setting change, a new wallpaper included).
        public static event Action Changed;

        // All, Primary and the From* lookups read the list once if nothing was read yet, which runs
        // EnumDisplayMonitors and DisplayConfig queries and may log.
        public static IList<MonitorInfo> All
        {
            get { var a = all; if (a.Length == 0) { Refresh(false); a = all; } return a; }
        }

        // The list as last read, never refreshed (empty before the first refresh): for threads that
        // must not do a refresh's work, such as a low-level input hook callback.
        public static IList<MonitorInfo> Cached { get { return all; } }

        public static MonitorInfo Primary
        {
            get { var a = All; return a.FirstOrDefault(m => m.Primary) ?? a.FirstOrDefault(); }
        }

        public static void Refresh() { Refresh(true); }

        static void Refresh(bool raise)
        {
            var list = new List<MonitorInfo>();
            Dictionary<string, Tuple<string, string>> names = null;
            try { names = DisplayNames(); } catch (Exception e) { Log.Error("DisplayConfig names", e); }
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate (IntPtr h, IntPtr hdc, ref RECT r, IntPtr data)
            {
                var info = new MONITORINFOEX { cbSize = Marshal.SizeOf(typeof(MONITORINFOEX)) };
                if (!Native.GetMonitorInfo(h, ref info)) return true;
                uint dx, dy;
                double scale = 1;
                try { if (Native.GetDpiForMonitor(h, 0, out dx, out dy) == 0 && dx > 0) scale = dx / 96.0; } catch { }
                var m = new MonitorInfo
                {
                    Handle = h, Device = info.szDevice, Bounds = info.rcMonitor, WorkArea = info.rcWork,
                    Primary = (info.dwFlags & Native.MONITORINFOF_PRIMARY) != 0, Scale = scale, Id = info.szDevice, Label = ""
                };
                Tuple<string, string> n;
                if (names != null && names.TryGetValue(info.szDevice, out n))
                {
                    if (!string.IsNullOrEmpty(n.Item1)) m.Id = n.Item1;
                    m.Label = n.Item2 ?? "";
                }
                list.Add(m);
                return true;
            }, IntPtr.Zero);
            list = list.OrderBy(m => m.Primary ? 0 : 1).ThenBy(m => m.Bounds.Left).ThenBy(m => m.Bounds.Top).ToList();
            for (int i = 0; i < list.Count; i++)
            {
                list[i].Index = i;
                if (string.IsNullOrEmpty(list[i].Label)) list[i].Label = "Display " + (i + 1);
            }
            bool changed;
            lock (gate)
            {
                // An unchanged setup keeps its MonitorInfo objects, so references held elsewhere stay current.
                changed = !SameSetup(all, list);
                if (changed) all = list.ToArray();
            }
            if (raise && changed)
            {
                var h = Changed;
                if (h != null) Services.Safe(h, "Monitors.Changed");
            }
        }

        // Whether two monitor lists describe the same setup (order, handles, names, places, work areas, scales).
        internal static bool SameSetup(IList<MonitorInfo> a, IList<MonitorInfo> b)
        {
            if (a == null || b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                var x = a[i];
                var y = b[i];
                if (x.Handle != y.Handle || x.Device != y.Device || x.Id != y.Id || x.Label != y.Label || x.Primary != y.Primary ||
                    x.Index != y.Index || !x.Bounds.Equals(y.Bounds) || !x.WorkArea.Equals(y.WorkArea) || x.Scale != y.Scale) return false;
            }
            return true;
        }

        public static MonitorInfo FromHandle(IntPtr hmon)
        {
            var a = All;
            return a.FirstOrDefault(m => m.Handle == hmon) ?? Primary;
        }

        public static MonitorInfo FromPoint(int x, int y)
        {
            return FromHandle(Native.MonitorFromPoint(new POINT(x, y), Native.MONITOR_DEFAULTTONEAREST));
        }

        public static MonitorInfo FromWindow(IntPtr hwnd)
        {
            return FromHandle(Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST));
        }

        public static MonitorInfo FromRect(RECT r)
        {
            return FromHandle(Native.MonitorFromRect(ref r, Native.MONITOR_DEFAULTTONEAREST));
        }

        public static MonitorInfo AtCursor()
        {
            POINT p; Native.GetCursorPos(out p);
            return FromPoint(p.X, p.Y);
        }

        // The monitors Vaela runs on: Config "primary" (default), "all", or a comma list of ids.
        // A list naming no connected monitor falls back to the primary one (upstream covers()).
        public static bool Covers(MonitorInfo m)
        {
            if (m == null) return false;
            var choice = Config.Current.Monitors ?? "primary";
            if (choice == "all") return true;
            if (choice == "primary") return m.Primary;
            var ids = choice.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
            var a = All;
            if (!a.Any(o => ids.Contains(o.Id) || ids.Contains(o.Device))) return m.Primary;
            return ids.Contains(m.Id) || ids.Contains(m.Device);
        }

        public static IList<MonitorInfo> Covered { get { return All.Where(Covers).ToList(); } }

        // Where views opened from the keyboard go (upstream homeOutput()): the monitor under the
        // pointer if Vaela runs there, else the active window's, else the first one Vaela covers.
        public static MonitorInfo HomeMonitor()
        {
            var atCursor = AtCursor();
            if (Covers(atCursor)) return atCursor;
            var fg = Native.GetForegroundWindow();
            if (fg != IntPtr.Zero)
            {
                var m = FromWindow(fg);
                if (Covers(m)) return m;
            }
            return All.FirstOrDefault(Covers);
        }

        // The rectangle spanning every monitor.
        public static RECT VirtualScreen
        {
            get
            {
                return RECT.FromXYWH(Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN), Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN),
                    Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN), Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN));
            }
        }

        // ---- Monitor names and stable ids through the DisplayConfig API -------------------------
        // GDI device name -> (monitor device path, friendly name)
        static Dictionary<string, Tuple<string, string>> DisplayNames()
        {
            var result = new Dictionary<string, Tuple<string, string>>(StringComparer.OrdinalIgnoreCase);
            uint pathCount, modeCount;
            if (N.GetDisplayConfigBufferSizes(N.QDC_ONLY_ACTIVE_PATHS, out pathCount, out modeCount) != 0) return result;
            var paths = new N.DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new N.DISPLAYCONFIG_MODE_INFO[modeCount];
            if (N.QueryDisplayConfig(N.QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0) return result;
            for (int i = 0; i < pathCount; i++)
            {
                var source = new N.DISPLAYCONFIG_SOURCE_DEVICE_NAME();
                source.header.type = N.DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME;
                source.header.size = (uint)Marshal.SizeOf(typeof(N.DISPLAYCONFIG_SOURCE_DEVICE_NAME));
                source.header.adapterId = paths[i].sourceInfo.adapterId;
                source.header.id = paths[i].sourceInfo.id;
                if (N.DisplayConfigGetDeviceInfo(ref source) != 0) continue;
                var target = new N.DISPLAYCONFIG_TARGET_DEVICE_NAME();
                target.header.type = N.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
                target.header.size = (uint)Marshal.SizeOf(typeof(N.DISPLAYCONFIG_TARGET_DEVICE_NAME));
                target.header.adapterId = paths[i].targetInfo.adapterId;
                target.header.id = paths[i].targetInfo.id;
                if (N.DisplayConfigGetDeviceInfo(ref target) != 0) continue;
                var label = target.monitorFriendlyDeviceName ?? "";
                if (label == "" && (target.outputTechnology == N.OUTPUT_TECHNOLOGY_INTERNAL ||
                                    target.outputTechnology == N.OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED ||
                                    target.outputTechnology == N.OUTPUT_TECHNOLOGY_UDI_EMBEDDED))
                    label = "Built-in display";
                result[source.viewGdiDeviceName] = Tuple.Create(target.monitorDevicePath ?? "", label);
            }
            return result;
        }

        static class N
        {
            public const uint QDC_ONLY_ACTIVE_PATHS = 2;
            public const uint DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME = 1, DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;
            public const uint OUTPUT_TECHNOLOGY_INTERNAL = 0x80000000, OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED = 11, OUTPUT_TECHNOLOGY_UDI_EMBEDDED = 13;

            [StructLayout(LayoutKind.Sequential)] public struct LUID { public uint LowPart; public int HighPart; }
            [StructLayout(LayoutKind.Sequential)]
            public struct DISPLAYCONFIG_PATH_SOURCE_INFO { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint statusFlags; }
            [StructLayout(LayoutKind.Sequential)] public struct DISPLAYCONFIG_RATIONAL { public uint Numerator, Denominator; }
            [StructLayout(LayoutKind.Sequential)]
            public struct DISPLAYCONFIG_PATH_TARGET_INFO
            {
                public LUID adapterId; public uint id; public uint modeInfoIdx; public uint outputTechnology; public uint rotation;
                public uint scaling; public DISPLAYCONFIG_RATIONAL refreshRate; public uint scanLineOrdering; public int targetAvailable; public uint statusFlags;
            }
            [StructLayout(LayoutKind.Sequential)]
            public struct DISPLAYCONFIG_PATH_INFO { public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo; public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo; public uint flags; }
            [StructLayout(LayoutKind.Explicit, Size = 64)]
            public struct DISPLAYCONFIG_MODE_INFO { [FieldOffset(0)] public uint infoType; [FieldOffset(4)] public uint id; [FieldOffset(8)] public LUID adapterId; }
            [StructLayout(LayoutKind.Sequential)]
            public struct DISPLAYCONFIG_DEVICE_INFO_HEADER { public uint type; public uint size; public LUID adapterId; public uint id; }
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
            {
                public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
            }
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct DISPLAYCONFIG_TARGET_DEVICE_NAME
            {
                public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
                public uint flags; public uint outputTechnology; public ushort edidManufactureId; public ushort edidProductCodeId; public uint connectorInstance;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
            }

            [DllImport("user32.dll")] public static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);
            [DllImport("user32.dll")] public static extern int QueryDisplayConfig(uint flags, ref uint numPaths, [Out] DISPLAYCONFIG_PATH_INFO[] paths, ref uint numModes, [Out] DISPLAYCONFIG_MODE_INFO[] modes, IntPtr topology);
            [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME info);
            [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME info);
        }
    }
}
