// SPDX-License-Identifier: GPL-2.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;

namespace Vaela.Wm
{
    // What a workspace operation asks the window manager to do: windows to hide and to show, the
    // window to activate afterwards, and whether the current workspace changed (From/To are indices
    // in the workspace list as it was before the operation).
    internal sealed class WmPlan
    {
        public readonly List<IntPtr> Hide = new List<IntPtr>();
        public readonly List<IntPtr> Show = new List<IntPtr>();
        public IntPtr Activate = IntPtr.Zero;
        public int From = -1, To = -1;
        public string FromId, ToId;
        public bool Switched { get { return FromId != null && ToId != null && FromId != ToId; } }
        public bool IsEmpty { get { return Hide.Count == 0 && Show.Count == 0 && !Switched && Activate == IntPtr.Zero; } }
    }

    // One window's membership. Order is the global window order (upstream windowOrder): a workspace
    // shows its windows sorted by it. Sticky windows (topmost, or ones Vaela cannot hide) are shown
    // on every workspace and follow the current one.
    internal sealed class WmMember
    {
        public IntPtr Hwnd;
        public string Workspace;
        public long Order;
        public long LastActive;
        public bool Sticky;
    }

    // Vaela's workspaces and which window belongs to which, with no Win32 calls (tests drive it
    // with made-up window handles). A window is meant to be visible when it is sticky or belongs to
    // the current workspace; every operation returns the difference as a plan.
    internal sealed class WmModel
    {
        readonly List<string> ids = new List<string>();
        readonly Dictionary<IntPtr, WmMember> members = new Dictionary<IntPtr, WmMember>();
        string currentId;
        long seq;

        public WmModel(IEnumerable<string> workspaceIds)
        {
            foreach (var id in workspaceIds ?? new string[0])
                if (!string.IsNullOrEmpty(id) && !ids.Contains(id)) ids.Add(id);
            if (ids.Count == 0) ids.Add("default");
            currentId = ids[0];
        }

        public int Count { get { return ids.Count; } }
        public IList<string> Ids { get { return ids.AsReadOnly(); } }
        public string CurrentId { get { return currentId; } }
        public int Current { get { return ids.IndexOf(currentId); } }
        public string IdAt(int index) { return index >= 0 && index < ids.Count ? ids[index] : null; }
        public int IndexOf(string id) { return ids.IndexOf(id); }

        public bool Contains(IntPtr h) { return members.ContainsKey(h); }
        public WmMember Get(IntPtr h) { WmMember m; return members.TryGetValue(h, out m) ? m : null; }
        public string WorkspaceOf(IntPtr h) { var m = Get(h); return m != null ? m.Workspace : null; }
        public int MemberCount { get { return members.Count; } }

        // Every member, in window order.
        public List<WmMember> Ordered() { return members.Values.OrderBy(m => m.Order).ToList(); }

        // The windows of a workspace in window order; withSticky adds the sticky ones (shown everywhere).
        public List<IntPtr> WindowsOf(string id, bool withSticky)
        {
            return members.Values.Where(m => (withSticky && m.Sticky) || (!m.Sticky && m.Workspace == id))
                                 .OrderBy(m => m.Order).Select(m => m.Hwnd).ToList();
        }

        // Whether the model wants the window visible.
        public bool IsShown(IntPtr h)
        {
            var m = Get(h);
            return m != null && (m.Sticky || m.Workspace == currentId);
        }

        // A new window joins the current workspace, last in the window order.
        public WmMember Join(IntPtr h, bool sticky)
        {
            var m = Get(h);
            if (m != null) { m.Sticky = sticky; return m; }
            m = new WmMember { Hwnd = h, Workspace = currentId, Order = ++seq, Sticky = sticky };
            members[h] = m;
            return m;
        }

        public bool Leave(IntPtr h) { return members.Remove(h); }

        // The window was activated: it becomes the most recently active one.
        public void Touch(IntPtr h)
        {
            var m = Get(h);
            if (m != null) m.LastActive = ++seq;
        }

        public void SetSticky(IntPtr h, bool sticky)
        {
            var m = Get(h);
            if (m == null || m.Sticky == sticky) return;
            m.Sticky = sticky;
            if (sticky) m.Workspace = currentId; // it is on every workspace; it lives on the current one
        }

        // Swaps two windows' places in the window order (column-left / -right, dropping on a tile).
        public void Swap(IntPtr a, IntPtr b)
        {
            var x = Get(a);
            var y = Get(b);
            if (x == null || y == null || x == y) return;
            var o = x.Order; x.Order = y.Order; y.Order = o;
        }

        // The most recently active window of a workspace that usable accepts (not minimized, say),
        // other than exclude; windows never activated count as older than any activated one, newest
        // first among themselves.
        public IntPtr MostRecent(string id, IntPtr exclude, Func<IntPtr, bool> usable)
        {
            var best = members.Values
                .Where(m => !m.Sticky && m.Workspace == id && m.Hwnd != exclude && (usable == null || usable(m.Hwnd)))
                .OrderByDescending(m => m.LastActive).ThenByDescending(m => m.Order).FirstOrDefault();
            return best != null ? best.Hwnd : IntPtr.Zero;
        }

        // ---- Operations ----------------------------------------------------------------------

        public WmPlan SwitchTo(int index, Func<IntPtr, bool> usable)
        {
            var plan = new WmPlan();
            if (index < 0 || index >= ids.Count || ids[index] == currentId) return plan;
            var before = Snapshot();
            plan.From = Current; plan.To = index; plan.FromId = currentId; plan.ToId = ids[index];
            currentId = ids[index];
            FollowSticky();
            Diff(before, plan);
            plan.Activate = MostRecent(currentId, IntPtr.Zero, usable);
            return plan;
        }

        // Moves a window to another workspace without following it. A window leaving the current
        // workspace hides; the plan names the window to activate in its place.
        public WmPlan Send(IntPtr h, int index, Func<IntPtr, bool> usable)
        {
            var plan = new WmPlan();
            var m = Get(h);
            if (m == null || m.Sticky || index < 0 || index >= ids.Count || m.Workspace == ids[index]) return plan;
            var before = Snapshot();
            bool wasCurrent = m.Workspace == currentId;
            m.Workspace = ids[index];
            Diff(before, plan);
            if (wasCurrent) plan.Activate = MostRecent(currentId, h, usable);
            return plan;
        }

        // Removes a workspace (never the last one). Its windows move to the neighbour that takes its
        // place (the next one, or the previous one when it was last); removing the current workspace
        // switches to that neighbour first.
        public WmPlan RemoveAt(int index, Func<IntPtr, bool> usable)
        {
            var plan = new WmPlan();
            if (ids.Count <= 1 || index < 0 || index >= ids.Count) return plan;
            var before = Snapshot();
            var removed = ids[index];
            int neighbourIndex = index + 1 < ids.Count ? index + 1 : index - 1;
            var neighbour = ids[neighbourIndex];
            foreach (var m in members.Values) if (m.Workspace == removed) m.Workspace = neighbour;
            if (currentId == removed)
            {
                plan.From = index; plan.To = neighbourIndex; plan.FromId = removed; plan.ToId = neighbour;
                currentId = neighbour;
                FollowSticky();
            }
            ids.RemoveAt(index);
            Diff(before, plan);
            if (plan.Switched) plan.Activate = MostRecent(currentId, IntPtr.Zero, usable);
            return plan;
        }

        // The workspace list changed outside Vaela's own calls (settings reloaded, edited by hand).
        // Windows of workspaces that disappeared move to the one now at that place; if the current
        // workspace disappeared, the one now at its place becomes current.
        public WmPlan Reconcile(IList<string> newIds, Func<IntPtr, bool> usable)
        {
            var plan = new WmPlan();
            var list = new List<string>();
            foreach (var id in newIds ?? new string[0]) if (!string.IsNullOrEmpty(id) && !list.Contains(id)) list.Add(id);
            if (list.Count == 0 || list.SequenceEqual(ids)) return plan;
            var before = Snapshot();
            int oldIndex = Math.Max(0, Current);
            var newCurrent = list.Contains(currentId) ? currentId : list[Math.Min(oldIndex, list.Count - 1)];
            foreach (var m in members.Values)
            {
                if (list.Contains(m.Workspace)) continue;
                int was = Math.Max(0, ids.IndexOf(m.Workspace));
                m.Workspace = list[Math.Min(was, list.Count - 1)];
            }
            if (newCurrent != currentId)
            {
                plan.From = oldIndex; plan.To = list.IndexOf(newCurrent); plan.FromId = currentId; plan.ToId = newCurrent;
            }
            ids.Clear(); ids.AddRange(list);
            currentId = newCurrent;
            FollowSticky();
            Diff(before, plan);
            if (plan.Switched) plan.Activate = MostRecent(currentId, IntPtr.Zero, usable);
            return plan;
        }

        // A window became visible on its own (its app showed it again): it joins the current workspace.
        public WmPlan JoinCurrent(IntPtr h, bool sticky)
        {
            var plan = new WmPlan();
            var before = Snapshot();
            var m = Get(h);
            if (m == null) Join(h, sticky);
            else { m.Sticky = sticky; m.Workspace = currentId; }
            Diff(before, plan);
            return plan;
        }

        // "Show all windows": every window moves to the current workspace.
        public WmPlan GatherAll()
        {
            var plan = new WmPlan();
            var before = Snapshot();
            foreach (var m in members.Values) m.Workspace = currentId;
            Diff(before, plan);
            return plan;
        }

        void FollowSticky()
        {
            foreach (var m in members.Values) if (m.Sticky) m.Workspace = currentId;
        }

        Dictionary<IntPtr, bool> Snapshot()
        {
            var d = new Dictionary<IntPtr, bool>();
            foreach (var m in members.Values) d[m.Hwnd] = m.Sticky || m.Workspace == currentId;
            return d;
        }

        void Diff(Dictionary<IntPtr, bool> before, WmPlan plan)
        {
            foreach (var m in members.Values.OrderBy(x => x.Order))
            {
                bool now = m.Sticky || m.Workspace == currentId;
                bool was;
                if (!before.TryGetValue(m.Hwnd, out was)) was = now;
                if (was && !now) plan.Hide.Add(m.Hwnd);
                else if (!was && now) plan.Show.Add(m.Hwnd);
            }
        }
    }
}
