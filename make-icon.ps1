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

    $hand = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 240, 138, 93))
    $handPen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 240, 138, 93))
    $handPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $handPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round

    # Запястье
    $handPen.Width = [single](16 * $f)
    $g.DrawLine($handPen, [single](14 * $f), [single](86 * $f), [single](40 * $f), [single](86 * $f))

    # Ладонь
    $g.FillEllipse($hand, [single](34 * $f), [single](68 * $f), [single](58 * $f), [single](27 * $f))

    # Пальцы
    $handPen.Width = [single](8.5 * $f)
    $g.DrawLine($handPen, [single](86 * $f), [single](75 * $f), [single](112 * $f), [single](63 * $f))
    $g.DrawLine($handPen, [single](88 * $f), [single](83 * $f), [single](116 * $f), [single](79 * $f))

    $handPen.Width = [single](7.5 * $f)
    $g.DrawLine($handPen, [single](86 * $f), [single](91 * $f), [single](110 * $f), [single](96 * $f))

    # Большой палец
    $handPen.Width = [single](10 * $f)
    $g.DrawLine($handPen, [single](47 * $f), [single](71 * $f), [single](34 * $f), [single](50 * $f))

    $handPen.Dispose()
    $hand.Dispose()

    # Просветы между пальцами
    if ($size -ge 32) {
        $gapPen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 28, 28, 32)), ([single](2.5 * $f))
        $gapPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
        $gapPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round
        $g.DrawLine($gapPen, [single](101 * $f), [single](73 * $f), [single](112 * $f), [single](69 * $f))
        $g.DrawLine($gapPen, [single](101 * $f), [single](86 * $f), [single](111 * $f), [single](88 * $f))
        $gapPen.Dispose()
    }

    # Манекен
    $cream = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 244, 230, 208))
    $creamPen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 244, 230, 208))
    $creamPen.StartCap = [System.Drawing.Drawing2D.LineCap]::Round
    $creamPen.EndCap = [System.Drawing.Drawing2D.LineCap]::Round

    $g.FillEllipse($cream, [single](53 * $f), [single](21 * $f), [single](14 * $f), [single](14 * $f))

    $creamPen.Width = [single](9 * $f)
    $g.DrawLine($creamPen, [single](60 * $f), [single](39 * $f), [single](60 * $f), [single](52 * $f))

    $creamPen.Width = [single](4.5 * $f)
    $g.DrawLine($creamPen, [single](60 * $f), [single](43 * $f), [single](51 * $f), [single](51 * $f))
    $g.DrawLine($creamPen, [single](60 * $f), [single](43 * $f), [single](69 * $f), [single](51 * $f))

    $creamPen.Width = [single](5 * $f)
    $g.DrawLine($creamPen, [single](57 * $f), [single](52 * $f), [single](52 * $f), [single](66 * $f))
    $g.DrawLine($creamPen, [single](63 * $f), [single](52 * $f), [single](68 * $f), [single](66 * $f))

    if ($size -ge 48) {
        $creamPen.Width = [single](4 * $f)
        $g.DrawLine($creamPen, [single](52 * $f), [single](66 * $f), [single](47 * $f), [single](67 * $f))
        $g.DrawLine($creamPen, [single](68 * $f), [single](66 * $f), [single](73 * $f), [single](67 * $f))
    }

    $creamPen.Dispose()
    $cream.Dispose()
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

