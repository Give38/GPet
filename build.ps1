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
    "/r:System.Web.Extensions.dll"
) + $sources

& $csc $argsList
if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE."
}

$distModels = Join-Path $dist "models"
New-Item -ItemType Directory -Force $distModels | Out-Null
if (Test-Path $models) {
    Get-ChildItem $models -File |
        Where-Object { $_.Extension -eq ".json" -or $_.Extension -eq ".png" } |
        ForEach-Object { Copy-Item $_.FullName $distModels -Force }
}

Write-Host "Built: $dist\GPet.exe"
