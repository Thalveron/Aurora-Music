# Aurora Music for Android

> 状态：**规划中（未开发）**

## 定位与技术路线

- **目标平台**：Android 8.0+（手机 / 平板）
- **版本与发布**：独立版本号（`apps/android/VERSION`），独立构建与 GitHub Release 标签前缀 `android-v*`
- **前端界面**：计划采用 Jetpack Compose（动态封面取色、深浅双主题、单手交互与系统通知栏/锁屏媒体控制）
- **核心复用**：复用 `shared/` 跨平台 Kotlin 核心（音乐服务器协议、QuickJS 插件沙箱 `quickjs-kt`、歌词匹配、一起听协议与 19 语 `i18n` JSON），HTTP 层通过 `OkHttp` 适配
- **音频引擎**：采用 AndroidX Media3（ExoPlayer + `MediaLibraryService`）实现 `AudioEngine` 契约，原生支持无损格式、蓝牙切歌与后台音频焦点管理
- **安全存储**：使用 Android Keystore 加密本地服务器凭据
