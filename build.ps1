$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$fw = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$csc = Join-Path $fw "csc.exe"
$outDir = Join-Path $root "build"
$outExe = Join-Path $outDir "ApexConnect.exe"
$iconPath = Join-Path $root "assets\ApexConnect.ico"
$makeIconScript = Join-Path $root "assets\make_icon.ps1"
$zapretZip = Join-Path $root "assets\zapret_bundle.zip"
$packZapretScript = Join-Path $root "assets\pack_zapret.ps1"

if (!(Test-Path $iconPath) -and (Test-Path $makeIconScript)) {
    & $makeIconScript -OutPath $iconPath
}

if (!(Test-Path $zapretZip) -and (Test-Path $packZapretScript)) {
    & $packZapretScript
}

if (!(Test-Path $outDir)) {
    New-Item -ItemType Directory -Path $outDir | Out-Null
}

$sources = @(Get-ChildItem -Path (Join-Path $root "src") -Recurse -Filter "*.cs" | ForEach-Object { $_.FullName })
$manifestPath = Join-Path $root "app.manifest"

$cscArgs = @(
    "/nologo",
    "/target:winexe",
    "/platform:x64",
    "/optimize+",
    "/utf8output",
    "/win32manifest:$manifestPath",
    "/win32icon:$iconPath",
    "/resource:$iconPath,ApexConnect.ico",
    "/resource:$zapretZip,zapret_bundle.zip",
    "/out:$outExe",
    "/reference:$(Join-Path $fw 'System.dll')",
    "/reference:$(Join-Path $fw 'System.Core.dll')",
    "/reference:$(Join-Path $fw 'System.Net.Http.dll')",
    "/reference:$(Join-Path $fw 'System.Web.Extensions.dll')",
    "/reference:$(Join-Path $fw 'System.ServiceProcess.dll')",
    "/reference:$(Join-Path $fw 'System.IO.Compression.dll')",
    "/reference:$(Join-Path $fw 'System.IO.Compression.FileSystem.dll')",
    "/reference:$(Join-Path $fw 'System.Drawing.dll')",
    "/reference:$(Join-Path $fw 'System.Windows.Forms.dll')",
    "/reference:$(Join-Path $fw 'System.Xaml.dll')",
    "/reference:$(Join-Path $fw 'WPF\WindowsBase.dll')",
    "/reference:$(Join-Path $fw 'WPF\PresentationCore.dll')",
    "/reference:$(Join-Path $fw 'WPF\PresentationFramework.dll')"
) + $sources

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Compilation failed with exit code $LASTEXITCODE"
}

$appConfigSrc = Join-Path $root "app.config"
if (Test-Path $appConfigSrc) {
    Copy-Item -Path $appConfigSrc -Destination ($outExe + ".config") -Force
}

Write-Host "Build succeeded: $outExe"
