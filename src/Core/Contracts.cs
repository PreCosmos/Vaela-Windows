// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;

namespace Vaela
{
    // ---------------------------------------------------------------------------------------------
    // Module system. Every module (src\<Module>\) has one class implementing IVaelaModule with a
    // public parameterless constructor. Program finds them by reflection, starts them in Order on
    // the UI thread, and stops them in reverse order. A module publishes its service by assigning
    // the matching Services.* property in Start(). Modules only talk to each other through the
    // interfaces below (and the static helpers in Core), so any one module compiles with Core alone.
    // ---------------------------------------------------------------------------------------------
    public interface IVaelaModule
    {
        int Order { get; }   // Wm 10, Backgrounds 20, Input 30, Radial 40, Panels 50, Settings 60, Shell 70
        string Name { get; }
        void Start();        // UI thread. Throwing is logged and the module is skipped.
        void Stop();         // UI thread, on exit. Must undo everything visible (show hidden windows, unhook...).
    }

    public enum LayoutMode { Float, Tiling, Scrollable }

    public static class Layouts
    {
        public static readonly LayoutMode[] All = { LayoutMode.Float, LayoutMode.Tiling, LayoutMode.Scrollable };

        // The names Vaela shows and stores: "Float", "Auto Tiling", "Scrollable".
        public static string Name(LayoutMode m)
        {
            switch (m) { case LayoutMode.Tiling: return "Auto Tiling"; case LayoutMode.Scrollable: return "Scrollable"; default: return "Float"; }
        }
        public static LayoutMode Parse(string s)
        {
            if (s == "Auto Tiling" || s == "Tiling") return LayoutMode.Tiling;
            if (s == "Scrollable") return LayoutMode.Scrollable;
            return LayoutMode.Float;
        }
        // Icon names for Icons.Create (upstream: window, view-grid, view-split-left-right).
        public static string Icon(LayoutMode m)
        {
            switch (m) { case LayoutMode.Tiling: return "view-grid"; case LayoutMode.Scrollable: return "view-split-left-right"; default: return "window"; }
        }
        public static LayoutMode Next(LayoutMode m) { return All[((int)m + 1) % 3]; }
    }

    // A snapshot of one workspace for UI. Index is its 0-based position; Id is stable (config keys).
    public sealed class WorkspaceInfo
    {
        public int Index;
        public string Id;
        public string Name;
        public LayoutMode Layout;
        public bool Current;
        public List<string> WindowTitles = new List<string>(); // app windows on it, in workspace order
        public string Background = "";                         // file path, or "" for none
        public int WindowCount { get { return WindowTitles.Count; } }
    }

    // ----- Window manager (src\Wm) -----------------------------------------------------------------
    public interface IWindowManager
    {
        // Workspaces, layouts, window lists or titles changed. Coalesced; raised on the UI thread.
        event Action Changed;
        // After a switch has shown/hidden windows. Args: from index, to index. UI thread.
        event Action<int, int> WorkspaceSwitched;
        // Any app window appeared, disappeared, moved, resized, (un)minimized or changed focus.
        // Coalesced (~60 ms). Backgrounds use it for their pause rules. UI thread.
        event Action WindowsChanged;

        IList<WorkspaceInfo> Workspaces { get; }   // fresh snapshot each call
        int Current { get; }
        void SwitchTo(int index);
        int Add(string name);                      // appends; null/empty name -> "Workspace"; returns its index
        void Remove(int index);                    // ignored when only one is left; its windows move to a neighbour
        void Rename(int index, string name);       // trimmed, max 80 chars, empty ignored
        LayoutMode GetLayout(int index);
        void SetLayout(int index, LayoutMode mode);
        void SendToWorkspace(IntPtr hwnd, int index);

        // Window/layout actions, upstream ids: previous, next, send-next, send-previous, cycle-layout,
        // focus-next, focus-previous, column-left, column-right, widen, narrow, taller, shorter,
        // close, minimize, maximize. target: the window under a gesture stroke, or IntPtr.Zero for
        // the last active app window. Returns false if the action id is not a window-manager action.
        bool Run(string action, IntPtr target);

        void Arrange();                            // schedule a relayout of the current workspace
        void ShowAllWindows();                     // rescue: unhide every window Vaela hid, on all workspaces
    }

    // ----- Input hooks (src\Input) -----------------------------------------------------------------
    public interface IInput
    {
        // Settings records a shortcut: the next key combination (in canonical KeyCombo text) is
        // passed to done on the UI thread. Esc alone -> done(null) (cancelled); Backspace alone ->
        // done("") (remove the shortcut). While recording, the keys do nothing else.
        // done runs exactly once, on the UI thread: CancelRecording(), a second BeginRecording(),
        // a session lock and the module stopping also end a pending recording with done(null),
        // which callers treat as a normal end.
        void BeginRecording(Action<string> done);
        void CancelRecording();
        bool IsRecording { get; }
        // Whether something outside Vaela answers to this combination (KeyCombo text), UI thread:
        // "Windows: <what>" for a key Windows itself handles (Input's InputConflicts.Reserved table,
        // e.g. "Windows: Show the desktop"), "Used by another app" when another program has
        // registered it as a global hotkey (probed with RegisterHotKey), otherwise null. Settings
        // relies on the "Windows: " prefix to tell the two apart.
        string ExternalConflict(string combo);
        // The right button is held for a gesture stroke or the radial menu hold. Vaela withholds
        // that press, so GetAsyncKeyState may not show the button as down; edge panels use this so
        // a stroke ending at a screen edge does not open them. Any thread.
        bool GestureActive { get; }
    }

    // ----- Radial menu (src\Radial) ----------------------------------------------------------------
    // Coordinates are physical screen pixels (the process is per-monitor DPI aware).
    public interface IRadialMenu
    {
        bool IsOpen { get; }
        void Open(int x, int y, bool sticky);  // sticky: opened from the keyboard, picks with a left click
        void Hover(int x, int y);              // pointer moved while the right button is still held
        void Release(int x, int y);            // right button released: launch the item under it;
                                               // anywhere else the menu stays open (sticky) and
                                               // waits for a left click on an item
        void Dismiss();                        // close without launching (Esc, Shift pressed, lock)
        void OpenEditor();                     // "Customize radial menu…"
    }

    // ----- Quick Commands, workspace bar, layout switch (src\Panels) -------------------------------
    public interface IQuickCommands
    {
        bool IsOpen { get; }
        void Show();   // on Monitors.HomeMonitor()
        void Hide();
    }

    // ----- Vaela Settings (src\Settings) -----------------------------------------------------------
    public interface ISettingsUi
    {
        // section: null, "layout", "backgrounds", "gestures", "radial", "monitors",
        // "window-management", "shortcuts", "system", "startup".
        void Show(string section);
        void ChooseBackground(int workspaceIndex);   // Settings opened with the file picker for that workspace
    }

    // ----- Workspace backgrounds (src\Backgrounds) -------------------------------------------------
    public interface IBackgrounds
    {
        void Reload();   // re-read Config and re-apply (normally it listens to Config.Changed itself); also
                         // forgets failures and tries drawing behind the desktop icons again at once
    }

    // ----- Tray icon and notifications (src\Shell) -------------------------------------------------
    public interface INotifier
    {
        void Notify(string title, string text);   // a short, unobtrusive message (tray balloon / toast)
    }
}
