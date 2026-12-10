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
    $candidates = @("Icon.png", "icon\gpet-icon.png", "icon\gpet-icon.jpg", "icon\gpet-icon.jpeg", "icon\gpet-icon.webp")
    foreach ($candidate in $candidates) {
        $path = Join-Path $root $candidate
        if (Test-Path $path) { $Source = $path; break }
    }
}

if ([string]::IsNullOrEmpty($Source) -or -not (Test-Path $Source)) {
    throw "Icon source not found. Put the picture at Icon.png in the project root."
}

function New-IconBitmap([System.Drawing.Image]$src, [int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size,
        ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::Transparent)

    # Маленькие размеры сглаживаем, крупные масштабируем «по пикселям».
    if ($size -lt 48) {
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    }
    else {
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
    }
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality

    $g.DrawImage($src, (New-Object System.Drawing.Rectangle 0, 0, $size, $size))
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

$sizes = @(16, 24, 32, 48, 64, 128, 256)
$images = @()
$bitmaps = @()

$sourceImage = [System.Drawing.Image]::FromFile($Source)

foreach ($s in $sizes) {
    $bmp = New-IconBitmap $sourceImage $s
    $bitmaps += $bmp
    if ($s -ge 256) {
        $images += ,(Get-IconPngBytes $bmp)
    }
    else {
        $images += ,(Get-IconImageBytes $bmp)
    }
}

$sourceImage.Dispose()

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

Write-Host "Icon: $Source -> $OutFile"
