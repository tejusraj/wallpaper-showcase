# Generates Assets\app.png (256 px) and Assets\app.ico (16-256 px, PNG-compressed entries).
# Design: neutral slate tile, a framed display showing a calm landscape, and a white lock badge.
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'
$assets = Join-Path $PSScriptRoot '..\src\WallpaperShowcase\Assets'
New-Item -ItemType Directory -Force -Path $assets | Out-Null

function C([int]$a, [int]$r, [int]$g, [int]$b) { [System.Drawing.Color]::FromArgb($a, $r, $g, $b) }

function New-RoundedPath([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function P([float]$x, [float]$y) { New-Object System.Drawing.PointF $x, $y }

function Render([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.InterpolationMode = 'HighQualityBicubic'
    $g.PixelOffsetMode = 'HighQuality'
    $s = $size / 256.0
    $g.ScaleTransform($s, $s)

    # --- Tile: neutral slate, subtle vertical gradient
    $tile = New-RoundedPath 12 12 232 232 52
    $tileRect = New-Object System.Drawing.RectangleF 12, 12, 232, 232
    $tileBrush = New-Object System.Drawing.Drawing2D.LinearGradientBrush $tileRect, (C 255 55 65 81), (C 255 17 24 39), 90
    $g.FillPath($tileBrush, $tile)
    $g.DrawPath((New-Object System.Drawing.Pen (C 40 255 255 255), 2), $tile)

    # --- Display frame
    $frame = New-RoundedPath 40 52 176 124 16
    $g.FillPath((New-Object System.Drawing.SolidBrush (C 255 229 231 235)), $frame)

    # --- Screen: calm daylight landscape
    $screen = New-RoundedPath 48 60 160 108 10
    $screenRect = New-Object System.Drawing.RectangleF 48, 60, 160, 108
    $sky = New-Object System.Drawing.Drawing2D.LinearGradientBrush $screenRect, (C 255 37 99 235), (C 255 147 197 253), 90
    $g.FillPath($sky, $screen)
    $g.SetClip($screen)
    $g.FillEllipse((New-Object System.Drawing.SolidBrush (C 235 255 255 255)), 150, 76, 26, 26)
    $g.FillPolygon((New-Object System.Drawing.SolidBrush (C 255 59 130 246)), @((P 48 150), (P 92 108), (P 124 138), (P 160 104), (P 208 146), (P 208 168), (P 48 168)))
    $g.FillPolygon((New-Object System.Drawing.SolidBrush (C 255 30 64 175)), @((P 48 158), (P 96 132), (P 140 154), (P 182 130), (P 208 148), (P 208 168), (P 48 168)))
    $g.ResetClip()

    # --- Stand
    $g.FillRectangle((New-Object System.Drawing.SolidBrush (C 255 156 163 175)), 116, 176, 24, 16)
    $base = New-RoundedPath 88 190 80 10 5
    $g.FillPath((New-Object System.Drawing.SolidBrush (C 255 209 213 219)), $base)

    # --- Lock badge (bottom-right)
    $g.FillEllipse((New-Object System.Drawing.SolidBrush (C 70 0 0 0)), 154, 154, 90, 90)
    $g.FillEllipse((New-Object System.Drawing.SolidBrush (C 255 255 255 255)), 150, 148, 90, 90)
    $glyph = C 255 17 24 39
    $shackle = New-Object System.Drawing.Pen $glyph, 8
    $shackle.StartCap = 'Round'; $shackle.EndCap = 'Round'
    $g.DrawArc($shackle, 179, 166, 32, 34, 180, 180)
    $g.DrawLine($shackle, 179, 183, 179, 194)
    $g.DrawLine($shackle, 211, 183, 211, 194)
    $body = New-RoundedPath 170 190 50 36 8
    $g.FillPath((New-Object System.Drawing.SolidBrush $glyph), $body)
    $g.FillEllipse((New-Object System.Drawing.SolidBrush (C 255 255 255 255)), 190, 201, 10, 10)

    $g.Dispose()
    return $bmp
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = @{}
foreach ($sz in $sizes) {
    $bmp = Render $sz
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs[$sz] = $ms.ToArray()
    if ($sz -eq 256) { $bmp.Save((Join-Path $assets 'app.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
}

$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
foreach ($sz in $sizes) {
    $dim = if ($sz -ge 256) { 0 } else { $sz }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32)
    $w.Write([UInt32]$pngs[$sz].Length); $w.Write([UInt32]$offset)
    $offset += $pngs[$sz].Length
}
foreach ($sz in $sizes) { $w.Write($pngs[$sz]) }
$w.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $assets 'app.ico'), $out.ToArray())
Write-Host "Icon written to $assets"
