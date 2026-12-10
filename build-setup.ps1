$ErrorActionPreference = "Stop"

$root = $PSScriptRoot
$dist = Join-Path $root "dist"
$setupVersion = "0.0.1"

$assemblyInfoPath = Join-Path $root "installer\AssemblyInfo.cs"
if (Test-Path $assemblyInfoPath) {
    $assemblyInfo = Get-Content $assemblyInfoPath -Raw
    if ($assemblyInfo -match 'AssemblyInformationalVersion\("([^"]+)"\)') {
        $setupVersion = $Matches[1]
    }
}

& (Join-Path $root "build.ps1")

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe"
}
if (-not (Test-Path $csc)) {
    throw "C# compiler (.NET Framework 4.x) not found."
}

$icon = Join-Path $dist "gpet.ico"
$appExe = Join-Path $dist "GPet.exe"
$readme = Join-Path $root "README.md"
$setupExe = Join-Path $dist ("GPetSetup-" + $setupVersion + ".exe")
$sources = (Get-ChildItem (Join-Path $root "installer\*.cs")).FullName

$argsList = @(
    "/nologo",
    "/target:winexe",
    "/optimize+",
    "/platform:anycpu",
    "/codepage:65001",
    ("/win32icon:" + $icon),
    ("/out:" + $setupExe),
    ("/resource:" + $appExe + ",GPet.exe"),
    ("/resource:" + $readme + ",README.md"),
    "/r:System.dll",
    "/r:System.Core.dll",
    "/r:System.Drawing.dll",
    "/r:System.Windows.Forms.dll"
) + $sources

& $csc $argsList
if ($LASTEXITCODE -ne 0) {
    throw "Setup build failed with exit code $LASTEXITCODE."
}

Write-Host "Built: $setupExe"
