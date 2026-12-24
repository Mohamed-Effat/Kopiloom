<#
.SYNOPSIS
    Draws the Kopiloom icon (two braided strands, the original and its copy, each ending in an arrow)
    and writes src\Assets\Kopiloom.ico with 16 to 256 px images, plus a 256 px PNG next to it.
    src\Assets\Kopiloom.svg is the same drawing as an SVG; a change to one belongs in the other.
#>
param([string]$Output = (Join-Path $PSScriptRoot '..\..\src\Assets'))

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function New-Point([double]$x, [double]$y) { New-Object System.Drawing.PointF ([single]$x), ([single]$y) }

function New-Bezier([double[]]$c) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    for ($i = 0; $i + 7 -lt $c.Count; $i += 6) {
        $p.AddBezier((New-Point $c[$i] $c[$i + 1]), (New-Point $c[$i + 2] $c[$i + 3]),
            (New-Point $c[$i + 4] $c[$i + 5]), (New-Point $c[$i + 6] $c[$i + 7]))
    }
    $p
}

function New-Pen($brushOrColor, [single]$width, [bool]$round) {
    $pen = New-Object System.Drawing.Pen $brushOrColor, $width
    if ($round) { $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round' }
    $pen
}

# The design is laid out on a 64-unit grid. Each size is drawn at 4x and scaled down,
# which gives smoother curves than GDI+ antialiasing alone.
function New-IconBitmap([int]$size) {
    $big = $size * 4
    $src = New-Object System.Drawing.Bitmap $big, $big, ([System.Drawing.Imaging.PixelFormat]::Format32bppPArgb)
    $g = [System.Drawing.Graphics]::FromImage($src)
    $g.SmoothingMode = 'AntiAlias'
    $g.PixelOffsetMode = 'HighQuality'
    $g.ScaleTransform([single]($big / 64), [single]($big / 64))

    $blue = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Point 4 4), (New-Point 60 60),
        ([System.Drawing.Color]::FromArgb(255, 30, 64, 175)), ([System.Drawing.Color]::FromArgb(255, 59, 130, 246))
    $white = [System.Drawing.Color]::White
    $light = [System.Drawing.Color]::FromArgb(255, 191, 219, 254)

    $plate = New-Object System.Drawing.Drawing2D.GraphicsPath
    $plate.AddArc(2, 2, 28, 28, 180, 90); $plate.AddArc(34, 2, 28, 28, 270, 90)
    $plate.AddArc(34, 34, 28, 28, 0, 90); $plate.AddArc(2, 34, 28, 28, 90, 90); $plate.CloseFigure()
    $g.FillPath($blue, $plate)

    $top = New-Bezier 9, 24, 16.2, 24, 19.8, 40, 27, 40, 34.2, 40, 37.8, 24, 45, 24
    $top.AddLine(45, 24, 48, 24)
    $bottom = New-Bezier 9, 40, 16.2, 40, 19.8, 24, 27, 24, 34.2, 24, 37.8, 40, 45, 40
    $bottom.AddLine(45, 40, 48, 40)
    $g.DrawPath((New-Pen $white 5 $true), $top)
    $g.DrawPath((New-Pen $light 5 $true), $bottom)

    # Each crossing redraws the strand on top along the exact sub-curve (t 0.2 to 0.8 of that segment),
    # over a wider cut in the plate's gradient (t 0.3 to 0.7) that opens a gap in the strand below.
    # The white strand is on top at the left crossing, the light one at the right.
    $g.DrawPath((New-Pen $blue 10 $false), (New-Bezier 14.702, 27.456, 16.978, 30.144, 19.022, 33.856, 21.298, 36.544))
    $g.DrawPath((New-Pen $white 5 $false), (New-Bezier 12.946, 25.664, 16.574, 28.736, 19.426, 35.264, 23.054, 38.336))
    $g.DrawPath((New-Pen $blue 10 $false), (New-Bezier 32.702, 27.456, 34.978, 30.144, 37.022, 33.856, 39.298, 36.544))
    $g.DrawPath((New-Pen $light 5 $false), (New-Bezier 30.946, 25.664, 34.574, 28.736, 37.426, 35.264, 41.054, 38.336))

    foreach ($head in @(@(18, $white), @(34, $light))) {
        $y = [double]$head[0]
        $tri = [System.Drawing.PointF[]]@((New-Point 47 $y), (New-Point 56 ($y + 6)), (New-Point 47 ($y + 12)))
        $g.FillPolygon((New-Object System.Drawing.SolidBrush $head[1]), $tri)
        $g.DrawPolygon((New-Pen $head[1] 1.5 $true), $tri)
    }
    $g.Dispose()

    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = 'HighQualityBicubic'
    $g.PixelOffsetMode = 'HighQuality'
    $g.CompositingQuality = 'HighQuality'
    $attr = New-Object System.Drawing.Imaging.ImageAttributes
    $attr.SetWrapMode([System.Drawing.Drawing2D.WrapMode]::TileFlipXY)
    $g.DrawImage($src, (New-Object System.Drawing.Rectangle 0, 0, $size, $size), 0, 0, $big, $big, 'Pixel', $attr)
    $g.Dispose()
    $src.Dispose()
    return $bmp
}

# A classic icon image: BITMAPINFOHEADER with double height, 32-bit BGRA rows bottom-up, then an all-zero AND mask
# (the alpha channel carries the transparency). .NET's System.Drawing.Icon misreads small PNG entries, so only
# the 256 px image is stored as PNG.
function Get-DibBytes([System.Drawing.Bitmap]$bmp) {
    $s = $bmp.Width
    $ms = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter $ms
    $maskRow = [int]([Math]::Ceiling($s / 32.0) * 4)
    $w.Write([uint32]40); $w.Write([int32]$s); $w.Write([int32]($s * 2)); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]0); $w.Write([uint32]($s * $s * 4 + $maskRow * $s)); $w.Write([int32]0); $w.Write([int32]0)
    $w.Write([uint32]0); $w.Write([uint32]0)
    $data = $bmp.LockBits((New-Object System.Drawing.Rectangle 0, 0, $s, $s), 'ReadOnly', ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb))
    $px = New-Object byte[] ($data.Stride * $s)
    [Runtime.InteropServices.Marshal]::Copy($data.Scan0, $px, 0, $px.Length)
    $bmp.UnlockBits($data)
    for ($y = $s - 1; $y -ge 0; $y--) { $w.Write($px, $y * $data.Stride, $s * 4) }
    $w.Write((New-Object byte[] ($maskRow * $s)))
    $w.Flush()
    , $ms.ToArray()
}

New-Item -ItemType Directory -Force $Output | Out-Null
$sizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256
$images = foreach ($s in $sizes) {
    $bmp = New-IconBitmap $s
    if ($s -eq 256) {
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Save((Join-Path $Output 'Kopiloom.png'), [System.Drawing.Imaging.ImageFormat]::Png)
        , $ms.ToArray()
    }
    else { Get-DibBytes $bmp }
    $bmp.Dispose()
}

# ICO file: a 6-byte header, a 16-byte entry per image, then the images.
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
