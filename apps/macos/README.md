# Aurora Music for macOS

> 状态：**规划中（未开发）**

## 定位与技术路线

- **目标平台**：macOS 13+（Apple Silicon `arm64` / Intel `x64`）
- **版本与发布**：独立版本号（`apps/macos/VERSION`），独立构建与 GitHub Release 标签前缀 `macos-v*`
- **前端界面**：计划采用原生 SwiftUI（无边框凹陷外壳、系统 `MPNowPlayingInfoCenter` 媒体集成、菜单栏托盘与 `NSPanel` 桌面歌词）
- **核心复用**：通过 JSON-Line IPC 复用 Kotlin/JVM 业务后台（曲库、Subsonic/Navidrome/Jellyfin/Plex、QuickJS 插件沙箱、在线歌词、一起听、`i18n` 19 种语言）
- **音频引擎**：复用 `AudioEngine` 接口契约，平台层适配 `libmpv.dylib` + CoreAudio
- **安全与路径**：使用 macOS Keychain 存储凭据，配置与缓存位于 `~/Library/Application Support/AuroraMusic`
