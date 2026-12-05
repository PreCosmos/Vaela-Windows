// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Vaela.Radial
{
    // "Customize radial menu…" (upstream overlay view "radial-settings").
    sealed class RadialEditorWindow : VaelaWindow
    {
        public readonly RadialEditorView View;

        public RadialEditorWindow(RadialEditModel model, IRadialAppSource apps)
            : base("Radial Menu", "Choose what appears around the radial menu", "radial")
        {
            DesiredWidth = 656;    // upstream's 680 x 660 overlay less its 12 px margins
            DesiredHeight = 636;
            View = new RadialEditorView(model, apps, delegate { return this; });
            Body = View;
            Closed += delegate { View.Detach(); };
        }
    }

    // The editor body (upstream RadialEditor.qml) with three pages: the item list ("menu"), the
    // installed-application picker ("apps") and the item form ("command": add a command, or edit
    // any item's name, command or app or action, and icon). Every change saves at once.
    public sealed class RadialEditorView : Grid
    {
        public const string MenuPage = "menu", AppsPage = "apps", ItemPage = "command";

        // Upstream's twelve icon choices mapped to Vaela's line icons (terminal, executable, browser,
        // file manager, edit, games, player, run, system settings, folder, camera, search).
        static readonly string[] favouriteIcons = {
            "utilities-terminal", "app", "globe", "folder", "edit", "video", "play", "settings-all", "configure", "camera-photo", "search", "document" };

        readonly RadialEditModel model;
        readonly IRadialAppSource apps;
        readonly Func<Window> owner;
        string page = MenuPage;

        readonly Button back;
        readonly TextBlock heading, error;
        readonly Grid menuPage, appsPage;
        readonly ScrollViewer itemPage;

        readonly StackPanel rows = new StackPanel();
        readonly TextBlock emptyText;

        readonly TextBox search;
        readonly ItemsControl appList;
        readonly TextBlock appsEmpty;
        readonly Dictionary<string, FrameworkElement> appRows = new Dictionary<string, FrameworkElement>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> iconKeys = new HashSet<string>();
        List<RadialApp> shownApps = new List<RadialApp>();

        readonly TextBox nameBox, commandBox, iconBox;
        readonly CheckBox terminal;
        readonly FrameworkElement commandPart, appPart, actionPart;
        readonly ContentControl appSummary = new ContentControl { IsTabStop = false, Focusable = false };
        readonly ContentControl iconPreview = new ContentControl { IsTabStop = false, Focusable = false, Width = 48, Height = 48 };
        ComboBox actionCombo;   // rebuilt for each edited action, so an unknown action id still shows
        readonly ContentControl actionHost = new ContentControl { IsTabStop = false, Focusable = false };
        readonly ContentControl automaticTile = new ContentControl { IsTabStop = false, Focusable = false };
        readonly Button save;
        string editId = "", editType = RadialTypes.Command, pendingTarget;
        bool pickForEdit, attached = true;

        public RadialEditorView(RadialEditModel model, IRadialAppSource apps, Func<Window> owner)
        {
            this.model = model;
            this.apps = apps ?? RadialApps.Session;
            this.owner = owner;
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // Header: Back and the page's title.
            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            back = Ui.Button("Back", "go-previous", ButtonKind.Flat);
            back.Margin = new Thickness(0, 0, 10, 0);
            back.Click += delegate { Services.Safe(GoBack, "Radial editor back"); };
            header.Children.Add(back);
            heading = new TextBlock { FontFamily = Theme.Font, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Theme.TextBrush, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(heading, 1);
            header.Children.Add(heading);
            Children.Add(header);

            error = Ui.Text("", TextKind.Body);
            error.Foreground = Theme.DangerBrush;
            error.Margin = new Thickness(0, 10, 0, 0);
            Grid.SetRow(error, 1);
            Children.Add(error);

            var pages = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            Grid.SetRow(pages, 2);
            Children.Add(pages);

            // ---- The item list ----
            menuPage = new Grid();
            menuPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            menuPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            menuPage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var buttons = new Grid();
            buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var addApp = Ui.Button("Add Application", "list-add", ButtonKind.Accent);
            addApp.Click += delegate { Services.Safe(OpenAppPicker, "Radial add application"); };
            buttons.Children.Add(addApp);
            var addCommand = Ui.Button("Add Command", "utilities-terminal", ButtonKind.Normal);
            addCommand.Margin = new Thickness(6, 0, 0, 0);
            addCommand.Click += delegate { Services.Safe(NewCommand, "Radial add command"); };
            Grid.SetColumn(addCommand, 1);
            buttons.Children.Add(addCommand);
            var reset = Ui.Button("Reset to defaults", "undo", ButtonKind.Flat);
            reset.ToolTip = "Replace your items with Vaela's eight default items";
            reset.Click += delegate { Services.Safe(ConfirmReset, "Radial reset"); };
            Grid.SetColumn(reset, 3);
            buttons.Children.Add(reset);
            menuPage.Children.Add(buttons);
            var help = Ui.Text("Changes save immediately. Up to eight items appear on each radial page.", TextKind.Muted);
            help.Margin = new Thickness(0, 10, 0, 0);
            Grid.SetRow(help, 1);
            menuPage.Children.Add(help);
            var listHost = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            Grid.SetRow(listHost, 2);
            rows.Margin = new Thickness(0, 0, 4, 0);
            listHost.Children.Add(Ui.Scroll(rows));
            emptyText = Ui.Text("Your menu is empty. Add an application or command above.", TextKind.Muted);
            emptyText.TextAlignment = TextAlignment.Center;
            emptyText.HorizontalAlignment = HorizontalAlignment.Center;
            emptyText.VerticalAlignment = VerticalAlignment.Center;
            emptyText.IsHitTestVisible = false;
            listHost.Children.Add(emptyText);
            menuPage.Children.Add(listHost);
            pages.Children.Add(menuPage);

            // ---- The application picker ----
            appsPage = new Grid();
            appsPage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            appsPage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            search = Ui.TextBox("", "Search applications…");
            search.TextChanged += delegate { Services.Safe(FilterApps, "Radial app search"); };
            search.KeyDown += delegate (object s, KeyEventArgs e)
            {
                if (e.Key == Key.Enter && shownApps.Count > 0) { e.Handled = true; Services.Safe(delegate { Pick(shownApps[0]); }, "Radial pick app"); }
            };
            appsPage.Children.Add(search);
            var appHost = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            Grid.SetRow(appHost, 1);
            appList = VirtualList();
            appHost.Children.Add(appList);
            appsEmpty = Ui.Text("No matching applications", TextKind.Muted);
            appsEmpty.HorizontalAlignment = HorizontalAlignment.Center;
            appsEmpty.VerticalAlignment = VerticalAlignment.Center;
            appsEmpty.IsHitTestVisible = false;
            appHost.Children.Add(appsEmpty);
            appsPage.Children.Add(appHost);
            pages.Children.Add(appsPage);

            // ---- The item form ----
            var form = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
            form.Children.Add(Label("Name", 0));
            nameBox = Ui.TextBox("", "e.g. Start my workspace");
            nameBox.Margin = new Thickness(0, 10, 0, 0);
            nameBox.TextChanged += delegate { UpdateSaveEnabled(); };
            form.Children.Add(nameBox);

            var commandStack = new StackPanel();
            commandStack.Children.Add(Label("Shell command", 10));
            commandBox = Ui.TextBox("", "e.g. code %USERPROFILE%\\Projects");
            commandBox.Margin = new Thickness(0, 10, 0, 0);
            commandBox.TextWrapping = TextWrapping.Wrap;
            commandBox.AcceptsReturn = false;
            commandBox.Height = 74;
            commandBox.VerticalContentAlignment = VerticalAlignment.Top;
            commandBox.TextChanged += delegate { UpdateSaveEnabled(); };
            commandStack.Children.Add(commandBox);
            var terminalRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            terminal = Ui.Switch(false);
            terminalRow.Children.Add(terminal);
            var terminalText = Ui.Text("Run in a terminal", TextKind.Body);
            terminalText.VerticalAlignment = VerticalAlignment.Center;
            terminalText.Margin = new Thickness(10, 0, 0, 0);
            terminalText.Cursor = Cursors.Hand;
            terminalText.MouseLeftButtonUp += delegate { terminal.IsChecked = terminal.IsChecked != true; };
            terminalRow.Children.Add(terminalText);
            commandStack.Children.Add(terminalRow);
            commandPart = commandStack;
            form.Children.Add(commandPart);

            var appStack = new StackPanel();
            appStack.Children.Add(Label("Application", 10));
            var appRow = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            appRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            appRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            appRow.Children.Add(appSummary);
            var change = Ui.Button("Change…", "edit", ButtonKind.Normal);
            change.Margin = new Thickness(10, 0, 0, 0);
            change.VerticalAlignment = VerticalAlignment.Center;
            change.Click += delegate { Services.Safe(delegate { pickForEdit = true; ShowAppPicker(); }, "Radial change app"); };
            Grid.SetColumn(change, 1);
            appRow.Children.Add(change);
            appStack.Children.Add(appRow);
            appPart = appStack;
            form.Children.Add(appPart);

            var actionStack = new StackPanel();
            actionStack.Children.Add(Label("Action", 10));
            actionHost.Margin = new Thickness(0, 10, 0, 0);
            actionHost.HorizontalAlignment = HorizontalAlignment.Left;
            actionCombo = Ui.Combo(ActionChoices(null), "terminal");
            actionCombo.MinWidth = 280;
            actionCombo.SelectionChanged += delegate { Services.Safe(UpdateIconPreview, "Radial action"); };
            actionHost.Content = actionCombo;
            actionStack.Children.Add(actionHost);
            actionPart = actionStack;
            form.Children.Add(actionPart);

            form.Children.Add(Label("Image or system icon", 10));
            var iconRow = new Grid { Margin = new Thickness(0, 10, 0, 0) };
            iconRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            iconRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            iconRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            iconPreview.VerticalAlignment = VerticalAlignment.Center;
            iconRow.Children.Add(iconPreview);
            iconBox = Ui.TextBox("", "System icon name or image path");
            iconBox.Margin = new Thickness(10, 0, 0, 0);
            iconBox.VerticalAlignment = VerticalAlignment.Center;
            iconBox.TextChanged += delegate { Services.Safe(UpdateIconPreview, "Radial icon preview"); };
            Grid.SetColumn(iconBox, 1);
            iconRow.Children.Add(iconBox);
            var choose = Ui.Button("Choose Image…", "document-open", ButtonKind.Normal);
            choose.Margin = new Thickness(10, 0, 0, 0);
            choose.VerticalAlignment = VerticalAlignment.Center;
            choose.Click += delegate { Services.Safe(ChooseImage, "Radial choose image"); };
            Grid.SetColumn(choose, 2);
            iconRow.Children.Add(choose);
            form.Children.Add(iconRow);
            var iconHelp = Ui.Text("Choose a system icon below, or select your own image. Imported images are copied into your Vaela data folder.", TextKind.Muted);
            iconHelp.Margin = new Thickness(0, 10, 0, 0);
            form.Children.Add(iconHelp);
            form.Children.Add(IconTiles());
            save = Ui.Button("Add Command", null, ButtonKind.Accent);
            save.HorizontalAlignment = HorizontalAlignment.Left;
            save.Margin = new Thickness(0, 12, 0, 0);
            save.Click += delegate { Services.Safe(Save, "Radial save item"); };
            form.Children.Add(save);
            itemPage = Ui.Scroll(form);
            pages.Children.Add(itemPage);

            model.Changed += OnModelChanged;
            this.apps.Changed += OnAppsChanged;
            RenderRows();
            ShowPage(MenuPage);
        }

        public string Page { get { return page; } }
        public string EditingId { get { return editId; } }
        public RadialEditModel Model { get { return model; } }

        // Called when the window closes: stop listening and drop the picker's icons from the cache.
        public void Detach()
        {
            if (!attached) return;
            attached = false;
            model.Changed -= OnModelChanged;
            apps.Changed -= OnAppsChanged;
            ForgetIcons();
        }

        public void ForgetIcons()
        {
            RadialShellIcons.Forget(iconKeys);
            iconKeys.Clear();
        }

        static TextBlock Label(string text, double top)
        {
            var t = Ui.Text(text, TextKind.Body);
            t.Margin = new Thickness(0, top, 0, 0);
            return t;
        }

        // A list that only builds the rows in view, so long app lists stay quick.
        static ItemsControl VirtualList()
        {
            var list = new ItemsControl { Focusable = false, IsTabStop = false };
            var template = new ControlTemplate(typeof(ItemsControl));
            var scroller = new FrameworkElementFactory(typeof(ScrollViewer));
            scroller.SetValue(ScrollViewer.CanContentScrollProperty, true);
            scroller.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            scroller.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            scroller.SetValue(UIElement.FocusableProperty, false);
            scroller.SetResourceReference(FrameworkElement.StyleProperty, "VaelaScrollViewer");
            scroller.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
            template.VisualTree = scroller;
            list.Template = template;
            list.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
            VirtualizingPanel.SetIsVirtualizing(list, true);
            VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Standard);
            VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel);
            return list;
        }

        // ---- Pages -------------------------------------------------------------------------------

        public void ShowMenu()
        {
            pickForEdit = false;
            model.ClearError();
            ShowPage(MenuPage);
        }

        void ShowPage(string p)
        {
            page = p;
            menuPage.Visibility = p == MenuPage ? Visibility.Visible : Visibility.Collapsed;
            appsPage.Visibility = p == AppsPage ? Visibility.Visible : Visibility.Collapsed;
            itemPage.Visibility = p == ItemPage ? Visibility.Visible : Visibility.Collapsed;
            back.Visibility = p == MenuPage ? Visibility.Collapsed : Visibility.Visible;
            heading.Text = p == AppsPage ? "Choose an installed application"
                : p == ItemPage ? (editId != "" ? "Edit menu item" : "Add Command")
                : "Your radial menu";
            UpdateError();
        }

        void GoBack()
        {
            model.ClearError();
            if (page == AppsPage && pickForEdit) { pickForEdit = false; ShowPage(ItemPage); return; }
            pickForEdit = false;
            ShowPage(MenuPage);
        }

        void OnModelChanged()
        {
            RenderRows();
            UpdateError();
        }

        void UpdateError()
        {
            var text = model.Error ?? "";
            error.Text = text;
            error.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---- The item list -----------------------------------------------------------------------

        void RenderRows()
        {
            rows.Children.Clear();
            var list = model.Entries;
            for (int i = 0; i < list.Count; i++) rows.Children.Add(EntryRow(list[i], i, list.Count));
            emptyText.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        FrameworkElement EntryRow(RadialEntry e, int index, int count)
        {
            var id = e.Id;
            var label = e.Label ?? "";
            var grid = new Grid { Margin = new Thickness(12, 0, 8, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int c = 0; c < 4; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var icon = RadialIconView.Create(e, 36, 36, Theme.TextBrush, RadialIconView.MenuPixels);
            icon.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(icon);

            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
            var name = Ui.Text(label, TextKind.Body);
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            texts.Children.Add(name);
            var kind = Ui.Text(RadialTypes.Describe(e.Type), TextKind.Small);
            kind.Margin = new Thickness(0, 2, 0, 0);
            texts.Children.Add(kind);
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);

            var up = SmallIconButton("go-up", "Move " + label + " up");
            up.IsEnabled = index > 0;
            up.Click += delegate { Services.Safe(delegate { model.Move(id, -1); }, "Radial move up"); };
            Grid.SetColumn(up, 2);
            grid.Children.Add(up);
            var down = SmallIconButton("go-down", "Move " + label + " down");
            down.IsEnabled = index < count - 1;
            down.Margin = new Thickness(10, 0, 0, 0);
            down.Click += delegate { Services.Safe(delegate { model.Move(id, 1); }, "Radial move down"); };
            Grid.SetColumn(down, 3);
            grid.Children.Add(down);
            var edit = Ui.Button("Edit");
            edit.Margin = new Thickness(10, 0, 0, 0);
            edit.VerticalAlignment = VerticalAlignment.Center;
            edit.Click += delegate { Services.Safe(delegate { var cur = model.Find(id); if (cur != null) BeginEdit(cur); }, "Radial edit"); };
            Grid.SetColumn(edit, 4);
            grid.Children.Add(edit);
            var remove = SmallIconButton("edit-delete", "Remove " + label);
            remove.Margin = new Thickness(10, 0, 0, 0);
            remove.Click += delegate { Services.Safe(delegate { model.Remove(id); }, "Radial remove"); };
            Grid.SetColumn(remove, 5);
            grid.Children.Add(remove);

            return new Border
            {
                Height = 64, CornerRadius = new CornerRadius(Theme.Radius), Background = Theme.SurfaceBrush, BorderBrush = Theme.BorderBrush,
                BorderThickness = new Thickness(1), Child = grid, Margin = new Thickness(0, index == 0 ? 0 : 5, 0, 0)
            };
        }

        // VButton flat with implicitWidth 30 (height 34).
        static Button SmallIconButton(string icon, string tip)
        {
            var b = Ui.IconButton(icon, tip);
            b.Width = 30;
            b.Height = 34;
            b.VerticalAlignment = VerticalAlignment.Center;
            AutomationName(b, tip);
            return b;
        }

        static void AutomationName(DependencyObject d, string name)
        {
            System.Windows.Automation.AutomationProperties.SetName(d, name ?? "");
        }

        void ConfirmReset()
        {
            var w = owner != null ? owner() : null;
            if (w != null && w.IsVisible && !Ui.Confirm(w, "Reset the radial menu?", "Your items are replaced with Vaela's eight default items.", "Reset")) return;
            model.ResetToDefaults();
        }

        // ---- The application picker ------------------------------------------------------------------

        void OpenAppPicker()
        {
            pickForEdit = false;
            ShowAppPicker();
        }

        void ShowAppPicker()
        {
            model.ClearError();
            try { apps.Refresh(); } catch (Exception e) { Log.Error("Refreshing the app list", e); }
            search.Text = "";
            ShowPage(AppsPage);
            FilterApps();
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(delegate { search.Focus(); }));
        }

        void OnAppsChanged()
        {
            if (page == AppsPage) FilterApps();
        }

        void FilterApps()
        {
            var all = apps.Apps;
            appList.Items.Clear();
            if (all == null)
            {
                shownApps = new List<RadialApp>();
                appsEmpty.Text = "Loading applications…";
                appsEmpty.Visibility = Visibility.Visible;
                return;
            }
            shownApps = RadialApps.Filter(all, search.Text);
            var action = pickForEdit ? "Choose" : "+ Add";
            foreach (var a in shownApps)
            {
                var row = AppRow(a);
                ((TextBlock)row.Tag).Text = action;
                appList.Items.Add(row);
            }
            appsEmpty.Text = all.Count == 0 ? "No applications found" : "No matching applications";
            appsEmpty.Visibility = shownApps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        FrameworkElement AppRow(RadialApp app)
        {
            FrameworkElement cached;
            if (appRows.TryGetValue(app.Id, out cached)) return cached;
            var grid = new Grid { Margin = new Thickness(12, 0, 14, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var iconHost = new Grid { Width = 36, Height = 36, VerticalAlignment = VerticalAlignment.Center };
            grid.Children.Add(iconHost);
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
            var name = Ui.Text(app.Label, TextKind.Body);
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            texts.Children.Add(name);
            var description = Ui.Text(app.Description, TextKind.Small);
            description.TextWrapping = TextWrapping.NoWrap;
            description.TextTrimming = TextTrimming.CharacterEllipsis;
            description.Margin = new Thickness(0, 2, 0, 0);
            texts.Children.Add(description);
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);
            var add = Ui.Text(pickForEdit ? "Choose" : "+ Add", TextKind.Body);
            add.Foreground = Theme.AccentBrush;
            add.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(add, 2);
            grid.Children.Add(add);
            var row = new Border
            {
                Height = 62, CornerRadius = new CornerRadius(Theme.Radius), Background = Theme.SurfaceBrush, Child = grid,
                Margin = new Thickness(0, 0, 4, 4), Cursor = Cursors.Hand, Tag = add
            };
            AutomationName(row, app.Label);
            row.MouseEnter += delegate { row.Background = Theme.SurfaceHoverBrush; };
            row.MouseLeave += delegate { row.Background = Theme.SurfaceBrush; };
            row.MouseLeftButtonUp += delegate (object s, MouseButtonEventArgs e) { e.Handled = true; Services.Safe(delegate { Pick(app); }, "Radial pick app"); };
            // The icon loads when the row is first laid out, that is when the list scrolls it into view
            // (the list only lays out the rows it shows).
            bool requested = false;
            row.SizeChanged += delegate
            {
                if (requested) return;
                requested = true;
                Services.Safe(delegate
                {
                    var src = new RadialIconSource { Kind = RadialIconKind.Shell, Value = RadialApps.TargetFor(app.Id), Glyph = "app" };
                    int px = RadialIconView.ListPixels;
                    iconKeys.Add(RadialShellIcons.KeyFor(src, px));
                    iconHost.Children.Add(RadialIconView.Create(src, 28, 36, Theme.MutedBrush, px));
                }, "Radial app icon");
            };
            appRows[app.Id] = row;
            return row;
        }

        void Pick(RadialApp app)
        {
            if (app == null) return;
            if (pickForEdit)
            {
                var oldName = AppName(pendingTarget ?? CurrentTarget());
                pendingTarget = app.Target;
                if (string.IsNullOrWhiteSpace(nameBox.Text) || nameBox.Text.Trim() == oldName) nameBox.Text = app.Label;
                pickForEdit = false;
                ShowAppSummary(pendingTarget);
                UpdateIconPreview();
                ShowPage(ItemPage);
                return;
            }
            if (model.AddApp(app.Label, app.Target)) ShowPage(MenuPage);
        }

        // ---- The item form ----------------------------------------------------------------------------

        void NewCommand()
        {
            editId = "";
            editType = RadialTypes.Command;
            pendingTarget = null;
            nameBox.Text = "";
            commandBox.Text = "";
            iconBox.Text = "utilities-terminal";
            terminal.IsChecked = false;
            model.ClearError();
            ShowForm();
        }

        public void BeginEdit(RadialEntry e)
        {
            editId = e.Id ?? "";
            editType = RadialTypes.Normalize(e.Type);
            if (editType == "") editType = RadialTypes.Command;
            pendingTarget = null;
            nameBox.Text = e.Label ?? "";
            commandBox.Text = editType == RadialTypes.Command ? e.Target ?? "" : "";
            terminal.IsChecked = e.Terminal;
            iconBox.Text = RadialIconImport.DisplayText(e.Icon);
            if (editType == RadialTypes.Builtin)
            {
                actionCombo = Ui.Combo(ActionChoices(e.Target), (e.Target ?? "").Trim());
                actionCombo.MinWidth = 280;
                actionCombo.SelectionChanged += delegate { Services.Safe(UpdateIconPreview, "Radial action"); };
                actionHost.Content = actionCombo;
            }
            if (editType == RadialTypes.App) ShowAppSummary(e.Target);
            model.ClearError();
            ShowForm();
        }

        void ShowForm()
        {
            commandPart.Visibility = editType == RadialTypes.Command ? Visibility.Visible : Visibility.Collapsed;
            appPart.Visibility = editType == RadialTypes.App ? Visibility.Visible : Visibility.Collapsed;
            actionPart.Visibility = editType == RadialTypes.Builtin ? Visibility.Visible : Visibility.Collapsed;
            save.Content = SaveContent(editId != "" ? "Save Changes" : "Add Command");
            UpdateSaveEnabled();
            UpdateIconPreview();
            ShowPage(ItemPage);
            itemPage.ScrollToTop();
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(delegate { nameBox.Focus(); }));
        }

        static object SaveContent(string text)
        {
            return new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
        }

        // Desktop actions an item can run: Quick Commands' list, plus the radial menu itself.
        static List<KeyValuePair<string, string>> ActionChoices(string current)
        {
            var list = Catalog.QuickCommands.Select(c => new KeyValuePair<string, string>(c.Action, c.Label)).ToList();
            var cur = (current ?? "").Trim();
            if (cur.Length > 0 && !list.Any(kv => kv.Key == cur))
                list.Add(new KeyValuePair<string, string>(cur, cur == "radial" ? "Radial menu" : cur));
            return list;
        }

        string CurrentTarget()
        {
            var e = model.Find(editId);
            return e != null ? e.Target : "";
        }

        // The target the form would save, for the icon preview.
        string FormTarget()
        {
            if (editType == RadialTypes.Command) return commandBox.Text;
            if (editType == RadialTypes.Builtin) return actionCombo.SelectedValue as string ?? CurrentTarget();
            return pendingTarget ?? CurrentTarget();
        }

        // An app's name in the picker's list, else the item's name, else the target itself.
        string AppName(string target)
        {
            var id = RadialApps.ParsingName(target);
            var all = apps.Apps;
            if (id != null && all != null)
            {
                var found = all.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
                if (found != null) return found.Label;
            }
            var e = model.Find(editId);
            if (e != null && e.Target == target) return e.Label ?? "";
            return id ?? target ?? "";
        }

        void ShowAppSummary(string target)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var probe = new RadialEntry { Type = RadialTypes.App, Target = target ?? "", Icon = "" };
            var icon = RadialIconView.Create(probe, 36, 36, Theme.TextBrush, RadialIconView.MenuPixels);
            icon.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(icon);
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            var name = Ui.Text(AppName(target), TextKind.Body);
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            texts.Children.Add(name);
            var id = RadialApps.ParsingName(target);
            var where = Ui.Text(id != null ? RadialApps.Describe(id) : target ?? "", TextKind.Small);
            where.TextWrapping = TextWrapping.NoWrap;
            where.TextTrimming = TextTrimming.CharacterEllipsis;
            texts.Children.Add(where);
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);
            appSummary.Content = new Border
            {
                Height = 62, CornerRadius = new CornerRadius(Theme.Radius), Background = Theme.SurfaceBrush,
                BorderBrush = Theme.BorderBrush, BorderThickness = new Thickness(1), Padding = new Thickness(12, 0, 12, 0), Child = grid
            };
        }

        void UpdateSaveEnabled()
        {
            bool ok = !string.IsNullOrWhiteSpace(nameBox.Text) && (editType != RadialTypes.Command || !string.IsNullOrWhiteSpace(commandBox.Text));
            save.IsEnabled = ok;
        }

        void UpdateIconPreview()
        {
            var probe = new RadialEntry { Type = editType, Target = FormTarget() ?? "", Icon = PreviewIconValue(iconBox.Text) };
            iconPreview.Content = RadialIconView.Create(probe, 48, 48, Theme.TextBrush, RadialIconView.MenuPixels);
            var auto = new RadialEntry { Type = editType, Target = FormTarget() ?? "", Icon = "" };
            automaticTile.Content = RadialIconView.Create(auto, 20, 20, Theme.TextBrush, RadialIconView.ListPixels);
        }

        // What the icon field would store, without importing anything yet.
        static string PreviewIconValue(string text)
        {
            var v = (text ?? "").Trim().Trim('"');
            if (v.Length == 0) return "";
            if (RadialIconRules.AsPath(v) != null) return v;
            if (v.StartsWith(RadialIconRules.IconPrefix, StringComparison.OrdinalIgnoreCase)) return v;
            return RadialIconRules.IconPrefix + v;
        }

        // Upstream's twelve icon choices (46 DIP tiles, 28 DIP icons), led by "Automatic" and followed
        // by a tile that shows the rest of Vaela's icons.
        FrameworkElement IconTiles()
        {
            var panel = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            var wrap = new WrapPanel();
            var autoButton = Tile(null, "Automatic: the app's own icon, or the action's");
            var autoContent = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            automaticTile.HorizontalAlignment = HorizontalAlignment.Center;
            autoContent.Children.Add(automaticTile);
            autoContent.Children.Add(new TextBlock { Text = "Auto", FontFamily = Theme.Font, FontSize = 9, Foreground = Theme.MutedBrush, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 1, 0, 0) });
            autoButton.Content = autoContent;
            autoButton.Click += delegate { iconBox.Text = ""; };
            AutomationName(autoButton, "Automatic");
            wrap.Children.Add(autoButton);
            var favourites = favouriteIcons.Where(Icons.Has).ToList();
            foreach (var n in favourites) wrap.Children.Add(Tile(n, n));
            var rest = new WrapPanel { Visibility = Visibility.Collapsed };
            foreach (var n in Icons.Names.Where(n => !favourites.Contains(n)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase)) rest.Children.Add(Tile(n, n));
            var more = Tile(null, "More icons");
            more.Content = Icons.CreateBound("more-horizontal", 28);
            AutomationName(more, "More icons");
            more.Click += delegate
            {
                bool show = rest.Visibility != Visibility.Visible;
                rest.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                more.ToolTip = show ? "Fewer icons" : "More icons";
                AutomationName(more, show ? "Fewer icons" : "More icons");
            };
            wrap.Children.Add(more);
            panel.Children.Add(wrap);
            panel.Children.Add(rest);
            return panel;
        }

        // A 46 DIP tile. name null: the caller sets the content and what a click does.
        Button Tile(string name, string tip)
        {
            var b = Ui.IconButton(name ?? "app", tip, 28);
            b.Width = 46;
            b.Height = 46;
            b.Margin = new Thickness(0, 0, 6, 6);
            AutomationName(b, name ?? tip);
            if (name != null) b.Click += delegate { iconBox.Text = name; };
            return b;
        }

        void ChooseImage()
        {
            var file = Ui.PickFile(owner != null ? owner() : null, "Choose a menu image", RadialIconImport.Filter);
            if (!string.IsNullOrEmpty(file)) iconBox.Text = file;
        }

        void Save()
        {
            bool saved;
            if (editId == "")
                saved = model.AddCommand(nameBox.Text, commandBox.Text, iconBox.Text, terminal.IsChecked == true);
            else
            {
                string target = null;
                if (editType == RadialTypes.App) target = pendingTarget;
                else if (editType == RadialTypes.Builtin) target = actionCombo.SelectedValue as string;
                saved = model.Update(editId, nameBox.Text, iconBox.Text, commandBox.Text, terminal.IsChecked == true, target);
            }
            if (saved)
            {
                pendingTarget = null;
                ShowPage(MenuPage);
            }
        }

        // ---- For previews and tests ---------------------------------------------------------------------

        public void PreviewAppPicker(string query)
        {
            pickForEdit = false;
            search.Text = query ?? "";
            ShowPage(AppsPage);
            FilterApps();
        }

        public void PreviewNewCommand(string name, string command, string icon, bool inTerminal)
        {
            NewCommand();
            nameBox.Text = name ?? "";
            commandBox.Text = command ?? "";
            iconBox.Text = icon ?? "";
            terminal.IsChecked = inTerminal;
        }
    }
}
