# SPDX-License-Identifier: GPL-2.0-or-later
# Uninstalls Vaela for Windows for the current user.
#
#   .\uninstall.ps1                  exit Vaela (which shows every window it hid), then remove the
#                                    start-at-sign-in entry, the Start menu shortcut and
#                                    %LOCALAPPDATA%\Programs\Vaela; the settings in %APPDATA%\Vaela stay
#   .\uninstall.ps1 -RemoveSettings  remove the settings too (they stay while a Vaela runs, while they
#                                    list windows to bring back, or while they hold the copy of a
#                                    wallpaper that a build from before 2026-12-05 replaced)
#
# Only the Vaela of this Windows session counts. One running as administrator cannot be stopped from a
# PowerShell that is not: then nothing is removed until it has been exited from its icon. Only the
# files install.ps1 puts in %LOCALAPPDATA%\Programs\Vaela are removed, and the folder with them when
# nothing else is in it. If PowerShell refuses to run scripts:
#   powershell -ExecutionPolicy Bypass -File .\uninstall.ps1
# tools\test-scripts.ps1 checks this script without running it.
param(
    [switch]$RemoveSettings
)
$ErrorActionPreference = "Stop"

$RunKey = "Software\Microsoft\Windows\CurrentVersion\Run"
$ApprovedKey = "Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"
$ValueName = "Vaela"
$RetryDelayMs = 1000   # between attempts while a virus scanner briefly holds a file

# ---- Shared by install.ps1 and uninstall.ps1 (tools\test-scripts.ps1 checks that both copies match) ----

# Whether two paths name the same file: full paths, case-insensitive, no trailing backslash.
function Test-SamePath([string]$a, [string]$b) {
    if (-not $a -or -not $b) { return $false }
    try {
        $a = [IO.Path]::GetFullPath($a).TrimEnd('\')
        $b = [IO.Path]::GetFullPath($b).TrimEnd('\')
    } catch { return $false }
    return [string]::Equals($a, $b, [StringComparison]::OrdinalIgnoreCase)
}

# Whether a path lies inside a folder (at any depth).
function Test-InFolder([string]$path, [string]$folder) {
    if (-not $path -or -not $folder) { return $false }
    try {
        $path = [IO.Path]::GetFullPath($path)
        $folder = [IO.Path]::GetFullPath($folder).TrimEnd('\') + '\'
    } catch { return $false }
    return $path.StartsWith($folder, [StringComparison]::OrdinalIgnoreCase)
}

# The innermost message of an error: a .NET method's own exception rather than PowerShell's wrapper.
function Get-ErrorText($err) {
    $e = $err.Exception
    while ($null -ne $e -and $null -ne $e.InnerException) { $e = $e.InnerException }
    if ($null -eq $e) { return [string]$err }
    return $e.Message
}

# Runs $action, trying again for a few seconds while a virus scanner briefly holds a file.
function Invoke-Retry([scriptblock]$action, [string]$what) {
    for ($attempt = 1; ; $attempt++) {
        try { & $action; return }
        catch {
            if ($attempt -ge 5) { throw ($what + ": " + (Get-ErrorText $_)) }
            Start-Sleep -Milliseconds ([int]$RetryDelayMs)
        }
    }
}

# Whether this PowerShell runs as administrator.
function Test-Elevated {
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

# A running Vaela.exe: process ID, path ("" when Windows does not tell this PowerShell) and session.
function New-VaelaProcess($id, $path, $session) {
    return New-Object PSObject -Property @{ Id = [int]$id; Path = [string]$path; SessionId = [int]$session }
}

# The processes that run in this Windows session.
function Select-SessionProcess($processes, [int]$session) {
    return @(@($processes) | Where-Object { $null -ne $_ -and $_.SessionId -eq $session })
}

# Every Vaela.exe running in this Windows session. Vaela runs once per session, and another session's
# Vaela (another signed-in user's) is none of these scripts' business: it runs from that user's own
# folder, and it can be neither asked to exit nor stopped from here. A PowerShell that is not elevated
# is not told the path of a Vaela running as administrator: its Path is "".
function Get-VaelaProcess {
    $session = [Diagnostics.Process]::GetCurrentProcess().SessionId
    try {
        $all = @(Get-CimInstance -ClassName Win32_Process -Filter "Name = 'Vaela.exe'" -OperationTimeoutSec 20 -ErrorAction Stop |
            ForEach-Object { New-VaelaProcess $_.ProcessId $_.ExecutablePath $_.SessionId })
    } catch {
        $all = @(Get-Process -Name Vaela -ErrorAction SilentlyContinue |
            ForEach-Object { New-VaelaProcess $_.Id $_.Path $_.SessionId })
    }
    return @(Select-SessionProcess $all $session)
}

# What a running Vaela is to these scripts: "installed" (it runs from the install folder), "unknown"
# (Windows does not say where it runs from: most likely it runs as administrator, and it may be the
# installed copy) or "other" (another copy, such as a development build).
function Get-VaelaKind($process, [string]$installDir) {
    $path = [string]$process.Path
    if ($path -eq "") { return "unknown" }
    if (Test-InFolder $path $installDir) { return "installed" }
    return "other"
}

# How a running Vaela is named in messages.
function Get-VaelaLabel($process) {
    if ([string]$process.Path -eq "") { return "process " + $process.Id + "; Windows does not say where it runs from" }
    return $process.Path + ", process " + $process.Id
}

# Runs "<exe> <command>" and waits for it at most $seconds: a second Vaela.exe hands the command to
# the running Vaela and ends, or does the work itself when none runs. It runs in the Windows system
# folder, so it never holds a Vaela folder open. Returns "done" (it ended with exit code 0), "failed"
# (it could not start, or ended with another code) or "running" (it still ran at the deadline and is
# left to finish). Never waits longer, whatever the running Vaela does.
function Invoke-Vaela([string]$exe, [string]$command, [int]$seconds) {
    try {
        $start = New-Object Diagnostics.ProcessStartInfo
        $start.FileName = $exe
        $start.Arguments = $command
        $start.WorkingDirectory = [Environment]::SystemDirectory
        $start.UseShellExecute = $false
        $p = [Diagnostics.Process]::Start($start)
    } catch {
        Write-Host ("  Could not run " + $exe + " " + $command + ": " + (Get-ErrorText $_)) -ForegroundColor Yellow
        return "failed"
    }
    try {
        if (-not $p.WaitForExit($seconds * 1000)) {
            Write-Host ("  " + $exe + " " + $command + " did not finish within " + $seconds + " s") -ForegroundColor Yellow
            return "running"
        }
        if ($p.ExitCode -ne 0) {
            Write-Host ("  " + $exe + " " + $command + " ended with exit code " + $p.ExitCode) -ForegroundColor Yellow
            return "failed"
        }
        return "done"
    } finally { $p.Dispose() }
}

# Whether a Vaela process with this ID still runs (a reused process ID belongs to another program).
function Test-VaelaRunning($id) {
    if ($null -eq $id) { return $false }
    $p = Get-Process -Id $id -ErrorAction SilentlyContinue
    return ($null -ne $p -and $p.ProcessName -eq "Vaela")
}

# Waits until none of these Vaela processes runs; $false if one still does after the time.
function Wait-Exit($ids, [int]$milliseconds) {
    $deadline = [DateTime]::UtcNow.AddMilliseconds($milliseconds)
    while ($true) {
        $alive = @(@($ids) | Where-Object { Test-VaelaRunning $_ })
        if ($alive.Count -eq 0) { return $true }
        if ([DateTime]::UtcNow -ge $deadline) { return $false }
        Start-Sleep -Milliseconds 200
    }
}

# Removes Vaela's value under an HKCU key; $true if there was one.
function Remove-StartupValue([string]$key) {
    $k = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($key, $true)
    if ($null -eq $k) { return $false }
    try {
        if ($null -eq $k.GetValue($ValueName)) { return $false }
        $k.DeleteValue($ValueName, $false)
        return $true
    } finally { $k.Close() }
}

# ---- uninstall.ps1 only ----

# The running Vaela processes this script asks to exit: the installed copy and, while Vaela is
# installed, one whose path Windows does not show this PowerShell (it may be the installed copy).
# Another copy, such as a development build, is left alone.
function Select-UninstallTarget($running, [string]$installDir, [bool]$installed) {
    return @(@($running) | Where-Object {
        $null -ne $_ -and ((Get-VaelaKind $_ $installDir) -eq "installed" -or ($installed -and (Get-VaelaKind $_ $installDir) -eq "unknown"))
    })
}

# Why the uninstall cannot go on while these Vaela processes still run after being asked to exit,
# or "" when it can. One whose path Windows does not show this PowerShell may be the installed copy,
# and this PowerShell can tell neither that nor stop it. (The installed copy itself is stopped.)
# When Vaela.exe is missing from the install folder ($installed is $false), a Vaela that runs from
# that folder all the same was never asked to exit, and the windows it hid could not be brought
# back once it were stopped: then it holds up the uninstall instead.
function Get-UninstallBlocker($left, [string]$installDir, [bool]$installed, [bool]$elevated) {
    if (-not $installed) {
        foreach ($p in @($left)) {
            if ($null -ne $p -and (Get-VaelaKind $p $installDir) -eq "installed") {
                return ("Vaela is still running (" + (Get-VaelaLabel $p) + "), but there is no Vaela.exe in " + $installDir + ", so this script can neither ask it to exit nor bring back the windows it hid if it were stopped. Exit it from its icon in the notification area, then run .\uninstall.ps1 again.")
            }
        }
        return ""
    }
    foreach ($p in @($left)) {
        if ($null -ne $p -and (Get-VaelaKind $p $installDir) -eq "unknown") {
            if ($elevated) {
                return ("Vaela is still running (process " + $p.Id + "): it did not exit when asked, and Windows does not tell this PowerShell where it runs from (perhaps it runs as another user). Exit it from its icon in the notification area, then run .\uninstall.ps1 again.")
            }
            return ("Vaela is still running (process " + $p.Id + "), most likely as administrator: it did not exit when asked, and this PowerShell can neither see where it runs from nor stop it. Exit it from its icon in the notification area and run .\uninstall.ps1 again, or run .\uninstall.ps1 from a PowerShell opened with 'Run as administrator'.")
        }
    }
    return ""
}

# Ends a Vaela that runs from the install folder and did not exit when asked. Returns "" once it is
# ended (or has exited meanwhile), otherwise why not. The process is looked up again first, so a
# process ID that Windows has meanwhile given to another program is never ended.
function Stop-InstalledVaela($process) {
    $p = Get-Process -Id $process.Id -ErrorAction SilentlyContinue
    if ($null -eq $p -or $p.ProcessName -ne "Vaela") { return "" }
    try {
        $p.Kill()
        return ""
    } catch {
        if (-not (Test-VaelaRunning $process.Id)) { return "" }
        return (Get-ErrorText $_)
    } finally { $p.Dispose() }
}

# Whether hidden.json or wm-parked.json in Vaela's settings folder still list windows a Vaela hid or
# moved off the screen. Only Vaela.exe brings those back (when it starts, or with --show-all-windows).
function Test-RescuePending([string]$dataDir) {
    foreach ($name in @("hidden.json", "wm-parked.json")) {
        $file = Join-Path $dataDir $name
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { continue }
        try { $text = [IO.File]::ReadAllText($file).Trim() } catch { return $true }
        if ($text -ne "" -and $text -ne "[]" -and $text -ne "null") { return $true }
    }
    return $false
}

# The copy that a Vaela build from before 2026-12-05 kept of the earlier Windows wallpaper when it
# replaced one Windows managed itself (such a build could show a background as the wallpaper):
# saved-wallpaper.* in Vaela's settings folder, possibly the only copy of that picture. "" if none.
function Get-WallpaperCopy([string]$dataDir) {
    foreach ($item in @(Get-ChildItem -LiteralPath $dataDir -Force -ErrorAction SilentlyContinue)) {
        if (-not $item.PSIsContainer -and $item.Name -like "saved-wallpaper*") { return $item.FullName }
    }
    return ""
}

# The earlier Windows wallpaper such a build noted in vaela.json when it replaced it (SavedWallpaper:
# a path, or "*none*" for a plain colour). "" when there is none: every build since 2026-12-05 leaves
# it empty, because Vaela no longer changes the wallpaper or puts one back.
function Get-NotedWallpaper([string]$dataDir) {
    $file = Join-Path $dataDir "vaela.json"
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { return "" }
    try {
        $saved = ([IO.File]::ReadAllText($file) | ConvertFrom-Json).PSObject.Properties["SavedWallpaper"]
        if ($null -ne $saved -and $null -ne $saved.Value) { return ([string]$saved.Value).Trim() }
    } catch { }
    return ""
}

# Whether a Start menu shortcut starts this exe (one that cannot be read does not count).
function Test-ShortcutTarget([string]$shortcut, [string]$exe) {
    $shell = New-Object -ComObject WScript.Shell
    try { return (Test-SamePath $shell.CreateShortcut($shortcut).TargetPath $exe) }
    catch { return $false }
    finally { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($shell) }
}

# The files install.ps1 puts in the install folder: Vaela.exe and Vaela.pdb, and the copies it
# keeps while it swaps a new one in ("<name>.new", "<name>.old", "<name>.<32 hex digits>.old").
function Test-InstallerFile([string]$name) {
    return $name -match '^Vaela\.(exe|pdb)(\.new|\.old|\.[0-9a-f]{32}\.old)?$'
}

# Removes the files install.ps1 put in the install folder, then the folder itself when nothing else
# is in it (never recursively, so nothing else is ever deleted). Returns the names of the other
# entries, which stay together with the folder.
function Remove-ProgramFiles([string]$dir) {
    if (-not (Test-Path -LiteralPath $dir -PathType Container)) { return @() }
    $others = @()
    foreach ($item in @(Get-ChildItem -LiteralPath $dir -Force)) {
        if (-not $item.PSIsContainer -and (Test-InstallerFile $item.Name)) {
            $path = $item.FullName
            Invoke-Retry { Remove-Item -LiteralPath $path -Force } ("Cannot remove " + $path)
        } else {
            $others += $item.Name
        }
    }
    if ($others.Count -eq 0) { Invoke-Retry { [IO.Directory]::Delete($dir, $false) } ("Cannot remove " + $dir) }
    return $others
}

$removedAny = $false
try {
    $localAppData = [Environment]::GetFolderPath("LocalApplicationData")
    $appData = [Environment]::GetFolderPath("ApplicationData")
    if (-not $localAppData -or -not [IO.Path]::IsPathRooted($localAppData) -or -not $appData -or -not [IO.Path]::IsPathRooted($appData)) {
        throw "Windows does not say where this user's application data folders are. Nothing was removed."
    }
    if ([Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0) {
        throw "This PowerShell does not run on a Windows desktop (it runs in session 0, as over SSH or remoting), so it cannot see the Vaela on your desktop. Run .\uninstall.ps1 in a PowerShell window on your desktop. Nothing was removed."
    }
    $installDir = Join-Path $localAppData "Programs\Vaela"
    $installedExe = Join-Path $installDir "Vaela.exe"
    $settings = Join-Path $appData "Vaela"
    $elevated = Test-Elevated
    $installed = Test-Path -LiteralPath $installedExe -PathType Leaf
    if (-not $installed) { Write-Host ("Vaela is not installed in " + $installDir) }

    # 1. The installed Vaela exits, which brings back every window it hid or moved off the screen.
    #    One that has not exited 20 s after being asked is stopped (only a Vaela.exe of this session
    #    that runs from the install folder, nothing else), and the windows it recorded are brought
    #    back from the files it keeps for that. A Vaela this PowerShell cannot look into (one running
    #    as administrator) cannot be stopped from here: then nothing is removed. Nor is one stopped
    #    that runs from the install folder while Vaela.exe is missing there (it was never asked to
    #    exit, and its windows could not be brought back): then nothing is removed either. Another
    #    copy (a development build) is left alone, together with the windows it manages.
    $running = @(Get-VaelaProcess)
    $targets = @(Select-UninstallTarget $running $installDir $installed)
    if ($targets.Count -gt 0) {
        foreach ($p in $targets) { Write-Host ("Asking Vaela to exit (" + (Get-VaelaLabel $p) + ")") }
        if ($installed) { [void](Invoke-Vaela $installedExe "--exit" 15) }
        if (Wait-Exit @($targets | ForEach-Object { $_.Id }) 20000) {
            Write-Host "Vaela exited"
        } else {
            $left = @(Get-VaelaProcess)
            $blocker = Get-UninstallBlocker $left $installDir $installed $elevated
            if ($blocker -ne "") { throw ($blocker + " Nothing was removed.") }
            $stuck = @($left | Where-Object { (Get-VaelaKind $_ $installDir) -eq "installed" })
            foreach ($p in $stuck) {
                $why = Stop-InstalledVaela $p
                if ($why -ne "") {
                    throw ("Vaela (" + (Get-VaelaLabel $p) + ") did not exit within 20 s of being asked, and it could not be stopped: " + $why + ". Exit it from its icon in the notification area, then run .\uninstall.ps1 again. Nothing was removed.")
                }
                Write-Host ("Vaela did not exit within 20 s of being asked; stopped its process (" + $p.Id + ")") -ForegroundColor Yellow
            }
            if (-not (Wait-Exit @($stuck | ForEach-Object { $_.Id }) 5000)) {
                throw "Vaela is still running after being stopped. Run .\uninstall.ps1 again in a moment. Nothing was removed."
            }
        }
    }
    # Whatever runs now is another copy, or a Vaela.exe started meanwhile. The windows come back from
    # the files only while no Vaela runs: a running one owns them and their records. The files list
    # windows only when a Vaela could not bring them back itself (it was stopped, or it crashed).
    $left = @(Get-VaelaProcess)
    $again = @(Select-UninstallTarget $left $installDir $installed)
    if ($again.Count -gt 0) {
        throw ("Vaela is running again (" + (Get-VaelaLabel $again[0]) + "): it was started while this script ran, or a Vaela.exe this script ran has not finished. Exit it from its icon in the notification area or wait a moment, then run .\uninstall.ps1 again. Nothing was removed.")
    }
    if ($left.Count -gt 0) {
        foreach ($p in $left) { Write-Host ("Another Vaela is running (" + (Get-VaelaLabel $p) + "); it is left alone, together with the windows it manages.") -ForegroundColor Yellow }
    } else {
        if ($running.Count -eq 0) { Write-Host "Vaela is not running" }
        if ($installed -and (Test-RescuePending $settings)) {
            $shown = Invoke-Vaela $installedExe "--show-all-windows" 60
            if ($shown -eq "done") {
                Write-Host "Brought back the windows Vaela had left hidden or off the screen"
            } elseif (Test-RescuePending $settings) {
                # Exit code 2: it finished and brought back what it could, but kept some records for a
                # later try (a program not responding, a show or move Windows refused, or a window not
                # proven to be the one Vaela hid). 1: it could not read a rescue file (left as it was)
                # or failed otherwise. No answer in time: it did not finish.
                throw ($installedExe + " --show-all-windows did not bring back every window, and " + $settings + " still lists windows Vaela hid or moved off the screen (exit code 2 means it brought back what it could, and the rest belong to programs that are not responding, could not be shown or moved now, or could not be proven to be the windows Vaela hid; exit code 1 means it could not read one of those files, which it left as it was, or failed otherwise; no answer in time means it did not finish). Nothing was removed, so that Vaela.exe can still bring them back: run " + '"' + $installedExe + '"' + " --show-all-windows, then .\uninstall.ps1 again. (If that keeps failing, delete hidden.json and wm-parked.json in " + $settings + " to uninstall anyway; the windows they list then stay hidden or off the screen until their programs are closed.)")
            }
        }
    }

    # 2. Start at sign-in.
    if (Remove-StartupValue $RunKey) { Write-Host "Removed the start-at-sign-in entry"; $removedAny = $true }
    if (Remove-StartupValue $ApprovedKey) { Write-Host "Removed Task Manager's startup record for Vaela"; $removedAny = $true }

    # 3. The Start menu shortcut, if it is the one install.ps1 made.
    $programs = [Environment]::GetFolderPath("Programs")
    if (-not $programs) { $programs = Join-Path $appData "Microsoft\Windows\Start Menu\Programs" }
    $shortcut = Join-Path $programs "Vaela.lnk"
    if (Test-Path -LiteralPath $shortcut -PathType Leaf) {
        if (Test-ShortcutTarget $shortcut $installedExe) {
            Remove-Item -LiteralPath $shortcut -Force
            Write-Host ("Removed the Start menu shortcut " + $shortcut)
            $removedAny = $true
        } else {
            Write-Host ("Kept " + $shortcut + ": it does not start " + $installedExe) -ForegroundColor Yellow
        }
    }

    # 4. The program: the files install.ps1 put there, and the folder when nothing else is in it.
    if (Test-Path -LiteralPath $installDir -PathType Container) {
        $removedAny = $true   # even when it fails part-way, some files may be gone
        $kept = @(Remove-ProgramFiles $installDir)
        if ($kept.Count -eq 0) { Write-Host ("Removed " + $installDir) }
        else { Write-Host ("Removed Vaela's files from " + $installDir + "; kept the folder, which also holds: " + ($kept -join ", ")) -ForegroundColor Yellow }
    }

    # 5. Settings, only when asked, and not while a Vaela still uses them, while they still list
    #    windows to bring back, or while they hold the copy of a wallpaper an older build replaced.
    if (Test-Path -LiteralPath $settings -PathType Container) {
        $wallpaperCopy = Get-WallpaperCopy $settings
        $earlier = $wallpaperCopy
        if ($earlier -eq "") { $earlier = Get-NotedWallpaper $settings }
        if ($earlier -eq "*none*") { $earlier = "a plain colour" }
        if ($earlier -ne "") {
            Write-Host ("A Vaela build from before 2026-12-05 replaced the Windows wallpaper, and " + $settings + " still holds what it kept of the earlier one: " + $earlier + ". Vaela no longer puts it back: if your wallpaper is still a Vaela background, set it again in Settings > Personalization > Background.") -ForegroundColor Yellow
        }
        if (-not $RemoveSettings) {
            Write-Host ("Kept the settings in " + $settings + " (.\uninstall.ps1 -RemoveSettings removes them)")
        } else {
            $now = @(Get-VaelaProcess)
            if ($now.Count -gt 0) {
                Write-Host ("Kept the settings in " + $settings + ": a Vaela is still running (" + (($now | ForEach-Object { Get-VaelaLabel $_ }) -join "; ") + ").") -ForegroundColor Yellow
            } elseif (Test-RescuePending $settings) {
                Write-Host ("Kept the settings in " + $settings + ": hidden.json or wm-parked.json there still list windows a Vaela hid or moved off the screen, and only Vaela.exe --show-all-windows can bring them back.") -ForegroundColor Yellow
            } elseif ($wallpaperCopy -ne "") {
                Write-Host ("Kept the settings in " + $settings + ": " + $wallpaperCopy + " there may be the only copy of your earlier wallpaper. Copy it somewhere safe, then delete " + $settings + " yourself.") -ForegroundColor Yellow
            } else {
                Invoke-Retry { Remove-Item -LiteralPath $settings -Recurse -Force } ("Cannot remove " + $settings)
                Write-Host ("Removed the settings in " + $settings)
            }
        }
    }
    Write-Host "Vaela is uninstalled." -ForegroundColor Green
    exit 0
} catch {
    Write-Host ("Uninstall failed: " + (Get-ErrorText $_)) -ForegroundColor Red
    if ($removedAny) { Write-Host "Part of Vaela was removed already; run .\uninstall.ps1 again to finish." -ForegroundColor Yellow }
    exit 1
}
