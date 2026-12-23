# Aurora Music for iOS

> 状态：**规划中（未开发）**

## 定位与技术路线

- **目标平台**：iOS 16+（iPhone / iPad）
- **版本与发布**：独立版本号（`apps/ios/VERSION`），独立构建与发布标签前缀 `ios-v*`
- **前端界面**：计划采用原生 SwiftUI（动态封面取色、深浅双主题、`MPNowPlayingInfoCenter` 锁屏与灵动岛/控制中心集成）
- **核心复用**：复用 `shared/` 中可导出为 Kotlin Multiplatform（KMP / XCFramework）的协议模型、歌词解析、一起听信令与 19 语 `i18n` 资源
- **音频引擎**：采用 AVFoundation / `AVAudioEngine`（按需扩展无损解码）实现原生后台播放与 AirPlay/CarPlay 集成
- **安全存储**：使用 iOS Keychain 加密凭据
