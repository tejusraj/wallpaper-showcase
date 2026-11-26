# Generates clean slate-themed Inno Setup wizard images:
#   installer\wizard-side.bmp  (164x314)
#   installer\wizard-small.bmp (55x58)
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$outDir = Join-Path $root 'installer'
$appPng = Join-Path $root 'src\WallpaperShowcase\Assets\app.png'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

function C([int]$a, [int]$r, [int]$g, [int]$b) { [System.Drawing.Color]::FromArgb($a, $r, $g, $b) }

$iconImg = [System.Drawing.Image]::FromFile($appPng)
try {
    # Side panel (164x314)
    $side = New-Object System.Drawing.Bitmap 164, 314, ([System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g = [System.Drawing.Graphics]::FromImage($side)
    $g.SmoothingMode = 'AntiAlias'
    $g.InterpolationMode = 'HighQualityBicubic'
    $g.TextRenderingHint = 'ClearTypeGridFit'

    $rect = New-Object System.Drawing.Rectangle 0, 0, 164, 314
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, (C 255 30 41 59), (C 255 15 23 42), 90
    $g.FillRectangle($bg, $rect)

    # Subtle accent line along right edge
    $accentBrush = New-Object System.Drawing.SolidBrush (C 255 59 130 246)
    $g.FillRectangle($accentBrush, 161, 0, 3, 314)

    # Soft decorative rings
    $ringPen = New-Object System.Drawing.Pen (C 22 255 255 255), 1.5
    $g.DrawEllipse($ringPen, -30, 200, 220, 220)
    $g.DrawEllipse($ringPen, 10, 235, 144, 144)

    # App icon centered near top
    $g.DrawImage($iconImg, 42, 46, 80, 80)

    # Title & subtitle
    $titleFont = New-Object System.Drawing.Font 'Segoe UI', 12, ([System.Drawing.FontStyle]::Bold)
    $subFont = New-Object System.Drawing.Font 'Segoe UI', 8.5, ([System.Drawing.FontStyle]::Regular)
    $sf = New-Object System.Drawing.StringFormat
    $sf.Alignment = 'Center'
    $g.DrawString("Wallpaper`nShowcase", $titleFont, ([System.Drawing.Brushes]::White), (New-Object System.Drawing.RectangleF 10, 140, 144, 52), $sf)
    $g.DrawString("Native Windows 11`nWallpaper Lock Utility", $subFont, (New-Object System.Drawing.SolidBrush (C 190 226 232 240)), (New-Object System.Drawing.RectangleF 10, 198, 144, 44), $sf)

    $g.Dispose()
    $side.Save((Join-Path $outDir 'wizard-side.bmp'), [System.Drawing.Imaging.ImageFormat]::Bmp)
    $side.Dispose()

    # Small header icon (55x58) on clean white background
    $small = New-Object System.Drawing.Bitmap 55, 58, ([System.Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $g2 = [System.Drawing.Graphics]::FromImage($small)
    $g2.SmoothingMode = 'AntiAlias'
    $g2.InterpolationMode = 'HighQualityBicubic'
    $g2.Clear([System.Drawing.Color]::White)
    $g2.DrawImage($iconImg, 3, 5, 48, 48)
    $g2.Dispose()
    $small.Save((Join-Path $outDir 'wizard-small.bmp'), [System.Drawing.Imaging.ImageFormat]::Bmp)
    $small.Dispose()
}
finally {
    $iconImg.Dispose()
}
Write-Host "Installer artwork written to $outDir"
