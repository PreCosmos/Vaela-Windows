// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;

namespace Vaela.Wm
{
    internal sealed partial class WmManager
    {
        // ---- When to arrange -----------------------------------------------------------------

        // Paused from the tray, another tiler running, or its first check still out: windows stay put.
        bool ArrangingAllowed { get { return started && tilerChecked && !tilerSuspended && !Services.Paused; } }

        // A burst of events arranges once: ~50 ms after the last request, but at most ~250 ms after
        // the first one.
        void ScheduleArrange()
        {
            if (!started || arrangeTimer == null) return;
            var now = DateTime.UtcNow;
            if (!arrangeTimer.IsEnabled) { arrangeFirstRequest = now; arrangeTimer.Start(); return; }
            if ((now - arrangeFirstRequest).TotalMilliseconds < 200) { arrangeTimer.Stop(); arrangeTimer.Start(); }
        }

        LayoutMode CurrentMode()
        {
            var ws = Config.Workspace(model.CurrentId);
            return ws != null ? Layouts.Parse(ws.Layout) : LayoutMode.Float;
        }

        static double ScaleOf(MonitorInfo m) { return m != null && m.Scale > 0 ? m.Scale : 1; }
        static double GapOf(MonitorInfo m) { return Math.Round(Config.Current.Gap * ScaleOf(m)); }

        // ---- Arranging (upstream plugin.cpp arrange()) --------------------------------------

        void ArrangeNow()
        {
            if (arrangeTimer != null) arrangeTimer.Stop();
            if (!ArrangingAllowed) return;
            var monitors = Monitors.All;
            if (monitors.Count == 0) return;
            var now = DateTime.UtcNow;
            var mode = CurrentMode();
            var wsId = model.CurrentId;
            var monRects = monitors.Select(m => m.Bounds).ToList();
            var placed = new HashSet<IntPtr>();
            bool parkedChanged = false;

            // Windows that would not move get another chance after a minute, twice as long after
            // each failure in a row (never elevated ones).
            foreach (var w in windows.Values)
                if (w.Unmovable && !w.Elevated && (now - w.UnmovableAt).TotalSeconds >= RetrySeconds(w.UnmovableCount)) { w.Unmovable = false; w.MoveFailures = 0; }

            var groups = new Dictionary<string, List<WmWindow>>();
            foreach (var h in model.WindowsOf(wsId, false))
            {
                WmWindow w;
                if (!windows.TryGetValue(h, out w)) continue;
                if (w.AppHidden || w.Cloaked || !Native.IsWindow(h) || HiddenWindows.IsHidden(h)) continue;
                var mon = HomeOf(w);
                if (mon == null) continue;
                if (!Monitors.Covers(mon))
                {
                    placed.Add(h);
                    if (Uncovered(w, mon, monRects)) parkedChanged = true;
                    continue;
                }
                if (mode == LayoutMode.Float)
                {
                    placed.Add(h);
                    if (RestoreFloat(w, mon, monRects)) parkedChanged = true;
                    continue;
                }
                if (!Eligible(w)) continue;
                List<WmWindow> list;
                if (!groups.TryGetValue(mon.Id, out list)) { list = new List<WmWindow>(); groups[mon.Id] = list; }
                list.Add(w);
            }

            lastTargets.Clear();
            var vs = Monitors.VirtualScreen;
            var plans = new List<MonitorPlan>();
            for (int mi = 0; mi < monitors.Count; mi++)
            {
                var mon = monitors[mi];
                List<WmWindow> list;
                if (!groups.TryGetValue(mon.Id, out list) || list.Count == 0) continue;
                var key = Key(wsId, mon.Id);
                double gap = GapOf(mon);
                var park = new bool[list.Count];
                RECT[] rects;
                if (mode == LayoutMode.Tiling) rects = WmLayout.Grid(mon.WorkArea, list.Count, gap, TracksFor(key));
                else
                {
                    rects = StripFor(mon, list, key, gap);
                    // Windows cannot be clipped to their monitor: a column that would show on another
                    // monitor, or not on its own at all, waits off the desktop (recorded) until it is
                    // scrolled back.
                    for (int i = 0; i < rects.Length; i++)
                    {
                        if (!WmLayout.MustPark(rects[i], monRects, mi)) continue;
                        rects[i] = WmLayout.Park(rects[i], monRects, mi, vs, rects[i].Center.X >= mon.Bounds.Center.X);
                        park[i] = true;
                    }
                }
                plans.Add(new MonitorPlan { Windows = list, Rects = rects, Park = park });
            }

            // Columns about to move off the desktop are recorded first (SL-6), so a crash or a kill
            // right after the move cannot lose them. Without that record none is parked on this
            // pass: they stay where they are, and the next arrange tries again.
            var parking = new HashSet<WmWindow>();
            foreach (var p in plans)
                for (int i = 0; i < p.Windows.Count; i++)
                    if (p.Park[i] && WillPark(p.Windows[i])) parking.Add(p.Windows[i]);
            bool mayPark = RecordBeforeParking(parking);
            foreach (var p in plans)
            {
                for (int i = 0; i < p.Windows.Count; i++)
                {
                    var w = p.Windows[i];
                    placed.Add(w.Hwnd);
                    if (!mayPark && parking.Contains(w)) continue;
                    if (Place(w, p.Rects[i], p.Park[i], now)) parkedChanged = true;
                }
            }

            // A parked window that is no longer arranged (always on top now, sent elsewhere but still
            // visible...) comes back on screen.
            foreach (var w in windows.Values)
            {
                var h = w.Hwnd;
                if (!w.Parked || placed.Contains(h)) continue;
                if (!Native.IsWindow(h) || HiddenWindows.IsHidden(h) || w.AppHidden || w.Cloaked || Native.IsIconic(h)) continue;
                var mon = HomeOf(w);
                if (mon != null && Unpark(w, mon, monRects)) parkedChanged = true;
            }
            KeepParkedRecord(parkedChanged);
        }

        // One monitor's windows in an arrange pass, where each goes, and which of them park.
        sealed class MonitorPlan
        {
            public List<WmWindow> Windows;
            public RECT[] Rects;
            public bool[] Park;
        }

        // Whether Place parks a window planned as parked now: not parked yet, and Place moves it
        // (never while the user moves it, nor a maximized one, which is restored first).
        bool WillPark(WmWindow w)
        {
            return !w.Parked && w.Hwnd != interacting && !Native.IsZoomed(w.Hwnd);
        }

        // Records the columns about to be parked, with the windows already parked, before any of
        // them moves. False when wm-parked.json could not be written: then none may be parked.
        internal bool RecordBeforeParking(ICollection<WmWindow> parking)
        {
            if (parking == null || parking.Count == 0) return true;
            if (SaveParked(parking)) return true;
            LogOnce("park-unrecorded", "Wm: wm-parked.json could not be written; columns that would wait off the desktop stay where they are until it can be");
            return false;
        }

        // wm-parked.json is rewritten whenever the parked set changed, and also when it went
        // missing while windows are still parked (--show-all-windows from a second process
        // deletes it when this one does not answer in time).
        internal void KeepParkedRecord(bool changed)
        {
            if (changed || (windows.Values.Any(w => w.Parked) && !ParkedFileExists())) SaveParked();
        }

        static bool ParkedFileExists()
        {
            try { return File.Exists(Paths.ParkedFile); }
            catch { return false; }
        }

        // The Scrollable strip of one monitor: each window's column width (seeded once from the
        // app's remembered share), centred on the focused column; while the user drags a column's
        // edge, that column stays where it is and the others follow.
        RECT[] StripFor(MonitorInfo mon, List<WmWindow> list, string key, double gap)
        {
            double scale = ScaleOf(mon);
            double areaDip = mon.WorkArea.Width / scale;
            var widths = new List<double>();
            foreach (var w in list)
            {
                if (w.ScrollWidthDip <= 0) w.ScrollWidthDip = WmLayout.StoredWidthDip(StoredShare(w), areaDip);
                widths.Add(Math.Round(WmLayout.ClampColumnDip(w.ScrollWidthDip, areaDip) * scale));
            }
            int focus = FocusFor(key, list);
            int anchor = -1;
            double anchorLeft = 0;
            if (interacting != IntPtr.Zero && interactResized)
            {
                anchor = list.FindIndex(x => x.Hwnd == interacting);
                if (anchor >= 0) anchorLeft = WindowUtil.Bounds(interacting).Left;
            }
            return WmLayout.Strip(mon.WorkArea, gap, widths, focus, anchor, anchorLeft);
        }

        // The strip's focused column (upstream focused[output] / focusIndex): the last activated
        // window there; when it went away, the window now at its place.
        int FocusFor(string key, List<WmWindow> list)
        {
            int idx = -1;
            IntPtr f;
            bool known = focused.TryGetValue(key, out f);
            if (known) idx = list.FindIndex(x => x.Hwnd == f);
            if (idx < 0 && !known && lastActive != IntPtr.Zero) idx = list.FindIndex(x => x.Hwnd == lastActive);
            if (idx < 0)
            {
                int old;
                idx = focusIndex.TryGetValue(key, out old) ? Math.Min(old, list.Count - 1) : 0;
            }
            idx = WmLayout.Clamp(idx, 0, list.Count - 1);
            focusIndex[key] = idx;
            focused[key] = list[idx].Hwnd;
            return idx;
        }

        // One tiled window to its tile. Returns whether its parked state changed.
        bool Place(WmWindow w, RECT target, bool parked, DateTime now)
        {
            var h = w.Hwnd;
            lastTargets[h] = target;
            if (h == interacting) return false;   // never moved while the user moves or resizes it
            if (!w.FloatRect.HasValue) w.FloatRect = WindowUtil.Bounds(h); // where Float puts it back
            if (Native.IsZoomed(h)) { BeginRestore(w, now); return false; }
            w.RestoreAttempts = 0;
            bool was = w.Parked;
            w.Parked = parked;
            // A parked column Windows did not let back on screen stays parked, and recorded.
            if (!Apply(w, target, false) && was && !parked) w.Parked = true;
            return w.Parked != was;
        }

        // Upstream takes tiled windows out of the maximized state. Their tile follows once Windows
        // has restored them (WindowUtil.SetBounds measures the frame of the current state).
        void BeginRestore(WmWindow w, DateTime now)
        {
            if (now < w.RestoreUntil) return;
            if (w.RestoreAttempts >= 3)
            {
                LogOnce("maximized:" + w.Hwnd, "Wm: " + Describe(w) + " stays maximized; Vaela leaves it so");
                return;
            }
            w.RestoreAttempts++;
            w.RestoreUntil = now.AddMilliseconds(1000);
            w.ExpectMoveUntil = now.AddMilliseconds(1000);
            w.ForceNext = true;
            Native.ShowWindowAsync(w.Hwnd, Native.SW_SHOWNOACTIVATE);
            After(1100, ScheduleArrange); // in case the restore went unnoticed
        }

        // Moves a window, unless it is already where Vaela put it. A window that settled elsewhere
        // (it keeps a minimum or maximum size) is left there; one moved away by something else is
        // put back, at most twice in ten seconds. Returns false only when Windows did not take the
        // move (see Move).
        bool Apply(WmWindow w, RECT target, bool force)
        {
            var h = w.Hwnd;
            var now = DateTime.UtcNow;
            bool changed = !w.Applied.HasValue || !w.Applied.Value.Equals(target);
            if (!changed && !force && !w.ForceNext)
            {
                if (!w.Settled.HasValue) return true; // still settling
                var b = WindowUtil.Bounds(h);
                if (WmLayout.Near(b, w.Settled.Value, 2) || WmLayout.Near(b, target, 2)) return true;
                w.Reapplied.RemoveAll(t => (now - t).TotalSeconds > 10);
                if (w.Reapplied.Count >= 2) return true;
                w.Reapplied.Add(now);
            }
            if (changed) { w.SettleRetries = 0; w.MoveFailures = 0; }
            w.ForceNext = false;
            w.Applied = target;
            w.Settled = null;
            w.BeforeApply = WindowUtil.Bounds(h);
            w.AppliedAt = now;
            w.ExpectMoveUntil = now.AddMilliseconds(700);
            bool posted = Move(w, target);
            StartMaintenance();
            return posted;
        }

        // WindowUtil.SetBounds for a tracked window (posted: a busy app moves when it gets to it).
        // Windows refusing it outright with ERROR_ACCESS_DENIED is UIPI, a more privileged process:
        // the window is one Vaela cannot move, for good. Returns whether the move was posted.
        bool Move(WmWindow w, RECT target)
        {
            var h = w.Hwnd;
            if (WindowUtil.SetBounds(h, target, true)) return true;
            int error = Marshal.GetLastWin32Error();
            if (error == Native.ERROR_ACCESS_DENIED && Native.IsWindow(h))
            {
                w.Settled = WindowUtil.Bounds(h);
                if (!w.Unmovable || !w.Elevated) MarkUnmovable(w, true);
            }
            return false;
        }

        // A window of the current workspace on a monitor Vaela does not cover gets its size from
        // before Vaela tiled it back (centred where it is now, if that size was elsewhere).
        bool Uncovered(WmWindow w, MonitorInfo mon, List<RECT> monRects)
        {
            var h = w.Hwnd;
            if (h == interacting) return false;
            if (w.Parked) return Unpark(w, mon, monRects);
            if (!w.FloatRect.HasValue || Native.IsIconic(h)) return false;
            if (Native.IsZoomed(h) || LooksFullscreen(w)) { w.FloatRect = null; return false; }
            var target = WmLayout.RestoreOnUncovered(w.FloatRect.Value, mon.Bounds, WindowUtil.Bounds(h));
            w.FloatRect = null;
            Apply(w, target, true);
            return false;
        }

        // Float: windows go back to where they were before Vaela arranged them (upstream floating).
        bool RestoreFloat(WmWindow w, MonitorInfo mon, List<RECT> monRects)
        {
            var h = w.Hwnd;
            if (h == interacting || (!w.FloatRect.HasValue && !w.Parked)) return false;
            if (Native.IsIconic(h))
            {
                // Restored when it is; a minimized parked column would come back off the desktop,
                // so where it comes back moves now (it stays parked, and recorded, until that worked).
                if (!w.Parked || !UnparkMinimized(w, WmLayout.Rescue(w.FloatRect, w.Applied ?? WindowUtil.Bounds(h), mon.WorkArea, monRects), mon, monRects)) return false;
                w.FloatRect = null;
                return true;
            }
            bool wasParked = w.Parked;
            if (Native.IsZoomed(h) || LooksFullscreen(w)) { w.Parked = false; w.FloatRect = null; return wasParked; }
            var target = WmLayout.Rescue(w.FloatRect, w.Applied ?? WindowUtil.Bounds(h), mon.WorkArea, monRects);
            // A parked column Windows did not let back on screen stays parked (and recorded) for the
            // next arrange.
            if (!Apply(w, target, true) && wasParked) return false;
            w.Parked = false;
            w.FloatRect = null;
            var landed = MonitorShowing(target);
            if (landed != null) w.Home = landed.Id;
            return wasParked;
        }

        // A parked window back on screen: where it was before Vaela, or centred on its monitor. A
        // minimized one gets where it comes back moved there instead; it stays parked (and recorded)
        // until that worked. Returns whether its parked state changed.
        bool Unpark(WmWindow w, MonitorInfo mon, List<RECT> monRects)
        {
            if (!w.Parked || w.Hwnd == interacting) return false;
            var h = w.Hwnd;
            if (!Native.IsWindow(h)) { w.Parked = false; return true; }
            var target = WmLayout.Rescue(w.FloatRect, w.Applied ?? WindowUtil.Bounds(h), mon.WorkArea, monRects);
            if (Native.IsIconic(h)) return UnparkMinimized(w, target, mon, monRects);
            if (!Apply(w, target, true)) return false; // Windows did not take the move: still parked
            w.Parked = false;
            return true;
        }

        // A minimized parked column: Windows would restore it to its parked place, off the desktop.
        // Its restore rectangle moves to target; only once that worked is it no longer parked.
        bool UnparkMinimized(WmWindow w, RECT target, MonitorInfo mon, IList<RECT> monRects)
        {
            // Workspace coordinates follow the work area of the monitor the rectangle lands on (its
            // float rectangle may lie on another monitor than its home, with a taskbar elsewhere).
            var landed = MonitorShowing(target);
            if (!WmNative.MoveRestoreRect(w.Hwnd, target, landed ?? mon, monRects)) return false;
            w.Parked = false;
            w.Applied = null;
            w.Settled = null;
            if (landed != null) w.Home = landed.Id;
            return true;
        }

        // Whether arrange() lays the window out: a normal, resizable, visible window of the current
        // workspace (not minimized, full screen, always on top, a dialog, or one Vaela cannot move).
        bool Eligible(WmWindow w)
        {
            var h = w.Hwnd;
            if (w.AppHidden || w.Cloaked || w.Elevated || w.Unhideable || w.Unmovable) return false;
            if (!Native.IsWindow(h) || !Native.IsWindowVisible(h) || HiddenWindows.IsHidden(h)) return false;
            if (Native.IsIconic(h) || WindowUtil.IsTopmost(h) || WindowUtil.IsCloaked(h)) return false;
            if (!WindowUtil.IsResizable(h) || IsTransientWindow(h)) return false;
            var m = model.Get(h);
            if (m == null || m.Sticky) return false;
            return !LooksFullscreen(w);
        }

        // WindowUtil.IsFullscreen already rules out captioned windows (except UWP frames) and compares
        // the visible frame; a window at Vaela's own tile (a gap-0 tile on a monitor without a taskbar
        // covers the whole monitor) is still not full screen.
        bool LooksFullscreen(WmWindow w)
        {
            var h = w.Hwnd;
            if (!WindowUtil.IsFullscreen(h)) return false;
            return !(w.Applied.HasValue && WmLayout.Near(WindowUtil.Bounds(h), w.Applied.Value, 2));
        }

        // The windows arranged on each covered monitor (current workspace, window order).
        Dictionary<string, List<WmWindow>> TiledGroups()
        {
            var groups = new Dictionary<string, List<WmWindow>>();
            foreach (var h in model.WindowsOf(model.CurrentId, false))
            {
                WmWindow w;
                if (!windows.TryGetValue(h, out w) || !Eligible(w)) continue;
                var mon = HomeOf(w);
                if (mon == null || !Monitors.Covers(mon)) continue;
                List<WmWindow> list;
                if (!groups.TryGetValue(mon.Id, out list)) { list = new List<WmWindow>(); groups[mon.Id] = list; }
                list.Add(w);
            }
            return groups;
        }

        List<WmWindow> TiledList(MonitorInfo mon)
        {
            List<WmWindow> list;
            return mon != null && TiledGroups().TryGetValue(mon.Id, out list) ? list : new List<WmWindow>();
        }

        // ---- Monitors ------------------------------------------------------------------------

        // The monitor a window is arranged on (upstream homes): remembered, so parked columns keep
        // theirs; otherwise where the window is.
        MonitorInfo HomeOf(WmWindow w)
        {
            var all = Monitors.All;
            if (w.Home != null)
                foreach (var m in all) if (m.Id == w.Home) return m;
            var h = w.Hwnd;
            var mon = Monitors.FromWindow(h);
            if (mon != null && !Native.IsIconic(h) && !w.Parked) w.Home = mon.Id;
            return mon;
        }

        static string IdOf(MonitorInfo m) { return m != null ? m.Id : null; }

        // The monitor showing most of a rectangle: the one with its centre, else the largest overlap.
        static MonitorInfo MonitorShowing(RECT r)
        {
            var c = r.Center;
            MonitorInfo best = null;
            long bestArea = 0;
            foreach (var m in Monitors.All)
            {
                if (m.Bounds.Contains(c.X, c.Y)) return m;
                var x = m.Bounds.Intersect(r);
                long a = (long)x.Width * x.Height;
                if (a > bestArea) { bestArea = a; best = m; }
            }
            return best;
        }

        // The window now belongs to another monitor's layout (upstream outputChanged), where it gets
        // the strip's focus if it is one of its columns (a dialog or fixed-size window is not).
        void Rehome(WmWindow w, MonitorInfo mon)
        {
            if (mon == null || mon.Id == w.Home) return;
            w.Home = mon.Id;
            var m = model.Get(w.Hwnd);
            if (m != null && !m.Sticky && Eligible(w)) focused[Key(m.Workspace, mon.Id)] = w.Hwnd;
            QueueWindowsChanged();
        }

        WmTracks TracksFor(string key)
        {
            WmTracks t;
            if (!tracks.TryGetValue(key, out t)) { t = new WmTracks(); tracks[key] = t; }
            return t;
        }

        // ---- Sizes the user chose (upstream rememberResize / storedWidth / saveWidth) ----------

        // An application's remembered share of the work area width, or 0.
        double StoredShare(WmWindow w)
        {
            var id = AppIdOf(w);
            var d = Config.Current.ScrollableWidths;
            if (id.Length == 0 || d == null) return 0;
            double v;
            if (d.TryGetValue(id, out v)) return v;
            foreach (var kv in d) if (string.Equals(kv.Key, id, StringComparison.OrdinalIgnoreCase)) return kv.Value;
            return 0;
        }

        // The window asked for width x height (physical px; NaN leaves that axis): Auto Tiling moves
        // its column and row boundaries, Scrollable takes the width for its column.
        void RememberResize(WmWindow w, double width, double height)
        {
            var mode = CurrentMode();
            if (mode == LayoutMode.Float) return;
            var mon = HomeOf(w);
            if (mon == null || !Monitors.Covers(mon)) return;
            var list = TiledList(mon);
            int index = list.IndexOf(w);
            if (index < 0) return;
            double scale = ScaleOf(mon);
            if (mode == LayoutMode.Tiling)
                WmLayout.GridResize(TracksFor(Key(model.CurrentId, mon.Id)), mon.WorkArea, GapOf(mon), list.Count, index, width, height, scale);
            else if (!double.IsNaN(width))
                w.ScrollWidthDip = WmLayout.ClampColumnDip(width / scale, mon.WorkArea.Width / scale);
        }

        // Scrollable: the application's column width is remembered as a share of the work area.
        void SaveWidth(WmWindow w)
        {
            if (CurrentMode() != LayoutMode.Scrollable || w.ScrollWidthDip <= 0) return;
            var mon = HomeOf(w);
            var id = AppIdOf(w);
            if (mon == null || id.Length == 0) return;
            double areaDip = mon.WorkArea.Width / ScaleOf(mon);
            if (areaDip <= 0) return;
            double share = Math.Round(w.ScrollWidthDip / areaDip, 4);
            var d = Config.Current.ScrollableWidths;
            var key = d.Keys.FirstOrDefault(k => string.Equals(k, id, StringComparison.OrdinalIgnoreCase)) ?? id;
            double old;
            if (d.TryGetValue(key, out old) && Math.Abs(old - share) < 0.0005) return;
            selfWidthUpdate = true;
            try { Config.Update(s => s.ScrollableWidths[key] = share, "ScrollableWidths"); }
            finally { selfWidthUpdate = false; }
        }

        // ---- The end of a drag ---------------------------------------------------------------

        // A resize sets the tracks or the column width; a move onto another monitor rehomes the
        // window; a tile moved onto another tile swaps the two; anything else snaps back.
        void EndInteraction(WmWindow w)
        {
            var h = w.Hwnd;
            var b = WindowUtil.Bounds(h);
            bool dw = Math.Abs(b.Width - interactStart.Width) > 2, dh = Math.Abs(b.Height - interactStart.Height) > 2;
            var m = model.Get(h);
            bool tiled = CurrentMode() != LayoutMode.Float && m != null && !m.Sticky && m.Workspace == model.CurrentId;
            var startMon = MonitorShowing(interactStart);
            var endMon = MonitorShowing(b);
            bool sameMonitor = startMon != null && endMon != null && startMon.Id == endMon.Id;
            // A size change from crossing onto a monitor with another scale is part of a move.
            if (interactResized || ((dw || dh) && sameMonitor))
            {
                if (tiled)
                {
                    RememberResize(w, dw ? b.Width : double.NaN, dh ? b.Height : double.NaN);
                    SaveWidth(w);
                }
            }
            else
            {
                if (endMon != null && endMon.Id != w.Home) Rehome(w, endMon);
                else if (tiled && ArrangingAllowed && SwapsOnDrop(lastTargets.ContainsKey(h), w.Parked, Eligible(w)))
                {
                    POINT p;
                    Native.GetCursorPos(out p);
                    var other = TileUnder(p, h, w.Home);
                    if (other != IntPtr.Zero)
                    {
                        model.Swap(h, other);
                        QueueChanged();
                    }
                }
            }
            interactResized = false;
            w.ForceNext = true;
            ScheduleArrange();
        }

        // The tile of another window of the current workspace on the same monitor under the pointer.
        IntPtr TileUnder(POINT p, IntPtr except, string home)
        {
            var handles = new List<IntPtr>();
            var rects = new List<RECT>();
            foreach (var x in model.WindowsOf(model.CurrentId, false))
            {
                WmWindow o;
                RECT r;
                if (x == except || !windows.TryGetValue(x, out o) || o.Parked || o.Home != home || !lastTargets.TryGetValue(x, out r)) continue;
                handles.Add(x);
                rects.Add(r);
            }
            int i = WmLayout.TileAt(rects, p.X, p.Y, -1);
            return i >= 0 ? handles[i] : IntPtr.Zero;
        }

        // ---- Follow-up checks (150 ms while something is pending) ----------------------------

        void StartMaintenance()
        {
            if (started && maintenanceTimer != null && !maintenanceTimer.IsEnabled) maintenanceTimer.Start();
        }

        void Maintenance()
        {
            var now = DateTime.UtcNow;
            bool pending = false;
            foreach (var w in windows.Values.ToList())
            {
                if (!started) return;
                if (w.Applied.HasValue && !w.Settled.HasValue && !Settle(w, now)) pending = true;
                if (w.HidePending && !VerifyHide(w, now)) pending = true;
            }
            foreach (var kv in candidates.ToList())
            {
                if (!Native.IsWindow(kv.Key) || now > kv.Value || TryTrack(kv.Key, true) != null) candidates.Remove(kv.Key);
                else pending = true;
            }
            if (!pending && maintenanceTimer != null) maintenanceTimer.Stop();
        }

        // Did the window take its tile? Returns true when there is nothing more to wait for.
        bool Settle(WmWindow w, DateTime now)
        {
            var h = w.Hwnd;
            if (!Native.IsWindow(h)) return true;
            // The user took hold of it: the end of the drag decides where it goes.
            if (h == interacting) { w.Settled = WindowUtil.Bounds(h); return true; }
            double age = (now - w.AppliedAt).TotalMilliseconds;
            if (age < 300) return false;
            var b = WindowUtil.Bounds(h);
            var target = w.Applied.Value;
            if (WmLayout.Near(b, target, 2)) { w.Settled = b; w.MoveFailures = 0; w.UnmovableCount = 0; return true; }
            if (Native.IsIconic(h) || Native.IsZoomed(h) || !Native.IsWindowVisible(h)) { w.Settled = b; return true; }
            if (Native.IsHungAppWindow(h))
            {
                if (age < 5000) return false;
                w.Settled = b; // it moves when it wakes up; the next arrange checks again
                return true;
            }
            if (WmLayout.Near(b, w.BeforeApply, 1))
            {
                // It did not move at all: busy, or out of Vaela's reach (UIPI). The move waits in its
                // thread's queue, so only a window whose thread answers and still stays put refused it;
                // a busy one is left to move when it wakes up (OnLocation sees it arrive).
                double since;
                int probe = ProbeFor(w, w.AppliedAt, now, out since);
                int step = FollowUp(age, MovePatienceMs, false, probe, since);
                if (step == FollowProbe) { StartProbe(w); return false; }
                if (step == FollowWait)
                {
                    if (age < SettleWaitMs) return false;
                    w.Settled = b;
                    return true;
                }
                if (probe == WmNative.ProbeRefused) { w.Settled = b; MarkUnmovable(w, true); return true; }
                w.MoveFailures++;
                if (w.MoveFailures >= 2) { w.Settled = b; MarkUnmovable(w, false); return true; }
                return !MoveAgain(w, target, b, now);
            }
            // It took another size or place (a minimum size, a size step...): ask once more, then
            // accept what it chose rather than fight it.
            if (w.SettleRetries < 1)
            {
                w.SettleRetries++;
                w.BeforeApply = b;
                return !MoveAgain(w, target, b, now);
            }
            w.Settled = b;
            w.MoveFailures = 0;
            return true;
        }

        // Settle asks once more. Returns whether the move was posted (if not, the window stays put).
        bool MoveAgain(WmWindow w, RECT target, RECT now, DateTime at)
        {
            w.AppliedAt = at;
            w.ExpectMoveUntil = at.AddMilliseconds(700);
            if (Move(w, target)) return true;
            if (!w.Settled.HasValue) w.Settled = now;
            return false;
        }

        // refused: Windows refused the move (or the probe) outright, which only UIPI does: a more
        // privileged process, even one whose integrity level Vaela cannot read. Such a window is
        // never retried; others are, later each time (RetrySeconds).
        void MarkUnmovable(WmWindow w, bool refused)
        {
            w.Unmovable = true;
            w.UnmovableAt = DateTime.UtcNow;
            if (w.UnmovableCount < 16) w.UnmovableCount++;
            if (!w.Elevated && (refused || WmNative.Outranks(w.Pid))) w.Elevated = true;
            LogOnce("unmovable:" + w.Hwnd, "Wm: " + Describe(w) + " does not move when Vaela arranges it" +
                (w.Elevated ? " (it runs as administrator); it floats" : "; it floats, and Vaela tries again later"));
            if (w.Elevated) model.SetSticky(w.Hwnd, true);
            QueueChanged();
            ScheduleArrange();
        }

        // Did a window Vaela hid really hide? Returns true when there is nothing more to wait for.
        // The hide is posted to the window's thread: a busy one hides when it gets to it (its
        // record stays meanwhile, so every rescue path still shows it), so Vaela only gives up on
        // a window whose thread answers, or that Windows shields, and that still shows.
        bool VerifyHide(WmWindow w, DateTime now)
        {
            var h = w.Hwnd;
            if (!Native.IsWindow(h) || !HiddenWindows.IsHidden(h)) { w.HidePending = false; return true; }
            if (!Native.IsWindowVisible(h))
            {
                w.HidePending = false;
                if (!Native.IsHungAppWindow(h)) { w.HideSeen = true; w.UnhideableCount = 0; }
                return true;
            }
            if (model.IsShown(h))
            {
                // Its workspace is current again: the hide that may still be queued is cancelled.
                w.HidePending = false;
                w.LateHideUntil = now.AddSeconds(LateHideSeconds);
                HiddenWindows.ShowMany(new[] { h });
                return true;
            }
            double age = (now - w.HideRequestedAt).TotalMilliseconds;
            bool hung = Native.IsHungAppWindow(h);
            double since;
            int probe = ProbeFor(w, w.HideRequestedAt, now, out since);
            int step = FollowUp(age, HidePatienceMs, hung, probe, since);
            if (step == FollowProbe) { StartProbe(w); return false; }
            // A hung window hides when it wakes up (OnHide sees it). After a while the checks rest
            // (it stays pending and recorded); the next maintenance run looks again.
            if (step == FollowWait) return hung && age >= SettleWaitMs;
            CannotHide(w, now, true);
            return true;
        }

        // Still visible (or Windows refused to hide it): Vaela cannot hide it. It stays visible on
        // every workspace, like an always-on-top window, and the owned windows hidden with it come back.
        // queued: the hide was posted and may still wait in the window's queue. A show posted now
        // lands behind it (a thread carries them out in order), so the window ends up visible
        // whenever its app gets to them, and that late hide is not taken for its app hiding it.
        void CannotHide(WmWindow w, DateTime now, bool queued)
        {
            var h = w.Hwnd;
            w.HidePending = false;
            w.Unhideable = true;
            w.UnhideableAt = now;
            if (w.UnhideableCount < 16) w.UnhideableCount++;
            if (queued)
            {
                w.LateHideUntil = now.AddSeconds(LateHideSeconds);
                HiddenWindows.ShowMany(new[] { h }); // SW_SHOWNA, and the record goes (kept if the show cannot be posted)
            }
            else HiddenWindows.Forget(h);
            model.SetSticky(h, true);
            var back = w.Followers.Where(HiddenWindows.IsHidden).ToList();
            foreach (var f in w.Followers) followerOwner.Remove(f);
            w.Followers.Clear();
            if (back.Count > 0) HiddenWindows.ShowMany(back);
            LogOnce("unhideable:" + h, "Wm: Vaela could not hide " + Describe(w) + "; it stays on every workspace");
            QueueChanged();
            QueueWindowsChanged();
            ScheduleArrange();
        }

        // ---- Parked columns survive a crash --------------------------------------------------

        // Parked windows are recorded through Core's ParkedWindows (wm-parked.json, with where to bring
        // each one back), so every rescue path (the next start, --show-all-windows, a crash, exit)
        // brings them back if Vaela ended without doing it itself. Returns whether the record was
        // written.
        bool SaveParked() { return SaveParked(null); }

        // The same, also recording `parking` (columns about to be parked). False when the file could
        // not be written, or a window of `parking` could not be recorded.
        bool SaveParked(ICollection<WmWindow> parking)
        {
            try
            {
                var list = new List<ParkedWindows.Record>();
                var monitors = Monitors.All;
                var rects = monitors.Select(m => m.Bounds).ToList();
                bool complete = true;
                foreach (var w in windows.Values)
                {
                    bool joining = parking != null && parking.Contains(w);
                    if (!w.Parked && !joining) continue;
                    var home = monitors.FirstOrDefault(m => m.Id == w.Home) ?? Monitors.Primary;
                    if (home == null) { if (joining) complete = false; continue; }
                    var r = WmLayout.Rescue(w.FloatRect, w.Applied ?? WindowUtil.Bounds(w.Hwnd), home.WorkArea, rects);
                    list.Add(new ParkedWindows.Record { Hwnd = w.Hwnd.ToInt64(), Pid = w.Pid, Class = w.Class, X = r.Left, Y = r.Top, W = r.Width, H = r.Height });
                }
                return ParkedWindows.TrySave(list) && complete;
            }
            catch (Exception e) { LogError("recording parked windows", e); return false; }
        }

        static void DeleteParkedFile() { ParkedWindows.Clear(); }

        // At start: windows an earlier run left parked off the desktop come back on screen.
        static void RescueParkedFromFile() { ParkedWindows.RestoreAll(); }

        // Also at start, once the windows are tracked: a window still listed in wm-parked.json after
        // that rescue (its app was hung, say) and still off every monitor is parked in this run, so
        // this run brings it back (Float, an uncovered monitor, exit...) and keeps its record until
        // then, instead of overwriting the record with its own.
        void AdoptParked()
        {
            var left = ParkedWindows.Load();
            if (left.Count == 0) return;
            var monitors = Monitors.All;
            int adopted = 0;
            foreach (var r in left)
            {
                WmWindow w;
                var h = new IntPtr(r.Hwnd);
                if (h == IntPtr.Zero || !windows.TryGetValue(h, out w) || w.Parked) continue;
                if (w.Pid != r.Pid || w.Class != (r.Class ?? "")) continue;
                // Only a window proven to be the one recorded (its process's creation time, or the
                // boot for an older record): Core keeps an unproven record without moving its
                // window, and so does this run.
                if (!ParkedWindows.IsSameWindow(r)) continue;
                bool off = Native.IsIconic(h) ? WmNative.RestoreRectOffscreen(h, monitors)
                                              : !monitors.Any(m => m.Bounds.Intersects(WindowUtil.Bounds(h)));
                if (!off) continue;
                w.Parked = true;
                if (!w.FloatRect.HasValue && r.W > 0 && r.H > 0) w.FloatRect = RECT.FromXYWH(r.X, r.Y, r.W, r.H);
                adopted++;
            }
            if (adopted == 0) return;
            Log.Info("Wm: took over " + adopted + " window(s) an earlier run left parked off the desktop");
            SaveParked();
        }

        // Every parked column back on screen (pause, another tiler, exit, crash). A minimized one gets
        // where it comes back moved instead. A window that could not be moved (Windows refused, or a
        // minimized window of a hung app) stays parked, and so recorded, for the next rescue (exit,
        // the next start, --show-all-windows).
        void UnparkAll()
        {
            var monitors = Monitors.All;
            var rects = monitors.Select(m => m.Bounds).ToList();
            bool any = false;
            foreach (var w in windows.Values)
            {
                if (!w.Parked) continue;
                any = true;
                var h = w.Hwnd;
                if (!Native.IsWindow(h)) { w.Parked = false; continue; }
                var home = monitors.FirstOrDefault(m => m.Id == w.Home) ?? Monitors.Primary;
                if (home == null) continue;
                var target = WmLayout.Rescue(w.FloatRect, w.Applied ?? WindowUtil.Bounds(h), home.WorkArea, rects);
                if (Native.IsIconic(h)) { UnparkMinimized(w, target, home, rects); continue; }
                w.ExpectMoveUntil = DateTime.UtcNow.AddMilliseconds(700);
                if (!WindowUtil.SetBounds(h, target, true)) continue;
                w.Parked = false;
                w.Applied = null;
                w.Settled = null;
            }
            if (any) SaveParked();
        }

        // ---- Actions ---------------------------------------------------------------------------

        static readonly HashSet<string> ActionIds = new HashSet<string> {
            "previous", "next", "send-next", "send-previous", "cycle-layout", "focus-next", "focus-previous",
            "column-left", "column-right", "widen", "narrow", "taller", "shorter", "close", "minimize", "maximize" };

        // Plus "workspace-N" and "send-to-workspace-N" (Win+F1-F9, Win+Shift+F1-F9 by default).
        public static bool IsAction(string action)
        {
            return action != null && (ActionIds.Contains(action) || Catalog.SwitchToWorkspaceNumber(action) > 0 || Catalog.SendToWorkspaceNumber(action) > 0);
        }

        public bool Run(string action, IntPtr target)
        {
            if (!IsAction(action)) return false;
            if (!started) return true;
            try { RunAction(action, target); }
            catch (Exception e) { LogError("action " + action, e); }
            return true;
        }

        void RunAction(string action, IntPtr target)
        {
            int count = Config.Current.Workspaces.Count;
            switch (action)
            {
                case "previous": SwitchTo(WmLayout.Wrap(Current - 1, count)); break;
                case "next": SwitchTo(WmLayout.Wrap(Current + 1, count)); break;
                case "send-next":
                case "send-previous":
                    {
                        // The window stays behind on its new workspace; Vaela does not follow it.
                        var h = ResolveHandle(target);
                        if (h != IntPtr.Zero) SendToWorkspace(h, WmLayout.Wrap(Current + (action == "send-next" ? 1 : -1), count));
                        break;
                    }
                case "cycle-layout": SetLayout(Current, Layouts.Next(GetLayout(Current))); break;
                case "focus-next": FocusStep(ResolveTarget(target), 1); break;
                case "focus-previous": FocusStep(ResolveTarget(target), -1); break;
                case "column-left": ColumnMove(ResolveTarget(target), -1); break;
                case "column-right": ColumnMove(ResolveTarget(target), 1); break;
                case "widen": ResizeAction(ResolveTarget(target), true, 1); break;
                case "narrow": ResizeAction(ResolveTarget(target), true, -1); break;
                case "taller": ResizeAction(ResolveTarget(target), false, 1); break;
                case "shorter": ResizeAction(ResolveTarget(target), false, -1); break;
                case "close":
                case "minimize":
                case "maximize":
                    {
                        var h = ResolveHandle(target);
                        if (h == IntPtr.Zero) break;
                        if (action == "close") WindowUtil.Close(h);
                        else if (action == "minimize") WindowUtil.Minimize(h);
                        else WindowUtil.ToggleMaximize(h);
                        break;
                    }
                default:
                    {
                        int to = Catalog.SwitchToWorkspaceNumber(action);
                        int send = Catalog.SendToWorkspaceNumber(action);
                        int n = Math.Max(to, send);
                        if (n == 0) break;
                        if (n > count)
                        {
                            Log.Info("Wm: there is no workspace " + n + " (" + count + " exist)");
                            break;
                        }
                        if (to > 0) { SwitchTo(n - 1); break; }
                        // As with send-next: the window goes, Vaela stays on this workspace.
                        var h = ResolveHandle(target);
                        if (h != IntPtr.Zero) SendToWorkspace(h, n - 1);
                        break;
                    }
            }
        }

        // The window an action is for: the one under the gesture, else the active application
        // window, else the last one that was (Vaela's own windows never count).
        IntPtr ResolveHandle(IntPtr target)
        {
            var h = target;
            if (h == IntPtr.Zero)
            {
                var fg = Native.GetForegroundWindow();
                if (fg != IntPtr.Zero && !WindowUtil.IsOwnProcess(fg) && (windows.ContainsKey(fg) || WindowUtil.IsAppWindow(fg))) h = fg;
                else if (lastActive != IntPtr.Zero && Native.IsWindow(lastActive) && Native.IsWindowVisible(lastActive) && !HiddenWindows.IsHidden(lastActive)) h = lastActive;
                else return IntPtr.Zero;
            }
            var root = Native.GetAncestor(h, Native.GA_ROOT);
            if (root == IntPtr.Zero) root = h;
            if (!Native.IsWindow(root) || WindowUtil.IsOwnProcess(root) || WindowUtil.IsShellClass(WindowUtil.ClassName(root))) return IntPtr.Zero;
            return root;
        }

        WmWindow ResolveTarget(IntPtr target)
        {
            var h = ResolveHandle(target);
            return h == IntPtr.Zero ? null : MainOf(TrackedRoot(h));
        }

        // A dialog's main window (what layout actions and sending act on).
        WmWindow MainOf(WmWindow w)
        {
            if (w == null || !IsTransientWindow(w.Hwnd)) return w;
            var owner = Native.GetAncestor(w.Hwnd, Native.GA_ROOTOWNER);
            WmWindow o;
            return owner != IntPtr.Zero && windows.TryGetValue(owner, out o) ? o : w;
        }

        // Tracked windows owned (directly or not) by h: its dialogs and palettes.
        List<IntPtr> OwnedMembers(IntPtr h)
        {
            var result = new List<IntPtr>();
            foreach (var x in windows.Keys)
            {
                if (x == h) continue;
                var o = Native.GetWindow(x, Native.GW_OWNER);
                for (int i = 0; i < 8 && o != IntPtr.Zero; i++)
                {
                    if (o == h) { result.Add(x); break; }
                    o = Native.GetWindow(o, Native.GW_OWNER);
                }
            }
            return result;
        }

        // focus-next / focus-previous: the next window on the target's monitor, in layout order (the
        // strip stops at its ends) or, untiled, from left to right (wrapping).
        void FocusStep(WmWindow w, int delta)
        {
            var mode = CurrentMode();
            MonitorInfo mon = w == null ? Monitors.HomeMonitor() : mode == LayoutMode.Float ? Monitors.FromWindow(w.Hwnd) : HomeOf(w);
            if (mon == null) return;
            bool tiled = mode != LayoutMode.Float && Monitors.Covers(mon);
            List<WmWindow> list;
            if (tiled) list = TiledList(mon);
            else
            {
                if (w != null) mon = Monitors.FromWindow(w.Hwnd);
                var found = new List<WmWindow>();
                var rects = new List<RECT>();
                foreach (var h in model.WindowsOf(model.CurrentId, true))
                {
                    WmWindow x;
                    if (!windows.TryGetValue(h, out x) || !Usable(h) || !Native.IsWindowVisible(h) || HiddenWindows.IsHidden(h) || IsTransientWindow(h)) continue;
                    var m = Monitors.FromWindow(h);
                    if (m == null || m.Id != mon.Id) continue;
                    found.Add(x);
                    rects.Add(WindowUtil.Bounds(h));
                }
                list = WmLayout.SpatialOrder(rects).Select(i => found[i]).ToList();
            }
            if (list.Count == 0) return;
            int index = w != null ? list.IndexOf(w) : -1;
            var key = Key(model.CurrentId, mon.Id);
            if (index < 0 && tiled)
            {
                // From outside the layout, step from the strip's focused column.
                IntPtr f;
                if (focused.TryGetValue(key, out f)) index = list.FindIndex(x => x.Hwnd == f);
            }
            int next = WmLayout.Step(list.Count, index, delta, tiled && mode == LayoutMode.Scrollable);
            if (next < 0 || next == index) return;
            var t = list[next];
            if (tiled) { focused[key] = t.Hwnd; ScheduleArrange(); }
            lastActive = t.Hwnd;
            model.Touch(t.Hwnd);
            WindowUtil.Activate(t.Hwnd);
        }

        // column-left / column-right (Scrollable): the column swaps places with its neighbour.
        void ColumnMove(WmWindow w, int delta)
        {
            if (w == null || CurrentMode() != LayoutMode.Scrollable) return;
            var mon = HomeOf(w);
            if (mon == null || !Monitors.Covers(mon)) return;
            var list = TiledList(mon);
            int j = WmLayout.Neighbour(list.Count, list.IndexOf(w), delta);
            if (j < 0) return;
            model.Swap(w.Hwnd, list[j].Hwnd);
            focused[Key(model.CurrentId, mon.Id)] = w.Hwnd;
            ScheduleArrange();
            QueueChanged();
        }

        // widen / narrow (80 px steps, at least 120) and taller / shorter (60 px steps, at least 100).
        void ResizeAction(WmWindow w, bool horizontal, int direction)
        {
            if (w == null) return;
            var h = w.Hwnd;
            var mode = CurrentMode();
            var mon = HomeOf(w);
            if (mon == null) return;
            double scale = ScaleOf(mon);
            double step = horizontal ? WmLayout.WidthStepDip : WmLayout.HeightStepDip;
            double min = horizontal ? WmLayout.MinColumnDip : WmLayout.MinRowDip;
            var list = mode != LayoutMode.Float && Monitors.Covers(mon) ? TiledList(mon) : new List<WmWindow>();
            int index = list.IndexOf(w);
            if (index < 0)
            {
                // Float, a monitor Vaela does not cover, or a window that is not tiled: the window
                // itself grows or shrinks inside its monitor's work area.
                if (w.Elevated || HiddenWindows.IsHidden(h) || Native.IsIconic(h) || !WindowUtil.IsResizable(h)) return;
                if (Native.IsZoomed(h))
                {
                    Native.ShowWindowAsync(h, Native.SW_SHOWNOACTIVATE);
                    After(150, delegate { ResizeFloating(w, horizontal, direction); });
                    return;
                }
                ResizeFloating(w, horizontal, direction);
                return;
            }
            if (mode == LayoutMode.Scrollable)
            {
                if (!horizontal) return; // columns are always full height
                double areaDip = mon.WorkArea.Width / scale;
                if (w.ScrollWidthDip <= 0) w.ScrollWidthDip = WmLayout.StoredWidthDip(StoredShare(w), areaDip);
                w.ScrollWidthDip = WmLayout.ClampColumnDip(WmLayout.Grow(w.ScrollWidthDip, step, min, 1, direction), areaDip);
                SaveWidth(w);
            }
            else
            {
                var key = Key(model.CurrentId, mon.Id);
                double gap = GapOf(mon);
                var tile = WmLayout.Grid(mon.WorkArea, list.Count, gap, TracksFor(key))[index];
                double size = WmLayout.Grow(horizontal ? tile.Width : tile.Height, step, min, scale, direction);
                WmLayout.GridResize(TracksFor(key), mon.WorkArea, gap, list.Count, index,
                    horizontal ? size : double.NaN, horizontal ? double.NaN : size, scale);
            }
            ScheduleArrange();
        }

        void ResizeFloating(WmWindow w, bool horizontal, int direction)
        {
            var h = w.Hwnd;
            if (!Native.IsWindow(h) || Native.IsIconic(h) || Native.IsZoomed(h)) return;
            var mon = Monitors.FromWindow(h);
            if (mon == null) return;
            double scale = ScaleOf(mon);
            var b = WindowUtil.Bounds(h);
            double width = b.Width, height = b.Height;
            if (horizontal) width = WmLayout.Grow(width, WmLayout.WidthStepDip, WmLayout.MinColumnDip, scale, direction);
            else height = WmLayout.Grow(height, WmLayout.HeightStepDip, WmLayout.MinRowDip, scale, direction);
            var target = WmLayout.FitInside(b, width, height, mon.WorkArea, GapOf(mon));
            w.ExpectMoveUntil = DateTime.UtcNow.AddMilliseconds(700);
            WindowUtil.SetBounds(h, target, true);
        }
    }
}
