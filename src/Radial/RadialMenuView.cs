// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Ellipse = System.Windows.Shapes.Ellipse;

namespace Vaela.Radial
{
    // The radial menu as upstream draws it (Main.qml radialView): on a 440 x 440 DIP surface, a
    // 428 DIP panel disc with a soft outline shadow, a faint inner ring, up to eight 64 DIP bubbles
    // with labels on a circle of radius 145, and a 132 DIP hub. The hovered bubble turns coral and
    // grows; the hub shows the Vaela mark and the layout, or the hovered item's name.
    public sealed class RadialMenuView : Grid
    {
        sealed class ItemVisual
        {
            public Grid Root;
            public SolidColorBrush Fill, Stroke, Glyph;
            public ScaleTransform Scale;
            public TextBlock Label;
        }

        // Main.qml draws every item icon in a 36 DIP box: line icons fill it, app icons too.
        public const double GlyphSize = 36, ImageSize = 36;

        static readonly Color HotStroke = Theme.Lighter(Theme.Accent, 1.25);
        static readonly IEasingFunction OutBack = Frozen(new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 });
        static readonly IEasingFunction OutCubic = Frozen(new CubicEase { EasingMode = EasingMode.EaseOut });

        readonly Canvas itemLayer = new Canvas { Width = RadialMath.Size, Height = RadialMath.Size };
        readonly List<ItemVisual> items = new List<ItemVisual>();
        readonly SolidColorBrush hubStroke = new SolidColorBrush(Theme.Border);
        readonly ScaleTransform zoom = new ScaleTransform(1, 1, RadialMath.Center, RadialMath.Center);
        readonly FrameworkElement mark;
        readonly TextBlock title, subtitle;
        readonly Button previous, gear, next;
        int hot = -1;

        public event Action PreviousPage, NextPage, Customize;

        // Turned off by previews, which render a single frame.
        public bool Animate { get; set; }

        public RadialMenuView()
        {
            Width = RadialMath.Size;
            Height = RadialMath.Size;
            Focusable = false;
            Animate = true;
            RenderTransform = zoom;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);

            // Shadow.qml: six fading outlines around the disc, offset 2 DIP down.
            for (int i = 0; i < 6; i++)
            {
                var c = Color.FromArgb((byte)Math.Round(255 * (0.16 - i * 0.025)), 0, 0, 0);
                Children.Add(new Ellipse
                {
                    Width = 430 + 2 * i, Height = 428 + 2 * i, Stroke = Theme.Freeze(c), StrokeThickness = 1,
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(5 - i, 7 - i, 0, 0)
                });
            }
            Children.Add(new Ellipse
            {
                Width = RadialMath.DiscDiameter, Height = RadialMath.DiscDiameter, Fill = Theme.PanelBrush, Stroke = Theme.BorderBrush, StrokeThickness = 1,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            });
            Children.Add(new Ellipse
            {
                Width = RadialMath.RingDiameter, Height = RadialMath.RingDiameter, Stroke = Theme.Freeze(Color.FromArgb(10, 255, 255, 255)), StrokeThickness = 1,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
            });
            Children.Add(itemLayer);

            // The hub.
            var hub = new Grid
            {
                Width = RadialMath.HubDiameter, Height = RadialMath.HubDiameter,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            hub.Children.Add(new Ellipse { Fill = Theme.SurfaceBrush, Stroke = hubStroke, StrokeThickness = 2 });
            var column = new StackPanel { Width = 112, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            mark = Icons.Create("vaela", 40, Theme.TextBrush);
            mark.HorizontalAlignment = HorizontalAlignment.Center;
            column.Children.Add(mark);
            title = new TextBlock
            {
                FontFamily = Theme.Font, FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Theme.TextBrush,
                TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 44, Margin = new Thickness(0, 3, 0, 0)
            };
            column.Children.Add(title);
            subtitle = new TextBlock
            {
                FontFamily = Theme.Font, FontSize = 11, Foreground = Theme.MutedBrush, TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0)
            };
            column.Children.Add(subtitle);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 7, 0, 0) };
            previous = HubButton("go-previous", 12, "Previous page");
            gear = HubButton("configure", 14, "Customize radial menu");
            next = HubButton("go-next", 12, "Next page");
            gear.Margin = new Thickness(2, 0, 2, 0);
            previous.Click += delegate { Fire(PreviousPage, "Radial previous page"); };
            gear.Click += delegate { Fire(Customize, "Radial customize"); };
            next.Click += delegate { Fire(NextPage, "Radial next page"); };
            buttons.Children.Add(previous);
            buttons.Children.Add(gear);
            buttons.Children.Add(next);
            column.Children.Add(buttons);
            hub.Children.Add(column);
            Children.Add(hub);
            SetPaging(false, false, false);
        }

        static IEasingFunction Frozen(EasingFunctionBase e) { e.Freeze(); return e; }

        static void Fire(Action a, string what)
        {
            if (a != null) Services.Safe(a, what);
        }

        // VButton flat, 24 x 24 with a 12 or 14 DIP icon. Never focusable: the menu must not take focus.
        static Button HubButton(string icon, double size, string tip)
        {
            var b = Ui.IconButton(icon, tip, size);
            b.Width = 24;
            b.Height = 24;
            b.MinWidth = 0;
            b.MinHeight = 0;
            b.Padding = new Thickness(0);
            b.Focusable = false;
            b.IsTabStop = false;
            return b;
        }

        public int ItemCount { get { return items.Count; } }

        // The items on the current page, item 0 at the top and clockwise.
        public void SetItems(IList<RadialEntry> page, int px)
        {
            itemLayer.Children.Clear();
            items.Clear();
            hot = -1;
            hubStroke.BeginAnimation(SolidColorBrush.ColorProperty, null);
            hubStroke.Color = Theme.Border;
            if (page == null) return;
            for (int i = 0; i < page.Count; i++)
            {
                var e = page[i];
                var origin = RadialMath.ItemOrigin(i, page.Count);
                var v = new ItemVisual
                {
                    Fill = new SolidColorBrush(Theme.Surface), Stroke = new SolidColorBrush(Theme.Border), Glyph = new SolidColorBrush(Theme.Text),
                    Scale = new ScaleTransform(1, 1, RadialMath.BubbleSize / 2, RadialMath.BubbleSize / 2)
                };
                v.Root = new Grid { Width = RadialMath.ItemWidth, Height = RadialMath.ItemHeight };
                Canvas.SetLeft(v.Root, origin.X);
                Canvas.SetTop(v.Root, origin.Y);
                var bubble = new Grid
                {
                    Width = RadialMath.BubbleSize, Height = RadialMath.BubbleSize, RenderTransform = v.Scale,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top
                };
                bubble.Children.Add(new Ellipse { Fill = v.Fill, Stroke = v.Stroke, StrokeThickness = 2 });
                var icon = RadialIconView.Create(e, GlyphSize, ImageSize, v.Glyph, px);
                icon.HorizontalAlignment = HorizontalAlignment.Center;
                icon.VerticalAlignment = VerticalAlignment.Center;
                bubble.Children.Add(icon);
                v.Label = new TextBlock
                {
                    Text = e.Label ?? "", FontFamily = Theme.Font, FontSize = 12, Foreground = Theme.MutedBrush,
                    TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Width = RadialMath.ItemWidth,
                    VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, RadialMath.BubbleSize + 6, 0, 0)
                };
                v.Root.Children.Add(bubble);
                v.Root.Children.Add(v.Label);
                // A hovered bubble grows over its neighbours' labels: later items must not cover it.
                Panel.SetZIndex(v.Root, 0);
                itemLayer.Children.Add(v.Root);
                items.Add(v);
            }
        }

        public void SetHot(int index, bool animate)
        {
            if (index >= items.Count) index = -1;
            if (index == hot) return;
            animate = animate && Animate;
            if (hot >= 0 && hot < items.Count) StyleItem(items[hot], false, animate);
            hot = index;
            if (hot >= 0) StyleItem(items[hot], true, animate);
            AnimateColor(hubStroke, hot >= 0 ? Theme.Accent : Theme.Border, animate);
        }

        void StyleItem(ItemVisual v, bool on, bool animate)
        {
            Panel.SetZIndex(v.Root, on ? 1 : 0);
            AnimateColor(v.Fill, on ? Theme.Accent : Theme.Surface, animate);
            AnimateColor(v.Stroke, on ? HotStroke : Theme.Border, animate);
            v.Glyph.Color = on ? Colors.White : Theme.Text;
            double to = on ? RadialMath.HotScale : 1;
            if (animate)
            {
                var a = new DoubleAnimation(to, Theme.Normal) { EasingFunction = OutBack };
                v.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
                v.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, a);
            }
            else
            {
                v.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                v.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                v.Scale.ScaleX = to;
                v.Scale.ScaleY = to;
            }
            v.Label.Margin = new Thickness(0, RadialMath.BubbleSize + (on ? 12 : 6), 0, 0);
            v.Label.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            v.Label.Foreground = on ? Theme.TextBrush : Theme.MutedBrush;
        }

        static void AnimateColor(SolidColorBrush b, Color to, bool animate)
        {
            if (animate) b.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(to, Theme.Fast));
            else
            {
                b.BeginAnimation(SolidColorBrush.ColorProperty, null);
                b.Color = to;
            }
        }

        public void SetCenter(RadialCenterText t)
        {
            if (t == null) return;
            mark.Visibility = t.ShowMark ? Visibility.Visible : Visibility.Collapsed;
            title.Text = t.Title ?? "";
            title.Visibility = t.ShowTitle ? Visibility.Visible : Visibility.Collapsed;
            title.Margin = new Thickness(0, t.ShowMark ? 3 : 0, 0, 0);
            subtitle.Text = t.Subtitle ?? "";
            subtitle.Visibility = string.IsNullOrEmpty(t.Subtitle) ? Visibility.Collapsed : Visibility.Visible;
        }

        // The page arrows beside the gear: shown for more than eight items.
        public void SetPaging(bool show, bool canGoBack, bool canGoForward)
        {
            previous.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            next.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            previous.IsEnabled = canGoBack;
            next.IsEnabled = canGoForward;
        }

        // Before showing: start invisible, so a stale frame never flashes.
        public void PrepareToShow()
        {
            BeginAnimation(OpacityProperty, null);
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            if (Animate)
            {
                Opacity = 0;
                zoom.ScaleX = zoom.ScaleY = 0.92;
            }
            else
            {
                Opacity = 1;
                zoom.ScaleX = zoom.ScaleY = 1;
            }
        }

        // Fades and scales in over Theme.Fast.
        public void PlayOpen()
        {
            if (!Animate)
            {
                Opacity = 1;
                zoom.ScaleX = zoom.ScaleY = 1;
                return;
            }
            var fade = new DoubleAnimation(0, 1, Theme.Fast) { EasingFunction = OutCubic };
            var grow = new DoubleAnimation(0.92, 1, Theme.Fast) { EasingFunction = OutCubic };
            BeginAnimation(OpacityProperty, fade);
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        }

        // On hide: drop running animations and the hover state.
        public void ResetAfterHide()
        {
            BeginAnimation(OpacityProperty, null);
            zoom.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            zoom.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            Opacity = 0;
            SetHot(-1, false);
        }
    }
}
