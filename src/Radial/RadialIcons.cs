// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Vaela.Radial
{
    public enum RadialIconKind
    {
        Glyph,       // one of Vaela's line icons (Icons), drawn in the text colour
        Shell,       // a shell item's icon: shell:AppsFolder\<id>, or an .exe / .lnk path
        File,        // an image file
        BuiltinApp   // the real app behind a built-in action: Windows Terminal, the browser, File Explorer, Snipping Tool
    }

    public sealed class RadialIconSource
    {
        public RadialIconKind Kind;
        public string Value;   // glyph name, shell parsing name, file path, or action id
        public string Glyph;   // the line icon shown while an image loads, or if it cannot be loaded

        public string Key { get { return Kind.ToString() + ":" + (Value ?? ""); } }

        public static RadialIconSource ForGlyph(string name)
        {
            return new RadialIconSource { Kind = RadialIconKind.Glyph, Value = name, Glyph = name };
        }
    }

    // Which icon an entry shows (Icon "" derives it from the target).
    public static class RadialIconRules
    {
        public const string IconPrefix = "icon:";

        // Catalog.DefaultRadial leaves these four without an icon so the menu shows the real app's
        // icon, as upstream's screenshot does (Konsole, the browser, Dolphin, Spectacle).
        static readonly HashSet<string> realAppActions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "terminal", "browser", "files", "screenshot" };

        public static RadialIconSource Resolve(RadialEntry e)
        {
            if (e == null) return RadialIconSource.ForGlyph("app");
            var derived = Derived(e);
            var icon = (e.Icon ?? "").Trim();
            if (icon.Length == 0) return derived;
            if (icon.StartsWith(IconPrefix, StringComparison.OrdinalIgnoreCase))
            {
                var name = icon.Substring(IconPrefix.Length).Trim();
                return RadialIconSource.ForGlyph(Icons.Has(name) ? name : derived.Glyph);
            }
            var path = AsPath(icon);
            if (path != null) return new RadialIconSource { Kind = RadialIconKind.File, Value = path, Glyph = derived.Glyph };
            // A bare icon name, as upstream stores theme icons ("utilities-terminal", "system-search").
            if (Icons.Has(icon)) return RadialIconSource.ForGlyph(icon);
            return derived;
        }

        // The icon that follows from an entry's type and target.
        public static RadialIconSource Derived(RadialEntry e)
        {
            var target = (e.Target ?? "").Trim();
            switch (RadialTypes.Normalize(e.Type))
            {
                case RadialTypes.Builtin:
                    {
                        string glyph = "app";
                        var cmd = Catalog.Command(target);
                        if (cmd != null && !string.IsNullOrEmpty(cmd.Icon)) glyph = cmd.Icon;
                        else if (target == "radial") glyph = "radial";
                        if (realAppActions.Contains(target)) return new RadialIconSource { Kind = RadialIconKind.BuiltinApp, Value = target.ToLowerInvariant(), Glyph = glyph };
                        return RadialIconSource.ForGlyph(glyph);
                    }
                case RadialTypes.App:
                    {
                        var name = ShellName(target);
                        if (name == null) return RadialIconSource.ForGlyph("app");
                        return new RadialIconSource { Kind = RadialIconKind.Shell, Value = name, Glyph = "app" };
                    }
                case RadialTypes.Command:
                    return RadialIconSource.ForGlyph("utilities-terminal");
            }
            return RadialIconSource.ForGlyph("app");
        }

        // The name SHCreateItemFromParsingName takes for an app target: shell: paths and file paths
        // as they are, a bare AppsFolder id (Launcher.OpenApp accepts those too) under shell:AppsFolder.
        public static string ShellName(string target)
        {
            var t = (target ?? "").Trim().Trim('"');
            if (t.Length == 0) return null;
            if (t.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return t;
            if (IsPath(t)) return t;
            return RadialApps.Prefix + t;
        }

        // Like Launcher.OpenApp: "C:..." or "\\server\...".
        public static bool IsPath(string s)
        {
            return s != null && ((s.Length > 2 && s[1] == ':') || s.StartsWith(@"\\"));
        }

        // A file path from an icon value: a path (environment variables expanded) or a file: URL; else null.
        public static string AsPath(string value)
        {
            var v = (value ?? "").Trim().Trim('"');
            if (v.Length == 0) return null;
            if (v.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                try { var u = new Uri(v); return u.IsFile ? u.LocalPath : null; } catch { return null; }
            }
            if (v.IndexOf('%') >= 0)
            {
                try { v = Environment.ExpandEnvironmentVariables(v); } catch { }
            }
            return IsPath(v) ? v : null;
        }

        // Shell names that may hold the real app behind a built-in action, best first. Reads the
        // registry (default browser), so call it off the UI thread.
        public static IEnumerable<string> BuiltinCandidates(string action)
        {
            var list = new List<string>();
            try
            {
                var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                switch ((action ?? "").ToLowerInvariant())
                {
                    case "terminal":
                        var term = Launcher.TerminalPath();
                        if (string.Equals(Path.GetFileName(term), "wt.exe", StringComparison.OrdinalIgnoreCase))
                        {
                            list.Add(RadialApps.Prefix + "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App");
                            list.Add(RadialApps.Prefix + "Microsoft.WindowsTerminalPreview_8wekyb3d8bbwe!App");
                        }
                        list.Add(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"));
                        break;
                    case "browser":
                        var browser = Launcher.DefaultBrowserPath();
                        if (!string.IsNullOrEmpty(browser)) list.Add(browser);
                        break;
                    case "files":
                        list.Add(RadialApps.Prefix + "Microsoft.Windows.Explorer");
                        list.Add(Path.Combine(windows, "explorer.exe"));
                        break;
                    case "screenshot":
                        list.Add(RadialApps.Prefix + "Microsoft.ScreenSketch_8wekyb3d8bbwe!App");
                        list.Add(Path.Combine(Environment.SystemDirectory, "SnippingTool.exe"));
                        break;
                }
            }
            catch (Exception e) { Log.Error("Radial icon lookup for " + action, e); }
            return list;
        }

        // The smallest of the sizes icons come in that is at least dip x the largest monitor scale.
        public static int Pixels(double dip, double maxScale)
        {
            if (double.IsNaN(maxScale) || maxScale <= 0) maxScale = 1;
            double need = dip * maxScale;
            foreach (var s in new[] { 16, 20, 24, 32, 40, 48, 64, 72, 96, 128, 192, 256 }) if (s >= need) return s;
            return 256;
        }
    }

    // Shell bitmaps come with premultiplied alpha, sometimes straight alpha, and sometimes none at all.
    public static class RadialIconPixels
    {
        // Picks the pixel format for 32-bit BGRA pixels, making alpha-less images opaque in place.
        // Returns null for an empty (all zero) image.
        public static PixelFormat? Classify(byte[] bgra)
        {
            if (bgra == null || bgra.Length < 4) return null;
            bool anyAlpha = false, anyColor = false, straight = false;
            for (int i = 0; i + 3 < bgra.Length; i += 4)
            {
                byte b = bgra[i], g = bgra[i + 1], r = bgra[i + 2], a = bgra[i + 3];
                if (a != 0) anyAlpha = true;
                if (b != 0 || g != 0 || r != 0) anyColor = true;
                if (b > a || g > a || r > a) straight = true;
            }
            if (!anyAlpha)
            {
                if (!anyColor) return null;
                for (int i = 3; i < bgra.Length; i += 4) bgra[i] = 255;
                return PixelFormats.Bgra32;
            }
            return straight ? PixelFormats.Bgra32 : PixelFormats.Pbgra32;
        }
    }

    // Win32 for shell icons. Module-specific name: all modules share one assembly.
    internal static class RadialNative
    {
        public const int SIIGBF_RESIZETOFIT = 0x0, SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_ICONONLY = 0x4;

        [StructLayout(LayoutKind.Sequential)]
        public struct SIZE { public int cx, cy; public SIZE(int x, int y) { cx = x; cy = y; } }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAP
        {
            public int bmType, bmWidth, bmHeight, bmWidthBytes;
            public ushort bmPlanes, bmBitsPixel;
            public IntPtr bmBits;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFO
        {
            public int biSize, biWidth, biHeight;
            public short biPlanes, biBitCount;
            public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
            public uint mask0, mask1, mask2, mask3;   // room for colour masks, never used for BI_RGB
        }

        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IShellItemImageFactory
        {
            [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        public static extern int SHCreateItemFromParsingName([MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr pbc, ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

        [DllImport("gdi32.dll")] public static extern int GetObject(IntPtr h, int size, ref BITMAP bm);
        [DllImport("gdi32.dll")] public static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, [Out] byte[] bits, ref BITMAPINFO info, uint usage);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    }

    // Loads app icons through IShellItemImageFactory and image files, on one background STA thread,
    // and caches them (frozen, so any thread may use them). The UI asks with Get and is called back on
    // the UI thread. Previews set Synchronous so icons load at once.
    internal static class RadialShellIcons
    {
        sealed class Job { public RadialIconSource Source; public int Pixels; public string Key; }

        static readonly object gate = new object();
        static readonly Dictionary<string, BitmapSource> cache = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, List<Action<BitmapSource>>> waiting = new Dictionary<string, List<Action<BitmapSource>>>(StringComparer.OrdinalIgnoreCase);
        static BlockingCollection<Job> queue;
        static Thread worker;
        static volatile bool stopped;

        public static bool Synchronous { get; set; }

        public static string KeyFor(RadialIconSource src, int px) { return src.Key + "|" + px; }

        // The image if cached (or loaded now when Synchronous). Otherwise null, and ready (if given) is
        // called on the UI thread once the load finishes; it gets null if the icon could not be loaded.
        public static BitmapSource Get(RadialIconSource src, int px, Action<BitmapSource> ready)
        {
            if (src == null || src.Kind == RadialIconKind.Glyph) return null;
            var key = KeyFor(src, px);
            lock (gate)
            {
                BitmapSource b;
                if (cache.TryGetValue(key, out b)) return b;
                if (stopped) return null;
                if (!Synchronous)
                {
                    List<Action<BitmapSource>> list;
                    if (waiting.TryGetValue(key, out list)) { if (ready != null) list.Add(ready); return null; }
                    list = new List<Action<BitmapSource>>();
                    if (ready != null) list.Add(ready);
                    waiting[key] = list;
                    EnsureWorker();
                    queue.Add(new Job { Source = src, Pixels = px, Key = key });
                    return null;
                }
            }
            var loaded = Load(src, px);
            lock (gate) cache[key] = loaded;
            return loaded;
        }

        // Forgets cached images (the editor drops its app list's icons when it closes).
        public static void Forget(IEnumerable<string> keys)
        {
            if (keys == null) return;
            lock (gate) foreach (var k in keys.ToList()) cache.Remove(k);
        }

        // Accepts work again after Stop (the module was started again).
        public static void Resume()
        {
            lock (gate) stopped = false;
        }

        public static void Stop()
        {
            lock (gate)
            {
                stopped = true;
                waiting.Clear();
                if (queue != null) { try { queue.CompleteAdding(); } catch { } }
            }
        }

        static void EnsureWorker()
        {
            if (worker != null && worker.IsAlive) return;
            queue = new BlockingCollection<Job>();
            var q = queue;
            worker = new Thread(delegate () { Work(q); }) { IsBackground = true, Name = "Vaela radial icons" };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }

        static void Work(BlockingCollection<Job> q)
        {
            try
            {
                foreach (var job in q.GetConsumingEnumerable())
                {
                    BitmapSource b = null;
                    try { b = Load(job.Source, job.Pixels); }
                    catch (Exception e) { Log.Error("Loading radial icon " + job.Key, e); }
                    List<Action<BitmapSource>> callbacks;
                    lock (gate)
                    {
                        cache[job.Key] = b;
                        if (!waiting.TryGetValue(job.Key, out callbacks)) callbacks = null;
                        waiting.Remove(job.Key);
                    }
                    if (callbacks == null || callbacks.Count == 0 || Services.Ui == null) continue;
                    var result = b;
                    Services.OnUi(delegate
                    {
                        foreach (var cb in callbacks) Services.Safe(delegate { cb(result); }, "Radial icon ready");
                    });
                }
            }
            catch (Exception e) { Log.Error("Radial icon worker", e); }
        }

        public static BitmapSource Load(RadialIconSource src, int px)
        {
            try
            {
                switch (src.Kind)
                {
                    case RadialIconKind.File: return LoadFile(src.Value, px);
                    case RadialIconKind.Shell: return LoadShell(src.Value, px);
                    case RadialIconKind.BuiltinApp:
                        foreach (var name in RadialIconRules.BuiltinCandidates(src.Value))
                        {
                            var b = LoadShell(name, px);
                            if (b != null) return b;
                        }
                        return null;
                }
            }
            catch (Exception e) { Log.Warn("Radial icon " + src.Key + ": " + e.Message); }
            return null;
        }

        // Reads the whole file first, so the image file is never kept open or locked.
        static BitmapSource LoadFile(string path, int px)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            byte[] data;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (fs.Length > 64L * 1024 * 1024) return null;
                data = new byte[fs.Length];
                int read = 0;
                while (read < data.Length)
                {
                    int n = fs.Read(data, read, data.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
            }
            using (var ms = new MemoryStream(data))
            {
                if (path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
                {
                    // Icons hold several sizes; take the largest.
                    var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
                    BitmapFrame best = null;
                    foreach (var f in dec.Frames) if (best == null || f.PixelWidth > best.PixelWidth) best = f;
                    if (best == null) return null;
                    best.Freeze();
                    return best;
                }
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                // Not IgnoreImageCache: with a StreamSource (no URI) WPF then throws "Key cannot be null".
                bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bmp.StreamSource = ms;
                if (px > 0) bmp.DecodePixelHeight = px;
                bmp.EndInit();
                bmp.Freeze();
                return bmp;
            }
        }

        static BitmapSource LoadShell(string name, int px)
        {
            if (string.IsNullOrEmpty(name)) return null;
            RadialNative.IShellItemImageFactory factory = null;
            try
            {
                var iid = typeof(RadialNative.IShellItemImageFactory).GUID;
                int hr = RadialNative.SHCreateItemFromParsingName(name, IntPtr.Zero, ref iid, out factory);
                if (hr != 0 || factory == null) return null;
                IntPtr hbm;
                hr = factory.GetImage(new RadialNative.SIZE(px, px), RadialNative.SIIGBF_ICONONLY, out hbm);
                if (hr != 0 || hbm == IntPtr.Zero) return null;
                try { return FromHBitmap(hbm); }
                finally { RadialNative.DeleteObject(hbm); }
            }
            catch (Exception e)
            {
                Log.Warn("Shell icon for " + name + ": " + e.Message);
                return null;
            }
            finally
            {
                if (factory != null) { try { Marshal.ReleaseComObject(factory); } catch { } }
            }
        }

        // Copies a 32-bit shell bitmap, keeping its alpha (Imaging.CreateBitmapSourceFromHBitmap drops it).
        static BitmapSource FromHBitmap(IntPtr hbm)
        {
            var bm = new RadialNative.BITMAP();
            if (RadialNative.GetObject(hbm, Marshal.SizeOf(typeof(RadialNative.BITMAP)), ref bm) == 0) return null;
            int w = bm.bmWidth, h = Math.Abs(bm.bmHeight);
            if (w <= 0 || h <= 0 || w > 1024 || h > 1024) return null;
            if (bm.bmBitsPixel != 32)
            {
                var opaque = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(hbm, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                opaque.Freeze();
                return opaque;
            }
            var info = new RadialNative.BITMAPINFO
            {
                biSize = 40, biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32, biCompression = 0
            };
            var pixels = new byte[w * h * 4];
            var dc = RadialNative.GetDC(IntPtr.Zero);
            int lines;
            try { lines = RadialNative.GetDIBits(dc, hbm, 0, (uint)h, pixels, ref info, 0); }
            finally { RadialNative.ReleaseDC(IntPtr.Zero, dc); }
            if (lines != h) return null;
            var format = RadialIconPixels.Classify(pixels);
            if (format == null) return null;
            var src = BitmapSource.Create(w, h, 96, 96, format.Value, null, pixels, w * 4);
            src.Freeze();
            return src;
        }
    }

    // Icon elements for entries, shared by the menu and the editor.
    public static class RadialIconView
    {
        static double maxScale;

        // The largest monitor scale, for choosing how many pixels to load.
        public static double MaxScale
        {
            get
            {
                if (maxScale > 0) return maxScale;
                try { maxScale = Monitors.All.Count > 0 ? Monitors.All.Max(m => m.Scale) : 1; }
                catch { maxScale = 1.5; }
                if (maxScale < 1) maxScale = 1;
                return maxScale;
            }
        }

        public static void ResetScale() { maxScale = 0; }

        // Pixels for icons in the menu (36 DIP, 44 when hovered) and in the editor's item list.
        public static int MenuPixels { get { return RadialIconRules.Pixels(36 * RadialMath.HotScale, MaxScale); } }
        // Pixels for the application picker's icons.
        public static int ListPixels { get { return RadialIconRules.Pixels(36, MaxScale); } }

        public static FrameworkElement Create(RadialEntry e, double glyphSize, double imageSize, Brush glyphBrush, int px)
        {
            return Create(RadialIconRules.Resolve(e), glyphSize, imageSize, glyphBrush, px);
        }

        // A box of imageSize DIPs holding the glyph, or the image once loaded (the glyph stands in until then).
        public static FrameworkElement Create(RadialIconSource src, double glyphSize, double imageSize, Brush glyphBrush, int px)
        {
            var host = new Grid { Width = imageSize, Height = imageSize, IsHitTestVisible = false, SnapsToDevicePixels = true };
            if (src == null) src = RadialIconSource.ForGlyph("app");
            var glyph = Icons.Create(string.IsNullOrEmpty(src.Glyph) ? "app" : src.Glyph, glyphSize, glyphBrush);
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            glyph.VerticalAlignment = VerticalAlignment.Center;
            host.Children.Add(glyph);
            if (src.Kind == RadialIconKind.Glyph) return host;
            var image = new Image { Width = imageSize, Height = imageSize, Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            host.Children.Add(image);
            Action<BitmapSource> show = delegate (BitmapSource b)
            {
                if (b == null) return;
                image.Source = b;
                image.Visibility = Visibility.Visible;
                glyph.Visibility = Visibility.Collapsed;
            };
            var now = RadialShellIcons.Get(src, px, show);
            if (now != null) show(now);
            return host;
        }

        // Starts loading the icons of entries in the background, so the menu has them when it opens.
        public static void Prefetch(IEnumerable<RadialEntry> entries, int px)
        {
            if (entries == null) return;
            foreach (var e in entries)
            {
                var src = RadialIconRules.Resolve(e);
                if (src.Kind != RadialIconKind.Glyph) RadialShellIcons.Get(src, px, null);
            }
        }
    }
}
