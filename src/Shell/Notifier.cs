// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows.Threading;

namespace Vaela.Shell
{
    public sealed class ShellNotification
    {
        public string Title = "", Text = "";
        public string Key { get { return Title + "\u0001" + Text; } }
    }

    public enum ShellNotifyDecision { Show, Queued, Dropped }

    // Keeps notifications unobtrusive: an exact repeat of one shown (or waiting) within 30 s is
    // dropped, at most one is shown every 3 s, and at most 3 wait their turn (later ones are dropped,
    // so the first, usually the cause, is the one seen). Pure: the caller passes the time in ms.
    public sealed class ShellNotifyLimiter
    {
        public const long RepeatMs = 30000, IntervalMs = 3000;
        public const int MaxQueued = 3;
        // NOTIFYICONDATA holds 63 title and 255 text characters.
        public const int MaxTitle = 63, MaxText = 255;

        readonly List<ShellNotification> queue = new List<ShellNotification>();
        readonly Dictionary<string, long> shownAt = new Dictionary<string, long>();
        long lastShown;
        bool anyShown;

        public int Pending { get { return queue.Count; } }

        public ShellNotifyDecision Offer(ShellNotification n, long now)
        {
            if (n == null) return ShellNotifyDecision.Dropped;
            Forget(now);
            var key = n.Key;
            long at;
            if (shownAt.TryGetValue(key, out at) && now - at < RepeatMs) return ShellNotifyDecision.Dropped;
            foreach (var q in queue) if (q.Key == key) return ShellNotifyDecision.Dropped;
            if (queue.Count == 0 && (!anyShown || now - lastShown >= IntervalMs))
            {
                MarkShown(key, now);
                return ShellNotifyDecision.Show;
            }
            if (queue.Count >= MaxQueued) return ShellNotifyDecision.Dropped;
            queue.Add(n);
            return ShellNotifyDecision.Queued;
        }

        // The next waiting notification if its turn has come (it counts as shown), else null.
        public ShellNotification Next(long now)
        {
            if (queue.Count == 0 || (anyShown && now - lastShown < IntervalMs)) return null;
            var n = queue[0];
            queue.RemoveAt(0);
            MarkShown(n.Key, now);
            return n;
        }

        // When the next waiting notification may be shown, or -1 when none waits.
        public long NextDue()
        {
            if (queue.Count == 0) return -1;
            return anyShown ? lastShown + IntervalMs : 0;
        }

        void MarkShown(string key, long now)
        {
            shownAt[key] = now;
            lastShown = now;
            anyShown = true;
        }

        void Forget(long now)
        {
            if (shownAt.Count < 32) return;
            var old = new List<string>();
            foreach (var kv in shownAt) if (now - kv.Value >= RepeatMs) old.Add(kv.Key);
            foreach (var k in old) shownAt.Remove(k);
        }

        // Trimmed, a one-line title, within the balloon's limits; text only (no title) when there is
        // no text; null when there is nothing to say.
        public static ShellNotification Normalize(string title, string text)
        {
            var t = Regex.Replace(title ?? "", @"\s+", " ").Trim();
            var x = (text ?? "").Trim();
            if (x.Length == 0) { x = t; t = ""; }
            if (x.Length == 0) return null;
            return new ShellNotification { Title = Cut(t, MaxTitle), Text = Cut(x, MaxText) };
        }

        static string Cut(string s, int max)
        {
            if (s.Length <= max) return s;
            int n = max - 1;
            if (n > 0 && char.IsHighSurrogate(s[n - 1])) n--;
            return s.Substring(0, n).TrimEnd() + "…";
        }
    }

    // The first-run notification.
    public static class ShellWelcome
    {
        public const string ExtraKey = "Shell.Welcomed";
        public const string Title = "Vaela is running";

        // "Hold the right mouse button for the radial menu and press F2 for Quick Commands. The Vaela
        // icon in the notification area has Settings and Exit." Follows the current settings, in case
        // gestures are off or Quick Commands has other keys.
        public static ShellNotification Message(string commandsKeys, bool gestures)
        {
            var parts = new List<string>();
            if (gestures) parts.Add("Hold the right mouse button for the radial menu");
            var keys = KeyCombo.Normalize(commandsKeys);
            if (keys != "") parts.Add((parts.Count > 0 ? "press " : "Press ") + keys + " for Quick Commands");
            var first = parts.Count > 0 ? string.Join(" and ", parts) + ". " : "";
            return new ShellNotification { Title = Title, Text = first + "The Vaela icon in the notification area has Settings and Exit." };
        }
    }

    // INotifier: balloons (toasts on Windows 10 and 11) through the tray icon, rate-limited.
    // Callable from any thread; the work happens on the UI thread.
    sealed class ShellNotifier : INotifier
    {
        readonly ShellNotifyLimiter limiter = new ShellNotifyLimiter();
        readonly Stopwatch clock = Stopwatch.StartNew();
        DispatcherTimer timer;
        ShellTray tray;
        bool stopped;

        public ShellNotification LastShown { get; private set; }

        public void Attach(ShellTray t) { tray = t; }

        public void Notify(string title, string text)
        {
            if (!Services.IsUiThread)
            {
                if (Services.Ui == null) { Log.Info("Notify: " + title + ": " + text); return; }
                Services.OnUi(delegate { Notify(title, text); });
                return;
            }
            var n = ShellNotifyLimiter.Normalize(title, text);
            if (n == null) return;
            if (stopped || tray == null || !tray.IsVisible)
            {
                Log.Info("Notify (no tray icon): " + n.Title + ": " + n.Text);
                return;
            }
            switch (limiter.Offer(n, clock.ElapsedMilliseconds))
            {
                case ShellNotifyDecision.Show: Show(n); break;
                case ShellNotifyDecision.Queued: Schedule(); break;
                default: Log.Info("Notification dropped (repeat or too many): " + n.Title + ": " + n.Text); break;
            }
        }

        void Show(ShellNotification n)
        {
            LastShown = n;
            Log.Info("Notify: " + n.Title + ": " + n.Text);
            try { tray.ShowBalloon(n.Title, n.Text); }
            catch (Exception e) { Log.Error("Shell: showing a notification", e); }
        }

        void Schedule()
        {
            if (stopped) return;
            long due = limiter.NextDue();
            if (due < 0) return;
            long wait = Math.Max(50, due - clock.ElapsedMilliseconds);
            if (timer == null)
            {
                timer = new DispatcherTimer(DispatcherPriority.Background);
                timer.Tick += delegate { Services.Safe(OnTick, "Shell notification queue"); };
            }
            timer.Stop();
            timer.Interval = TimeSpan.FromMilliseconds(wait);
            timer.Start();
        }

        void OnTick()
        {
            timer.Stop();
            if (stopped) return;
            var n = limiter.Next(clock.ElapsedMilliseconds);
            if (n != null && tray != null && tray.IsVisible) Show(n);
            if (limiter.Pending > 0) Schedule();
        }

        public void Stop()
        {
            stopped = true;
            if (timer != null) { timer.Stop(); timer = null; }
            tray = null;
        }
    }
}
