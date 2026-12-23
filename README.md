<div align="center">

<img src="apps/windows/winui/Assets/aurora.png" alt="Aurora Music" width="112" height="112" />

# Aurora Music

**A native, high-fidelity, privacy-focused multi-platform music player.**

[![Release](https://img.shields.io/github/v/release/Thalveron/Aurora-Music?style=flat-square&label=Release&color=22C55E)](https://github.com/Thalveron/Aurora-Music/releases)
[![Windows](https://img.shields.io/badge/Windows-WinUI%203%20%2B%20libmpv-0078D4?style=flat-square)](apps/windows)
[![Languages](https://img.shields.io/badge/Languages-19-6366F1?style=flat-square)](#supported-languages-19)
[![Together](https://img.shields.io/badge/Together%20Server-Go%20%2F%20Docker-00ADD8?style=flat-square)](together-server)
[![License](https://img.shields.io/badge/License-Apache--2.0-orange?style=flat-square)](LICENSE)

[Latest Release](https://github.com/Thalveron/Aurora-Music/releases/latest) · [Report an Issue](https://github.com/Thalveron/Aurora-Music/issues) · [Changelog](https://github.com/Thalveron/Aurora-Music/releases)

</div>

---

## Overview

Aurora Music is a modern desktop music player built for listeners who manage local lossless libraries alongside self-hosted music servers. It combines a native **WinUI 3 (.NET 8)** interface with an isolated **Kotlin/JVM + `libmpv`** audio engine, emphasizing audio fidelity, transport security, low resource overhead, and seamless cross-source playback.

## Key Features

- **Native WinUI 3 Interface & Dynamic Theming**
  - Borderless recessed desktop shell with automatic album-art palette extraction, dark/light themes, custom backdrop support, and **19 languages with instant live switching**.
- **High-Fidelity `libmpv` Audio Pipeline**
  - Powered by official `libmpv` C API bindings with WASAPI Shared & Exclusive output support (including automatic fallback), 10-band equalizer with anti-clipping headroom, gapless playback, adaptive buffering, and crossfade.
- **Unified Multi-Server & Local Library Management**
  - Connects simultaneously to **Subsonic / Navidrome / OpenSubsonic**, **Jellyfin**, **Emby**, and **Plex**, unified with local folders and offline caching.
  - Intelligent multi-version track collapsing with per-track manual quality memory, duplicate detection, listening statistics, recent playback history across all sources, and server-only playback scrobbling.
- **Hardened Transport & Credential Security**
  - Loopback-only (`127.0.0.1`) authenticated `ServerStreamProxy` enforcing strict JVM TLS certificate verification, header-based token delivery (`Authorization` / `X-Emby-Token` / `X-Plex-Token`), and redirect SSRF protection.
  - All server credentials and upload channel passwords (WebDAV, SFTP with SHA-256 TOFU host pinning, LAN-restricted SMB) are encrypted at rest via **Windows DPAPI** and redacted from diagnostic logs.
- **Listen Together (LAN Direct & Remote Server)**
  - **LAN Direct**: Zero-setup synchronized listening on the same local network with automatic discovery.
  - **Remote Server**: Pair with the standalone Go/Docker [`together-server`](together-server) for cross-network rooms and short-lived HMAC-signed guest media proxying.
- **Built-in Ambient Soundscape Mixer**
  - 10 ambient channels with bundled default recordings and posters, per-card custom audio override and one-click reset, independent audio mixing alongside music playback, and sleep timer integration.
- **Synchronized Lyrics & Desktop Overlay**
  - Multi-source lyrics (embedded tags, local `.lrc`, server lyrics, and HTTPS-enforced online lyric sources) with word-by-word karaoke sweep and a lockable, always-on-top desktop lyrics overlay.
- **Sandboxed Plugin Host (QuickJS)**
  - Isolated QuickJS runtime for community-provided online library plugins. **Aurora Music is a neutral plugin host and ships with zero built-in third-party scraper scripts.**

---

## Supported Languages (19)

Aurora Music includes full interface and installer localization across **19 languages** with instant live switching (no restart required):

| | | | |
|---|---|---|---|
| English (`en`) | Simplified Chinese (`zh-CN`) | Traditional Chinese — Taiwan (`zh-TW`) | Traditional Chinese — Hong Kong (`zh-HK`) |
| Japanese (`ja`) | Korean (`ko`) | German (`de`) | French (`fr`) |
| Spanish (`es`) | Italian (`it`) | Dutch (`nl`) | Polish (`pl`) |
| Portuguese — Brazil (`pt-BR`) | Portuguese — Portugal (`pt-PT`) | Russian (`ru`) | Ukrainian (`uk`) |
| Czech (`cs`) | Swedish (`sv`) | Hungarian (`hu`) | |

---

## Platform Architecture

This monorepo shares core domain boundaries while keeping each platform independently versioned, built, and released:

| Platform / Service | Directory | Status | Stack |
|---|---|---|---|
| **Windows (x64)** | [`apps/windows`](apps/windows) | Active | WinUI 3 (.NET 8) + Kotlin/JVM + `libmpv` |
| **Together Server** | [`together-server`](together-server) | Active | Go + Docker (room signaling & signed media proxy) |
| **macOS** | [`apps/macos`](apps/macos) | Planned | SwiftUI + Kotlin Core + `libmpv` (CoreAudio) |
| **Android** | [`apps/android`](apps/android) | Planned | Jetpack Compose + Shared Core + Media3 |
| **Android TV** | [`apps/android-tv`](apps/android-tv) | Planned | Compose for TV + Shared Core + Media3 |
| **iOS** | [`apps/ios`](apps/ios) | Planned | SwiftUI + Shared Core + AVFoundation |

---

## Download & Installation (Windows x64)

Download the latest self-contained installer (`Aurora-Music-x.y.z-windows-x64-setup.exe`) from [GitHub Releases](https://github.com/Thalveron/Aurora-Music/releases/latest).

- No separate Java, .NET Runtime, Windows App SDK, or `libmpv` installation is required.
- Installs per-user without requiring administrator privileges.
- Built-in updater (`Settings -> About`) verifies official SHA-256 checksums before performing in-place upgrades while preserving your library and settings.

---

## Building from Source (Windows)

### Prerequisites

- **Windows 10 / 11 (x64)**
- **JDK 21** and **Gradle 8.9+**
- **.NET 8 SDK** (with Windows App SDK / WinUI 3 workloads)
- **Python 3.9+** and **NSIS 3** (for building the installer)

### Build & Test

```powershell
# 1. Run Kotlin backend tests and package AuroraMusic.jar
cd apps\windows
.\gradlew.bat test jar

# 2. Build WinUI 3 client (Release x64)
cd winui
dotnet build Aurora.WinUI.csproj -c Release -p:Platform=x64

# 3. Build self-contained NSIS installer
cd ..
python packaging\package.py
```

---

## Deploying `together-server` (Optional)

To host public Listen Together rooms with temporary signed media proxying:

```bash
cd together-server
cp .env.example .env
# Edit .env and configure TOGETHER_PUBLIC_URL, SUBSONIC_BASE_URL, and TOGETHER_HMAC_SECRET
docker compose up -d --build
```

See [`together-server/README.md`](together-server/README.md) for deployment and reverse-proxy details.

---

## License

Licensed under the [Apache License 2.0](LICENSE). Third-party attributions and component licenses are listed in [NOTICE](NOTICE) and [`docs/DEPENDENCIES.md`](docs/DEPENDENCIES.md).
