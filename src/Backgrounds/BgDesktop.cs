// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Vaela.Backgrounds
{
    // Finding the place behind the desktop icons. The Windows wallpaper is never changed: where
    // nothing can be drawn, it simply shows. Runs on the desktop thread only; never from self-tests
    // or previews.
    internal sealed class BgDesktop
    {
        // Undocumented but long-standing: asks Explorer to create the wallpaper layer (WorkerW)
        // behind the icons (the same message its slideshow transitions use).
        public const int SpawnWorkerMessage = 0x052C;

        public enum Health { Ok, Restack, Lost }

        public BgEmbedPlan Plan { get; private set; }

        public bool IsEmbedded
        {
            get { var p = Plan; return p != null && p.Mode != BgEmbedMode.None && Native.IsWindow(p.Parent); }
        }

        // The sibling the topmost host window goes right below.
        public IntPtr InsertAfter { get { var p = Plan; return p != null ? p.InsertAfter : IntPtr.Zero; } }

        public IntPtr Parent { get { var p = Plan; return p != null ? p.Parent : IntPtr.Zero; } }

        public BgEmbedPlan Embed()
        {
            var progman = Native.FindWindow("Progman", null);
            if (progman != IntPtr.Zero)
            {
                IntPtr result;
                Native.SendMessageTimeout(progman, SpawnWorkerMessage, new IntPtr(0xD), new IntPtr(0x1),
                    Native.SMTO_NORMAL | Native.SMTO_ABORTIFHUNG, 1000, out result);
            }
            var plan = BgEmbed.Decide(Snapshot(progman));
            Plan = plan.Mode == BgEmbedMode.None ? null : plan;
            return plan;
        }

        public void Unembed() { Plan = null; }

        public static BgDesktopTree Snapshot(IntPtr progman)
        {
            var t = new BgDesktopTree { Progman = progman, Build = OsBuild() };
            if (progman == IntPtr.Zero) return t;
            t.ProgmanExStyle = Native.ExStyle(progman);
            int guard = 0;
            for (var c = Native.GetWindow(progman, Native.GW_CHILD); c != IntPtr.Zero && guard < 512; c = Native.GetWindow(c, Native.GW_HWNDNEXT), guard++)
                t.ProgmanChildren.Add(new BgDesktopNode(c, WindowUtil.ClassName(c), Native.IsWindowVisible(c)));
            var defView = Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (defView != IntPtr.Zero) { t.DefView = defView; t.DefViewParent = progman; }
            foreach (var h in WindowUtil.TopLevelWindows())
            {
                var cls = WindowUtil.ClassName(h);
                t.TopLevel.Add(new BgDesktopNode(h, cls, Native.IsWindowVisible(h)));
                if (t.DefView == IntPtr.Zero && cls == "WorkerW")
                {
                    var d = Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (d != IntPtr.Zero) { t.DefView = d; t.DefViewParent = h; }
                }
            }
            return t;
        }

        // Whether the host windows (ours) are still where they belong.
        public Health Check(ICollection<IntPtr> ours)
        {
            var p = Plan;
            if (p == null || !Native.IsWindow(p.Parent)) return Health.Lost;
            foreach (var h in ours)
                if (!Native.IsWindow(h) || Native.GetParent(h) != p.Parent) return Health.Lost;
            if (p.Mode == BgEmbedMode.Raised)
            {
                if (!Native.IsWindow(p.DefView) || Native.GetParent(p.DefView) != p.Parent) return Health.Lost;
                // Inside Progman: the icons above every host, the wallpaper (WorkerW) below them.
                var set = new HashSet<IntPtr>(ours);
                int pos = 0, defView = -1, wallpaper = int.MaxValue, highest = int.MaxValue, lowest = -1;
                for (var c = Native.GetWindow(p.Parent, Native.GW_CHILD); c != IntPtr.Zero && pos < 512; c = Native.GetWindow(c, Native.GW_HWNDNEXT), pos++)
                {
                    if (c == p.DefView) defView = pos;
                    else if (set.Contains(c)) { highest = Math.Min(highest, pos); lowest = Math.Max(lowest, pos); }
                    else if (wallpaper == int.MaxValue && WindowUtil.ClassName(c) == "WorkerW") wallpaper = pos;
                }
                if (lowest >= 0 && (highest < defView || lowest > wallpaper)) return Health.Restack;
            }
            else if (!Native.IsWindowVisible(p.Parent)) return Health.Lost;
            return Health.Ok;
        }

        // Screen position of the parent's client area (the virtual screen's top-left corner).
        public POINT Origin()
        {
            var pt = new POINT(0, 0);
            var p = Plan;
            if (p != null) BgNative.ClientToScreen(p.Parent, ref pt);
            return pt;
        }

        // ---- Painting the desktop again ------------------------------------------------------------

        // Asks Explorer to paint these windows again, children included, once the hosts are gone
        // (BgEmbed.RepaintTargets, BgEmbed.LeftBehind). It only invalidates: nothing waits for a busy
        // Explorer, and the Windows wallpaper itself is never set.
        public static void Repaint(IEnumerable<IntPtr> windows)
        {
            foreach (var h in windows)
            {
                try
                {
                    if (h != IntPtr.Zero && Native.IsWindow(h))
                        BgNative.RedrawWindow(h, IntPtr.Zero, IntPtr.Zero, BgNative.RDW_INVALIDATE | BgNative.RDW_ERASE | BgNative.RDW_ALLCHILDREN);
                }
                catch (Exception e) { Log.Error("Backgrounds: repainting the desktop", e); }
            }
        }

        static int build;

        public static int OsBuild()
        {
            if (build > 0) return build;
            try
            {
                var v = new BgNative.OSVERSIONINFO { dwOSVersionInfoSize = Marshal.SizeOf(typeof(BgNative.OSVERSIONINFO)) };
                if (BgNative.RtlGetVersion(ref v) == 0 && v.dwBuildNumber > 0) return build = v.dwBuildNumber;
            }
            catch (Exception) { }
            return build = Environment.OSVersion.Version.Build;
        }
    }
}
