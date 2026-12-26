"""Build the Windows x64 installer. Requires Python 3.9+, NSIS 3 and JDK 21."""
import datetime
import hashlib
import json
import os
import re
from pathlib import Path
import shutil
import struct
import subprocess
import tempfile
import urllib.request
import zipfile

ROOT = Path(__file__).resolve().parents[1]
REPO_ROOT = ROOT.parents[1]
BUILD = ROOT / "build"
OUT = Path(os.environ.get("AURORA_OUT", str(REPO_ROOT.parent)))
VERSION = (ROOT / "VERSION").read_text().strip()
NSIS = os.environ.get("MAKENSIS", "makensis")
CSC = os.environ.get("CSC", r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe")
DOTNET = os.environ.get("DOTNET", str(REPO_ROOT / ".devtools" / "dotnet" / "dotnet.exe"))
ARCHIVES = {
    "jre": ("https://github.com/adoptium/temurin21-binaries/releases/download/jdk-21.0.13.1%2B2/"
            "OpenJDK21U-jre_x64_windows_hotspot_21.0.13.1_2.zip",
            "e15ee1e54a5a3b38027a09cedfa87bc3348d7dd3ce50866dd3d9671d7fffc6c1"),
}
SOURCE_DATE_EPOCH = int(os.environ.get("SOURCE_DATE_EPOCH", "1764374400"))  # 2026-11-29T00:00:00Z


def pin_pe_timestamp(path):
    """Pin the installer's PE TimeDateStamp; NSIS writes the current time otherwise."""
    data = bytearray(path.read_bytes())
    if len(data) < 0x40 or data[:2] != b"MZ":
        return
    offset = struct.unpack_from("<I", data, 0x3C)[0]
    if offset + 12 > len(data) or data[offset:offset + 4] != b"PE\0\0":
        return
    struct.pack_into("<I", data, offset + 8, SOURCE_DATE_EPOCH)
    path.write_bytes(data)
# Windows App SDK ships optional AI/ML, WPF and debug-only binaries that this
# WinUI-only client never loads. Keep every WinUI/XAML, Win2D, WinForms, .NET
# runtime and VC runtime file. Each removal below was smoke-tested against the
# real client (startup, all main pages, settings, local playback).
WINUI_PRUNE_PATTERNS = [
    "onnxruntime*.dll",
    "DirectML.dll",
    "Microsoft.ML.OnnxRuntime.dll",
    "Microsoft.Windows.AI.*",
    "Microsoft.Windows.Workloads*",
    "workloads*.json",
    "Microsoft.Windows.Widgets*",
    "PresentationFramework*.dll",
    "PresentationCore.dll",
    "PresentationUI.dll",
    "PresentationNative_cor3.dll",
    "ReachFramework.dll",
    "WindowsBase.dll",
    "wpfgfx_cor3.dll",
    "System.Windows.Presentation.dll",
    "System.Xaml.dll",
    "System.Printing.dll",
    "System.Windows.Controls.Ribbon.dll",
    "System.Windows.Forms.Design*.dll",
    "Microsoft.DiaSymReader.Native.amd64.dll",
    "mscordaccore*.dll",
    "mscordbi.dll",
    "AuroraWinUI.pdb",
]
WINUI_PRUNE_DIRS = ["NpuDetect"]
# Recursive prune patterns for debug symbols, XML docs, and orphaned satellite
# resource DLLs whose parent WPF/Designer assemblies were already pruned above.
WINUI_PRUNE_RECURSIVE_PATTERNS = [
    "*.pdb",
    "*.xml",
    "PresentationFramework.resources.dll",
    "PresentationCore.resources.dll",
    "PresentationUI.resources.dll",
    "ReachFramework.resources.dll",
    "WindowsBase.resources.dll",
    "System.Xaml.resources.dll",
    "System.Windows.Controls.Ribbon.resources.dll",
    "System.Windows.Forms.Design.resources.dll",
    "System.Windows.Input.Manipulations.resources.dll",
    "WindowsFormsIntegration.resources.dll",
    "Microsoft.VisualBasic.Forms.resources.dll",
]

# The WinUI client talks to the headless Kotlin backend (coroutines, serialization,
# JNA for libmpv/DPAPI, JSch for SFTP, and jaudiotagger for audio tags).
BACKEND_LIB_PREFIXES = [
    "AuroraMusic.jar",
    "annotations-",
    "jaudiotagger-",
    "jna-",
    "jsch-",
    "kotlin-stdlib",
    "kotlinx-",
    "okhttp-",
    "okio-",
    "quickjs-",
    "jsoup-",
]

JLINK_MODULES = ",".join([
    "java.base", "java.desktop", "java.instrument", "java.logging",
    "java.net.http", "java.security.jgss", "jdk.httpserver",
    "jdk.management", "jdk.unsupported", "jdk.charsets", "jdk.crypto.ec",
    "jdk.crypto.mscapi", "jdk.localedata", "jdk.zipfs",
])
JLINK_LOCALES = "en,zh,de,fr,ru,es,pt,ja,ko,nl,it,pl,uk,cs,hu,sv"



def prune_winui(root):
    """Remove optional Windows App SDK AI/WPF/debug files not used by this client."""
    removed = 0
    freed = 0
    for pattern in WINUI_PRUNE_PATTERNS:
        for path in list(root.glob(pattern)):
            if path.is_file():
                freed += path.stat().st_size
                path.unlink()
                removed += 1
    for pattern in WINUI_PRUNE_RECURSIVE_PATTERNS:
        for path in list(root.rglob(pattern)):
            if path.is_file():
                freed += path.stat().st_size
                path.unlink()
                removed += 1
    for name in WINUI_PRUNE_DIRS:
        path = root / name
        if path.is_dir():
            freed += sum(item.stat().st_size for item in path.rglob("*") if item.is_file())
            shutil.rmtree(path)
            removed += 1
    print(f"WinUI prune: {removed} entries, {freed / 1024 / 1024:.1f} MiB")


def prune_backend_libs(lib):
    """Keep only jars the headless backend actually needs (no Compose UI jars)."""
    removed = 0
    freed = 0
    for jar in list(lib.glob("*.jar")):
        if not any(jar.name.startswith(prefix) for prefix in BACKEND_LIB_PREFIXES):
            freed += jar.stat().st_size
            jar.unlink()
            removed += 1
    print(f"backend lib prune: {removed} jars, {freed / 1024 / 1024:.1f} MiB")


def fetch(name):
    url, checksum = ARCHIVES[name]
    folder = BUILD / "downloads"
    folder.mkdir(parents=True, exist_ok=True)
    archive = folder / (name + ".zip")
    if not archive.exists():
        with tempfile.NamedTemporaryFile(dir=folder, delete=False) as tmp:
            with urllib.request.urlopen(url, timeout=90) as response:
                shutil.copyfileobj(response, tmp)
        Path(tmp.name).replace(archive)
    if hashlib.sha256(archive.read_bytes()).hexdigest() != checksum:
        raise ValueError(f"Checksum mismatch; delete {archive} before retrying")
    return archive


def extract(archive, dest):
    with zipfile.ZipFile(archive) as src:
        for f in src.infolist():
            if f.is_dir():
                continue
            path = dest.joinpath(*Path(f.filename).parts[1:])
            if not path.resolve().is_relative_to(dest.resolve()):
                raise ValueError("Unexpected archive path")
            path.parent.mkdir(parents=True, exist_ok=True)
            with src.open(f) as reader, path.open("wb") as writer:
                shutil.copyfileobj(reader, writer)


def nsis(script, **defines):
    prefix = "/" if os.name == "nt" else "-"
    subprocess.run([NSIS, prefix + "V2", prefix + "INPUTCHARSET", "UTF8", *(f"{prefix}D{k}={v}" for k,v in defines.items()),
                    str(ROOT / "packaging" / script)], check=True)


def prune_releases(directory, keep):
    pattern = r"Aurora-Music-[0-9]+\.[0-9]+\.[0-9]+-windows-x64(?:-setup\.exe|\.zip)(?:\.sha256)?"
    for path in directory.iterdir():
        if path.name != keep and re.fullmatch(pattern, path.name) and path.is_file():
            path.unlink()


def runtime_image(dest):
    """Create a minimal JRE with jlink.

    The full Temurin JRE is 145 MiB; the backend needs a small, fixed module set.
    All supported UI locales are retained, so language switching and localized
    date/number formatting keep working.
    """
    jdk = Path(os.environ.get("JAVA_HOME", str(REPO_ROOT / ".devtools" / "jdk21")))
    jlink = jdk / "bin" / ("jlink.exe" if os.name == "nt" else "jlink")
    if not jlink.exists():
        raise FileNotFoundError(f"jlink not found at {jlink}; JDK 21 is required")
    if dest.exists():
        shutil.rmtree(dest)
    subprocess.run([
        str(jlink),
        f"--add-modules={JLINK_MODULES}",
        f"--include-locales={JLINK_LOCALES}",
        "--strip-debug",
        "--no-man-pages",
        "--no-header-files",
        "--compress=2",
        "--output", str(dest),
    ], check=True)
    print(f"jlink runtime: {sum(p.stat().st_size for p in dest.rglob('*') if p.is_file()) / 1024 / 1024:.1f} MiB")


def publish_winui():
    """Publish the WinUI client with its own .NET 8, Windows App SDK and VC runtime."""
    target = BUILD / "winui-publish"
    if target.exists():
        shutil.rmtree(target)
    env = os.environ.copy()
    env["TEMP"] = str(REPO_ROOT / ".devtools" / "tmp" / "dsh")
    env["TMP"] = env["TEMP"]
    env["DOTNET_CLI_HOME"] = str(REPO_ROOT / ".devtools" / "dotnet-home")
    env["NUGET_PACKAGES"] = str(REPO_ROOT / ".devtools" / "nuget")
    env["DOTNET_NOLOGO"] = "1"
    env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
    Path(env["TEMP"]).mkdir(parents=True, exist_ok=True)
    subprocess.run([
        DOTNET, "publish", str(ROOT / "winui" / "Aurora.WinUI.csproj"),
        "-c", "Release", "-r", "win-x64", "--self-contained", "true",
        "-p:NuGetAudit=false", "-p:Platform=x64", "-p:WindowsPackageType=None",
        "-p:WindowsAppSDKSelfContained=true", "-p:PublishTrimmed=false",
        "-p:PublishSingleFile=false", "-p:PublishReadyToRun=false",
        "-o", str(target),
    ], cwd=REPO_ROOT, env=env, check=True)
    built_pri = ROOT / "winui" / "bin" / "x64" / "Release" / "net8.0-windows10.0.19041.0" / "win-x64" / "AuroraWinUI.pri"
    if built_pri.exists():
        shutil.copy2(built_pri, target / "AuroraWinUI.pri")
    system32 = Path(os.environ.get("SystemRoot", r"C:\Windows")) / "System32"
    for name in ("vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll",
                 "msvcp140_1.dll", "msvcp140_2.dll", "concrt140.dll"):
        source = system32 / name
        if source.exists() and not (target / name).exists():
            shutil.copy2(source, target / name)
    prune_winui(target)
    required = ["AuroraWinUI.exe", "AuroraWinUI.pri", "hostfxr.dll", "coreclr.dll",
                "Microsoft.WindowsAppRuntime.Bootstrap.dll", "Microsoft.ui.xaml.dll",
                "vcruntime140.dll", "msvcp140.dll"]
    missing = [name for name in required if not (target / name).exists()]
    if missing:
        raise ValueError("Self-contained WinUI publish is missing: " + ", ".join(missing))
    return target


def build_update_banner(work, icon):
    """Compile the Per-Monitor V2 DPI-aware WinForms update banner helper (~18 KiB)."""
    if not Path(CSC).is_file():
        raise FileNotFoundError(f"C# compiler not found at {CSC}; .NET Framework 4.x csc.exe is required")
    banner_exe = work / "AuroraUpdateBanner.exe"
    subprocess.run([
        CSC,
        "/nologo",
        "/target:winexe",
        "/optimize+",
        "/utf8output",
        f"/out:{banner_exe}",
        f"/win32icon:{icon}",
        f"/win32manifest:{ROOT / 'packaging' / 'UpdateBanner.manifest'}",
        "/reference:System.dll",
        "/reference:System.Drawing.dll",
        "/reference:System.Windows.Forms.dll",
        str(ROOT / "packaging" / "UpdateBanner.cs"),
    ], check=True)
    pin_pe_timestamp(banner_exe)
    print(f"update banner helper: {banner_exe.stat().st_size / 1024:.1f} KiB")
    return banner_exe


def package():
    gradle_cmd = os.environ.get("GRADLE_BIN", str(ROOT / ("gradlew.bat" if os.name == "nt" else "gradlew")))
    subprocess.run([gradle_cmd, "--no-daemon", "--console=plain", "-PwindowsX64", "installDist"], cwd=ROOT, check=True)
    winui = publish_winui()
    OUT.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=BUILD) as work:
        work = Path(work)
        app = work / "Aurora Music"
        shutil.copytree(BUILD / "install/AuroraMusic/lib", app / "lib")
        prune_backend_libs(app / "lib")
        shutil.copytree(winui, app / "winui")
        shutil.copytree(ROOT / "winui", app / "source/desktop/winui", ignore=shutil.ignore_patterns("bin", "obj", "publish", ".vs", "*.user", "*.mp3", "*.wav", "*.ogg", "*.flac"))
        for pattern in ("AuroraMusic.jar", "jna-platform-*.jar", "jsch-*.jar", "okhttp-*.jar", "okio-*.jar"):
            if not list((app / "lib").glob(pattern)):
                raise ValueError(f"Missing backend dependency: {pattern}")
        shutil.copytree(ROOT / "mpv", app / "mpv")
        licenses = app / "licenses"
        licenses.mkdir(parents=True, exist_ok=True)
        for name in ("OPUS-LICENSE.txt", "FFMPEG-LICENSE.txt", "ASIO-LICENSE.txt", "SOXR-LICENSE.txt", "MPV-LICENSE.txt", "MPV-SOURCE.txt", "LGPL-3.0.txt"):
            shutil.copy2(ROOT / "native/third_party" / name, licenses / name)
        runtime_image(app / "runtime")
        for name in ("LICENSE","NOTICE"):
            shutil.copy2(REPO_ROOT / name, app / name)
        shutil.copy2(ROOT / "README.md", app / "README.txt")
        # Ship our matching preferred source and build scripts, not the user's library or build cache.
        src = app / "source/desktop"
        for name in ("src", "gradle", "packaging"):
            shutil.copytree(ROOT / name, src / name, ignore=shutil.ignore_patterns("native", "__pycache__", "test", "default-background.png", "studio.bmp", "header.bmp"))
        for name in ("gradlew","gradlew.bat","settings.gradle.kts","build.gradle.kts","README.md","VERSION"):
            shutil.copy2(ROOT / name, src / name)
        for name in ("LICENSE","NOTICE"):
            shutil.copy2(REPO_ROOT / name, src.parent / name)
        icon = work / "Aurora.ico"
        source_ico = ROOT / "winui/Assets/aurora.ico"
        if source_ico.is_file():
            shutil.copy2(source_ico, icon)
        else:
            png = (ROOT / "src/main/resources/aurora.png").read_bytes()
            w,h = struct.unpack(">II", png[16:24])
            if max(w,h) > 256:
                raise ValueError("Icon must be at most 256 px")
            icon.write_bytes(struct.pack("<HHHBBBBHHII",0,1,1,w % 256,h % 256,0,0,1,32,len(png),22) + png)
        # No launcher exe in the install root: shortcuts start the bundled JVM directly,
        # which avoids antivirus heuristics blocking the extraction of a fresh exe.
        shutil.copy2(icon, app / "aurora.ico")
        paths = sorted(app.rglob("*"))
        manifest = work / "remove.nsh"
        def target(path):
            return str(path.relative_to(app)).replace("/", "\\").replace("$", "$$")
        manifest.write_text("\n".join(f'Delete "$INSTDIR\\{target(p)}"' for p in paths if p.is_file()) +
                            "\n" + "\n".join(f'RMDir "$INSTDIR\\{target(p)}"' for p in reversed(paths) if p.is_dir()),
                            encoding="utf-8-sig")
        setup = OUT / f"Aurora-Music-{VERSION}-windows-x64-setup.exe"
        with zipfile.ZipFile(app / "lib/AuroraMusic.jar") as backend:
            if f"Implementation-Version: {VERSION}" not in backend.read("META-INF/MANIFEST.MF").decode().splitlines():
                raise ValueError("Backend version mismatch")
        if not (app / "mpv/libmpv-2.dll").is_file():
            raise ValueError("Missing libmpv")
        banner_exe = build_update_banner(work, icon)
        nsis("installer.nsi", OUTPUT=setup, ICONFILE=icon, BANNEREXE=banner_exe, PAYLOAD=app, REMOVEFILES=manifest, VERSION=VERSION)
        pin_pe_timestamp(setup)
        if setup.stat().st_size >= 200_000_000:
            raise ValueError("Installer exceeds the 200 MB limit")
        installer_bytes = setup.stat().st_size
        installer_sha256 = hashlib.sha256(setup.read_bytes()).hexdigest()
        release = {"product":"aurora-music-windows-x64", "version":VERSION, "bytes":installer_bytes,
                   "sha256":installer_sha256}
        manifest = OUT / "windows-x64.json"
        manifest.write_text(json.dumps(release, indent=2) + "\n", encoding="utf-8")

        # Sync repository updates/windows.json with the freshly built installer's sizeBytes and sha256.
        updates_manifest_path = REPO_ROOT / "updates" / "windows.json"
        if updates_manifest_path.is_file():
            upd = json.loads(updates_manifest_path.read_text(encoding="utf-8"))
        else:
            upd = {"schemaVersion": 1, "platform": "windows", "enabled": True, "status": "active"}
        primary_manifest_url = "https://raw.githubusercontent.com/Thalveron/Aurora-Music/main/updates/windows.json"
        gh_proxy_prefix = "https://gh-proxy.com/"
        download_url = f"https://github.com/Thalveron/Aurora-Music/releases/download/v{VERSION}/{setup.name}"
        upd["version"] = VERSION
        upd["releaseDate"] = datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        upd["checkEndpoints"] = {
            "primary": primary_manifest_url,
            "accelerated": [gh_proxy_prefix + primary_manifest_url],
        }
        packages = upd.setdefault("packages", {})
        x64 = packages.setdefault("x64", {})
        x64["enabled"] = True
        x64["installerType"] = "nsis-setup-exe"
        x64["fileName"] = setup.name
        x64["downloadUrl"] = download_url
        x64["fallbackUrls"] = []
        x64["acceleratedUrls"] = [gh_proxy_prefix + download_url]
        x64["sizeBytes"] = installer_bytes
        x64["sha256"] = installer_sha256
        updates_manifest_path.write_text(json.dumps(upd, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        print(setup)


if __name__ == "__main__":
    package()
