// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Vaela.Input
{
    // Windows' own keys (the conflict table). No test here reaches RegisterHotKey.
    static class InputConflictTests
    {
        [VaelaTest]
        public static void WindowsKeysAreReserved()
        {
            Check.Equal("Windows: Lock the PC (always handled by Windows)", InputConflicts.Reserved("Win+L"), "Win+L");
            Check.Equal("Windows: Show the desktop", InputConflicts.Reserved("meta+d"), "any spelling");
            Check.Equal("Windows: Magnifier: zoom in", InputConflicts.Reserved("Win++"), "Win++");
            Check.Equal("Windows: Previous virtual desktop", InputConflicts.Reserved("Ctrl+Win+Left"), "modifier order");
            Check.Equal("Windows: Open taskbar app 5", InputConflicts.Reserved("Win+5"), "taskbar numbers");
            Check.Equal("Windows: Task Manager", InputConflicts.Reserved("Ctrl+Shift+Escape"), "Task Manager");
            Check.That(InputConflicts.Reserved("Win+Ctrl+S") == null, "Vaela Settings' default is free (Speech Recognition is gone)");
            Check.That(InputConflicts.Reserved("F2") == null, "F2");
            Check.That(InputConflicts.Reserved("Win+Shift+L") == null, "Win+Shift+L");
            Check.That(InputConflicts.Reserved("") == null, "empty");
            Check.That(InputConflicts.Reserved(null) == null, "null");
            Check.That(InputConflicts.Reserved("Win+Bogus") == null, "invalid");
        }

        [VaelaTest]
        public static void ReservedTableIsCanonical()
        {
            int n = 0;
            foreach (var c in InputConflicts.ReservedCombos)
            {
                Check.Equal(c, KeyCombo.Normalize(c), "canonical " + c);
                n++;
            }
            Check.That(n > 100, "the table is filled: " + n);
        }

        [VaelaTest]
        public static void VaelaDefaultsAgainstWindows()
        {
            // Layout keys take over Windows' Snap, virtual desktop and Magnifier keys in their
            // layouts on purpose (Settings does not check them, like upstream's conflict()). Of the
            // global shortcuts only Win+Ctrl+Space overlaps (Windows' previous input language).
            // Windows has no shortcuts on the mouse's side buttons (apps use them for back and forward).
            foreach (var s in Catalog.Shortcuts)
            {
                var r = InputConflicts.Reserved(s.DefaultKeys);
                if (KeyCombo.Parse(s.DefaultKeys).IsMouseButton) Check.That(r == null, s.Id + " is on a mouse button: " + r);
                else if (s.IsLayoutKey) Check.That(r != null, s.Id + " takes over a Windows key: " + s.DefaultKeys);
                else if (s.DefaultKeys == "Win+Ctrl+Space") Check.Equal("Windows: Switch to the previous input language", r, "input language");
                else Check.That(r == null, s.Id + " is free: " + r);
            }
        }

        [VaelaTest]
        public static void ExternalChecksTheTableFirst()
        {
            Check.Equal("Windows: Open File Explorer", InputConflicts.External("Win+E"), "reserved");
            Check.Equal("Windows: Lock the PC (always handled by Windows)", InputConflicts.External("Meta+L"), "any spelling");
            Check.That(InputConflicts.External("") == null, "empty");
            Check.That(InputConflicts.External(null) == null, "null");
            Check.That(InputConflicts.External("none") == null, "none");
            Check.That(InputConflicts.External("Win+Bogus") == null, "invalid");
            Check.That(InputConflicts.External("F12") == null, "F12 belongs to debuggers and is never probed");
            Check.That(InputConflicts.External("MouseBack") == null, "a mouse button is never probed");
            Check.That(InputConflicts.External("Win+Shift+MouseForward") == null, "nor one with modifiers");
        }
    }

    // The hook thread's copy of the settings.
    static class InputSnapshotTests
    {
        [VaelaTest]
        public static void SnapshotDefaults()
        {
            var s = InputSnapshot.FromConfig();
            var d = InputSnapshot.Defaults();
            Check.That(s.Gestures && d.Gestures, "gestures on");
            Check.That(!s.Trail && !d.Trail, "trail off");
            Check.That(s.ExplorerKeepsF2, "F2 renames in File Explorer");
            Check.That(!s.Paused, "not paused");
            Check.Equal(28, s.Threshold, "threshold");
            Check.Equal(500, s.Delay, "hold delay");
            Check.Equal("UnrealEditor", s.ViewportApps, "viewport apps");
            Check.Equal("", s.RightButtonApps, "apps that keep the right button");
            Check.Equal(LayoutMode.Float, s.Layout, "the layout NullWm reports");
            foreach (var st in Catalog.Strokes)
                Check.Equal(d.BindingFor(st.Stroke), s.BindingFor(st.Stroke), "stroke " + st.Stroke);
            Check.Equal(Catalog.Shortcuts.Length, s.Shortcuts.Length, "every shortcut");
            Check.Equal(Catalog.Shortcuts.Length, d.Shortcuts.Length, "every shortcut (defaults)");
            Check.Equal(Monitors.Covered.Count, s.Covered.Length, "covered monitors");
            Check.Equal(s.Covered.Length, s.CoveredHandles.Length, "a handle for each");
        }

        [VaelaTest]
        public static void SnapshotCopiesTheSettings()
        {
            Config.Update(c =>
            {
                c.Gestures = false; c.ShowGestureTrail = true; c.ExplorerKeepsF2 = false;
                c.Threshold = 40; c.RadialDelay = 800;
                c.RightButtonApps = "blender, krita.exe"; c.ViewportApps = "";
                c.Bindings["L"] = ""; c.Bindings["R"] = "minimize"; c.Bindings["RL"] = "close";
                c.Shortcuts["Quick Commands"] = "Ctrl+Space"; c.Shortcuts["Vaela Settings"] = "none";
            }, "*");
            var s = InputSnapshot.FromConfig();
            Check.That(!s.Gestures, "gestures");
            Check.That(s.Trail, "trail");
            Check.That(!s.ExplorerKeepsF2, "F2");
            Check.Equal(40, s.Threshold, "threshold");
            Check.Equal(800, s.Delay, "delay");
            Check.Equal("blender, krita.exe", s.RightButtonApps, "right-button apps");
            Check.Equal("", s.ViewportApps, "viewport apps");
            Check.Equal("", s.BindingFor("L"), "Disabled");
            Check.Equal("minimize", s.BindingFor("R"), "changed");
            Check.Equal("close", s.BindingFor("RL"), "a stroke outside the list, from the file");
            Check.Equal("maximize", s.BindingFor("U"), "default");
            Check.Equal("", s.BindingFor("LRLR"), "unbound");
            Check.Equal("", s.BindingFor(null), "no stroke");
            var qc = s.Shortcuts.FirstOrDefault(x => x.Def.Id == "Quick Commands");
            Check.That(qc != null, "Quick Commands");
            Check.Equal("Ctrl+Space", qc.Combo.ToString(), "its keys");
            Check.That(!s.Shortcuts.Any(x => x.Def.Id == "Vaela Settings"), "a removed shortcut is left out");
            Check.Equal(Catalog.Shortcuts.Length - 1, s.Shortcuts.Length, "the rest");

            // Published copies never change.
            Config.Update(c => { c.Bindings["R"] = "close"; c.Threshold = 90; }, "*");
            Check.Equal("minimize", s.BindingFor("R"), "the snapshot keeps its binding");
            Check.Equal(40, s.Threshold, "and its threshold");
            Check.Equal("close", InputSnapshot.FromConfig().BindingFor("R"), "a new snapshot has the change");
        }

        [VaelaTest]
        public static void SnapshotFollowsPause()
        {
            try
            {
                Services.Paused = true;
                Check.That(InputSnapshot.FromConfig().Paused, "paused");
            }
            finally { Services.Paused = false; }
            Check.That(!InputSnapshot.FromConfig().Paused, "running");
        }

        [VaelaTest]
        public static void SnapshotCoverage()
        {
            var s = new InputSnapshot();
            s.Covered = new[] { new RECT(0, 0, 1920, 1080) };
            s.CoveredHandles = new[] { new IntPtr(7) };
            Check.That(s.CoversPoint(0, 0), "top left");
            Check.That(s.CoversPoint(1919, 1079), "bottom right");
            Check.That(!s.CoversPoint(1920, 500), "the right edge is the next monitor's");
            Check.That(!s.CoversPoint(-5, 10), "a monitor on the left");
            Check.That(s.CoversMonitor(new IntPtr(7), new RECT()), "by handle");
            Check.That(s.CoversMonitor(new IntPtr(9), new RECT(0, 0, 1920, 1080)), "by bounds (handles change with display changes)");
            Check.That(!s.CoversMonitor(new IntPtr(9), new RECT(1920, 0, 3840, 1080)), "another monitor");
            Check.That(!s.CoversMonitor(IntPtr.Zero, new RECT(5, 5, 6, 6)), "nothing");
            var none = new InputSnapshot();
            Check.That(!none.CoversPoint(0, 0), "no monitors covered");
            Check.That(!none.CoversMonitor(IntPtr.Zero, new RECT()), "a zero handle matches nothing");
        }

        [VaelaTest]
        public static void ClampLimits()
        {
            Check.Equal(12, InputSnapshot.Clamp(3, 12, 120), "low");
            Check.Equal(120, InputSnapshot.Clamp(500, 12, 120), "high");
            Check.Equal(28, InputSnapshot.Clamp(28, 12, 120), "inside");
        }
    }

    // The trail buffer, the recording hand-over and the elevation check.
    static class InputPlumbingTests
    {
        [VaelaTest]
        public static void TrailBufferGenerations()
        {
            var b = new InputTrailBuffer();
            int g1 = b.Begin(10, 10);
            b.Add(10, 10);   // the same point again
            b.Add(20, 10);
            b.Add(30, 15);
            var pts = new List<POINT>();
            Check.Equal(3, b.CopySince(g1, 0, pts), "three points");
            Check.Equal(3, pts.Count, "copied");
            pts.Clear();
            b.Add(40, 20);
            Check.Equal(4, b.CopySince(g1, 3, pts), "four now");
            Check.Equal(1, pts.Count, "only the new one copied");
            Check.Equal(40, pts[0].X, "x");
            int g2 = b.Begin(0, 0);
            Check.That(g2 != g1, "a new stroke");
            Check.Equal(-1, b.CopySince(g1, 0, pts), "the old stroke is gone");
            Check.Equal(g2, b.Generation, "current generation");
            pts.Clear();
            Check.Equal(1, b.CopySince(g2, 0, pts), "the new stroke starts with its first point");
        }

        [VaelaTest]
        public static void TrailBufferIsBounded()
        {
            var b = new InputTrailBuffer();
            int g = b.Begin(0, 0);
            for (int i = 1; i < InputTrailBuffer.MaxPoints * 2; i++) b.Add(i, 0);
            var pts = new List<POINT>();
            Check.Equal(InputTrailBuffer.MaxPoints, b.CopySince(g, 0, pts), "capped");
            var fresh = new InputTrailBuffer();
            fresh.Add(5, 5);
            Check.Equal(0, fresh.CopySince(fresh.Generation, 0, new List<POINT>()), "no points before a stroke begins");
        }

        [VaelaTest]
        public static void RecorderCallsDoneOnce()
        {
            var r = new InputRecorder();
            var got = new List<string>();
            r.Begin(t => got.Add(t ?? "<null>"));
            Check.That(r.IsRecording, "recording");
            var rec = r.Current;
            Check.That(r.Finish(rec, "Win+K"), "finished");
            Check.That(!r.IsRecording, "done");
            Check.That(!r.Finish(rec, "Win+J"), "only once");
            r.Cancel();
            Check.Equal("Win+K", string.Join(",", got.ToArray()), "one call");
        }

        [VaelaTest]
        public static void RecorderCancelAndReplace()
        {
            var r = new InputRecorder();
            var got = new List<string>();
            r.Begin(t => got.Add("a:" + (t ?? "null")));
            var a = r.Current;
            r.Begin(t => got.Add("b:" + (t ?? "null")));   // a new recording ends the one before it
            Check.That(!r.Finish(a, "F5"), "the old recording's keys arrive too late");
            var b = r.Current;
            Check.That(b != a, "the new recording");
            r.Cancel();
            Check.That(!r.Finish(b, "F6"), "cancelled");
            r.Cancel();
            Check.That(!r.Finish(null, "F7"), "no recording");
            Check.Equal("a:null,b:null", string.Join(",", got.ToArray()), "each ended once, with null");
            r.Begin(null);
            r.Cancel();   // a null callback is harmless
        }

        [VaelaTest]
        public static void RecordingWithoutHooksEndsAtOnce()
        {
            // Hooks not started (constructing them installs nothing).
            var hooks = new InputHooks(new InputTrailBuffer(), delegate { }, delegate { });
            string got = "unset";
            hooks.BeginRecording(t => got = t);
            Check.That(got == null, "done(null) straight away, got " + (got ?? "null"));
            Check.That(!hooks.IsRecording, "not recording");
            Check.That(!hooks.Running, "no hooks");
            Check.That(!hooks.GestureActive, "no gesture without hooks");
            hooks.PostReset();   // harmless without the thread
            hooks.Stop();
        }

        [VaelaTest]
        public static void ElevationOfOwnAndOtherProcesses()
        {
            var e = new InputElevation();
            Check.That(!e.IsHigher((uint)Process.GetCurrentProcess().Id), "Vaela itself");
            Check.That(!e.IsHigher(0), "no process");
            Check.That(!e.IsHigher(0xFFFFFFF0), "a process that does not exist");
            Check.That(e.IsHigher(4), "the System process is out of reach");
            Check.That(!e.IsHigher((uint)Process.GetCurrentProcess().Id), "cached");
        }

        [VaelaTest]
        public static void ElevationCacheFollowsTheProcessNotItsId()
        {
            // Windows hands an ended process's id to a new one: an answer cached for the old
            // process must not stick to the new one. Remember plants the answer of an elevated
            // process that had Vaela's own id before.
            uint own = (uint)Process.GetCurrentProcess().Id;
            long created = InputElevation.CreationTime(own);
            Check.That(created != 0, "Windows says when Vaela started");
            var e = new InputElevation();
            e.Remember(own, created - 1, true);
            Check.That(!e.IsHigher(own), "the answer cached for an earlier process with this id is not used");
            e.Remember(own, created, true);
            Check.That(e.IsHigher(own), "an answer cached for this very process is");
            int n = e.CachedCount;
            Check.That(!e.IsHigher(0xFFFFFFF0), "a process that does not exist");
            Check.Equal(n, e.CachedCount, "is not cached: the id may be in use by the next call");
        }
    }
}
