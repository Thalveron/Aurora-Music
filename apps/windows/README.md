# Aurora Music for Windows (x64)

Self-contained Windows 10/11 (x64) desktop client powered by **WinUI 3 (.NET 8)**, a local **Kotlin/JVM** backend, and **libmpv**.

## Highlights

- **Audio Engine**: Official `libmpv` C API integration with WASAPI Shared/Exclusive output, automatic shared fallback, 10-band equalizer, gapless playback, crossfade, and adaptive streaming buffers.
- **Music Sources**: Local libraries (`FLAC`, `MP3`, `M4A`, `ALAC`, `WAV`, `AIFF`, `APE`, `OGG`, `OPUS`, `WMA`, `DSF`, `DFF`, `WV`), Subsonic / Navidrome / OpenSubsonic, Jellyfin, Emby, Plex, internet radio/podcasts, and optional QuickJS plugins.
- **Security**:
  - Loopback-only `ServerStreamProxy` enforcing JVM TLS certificate verification and header-based token delivery.
  - Windows DPAPI encryption for all saved server and upload channel credentials.
  - HTTPS enforcement for public servers, custom lyric sources, and update manifests (verified via SHA-256).
  - SSRF-guarded artwork loader and path-traversal-proof caching and ambient audio overrides.
- **Features**: Multi-version track merging with per-track quality memory, Listen Together (LAN Direct + remote server), built-in 10-channel Ambient soundscape mixer, synchronized word-by-word lyrics & desktop overlay, listening statistics, and 19 UI languages.

## Build & Packaging

```powershell
# Run backend unit tests and build AuroraMusic.jar
.\gradlew.bat test jar

# Build WinUI 3 frontend (Release x64)
cd winui
.\build.ps1 -Release

# Package self-contained NSIS installer (Windows x64)
cd ..
python packaging\package.py
```

The installer bundles a minimal `jlink` JDK 21 runtime, self-contained .NET 8 / Windows App SDK runtime, and `libmpv`, requiring no external runtime dependencies or administrator privileges.

## License

See repository root [LICENSE](../../LICENSE) and [NOTICE](../../NOTICE).
