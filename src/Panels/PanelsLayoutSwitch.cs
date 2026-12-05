// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Vaela.Panels
{
    // The layout switch's content (Main.qml topWindow): a short coral handle on the top edge;
    // open, a pill with Float / Auto Tiling / Scrollable, a separator, Quick Commands and Vaela
    // Settings. The pill is right-aligned in the window and the handle sits in the 160x6 strip at
    // the window's top right, so both grow leftwards from the same anchor. Built from data only.
    public sealed class PanelsSwitchView
    {
        public readonly Grid Root;
        readonly Grid strip;
        readonly Border pill;
        readonly StackPanel row;
        readonly List<ToggleButton> modes = new List<ToggleButton>();
        LayoutMode mode;
        bool open;

        public event Action<LayoutMode> ModeRequested;
        public event Action SearchRequested;
        public event Action SettingsRequested;

        public PanelsSwitchView()
        {
            Root = new Grid();
            PanelsVisuals.Typography(Root);

            strip = new Grid
            {
                Width = PanelsGeometry.StripWidth, Height = PanelsGeometry.StripHeight,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false
            };
            var handle = PanelsVisuals.Handle(PanelsGeometry.HandleWidth, PanelsGeometry.HandleHeight);
            handle.HorizontalAlignment = HorizontalAlignment.Center;
            handle.VerticalAlignment = VerticalAlignment.Top;
            handle.Margin = new Thickness(0, PanelsGeometry.HandleTop, 0, 0);
            strip.Children.Add(handle);
            Root.Children.Add(strip);

            // upstream: flat VButtons 24 high, spacing 2; the separator 1x16 with 4 more each side.
            row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            foreach (var m in Layouts.All)
            {
                var b = Ui.Segment(Layouts.Name(m), Layouts.Icon(m));
                b.Height = 24; b.MinHeight = 0;
                b.Background = Theme.TransparentBrush;   // flat until hovered or chosen
                b.Focusable = false;
                b.VerticalAlignment = VerticalAlignment.Center;
                if (modes.Count > 0) b.Margin = new Thickness(2, 0, 0, 0);
                var chosen = m;
                b.Click += delegate { Services.Safe(delegate { SetMode(chosen); }, "Layout switch"); Raise(ModeRequested, chosen); };
                modes.Add(b);
                row.Children.Add(b);
            }
            row.Children.Add(new Border { Width = 1, Height = 16, Background = Theme.BorderBrush, Margin = new Thickness(6, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center });
            var search = IconButton("search", "Quick Commands");
            search.Click += delegate { Raise(SearchRequested); };
            row.Children.Add(search);
            var gear = IconButton("configure", "Vaela Settings");
            gear.Click += delegate { Raise(SettingsRequested); };
            row.Children.Add(gear);

            // upstream: implicitWidth row + 8 (here 3 padding + 1 border each side), 30 high, radius 10.
            pill = new Border
            {
                Height = PanelsGeometry.PillHeight, CornerRadius = new CornerRadius(10), Background = Theme.PanelBrush,
                BorderBrush = Theme.BorderBrush, BorderThickness = new Thickness(1), Padding = new Thickness(3, 0, 3, 0),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, PanelsGeometry.PillInset, PanelsGeometry.PillInset, 0),
                Child = row, Visibility = Visibility.Collapsed
            };
            Root.Children.Add(pill);
            SetMode(LayoutMode.Float);
        }

        static Button IconButton(string icon, string name)
        {
            var b = Ui.IconButton(icon, name);
            b.Width = 28; b.Height = 24; b.MinHeight = 0; b.MinWidth = 0;
            b.Focusable = false;
            b.VerticalAlignment = VerticalAlignment.Center;
            b.Margin = new Thickness(2, 0, 0, 0);
            AutomationProperties.SetName(b, name);
            return b;
        }

        public bool IsOpen { get { return open; } }
        public LayoutMode Mode { get { return mode; } }
        public FrameworkElement HandleElement { get { return (FrameworkElement)strip.Children[0]; } }   // for the self-tests
        public FrameworkElement PillElement { get { return pill; } }

        // The current workspace's layout, shown as the active button.
        public void SetMode(LayoutMode m)
        {
            mode = m;
            for (int i = 0; i < modes.Count; i++) modes[i].IsChecked = Layouts.All[i] == m;
        }

        public void SetOpen(bool value)
        {
            open = value;
            pill.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            strip.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
        }

        // The pill's width in DIPs (it sizes the window).
        public double MeasurePill()
        {
            row.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return row.DesiredSize.Width + pill.Padding.Left + pill.Padding.Right + pill.BorderThickness.Left + pill.BorderThickness.Right;
        }

        static void Raise(Action a) { if (a != null) Services.Safe(a, "Layout switch"); }
        static void Raise(Action<LayoutMode> a, LayoutMode m) { if (a != null) Services.Safe(delegate { a(m); }, "Layout switch"); }
    }

    // One layout switch window on one monitor: the handle's strip is click-through and hovering it
    // (polled) opens the pill at once; the pill closes 300 ms after the pointer leaves (upstream
    // topCollapse). Never takes focus. Only Close() closes the window (KeepOpen). UI thread.
    sealed class PanelsLayoutSwitch
    {
        public readonly MonitorInfo Monitor;
        readonly OverlayWindow window;
        readonly PanelsSwitchView view;
        readonly PanelsEdgeTrigger trigger = new PanelsEdgeTrigger(0, 300);
        readonly RECT strip, rect;
        bool shown;

        public PanelsLayoutSwitch(MonitorInfo monitor, Action<MonitorInfo> quickCommands)
        {
            Monitor = monitor;
            view = new PanelsSwitchView();
            window = new OverlayWindow { Monitor = monitor, Title = "Vaela layout switch", Content = view.Root, KeepOpen = true };
            window.ClickThrough = true;
            view.ModeRequested += delegate (LayoutMode m) { Services.Wm.SetLayout(Services.Wm.Current, m); };
            view.SearchRequested += delegate { if (quickCommands != null) quickCommands(Monitor); };
            view.SettingsRequested += delegate { Services.Settings.Show(null); };
            double pill = view.MeasurePill();
            strip = PanelsGeometry.SwitchStrip(monitor.Bounds, monitor.WorkArea, monitor.Scale);
            rect = PanelsGeometry.SwitchRect(monitor.Bounds, monitor.WorkArea, monitor.Scale, pill);
        }

        public bool IsActive { get { return shown && trigger.State != PanelsEdgeState.Collapsed; } }
        public bool Near(POINT p) { return shown && PanelsGeometry.Near(strip, p.X, p.Y, 80); }

        public void SetMode(LayoutMode m) { view.SetMode(m); }

        public void SetVisible(bool visible)
        {
            if (visible == shown) return;
            if (visible)
            {
                window.ClickThrough = true;
                window.ShowAt(rect);
                shown = true;   // only once it shows: a failure is tried again next time
                return;
            }
            shown = false;
            trigger.Reset();
            view.SetOpen(false);
            window.ClickThrough = true;
            window.Hide();
        }

        public void Tick(long now, POINT p, bool button)
        {
            if (!shown) return;
            if (!trigger.Update(now, strip.Contains(p), rect.Contains(p), button, false)) return;
            bool open = trigger.IsOpen;
            window.ClickThrough = !open;
            if (open) window.ShowAt(rect);   // back above any other always-on-top window
            view.SetOpen(open);
        }

        public void Close()
        {
            try
            {
                window.KeepOpen = false;
                window.Close();
            }
            catch (Exception e) { Log.Error("Closing the layout switch", e); }
        }
    }
}
