// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Vaela.SettingsUi
{
    // Keeps controls in step with Config: Refresh() re-reads every value without writing anything back,
    // and Write() runs a user's change unless it came from a refresh.
    internal sealed class SettingsBinder
    {
        readonly List<Action> refreshers = new List<Action>();
        int quiet;

        public bool Quiet { get { return quiet > 0; } }

        // Refreshers and writes that threw (each is logged, and the others still run).
        public int Failures { get; private set; }
        public string LastFailure { get; private set; }

        public void OnRefresh(Action refresh)
        {
            if (refresh != null) refreshers.Add(refresh);
        }

        public void Refresh()
        {
            quiet++;
            try
            {
                foreach (var r in refreshers.ToArray()) Run(r, "Settings refresh");
            }
            finally { quiet--; }
        }

        public void Write(Action change, string what)
        {
            if (quiet > 0 || change == null) return;
            Run(change, "Settings: " + what);
        }

        void Run(Action a, string what)
        {
            try { a(); }
            catch (Exception e)
            {
                Failures++;
                LastFailure = what + ": " + e.Message;
                Log.Error(what, e);
            }
        }
    }

    // Small pieces of upstream's look that the Ui kit has no factory for (Main.qml KeyCap, the
    // settings header tile, a card's highlight).
    internal static class SettingsLook
    {
        static readonly SolidColorBrush BadgeBrush = Theme.Freeze(Theme.Shadow);   // rgba(0, 0, 0, 0.55)
        static readonly FontFamily Mono = new FontFamily("Cascadia Mono, Consolas");   // upstream KeyCap: "monospace"

        // A style of the look (Styles.xaml) by key, or null: styles not loaded, or a look without that key.
        public static Style FindStyle(string key)
        {
            try
            {
                var app = Application.Current;
                return app != null ? app.TryFindResource(key) as Style : null;
            }
            catch (Exception e) { Log.Error("Settings: style " + key, e); return null; }
        }

        // A stand-alone toggle button (upstream VButton with "active").
        public static ToggleButton Toggle(string text, string icon) { return Ui.ToggleButton(text, icon); }

        // Upstream's choice rows (Window layout, Monitors): a RowLayout of VButtons, 6 apart, each with
        // Layout.fillWidth, so they share the row in proportion to their own widths.
        public static FrameworkElement ButtonRow(IList<ToggleButton> buttons)
        {
            var row = new Grid();
            int n = buttons != null ? buttons.Count : 0;
            for (int i = 0; i < n; i++)
            {
                var b = buttons[i];
                double own = 1;
                try { b.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); own = Math.Max(1, b.DesiredSize.Width); }
                catch (Exception e) { Log.Error("Settings: button row", e); }
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(own, GridUnitType.Star) });
                b.Margin = new Thickness(i == 0 ? 0 : 3, 0, i == n - 1 ? 0 : 3, 0);
                Grid.SetColumn(b, i);
                row.Children.Add(b);
            }
            return row;
        }

        // A keyboard key cap (upstream KeyCap: 24 high, radius 6, surfacePressed, 12 px monospace text);
        // the look's "Vaela.KeyCap" where it has one.
        public static Border KeyCap(string text)
        {
            var t = new TextBlock
            {
                Text = text ?? "", FontFamily = Mono, FontSize = 12, Foreground = Theme.TextBrush,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center
            };
            var cap = new Border { Child = t, VerticalAlignment = VerticalAlignment.Center, SnapsToDevicePixels = true };
            var s = FindStyle("Vaela.KeyCap");
            if (s != null && s.TargetType.IsAssignableFrom(typeof(Border))) cap.Style = s;
            else
            {
                cap.MinHeight = 24; cap.MinWidth = 24; cap.Padding = new Thickness(8, 0, 8, 0); cap.CornerRadius = new CornerRadius(6);
                cap.Background = Theme.SurfacePressedBrush; cap.BorderBrush = Theme.BorderBrush; cap.BorderThickness = new Thickness(1);
            }
            return cap;
        }

        // A shortcut's keys as caps side by side, or a muted "None".
        public static FrameworkElement KeyCaps(string keys)
        {
            var caps = SettingsShortcuts.Caps(keys);
            if (caps.Count == 0)
                return new TextBlock { Text = "None", FontFamily = Theme.Font, FontSize = 13, Foreground = Theme.MutedBrush, VerticalAlignment = VerticalAlignment.Center };
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < caps.Count; i++)
            {
                var cap = KeyCap(caps[i]);
                if (i > 0) cap.Margin = new Thickness(4, 0, 0, 0);
                row.Children.Add(cap);
            }
            return row;
        }

        // The text a shortcut button shows while it waits for keys. It takes the button's (accent) colour.
        public static TextBlock RecordingHint()
        {
            return new TextBlock
            {
                Text = SettingsShortcuts.RecordingHint, FontFamily = Theme.Font, FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
            };
        }

        // A label with a faint note under it, and a control on the right.
        public static FrameworkElement NoteRow(string label, string note, UIElement control)
        {
            var g = new Grid { Margin = new Thickness(0, 4, 0, 4), MinHeight = 32 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            texts.Children.Add(Ui.Text(label, TextKind.Body));
            if (!string.IsNullOrEmpty(note))
            {
                var n = Ui.Text(note, TextKind.Faint);
                n.Margin = new Thickness(0, 2, 0, 0);
                texts.Children.Add(n);
            }
            g.Children.Add(texts);
            if (control != null)
            {
                var fe = control as FrameworkElement;
                if (fe != null) fe.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(control, 1);
                g.Children.Add(control);
            }
            return g;
        }

        // Bold body text, for the "Options for …" and "All workspaces" sub-headings.
        public static TextBlock SubHeading(string text)
        {
            var t = Ui.Text(text, TextKind.Body);
            t.FontWeight = FontWeights.SemiBold;
            t.TextWrapping = TextWrapping.NoWrap;
            t.TextTrimming = TextTrimming.CharacterEllipsis;
            t.VerticalAlignment = VerticalAlignment.Center;
            return t;
        }

        // Draws attention to the card a Show(section) scrolled to: an accent outline fading to the normal one.
        public static void Flash(Border card)
        {
            if (card == null) return;
            var brush = new SolidColorBrush(Theme.Accent);
            card.BorderBrush = brush;
            var fade = new ColorAnimation(Theme.Accent, Theme.Border, new Duration(TimeSpan.FromMilliseconds(1400)))
            {
                BeginTime = TimeSpan.FromMilliseconds(600), FillBehavior = FillBehavior.HoldEnd
            };
            fade.Completed += delegate { if (ReferenceEquals(card.BorderBrush, brush)) card.BorderBrush = Theme.BorderBrush; };
            brush.BeginAnimation(SolidColorBrush.ColorProperty, fade);
        }

        // The small round play mark on a video's preview.
        public static FrameworkElement PlayBadge()
        {
            var icon = Icons.Create("play", 10, Theme.WhiteBrush);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.Margin = new Thickness(1, 0, 0, 0);
            return new Border
            {
                Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = BadgeBrush, Child = icon,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(5), IsHitTestVisible = false
            };
        }
    }

    // Decodes small pictures off the UI thread and keeps the last few (frozen, so any thread may use them).
    internal static class SettingsImages
    {
        static readonly object gate = new object();
        static readonly Dictionary<string, KeyValuePair<long, ImageSource>> cache = new Dictionary<string, KeyValuePair<long, ImageSource>>(StringComparer.OrdinalIgnoreCase);

        // A picture decoded to about pixelWidth wide. Throws when the file cannot be read or decoded.
        public static ImageSource Load(string path, int pixelWidth)
        {
            long stamp = System.IO.File.GetLastWriteTimeUtc(path).Ticks;
            var key = pixelWidth + "|" + path;
            lock (gate)
            {
                KeyValuePair<long, ImageSource> hit;
                if (cache.TryGetValue(key, out hit) && hit.Key == stamp) return hit.Value;
            }
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = pixelWidth;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            lock (gate)
            {
                if (cache.Count > 48) cache.Clear();
                cache[key] = new KeyValuePair<long, ImageSource>(stamp, bmp);
            }
            return bmp;
        }

        // Decodes on a pool thread and hands the result (null on failure) to done on the element's thread.
        public static void LoadAsync(string path, int pixelWidth, DispatcherObject owner, Action<ImageSource> done)
        {
            var d = owner.Dispatcher;
            ThreadPool.QueueUserWorkItem(delegate
            {
                ImageSource img = null;
                try { img = Load(path, pixelWidth); }
                catch (Exception e) { Log.Warn("Settings: cannot show " + path + ": " + e.Message); }
                try { d.BeginInvoke(new Action(delegate { Services.Safe(delegate { done(img); }, "Settings: picture"); })); }
                catch (Exception e) { Log.Error("Settings: picture callback", e); }
            });
        }

        // An app's icon from its .exe, .lnk or .ico (small file IO, UI thread), or null.
        public static ImageSource AppIcon(string file)
        {
            if (string.IsNullOrWhiteSpace(file)) return null;
            var key = "icon|" + file;
            lock (gate)
            {
                KeyValuePair<long, ImageSource> hit;
                if (cache.TryGetValue(key, out hit)) return hit.Value;
            }
            ImageSource result = null;
            try
            {
                if (System.IO.File.Exists(file))
                {
                    using (var icon = System.Drawing.Icon.ExtractAssociatedIcon(file))
                    {
                        if (icon != null)
                        {
                            var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                            src.Freeze();
                            result = src;
                        }
                    }
                }
            }
            catch (Exception e) { Log.Warn("Settings: no icon for " + file + ": " + e.Message); }
            lock (gate) { cache[key] = new KeyValuePair<long, ImageSource>(0, result); }
            return result;
        }
    }

    // A small preview of a workspace background (upstream BackgroundPreview): the picture, or a video's
    // first frame through a muted, paused MediaElement. Media load only while the preview is live
    // (Settings is open); a dead preview holds no player.
    internal sealed class SettingsThumbnail : Border
    {
        public const double ThumbWidth = 112, ThumbHeight = 63;
        const int DecodeWidth = 224;   // twice the preview, for high-DPI monitors

        public readonly string MediaPath, Kind;
        readonly Grid layers;
        readonly Image picture;
        readonly FrameworkElement emptyIcon, brokenIcon, badge;
        readonly Func<string, ImageSource> stand;
        MediaElement video;
        bool live, broken, selected;
        int loadToken;

        // stand: previews draw this instead of reading the file (null: the real file).
        public SettingsThumbnail(string path, Func<string, ImageSource> stand)
        {
            MediaPath = path ?? "";
            Kind = SettingsMedia.Kind(MediaPath);
            this.stand = stand;
            Width = ThumbWidth; Height = ThumbHeight;
            CornerRadius = new CornerRadius(Theme.RadiusSmall);
            Background = Theme.SurfacePressedBrush;
            BorderBrush = Theme.BorderBrush;
            BorderThickness = new Thickness(1);
            SnapsToDevicePixels = true;
            layers = new Grid { ClipToBounds = true };
            layers.SizeChanged += delegate (object s, SizeChangedEventArgs e)
            {
                var r = Math.Max(0, Theme.RadiusSmall - BorderThickness.Left);
                layers.Clip = new RectangleGeometry(new Rect(e.NewSize), r, r);
            };
            picture = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            layers.Children.Add(picture);
            emptyIcon = Centered(Icons.Create("image", 20, Theme.FaintBrush));
            brokenIcon = Centered(Icons.Create("info", 20, Theme.DangerBrush));
            badge = SettingsLook.PlayBadge();
            layers.Children.Add(emptyIcon);
            layers.Children.Add(brokenIcon);
            layers.Children.Add(badge);
            Child = layers;
            if (stand != null && MediaPath != "")
            {
                try { picture.Source = stand(MediaPath); }
                catch (Exception e) { Log.Error("Settings: preview picture", e); }
            }
            if (MediaPath != "")
            {
                ToolTip = MediaPath;
                System.Windows.Automation.AutomationProperties.SetName(this, SettingsMedia.FileLabel(MediaPath));
            }
            UpdateLayers();
        }

        static FrameworkElement Centered(FrameworkElement e)
        {
            e.HorizontalAlignment = HorizontalAlignment.Center;
            e.VerticalAlignment = VerticalAlignment.Center;
            return e;
        }

        public void SetSelected(bool on)
        {
            if (selected == on && BorderThickness.Left > 0) return;
            selected = on;
            BorderBrush = on ? Theme.AccentBrush : Theme.BorderBrush;
            BorderThickness = new Thickness(on ? 2 : 1);
        }

        // Live: load the picture or open the video. Not live: let go of the player.
        public void SetLive(bool on)
        {
            if (live == on) return;
            live = on;
            if (stand != null || MediaPath == "") return;
            if (on)
            {
                if (Kind == "image") LoadPicture();
                else if (Kind == "video") OpenVideo();
            }
            else CloseVideo();
        }

        void LoadPicture()
        {
            if (picture.Source != null) return;
            var token = ++loadToken;
            SettingsImages.LoadAsync(MediaPath, DecodeWidth, this, delegate (ImageSource img)
            {
                if (token != loadToken) return;
                if (img != null) picture.Source = img; else broken = true;
                UpdateLayers();
            });
        }

        void OpenVideo()
        {
            if (video != null) return;
            try
            {
                var me = new MediaElement
                {
                    LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, ScrubbingEnabled = true,
                    IsMuted = true, Volume = 0, Stretch = Stretch.UniformToFill, IsHitTestVisible = false
                };
                me.MediaOpened += delegate
                {
                    Services.Safe(delegate
                    {
                        if (video != me) return;
                        me.Pause();
                        me.Position = TimeSpan.FromMilliseconds(1);   // with scrubbing, a paused player shows this frame
                        broken = false;
                        UpdateLayers();
                    }, "Settings: video preview");
                };
                me.MediaFailed += delegate (object s, ExceptionRoutedEventArgs e)
                {
                    Services.Safe(delegate
                    {
                        Log.Warn("Settings: cannot preview " + MediaPath + ": " + (e.ErrorException != null ? e.ErrorException.Message : "unknown error"));
                        if (video == me) CloseVideo();
                        broken = true;
                        UpdateLayers();
                    }, "Settings: video preview");
                };
                layers.Children.Insert(1, me);   // above the picture, under the icons and the badge
                video = me;
                me.Source = new Uri(MediaPath, UriKind.Absolute);
                me.Play();
                me.Pause();
            }
            catch (Exception e)
            {
                Log.Warn("Settings: cannot preview " + MediaPath + ": " + e.Message);
                CloseVideo();
                broken = true;
            }
            UpdateLayers();
        }

        void CloseVideo()
        {
            var me = video;
            video = null;
            if (me == null) return;
            try { me.Stop(); me.Close(); me.Source = null; }
            catch (Exception e) { Log.Error("Settings: closing a video preview", e); }
            layers.Children.Remove(me);
        }

        void UpdateLayers()
        {
            emptyIcon.Visibility = MediaPath == "" ? Visibility.Visible : Visibility.Collapsed;
            brokenIcon.Visibility = MediaPath != "" && broken ? Visibility.Visible : Visibility.Collapsed;
            badge.Visibility = Kind == "video" && !broken ? Visibility.Visible : Visibility.Collapsed;
            if (MediaPath != "" && Kind == "" && stand == null)
                emptyIcon.Visibility = Visibility.Visible;   // a file Settings cannot preview
        }
    }
}
