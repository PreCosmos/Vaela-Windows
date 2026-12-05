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
    // The cards of Vaela Settings, in upstream's order and wording (Main.qml 491-795), with Windows
    // wording where Plasma's means nothing here.
    internal sealed partial class SettingsPanel
    {
        const string GesturesText =
            "Hold the right button still for the radial menu, move onto an item and release to open it. " +
            "A quick right-click opens the app's own menu. Draw with the right button for gestures. Shift + right-click skips Vaela. " +
            "Apps in the first list always get the right button; apps in the second keep it while their 3D view steers the camera, " +
            "and gestures work in the rest of their window.";

        // ---- Window layout -----------------------------------------------------------------------------------
        void BuildLayout()
        {
            var body = new StackPanel();
            var segments = new List<ToggleButton>();
            foreach (var mode in Layouts.All)
            {
                var m = mode;
                var t = SettingsLook.Toggle(Layouts.Name(m), Layouts.Icon(m));
                t.Click += delegate
                {
                    Check(segments, t);
                    Services.Safe(delegate { Services.Wm.SetLayout(Services.Wm.Current, m); }, "Settings: layout");
                };
                AutomationProperties.SetName(t, Layouts.Name(m));
                segments.Add(t);
            }
            body.Children.Add(SettingsLook.ButtonRow(segments));
            var gap = SliderRow("Gap between windows", SettingsRange.Gap, delegate { return Config.Current.Gap; },
                delegate (int v) { Config.Update(s => s.Gap = v, "Gap"); }, SettingsFormat.Pixels);
            gap.Margin = new Thickness(0, 10, 0, 0);
            body.Children.Add(gap);
            binder.OnRefresh(delegate
            {
                var current = CurrentWorkspace();
                var layout = current != null ? current.Layout : LayoutMode.Float;
                for (int i = 0; i < segments.Count; i++) SetChecked(segments[i], Layouts.All[i] == layout);
            });
            AddCard("layout", "Applies to the current workspace.", body);
        }

        // ---- Backgrounds --------------------------------------------------------------------------------------
        sealed class BackgroundRow
        {
            public string Id;
            public SettingsThumbnail Thumb;
            public TextBlock Name;
        }

        readonly List<BackgroundRow> backgroundRows = new List<BackgroundRow>();
        StackPanel backgroundList;
        TextBlock optionsTitle;
        string backgroundSignature, backgroundPick, targetId;

        BackgroundOptions TargetOptions()
        {
            return Config.OptionsFor(targetId ?? "");
        }

        void SetTargetOption(string key, object value)
        {
            if (targetId != null) Config.SetBackgroundOption(targetId, key, value);
        }

        void BuildBackgrounds()
        {
            var body = new StackPanel();
            backgroundList = new StackPanel();
            body.Children.Add(backgroundList);
            // First in the refresh order: the options below read the workspace it resolves.
            binder.OnRefresh(RefreshBackgroundRows);

            var head = new Grid { Margin = new Thickness(0, 14, 0, 2) };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            optionsTitle = SettingsLook.SubHeading("Options");
            head.Children.Add(optionsTitle);
            var copy = Ui.Button("Use these on every workspace", "edit-copy", ButtonKind.Flat);
            copy.MinHeight = 28; copy.Height = 28;
            AutomationProperties.SetName(copy, "Use these options on every workspace");
            copy.Click += delegate
            {
                Services.Safe(delegate { if (targetId != null) Config.CopyBackgroundOptions(targetId); }, "Settings: copy background options");
            };
            Grid.SetColumn(copy, 1);
            head.Children.Add(copy);
            body.Children.Add(head);

            var fills = new[] { "fill", "fit", "stretch" };
            var fillNames = new[] { "Fill", "Fit", "Stretch" };
            var fillIcons = new[] { "zoom-fit-best", "zoom-original", "transform-scale" };   // upstream's, where Icons draws them
            var fillSegments = new List<ToggleButton>();
            var fillBar = new StackPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i < fills.Length; i++)
            {
                var value = fills[i];
                var t = SettingsLook.Toggle(fillNames[i], Icons.Has(fillIcons[i]) ? fillIcons[i] : null);
                t.MinWidth = 72; t.MinHeight = 30; t.Height = 30;
                AutomationProperties.SetName(t, fillNames[i]);
                t.Margin = new Thickness(i == 0 ? 0 : 6, 0, 0, 0);
                t.Click += delegate
                {
                    Check(fillSegments, t);
                    Services.Safe(delegate { SetTargetOption("fill", value); }, "Settings: scaling");
                };
                fillSegments.Add(t);
                fillBar.Children.Add(t);
            }
            body.Children.Add(Ui.Row("Scaling", fillBar));
            binder.OnRefresh(delegate
            {
                var fill = TargetOptions().Fill;
                for (int i = 0; i < fills.Length; i++) SetChecked(fillSegments[i], fills[i] == fill);
            });

            body.Children.Add(SwitchRow("Mute", delegate { return TargetOptions().Muted; }, delegate (bool v) { SetTargetOption("muted", v); }));
            var volume = SliderRow("Volume", SettingsRange.Volume, delegate { return TargetOptions().Volume; },
                delegate (int v) { SetTargetOption("volume", v); }, SettingsFormat.Percent);
            body.Children.Add(volume);
            binder.OnRefresh(delegate
            {
                var muted = TargetOptions().Muted;
                volume.IsEnabled = !muted;
                volume.Opacity = muted ? 0.5 : 1;
            });
            body.Children.Add(SliderRow("Playback speed", SettingsRange.Speed, delegate { return TargetOptions().Speed; },
                delegate (int v) { SetTargetOption("speed", v); }, SettingsFormat.Speed));
            body.Children.Add(SliderRow("Dim", SettingsRange.Dim, delegate { return TargetOptions().Dim; },
                delegate (int v) { SetTargetOption("dim", v); }, SettingsFormat.Percent));
            body.Children.Add(SliderRow("Blur", SettingsRange.Blur, delegate { return TargetOptions().Blur; },
                delegate (int v) { SetTargetOption("blur", v); }, SettingsFormat.Percent));

            var all = SettingsLook.SubHeading("All workspaces");
            all.Margin = new Thickness(0, 14, 0, 2);
            body.Children.Add(all);
            body.Children.Add(SliderRow("Crossfade between workspaces", SettingsRange.Transition, delegate { return Config.Current.BackgroundTransition; },
                delegate (int v) { Config.Update(s => s.BackgroundTransition = v, "BackgroundTransition"); }, SettingsFormat.ShortSeconds));
            body.Children.Add(SwitchRow("Pause videos while windows cover the screen", delegate { return Config.Current.PauseWhenCovered; },
                delegate (bool v) { Config.Update(s => s.PauseWhenCovered = v, "PauseWhenCovered"); }));
            body.Children.Add(SwitchRow("Pause videos while any window is open", delegate { return Config.Current.PauseWhenWindows; },
                delegate (bool v) { Config.Update(s => s.PauseWhenWindows = v, "PauseWhenWindows"); }));
            // Upstream asks the inverse of KeepAudible: off by default, so a video you listen to keeps playing.
            body.Children.Add(SwitchRow("Pause videos even when their sound is on", delegate { return !Config.Current.KeepAudible; },
                delegate (bool v) { Config.Update(s => s.KeepAudible = !v, "KeepAudible"); }));
            body.Children.Add(SwitchRow("Pause videos on battery", delegate { return Config.Current.PauseOnBattery; },
                delegate (bool v) { Config.Update(s => s.PauseOnBattery = v, "PauseOnBattery"); }));

            AddCard("backgrounds", "A video or picture for each workspace. Workspaces without one keep your Windows wallpaper. " +
                                   "Click a workspace to change its options.", body);
        }

        void RefreshBackgroundRows()
        {
            var list = Workspaces();
            var signature = string.Join("\n", list.Select(w => w.Id + "\t" + w.Name + "\t" + BackgroundOf(w)).ToArray());
            if (signature != backgroundSignature)
            {
                backgroundSignature = signature;
                RebuildBackgroundRows(list);
            }
            var target = SettingsMedia.Target(list, backgroundPick);
            targetId = target != null ? target.Id : null;
            foreach (var r in backgroundRows)
            {
                bool on = r.Id == targetId;
                r.Thumb.SetSelected(on);
                r.Name.Foreground = on ? Theme.AccentBrush : Theme.TextBrush;
                r.Name.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
            optionsTitle.Text = target != null ? "Options for " + target.Name : "Options";
        }

        void RebuildBackgroundRows(IList<WorkspaceInfo> list)
        {
            // Unchanged previews are kept, so a video is not opened again for a rename.
            var keep = new Dictionary<string, SettingsThumbnail>();
            foreach (var r in backgroundRows) keep[r.Id + "\t" + r.Thumb.MediaPath] = r.Thumb;
            backgroundRows.Clear();
            foreach (var row in backgroundList.Children.OfType<Grid>()) row.Children.Clear();
            backgroundList.Children.Clear();
            foreach (var w in list)
            {
                var path = BackgroundOf(w);
                SettingsThumbnail thumb;
                var key = w.Id + "\t" + path;
                if (keep.TryGetValue(key, out thumb)) keep.Remove(key);
                else thumb = NewThumbnail(path);
                backgroundList.Children.Add(BackgroundRowFor(w, path, thumb, backgroundRows.Count == 0));
            }
            foreach (var t in keep.Values) ReleaseThumbnail(t);
        }

        Grid BackgroundRowFor(WorkspaceInfo w, string path, SettingsThumbnail thumb, bool first)
        {
            var id = w.Id;
            var row = new Grid { Margin = new Thickness(0, first ? 0 : 10, 0, 0), Background = Brushes.Transparent };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            // Fixed, so every row's Choose… lines up whether or not it has the two icon buttons.
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });

            thumb.Cursor = Cursors.Hand;
            row.Children.Add(thumb);

            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            var name = Ui.Text(w.Name, TextKind.Body);
            name.TextWrapping = TextWrapping.NoWrap; name.TextTrimming = TextTrimming.CharacterEllipsis;
            texts.Children.Add(name);
            var file = Ui.Text(SettingsMedia.FileLabel(path), TextKind.Small);
            file.TextWrapping = TextWrapping.NoWrap; file.TextTrimming = TextTrimming.CharacterEllipsis;
            file.Margin = new Thickness(0, 2, 0, 0);
            if (path != "") file.ToolTip = path;
            texts.Children.Add(file);
            Grid.SetColumn(texts, 1);
            row.Children.Add(texts);

            var choose = Ui.Button("Choose…", "document-open", ButtonKind.Normal);
            choose.VerticalAlignment = VerticalAlignment.Center;
            choose.Click += delegate { Services.Safe(delegate { PickBackground(id); }, "Settings: choose a background"); };
            AutomationProperties.SetName(choose, "Choose a background for " + w.Name);
            Grid.SetColumn(choose, 2);
            row.Children.Add(choose);

            if (path != "")
            {
                var everywhere = Ui.IconButton("edit-copy", "Use for all workspaces");
                everywhere.Width = 30; everywhere.VerticalAlignment = VerticalAlignment.Center;
                everywhere.Margin = new Thickness(4, 0, 0, 0);
                everywhere.Click += delegate
                {
                    Services.Safe(delegate { Config.Update(s => { foreach (var ws in s.Workspaces) ws.Background = path; }, "Backgrounds"); }, "Settings: background everywhere");
                };
                AutomationProperties.SetName(everywhere, "Use for all workspaces");
                Grid.SetColumn(everywhere, 3);
                row.Children.Add(everywhere);

                var remove = Ui.IconButton("edit-delete", "Remove background");
                remove.Width = 30; remove.VerticalAlignment = VerticalAlignment.Center;
                remove.Click += delegate { Services.Safe(delegate { Config.SetBackground(id, ""); }, "Settings: remove a background"); };
                AutomationProperties.SetName(remove, "Remove the background of " + w.Name);
                Grid.SetColumn(remove, 4);
                row.Children.Add(remove);
            }

            // A click on the preview or the names picks the workspace whose options show below.
            row.MouseLeftButtonUp += delegate (object s, MouseButtonEventArgs e)
            {
                if (e.Handled) return;
                Services.Safe(delegate { SelectBackground(id); }, "Settings: pick a workspace");
            };
            backgroundRows.Add(new BackgroundRow { Id = id, Thumb = thumb, Name = name });
            return row;
        }

        // ---- Mouse gestures -----------------------------------------------------------------------------------------
        void BuildGestures()
        {
            var body = new StackPanel();
            body.Children.Add(SwitchRow("Right-button gestures and radial menu", delegate { return Config.Current.Gestures; },
                delegate (bool v) { Config.Update(s => s.Gestures = v, "Gestures"); }));
            body.Children.Add(Ui.Row("Apps that keep the right button (comma-separated)",
                AppListBox("Apps that keep the right button", delegate { return Config.Current.RightButtonApps; },
                    delegate (string v) { Config.Update(s => s.RightButtonApps = v, "RightButtonApps"); }, "app names")));
            body.Children.Add(Ui.Row("Apps whose 3D view keeps the right button (comma-separated)",
                AppListBox("Apps whose 3D view keeps the right button", delegate { return Config.Current.ViewportApps; },
                    delegate (string v) { Config.Update(s => s.ViewportApps = v, "ViewportApps"); }, "UnrealEditor")));
            body.Children.Add(SliderRow("Stroke length before a gesture starts", SettingsRange.Threshold, delegate { return Config.Current.Threshold; },
                delegate (int v) { Config.Update(s => s.Threshold = v, "Threshold"); }, SettingsFormat.Pixels));
            body.Children.Add(SliderRow("Hold time before the radial menu opens", SettingsRange.RadialDelay, delegate { return Config.Current.RadialDelay; },
                delegate (int v) { Config.Update(s => s.RadialDelay = v, "RadialDelay"); }, SettingsFormat.Seconds));
            body.Children.Add(SwitchRow("Show the gesture trail", delegate { return Config.Current.ShowGestureTrail; },
                delegate (bool v) { Config.Update(s => s.ShowGestureTrail = v, "ShowGestureTrail"); }));
            AddCard("gestures", GesturesText, body);
        }

        // ---- Gesture actions ------------------------------------------------------------------------------------------
        void BuildGestureActions()
        {
            var body = new StackPanel();
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var strokes = Catalog.Strokes;
            for (int r = 0; r < (strokes.Length + 1) / 2; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < strokes.Length; i++)
            {
                var stroke = strokes[i];
                var cell = new Grid { Margin = new Thickness(0, i < 2 ? 0 : 8, 0, 0) };
                cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
                cell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var cap = SettingsLook.KeyCap(stroke.Arrows);
                cap.ToolTip = SettingsGestures.Describe(stroke.Stroke);
                cell.Children.Add(cap);
                var combo = BindingCombo(stroke.Stroke);
                combo.MinWidth = 0;
                combo.Margin = new Thickness(8, 0, 0, 0);
                Grid.SetColumn(combo, 1);
                cell.Children.Add(combo);
                Grid.SetRow(cell, i / 2);
                Grid.SetColumn(cell, (i % 2) * 2);
                grid.Children.Add(cell);
            }
            body.Children.Add(grid);

            var reset = Ui.Button("Reset to defaults", "undo", ButtonKind.Flat);
            reset.HorizontalAlignment = HorizontalAlignment.Right;
            reset.MinHeight = 28; reset.Height = 28;
            reset.Margin = new Thickness(0, 10, 0, 0);
            AutomationProperties.SetName(reset, "Reset gestures to defaults");
            reset.Click += delegate
            {
                Services.Safe(delegate
                {
                    if (!Ask(new SettingsQuestion("Reset gestures?", "Every stroke goes back to its default action.", "Reset"))) return;
                    Config.Update(s => SettingsGestures.ResetAll(s.Bindings), "Bindings");
                }, "Settings: reset gestures");
            };
            binder.OnRefresh(delegate { reset.IsEnabled = !SettingsGestures.AllDefault(Config.Current.Bindings); });
            body.Children.Add(reset);
            AddCard("gesture-actions", "Choose what each stroke does.", body);
        }

        ComboBox BindingCombo(string stroke)
        {
            var combo = Ui.Combo(SettingsGestures.Choices(), Config.Binding(stroke));
            combo.SelectionChanged += delegate
            {
                var action = combo.SelectedValue as string;
                if (action == null || action == Config.Binding(stroke)) return;
                binder.Write(delegate { Config.Update(s => SettingsGestures.Apply(s.Bindings, stroke, action), "Bindings"); }, "gesture " + stroke);
            };
            binder.OnRefresh(delegate
            {
                var action = Config.Binding(stroke);
                if ((combo.SelectedValue as string) != action) combo.SelectedValue = action;
            });
            AutomationProperties.SetName(combo, "Stroke " + SettingsGestures.Describe(stroke));
            return combo;
        }

        // ---- Radial menu ----------------------------------------------------------------------------------------------------
        WrapPanel radialItems;
        TextBlock radialNote;
        string radialSignature;

        void BuildRadial()
        {
            var body = new StackPanel();
            radialItems = new WrapPanel();
            body.Children.Add(radialItems);
            radialNote = Ui.Text("", TextKind.Faint);
            radialNote.Margin = new Thickness(0, 0, 0, 4);
            body.Children.Add(radialNote);
            var customize = Ui.Button("Customize radial menu…", "radial", ButtonKind.Accent);
            customize.HorizontalAlignment = HorizontalAlignment.Left;
            customize.Margin = new Thickness(0, 6, 0, 0);
            AutomationProperties.SetName(customize, "Customize radial menu");
            customize.Click += delegate { Services.Safe(delegate { Services.Radial.OpenEditor(); }, "Settings: radial editor"); };
            body.Children.Add(customize);
            binder.OnRefresh(RefreshRadial);
            AddCard("radial", "Applications, commands and desktop actions around the pointer.", body);
        }

        void RefreshRadial()
        {
            var entries = Config.RadialEntries();
            var signature = string.Join("\n", entries.Select(e => e.Type + "\t" + e.Label + "\t" + e.Target + "\t" + e.Icon).ToArray());
            if (signature == radialSignature) return;
            radialSignature = signature;
            radialItems.Children.Clear();
            foreach (var e in entries) radialItems.Children.Add(RadialChip(e));
            if (entries.Count == 0)
            {
                var empty = Ui.Text("Your menu is empty. Add an application or command with Customize.", TextKind.Muted);
                empty.Margin = new Thickness(0, 0, 0, 6);
                radialItems.Children.Add(empty);
            }
            radialNote.Text = SettingsRadial.PagesNote(entries.Count);
            radialNote.Visibility = radialNote.Text == "" ? Visibility.Collapsed : Visibility.Visible;
        }

        FrameworkElement RadialChip(RadialEntry e)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var icon = RadialIcon(e, 18);
            icon.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(icon);
            var label = Ui.Text(string.IsNullOrEmpty(e.Label) ? "Untitled" : e.Label, TextKind.Body);
            label.TextWrapping = TextWrapping.NoWrap;
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(8, 0, 0, 0);
            row.Children.Add(label);
            var chip = new Border
            {
                Child = row, Height = 34, Padding = new Thickness(10, 0, 12, 0), Margin = new Thickness(0, 0, 6, 6),
                CornerRadius = new CornerRadius(Theme.RadiusSmall), Background = Theme.SurfaceHoverBrush,
                ToolTip = SettingsRadial.TypeLabel(e) + (string.IsNullOrEmpty(e.Target) ? "" : ": " + e.Target)
            };
            AutomationProperties.SetName(chip, label.Text);
            return chip;
        }

        FrameworkElement RadialIcon(RadialEntry e, double size)
        {
            var name = SettingsRadial.IconName(e);
            if (name != null) return Icons.Create(name, size, Theme.MutedBrush);
            ImageSource image = null;
            if (source.Live)
            {
                var file = SettingsRadial.ImagePath(e);
                try
                {
                    if (file != null) image = file.EndsWith(".ico", StringComparison.OrdinalIgnoreCase) ? SettingsImages.AppIcon(file) : SettingsImages.Load(file, (int)(size * 2));
                    else if (e.Type == "app" && SettingsRadial.ImagePath(new RadialEntry { Icon = e.Target }) != null) image = SettingsImages.AppIcon(e.Target);
                }
                catch (Exception ex) { Log.Warn("Settings: no icon for " + e.Label + ": " + ex.Message); }
            }
            if (image == null) return Icons.Create("app", size, Theme.MutedBrush);
            return new Image { Source = image, Width = size, Height = size, Stretch = Stretch.Uniform };
        }

        // ---- Monitors ----------------------------------------------------------------------------------------------------------
        readonly List<ToggleButton> monitorModes = new List<ToggleButton>();
        readonly List<KeyValuePair<SettingsMonitor, CheckBox>> monitorSwitches = new List<KeyValuePair<SettingsMonitor, CheckBox>>();
        StackPanel monitorRows;
        string monitorSignature;
        static readonly string[] MonitorModeIds = { SettingsMonitorRules.Primary, SettingsMonitorRules.All, SettingsMonitorRules.Chosen };

        void BuildMonitors()
        {
            var body = new StackPanel();
            var labels = new[] { "Primary monitor", "All monitors", "Chosen monitors" };
            for (int i = 0; i < MonitorModeIds.Length; i++)
            {
                var mode = MonitorModeIds[i];
                var t = SettingsLook.Toggle(labels[i], null);
                t.Click += delegate
                {
                    Check(monitorModes, t);
                    Services.Safe(delegate
                    {
                        var next = SettingsMonitorRules.Choose(mode, MonitorSetting(), MonitorList());
                        if (next != Config.Current.Monitors) Config.Update(s => s.Monitors = next, "Monitors");
                        else Refresh();
                    }, "Settings: monitors");
                };
                AutomationProperties.SetName(t, labels[i]);
                monitorModes.Add(t);
            }
            body.Children.Add(SettingsLook.ButtonRow(monitorModes));
            monitorRows = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            body.Children.Add(monitorRows);
            binder.OnRefresh(RefreshMonitors);
            AddCard("monitors", "Where the layout switch, workspace bar, gestures and tiling work. Other monitors behave like plain Windows.", body);
        }

        void RefreshMonitors()
        {
            var all = MonitorList();
            var setting = MonitorSetting();
            var mode = SettingsMonitorRules.Mode(setting);
            for (int i = 0; i < monitorModes.Count; i++) SetChecked(monitorModes[i], MonitorModeIds[i] == mode);
            var signature = string.Join("\n", all.Select(m => m.Key + "\t" + SettingsMonitorRules.Label(m, all)).ToArray());
            if (signature != monitorSignature)
            {
                monitorSignature = signature;
                monitorRows.Children.Clear();
                monitorSwitches.Clear();
                foreach (var m in all)
                {
                    var monitor = m;
                    var label = SettingsMonitorRules.Label(monitor, all);
                    var sw = Ui.Switch(false);
                    RoutedEventHandler changed = delegate
                    {
                        var on = sw.IsChecked == true;
                        binder.Write(delegate
                        {
                            var next = SettingsMonitorRules.Toggle(MonitorSetting(), MonitorList(), monitor, on);
                            if (next == null || next == Config.Current.Monitors) { QueueRefresh(); return; }
                            Config.Update(s => s.Monitors = next, "Monitors");
                        }, "monitor " + monitor.Key);
                    };
                    sw.Checked += changed;
                    sw.Unchecked += changed;
                    AutomationProperties.SetName(sw, label);
                    monitorRows.Children.Add(Ui.Row(label, sw));
                    monitorSwitches.Add(new KeyValuePair<SettingsMonitor, CheckBox>(monitor, sw));
                }
            }
            foreach (var pair in monitorSwitches)
            {
                var on = SettingsMonitorRules.Covers(setting, all, pair.Key);
                SetChecked(pair.Value, on);
                pair.Value.IsEnabled = SettingsMonitorRules.CanToggle(setting, all, pair.Key);
            }
        }

        // A refused change (the last monitor) puts the switch back once its click is over.
        void QueueRefresh()
        {
            scroll.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate { Services.Safe(Refresh, "Settings refresh"); }));
        }

        // ---- Window management ---------------------------------------------------------------------------------------------------
        void BuildWindowManagement()
        {
            var body = new StackPanel();
            body.Children.Add(SwitchRow("Pause Vaela's tiling while another tiling manager runs (komorebi, GlazeWM…)",
                delegate { return Config.Current.SuspendOtherTilers; },
                delegate (bool v) { Config.Update(s => s.SuspendOtherTilers = v, "SuspendOtherTilers"); }));
            body.Children.Add(SettingsLook.NoteRow("F2 keeps renaming files in File Explorer", "On the desktop too. Everywhere else F2 runs its Vaela shortcut.",
                Switch("F2 keeps renaming files in File Explorer", delegate { return Config.Current.ExplorerKeepsF2; },
                    delegate (bool v) { Config.Update(s => s.ExplorerKeepsF2 = v, "ExplorerKeepsF2"); })));
            AddCard("window-management", "Another tiling manager and Vaela would both arrange windows and keep resizing them. " +
                                         "Vaela can leave arranging to it while it runs; its own settings are never changed.", body);
        }

        // ---- Keyboard shortcuts --------------------------------------------------------------------------------------------------------
        sealed class ShortcutRow
        {
            public ShortcutDef Def;
            public ToggleButton Keys;
            public Button Reset;
            public string Shown;   // what Keys shows now: the keys, or the recording hint
        }

        readonly List<ShortcutRow> shortcutRows = new List<ShortcutRow>();

        void BuildShortcuts()
        {
            var body = new StackPanel();
            string group = null;
            foreach (var def in Catalog.Shortcuts)
            {
                var d = def;
                // A heading over each group: General, Workspaces, Layout keys, Mouse buttons.
                bool heading = !string.IsNullOrEmpty(d.Group) && d.Group != group;
                if (heading)
                {
                    group = d.Group;
                    var title = Ui.Text(group, TextKind.Muted);
                    title.FontWeight = FontWeights.SemiBold;
                    title.Margin = new Thickness(0, body.Children.Count == 0 ? 0 : 20, 0, 0);
                    body.Children.Add(title);
                }
                var grid = new Grid { Margin = new Thickness(0, heading ? 6 : shortcutRows.Count == 0 ? 0 : 8, 0, 0), MinHeight = 34 };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                var label = Ui.Text(d.Label, TextKind.Body);
                label.TextWrapping = TextWrapping.NoWrap; label.TextTrimming = TextTrimming.CharacterEllipsis;
                texts.Children.Add(label);
                if (d.LayoutNote != null)
                {
                    var note = Ui.Text("Only in " + d.LayoutNote, TextKind.Faint);
                    note.Margin = new Thickness(0, 1, 0, 0);
                    texts.Children.Add(note);
                }
                grid.Children.Add(texts);

                var reset = Ui.IconButton("undo", "Reset to " + KeyCombo.Display(d.DefaultKeys));
                reset.Width = 28; reset.Height = 28;
                reset.VerticalAlignment = VerticalAlignment.Center;
                reset.Margin = new Thickness(0, 0, 8, 0);
                reset.Click += delegate { Services.Safe(delegate { ResetShortcut(d); }, "Settings: reset a shortcut"); };
                AutomationProperties.SetName(reset, "Reset " + d.Label + " to " + KeyCombo.Display(d.DefaultKeys));
                Grid.SetColumn(reset, 1);
                grid.Children.Add(reset);

                var keys = SettingsLook.Toggle(null, null);
                keys.Width = 306;   // room for the recording hint in one line
                keys.VerticalAlignment = VerticalAlignment.Center;
                keys.Click += delegate { Services.Safe(delegate { ToggleRecording(d.Id); }, "Settings: record a shortcut"); };
                Grid.SetColumn(keys, 2);
                grid.Children.Add(keys);

                shortcutRows.Add(new ShortcutRow { Def = d, Keys = keys, Reset = reset });
                body.Children.Add(grid);
            }
            binder.OnRefresh(RefreshShortcutRows);
            AddCard("shortcuts", "Click a shortcut, then press the new keys, or a mouse side button. Esc cancels, Backspace removes it. " +
                                 "Layout keys take over Windows' keys, and the mouse buttons the apps' back and forward, only in the layouts named.", body);
        }

        void RefreshShortcutRows()
        {
            foreach (var r in shortcutRows)
            {
                bool recording = recordingId == r.Def.Id;
                var keys = Config.ShortcutKeys(r.Def.Id);
                var shown = recording ? "\u0001recording" : KeyCombo.Normalize(keys);
                if (r.Shown != shown)
                {
                    r.Shown = shown;
                    r.Keys.Content = recording ? (object)SettingsLook.RecordingHint() : SettingsLook.KeyCaps(keys);
                    AutomationProperties.SetName(r.Keys, r.Def.Label + ": " + (recording ? SettingsShortcuts.RecordingHint : KeyCombo.Display(keys)));
                }
                SetChecked(r.Keys, recording);
                r.Reset.Visibility = ShortcutStore.IsDefault(r.Def.Id) ? Visibility.Collapsed : Visibility.Visible;
            }
        }

        // ---- System ---------------------------------------------------------------------------------------------------------------------
        void BuildSystem()
        {
            var grid = new UniformGrid { Columns = 3, Margin = new Thickness(-4) };
            foreach (var page in Catalog.SystemPages) grid.Children.Add(SystemTile(page));
            AddCard("system", "Windows Settings pages, opened directly.", grid);
        }

        FrameworkElement SystemTile(SystemPage page)
        {
            var p = page;
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var icon = Icons.Create(p.Icon, 22, Theme.TextBrush);
            icon.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(icon);
            var text = Ui.Text(p.Label, TextKind.Body);
            text.TextWrapping = TextWrapping.NoWrap; text.TextTrimming = TextTrimming.CharacterEllipsis;
            text.VerticalAlignment = VerticalAlignment.Center;
            text.Margin = new Thickness(10, 0, 0, 0);
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            var tile = new Border
            {
                Height = 44, Margin = new Thickness(4), Padding = new Thickness(10, 0, 8, 0), Child = row,
                CornerRadius = new CornerRadius(Theme.RadiusSmall), Background = Theme.SurfacePressedBrush,
                Cursor = Cursors.Hand, Focusable = true, FocusVisualStyle = null,
                ToolTip = p.Target.StartsWith("vaela:") ? "Vaela's " + p.Label.ToLowerInvariant() : "Opens " + p.Label + " in Windows Settings"
            };
            AutomationProperties.SetName(tile, p.Label);
            tile.MouseEnter += delegate { tile.Background = Theme.SurfaceHoverBrush; };
            tile.MouseLeave += delegate { tile.Background = Theme.SurfacePressedBrush; };
            tile.MouseLeftButtonDown += delegate (object s, MouseButtonEventArgs e) { e.Handled = true; tile.Focus(); };
            tile.MouseLeftButtonUp += delegate (object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                if (tile.IsMouseOver) Services.Safe(delegate { OpenSystemPage(p); }, "Settings: " + p.Label);
            };
            tile.KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.Key != Key.Enter && e.Key != Key.Space) return;
                e.Handled = true;
                Services.Safe(delegate { OpenSystemPage(p); }, "Settings: " + p.Label);
            };
            return tile;
        }

        // Vaela's own pages scroll there; Windows Settings pages open after Settings steps aside, as upstream.
        void OpenSystemPage(SystemPage page)
        {
            if (page.Target.StartsWith("vaela:")) { ScrollTo(page.Target.Substring(6), true); return; }
            var vw = owner as VaelaWindow;
            if (vw != null && vw.IsVisible) vw.Dismiss();
            Launcher.OpenSystemPage(page);
        }

        // ---- Startup (new on Windows) -------------------------------------------------------------------------------------------------------
        void BuildStartup()
        {
            var body = new StackPanel();
            body.Children.Add(SwitchRow("Start Vaela when I sign in", delegate { return Config.Current.StartAtSignIn; },
                delegate (bool v) { Config.Update(s => s.StartAtSignIn = v, "StartAtSignIn"); }));

            var showAll = Ui.Button("Show all windows", "window", ButtonKind.Normal);
            AutomationProperties.SetName(showAll, "Show all windows");
            showAll.Click += delegate { Services.Safe(delegate { Services.Wm.ShowAllWindows(); }, "Settings: show all windows"); };
            body.Children.Add(SettingsLook.NoteRow("Missing a window?", "Brings back every window Vaela hid, from every workspace.", showAll));

            var exit = Ui.Button("Exit Vaela", "power", ButtonKind.Danger);
            AutomationProperties.SetName(exit, "Exit Vaela");
            exit.Click += delegate
            {
                Services.Safe(delegate
                {
                    if (!Ask(new SettingsQuestion("Exit Vaela?", "Gestures, shortcuts, tiling and backgrounds stop, and hidden windows come back.", "Exit"))) return;
                    scroll.Dispatcher.BeginInvoke(new Action(delegate { Services.Safe(AppHost.Exit, "Settings: exit"); }));
                }, "Settings: exit");
            };
            body.Children.Add(SettingsLook.NoteRow("Vaela for Windows " + AppHost.Version,
                "An unofficial port of Vaela Desktop, under the GPL 2.0 or later.", exit));
            AddCard("startup", "Vaela runs in the notification area, where its menu can also pause it.", body);
        }
    }
}
