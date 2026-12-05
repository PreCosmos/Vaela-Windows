# SPDX-License-Identifier: GPL-2.0-or-later
# Checks install.ps1 and uninstall.ps1 without running them.
#
#   .\tools\test-scripts.ps1     prints PASS or FAIL for each check, then "<n> passed, <m> failed";
#                                the exit code is 0 when every check passes
#
# Both scripts must parse and be plain ASCII (Windows PowerShell 5.1 reads a file without a byte
# order mark in the ANSI code page), every command they call must exist, and the helper functions
# they share must be the same in both. The decisions those helpers make are then tested on their own:
# which running Vaela counts (this session only), what holds up an install or an uninstall, the safe
# swap of a new Vaela.exe, and what the uninstaller removes. Only the scripts' functions are loaded,
# never their main part: nothing is installed or removed, no Vaela is started, no process is stopped,
# and the registry, the Start menu and the user's windows are never touched. Files are made only in a
# scratch folder under %TEMP%, which is removed at the end.
$ErrorActionPreference = "Stop"

$tools = $PSScriptRoot
if (-not $tools) { $tools = Split-Path -Parent $MyInvocation.MyCommand.Path }
$root = Split-Path -Parent $tools
$script:passed = 0
$script:failed = 0

function Assert-True($condition, [string]$what) {
    if (-not ($condition -is [bool]) -or -not $condition) { throw ("expected " + $what) }
}

function Assert-False($condition, [string]$what) {
    if (-not ($condition -is [bool]) -or $condition) { throw ("expected not " + $what) }
}

function Assert-Equal($expected, $actual, [string]$what) {
    if (-not [object]::Equals($expected, $actual)) { throw ($what + ": expected <" + $expected + "> but got <" + $actual + ">") }
}

function Assert-Like([string]$text, [string]$pattern, [string]$what) {
    if (-not ($text -like $pattern)) { throw ($what + ": <" + $text + "> does not match <" + $pattern + ">") }
}

# Runs one check; a check fails by throwing.
function Invoke-Check([string]$name, [scriptblock]$body) {
    try {
        $null = & $body
        Write-Host ("PASS " + $name)
        $script:passed++
    } catch {
        Write-Host ("FAIL " + $name + ": " + $_.Exception.Message) -ForegroundColor Red
        $script:failed++
    }
}

# The error message a call ends with, or $null when it does not fail.
function Get-Failure([scriptblock]$call) {
    try { $null = & $call 6>$null; return $null }
    catch {
        $e = $_.Exception
        while ($null -ne $e.InnerException) { $e = $e.InnerException }
        return $e.Message
    }
}

function Read-Script([string]$path) {
    $tokens = $null
    $errors = $null
    $ast = [System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$tokens, [ref]$errors)
    return New-Object PSObject -Property @{ Path = $path; Name = (Split-Path -Leaf $path); Ast = $ast; Errors = @($errors); Bytes = [IO.File]::ReadAllBytes($path) }
}

# The script's own top-level functions, as one piece of text to dot-source (never its main part).
function Get-FunctionText($script) {
    $defs = @($script.Ast.EndBlock.Statements | Where-Object { $_ -is [System.Management.Automation.Language.FunctionDefinitionAst] })
    return (($defs | ForEach-Object { $_.Extent.Text }) -join "`r`n`r`n")
}

# Name -> text of the script's top-level functions.
function Get-Functions($script) {
    $map = @{}
    foreach ($f in @($script.Ast.EndBlock.Statements | Where-Object { $_ -is [System.Management.Automation.Language.FunctionDefinitionAst] })) {
        $map[$f.Name] = $f.Extent.Text.Replace("`r`n", "`n")
    }
    return $map
}

# The part between the "Shared by install.ps1 and uninstall.ps1" line and the next "# ---- " line.
function Get-SharedRegion($script) {
    $text = [Text.Encoding]::ASCII.GetString($script.Bytes).Replace("`r`n", "`n")
    $start = $text.IndexOf("# ---- Shared by install.ps1 and uninstall.ps1")
    if ($start -lt 0) { return "" }
    $end = $text.IndexOf("`n# ---- ", $start + 10)
    if ($end -lt 0) { return "" }
    return $text.Substring($start, $end - $start)
}

function Get-Commands($script, [string]$name) {
    return @($script.Ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -eq $name }, $true))
}

function Get-EnclosingFunction($node) {
    $n = $node.Parent
    while ($null -ne $n -and -not ($n -is [System.Management.Automation.Language.FunctionDefinitionAst])) { $n = $n.Parent }
    if ($null -eq $n) { return "" }
    return $n.Name
}

# The nearest if statement around a node, or $null.
function Get-EnclosingIf($node) {
    $n = $node.Parent
    while ($null -ne $n -and -not ($n -is [System.Management.Automation.Language.IfStatementAst])) { $n = $n.Parent }
    return $n
}

# Whether a node lies inside another, by their places in the script.
function Test-Within($node, $outer) {
    return ($null -ne $node -and $null -ne $outer -and $outer.Extent.StartOffset -le $node.Extent.StartOffset -and $node.Extent.EndOffset -le $outer.Extent.EndOffset)
}

function New-TestFolder([string]$name) {
    $dir = Join-Path $scratch $name
    [void][IO.Directory]::CreateDirectory($dir)
    return $dir
}

function Write-TestFile([string]$path, [string]$text) { [IO.File]::WriteAllText($path, $text) }
function Read-TestFile([string]$path) { return [IO.File]::ReadAllText($path) }

$install = Read-Script (Join-Path $root "install.ps1")
$uninstall = Read-Script (Join-Path $root "uninstall.ps1")
$scratch = Join-Path ([IO.Path]::GetTempPath()) ("vaela-script-tests-" + [Guid]::NewGuid().ToString("N"))
[void][IO.Directory]::CreateDirectory($scratch)
try {
    # ---- Both scripts as text ----
    foreach ($s in @($install, $uninstall)) {
        Invoke-Check ($s.Name + " parses") {
            Assert-Equal 0 $s.Errors.Count ("parse errors (" + (($s.Errors | ForEach-Object { "line " + $_.Extent.StartLineNumber + ": " + $_.Message }) -join "; ") + ")")
        }
        Invoke-Check ($s.Name + " is plain ASCII") {
            Assert-Equal 0 @($s.Bytes | Where-Object { $_ -gt 127 }).Count "bytes above 127"
        }
        Invoke-Check ($s.Name + " never stops a process with Stop-Process") {
            Assert-Equal 0 (Get-Commands $s "Stop-Process").Count "Stop-Process calls"
        }
        Invoke-Check ($s.Name + " gives every Vaela.exe it runs a time limit") {
            foreach ($c in (Get-Commands $s "Invoke-Vaela")) { Assert-Equal 4 $c.CommandElements.Count ("arguments of: " + $c.Extent.Text) }
        }
    }

    Invoke-Check "the helpers shared by both scripts are the same in both" {
        $a = Get-SharedRegion $install
        $b = Get-SharedRegion $uninstall
        Assert-True ($a.Length -gt 1000) "a shared part in install.ps1"
        Assert-True ($a -ceq $b) "the same shared part in uninstall.ps1"
        $fa = Get-Functions $install
        $fb = Get-Functions $uninstall
        foreach ($name in @("Test-SamePath", "Test-InFolder", "Get-ErrorText", "Invoke-Retry", "Test-Elevated", "New-VaelaProcess",
                "Select-SessionProcess", "Get-VaelaProcess", "Get-VaelaKind", "Get-VaelaLabel", "Invoke-Vaela", "Test-VaelaRunning",
                "Wait-Exit", "Remove-StartupValue")) {
            Assert-True ($fa.ContainsKey($name) -and $fb.ContainsKey($name)) ($name + " in both scripts")
        }
        foreach ($name in $fa.Keys) {
            if ($fb.ContainsKey($name)) { Assert-True ($fa[$name] -ceq $fb[$name]) ($name + " to be the same in both scripts") }
        }
    }

    Invoke-Check "install.ps1 never ends a process and never deletes recursively" {
        Assert-Equal 0 @($install.Ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.InvokeMemberExpressionAst] -and $n.Member.Extent.Text -eq "Kill" }, $true)).Count "Kill calls"
        Assert-Equal 0 @(Get-Commands $install "Remove-Item" | Where-Object { @($_.CommandElements | Where-Object { $_ -is [System.Management.Automation.Language.CommandParameterAst] -and $_.ParameterName -like "r*" }).Count -gt 0 }).Count "recursive Remove-Item calls"
        Assert-False ($install.Ast.Extent.Text -match 'Directory\]::Delete\([^)]*\$true') "a recursive Directory.Delete"
    }

    Invoke-Check "uninstall.ps1 ends a process only in Stop-InstalledVaela, and deletes recursively only the settings" {
        $kills = @($uninstall.Ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.InvokeMemberExpressionAst] -and $n.Member.Extent.Text -eq "Kill" }, $true))
        Assert-Equal 1 $kills.Count "Kill calls"
        Assert-Equal "Stop-InstalledVaela" (Get-EnclosingFunction $kills[0]) "the function that ends a process"
        $recursive = @(Get-Commands $uninstall "Remove-Item" | Where-Object { @($_.CommandElements | Where-Object { $_ -is [System.Management.Automation.Language.CommandParameterAst] -and $_.ParameterName -like "r*" }).Count -gt 0 })
        Assert-Equal 1 $recursive.Count "recursive Remove-Item calls"
        Assert-Like $recursive[0].Extent.Text '*-LiteralPath $settings *' "the recursive Remove-Item"
        Assert-False ($uninstall.Ast.Extent.Text -match 'Directory\]::Delete\([^)]*\$true') "a recursive Directory.Delete"
    }

    Invoke-Check "uninstall.ps1 removes the settings only when asked, with no Vaela running, no window to bring back and no wallpaper copy in them" {
        $remove = @(Get-Commands $uninstall "Remove-Item" | Where-Object { @($_.CommandElements | Where-Object { $_ -is [System.Management.Automation.Language.CommandParameterAst] -and $_.ParameterName -like "r*" }).Count -gt 0 })[0]
        $checks = Get-EnclosingIf $remove
        Assert-True (Test-Within $remove $checks.ElseClause) "the removal in the branch after every check"
        Assert-Equal '$now.Count -gt 0 | Test-RescuePending $settings | $wallpaperCopy -ne ""' ((@($checks.Clauses) | ForEach-Object { $_.Item1.Extent.Text }) -join " | ") "the checks"
        $asked = Get-EnclosingIf $checks
        Assert-True (Test-Within $checks $asked.ElseClause) "the checks only with -RemoveSettings"
        Assert-Equal '-not $RemoveSettings' $asked.Clauses[0].Item1.Extent.Text "the condition"
    }

    Invoke-Check "install.ps1 refuses an out-of-date build before it asks a Vaela to exit or changes anything" {
        $calls = @(Get-Commands $install "Get-BuildBlocker")
        Assert-Equal 1 $calls.Count "Get-BuildBlocker calls"
        Assert-Equal '$stale = Get-BuildBlocker $source (Join-Path $root "src")' $calls[0].Parent.Parent.Extent.Text "the call"
        $refusal = @($install.Ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.ThrowStatementAst] -and $n.Extent.Text -eq 'throw ($stale + " Nothing was changed.")' }, $true))
        Assert-Equal 1 $refusal.Count "the refusal"
        $check = Get-EnclosingIf $refusal[0]
        Assert-Equal '$stale -ne ""' $check.Clauses[0].Item1.Extent.Text "the condition"
        Assert-True (Test-Within $calls[0] $check.Parent) "the call in the same block as the refusal"
        Assert-True ($calls[0].Extent.EndOffset -lt $check.Extent.StartOffset) "the call before the refusal"
        $steps = @($install.Ast.FindAll({ param($n)
                ($n -is [System.Management.Automation.Language.CommandAst] -and @("Get-VaelaProcess", "Invoke-Vaela", "Install-File", "Remove-StartupValue") -contains $n.GetCommandName()) -or
                ($n -is [System.Management.Automation.Language.InvokeMemberExpressionAst] -and @("CreateDirectory", "CreateSubKey", "SetValue", "CreateShortcut", "Start") -contains $n.Member.Extent.Text) }, $true) |
            Where-Object { (Get-EnclosingFunction $_) -eq "" })
        Assert-True ($steps.Count -ge 10) "the steps of the main part"
        foreach ($step in $steps) {
            Assert-True (Test-Within $step $check.Parent) ("in the same block as the refusal: " + $step.Extent.Text)
            Assert-True ($check.Extent.EndOffset -lt $step.Extent.StartOffset) ("the refusal before: " + $step.Extent.Text)
        }
    }

    Invoke-Check "uninstall.ps1 stops a Vaela only after Get-UninstallBlocker found nothing that holds the uninstall up" {
        $calls = @(Get-Commands $uninstall "Get-UninstallBlocker")
        Assert-Equal 1 $calls.Count "Get-UninstallBlocker calls"
        Assert-Equal '$blocker = Get-UninstallBlocker $left $installDir $installed $elevated' $calls[0].Parent.Parent.Extent.Text "the call"
        $refusal = @($uninstall.Ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.ThrowStatementAst] -and $n.Extent.Text -eq 'throw ($blocker + " Nothing was removed.")' }, $true))
        Assert-Equal 1 $refusal.Count "the refusal"
        $check = Get-EnclosingIf $refusal[0]
        Assert-Equal '$blocker -ne ""' $check.Clauses[0].Item1.Extent.Text "the condition"
        $stops = @(Get-Commands $uninstall "Stop-InstalledVaela")
        Assert-Equal 1 $stops.Count "Stop-InstalledVaela calls"
        foreach ($n in @($calls[0], $stops[0])) { Assert-True (Test-Within $n $check.Parent) ("in the same block as the refusal: " + $n.Extent.Text) }
        Assert-True ($calls[0].Extent.EndOffset -lt $check.Extent.StartOffset -and $check.Extent.EndOffset -lt $stops[0].Extent.StartOffset) "the check, then the refusal, then the stop"
    }

    # ---- The shared helpers (install.ps1's copy; the copies are checked to be the same above) ----
    & {
        . ([ScriptBlock]::Create((Get-FunctionText $install)))
        Set-StrictMode -Version 2.0
        $RetryDelayMs = 0
        $dir = "C:\Users\Some One\AppData\Local\Programs\Vaela"
        $exe = $dir + "\Vaela.exe"
        $dev = "C:\Users\Some One\VaelaWindows\out\Vaela.exe"

        Invoke-Check "install.ps1: every command it calls exists" {
            $names = @($install.Ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] }, $true) | ForEach-Object { $_.GetCommandName() } | Where-Object { $_ } | Sort-Object -Unique)
            $missing = @($names | Where-Object { -not (Get-Command $_ -ErrorAction SilentlyContinue) })
            Assert-Equal "" ($missing -join ", ") "unknown commands"
        }

        Invoke-Check "Test-SamePath compares full paths, ignoring case" {
            Assert-True (Test-SamePath $exe $exe.ToUpperInvariant()) "the same path in capitals"
            Assert-True (Test-SamePath ($dir + "\") $dir) "a trailing backslash ignored"
            Assert-True (Test-SamePath ($dir + "\..\Vaela\Vaela.exe") $exe) "a normalised path"
            Assert-False (Test-SamePath $exe $dev) "another file"
            Assert-False (Test-SamePath "" $exe) "an empty path"
            Assert-False (Test-SamePath "C:\bad|path" $exe) "an invalid path"
        }

        Invoke-Check "Test-InFolder: only paths inside the folder" {
            Assert-True (Test-InFolder $exe $dir) "the exe in the folder"
            Assert-True (Test-InFolder $exe ($dir + "\")) "a folder with a trailing backslash"
            Assert-True (Test-InFolder $exe.ToLowerInvariant() $dir) "lower case"
            Assert-True (Test-InFolder ($dir + "\sub\Vaela.exe") $dir) "a subfolder"
            Assert-False (Test-InFolder ($dir + "2\Vaela.exe") $dir) "a sibling folder whose name starts the same"
            Assert-False (Test-InFolder $dir $dir) "the folder itself"
            Assert-False (Test-InFolder $dev $dir) "a development build"
            Assert-False (Test-InFolder "" $dir) "an empty path"
        }

        Invoke-Check "only this session's Vaela counts (another signed-in user's is ignored)" {
            $list = @((New-VaelaProcess 1 $exe 1), (New-VaelaProcess 2 "" 2), (New-VaelaProcess 3 "" 1), (New-VaelaProcess 4 $exe 2), $null)
            Assert-Equal "1,3" ((@(Select-SessionProcess $list 1) | ForEach-Object { $_.Id }) -join ",") "session 1"
            Assert-Equal "2,4" ((@(Select-SessionProcess $list 2) | ForEach-Object { $_.Id }) -join ",") "session 2"
            Assert-Equal 0 @(Select-SessionProcess @() 1).Count "nothing running"
            Assert-Equal 0 @(Select-SessionProcess $null 1).Count "no list"
            Assert-Equal 0 (New-VaelaProcess 5 $null $null).SessionId "a missing session"
            Assert-Equal "" (New-VaelaProcess 5 $null $null).Path "a missing path"
        }

        Invoke-Check "Get-VaelaProcess lists only this session's Vaela.exe" {
            $session = [Diagnostics.Process]::GetCurrentProcess().SessionId
            foreach ($p in @(Get-VaelaProcess)) {
                Assert-Equal $session $p.SessionId ("the session of process " + $p.Id)
                Assert-True ($p.Id -gt 0) "a process ID"
            }
        }

        Invoke-Check "Get-VaelaKind: installed, unknown (path not shown: most likely administrator) or other" {
            Assert-Equal "installed" (Get-VaelaKind (New-VaelaProcess 1 $exe 1) $dir) "the installed exe"
            Assert-Equal "installed" (Get-VaelaKind (New-VaelaProcess 1 $exe.ToUpperInvariant() 1) $dir) "in capitals"
            Assert-Equal "unknown" (Get-VaelaKind (New-VaelaProcess 1 "" 1) $dir) "no path"
            Assert-Equal "other" (Get-VaelaKind (New-VaelaProcess 1 $dev 1) $dir) "a development build"
            Assert-Equal "other" (Get-VaelaKind (New-VaelaProcess 1 ($dir + "2\Vaela.exe") 1) $dir) "a sibling folder"
            Assert-Like (Get-VaelaLabel (New-VaelaProcess 7 "" 1)) "process 7;*does not say*" "the label without a path"
            Assert-Equal ($dev + ", process 8") (Get-VaelaLabel (New-VaelaProcess 8 $dev 1)) "the label with a path"
        }

        Invoke-Check "Wait-Exit only waits for Vaela processes" {
            $watch = [Diagnostics.Stopwatch]::StartNew()
            Assert-False (Test-VaelaRunning $PID) "this PowerShell taken for Vaela"
            Assert-False (Test-VaelaRunning $null) "no process ID taken for Vaela"
            Assert-True (Wait-Exit @() 5000) "nothing to wait for"
            Assert-True (Wait-Exit @($PID, $null) 5000) "a reused process ID (another program) not waited for"
            Assert-True ($watch.ElapsedMilliseconds -lt 3000) "no waiting"
        }

        Invoke-Check "Invoke-Vaela reports an exe that cannot run, without waiting" {
            Assert-Equal "failed" (Invoke-Vaela (Join-Path $scratch "missing\Vaela.exe") "--exit" 5 6>$null) "result"
        }

        Invoke-Check "Get-ErrorText gives the .NET message, not PowerShell's wrapper" {
            $text = $null
            try { [void][IO.File]::ReadAllText((Join-Path $scratch "missing.txt")) } catch { $text = Get-ErrorText $_ }
            Assert-Like $text "*missing.txt*" "the message"
            Assert-False ($text -like "*Exception calling*") "the wrapper"
            try { throw "plain" } catch { $text = Get-ErrorText $_ }
            Assert-Equal "plain" $text "a thrown string"
        }

        Invoke-Check "Invoke-Retry tries again, at most 5 times" {
            $counter = @{ n = 0 }
            Invoke-Retry { $counter.n++; if ($counter.n -lt 3) { throw "busy" } } "work"
            Assert-Equal 3 $counter.n "attempts until it worked"
            $counter.n = 0
            Assert-Equal "work: busy" (Get-Failure { Invoke-Retry { $counter.n++; throw "busy" } "work" }) "the error"
            Assert-Equal 5 $counter.n "attempts before giving up"
        }

        # ---- install.ps1 ----

        Invoke-Check "install: a Vaela running as administrator, or the installed one, holds up the install" {
            $installed = New-VaelaProcess 11 $exe 1
            $unknown = New-VaelaProcess 12 "" 1
            $other = New-VaelaProcess 13 $dev 1
            Assert-Equal "" (Get-InstallBlocker @() $dir $false) "nothing running"
            Assert-Equal "" (Get-InstallBlocker @($other) $dir $false) "a development build"
            $text = Get-InstallBlocker @($installed) $dir $false
            Assert-Like $text ("*" + $dir + "*process 11*icon in the notification area*") "the installed copy"
            $text = Get-InstallBlocker @($other, $installed, $unknown) $dir $false
            Assert-Like $text "*process 12*administrator*icon in the notification area*'Run as administrator'*" "a Vaela running as administrator comes first"
            Assert-Like (Get-InstallBlocker @($unknown) $dir $true) "*process 12*another user*" "unknown to an administrator PowerShell"
        }

        Invoke-Check "install: --exit goes through the running Vaela's own exe when known" {
            $source = "C:\Users\Some One\VaelaWindows\out\Vaela.exe"
            Assert-Equal $exe (Select-CommandExe @(New-VaelaProcess 1 $exe 1) $exe $source $true) "the installed copy runs"
            Assert-Equal $source (Select-CommandExe @(New-VaelaProcess 1 $source 1) $exe $source $true) "the new build runs"
            Assert-Equal $exe (Select-CommandExe @(New-VaelaProcess 1 "" 1) $exe $source $true) "unknown, installed"
            Assert-Equal $source (Select-CommandExe @(New-VaelaProcess 1 "" 1) $exe $source $false) "unknown, nothing installed"
            Assert-Equal $exe (Select-CommandExe @(New-VaelaProcess 1 "D:\x\Vaela.exe" 1) $exe $source $true) "another copy, installed"
        }

        Invoke-Check "install: Test-ProgramFile accepts a whole program and refuses a cut-off one" {
            $self = [Diagnostics.Process]::GetCurrentProcess().MainModule.FileName
            Assert-True (Test-ProgramFile $self) "this PowerShell's exe"
            $bytes = [IO.File]::ReadAllBytes($self)
            $cut = Join-Path (New-TestFolder "program") "cut.exe"
            [IO.File]::WriteAllBytes($cut, $bytes[0..([int]($bytes.Length / 2))])
            Assert-False (Test-ProgramFile $cut) "half of it"
            $text = Join-Path $scratch "program\text.exe"
            Write-TestFile $text ("MZ" + ("x" * 5000))
            Assert-False (Test-ProgramFile $text) "a text file"
            Assert-False (Test-ProgramFile (Join-Path $scratch "program\missing.exe")) "a missing file"
        }

        Invoke-Check "install: an out\Vaela.exe older than a *.cs or *.xaml file in src is refused; a fresh build, or no src folder, passes" {
            $d = New-TestFolder "build [1]"
            $built = Join-Path (New-TestFolder "build [1]\out") "Vaela.exe"
            $srcDir = New-TestFolder "build [1]\src"
            $cs = Join-Path (New-TestFolder "build [1]\src\Core [x]") "App.cs"
            $xaml = Join-Path (New-TestFolder "build [1]\src\Core [x]\Ui") "Styles.xaml"
            $other = Join-Path $srcDir "notes.txt"
            # 9:00 and then 10:00: as text ("5/12/2026 10:00:00" in el-GR) the later time sorts first; half a
            # second apart, times read the same as text (PowerShell's own "12/05/2026 09:00:00" too).
            $t = New-Object DateTime(2026, 12, 5, 9, 0, 0, [DateTimeKind]::Utc)
            foreach ($f in @($built, $cs, $xaml, $other)) { Write-TestFile $f "x"; [IO.File]::SetLastWriteTimeUtc($f, $t.AddMinutes(-5)) }
            [IO.File]::SetLastWriteTimeUtc($built, $t)
            Assert-Equal "" (Get-BuildBlocker $built $srcDir) "a fresh build"
            [IO.File]::SetLastWriteTimeUtc($other, $t.AddHours(1))
            Assert-Equal "" (Get-BuildBlocker $built $srcDir) "a newer file that is not source"
            [IO.File]::SetLastWriteTimeUtc($cs, $t)
            Assert-Equal "" (Get-BuildBlocker $built $srcDir) "a source file exactly as old as the build"
            [IO.File]::SetLastWriteTimeUtc($cs, $t.AddMilliseconds(500))
            Assert-Equal ("out\Vaela.exe is older than the source in src (" + $cs + " was changed after it was built). Build it again first with .\build.ps1, then run .\install.ps1 again.") (Get-BuildBlocker $built $srcDir) "a stale build"
            [IO.File]::SetLastWriteTimeUtc($xaml, $t.AddHours(1))
            Assert-True ((Get-BuildBlocker $built $srcDir).Contains("(" + $xaml + " was changed")) "the newest file named (a newer .xaml)"
            [IO.File]::SetLastWriteTimeUtc($built, $t.AddDays(1))
            Assert-Equal "" (Get-BuildBlocker $built $srcDir) "a build made again"
            Assert-Equal "" (Get-BuildBlocker $built (Join-Path $d "src-missing")) "no src folder (only the built files were copied)"
        }

        Invoke-Check "install: Test-SameFile compares length and content" {
            $d = New-TestFolder "same"
            Write-TestFile (Join-Path $d "a") "abc"
            Write-TestFile (Join-Path $d "b") "abc"
            Write-TestFile (Join-Path $d "c") "abd"
            Write-TestFile (Join-Path $d "d") "abcd"
            Assert-True (Test-SameFile (Join-Path $d "a") (Join-Path $d "b")) "equal files"
            Assert-False (Test-SameFile (Join-Path $d "a") (Join-Path $d "c")) "different content"
            Assert-False (Test-SameFile (Join-Path $d "a") (Join-Path $d "d")) "different length"
        }

        Invoke-Check "install: a first install puts the file in place" {
            $d = New-TestFolder "first"
            $from = Join-Path $d "build.exe"
            $to = Join-Path $d "Vaela.exe"
            Write-TestFile $from "version 2"
            Install-File $from $to 6>$null
            Assert-Equal "version 2" (Read-TestFile $to) "the installed file"
            Assert-False (Test-Path -LiteralPath ($to + ".new")) "a .new left behind"
            Assert-False (Test-Path -LiteralPath ($to + ".old")) "an .old left behind"
        }

        Invoke-Check "install: an update swaps the new file in and removes the old one and earlier leftovers" {
            $d = New-TestFolder "update"
            $from = Join-Path $d "build.exe"
            $to = Join-Path $d "Vaela.exe"
            $leftover = $to + ".0123456789abcdef0123456789abcdef.old"
            Write-TestFile $from "version 2"
            Write-TestFile $to "version 1"
            Write-TestFile ($to + ".old") "version 0"
            Write-TestFile $leftover "version 0"
            Install-File $from $to 6>$null
            Assert-Equal "version 2" (Read-TestFile $to) "the installed file"
            Assert-Equal "version 2" (Read-TestFile $from) "the source"
            Assert-Equal 1 @(Get-ChildItem -LiteralPath $d -Force | Where-Object { $_.Name -like "Vaela.exe*" }).Count "files left besides Vaela.exe"
        }

        Invoke-Check "install: when the swap fails, the old exe stays in place and working" {
            $d = New-TestFolder "swap-fails"
            $from = Join-Path $d "build.exe"
            $to = Join-Path $d "Vaela.exe"
            Write-TestFile $from "version 2"
            Write-TestFile $to "version 1"
            & {
                function Invoke-Replace([string]$replacement, [string]$target, [string]$backup) { throw "simulated: the file is in use" }
                Assert-Like (Get-Failure { Install-File $from $to }) "Cannot replace*simulated*" "the error"
            }
            Assert-Equal "version 1" (Read-TestFile $to) "the installed file"
            Assert-False (Test-Path -LiteralPath ($to + ".new")) "a .new left behind"
            Assert-False (Test-Path -LiteralPath ($to + ".old")) "an .old left behind"
        }

        Invoke-Check "install: when File.Replace fails half-way, the old exe is put back" {
            $d = New-TestFolder "swap-half"
            $from = Join-Path $d "build.exe"
            $to = Join-Path $d "Vaela.exe"
            Write-TestFile $from "version 2"
            Write-TestFile $to "version 1"
            & {
                # ERROR_UNABLE_TO_MOVE_REPLACEMENT_2: the old file already has the backup name.
                function Invoke-Replace([string]$replacement, [string]$target, [string]$backup) {
                    [IO.File]::Move($target, $backup)
                    throw "simulated: the replacement could not be renamed"
                }
                Assert-Like (Get-Failure { Install-File $from $to }) "Cannot replace*simulated*" "the error"
            }
            Assert-Equal "version 1" (Read-TestFile $to) "the installed file"
            Assert-False (Test-Path -LiteralPath ($to + ".new")) "a .new left behind"
            Assert-False (Test-Path -LiteralPath ($to + ".old")) "an .old left behind"
        }

        Invoke-Check "install: a failed or incomplete copy leaves the old exe alone" {
            $d = New-TestFolder "copy-fails"
            $from = Join-Path $d "build.exe"
            $to = Join-Path $d "Vaela.exe"
            Write-TestFile $to "version 1"
            Assert-Like (Get-Failure { Install-File $from $to }) "Cannot copy*" "a missing source"
            Write-TestFile $from "version 2"
            & {
                function Test-SameFile([string]$a, [string]$b) { return $false }
                Assert-Like (Get-Failure { Install-File $from $to }) "*is not complete*" "an incomplete copy"
            }
            Assert-Equal "version 1" (Read-TestFile $to) "the installed file"
            Assert-False (Test-Path -LiteralPath ($to + ".new")) "a .new left behind"
        }

        Invoke-Check "install: a previous copy still in use is left alone" {
            $d = New-TestFolder "old-in-use"
            $from = Join-Path $d "build.exe"
            $to = Join-Path $d "Vaela.exe"
            Write-TestFile $from "version 2"
            Write-TestFile $to "version 1"
            Write-TestFile ($to + ".old") "version 0"
            $held = [IO.File]::Open(($to + ".old"), [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
            try {
                Install-File $from $to 6>$null
                Assert-Equal "version 2" (Read-TestFile $to) "the installed file"
                Assert-True (Test-Path -LiteralPath ($to + ".old")) "the copy in use still there"
                Assert-Equal 2 @(Get-ChildItem -LiteralPath $d -Force | Where-Object { $_.Name -like "Vaela.exe*" }).Count "Vaela.exe and the copy in use only"
            } finally { $held.Dispose() }
        }
    }

    # ---- uninstall.ps1 ----
    & {
        . ([ScriptBlock]::Create((Get-FunctionText $uninstall)))
        Set-StrictMode -Version 2.0
        $RetryDelayMs = 0
        $dir = "C:\Users\Some One\AppData\Local\Programs\Vaela"
        $exe = $dir + "\Vaela.exe"
        $dev = "C:\Users\Some One\VaelaWindows\out\Vaela.exe"

        Invoke-Check "uninstall.ps1: every command it calls exists" {
            $names = @($uninstall.Ast.FindAll({ param($n) $n -is [System.Management.Automation.Language.CommandAst] }, $true) | ForEach-Object { $_.GetCommandName() } | Where-Object { $_ } | Sort-Object -Unique)
            $missing = @($names | Where-Object { -not (Get-Command $_ -ErrorAction SilentlyContinue) })
            Assert-Equal "" ($missing -join ", ") "unknown commands"
        }

        Invoke-Check "uninstall: asks the installed Vaela (and one it cannot look into) to exit, never another copy" {
            $list = @((New-VaelaProcess 1 $exe 1), (New-VaelaProcess 2 "" 1), (New-VaelaProcess 3 $dev 1), $null)
            Assert-Equal "1,2" ((@(Select-UninstallTarget $list $dir $true) | ForEach-Object { $_.Id }) -join ",") "Vaela installed"
            Assert-Equal "1" ((@(Select-UninstallTarget $list $dir $false) | ForEach-Object { $_.Id }) -join ",") "Vaela not installed"
            Assert-Equal 0 @(Select-UninstallTarget @() $dir $true).Count "nothing running"
        }

        Invoke-Check "uninstall: a Vaela running as administrator stops the uninstall before anything is removed" {
            $unknown = New-VaelaProcess 2 "" 1
            Assert-Like (Get-UninstallBlocker @($unknown) $dir $true $false) "*process 2*administrator*icon in the notification area*'Run as administrator'*" "not elevated"
            Assert-Like (Get-UninstallBlocker @($unknown) $dir $true $true) "*process 2*another user*" "elevated"
            Assert-Equal "" (Get-UninstallBlocker @($unknown) $dir $false $false) "Vaela not installed"
            Assert-Equal "" (Get-UninstallBlocker @((New-VaelaProcess 1 $exe 1), (New-VaelaProcess 3 $dev 1)) $dir $true $false) "the installed copy is stopped instead"
        }

        Invoke-Check "uninstall: a Vaela running from the install folder while Vaela.exe is missing there is never stopped" {
            $old = New-VaelaProcess 4 ($dir + "\Vaela.exe.old") 1
            $text = Get-UninstallBlocker @($old) $dir $false $false
            Assert-Like $text ("Vaela is still running (" + $dir + "\Vaela.exe.old, process 4), but there is no Vaela.exe in " + $dir + ",*icon in the notification area*") "Vaela.exe missing"
            Assert-Equal $text (Get-UninstallBlocker @((New-VaelaProcess 3 $dev 1), (New-VaelaProcess 2 "" 1), $null, $old) $dir $false $true) "among other copies, elevated"
            Assert-Equal "" (Get-UninstallBlocker @($old) $dir $true $false) "Vaela.exe there: the installed copy is stopped instead"
            Assert-Equal "" (Get-UninstallBlocker @((New-VaelaProcess 3 $dev 1), (New-VaelaProcess 2 "" 1)) $dir $false $false) "no Vaela from the install folder"
            Assert-Equal "" (Get-UninstallBlocker @() $dir $false $false) "nothing running"
        }

        Invoke-Check "uninstall: Stop-InstalledVaela never ends a process that is not Vaela" {
            Assert-Equal "" (Stop-InstalledVaela (New-VaelaProcess $PID $exe 1)) "this PowerShell (not Vaela) is left alone"
            Assert-Equal "" (Stop-InstalledVaela (New-VaelaProcess 2147483600 $exe 1)) "a process that has exited"
        }

        Invoke-Check "uninstall: hidden.json and wm-parked.json are pending while they list windows" {
            Assert-False (Test-RescuePending (New-TestFolder "data-none")) "no files"
            $d = New-TestFolder "data-cleared"
            Write-TestFile (Join-Path $d "hidden.json") "[]"
            Assert-False (Test-RescuePending $d) "an empty list"
            $d = New-TestFolder "data-blank"
            Write-TestFile (Join-Path $d "hidden.json") "  "
            Write-TestFile (Join-Path $d "wm-parked.json") "null"
            Assert-False (Test-RescuePending $d) "blank and null"
            $d = New-TestFolder "data-hidden"
            Write-TestFile (Join-Path $d "hidden.json") '[{"Hwnd":1234,"Pid":5,"Class":"Notepad","Title":"x","Boot":"2026-12-05T01:00"}]'
            Assert-True (Test-RescuePending $d) "a hidden window"
            $d = New-TestFolder "data-parked"
            Write-TestFile (Join-Path $d "wm-parked.json") '[{"Hwnd":1234,"Pid":5,"Class":"Notepad","X":0,"Y":0,"W":800,"H":600}]'
            Assert-True (Test-RescuePending $d) "a parked window"
        }

        Invoke-Check "uninstall: finds what a build from before 2026-12-05 kept of the wallpaper it replaced" {
            $d = New-TestFolder "wallpaper"
            Assert-Equal "" (Get-WallpaperCopy $d) "a copy in an empty folder"
            Assert-Equal "" (Get-NotedWallpaper $d) "a note without vaela.json"
            Assert-Equal "" (Get-WallpaperCopy (Join-Path $scratch "wallpaper-missing")) "a copy in a missing folder"
            Write-TestFile (Join-Path $d "vaela.json") "{`r`n  `"Version`": 1,`r`n  `"SavedWallpaper`": `"`"`r`n}"
            Assert-Equal "" (Get-NotedWallpaper $d) "an empty SavedWallpaper (every build since 2026-12-05)"
            Write-TestFile (Join-Path $d "vaela.json") '{ "Version": 1 }'
            Assert-Equal "" (Get-NotedWallpaper $d) "no SavedWallpaper"
            Write-TestFile (Join-Path $d "vaela.json") "{ not json"
            Assert-Equal "" (Get-NotedWallpaper $d) "an unreadable vaela.json"
            Write-TestFile (Join-Path $d "vaela.json") '{ "Version": 1, "SavedWallpaper": "C:\\Users\\Some One\\Pictures\\Beach [1].jpg" }'
            Assert-Equal "C:\Users\Some One\Pictures\Beach [1].jpg" (Get-NotedWallpaper $d) "a noted wallpaper"
            Write-TestFile (Join-Path $d "vaela.json") '{ "SavedWallpaper": "*none*" }'
            Assert-Equal "*none*" (Get-NotedWallpaper $d) "a plain colour"
            Assert-Equal "" (Get-WallpaperCopy $d) "a note taken for a copy"
            [void][IO.Directory]::CreateDirectory((Join-Path $d "saved-wallpaper-folder"))
            Assert-Equal "" (Get-WallpaperCopy $d) "a folder taken for a copy"
            Write-TestFile (Join-Path $d "saved-wallpaper.png") "x"
            Assert-Equal (Join-Path $d "saved-wallpaper.png") (Get-WallpaperCopy $d) "the copy of a wallpaper Windows managed"
        }

        Invoke-Check "uninstall: only Vaela's own Start menu shortcut counts" {
            $d = New-TestFolder "shortcut"
            $target = Join-Path $d "Vaela.exe"
            Write-TestFile $target "x"
            $lnk = Join-Path $d "Vaela.lnk"
            $shell = New-Object -ComObject WScript.Shell
            try {
                $link = $shell.CreateShortcut($lnk)
                $link.TargetPath = $target
                $link.Save()
            } finally { [void][Runtime.InteropServices.Marshal]::ReleaseComObject($shell) }
            Assert-True (Test-ShortcutTarget $lnk $target) "the shortcut to Vaela.exe"
            Assert-False (Test-ShortcutTarget $lnk (Join-Path $d "Other.exe")) "a shortcut to another program"
            $broken = Join-Path $d "Broken.lnk"
            Write-TestFile $broken "not a shortcut"
            Assert-False (Test-ShortcutTarget $broken $target) "a file that is not a shortcut"
        }

        Invoke-Check "uninstall: Test-InstallerFile knows exactly the files install.ps1 makes" {
            foreach ($name in @("Vaela.exe", "Vaela.pdb", "vaela.EXE", "Vaela.exe.new", "Vaela.pdb.new", "Vaela.exe.old", "Vaela.pdb.old",
                    "Vaela.exe.0123456789abcdef0123456789abcdef.old", "Vaela.exe.0123456789ABCDEF0123456789ABCDEF.old")) {
                Assert-True (Test-InstallerFile $name) $name
            }
            foreach ($name in @("Vaela.exe.config", "notes.txt", "Vaela.dll", "MyVaela.exe", "Vaela.exe.0123.old", "Vaela.exe.new.old",
                    "Vaela.exe.old.txt", "Vaela.exe ", "Vaela.lnk")) {
                Assert-False (Test-InstallerFile $name) $name
            }
        }

        Invoke-Check "uninstall: removes install.ps1's files and then the empty folder" {
            $d = New-TestFolder "programs-ours\Vaela"
            foreach ($name in @("Vaela.exe", "Vaela.pdb", "Vaela.exe.old", "Vaela.pdb.new", "Vaela.exe.0123456789abcdef0123456789abcdef.old")) { Write-TestFile (Join-Path $d $name) "x" }
            Assert-Equal 0 @(Remove-ProgramFiles $d).Count "entries kept"
            Assert-False (Test-Path -LiteralPath $d) "the folder still there"
        }

        Invoke-Check "uninstall: keeps every other file and the folder with them" {
            $d = New-TestFolder "programs-mixed\Vaela"
            Write-TestFile (Join-Path $d "Vaela.exe") "x"
            Write-TestFile (Join-Path $d "notes.txt") "the user's"
            [void][IO.Directory]::CreateDirectory((Join-Path $d "sub"))
            Write-TestFile (Join-Path $d "sub\Vaela.exe") "not install.ps1's"
            Assert-Equal "notes.txt,sub" ((@(Remove-ProgramFiles $d) | Sort-Object) -join ",") "entries kept"
            Assert-False (Test-Path -LiteralPath (Join-Path $d "Vaela.exe")) "Vaela.exe still there"
            Assert-Equal "the user's" (Read-TestFile (Join-Path $d "notes.txt")) "the user's file"
            Assert-True (Test-Path -LiteralPath (Join-Path $d "sub\Vaela.exe")) "the file in the subfolder kept"
            Assert-Equal 0 @(Remove-ProgramFiles (Join-Path $scratch "programs-missing\Vaela")).Count "a missing folder"
        }

        Invoke-Check "uninstall: a program file in use stops the removal with a clear error" {
            $d = New-TestFolder "programs-in-use\Vaela"
            Write-TestFile (Join-Path $d "Vaela.exe") "x"
            $held = [IO.File]::Open((Join-Path $d "Vaela.exe"), [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
            try {
                Assert-Like (Get-Failure { Remove-ProgramFiles $d }) ("Cannot remove " + (Join-Path $d "Vaela.exe") + ":*") "the error"
                Assert-True (Test-Path -LiteralPath (Join-Path $d "Vaela.exe")) "Vaela.exe still there"
            } finally { $held.Dispose() }
        }
    }
} finally {
    try { [IO.Directory]::Delete($scratch, $true) } catch { Write-Host ("Could not remove " + $scratch + ": " + $_.Exception.Message) -ForegroundColor Yellow }
}

Write-Host ([string]$script:passed + " passed, " + $script:failed + " failed")
if ($script:failed -gt 0) { exit 1 }
exit 0
