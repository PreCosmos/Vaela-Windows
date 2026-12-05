// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;

namespace Vaela.Backgrounds
{
    // Self-tests of one monitor's host (BgHost) with stand-in surfaces and layers (BgTestFakes):
    // loading, crossfades, dim, reversal, failures, switching back and forth, reload, moves and
    // resizes. The clock is the test's own; nothing is shown.
    public static class BgHostTests
    {
        static readonly POINT Origin = new POINT(0, 0);

        static BgSceneMonitor Spec(string path, int dim, string workspace)
        {
            return new BgSceneMonitor
            {
                Key = "M", Bounds = RECT.FromXYWH(0, 0, 1920, 1080), Scale = 1, WorkspaceId = workspace, Path = path ?? "",
                Kind = BgKinds.FromPath(path), Fill = BgFill.Fill, Dim = dim, Speed = 100, Playing = true
            };
        }

        static BgSceneMonitor At(BgSceneMonitor s, RECT bounds)
        {
            return new BgSceneMonitor
            {
                Key = s.Key, Bounds = bounds, Scale = s.Scale, WorkspaceId = s.WorkspaceId, Path = s.Path, Kind = s.Kind,
                Fill = s.Fill, Dim = s.Dim, Speed = s.Speed, Playing = s.Playing
            };
        }

        static double Alpha(BgFakeSurface s) { return s == null || !s.Visible ? 0 : s.Alpha / 255.0; }

        // What shows, from the surfaces' alphas: the weights of the incoming and outgoing pictures and
        // of the wallpaper (the rest is black).
        static void Shown(BgHost host, BgFakeLayer incoming, BgFakeLayer outgoing, out double wIn, out double wOut, out double wWall)
        {
            double i = incoming != null ? Alpha(incoming.Surface) : 0, o = outgoing != null ? Alpha(outgoing.Surface) : 0;
            double b = Alpha(host.Backing as BgFakeSurface);
            wIn = i;
            wOut = (1 - i) * o;
            wWall = (1 - i) * (1 - o) * (1 - b);
        }

        static void Ready(BgFakeSite site, BgHost host, double nowMs)
        {
            foreach (var l in site.Layers.ToList()) if (!l.IsDisposed && !l.IsReady) l.MakeReady();
            site.Now = nowMs;
            host.Tick();
        }

        [VaelaTest]
        public static void FirstBackgroundFadesIn()
        {
            var site = new BgFakeSite();
            var host = new BgHost(site, "M");
            host.Apply(Spec(@"C:\a.jpg", 0, "w1"), 600, Origin);
            Check.Equal(1, site.Layers.Count, "one layer loads");
            var a = site.Layers[0];
            Check.That(a.Started && host.Loading == a && host.Front == null, "loading");
            Check.That(!a.Surface.Visible, "hidden while it loads");
            Check.Equal(site.After, a.Surface.After, "right below the icons");
            Check.That(host.Fading == false && !host.Idle, "waiting");
            a.MakeReady();
            Check.That(host.Fading && host.Incoming == a && site.Fades == 1, "fades in once ready");
            Check.That(a.Surface.Visible && a.Surface.Alpha == 0, "shown, still transparent");
            site.Now = 300;
            host.Tick();
            Check.Equal((int)BgFade.ToByte(0.5), a.Surface.Alpha, "half way (eased)");
            Check.Near(0.5, a.AudioShare, 1e-9, "sound follows the picture");
            site.Now = 150;   // the clock never goes back in reality; a tick in between changes nothing odd
            host.Tick();
            site.Now = 600;
            host.Tick();
            Check.That(!host.Fading && host.Front == a, "done");
            Check.Equal(255, a.Surface.Alpha, "opaque");
            Check.That(host.Backing == null || !host.Backing.Visible, "no backing without dim");
            Check.Near(1, a.AudioShare, 1e-9, "full sound");
        }

        [VaelaTest]
        public static void DimIsTheLayersAlphaOverBlack()
        {
            var site = new BgFakeSite();
            var host = new BgHost(site, "M");
            host.Apply(Spec(@"C:\a.jpg", 30, "w1"), 600, Origin);
            var a = site.Layers[0];
            a.MakeReady();
            site.Now = 300;
            host.Tick();
            double wIn, wOut, wWall;
            Shown(host, a, null, out wIn, out wOut, out wWall);
            Check.Near(0.5 * 0.7, wIn, 1.5 / 255, "half faded in, dimmed");
            Check.Near(0.5, wWall, 1.5 / 255, "the wallpaper still half there");
            site.Now = 600;
            host.Tick();
            Shown(host, a, null, out wIn, out wOut, out wWall);
            Check.Near(0.7, wIn, 1.0 / 255, "70% of the picture");
            Check.Near(0, wWall, 1e-9, "no wallpaper");
            var backing = (BgFakeSurface)host.Backing;
            Check.That(backing != null && backing.Visible && backing.Alpha == 255 && backing.Solid, "full black below");
            Check.Equal(a.Surface.Handle, backing.After, "the backing is below the layer");
            host.Apply(Spec(@"C:\a.jpg", 0, "w1"), 600, Origin);
            Check.Equal(1, site.Layers.Count, "an option change keeps the layer");
            Check.That(a.Updates >= 1, "the layer got the new options");
            Check.That(a.Surface.Alpha == 255 && !backing.Visible, "undimmed at once, no backing");
            host.Apply(Spec(@"C:\a.jpg", 50, "w1"), 600, Origin);
            Check.Equal((int)BgFade.ToByte(0.5), a.Surface.Alpha, "dim 50");
            Check.That(backing.Visible, "black again below");
        }

        [VaelaTest]
        public static void SwitchingCrossfades()
        {
            var site = new BgFakeSite();
            var host = new BgHost(site, "M");
            host.Apply(Spec(@"C:\a.jpg", 0, "w1"), 600, Origin);
            var a = site.Layers[0];
            Ready(site, host, 1000);
            host.Apply(Spec(@"C:\b.gif", 30, "w2"), 600, Origin);
            var b = site.Layers[1];
            Check.That(host.Loading == b && host.Front == a && a.Surface.Alpha == 255, "the old one stays while the new one loads");
            Check.Equal(site.After, b.Surface.After, "the loading layer on top");
            Check.Equal(b.Surface.Handle, a.Surface.After, "the shown one below it");
            site.Now = 1100;
            b.MakeReady();
            Check.That(host.Incoming == b && host.Front == a, "crossfading");
            site.Now = 1400;
            host.Tick();
            double wIn, wOut, wWall;
            Shown(host, b, a, out wIn, out wOut, out wWall);
            Check.Near(0.5 * 0.7, wIn, 1.5 / 255, "half of the new one, dimmed");
            Check.Near(0.5, wOut, 1.5 / 255, "half of the old one");
            Check.Near(0, wWall, 1.5 / 255, "no wallpaper in between");
            Check.Near(0.5, b.AudioShare, 1e-9, "incoming sound: eased");
            Check.Near(0.5, a.AudioShare, 1e-9, "outgoing sound: linear");
            site.Now = 1700;
            host.Tick();
            Check.That(!host.Fading && host.Front == b, "done");
            Check.That(a.IsDisposed && a.Stopped && a.Surface.Disposed, "the old layer is gone");
            Check.Equal(site.After, b.Surface.After, "the new one right below the icons");
        }

        [VaelaTest]
        public static void CutWithoutTransition()
        {
            var site = new BgFakeSite();
            var host = new BgHost(site, "M");
            host.Apply(Spec(@"C:\a.jpg", 0, "w1"), 0, Origin);
            var a = site.Layers[0];
            a.MakeReady();
            Check.That(!host.Fading && host.Front == a && a.Surface.Alpha == 255, "shown at once");
            host.Apply(Spec(@"C:\b.jpg", 0, "w2"), 0, Origin);
            site.Layers[1].MakeReady();
            Check.That(!host.Fading && host.Front == site.Layers[1] && a.IsDisposed, "replaced at once");
            host.Apply(Spec("", 0, "w3"), 0, Origin);
            Check.That(host.Idle && site.Layers[1].IsDisposed, "gone at once: the wallpaper shows");
        }

        [VaelaTest]
        public static void SwitchingBackReversesTheFade()
        {
            var site = new BgFakeSite();
            var host = new BgHost(site, "M");
            host.Apply(Spec(@"C:\a.mp4", 0, "w1"), 600, Origin);
            var a = site.Layers[0];
            Ready(site, host, 1000);
            host.Apply(Spec("", 0, "w2"), 600, Origin);
            Check.That(host.Fading && host.Incoming == null && host.Front == a, "fades out to the wallpaper");
            site.Now = 1150;
            host.Tick();
            double wIn, wOut, wWall;
            Shown(host, null, a, out wIn, out wOut, out wWall);
            double before = wOut;
            Check.Near(1 - BgFade.Ease(0.25), before, 1.5 / 255, "a quarter of the way out");
            host.Apply(Spec(@"C:\a.mp4", 0, "w1"), 600, Origin);
            Check.Equal(1, site.Layers.Count, "no new layer: the same one comes back");
            Check.That(host.Incoming == a && !a.IsDisposed, "fading back in");
            Shown(host, a, null, out wIn, out wOut, out wWall);
            Check.Near(before, wIn, 1.5 / 255, "from where it was: no jump");
            site.Now = 1150 + 150;
            host.Tick();
            Shown(host, a, null, out wIn, out wOut, out wWall);
            Check.That(wIn > before, "and on, towards opaque");
            site.Now = 5000;
            host.Tick();
            Check.That(!host.Fading && host.Front == a && a.Surface.Alpha == 255, "back in full");
            // Back to the outgoing one in the middle of a crossfade.
            host.Apply(Spec(@"C:\b.jpg", 0, "w2"), 600, Origin);
            var b = site.Layers[1];
            Ready(site, host, 5300);
            Check.That(host.Incoming == b && host.Front == a, "crossfading to b");
            host.Apply(Spec(@"C:\a.mp4", 0, "w1"), 600, Origin);
            Check.Equal(2, site.Layers.Count, "still no new layer");
            Check.That(host.Incoming == a && host.Front == b, "a fades back in over b");
            Shown(host, a, b, out wIn, out wOut, out wWall);
            Check.Near(0.5, wIn, 1.5 / 255, "a at half again");
            site.Now = 9000;
            host.Tick();
            Check.That(host.Front == a && b.IsDisposed && !a.IsDisposed, "b went away");
        }

        [VaelaTest]
        public static void BackToTheIncomingBackgroundKeepsIt()
        {
            // a to b crossfading, c wanted meanwhile (still loading), then b again before the fade ends.
            var site = new BgFakeSite();
            var host = new BgHost(site, "M");
            host.Apply(Spec(@"C:\a.jpg", 0, "w1"), 600, Origin);
            var a = site.Layers[0];
            Ready(site, host, 1000);
            host.Apply(Spec(@"C:\b.mp4", 0, "w2"), 600, Origin);
            var b = site.Layers[1];
            Ready(site, host, 1100);
            site.Now = 1250;
            host.Tick();
            Check.That(host.Incoming == b && host.Front == a, "a to b, a quarter of the way");
            double wIn, wOut, wWall;
            Shown(host, b, a, out wIn, out wOut, out wWall);
            double before = wIn;
            host.Apply(Spec(@"C:\c.jpg", 0, "w3"), 600, Origin);
            var c = site.Layers[2];
            Check.That(host.Loading == c && host.Incoming == b && host.Front == a, "c loads while b goes on fading in");
            host.Apply(Spec(@"C:\b.mp4", 0, "w2"), 600, Origin);
            Check.Equal(3, site.Layers.Count, "no second copy of b");
            Check.That(c.IsDisposed && c.Stopped && host.Loading == null, "c is dropped");
            Check.That(host.Incoming == b && host.Front == a && !b.IsDisposed && !a.IsDisposed, "the same b still fades in over a");
            Shown(host, b, a, out wIn, out wOut, out wWall);
            Check.Near(before, wIn, 1.5 / 255, "from where it was: no jump");
            site.Now = 1400;
            host.Tick();
            Shown(host, b, a, out wIn, out wOut, out wWall);
            Check.That(wIn > before, "and on, towards opaque");
            site.Now = 5000;
            host.Tick();
            Check.That(!host.Fading && host.Front == b && !b.IsDisposed && a.IsDisposed, "b shown, a gone");
            Check.Equal(3, site.Layers.Count, "still three layers in all");
        }

        [VaelaTest]
        public static void RepeatedSwitchingLeavesNothingBehind()
        {
            var site = new BgFakeSite();
            var host = new BgHost(site, "M");
            var paths = new[] { @"C:\a.jpg", @"C:\b.gif", @"C:\c.mp4", "", @"C:\d.png" };
            var rnd = new Random(7);
            for (int i = 0; i < 300; i++)
            {
                host.Apply(Spec(paths[rnd.Next(paths.Length)], rnd.Next(3) * 30, "w" + rnd.Next(3)), rnd.Next(2) == 0 ? 0 : 600, Origin);
                foreach (var l in site.Layers.ToList()) if (!l.IsDisposed && !l.IsReady && rnd.Next(3) == 0) l.MakeReady();
                site.Now += rnd.Next(0, 700);
                host.Tick();
                int live = site.Layers.Count(l => !l.IsDisposed);
                Check.That(live <= 3, "at most outgoing, incoming and loading at step " + i + " (" + live + ")");
                Check.That(site.Surfaces.Count(s => !s.Disposed) <= 4, "at most those and the backing at step " + i);
            }
            site.Now += 5000;
            host.Tick();
            foreach (var l in site.Layers.ToList()) if (!l.IsDisposed && !l.IsReady) l.MakeReady();
            site.Now += 5000;
            host.Tick();
            Check.That(!host.Fading && host.Loading == null, "settled");
            Check.That(site.Layers.Count(l => !l.IsDisposed) <= 1, "only the shown layer is left");
            foreach (var l in site.Layers.Where(x => x.IsDisposed)) Check.That(l.Stopped && l.Surface.Disposed, "a retired layer stopped and lost its window");
            host.Dispose();
            Check.That(site.Surfaces.All(s => s.Disposed), "every window goes with the host");
            Check.That(site.Layers.All(l => l.IsDisposed && l.Stopped), "every layer stopped");
            Check.That(site.Broken.Count == 0 && site.SurfaceError == null, "nothing failed");
        }

        [VaelaTest]
        public static void BrokenBackgroundShowsTheWallpaper()
        {
            var site = new BgFakeSite();
            var host = new BgHost(site, "M");
            host.Apply(Spec(@"C:\a.jpg", 0, "w1"), 600, Origin);
            var a = site.Layers[0];
            Ready(site, host, 1000);
            host.Apply(Spec(@"C:\broken.mp4", 0, "w2"), 600, Origin);
            var b = site.Layers[1];
            b.Fail("no codec");
            Check.That(site.Broken.Contains(@"C:\broken.mp4"), "reported");
            Check.That(b.IsDisposed && host.Loading == null, "the broken layer is gone");
            Check.That(host.Fading && host.Incoming == null && host.Front == a, "the old background fades out: the workspace shows the wallpaper");
            site.Now = 5000;
            host.Tick();
            Check.That(host.Idle && a.IsDisposed, "the wallpaper");
            host.Apply(Spec(@"C:\broken.mp4", 40, "w2"), 600, Origin);
            Check.Equal(2, site.Layers.Count, "not tried again for an option change");
            host.Apply(Spec(@"C:\a.jpg", 0, "w1"), 600, Origin);
            Check.Equal(3, site.Layers.Count, "another background loads");
            Ready(site, host, 6000);
            host.Apply(Spec(@"C:\broken.mp4", 0, "w2"), 600, Origin);
            Check.Equal(4, site.Layers.Count, "tried again when wanted again");
            // A layer that fails while shown fades out.
            var c = site.Layers[3];
            Ready(site, host, 9000);
            Check.That(host.Front == c, "shown");
            c.Fail("decoder crashed");
            Check.That(host.Fading && host.Incoming == null && host.Front == c, "fades out");
            // A refused window: the site hears of it, nothing is left half made.
            var site2 = new BgFakeSite { RefuseSurfaces = true };
            var host2 = new BgHost(site2, "M");
            host2.Apply(Spec(@"C:\a.jpg", 0, "w1"), 600, Origin);
            Check.That(site2.SurfaceError != null && site2.Layers.Count == 0 && host2.Idle, "the renderer deals with a refused window");
        }

        [VaelaTest]
        public static void VideosResumePerWorkspace()
        {
            var site = new BgFakeSite();
            var host = new BgHost(site, "M");
            host.Apply(Spec(@"C:\v.mp4", 0, "w1"), 600, Origin);
            var v = site.Layers[0];
            Check.Equal(0L, v.ResumedAt, "from the start");
            Ready(site, host, 1000);
            v.PositionValue = 40000000;
            host.Apply(Spec(@"C:\v.mp4", 0, "w2"), 600, Origin);
            Check.Equal(1, site.Layers.Count, "the same video on another workspace keeps playing");
            Check.Equal("w2", v.WorkspaceId, "now for that workspace");
            Check.Equal(40000000L, site.ResumePosition("w1", @"C:\v.mp4"), "the first workspace's position is kept");
            v.PositionValue = 70000000;
            host.Apply(Spec(@"C:\p.jpg", 0, "w3"), 600, Origin);
            Ready(site, host, 5000);
            Check.That(v.IsDisposed, "replaced");
            Check.Equal(70000000L, site.ResumePosition("w2", @"C:\v.mp4"), "the second workspace's position is kept");
            host.Apply(Spec(@"C:\v.mp4", 0, "w1"), 600, Origin);
            Check.Equal(40000000L, site.Layers.Last().ResumedAt, "back on the first workspace: where it was there");
        }

        [VaelaTest]
        public static void MovesResizesAndReloads()
        {
            var site = new BgFakeSite();
            var host = new BgHost(site, "M");
            var s = Spec(@"C:\a.jpg", 30, "w1");
            host.Apply(s, 600, Origin);
            var a = site.Layers[0];
            Ready(site, host, 1000);
            Check.That(a.Surface.Rect.Equals(RECT.FromXYWH(0, 0, 1920, 1080)), "at the monitor");
            host.Apply(At(s, RECT.FromXYWH(100, 50, 1920, 1080)), 600, Origin);
            Check.That(site.Layers.Count == 1 && a.Surface.Rect.Left == 100 && a.Surface.Rect.Top == 50, "moved, same layer");
            Check.That(host.Backing != null && ((BgFakeSurface)host.Backing).Rect.Left == 100, "the backing moved too");
            host.MoveTo(new POINT(-1920, 0));
            Check.Equal(2020, a.Surface.Rect.Left, "client coordinates of a desktop starting left of the primary monitor");
            host.Apply(At(s, RECT.FromXYWH(0, 0, 2560, 1440)), 600, new POINT(-1920, 0));
            Check.That(a.IsDisposed && host.Backing == null, "resized: everything starts over");
            var big = site.Layers[1];
            Check.That(big.Surface.Width == 2560 && big.Surface.Height == 1440 && big.Surface.Rect.Left == 1920, "at the new size");
            big.MakeReady();
            Check.That(!host.Fading && big.Surface.Alpha == (int)BgFade.ToByte(0.7), "shown at once after a resize");
            host.Restart();
            var fresh = site.Layers[2];
            Check.That(host.Loading == fresh && host.Front == big && big.Surface.Visible, "reload: the shown one stays while the file loads again");
            fresh.MakeReady();
            Check.That(host.Incoming == fresh && host.Front == big, "then crossfades");
            site.Now = 9000;
            host.Tick();
            Check.That(big.IsDisposed && host.Front == fresh, "the old one goes");
            Check.That(host.Handles().All(h => h != IntPtr.Zero), "every surface has a window");
        }
    }
}
