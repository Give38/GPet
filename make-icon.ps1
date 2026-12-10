param(
    [string]$OutFile = "",
    [string]$Source = ""
)

$ErrorActionPreference = "Stop"

Add-Type -AssemblyName System.Drawing

$root = $PSScriptRoot
if ([string]::IsNullOrEmpty($OutFile)) {
    $OutFile = Join-Path $root "dist\gpet.ico"
}

if ([string]::IsNullOrEmpty($Source)) {
    $candidates = @("icon\gpet-icon.png", "icon\gpet-icon.jpg", "icon\gpet-icon.jpeg", "icon\gpet-icon.webp")
    foreach ($candidate in $candidates) {
        $path = Join-Path $root $candidate
        if (Test-Path $path) { $Source = $path; break }
    }
}

function New-RoundedRectPath([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $path.AddArc($x, $y, $d, $d, 180, 90)
    $path.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $path.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $path.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $path.CloseFigure()
    return $path
}

function New-IconBitmapFromSource([System.Drawing.Image]$src, [int]$size) {
    $scale = 4
    $big = New-Object System.Drawing.Bitmap ($size * $scale), ($size * $scale),
        ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($big)
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias

    $radius = [Math]::Max(2, $size * 0.2) * $scale
    $path = New-RoundedRectPath 0 0 ($size * $scale) ($size * $scale) $radius
    $g.SetClip($path)
    $g.DrawImage($src, (New-Object System.Drawing.Rectangle 0, 0, ($size * $scale), ($size * $scale)))
    $g.ResetClip()
    $g.Dispose()

    $bmp = New-Object System.Drawing.Bitmap $size, $size,
        ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g2 = [System.Drawing.Graphics]::FromImage($bmp)
    $g2.Clear([System.Drawing.Color]::Transparent)
    $g2.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g2.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g2.DrawImage($big, (New-Object System.Drawing.Rectangle 0, 0, $size, $size))
    $g2.Dispose()
    $big.Dispose()

    return $bmp
}

function New-FallbackBitmap([int]$size) {
    $f = $size / 128.0
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $bg = New-RoundedRectPath 0.5 0.5 ($size - 1) ($size - 1) ([Math]::Max(2, $size * 0.2))
    $bgBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 28, 28, 32))
    $g.FillPath($bgBrush, $bg)
    $bgBrush.Dispose()

    if ($size -ge 32) {
        $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 60, 60, 68)), ([Math]::Max(1, $size / 40))
        $g.DrawPath($pen, $bg)
        $pen.Dispose()
    }
    $bg.Dispose()

    $orange = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 240, 138, 93))
    $cream = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 247, 234, 216))
    $dark = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 24, 24, 28))
    $orangePen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 240, 138, 93))
    $orangePen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $orangePen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round

    # Панель задач
    $bar = New-RoundedRectPath (16 * $f) (92 * $f) (96 * $f) (10 * $f) (5 * $f)
    $barBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 58, 58, 68))
    $g.FillPath($barBrush, $bar)
    $barBrush.Dispose()
    $bar.Dispose()

    # Хвост
    $orangePen.Width = [single](9 * $f)
    $g.DrawBezier($orangePen, (80 * $f), (90 * $f), (99 * $f), (94 * $f),
        (109 * $f), (78 * $f), (99 * $f), (64 * $f))

    # Тело
    $g.FillEllipse($orange, (42 * $f), (56 * $f), (44 * $f), (42 * $f))

    # Уши
    $leftEar = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF -ArgumentList (47 * $f), (38 * $f)),
        (New-Object System.Drawing.PointF -ArgumentList (51 * $f), (14 * $f)),
        (New-Object System.Drawing.PointF -ArgumentList (64 * $f), (30 * $f))
    )
    $rightEar = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF -ArgumentList (81 * $f), (38 * $f)),
        (New-Object System.Drawing.PointF -ArgumentList (77 * $f), (14 * $f)),
        (New-Object System.Drawing.PointF -ArgumentList (64 * $f), (30 * $f))
    )
    $g.FillPolygon($orange, $leftEar)
    $g.FillPolygon($orange, $rightEar)

    # Голова
    $g.FillEllipse($orange, (45 * $f), (25 * $f), (38 * $f), (38 * $f))

    # Лапы
    $g.FillEllipse($cream, (45 * $f), (87 * $f), (17 * $f), (11 * $f))
    $g.FillEllipse($cream, (66 * $f), (87 * $f), (17 * $f), (11 * $f))

    # Лицо
    if ($size -ge 48) {
        $g.FillEllipse($dark, (55 * $f), (40 * $f), (6 * $f), (6 * $f))
        $g.FillEllipse($dark, (67 * $f), (40 * $f), (6 * $f), (6 * $f))
        $g.FillEllipse($dark, (61.5 * $f), (49 * $f), (5 * $f), (4 * $f))
    }

    $orangePen.Dispose()
    $orange.Dispose()
    $cream.Dispose()
    $dark.Dispose()
    $g.Dispose()
    return $bmp
}

function Get-IconImageBytes([System.Drawing.Bitmap]$bmp) {
    $w = $bmp.Width
    $h = $bmp.Height
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)

    # BITMAPINFOHEADER
    $bw.Write([int]40)
    $bw.Write([int]$w)
    $bw.Write([int]($h * 2))
    $bw.Write([int16]1)
    $bw.Write([int16]32)
    $bw.Write([int]0)
    $bw.Write([int]($w * $h * 4))
    $bw.Write([int]0)
    $bw.Write([int]0)
    $bw.Write([int]0)
    $bw.Write([int]0)

    for ($y = $h - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $w; $x++) {
            $c = $bmp.GetPixel($x, $y)
            $bw.Write([byte]$c.B)
            $bw.Write([byte]$c.G)
            $bw.Write([byte]$c.R)
            $bw.Write([byte]$c.A)
        }
    }

    # AND-маска (все пиксели непрозрачны)
    $maskRow = [int]([Math]::Ceiling($w / 32.0) * 4)
    $zero = New-Object byte[] $maskRow
    for ($y = 0; $y -lt $h; $y++) {
        $bw.Write($zero)
    }

    $bw.Flush()
    $bytes = $ms.ToArray()
    $bw.Dispose()
    $ms.Dispose()
    Write-Output -NoEnumerate $bytes
}

function Get-IconPngBytes([System.Drawing.Bitmap]$bmp) {
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bytes = $ms.ToArray()
    $ms.Dispose()
    Write-Output -NoEnumerate $bytes
}

$sizes = @(16, 32, 48, 64, 128, 256)
$images = @()
$bitmaps = @()
$sourceImage = $null

if (-not [string]::IsNullOrEmpty($Source) -and (Test-Path $Source)) {
    $sourceImage = [System.Drawing.Image]::FromFile($Source)
}

foreach ($s in $sizes) {
    if ($sourceImage -ne $null) {
        $bmp = New-IconBitmapFromSource $sourceImage $s
    }
    else {
        $bmp = New-FallbackBitmap $s
    }
    $bitmaps += $bmp
    if ($s -ge 256) {
        $images += ,(Get-IconPngBytes $bmp)
    }
    else {
        $images += ,(Get-IconImageBytes $bmp)
    }
}

if ($sourceImage -ne $null) {
    $sourceImage.Dispose()
}

$dir = Split-Path $OutFile -Parent
New-Item -ItemType Directory -Force $dir | Out-Null

$fs = [System.IO.File]::Create($OutFile)
$wr = New-Object System.IO.BinaryWriter($fs)
$wr.Write([int16]0)
$wr.Write([int16]1)
$wr.Write([int16]$sizes.Count)

$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]
    $len = $images[$i].Length
    $dim = 0
    if ($s -lt 256) { $dim = $s }
    $wr.Write([byte]$dim)
    $wr.Write([byte]$dim)
    $wr.Write([byte]0)
    $wr.Write([byte]0)
    $wr.Write([int16]1)
    $wr.Write([int16]32)
    $wr.Write([int]$len)
    $wr.Write([int]$offset)
    $offset += $len
}

for ($i = 0; $i -lt $sizes.Count; $i++) {
    $wr.Write($images[$i])
}

$wr.Flush()
$wr.Dispose()
$fs.Dispose()

foreach ($b in $bitmaps) { $b.Dispose() }

if ($sourceImage -ne $null) {
    Write-Host "Icon from source: $Source -> $OutFile"
}
else {
    Write-Host "Icon (drawn): $OutFile"
}

