# Aurora Music for Android TV

> 状态：**规划中（未开发）**

## 定位与技术路线

- **目标平台**：Android TV / Google TV（客厅大屏与遥控器 D-Pad 交互）
- **版本与发布**：独立版本号（`apps/android-tv/VERSION`），独立构建与 GitHub Release 标签前缀 `tv-v*`
- **前端界面**：计划采用 Compose for TV（`androidx.tv`）构建 10-foot 焦点导航界面、大字号远距全屏逐字歌词与局域网扫码配对
- **核心复用**：与 `apps/android` 共享 Media3 播放引擎与 `shared/` 跨平台 Kotlin 核心（曲库、音乐服务器、插件沙箱、一起听与 19 语 `i18n` JSON），仅独立实现 TV 端大屏交互 UI
