// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Vaela
{
    // Process-wide lifetime: module start/stop, exit, and commands from a second instance.
    public static class AppHost
    {
        static readonly List<IVaelaModule> modules = new List<IVaelaModule>();
        public static IList<IVaelaModule> Modules { get { return modules.AsReadOnly(); } }
        public static bool ShuttingDown { get; private set; }
        public static string Version { get { return typeof(AppHost).Assembly.GetName().Version.ToString(3); } }

        internal static void StartModules()
        {
            var types = typeof(AppHost).Assembly.GetTypes()
                .Where(t => typeof(IVaelaModule).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface && t.GetConstructor(Type.EmptyTypes) != null);
            var found = new List<IVaelaModule>();
            foreach (var t in types)
            {
                try { found.Add((IVaelaModule)Activator.CreateInstance(t)); }
                catch (Exception e) { Log.Error("Creating module " + t.Name, e); }
            }
            foreach (var m in found.OrderBy(m => m.Order))
            {
                try { m.Start(); modules.Add(m); Log.Info("Started " + m.Name); }
                catch (Exception e) { Log.Error("Module " + m.Name + " failed to start", e); }
            }
        }

        static void StopModules()
        {
            for (int i = modules.Count - 1; i >= 0; i--)
            {
                try { modules[i].Stop(); Log.Info("Stopped " + modules[i].Name); }
                catch (Exception e) { Log.Error("Module " + modules[i].Name + " failed to stop", e); }
            }
            modules.Clear();
        }

        // Stops every module, shows any window Vaela hid, and ends the process. UI thread.
        public static void Exit()
        {
            if (ShuttingDown) return;
            ShuttingDown = true;
            Log.Info("Exiting");
            StopModules();
            HiddenWindows.RestoreAll();
            ParkedWindows.RestoreAll();   // normally none: the window manager brings its columns back when it stops
            var app = Application.Current;
            if (app != null) app.Shutdown();
        }

        // Last resort when the session ends or the process is about to die: shows hidden windows and
        // brings parked ones back on screen.
        internal static void Emergency(string why)
        {
            try { Log.Warn("Emergency restore: " + why); } catch { }
            try { HiddenWindows.RestoreAll(); } catch { }
            try { ParkedWindows.RestoreAll(); } catch { }
        }

        // Commands from "Vaela.exe --settings" etc. while Vaela is already running. UI thread.
        // Anything else (a newer Vaela's command, a stray message) is logged and ignored.
        public static void HandleCommand(string command)
        {
            var c = Ipc.Normalize(command);
            Log.Info("Command: " + (c ?? "(none)"));
            switch (c)
            {
                case "exit": Exit(); break;
                case "commands": Services.Commands.Show(); break;
                case "radial": Actions.Run("radial", IntPtr.Zero); break;
                case "show-all-windows": Services.Wm.ShowAllWindows(); HiddenWindows.RestoreAll(); break;
                case "settings": Services.Settings.Show(null); break;
                default: Log.Warn("Unknown command ignored"); break;
            }
        }
    }

    // A message-only window through which a second "Vaela.exe ..." passes its command to the running one.
    static class Ipc
    {
        const string Title = "Vaela.Windows.Ipc";
        // dwData of Vaela's WM_COPYDATA ("VAEL"). Only messages carrying it are commands: the window
        // also takes messages from less privileged processes (see Listen), and anything else that
        // reaches it is refused. Not a secret, just a filter.
        internal static readonly IntPtr Magic = new IntPtr(0x5641454C);
        static HwndSource source;

        public static void Listen(Action<string> handler)
        {
            var p = new HwndSourceParameters(Title) { ParentWindow = Native.HWND_MESSAGE, WindowStyle = 0 };
            source = new HwndSource(p);
            // A Vaela started as administrator still takes the commands of a normal "Vaela.exe --exit"
            // (the scripts', the Start menu's): Windows drops messages from a less privileged process
            // unless the window allows them. Only then: a Vaela with normal rights gets its commands
            // from processes with the same rights, and the filter would only let sandboxed (low
            // integrity) programs reach it too.
            if (RunsElevated() && !Native.ChangeWindowMessageFilterEx(source.Handle, (uint)Native.WM_COPYDATA, Native.MSGFLT_ALLOW, IntPtr.Zero))
                Log.Warn("IPC: commands from less privileged processes are not allowed (error " + Marshal.GetLastWin32Error() + ")");
            source.AddHook(delegate (IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
            {
                if (msg != Native.WM_COPYDATA) return IntPtr.Zero;
                handled = true;
                string text = null;
                try
                {
                    var cds = (COPYDATASTRUCT)Marshal.PtrToStructure(lParam, typeof(COPYDATASTRUCT));
                    text = Accept(cds.dwData, cds.lpData, cds.cbData);
                }
                catch (Exception e) { Log.Error("IPC", e); }
                if (text == null) return IntPtr.Zero;   // not a Vaela command: refused
                Services.OnUi(delegate { handler(text); });
                return new IntPtr(1);
            });
        }

        // Whether this process runs as administrator (elevated). Unknown counts as yes, so an elevated
        // Vaela never loses the scripts' commands over it.
        static bool RunsElevated()
        {
            try
            {
                using (var id = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch (Exception e) { Log.Error("IPC: checking for administrator rights", e); return true; }
        }

        // The command a WM_COPYDATA carries, or null when it is not a Vaela command (no Magic, no text).
        internal static string Accept(IntPtr dwData, IntPtr data, int cbData)
        {
            return dwData == Magic ? Decode(data, cbData) : null;
        }

        // The command in a WM_COPYDATA buffer of cbData bytes (UTF-16): cut at the first NUL (senders
        // may count the terminating one), trimmed, lower case. Null when there is none.
        internal static string Decode(IntPtr data, int cbData)
        {
            if (data == IntPtr.Zero || cbData < 2) return null;
            return Normalize(Marshal.PtrToStringUni(data, Math.Min(cbData / 2, 256)));
        }

        internal static string Normalize(string text)
        {
            if (text == null) return null;
            int z = text.IndexOf('\0');
            if (z >= 0) text = text.Substring(0, z);
            text = text.Trim().ToLowerInvariant();
            return text.Length == 0 ? null : text;
        }

        // The running Vaela's command window, or IntPtr.Zero when none runs (in this session).
        public static IntPtr Find() { return Native.FindWindowEx(Native.HWND_MESSAGE, IntPtr.Zero, null, Title); }

        // Hands a command to the running Vaela. True when it took it; false when none runs, it did not
        // answer within 5 s (hung), or it refused the command.
        public static bool Send(string command)
        {
            var target = Find();
            if (target == IntPtr.Zero) return false;
            var data = Marshal.StringToHGlobalUni(command);
            try
            {
                // Without the terminating NUL, so a receiver that keeps every unit it is given (Vaela
                // before 2026-12-05) reads the command exactly too.
                var cds = new COPYDATASTRUCT { dwData = Magic, cbData = command.Length * 2, lpData = data };
                // A hung Vaela must not hang this process too: --show-all-windows then rescues on its own.
                IntPtr result;
                return Native.SendMessageTimeout(target, Native.WM_COPYDATA, IntPtr.Zero, ref cds, Native.SMTO_ABORTIFHUNG, 5000, out result) != IntPtr.Zero
                    && result == new IntPtr(1);
            }
            finally { Marshal.FreeHGlobal(data); }
        }
    }

    static class Program
    {
        [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);

        [STAThread]
        static int Main(string[] args)
        {
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { } // per-monitor v2 (the manifest says so too)
            var first = args.Length > 0 ? args[0].ToLowerInvariant() : "";

            if (first == "--selftest") return SelfTest.Run(args.Length > 1 ? args[1] : null);
            if (first == "--render")
            {
                var app0 = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                Ui.Initialize(app0);
                return SelfTest.Render(args.Length > 1 ? args[1] : "previews", args.Length > 2 ? args[2] : null);
            }
            if (first == "--show-all-windows") return ShowAllWindows();

            var command = first == "--exit" ? "exit" : first == "--commands" ? "commands" : first == "--radial" ? "radial" : "settings";
            bool createdNew;
            Mutex mutex;
            try { mutex = CreateSingleInstanceMutex(out createdNew); }
            catch (UnauthorizedAccessException e)
            {
                // A Vaela this process may not even open the mutex of runs (another user's, as
                // administrator): hand it the command if it takes it, and touch nothing else.
                Log.Warn("Another Vaela runs with other rights (" + e.Message + ")");
                if (!Ipc.Send(command))
                {
                    Log.Warn("It did not take the command " + command);
                    if (command == "settings")
                        MessageBox.Show("Vaela is already running with other rights (as administrator, say), and it did not answer. Use its icon in the notification area.",
                                        "Vaela", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                return 0;
            }
            using (mutex)
            {
                if (!createdNew)
                {
                    if (!Ipc.Send(command)) Log.Warn("The running Vaela did not take the command " + command);
                    return 0;
                }
                if (first == "--exit") return 0;
                return Run(args);
            }
        }

        const string MutexName = @"Local\Vaela.Windows.SingleInstance";

        // The single-instance mutex. This user's other processes may open it even when this one runs
        // as administrator, so a normal second Vaela.exe (the Start menu's, the scripts' --exit) finds
        // it and hands over its command instead of failing on it.
        static Mutex CreateSingleInstanceMutex(out bool createdNew)
        {
            var security = new MutexSecurity();
            var user = WindowsIdentity.GetCurrent().User;
            if (user != null) security.AddAccessRule(new MutexAccessRule(user, MutexRights.FullControl, AccessControlType.Allow));
            return new Mutex(true, MutexName, out createdNew, security);
        }

        // Whether a Vaela runs in this session, answering or not.
        static bool InstanceRunning()
        {
            if (Ipc.Find() != IntPtr.Zero) return true;
            try
            {
                Mutex m;
                if (!Mutex.TryOpenExisting(MutexName, MutexRights.Synchronize, out m)) return false;
                m.Dispose();
                return true;
            }
            catch (UnauthorizedAccessException) { return true; }   // it exists; a more privileged Vaela's
            catch (Exception e) { Log.Error("Looking for a running Vaela", e); return false; }
        }

        // "Vaela.exe --show-all-windows" (also the uninstaller's rescue). A running Vaela shows its
        // windows itself. This process also shows what hidden.json lists, in case that one is hung or
        // gone, and, when no Vaela took the command, brings back the windows wm-parked.json lists.
        // A Vaela that still runs (hung) keeps wm-parked.json: it may park those windows again and
        // only writes the file when a window's parked state changes. Exit code 0; 2 when some
        // recorded windows could not be brought back now (their records stay for a later try);
        // 1 on an error, such as a rescue file that could not be read (it is left as it was).
        static int ShowAllWindows()
        {
            try
            {
                bool answered = Ipc.Send("show-all-windows");
                bool running = answered || InstanceRunning();
                HiddenWindows.RestoreAll();
                if (!answered) ParkedWindows.RestoreAll(running);
                int code = RescueExitCode(answered, HiddenWindows.LastReadFailed, !answered && ParkedWindows.LastReadFailed,
                                          HiddenWindows.Pending, answered ? 0 : ParkedWindows.Pending);
                if (code == 1) Log.Warn("--show-all-windows: a rescue file could not be read; it is left as it was");
                if (code == 2) Log.Warn("--show-all-windows: some recorded windows could not be brought back now");
                return code;
            }
            catch (Exception e) { Log.Error("--show-all-windows", e); return 1; }
        }

        // --show-all-windows' exit code. answered: a running Vaela took the command, so it brings back
        // what it hid itself, and a file this process could not read is not this process's to report.
        internal static int RescueExitCode(bool answered, bool hiddenUnread, bool parkedUnread, int hiddenLeft, int parkedLeft)
        {
            if (!answered && (hiddenUnread || parkedUnread)) return 1;
            return hiddenLeft + parkedLeft > 0 ? 2 : 0;
        }

        // How often, and how far apart, the start tries again to read a rescue file another program holds.
        const int RescueRetries = 5, RescueRetryMs = 200;

        static int Run(string[] args)
        {
            AppDomain.CurrentDomain.UnhandledException += delegate (object s, UnhandledExceptionEventArgs e)
            {
                // First of all (this handler runs before the modules'): a dying process no longer
                // rewrites wm-parked.json, so a column being parked right now keeps its record.
                if (e.IsTerminating) ParkedWindows.Frozen = true;
                Log.Error("Unhandled exception (terminating: " + e.IsTerminating + ")", e.ExceptionObject as Exception);
                if (e.IsTerminating) AppHost.Emergency("crash");
            };
            System.Windows.Forms.Application.EnableVisualStyles();
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            int recentErrors = 0;
            var errorWindow = DateTime.UtcNow;
            app.DispatcherUnhandledException += delegate (object s, DispatcherUnhandledExceptionEventArgs e)
            {
                Log.Error("UI thread exception", e.Exception);
                e.Handled = true;
                if ((DateTime.UtcNow - errorWindow).TotalSeconds > 10) { errorWindow = DateTime.UtcNow; recentErrors = 0; }
                if (++recentErrors > 25) { Log.Warn("Too many errors; exiting"); AppHost.Exit(); }
            };
            app.SessionEnding += delegate { AppHost.Emergency("session ending"); AppHost.Exit(); };
            Services.Ui = app.Dispatcher;
            Log.Info("Vaela for Windows " + AppHost.Version + " starting");
            Ui.Initialize(app);
            Config.Load();
            HiddenWindows.RestoreAll(); // anything left hidden by a crash
            // A rescue file another program holds just now (a virus scan, a backup) is tried again up
            // to 5 times, 200 ms apart, as Config.Load reads vaela.json: nothing is hidden or parked
            // yet, so the wait holds nothing up. One that still cannot be read is not written over,
            // and nothing that needs it happens, until it can be (RescueWriteBlock).
            for (int i = 0; i < RescueRetries && HiddenWindows.LastReadHeld; i++) { Thread.Sleep(RescueRetryMs); HiddenWindows.RestoreAll(); }
            Monitors.Refresh();
            ParkedWindows.RestoreAll(); // and anything left parked off the desktop
            for (int i = 0; i < RescueRetries && ParkedWindows.LastReadHeld; i++) { Thread.Sleep(RescueRetryMs); ParkedWindows.RestoreAll(); }
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += delegate { Services.OnUi(Monitors.Refresh); };
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += delegate (object s, Microsoft.Win32.UserPreferenceChangedEventArgs e)
            {
                if (e.Category == Microsoft.Win32.UserPreferenceCategory.Desktop || e.Category == Microsoft.Win32.UserPreferenceCategory.General)
                    Services.OnUi(Monitors.Refresh);
            };
            Ipc.Listen(AppHost.HandleCommand);
            app.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate
            {
                AppHost.StartModules();
                var first = args.Length > 0 ? args[0].ToLowerInvariant() : "";
                if (first == "--settings") Services.Settings.Show(null);
            }));
            app.Run();
            AppHost.Emergency("exit");
            return 0;
        }
    }
}
