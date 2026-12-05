// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Windows.Controls;

namespace Vaela.Shell
{
    // One line of the tray menu. Id "-" is a separator.
    public sealed class ShellMenuEntry
    {
        public string Id = "", Label = "", Icon = "", Keys = "";
        public bool Enabled = true;
        public bool IsSeparator { get { return Id == "-"; } }
    }

    // What the tray menu shows (pure, so it is testable):
    //   Vaela Settings      Win+Ctrl+S
    //   Quick Commands      F2
    //   ---
    //   Pause Vaela  /  Resume Vaela
    //   Show all windows
    //   ---
    //   Exit Vaela
    // The keys are left out while paused (the input hooks pass everything through then), and an
    // item whose module did not start is disabled rather than doing nothing.
    public static class ShellTrayMenuModel
    {
        public const string Settings = "settings", Commands = "commands", Pause = "pause", Resume = "resume",
            ShowAll = "show-all", Exit = "exit";

        public static List<ShellMenuEntry> Build(bool paused, bool settingsAvailable, bool commandsAvailable, string settingsKeys, string commandsKeys)
        {
            return new List<ShellMenuEntry> {
                Item(Settings, "Vaela Settings", "configure", paused ? "" : Keys(settingsKeys), settingsAvailable),
                Item(Commands, "Quick Commands", "search", paused ? "" : Keys(commandsKeys), commandsAvailable),
                new ShellMenuEntry { Id = "-" },
                paused ? Item(Resume, "Resume Vaela", "play", "", true) : Item(Pause, "Pause Vaela", "pause", "", true),
                Item(ShowAll, "Show all windows", "activities", "", true),
                new ShellMenuEntry { Id = "-" },
                Item(Exit, "Exit Vaela", "close", "", true) };
        }

        public static string Tooltip(bool paused) { return paused ? "Vaela (paused)" : "Vaela"; }

        // Whether a Services.* entry is a module's service rather than Core's stand-in (the no-op
        // implementations nested in Services, in place until a module assigns its own).
        public static bool IsAvailable(object service)
        {
            return service != null && service.GetType().DeclaringType != typeof(Services);
        }

        static string Keys(string keys) { return KeyCombo.Normalize(keys); }

        static ShellMenuEntry Item(string id, string label, string icon, string keys, bool enabled)
        {
            return new ShellMenuEntry { Id = id, Label = label, Icon = icon, Keys = keys ?? "", Enabled = enabled };
        }
    }

    // The tray menu as a WPF ContextMenu in Vaela's look (Ui.Menu / Ui.MenuItem).
    static class ShellTrayMenu
    {
        public static ContextMenu Build(IList<ShellMenuEntry> entries, Action<string> run)
        {
            var menu = Ui.Menu();
            foreach (var e in entries)
            {
                if (e.IsSeparator) { menu.Items.Add(new Separator()); continue; }
                var id = e.Id;
                var item = Ui.MenuItem(e.Label, e.Icon, run == null ? null : new Action(delegate { run(id); }));
                item.IsEnabled = e.Enabled;
                if (!string.IsNullOrEmpty(e.Keys)) item.InputGestureText = e.Keys;
                menu.Items.Add(item);
            }
            return menu;
        }
    }
}
