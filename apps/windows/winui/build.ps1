param([switch]$Release)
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
$configuration = if ($Release) { 'Release' } else { 'Debug' }
New-Item -ItemType Directory -Force $env:TEMP, $env:DOTNET_CLI_HOME, $env:NUGET_PACKAGES | Out-Null
& $dotnet build (Join-Path $here 'Aurora.WinUI.csproj') -c $configuration -p:Platform=x64
exit $LASTEXITCODE
