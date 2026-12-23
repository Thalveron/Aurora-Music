# Aurora Music Shared Core (`shared/`)

> 状态：**架构边界已规划（随新平台启动按需渐进抽离，不影响现有 `apps/windows`）**

## 定位与复用原则

本目录用于存放跨平台可复用的核心业务逻辑与公共资源，避免在 Windows、macOS、Android、Android TV、iOS 之间重复开发：

- **统一协议与数据模型**：Subsonic / Navidrome / Jellyfin / Plex 客户端、曲库与队列模型、一起听（LAN + `together-server`）协议；
- **插件宿主核心**：基于 `quickjs-kt` 的隔离沙箱与多协议适配层（**声明：永不内置任何第三方音源插件或抓取脚本**）；
- **歌词解析与匹配**：多源歌词检索、优先级合并与 LRC / 逐字时间轴解析；
- **多语言资源**：19 种语言 `i18n/*.json` 键值字典。

## 平台适配边界

`shared/` 中严禁直接依赖 Win32/JNA、AWT/Swing、Windows 路径或特定桌面 UI 框架；所有平台差异必须通过极薄接口注入：

1. `PlatformHttp`（桌面端 `java.net.http`，移动端 `OkHttp` / `URLSession`）
2. `SecureStore`（Windows DPAPI / macOS & iOS Keychain / Android Keystore）
3. `PlatformPaths`（各平台标准配置、缓存、日志与封面目录）
4. `AudioEngine`（Windows & macOS `libmpv` / Android & TV `Media3` / iOS `AVFoundation`）
