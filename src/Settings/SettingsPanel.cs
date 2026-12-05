// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Vaela.SettingsUi
{
    // Where the panel reads workspaces and monitors: the live services, or sample data for previews and tests.
    internal sealed class SettingsSource
    {
        public Func<IList<WorkspaceInfo>> Workspaces;
        public Func<IList<SettingsMonitor>> MonitorList;
        public Func<string> MonitorSetting;              // null: Config.Current.Monitors
        public Func<string, string> BackgroundOf;        // workspace id -> file path, or null if unknown
        public Func<string, ImageSource> StandInPicture; // previews: drawn instead of reading files
        public bool Live;                                // false: never touches services or media files

        public static SettingsSource CreateLive()
        {
            var s = new SettingsSource { Live = true };
            s.Workspaces = delegate { return Services.Wm.Workspaces; };
            s.MonitorList = delegate { return global::Vaela.Monitors.All.Select(SettingsMonitor.From).ToList(); };
            s.BackgroundOf = delegate (string id)
            {
                var w = Config.Workspace(id);
                return w != null ? (w.Background ?? "") : null;
            };
            return s;
        }
    }

    // The body of Vaela Settings: one scrolling column of cards, in upstream's order (Main.qml "Vaela
    // Settings"). Every control writes its setting at once, and Refresh() brings every control back in
    // step with Config, the workspaces and the monitors (the service calls it on Config.Changed).
    internal sealed partial class SettingsPanel
    {
        readonly SettingsSource source;
        readonly Window owner;
        readonly SettingsBinder binder = new SettingsBinder();
        readonly ScrollViewer scroll;
        readonly StackPanel column;
        readonly Dictionary<string, Border> cards = new Dictionary<string, Border>();
        readonly List<Action> commits = new List<Action>();          // text boxes save on focus loss, and on hide
        readonly List<SettingsThumbnail> thumbnails = new List<SettingsThumbnail>();
        IList<WorkspaceInfo> workspaceCache;                         // one snapshot per refresh
        bool refreshing, mediaLive, picking;
        string pendingSection;
        bool pendingFlash, scrollHooked;

        public SettingsPanel(SettingsSource source, Window owner)
        {
            this.source = source ?? SettingsSource.CreateLive();
            this.owner = owner;
            column = new StackPanel();   // the scroll viewer keeps upstream's 12 px clear for its bar
            scroll = Ui.Scroll(column);
            scroll.PanningMode = PanningMode.VerticalOnly;
            BuildLayout();
            BuildBackgrounds();
            BuildGestures();
            BuildGestureActions();
            BuildRadial();
            BuildMonitors();
            BuildWindowManagement();
            BuildShortcuts();
            BuildSystem();
            BuildStartup();
            Refresh();
        }

        public FrameworkElement Root { get { return scroll; } }
        public ScrollViewer Scroller { get { return scroll; } }
        public IEnumerable<string> SectionIds { get { return cards.Keys; } }
        public Border Card(string id) { Border b; return id != null && cards.TryGetValue(id, out b) ? b : null; }

        Border AddCard(string id, string subtitle, UIElement content)
        {
            var card = Ui.Card(SettingsSections.Title(id), subtitle, content);
            card.Background = Theme.SurfaceBrush;   // upstream Card: color Theme.surface on the panel
            AutomationProperties.SetName(card, SettingsSections.Title(id));
            cards[id] = card;
            column.Children.Add(card);
            return card;
        }

        // ---- Refresh -----------------------------------------------------------------------------------
        public void Refresh()
        {
            if (refreshing) return;
            refreshing = true;
            workspaceCache = null;
            try { binder.Refresh(); }
            finally { refreshing = false; workspaceCache = null; }
        }

        // ---- Data --------------------------------------------------------------------------------------
        IList<WorkspaceInfo> Workspaces()
        {
            if (refreshing && workspaceCache != null) return workspaceCache;
            IList<WorkspaceInfo> list = null;
            try { if (source.Workspaces != null) list = source.Workspaces(); }
            catch (Exception e) { Log.Error("Settings: reading workspaces", e); }
            List<WorkspaceInfo> result;
            if (list != null && list.Count > 0) result = list.Where(w => w != null && !string.IsNullOrEmpty(w.Id)).ToList();
            else result = new List<WorkspaceInfo>();
            if (result.Count == 0)
            {
                // No window manager: the configured workspaces, the first one current.
                var ws = Config.Current.Workspaces;
                for (int i = 0; i < ws.Count; i++)
                    result.Add(new WorkspaceInfo { Index = i, Id = ws[i].Id, Name = ws[i].Name, Layout = Layouts.Parse(ws[i].Layout), Current = i == 0, Background = ws[i].Background ?? "" });
            }
            if (refreshing) workspaceCache = result;
            return result;
        }

        WorkspaceInfo CurrentWorkspace()
        {
            var list = Workspaces();
            return list.FirstOrDefault(w => w.Current) ?? list.FirstOrDefault();
        }

        string BackgroundOf(WorkspaceInfo w)
        {
            string path = null;
            try { if (source.BackgroundOf != null) path = source.BackgroundOf(w.Id); }
            catch (Exception e) { Log.Error("Settings: reading a background", e); }
            return path ?? w.Background ?? "";
        }

        IList<SettingsMonitor> MonitorList()
        {
            try
            {
                var list = source.MonitorList != null ? source.MonitorList() : null;
                if (list != null) return list.Where(m => m != null).ToList();
            }
            catch (Exception e) { Log.Error("Settings: reading monitors", e); }
            return new List<SettingsMonitor>();
        }

        string MonitorSetting()
        {
            if (source.MonitorSetting != null) return source.MonitorSetting();
            return Config.Current.Monitors ?? SettingsMonitorRules.Primary;
        }

        // Dialogs hang off the window while it shows; in previews there is none.
        Window DialogOwner()
        {
            return owner != null && owner.IsVisible ? owner : null;
        }

        bool Ask(SettingsQuestion q)
        {
            return Ui.Confirm(DialogOwner(), q.Title, q.Message, q.Ok);
        }

        // ---- Control factories bound to settings ----------------------------------------------------------
        static void Check(IList<ToggleButton> group, ToggleButton on)
        {
            foreach (var t in group) SetChecked(t, t == on);
        }

        // Checks or unchecks from code. The template goes on first: the look animates Checked and
        // Unchecked on named template parts, which fail on a control whose template is not built yet
        // (the panel is filled before its window first shows).
        static void SetChecked(ToggleButton t, bool on)
        {
            if ((t.IsChecked == true) == on) return;
            t.ApplyTemplate();
            t.IsChecked = on;
        }

        // Refreshes and writes that failed (logged); previews and tests check there were none.
        public int Failures { get { return binder.Failures; } }
        public string LastFailure { get { return binder.LastFailure; } }

        CheckBox Switch(string what, Func<bool> get, Action<bool> set)
        {
            var c = Ui.Switch(get());
            RoutedEventHandler changed = delegate
            {
                var on = c.IsChecked == true;
                if (on == get()) return;
                binder.Write(delegate { set(on); }, what);
            };
            c.Checked += changed;
            c.Unchecked += changed;
            binder.OnRefresh(delegate
            {
                SetChecked(c, get());
            });
            AutomationProperties.SetName(c, what);
            return c;
        }

        FrameworkElement SwitchRow(string label, Func<bool> get, Action<bool> set)
        {
            return Ui.Row(label, Switch(label, get, set));
        }

        // A label, a slider and its value; moving the slider writes at every step, as upstream's onMoved.
        FrameworkElement SliderRow(string label, SettingsRange range, Func<int> get, Action<int> set, Func<int, string> format)
        {
            var slider = Ui.Slider(range.Min, range.Max, range.Step, range.Snap(get()));
            var row = Ui.SliderRow(label, slider, v => format(range.Snap(v)));
            slider.ValueChanged += delegate
            {
                var v = range.Snap(slider.Value);
                if (v == get()) return;
                binder.Write(delegate { set(v); }, label);
            };
            binder.OnRefresh(delegate
            {
                var v = range.Snap(get());
                if (Math.Abs(slider.Value - v) > 0.01) slider.Value = v;
            });
            AutomationProperties.SetName(slider, label);
            return row;
        }

        // A comma list of app names, saved on Enter or when the box loses focus.
        TextBox AppListBox(string label, Func<string> get, Action<string> set, string placeholder)
        {
            var box = Ui.TextBox(get() ?? "", placeholder);
            box.Width = 180;
            box.ToolTip = "Program names without .exe, separated by commas";
            Action commit = delegate
            {
                var v = SettingsAppList.Normalize(box.Text);
                if (v != (get() ?? "")) binder.Write(delegate { set(v); }, label);
                if (box.Text != v) { box.Text = v; box.CaretIndex = v.Length; }
            };
            box.LostKeyboardFocus += delegate { Services.Safe(commit, "Settings: " + label); };
            box.KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                Services.Safe(commit, "Settings: " + label);
            };
            commits.Add(commit);
            binder.OnRefresh(delegate
            {
                if (box.IsKeyboardFocusWithin) return;   // never overwrite what someone is typing
                var v = get() ?? "";
                if (box.Text != v) box.Text = v;
            });
            AutomationProperties.SetName(box, label);
            return box;
        }

        // ---- Sections: scrolling to one ------------------------------------------------------------------
        // Scrolls so the section's card is at the top (or as far as the column goes), once laid out.
        public void ScrollTo(string section, bool flash)
        {
            var id = SettingsSections.Normalize(section);
            if (id == null || !cards.ContainsKey(id)) return;
            pendingSection = id;
            pendingFlash = flash;
            if (TryScroll()) return;
            if (!scrollHooked) { scroll.LayoutUpdated += OnLayoutUpdated; scrollHooked = true; }
        }

        void OnLayoutUpdated(object sender, EventArgs e)
        {
            Services.Safe(delegate
            {
                if (!TryScroll()) return;
                scroll.LayoutUpdated -= OnLayoutUpdated;
                scrollHooked = false;
            }, "Settings: scrolling");
        }

        bool TryScroll()
        {
            if (pendingSection == null) return true;
            var card = Card(pendingSection);
            if (card == null) { pendingSection = null; return true; }
            if (scroll.ViewportHeight <= 0 || column.ActualHeight <= 0 || !card.IsArrangeValid || !column.IsAncestorOf(card)) return false;
            var y = card.TransformToAncestor(column).Transform(new Point(0, 0)).Y;
            scroll.ScrollToVerticalOffset(Math.Max(0, y));
            if (pendingFlash) SettingsLook.Flash(card);
            pendingSection = null;
            return true;
        }

        // The vertical offset that shows a section's card at the top (tests, previews).
        public double OffsetOf(string section)
        {
            var card = Card(SettingsSections.Normalize(section));
            if (card == null || !column.IsAncestorOf(card)) return 0;
            return card.TransformToAncestor(column).Transform(new Point(0, 0)).Y;
        }

        // ---- Window lifetime --------------------------------------------------------------------------------
        public void OnShown()
        {
            SetMediaLive(true);
        }

        // Another window took the keyboard: stop waiting for keys, so what is typed there is not
        // taken as a shortcut (the Input module records from a global hook).
        public void OnDeactivated()
        {
            StopRecording(true);
        }

        // The window hid: save typed text, stop waiting for keys, let go of video players.
        public void OnHidden()
        {
            foreach (var c in commits.ToArray()) Services.Safe(c, "Settings: saving on hide");
            StopRecording(true);
            SetMediaLive(false);
        }

        public void Close()
        {
            OnHidden();
            foreach (var t in thumbnails.ToArray()) t.SetLive(false);
            thumbnails.Clear();
            if (scrollHooked) { scroll.LayoutUpdated -= OnLayoutUpdated; scrollHooked = false; }
        }

        void SetMediaLive(bool on)
        {
            mediaLive = on && source.Live;
            foreach (var t in thumbnails.ToArray()) t.SetLive(mediaLive);
        }

        SettingsThumbnail NewThumbnail(string path)
        {
            var t = new SettingsThumbnail(path, source.StandInPicture);
            thumbnails.Add(t);
            if (mediaLive) t.SetLive(true);
            return t;
        }

        void ReleaseThumbnail(SettingsThumbnail t)
        {
            t.SetLive(false);
            thumbnails.Remove(t);
        }

        // ---- Backgrounds: the file picker ---------------------------------------------------------------------
        // Picks the workspace whose options the backgrounds card shows.
        public void SelectBackground(string workspaceId)
        {
            backgroundPick = workspaceId;
            Refresh();
        }

        // Upstream's "Choose…": a video or picture for one workspace.
        public void PickBackground(string workspaceId)
        {
            if (string.IsNullOrEmpty(workspaceId) || picking) return;
            picking = true;
            try
            {
                var path = Ui.PickFile(DialogOwner(), "Choose a background", SettingsMedia.Filter);
                if (string.IsNullOrEmpty(path)) return;
                backgroundPick = workspaceId;
                Config.SetBackground(workspaceId, path);
                Refresh();
            }
            catch (Exception e) { Log.Error("Settings: choosing a background", e); }
            finally { picking = false; }
        }

        // ---- Shortcuts: recording ---------------------------------------------------------------------------------
        string recordingId;   // the shortcut waiting for keys
        int recordingToken;

        public string RecordingId { get { return recordingId; } }

        void ToggleRecording(string id)
        {
            if (recordingId == id) { StopRecording(true); return; }
            StopRecording(true);
            recordingId = id;
            var token = ++recordingToken;
            RefreshShortcutRows();
            try
            {
                Services.Input.BeginRecording(delegate (string keys)
                {
                    // Off the Input module's call stack: the answer may open a dialog.
                    scroll.Dispatcher.BeginInvoke(new Action(delegate
                    {
                        Services.Safe(delegate { OnRecorded(token, id, keys); }, "Settings: recorded keys");
                    }));
                });
            }
            catch (Exception e)
            {
                Log.Error("Settings: recording a shortcut", e);
                recordingId = null;
                RefreshShortcutRows();
            }
        }

        void StopRecording(bool cancelInput)
        {
            if (recordingId == null) return;
            recordingId = null;
            recordingToken++;
            if (cancelInput) Services.Safe(delegate { Services.Input.CancelRecording(); }, "Settings: cancel recording");
            RefreshShortcutRows();
        }

        void OnRecorded(int token, string id, string keys)
        {
            if (token != recordingToken || recordingId != id) return;   // cancelled, or another shortcut since
            recordingId = null;
            recordingToken++;
            RefreshShortcutRows();
            RunPlan(SettingsShortcuts.Plan(id, keys, Config.ShortcutKeys(id), ShortcutStore.VaelaConflict, ExternalConflict));
        }

        // Upstream's reset button sets the default keys through the same clash check.
        void ResetShortcut(ShortcutDef def)
        {
            StopRecording(true);
            var plan = SettingsShortcuts.Plan(def.Id, def.DefaultKeys, Config.ShortcutKeys(def.Id), ShortcutStore.VaelaConflict, ExternalConflict);
            if (plan.Unchanged) { ShortcutStore.Reset(def.Id); return; }
            RunPlan(plan);
        }

        void RunPlan(SettingsShortcutPlan plan)
        {
            if (!plan.Acts) { RefreshShortcutRows(); return; }
            if (!SettingsShortcuts.Apply(plan, Ask)) RefreshShortcutRows();
        }

        static string ExternalConflict(string combo)
        {
            try { return Services.Input.ExternalConflict(combo); }
            catch (Exception e) { Log.Error("Settings: checking other programs' hotkeys", e); return null; }
        }

        // Previews: shows a row waiting for keys without asking the Input module.
        public void ShowRecordingState(string id)
        {
            recordingId = id;
            RefreshShortcutRows();
        }
    }
}
