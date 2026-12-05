# Vaela for Windows: design notes and handoff

Saved 2026-12-04, before a reboot. **Start here when you resume.**

## The request

Build a Windows 11 program that starts when you sign in and has all the features of
Vaela Desktop for Linux (https://github.com/PreCosmos/Vaela). Vaela is a KDE/KWin
shell that works like the Vivaldi browser.

## Status

**Update 2026-12-04 (after the reboot).** The user accepted all four defaults below (built-in
C# 5 compiler, normal Run key, F2 passes through in File Explorer, name and GPL licence).

- Done: `src\Core` (contracts between modules, config, catalogue, monitors, window helpers,
  crash-safe hiding, launcher, UI kit starter, self-test and preview harness, program startup)
  and `build.ps1`. Core self-tests pass.
- Done (2026-12-05): the modules, each in its own folder: `src\Wm`, `src\Backgrounds`,
  `src\Input`, `src\Radial`, `src\Panels`, `src\Settings` (namespace `Vaela.SettingsUi`, because
  Core has a `Vaela.Settings` class), `src\Shell` (+ `install.ps1`, `uninstall.ps1`,
  `assets\vaela.ico`), plus the full control styles in `src\Core\Ui`, integrated into one
  `out\Vaela.exe`: clean build, 302 self-tests pass, 37 previews render. Module and integration
  reports: `out\reports\*.json`.
- Done (2026-12-05): full adversarial review in five areas, each finding checked by an
  independent agent: `out\reports\review.json` (53 confirmed problems, 8 of them critical).
- Done (2026-12-05, 19:50): the fix round. One fixer per file area worked from
  `out\reports\fix-<area>.json`; their reports are `out\reports\fixed-<area>.json` and the
  integrator's is `out\reports\integrate-fix-round.json`. The sources before the fix round are in
  `out\pre-fix\` (compare with `git -c core.autocrlf=false diff --no-index out/pre-fix/src src`).
  Full build clean, 358 self-tests pass, 37 previews render. Still open by the fixers' own reports:
  WM-10 partial (no single-window trial move; retries back off instead), BG-09 partial (animated
  WebP, content sniffing and SVG are deferred), BG-10 deferred (audio-only playback of an unmuted
  video).
- Done (2026-12-05, 20:05-20:55): an independent check of the fixes, one verifier per area (logs:
  `out\reports\progress-verify-<area>.md`), including a comparison of the previews with the upstream
  screenshots. The verifiers fixed what they found in their own files; their two handoffs are
  applied (`HiddenWindows.ShowMany` keeps the record of a window whose show could not be posted;
  the install order under "Next"). Full build into `out\verify`: clean, 367 self-tests pass, 37
  previews render; 16 changed on purpose (Settings and the radial editor are 656x636 and Quick
  Commands 576x496, upstream's sizes). Still open: the items the verifiers left (in their logs).
- The user ran the dev build `out\Vaela.exe` (from before the fix round) live from 2026-12-05 02:41
  until they exited it from its tray icon at 2026-12-06 00:00:18: a clean exit ("Exiting", every
  module stopped), `hidden.json` `[]`, no `wm-parked.json` left.
- Done (2026-12-06, 00:00-00:08): the shortcuts the user asked for on 2026-12-05, all customizable
  in Settings > Keyboard shortcuts (now grouped: General, Workspaces, Layout keys, Mouse buttons):
  - Win+F1 to Win+F9 switch to workspace 1-9 (action `workspace-N`).
  - Win+Shift+F1 to Win+Shift+F9 move the active window to workspace 1-9 (`send-to-workspace-N`;
    Vaela stays where it is, as with send-next). A workspace that doesn't exist only logs a line.
  - The mouse's side buttons are keys too (`MouseBack` = XButton1, `MouseForward` = XButton2):
    layout keys `mouse-focus-previous` / `mouse-focus-next`, Scrollable only, focus the window to
    the left / right. In other layouts, on a monitor Vaela leaves alone, or while paused, the
    buttons stay the app's back and forward. Recording a shortcut in Settings takes a side button
    (with modifiers) too. A bare side button for a global shortcut asks first, like a typing key.
  - Code: `Catalog` (shortcut groups, workspace actions), `KeyCombo` (MouseBack/MouseForward),
    `InputKeyboard.ButtonDown/ButtonUp`, `InputHooks.SideButton` (WM_XBUTTONDOWN/UP; Vaela's own
    and pen input pass), `WmManager.RunAction`, Settings/Panels key caps ("Mouse Back").
  - Full build: 380 self-tests pass (16 new or extended); new preview `settings-shortcuts-end`.
    The Core snapshot (`out\core-snapshot\Core`) matches `src\Core` again.
- Installed (2026-12-06 00:08): `.\install.ps1 -NoStart` from Claude's shell, then the installed
  copy started through `explorer.exe` (its parent is Explorer's COM helper, not Claude). The log
  shows a clean start: hooks installed, backgrounds drawn inside Progman, every module started.
- **Problem found: Claude Desktop is an MSIX package** (`C:\Program Files\WindowsApps\Claude_...`),
  and every process it starts (Claude Code, cmd, PowerShell, so `install.ps1` too) runs in its
  container. File writes are real (the exe and the Start menu shortcut are in place), but HKCU
  registry writes go to the package's private hive
  (`%LOCALAPPDATA%\Packages\Claude_pzs8sxrjxfjjc\SystemAppData\Helium\User.dat`). So the Run value
  `install.ps1` wrote is visible only inside Claude; the installed Vaela saw none and, as designed
  for `-NoStartup`, turned "Start Vaela when I sign in" off (`vaela.json`: `StartAtSignIn` false,
  `Shell.StartupState` "off"). Reading HKCU from Claude's shell shows the private view, where a
  stale "Vaela" Run value stays (harmless). **Run `install.ps1` and `uninstall.ps1` only from a
  PowerShell window outside Claude**, and never trust a registry check made from Claude's shell.
- Decision (2026-12-05): the SystemParametersInfo wallpaper fallback is removed entirely. If
  backgrounds can't be drawn behind the desktop icons, Vaela leaves the Windows wallpaper untouched,
  says so once and keeps retrying. Reason: it could permanently replace slideshow, Spotlight and
  per-monitor wallpapers, and upstream has no such fallback.
- Next (needs the user):
  1. Turn "Start Vaela when I sign in" back on in Vaela Settings > Startup (Win+Ctrl+S). Vaela runs
     outside Claude's container, so it writes the real Run value itself; `vaela.log` then says
     "Start at sign-in: turned on in Vaela Settings". (Or run `.\install.ps1` in a PowerShell window
     outside Claude: the installed copy exits, is replaced by the same build and starts again, and
     at its start the setting follows the new Run value.)
  2. The live checks in `docs\LIVE-CHECKS.md`, including 33-37 for the new shortcuts.
- `install.ps1` refuses a build older than `src`: it names the newest changed source file and stops
  with "Nothing was changed." (exit code 1), before it asks the running Vaela to exit or changes
  anything.

Build commands: `.\build.ps1` (full), `.\build.ps1 -Test` (self-tests), `.\build.ps1 -Render`
(UI previews to PNG), `.\build.ps1 -Module <Name> [-Test|-Render]` (one module against the
Core snapshot; `-Module Core` checks the live Core alone; `-CoreDir src\Core` uses the live Core;
`-Tag x` builds into `out\check\<Name>-x` so parallel checks never share an exe),
`.\build.ps1 -OutputDir out\x [-Test|-Render]` (full build into `out\x\Vaela.exe`, for when
`out\Vaela.exe` is running).

**Never run `Vaela.exe` without `--selftest` or `--render` while developing**: a normal run hooks
input and hides or moves the user's windows. If windows ever go missing: `Vaela.exe --show-all-windows`.

Installed since 2026-12-06 00:08: `%LOCALAPPDATA%\Programs\Vaela\Vaela.exe` (+ `.pdb`) and the
Start menu shortcut `Vaela.lnk`. The real HKCU Run value is still missing until the user turns
"Start Vaela when I sign in" on (see "Next"); the one in Claude's private registry view doesn't
count. While the installed Vaela runs, `out\Vaela.exe` is free to rebuild; install a new build
with `.\install.ps1` from a PowerShell window outside Claude.

## Upstream reference (saved locally)

`reference\Vaela-e15c975\` is a copy of upstream commit e15c975 (v1.3.9), downloaded
as a GitHub zip. The files that matter most:

- `README.md`: the full feature spec, keyboard table, and gesture table.
- `src/Main.qml`: all the UI, including the commands list, the system pages list, and every section of Settings (around lines 490-800).
- `src/plugin.cpp`: the KWin plugin (gestures, right-button hold, layouts, shortcuts). Default gesture map is at line 590.
- `src/shell.cpp`, `src/radialmenu.cpp` (radial menu defaults at line 21), `src/RadialEditor.qml`.
- `src/layout.h`: track sizing and resize math, to port to C#.
- `src/gestures.h`: stroke recognition, to port to C#.
- `src/shortcuts.h`: the layout keys.
- `src/Theme.qml`: the colours.
- `src/background.*`, `wallpaper/org.vaela.background/`: workspace backgrounds.
- `docs/screenshots/*.png`: radial menu, workspace bar, settings, quick commands, and layout switch. Match this look.

Upstream is licensed GPL-2.0-or-later. The plan is to reimplement in C#, not copy code.
Because some algorithms (`layout.h`, `gestures.h`) are ported closely, license the
Windows port GPL-2.0-or-later as well.

## Feature inventory and how each maps to Windows

| # | Upstream feature | Windows plan |
|---|---|---|
| 1 | Three layouts per workspace: Float, Auto Tiling, Scrollable | Our own layout engine moves other apps' windows with SetWindowPos |
| 2 | Radial menu: hold the right button still for 500 ms (range 150-2000, step 50) | Low-level mouse hook plus a transparent WPF window |
| 3 | Mouse gestures drawn with the right button, all rebindable | Low-level mouse hook, `gestures.h` ported, optional trail overlay |
| 4 | Workspace bar when the pointer is pushed against the right edge | WPF slide-in panel |
| 5 | Layout switch at the top edge, just left of the top-right corner (coral handle) | WPF pill: Float, Auto Tiling, Scrollable, magnifier, gear |
| 6 | Quick Commands (F2) and Vaela Settings (Meta+Ctrl+S) | WPF windows. System pages open `ms-settings:` URIs |
| 7 | Multiple monitors: primary, all, or chosen | `Screen.AllScreens` and the primary flag. The chosen list can never be empty |
| 8 | Every shortcut can be rebound | Low-level keyboard hook with clash detection |
| 9 | Per-workspace video or picture backgrounds | Window embedded behind the desktop icons (WorkerW), using WPF MediaElement and Image |
| 10 | App lists: "keeps the right button" and "3D view keeps the right button" (default `UnrealEditor`) | Match by process exe name |
| 11 | Full-screen windows are left alone, and the edge handles are hidden on that monitor | Detect a borderless window that covers the whole monitor |
| 12 | Suspends Karousel so two tilers don't fight | Detect komorebi, GlazeWM, and FancyZones. Offer to pause Vaela's tiling while they run, and never edit their settings |
| 13 | "Activities" | Task View (Win+Tab) |

### Defaults from upstream

- **Gestures:** L previous, R next, U maximize, D close (the window under the stroke), DR close (the active window), UD cycle-layout, DU terminal, UL activities, UR commands, RU send-next, LU send-previous.
- **Stroke threshold:** 28 px (range 12-120). Moving more than 8 px from the start counts as moving, which cancels the hold.
- **Gap between windows:** 8 px (range 0-40).
- **Radial menu, 8 items:** Terminal, Web, Files, Layout (cycle-layout), Settings, Activities, Screenshot, Commands. A menu with more than 8 items gets extra pages.
- **Commands list (Quick Commands and gesture choices):** column-left, column-right, widen, narrow, taller, shorter, (Disabled), send-next, send-previous, commands, terminal, files, browser, screenshot, previous, next, maximize, minimize, close, cycle-layout, focus-next, focus-previous, activities, settings, system. Labels are in `Main.qml` lines 14-28.
- **System pages and their Windows targets:**

  | Upstream page | Windows target |
  |---|---|
  | Displays & HDR | `ms-settings:display` |
  | Sound | `ms-settings:sound` |
  | Printers | `ms-settings:printers` |
  | Power | `ms-settings:powersleep` |
  | Keyboard | `ms-settings:typing` or `ms-settings:keyboard` (verify) |
  | Mouse | `ms-settings:mousetouchpad` |
  | Touchpad | `ms-settings:devices-touchpad` |
  | Shortcuts | Vaela's own shortcuts section |
  | Night Light | `ms-settings:nightlight` |
  | Themes | `ms-settings:themes` |
  | System Info | `ms-settings:about` |
  | All Settings | `ms-settings:` |

- **Keys:**

  | Keys | Action |
  |---|---|
  | F2 | Quick Commands |
  | Win+Ctrl+S | Settings |
  | Win+Ctrl+M | Radial menu at the pointer |
  | Win+Ctrl+Space | Cycle the layout |
  | Win+Left / Win+Right | Focus the window to the left / right (only in tiled and scrollable layouts) |
  | Win+Alt+Left / Win+Alt+Right | Focus the previous / next window |
  | Win+Ctrl+Left / Win+Ctrl+Right | Move the column (only in scrollable) |
  | Win+Plus / Win+Minus | Widen / narrow. Plus also matches `=`, with or without Shift |
  | Win+Ctrl+Alt+arrows | Resize columns and rows |
  | Win+F1 ... Win+F9 | Switch to workspace 1-9 (this port's addition, asked for by the user) |
  | Win+Shift+F1 ... Win+Shift+F9 | Move the active window to workspace 1-9 (this port's addition) |
  | Mouse Back / Mouse Forward | Focus the window to the left / right (only in scrollable; this port's addition) |

  Layout keys take priority over Windows' own keys only in the layouts named.
- **Theme:**

  | Name | Value |
  |---|---|
  | panel | rgba(0.110, 0.114, 0.137, 0.97) |
  | surface | `#25262e` |
  | surfaceHover | `#2f3039` |
  | surfacePressed | `#3a3b46` |
  | border | `#34353f` |
  | text | `#ecedf2` |
  | muted | `#9b9daa` |
  | faint | `#6e707d` |
  | accent | `#ef6a4f` |
  | accentSoft | accent at 18% |
  | danger | `#ff8a7a` |

  Radii are 18, 12 and 8. Animations are 120 ms (fast) and 200 ms (normal).
- **Background options per workspace:** scaling (fill, fit or stretch), mute (videos start muted), volume, speed (0.25-2×), dim, and blur. "Use on every workspace" copies the options to all workspaces.
- **Background options for all workspaces:**
  - Crossfade between workspaces: 0-2000 ms. The default is still to be checked in `plugin.cpp` or `wallpaper/.../main.xml`.
  - Pause videos while windows cover the screen: on.
  - Pause videos while any window is open: off.
  - Pause videos even when their sound is on: off.
  - Pause videos on battery: on.
- **Upstream config keys** (`~/.config/vaelarc`): Gap, BackgroundTransition, PauseWhenCovered, PauseWhenWindows, KeepAudible, PauseOnBattery, Gestures, RightButtonApps, ViewportApps, Threshold, RadialDelay, Monitors, SuspendKarousel. Gesture bindings, shortcuts, the radial menu, backgrounds, and remembered column widths are also kept there.

## Toolchain on this PC (checked 2026-12-04)

- Not installed: git, the .NET SDK (`dotnet`), and Visual Studio. The `python.exe` under WindowsApps is probably only the Store stub (not checked).
- Available: the .NET Framework 4 C# compiler at `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`. It only accepts **C# 5**, which rules out `$"..."`, `?.`, `=>` members, `nameof`, auto-property initializers, `out var`, and tuples.
- The WPF reference assemblies are in `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\`: PresentationCore, PresentationFramework, WindowsBase, and WindowsFormsIntegration. System.Xaml is in the GAC.
- JSON can use `System.Web.Extensions` (`JavaScriptSerializer`).
- To re-download upstream without git, use `Invoke-WebRequest https://api.github.com/repos/PreCosmos/Vaela/zipball`.

## Architecture (planned)

The program is a single `Vaela.exe`: C# 5, WPF built in code with no XAML, plus WinForms
for the tray icon (NotifyIcon), screen information, and power status. `build.ps1`
compiles it with csc.

The program uses two threads.

- **UI thread** (WPF Dispatcher). It runs all windows, the SetWinEventHook callbacks, the workspace manager, the layout engine, and the background hosts.
- **Input thread.** It has its own message loop with WH_MOUSE_LL and WH_KEYBOARD_LL.
  - Each decision to swallow input must be made synchronously and fast. Windows silently removes hooks that take longer than about 300 ms (LowLevelHooksTimeout).
  - The input thread posts events to the UI thread with Dispatcher.BeginInvoke.
  - Events the program injects itself are tagged through `dwExtraInfo`, and the hooks ignore them.

The planned modules are:

| Module | What it does |
|---|---|
| `Native.cs` | P/Invoke declarations |
| `Config.cs` | Settings in `%APPDATA%\Vaela\vaela.json` |
| `Theme.cs` | The palette |
| `InputHook.cs` | The low-level hooks |
| `Gesture.cs` | Port of `gestures.h` |
| `WindowTracker.cs` | Finds and classifies windows |
| `Workspaces.cs` | Workspace membership and switching |
| `LayoutEngine.cs` | Float, grid, and scrollable layouts; port of `layout.h` |
| `RadialMenu.cs` | The radial menu |
| `RadialEditor.cs` | The radial menu editor |
| `WorkspaceBar.cs` | The right-edge workspace bar |
| `LayoutSwitch.cs` | The top-edge layout switch |
| `QuickCommands.cs` | The command palette |
| `SettingsWindow.cs` | Vaela Settings |
| `Backgrounds.cs` | Workspace backgrounds |
| `Actions.cs` | All gesture and command actions |
| `ShellIcons.cs` | Icons through IShellItemImageFactory, for exe, lnk, and `shell:AppsFolder` items |
| `Apps.cs` | Lists installed apps from `shell:AppsFolder` through Shell.Application COM, including Store apps |
| `Startup.cs` | The run-at-sign-in entry |
| `Program.cs` | Single-instance mutex and crash safety |

### Key decisions

1. **Workspaces are Vaela's own, not Windows' native virtual desktops.**
   - Windows has no public API to switch desktops or to move another process's windows between them. `IVirtualDesktopManager.MoveWindowToDesktop` only works on the caller's own windows. The internal COM interfaces change GUIDs between builds, which is risky on build 26300.
   - Windows on inactive workspaces are hidden with `ShowWindow(SW_HIDE)`. That removes them from the taskbar and from Alt+Tab. They are shown again with `SW_SHOWNA`.
   - **Crash safety:**
     - The list of hidden HWNDs is saved to `%APPDATA%\Vaela\hidden.json`.
     - Hidden windows are restored on exit, on an unhandled exception, and on the next start.
     - A record goes only once the window's show has been posted (or the window is gone), so a hide
       still queued in a busy app can never leave a window hidden with no record.
     - The tray menu has "Show all windows".
     - A rescue file that cannot be read (`hidden.json`, or `wm-parked.json` for parked columns) is
       never written over, because its records have not been looked at (`RescueWriteBlock` in
       `src\Core\HiddenWindows.cs`):
       - At start, a file another program holds (a virus scan, a backup) or that gives no access is
         read again up to 5 more times, 200 ms apart (at most about 1.6 s per file), before the
         message loop starts. A file that is not valid JSON is not retried.
       - While it still cannot be read, writes to it are blocked, so nothing that needs it happens:
         windows that would be hidden stay on every workspace (Wm retries each after 60 s, doubling
         up to 30 min), and columns that would be parked stay where they are. The block is logged
         when it starts and when it lifts, and the user is told once per block, at the first write
         it refuses ("Another program may be using it").
       - A write that finds the file blocked first tries one quick read (a single try, no wait), at
         most once every 2 s, and is refused when that read fails or is not due yet. When the read
         works, the records in the file are acted on as at start (except those of windows Vaela has
         hidden or parked, or is about to: their new records replace them), the block lifts and the
         write goes on.
       - A file that is not valid JSON is copied at its first write to `<name>.broken-yyyyMMdd-HHmmss`
         next to it (as `vaela.json` is), the user is told where the copy is, and the file starts
         anew: windows it listed may stay hidden or off-screen. While no copy can be made, writes
         stay blocked.
       - `--show-all-windows` never writes such a file: it leaves it as it is and, unless a running
         Vaela took the command, exits with code 1.
   - If an app shows its own window again while that window's workspace is inactive, the window joins the current workspace.
   - Risk: UWP (ApplicationFrameHost) windows may misbehave when hidden. Test this.
2. **Layouts.** They apply only on covered monitors, and each monitor has its own grid or strip.
   - **Managed windows** are visible, not cloaked, top-level, and not owned (dialogs are owned). They have WS_CAPTION and are resizable (WS_THICKFRAME). Excluded:
     - tool windows, WS_EX_NOACTIVATE windows, and topmost windows (the Windows equivalent of "pinned")
     - minimized, maximized, and full-screen windows
     - Vaela's own windows
     - shell classes: Progman, WorkerW, Shell_TrayWnd, Shell_SecondaryTrayWnd, and Windows.UI.Core.CoreWindow
   - Geometry is applied with `SetWindowPos(SWP_NOZORDER|SWP_NOACTIVATE|SWP_ASYNCWINDOWPOS)`. The invisible resize borders are compensated for using `DWMWA_EXTENDED_FRAME_BOUNDS`.
   - **Auto Tiling:**
     - The grid has `cols = ceil(sqrt(n))` and `rows = ceil(n/cols)`. An uneven last row shares the full width.
     - Dragging an edge resizes the tracks with the `layout.h` math, so neighbours share the boundary.
     - Dropping a window onto another tile swaps them.
   - **Scrollable:**
     - Windows sit in full-height columns, and the focused column is kept in the middle of the screen.
     - Each app's width is remembered by exe name, as a fraction of the work area. The default width is still to be decided; probably 50%.
     - Windows can't clip another process's window to one monitor, and SetWindowRgn on foreign windows is unreliable. So a column that would spill onto another monitor is parked off the virtual screen. A column that only peeks past the outer edge of the whole desktop is shown. A column that would not show on its own monitor at all is parked too, and recorded in wm-parked.json, so exit, pause, a crash, --show-all-windows and the next start bring it back (WM-02).
   - **Float** puts windows back where they were before Vaela arranged them.
   - **Events:** SetWinEventHook for SHOW, HIDE, DESTROY, FOREGROUND, MINIMIZESTART/END, MOVESIZESTART/END, LOCATIONCHANGE (for maximize changes), and CLOAKED/UNCLOAKED. Relayout is debounced by about 50 ms.
3. **Right button.** The hook swallows the right-button press unless an exclusion applies.
   - A quick click is replayed as down and up with SendInput, so the app's context menu opens on release, as upstream does.
   - Holding still for the delay opens the radial menu.
   - Moving past the threshold starts a gesture.
   - Shift, pressed before or after the button, passes the drag through until the button is released.
   - Apps that keep the right button get every event.
   - Apps whose 3D view keeps the right button:
     - Every event passes through immediately, and the stroke is still tracked.
     - The gesture runs on release only if the cursor was never hidden or clipped, which would mean the app was steering a camera.
     - The radial menu never opens over these apps.
   - A full-screen window under the pointer gets every event.
   - **In the radial menu:**
     - Releasing over an item launches it.
     - Releasing over the centre keeps the menu open, and a left click picks an item.
     - Esc closes it.
     - Win+Ctrl+M opens it at the pointer. If the pointer is on a monitor Vaela doesn't run on, the menu opens on a covered monitor.
4. **Keyboard.**
   - The low-level hook matches combos stored as strings such as `"Win+Ctrl+S"`.
   - Layout keys work only when the focused monitor's layout is tiled or scrollable.
   - Swallowing a Win+ combo would make the Start menu open when Win is released. To prevent that, inject a dummy key (VK 0xE8) first.
   - **Clash check:** compare against Vaela's own bindings. Then probe with RegisterHotKey to find keys another app already owns, and ask before taking them over.
   - Proposed deviation: F2 passes through when File Explorer or the desktop has focus, so Rename keeps working. Confirm with the user.
5. **Edge UI.**
   - The workspace bar shows each workspace's number, name, layout icon, and window count. Hovering a tab shows its window titles. "New workspace" adds one. Each tab's ⋮ menu has Rename, Background…, Remove background, and Remove workspace.
   - The layout switch shows a handle that expands into the switch.
   - Both are hidden while the topmost window on that monitor is full screen.
6. **Backgrounds.**
   - The host window is embedded behind the desktop icons:
     - Send 0x052C to Progman to get a WorkerW.
     - Handle both the old layout and the Windows 11 24H2+ layout, where the WorkerW is a child of Progman.
   - Videos play in a WPF MediaElement, with loop, speed, volume, mute, and per-workspace resume position.
   - Pictures use WPF Image through WIC. PNG, JPEG, BMP, and WebP are built in; AVIF and JPEG XL work if their codecs are installed.
   - Animated GIFs play frame by frame from GifBitmapDecoder.
   - Fill uses UniformToFill, Fit uses Uniform, and Stretch uses Fill.
   - Dim is a black overlay with adjustable opacity; blur uses BlurEffect. Switching workspaces crossfades.
   - Pause rules: covered, any window open, keep audible, and on battery (from PowerStatus).
   - **No fallback**: if embedding fails, the Windows wallpaper is left untouched, the user is told once, and embedding is retried with backoff (BgRetry). Teardown repaints with RedrawWindow. A marker file (`%APPDATA%\Vaela\backgrounds-on-desktop`) triggers a repaint after a crash.
7. **Launch at sign-in.**
   - Install to `%LOCALAPPDATA%\Programs\Vaela\`.
   - Add a value under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`. Settings has a toggle, and there will be `install.ps1` and `uninstall.ps1`.
   - `install.ps1` refuses a build older than the source: when a `*.cs` or `*.xaml` file under `src`
     was changed after `out\Vaela.exe` was built, it names the newest such file, says to build again
     with `.\build.ps1`, and stops with "Nothing was changed." (exit code 1) before it asks a running
     Vaela to exit or changes any file, registry value or shortcut. Times are compared in UTC.
     Without a `src` folder next to it there is nothing to compare, and the check is skipped.
   - Optional: a scheduled task that runs at logon with highest privileges. Without elevation, Windows' UIPI stops the hooks and the tiler from acting on admin windows.
8. **Tray menu:** Settings, Quick Commands, Pause/Resume Vaela, Show all windows, Exit.
9. **Actions.**

   | Action | Windows behaviour |
   |---|---|
   | terminal | `wt.exe`, falling back to PowerShell |
   | files | `explorer.exe` |
   | browser | The default browser (UserChoice ProgId); fallback: open an `https:` URL |
   | screenshot | `ms-screenclip:` |
   | activities | Win+Tab (Task View) |
   | system | `ms-settings:` |
   | maximize, minimize, close | WM_SYSCOMMAND |
   | send-next, send-previous | Move the window to the next or previous workspace |
   | focus-next, focus-previous | Focus the next or previous window |
   | widen, narrow, taller, shorter | Resize columns and rows |
   | column-left, column-right | Move the column |
   | cycle-layout | Cycle Float, Auto Tiling, Scrollable |
   | settings | Vaela Settings |
   | commands | Quick Commands |
   | previous, next | Switch workspace |
10. **Settings sections** follow upstream:
    - Window layout, with the gap setting.
    - Backgrounds.
    - Mouse gestures: the toggle, the two app lists, stroke length, and radial hold time.
    - Gesture actions.
    - Radial menu, with a "Customize…" editor:
      - Add Application, from `shell:AppsFolder`.
      - Add Command, which can open in a terminal.
      - Edit the name, command, or image. Images are copied into `%APPDATA%\Vaela\radial-icons\`.
      - Reorder and delete items. Menus with more than 8 items get pages.
    - Monitors: primary, all, or chosen, never empty.
    - Window management: protection from other tilers.
    - Keyboard shortcuts:
      - Click to record; Esc cancels and Backspace removes.
      - A button resets a shortcut to its default.
      - A dialog asks before taking keys another action or app uses.
    - System pages.
    - **New on Windows:** "Start Vaela when I sign in".
11. **Icons.** Built-in items use Segoe Fluent Icons glyphs, falling back to Segoe MDL2 Assets on Windows 10. App icons come from IShellItemImageFactory.

## Open questions for the user

1. Install the .NET 8 SDK (for example with `winget install Microsoft.DotNet.SDK.8`) to get modern C#, or stay with the built-in C# 5 compiler, which needs no install? **Default: built-in.**
2. Run elevated at sign-in through a scheduled task, approving UAC once, so gestures and tiling also work over admin windows? **Default: normal Run key.**
3. Should F2 pass through in File Explorer and on the desktop, so Rename still works there?
4. Is the name "Vaela for Windows (unofficial port)" OK? Is a GPL-2.0-or-later licence OK?

## Next steps

1. Scaffold `src\` and `build.ps1` (csc with the WPF references), and get a tray app running.
2. Window tracker, workspaces, and the layout engine.
3. Input hooks: gestures, radial menu, and shortcuts.
4. Edge UI, Quick Commands, Settings, and the radial editor.
5. Backgrounds.
6. `install.ps1` (copy to `%LOCALAPPDATA%\Programs\Vaela` and add the Run key) and `uninstall.ps1`.
7. Test on this PC:
   - multiple monitors
   - UWP apps
   - elevated windows
   - crash recovery (are hidden windows restored?)
   - the Win key not opening Start after a Vaela shortcut

Ultracode is now on for the session. When resuming, a workflow can build modules in
parallel against a shared interface spec (`Native.cs`, `Config.cs`, and the
WorkspaceManager/LayoutEngine interfaces first), then review them adversarially.
