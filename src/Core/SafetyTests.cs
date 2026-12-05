// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Vaela
{
    // Self-tests for Core's safety paths: the commands a second Vaela.exe sends, the rescue records
    // (hidden.json, wm-parked.json), Activate's choices, the process path cache and the settings
    // file. The only window involved is a message-only window of this process, which never shows.
    static class CoreSafetyTests
    {
        // A window of this process that can never appear on screen (its parent is the message-only
        // window), for the paths that need a real handle. WS_VISIBLE in its style shows whether a
        // hide or show reached it.
        static HwndSource TestWindow()
        {
            var p = new HwndSourceParameters("Vaela.SelfTest.Window") { ParentWindow = Native.HWND_MESSAGE, WindowStyle = unchecked((int)Native.WS_VISIBLE) };
            return new HwndSource(p);
        }

        // The same, with its rectangle off every monitor (where a parked column is).
        static HwndSource TestWindowOffScreen()
        {
            var p = new HwndSourceParameters("Vaela.SelfTest.Window", 300, 200)
            {
                ParentWindow = Native.HWND_MESSAGE, WindowStyle = unchecked((int)Native.WS_VISIBLE), PositionX = -30000, PositionY = -30000
            };
            return new HwndSource(p);
        }

        static bool StyleVisible(IntPtr h) { return (Native.Style(h) & Native.WS_VISIBLE) != 0; }

        // Lets this thread process what was posted to it (asynchronous show/hide requests).
        static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                new DispatcherOperationCallback(f => { ((DispatcherFrame)f).Continue = false; return null; }), frame);
            Dispatcher.PushFrame(frame);
        }

        static string StampHoursAgo(int hours)
        {
            return WindowIdentity.Stamp(DateTime.UtcNow - TimeSpan.FromMilliseconds(Native.GetTickCount64()) - TimeSpan.FromHours(hours));
        }

        // ---- Commands from a second Vaela.exe --------------------------------------------------

        // Older senders count the terminating NUL; it must not turn "exit" into an unknown command.
        // A message without Vaela's dwData is no command at all.
        [VaelaTest]
        public static void IpcCommandsDecode()
        {
            foreach (var c in new[] { "exit", "show-all-windows", "commands", "radial", "settings" })
            {
                foreach (int extra in new[] { 1, 0 })
                {
                    var data = Marshal.StringToHGlobalUni(c);   // c and its NUL
                    try { Check.Equal(c, Ipc.Decode(data, (c.Length + extra) * 2), c + (extra == 1 ? " with its NUL" : " without a NUL")); }
                    finally { Marshal.FreeHGlobal(data); }
                }
            }
            Check.Equal("exit", Ipc.Normalize(" EXIT\0garbage"), "cut at the NUL, trimmed, lower case");
            Check.Equal<string>(null, Ipc.Normalize("\0exit"), "nothing before the NUL");
            Check.Equal<string>(null, Ipc.Decode(IntPtr.Zero, 10), "no buffer");
            var one = Marshal.StringToHGlobalUni("x");
            try { Check.Equal<string>(null, Ipc.Decode(one, 1), "less than one character"); }
            finally { Marshal.FreeHGlobal(one); }

            // Only messages carrying Vaela's dwData are commands (the window takes messages from less
            // privileged processes too).
            var exit = Marshal.StringToHGlobalUni("exit");
            try
            {
                Check.Equal("exit", Ipc.Accept(Ipc.Magic, exit, 8), "Vaela's command");
                Check.Equal<string>(null, Ipc.Accept(IntPtr.Zero, exit, 8), "no dwData: refused");
                Check.Equal<string>(null, Ipc.Accept(new IntPtr(1), exit, 8), "another dwData: refused");
                Check.Equal<string>(null, Ipc.Accept(Ipc.Magic, IntPtr.Zero, 8), "no text: refused");
            }
            finally { Marshal.FreeHGlobal(exit); }
        }

        // ---- Rescue records ----------------------------------------------------------------------

        [VaelaTest]
        public static void RescueRecordIdentity()
        {
            var now = WindowIdentity.BootStamp();
            Check.Equal(RecordMatch.Same, WindowIdentity.Judge(true, 40, "Notepad", 1000, 40, "Notepad", 1000, "2026-12-05T08:00", "2026-12-05T15:03"),
                        "the process creation time decides, whatever the clock did");
            Check.Equal(RecordMatch.Stale, WindowIdentity.Judge(true, 40, "Notepad", 2000, 40, "Notepad", 1000, now, now), "another process with that id");
            Check.Equal(RecordMatch.Stale, WindowIdentity.Judge(false, 0, "", 0, 40, "Notepad", 1000, now, now), "window gone");
            Check.Equal(RecordMatch.Stale, WindowIdentity.Judge(true, 44, "Notepad", 1000, 40, "Notepad", 1000, now, now), "another process's window");
            Check.Equal(RecordMatch.Stale, WindowIdentity.Judge(true, 40, "Other", 1000, 40, "Notepad", 1000, now, now), "another class");
            // Without a creation time (an older file, a process Vaela could not open): the boot stamp.
            Check.Equal(RecordMatch.Same, WindowIdentity.Judge(true, 40, "Notepad", 1000, 40, "Notepad", 0, "2026-12-05T08:00", "2026-12-05T08:01"), "same boot");
            Check.Equal(RecordMatch.Unsure, WindowIdentity.Judge(true, 40, "Notepad", 1000, 40, "Notepad", 0, "2026-12-05T08:00", "2026-12-05T15:03"),
                        "a stamp 7 h off is kept, never dropped");
            Check.Equal(RecordMatch.Same, WindowIdentity.Judge(true, 40, "Notepad", 0, 40, "Notepad", 1000, "2026-12-05T08:00", "2026-12-05T08:00"),
                        "process not readable now: the stamp decides");
            Check.Equal(RecordMatch.Same, WindowIdentity.Judge(true, 40, "Notepad", 1000, 40, "Notepad", 0, "garbage", now), "an unreadable stamp leaves it to the handle, id and class");
            Check.Equal(RecordMatch.Same, WindowIdentity.Judge(true, 40, "Notepad", 1000, 40, "Notepad", 0, null, now), "this process's own record");
            // Stamps written by older builds in other cultures.
            Check.Equal<bool?>(true, WindowIdentity.SameBoot("2026-12-05T00.15", "2026-12-05T00:16"), "fi-FI time separator");
            Check.Equal<bool?>(true, WindowIdentity.SameBoot("2026-12-05T00h15", "2026-12-05T00:15"), "oc-FR time separator");
            Check.Equal<bool?>(false, WindowIdentity.SameBoot("2026-12-05T00:15", "2026-12-05T00:18"), "3 minutes apart");
            Check.Equal<bool?>(null, WindowIdentity.SameBoot("2026-12-05", now), "not a stamp");
            var culture = Thread.CurrentThread.CurrentCulture;
            try
            {
                foreach (var name in new[] { "fi-FI", "th-TH", "ar-SA", "en-US" })
                {
                    try { Thread.CurrentThread.CurrentCulture = new CultureInfo(name); }
                    catch (CultureNotFoundException) { continue; }
                    var stamp = WindowIdentity.BootStamp();
                    Check.That(Regex.IsMatch(stamp, "^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}$"), "invariant stamp in " + name + ": " + stamp);
                    Check.Equal<bool?>(true, WindowIdentity.SameBoot(stamp, now), "read back in " + name);
                }
            }
            finally { Thread.CurrentThread.CurrentCulture = culture; }
        }

        // A FILETIME needs all 64 bits: the JSON must not round it through a double.
        [VaelaTest]
        public static void RescueRecordsKeepCreationTime()
        {
            long big = 134096184000123457L;
            var js = new JavaScriptSerializer();
            var json = js.Serialize(new List<HiddenWindows.Record> { new HiddenWindows.Record { Hwnd = 0x1234, Pid = 8, Class = "C", Created = big } });
            Check.Equal(big, js.Deserialize<List<HiddenWindows.Record>>(json)[0].Created, "hidden.json");
            json = js.Serialize(new List<ParkedWindows.Record> { new ParkedWindows.Record { Hwnd = 0x1234, Pid = 8, Class = "C", Created = big } });
            Check.Equal(big, js.Deserialize<List<ParkedWindows.Record>>(json)[0].Created, "wm-parked.json");
            var old = js.Deserialize<List<HiddenWindows.Record>>("[{\"Hwnd\":5,\"Pid\":8,\"Class\":\"C\",\"Title\":\"\",\"Boot\":\"2026-12-05T00.15\"}]");
            Check.Equal(0L, old[0].Created, "an older record has none");
        }

        // RestoreAll shows a recorded window even when it looks visible (a hide may still be queued),
        // keeps a record it cannot prove stale, and drops the stale ones.
        [VaelaTest]
        public static void HiddenRecordsSettle()
        {
            var js = new JavaScriptSerializer();
            var w = TestWindow();
            var gone = TestWindow();
            var goneHandle = gone.Handle;
            gone.Dispose();
            try
            {
                var h = w.Handle;
                uint pid = WindowUtil.ProcessId(h);
                var cls = WindowUtil.ClassName(h);
                long created = WindowUtil.ProcessCreationTime(pid);
                Check.That(created != 0, "own creation time");
                File.WriteAllText(Paths.HiddenFile, js.Serialize(new List<HiddenWindows.Record> {
                    new HiddenWindows.Record { Hwnd = h.ToInt64(), Pid = pid, Class = cls, Title = "unsure", Boot = StampHoursAgo(7) },
                    new HiddenWindows.Record { Hwnd = goneHandle.ToInt64(), Pid = pid, Class = cls, Title = "gone", Boot = WindowIdentity.BootStamp(), Created = created },
                    new HiddenWindows.Record { Hwnd = 0, Pid = pid, Class = cls, Title = "none" } }));
                Check.Equal(0, HiddenWindows.RestoreAll(), "nothing shown");
                Check.Equal(1, HiddenWindows.Pending, "the unsure record is kept");
                Check.That(!HiddenWindows.IsHidden(h), "a kept record is not this process's hidden window");
                var onDisk = js.Deserialize<List<HiddenWindows.Record>>(File.ReadAllText(Paths.HiddenFile));
                Check.Equal(1, onDisk.Count, "only it stays on disk");
                Check.Equal("unsure", onDisk[0].Title, "the kept record");

                // Hiding and showing other windows keeps it on disk.
                HiddenWindows.ShowMany(new[] { goneHandle });
                Check.Equal(1, js.Deserialize<List<HiddenWindows.Record>>(File.ReadAllText(Paths.HiddenFile)).Count, "kept through a rewrite");

                // The same window by its process creation time: shown, even though it looks visible.
                File.WriteAllText(Paths.HiddenFile, js.Serialize(new List<HiddenWindows.Record> {
                    new HiddenWindows.Record { Hwnd = h.ToInt64(), Pid = pid, Class = cls, Title = "same", Boot = StampHoursAgo(7), Created = created } }));
                Native.ShowWindow(h, Native.SW_HIDE);
                Check.That(!StyleVisible(h), "hidden first");
                HiddenWindows.RestoreAll();
                Pump();
                Check.That(StyleVisible(h), "shown again despite a stamp 7 h off");
                Check.Equal(0, HiddenWindows.Pending, "settled");
            }
            finally
            {
                w.Dispose();
                HiddenWindows.RestoreAll();   // the window is gone now: every record is stale
            }
            Check.Equal(0, HiddenWindows.Pending, "nothing left");
        }

        // A window is never hidden unless hidden.json lists it first.
        [VaelaTest]
        public static void NothingHiddenWithoutRecord()
        {
            var w = TestWindow();
            try
            {
                var h = w.Handle;
                File.WriteAllText(Paths.HiddenFile, "[]");
                using (new FileStream(Paths.HiddenFile, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    var failed = HiddenWindows.HideMany(new[] { h });
                    Check.Equal(1, failed.Count, "refused while hidden.json cannot be written");
                    Check.That(!HiddenWindows.IsHidden(h), "not left recorded");
                    Pump();
                    Check.That(StyleVisible(h), "not hidden");
                }
                Check.Equal(0, HiddenWindows.HideMany(new[] { h }).Count, "hidden once it can be recorded");
                Check.That(HiddenWindows.IsHidden(h), "recorded");
                Pump();
                Check.That(!StyleVisible(h), "hidden");
                HiddenWindows.ShowMany(new[] { h });
                Pump();
                Check.That(StyleVisible(h), "shown again");
                Check.That(!HiddenWindows.IsHidden(h), "record gone");
            }
            finally
            {
                HiddenWindows.Forget(w.Handle);
                w.Dispose();
            }
        }

        // A window whose show could not be posted (its program's queue is full, say) keeps its record,
        // so a hide of Vaela's still queued before it cannot leave it hidden with none; a window that
        // is gone loses its record either way.
        [VaelaTest]
        public static void AShowThatCannotBePostedKeepsTheRecord()
        {
            var js = new JavaScriptSerializer();
            var w = TestWindow();
            var gone = TestWindow();
            var h = w.Handle;
            var g = gone.Handle;
            try
            {
                Check.Equal(0, HiddenWindows.HideMany(new[] { h, g }).Count, "both hidden");
                Pump();
                Check.That(!StyleVisible(h), "hidden first");
                gone.Dispose();
                var notShown = HiddenWindows.ShowMany(new[] { h, g }, x => false);
                Check.Equal(1, notShown.Count, "one show failed");
                Check.Equal(h, notShown[0], "the live window's");
                Check.That(HiddenWindows.IsHidden(h), "its record stays");
                Check.That(!HiddenWindows.IsHidden(g), "the window that is gone loses its record");
                var onDisk = js.Deserialize<List<HiddenWindows.Record>>(File.ReadAllText(Paths.HiddenFile));
                Check.That(onDisk.Any(r => r.Hwnd == h.ToInt64()), "hidden.json still lists it");
                Check.That(!onDisk.Any(r => r.Hwnd == g.ToInt64()), "but not the one that is gone");
                Check.Equal(1, HiddenWindows.ShowMany(new[] { h }, x => false).Count, "failing again");
                Check.That(HiddenWindows.IsHidden(h), "still recorded");
                HiddenWindows.ShowMany(new[] { h });
                Pump();
                Check.That(StyleVisible(h), "shown once its show can be posted");
                Check.That(!HiddenWindows.IsHidden(h), "record gone");
            }
            finally
            {
                HiddenWindows.Forget(h);
                HiddenWindows.Forget(g);
                w.Dispose();
                if (!gone.IsDisposed) gone.Dispose();
            }
        }

        // Parked-window records nothing could settle stay on disk through the window manager's own
        // saves; keepFile leaves the file as it is; Save fills in the creation time; the same window
        // off every monitor is moved back, a window already on a monitor needs nothing.
        [VaelaTest]
        public static void ParkedRecordsSettle()
        {
            var js = new JavaScriptSerializer();
            var w = TestWindowOffScreen();
            try
            {
                var h = w.Handle;
                uint pid = WindowUtil.ProcessId(h);
                var cls = WindowUtil.ClassName(h);
                var screens = Monitors.All.Select(m => m.Bounds).ToList();
                Check.That(!screens.Any(m => m.Intersects(WindowUtil.Bounds(h))), "the test window is off every monitor: " + WindowUtil.Bounds(h));
                ParkedWindows.Save(new List<ParkedWindows.Record> { new ParkedWindows.Record { Hwnd = h.ToInt64(), Pid = pid, Class = cls, X = -5000, Y = 0, W = 300, H = 200 } });
                Check.Equal(WindowUtil.ProcessCreationTime(pid), ParkedWindows.Load()[0].Created, "Save records the creation time");
                Check.That(ParkedWindows.Load()[0].Created != 0, "known");
                Check.That(ParkedWindows.IsSameWindow(ParkedWindows.Load()[0]), "the saved record names this window");
                Check.That(!ParkedWindows.IsSameWindow(new ParkedWindows.Record { Hwnd = h.ToInt64(), Pid = pid, Class = cls, Boot = StampHoursAgo(7) }),
                           "a record only the boot stamp could tell is not proven");
                Check.That(!ParkedWindows.IsSameWindow(new ParkedWindows.Record { Hwnd = h.ToInt64(), Pid = pid, Class = cls, Created = WindowUtil.ProcessCreationTime(pid) + 1 }),
                           "another process's record");
                Check.That(!ParkedWindows.IsSameWindow(null), "no record");

                File.WriteAllText(Paths.ParkedFile, js.Serialize(new List<ParkedWindows.Record> {
                    new ParkedWindows.Record { Hwnd = h.ToInt64(), Pid = pid, Class = cls, Boot = StampHoursAgo(7), X = -5000, Y = 0, W = 300, H = 200 },
                    new ParkedWindows.Record { Hwnd = 0, Pid = pid, Class = cls, Boot = WindowIdentity.BootStamp(), X = -5000, Y = 0, W = 300, H = 200 } }));
                var before = File.ReadAllText(Paths.ParkedFile);
                Check.Equal(0, ParkedWindows.RestoreAll(true), "nothing moved");
                Check.Equal(before, File.ReadAllText(Paths.ParkedFile), "keepFile leaves the file as it was");
                Check.Equal(0, ParkedWindows.RestoreAll(), "an unsure record is never acted on");
                Check.Equal(1, ParkedWindows.Pending, "but kept");
                Check.Equal(1, ParkedWindows.Load().Count, "only it stays on disk");
                ParkedWindows.Save(new List<ParkedWindows.Record>());
                Check.Equal(1, ParkedWindows.Load().Count, "kept through the window manager's save");
                ParkedWindows.Clear();
                Check.Equal(1, ParkedWindows.Load().Count, "kept through Clear");

                // Proven the same window by its process: brought back on screen.
                File.WriteAllText(Paths.ParkedFile, js.Serialize(new List<ParkedWindows.Record> {
                    new ParkedWindows.Record { Hwnd = h.ToInt64(), Pid = pid, Class = cls, Boot = StampHoursAgo(7), Created = WindowUtil.ProcessCreationTime(pid), X = -5000, Y = 0, W = 300, H = 200 } }));
                Check.Equal(1, ParkedWindows.RestoreAll(), "moved");
                Pump();
                Check.That(screens.Any(m => m.Intersects(WindowUtil.Bounds(h))), "now on a monitor: " + WindowUtil.Bounds(h));
                Check.Equal(0, ParkedWindows.Pending, "settled");
                Check.That(!File.Exists(Paths.ParkedFile), "record gone");

                // A window already on a monitor settles even an unsure record.
                File.WriteAllText(Paths.ParkedFile, before);
                Check.Equal(0, ParkedWindows.RestoreAll(), "nothing to move");
                Check.Equal(0, ParkedWindows.Pending, "settled");
            }
            finally
            {
                w.Dispose();
                ParkedWindows.RestoreAll();   // the window is gone now: stale
            }
            Check.Equal(0, ParkedWindows.Pending, "nothing left");
            Check.That(!File.Exists(Paths.ParkedFile), "file gone");
        }

        // A rescue file that exists but cannot be read (here: not valid JSON) is never replaced by
        // what RestoreAll knows without it: the records in it would be lost. This process's own
        // records are still acted on, and the failure is reported (--show-all-windows exits 1).
        [VaelaTest]
        public static void UnreadableRescueFilesAreLeftAlone()
        {
            const string broken = "{ not json";
            var js = new JavaScriptSerializer();
            var w = TestWindow();
            try
            {
                var h = w.Handle;
                Check.Equal(0, HiddenWindows.HideMany(new[] { h }).Count, "hidden");
                Pump();
                Check.That(!StyleVisible(h), "hidden first");
                File.WriteAllText(Paths.HiddenFile, broken);
                HiddenWindows.RestoreAll();
                Pump();
                Check.That(StyleVisible(h), "this process's own record is still shown");
                Check.That(HiddenWindows.LastReadFailed, "the read failure is reported");
                Check.Equal(broken, File.ReadAllText(Paths.HiddenFile), "hidden.json left as it was");
                File.WriteAllText(Paths.HiddenFile, "[]");
                HiddenWindows.RestoreAll();
                Check.That(!HiddenWindows.LastReadFailed, "read again");
                Check.Equal("[]", File.ReadAllText(Paths.HiddenFile), "rewritten once it can be read");
            }
            finally
            {
                HiddenWindows.Forget(w.Handle);
                w.Dispose();
            }

            // wm-parked.json, while a record an earlier RestoreAll kept is still waiting.
            var p = TestWindowOffScreen();
            try
            {
                var h = p.Handle;
                File.WriteAllText(Paths.ParkedFile, js.Serialize(new List<ParkedWindows.Record> {
                    new ParkedWindows.Record { Hwnd = h.ToInt64(), Pid = WindowUtil.ProcessId(h), Class = WindowUtil.ClassName(h), Boot = StampHoursAgo(7), X = -5000, Y = 0, W = 300, H = 200 } }));
                ParkedWindows.RestoreAll();
                Check.Equal(1, ParkedWindows.Pending, "an unsure record is kept");
                File.WriteAllText(Paths.ParkedFile, broken);
                ParkedWindows.RestoreAll();
                Check.That(ParkedWindows.LastReadFailed, "the read failure is reported");
                Check.Equal(broken, File.ReadAllText(Paths.ParkedFile), "wm-parked.json left as it was");
                Check.Equal(1, ParkedWindows.Pending, "the kept record is still kept");
            }
            finally
            {
                p.Dispose();
                File.WriteAllText(Paths.ParkedFile, "[]");
                ParkedWindows.RestoreAll();   // the window is gone now: stale
            }
            Check.That(!ParkedWindows.LastReadFailed, "read again");
            Check.Equal(0, ParkedWindows.Pending, "nothing left");
            Check.That(!File.Exists(Paths.ParkedFile), "file gone");
        }

        // A dying process (Frozen, set by the crash handler) still brings parked windows back, but
        // leaves wm-parked.json to the next start: a column recorded just before the crash may land
        // off screen after the crash handler saw it on a monitor. Nothing more is parked either: the
        // window manager's save fails, and Clear deletes nothing.
        [VaelaTest]
        public static void CrashLeavesParkedRecordsForTheNextStart()
        {
            var p = TestWindowOffScreen();
            try
            {
                var h = p.Handle;
                var screens = Monitors.All.Select(m => m.Bounds).ToList();
                Check.That(ParkedWindows.TrySave(new List<ParkedWindows.Record> {
                    new ParkedWindows.Record { Hwnd = h.ToInt64(), Pid = WindowUtil.ProcessId(h), Class = WindowUtil.ClassName(h), X = -5000, Y = 0, W = 300, H = 200 } }), "recorded");
                var before = File.ReadAllText(Paths.ParkedFile);
                ParkedWindows.Frozen = true;
                Check.Equal(1, ParkedWindows.RestoreAll(), "still brought back");
                Pump();
                Check.That(screens.Any(m => m.Intersects(WindowUtil.Bounds(h))), "now on a monitor: " + WindowUtil.Bounds(h));
                Check.Equal(before, File.ReadAllText(Paths.ParkedFile), "the record stays for the next start");
                Check.That(!ParkedWindows.TrySave(new List<ParkedWindows.Record>()), "nothing more is recorded, so nothing more is parked");
                ParkedWindows.Clear();
                Check.Equal(before, File.ReadAllText(Paths.ParkedFile), "neither save nor Clear rewrote it");
                // The next start: the window is on a monitor, so its record is settled.
                ParkedWindows.Frozen = false;
                Check.Equal(0, ParkedWindows.RestoreAll(), "nothing to move");
                Check.Equal(0, ParkedWindows.Pending, "settled");
                Check.That(!File.Exists(Paths.ParkedFile), "record gone");
            }
            finally
            {
                ParkedWindows.Frozen = false;
                p.Dispose();
                ParkedWindows.RestoreAll();   // the window is gone now: stale
            }
            Check.Equal(0, ParkedWindows.Pending, "nothing left");
            Check.That(!File.Exists(Paths.ParkedFile), "file gone");
        }

        // ---- Rescue files that cannot be read (RescueWriteBlock) ---------------------------------

        sealed class Notes : INotifier
        {
            public readonly List<string> Seen = new List<string>();
            public void Notify(string title, string text) { Seen.Add(title + ": " + text); }
        }

        // Notifications from here on go to a fresh list (nothing an earlier test left is replayed).
        static Notes ListenForNotes()
        {
            var notes = new Notes();
            Services.Notifier = null;
            Services.Notifier = notes;
            return notes;
        }

        static string[] BrokenCopies()
        {
            return Directory.GetFiles(Paths.Data, "hidden.json.broken-*").Concat(Directory.GetFiles(Paths.Data, "wm-parked.json.broken-*")).ToArray();
        }

        // After such a test: no rescue file, and neither blocked (both read again).
        static void ResetRescueFiles()
        {
            File.Delete(Paths.HiddenFile);
            File.Delete(Paths.ParkedFile);
            HiddenWindows.RestoreAll();
            ParkedWindows.RestoreAll();
        }

        // Rescue files another program held when Vaela started (a virus scan, a backup) are left as
        // they were (--show-all-windows would exit 1). The next write, once a file can be read, first
        // acts on its records as RestoreAll does (the window a killed Vaela hid is shown, the one it
        // parked comes back on a monitor; a record only a boot stamp 7 h off could tell is neither
        // shown nor moved on a guess, but kept), then goes on.
        [VaelaTest]
        public static void RescueFilesHeldAtStartAreReadAtTheNextWrite()
        {
            var js = new JavaScriptSerializer();
            var hiddenEarlier = TestWindow();
            var parkedEarlier = TestWindowOffScreen();
            var mine = TestWindow();
            var unsure = TestWindow();
            var unsureParked = TestWindowOffScreen();
            try
            {
                var h = hiddenEarlier.Handle;
                var p = parkedEarlier.Handle;
                uint pid = WindowUtil.ProcessId(h);
                long created = WindowUtil.ProcessCreationTime(pid);
                var screens = Monitors.All.Select(m => m.Bounds).ToList();
                Native.ShowWindow(h, Native.SW_HIDE);
                Native.ShowWindow(unsure.Handle, Native.SW_HIDE);
                File.WriteAllText(Paths.HiddenFile, js.Serialize(new List<HiddenWindows.Record> {
                    new HiddenWindows.Record { Hwnd = h.ToInt64(), Pid = pid, Class = WindowUtil.ClassName(h), Title = "earlier", Boot = WindowIdentity.BootStamp(), Created = created },
                    new HiddenWindows.Record { Hwnd = unsure.Handle.ToInt64(), Pid = pid, Class = WindowUtil.ClassName(unsure.Handle), Title = "unsure", Boot = StampHoursAgo(7) } }));
                File.WriteAllText(Paths.ParkedFile, js.Serialize(new List<ParkedWindows.Record> {
                    new ParkedWindows.Record { Hwnd = p.ToInt64(), Pid = pid, Class = WindowUtil.ClassName(p), Boot = WindowIdentity.BootStamp(), Created = created, X = -5000, Y = 0, W = 300, H = 200 },
                    new ParkedWindows.Record { Hwnd = unsureParked.Handle.ToInt64(), Pid = pid, Class = WindowUtil.ClassName(unsureParked.Handle), Boot = StampHoursAgo(7), X = -5000, Y = 0, W = 300, H = 200 } }));
                var hiddenText = File.ReadAllText(Paths.HiddenFile);
                var parkedText = File.ReadAllText(Paths.ParkedFile);
                using (new FileStream(Paths.HiddenFile, FileMode.Open, FileAccess.Read, FileShare.None))
                using (new FileStream(Paths.ParkedFile, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    HiddenWindows.RestoreAll();
                    ParkedWindows.RestoreAll();
                }
                Check.That(HiddenWindows.LastReadFailed && HiddenWindows.LastReadHeld, "hidden.json not read: held (worth another try at start)");
                Check.That(ParkedWindows.LastReadFailed && ParkedWindows.LastReadHeld, "wm-parked.json not read: held");
                Check.Equal(1, Program.RescueExitCode(false, HiddenWindows.LastReadFailed, ParkedWindows.LastReadFailed, HiddenWindows.Pending, ParkedWindows.Pending),
                            "--show-all-windows would exit 1");
                Pump();
                Check.That(!StyleVisible(h), "the hidden window is not acted on yet");
                Check.That(!screens.Any(m => m.Intersects(WindowUtil.Bounds(p))), "nor the parked one");
                Check.Equal(hiddenText, File.ReadAllText(Paths.HiddenFile), "hidden.json left as it was");
                Check.Equal(parkedText, File.ReadAllText(Paths.ParkedFile), "wm-parked.json left as it was");

                // Readable now: the next writes act on the records first, then go on.
                Check.Equal(0, HiddenWindows.HideMany(new[] { mine.Handle }).Count, "hidden once hidden.json could be read");
                Check.That(ParkedWindows.TrySave(new List<ParkedWindows.Record>()), "written once wm-parked.json could be read");
                Pump();
                Check.That(StyleVisible(h), "the window the earlier Vaela hid is shown");
                Check.That(!StyleVisible(mine.Handle), "this run's window is hidden");
                Check.That(screens.Any(m => m.Intersects(WindowUtil.Bounds(p))), "the parked window is back on a monitor: " + WindowUtil.Bounds(p));
                Check.That(!StyleVisible(unsure.Handle), "a window not proven to be the one recorded is never shown on a guess");
                Check.That(!screens.Any(m => m.Intersects(WindowUtil.Bounds(unsureParked.Handle))), "nor moved");
                var onDisk = js.Deserialize<List<HiddenWindows.Record>>(File.ReadAllText(Paths.HiddenFile));
                Check.Equal(2, onDisk.Count, "hidden.json now lists this run's window and the record kept");
                Check.Equal(mine.Handle.ToInt64(), onDisk[0].Hwnd, "this run's window");
                Check.Equal(unsure.Handle.ToInt64(), onDisk[1].Hwnd, "the record kept for a later try");
                var parkedOnDisk = ParkedWindows.Load();
                Check.Equal(1, parkedOnDisk.Count, "wm-parked.json keeps only the record kept");
                Check.Equal(unsureParked.Handle.ToInt64(), parkedOnDisk[0].Hwnd, "the parked record kept for a later try");
                Check.Equal(1, HiddenWindows.Pending, "one hidden-window record kept");
                Check.Equal(1, ParkedWindows.Pending, "one parked-window record kept");
            }
            finally
            {
                HiddenWindows.ShowMany(new[] { mine.Handle });
                hiddenEarlier.Dispose();
                parkedEarlier.Dispose();
                mine.Dispose();
                unsure.Dispose();
                unsureParked.Dispose();
                ResetRescueFiles();
            }
            Check.That(!HiddenWindows.LastReadFailed && !ParkedWindows.LastReadFailed, "read again");
            Check.Equal(0, HiddenWindows.Pending + ParkedWindows.Pending, "nothing left");
        }

        // While a rescue file cannot be read, nothing that needs it written happens: HideMany hides
        // nothing and hands every window back, TrySave fails, and the files stay as they were. The
        // user is told once. A write tries its quick read at most once every 2 s.
        [VaelaTest]
        public static void NothingHiddenOrParkedWhileARescueFileIsHeld()
        {
            int recheck = RescueWriteBlock.RecheckMs;
            var w = TestWindow();
            var notes = ListenForNotes();
            try
            {
                var h = w.Handle;
                var parked = new List<ParkedWindows.Record> {
                    new ParkedWindows.Record { Hwnd = h.ToInt64(), Pid = WindowUtil.ProcessId(h), Class = WindowUtil.ClassName(h), X = 0, Y = 0, W = 300, H = 200 } };
                File.WriteAllText(Paths.HiddenFile, "[]");
                File.WriteAllText(Paths.ParkedFile, "[]");
                using (new FileStream(Paths.HiddenFile, FileMode.Open, FileAccess.Read, FileShare.None))
                using (new FileStream(Paths.ParkedFile, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    HiddenWindows.RestoreAll();
                    ParkedWindows.RestoreAll();
                    for (int i = 0; i < 3; i++)
                    {
                        Check.Equal(1, HiddenWindows.HideMany(new[] { h }).Count, "every window handed back as not hidden");
                        Check.That(!HiddenWindows.IsHidden(h), "not left recorded");
                        Check.That(!ParkedWindows.TrySave(parked), "not recorded, so not parked");
                    }
                }
                // Readable again, but the last quick read was a moment ago: not read again yet.
                Check.Equal(1, HiddenWindows.HideMany(new[] { h }).Count, "hidden.json not read again within 2 s");
                Check.That(!ParkedWindows.TrySave(parked), "wm-parked.json not read again within 2 s");
                Check.Equal("[]", File.ReadAllText(Paths.HiddenFile), "hidden.json as it was");
                Check.Equal("[]", File.ReadAllText(Paths.ParkedFile), "wm-parked.json as it was");
                Pump();
                Check.That(StyleVisible(h), "not hidden");
                Check.Equal(2, notes.Seen.Count, "the user is told once for each file: " + string.Join(" | ", notes.Seen));
                Check.That(notes.Seen[0].Contains("Until Vaela can read its rescue file " + Paths.HiddenFile + ", windows will not be hidden"), notes.Seen[0]);
                Check.That(notes.Seen[1].Contains("Until Vaela can read its rescue file " + Paths.ParkedFile + ", windows will not be moved off-screen"), notes.Seen[1]);

                // Once that time has passed (none here), the next write reads it and goes on.
                RescueWriteBlock.RecheckMs = 0;
                Check.Equal(0, HiddenWindows.HideMany(new[] { h }).Count, "hidden");
                Check.That(HiddenWindows.IsHidden(h), "recorded as hidden");
                Check.That(ParkedWindows.TrySave(parked), "recorded as parked");
                Check.Equal(1, ParkedWindows.Load().Count, "on disk");
                Check.Equal(2, notes.Seen.Count, "nothing more to tell");
            }
            finally
            {
                RescueWriteBlock.RecheckMs = recheck;
                Services.Notifier = null;
                HiddenWindows.ShowMany(new[] { w.Handle });
                ParkedWindows.Clear();
                w.Dispose();
                ResetRescueFiles();
            }
            Check.Equal(0, HiddenWindows.Pending + ParkedWindows.Pending, "nothing left");
        }

        // The quick read of a blocked rescue file: at once after the block begins, then at most once
        // every 2 s, so the UI thread never waits on the file.
        [VaelaTest]
        public static void BlockedRescueFilesAreReadAtMostEveryTwoSeconds()
        {
            Check.Equal(2000, RescueWriteBlock.RecheckMs, "2 s");
            var b = new RescueWriteBlock("test.json", "nothing is tested", "Nothing will be tested", "nothing is lost.");
            b.Block();
            Check.That(b.Blocked, "blocked");
            Check.That(b.MayRead(50000), "the first write after the block reads at once");
            Check.That(!b.MayRead(50001), "not again at once");
            Check.That(!b.MayRead(51999), "nor within 2 s");
            Check.That(b.MayRead(52000), "2 s later");
            Check.That(!b.MayRead(53000), "then not for another 2 s");
            Check.That(b.MayRead(60000), "much later");
            b.Lift("was tested");
            Check.That(!b.Blocked, "lifted");
            b.Block();
            Check.That(b.MayRead(60001), "a new block: at once again");
        }

        // A rescue file that is not valid JSON never becomes readable by waiting. RestoreAll (and so
        // --show-all-windows) leaves it as it is; the next write keeps a copy of it next to it
        // (<name>.broken-<invariant stamp>), tells the user where, and starts the file anew.
        [VaelaTest]
        public static void BrokenRescueFilesAreCopiedThenWritten()
        {
            const string broken = "{ not json";
            var js = new JavaScriptSerializer();
            var w = TestWindow();
            var notes = ListenForNotes();
            try
            {
                var h = w.Handle;
                foreach (var f in BrokenCopies()) File.Delete(f);
                File.WriteAllText(Paths.HiddenFile, broken);
                File.WriteAllText(Paths.ParkedFile, broken);
                HiddenWindows.RestoreAll();
                ParkedWindows.RestoreAll();
                Check.That(HiddenWindows.LastReadFailed && !HiddenWindows.LastReadHeld, "hidden.json not read, and no use trying again at start");
                Check.That(ParkedWindows.LastReadFailed && !ParkedWindows.LastReadHeld, "wm-parked.json likewise");
                Check.Equal(broken, File.ReadAllText(Paths.HiddenFile), "hidden.json left as it was");
                Check.Equal(broken, File.ReadAllText(Paths.ParkedFile), "wm-parked.json left as it was");
                Check.Equal(0, BrokenCopies().Length, "no copy yet");

                Check.Equal(0, HiddenWindows.HideMany(new[] { h }).Count, "hidden");
                Check.That(ParkedWindows.TrySave(new List<ParkedWindows.Record> {
                    new ParkedWindows.Record { Hwnd = h.ToInt64(), Pid = WindowUtil.ProcessId(h), Class = WindowUtil.ClassName(h), W = 300, H = 200 } }), "recorded");
                var hiddenCopies = Directory.GetFiles(Paths.Data, "hidden.json.broken-*");
                var parkedCopies = Directory.GetFiles(Paths.Data, "wm-parked.json.broken-*");
                Check.Equal(1, hiddenCopies.Length, "a copy of hidden.json");
                Check.Equal(1, parkedCopies.Length, "a copy of wm-parked.json");
                Check.Equal(broken, File.ReadAllText(hiddenCopies[0]), "hidden.json's copy");
                Check.Equal(broken, File.ReadAllText(parkedCopies[0]), "wm-parked.json's copy");
                Check.That(Regex.IsMatch(Path.GetFileName(hiddenCopies[0]), @"^hidden\.json\.broken-[0-9]{8}-[0-9]{6}$"), "an invariant stamp: " + hiddenCopies[0]);
                var onDisk = js.Deserialize<List<HiddenWindows.Record>>(File.ReadAllText(Paths.HiddenFile));
                Check.Equal(1, onDisk.Count, "hidden.json started anew");
                Check.Equal(h.ToInt64(), onDisk[0].Hwnd, "with the window hidden now");
                Check.Equal(1, ParkedWindows.Load().Count, "wm-parked.json started anew, with its record");
                Check.Equal(2, notes.Seen.Count, "the user is told once for each file: " + string.Join(" | ", notes.Seen));
                Check.That(notes.Seen[0].Contains(hiddenCopies[0]), "where hidden.json's copy is: " + notes.Seen[0]);
                Check.That(notes.Seen[1].Contains(parkedCopies[0]), "where wm-parked.json's copy is: " + notes.Seen[1]);
            }
            finally
            {
                Services.Notifier = null;
                HiddenWindows.ShowMany(new[] { w.Handle });
                ParkedWindows.Clear();
                w.Dispose();
                ResetRescueFiles();
                foreach (var f in BrokenCopies()) File.Delete(f);
            }
            Check.Equal(0, HiddenWindows.Pending + ParkedWindows.Pending, "nothing left");
        }

        [VaelaTest]
        public static void RescueExitCodes()
        {
            Check.Equal(0, Program.RescueExitCode(false, false, false, 0, 0), "everything settled");
            Check.Equal(2, Program.RescueExitCode(false, false, false, 1, 0), "a hidden window left for a later try");
            Check.Equal(2, Program.RescueExitCode(false, false, false, 0, 3), "a parked window left for a later try");
            Check.Equal(1, Program.RescueExitCode(false, true, false, 0, 0), "hidden.json could not be read");
            Check.Equal(1, Program.RescueExitCode(false, false, true, 0, 0), "wm-parked.json could not be read");
            Check.Equal(1, Program.RescueExitCode(false, true, false, 2, 0), "an unread file outweighs records left");
            Check.Equal(0, Program.RescueExitCode(true, true, false, 0, 0), "a running Vaela took the command and shows its own windows");
            Check.Equal(2, Program.RescueExitCode(true, false, false, 1, 0), "answered, but a record left for a later try");
        }

        // A minimized window's restore position is in workspace coordinates: shifted by a taskbar at
        // the top or left of the monitor it is on.
        [VaelaTest]
        public static void RestorePositionCoordinates()
        {
            var top = new MonitorInfo { Primary = true, Bounds = new RECT(0, 0, 1920, 1080), WorkArea = new RECT(0, 48, 1920, 1080) };
            var right = new MonitorInfo { Bounds = new RECT(1920, 0, 3840, 1080), WorkArea = new RECT(1920, 0, 3840, 1040) };
            var left = new MonitorInfo { Bounds = new RECT(-1280, 0, 0, 1024), WorkArea = new RECT(-1220, 0, 0, 1024) };
            var list = new List<MonitorInfo> { top, right, left };
            Check.Equal(RECT.FromXYWH(100, 52, 800, 600), WindowUtil.ToWorkspace(RECT.FromXYWH(100, 100, 800, 600), list), "taskbar at the top");
            Check.Equal(RECT.FromXYWH(2000, 100, 800, 600), WindowUtil.ToWorkspace(RECT.FromXYWH(2000, 100, 800, 600), list), "taskbar at the bottom: no shift");
            Check.Equal(RECT.FromXYWH(-1260, 10, 400, 300), WindowUtil.ToWorkspace(RECT.FromXYWH(-1200, 10, 400, 300), list), "taskbar at the left");
            foreach (var r in new[] { RECT.FromXYWH(100, 100, 800, 600), RECT.FromXYWH(2000, 100, 800, 600), RECT.FromXYWH(-1200, 10, 400, 300) })
                Check.Equal(r, WindowUtil.FromWorkspace(WindowUtil.ToWorkspace(r, list), list), "round trip " + r);
            Check.Equal(new POINT(0, 48), WindowUtil.WorkspaceShift(RECT.FromXYWH(-9000, -9000, 10, 10), list), "off every monitor: the primary's");
        }

        // ---- Activate never waits on another program -------------------------------------------

        sealed class FakeActivation : WindowUtil.ActivationOps
        {
            public readonly List<string> Calls = new List<string>();
            public IntPtr Fg;
            public bool Allowed, FgAnswers = true, FgHung, TargetHung, Iconic;
            public readonly Dictionary<IntPtr, uint> Threads = new Dictionary<IntPtr, uint>();
            bool attached;

            internal override bool IsWindow(IntPtr h) { return true; }
            internal override bool IsIconic(IntPtr h) { return Iconic; }
            internal override bool IsHung(IntPtr h) { return h == Fg ? FgHung : TargetHung; }
            internal override uint CurrentThread { get { return 1; } }
            internal override uint ThreadOf(IntPtr h) { uint t; return Threads.TryGetValue(h, out t) ? t : 0; }
            internal override IntPtr Foreground() { return Fg; }
            internal override void Restore(IntPtr h) { Calls.Add("Restore"); }
            internal override void RestoreAsync(IntPtr h) { Calls.Add("RestoreAsync"); }
            internal override void RaiseAsync(IntPtr h) { Calls.Add("RaiseAsync"); }
            internal override bool SetForeground(IntPtr h) { Calls.Add(attached ? "SetForeground(attached)" : "SetForeground"); return Allowed || attached; }
            internal override bool Answers(IntPtr h, uint ms) { Calls.Add("Answers"); return FgAnswers; }
            internal override bool Attach(uint thread, uint to, bool attach) { Calls.Add(attach ? "Attach" : "Detach"); attached = attach; return true; }
            internal override bool SetForegroundAfterAlt(IntPtr h) { Calls.Add("Alt"); return true; }
        }

        static FakeActivation Scene()
        {
            var f = new FakeActivation { Fg = new IntPtr(20) };
            f.Threads[new IntPtr(10)] = 7;    // the target: another program's thread
            f.Threads[new IntPtr(20)] = 9;    // the foreground window: a third thread
            f.Threads[new IntPtr(30)] = 1;    // a window of this (Vaela's UI) thread
            return f;
        }

        static string Run(FakeActivation f, IntPtr h, bool expect)
        {
            Check.Equal(expect, WindowUtil.Activate(h, f), "result");
            return string.Join(" ", f.Calls);
        }

        [VaelaTest]
        public static void ActivateNeverWaitsOnAnotherProgram()
        {
            var target = new IntPtr(10);
            var f = Scene(); f.Allowed = true;
            Check.Equal("SetForeground", Run(f, target, true), "allowed at once");

            f = Scene(); f.FgAnswers = false;
            Check.Equal("SetForeground RaiseAsync Answers Alt", Run(f, target, true), "busy foreground app: never attached to it");

            f = Scene(); f.FgHung = true;
            Check.Equal("SetForeground RaiseAsync Alt", Run(f, target, true), "hung foreground app: not even asked");

            f = Scene();
            Check.Equal("SetForeground RaiseAsync Answers Attach SetForeground(attached) Detach", Run(f, target, true), "foreground app answered: attached briefly");

            f = Scene(); f.TargetHung = true;
            Check.Equal("SetForeground", Run(f, target, false), "hung target: nothing more");

            f = Scene(); f.Iconic = true; f.Allowed = true;
            Check.Equal("RestoreAsync SetForeground", Run(f, target, true), "another program's minimized window: restored asynchronously");

            f = Scene(); f.Iconic = true; f.Allowed = true;
            Check.Equal("Restore SetForeground", Run(f, new IntPtr(30), true), "own minimized window: restored directly");

            f = Scene(); f.Fg = target;
            Check.Equal("", Run(f, target, true), "already in front");
        }

        // ---- Process path cache -----------------------------------------------------------------

        [VaelaTest]
        public static void ProcessPathFollowsTheProcess()
        {
            uint own = Native.GetCurrentProcessId();
            var path = WindowUtil.ProcessPath(own);
            Check.That(path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase), "own exe: " + path);
            Check.Equal(path, WindowUtil.ProcessPath(own), "a cached hit");
            Check.That(WindowUtil.PathCached(own), "cached");
            long created = WindowUtil.ProcessCreationTime(own);
            Check.That(created != 0, "creation time");
            Check.Equal(created, WindowUtil.ProcessCreationTime(own), "stable");
            long start = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime().ToFileTimeUtc();
            Check.That(Math.Abs(start - created) < TimeSpan.TicksPerSecond, "the process start time");
            // An entry left by an earlier process with this id is not used.
            WindowUtil.SeedPathCache(own, created - 1, @"C:\Old\UnrealEditor.exe");
            Check.Equal(path, WindowUtil.ProcessPath(own), "a reused id gets its own exe");
            Check.Equal("", WindowUtil.AppId(IntPtr.Zero), "no window, no app");
            uint none = 0x7FFFFFFC;   // no process has this id
            Check.Equal("", WindowUtil.ProcessPath(none), "unknown process");
            Check.That(!WindowUtil.PathCached(none), "a failed lookup is not cached");
            Check.Equal(0L, WindowUtil.ProcessCreationTime(none), "no creation time");
        }

        // ---- Settings file ------------------------------------------------------------------------

        [VaelaTest]
        public static void SettingsWithNullWorkspace()
        {
            var s = new Settings();
            s.Workspaces.Add(null);
            Config.Normalize(s);
            Check.Equal(3, s.Workspaces.Count, "null entry dropped");
            File.WriteAllText(Paths.ConfigFile, "{\"Gap\":12,\"Workspaces\":[{\"Name\":\"One\"},null]}");
            Config.Load();
            Check.Equal(1, Config.Current.Workspaces.Count, "one workspace");
            Check.Equal("One", Config.Current.Workspaces[0].Name, "kept");
            Check.Equal(12, Config.Current.Gap, "the rest is read");
        }

        // A settings file another program holds is never replaced by defaults.
        [VaelaTest]
        public static void UnreadableSettingsAreNeverReplaced()
        {
            int attempts = Config.ReadAttempts, wait = Config.ReadRetryMs;
            try
            {
                Config.ReadAttempts = 2; Config.ReadRetryMs = 10;
                Config.Update(s => s.Gap = 13, "Gap");
                var bytes = File.ReadAllBytes(Paths.ConfigFile);
                using (new FileStream(Paths.ConfigFile, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Config.Load();
                    Check.Equal(8, Config.Current.Gap, "defaults while it cannot be read");
                    Check.That(Config.SavingBlocked, "saving blocked");
                    Config.Update(s => s.Gap = 20, "Gap");
                }
                Config.Update(s => s.Gap = 21, "Gap");
                Check.That(bytes.SequenceEqual(File.ReadAllBytes(Paths.ConfigFile)), "the file is unchanged");
                Config.Load();
                Check.Equal(13, Config.Current.Gap, "the user's settings come back");
                Check.That(!Config.SavingBlocked, "saving again");
            }
            finally { Config.ReadAttempts = attempts; Config.ReadRetryMs = wait; }
        }

        // Invalid JSON: a copy is kept, then defaults replace it.
        [VaelaTest]
        public static void BrokenSettingsAreCopied()
        {
            foreach (var f in Directory.GetFiles(Paths.Data, "vaela.json.broken-*")) File.Delete(f);
            File.WriteAllText(Paths.ConfigFile, "{ not json");
            Config.Load();
            Check.Equal(1, Directory.GetFiles(Paths.Data, "vaela.json.broken-*").Length, "a copy");
            Check.Equal(8, Config.Current.Gap, "defaults");
            Check.That(!Config.SavingBlocked, "saving");
            Check.That(File.ReadAllText(Paths.ConfigFile).Contains("\"Gap\""), "defaults written");
        }

        // ---- Small helpers --------------------------------------------------------------------------

        [VaelaTest]
        public static void TerminalCommandsKeepSemicolons()
        {
            const string command = "powershell -NoExit -Command \"Get-Date; Get-Process\"";
            Check.Equal("/k " + command, Launcher.TerminalArguments(command), "cmd.exe gets the command as written");
        }

        [VaelaTest]
        public static void FullscreenCheckTakesAWindowList()
        {
            var m = new MonitorInfo { Primary = true, Bounds = new RECT(0, 0, 1920, 1080), WorkArea = new RECT(0, 0, 1920, 1040) };
            Check.That(!WindowUtil.MonitorHasFullscreen(m, new List<IntPtr>()), "no windows");
            Check.That(!WindowUtil.MonitorHasFullscreen(null, new List<IntPtr>()), "no monitor");
            Check.That(!WindowUtil.MonitorHasFullscreen(m, null), "no list");
        }
    }
}
