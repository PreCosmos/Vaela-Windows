// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace Vaela.Backgrounds
{
    // Stand-ins for the self-tests: a surface that keeps what is drawn into it instead of showing a
    // window, a host site without a desktop, a layer that becomes ready when told, and a queue that
    // plays the desktop thread. Nothing here creates a window or touches the desktop.

    internal sealed class BgFakeSurface : IBgSurface
    {
        static int counter;
        public readonly IntPtr Id;
        public readonly bool Solid;
        public RECT Rect;
        public IntPtr After = new IntPtr(-1);
        public volatile bool Disposed;
        public bool Shown;
        public int AlphaValue = -1, Moves;
        public int Writes, Draws, Presents;   // under Sync
        public int[] Last;                    // the last picture written or frame drawn, top row first
        public int LastW, LastH;
        public readonly object Sync = new object();

        public BgFakeSurface(RECT rect, bool solid)
        {
            Id = new IntPtr(0x1000 + Interlocked.Increment(ref counter));
            Rect = rect;
            Solid = solid;
        }

        public IntPtr Handle { get { return Disposed ? IntPtr.Zero : Id; } }
        public int Width { get { return Math.Max(1, Rect.Width); } }
        public int Height { get { return Math.Max(1, Rect.Height); } }
        public bool Alive { get { return !Disposed; } }
        public bool Visible { get { return Shown; } }
        public int Alpha { get { return AlphaValue; } }

        public void SetAlpha(byte a) { AlphaValue = a; }
        public void Show() { Shown = true; }
        public void Hide() { Shown = false; }
        public void Move(RECT r) { Rect = RECT.FromXYWH(r.Left, r.Top, Width, Height); Moves++; }
        public void PlaceBelow(IntPtr after) { After = after; }
        public void Dispose() { lock (Sync) Disposed = true; }

        public bool Write(int[] px, int w, int h)
        {
            lock (Sync)
            {
                if (Disposed || px == null || w != Width || h != Height || px.Length < w * h) return false;
                Last = (int[])px.Clone(); LastW = w; LastH = h;
                Writes++;
                return true;
            }
        }

        public bool Draw(IntPtr pixels, int w, int h, int rowPixels, bool bottomUp, RECT dst, bool clear)
        {
            lock (Sync)
            {
                if (Disposed || pixels == IntPtr.Zero || w <= 0 || h <= 0) return false;
                var px = new int[w * h];
                for (int y = 0; y < h; y++)
                {
                    int row = bottomUp ? h - 1 - y : y;   // where the picture's row y is in memory
                    Marshal.Copy(BgNative.Offset(pixels, (long)row * rowPixels * 4), px, y * w, w);
                }
                Last = px; LastW = w; LastH = h;
                Draws++;
                return true;
            }
        }

        public bool Draw(int[] px, int w, int h, RECT dst, bool clear)
        {
            lock (Sync)
            {
                if (Disposed || px == null || px.Length < w * h) return false;
                Last = (int[])px.Clone(); LastW = w; LastH = h;
                Draws++;
                return true;
            }
        }

        public void Present() { lock (Sync) { if (!Disposed) Presents++; } }

        public int Count(string what)
        {
            lock (Sync) return what == "writes" ? Writes : what == "draws" ? Draws : Presents;
        }

        // The pixel at x, y of the last picture (0 if none).
        public int Pixel(int x, int y)
        {
            lock (Sync) return Last == null || x < 0 || y < 0 || x >= LastW || y >= LastH ? 0 : Last[y * LastW + x];
        }
    }

    internal sealed class BgFakeSite : IBgHostSite
    {
        public IntPtr After = new IntPtr(0x77);
        public double Now;
        public bool RefuseSurfaces;
        public Exception SurfaceError;
        public int Fades;
        public readonly List<BgFakeSurface> Surfaces = new List<BgFakeSurface>();
        public readonly List<BgFakeLayer> Layers = new List<BgFakeLayer>();
        public readonly List<string> Broken = new List<string>();
        public readonly Dictionary<string, long> Positions = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        public IntPtr InsertAfter { get { return After; } }
        public double NowMs { get { return Now; } }

        public IBgSurface CreateSurface(RECT clientRect, bool solid)
        {
            if (RefuseSurfaces) throw new InvalidOperationException("The desktop refuses windows");
            var s = new BgFakeSurface(clientRect, solid);
            Surfaces.Add(s);
            return s;
        }

        public BgLayer CreateLayer(BgSceneMonitor s, IBgSurface surface)
        {
            var l = new BgFakeLayer(s, surface);
            Layers.Add(l);
            return l;
        }

        public void SurfaceFailed(Exception e) { if (SurfaceError == null) SurfaceError = e; }

        public void SavePosition(BgLayer layer)
        {
            if (layer != null && layer.Kind == BgKind.Video && layer.IsReady) Positions[layer.WorkspaceId + "|" + layer.Path] = layer.Position;
        }

        public long ResumePosition(string workspaceId, string path)
        {
            long p;
            return Positions.TryGetValue(workspaceId + "|" + path, out p) ? p : 0;
        }

        public void ReportBroken(string path, string why) { Broken.Add(path); }
        public void FadeStarted() { Fades++; }
    }

    internal sealed class BgFakeLayer : BgLayer
    {
        public bool Started, Stopped;
        public long ResumedAt = -1;
        public int Updates;
        public double AudioShare = -1;
        public long PositionValue;

        public BgFakeLayer(BgSceneMonitor s, IBgSurface surface) : base(s, surface, a => a()) { }

        public BgFakeSurface Surface { get { return (BgFakeSurface)Window; } }
        public override long Position { get { return PositionValue; } }

        public override void Start(long resumeHns) { Started = true; ResumedAt = resumeHns; }
        public override void Update(BgSceneMonitor s) { base.Update(s); Updates++; }
        public override void SetAudioFade(double share) { AudioShare = share; }
        protected override void StopWork() { Stopped = true; }

        public void MakeReady() { SignalReady(); }
        public void Fail(string why) { SignalFailed(why); }
    }

    // Plays the desktop thread for real layers: what they post runs on the test's own thread.
    internal sealed class BgTestQueue
    {
        readonly ConcurrentQueue<Action> queue = new ConcurrentQueue<Action>();

        public void Post(Action a) { queue.Enqueue(a); }

        // Runs what was posted until done() holds or timeoutMs pass.
        public bool RunUntil(Func<bool> done, int timeoutMs)
        {
            var clock = Stopwatch.StartNew();
            while (true)
            {
                Action a;
                while (queue.TryDequeue(out a)) a();
                if (done()) return true;
                if (clock.ElapsedMilliseconds > timeoutMs) return false;
                Thread.Sleep(5);
            }
        }

        // Runs what was posted for a while.
        public void RunFor(int ms) { RunUntil(delegate { return false; }, ms); }
    }
}
