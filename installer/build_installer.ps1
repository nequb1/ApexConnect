$ErrorActionPreference = "Stop"

$instDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$root = Split-Path -Parent $instDir
$fw = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$csc = Join-Path $fw "csc.exe"

$buildDir = Join-Path $root "build"
$appExe = Join-Path $buildDir "ApexConnect.exe"
$appCfg = Join-Path $buildDir "ApexConnect.exe.config"
$iconPath = Join-Path $root "assets\ApexConnect.ico"

if (!(Test-Path $appExe) -or !(Test-Path $appCfg)) {
    & (Join-Path $root "build.ps1")
}

$setupCs = Join-Path $instDir "ApexConnectSetup.cs"
$setupManifest = Join-Path $instDir "installer.manifest"
$outSetup = Join-Path $buildDir "ApexConnectSetup.exe"

$cscArgs = @(
    "/nologo",
    "/target:winexe",
    "/platform:x64",
    "/optimize+",
    "/utf8output",
    "/win32manifest:$setupManifest",
    "/win32icon:$iconPath",
    "/resource:$iconPath,ApexConnect.ico",
    "/resource:$appExe,ApexConnect.exe",
    "/resource:$appCfg,ApexConnect.exe.config",
    "/out:$outSetup",
    "/reference:$(Join-Path $fw 'System.dll')",
    "/reference:$(Join-Path $fw 'System.Core.dll')",
    "/reference:$(Join-Path $fw 'Microsoft.CSharp.dll')",
    "/reference:$(Join-Path $fw 'System.Drawing.dll')",
    "/reference:$(Join-Path $fw 'System.Windows.Forms.dll')",
    "/reference:$(Join-Path $fw 'System.Xaml.dll')",
    "/reference:$(Join-Path $fw 'WPF\WindowsBase.dll')",
    "/reference:$(Join-Path $fw 'WPF\PresentationCore.dll')",
    "/reference:$(Join-Path $fw 'WPF\PresentationFramework.dll')",
    $setupCs
)

& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Installer compilation failed with exit code $LASTEXITCODE"
}

Write-Host "Installer build succeeded: $outSetup"
