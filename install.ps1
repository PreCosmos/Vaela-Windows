# SPDX-License-Identifier: GPL-2.0-or-later
# Installs Vaela for Windows for the current user (no administrator rights needed).
#
#   .\install.ps1              copy out\Vaela.exe to %LOCALAPPDATA%\Programs\Vaela, start Vaela at
#                              sign-in, add a Start menu shortcut, and start it
#   .\install.ps1 -NoStart     do not start Vaela now
#   .\install.ps1 -NoStartup   do not start Vaela at sign-in (an existing entry is removed)
#
# Build first with .\build.ps1 (an out\Vaela.exe older than the source in src is refused, and
# nothing is changed). Running this again updates the installed copy: the running Vaela is
# asked to exit, then the new Vaela.exe is copied next to the old one and swapped in only once it is
# complete, so a failed update leaves the old one working. Only the Vaela of this Windows session
# counts; one running as administrator has to be exited from its icon first. Settings stay in
# %APPDATA%\Vaela. .\uninstall.ps1 removes Vaela again. If PowerShell refuses to run scripts:
#   powershell -ExecutionPolicy Bypass -File .\install.ps1
# tools\test-scripts.ps1 checks this script without running it.
param(
    [switch]$NoStart,
    [switch]$NoStartup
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

# ---- install.ps1 only ----

# Task Manager's Startup tab keeps 12 bytes per entry; an odd first byte means disabled.
function Test-StartupDisabled {
    $k = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey($ApprovedKey, $false)
    if ($null -eq $k) { return $false }
    try {
        $v = $k.GetValue($ValueName)
        return ($v -is [byte[]]) -and $v.Length -gt 0 -and (($v[0] -band 1) -ne 0)
    } finally { $k.Close() }
}

# Whether a file is a whole Windows program: an "MZ" header, a "PE" header, and the data of every
# section inside the file (a build or a copy that stopped half-way leaves a shorter file).
function Test-ProgramFile([string]$path) {
    try { $bytes = [IO.File]::ReadAllBytes($path) } catch { return $false }
    if ($bytes.Length -lt 64 -or $bytes[0] -ne 0x4D -or $bytes[1] -ne 0x5A) { return $false }
    $pe = [BitConverter]::ToInt32($bytes, 0x3C)
    if ($pe -lt 0 -or $pe + 24 -gt $bytes.Length) { return $false }
    if ($bytes[$pe] -ne 0x50 -or $bytes[$pe + 1] -ne 0x45 -or $bytes[$pe + 2] -ne 0 -or $bytes[$pe + 3] -ne 0) { return $false }
    $sections = [int][BitConverter]::ToUInt16($bytes, $pe + 6)
    $table = $pe + 24 + [int][BitConverter]::ToUInt16($bytes, $pe + 20)
    if ($sections -lt 1 -or $table + 40 * $sections -gt $bytes.Length) { return $false }
    for ($i = 0; $i -lt $sections; $i++) {
        $s = $table + 40 * $i
        $end = [long][BitConverter]::ToUInt32($bytes, $s + 20) + [long][BitConverter]::ToUInt32($bytes, $s + 16)
        if ($end -gt $bytes.Length) { return $false }
    }
    return $true
}

# Why out\Vaela.exe ($exe) is not to be installed, or "" when it can be: a *.cs or *.xaml file in src
# ($srcDir, next to this script) changed after it was built, so it is an older build than the source.
# Without a src folder (only the built files were copied) there is nothing to compare it with. The
# times are compared as DateTime values in UTC, never as text.
function Get-BuildBlocker([string]$exe, [string]$srcDir) {
    if (-not $srcDir -or -not (Test-Path -LiteralPath $srcDir -PathType Container)) { return "" }
    $builtAt = [IO.File]::GetLastWriteTimeUtc($exe)
    $newest = $null
    foreach ($f in @(Get-ChildItem -LiteralPath $srcDir -Recurse -File)) {
        if ($f.Extension -ne ".cs" -and $f.Extension -ne ".xaml") { continue }
        if ($f.LastWriteTimeUtc -gt $builtAt -and ($null -eq $newest -or $f.LastWriteTimeUtc -gt $newest.LastWriteTimeUtc)) { $newest = $f }
    }
    if ($null -eq $newest) { return "" }
    return ("out\Vaela.exe is older than the source in src (" + $newest.FullName + " was changed after it was built). Build it again first with .\build.ps1, then run .\install.ps1 again.")
}

# The Vaela.exe a command for the running Vaela goes through: that Vaela's own exe when it is the
# installed copy or the one about to be installed (the same build speaks the same language),
# otherwise the installed copy, otherwise the new one. Never some other program called Vaela.exe.
function Select-CommandExe($running, [string]$installedExe, [string]$source, [bool]$installedExists) {
    foreach ($p in @($running)) {
        if ($null -eq $p) { continue }
        if (Test-SamePath $p.Path $installedExe) { return $installedExe }
        if (Test-SamePath $p.Path $source) { return $source }
    }
    if ($installedExists) { return $installedExe }
    return $source
}

# Why the installation cannot go on while these Vaela processes still run after being asked to
# exit, or "" when it can. A Vaela running from the install folder holds the files about to be
# replaced. One whose path Windows does not show this PowerShell may be that very copy, and this
# PowerShell can tell neither that nor stop it.
function Get-InstallBlocker($running, [string]$installDir, [bool]$elevated) {
    foreach ($p in @($running)) {
        if ($null -ne $p -and (Get-VaelaKind $p $installDir) -eq "unknown") {
            if ($elevated) {
                return ("Vaela is still running (process " + $p.Id + "): it did not exit when asked, and Windows does not tell this PowerShell where it runs from (perhaps it runs as another user), so it may be the copy about to be replaced. Exit it from its icon in the notification area, then run .\install.ps1 again.")
            }
            return ("Vaela is still running (process " + $p.Id + "), most likely as administrator: it did not exit when asked, and Windows does not tell this PowerShell where it runs from, so it may be the copy about to be replaced. Exit it from its icon in the notification area and run .\install.ps1 again, or run .\install.ps1 from a PowerShell opened with 'Run as administrator'.")
        }
    }
    foreach ($p in @($running)) {
        if ($null -ne $p -and (Get-VaelaKind $p $installDir) -eq "installed") {
            return ("Vaela is still running from " + $installDir + " (process " + $p.Id + "): it did not exit within 20 s of being asked. Exit it from its icon in the notification area, or wait until it has closed; if it does not respond, end Vaela.exe in Task Manager (Vaela brings back the windows it hid when it next starts). Then run .\install.ps1 again.")
        }
    }
    return ""
}

# Whether two files have the same length and the same content.
function Test-SameFile([string]$a, [string]$b) {
    if ((Get-Item -LiteralPath $a -Force).Length -ne (Get-Item -LiteralPath $b -Force).Length) { return $false }
    return (Get-FileHash -LiteralPath $a -Algorithm SHA256).Hash -eq (Get-FileHash -LiteralPath $b -Algorithm SHA256).Hash
}

# File.Replace on its own, so that tools\test-scripts.ps1 can stand in for it.
function Invoke-Replace([string]$replacement, [string]$target, [string]$backup) {
    [IO.File]::Replace($replacement, $target, $backup)
}

# Removes a previous copy kept during an update; one still in use stays until a later update or
# .\uninstall.ps1 removes it.
function Remove-Leftover([string]$path) {
    if (-not (Test-Path -LiteralPath $path)) { return }
    try { Remove-Item -LiteralPath $path -Force }
    catch { Write-Host ("  Could not remove " + $path + " (" + (Get-ErrorText $_) + "); a later update or .\uninstall.ps1 removes it") -ForegroundColor Yellow }
}

# Puts a copy of $from at $to without ever leaving a half-written $to. The copy is written next to
# it as "<name>.new" and checked against $from; only then File.Replace swaps it in, keeping the
# previous file as "<name>.old" until the swap is complete. If anything fails, $to is still the
# previous file (on a first install: still absent), and the error says why.
function Install-File([string]$from, [string]$to) {
    $new = $to + ".new"
    $old = $to + ".old"
    $pattern = '^' + [regex]::Escape([IO.Path]::GetFileName($to)) + '\.[0-9a-fA-F]{32}\.old$'
    try {
        # Previous copies that earlier updates had to keep under a unique name (they were in use).
        foreach ($f in @(Get-ChildItem -LiteralPath ([IO.Path]::GetDirectoryName($to)) -Force -ErrorAction SilentlyContinue |
                Where-Object { -not $_.PSIsContainer -and $_.Name -match $pattern })) { Remove-Leftover $f.FullName }
        Invoke-Retry { [IO.File]::Copy($from, $new, $true) } ("Cannot copy " + $from + " to " + $new)
        if (-not (Test-SameFile $from $new)) { throw ("The copy of " + $from + " in " + $new + " is not complete (is the disk full?)") }
        # A previous copy an earlier update could not remove (still in use?) is left alone under its
        # name, and this one is kept under a unique name instead.
        if (Test-Path -LiteralPath $old) {
            try { Remove-Item -LiteralPath $old -Force } catch { $old = $to + "." + [Guid]::NewGuid().ToString("N") + ".old" }
        }
        for ($attempt = 1; ; $attempt++) {
            try {
                if (Test-Path -LiteralPath $to -PathType Leaf) { Invoke-Replace $new $to $old }
                else { [IO.File]::Move($new, $to) }
                break
            } catch {
                $err = Get-ErrorText $_
                # In one of its failures File.Replace has already renamed the previous file to the
                # backup name: put it back before anything else.
                if (-not (Test-Path -LiteralPath $to) -and (Test-Path -LiteralPath $old)) {
                    try { [IO.File]::Move($old, $to) }
                    catch { throw ("Cannot replace " + $to + " (" + $err + "), and the previous file could not be put back: it is " + $old + ". Rename it to " + [IO.Path]::GetFileName($to) + ".") }
                }
                if ($attempt -ge 5) { throw ("Cannot replace " + $to + " (is Vaela still running? Exit it from its icon in the notification area): " + $err) }
                Start-Sleep -Milliseconds ([int]$RetryDelayMs)
            }
        }
        Remove-Leftover $old
    } finally {
        if (Test-Path -LiteralPath $new) { try { Remove-Item -LiteralPath $new -Force } catch { } }
    }
}

$vaelaExited = $false
$copied = $false
try {
    $root = $PSScriptRoot
    if (-not $root) { $root = Split-Path -Parent $MyInvocation.MyCommand.Path }
    $source = Join-Path $root "out\Vaela.exe"
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {
        Write-Host "There is no out\Vaela.exe to install. Build Vaela first:  .\build.ps1" -ForegroundColor Red
        exit 1
    }
    if (-not (Test-ProgramFile $source)) { throw ($source + " is not a complete program (did the build stop half-way?). Build Vaela again:  .\build.ps1") }
    $stale = Get-BuildBlocker $source (Join-Path $root "src")
    if ($stale -ne "") { throw ($stale + " Nothing was changed.") }
    $localAppData = [Environment]::GetFolderPath("LocalApplicationData")
    if (-not $localAppData -or -not [IO.Path]::IsPathRooted($localAppData)) { throw "Windows does not say where this user's local application data folder is." }
    if ([Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0) {
        throw "This PowerShell does not run on a Windows desktop (it runs in session 0, as over SSH or remoting), so it cannot see the Vaela on your desktop. Run .\install.ps1 in a PowerShell window on your desktop."
    }
    $installDir = Join-Path $localAppData "Programs\Vaela"
    $installedExe = Join-Path $installDir "Vaela.exe"
    $elevated = Test-Elevated
    if ($elevated) { Write-Host ("This PowerShell runs as administrator; Vaela is installed for " + $env:USERNAME + ".") -ForegroundColor Yellow }
    $willStart = -not $NoStart -and -not $elevated

    # 1. A running Vaela exits first: its files are about to be replaced, and only one Vaela runs at a
    #    time, so another copy (a development build) would keep the installed one from starting; that
    #    one is left alone when Vaela is not started now. Only this session's Vaela counts. Nothing is
    #    changed while the installed copy, or a Vaela this PowerShell cannot look into (one running as
    #    administrator), still runs 20 s after being asked to exit; neither is ever stopped by force.
    $running = @(Get-VaelaProcess)
    $mustExit = @($running | Where-Object { (Get-VaelaKind $_ $installDir) -ne "other" })
    $others = @($running | Where-Object { (Get-VaelaKind $_ $installDir) -eq "other" })
    if ($mustExit.Count -gt 0 -or ($others.Count -gt 0 -and $willStart)) {
        foreach ($p in $running) { Write-Host ("Asking the running Vaela to exit (" + (Get-VaelaLabel $p) + ")") }
        $via = Select-CommandExe $running $installedExe $source (Test-Path -LiteralPath $installedExe -PathType Leaf)
        [void](Invoke-Vaela $via "--exit" 15)
        $ids = @($running | ForEach-Object { $_.Id })
        if (Wait-Exit $ids 20000) { Write-Host "Vaela exited" }
        $left = @(Get-VaelaProcess)
        if (@($left | Where-Object { $ids -contains $_.Id }).Count -lt $running.Count) { $vaelaExited = $true }
        $blocker = Get-InstallBlocker $left $installDir $elevated
        if ($blocker -ne "") { throw ($blocker + " Nothing was changed.") }
        foreach ($p in $left) {
            Write-Host ("Another Vaela is still running (" + (Get-VaelaLabel $p) + "); the installed copy cannot start until it exits.") -ForegroundColor Yellow
            $willStart = $false
        }
    } elseif ($running.Count -eq 0) {
        Write-Host "Vaela is not running"
    } else {
        foreach ($p in $others) { Write-Host ("Another Vaela is running (" + (Get-VaelaLabel $p) + "); it is left alone.") }
    }

    # 2. The program. Each file is copied next to the installed one and checked before it replaces
    #    it, so a failed update leaves the previous Vaela.exe in place and working.
    [void][IO.Directory]::CreateDirectory($installDir)
    Install-File $source $installedExe
    $copied = $true
    $pdb = Join-Path $root "out\Vaela.pdb"
    $installedPdb = Join-Path $installDir "Vaela.pdb"
    # The symbols only make the log's error reports more precise: no reason to stop over them.
    try {
        if (Test-Path -LiteralPath $pdb -PathType Leaf) {
            Install-File $pdb $installedPdb
            Write-Host ("Copied Vaela.exe and Vaela.pdb to " + $installDir)
        } else {
            if (Test-Path -LiteralPath $installedPdb) { Remove-Item -LiteralPath $installedPdb -Force }
            Write-Host ("Copied Vaela.exe to " + $installDir)
        }
    } catch {
        Write-Host ("Copied Vaela.exe to " + $installDir + ", but not Vaela.pdb: " + (Get-ErrorText $_)) -ForegroundColor Yellow
    }

    # 3. Start at sign-in: HKCU\...\Run "Vaela" = "<installed exe>", the value Vaela keeps in step
    #    with its "Start at sign-in" setting.
    $command = '"' + $installedExe + '"'
    if ($NoStartup) {
        if (Remove-StartupValue $RunKey) { Write-Host "Removed the start-at-sign-in entry (-NoStartup)" }
        else { Write-Host "Vaela does not start at sign-in (-NoStartup)" }
        [void](Remove-StartupValue $ApprovedKey)
    } else {
        $k = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey($RunKey)
        try { $k.SetValue($ValueName, $command, [Microsoft.Win32.RegistryValueKind]::String) } finally { $k.Close() }
        if (Test-StartupDisabled) {
            [void](Remove-StartupValue $ApprovedKey)
            Write-Host "Re-enabled the startup entry that Task Manager had disabled"
        }
        Write-Host ("Vaela starts at sign-in: HKCU\" + $RunKey + " " + $ValueName + " = " + $command)
    }

    # 4. Start menu shortcut.
    $appData = [Environment]::GetFolderPath("ApplicationData")
    $programs = [Environment]::GetFolderPath("Programs")
    if (-not $programs -and $appData) { $programs = Join-Path $appData "Microsoft\Windows\Start Menu\Programs" }
    if (-not $programs) { throw "Windows does not say where this user's Start menu is." }
    [void][IO.Directory]::CreateDirectory($programs)
    $shortcut = Join-Path $programs "Vaela.lnk"
    $shell = New-Object -ComObject WScript.Shell
    try {
        $link = $shell.CreateShortcut($shortcut)
        $link.TargetPath = $installedExe
        $link.WorkingDirectory = $installDir
        $link.IconLocation = $installedExe + ",0"
        $link.Description = "Vaela for Windows"
        $link.Save()
    } finally { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($shell) }
    Write-Host ("Start menu shortcut: " + $shortcut)

    # 5. Start it, through the shell as the Start menu does (so it holds none of this PowerShell's
    #    handles), unless a Vaela runs: the new one would only open that one's Settings.
    if ($NoStart) {
        Write-Host "Vaela was not started (-NoStart); start it from the Start menu."
    } elseif ($elevated) {
        Write-Host "Vaela was not started from an administrator PowerShell (programs it starts would run as administrator too); start it from the Start menu." -ForegroundColor Yellow
    } elseif (-not $willStart) {
        Write-Host "Vaela was not started because another Vaela is running; exit that one, then start Vaela from the Start menu." -ForegroundColor Yellow
    } else {
        $now = @(Get-VaelaProcess)
        if ($now.Count -gt 0) {
            Write-Host ("Vaela was not started because a Vaela is running (" + (Get-VaelaLabel $now[0]) + "); exit it, then start Vaela from the Start menu.") -ForegroundColor Yellow
        } else {
            try {
                $start = New-Object Diagnostics.ProcessStartInfo
                $start.FileName = $installedExe
                $start.WorkingDirectory = $installDir
                $start.UseShellExecute = $true
                $started = [Diagnostics.Process]::Start($start)
                if ($null -ne $started) { $started.Dispose() }
                Write-Host "Started Vaela; its icon is in the notification area."
            } catch {
                Write-Host ("Vaela could not be started (" + (Get-ErrorText $_) + "); start it from the Start menu.") -ForegroundColor Yellow
            }
        }
    }
    Write-Host ("Vaela is installed. Settings are kept in " + [IO.Path]::Combine($appData, "Vaela") + "; .\uninstall.ps1 removes Vaela.") -ForegroundColor Green
    exit 0
} catch {
    Write-Host ("Installation failed: " + (Get-ErrorText $_)) -ForegroundColor Red
    if ($copied) { Write-Host ("The new Vaela.exe is already in " + $installDir + "; run .\install.ps1 again to finish the installation.") -ForegroundColor Yellow }
    if ($vaelaExited) { Write-Host "The Vaela that was running has exited and is not running now." -ForegroundColor Yellow }
    exit 1
}
