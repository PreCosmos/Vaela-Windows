// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;

namespace Vaela.Backgrounds
{
    // What a host needs from its surroundings: the desktop thread's renderer (BgRenderer), or a
    // stand-in in the self-tests. Called on the desktop thread only.
    internal interface IBgHostSite
    {
        IntPtr InsertAfter { get; }                               // the topmost surface goes right below this sibling
        double NowMs { get; }                                     // a monotonic clock
        IBgSurface CreateSurface(RECT clientRect, bool solid);    // throws when the desktop refuses
        BgLayer CreateLayer(BgSceneMonitor s, IBgSurface surface);
        void SurfaceFailed(Exception e);                          // dealt with once the host's Apply returns
        void SavePosition(BgLayer layer);
        long ResumePosition(string workspaceId, string path);
        void ReportBroken(string path, string why);
        void FadeStarted();
    }

    // The backgrounds of one monitor (desktop thread). Surfaces, bottom to top: a black backing
    // (only while something is dimmed), the shown layer, and during a crossfade the incoming layer
    // above it. Each surface has one constant alpha, chosen by BgFade.Alphas, so dimming and
    // crossfading cost no drawing. A layer that is still loading stays hidden (the current picture
    // stays until it is ready); a workspace without background fades the layer out, and the Windows
    // wallpaper shows. Switching back to a background that is still fading out fades it in again
    // from where it is.
    internal sealed class BgHost
    {
        sealed class Transition
        {
            public BgLayer From, To;    // either may be null: the wallpaper
            public double StartMs;
            public int DurationMs;
        }

        readonly IBgHostSite site;
        public readonly string Key;
        RECT bounds;
        POINT origin;
        BgSceneMonitor spec;
        int transitionMs, loadingTransition;
        IBgSurface backing;
        bool backingFailed;
        BgLayer front;          // shown (the outgoing side of a running transition)
        BgLayer loading;        // waiting for its first picture
        Transition fade;
        string brokenPath;      // failed; not tried again until another background is wanted here
        string wantedPath;

        public BgHost(IBgHostSite site, string key)
        {
            this.site = site;
            Key = key;
        }

        public bool Fading { get { return fade != null; } }
        public bool Idle { get { return fade == null && loading == null && front == null; } }

        // The state, for the self-tests and the log.
        public BgLayer Front { get { return front; } }
        public BgLayer Loading { get { return loading; } }
        public BgLayer Incoming { get { return fade != null ? fade.To : null; } }
        public IBgSurface Backing { get { return backing; } }

        static bool Same(string a, string b) { return string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase); }

        static bool Usable(BgLayer layer, BgSceneMonitor s)
        {
            return layer != null && !layer.IsFailed && !layer.IsDisposed && Same(layer.Path, s.Path);
        }

        RECT ClientRect { get { return BgCoords.ToClient(bounds, origin); } }

        double Progress(Transition f) { return BgFade.Progress(site.NowMs - f.StartMs, f.DurationMs); }

        public void Apply(BgSceneMonitor s, int transition, POINT org)
        {
            transitionMs = Math.Max(0, transition);
            bool first = spec == null;
            bool resized = !first && (s.Bounds.Width != bounds.Width || s.Bounds.Height != bounds.Height);
            bool moved = !first && !resized && (!s.Bounds.Equals(bounds) || org.X != origin.X || org.Y != origin.Y);
            bounds = s.Bounds;
            origin = org;
            spec = s;
            if (resized) Clear();          // surfaces keep their size: start again (positions are kept)
            else if (moved) Reposition();
            if (!Same(s.Path, wantedPath)) brokenPath = null;
            wantedPath = s.Path;
            Want(s, resized ? 0 : transitionMs, false);
        }

        // fresh: load the background again from its file even if it is shown (Reload).
        void Want(BgSceneMonitor s, int transition, bool fresh)
        {
            bool none = string.IsNullOrEmpty(s.Path) || s.Kind == BgKind.None || Same(s.Path, brokenPath);
            if (none)
            {
                DropLoading();
                if (fade != null && fade.To == null) { Steady(); return; }   // already fading out to the wallpaper
                if (fade != null) Finish();
                if (front != null) Begin(front, null, transition, 0);
                else Steady();
                return;
            }
            if (!fresh)
            {
                var target = loading ?? (fade != null ? fade.To : front);
                if (Usable(target, s)) { Adopt(target, s); Steady(); return; }
                DropLoading();
                // Back to the background that is fading in (another one was loading meanwhile): it
                // goes on fading in, as upstream keeps it (no second copy of it).
                if (fade != null && Usable(fade.To, s)) { Adopt(fade.To, s); Steady(); return; }
                if (fade == null && Usable(front, s)) { Adopt(front, s); Steady(); return; }
                if (fade != null && Usable(fade.From, s))
                {
                    // Back to the background that is fading out: it fades in again from where it is.
                    var back = fade.From;
                    var away = fade.To;
                    double p = Progress(fade);
                    fade = null;
                    Adopt(back, s);
                    Begin(away, back, transition, BgFade.ReversedOffsetMs(p, transition));
                    return;
                }
            }
            else DropLoading();
            // A new layer: it loads hidden; what shows now stays until it is ready (OnReady).
            IBgSurface surface;
            try { surface = site.CreateSurface(ClientRect, false); }
            catch (Exception e) { site.SurfaceFailed(e); return; }
            BgLayer layer;
            try { layer = site.CreateLayer(s, surface); }
            catch (Exception e)
            {
                try { surface.Dispose(); } catch (Exception) { }
                Broken(s, Describe(e), transition);
                return;
            }
            layer.Ready = OnReady;
            layer.Failed = OnFailed;
            loading = layer;
            loadingTransition = transition;
            Restack();
            try { layer.Start(site.ResumePosition(s.WorkspaceId, s.Path)); }
            catch (Exception e)
            {
                if (loading == layer) DropLoading();
                else layer.Dispose();
                Broken(s, Describe(e), transition);
            }
        }

        // s cannot be shown: say so once and show the wallpaper instead.
        void Broken(BgSceneMonitor s, string why, int transition)
        {
            site.ReportBroken(s.Path, why);
            brokenPath = s.Path;
            Want(s, transition, false);
        }

        static string Describe(Exception e) { return e.GetType().Name + ": " + e.Message; }

        // The same media wanted again (maybe by another workspace): keep it playing.
        void Adopt(BgLayer layer, BgSceneMonitor s)
        {
            if (layer.WorkspaceId != s.WorkspaceId)
            {
                site.SavePosition(layer);
                layer.WorkspaceId = s.WorkspaceId;
            }
            layer.Update(s);
        }

        void OnReady(BgLayer layer)
        {
            if (layer != loading) return;
            loading = null;
            if (fade != null) Finish();
            Begin(front, layer, loadingTransition, 0);
        }

        void OnFailed(BgLayer layer, string why)
        {
            site.ReportBroken(layer.Path, why);
            brokenPath = layer.Path;
            if (layer == loading) DropLoading();
            else if (fade != null && (fade.From == layer || fade.To == layer)) Finish();
            var s = spec;
            if (s != null) Want(s, transitionMs, false);   // a failed background that was wanted fades out
        }

        void Begin(BgLayer from, BgLayer to, int ms, double offsetMs)
        {
            if (from == null && to == null) { fade = null; front = null; Steady(); return; }
            fade = new Transition { From = from, To = to, DurationMs = Math.Max(0, ms), StartMs = site.NowMs - Math.Max(0, offsetMs) };
            front = from;
            Restack();
            Tick();
            if (fade != null) site.FadeStarted();
        }

        // Fade timer (about 60 per second while a transition runs).
        public void Tick()
        {
            var f = fade;
            if (f == null) return;
            double p = Progress(f);
            Mix(f.From, f.To, BgFade.Ease(p), p);
            if (p >= 1 && fade == f) Finish();
        }

        void Finish()
        {
            var f = fade;
            fade = null;
            if (f == null) return;
            if (f.From != null && f.From != f.To) Retire(f.From);
            front = f.To;
            Steady();
        }

        void Steady()
        {
            if (fade != null) { Tick(); return; }
            Mix(null, front, 1, 1);
        }

        // Shows outgoing and incoming at eased progress a. Sound as upstream: the incoming layer's
        // follows its opacity (eased), the outgoing one's fades linearly (p).
        void Mix(BgLayer from, BgLayer to, double a, double p)
        {
            double wIn, wOut, wWall, aIn, aOut, beta;
            BgFade.Weights(from != null, from != null ? from.Spec.Dim : 0, to != null, to != null ? to.Spec.Dim : 0, a, out wIn, out wOut, out wWall);
            BgFade.Alphas(wIn, wOut, wWall, out aIn, out aOut, out beta);
            if (BgFade.NeedsBacking(wIn, wOut, wWall))
            {
                if (EnsureBacking())
                {
                    backing.SetAlpha(BgFade.ToByte(beta));
                    backing.Show();
                }
            }
            else if (backing != null) backing.Hide();
            if (from != null) { from.Show(BgFade.ToByte(aOut)); from.SetAudioFade(1 - p); }
            if (to != null) { to.Show(BgFade.ToByte(aIn)); to.SetAudioFade(a); }
        }

        bool EnsureBacking()
        {
            if (backing != null) return true;
            if (backingFailed) return false;
            try { backing = site.CreateSurface(ClientRect, true); }
            catch (Exception e)
            {
                backingFailed = true;   // dimmed backgrounds then show the wallpaper a little instead of black
                Log.Error("Backgrounds: the dimming backing window", e);
                return false;
            }
            Restack();
            return true;
        }

        void DropLoading()
        {
            var l = loading;
            loading = null;
            if (l != null) Retire(l);
        }

        void Retire(BgLayer layer)
        {
            if (layer == null) return;
            site.SavePosition(layer);
            layer.Dispose();
        }

        // Top to bottom: the layer loading (hidden), the incoming one, the shown one, the backing.
        List<IBgSurface> Stack()
        {
            var order = new List<IBgSurface>();
            if (loading != null) order.Add(loading.Window);
            if (fade != null)
            {
                if (fade.To != null) order.Add(fade.To.Window);
                if (fade.From != null && fade.From != fade.To) order.Add(fade.From.Window);
            }
            else if (front != null) order.Add(front.Window);
            if (backing != null) order.Add(backing);
            return order;
        }

        public void Restack()
        {
            var after = site.InsertAfter;
            foreach (var w in Stack())
            {
                w.PlaceBelow(after);
                var h = w.Handle;
                if (h != IntPtr.Zero) after = h;
            }
        }

        // Every surface (IntPtr.Zero for one that Explorer destroyed: the health check notices).
        public IEnumerable<IntPtr> Handles()
        {
            foreach (var w in Stack()) yield return w.Handle;
        }

        public void MoveTo(POINT org)
        {
            if (org.X == origin.X && org.Y == origin.Y) return;
            origin = org;
            Reposition();
        }

        void Reposition()
        {
            var r = ClientRect;
            foreach (var w in Stack()) w.Move(r);
        }

        // Everything goes at once (no fade): monitor resized, desktop lost, or the host removed.
        public void Clear()
        {
            var f = fade;
            fade = null;
            var all = new List<BgLayer>();
            if (f != null) { all.Add(f.To); all.Add(f.From); }
            all.Add(front);
            all.Add(loading);
            front = null;
            loading = null;
            var done = new HashSet<BgLayer>();
            foreach (var l in all)
            {
                if (l == null || !done.Add(l)) continue;
                try { Retire(l); }
                catch (Exception e) { Log.Error("Backgrounds: removing " + l.Path, e); }
            }
            var b = backing;
            backing = null;
            backingFailed = false;
            if (b != null)
            {
                try { b.Dispose(); }
                catch (Exception e) { Log.Error("Backgrounds: removing the dimming backing window", e); }
            }
        }

        public void Dispose() { Clear(); }

        // Reload: forget failures and load the background again from its file; the one shown stays
        // until the new one is ready.
        public void Restart()
        {
            brokenPath = null;
            var s = spec;
            if (s != null) Want(s, transitionMs, true);
        }
    }
}
