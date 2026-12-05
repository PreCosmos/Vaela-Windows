// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;

namespace Vaela.Backgrounds
{
    // Self-tests of the pure decisions: pause rules, covered area, scaling and blur, GIF and video
    // timing, crossfade arithmetic, embedding behind the icons (and trying again, and repainting the
    // desktop after), file types, sound and the planner. Plain values only: no windows, no files,
    // no threads.
    public static class BgTests
    {
        static RECT R(int left, int top, int right, int bottom) { return new RECT(left, top, right, bottom); }

        static void Same(RECT expected, RECT actual, string what)
        {
            Check.That(expected.Equals(actual), what + ": expected " + expected + " but got " + actual);
        }

        static MonitorInfo Mon(string id, int left, int top, bool primary)
        {
            return new MonitorInfo
            {
                Id = id, Device = "\\\\.\\" + id, Label = id, Primary = primary, Scale = 1,
                Bounds = RECT.FromXYWH(left, top, 1920, 1080), WorkArea = RECT.FromXYWH(left, top, 1920, 1032)
            };
        }

        // ---- Pause rules ------------------------------------------------------------------------------

        static BgPauseInput Input(bool locked, bool battery, bool audible, bool occluded, bool windows)
        {
            return new BgPauseInput { HasSource = true, Locked = locked, OnBattery = battery, Audible = audible, Occluded = occluded, HasWindows = windows };
        }

        static BgPauseSettings Rules(bool covered, bool windows, bool keepAudible, bool battery)
        {
            return new BgPauseSettings { PauseWhenCovered = covered, PauseWhenWindows = windows, KeepAudible = keepAudible, PauseOnBattery = battery };
        }

        [VaelaTest]
        public static void PauseRulesFollowUpstream()
        {
            var d = BgPauseSettings.From(Config.Current);
            Check.That(d.PauseWhenCovered && !d.PauseWhenWindows && d.KeepAudible && d.PauseOnBattery, "defaults: covered, not any window, keep audible, battery");
            var free = Input(false, false, false, false, false);
            Check.That(BgRules.ShouldPlay(free, d), "nothing in the way: plays");
            var nothing = free;
            nothing.HasSource = false;
            Check.That(!BgRules.ShouldPlay(nothing, d), "nothing to play");
            Check.That(!BgRules.ShouldPlay(Input(true, false, true, false, false), d), "locked: paused, even with sound");
            Check.That(!BgRules.ShouldPlay(Input(false, true, true, false, false), d), "on battery: paused, even with sound");
            Check.That(BgRules.ShouldPlay(Input(false, true, false, false, false), Rules(true, false, true, false)), "on battery when allowed");
            Check.That(!BgRules.ShouldPlay(Input(false, false, false, true, true), d), "covered: paused");
            Check.That(BgRules.ShouldPlay(Input(false, false, true, true, true), d), "covered but audible: keeps playing");
            Check.That(!BgRules.ShouldPlay(Input(false, false, true, true, true), Rules(true, false, false, true)), "covered, audible, not kept: paused");
            Check.That(BgRules.ShouldPlay(Input(false, false, false, true, true), Rules(false, false, true, true)), "covered when allowed");
            Check.That(BgRules.ShouldPlay(Input(false, false, false, false, true), d), "a window, by default: plays");
            Check.That(!BgRules.ShouldPlay(Input(false, false, false, false, true), Rules(true, true, true, true)), "any window: paused");
            Check.That(BgRules.ShouldPlay(Input(false, false, true, false, true), Rules(true, true, true, true)), "any window but audible: plays");
            Check.That(!BgRules.ShouldPlay(Input(false, false, true, false, true), Rules(true, true, false, true)), "any window, audible, not kept: paused");
        }

        // ---- Covered area -----------------------------------------------------------------------------

        [VaelaTest]
        public static void CoveredAreaIsTheUnion()
        {
            var mon = R(0, 0, 1000, 1000);
            Check.Equal(0L, BgRules.UnionArea(new List<RECT>(), mon), "no windows");
            Check.Equal(0L, BgRules.UnionArea(null, mon), "null");
            Check.Equal(10000L, BgRules.UnionArea(new List<RECT> { R(0, 0, 100, 100), R(0, 0, 100, 100) }, mon), "the same window twice counts once");
            Check.Equal(15000L, BgRules.UnionArea(new List<RECT> { R(0, 0, 100, 100), R(50, 0, 150, 100) }, mon), "overlap counts once");
            Check.Equal(20900L, BgRules.UnionArea(new List<RECT> { R(0, 0, 100, 100), R(90, 90, 200, 190) }, mon), "corner overlap: 10000 + 11000 - 100");
            Check.Equal(5000L, BgRules.UnionArea(new List<RECT> { R(-50, -50, 50, 100) }, mon), "clipped to the monitor");
            Check.Equal(0L, BgRules.UnionArea(new List<RECT> { R(1000, 0, 2000, 1000) }, mon), "on the next monitor");
            Check.Equal(0L, BgRules.UnionArea(new List<RECT> { R(10, 10, 10, 500) }, mon), "empty window");
            var frame = new List<RECT> { R(0, 0, 1000, 100), R(0, 900, 1000, 1000), R(0, 100, 100, 900), R(900, 100, 1000, 900) };
            Check.Equal(360000L, BgRules.UnionArea(frame, mon), "a frame around a hole");
            Check.That(!BgRules.IsCovered(frame, mon), "36% does not cover");
            Check.That(BgRules.IsCovered(new List<RECT> { R(0, 0, 300, 1000), R(300, 0, 600, 1000), R(600, 0, 850, 1000) }, mon), "exactly 85% covers");
            Check.That(!BgRules.IsCovered(new List<RECT> { R(0, 0, 300, 1000), R(300, 0, 600, 1000), R(600, 0, 849, 1000) }, mon), "84.9% does not");
            Check.That(BgRules.IsCovered(new List<RECT> { R(0, 0, 600, 1000), R(300, 0, 900, 1000) }, mon), "two overlapping windows, 90% together");
            Check.That(!BgRules.IsCovered(new List<RECT> { R(0, 0, 500, 1000), R(100, 0, 600, 1000) }, mon), "100% summed but 60% in union");
            Check.That(BgRules.IsCovered(new List<RECT> { R(-8, -8, 1008, 1008) }, mon), "a maximized window larger than the monitor");
            Check.That(!BgRules.IsCovered(null, mon), "no list");
            Check.That(!BgRules.IsCovered(new List<RECT> { R(0, 0, 10, 10) }, new RECT()), "empty monitor");
            var left = R(-1920, 0, 0, 1080);
            Check.That(BgRules.IsCovered(new List<RECT> { R(-1920, 0, -100, 1080) }, left), "a monitor left of the primary");
            Check.That(!BgRules.HasWindows(new List<RECT> { R(1000, 0, 1100, 100) }, mon), "touching the edge is not on the monitor");
            Check.That(BgRules.HasWindows(new List<RECT> { R(999, 0, 1100, 100) }, mon), "one pixel on it is");
            Check.That(!BgRules.HasWindows(null, mon), "no list: no windows");
        }

        // ---- Scaling and blur ---------------------------------------------------------------------------

        [VaelaTest]
        public static void ScalingModes()
        {
            Check.Equal(BgFill.Fill, BgFit.Parse("fill"), "fill");
            Check.Equal(BgFill.Fit, BgFit.Parse("FIT"), "fit");
            Check.Equal(BgFill.Stretch, BgFit.Parse("stretch"), "stretch");
            Check.Equal(BgFill.Fill, BgFit.Parse(null), "missing: fill");
            Check.Equal(BgFill.Fill, BgFit.Parse("tile"), "unknown: fill");
            Check.Equal(System.Windows.Media.Stretch.UniformToFill, BgFit.StretchFor("fill"), "fill is UniformToFill");
            Check.Equal(System.Windows.Media.Stretch.Uniform, BgFit.StretchFor("fit"), "fit is Uniform");
            Check.Equal(System.Windows.Media.Stretch.Fill, BgFit.StretchFor("stretch"), "stretch is Fill");
            Same(R(-311, 0, 1111, 800), BgFit.Place(1600, 900, 800, 800, BgFill.Fill), "fill covers and crops");
            Same(R(0, 175, 800, 625), BgFit.Place(1600, 900, 800, 800, BgFill.Fit), "fit leaves bars");
            Same(R(0, 0, 800, 800), BgFit.Place(1600, 900, 800, 800, BgFill.Stretch), "stretch is the area");
            Same(R(0, 100, 800, 700), BgFit.Place(400, 300, 800, 800, BgFill.Fit), "fit enlarges small pictures");
            Same(R(0, 0, 800, 600), BgFit.Place(0, 0, 800, 600, BgFill.Fill), "no picture size");
            Same(R(0, 0, 0, 0), BgFit.Place(100, 100, 0, 0, BgFill.Fill), "no area");
            RECT src, dst;
            BgFit.Map(1600, 900, 800, 800, BgFill.Fill, out src, out dst);
            Same(R(0, 0, 800, 800), dst, "fill: all of the area shows the picture");
            Same(R(349, 0, 1251, 900), src, "fill: the middle of the picture");
            BgFit.Map(1600, 900, 800, 800, BgFill.Fit, out src, out dst);
            Same(R(0, 175, 800, 625), dst, "fit: between the bars");
            Same(R(0, 0, 1600, 900), src, "fit: all of the picture");
            var p = BgFit.Place(1920, 1080, 2560, 1440, BgFill.Fill);
            Same(R(0, 0, 2560, 1440), p, "same aspect: exact");
        }

        [VaelaTest]
        public static void BlurMapping()
        {
            Check.Near(19.2, BgBlur.RadiusPx(20, 1.5), 1e-9, "blur 20 at 150%: 20% of 64 px, scaled");
            Check.Near(64, BgBlur.RadiusPx(100, 1), 1e-9, "full blur is upstream's blurMax");
            Check.Near(0, BgBlur.RadiusPx(0, 2), 1e-9, "no blur");
            Check.Near(64, BgBlur.RadiusPx(150, 1), 1e-9, "clamped to 100");
            Check.Near(0, BgBlur.RadiusPx(-5, 1), 1e-9, "clamped to 0");
            Check.Near(32, BgBlur.RadiusPx(50, double.NaN), 1e-9, "a bad scale counts as 100%");
            Check.Near(6.4, BgBlur.Sigma(19.2), 1e-9, "fades out at the radius");
            Check.Near(0, BgBlur.Sigma(0), 1e-9, "no sigma");
            foreach (var sigma in new[] { 1.0, 2.5, 6.4, 12.0, 21.3 })
            {
                int r = BgBlur.BoxRadius(sigma);
                double variance = 3 * ((2.0 * r + 1) * (2.0 * r + 1) - 1) / 12;
                Check.Near(sigma, Math.Sqrt(variance), sigma * 0.15 + 0.3, "three boxes of radius " + r + " for sigma " + sigma);
            }
            Check.Equal(0, BgBlur.BoxRadius(0), "no blur, no box");
            Check.Equal(1, BgBlur.BoxRadius(0.4), "the smallest box");
            Check.Equal(1, BgBlur.Reduction(3), "small blurs at full size");
            Check.Equal(3, BgBlur.Reduction(6.4), "larger blurs smaller");
            Check.Equal(16, BgBlur.Reduction(100), "at most 16 times smaller");
            // Videos: decoded smaller, then enlarged smoothly; each step's blur counts.
            Check.Near(1, BgVideoBlur.Reduction(0, 1920L * 1080), 1e-9, "unblurred video at full size");
            Check.Near(1, BgVideoBlur.Reduction(0.5, 1920L * 1080), 1e-9, "a blur below what scaling adds: not blurred");
            Check.Near(1, BgVideoBlur.Reduction(double.NaN, 1920L * 1080), 1e-9, "nonsense: not blurred");
            Check.Near(6.4 / 1.5, BgVideoBlur.Reduction(6.4, 2560L * 1440), 1e-9, "blur 20 at 150%: three passes of radius 1 make up the rest");
            Check.Near(4 / 1.258, BgVideoBlur.Reduction(4, 3840L * 2160), 1e-9, "a 4K monitor shrinks more: two passes then");
            Check.Near(2 * 1.07, BgVideoBlur.Reduction(1.07, 1920L * 1080), 1e-9, "blur 5: the scaling alone, about twice smaller");
            Check.Near(16, BgVideoBlur.Reduction(30, 1920L * 1080), 1e-9, "at most 16 times smaller");
            Check.Near(0, BgVideoBlur.ScalingVariance(1), 1e-9, "no scaling, no blur");
            Check.Near(0.25 + 4.0 / 6, BgVideoBlur.ScalingVariance(2), 1e-9, "halved: averaging and bilinear enlarging");
            int radius, passes;
            BgVideoBlur.Boxes(0, 4, out radius, out passes);
            Check.That(radius == 0 && passes == 0, "no blur, no boxes");
            BgVideoBlur.Boxes(6.4, 1, out radius, out passes);
            Check.Near(6.4, BgVideoBlur.Result(1, radius, passes), 0.64, "at full size (Media Foundation did not scale): boxes do it all");
            // Across monitors, scales and the slider, with the even sizes Media Foundation delivers.
            foreach (var m in new[] { new[] { 1366, 768 }, new[] { 1920, 1080 }, new[] { 2560, 1440 }, new[] { 3840, 2160 }, new[] { 5120, 2880 } })
                foreach (var scale in new[] { 1.0, 1.5, 2.0 })
                    for (int blur = 5; blur <= 100; blur += 5)
                    {
                        double sigma = BgBlur.Sigma(BgBlur.RadiusPx(blur, scale));
                        double f = BgVideoBlur.Reduction(sigma, (long)m[0] * m[1]);
                        int delivered = Math.Max(2, ((int)Math.Round(m[0] / f)) & ~1);
                        double actual = (double)m[0] / delivered;
                        BgVideoBlur.Boxes(sigma, actual, out radius, out passes);
                        string what = m[0] + "x" + m[1] + " at " + scale + ", blur " + blur;
                        Check.Near(sigma, BgVideoBlur.Result(actual, radius, passes), sigma * 0.2, what + ": close to the asked blur");
                        Check.That((double)delivered * delivered * m[1] / m[0] <= Math.Max(BgVideoBlur.WorkPixels * 1.1, (double)m[0] * m[1] / 4), what + ": box passes on a small frame");
                    }
        }

        [VaelaTest]
        public static void VideoLayout()
        {
            var l = BgVideoLayout.For(1920, 1080, 2560, 1440, BgFill.Fill, 0);
            Same(R(0, 0, 2560, 1440), l.Dest, "fill, same aspect");
            Check.That(l.RequestW == 2560 && l.RequestH == 1440 && !l.Stretch && l.Sigma == 0 && l.Reduction == 1, "decoded at the monitor's size");
            Same(l.Dest, l.Target(true, 1920, 1080, 2560, 1440), "Media Foundation scales: the frames go to Dest");
            Check.That(BgVideoLayout.Direct(2560, 1440, l.Dest) && BgVideoLayout.Direct(2559, 1439, l.Dest), "frames of that size are copied as they are");
            Check.That(!BgVideoLayout.Direct(1280, 720, l.Dest), "smaller ones are enlarged smoothly");
            Check.That(BgVideoLayout.ByGdi(false, 2560, 1440, l.Dest) && !BgVideoLayout.ByGdi(true, 2560, 1440, l.Dest), "GDI copies unblurred frames of that size; blurred ones are blurred first");
            Check.That(BgVideoLayout.ByGdi(false, 3840, 2160, l.Dest), "larger frames (Media Foundation would not scale) are shrunk by GDI: cheap");
            Check.That(!BgVideoLayout.ByGdi(false, 1280, 720, l.Dest) && !BgVideoLayout.ByGdi(false, 3840, 720, l.Dest), "smaller ones (in either direction) are enlarged smoothly");
            l = BgVideoLayout.For(1920, 1080, 1920, 1200, BgFill.Fit, 0);
            Same(R(0, 0, 1920, 1200), l.Dest, "fit: Media Foundation adds the bars");
            Check.That(l.RequestW == 1920 && l.RequestH == 1200, "fit requests the whole area");
            Same(R(0, 60, 1920, 1140), l.Target(false, 1920, 1080, 1920, 1200), "fit, not scaled by Media Foundation: the bars are drawn here");
            l = BgVideoLayout.For(1920, 1080, 1920, 1200, BgFill.Stretch, 0);
            Check.That(l.Stretch, "stretch asks for non-square pixels");
            Same(R(0, 0, 1920, 1200), l.Target(false, 1920, 1080, 1920, 1200), "stretch, not scaled: the whole area");
            l = BgVideoLayout.For(1920, 1080, 1920, 1200, BgFill.Fill, 0);
            Check.That(l.Dest.Width > 1920 && l.Dest.Height == 1200 && l.Dest.Left < 0, "fill crops the sides");
            Same(l.Dest, l.Target(false, 1920, 1080, 1920, 1200), "fill, not scaled: the same place");
            l = BgVideoLayout.For(1920, 1080, 2560, 1440, BgFill.Fill, 6.4);
            Check.Near(6.4, l.Sigma, 1e-9, "blurred");
            Check.That(l.RequestW == 600 && Math.Abs(l.RequestH - 337.5) <= 0.5, "decoded about 4.3 times smaller (" + l.RequestW + "x" + l.RequestH + ")");
            int radius, passes;
            l.Boxes(2560, 600, out radius, out passes);
            Check.That(radius == 1 && passes == 3, "three passes of radius 1 at that size (" + radius + ", " + passes + ")");
            Check.Near(6.4, BgVideoBlur.Result(2560 / 600.0, radius, passes), 0.2, "the whole close to the asked blur");
            l.Boxes(2560, 2560, out radius, out passes);
            Check.Near(6.4, BgVideoBlur.Result(1, radius, passes), 0.64, "frames that arrive at full size get the boxes for that size");
            l = BgVideoLayout.For(1920, 1080, 1920, 1080, BgFill.Fill, 0.5);
            Check.That(l.Sigma == 0 && l.RequestW == 1920, "a blur too small to show: not blurred");
            l.Boxes(1920, 960, out radius, out passes);
            Check.That(radius == 0 && passes == 0, "no boxes without blur");
            l = BgVideoLayout.For(400, 4000, 1920, 1080, BgFill.Fill, 0);
            Check.That((double)l.RequestW * l.RequestH <= 4.01 * 1920 * 1080, "never decodes far more than the monitor shows");
            Check.That(l.SameAs(BgVideoLayout.For(400, 4000, 1920, 1080, BgFill.Fill, 0)), "same inputs, same layout");
            Check.That(!l.SameAs(BgVideoLayout.For(400, 4000, 1920, 1080, BgFill.Fit, 0)), "another mode, another layout");
            Check.That(!l.SameAs(BgVideoLayout.For(400, 4000, 1920, 1080, BgFill.Fill, 3)), "another blur, another layout");
        }

        // ---- Timing -----------------------------------------------------------------------------------

        [VaelaTest]
        public static void GifDelays()
        {
            Check.Equal(100, BgGifTiming.DelayMs(0), "0: 100 ms as browsers do");
            Check.Equal(100, BgGifTiming.DelayMs(1), "1: 100 ms as browsers do");
            Check.Equal(20, BgGifTiming.DelayMs(2), "2 hundredths");
            Check.Equal(50, BgGifTiming.DelayMs(5), "5 hundredths");
            Check.Equal(100, BgGifTiming.DelayMs(10), "10 hundredths");
            Check.Equal(100, BgGifTiming.DelayMs(-3), "nonsense: the default");
            Check.Equal(50, BgGifTiming.IntervalMs(100, 200), "double speed");
            Check.Equal(200, BgGifTiming.IntervalMs(100, 50), "half speed");
            Check.Equal(400, BgGifTiming.IntervalMs(100, 10), "speed clamped to 25%");
            Check.Equal(50, BgGifTiming.IntervalMs(100, 500), "speed clamped to 200%");
            Check.Equal(10, BgGifTiming.IntervalMs(10, 200), "never faster than 10 ms");
            Check.Equal(1033L, BgGifTiming.NextDrawAt(1000, 1004), "a quick drawing: at most 30 a second");
            Check.Equal(1080L, BgGifTiming.NextDrawAt(1000, 1020), "a slow one rests three times as long (a quarter of a core)");
            Check.Equal(1033L, BgGifTiming.NextDrawAt(1000, 990), "a clock step back does not count");
            Check.That(BgGifTiming.Cacheable(60, 480, 270), "a small animation is composed once and kept");
            Check.That(!BgGifTiming.Cacheable(100, 480, 270) && !BgGifTiming.Cacheable(10, 1920, 1080), "a large one is composed as it plays");
            Check.That(!BgGifTiming.Cacheable(0, 10, 10) && !BgGifTiming.Cacheable(5, 0, 10), "nothing to keep");
            Check.Equal(7, BgGifReader.Query(null, "/grctlext/Delay", 7), "no metadata: the fallback");
        }

        [VaelaTest]
        public static void VideoClock()
        {
            var c = new BgMediaClock();
            Check.That(!c.Running, "stopped at first");
            c.Start(0, 0);
            Check.Equal(10000000L, c.MediaAt(1000), "one second of media per second");
            c.SetSpeed(2, 1000);
            Check.Equal(20000000L, c.MediaAt(1500), "twice as fast from then on");
            Check.Near(250, c.DueInMs(25000000, 1500), 1e-6, "half a second of media is a quarter second away");
            c.Pause(c.MediaAt(2000));
            Check.Equal(30000000L, c.MediaAt(5000), "paused: frozen");
            c.Start(30000000, 5000);
            c.SetSpeed(0.5, 5000);
            Check.Equal(30000000L + 5000000L, c.MediaAt(6000), "half as fast");
            c.SetSpeed(double.NaN, 6000);
            Check.Near(1, c.Speed, 1e-9, "a bad speed is normal speed");
            var copy = c.Copy();
            long at = c.MediaAt(7000);
            c.Pause(0);
            Check.Equal(at, copy.MediaAt(7000), "a copy (for the sound) goes on by itself");
            Check.That(copy.Running && !c.Running, "and does not change with the clock");
            Check.Equal(333333L, BgMediaClock.LastFrameHns(0, 0), "unknown: 1/30 s");
            Check.Equal(400000L, BgMediaClock.LastFrameHns(400000, 0), "the frame's own duration");
            Check.Equal(200000L, BgMediaClock.LastFrameHns(0, 200000), "else the gap before it");
            Check.Equal(10000000L, BgMediaClock.LastFrameHns(50000000, 0), "at most a second");
            Check.Near(200, BgMediaClock.DriftMs(12000000, 10000000, 0), 1e-9, "the sound 0.2 s ahead");
            Check.Near(-300, BgMediaClock.DriftMs(0, 3000000, 0), 1e-9, "0.3 s behind");
            Check.Near(200, BgMediaClock.DriftMs(1000000, 99000000, 100000000), 1e-9, "across the loop: the short way round");
            Check.Near(0, BgMediaClock.DriftMs(1000000, 101000000, 100000000), 1e-9, "a clock past the end counts from the start");
        }

        [VaelaTest]
        public static void VideoPacing()
        {
            const double Long = 1e9;   // no seek ahead for a long time
            Check.Equal(BgFrameStep.Show, BgVideoPacing.Decide(5, 33, false, 0, Long), "early: shown when due");
            Check.Equal(BgFrameStep.Show, BgVideoPacing.Decide(1500, 33, false, 0, Long), "even well early: waited for, the clock kept");
            Check.Equal(BgFrameStep.Show, BgVideoPacing.Decide(-20, 33, false, 0, Long), "a little late: shown at once");
            Check.Equal(BgFrameStep.Skip, BgVideoPacing.Decide(-50, 33, false, 40, Long), "more than a frame late: not drawn");
            Check.Equal(BgFrameStep.Show, BgVideoPacing.Decide(-50, 33, false, 300, Long), "but a frame still shows every quarter second");
            Check.Equal(BgFrameStep.Show, BgVideoPacing.Decide(-15, 10, false, 40, Long), "fast videos: 20 ms late at least");
            Check.Equal(BgFrameStep.Skip, BgVideoPacing.Decide(-25, 10, false, 40, Long), "beyond that, not drawn");
            Check.Equal(BgFrameStep.CatchUp, BgVideoPacing.Decide(-1500, 33, false, 40, 5000), "far behind: seek ahead");
            Check.Equal(BgFrameStep.Skip, BgVideoPacing.Decide(-1500, 33, false, 40, 1000), "not again so soon after a seek");
            Check.Equal(BgFrameStep.Show, BgVideoPacing.Decide(-1500, 33, false, 400, 1000), "and meanwhile a frame now and then");
            Check.Equal(BgFrameStep.Restart, BgVideoPacing.Decide(2500, 33, false, 0, Long), "timestamps jumped ahead: the clock starts over");
            Check.Equal(BgFrameStep.Restart, BgVideoPacing.Decide(-50, 33, true, 0, Long), "timestamps went back: the clock starts over");
            Check.Equal(BgFrameStep.Show, BgVideoPacing.Decide(double.NaN, 33, false, 0, Long), "unknown: shown");
            // A decoder slower than real time (50 ms for each 33 ms frame) against a real-time clock:
            // the picture keeps to the clock, dropping frames and seeking ahead, instead of running
            // in slow motion (and so the sound needs no jumps back).
            double wall = 0, shownAt = 0, caughtUpAt = double.MinValue;
            long ts = 0;
            int shown = 0, seeks = 0;
            while (wall < 10000)
            {
                wall += 50;
                double due = ts / 10000.0 - wall;
                var step = BgVideoPacing.Decide(due, 33.3, false, wall - shownAt, wall - caughtUpAt);
                Check.That(step != BgFrameStep.Restart, "the clock is never started over");
                if (step == BgFrameStep.CatchUp)
                {
                    ts = (long)((wall + BgVideoPacing.SeekAheadMs) * 10000);
                    wall += 200;   // decoding from a key frame
                    caughtUpAt = wall;
                    seeks++;
                    continue;
                }
                if (step == BgFrameStep.Show) { if (due > 0) wall += due; shown++; shownAt = wall; }
                ts += 333333;
            }
            Check.Near(wall, ts / 10000.0, 1200, "the picture keeps up with the clock (" + seeks + " seeks)");
            Check.That(shown >= 30, "and still moves: " + shown + " frames in 10 s");
        }

        // ---- Crossfade --------------------------------------------------------------------------------

        // One channel of what DWM shows: the wallpaper W, the black backing, the outgoing layer O and
        // the incoming layer I, each over the ones below with its constant alpha.
        static double Compose(double aIn, double aOut, double beta, double I, double O, double W)
        {
            double under = (1 - beta) * W;
            double mid = aOut * O + (1 - aOut) * under;
            return aIn * I + (1 - aIn) * mid;
        }

        [VaelaTest]
        public static void CrossfadeTiming()
        {
            Check.Near(0, BgFade.Progress(0, 600), 1e-9, "starts at 0");
            Check.Near(0, BgFade.Progress(-5, 600), 1e-9, "never before 0");
            Check.Near(0.5, BgFade.Progress(300, 600), 1e-9, "half way");
            Check.Near(1, BgFade.Progress(900, 600), 1e-9, "ends at 1");
            Check.Near(1, BgFade.Progress(0, 0), 1e-9, "transition 0 cuts");
            Check.Near(0, BgFade.Ease(0), 1e-9, "eased start");
            Check.Near(0.125, BgFade.Ease(0.25), 1e-9, "InOutQuad at a quarter");
            Check.Near(0.5, BgFade.Ease(0.5), 1e-9, "InOutQuad half way");
            Check.Near(0.875, BgFade.Ease(0.75), 1e-9, "InOutQuad at three quarters");
            Check.Near(1, BgFade.Ease(1.5), 1e-9, "clamped");
            for (double p = 0; p <= 1.0001; p += 0.05) Check.Near(1 - BgFade.Ease(p), BgFade.Ease(1 - p), 1e-9, "symmetric at " + p);
            // Reversing at progress p continues from the same picture.
            double offset = BgFade.ReversedOffsetMs(0.25, 600);
            Check.Near(450, offset, 1e-9, "reversed at a quarter: three quarters done");
            Check.Near(1 - BgFade.Ease(0.25), BgFade.Ease(BgFade.Progress(offset, 600)), 1e-9, "no jump when reversing");
            Check.Near(0, BgFade.ReversedOffsetMs(1, 600), 1e-9, "reversed at the end: from the start");
        }

        [VaelaTest]
        public static void CrossfadeAlphasComposeTheWeights()
        {
            foreach (var hasOut in new[] { false, true })
                foreach (var hasIn in new[] { false, true })
                    foreach (var dimOut in new[] { 0, 30, 80 })
                        foreach (var dimIn in new[] { 0, 30, 80 })
                            foreach (var a in new[] { 0.0, 0.1, 0.25, 0.5, 0.75, 0.9, 1.0 })
                            {
                                double wIn, wOut, wWall, aIn, aOut, beta;
                                BgFade.Weights(hasOut, dimOut, hasIn, dimIn, a, out wIn, out wOut, out wWall);
                                BgFade.Alphas(wIn, wOut, wWall, out aIn, out aOut, out beta);
                                string what = (hasOut ? "out " + dimOut : "wallpaper") + " -> " + (hasIn ? "in " + dimIn : "wallpaper") + " at " + a;
                                Check.That(wIn >= 0 && wOut >= 0 && wWall >= 0 && wIn + wOut + wWall <= 1 + 1e-9, what + ": weights in range");
                                Check.Near(hasIn ? a * (1 - dimIn / 100.0) : 0, wIn, 1e-9, what + ": incoming weight");
                                Check.Near(hasOut ? (1 - a) * (1 - dimOut / 100.0) : 0, wOut, 1e-9, what + ": outgoing weight");
                                Check.Near(wIn, Compose(aIn, aOut, beta, 1, 0, 0), 1e-9, what + ": incoming composes");
                                Check.Near(wOut, Compose(aIn, aOut, beta, 0, 1, 0), 1e-9, what + ": outgoing composes");
                                Check.Near(wWall, Compose(aIn, aOut, beta, 0, 0, 1), 1e-9, what + ": wallpaper composes");
                                if (!hasIn) Check.Near(0, aIn, 1e-9, what + ": no incoming window");
                                if (!hasOut) Check.Near(0, aOut, 1e-9, what + ": no outgoing window");
                                // The bytes DWM gets are close enough.
                                double bIn = BgFade.ToByte(aIn) / 255.0, bOut = BgFade.ToByte(aOut) / 255.0, bBeta = BgFade.ToByte(beta) / 255.0;
                                Check.Near(wWall, Compose(bIn, bOut, bBeta, 0, 0, 1), 3.0 / 255, what + ": wallpaper in bytes");
                            }
            double i, o, w, ai, ao, b;
            BgFade.Weights(false, 0, true, 30, 1, out i, out o, out w);
            BgFade.Alphas(i, o, w, out ai, out ao, out b);
            Check.That(Math.Abs(BgFade.ToByte(ai) - 0.7 * 255) <= 0.5 && BgFade.ToByte(b) == 255, "dim 30: the layer at 70% over full black");
            Check.That(BgFade.NeedsBacking(i, o, w), "dim needs the backing");
            BgFade.Weights(false, 0, true, 0, 1, out i, out o, out w);
            Check.That(!BgFade.NeedsBacking(i, o, w), "no dim, no backing");
            Check.Equal((byte)255, BgFade.ToByte(1.2), "bytes clamp");
            Check.Equal((byte)0, BgFade.ToByte(-1), "bytes clamp at 0");
        }

        // ---- Embedding behind the icons -----------------------------------------------------------------

        static readonly IntPtr Progman = new IntPtr(0x100), DefView = new IntPtr(0x101), Wallpaper = new IntPtr(0x102),
            IconsWorker = new IntPtr(0x103), Tray = new IntPtr(0x200), Browser = new IntPtr(0x201);

        // Windows 11 24H2 and later: the icons and the wallpaper are both children of Progman.
        static BgDesktopTree Raised(int build, bool noRedirection, bool workerAbove, bool workerBelow)
        {
            var t = new BgDesktopTree { Progman = Progman, Build = build, DefView = DefView, DefViewParent = Progman };
            if (noRedirection) t.ProgmanExStyle = Native.WS_EX_NOREDIRECTIONBITMAP;
            if (workerAbove) t.ProgmanChildren.Add(new BgDesktopNode(IconsWorker, "WorkerW", false));
            t.ProgmanChildren.Add(new BgDesktopNode(DefView, "SHELLDLL_DefView", true));
            if (workerBelow) t.ProgmanChildren.Add(new BgDesktopNode(Wallpaper, "WorkerW", true));
            t.TopLevel.Add(new BgDesktopNode(Tray, "Shell_TrayWnd", true));
            t.TopLevel.Add(new BgDesktopNode(Progman, "Progman", true));
            return t;
        }

        // Before 24H2: 0x052C moved the icons into a top-level WorkerW; the next WorkerW shows the wallpaper.
        static BgDesktopTree Legacy(bool wallpaperVisible, bool windowBetween, bool withWallpaper)
        {
            var t = new BgDesktopTree { Progman = Progman, Build = 19045, DefView = DefView, DefViewParent = IconsWorker };
            t.TopLevel.Add(new BgDesktopNode(Tray, "Shell_TrayWnd", true));
            t.TopLevel.Add(new BgDesktopNode(IconsWorker, "WorkerW", true));
            if (windowBetween) t.TopLevel.Add(new BgDesktopNode(Browser, "Chrome_WidgetWin_1", true));
            if (withWallpaper) t.TopLevel.Add(new BgDesktopNode(Wallpaper, "WorkerW", wallpaperVisible));
            t.TopLevel.Add(new BgDesktopNode(Progman, "Progman", true));
            return t;
        }

        [VaelaTest]
        public static void EmbeddingOn24H2()
        {
            var p = BgEmbed.Decide(Raised(26300, true, false, true));
            Check.Equal(BgEmbedMode.Raised, p.Mode, "24H2: inside Progman");
            Check.Equal(Progman, p.Parent, "children of Progman");
            Check.Equal(DefView, p.InsertAfter, "right below the icons");
            Check.Equal(Wallpaper, p.Wallpaper, "above the wallpaper's WorkerW");
            p = BgEmbed.Decide(Raised(26300, true, true, true));
            Check.Equal(Wallpaper, p.Wallpaper, "the WorkerW below the icons, not one above them");
            p = BgEmbed.Decide(Raised(26300, true, true, false));
            Check.Equal(BgEmbedMode.Raised, p.Mode, "any WorkerW will do");
            Check.Equal(IconsWorker, p.Wallpaper, "the only WorkerW");
            p = BgEmbed.Decide(Raised(26300, false, false, false));
            Check.Equal(BgEmbedMode.Raised, p.Mode, "a 24H2 build without the wallpaper window yet");
            Check.Equal(IntPtr.Zero, p.Wallpaper, "no wallpaper window known");
            p = BgEmbed.Decide(Raised(26100, false, false, false));
            Check.Equal(BgEmbedMode.Raised, p.Mode, "24H2 is build 26100");
            p = BgEmbed.Decide(Raised(22631, true, false, false));
            Check.Equal(BgEmbedMode.Raised, p.Mode, "Progman without a redirection bitmap");
            p = BgEmbed.Decide(Raised(22631, false, false, false));
            Check.Equal(BgEmbedMode.None, p.Mode, "23H2 where 0x052C made no wallpaper layer");
            Check.That(p.Reason.Contains("wallpaper layer"), "says why: " + p.Reason);
        }

        [VaelaTest]
        public static void EmbeddingBefore24H2()
        {
            var p = BgEmbed.Decide(Legacy(true, false, true));
            Check.Equal(BgEmbedMode.Legacy, p.Mode, "legacy");
            Check.Equal(Wallpaper, p.Parent, "children of the WorkerW behind the icons");
            Check.Equal(IntPtr.Zero, p.InsertAfter, "on top of its children");
            p = BgEmbed.Decide(Legacy(true, true, true));
            Check.Equal(Wallpaper, p.Parent, "other windows in between are skipped");
            p = BgEmbed.Decide(Legacy(false, false, true));
            Check.Equal(BgEmbedMode.None, p.Mode, "a hidden wallpaper layer");
            Check.That(p.Reason.Contains("hidden"), "says why: " + p.Reason);
            p = BgEmbed.Decide(Legacy(true, false, false));
            Check.Equal(BgEmbedMode.None, p.Mode, "no wallpaper layer");
            Check.That(p.Reason.Contains("no wallpaper layer"), "says why: " + p.Reason);
            var t = Legacy(true, false, true);
            t.TopLevel.RemoveAll(n => n.Handle == IconsWorker);
            Check.Equal(BgEmbedMode.None, BgEmbed.Decide(t).Mode, "the icons' window is not top-level");
            t = Legacy(true, false, true);
            t.DefView = IntPtr.Zero;
            Check.That(BgEmbed.Decide(t).Reason.Contains("SHELLDLL_DefView"), "no icons: says so");
            t.Progman = IntPtr.Zero;
            Check.That(BgEmbed.Decide(t).Reason.Contains("Progman"), "no desktop: says so");
            Check.Equal(BgEmbedMode.None, BgEmbed.Decide(null).Mode, "nothing known");
            Same(R(0, 200, 1920, 1280), BgCoords.ToClient(R(-1920, 0, 0, 1080), new POINT(-1920, -200)), "client coordinates of a desktop spanning the virtual screen");
        }

        [VaelaTest]
        public static void EmbeddingIsTriedAgain()
        {
            var r = new BgRetry();
            bool report;
            r.Grace(0);
            Check.That(r.InGrace(1000) && !r.InGrace(BgRetry.GraceMs), "a grace period after the start");
            Check.Near(1000 + BgRetry.GraceStepMs, r.Failed(1000, out report), 1e-9, "while Explorer starts: asked again every few seconds");
            Check.That(!report && r.Failures == 0, "not counted yet");
            Check.Near(31000 + BgRetry.FirstBackoffMs, r.Failed(31000, out report), 1e-9, "after the grace period: 5 s");
            Check.That(report && r.Reported, "the desktop never got ready: the user hears of it now");
            Check.Near(36000 + 10000, r.Failed(36000, out report), 1e-9, "then twice as long");
            Check.That(!report, "only once");
            r.Failed(46000, out report);
            r.Failed(66000, out report);
            Check.Near(106000 + BgRetry.MaxBackoffMs, r.Failed(106000, out report), 1e-9, "at most a minute apart, and never given up");
            Check.That(r.Working(170000), "working again ends what the user heard of");
            Check.That(!r.Reported && !r.Working(171000), "said once");
            Check.Near(180000 + BgRetry.MaxBackoffMs, r.Failed(180000, out report), 1e-9, "it worked only briefly: still a minute");
            r.Working(250000);
            Check.Near(300000 + BgRetry.FirstBackoffMs, r.Failed(300000, out report), 1e-9, "after working a while, earlier failures are forgotten");
            Check.That(!report, "one failure is not worth telling");
            r.Failed(305000, out report);
            Check.That(!report, "nor two");
            r.Failed(315000, out report);
            Check.That(report, "three in a row are");
            r.Reset();
            Check.That(r.Failures == 0 && !r.Reported, "Reload starts afresh");
            Check.Near(400000 + BgRetry.FirstBackoffMs, r.Failed(400000, out report), 1e-9, "from 5 s");

            // The desktop windows changing under the hosts without a restart Vaela heard of.
            var l = new BgRetry();
            l.Grace(0);
            l.Working(1000);
            Check.That(l.Lost(5000), "lost soon after it started working: a failure (it keeps happening)");
            l.Working(10000);
            Check.That(!l.Lost(50000), "lost after a long while: as after a restart");
            Check.That(l.InGrace(60000), "with the grace period");
            Check.That(!new BgRetry().Lost(0), "lost before it ever worked: a grace period too");

            // A display change or resume: try again soon, but not sooner than a failure allows.
            var p = new BgRetry();
            Check.Near(1000 + BgRetry.PokeMs, p.Poke(1000), 1e-9, "no failure yet: soon");
            p.Failed(10000, out report);
            Check.Near(10000 + BgRetry.FirstBackoffMs, p.Poke(11000), 1e-9, "not sooner than 5 s after a failure");
            Check.Near(21000, p.Poke(20000), 1e-9, "later: soon");
        }

        [VaelaTest]
        public static void LeavingTheDesktopRepaintsIt()
        {
            var targets = BgEmbed.RepaintTargets(BgEmbed.Decide(Raised(26300, true, false, true)));
            Check.That(targets.Count == 2 && targets[0] == Progman && targets[1] == Wallpaper, "24H2: Progman with its children, and the wallpaper's WorkerW");
            targets = BgEmbed.RepaintTargets(BgEmbed.Decide(Legacy(true, false, true)));
            Check.That(targets.Count == 1 && targets[0] == Wallpaper, "before 24H2: the wallpaper's WorkerW the hosts were in");
            Check.Equal(0, BgEmbed.RepaintTargets(null).Count, "never embedded: nothing");
            Check.Equal(0, BgEmbed.RepaintTargets(BgEmbed.None("no desktop")).Count, "not embedded: nothing");
            var left = BgEmbed.LeftBehind(Legacy(true, true, true));
            Check.That(left.Contains(Progman) && left.Contains(IconsWorker) && left.Contains(Wallpaper), "after a crash: Progman and every top-level WorkerW");
            Check.That(!left.Contains(Browser) && !left.Contains(Tray), "never other programs' windows");
            left = BgEmbed.LeftBehind(Raised(26300, true, false, true));
            Check.That(left.Count == 1 && left[0] == Progman, "24H2: Progman, with its children");
            Check.Equal(0, BgEmbed.LeftBehind(null).Count, "nothing known");
            Check.Equal(0, BgEmbed.LeftBehind(new BgDesktopTree()).Count, "no desktop");
        }

        // ---- File types ---------------------------------------------------------------------------------

        [VaelaTest]
        public static void FileTypesByExtension()
        {
            Check.Equal(BgKind.Picture, BgKinds.FromPath(@"C:\Pictures\a.jpg"), "jpg");
            Check.Equal(BgKind.Picture, BgKinds.FromPath(@"C:\Pictures\A.PNG"), "PNG");
            Check.Equal(BgKind.Picture, BgKinds.FromPath(@"C:\Pictures\a.webp"), "webp (still)");
            Check.Equal(BgKind.Picture, BgKinds.FromPath(@"C:\Pictures\a.heic"), "heic");
            Check.Equal(BgKind.Picture, BgKinds.FromPath(@"C:\Pictures\noextension"), "no extension: a picture");
            Check.Equal(BgKind.Animated, BgKinds.FromPath(@"C:\Pictures\a.gif"), "gif animates");
            Check.Equal(BgKind.Animated, BgKinds.FromPath(@"C:\Pictures\A.GIF"), "GIF animates");
            foreach (var ext in new[] { ".mp4", ".MKV", ".webm", ".mov", ".wmv", ".avi", ".m4v", ".ts", ".mpg", ".3gp", ".ogv" })
                Check.Equal(BgKind.Video, BgKinds.FromPath(@"D:\Videos\clip" + ext), ext + " plays");
            Check.Equal(BgKind.None, BgKinds.FromPath(""), "empty");
            Check.Equal(BgKind.None, BgKinds.FromPath("   "), "blank");
            Check.Equal(BgKind.None, BgKinds.FromPath(null), "null");
            Check.Equal(BgKind.Video, BgKinds.FromPath("\"C:\\Videos\\a b.mp4\""), "quoted");
            Check.Equal(BgKind.Video, BgKinds.FromPath("file:///C:/Videos/a%20b.webm"), "a file URL");
            Check.Equal(@"C:\Videos\a b.webm", BgKinds.Normalize("file:///C:/Videos/a%20b.webm"), "a file URL becomes a path");
            Check.Equal(@"C:\x.jpg", BgKinds.Normalize("  \"C:\\x.jpg\" "), "quotes and blanks go");
            Check.Equal(Environment.GetEnvironmentVariable("WINDIR") + @"\Web\a.jpg", BgKinds.Normalize(@"%WINDIR%\Web\a.jpg"), "variables expand");
            Check.That(BgKinds.Moves(BgKind.Video) && BgKinds.Moves(BgKind.Animated) && !BgKinds.Moves(BgKind.Picture) && !BgKinds.Moves(BgKind.None), "what moves");
        }

        // ---- Sound ------------------------------------------------------------------------------------

        [VaelaTest]
        public static void AudioMonitorChoice()
        {
            var a = Mon("A", 1920, 0, false);
            var b = Mon("B", 0, 0, true);
            var c = Mon("C", -1920, 0, false);
            var d = Mon("D", -1920, -1080, false);
            Check.Equal(1, BgRules.AudioMonitor(new List<MonitorInfo> { a, b, c }), "the primary monitor");
            Check.Equal(1, BgRules.AudioMonitor(new List<MonitorInfo> { a, c }), "else the leftmost");
            Check.Equal(1, BgRules.AudioMonitor(new List<MonitorInfo> { c, d }), "same left: the top one");
            Check.Equal(0, BgRules.AudioMonitor(new List<MonitorInfo> { a }), "the only one");
            Check.Equal(-1, BgRules.AudioMonitor(new List<MonitorInfo>()), "none covered");
            Check.Equal(-1, BgRules.AudioMonitor(null), "nothing");
            var o = new BackgroundOptions { Muted = false, Volume = 50 };
            Check.Near(0.5, BgRules.Volume(o, true), 1e-9, "the volume there");
            Check.Near(0, BgRules.Volume(o, false), 1e-9, "silent elsewhere");
            o.Volume = 250;
            Check.Near(1, BgRules.Volume(o, true), 1e-9, "clamped");
            o.Muted = true;
            Check.Near(0, BgRules.Volume(o, true), 1e-9, "muted");
            Check.Near(0, BgRules.Volume(null, true), 1e-9, "no options");
            Check.Near(0.25, BgRules.PlayerVolume(0.5, 1), 1e-9, "the player gets the square (as upstream)");
            Check.Near(0.125, BgRules.PlayerVolume(0.5, 0.5), 1e-9, "times the share during a crossfade");
            Check.Near(1, BgRules.PlayerVolume(2, 2), 1e-9, "clamped");
            Check.Near(0, BgRules.PlayerVolume(-1, 1), 1e-9, "clamped at 0");
        }

        // ---- The planner --------------------------------------------------------------------------------

        static Settings Sample()
        {
            var s = new Settings();
            s.Workspaces[0].Background = @"C:\Pictures\a.jpg";
            s.Workspaces[1].Background = @"C:\Videos\b.mp4";
            s.Workspaces[1].Options = new BackgroundOptions { Muted = false, Volume = 80, Dim = 30, Blur = 20, Fill = "fit", Speed = 150 };
            return s;
        }

        [VaelaTest]
        public static void PlannerBuildsScenes()
        {
            var monitors = new List<MonitorInfo> { Mon("A", 0, 0, true), Mon("B", 1920, 0, false) };
            var plain = new Settings();
            var scene = BgPlanner.Build(plain, plain.Workspaces[0].Id, monitors, new BgEnvironment());
            Check.That(!scene.Wanted && !scene.AnyVideo, "no backgrounds: the desktop is left alone");
            Check.Equal(2, scene.Monitors.Count, "one entry per covered monitor");
            Check.That(scene.Monitors.All(m => m.Path == "" && m.Kind == BgKind.None), "the wallpaper shows");
            var s = Sample();
            scene = BgPlanner.Build(s, s.Workspaces[1].Id, monitors, new BgEnvironment());
            Check.That(scene.Wanted && scene.AnyVideo, "wanted, with a video");
            Check.Equal(600, scene.TransitionMs, "the default transition");
            var m0 = scene.Monitors[0];
            var m1 = scene.Monitors[1];
            Check.Equal(BgKind.Video, m0.Kind, "kind");
            Check.Equal(@"C:\Videos\b.mp4", m0.Path, "path");
            Check.Equal(s.Workspaces[1].Id, m0.WorkspaceId, "workspace");
            Check.Equal(BgFill.Fit, m0.Fill, "fill");
            Check.That(m0.Dim == 30 && m0.Blur == 20 && m0.Speed == 150, "the workspace's options");
            Check.That(m0.Audio && !m1.Audio, "the primary monitor plays sound");
            Check.Near(0.8, m0.Volume, 1e-9, "its volume");
            Check.Near(0, m1.Volume, 1e-9, "silent elsewhere");
            Check.That(m0.Playing && m1.Playing, "playing");
            Check.That(!BgPlanner.Build(s, s.Workspaces[1].Id, monitors, new BgEnvironment { Locked = true }).Monitors.Any(m => m.Playing), "paused when locked");
            Check.That(!BgPlanner.Build(s, s.Workspaces[1].Id, monitors, new BgEnvironment { OnBattery = true }).Monitors.Any(m => m.Playing), "paused on battery");
            var env = new BgEnvironment { Windows = new List<RECT> { RECT.FromXYWH(1920, 0, 1920, 1032), RECT.FromXYWH(0, 0, 1920, 1032) } };
            var covered = BgPlanner.Build(s, s.Workspaces[1].Id, monitors, env);
            Check.That(covered.Monitors[0].Playing, "covered but audible: plays");
            Check.That(!covered.Monitors[1].Playing, "covered and silent: paused");
            Check.That(covered.Signature() != scene.Signature(), "the scene changes when playing does");
            var picture = BgPlanner.Build(s, s.Workspaces[0].Id, monitors, new BgEnvironment());
            Check.That(picture.Monitors.All(m => m.Kind == BgKind.Picture && !m.Playing && m.Volume == 0), "pictures neither play nor sound");
            Check.That(picture.Monitors.All(m => m.Fill == BgFill.Fill && m.Dim == 0 && m.Blur == 0), "the default options");
            var none = BgPlanner.Build(s, s.Workspaces[2].Id, monitors, new BgEnvironment());
            Check.That(none.Wanted && none.Monitors.All(m => m.Path == ""), "a workspace without background: the wallpaper (others still have one)");
            var unknown = BgPlanner.Build(s, "no such workspace", monitors, new BgEnvironment());
            Check.That(unknown.Monitors.All(m => m.Path == ""), "an unknown workspace shows the wallpaper");
            s.BackgroundTransition = 5000;
            Check.Equal(2000, BgPlanner.Build(s, s.Workspaces[0].Id, monitors, null).TransitionMs, "transition clamped");
            var twins = new List<MonitorInfo> { Mon("A", 0, 0, true), Mon("A", 1920, 0, false) };
            var keys = BgPlanner.Build(s, s.Workspaces[0].Id, twins, null).Monitors.Select(m => m.Key).ToList();
            Check.That(keys.Count == 2 && keys[0] != keys[1], "monitors with the same id still get their own host");
            Check.Equal(0, BgPlanner.Build(s, s.Workspaces[0].Id, null, null).Monitors.Count, "no monitors");
        }

        [VaelaTest]
        public static void PlannerListensToTheRightKeys()
        {
            var s = Sample();
            Check.That(BgPlanner.NeedsWindows(s, s.Workspaces[1].Id), "a video needs the windows for its pause rules");
            Check.That(!BgPlanner.NeedsWindows(s, s.Workspaces[0].Id), "a picture does not");
            s.PauseWhenCovered = false;
            Check.That(!BgPlanner.NeedsWindows(s, s.Workspaces[1].Id), "no window rule: no windows needed");
            s.PauseWhenWindows = true;
            Check.That(BgPlanner.NeedsWindows(s, s.Workspaces[1].Id), "any window rule");
            Check.That(BgPlanner.Ignores("Gap") && BgPlanner.Ignores("Bindings") && BgPlanner.Ignores("SavedWallpaper"), "other modules' keys");
            Check.That(!BgPlanner.Ignores("Workspaces") && !BgPlanner.Ignores("BackgroundTransition") && !BgPlanner.Ignores("Monitors") && !BgPlanner.Ignores("*") && !BgPlanner.Ignores(null), "keys that matter");
        }
    }
}
