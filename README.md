<p align="center"><img src="docs/screenshots/radial-menu.png" width="300" alt="The radial menu"></p>

# Vaela for Windows (unofficial port)

A Windows 11 port of [Vaela](https://github.com/PreCosmos/Vaela), the desktop that works like the
Vivaldi browser: mouse gestures, a radial menu on a right-button hold, workspaces as vertical tabs,
and per-workspace window layouts that float, tile or scroll. It is a single program that starts when
you sign in, runs from the notification area, and needs no administrator rights.

<p align="center">
  <img src="docs/screenshots/workspace-bar.png" width="230" alt="The workspace bar with three workspaces">
  <img src="docs/screenshots/settings.png" width="440" alt="Vaela Settings">
</p>
<p align="center">
  <img src="docs/screenshots/quick-commands.png" width="390" alt="Quick Commands">
  <img src="docs/screenshots/layouts.png" width="440" alt="Float, Auto Tiling and Scrollable">
</p>

## Features

- **Three window layouts per workspace.** *Float* leaves windows where you put them, *Auto Tiling*
  arranges them in a grid, and *Scrollable* puts them in a horizontal strip of full-height columns
  with the focused one in the middle of the screen. Each workspace remembers its own layout.
- **Workspaces.** Vaela's own workspaces (not Windows' virtual desktops). Push the pointer against
  the right edge for the workspace bar: each workspace as a tab, with its layout and window count.
- **Radial menu.** Hold the right mouse button still (half a second by default), move onto an item
  and let go. Applications (Store apps too), commands and desktop actions, with your own pictures.
- **Mouse gestures.** Draw with the right button to switch workspaces, close or maximize windows,
  open Quick Commands and more. Every stroke can be rebound.
- **Layout switch.** Move the pointer to the top edge, just left of the top-right corner, to change
  the current workspace's layout.
- **Quick Commands** (F2) and **Vaela Settings** (Win+Ctrl+S), with links to the Windows Settings
  pages for displays, sound, printers, power, keyboard, mouse and more.
- **Keyboard and mouse shortcuts.** Win+F1 ... Win+F9 switch workspaces, Win+Shift+F1 ... F9 move
  the active window there, and in Scrollable the mouse's Back and Forward buttons move the focus
  left and right. Every key and button can be changed in Settings.
- **Multiple monitors.** Run Vaela on the primary monitor, on all of them, or on the ones you pick.
- **Workspace backgrounds.** Give each workspace its own video or picture, drawn behind the desktop
  icons, with sound, scaling, speed, dim and blur options. Your Windows wallpaper is never changed.

## Requirements

- Windows 11, x64.
- Nothing else: Vaela uses the .NET Framework 4.8 that is part of Windows. No administrator rights.

## Installing

1. Download `Vaela-Windows-<version>.zip` from the
   [releases page](https://github.com/PreCosmos/Vaela-Windows/releases) and extract it.
2. In the extracted folder, open PowerShell (a normal window, not as administrator) and run:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1
   ```

   It copies Vaela to `%LOCALAPPDATA%\Programs\Vaela`, adds it to the programs that start when you
   sign in, puts a shortcut in the Start menu and starts it. `-NoStart` skips starting it now, and
   `-NoStartup` skips the sign-in entry.

`Vaela.exe` is not signed, so Windows SmartScreen or your virus scanner may ask about it the first
time. Running `install.ps1` again updates an installed copy; your settings stay.

Run the scripts from an ordinary PowerShell or Windows Terminal window. A terminal inside a packaged
(Microsoft Store / MSIX) app keeps registry changes to itself, so the sign-in entry would be missing;
if that happens, turn on **Start Vaela when I sign in** in Vaela Settings > Startup.

To remove it:

```powershell
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1
```

It exits Vaela (every window it hid comes back) and removes the program, the sign-in entry and the
shortcut. Your settings in `%APPDATA%\Vaela` stay unless you add `-RemoveSettings`.

## Using Vaela

### Layouts

Move the pointer to the **top edge**, a little to the left of the top-right corner. A short coral
handle there opens the layout switch: **Float**, **Auto Tiling** or **Scrollable**. The magnifier
opens Quick Commands and the gear opens Vaela Settings.

- **Auto Tiling:** drag a window edge to resize; neighbours share the new boundary.
- **Scrollable:** the focused column sits in the middle of the screen. Drag a column's edge to
  change its width; Vaela remembers each application's width for the next time it opens.
- **Float:** windows go back to where they were before Vaela arranged them.

Dialogs, minimized and full-screen windows are never arranged. With more than one monitor, each one
arranges its own windows.

### Workspaces

Push the pointer against the **right edge**. Click a tab to switch, use **⋮** to rename or remove a
workspace, and **New workspace** to add one. Windows on other workspaces are hidden, and come back
when you switch to them, pause Vaela or exit it.

### Radial menu and gestures

Hold the **right mouse button** still for half a second (adjustable from 0.15 to 2 seconds) and the
radial menu opens around the pointer. A quicker right-click opens the app's own context menu as
usual. Move onto an item and release; releasing over the centre keeps the menu open for a left
click. **Esc** closes it, and **Win+Ctrl+M** opens it from the keyboard.

Hold the right button and draw to run a gesture. **Shift+right-drag** passes the drag through to the
app. Full-screen windows, such as games and video players, get the right button directly.

| Stroke | Default action |
|---|---|
| ← / → | Previous / next workspace |
| ↑ | Maximize or restore the window |
| ↓ | Close the window under the stroke |
| ↓ → | Close the window |
| ↑ ↓ | Cycle the layout |
| ↓ ↑ | New terminal |
| ↑ ← | Task View |
| ↑ → | Quick Commands |
| → ↑ / ← ↑ | Send the window to the next / previous workspace |

### Keyboard and mouse buttons

| Keys | Action |
|---|---|
| F2 | Quick Commands (in File Explorer and on the desktop, F2 still renames) |
| Win+Ctrl+S | Vaela Settings |
| Win+Ctrl+M | Radial menu |
| Win+Ctrl+Space | Cycle the layout |
| Win+F1 ... Win+F9 | Switch to workspace 1-9 |
| Win+Shift+F1 ... Win+Shift+F9 | Move the active window to workspace 1-9 |
| Win+← / → | Focus the window to the left / right (Auto Tiling and Scrollable) |
| Win+Alt+← / → | Focus the previous / next window |
| Win+Ctrl+← / → | Move the column left / right (Scrollable) |
| Win+Plus / Minus | Widen / narrow the active column |
| Win+Ctrl+Alt+arrows | Resize columns and rows |
| Mouse Back / Forward | Focus the window to the left / right (Scrollable) |

The layout keys take priority over the Windows keys with the same combination only in the layouts
named; elsewhere Windows keeps them (Win+Ctrl+← / → still switches virtual desktops in Float). In
the same way the mouse's side buttons go back and forward in apps everywhere except on Scrollable
workspaces. Change any of them in Settings > Keyboard shortcuts: click a shortcut and press the new
keys or a mouse side button.

<p align="center"><img src="docs/screenshots/settings-shortcuts.png" width="440" alt="Settings: workspace keys, layout keys and mouse buttons"></p>

### The tray icon

Right-click Vaela's icon in the notification area to open Vaela Settings or Quick Commands,
**Pause Vaela** (every window comes back and Vaela stops taking input until you resume it),
**Show all windows**, or **Exit Vaela**.

## Files

- `%APPDATA%\Vaela\vaela.json`: your settings.
- `%APPDATA%\Vaela\vaela.log`: what Vaela did, and any problems.
- `%APPDATA%\Vaela\hidden.json`: the windows Vaela hid, so they come back even after a crash.

**If a window ever goes missing,** choose **Show all windows** from the tray icon. If Vaela is not
running:

```powershell
& "$env:LOCALAPPDATA\Programs\Vaela\Vaela.exe" --show-all-windows
```

## Known limits

- Vaela can't move or hide windows that run as administrator (Task Manager, for example): they stay
  on every workspace, and a gesture that passes over one is ignored.
- Animated WebP backgrounds show only their first frame, and SVG backgrounds aren't supported.
- An unmuted video background is decoded twice, once for the picture and once for the sound.
- Video backgrounds use memory in proportion to their resolution (a 4K video takes a few hundred MB).

## Building

No SDK is needed: `build.ps1` uses the C# compiler that comes with Windows.

```powershell
.\build.ps1          # out\Vaela.exe
.\build.ps1 -Test    # build and run the self-tests
.\build.ps1 -Render  # render the UI previews to out\previews
```

Then `.\install.ps1` installs the build. The self-tests and previews never touch your windows; a
plain run of `Vaela.exe` does, so install it rather than running it from `out` while you work on it.
`docs/HANDOFF.md` describes the design and `docs/LIVE-CHECKS.md` the checks that can only be done on
a real desktop.

## How it works

One `Vaela.exe` (C# 5, WPF built in code) with two threads: the UI thread runs the windows, the
workspace manager and the layout engine; an input thread runs the low-level mouse and keyboard hooks
and decides quickly which input to take. The source is split into modules under `src`: `Core`,
`Wm` (workspaces and layouts), `Input` (hooks, gestures, shortcuts), `Radial`, `Panels` (workspace
bar, layout switch, Quick Commands), `Settings`, `Backgrounds` and `Shell` (tray icon, startup).

## License

GPL-2.0-or-later, like Vaela. See [COPYING](COPYING).

This is an unofficial port, not affiliated with Microsoft. The design, defaults and look follow
[PreCosmos/Vaela](https://github.com/PreCosmos/Vaela).
