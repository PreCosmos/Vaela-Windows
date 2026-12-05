// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Windows;
using System.Windows.Media;

namespace Vaela
{
    // One palette for every Vaela surface: dark glass panels with a warm coral accent (upstream Theme.qml).
    // Styles.xaml repeats these values for the control templates; a self-test keeps the two in step.
    public static class Theme
    {
        public static readonly Color Panel = Color.FromArgb(247, 28, 29, 35);        // rgba(0.110, 0.114, 0.137, 0.97)
        public static readonly Color Surface = Rgb(0x25262e);
        public static readonly Color SurfaceHover = Rgb(0x2f3039);
        public static readonly Color SurfacePressed = Rgb(0x3a3b46);
        public static readonly Color Border = Rgb(0x34353f);
        public static readonly Color Text = Rgb(0xecedf2);
        public static readonly Color Muted = Rgb(0x9b9daa);
        public static readonly Color Faint = Rgb(0x6e707d);
        public static readonly Color Accent = Rgb(0xef6a4f);
        public static readonly Color AccentSoft = Color.FromArgb(46, 0xef, 0x6a, 0x4f); // accent at 18%
        public static readonly Color Danger = Rgb(0xff8a7a);
        public static readonly Color Shadow = Color.FromArgb(140, 0, 0, 0);

        // Shades upstream derives with Qt.lighter / Qt.darker (VButton.qml, Main.qml), and two of the
        // stock-control palette entries (Main.qml applyPalette).
        public static readonly Color AccentHover = Lighter(Accent, 1.08);            // hovered accent button
        public static readonly Color AccentPressed = Darker(Accent, 1.15);           // pressed accent button
        public static readonly Color AccentBright = Lighter(Accent, 1.25);           // ring of the hovered radial item
        public static readonly Color SurfaceActive = Lighter(SurfacePressed, 1.15);  // pressed plain or flat button
        public static readonly Color BorderStrong = Rgb(0x4a4b58);                   // hovered field outline, switch track
        public static readonly Color DangerSoft = Color.FromArgb(41, 0xff, 0x8a, 0x7a); // danger at 16%
        public static readonly Color Shade = Rgb(0x141519);                          // palette "dark"

        public static readonly SolidColorBrush PanelBrush = Freeze(Panel);
        public static readonly SolidColorBrush SurfaceBrush = Freeze(Surface);
        public static readonly SolidColorBrush SurfaceHoverBrush = Freeze(SurfaceHover);
        public static readonly SolidColorBrush SurfacePressedBrush = Freeze(SurfacePressed);
        public static readonly SolidColorBrush BorderBrush = Freeze(Border);
        public static readonly SolidColorBrush TextBrush = Freeze(Text);
        public static readonly SolidColorBrush MutedBrush = Freeze(Muted);
        public static readonly SolidColorBrush FaintBrush = Freeze(Faint);
        public static readonly SolidColorBrush AccentBrush = Freeze(Accent);
        public static readonly SolidColorBrush AccentSoftBrush = Freeze(AccentSoft);
        public static readonly SolidColorBrush DangerBrush = Freeze(Danger);
        public static readonly SolidColorBrush WhiteBrush = Freeze(Colors.White);
        public static readonly SolidColorBrush TransparentBrush = Freeze(Colors.Transparent);
        public static readonly SolidColorBrush AccentHoverBrush = Freeze(AccentHover);
        public static readonly SolidColorBrush AccentPressedBrush = Freeze(AccentPressed);
        public static readonly SolidColorBrush AccentBrightBrush = Freeze(AccentBright);
        public static readonly SolidColorBrush SurfaceActiveBrush = Freeze(SurfaceActive);
        public static readonly SolidColorBrush BorderStrongBrush = Freeze(BorderStrong);
        public static readonly SolidColorBrush DangerSoftBrush = Freeze(DangerSoft);
        public static readonly SolidColorBrush ShadeBrush = Freeze(Shade);

        public const double RadiusLarge = 18, Radius = 12, RadiusSmall = 8;
        public static readonly Duration Fast = new Duration(TimeSpan.FromMilliseconds(120));
        public static readonly Duration Normal = new Duration(TimeSpan.FromMilliseconds(200));

        // Upstream's type scale (Main.qml): body 13, small labels 12 and 11, card titles 14,
        // panel headings 15-16, window titles 20.
        public const double FontSize = 13, FontSizeSmall = 12, FontSizeTiny = 11, FontSizeTitle = 20;

        public static readonly FontFamily Font = new FontFamily("Segoe UI Variable Text, Segoe UI");
        public static readonly FontFamily DisplayFont = new FontFamily("Segoe UI Variable Display, Segoe UI");
        // Key caps (upstream KeyCap: "monospace").
        public static readonly FontFamily MonoFont = new FontFamily("Cascadia Mono, Consolas");

        public static Color Rgb(int rgb) { return Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb); }

        public static SolidColorBrush Freeze(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        // Linear blend from a (t = 0) to b (t = 1), alpha included.
        public static Color Mix(Color a, Color b, double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb(Lerp(a.A, b.A, t), Lerp(a.R, b.R, t), Lerp(a.G, b.G, t), Lerp(a.B, b.B, t));
        }

        static byte Lerp(byte a, byte b, double t) { return (byte)Math.Round(a + (b - a) * t); }

        // Qt's QColor::lighter: the HSV value times factor; past full brightness the surplus comes off
        // the saturation, so bright colours whiten. A factor below 1 darkens (like Qt).
        public static Color Lighter(Color c, double factor)
        {
            if (factor <= 0 || double.IsNaN(factor)) return c;
            if (factor < 1) return Darker(c, 1 / factor);
            double h, s, v;
            ToHsv(c, out h, out s, out v);
            v *= factor;
            if (v > 1) { s = Math.Max(0, s - (v - 1)); v = 1; }
            return FromHsv(c.A, h, s, v);
        }

        // Qt's QColor::darker: the HSV value divided by factor. A factor below 1 lightens (like Qt).
        public static Color Darker(Color c, double factor)
        {
            if (factor <= 0 || double.IsNaN(factor)) return c;
            if (factor < 1) return Lighter(c, 1 / factor);
            double h, s, v;
            ToHsv(c, out h, out s, out v);
            return FromHsv(c.A, h, s, v / factor);
        }

        // The same colour at a different opacity (0..1).
        public static Color WithAlpha(Color c, double opacity)
        {
            return Color.FromArgb((byte)Math.Round(255 * Math.Max(0, Math.Min(1, opacity))), c.R, c.G, c.B);
        }

        // HSV with h in degrees [0, 360) and s, v in [0, 1].
        internal static void ToHsv(Color c, out double h, out double s, out double v)
        {
            double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            v = max;
            s = max <= 0 ? 0 : d / max;
            if (d <= 0) h = 0;
            else if (max == r) h = 60 * (((g - b) / d) % 6);
            else if (max == g) h = 60 * ((b - r) / d + 2);
            else h = 60 * ((r - g) / d + 4);
            if (h < 0) h += 360;
        }

        internal static Color FromHsv(byte alpha, double h, double s, double v)
        {
            s = Math.Max(0, Math.Min(1, s)); v = Math.Max(0, Math.Min(1, v));
            double c = v * s, x = c * (1 - Math.Abs((h / 60) % 2 - 1)), m = v - c;
            double r, g, b;
            if (h < 60) { r = c; g = x; b = 0; }
            else if (h < 120) { r = x; g = c; b = 0; }
            else if (h < 180) { r = 0; g = c; b = x; }
            else if (h < 240) { r = 0; g = x; b = c; }
            else if (h < 300) { r = x; g = 0; b = c; }
            else { r = c; g = 0; b = x; }
            return Color.FromArgb(alpha, ToByte(r + m), ToByte(g + m), ToByte(b + m));
        }

        static byte ToByte(double d) { return (byte)Math.Round(Math.Max(0, Math.Min(1, d)) * 255); }
    }
}
