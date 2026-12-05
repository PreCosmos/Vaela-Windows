# SPDX-License-Identifier: GPL-2.0-or-later
# Vaela for Windows build script. Uses the C# 5 compiler that ships with Windows (.NET Framework 4.8).
#   .\build.ps1                 full build -> out\Vaela.exe
#   .\build.ps1 -Module Input   compile Core + src\Input only (isolation check) -> out\check\Input\Vaela-Input.exe
#                               (add -Test / -Render to run that exe's self-tests / previews;
#                                add -Tag x to build into out\check\Input-x instead, for parallel checks)
#   .\build.ps1 -Test           full build, then run the self-tests (Vaela.exe --selftest)
#   .\build.ps1 -Render         full build, then render UI previews to out\previews (Vaela.exe --render)
#   .\build.ps1 -OutputDir out\x  full build into out\x\Vaela.exe instead (for example while out\Vaela.exe is running)
param(
    [string]$Module = "",
    [string]$CoreDir = "",
    [switch]$Test,
    [switch]$Render,
    [string]$RenderFilter = "",
    [string]$Tag = "",         # module checks only: build into out\check\<Module>-<Tag> so parallel checks never share an exe
    [string]$OutputDir = ""    # full builds only: output folder instead of out (relative to this script's folder, or rooted)
)
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
if (-not $root -and $MyInvocation.MyCommand.Path) { $root = Split-Path -Parent $MyInvocation.MyCommand.Path }
if (-not $root) { $root = (Get-Location).Path }
$fw = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$csc = Join-Path $fw "csc.exe"
$refs = @(
    "System.dll", "System.Core.dll", "System.Xml.dll", "System.Xaml.dll", "System.Drawing.dll",
    "System.Windows.Forms.dll", "System.Web.Extensions.dll", "Microsoft.CSharp.dll",
    "WPF\PresentationCore.dll", "WPF\PresentationFramework.dll", "WPF\WindowsBase.dll",
    "WPF\WindowsFormsIntegration.dll", "WPF\UIAutomationTypes.dll", "WPF\UIAutomationProvider.dll"
) | ForEach-Object { "/r:" + (Join-Path $fw $_) }

# Module checks compile against a frozen copy of Core (out\core-snapshot\Core, styles included) when
# one exists, so a concurrent edit of Core never breaks another module's check. "-Module Core" checks
# the live src\Core on its own. Pass -CoreDir src\Core to check a module against the live Core.
$snapshot = Join-Path $root "out\core-snapshot\Core"
if ($CoreDir -eq "") {
    if ($Module -ne "" -and $Module -ne "Core" -and (Test-Path $snapshot)) { $CoreDir = $snapshot } else { $CoreDir = Join-Path $root "src\Core" }
} elseif (-not [System.IO.Path]::IsPathRooted($CoreDir)) { $CoreDir = Join-Path $root $CoreDir }
if ($Module -ne "" -and $OutputDir -ne "") { throw "-OutputDir is for full builds; module checks use -Tag" }
$sources = @(Get-ChildItem -Recurse -File -Filter *.cs $CoreDir | ForEach-Object { $_.FullName })
$styles = Join-Path $CoreDir "Ui\Styles.xaml"
if ($Module -ne "") {
    if ($Module -ne "Core") {
        $modDir = Join-Path $root ("src\" + $Module)
        if (-not (Test-Path $modDir)) { throw "No module folder $modDir" }
        $sources += @(Get-ChildItem -Recurse -File -Filter *.cs $modDir | ForEach-Object { $_.FullName })
    }
    $checkName = $Module
    if ($Tag -ne "") { $checkName = $Module + "-" + $Tag }
    $outDir = Join-Path $root ("out\check\" + $checkName)
    $out = Join-Path $outDir ("Vaela-" + $Module + ".exe")
} else {
    $sources = @(Get-ChildItem -Recurse -File -Filter *.cs (Join-Path $root "src") | Where-Object { $_.FullName -notlike "*\_snapshot\*" } | ForEach-Object { $_.FullName })
    $outDir = Join-Path $root "out"
    if ($OutputDir -ne "") {
        if ([System.IO.Path]::IsPathRooted($OutputDir)) { $outDir = $OutputDir } else { $outDir = Join-Path $root $OutputDir }
    }
    $out = Join-Path $outDir "Vaela.exe"
}
New-Item -ItemType Directory -Force $outDir | Out-Null

$manifest = Join-Path $root "app.manifest"
$cscArgs = @("/nologo", "/preferreduilang:en-US", "/target:winexe", "/platform:x64", "/optimize+", "/debug:pdbonly",
          "/nowarn:1591,0649,0169,0414", "/utf8output", "/codepage:65001",
          ("/win32manifest:" + $manifest), ("/out:" + $out))
$icon = Join-Path $root "assets\vaela.ico"
if ($Module -eq "" -and (Test-Path $icon)) { $cscArgs += ("/win32icon:" + $icon) }   # full builds only
if (Test-Path $styles) { $cscArgs += ("/resource:" + $styles + ",Vaela.Styles.xaml") }
$cscArgs += $refs
$cscArgs += $sources

# A freshly written exe is sometimes still locked by the virus scanner (CS0016): wait and retry.
$code = 0
for ($attempt = 1; $attempt -le 5; $attempt++) {
    $output = @(& $csc @cscArgs)
    $code = $LASTEXITCODE
    $output | ForEach-Object { Write-Host $_ }
    if ($code -eq 0 -or -not ($output -match "CS0016")) { break }
    Write-Host "Output file is locked; retrying in 3 s" -ForegroundColor Yellow
    Start-Sleep -Seconds 3
}
if ($code -ne 0) { Write-Host "BUILD FAILED ($code)" -ForegroundColor Red; exit $code }
Write-Host "Built $out" -ForegroundColor Green

if ($Test) {
    $report = Join-Path $outDir "selftest.txt"
    $p = Start-Process -FilePath $out -ArgumentList @("--selftest", "`"$report`"") -Wait -PassThru
    if (Test-Path $report) { Get-Content $report }
    Write-Host ("Self-test exit code: " + $p.ExitCode)
    exit $p.ExitCode
}
if ($Render) {
    $dir = Join-Path $outDir "previews"
    New-Item -ItemType Directory -Force $dir | Out-Null
    $argList = @("--render", "`"$dir`"")
    if ($RenderFilter -ne "") { $argList += $RenderFilter }
    $p = Start-Process -FilePath $out -ArgumentList $argList -Wait -PassThru
    Get-ChildItem $dir -Filter *.png | ForEach-Object { $_.FullName }
    $log = Join-Path $dir "render.txt"
    if (Test-Path $log) { Get-Content $log }
    exit $p.ExitCode
}
