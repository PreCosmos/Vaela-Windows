// SPDX-License-Identifier: GPL-2.0-or-later
using System;

namespace Vaela.Input
{
    // The stroke recognizer: upstream tests/gestures.cpp, then edge cases.
    static class InputGestureTests
    {
        [VaelaTest]
        public static void ClickJitter()
        {
            var g = new InputGesture();
            g.Begin(100, 100);
            g.Update(103, 102, 28);
            Check.That(!g.Moved, "3 px of jitter is not a move");
            Check.Equal("", g.Directions, "no stroke");
        }

        [VaelaTest]
        public static void CloseStroke()
        {
            var g = new InputGesture();
            g.Begin(0, 0);
            g.Update(0, 40, 28);
            g.Update(0, 80, 28);
            g.Update(40, 80, 28);
            Check.Equal("DR", g.Directions, "down then right");
            Check.That(g.Moved, "moved");
        }

        [VaelaTest]
        public static void HoldCancellation()
        {
            var g = new InputGesture();
            g.Begin(0, 0);
            g.Update(10, 0, 28);
            Check.That(g.Moved, "10 px cancels the hold");
            Check.Equal("", g.Directions, "but is no stroke yet");
        }

        [VaelaTest]
        public static void ThresholdAndReset()
        {
            var g = new InputGesture();
            g.Begin(0, 0);
            g.Update(40, 0, 60);
            Check.Equal("", g.Directions, "40 px is short of a 60 px threshold");
            g.Update(65, 0, 60);
            Check.Equal("R", g.Directions, "65 px is past it");
            g.Begin(-100, 20);
            Check.That(!g.Moved, "Begin resets moved");
            Check.Equal("", g.Directions, "Begin resets the stroke");
            g.Update(-140, 20, 28);
            Check.Equal("L", g.Directions, "left");
        }

        [VaelaTest]
        public static void EveryDefaultStroke()
        {
            // Each stroke in Settings' list can be drawn with 50 px segments.
            foreach (var s in Catalog.Strokes)
            {
                var g = new InputGesture();
                double x = 500, y = 500;
                g.Begin(x, y);
                foreach (char c in s.Stroke)
                {
                    for (int step = 0; step < 5; step++)
                    {
                        if (c == 'L') x -= 10; else if (c == 'R') x += 10; else if (c == 'U') y -= 10; else y += 10;
                        g.Update(x, y, 28);
                    }
                }
                Check.Equal(s.Stroke, g.Directions, "stroke " + s.Arrows);
            }
        }

        [VaelaTest]
        public static void RepeatedDirectionCountsOnce()
        {
            var g = new InputGesture();
            g.Begin(0, 0);
            for (int x = 30; x <= 300; x += 30) g.Update(x, 0, 28);
            Check.Equal("R", g.Directions, "a long stroke right is one R");
            g.Update(300, 40, 28);
            g.Update(340, 40, 28);
            Check.Equal("RDR", g.Directions, "a step down in between makes R D R");
        }

        [VaelaTest]
        public static void DiagonalTieIsVertical()
        {
            // |dx| > |dy| picks the horizontal; a tie goes to the vertical axis.
            var g = new InputGesture();
            g.Begin(0, 0);
            g.Update(30, 30, 28);
            Check.Equal("D", g.Directions, "45 degrees down-right is D");
            g.Begin(0, 0);
            g.Update(31, -30, 28);
            Check.Equal("R", g.Directions, "slightly more horizontal is R");
            g.Begin(0, 0);
            g.Update(-30, -30, 28);
            Check.Equal("U", g.Directions, "45 degrees up-left is U");
        }

        [VaelaTest]
        public static void ThresholdBoundaries()
        {
            var g = new InputGesture();
            g.Begin(0, 0);
            g.Update(27.9, 0, 28);
            Check.Equal("", g.Directions, "just short of the threshold");
            g.Update(28, 0, 28);
            Check.Equal("R", g.Directions, "exactly the threshold counts");
            g.Begin(0, 0);
            g.Update(8, 0, 28);
            Check.That(!g.Moved, "exactly 8 px is not moved");
            g.Update(8.1, 0, 28);
            Check.That(g.Moved, "past 8 px is moved");
        }

        [VaelaTest]
        public static void SlowDriftStillRecognized()
        {
            // The corner only moves when a direction is taken, so small steps add up.
            var g = new InputGesture();
            g.Begin(0, 0);
            for (int x = 5; x <= 25; x += 5) g.Update(x, 0, 28);
            Check.Equal("", g.Directions, "25 px in small steps");
            g.Update(30, 0, 28);
            Check.Equal("R", g.Directions, "30 px in small steps");
            Check.Near(30, g.LastX, 0.001, "the corner moved to the recognized point");
        }

        [VaelaTest]
        public static void MovedIsSticky()
        {
            var g = new InputGesture();
            g.Begin(0, 0);
            g.Update(20, 0, 28);
            g.Update(0, 0, 28);
            Check.That(g.Moved, "coming back to the start does not restore the hold");
        }

        [VaelaTest]
        public static void ZigZag()
        {
            var g = new InputGesture();
            g.Begin(0, 0);
            g.Update(40, 0, 28);
            g.Update(0, 0, 28);
            g.Update(40, 0, 28);
            g.Update(0, 0, 28);
            Check.Equal("RLRL", g.Directions, "zigzag");
            g.Begin(0, 0);
            g.Update(0, -40, 28);
            g.Update(0, 0, 28);
            Check.Equal("UD", g.Directions, "up and back down (cycle layout)");
        }
    }
}
