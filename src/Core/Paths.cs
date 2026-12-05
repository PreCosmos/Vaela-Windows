// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.IO;
using System.Reflection;
using System.Text;

namespace Vaela
{
    // Where Vaela keeps its files: %APPDATA%\Vaela (settings, log, rescue list, imported icons).
    public static class Paths
    {
        static string dataOverride;

        // Tests point this at a scratch folder so they never touch the real settings.
        public static void OverrideDataDirectory(string dir) { dataOverride = dir; }

        public static string Data
        {
            get
            {
                var dir = dataOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vaela");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }
        public static string ConfigFile { get { return Path.Combine(Data, "vaela.json"); } }
        public static string HiddenFile { get { return Path.Combine(Data, "hidden.json"); } }
        public static string ParkedFile { get { return Path.Combine(Data, "wm-parked.json"); } }
        public static string LogFile { get { return Path.Combine(Data, "vaela.log"); } }
        public static string RadialIcons
        {
            get { var d = Path.Combine(Data, "radial-icons"); Directory.CreateDirectory(d); return d; }
        }
        public static string Exe { get { return Assembly.GetEntryAssembly() != null ? Assembly.GetEntryAssembly().Location : typeof(Paths).Assembly.Location; } }
        public static string ExeDirectory { get { return Path.GetDirectoryName(Exe); } }
    }

    public static class Log
    {
        static readonly object gate = new object();

        public static void Info(string message) { Write("INFO", message); }
        public static void Warn(string message) { Write("WARN", message); }
        public static void Error(string message, Exception e) { Write("ERROR", message + (e != null ? ": " + e : "")); }

        static void Write(string level, string message)
        {
            var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " [" + level + "] [t" + System.Threading.Thread.CurrentThread.ManagedThreadId + "] " + message;
            System.Diagnostics.Debug.WriteLine(line);
            lock (gate)
            {
                try
                {
                    var file = Paths.LogFile;
                    var info = new FileInfo(file);
                    if (info.Exists && info.Length > 2 * 1024 * 1024)
                    {
                        var old = file + ".old";
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(file, old);
                    }
                    File.AppendAllText(file, line + Environment.NewLine, Encoding.UTF8);
                }
                catch { }
            }
        }
    }
}
