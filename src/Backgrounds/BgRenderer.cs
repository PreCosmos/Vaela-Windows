// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Threading;

namespace Vaela.Backgrounds
{
    // The desktop thread: an STA thread with its own WPF dispatcher that owns everything placed
    // inside Explorer's desktop windows. Child windows of another process share its input queue,
    // so they live here, never on Vaela's UI thread: a busy or hung Explorer cannot freeze Vaela.
    // The service posts scenes; this embeds the hosts behind the icons, keeps them there (Explorer
    // restarts, wallpaper changes, display changes) and runs the crossfades. Layers report back
    // here too (Post). Nothing here waits for the UI thread.
    // When the desktop cannot take the hosts (Explorer starting, restarting or refusing a window),
    // nothing is drawn there and the Windows wallpaper shows, untouched; this keeps trying (BgRetry)
    // and tells the service when the user should hear of it and when drawing works again.
    internal sealed class BgRenderer : IBgHostSite
    {
        readonly Thread thread;
        readonly ManualResetEvent started = new ManualResetEvent(false);
        readonly Action<string> cannotDraw;      // called on the UI thread: the user should hear of it
        readonly Action drawingAgain;            // called on the UI thread: that failure is over
        readonly BgDesktop desktop = new BgDesktop();
        readonly BgRetry retry = new BgRetry();
        readonly Dictionary<string, BgHost> hosts = new Dictionary<string, BgHost>();
        readonly Dictionary<string, long> positions = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Stopwatch clock = Stopwatch.StartNew();
        Dispatcher dispatcher;
        DispatcherTimer fadeTimer, healthTimer, retryTimer;
        double retryAt;           // when the pending retry runs (retryTimer enabled)
        BgScene scene;
        Exception surfaceError;
        volatile bool closing;
        bool waitingLogged, mediaNoticeShown;
        int taskbarCreated;

        BgRenderer(Action<string> cannotDraw, Action drawingAgain)
        {
            this.cannotDraw = cannotDraw;
            this.drawingAgain = drawingAgain;
            thread = new Thread(Run) { IsBackground = true, Name = "Vaela backgrounds" };
            thread.SetApartmentState(ApartmentState.STA);
        }

        public static BgRenderer Start(Action<string> cannotDraw, Action drawingAgain)
        {
            var r = new BgRenderer(cannotDraw, drawingAgain);
            r.thread.Start();
            if (!r.started.WaitOne(5000) || r.dispatcher == null) throw new InvalidOperationException("The backgrounds thread did not start");
            return r;
        }

        void Run()
        {
            try
            {
                dispatcher = Dispatcher.CurrentDispatcher;
                dispatcher.UnhandledException += delegate (object s, DispatcherUnhandledExceptionEventArgs e)
                {
                    Log.Error("Backgrounds thread", e.Exception);
                    e.Handled = true;
                };
                retry.Grace(NowMs);   // Vaela may start before Explorer at sign-in
                fadeTimer = new DispatcherTimer(DispatcherPriority.Render, dispatcher) { Interval = TimeSpan.FromMilliseconds(15) };
                fadeTimer.Tick += delegate { Services.Safe(FadeTick, "Backgrounds fade"); };
                healthTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(2) };
                healthTimer.Tick += delegate { Services.Safe(CheckHealth, "Backgrounds health check"); };
                retryTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher);
                retryTimer.Tick += delegate
                {
                    retryTimer.Stop();
                    if (!closing) Services.Safe(Retry, "Backgrounds: embedding again");
                };
                taskbarCreated = BgNative.RegisterWindowMessage("TaskbarCreated");
                try { BgWindow.CreateEventWindow(OnWindowMessage, taskbarCreated); }
                catch (Exception e) { Log.Error("Backgrounds: Explorer restarts will not be noticed", e); }
                if (BgMarker.Exists)   // read before this run embeds anything
                    dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate { Services.Safe(RepaintAfterCrash, "Backgrounds: repainting the desktop"); }));
                started.Set();
                Dispatcher.Run();
            }
            catch (Exception e) { Log.Error("Backgrounds thread ended", e); }
            finally { started.Set(); }
        }

        // ---- From the UI thread ----------------------------------------------------------------

        public void Show(BgScene s) { Post(delegate { Apply(s); }); }

        // Reload: forget failures, load every background again from its file, try embedding again now.
        public void Reload()
        {
            Post(delegate
            {
                reported.Clear();
                retry.Reset();
                CancelRetry();
                foreach (var h in hosts.Values.ToList()) h.Restart();
                if (HandleSurfaceError()) return;
                if (scene != null) Apply(scene);
                UpdateFadeTimer();
            });
        }

        // The display setup changed or the computer woke up: check the hosts soon (or, while nothing
        // could be embedded, try again soon).
        public void Revalidate() { Post(delegate { Later(500, Recheck); }); }

        // Runs a on the desktop thread (from any thread; layers report through this).
        void Post(Action a)
        {
            var d = dispatcher;
            if (d == null || closing) return;
            d.BeginInvoke(DispatcherPriority.Normal, new Action(delegate { if (!closing) Services.Safe(a, "Backgrounds"); }));
        }

        // Removes everything from the desktop and ends the thread (UI thread, at most about timeout
        // plus one second, even when Explorer hangs).
        public void Shutdown(TimeSpan timeout)
        {
            var d = dispatcher;
            if (d == null) return;
            try
            {
                d.Invoke(DispatcherPriority.Send, timeout, new Action(delegate
                {
                    Services.Safe(delegate
                    {
                        closing = true;
                        fadeTimer.Stop();
                        healthTimer.Stop();
                        retryTimer.Stop();
                        LeaveDesktop(true);
                        BgWindow.DestroyEventWindow();
                    }, "Backgrounds shutdown");
                }));
            }
            catch (Exception e) { Log.Error("Backgrounds: stopping the desktop thread", e); }
            closing = true;
            try { d.BeginInvokeShutdown(DispatcherPriority.Send); } catch (Exception) { }
            if (!thread.Join(1000)) Log.Warn("Backgrounds: the desktop thread did not end in time");
        }

        // ---- IBgHostSite (desktop thread) ----------------------------------------------------------

        public IntPtr InsertAfter { get { return desktop.InsertAfter; } }

        public double NowMs { get { return clock.Elapsed.TotalMilliseconds; } }

        public IBgSurface CreateSurface(RECT clientRect, bool solid)
        {
            if (!desktop.IsEmbedded) throw new InvalidOperationException("Not embedded in the desktop");
            return BgWindow.Create(desktop.Parent, clientRect, solid);
        }

        public BgLayer CreateLayer(BgSceneMonitor s, IBgSurface surface) { return BgLayer.Create(s, surface, Post); }

        // A host could not create its window inside the desktop; handled once its Apply returns.
        public void SurfaceFailed(Exception e)
        {
            if (surfaceError == null) surfaceError = e;
        }

        public void FadeStarted() { UpdateFadeTimer(); }

        static string PositionKey(string workspaceId, string path) { return (workspaceId ?? "") + "|" + (path ?? ""); }

        // Videos resume where they were on each workspace (while Vaela runs).
        public void SavePosition(BgLayer layer)
        {
            if (layer == null || layer.Kind != BgKind.Video || !layer.IsReady) return;
            positions[PositionKey(layer.WorkspaceId, layer.Path)] = layer.Position;
        }

        public long ResumePosition(string workspaceId, string path)
        {
            long p;
            return positions.TryGetValue(PositionKey(workspaceId, path), out p) ? p : 0;
        }

        public void ReportBroken(string path, string why)
        {
            if (reported.Add(path ?? "")) Log.Warn("Backgrounds: cannot show " + path + ": " + why);
            if (!mediaNoticeShown && BgVideoLayer.IsMissingMediaFoundation(why))
            {
                mediaNoticeShown = true;
                Services.OnUi(delegate
                {
                    Services.Notify("Vaela", "Video backgrounds need Media Foundation, which this edition of Windows does not have. " +
                        "Add the Media Feature Pack (Settings > System > Optional features) to play them; until then the Windows wallpaper shows.");
                });
            }
        }

        // ---- Desktop thread ----------------------------------------------------------------------

        void Apply(BgScene s)
        {
            if (closing || s == null) return;
            scene = s;
            if (!s.Wanted && hosts.Values.All(h => h.Idle))
            {
                // No workspace has a background: leave the desktop to Windows, and stop asking for it.
                CancelRetry();
                if (hosts.Count > 0 || desktop.Plan != null) LeaveDesktop(true);
                return;
            }
            if (!EnsureEmbedded()) return;
            var origin = desktop.Origin();
            foreach (var key in hosts.Keys.ToList())
            {
                if (s.Find(key) != null) continue;
                // A monitor went away (or is no longer covered).
                try { hosts[key].Dispose(); }
                catch (Exception e) { Log.Error("Backgrounds: removing a host", e); }
                hosts.Remove(key);
            }
            bool failed = false;
            foreach (var m in s.Monitors)
            {
                BgHost h;
                if (!hosts.TryGetValue(m.Key, out h)) { h = new BgHost(this, m.Key); hosts[m.Key] = h; }
                h.Apply(m, s.TransitionMs, origin);
                if (surfaceError == null) continue;
                failed = true;
                if (HandleSurfaceError()) return;
            }
            if (!failed) Working();
            if (!healthTimer.IsEnabled) healthTimer.Start();
            UpdateFadeTimer();
            MaybeTearDown();
        }

        bool EnsureEmbedded()
        {
            if (desktop.IsEmbedded) return true;
            if (retryTimer.IsEnabled) return false;   // asked again when it is time
            BgEmbedPlan plan;
            try { plan = desktop.Embed(); }
            catch (Exception e) { desktop.Unembed(); plan = BgEmbed.None(e.Message); }
            if (plan.Mode != BgEmbedMode.None)
            {
                Log.Info("Backgrounds: drawing " + plan.Reason + " (Windows build " + BgDesktop.OsBuild() + ")");
                waitingLogged = false;
                BgMarker.Set();
                return true;
            }
            Failed(plan.Reason, null);
            return false;
        }

        // Embedding, or a window inside the desktop, failed: nothing is drawn there (the Windows
        // wallpaper shows) and it is tried again later; the service hears of it when the user should.
        void Failed(string reason, Exception e)
        {
            double now = NowMs;
            bool waiting = retry.InGrace(now);
            bool report;
            double at = retry.Failed(now, out report);
            if (waiting)
            {
                if (!waitingLogged) { waitingLogged = true; Log.Info("Backgrounds: the desktop is not ready (" + reason + "); asking again"); }
            }
            else
            {
                string text = "Backgrounds: cannot draw behind the desktop icons (" + reason + "); trying again in " + Math.Round((at - now) / 1000) + " s";
                if (e != null) Log.Error(text, e); else Log.Warn(text);
            }
            ScheduleRetry(at);
            if (!report) return;
            var cb = cannotDraw;
            if (cb != null) Services.OnUi(delegate { cb(reason); });
        }

        // The hosts are on the desktop: a failure the user heard of is over.
        void Working()
        {
            if (!retry.Working(NowMs)) return;
            var cb = drawingAgain;
            if (cb != null) Services.OnUi(cb);
        }

        // At atMs, or earlier if a retry is already due earlier.
        void ScheduleRetry(double atMs)
        {
            if (closing || retryTimer == null) return;
            if (retryTimer.IsEnabled && retryAt <= atMs) return;
            retryTimer.Stop();
            retryAt = atMs;
            retryTimer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, atMs - NowMs));
            retryTimer.Start();
        }

        void CancelRetry()
        {
            if (retryTimer != null) retryTimer.Stop();
        }

        void Retry()
        {
            if (scene != null) Apply(scene);
        }

        // No workspace has a background any more: once the last fade is over, leave the desktop.
        void MaybeTearDown()
        {
            if (scene == null || scene.Wanted) return;
            if (hosts.Values.All(h => h.Idle)) LeaveDesktop(true);
        }

        // Removes every host. refresh: they are taken off on purpose (not lost with the desktop):
        // Explorer is asked to paint where they were. The Windows wallpaper itself is never set again
        // (that would flatten per-monitor wallpapers and slideshows); the hosts are layered windows
        // composed from their own bitmaps, so the repaint is a precaution.
        void LeaveDesktop(bool refresh)
        {
            var plan = desktop.Plan;
            ClearHosts();
            if (healthTimer != null) healthTimer.Stop();
            desktop.Unembed();
            if (!refresh) return;
            if (plan != null) BgDesktop.Repaint(BgEmbed.RepaintTargets(plan));
            BgMarker.Clear();
        }

        // The last run ended while its hosts were on the desktop (a crash, or it was ended): they went
        // with it; Explorer is asked to paint the windows that held them again.
        void RepaintAfterCrash()
        {
            if (closing) return;
            Log.Info("Backgrounds: the last run ended with backgrounds on the desktop; asking Explorer to paint it again");
            BgDesktop.Repaint(BgEmbed.LeftBehind(BgDesktop.Snapshot(Native.FindWindow("Progman", null))));
            if (desktop.Plan == null) BgMarker.Clear();   // else the marker is this run's own now
        }

        void ClearHosts()
        {
            foreach (var h in hosts.Values)
            {
                try { h.Dispose(); }
                catch (Exception e) { Log.Error("Backgrounds: removing a host", e); }
            }
            hosts.Clear();
            if (fadeTimer != null) fadeTimer.Stop();
        }

        // A host could not make its window. True when the desktop itself went away (Apply stops).
        bool HandleSurfaceError()
        {
            var e = surfaceError;
            surfaceError = null;
            if (e == null) return false;
            if (desktop.IsEmbedded)
            {
                // The desktop is there but refused this window (memory, handles, a busy Explorer):
                // that monitor shows the wallpaper and is tried again later; the others go on.
                Failed("a window behind the desktop icons could not be made", e);
                return false;
            }
            // The desktop went away meanwhile (Explorer restarting): embed again soon.
            Log.Info("Backgrounds: the desktop went away (" + e.Message + "); embedding again");
            LeaveDesktop(false);
            if (retry.Lost(NowMs)) Failed("the desktop windows keep changing", null);
            else ScheduleRetry(NowMs + BgRetry.GraceStepMs);
            return true;
        }

        void UpdateFadeTimer()
        {
            if (fadeTimer == null) return;
            bool any = hosts.Values.Any(h => h.Fading);
            if (any && !fadeTimer.IsEnabled) fadeTimer.Start();
            else if (!any && fadeTimer.IsEnabled) fadeTimer.Stop();
        }

        void FadeTick()
        {
            if (closing) return;
            foreach (var h in hosts.Values.ToList()) h.Tick();
            UpdateFadeTimer();
            MaybeTearDown();
        }

        // ---- Keeping the hosts in place ---------------------------------------------------------------

        void CheckHealth()
        {
            if (closing) return;
            if (hosts.Count == 0) { healthTimer.Stop(); return; }   // nothing embedded: the retry timer is in charge
            var ours = hosts.Values.SelectMany(h => h.Handles()).ToList();
            var health = desktop.Check(ours);
            if (health == BgDesktop.Health.Lost)
            {
                Log.Info("Backgrounds: the desktop windows changed; embedding again");
                LeaveDesktop(false);
                // As after an Explorer restart (its TaskbarCreated may still come), unless it only
                // just worked: then it counts as a failure, and the retries slow down.
                if (retry.Lost(NowMs)) Failed("the desktop windows keep changing", null);
                else
                {
                    CancelRetry();   // a retry pending for one monitor's window: embedding comes first now
                    if (scene != null) Apply(scene);
                }
                return;
            }
            if (health == BgDesktop.Health.Restack)
                foreach (var h in hosts.Values) h.Restack();
            var origin = desktop.Origin();
            foreach (var h in hosts.Values) h.MoveTo(origin);
        }

        // A display change, resume or wallpaper change: check the hosts; while none could be
        // embedded, try again soon (but not sooner than the backoff allows after a failure).
        void Recheck()
        {
            if (closing) return;
            if (hosts.Count > 0) { CheckHealth(); return; }
            if (scene != null && scene.Wanted && !desktop.IsEmbedded) ScheduleRetry(retry.Poke(NowMs));
        }

        void OnWindowMessage(int msg, IntPtr wParam, IntPtr lParam)
        {
            if (closing) return;
            if (taskbarCreated != 0 && msg == taskbarCreated)
            {
                // Explorer restarted: our windows went with the old desktop.
                Log.Info("Backgrounds: Explorer restarted; embedding again");
                LeaveDesktop(false);
                retry.Grace(NowMs);
                waitingLogged = false;
                ScheduleRetry(NowMs + BgRetry.GraceStepMs);
            }
            else if (msg == BgNative.WM_SETTINGCHANGE && wParam.ToInt64() == Native.SPI_SETDESKWALLPAPER) Later(700, Recheck);
            else if (msg == BgNative.WM_DISPLAYCHANGE) Later(1000, Recheck);
        }

        void Later(int ms, Action a)
        {
            var d = dispatcher;
            if (d == null) return;
            var t = new DispatcherTimer(DispatcherPriority.Background, d) { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += delegate
            {
                t.Stop();
                if (!closing) Services.Safe(a, "Backgrounds");
            };
            t.Start();
        }
    }

    // A file (in Vaela's data folder) that is there while hosts may be on the desktop. Found when the
    // desktop thread starts, it means the last run ended without taking them off.
    internal static class BgMarker
    {
        static string FilePath { get { return Path.Combine(Paths.Data, "backgrounds-on-desktop"); } }

        public static bool Exists
        {
            get
            {
                try { return File.Exists(FilePath); }
                catch (Exception) { return false; }
            }
        }

        public static void Set()
        {
            try { if (!File.Exists(FilePath)) File.WriteAllText(FilePath, "Vaela draws backgrounds behind the desktop icons while this file is here.\r\n"); }
            catch (Exception e) { Log.Error("Backgrounds: writing " + FilePath, e); }
        }

        public static void Clear()
        {
            try { if (File.Exists(FilePath)) File.Delete(FilePath); }
            catch (Exception e) { Log.Error("Backgrounds: removing " + FilePath, e); }
        }
    }
}
