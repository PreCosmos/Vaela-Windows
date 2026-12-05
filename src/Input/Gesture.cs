// SPDX-License-Identifier: GPL-2.0-or-later
using System;

namespace Vaela.Input
{
    // Stroke recognition, ported from upstream src/gestures.h.
    // Fed the pointer positions of a right-button drag: whenever the pointer is at least
    // `threshold` px away from the last corner, the dominant axis of that segment adds a
    // direction (L, R, U, D; screen y grows downwards) unless it repeats the previous one, and
    // the corner moves there. Once the pointer has been more than 8 px from the start the
    // stroke counts as moved, which cancels the radial menu's hold for good.
    public sealed class InputGesture
    {
        public const double MoveDistance = 8;

        public double StartX { get; private set; }
        public double StartY { get; private set; }
        public double LastX { get; private set; }
        public double LastY { get; private set; }
        public string Directions { get; private set; }
        public bool Moved { get; private set; }

        public InputGesture() { Directions = ""; }

        public void Begin(double x, double y)
        {
            StartX = LastX = x;
            StartY = LastY = y;
            Directions = "";
            Moved = false;
        }

        public void Update(double x, double y, double threshold)
        {
            double dx = x - LastX, dy = y - LastY;
            if (Hypot(x - StartX, y - StartY) > MoveDistance) Moved = true;
            if (Hypot(dx, dy) < threshold) return;
            char c = Math.Abs(dx) > Math.Abs(dy) ? (dx > 0 ? 'R' : 'L') : (dy > 0 ? 'D' : 'U');
            if (Directions.Length == 0 || Directions[Directions.Length - 1] != c) Directions += c;
            LastX = x;
            LastY = y;
        }

        static double Hypot(double a, double b) { return Math.Sqrt(a * a + b * b); }
    }
}
