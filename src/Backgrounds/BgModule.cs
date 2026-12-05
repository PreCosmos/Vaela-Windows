// SPDX-License-Identifier: GPL-2.0-or-later
using System;

namespace Vaela.Backgrounds
{
    // Workspace backgrounds: a picture, an animated GIF or a video per workspace, drawn behind the
    // desktop icons on every monitor Vaela covers, crossfading on workspace switches (upstream:
    // the org.vaela.background wallpaper plugin). Workspaces without one show the Windows wallpaper.
    public sealed class BackgroundsModule : IVaelaModule, IBackgrounds
    {
        BgService service;

        public int Order { get { return 20; } }
        public string Name { get { return "Backgrounds"; } }

        public void Start()
        {
            Services.Backgrounds = this;
            var s = new BgService();
            try
            {
                s.Start();
                service = s;
            }
            catch (Exception e)
            {
                Log.Error("Backgrounds: starting", e);
                try { s.Stop(); }
                catch (Exception e2) { Log.Error("Backgrounds: cleaning up after a failed start", e2); }
            }
        }

        public void Stop()
        {
            var s = service;
            service = null;
            try { if (s != null) s.Stop(); }
            catch (Exception e) { Log.Error("Backgrounds: stopping", e); }
            if (Services.Backgrounds == this) Services.Backgrounds = null;
        }

        public void Reload()
        {
            try
            {
                if (Services.Ui != null && !Services.IsUiThread) { Services.OnUi(Reload); return; }
                var s = service;
                if (s != null) s.Reload();
            }
            catch (Exception e) { Log.Error("Backgrounds: reloading", e); }
        }
    }
}
