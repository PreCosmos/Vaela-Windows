// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Threading;
using System.Windows.Threading;

namespace Vaela.Backgrounds
{
    // One background shown on one monitor, drawn into its own surface. Subclasses: pictures,
    // animated GIFs, videos. Created, updated and disposed on the desktop thread; the work (decoding)
    // runs on threads of their own, which draw into the surface (under its lock) and report back
    // through post (onto the desktop thread).
    internal abstract class BgLayer
    {
        public readonly string Path;
        public readonly BgKind Kind;
        public readonly IBgSurface Window;
        readonly Action<Action> post;
        public string WorkspaceId;
        BgSceneMonitor spec;
        bool shown;

        public bool IsReady { get; private set; }     // the first picture is in the surface
        public bool IsFailed { get; private set; }
        public Action<BgLayer> Ready;                 // desktop thread
        public Action<BgLayer, string> Failed;        // desktop thread
        protected volatile bool Disposed;

        protected BgLayer(BgSceneMonitor s, IBgSurface window, Action<Action> post)
        {
            Path = s.Path; Kind = s.Kind; WorkspaceId = s.WorkspaceId; Window = window; spec = s;
            this.post = post;
        }

        public static BgLayer Create(BgSceneMonitor s, IBgSurface window, Action<Action> post)
        {
            switch (s.Kind)
            {
                case BgKind.Video: return new BgVideoLayer(s, window, post);
                case BgKind.Animated: return new BgGifLayer(s, window, post);
                default: return new BgPictureLayer(s, window, post);
            }
        }

        public bool IsDisposed { get { return Disposed; } }

        // The latest options for this monitor (read from any thread).
        public BgSceneMonitor Spec
        {
            get { return Volatile.Read(ref spec); }
            protected set { Volatile.Write(ref spec, value); }
        }

        public abstract void Start(long resumeHns);

        // Same media, new options or play state (desktop thread).
        public virtual void Update(BgSceneMonitor s) { Spec = s; }

        // During a crossfade: the share of the layer's volume (1 = all).
        public virtual void SetAudioFade(double share) { }

        // Playback position of a video, in 100 ns units.
        public virtual long Position { get { return 0; } }

        public void Show(byte alpha)
        {
            Window.SetAlpha(alpha);
            if (!shown) { shown = true; Window.Show(); }
        }

        protected void SignalReady()
        {
            Post(delegate
            {
                if (Disposed || IsReady || IsFailed) return;
                IsReady = true;
                var h = Ready;
                if (h != null) h(this);
            });
        }

        protected void SignalFailed(string why)
        {
            Post(delegate
            {
                if (Disposed || IsFailed) return;
                IsFailed = true;
                var h = Failed;
                if (h != null) h(this, why);
            });
        }

        protected void Post(Action a)
        {
            try { post(a); }
            catch (Exception e) { Log.Error("Backgrounds: posting to the desktop thread", e); }
        }

        // Stops the work and destroys the surface (desktop thread).
        public void Dispose()
        {
            if (Disposed) return;
            Disposed = true;
            try { StopWork(); }
            catch (Exception e) { Log.Error("Backgrounds: stopping " + Path, e); }
            try { Window.Dispose(); }
            catch (Exception e) { Log.Error("Backgrounds: removing the window of " + Path, e); }
        }

        protected virtual void StopWork() { }

        // A short description of a failure for the log.
        protected static string Describe(Exception e)
        {
            var inner = e;
            while (inner.InnerException != null && (inner is System.Reflection.TargetInvocationException || inner is TypeInitializationException)) inner = inner.InnerException;
            return inner.GetType().Name + ": " + inner.Message;
        }

        // Waits a little for a worker thread to end; it never touches the surface after Dispose, so
        // this only lets it release its decoder before the next one starts.
        protected static void Join(Thread t, int ms, string what)
        {
            if (t == null || t == Thread.CurrentThread) return;
            try { if (!t.Join(ms)) Log.Info("Backgrounds: " + what + " is still finishing a frame; it stops on its own"); }
            catch (Exception) { }
        }
    }

    // Runs one job on a background STA thread (WPF imaging objects want an STA thread of their own).
    internal static class BgWorker
    {
        public static Thread Start(string name, ThreadStart body)
        {
            var t = new Thread(delegate ()
            {
                try { body(); }
                catch (Exception e) { Log.Error("Backgrounds: " + name, e); }
                finally
                {
                    // WPF imaging gave this thread a dispatcher (and a hidden window); let it go now.
                    try
                    {
                        var d = Dispatcher.FromThread(Thread.CurrentThread);
                        if (d != null) d.InvokeShutdown();
                    }
                    catch (Exception) { }
                }
            }) { IsBackground = true, Name = "Vaela " + name, Priority = ThreadPriority.BelowNormal };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            return t;
        }
    }
}
