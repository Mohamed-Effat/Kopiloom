<#
.SYNOPSIS
    Draws the Kopiloom icon (three woven threads, the middle one ending in an arrow) and writes
    src\Assets\Kopiloom.ico with 16 to 256 px images, plus a 256 px PNG next to it.
#>
param([string]$Output = (Join-Path $PSScriptRoot '..\..\src\Assets'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'

    $r = [single]($size * 0.22)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $m = [single]($size - 1)
    $path.AddArc(0, 0, $d, $d, 180, 90); $path.AddArc($m - $d, 0, $d, $d, 270, 90)
    $path.AddArc($m - $d, $m - $d, $d, $d, 0, 90); $path.AddArc(0, $m - $d, $d, $d, 90, 90); $path.CloseFigure()
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0, 0), (New-Object System.Drawing.PointF $size, $size),
        ([System.Drawing.Color]::FromArgb(255, 79, 70, 229)), ([System.Drawing.Color]::FromArgb(255, 6, 182, 212))
    $g.FillPath($bg, $path)

    $w = [single][math]::Max(1.5, $size * 0.085)
    $white = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), $w
    $white.StartCap = 'Round'; $white.EndCap = 'Round'
    $soft = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(200, 255, 255, 255)), $w
    $soft.StartCap = 'Round'; $soft.EndCap = 'Round'
    $gap = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 56, 120, 222)), ($w * 1.9)

    $x0 = $size * 0.20; $x1 = $size * 0.66; $vx = $size * 0.43
    $ys = @(($size * 0.32), ($size * 0.50), ($size * 0.68))

    if ($size -ge 32) {
        # The upright thread passes over the top and bottom threads and under the middle one.
        $g.DrawLine($soft, $vx, $size * 0.22, $vx, $size * 0.78)
        $g.DrawLine($gap, $vx - $w * 1.4, $ys[1], $vx + $w * 1.4, $ys[1])
    }
    foreach ($i in 0, 2) {
        $g.DrawLine($white, $x0, $ys[$i], $x1, $ys[$i])
        if ($size -ge 32) { $g.DrawLine($soft, $vx, $ys[$i] - $w * 0.9, $vx, $ys[$i] + $w * 0.9) }
    }
    $g.DrawLine($white, $x0, $ys[1], $size * 0.70, $ys[1])
    $tip = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF ($size * 0.84), $ys[1]),
        (New-Object System.Drawing.PointF ($size * 0.66), ($ys[1] - $size * 0.13)),
        (New-Object System.Drawing.PointF ($size * 0.66), ($ys[1] + $size * 0.13)))
    $g.FillPolygon([System.Drawing.Brushes]::White, $tip)

    $g.Dispose()
    return $bmp
}

New-Item -ItemType Directory -Force $Output | Out-Null
$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256
$images = foreach ($s in $sizes) {
    $bmp = New-IconBitmap $s
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($s -eq 256) { $bmp.Save((Join-Path $Output 'Kopiloom.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
    , $ms.ToArray()
}

# ICO file: a 6-byte header, a 16-byte entry per image, then the images (PNG-compressed, allowed since Windows Vista).
$out = New-Object System.IO.MemoryStream
$bw = New-Object System.IO.BinaryWriter $out
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $bw.Write([byte]($s % 256)); $bw.Write([byte]($s % 256)); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$images[$i].Length); $bw.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($img in $images) { $bw.Write($img) }
$bw.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $Output 'Kopiloom.ico'), $out.ToArray())
Get-ChildItem $Output | Select-Object Name, Length
