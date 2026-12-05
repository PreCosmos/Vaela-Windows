// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace Vaela
{
    // Starting programs. Errors are logged and shown as a notification; methods return false.
    public static class Launcher
    {
        static string Home { get { return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); } }

        public static bool Start(string file, string arguments)
        {
            try
            {
                var psi = new ProcessStartInfo(file) { UseShellExecute = true, WorkingDirectory = Home };
                if (!string.IsNullOrEmpty(arguments)) psi.Arguments = arguments;
                Process.Start(psi);
                return true;
            }
            catch (Exception e)
            {
                Log.Error("Could not start " + file + " " + arguments, e);
                Services.Notify("Could not start", Path.GetFileName(file) + ": " + e.Message);
                return false;
            }
        }

        public static bool Start(string file) { return Start(file, null); }

        // Windows Terminal if installed, else PowerShell.
        public static string TerminalPath()
        {
            var wt = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\wt.exe");
            if (File.Exists(wt)) return wt;
            return Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        }

        public static bool Terminal() { return Start(TerminalPath()); }

        public static bool Files() { return Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")); }

        // The default browser's exe (from the https handler the user chose), or null.
        public static string DefaultBrowserPath()
        {
            try
            {
                string progId = null;
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice"))
                    if (k != null) progId = k.GetValue("ProgId") as string;
                if (string.IsNullOrEmpty(progId)) return null;
                string command = null;
                using (var k = Registry.ClassesRoot.OpenSubKey(progId + @"\shell\open\command"))
                    if (k != null) command = k.GetValue("") as string;
                if (string.IsNullOrEmpty(command)) return null;
                command = command.Trim();
                string exe;
                if (command.StartsWith("\"")) { int end = command.IndexOf('"', 1); exe = end > 1 ? command.Substring(1, end - 1) : null; }
                else { int i = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); exe = i > 0 ? command.Substring(0, i + 4) : null; }
                return exe != null && File.Exists(exe) ? exe : null;
            }
            catch (Exception e) { Log.Error("Default browser lookup", e); return null; }
        }

        // Opens a new window of the default browser (upstream opens a start page in it).
        public static bool Browser()
        {
            var exe = DefaultBrowserPath();
            if (exe != null) return Start(exe);
            return Start("https://www.startpage.com");
        }

        public static bool Screenshot() { return Start("ms-screenclip:"); }

        // Task View, Windows' overview of windows and desktops (upstream: Activities).
        public static bool TaskView()
        {
            return Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "shell:::{3080F90E-D7AD-11D9-BD98-0000947B0257}");
        }

        public static bool WindowsSettings(string uri) { return Start(string.IsNullOrEmpty(uri) ? "ms-settings:" : uri); }

        public static void OpenSystemPage(SystemPage page)
        {
            if (page.Target.StartsWith("vaela:")) Services.Settings.Show(page.Target.Substring(6));
            else WindowsSettings(page.Target);
        }

        // Runs a command line through cmd.exe, without a window, or in a terminal that stays open.
        // The terminal is a console window, which Windows 11 opens in the user's default terminal
        // app (Windows Terminal unless they chose otherwise). cmd.exe gets the command line exactly
        // as written: handing it to wt.exe would cut it at every ';' (Windows Terminal's command
        // separator, quoted or not) and re-quote the rest.
        public static bool RunCommand(string command, bool inTerminal)
        {
            if (string.IsNullOrWhiteSpace(command)) return false;
            try
            {
                if (inTerminal) return Start(Path.Combine(Environment.SystemDirectory, "cmd.exe"), TerminalArguments(command));
                var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c " + command)
                { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Home };
                Process.Start(psi);
                return true;
            }
            catch (Exception e)
            {
                Log.Error("Command failed: " + command, e);
                Services.Notify("The command could not be started", e.Message);
                return false;
            }
        }

        // cmd.exe's arguments for a command run in a terminal that stays open: the command unchanged.
        internal static string TerminalArguments(string command) { return "/k " + command; }

        // An installed app: an AppsFolder id (Store apps' AUMIDs such as "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App",
        // or a known-folder path id like "{6D809377-...}\\notepad.exe"), or a path to an .exe / .lnk / document.
        public static bool OpenApp(string target)
        {
            if (string.IsNullOrWhiteSpace(target)) return false;
            if (target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                return Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), target);
            bool isPath = (target.Length > 2 && target[1] == ':') || target.StartsWith(@"\\");
            if (isPath) return Start(target);
            return Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "shell:AppsFolder\\" + target);
        }
    }

    // Runs an action id from Catalog.Commands (plus "radial"). Shared by gestures, shortcuts,
    // Quick Commands, the radial menu and the layout switch.
    public static class Actions
    {
        // UI thread. target: the window a gesture was drawn on, or IntPtr.Zero for the active one.
        public static void Run(string action, IntPtr target)
        {
            if (string.IsNullOrEmpty(action)) return;
            Log.Info("Action " + action + (target != IntPtr.Zero ? " on 0x" + target.ToString("X") : ""));
            switch (action)
            {
                case "commands": Services.Commands.Show(); return;
                case "settings": Services.Settings.Show(null); return;
                case "radial":
                    {
                        POINT p; Native.GetCursorPos(out p);
                        var m = Monitors.FromPoint(p.X, p.Y);
                        if (!Monitors.Covers(m))
                        {
                            m = Monitors.HomeMonitor();
                            if (m == null) return;
                            p = m.Bounds.Center;
                        }
                        Services.Radial.Open(p.X, p.Y, true);
                        return;
                    }
                case "terminal": Launcher.Terminal(); return;
                case "files": Launcher.Files(); return;
                case "browser": Launcher.Browser(); return;
                case "screenshot": Launcher.Screenshot(); return;
                case "activities": Launcher.TaskView(); return;
                case "system": Launcher.WindowsSettings("ms-settings:"); return;
            }
            if (!Services.Wm.Run(action, target)) Log.Warn("Unknown action " + action);
        }

        // From any thread.
        public static void Post(string action, IntPtr target)
        {
            Services.OnUi(delegate { Run(action, target); });
        }
    }
}
