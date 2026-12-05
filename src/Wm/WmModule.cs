// SPDX-License-Identifier: GPL-2.0-or-later
using System;

namespace Vaela.Wm
{
    // Workspaces and the layout engine (upstream: the KWin plugin's workspaces, Float / Auto Tiling /
    // Scrollable layouts and window actions). Publishes Services.Wm.
    public sealed class WmModule : IVaelaModule
    {
        WmManager manager;

        public int Order { get { return 10; } }
        public string Name { get { return "Wm"; } }

        public void Start()
        {
            try
            {
                manager = new WmManager();
                manager.Start();
            }
            catch (Exception e)
            {
                Log.Error("Wm failed to start", e);
                // Undo whatever it got to (hooks, hidden windows) and leave the no-op manager in place.
                try { if (manager != null) manager.Stop(); }
                catch (Exception e2) { Log.Error("Wm cleanup after a failed start", e2); }
                manager = null;
            }
        }

        public void Stop()
        {
            try { if (manager != null) manager.Stop(); }
            catch (Exception e) { Log.Error("Wm failed to stop cleanly", e); }
            manager = null;
        }
    }
}
