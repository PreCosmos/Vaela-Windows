// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Vaela.Panels
{
    // Small visual pieces shared by the workspace bar, the layout switch and Quick Commands, drawn
    // with Theme so they match the rest of Vaela.
    static class PanelsVisuals
    {
        // Upstream Shadow.qml: six fading outlines around a panel, nudged 2 down. Unlike a blurred
        // drop shadow it fits the edge panels' 10 DIP margins without being cut off by the window.
        public static FrameworkElement OutlineShadow(double radius)
        {
            var g = new Grid { IsHitTestVisible = false };
            for (int i = 0; i < 6; i++)
            {
                double grow = i + 1;
                byte alpha = (byte)Math.Round(255 * (0.16 - i * 0.025));
                g.Children.Add(new Border
                {
                    Margin = new Thickness(-grow, -grow + 2, -grow, -grow),
                    CornerRadius = new CornerRadius(radius + grow),
                    BorderThickness = new Thickness(1),
                    BorderBrush = Theme.Freeze(Color.FromArgb(alpha, 0, 0, 0))
                });
            }
            return g;
        }

        // The coral handle of a collapsed edge panel (upstream: accent, radius 2, opacity 0.9).
        public static Border Handle(double width, double height)
        {
            return new Border
            {
                Width = width, Height = height, CornerRadius = new CornerRadius(2), Background = Theme.AccentBrush,
                Opacity = 0.9, IsHitTestVisible = false, SnapsToDevicePixels = true
            };
        }

        // Font, size and colour for a panel's visual tree, so previews render like the windows.
        public static void Typography(FrameworkElement root)
        {
            root.SetValue(TextElement.FontFamilyProperty, Theme.Font);
            root.SetValue(TextElement.FontSizeProperty, 13.0);
            root.SetValue(TextElement.ForegroundProperty, Theme.TextBrush);
            root.UseLayoutRounding = true;
        }

        public static TextBlock Label(string text, double size, Brush brush)
        {
            return new TextBlock
            {
                Text = text ?? "", FontSize = size, Foreground = brush, FontFamily = Theme.Font,
                TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center
            };
        }

        // A line icon drawn in the foreground of its host, which the caller can recolour.
        public static Border IconHost(string icon, double size, Brush brush)
        {
            var host = new Border { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center, Child = Icons.CreateBound(icon, size), IsHitTestVisible = false };
            host.SetValue(TextElement.ForegroundProperty, brush);
            return host;
        }

        // A key cap (upstream KeyCap): 24 high, surfacePressed with a border, radius 6, 12 px text.
        public static Border KeyCap(string text)
        {
            return new Border
            {
                MinWidth = 24, Height = 24, CornerRadius = new CornerRadius(6), Background = Theme.SurfacePressedBrush,
                BorderBrush = Theme.BorderBrush, BorderThickness = new Thickness(1), Padding = new Thickness(7, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = text ?? "", FontSize = 12, Foreground = Theme.TextBrush, FontFamily = Theme.Font,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            };
        }

        // The key caps of a combination, side by side ("Win" "Ctrl" "S").
        public static FrameworkElement KeyCaps(string combo)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            foreach (var part in PanelsCommandList.KeyCaps(combo))
            {
                var cap = KeyCap(part);
                if (row.Children.Count > 0) cap.Margin = new Thickness(4, 0, 0, 0);
                row.Children.Add(cap);
            }
            AutomationProperties.SetName(row, KeyCombo.Display(combo));
            return row;
        }
    }

    sealed class PanelsMenuItem
    {
        public readonly string Text;
        public readonly bool Enabled;
        public readonly Action Run;
        public PanelsMenuItem(string text, bool enabled, Action run) { Text = text; Enabled = enabled; Run = run; }
    }

    // A menu drawn inside its panel's window, as upstream's Qt Quick Menu is. It needs no focus and
    // no popup window of its own, so the workspace bar can keep from taking focus.
    static class PanelsMenu
    {
        public const double MenuWidth = 200, ItemHeight = 30;

        // close runs first when an item is clicked, then the item's action.
        public static FrameworkElement Build(IList<PanelsMenuItem> items, Action close)
        {
            var stack = new StackPanel();
            foreach (var item in items) stack.Children.Add(Row(item, close));
            var card = new Border
            {
                Width = MenuWidth, Background = Theme.SurfaceBrush, BorderBrush = Theme.BorderBrush, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Theme.RadiusSmall), Padding = new Thickness(4), Child = stack
            };
            var host = new Grid { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            host.Children.Add(PanelsVisuals.OutlineShadow(Theme.RadiusSmall));
            host.Children.Add(card);
            return host;
        }

        static FrameworkElement Row(PanelsMenuItem item, Action close)
        {
            var text = PanelsVisuals.Label(item.Text, 13, item.Enabled ? Theme.TextBrush : Theme.FaintBrush);
            var row = new Border
            {
                Height = ItemHeight, CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 0, 10, 0),
                Background = Theme.TransparentBrush, Child = text
            };
            AutomationProperties.SetName(row, item.Text);
            bool pressed = false;
            row.MouseEnter += delegate { if (item.Enabled) row.Background = Theme.AccentSoftBrush; };
            row.MouseLeave += delegate { row.Background = Theme.TransparentBrush; pressed = false; };
            row.MouseLeftButtonDown += delegate (object s, MouseButtonEventArgs e) { pressed = item.Enabled; e.Handled = true; };
            row.MouseLeftButtonUp += delegate (object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                if (!pressed) return;
                pressed = false;
                if (close != null) Services.Safe(close, "Panels menu close");
                if (item.Run != null) Services.Safe(item.Run, "Panels menu: " + item.Text);
            };
            return row;
        }
    }
}
