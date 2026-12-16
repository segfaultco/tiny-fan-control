<#
.SYNOPSIS
  Rebuilds the app icons in src/TinyFanControl.WinUI3/Assets from the SVG sources in this folder.

.DESCRIPTION
  Produces TinyFanControl.Black.ico (shown on a light taskbar) and TinyFanControl.White.ico (shown on a dark
  taskbar). Each .ico takes its 16-32 px frames from TinyFanControl.<Color>.small.svg (fewer, bolder blades)
  and its 40-256 px frames from TinyFanControl.<Color>.svg. Every SVG is rasterised at 1024 px with headless
  Microsoft Edge, downscaled with high-quality bicubic filtering and packed into the .ico
  (PNG for 256 px, 32-bit BMP below that).
#>
[CmdletBinding()]
param(
    [string]$OutputDirectory
)
$ErrorActionPreference = 'Stop'
# Windows PowerShell 5.1 leaves $PSScriptRoot empty inside param() defaults, so resolve it here.
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $PSScriptRoot '..\..\src\TinyFanControl.WinUI3\Assets' }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
Add-Type -AssemblyName System.Drawing

$edge = @(
    "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe",
    "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $edge) { throw 'Microsoft Edge is required to rasterise the SVG sources.' }

$colors = 'Black', 'White'
$frames = @(@(16, 'small'), @(20, 'small'), @(24, 'small'), @(32, 'small'), @(40, 'big'), @(48, 'big'), @(64, 'big'), @(256, 'big'))

# 256 px frames are stored as PNG; smaller ones as classic 32-bit DIBs (BGRA + AND mask), which every
# icon reader understands (System.Drawing on .NET Framework, for one, garbles small PNG frames).
function ConvertTo-IconFrame([System.Drawing.Bitmap]$bmp) {
    $n = $bmp.Width
    $ms = New-Object IO.MemoryStream
    if ($n -ge 256) {
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        return , $ms.ToArray()
    }
    $data = $bmp.LockBits((New-Object System.Drawing.Rectangle 0, 0, $n, $n),
        [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $px = New-Object byte[] ($data.Stride * $n)
    [Runtime.InteropServices.Marshal]::Copy($data.Scan0, $px, 0, $px.Length)
    $bmp.UnlockBits($data)
    $maskStride = [int]([math]::Ceiling($n / 32) * 4)
    $w = New-Object IO.BinaryWriter $ms
    # BITMAPINFOHEADER: height covers XOR + AND bitmaps
    $w.Write([uint32]40); $w.Write([int32]$n); $w.Write([int32]($n * 2)); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]0); $w.Write([uint32]0); $w.Write([int32]0); $w.Write([int32]0); $w.Write([uint32]0); $w.Write([uint32]0)
    for ($y = $n - 1; $y -ge 0; $y--) { $w.Write($px, $y * $data.Stride, $n * 4) }   # bottom-up BGRA
    for ($y = $n - 1; $y -ge 0; $y--) {
        $row = New-Object byte[] $maskStride
        for ($x = 0; $x -lt $n; $x++) {
            if ($px[$y * $data.Stride + $x * 4 + 3] -eq 0) { $row[$x -shr 3] = $row[$x -shr 3] -bor (0x80 -shr ($x -band 7)) }
        }
        $w.Write($row)
    }
    $w.Flush()
    return , $ms.ToArray()
}

function Render-Svg([string]$svgPath, [string]$work) {
    $name = [IO.Path]::GetFileNameWithoutExtension($svgPath)
    $html = Join-Path $work "$name.html"
    $png = Join-Path $work "$name.png"
    Set-Content $html -Encoding utf8 -Value "<!doctype html><style>html,body{margin:0;background:transparent;overflow:hidden}img{display:block;width:1024px;height:1024px}</style><img src='$(([Uri]$svgPath).AbsoluteUri)'>"
    # Edge logs harmless noise to stderr; Start-Process keeps it from tripping ErrorActionPreference.
    Start-Process -FilePath $edge -Wait -WindowStyle Hidden -RedirectStandardError (Join-Path $work "$name.log") -ArgumentList @(
        '--headless=new', '--disable-gpu', '--hide-scrollbars', '--default-background-color=00000000',
        "`"--user-data-dir=$work\profile`"", '--window-size=1024,1024', "`"--screenshot=$png`"", ([Uri]$html).AbsoluteUri)
    if (-not (Test-Path $png)) { throw "Edge failed to render $svgPath." }
    return [System.Drawing.Image]::FromFile($png)
}

function Write-Ico([object[]]$entries, [string]$path) {
    # ICONDIR + ICONDIRENTRY[] + frame payloads
    $out = New-Object IO.MemoryStream
    $w = New-Object IO.BinaryWriter $out
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$entries.Count)
    $offset = 6 + 16 * $entries.Count
    foreach ($e in $entries) {
        $dim = if ($e[0] -ge 256) { 0 } else { $e[0] }
        $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
        $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$e[1].Length); $w.Write([uint32]$offset)
        $offset += $e[1].Length
    }
    foreach ($e in $entries) { $w.Write([byte[]]$e[1]) }
    $w.Flush()
    [IO.File]::WriteAllBytes($path, $out.ToArray())
    Write-Host "Wrote $path ($($entries.Count) frames, $($out.Length) bytes)"
}

$work = Join-Path ([IO.Path]::GetTempPath()) ("fanicon-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
$masters = @{}
try {
    foreach ($color in $colors) {
        $masters["$color-big"] = Render-Svg (Join-Path $PSScriptRoot "TinyFanControl.$color.svg") $work
        $masters["$color-small"] = Render-Svg (Join-Path $PSScriptRoot "TinyFanControl.$color.small.svg") $work

        $entries = foreach ($frame in $frames) {
            $size = $frame[0]
            $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
            $g = [System.Drawing.Graphics]::FromImage($bmp)
            $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
            $g.DrawImage($masters["$color-$($frame[1])"], 0, 0, $size, $size)
            $g.Dispose()
            , @($size, (ConvertTo-IconFrame $bmp))
            $bmp.Dispose()
        }
        Write-Ico $entries (Join-Path $OutputDirectory "TinyFanControl.$color.ico")
    }
}
finally {
    foreach ($m in $masters.Values) { $m.Dispose() }
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
