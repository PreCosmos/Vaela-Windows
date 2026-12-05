# SPDX-License-Identifier: GPL-2.0-or-later
# Draws the Vaela app icon (the mark on a rounded dark tile, the lowest star coral) at 16, 20, 24, 32,
# 40, 48, 64, 128 and 256 px and writes assets\vaela.ico, which full builds embed in Vaela.exe.
# The drawing is src\Shell\IconArt.cs, the same code the tray icon draws with at runtime.
#
#   powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1 [-Preview <file.png>]
#
# -Preview also saves a picture of every image in the new file, read back from it.
param([string]$Preview = "")
$ErrorActionPreference = "Stop"

$here = $PSScriptRoot
if (-not $here) { $here = Split-Path -Parent $MyInvocation.MyCommand.Path }
$root = Split-Path -Parent $here
$source = Join-Path $root "src\Shell\IconArt.cs"
if (-not (Test-Path -LiteralPath $source)) { throw "Cannot find $source (run this script from the Vaela source tree)." }

Add-Type -AssemblyName System.Drawing

# Compile IconArt.cs in a namespace of its own, so the script can run again in the same session.
$ns = "VaelaIconTool" + [Guid]::NewGuid().ToString("N")
$code = [IO.File]::ReadAllText($source).Replace("namespace Vaela.Shell", "namespace " + $ns)
$types = Add-Type -TypeDefinition $code -ReferencedAssemblies System.Drawing -IgnoreWarnings -PassThru
$art = $types | Where-Object { $_.Name -eq "ShellIconArt" } | Select-Object -First 1
if (-not $art) { throw "$source does not define ShellIconArt." }

$sizes = [int[]]$art::Sizes
$bytes = [byte[]]$art::BuildIco($sizes, $false)

# Check the new file before it replaces the old one: every size, every image readable by Windows.
function Test-IconBytes([byte[]]$data) {
    $frames = $art::ReadIco($data)
    if ($frames.Count -ne $sizes.Count) { throw "The icon holds $($frames.Count) images, not $($sizes.Count)." }
    for ($i = 0; $i -lt $frames.Count; $i++) {
        $f = $frames[$i]
        if ($f.Width -ne $sizes[$i] -or $f.Height -ne $sizes[$i]) { throw "Image $($i + 1) is $($f.Width) x $($f.Height), not $($sizes[$i]) px." }
        $one = [byte[]]$art::SingleImageIco($f)
        $ms = New-Object IO.MemoryStream -ArgumentList (, $one)
        try {
            $icon = New-Object Drawing.Icon($ms)
            try {
                if ($icon.Handle -eq [IntPtr]::Zero -or $icon.Width -ne $f.Width) { throw "Windows does not accept the $($f.Width) px image." }
            } finally { $icon.Dispose() }
        } finally { $ms.Dispose() }
    }
    return , $frames
}

$frames = Test-IconBytes $bytes

$assets = Join-Path $root "assets"
New-Item -ItemType Directory -Force -Path $assets | Out-Null
$target = Join-Path $assets "vaela.ico"
$temp = Join-Path $assets ("vaela.ico." + [Guid]::NewGuid().ToString("N") + ".tmp")
try {
    [IO.File]::WriteAllBytes($temp, $bytes)
    # The written file, whole, as System.Drawing and Windows load it.
    $check = New-Object Drawing.Icon($temp, 32, 32)
    try { if ($check.Width -ne 32) { throw "The written icon does not load at 32 px." } } finally { $check.Dispose() }
    $null = Test-IconBytes ([IO.File]::ReadAllBytes($temp))
    if (Test-Path -LiteralPath $target) { [IO.File]::Replace($temp, $target, [NullString]::Value) }
    else { [IO.File]::Move($temp, $target) }
} finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force }
}

$kinds = @($frames | ForEach-Object { if ($_.IsPng) { "$($_.Width) PNG" } else { "$($_.Width)" } })
Write-Host ("Wrote " + $target + ": " + $frames.Count + " images (" + ($kinds -join ", ") + " px), " + $bytes.Length + " bytes")

if ($Preview -ne "") {
    if (-not [IO.Path]::IsPathRooted($Preview)) { $Preview = Join-Path (Get-Location).Path $Preview }
    $read = $art::ReadIco([IO.File]::ReadAllBytes($target))
    $pad = 16
    $width = $pad
    foreach ($f in $read) { $width += $f.Width + $pad }
    $sheet = New-Object Drawing.Bitmap -ArgumentList $width, (256 + 2 * $pad)
    $g = [Drawing.Graphics]::FromImage($sheet)
    try {
        $g.Clear([Drawing.Color]::FromArgb(0x20, 0x20, 0x20))
        $x = $pad
        foreach ($f in $read) {
            $b = $art::Decode($f)
            $at = New-Object Drawing.Rectangle -ArgumentList $x, ($pad + 256 - $f.Height), $f.Width, $f.Height
            try { $g.DrawImage($b, $at) } finally { $b.Dispose() }
            $x += $f.Width + $pad
        }
    } finally { $g.Dispose() }
    try { $sheet.Save($Preview, [Drawing.Imaging.ImageFormat]::Png) } finally { $sheet.Dispose() }
    Write-Host ("Preview: " + $Preview)
}
