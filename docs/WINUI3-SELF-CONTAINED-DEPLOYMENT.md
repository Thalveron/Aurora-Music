# WinUI 3 self-contained deployment

This is the permanent release contract for the Windows client. A release must run on a
clean Windows 10/11 x64 installation without .NET Desktop Runtime, Windows App Runtime,
Visual C++ Redistributable, JDK, VLC or any developer SDK installed.

## Build configuration

`desktop/winui/Aurora.WinUI.csproj` must keep:

```xml
<WindowsPackageType>None</WindowsPackageType>
<SelfContained>true</SelfContained>
<WindowsAppSDKSelfContained>true</WindowsAppSDKSelfContained>
<RuntimeIdentifier>win-x64</RuntimeIdentifier>
<PublishTrimmed>false</PublishTrimmed>
<PublishSingleFile>false</PublishSingleFile>
```

The published folder must contain at least:

- `AuroraWinUI.exe` and `AuroraWinUI.pri`
- `hostfxr.dll`, `coreclr.dll`, `System.Private.CoreLib.dll`
- `Microsoft.WindowsAppRuntime.Bootstrap.dll`, `Microsoft.WindowsAppRuntime.dll`
- `Microsoft.ui.xaml.dll`, `Microsoft.UI.Xaml.Controls.dll`
- `vcruntime140.dll`, `msvcp140.dll`

`desktop/winui/publish.ps1` performs the publish and fails the build if any of those files
is missing. It also copies the application PRI (required by compiled XAML) and the
app-local MSVC runtime.

## Installer

`desktop/packaging/package.py` publishes the WinUI client into
`desktop/build/winui-publish`, copies it to `Aurora Music/winui` in the payload, and builds
the NSIS installer. Shortcuts and the finish-page launch action start:

```text
<install>\winui\AuroraWinUI.exe
```

The Java runtime, `lib/AuroraMusic.jar`, `mpv` and `vlc` remain bundled because they are the
backend/audio engine, not user-installed prerequisites. `AuroraWinUI.exe` locates its parent
installation directory for those components.

## Verification gate

A release is not shippable until the installer has been run on a clean Windows 10 and a
clean Windows 11 environment with no .NET/Windows App Runtime/VC++ runtime installed, and
the player starts and opens its main window. The clean-system test must record:

- `dotnet` absent (or no .NET Desktop Runtime listed)
- installer exit code 0
- installed `winui\AuroraWinUI.exe` exists
- app process alive and a main window shown

The current build has passed the self-contained publish and direct launch test with
`DOTNET_ROOT` removed; the clean Windows Sandbox installer test is still failing with
installer exit code 2 and must be fixed before calling the release verified.
