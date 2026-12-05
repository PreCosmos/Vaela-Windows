// SPDX-License-Identifier: GPL-2.0-or-later
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace Vaela.Radial
{
    // Previews of the radial menu and its editor, with sample data and no live services.
    static class RadialPreviews
    {
        const string Layout = "Float";

        // The menu as RadialService shows it, frozen in one state.
        static FrameworkElement Menu(IList<RadialEntry> all, int page, int hot, bool sticky)
        {
            RadialShellIcons.Synchronous = true;
            var state = new RadialMenuState();
            state.SetEntries(all);
            state.Open(sticky);
            for (int i = 0; i < page; i++) state.NextPage();
            if (hot >= 0)
            {
                var c = RadialMath.ItemCenter(hot, state.PageItems.Count);
                state.HoverAt(c.X - RadialMath.Center, c.Y - RadialMath.Center);
            }
            var v = new RadialMenuView { Animate = false };
            v.SetItems(state.PageItems, RadialIconRules.Pixels(36 * RadialMath.HotScale, 1.5));
            v.SetCenter(state.Center(Layout));
            v.SetPaging(RadialPaging.ShowArrows(state.Total), RadialPaging.CanGoBack(state.Page), RadialPaging.CanGoForward(state.Page, state.Total));
            v.SetHot(state.Hot, false);
            v.PrepareToShow();
            v.PlayOpen();
            return v;
        }

        static RadialEntry App(string label, string id)
        {
            return new RadialEntry { Id = RadialEditModel.NewId(), Type = RadialTypes.App, Label = label, Target = RadialApps.TargetFor(id), Icon = "" };
        }

        static RadialEntry Command(string label, string command, string icon, bool terminal)
        {
            return new RadialEntry { Id = RadialEditModel.NewId(), Type = RadialTypes.Command, Label = label, Target = command, Icon = icon, Terminal = terminal };
        }

        static List<RadialEntry> Twelve()
        {
            var list = Catalog.DefaultRadial();
            list.Add(App("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"));
            list.Add(App("Notepad", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App"));
            list.Add(Command("Build project", "msbuild %USERPROFILE%\\Projects\\app.sln", "icon:utilities-terminal", true));
            list.Add(App("Paint", "Microsoft.Paint_8wekyb3d8bbwe!App"));
            return list;
        }

        [VaelaPreview("radial-menu", 440, 440, Backdrop = true)]
        public static FrameworkElement MenuDefault() { return Menu(Catalog.DefaultRadial(), 0, -1, false); }

        [VaelaPreview("radial-menu-hover", 440, 440, Backdrop = true)]
        public static FrameworkElement MenuHover() { return Menu(Catalog.DefaultRadial(), 0, 0, false); }

        [VaelaPreview("radial-menu-empty", 440, 440, Backdrop = true)]
        public static FrameworkElement MenuEmpty() { return Menu(new List<RadialEntry>(), 0, -1, false); }

        [VaelaPreview("radial-menu-pages", 440, 440, Backdrop = true)]
        public static FrameworkElement MenuPages() { return Menu(Twelve(), 0, -1, false); }

        // The second page of twelve (four items), hovering one in sticky mode.
        [VaelaPreview("radial-menu-page2", 440, 440, Backdrop = true)]
        public static FrameworkElement MenuSecondPage() { return Menu(Twelve(), 1, 1, true); }

        // ---- The editor --------------------------------------------------------------------------------

        static IRadialAppSource SampleApps()
        {
            var pairs = new[] {
                new KeyValuePair<string, string>("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
                new KeyValuePair<string, string>("Command Prompt", @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\cmd.exe"),
                new KeyValuePair<string, string>("File Explorer", "Microsoft.Windows.Explorer"),
                new KeyValuePair<string, string>("Microsoft Edge", "MSEdge"),
                new KeyValuePair<string, string>("Notepad", "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App"),
                new KeyValuePair<string, string>("Paint", "Microsoft.Paint_8wekyb3d8bbwe!App"),
                new KeyValuePair<string, string>("Registry Editor", @"{F38BF404-1D43-42F2-9305-67DE0B28FC23}\regedit.exe"),
                new KeyValuePair<string, string>("Snipping Tool", "Microsoft.ScreenSketch_8wekyb3d8bbwe!App"),
                new KeyValuePair<string, string>("Terminal", "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App") };
            return new RadialFixedAppSource(RadialApps.Build(pairs));
        }

        static List<RadialEntry> EditorEntries()
        {
            var list = Catalog.DefaultRadial();
            list.Add(App("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"));
            list.Add(Command("Start my workspace", "code %USERPROFILE%\\Projects", "icon:edit", false));
            return list;
        }

        // The editor window's content (its frame, header and body), without showing the window.
        static FrameworkElement EditorWindow(System.Action<RadialEditorView> setUp)
        {
            RadialShellIcons.Synchronous = true;
            var model = new RadialEditModel(new RadialMemoryStore(EditorEntries()));
            var w = new RadialEditorWindow(model, SampleApps());
            if (setUp != null) setUp(w.View);
            var c = (UIElement)w.Content;
            w.Content = null;
            return (FrameworkElement)c;
        }

        [VaelaPreview("radial-editor", 688, 668, Backdrop = true)]
        public static FrameworkElement Editor() { return EditorWindow(null); }

        [VaelaPreview("radial-add-app", 688, 668, Backdrop = true)]
        public static FrameworkElement AddApp() { return EditorWindow(v => v.PreviewAppPicker("")); }

        [VaelaPreview("radial-add-command", 688, 668, Backdrop = true)]
        public static FrameworkElement AddCommand()
        {
            return EditorWindow(v => v.PreviewNewCommand("Start my workspace", "code %USERPROFILE%\\Projects", "utilities-terminal", false));
        }

        [VaelaPreview("radial-edit-app", 688, 668, Backdrop = true)]
        public static FrameworkElement EditApp()
        {
            return EditorWindow(v =>
            {
                var model = ModelOf(v);
                var calc = model.Entries.First(e => e.Type == RadialTypes.App);
                v.BeginEdit(calc);
            });
        }

        static RadialEditModel ModelOf(RadialEditorView v) { return v.Model; }
    }
}
