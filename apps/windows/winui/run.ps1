param([string]$AuroraHome = $env:AURORA_HOME)
if (-not $AuroraHome) { $AuroraHome = Join-Path $PSScriptRoot 'publish' }
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$root = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $here))
$env:DOTNET_ROOT = Join-Path $root '.devtools\dotnet'
$env:AURORA_HOME = $AuroraHome
$exe = Join-Path $here 'bin\x64\Debug\net8.0-windows10.0.19041.0\win-x64\AuroraWinUI.exe'
if (-not (Test-Path $exe)) { throw "Build the client first: apps\windows\winui\build.ps1" }
if (-not (Test-Path (Join-Path $AuroraHome 'runtime\bin\java.exe'))) {
    throw "Aurora engine not found under $AuroraHome (expected runtime\bin\java.exe)."
}
Start-Process -FilePath $exe
Write-Output "started $exe with AURORA_HOME=$AuroraHome"
