#Requires -Version 5.1
<#
  Publishes the WinUI 3 client as a fully self-contained Windows x64 application.

  The published folder must contain:
    * the .NET 8 runtime (hostfxr/coreclr/System.*),
    * the Windows App SDK runtime (Microsoft.WindowsAppRuntime.* / Microsoft.ui.xaml.dll),
    * WinUI native dependencies,
  so a clean Windows 10/11 machine needs no .NET Desktop Runtime, Windows App Runtime
  installer, Visual C++ redistributable or developer SDK.

  Usage:
    powershell -ExecutionPolicy Bypass -File publish.ps1 [-Release]
#>
param(
    [switch]$Release,
    [string]$Output
)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$root = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $here))
$env:TEMP = Join-Path $root '.devtools\tmp\dsh'
$env:TMP = $env:TEMP
$env:DOTNET_CLI_HOME = Join-Path $root '.devtools\dotnet-home'
$env:NUGET_PACKAGES = Join-Path $root '.devtools\nuget'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$dotnet = Join-Path $root '.devtools\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) {
    $dotnet = (Get-Command dotnet.exe -ErrorAction Stop).Source
}
$configuration = if ($Release) { 'Release' } else { 'Debug' }
if (-not $Output) { $Output = Join-Path $here 'publish' }
New-Item -ItemType Directory -Force $env:TEMP, $env:DOTNET_CLI_HOME, $env:NUGET_PACKAGES, $Output | Out-Null

& $dotnet publish (Join-Path $here 'Aurora.WinUI.csproj') `
    -c $configuration -r win-x64 --self-contained true `
    -p:Platform=x64 `
    -p:WindowsPackageType=None `
    -p:WindowsAppSDKSelfContained=true `
    -p:PublishTrimmed=false `
    -p:PublishSingleFile=false `
    -p:PublishReadyToRun=false `
    -o $Output
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$builtPri = Join-Path $here ("bin\x64\" + $configuration + "\net8.0-windows10.0.19041.0\win-x64\AuroraWinUI.pri")
if (Test-Path $builtPri) {
    Copy-Item $builtPri (Join-Path $Output "AuroraWinUI.pri") -Force
}

# App-local MSVC runtime: clean Windows 10/11 does not ship the VC++ 2015-2022
# redistributable, and Windows App SDK/WinUI native DLLs link against it.
$vcRuntime = @("vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "msvcp140_1.dll", "msvcp140_2.dll", "concrt140.dll")
foreach ($name in $vcRuntime) {
    $source = Join-Path $env:SystemRoot ("System32\" + $name)
    if ((Test-Path $source) -and -not (Test-Path (Join-Path $Output $name))) {
        Copy-Item $source (Join-Path $Output $name) -Force
    }
}

$required = @(
    'AuroraWinUI.pri',
    'AuroraWinUI.exe',
    'hostfxr.dll',
    'coreclr.dll',
    'vcruntime140.dll',
    'msvcp140.dll',
    'System.Private.CoreLib.dll',
    'Microsoft.WindowsAppRuntime.Bootstrap.dll',
    'Microsoft.ui.xaml.dll'
)
$missing = $required | Where-Object { -not (Test-Path (Join-Path $Output $_)) }
if ($missing) {
    Write-Error ("Self-contained publish is missing: " + ($missing -join ', '))
    exit 1
}

Write-Host ("Self-contained WinUI publish: " + $Output)
Write-Host ("Files: " + (Get-ChildItem $Output -Recurse -File | Measure-Object).Count)
exit 0
