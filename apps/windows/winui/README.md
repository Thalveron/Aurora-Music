# Aurora Music · WinUI 3 客户端（阶段 1）

Windows App SDK / WinUI 3 重写的桌面客户端。原生窗口管理、统一全局背景、主题资源与公共组件
在此目录实现；音频、曲库、服务器、队列和用户数据继续由 `desktop/src` 的 Kotlin 引擎提供。

架构与验证记录见 [`docs/WINUI3-ARCHITECTURE.md`](../../docs/WINUI3-ARCHITECTURE.md)。

## 开发构建

```powershell
# Kotlin 后端
powershell -ExecutionPolicy Bypass -File .\.devtools\build.ps1 jar
Copy-Item desktop\build\libs\AuroraMusic.jar D:\Aurora-Music\lib\AuroraMusic.jar -Force

# WinUI 客户端
powershell -ExecutionPolicy Bypass -File .\desktop\winui\build.ps1

# 运行（默认读取 D:\Aurora-Music 下的 runtime/lib/mpv/vlc）
powershell -ExecutionPolicy Bypass -File .\desktop\winui\run.ps1
```

`run.ps1` 通过 `AURORA_HOME` 指定已部署的引擎目录；生产打包时客户端位于该目录旁，
`BackendClient` 会自动向上查找 `runtime\bin\java.exe`。

## 目录

```
App.xaml                 应用与资源合并
Theme/AuroraTheme.xaml   全局颜色、字体、控件样式（唯一视觉令牌来源）
Controls/                NavItem / PageHeader / CoverFrame / SongRow 等公共组件
Services/                ThemePalettes / BackendClient（JVM JSON 行协议）
Views/                    CollectionView / SearchView / PlaylistsView 等功能页面\nMainWindow.xaml          壳层：原生标题栏、侧栏、页面区、播放栏
```

## 设计规则

- 全窗口只有一个背景层；标题栏、侧栏、正文、播放栏全部透明叠在其上。
- 页面不得设置自己的背景、外框、圆角大卡片或阴影。
- 仅设置页使用 `SettingsCardStyle` 半透明分组卡片。
- 新页面必须复用公共组件与主题资源，禁止复制导航、封面、歌曲行、标题实现。
- 窗口层已冻结为 WinUI 3 原生机制，不得回退到自绘边框/Compose 拖拽缩放。
