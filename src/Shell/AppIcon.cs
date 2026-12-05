// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Vaela.Shell
{
    // One entry of an RT_GROUP_ICON resource (the directory of an exe's icon).
    public sealed class ShellIconGroupEntry
    {
        public int Width, Height, BitCount, Id;
    }

    // Where the tray icon's pictures come from: this exe's own icon (full builds embed
    // assets\vaela.ico with /win32icon), else the mark drawn at runtime (ShellIconArt).
    public static class ShellAppIcon
    {
        // The images of this exe's icon (its first RT_GROUP_ICON resource, the one Explorer shows),
        // or an empty list when the exe has none (module checks).
        public static List<ShellIcoFrame> EmbeddedFrames()
        {
            var frames = new List<ShellIcoFrame>();
            var module = Native.GetModuleHandle(null);
            if (module == IntPtr.Zero) return frames;
            ShellNative.EnumResNameProc each = delegate (IntPtr m, IntPtr type, IntPtr name, IntPtr param)
            {
                try
                {
                    foreach (var e in ParseGroup(ShellNative.ResourceBytes(m, name, ShellNative.RT_GROUP_ICON)))
                    {
                        var data = ShellNative.ResourceBytes(m, new IntPtr(e.Id), ShellNative.RT_ICON);
                        if (data != null && data.Length > 0)
                            frames.Add(new ShellIcoFrame { Width = e.Width, Height = e.Height, BitCount = e.BitCount, Data = data });
                    }
                }
                catch (Exception ex) { Log.Error("Shell: reading the exe's icon", ex); }
                return false;   // only the first group
            };
            ShellNative.EnumResourceNames(module, new IntPtr(ShellNative.RT_GROUP_ICON), each, IntPtr.Zero);
            GC.KeepAlive(each);
            return frames;
        }

        // GRPICONDIR: reserved, type, count (WORD each), then 14-byte entries: width, height, colours,
        // reserved (BYTE each), planes, bit count (WORD), bytes in resource (DWORD), RT_ICON id (WORD).
        public static List<ShellIconGroupEntry> ParseGroup(byte[] g)
        {
            var list = new List<ShellIconGroupEntry>();
            if (g == null || g.Length < 6 || (g[2] | (g[3] << 8)) != 1) return list;
            int count = g[4] | (g[5] << 8);
            for (int i = 0; i < count; i++)
            {
                int e = 6 + 14 * i;
                if (e + 14 > g.Length) break;
                list.Add(new ShellIconGroupEntry
                {
                    Width = g[e] == 0 ? 256 : g[e],
                    Height = g[e + 1] == 0 ? 256 : g[e + 1],
                    BitCount = g[e + 6] | (g[e + 7] << 8),
                    Id = g[e + 12] | (g[e + 13] << 8)
                });
            }
            return list;
        }

        // The image to use for a size: an exact one (deepest colour first), else the smallest larger
        // one (scaling down looks better than scaling up), else the largest. Null for no images.
        public static ShellIcoFrame Best(IList<ShellIcoFrame> frames, int size)
        {
            ShellIcoFrame exact = null, larger = null, largest = null;
            if (frames == null) return null;
            foreach (var f in frames)
            {
                if (f == null || f.Data == null) continue;
                int s = Math.Max(f.Width, f.Height);
                if (f.Width == size && f.Height == size)
                {
                    if (exact == null || f.BitCount > exact.BitCount) exact = f;
                }
                else if (s > size)
                {
                    int ls = larger == null ? int.MaxValue : Math.Max(larger.Width, larger.Height);
                    if (s < ls || (s == ls && f.BitCount > larger.BitCount)) larger = f;
                }
                int gs = largest == null ? 0 : Math.Max(largest.Width, largest.Height);
                if (s > gs || (s == gs && largest != null && f.BitCount > largest.BitCount)) largest = f;
            }
            return exact ?? larger ?? largest;
        }

        // A size x size bitmap from these images (resampled when none has that size), or null.
        public static Bitmap Render(IList<ShellIcoFrame> frames, int size)
        {
            var best = Best(frames, size);
            if (best == null) return null;
            var bmp = ShellIconArt.Decode(best);
            if (bmp == null || (bmp.Width == size && bmp.Height == size)) return bmp;
            using (bmp) return ShellIconArt.Resize(bmp, size);
        }

        // The size the notification area draws icons at: the small-icon size at the taskbar's DPI.
        public static int TraySize()
        {
            try
            {
                uint dpi = 0;
                var taskbar = Native.FindWindow("Shell_TrayWnd", null);
                if (taskbar != IntPtr.Zero) dpi = Native.GetDpiForWindow(taskbar);
                if (dpi == 0) dpi = ShellNative.GetDpiForSystem();
                if (dpi > 0)
                {
                    int s = ShellNative.GetSystemMetricsForDpi(ShellNative.SM_CXSMICON, dpi);
                    if (s >= 16 && s <= 256) return s;
                }
            }
            catch (Exception e) { Log.Error("Shell: tray icon size", e); }
            int w = System.Windows.Forms.SystemInformation.SmallIconSize.Width;
            return w >= 16 ? w : 16;
        }
    }

    internal static class ShellNative
    {
        public const int RT_ICON = 3, RT_GROUP_ICON = 14, SM_CXSMICON = 49;

        public delegate bool EnumResNameProc(IntPtr module, IntPtr type, IntPtr name, IntPtr param);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool EnumResourceNames(IntPtr module, IntPtr type, EnumResNameProc fn, IntPtr param);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr FindResource(IntPtr module, IntPtr name, IntPtr type);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr LoadResource(IntPtr module, IntPtr info);
        [DllImport("kernel32.dll")]
        public static extern IntPtr LockResource(IntPtr data);
        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern uint SizeofResource(IntPtr module, IntPtr info);
        [DllImport("user32.dll")]
        public static extern int GetSystemMetricsForDpi(int index, uint dpi);
        [DllImport("user32.dll")]
        public static extern uint GetDpiForSystem();

        // A resource's bytes (name: an integer id or a name pointer valid during the call), or null.
        public static byte[] ResourceBytes(IntPtr module, IntPtr name, int type)
        {
            var info = FindResource(module, name, new IntPtr(type));
            if (info == IntPtr.Zero) return null;
            uint size = SizeofResource(module, info);
            var handle = LoadResource(module, info);
            if (handle == IntPtr.Zero || size == 0) return null;
            var p = LockResource(handle);
            if (p == IntPtr.Zero) return null;
            var bytes = new byte[size];
            Marshal.Copy(p, bytes, 0, (int)size);
            return bytes;
        }
    }
}
