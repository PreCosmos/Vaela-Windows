// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;

namespace Vaela.Radial
{
    // Where the editor reads and writes the menu. The real one is Config; previews use memory.
    public interface IRadialStore
    {
        List<RadialEntry> Load();
        void Save(List<RadialEntry> entries);
        void Reset();   // back to the default items
    }

    public sealed class RadialConfigStore : IRadialStore
    {
        public List<RadialEntry> Load() { return Config.RadialEntries(); }
        public void Save(List<RadialEntry> entries) { Config.SaveRadial(entries); }
        // null means "the defaults", so a later version's defaults apply too.
        public void Reset() { Config.Update(s => s.Radial = null, "Radial"); }
    }

    public sealed class RadialMemoryStore : IRadialStore
    {
        List<RadialEntry> saved;
        public RadialMemoryStore(IEnumerable<RadialEntry> entries) { saved = entries == null ? null : entries.Select(e => e.Clone()).ToList(); }
        public List<RadialEntry> Load() { return (saved ?? Catalog.DefaultRadial()).Select(e => e.Clone()).ToList(); }
        public void Save(List<RadialEntry> entries) { saved = entries.Select(e => e.Clone()).ToList(); }
        public void Reset() { saved = null; }
    }

    // The editor's model (upstream radialmenu.cpp): every change is validated, saved at once, and
    // reported through Changed. Failures set Error (shown in the editor) and return false.
    public sealed class RadialEditModel
    {
        readonly IRadialStore store;
        List<RadialEntry> entries = new List<RadialEntry>();

        public RadialEditModel(IRadialStore store)
        {
            this.store = store ?? new RadialConfigStore();
            Error = "";
            Reload();
        }

        public string Error { get; private set; }
        public bool IsSaving { get; private set; }   // true while the store is writing (Config.Changed fires then)
        public event Action Changed;

        public IList<RadialEntry> Entries { get { return entries.AsReadOnly(); } }

        public static string NewId() { return Guid.NewGuid().ToString("N"); }

        public int IndexOf(string id)
        {
            if (string.IsNullOrEmpty(id)) return -1;
            for (int i = 0; i < entries.Count; i++) if (entries[i].Id == id) return i;
            return -1;
        }

        public RadialEntry Find(string id)
        {
            int i = IndexOf(id);
            return i < 0 ? null : entries[i];
        }

        // Re-reads the store. Missing or repeated ids are replaced in memory so every row is addressable.
        public void Reload()
        {
            List<RadialEntry> list;
            try { list = store.Load() ?? new List<RadialEntry>(); }
            catch (Exception e) { Log.Error("Reading the radial menu", e); list = new List<RadialEntry>(); }
            var seen = new HashSet<string>();
            var clean = new List<RadialEntry>();
            foreach (var e in list)
            {
                if (e == null) continue;
                var c = e.Clone();
                if (string.IsNullOrEmpty(c.Id) || !seen.Add(c.Id)) { c.Id = NewId(); seen.Add(c.Id); }
                if (c.Label == null) c.Label = "";
                if (c.Target == null) c.Target = "";
                if (c.Icon == null) c.Icon = "";
                if (c.Type == null) c.Type = "";
                clean.Add(c);
            }
            entries = clean;
            Raise();
        }

        bool Save(List<RadialEntry> list)
        {
            IsSaving = true;
            try { store.Save(list); }
            catch (Exception e)
            {
                Log.Error("Saving the radial menu", e);
                return Fail("Could not save the radial menu: " + e.Message);
            }
            finally { IsSaving = false; }
            entries = list;
            Error = "";
            Raise();
            return true;
        }

        List<RadialEntry> Copy() { return entries.Select(e => e.Clone()).ToList(); }

        public bool AddApp(string label, string target)
        {
            if (string.IsNullOrWhiteSpace(target))
                return Fail("That application is no longer available. Refresh the application list and try again.");
            var list = Copy();
            list.Add(new RadialEntry
            {
                Id = NewId(), Type = RadialTypes.App, Label = string.IsNullOrWhiteSpace(label) ? "Application" : label.Trim(),
                Target = target.Trim(), Icon = "", Terminal = false
            });
            return Save(list);
        }

        public bool AddCommand(string label, string command, string icon, bool terminal)
        {
            if (string.IsNullOrWhiteSpace(label) || string.IsNullOrWhiteSpace(command)) return Fail("Enter a name and a command.");
            string stored, error;
            if (!RadialIconImport.Import(icon, out stored, out error)) return Fail(error);
            var list = Copy();
            list.Add(new RadialEntry { Id = NewId(), Type = RadialTypes.Command, Label = label.Trim(), Target = command, Icon = stored, Terminal = terminal });
            return Save(list);
        }

        // Edits an item. command and terminal apply to commands; target (null or empty keeps the
        // current one) to applications and desktop actions.
        public bool Update(string id, string label, string icon, string command, bool terminal, string target)
        {
            int i = IndexOf(id);
            if (i < 0) return Fail("That menu item no longer exists.");
            var e = entries[i].Clone();
            bool isCommand = RadialTypes.Normalize(e.Type) == RadialTypes.Command;
            if (string.IsNullOrWhiteSpace(label) || (isCommand && string.IsNullOrWhiteSpace(command)))
                return Fail(isCommand ? "Enter a name and a command." : "Enter a name.");
            string stored, error;
            if (!RadialIconImport.Import(icon, out stored, out error)) return Fail(error);
            e.Label = label.Trim();
            e.Icon = stored;
            if (isCommand) { e.Target = command; e.Terminal = terminal; }
            else if (!string.IsNullOrWhiteSpace(target)) e.Target = target.Trim();
            var list = Copy();
            list[i] = e;
            return Save(list);
        }

        public bool Remove(string id)
        {
            int i = IndexOf(id);
            if (i < 0) return false;
            var list = Copy();
            list.RemoveAt(i);
            return Save(list);
        }

        // Swaps an item with its neighbour; direction is -1 (up) or +1 (down).
        public bool Move(string id, int direction)
        {
            int i = IndexOf(id), j = i + direction;
            if (i < 0 || Math.Abs(direction) != 1 || j < 0 || j >= entries.Count) return false;
            var list = Copy();
            var t = list[i]; list[i] = list[j]; list[j] = t;
            return Save(list);
        }

        public void ResetToDefaults()
        {
            IsSaving = true;
            try { store.Reset(); }
            catch (Exception e) { Log.Error("Resetting the radial menu", e); }
            finally { IsSaving = false; }
            Error = "";
            Reload();
        }

        public void ClearError()
        {
            if (Error == "") return;
            Error = "";
            Raise();
        }

        public bool Fail(string message)
        {
            Error = message ?? "";
            Raise();
            return false;
        }

        void Raise()
        {
            var h = Changed;
            if (h != null) Services.Safe(h, "Radial editor model");
        }
    }

    // Images and system icons for entries (upstream RadialMenu::importIcon). An entry stores "" (the
    // icon follows from the target), "icon:<name>" (one of Vaela's line icons), or the path of an
    // image copied into %APPDATA%\Vaela\radial-icons, so it survives the original being deleted.
    public static class RadialIconImport
    {
        public const string Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico;*.tif;*.tiff;*.webp|All files|*.*";

        public static bool Import(string value, out string stored, out string error)
        {
            stored = "";
            error = null;
            var v = (value ?? "").Trim().Trim('"').Trim();
            if (v.Length == 0) return true;
            if (v.StartsWith(RadialIconRules.IconPrefix, StringComparison.OrdinalIgnoreCase)) v = v.Substring(RadialIconRules.IconPrefix.Length).Trim();
            var path = RadialIconRules.AsPath(v);
            if (path == null)
            {
                if (Icons.Has(v)) { stored = RadialIconRules.IconPrefix + v; return true; }
                error = "There is no icon called \"" + v + "\". Choose one of the icons below, or an image file.";
                return false;
            }
            if (!IsReadableImage(path))
            {
                error = "Choose a readable PNG, JPEG, BMP, GIF, ICO or WebP image.";
                return false;
            }
            try
            {
                var dir = Paths.RadialIcons;
                var full = Path.GetFullPath(path);
                if (IsInside(full, dir)) { stored = full; return true; }
                var ext = Path.GetExtension(full);
                if (string.IsNullOrEmpty(ext) || ext.Length > 6) ext = ".png";
                var destination = Path.Combine(dir, NewName() + ext.ToLowerInvariant());
                File.Copy(full, destination, false);
                stored = destination;
                return true;
            }
            catch (Exception e)
            {
                Log.Error("Copying a radial menu image", e);
                error = "Could not copy the image into your Vaela data folder.";
                return false;
            }
        }

        static string NewName() { return Guid.NewGuid().ToString("N"); }

        // What the editor's icon field shows for a stored value: the icon's name, a path, or "" for automatic.
        public static string DisplayText(string stored)
        {
            var s = (stored ?? "").Trim();
            if (s.StartsWith(RadialIconRules.IconPrefix, StringComparison.OrdinalIgnoreCase)) return s.Substring(RadialIconRules.IconPrefix.Length).Trim();
            return s;
        }

        public static bool IsInside(string path, string dir)
        {
            try
            {
                var p = Path.GetFullPath(path);
                var d = Path.GetFullPath(dir).TrimEnd('\\', '/') + "\\";
                return p.StartsWith(d, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        // Decodes the image once (and closes the file) to make sure Vaela can show it.
        public static bool IsReadableImage(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
                    return decoder.Frames.Count > 0 && decoder.Frames[0].PixelWidth > 0 && decoder.Frames[0].PixelHeight > 0;
                }
            }
            catch { return false; }
        }
    }
}
