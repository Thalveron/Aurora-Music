# Aurora Music 项目规则（AGENTS.md）

## 多平台单仓库架构与开发状态

本仓库统一管理 Aurora Music 全平台客户端与配套服务端，遵循**核心代码复用、各平台独立版本与独立构建发布**原则：

- `apps/windows/`：**已实现（主线维护）** —— Windows 桌面端（WinUI 3 前端 `apps/windows/winui/` + 本地 JVM/Kotlin 后台 `apps/windows/src/main/kotlin/aurora/` + NSIS 打包 `apps/windows/packaging/`），独立版本文件 `apps/windows/VERSION`。
- `apps/macos/`：**规划中（占位）** —— 计划采用 SwiftUI 外壳复用 Kotlin 后台与 `libmpv`（CoreAudio）。
- `apps/android/`：**规划中（占位）** —— 计划采用 Jetpack Compose + `shared/` 核心 + Media3。
- `apps/android-tv/`：**规划中（占位）** —— 计划采用 Compose for TV，与 `apps/android` 共享核心与 Media3。
- `apps/ios/`：**规划中（占位）** —— 计划采用 SwiftUI + KMP 共享核心 + AVFoundation。
- `shared/`：**跨平台共享核心目录** —— 承接后续抽离的纯 Kotlin 跨平台业务模块（音乐服务器协议、QuickJS 插件沙箱、歌词解析、一起听协议、19 语 `i18n`）。
- `together-server/`：**可独立部署** —— 独立的「一起听」公网+局域网房间信令与单曲临时签名代理服务（Go / Docker）。

## 公共代码与多平台维护规则

1. **禁止复制整份 Windows 代码到其他平台目录**：新增平台时必须通过 `shared/` 复用协议模型、插件宿主、歌词解析、一起听与 `i18n` 资源，仅在各平台目录实现原生 UI 与极薄平台适配层（HTTP、安全存储、路径、播放引擎）。
2. **`shared/` 严禁引入平台专属依赖**：不得在跨平台共享层直接依赖 Win32/JNA、AWT/Swing、Windows 路径或特定 UI 框架；同时避免使用低版本 Android 缺失的 JDK 专属 API（如 `java.net.http`、`com.sun.net.httpserver`、`java.util.HexFormat`）。
3. **独立版本与独立发布**：每个平台在各自目录下维护独立的 `VERSION` 文件与构建配置，GitHub Releases 使用平台前缀标签（`win-v*`、`macos-v*`、`android-v*`、`tv-v*`、`ios-v*`、`together-v*`），互不阻塞发版。
4. **插件中立原则**：任何平台目录与 `shared/` 均不得内置第三方抓取音源插件源码或脚本。

## Windows 端严格约束（`apps/windows/`）

1. **禁止修改已封板的 `libmpv` 播放引擎核心内部实现**（`apps/windows/src/main/kotlin/aurora/MpvAudioEngine.kt` 等），只调用公开接口。
2. 异常必须走 `AppLogger` 落盘（`%LocalAppData%\AuroraMusic\Logs\`），禁止新增空 `catch {}` 或未保护 `async void`；日志严禁明文打印密码/Token/签名参数。
3. 所有 `ContentDialog` / `MenuFlyout` / `Flyout` / `ComboBox` / `ToolTip` 必须显式跟随应用内深浅色主题（不跟随 Windows 系统主题）。
4. 新增用户可见文案接 `T(...)` 并同步全部 19 种语言资源；切歌与播放控制必须走统一防抖/串行锁。
5. 修改后保持 Kotlin 与 WinUI 双 0 警告编译通过，不要顺手改动无关文件，严禁在仓库外创建备份或测试目录。

---

# Aurora Music — Agent Instructions

This file is binding for coding agents working on this repository.

1. Read and follow `docs/DEVELOPMENT-POLICY.md`. It is permanent project policy.
2. Real DAC bit-perfect, professional ASIO hardware, real DSD DAC and Native DSD/DoP hardware validation are **out of mandatory scope**. Do not create TODOs, blockers, release gates, or repeated status reports for them.
3. Do not ask the user to buy professional hardware, install extra virtual drivers, or change OS security settings.
4. Prefer software verification and silent automated tests. Never claim hardware verification from a software capture.
5. Use libmpv as the only Windows playback engine. Keep desktop installers below 200,000,000 bytes.
6. Hardware/diagnostic details belong in Advanced Diagnostics, not the main settings surface.
7. Keep the quality goals: audio fidelity, performance, low resource use, stability, reproducible verification.
8. Read `docs/TASKS.md` for current software work. Only software-verifiable tasks are mandatory.
9. Increment the patch number in `apps/windows/VERSION` for each Windows fix release. Build and verify the matching client, backend and installer before deployment.
