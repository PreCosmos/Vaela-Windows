// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Vaela.Radial
{
    // An installed application from the Start menu's "All apps" (shell:AppsFolder).
    public sealed class RadialApp
    {
        public string Id;            // the AppsFolder parsing name: an AUMID or a known-folder path
        public string Label;         // the name Start shows
        public string Description;   // "Store app", "Desktop app" or where the program lives
        public string Target { get { return RadialApps.TargetFor(Id); } }
    }

    // Where the editor's application picker gets its list (previews use a fixed one).
    public interface IRadialAppSource
    {
        IList<RadialApp> Apps { get; }   // null until the first listing finishes
        event Action Changed;            // UI thread
        void Refresh();
    }

    public sealed class RadialFixedAppSource : IRadialAppSource
    {
        readonly List<RadialApp> apps;
        public RadialFixedAppSource(IEnumerable<RadialApp> apps) { this.apps = apps == null ? null : apps.ToList(); }
        public IList<RadialApp> Apps { get { return apps; } }
        public event Action Changed { add { } remove { } }
        public void Refresh() { }
    }

    // The installed applications, listed through Shell.Application on a background STA thread and
    // cached for the session (refreshed in the background when the picker opens after a while).
    public static class RadialApps
    {
        public const string Prefix = @"shell:AppsFolder\";
        const string AppsFolderClsid = "shell:::{4234d49b-0245-4df3-b780-3893943456e1}";

        // The radial entry target of an AppsFolder item (Launcher.OpenApp runs it through explorer.exe).
        public static string TargetFor(string parsingName)
        {
            var p = (parsingName ?? "").Trim();
            return p.Length == 0 ? "" : Prefix + p;
        }

        // The parsing name inside a shell:AppsFolder target, or null for other targets.
        public static string ParsingName(string target)
        {
            var t = (target ?? "").Trim();
            if (t.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return t.Substring(Prefix.Length);
            if (t.StartsWith(AppsFolderClsid + "\\", StringComparison.OrdinalIgnoreCase)) return t.Substring(AppsFolderClsid.Length + 1);
            return null;
        }

        static readonly Dictionary<string, string> knownFolders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            { "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}", "System32" },
            { "{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}", "SysWOW64" },
            { "{F38BF404-1D43-42F2-9305-67DE0B28FC23}", "Windows" },
            { "{6D809377-6AF0-444B-8957-A3773F02200E}", "Program Files" },
            { "{905E63B6-C1BF-494E-B29C-65B732D3D21A}", "Program Files" },
            { "{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", "Program Files (x86)" },
            { "{F7F1ED05-9F6D-47A2-AAAE-29D317C6F066}", "Common Files" },
            { "{62AB5D82-FDC1-4DC3-A9DD-070D1D495D97}", "ProgramData" },
            { "{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}", "AppData\\Local" },
            { "{3EB685DB-65F9-4CF6-A03A-E3EF65729F3D}", "AppData\\Roaming" },
            { "{5E6C858F-0E22-4760-9AFE-EA3317B67173}", "User folder" },
            { "{A77F5D77-2E2B-44C3-A6A2-ABA601054A51}", "Start menu" },
            { "{0139D44E-6AFE-49F2-8690-3DAFCAE6FFB8}", "Start menu" } };

        // The picker's second line: Store apps and other registered apps by kind, programs by where they live.
        public static string Describe(string parsingName)
        {
            var p = (parsingName ?? "").Trim();
            if (p.Length == 0) return "";
            bool isPath = p.IndexOf('\\') >= 0 || (p.Length > 2 && p[1] == ':');
            if (!isPath) return p.IndexOf('!') > 0 ? "Store app" : "Desktop app";
            if (p.StartsWith("{"))
            {
                int end = p.IndexOf('}');
                string folder;
                if (end > 0 && knownFolders.TryGetValue(p.Substring(0, end + 1), out folder)) return folder + p.Substring(end + 1);
            }
            return p;
        }

        static readonly HashSet<string> documentExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            ".txt", ".chm", ".pdf", ".url", ".website", ".htm", ".html", ".mht", ".rtf", ".md", ".ini", ".log",
            ".xml", ".json", ".hlp", ".doc", ".docx", ".odt", ".css" };

        // Whether the picker lists an item: applications, not web links, documents or read-me files
        // (upstream lists applications only).
        public static bool IsListed(string name, string parsingName)
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(parsingName)) return false;
            var p = parsingName.Trim();
            if (p.IndexOf("://", StringComparison.Ordinal) >= 0) return false;
            int slash = p.LastIndexOf('\\');
            if (slash >= 0)
            {
                int dot = p.LastIndexOf('.');
                if (dot > slash && documentExtensions.Contains(p.Substring(dot))) return false;
            }
            return true;
        }

        // Sorted by name, first occurrence of each parsing name kept.
        public static List<RadialApp> Build(IEnumerable<KeyValuePair<string, string>> nameAndParsingName)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<RadialApp>();
            foreach (var kv in nameAndParsingName)
            {
                if (!IsListed(kv.Key, kv.Value)) continue;
                var id = kv.Value.Trim();
                if (!seen.Add(id)) continue;
                list.Add(new RadialApp { Id = id, Label = kv.Key.Trim(), Description = Describe(id) });
            }
            list.Sort((a, b) =>
            {
                int c = string.Compare(a.Label, b.Label, StringComparison.CurrentCultureIgnoreCase);
                return c != 0 ? c : string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase);
            });
            return list;
        }

        // Case-insensitive match on the name and description (RadialEditor.qml appsList filter).
        public static List<RadialApp> Filter(IEnumerable<RadialApp> apps, string query)
        {
            var q = (query ?? "").Trim();
            if (apps == null) return new List<RadialApp>();
            if (q.Length == 0) return apps.ToList();
            return apps.Where(a => ((a.Label ?? "") + " " + (a.Description ?? "")).IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
        }

        // Walks shell:AppsFolder through Shell.Application (late-bound COM). Blocking; call it on an STA thread.
        public static List<RadialApp> Enumerate()
        {
            var pairs = new List<KeyValuePair<string, string>>();
            var type = Type.GetTypeFromProgID("Shell.Application");
            if (type == null) return new List<RadialApp>();
            object shellObject = null, folderObject = null, itemsObject = null;
            try
            {
                shellObject = Activator.CreateInstance(type);
                dynamic shell = shellObject;
                folderObject = shell.NameSpace("shell:AppsFolder");
                if (folderObject == null) folderObject = shell.NameSpace(AppsFolderClsid);
                if (folderObject == null) return new List<RadialApp>();
                dynamic folder = folderObject;
                itemsObject = folder.Items();
                dynamic items = itemsObject;
                int count = items.Count;
                for (int i = 0; i < count; i++)
                {
                    object itemObject = null;
                    try
                    {
                        itemObject = items.Item(i);
                        if (itemObject == null) continue;
                        dynamic item = itemObject;
                        string name = item.Name;
                        string path = item.Path;
                        if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(path)) pairs.Add(new KeyValuePair<string, string>(name, path));
                    }
                    catch (Exception e) { Log.Warn("Skipping an app: " + e.Message); }
                    finally { Release(itemObject); }
                }
            }
            finally
            {
                Release(itemsObject);
                Release(folderObject);
                Release(shellObject);
            }
            return Build(pairs);
        }

        // The listing thread ends right after, so release the COM objects here rather than leaving
        // them to the finalizer.
        static void Release(object o)
        {
            if (o == null || !Marshal.IsComObject(o)) return;
            try { Marshal.FinalReleaseComObject(o); } catch { }
        }

        // ---- The session's list --------------------------------------------------------------
        static readonly object gate = new object();
        static List<RadialApp> cache;
        static DateTime loadedAt;
        static bool loading;
        static readonly SessionSource session = new SessionSource();

        public static IRadialAppSource Session { get { return session; } }

        sealed class SessionSource : IRadialAppSource
        {
            public event Action Changed;
            public IList<RadialApp> Apps { get { lock (gate) return cache; } }
            public void Refresh() { RadialApps.Refresh(false); }
            public void Raise()
            {
                var h = Changed;
                if (h != null) Services.Safe(h, "Radial app list");
            }
        }

        // Lists the apps in the background unless that is under way or the list is fresh (5 minutes).
        public static void Refresh(bool force)
        {
            lock (gate)
            {
                if (loading) return;
                if (!force && cache != null && (DateTime.UtcNow - loadedAt).TotalMinutes < 5) return;
                loading = true;
            }
            try
            {
                var t = new Thread(delegate ()
                {
                    List<RadialApp> list = null;
                    try { list = Enumerate(); }
                    catch (Exception e) { Log.Error("Listing installed apps", e); }
                    lock (gate)
                    {
                        if (list != null) { cache = list; loadedAt = DateTime.UtcNow; }
                        else if (cache == null) cache = new List<RadialApp>();
                        loading = false;
                    }
                    if (Services.Ui != null) Services.OnUi(session.Raise);
                }) { IsBackground = true, Name = "Vaela radial apps" };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
            }
            catch (Exception e)
            {
                Log.Error("Starting the app listing", e);
                lock (gate) loading = false;
            }
        }
    }
}
