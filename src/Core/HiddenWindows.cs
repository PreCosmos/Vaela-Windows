// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace Vaela
{
    // How a rescue record relates to the window its handle names now (WindowIdentity.Judge).
    internal enum RecordMatch
    {
        Same,     // the window it was written for: act on it
        Stale,    // provably another window (or none): drop the record
        Unsure    // only the boot stamp disagrees (a clock change, or another boot): a hidden window is
                  // never shown, nor a window moved, on a guess; the record is kept while it may be needed
    }

    // Tells whether a rescue record (hidden.json, wm-parked.json) still names its window: the handle
    // must still exist with the same process id and class, and the process must be the same one,
    // shown by its creation time, which no clock change moves and no later process shares. Records
    // without one (older files, or a process Vaela could not open) fall back to the boot stamp; one
    // that cannot be read (an older file written in another culture's format, say) leaves the
    // decision to the handle, process id and class. Any thread.
    internal static class WindowIdentity
    {
        // When Windows started, to the minute, in invariant form ("2026-12-05T22:10"). It follows
        // the wall clock (a clock change moves it), so it only decides when no creation time does.
        internal static string BootStamp()
        {
            return Stamp(DateTime.UtcNow - TimeSpan.FromMilliseconds(Native.GetTickCount64()));
        }

        internal static string Stamp(DateTime utc)
        {
            return utc.ToString("yyyy'-'MM'-'dd'T'HH':'mm", CultureInfo.InvariantCulture);
        }

        // Whether two boot stamps name the same boot (2 minutes apart at most); null when either
        // cannot be read. Older stamps were written in the culture of the moment, with its time
        // separator ("T00.15", "T00h15").
        internal static bool? SameBoot(string a, string b)
        {
            DateTime x, y;
            if (!TryParseStamp(a, out x) || !TryParseStamp(b, out y)) return null;
            return Math.Abs((x - y).TotalMinutes) <= 2;
        }

        static readonly Regex stamp = new Regex(@"^([0-9]{4})-([0-9]{2})-([0-9]{2})T([0-9]{2})[^0-9]{1,3}([0-9]{2})$", RegexOptions.CultureInvariant);

        static bool TryParseStamp(string s, out DateTime t)
        {
            t = DateTime.MinValue;
            if (s == null) return false;
            var m = stamp.Match(s.Trim());
            if (!m.Success) return false;
            Func<int, int> part = i => int.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture);
            try { t = new DateTime(part(1), part(2), part(3), part(4), part(5), 0, DateTimeKind.Utc); return true; }
            catch (ArgumentOutOfRangeException) { return false; }
        }

        // The decision, from what the window is now (exists, its process id, class and that process's
        // creation time, 0 when unknown) and what the record says. bootNow: the current BootStamp();
        // a record written by this process passes boot null (it is from this boot by definition).
        internal static RecordMatch Judge(bool exists, uint livePid, string liveClass, long liveCreated,
                                          uint pid, string cls, long created, string boot, string bootNow)
        {
            if (!exists || livePid != pid || (liveClass ?? "") != (cls ?? "")) return RecordMatch.Stale;
            if (created != 0 && liveCreated != 0) return created == liveCreated ? RecordMatch.Same : RecordMatch.Stale;
            var same = string.IsNullOrEmpty(boot) ? (bool?)null : SameBoot(boot, bootNow);
            return same == false ? RecordMatch.Unsure : RecordMatch.Same;
        }

        // Judge for the window handle hwnd as it is now.
        internal static RecordMatch Check(long hwnd, uint pid, string cls, long created, string boot, string bootNow)
        {
            var h = new IntPtr(hwnd);
            if (h == IntPtr.Zero || !Native.IsWindow(h)) return RecordMatch.Stale;
            var livePid = WindowUtil.ProcessId(h);
            long liveCreated = livePid == pid && created != 0 ? WindowUtil.ProcessCreationTime(livePid) : 0;
            return Judge(true, livePid, WindowUtil.ClassName(h), liveCreated, pid, cls, created, boot, bootNow);
        }

        // Reads a rescue file, retrying briefly while another process writes it (a second Vaela.exe
        // runs its rescue next to the running one). Null when it does not exist.
        internal static string ReadFile(string file) { return ReadFile(file, 3); }

        // The same with at most `attempts` tries, 50 ms apart (1: a single try, with no wait).
        internal static string ReadFile(string file, int attempts)
        {
            for (int attempt = 1; ; attempt++)
            {
                try { return File.Exists(file) ? File.ReadAllText(file, Encoding.UTF8) : null; }
                catch (IOException)
                {
                    if (attempt >= attempts) throw;
                    Thread.Sleep(50);
                }
            }
        }

        // Replaces a rescue file (through a temporary file, so it is never half written); an empty
        // json deletes it. One quick retry, for a moment's sharing violation. False when it failed.
        internal static bool WriteFile(string file, string json, string what)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    if (json == null) { if (File.Exists(file)) File.Delete(file); return true; }
                    var tmp = file + ".tmp";
                    File.WriteAllText(tmp, json, new UTF8Encoding(false));
                    if (File.Exists(file)) File.Replace(tmp, file, null); else File.Move(tmp, file);
                    return true;
                }
                catch (Exception e)
                {
                    if (attempt < 2 && e is IOException) { Thread.Sleep(30); continue; }
                    Log.Error("Writing " + what, e);
                    return false;
                }
            }
        }
    }

    // A rescue file (hidden.json, wm-parked.json) that exists but could not be read holds records no
    // one has looked at, so it is never written over by what this process knows without them: while
    // it is blocked, nothing that needs it written happens (Persist and TrySave fail, so no window is
    // hidden, or parked off the desktop). RestoreAll blocks it when its read fails and lifts the
    // block when a read works. A write that finds it blocked first tries one quick read (a single
    // try, no wait), at most once every RecheckMs, so the UI thread is never held up; when that read
    // works, the owner acts on the records in it as RestoreAll does, then the block lifts and the
    // write goes on. A file that is not valid JSON never becomes readable by waiting: a copy of it is
    // kept next to it (<name>.broken-<stamp>, as Config.Load keeps vaela.json's) and it counts as
    // empty; while no copy can be made, it stays blocked. Each change is logged once, and the user is
    // told once per block. Used under the owner's lock (any thread).
    internal sealed class RescueWriteBlock
    {
        // The least time between two quick reads, in ms (self-tests may change it).
        internal static int RecheckMs = 2000;

        readonly string name, stops, effect, lost;
        bool blocked, tried, told, copyFailed;
        long triedAt;

        // name: the file's name; stops: what does not happen while it is blocked (for the log);
        // effect: the same for the user; lost: what may become of the windows a broken file listed.
        internal RescueWriteBlock(string name, string stops, string effect, string lost)
        {
            this.name = name; this.stops = stops; this.effect = effect; this.lost = lost;
        }

        internal bool Blocked { get { return blocked; } }

        // RestoreAll could not read the file.
        internal void Block()
        {
            if (blocked) return;
            blocked = true;
            tried = false;
            told = false;
            copyFailed = false;
            Log.Warn(name + " could not be read: it is not written over, and " + stops + ", until Vaela can read it");
        }

        // A read worked (how: what came of it, for the log).
        internal void Lift(string how)
        {
            if (!blocked) return;
            blocked = false;
            Log.Info(name + " " + how + "; writing it again");
        }

        // Whether a write that finds the file blocked may try its quick read now (noted when so).
        internal bool MayRead() { return MayRead((long)Native.GetTickCount64()); }

        internal bool MayRead(long now)
        {
            if (tried && now - triedAt < RecheckMs) return false;
            tried = true;
            triedAt = now;
            return true;
        }

        // A write refused while the file is blocked (false). The user is told once per block.
        internal bool Refuse(string file)
        {
            if (!told)
            {
                told = true;
                Tell("Vaela cannot read its rescue file", "Until Vaela can read its rescue file " + file + ", " + effect + ". Another program may be using it.");
            }
            return false;
        }

        // Keeps a copy of the file, which is not valid JSON (why), next to it. Its path, or null when
        // no copy could be made.
        internal string KeepBrokenCopy(string file, Exception why)
        {
            var copy = file + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            try { File.Copy(file, copy, true); }
            catch (Exception e)
            {
                if (!copyFailed) Log.Error("Could not keep a copy of " + name + ", which is not valid JSON; it is left as it is", e);
                copyFailed = true;
                return null;
            }
            Log.Error(name + " is not valid JSON: kept a copy as " + copy + ", and it counts as empty", why);
            Tell("Vaela could not read its rescue file", "A copy of " + name + ", which was not valid JSON, is kept at " + copy + ". Vaela starts it anew; " + lost);
            return copy;
        }

        // Notifications go out on the UI thread, once the owner's lock is released.
        static void Tell(string title, string text) { Services.OnUi(delegate { Services.Notify(title, text); }); }
    }

    // Every window Vaela hides (windows of inactive workspaces) is recorded in
    // %APPDATA%\Vaela\hidden.json before it is hidden, so that if Vaela exits, crashes or is killed,
    // the next start (or "Vaela.exe --show-all-windows") shows them again. Use only these methods
    // to hide and show other programs' windows. Hide, show and forget on the UI thread; RestoreAll
    // on any thread (the crash handler, a second Vaela.exe).
    public static class HiddenWindows
    {
        public sealed class Record
        {
            public long Hwnd { get; set; }
            public uint Pid { get; set; }
            public string Class { get; set; }
            public string Title { get; set; }
            public string Boot { get; set; }     // when Windows started (handles are only valid until a reboot); see WindowIdentity
            public long Created { get; set; }    // when its process started (FILETIME, UTC); 0 unknown (older files)
        }

        static readonly Dictionary<IntPtr, Record> records = new Dictionary<IntPtr, Record>();
        // Records RestoreAll could neither act on nor prove stale (WindowIdentity): hidden.json keeps
        // them for a later try, but this process does not count those windows as hidden by it.
        static readonly Dictionary<long, Record> kept = new Dictionary<long, Record>();
        static readonly object gate = new object();

        internal static string BootStamp() { return WindowIdentity.BootStamp(); }

        public static bool IsHidden(IntPtr h) { lock (gate) return records.ContainsKey(h); }
        public static IList<IntPtr> All { get { lock (gate) return records.Keys.ToList(); } }

        // How many records the last RestoreAll kept for a later try: windows that may still be hidden
        // but could not be shown now, or not be proven to be the ones Vaela hid.
        public static int Pending { get { lock (gate) return kept.Count; } }

        // Whether the last RestoreAll found hidden.json but could not read it (held by another
        // program, or not valid JSON). It then left the file as it was: its records were not looked at.
        internal static bool LastReadFailed { get { lock (gate) return readFailed; } }
        static bool readFailed;

        // Whether that read itself failed (another program held the file, or no access), as opposed to
        // a file that is not valid JSON: a moment later it may work (Program.Run tries again).
        internal static bool LastReadHeld { get { lock (gate) return readHeld; } }
        static bool readHeld;

        // Set while hidden.json's records are unread: it is not written over, so nothing is hidden.
        static readonly RescueWriteBlock block = new RescueWriteBlock("hidden.json", "no window is hidden",
            "windows will not be hidden when you switch workspaces", "windows it listed may stay hidden.");

        // Whether h was hidden (false: not a window, Windows refused, or it could not be recorded).
        public static bool Hide(IntPtr h) { return Native.IsWindow(h) && HideMany(new[] { h }).Count == 0; }
        public static void Show(IntPtr h) { ShowMany(new[] { h }); }

        // Hides windows, recording each one (on disk) before it is hidden, so a crash can never lose
        // one. Returns the windows that were not hidden: those Windows refused to hide (a more
        // privileged process's, say), or all of them when hidden.json could not be written (or may
        // not be, while its records are unread: RescueWriteBlock). Those are not left recorded.
        public static IList<IntPtr> HideMany(IEnumerable<IntPtr> windows)
        {
            var failed = new List<IntPtr>();
            var list = windows.Where(h => h != IntPtr.Zero && Native.IsWindow(h)).Distinct().ToList();
            if (list.Count == 0) return failed;
            var boot = WindowIdentity.BootStamp();
            var started = new Dictionary<uint, long>();
            var fresh = new List<Record>();
            foreach (var h in list)
            {
                var pid = WindowUtil.ProcessId(h);
                long created;
                if (!started.TryGetValue(pid, out created)) { created = WindowUtil.ProcessCreationTime(pid); started[pid] = created; }
                fresh.Add(new Record { Hwnd = h.ToInt64(), Pid = pid, Class = WindowUtil.ClassName(h), Title = WindowUtil.Title(h), Boot = boot, Created = created });
            }
            var added = new HashSet<IntPtr>();
            bool saved, blocked = false;
            lock (gate)
            {
                foreach (var r in fresh)
                {
                    var h = new IntPtr(r.Hwnd);
                    if (!records.ContainsKey(h)) added.Add(h);
                    records[h] = r;
                    kept.Remove(r.Hwnd);   // this record replaces an older one (the file still has it until it is rewritten)
                }
                saved = Persist();
                if (!saved)
                {
                    blocked = block.Blocked;
                    // Not on disk, so a crash could lose them: none is hidden.
                    foreach (var h in added) records.Remove(h);
                    Persist();
                }
                else
                {
                    // Posted while the lock is held (ShowWindowAsync never waits), so a RestoreAll on
                    // another thread (the crash handler) sees either neither the record nor the hide,
                    // or both, and then its show lands behind the hide.
                    foreach (var h in list) if (!Native.ShowWindowAsync(h, Native.SW_HIDE)) failed.Add(h);
                    if (failed.Count > 0)
                    {
                        foreach (var h in failed) if (added.Contains(h)) records.Remove(h);
                        Persist();
                    }
                }
            }
            if (!saved)
            {
                // While hidden.json's records are unread, the block was logged once (RescueWriteBlock).
                if (!blocked) Log.Warn("Not hiding " + list.Count + " window(s): hidden.json could not be written");
                return list;
            }
            return failed;
        }

        // Shows windows (SW_SHOWNA) and drops their records. A window whose show could not even be
        // posted (its program's message queue is full, say) keeps its record: a hide of Vaela's may
        // still wait in that queue and run later, and the record lets exit, "Show all windows", the
        // crash handler and --show-all-windows try again. A window that is gone loses its record.
        public static void ShowMany(IEnumerable<IntPtr> windows) { ShowMany(windows, ShowAsync); }

        static bool ShowAsync(IntPtr h) { return Native.ShowWindowAsync(h, Native.SW_SHOWNA); }

        // The same with the show step given (self-tests). Returns the windows whose show failed.
        internal static IList<IntPtr> ShowMany(IEnumerable<IntPtr> windows, Func<IntPtr, bool> show)
        {
            var notShown = new List<IntPtr>();
            var list = windows.ToList();
            if (list.Count == 0) return notShown;
            foreach (var h in list)
                if (Native.IsWindow(h) && !show(h) && Native.IsWindow(h)) notShown.Add(h);
            int fresh = 0;
            lock (gate)
            {
                foreach (var h in list)
                {
                    if (notShown.Contains(h)) { if (showFailed.Add(h)) fresh++; continue; }
                    records.Remove(h);
                    kept.Remove(h.ToInt64());
                    showFailed.Remove(h);
                }
                Persist();
            }
            // Once per window: the window manager tries again every few seconds while such a window
            // is still visible.
            if (fresh > 0)
                Log.Warn("Could not show " + fresh + " window(s) Vaela had hidden (their programs may not be responding); " +
                         "they stay recorded, so exit, Show all windows and the next start try again");
            return notShown;
        }

        // Windows whose failed show was logged, until one of their shows is posted or they are forgotten.
        static readonly HashSet<IntPtr> showFailed = new HashSet<IntPtr>();

        // Forget a window that was destroyed while hidden.
        public static void Forget(IntPtr h)
        {
            lock (gate) { showFailed.Remove(h); if (records.Remove(h)) Persist(); }
        }

        // Shows every recorded window that is still the same window (WindowIdentity), in memory and
        // in the file left by an earlier run, even one that looks visible: its hide may still wait in
        // its app's queue (an app that was busy when Vaela hid it), and the show queued behind it
        // undoes that. Records it can neither act on nor prove stale stay in hidden.json (Pending).
        // Returns how many hidden windows were shown.
        public static int RestoreAll()
        {
            lock (gate)
            {
                var own = records.Values.ToList();
                var earlier = new List<Record>();
                readFailed = false;
                readHeld = false;
                try
                {
                    var text = WindowIdentity.ReadFile(Paths.HiddenFile);
                    var saved = text == null ? null : new JavaScriptSerializer().Deserialize<List<Record>>(text);
                    if (saved != null) earlier.AddRange(saved.Where(r => r != null));
                }
                catch (Exception e)
                {
                    readFailed = true;
                    readHeld = e is IOException || e is UnauthorizedAccessException;
                    Log.Error("Reading hidden.json", e);
                }
                // Records no one has read are never written over: until a read works, nothing is hidden.
                if (readFailed) block.Block(); else block.Lift("could be read");
                earlier.AddRange(kept.Values);   // normally in the file too; the file's copy comes first
                records.Clear();
                kept.Clear();
                showFailed.Clear();
                var bootNow = WindowIdentity.BootStamp();
                var done = new HashSet<long>();
                int shown = 0, visible = 0;
                // This process's own records first: they are from this boot by definition.
                foreach (var r in own.Select(r => new { R = r, Own = true }).Concat(earlier.Select(r => new { R = r, Own = false })))
                {
                    if (!done.Add(r.R.Hwnd)) continue;
                    int result = Restore(r.R, r.Own, bootNow);
                    if (result == 1) shown++; else if (result == 2) visible++;
                }
                // A file that could not be read is never replaced by what this call knows: the records
                // in it would be lost. It still has this process's records from their hides.
                if (readFailed) Log.Warn("hidden.json left as it was: it could not be read");
                else Persist();
                if (shown > 0) Log.Info("Showed " + shown + " window(s) Vaela had hidden");
                if (visible > 0) Log.Info("Showed again " + visible + " recorded window(s) that were visible (a hide may still have been queued)");
                if (kept.Count > 0)
                    Log.Warn("Kept " + kept.Count + " record(s) in hidden.json: those windows could not be shown now, or not be proven to be the ones Vaela hid (" +
                             string.Join(", ", kept.Values.Select(k => "\"" + (k.Title ?? "") + "\" " + (k.Class ?? ""))) + ")");
                return shown;
            }
        }

        // Acts on one record as RestoreAll does (own: this process's record, from this boot by
        // definition): its window is shown when it is still the one recorded, even when it looks
        // visible; the record is kept when it can neither be acted on nor proven stale. 1: a hidden
        // window was shown; 2: a visible one got the show too; 0: stale, or kept. Under lock(gate).
        static int Restore(Record r, bool own, string bootNow)
        {
            try
            {
                var match = WindowIdentity.Check(r.Hwnd, r.Pid, r.Class, r.Created, own ? null : r.Boot, bootNow);
                if (match == RecordMatch.Stale) return 0;
                var h = new IntPtr(r.Hwnd);
                bool wasVisible = Native.IsWindowVisible(h);
                // Maybe not the window Vaela hid: a hidden one is never shown on a guess, but its
                // record is kept. A visible one gets the show too: on a visible window it can
                // only undo a hide that may still be queued.
                if (match == RecordMatch.Unsure && !wasVisible) { kept[r.Hwnd] = r; return 0; }
                if (!Native.ShowWindowAsync(h, Native.SW_SHOWNA)) { kept[r.Hwnd] = r; return 0; }   // refused: try again later
                return wasVisible ? 2 : 1;
            }
            catch (Exception e) { Log.Error("Showing a hidden window", e); kept[r.Hwnd] = r; return 0; }
        }

        // Whether hidden.json may be written now. While its records are unread (RescueWriteBlock), one
        // quick read is tried; when it works, the records in it are acted on first, as RestoreAll does,
        // except those of windows this process records itself (hidden, or being hidden now), whose
        // records replace them. Under lock(gate).
        static bool MayWrite()
        {
            if (!block.Blocked) return true;
            var file = Paths.HiddenFile;
            if (!block.MayRead()) return block.Refuse(file);
            string text;
            try { text = WindowIdentity.ReadFile(file, 1); }
            catch (Exception) { return block.Refuse(file); }   // still held, or no access
            var earlier = new List<Record>();
            bool broken = false;
            try
            {
                var saved = text == null ? null : new JavaScriptSerializer().Deserialize<List<Record>>(text);
                if (saved != null) earlier.AddRange(saved.Where(r => r != null));
            }
            catch (Exception e)
            {
                if (block.KeepBrokenCopy(file, e) == null) return block.Refuse(file);
                broken = true;   // counts as empty
            }
            earlier.AddRange(kept.Values);   // as in RestoreAll: the file's copy comes first
            kept.Clear();
            var done = new HashSet<long>(records.Keys.Select(h => h.ToInt64()));
            var bootNow = WindowIdentity.BootStamp();
            int shown = 0, visible = 0;
            foreach (var r in earlier)
            {
                if (!done.Add(r.Hwnd)) continue;
                int result = Restore(r, false, bootNow);
                if (result == 1) shown++; else if (result == 2) visible++;
            }
            block.Lift((broken ? "counts as empty" : "could be read") + ": showed " + shown + " hidden window(s) it listed, showed again " +
                       visible + " visible one(s), and kept " + kept.Count + " record(s) for a later try");
            return true;
        }

        // Compatibility: the boot-stamp comparison (true when the same boot, or unknown).
        internal static bool SameBoot(string a, string b) { return WindowIdentity.SameBoot(a, b) != false; }

        // hidden.json: this process's records, then the kept ones. False when it could not be written,
        // or may not be (its records are unread: RescueWriteBlock).
        static bool Persist()
        {
            if (!MayWrite()) return false;
            var list = records.Values.ToList();
            foreach (var k in kept.Values) if (!records.ContainsKey(new IntPtr(k.Hwnd))) list.Add(k);
            string json;
            try { json = new JavaScriptSerializer().Serialize(list); }
            catch (Exception e) { Log.Error("Writing hidden.json", e); return false; }
            return WindowIdentity.WriteFile(Paths.HiddenFile, json, "hidden.json");
        }
    }

    // A Scrollable column that would show on another monitor is parked off the desktop (src\Wm).
    // The window manager keeps %APPDATA%\Vaela\wm-parked.json listing each parked window and where
    // it belongs, so every rescue path (the next start, --show-all-windows, a crash, exit) brings
    // it back even if Vaela was killed. A record is only acted on for the same window (handle,
    // process, class; see WindowIdentity) while that window is still off every monitor; a minimized
    // one gets its restore position moved. Any thread.
    public static class ParkedWindows
    {
        public sealed class Record
        {
            public long Hwnd { get; set; }
            public uint Pid { get; set; }
            public string Class { get; set; }
            public string Boot { get; set; }     // filled in by Save when empty
            public long Created { get; set; }    // its process's creation time; filled in by Save when 0
            // Where it comes back: its visible frame, in physical pixels.
            public int X { get; set; }
            public int Y { get; set; }
            public int W { get; set; }
            public int H { get; set; }
        }

        static readonly object gate = new object();
        // Records RestoreAll could not settle (a hung window, a refused move, a window not proven to
        // be the same): wm-parked.json keeps them, whatever the window manager saves, until a later
        // RestoreAll settles them.
        static readonly Dictionary<long, Record> kept = new Dictionary<long, Record>();

        // How many records the last RestoreAll kept for a later try.
        public static int Pending { get { lock (gate) return kept.Count; } }

        // Set by the crash handler when this process is dying (before anything is brought back):
        // wm-parked.json is no longer rewritten, and nothing more is parked (TrySave fails). A column
        // the window manager recorded and was parking just then may land off screen only after the
        // crash handler, and the window manager's last unpark, saw it on a monitor; its record then
        // stays for the next start, which settles every record left. Any thread.
        internal static bool Frozen { get { return frozen; } set { frozen = value; } }
        static volatile bool frozen;

        // Replaces the record with these windows (and any RestoreAll kept); none deletes it.
        public static void Save(IList<Record> parked) { TrySave(parked); }

        // Save, telling whether it worked (false: wm-parked.json could not be written, or may not be
        // while its records are unread: RescueWriteBlock).
        public static bool TrySave(IList<Record> parked)
        {
            lock (gate)
            {
                if (frozen) { Log.Warn("wm-parked.json not rewritten: Vaela is stopping after a crash"); return false; }
                var list = new List<Record>();
                if (parked != null) list.AddRange(parked.Where(r => r != null));
                var boot = WindowIdentity.BootStamp();
                foreach (var r in list)
                {
                    if (string.IsNullOrEmpty(r.Boot)) r.Boot = boot;
                    if (r.Created == 0) r.Created = CreatedOf(r);
                }
                var given = new HashSet<long>(list.Select(r => r.Hwnd));
                // Records no one has read are never written over: nothing more is parked meanwhile.
                if (!MayWrite(given)) return false;
                foreach (var k in kept.Values) if (!given.Contains(k.Hwnd)) list.Add(k);
                return Write(list);
            }
        }

        public static void Clear() { Save(null); }

        // Whether a record (one an earlier run left, say) still names the window it was written for:
        // same handle, process id and class, and the same process by its creation time (or, for a
        // record without one, the same boot). False when that is not proven.
        public static bool IsSameWindow(Record r)
        {
            if (r == null) return false;
            try { return WindowIdentity.Check(r.Hwnd, r.Pid, r.Class, r.Created, r.Boot, WindowIdentity.BootStamp()) == RecordMatch.Same; }
            catch (Exception e) { Log.Error("Checking a parked-window record", e); return false; }
        }

        // The creation time of the record's process, when the window still belongs to it.
        static long CreatedOf(Record r)
        {
            var h = new IntPtr(r.Hwnd);
            if (h == IntPtr.Zero || !Native.IsWindow(h) || WindowUtil.ProcessId(h) != r.Pid) return 0;
            return WindowUtil.ProcessCreationTime(r.Pid);
        }

        static bool Write(List<Record> list)
        {
            string json = null;
            if (list.Count > 0)
            {
                try { json = new JavaScriptSerializer().Serialize(list); }
                catch (Exception e) { Log.Error("Writing wm-parked.json", e); return false; }
            }
            return WindowIdentity.WriteFile(Paths.ParkedFile, json, "wm-parked.json");
        }

        // The records on disk (empty when there are none, or when the file cannot be read).
        internal static List<Record> Load()
        {
            bool read;
            return Load(out read);
        }

        // The same; read is false when the file exists but could not be read (held by another
        // program, or not valid JSON).
        static List<Record> Load(out bool read)
        {
            bool held;
            return Load(out read, out held);
        }

        // The same; held: the read itself failed (another program held the file, or no access), as
        // opposed to a file that is not valid JSON.
        static List<Record> Load(out bool read, out bool held)
        {
            lock (gate)
            {
                read = true;
                held = false;
                try
                {
                    var text = WindowIdentity.ReadFile(Paths.ParkedFile);
                    if (text == null) return new List<Record>();
                    var list = new JavaScriptSerializer().Deserialize<List<Record>>(text);
                    return (list ?? new List<Record>()).Where(r => r != null).ToList();
                }
                catch (Exception e)
                {
                    read = false;
                    held = e is IOException || e is UnauthorizedAccessException;
                    Log.Error("Reading wm-parked.json", e);
                    return new List<Record>();
                }
            }
        }

        // Whether the last RestoreAll found wm-parked.json but could not read it. It then left the
        // file as it was.
        internal static bool LastReadFailed { get { lock (gate) return readFailed; } }
        static bool readFailed;

        // Whether that read itself failed (another program held the file, or no access), as opposed to
        // a file that is not valid JSON: a moment later it may work (Program.Run tries again).
        internal static bool LastReadHeld { get { lock (gate) return readHeld; } }
        static bool readHeld;

        // Set while wm-parked.json's records are unread: it is not written over, so nothing is parked.
        static readonly RescueWriteBlock block = new RescueWriteBlock("wm-parked.json", "no window is parked off the desktop",
            "windows will not be moved off-screen", "windows it listed may stay off-screen.");

        public static int RestoreAll() { return RestoreAll(false); }

        // Brings every recorded window that is still off every monitor back where it belongs (centred
        // on the primary monitor's work area when that place is on no monitor now). A minimized window
        // stays minimized and gets its restore position moved there. All of it asynchronous, so a
        // hung app blocks nothing. Afterwards the file keeps only the records not settled now: a hung
        // window (it moves once its app runs again; the record stays until it is seen back), a move
        // Windows refused, a window not proven to be the same (Pending). keepFile: leave
        // wm-parked.json as it is, because a Vaela that still runs may park those windows again.
        // Returns how many windows were moved.
        public static int RestoreAll(bool keepFile)
        {
            lock (gate)
            {
                var all = new List<Record>();
                var seen = new HashSet<long>();
                bool read, held;
                var onDisk = Load(out read, out held);
                readFailed = !read;
                readHeld = held;
                // Records no one has read are never written over: until a read works, nothing more is parked.
                if (readFailed) block.Block(); else block.Lift("could be read");
                foreach (var r in onDisk.Concat(kept.Values.ToList())) if (seen.Add(r.Hwnd)) all.Add(r);
                kept.Clear();
                if (all.Count == 0) return 0;
                var bootNow = WindowIdentity.BootStamp();
                var monitors = Monitors.All;
                int moved = 0;
                foreach (var r in all)
                {
                    bool settled;
                    try { settled = Restore(r, bootNow, monitors, ref moved); }
                    catch (Exception e) { Log.Error("Bringing back a parked window", e); settled = false; }
                    if (!settled) kept[r.Hwnd] = r;
                }
                // A file that could not be read keeps its records: this call never saw them. A dying
                // process leaves the file to the next start (Frozen).
                if (readFailed) Log.Warn("wm-parked.json left as it was: it could not be read");
                else if (!keepFile && !frozen) Write(kept.Values.ToList());
                if (moved > 0) Log.Info("Brought back " + moved + " window(s) Vaela had parked off the desktop");
                if (kept.Count > 0) Log.Warn("Kept " + kept.Count + " parked-window record(s) for a later try (hung, refused, or not proven the same window)");
                return moved;
            }
        }

        // Whether wm-parked.json may be written now. While its records are unread (RescueWriteBlock),
        // one quick read is tried; when it works, the records in it are acted on first, as RestoreAll
        // does, except those of windows the window manager records itself (given), whose records
        // replace them. Under lock(gate).
        static bool MayWrite(HashSet<long> given)
        {
            if (!block.Blocked) return true;
            var file = Paths.ParkedFile;
            if (!block.MayRead()) return block.Refuse(file);
            string text;
            try { text = WindowIdentity.ReadFile(file, 1); }
            catch (Exception) { return block.Refuse(file); }   // still held, or no access
            var onDisk = new List<Record>();
            bool broken = false;
            try
            {
                var saved = text == null ? null : new JavaScriptSerializer().Deserialize<List<Record>>(text);
                if (saved != null) onDisk.AddRange(saved.Where(r => r != null));
            }
            catch (Exception e)
            {
                if (block.KeepBrokenCopy(file, e) == null) return block.Refuse(file);
                broken = true;   // counts as empty
            }
            var all = new List<Record>();
            var seen = new HashSet<long>(given);
            foreach (var r in onDisk.Concat(kept.Values.ToList())) if (seen.Add(r.Hwnd)) all.Add(r);
            foreach (var r in all) kept.Remove(r.Hwnd);
            var bootNow = WindowIdentity.BootStamp();
            var monitors = Monitors.All;
            int moved = 0;
            foreach (var r in all)
            {
                bool settled;
                try { settled = Restore(r, bootNow, monitors, ref moved); }
                catch (Exception e) { Log.Error("Bringing back a parked window", e); settled = false; }
                if (!settled) kept[r.Hwnd] = r;
            }
            block.Lift((broken ? "counts as empty" : "could be read") + ": brought back " + moved + " window(s) it listed and kept " +
                       kept.Count + " record(s) for a later try");
            return true;
        }

        // Acts on one record. True when it is settled: stale, its window already on a monitor, or
        // moving there; false to keep it.
        static bool Restore(Record r, string bootNow, IList<MonitorInfo> monitors, ref int moved)
        {
            var match = WindowIdentity.Check(r.Hwnd, r.Pid, r.Class, r.Created, r.Boot, bootNow);
            if (match == RecordMatch.Stale) return true;
            var h = new IntPtr(r.Hwnd);
            var screens = monitors.Select(m => m.Bounds).ToList();
            // A minimized window counts by where it comes back: restoring it from the taskbar would
            // bring it back where it was parked.
            bool iconic = Native.IsIconic(h);
            RECT now;
            bool onScreen = iconic ? WindowUtil.RestoreRect(h, monitors, out now) && screens.Any(m => m.Intersects(now))
                                   : screens.Any(m => m.Intersects(WindowUtil.Bounds(h)));
            if (onScreen) return true;                      // already back: nothing to do
            if (match == RecordMatch.Unsure) return false;  // maybe not Vaela's: never moved on a guess, but kept
            var target = RECT.FromXYWH(r.X, r.Y, Math.Max(1, r.W), Math.Max(1, r.H));
            var primary = monitors.FirstOrDefault(m => m.Primary) ?? monitors.FirstOrDefault();
            if (!screens.Any(m => m.Intersects(target)) && primary != null) target = Centred(target, primary.WorkArea);
            bool hung = Native.IsHungAppWindow(h);
            if (iconic ? !WindowUtil.MoveRestoreRect(h, target, monitors) : !WindowUtil.SetBounds(h, target, true)) return false;
            moved++;
            return !hung;   // a hung window moves once its app runs again: its record stays until it is seen back
        }

        // r's size (at least 200 x 150, at most the work area) in the middle of a work area.
        internal static RECT Centred(RECT r, RECT workArea)
        {
            int w = Math.Min(Math.Max(r.Width, 200), workArea.Width), h = Math.Min(Math.Max(r.Height, 150), workArea.Height);
            return RECT.FromXYWH(workArea.Left + (workArea.Width - w) / 2, workArea.Top + (workArea.Height - h) / 2, w, h);
        }
    }
}
