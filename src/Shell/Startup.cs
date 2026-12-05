// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.IO;
using Microsoft.Win32;

namespace Vaela.Shell
{
    public enum ShellStartupTrigger { Start, OptionChanged }

    // What the start-at-sign-in rules look at.
    public sealed class ShellStartupInput
    {
        public bool IsInstalledCopy;           // the running exe is %LOCALAPPDATA%\Programs\Vaela\Vaela.exe
        public ShellStartupTrigger Trigger;    // Vaela started, or the setting was just changed
        public bool Wanted;                    // Config StartAtSignIn
        public string LastApplied;             // Config Extra "Shell.StartupState": "on", "off", "disabled" or null
        public string RunValue;                // HKCU\...\CurrentVersion\Run "Vaela", or null
        public byte[] Approved;                // HKCU\...\Explorer\StartupApproved\Run "Vaela", or null
        public string InstalledExe;
    }

    // What to do. Fields left at their defaults mean "leave it".
    public sealed class ShellStartupPlan
    {
        public string WriteRun;                // the Run value to write
        public bool DeleteRun;
        public byte[] WriteApproved;           // the StartupApproved value to write (re-enable)
        public bool DeleteApproved;
        public bool? SetWanted;                // a change made outside Vaela, taken into the setting
        public string Record;                  // the new "Shell.StartupState"
        public string Reason = "";

        public bool TouchesRegistry { get { return WriteRun != null || DeleteRun || WriteApproved != null || DeleteApproved; } }
        public bool IsEmpty { get { return !TouchesRegistry && !SetWanted.HasValue && Record == null; } }
    }

    // Keeps the Run value "Vaela" = "<installed exe>" in step with the StartAtSignIn setting.
    //
    // Only the installed copy ever touches the registry: a development build must never register
    // itself. Vaela records what it last left in the registry ("Shell.StartupState"), so that at start
    // it can tell a setting changed while it could not apply it (Settings in a development build: the
    // setting wins) from a change made outside it (install.ps1, -NoStartup, Task Manager's Startup
    // tab, another tool: the registry wins and the setting follows it, so an entry the user disabled
    // in Task Manager is not switched back on behind their back). Turning the setting on in Vaela
    // Settings re-enables an entry Task Manager disabled.
    public static class ShellStartupRules
    {
        public const string StateKey = "Shell.StartupState";
        public const string On = "on", Off = "off", Disabled = "disabled", Elsewhere = "elsewhere";

        public static string InstalledExe(string localAppData)
        {
            return Path.Combine(localAppData ?? "", "Programs", "Vaela", "Vaela.exe");
        }

        // The Run value: the quoted path, no arguments.
        public static string RunCommand(string exe) { return "\"" + exe + "\""; }

        public static bool IsInstalledCopy(string exe, string installedExe) { return SamePath(exe, installedExe); }

        // Paths compared the way Windows does: full, case-insensitive, no trailing separator.
        public static bool SamePath(string a, string b)
        {
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
            try
            {
                a = Path.GetFullPath(a.Trim()).TrimEnd('\\', '/');
                b = Path.GetFullPath(b.Trim()).TrimEnd('\\', '/');
            }
            catch (Exception) { return false; }
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        // Whether a Run command line starts exactly this exe, with no arguments (environment
        // variables expanded, as Windows does for REG_EXPAND_SZ values).
        public static bool PointsTo(string runValue, string exe)
        {
            if (string.IsNullOrWhiteSpace(runValue)) return false;
            var s = runValue.Trim();
            string path, rest;
            if (s.StartsWith("\""))
            {
                int end = s.IndexOf('"', 1);
                if (end < 0) return false;
                path = s.Substring(1, end - 1);
                rest = s.Substring(end + 1);
            }
            else
            {
                int i = s.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
                path = i < 0 ? s : s.Substring(0, i + 4);
                rest = i < 0 ? "" : s.Substring(i + 4);
            }
            return rest.Trim().Length == 0 && SamePath(Environment.ExpandEnvironmentVariables(path), exe);
        }

        // Task Manager's Startup tab (and Settings > Apps > Startup) keeps 12 bytes per Run value
        // under Explorer\StartupApproved\Run: a DWORD whose low bit means disabled (02 or 06 enabled,
        // 03 disabled), then the FILETIME it was disabled at. No value means enabled.
        public static bool IsDisabled(byte[] approved)
        {
            return approved != null && approved.Length > 0 && (approved[0] & 1) != 0;
        }

        // What Task Manager writes when it enables an entry: 02 00 00 00 and a zero FILETIME.
        public static byte[] EnabledBytes() { return new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }; }

        // "off" (no Run value), "disabled" (in Task Manager), "on" (starts this exe), "elsewhere".
        public static string State(string runValue, byte[] approved, string installedExe)
        {
            if (runValue == null) return Off;
            if (IsDisabled(approved)) return Disabled;
            return PointsTo(runValue, installedExe) ? On : Elsewhere;
        }

        public static ShellStartupPlan Decide(ShellStartupInput i)
        {
            var plan = new ShellStartupPlan();
            if (i == null) { plan.Reason = "nothing to decide"; return plan; }
            if (!i.IsInstalledCopy)
            {
                plan.Reason = "not the installed copy (" + i.InstalledExe + "), so the startup entry is left alone";
                return plan;
            }
            if (i.Trigger == ShellStartupTrigger.OptionChanged)
            {
                Apply(plan, i);
                plan.Reason = (i.Wanted ? "turned on" : "turned off") + " in Vaela Settings";
                return plan;
            }
            var state = State(i.RunValue, i.Approved, i.InstalledExe);
            bool unchanged = i.LastApplied != null && state != Elsewhere && i.LastApplied == state;
            if (unchanged)
            {
                if (i.Wanted == (state == On)) { plan.Reason = "in step (" + state + ")"; return plan; }
                Apply(plan, i);
                plan.Reason = "the setting changed while Vaela could not apply it; applied now";
                return plan;
            }
            // First start, or changed outside Vaela: the registry wins.
            switch (state)
            {
                case On:
                    if (!i.Wanted) plan.SetWanted = true;
                    plan.Record = On;
                    plan.Reason = "registered to start at sign-in";
                    break;
                case Elsewhere:
                    plan.WriteRun = RunCommand(i.InstalledExe);
                    if (!i.Wanted) plan.SetWanted = true;
                    plan.Record = On;
                    plan.Reason = "the startup entry started \"" + i.RunValue + "\"; now the installed copy";
                    break;
                case Disabled:
                    if (i.Wanted) plan.SetWanted = false;
                    plan.Record = Disabled;
                    plan.Reason = "disabled in Task Manager; the setting follows";
                    break;
                default:
                    if (i.Wanted) plan.SetWanted = false;
                    plan.Record = Off;
                    plan.Reason = "not registered to start at sign-in; the setting follows";
                    break;
            }
            if (plan.Record == i.LastApplied) plan.Record = null;
            return plan;
        }

        // The setting written into the registry.
        static void Apply(ShellStartupPlan plan, ShellStartupInput i)
        {
            if (i.Wanted)
            {
                var desired = RunCommand(i.InstalledExe);
                if (!string.Equals(i.RunValue, desired, StringComparison.OrdinalIgnoreCase)) plan.WriteRun = desired;
                if (IsDisabled(i.Approved)) plan.WriteApproved = EnabledBytes();
                plan.Record = On;
            }
            else
            {
                if (i.RunValue != null) plan.DeleteRun = true;
                if (i.Approved != null) plan.DeleteApproved = true;
                plan.Record = Off;
            }
            if (plan.Record == i.LastApplied) plan.Record = null;
        }
    }

    // The registry side: HKCU only, nothing else.
    static class ShellStartupRegistry
    {
        public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        public const string ValueName = "Vaela";

        public static void Read(out string runValue, out byte[] approved)
        {
            runValue = null;
            approved = null;
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey, false))
            {
                var v = k == null ? null : k.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (v != null) runValue = v as string ?? v.ToString();
            }
            using (var k = Registry.CurrentUser.OpenSubKey(ApprovedKey, false))
            {
                var v = k == null ? null : k.GetValue(ValueName);
                if (v != null) approved = v as byte[] ?? new byte[0];
            }
        }

        public static void Apply(ShellStartupPlan p)
        {
            if (p.WriteRun != null || p.DeleteRun)
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (p.WriteRun != null) k.SetValue(ValueName, p.WriteRun, RegistryValueKind.String);
                    else k.DeleteValue(ValueName, false);
                }
            if (p.WriteApproved != null)
                using (var k = Registry.CurrentUser.CreateSubKey(ApprovedKey))
                    k.SetValue(ValueName, p.WriteApproved, RegistryValueKind.Binary);
            else if (p.DeleteApproved)
                using (var k = Registry.CurrentUser.OpenSubKey(ApprovedKey, true))
                    if (k != null) k.DeleteValue(ValueName, false);
        }
    }

    // Applies the rules when Vaela starts and whenever StartAtSignIn changes. UI thread.
    sealed class ShellStartupSync
    {
        bool lastWanted, attached;

        public void Start()
        {
            lastWanted = Config.Current.StartAtSignIn;
            try { Sync(ShellStartupTrigger.Start); }
            catch (Exception e) { Log.Error("Shell: start at sign-in", e); }
            Config.Changed += OnConfigChanged;
            attached = true;
        }

        public void Stop()
        {
            if (!attached) return;
            Config.Changed -= OnConfigChanged;
            attached = false;
        }

        // Any key: whichever key Settings raises, only a change of the value matters.
        void OnConfigChanged(string key)
        {
            try
            {
                bool wanted = Config.Current.StartAtSignIn;
                if (wanted == lastWanted) return;
                lastWanted = wanted;
                Sync(ShellStartupTrigger.OptionChanged);
            }
            catch (Exception e) { Log.Error("Shell: start at sign-in", e); }
        }

        void Sync(ShellStartupTrigger trigger)
        {
            var installed = ShellStartupRules.InstalledExe(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            var input = new ShellStartupInput
            {
                IsInstalledCopy = ShellStartupRules.IsInstalledCopy(Paths.Exe, installed),
                Trigger = trigger,
                Wanted = Config.Current.StartAtSignIn,
                LastApplied = Config.GetExtra(ShellStartupRules.StateKey),
                InstalledExe = installed
            };
            if (input.IsInstalledCopy)
            {
                string run;
                byte[] approved;
                ShellStartupRegistry.Read(out run, out approved);
                input.RunValue = run;
                input.Approved = approved;
            }
            var plan = ShellStartupRules.Decide(input);
            Log.Info("Start at sign-in: " + plan.Reason);
            if (plan.TouchesRegistry)
            {
                try { ShellStartupRegistry.Apply(plan); }
                catch (Exception e)
                {
                    Log.Error("Shell: changing the startup entry", e);
                    Services.Notify("Start at sign-in", "Vaela could not change its startup entry: " + e.Message);
                    return;
                }
            }
            if (plan.SetWanted.HasValue || plan.Record != null)
            {
                var setWanted = plan.SetWanted;
                var record = plan.Record;
                if (setWanted.HasValue) lastWanted = setWanted.Value;
                Config.Update(s =>
                {
                    if (setWanted.HasValue) s.StartAtSignIn = setWanted.Value;
                    if (record != null) s.Extra[ShellStartupRules.StateKey] = record;
                }, setWanted.HasValue ? "StartAtSignIn" : "Extra");
            }
        }
    }
}
