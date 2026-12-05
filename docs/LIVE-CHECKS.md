# Vaela for Windows: checks on the real desktop

The self-tests (`.\build.ps1 -Test`) check Vaela's own logic. These checks show how Windows really
behaves with it, and they can only be done on the live desktop. They come from the independent
verification round (`out\reports\verified-<area>.json`, field `liveChecks`, where each check is
described in full).

**If a window ever goes missing:** right-click the Vaela tray icon and choose **Show all windows**.
If Vaela is not running, run `& "$env:LOCALAPPDATA\Programs\Vaela\Vaela.exe" --show-all-windows`.
Keep `%APPDATA%\Vaela\vaela.log`: it says what happened.

## Before installing (done 2026-12-06)

1. Done at 00:00: the dev build was exited from its tray icon. It exited cleanly, `hidden.json`
   reads `[]` and nothing was left parked.
2. In `%APPDATA%\Vaela\vaela.json`, `"SavedWallpaper"` should be empty. If it is not, an old build
   replaced your wallpaper: pick it again in Settings > Personalization > Background.

## Installing (done 2026-12-06 00:08, except the sign-in entry)

3. Run `.\install.ps1` in your own PowerShell window (normal, not administrator), **not from
   Claude**: Claude Desktop is a packaged app, and registry changes made from its terminals stay
   in its private copy of the registry. It refuses a build that is older than the source in `src`.
   Expect "Started Vaela". The program goes to `%LOCALAPPDATA%\Programs\Vaela`, a "Vaela" value goes
   under HKCU\...\Run, and a shortcut goes in the Start menu.
   **The 2026-12-06 install ran from Claude, so its sign-in entry is missing**, and Vaela turned
   its setting off to match. The same happens after any install run inside a packaged app's
   terminal. Fix it once: Win+Ctrl+S, **Startup**, turn on **Start Vaela when I sign in**.
   `vaela.log` then says "Start at sign-in: turned on in Vaela Settings". Then sign out and back
   in: Vaela starts on its own.
4. `vaela.log` shows "Input: hooks installed" and "Backgrounds: drawing inside Progman ...", with
   no errors. (Passed at 00:08.)

## Workspaces and windows

5. **Busy app during a switch.** Put an app you can make busy on workspace 2 (Steam while it
   loads, an IDE opening a big project). While it shows "Not Responding", switch to workspace 1,
   then let it recover. Its window must never vanish for good: it is either back on workspace 2
   or visible on workspace 1.
6. **Administrator windows.** Open Task Manager. The log says once that it "runs as
   administrator". It stays visible on every workspace, and nothing reshuffles in the following
   minutes.
7. **Dropping a dialog on a tile.** Drag a Save As dialog onto a tile and drop it. Nothing swaps.
8. **Minimized columns off-screen (Scrollable).** Open enough wide windows that some columns wait
   off-screen, then press Win+M. Then try each of these in turn: pause Vaela from the tray, switch
   the workspace to Float, and Exit. After each one, restore every window from the taskbar. Each
   must come back on screen with its title bar visible. Also try it with the taskbar at the top
   or left, and with a second monitor.
9. **After a kill.** Do the same as 8, but end Vaela in Task Manager and start it again. Every
   window must come back on screen.
10. **An app shows its own window.** Put an app with a tray icon on workspace 2, switch to 1, then
    open the app from its tray icon. It appears on workspace 1, together with its tool windows.
11. **Signing out.** With windows hidden on other workspaces, sign out and back in. They are all
    visible again.

## Mouse and keyboard

12. **Release over an administrator window, then Shift.** Put Notepad next to Task Manager. Hold
    the right button over Notepad, drag into Task Manager and release there. Then go back over
    Notepad and press Shift a few times. No right-drag and no context menu should appear, and left
    clicks must work normally.
    Stuck-button check, in a normal PowerShell:
    `Add-Type -Name K -Namespace W -MemberDefinition '[DllImport("user32.dll")] public static extern short GetAsyncKeyState(int v);'; [W.K]::GetAsyncKeyState(2)`
    The result must be 0 or 1. A negative number means the right button is stuck down.
13. **Radial menu, then Shift.** Hold the right button still over a file in Explorer until the
    radial menu opens. Press Shift, move a little and release. The menu vanishes when you press
    Shift, and Explorer's own Copy here / Move here menu appears when you release.
14. **Esc right after the menu.** In Notepad, press Ctrl+F. Open the radial menu with Win+Ctrl+M,
    close it with Esc, then at once press Esc again. The Find box closes.
15. **Pen and touch.** A long touch, or a pen barrel-button tap, gives exactly one context menu,
    with no radial menu.
16. **Idle, lock and sleep.** Leave the PC idle for 10 minutes, lock it and unlock it, then sleep
    and wake it. Gestures and shortcuts keep working throughout. The log has no "hooks were gone"
    lines.
17. **A frozen app.** A gesture over an app that is not responding never freezes Vaela, and its
    tray menu stays responsive.

## Backgrounds

18. Give a workspace a picture background and switch workspaces. It shows behind the desktop
    icons. Settings > Personalization > Background still shows your own wallpaper, before and after
    you exit Vaela.
19. With a background showing, restart Windows Explorer from Task Manager. The background comes
    back within about 30 s, and the Windows wallpaper never changes.
20. With a video background showing, end Vaela in Task Manager. The desktop shows your normal
    wallpaper, not a frozen frame. At the next start, the log says it is asking Explorer to paint
    the desktop again.
21. Video blur 5, 20, 50 and 100 should look smooth: no square blocks, no black frames. At blur
    5-10, watch a slowly moving scene for edges that pulse slightly in sharpness (a known minor
    effect).
22. An animated GIF on your largest monitor uses about a quarter of one core or less, and stops
    when the desktop is covered.
23. With a video's sound on and the PC busy, sound and picture stay in step. The picture may skip
    frames, but never runs in slow motion.
24. Plug in or remove a monitor, change the display scaling, and sleep and wake the PC.
    Backgrounds come back on every monitor, and the Windows wallpaper never changes.

## Panels, radial menu and Settings

25. Pause Vaela from the tray. Vaela.exe stays at 0% CPU in Task Manager. After Resume, the
    workspace bar handle and the layout switch come back.
26. A full-screen video hides that monitor's bar and switch, and they come back when you leave
    full screen.
27. Open the radial menu and release on the hub so it stays open. Clicking another window closes
    the menu, and that window gets no click.
28. In Settings, record a shortcut that clashes with another one. While the question is open, the
    workspace bar and the layout switch still work.
29. In Settings > Keyboard shortcuts, record Win+Ctrl+Left for "Scroll to Previous Window". No
    question appears. The key scrolls in Scrollable workspaces and still switches virtual desktops
    in the other layouts.
30. A Quick Command that runs in a terminal keeps its `;` and quotes.

## Updating and uninstalling

Run both scripts in your own PowerShell window, not from Claude (see check 3).

31. With Vaela running, run `.\install.ps1` again (after `.\build.ps1`). The running copy exits on
    its own, its hidden windows come back, and the new copy starts. No Settings window opens.
32. `.\uninstall.ps1` with Vaela running: it says "Vaela exited", and it removes the program, the
    sign-in entry and the shortcut. `%APPDATA%\Vaela` stays unless you add `-RemoveSettings`.

## Workspace keys and the mouse's side buttons (added 2026-12-06)

Use at least one Scrollable and one Float workspace for these.

33. **Win+F1 ... Win+F9** switch to workspaces 1-9 from any layout, and Start never opens when
    you let go of Win. The keys for workspaces that don't exist do nothing (with five workspaces,
    Win+F6 logs "there is no workspace 6").
34. **Win+Shift+F3** with a window active on workspace 1: the window goes to workspace 3 and you
    stay on 1. Win+F3 shows it there.
35. **Side buttons in Scrollable.** On a Scrollable workspace, the mouse's Back button focuses the
    window to the left and Forward the one to the right (the columns scroll to it). There they no
    longer go back and forward in a browser. On Float and Auto Tiling workspaces they work in apps
    as usual, and so they do everywhere while Vaela is paused.
36. **Changing them.** In Settings > Keyboard shortcuts, under "Mouse buttons", click "Focus the
    window to the left (mouse)" and press Win+Back. Now plain Back goes back in the browser again,
    and Win+Back focuses (Start doesn't open). The reset arrow brings Mouse Back back. Recording
    Back for a shortcut under "General" asks first ("No modifier keys").
37. **Win+F-keys elsewhere.** Win+F2 in File Explorer switches to workspace 2 (only plain F2
    renames there). Change "Switch to Workspace 2" to another key and Win+F2 goes back to Windows.

## Known limits

- Vaela can't move or hide windows that run as administrator: they stay on every workspace. A
  mouse gesture that passes over one is ignored.
- Animated WebP backgrounds show only their first frame, and SVG backgrounds aren't supported.
- An unmuted video background is decoded twice: once for the picture and once for the sound.
- A window that keeps refusing to be moved is retried less and less often, not left alone at once.
- With a minimized column parked on another workspace, pausing Vaela makes that window appear
  minimized in the taskbar on the current workspace. Nothing is lost.
