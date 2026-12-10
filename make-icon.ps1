param(
    [string]$OutFile = ""
)

$ErrorActionPreference = "Stop"

Add-Type -AssemblyName System.Drawing

$root = $PSScriptRoot
if ([string]::IsNullOrEmpty($OutFile)) {
    $OutFile = Join-Path $root "dist\gpet.ico"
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

function New-IconBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.Clear([System.Drawing.Color]::Transparent)

    $bg = New-RoundedRectPath 0.5 0.5 ($size - 1) ($size - 1) ([Math]::Max(2, $size * 0.2))
    $bgBrush = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 30, 30, 34))
    $g.FillPath($bgBrush, $bg)
    $bgBrush.Dispose()

    if ($size -ge 32) {
        $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 62, 62, 70)), ([Math]::Max(1, $size / 32))
        $g.DrawPath($pen, $bg)
        $pen.Dispose()
    }
    $bg.Dispose()

    $paw = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 240, 138, 93))

    # Подушечка
    $padW = $size * 0.38
    $padH = $size * 0.26
    $g.FillEllipse($paw, [single](($size - $padW) / 2.0), [single]($size * 0.60),
        [single]$padW, [single]$padH)

    # Пальцы
    $toeR = $size * 0.062
    $toeY = $size * 0.42
    $xs = @(0.27, 0.423, 0.577, 0.73)
    for ($i = 0; $i -lt $xs.Count; $i++) {
        $cx = $size * $xs[$i]
        $g.FillEllipse($paw, [single]($cx - $toeR), [single]($toeY - $toeR),
            [single]($toeR * 2), [single]($toeR * 2))
    }

    $paw.Dispose()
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

foreach ($s in $sizes) {
    $bmp = New-IconBitmap $s
    $bitmaps += $bmp
    if ($s -ge 256) {
        $images += ,(Get-IconPngBytes $bmp)
    }
    else {
        $images += ,(Get-IconImageBytes $bmp)
    }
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

Write-Host "Icon: $OutFile"
