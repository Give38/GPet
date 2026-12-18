$ErrorActionPreference = "Stop"

$root = $PSScriptRoot
$src = Join-Path $root "src"
$dist = Join-Path $root "dist"
$models = Join-Path $root "models"

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe"
}
if (-not (Test-Path $csc)) {
    throw "C# compiler (.NET Framework 4.x) not found."
}

New-Item -ItemType Directory -Force $dist | Out-Null

$icon = Join-Path $dist "gpet.ico"
& (Join-Path $root "make-icon.ps1") -OutFile $icon

$sources = Get-ChildItem (Join-Path $src "*.cs") | ForEach-Object { $_.FullName }

$fwDir = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319"
if (-not (Test-Path (Join-Path $fwDir "csc.exe"))) {
    $fwDir = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319"
}

$argsList = @(
    "/nologo",
    "/target:winexe",
    "/optimize+",
    "/platform:anycpu",
    "/codepage:65001",
    ("/win32icon:" + $icon),
    ("/resource:" + $icon + ",gpet.ico"),
    ("/out:" + (Join-Path $dist "GPet.exe")),
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll",
    "/r:System.Web.Extensions.dll",
    "/r:System.Xml.dll",
    "/r:System.Xaml.dll",
    "/r:System.IO.Compression.dll",
    ("/r:" + (Join-Path $fwDir "WPF\PresentationCore.dll")),
    ("/r:" + (Join-Path $fwDir "WPF\WindowsBase.dll"))
) + $sources

& $csc $argsList
if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE."
}

$distModels = Join-Path $dist "models"
New-Item -ItemType Directory -Force $distModels | Out-Null
if (Test-Path $models) {
    Get-ChildItem $models -File |
        Where-Object { $_.Extension -in ".json", ".png", ".zip", ".shimeji" } |
        ForEach-Object { Copy-Item $_.FullName $distModels -Force }
    Get-ChildItem $models -Directory |
        ForEach-Object { Copy-Item $_.FullName $distModels -Recurse -Force }
}

Write-Host "Built: $dist\GPet.exe"
