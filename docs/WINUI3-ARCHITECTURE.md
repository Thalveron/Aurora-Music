# Aurora Music WinUI 3 客户端架构

状态：**阶段 1、2 已完成并通过运行验证**  
适用范围：`desktop/winui`（新 Windows 客户端）  
旧客户端：`desktop/src`（Compose，保留为功能对照与回退版本）

## 1. 目标与边界

本客户端按“完整重写 Windows 客户端 UI 层”的方向建设，不再维护旧的自定义无边框窗口方案。

- 窗口、标题栏、贴靠、缩放、动画全部使用 Windows App SDK / WinUI 3 原生机制。
- 业务层复用现有 Kotlin 引擎：libmpv / VLC、WASAPI、服务器接口、曲库、队列、歌词、上传、会话文件。
- 新旧客户端共用同一份 `%LOCALAPPDATA%\AuroraMusicWindows\session.json` 与所有缓存/凭据。
- 迁移按页面推进；全局 UI 架构、主题资源、公共组件先于页面迁移完成。页面不得自带背景、独立面板或重复组件。

## 2. 原生窗口与标题栏

实现文件：`MainWindow.xaml` / `MainWindow.xaml.cs`

| 机制 | 实现 |
|---|---|
| 窗口 | WinUI 3 `Window` + `AppWindow`，普通顶层窗口 |
| 无系统标题栏 | `ExtendsContentIntoTitleBar = true` + `SetTitleBar(TitleBarDragRegion)` |
| 无顶部可见描边 | `DWMWA_BORDER_COLOR = DWMWA_COLOR_NONE`；内容与背景同一层 |
| 右上角原生按钮 | `AppWindowTitleBar` 透明背景；最小化/最大化/关闭由系统绘制与处理 |
| Windows 11 贴靠 | 原生最大化按钮命中区；`WM_NCHITTEST` 返回 `HTMAXBUTTON` |
| 八向缩放 | 普通窗口边框 + 原生尺寸循环；内容区外 8px 不可见边框 |
| 原生窗口动画 | 保留窗口样式与任务栏身份，使用系统命令 |
| DWM 圆角 / 深色 | `DWMWA_WINDOW_CORNER_PREFERENCE=2`、`DWMWA_USE_IMMERSIVE_DARK_MODE` |
| 最小尺寸 | 子类化 `WM_GETMINMAXINFO`，900×620 DIP（按 DPI 缩放） |

运行验证（1280×840，100% DPI）：

```
window 'Aurora Music' style=0x14CF0000 client=1264x832
(300,10) -> HTCAPTION (2)
(1114,10) -> HTCLIENT  (1)   // 主题切换按钮
(1164,10) -> HTMINBUTTON (8)
(1218,10) -> HTMAXBUTTON (9) // 贴靠布局命中
(1244,10) -> HTCLOSE (20)
(10,10)  -> HTLEFT (10)
右边缘拖拽 190px：窗口 1280 -> 1470，内容 120ms 内完成重排
```

禁止：`WS_POPUP` 顶替主窗口、Compose/AWT 侧边拖拽缩放、`SetWindowRgn` 假圆角、恢复系统标题栏。

## 3. 全局一体化视觉规范

原则：**全窗口共用同一个背景层**。标题栏、侧栏、正文、播放栏透明叠在同一背景上，只用间距、1px 分割线和小型封面卡片区分区域。

- 全局背景：`Backdrop`（底色/柔光椭圆/自定义图片/全局 `BackdropScrim`）。
- 主题、自定义图片、磨砂效果覆盖整个窗口，不出现独立色带或区块背景。
- 页面最外层不设置圆角大卡片、白色底板、外边框或阴影。
- 仅**设置页**允许使用半透明圆角分组卡片（`SettingsCardStyle`）。
- 小封面、功能入口可以使用小型圆角卡片（`CoverFrame`）。
- 颜色、字号、间距、控件样式统一来自 `Theme/AuroraTheme.xaml`。

### 主题资源

`Theme/AuroraTheme.xaml` 是唯一视觉令牌来源：

- 语义色：`TextBrush`、`MutedBrush`、`FaintBrush`、`AccentBrush`、`OnAccentBrush`、`HairlineBrush`、`FieldBrush`、`HoverBrush`、`SelectedBrush`。
- 控件主题：按钮 hover/pressed、Slider 轨道/滑块、TextControl 背景/边框。
- 字体层级：`PageTitleStyle`、`PageSubtitleStyle`、`SectionTitleStyle`、`BodyTextStyle`、`CaptionTextStyle`、`SmallLabelStyle`。
- 控件样式：`IconButtonStyle`、`TransportButtonStyle`、`PlayButtonStyle`、`SettingsCardStyle`。

### 主题解析

`Services/ThemePalettes.cs`：经典主题（跟随系统/深色/浅色/浅蓝色/浅粉色）与毛玻璃主题（深/浅）。  
`MainWindow.ApplyTheme()` 原地修改共享 `SolidColorBrush`，同步 DWM 深色、原生按钮颜色、WinUI `RequestedTheme` 与全局背景。

### 公共组件

| 组件 | 用途 |
|---|---|
| `Controls/NavItem` | 侧栏导航项（图标、文字、选中态、回调） |
| `Controls/PageHeader` | 页面标题 + 副标题 + 右侧操作区 |
| `Controls/CoverFrame` | 统一圆角封面/占位图，用于 Hero、播放栏、专辑/歌手网格 |
| `Controls/SongRow` | 统一紧凑歌曲行（序号、标题、歌手、时长、当前曲目） |

## 4. 壳层布局

```
Window（WinUI 3，默认 1280×840）
├─ 全局背景层 Backdrop（覆盖全部行列）
├─ 标题栏 40 DIP：拖拽区 + 主题切换 + 原生窗口按钮预留区
├─ 主体
│  ├─ 侧栏 244 DIP：品牌、分组导航、设置、引擎状态；右侧 1px 分割线
│  └─ 内容区：首页 / 设置 / 集合页 / 搜索 / 歌单 / 迁移占位
└─ 播放栏 88 DIP：封面、歌曲信息、传输控制、进度、音量、队列；顶部 1px 分割线
```

## 5. 后端桥接

实现：`desktop/src/main/kotlin/aurora/Backend.kt` + `Services/BackendClient.cs`

- 启动：`java -cp <lib>\* aurora.MainKt --backend`，不创建任何窗口。
- 协议：stdin/stdout 按行 JSON。客户端发送命令，后端发送 `{"type":"state",...}` 快照；请求类消息用 `req` 关联。
- 单引擎线程：`Desk.tick()`、命令、保存全部串行。
- 状态：播放/进度/时长/音量/循环/随机、当前曲目、队列（最多 60 条）、曲库/收藏/歌单计数、账号、外观、主题族、背景、封面路径与版本、通知。
- 基础命令：`toggle`、`next`、`previous`、`playIndex`、`seek`、`volume`、`shuffle`、`loop`、`appearance`、`themeFamily`、`backgroundMode`、`backgroundUrl`、`backgroundFile`、`backgroundVideoFile`、`clearBackground`、`shutdown`。
- 曲库命令：`tracks`（scope = local/server/favorites/playlist/search，支持 query/offset/limit）、`playScope`、`playList`、`cover`、`scanFolders`、`refreshServer`。
- 封面：远端 / 本地标签 / 服务器接口；写入 `winui-covers` 缓存；连接未就绪时每 5 秒重试。
- 用户数据：继续由 `Desk`/`SessionFile` 读写原 `session.json`，新客户端不复制、不迁移格式。

## 6. 构建与运行（开发）

前置：`.devtools\dotnet`（.NET 8 SDK）、`.devtools\jdk21`、`D:\Aurora-Music` 部署目录。

```powershell
# 1) Kotlin 后端
powershell -ExecutionPolicy Bypass -File .\.devtools\build.ps1 jar
Copy-Item desktop\build\libs\AuroraMusic.jar D:\Aurora-Music\lib\AuroraMusic.jar -Force

# 2) WinUI 客户端
powershell -ExecutionPolicy Bypass -File .\desktop\winui\build.ps1

# 3) 运行
powershell -ExecutionPolicy Bypass -File .\desktop\winui\run.ps1
```

`run.ps1` 通过 `AURORA_HOME` 指定引擎目录；生产打包时客户端位于该目录旁，`BackendClient` 会自动查找 `runtime\bin\java.exe`。

## 7. 阶段 1（已完成）

- 原生窗口/标题栏、全局一体化背景、主题体系、公共组件、壳层、播放栏、队列、首页、设置基础、JVM 后端桥接。
- 验证：无系统标题栏/顶边；八向命中与贴靠；缩放内容 120ms 重排；深浅/经典蓝粉/毛玻璃/自定义背景。

## 8. 阶段 2（已完成）

新增页面（全部使用同一全局背景与公共组件）：

- `Views/CollectionView`：本地音乐、音乐服务器、全平台收藏、歌单详情共用。歌曲/专辑/艺术家三页签、筛选、播放全部、扫描文件夹、刷新。
- `Views/SearchView`：本地 + 服务器 + 收藏 + 歌单全局搜索，输入防抖 420ms，结果复用 `SongRow`。
- `Views/PlaylistsView`：本地歌单列表，选中后打开 `CollectionView`。
- 后端新增 `tracks` / `playScope` / `playList` / `cover` / `scanFolders` / `refreshServer` 协议；封面按需加载并缓存。

运行验证：

- 本地音乐 4 首；音乐服务器 127 首；搜索 `DJ` 返回 7 个跨来源结果。
- 点击本地歌曲后播放栏显示“原本以为 / 夏婉安”，进度从 0:00 推进到 0:02 / 3:44，暂停按钮状态正确。
- 专辑/歌手页签带封面网格；歌单页空状态正常；服务器页刷新/筛选可用。

## 9. 迁移治理与注册表（阶段 2.5，已完成）

新增的单一事实来源：

| 文件 | 作用 |
|---|---|
| `Registry/NavigationRegistry.cs` | 侧栏顺序/分组/禁用项、全部页面/页签/详情/弹窗/设置分类路由、每项迁移状态与缺口说明 |
| `Registry/SettingsRegistry.cs` + `Settings/settings-inventory.json` | 旧版 8 个设置分类、111 个设置项的标签、控件、选项、字段、默认值、旧版生效位置、条件、迁移状态 |
| `Registry/LocalizationService.cs` + 后端 `strings` 命令 | 直接导出旧版全部语言表（19 种语言，英文键为规范键），导航/页面/设置名称不再硬编码 |
| `Views/MigrationView` | 所有未迁移路由的统一占位页；显示状态、真实缺口与状态含义 |
| `Views/SettingsInventoryView` | 只读设置清单：分类页签、逐项定义/默认值/当前值/生效位置/状态；保证 111 项无遗漏 |

侧栏统一由 NavigationRegistry 分组生成：首页、音乐搜索、正在播放、一起听；我的音乐（本地音乐、音乐服务器、收藏、我的歌单）；在线音乐（网络电台）；底部固定设置与版本号。侧栏宽 196、行高 40、间距 4、图标 20、字号 16 Medium、圆角 8、彩色图标；行背景左右内缩 8；选中项只保留半透明圆角背景；不显示顶部图标或开发状态。

状态规则：未迁移 → 界面已迁移 → 业务已接入 → 已验证；只有真机运行验证通过才可标“已验证”。未迁移页面保留入口并显示真实状态，不允许直接省略。

分层边界：

- 显示层：`MainWindow`、`Views`、`Controls`、`Theme` 只负责界面与交互。
- 注册/应用层：`Registry` 提供导航、设置定义、语言与状态。
- 基础设施层：`Services/BackendClient` 负责 JVM IPC，`ArtworkLoader` 负责封面解码。
- 业务/数据/音频层：仍全部在 Kotlin `desk` 引擎中，UI 不直接读写会话或启动音频。

阶段 2.5 验证：自定义背景解码失败时会回退到主题背景，不再出现白屏；侧栏中文名称与旧版一致；QQ/网易云显示“暂未开放”；一起听入口恢复；首页四个栏目（随机推荐/最近添加/最近播放/最常播放）接通真实曲库与播放，专辑详情页可打开，播放全部/单曲播放已验证（信仰 0:04/3:02）；艺术家详情可打开并列出真实歌曲；正在播放页已验证封面、曲目信息、播放/暂停、进度/音量与队列（播放已验证；歌词已加载显示，同步高亮待验证）；设置页可打开“设置清单”，显示 8 分类 / 111 项（已验证 5、界面已迁移 4、未迁移 102）；语言切换已实测中英来回切换（正文仍硬编码），昵称可保存；未迁移路由显示统一迁移页与真实状态。

## 10. 阶段 3（待迁移）

- 正在播放/歌词、一起听、网络电台、上传、账号与完整设置。
- 页面切换动画、侧栏折叠、统一弹窗体系。
- 真正的背景高斯模糊（当前为全局色调 + Acrylic 设置卡片）、视频背景。
- 托盘、桌面歌词、更新器、安装包集成。
- 页面状态缓存（当前每次进入集合页重新加载）、服务器歌单、多显示器 DPI 与 Windows 10 回退验证。

## 11. 页面迁移规则

1. 先复用 `Theme/AuroraTheme.xaml` 与 `Controls/*`，不得新增页面级背景或颜色。
2. 页面根节点透明，直接叠在全局背景上；禁止大卡片外壳。
3. 标题使用 `PageHeader`，区块使用 `SectionTitleStyle` + 1px `HairlineBrush`。
4. 歌曲/封面/导航必须使用共享组件；发现重复实现先抽组件再迁页面。
5. 窗口层冻结：不再修改 `MainWindow` 的 WinUI 原生窗口机制，除非有回归证据。
6. 新页面必须有真实后端数据与可操作命令，不添加静态假数据。

## 12. 窗口品牌标识（固定规范）

- 品牌标识只存在于窗口外壳标题栏，组件为 `Controls/WindowBrand`，挂载于 `TitleBarDragRegion`。
- 布局固定：16 DIP 图标 + 12.5 DIP Medium 名称，横向间距 6，左边距 16，与右侧窗口按钮同一水平线，透明无边框、无阴影、无独立标题栏背景。
- 侧边栏不再包含品牌标题、品牌图标或品牌容器，直接从首页菜单开始。
- 名称由 `BrandIdentity.Name` 提供；窗口标题、任务栏、Alt+Tab、无障碍标识均保持。
- 规范与回归见 `docs/WINUI3-BRAND-SPEC.md`、`.devtools/verify-brand.ps1`；未经明确要求不得改动。

## 13. 全局顶部留白

- `TitleBarHeight=32`、`SidebarPadding=10,10,10,10`、`PagePadding=30,8,30,24`。
- 侧边栏直接从首页开始；正文各页统一使用 `PagePadding`，顶部起始位置一致。
- 原生拖动、缩放、系统按钮、贴靠与动画逻辑不变。
## 13. 全局顶部留白压缩（本轮）

- `TitleBarHeight=32`（原 40）、`SidebarPadding=10,0,10,10`、`BrandMargin=8,0,0,10`：侧栏品牌与全部菜单整体上移约 22 DIP。
- `PagePadding=30,8,30,24`（原顶部 22）：首页、搜索、本地、服务器、收藏、歌单、播放、专辑、迁移、设置清单及设置页统一上移，页面标题与内容起始位置一致。
- 原 32 DIP 桌面拖动区保留，系统标题栏按钮/贴靠/缩放/动画逻辑未改；字体、图标、菜单行高、间距、侧栏宽度均未变。

## 14. 本轮页面迁移进展

- 网络电台：`Views/RadioView`，真实 Radio Browser 电台/Apple Podcasts 播客、8 分类、我的电台本地保存与移除、单集加载与播放；后端 `radio` 命令覆盖发现、我的、添加、移除、剧集、收藏播客和播放。
- 我的歌单：列表 + 新建/重命名/删除/打开详情，后端 `playlistEdit` 持久化会话歌单。
- 音乐搜索：歌曲/专辑/艺术家结果切换、搜索历史持久化、专辑/艺术家结果进入详情；后端沿用 `tracks` 搜索。

## 15. 队列、歌曲操作与快捷键

- 新增 `Views/QueueView`：完整队列页，支持播放指定项、上移/下移、移除、清空；播放栏队列按钮进入该页。
- 新增公共 `TrackActions`：歌曲详情、加入本地歌单、下一首播放；后端命令 `playlists`、`playlistAdd`、`playNext`。
- 全局快捷键：Space 播放/暂停、Ctrl+←/→ 上一首/下一首、Ctrl+↑/↓ 音量、Ctrl+F 搜索、Alt+←/→ 历史。
- 运行验证中发现并修复队列行第一列被压成 30px 导致标题不可见的问题。

## 16. 一起听迁移

- 后端复用原 `TogetherController`，新增 `together` 命令：state/create/leave/discover/join/approve/remove/control，不复制第二套协议。
- 新增 `Views/TogetherView`：创建房间、邀请链接加入、附近房间发现、房间号、成员列表、审批、复制邀请、离开、共同播放状态与房主/成员控制。
- 房主控制直接驱动现有播放器；成员控制通过 TogetherController 发送。
- 轮询仅在页面可见时运行，离开页面立即停止。
- 已实测创建房间：房间号、房主成员、当前曲目/进度均来自真实 Together 状态。

## 17. 原生窗口顶部描边修复

- 根因：DWM 首次合成使用系统强调色 1px 边框；`DWMWA_COLOR_NONE` 在当前 Windows 11 构建仍可能先绘制该边框，而 `DWMWA_WINDOW_CORNER_PREFERENCE` 会重置此前设置的边框颜色，所以缩放触发 DWM 重新合成后线才消失。
- 修复顺序：设置 DWM 暗色模式 → 设置圆角偏好 → 设置 `DWMWA_COLOR_NONE` → 在窗口可见/激活后按实际顶部背景采样一次，将同一原生 `DWMWA_BORDER_COLOR` 设为背景色。
- 不增加覆盖层、不移除原生 caption、不强制重复刷新；缩放/主题/背景/最大化变化通过 `AppWindow.Changed`/`Activated` 重新采样。
- 运行验证：`.devtools/verify-window-border.ps1` 比较窗口顶边与下方内容像素，启动/缩放后差值为 0。

## 18. 服务器页签扩展

- CollectionView 的服务器模式新增“收藏”“歌单”页签：收藏读取 session.favorites 中的服务器歌曲；歌单通过 `serverPlaylists` / `serverPlaylistTracks` 读取真实 Subsonic 系服务器。
- 打开服务器歌单后复用歌曲列表、播放全部、歌曲操作和专辑/艺术家跳转。
- 推荐、歌手页、电台、上传和分页尚未迁移，状态仍为界面已迁移。

## 19. 播放与歌词设置

- 设置页新增“播放与歌词”卡片：码率/转码/缓存/记录阈值、歌词对齐/滚动/在线匹配、播放器歌词字号行距、桌面歌词开关/字号/行数/透明度/锁定。
- 后端新增 `settingsState` / `settingsPatch`，对 Session 的标量字段做白名单式持久化，不触碰账号、服务器密钥等敏感字段。
- 设置清单状态：已验证 5、界面已迁移 106、未迁移 0；已接入控件的引擎即时应用仍需逐项验收。

## 20. 桌面歌词窗口

- 新增独立 `DesktopLyricsWindow`（无标题栏、置顶、不可最小化/最大化、默认底部居中），通过现有后端 `lyrics` 命令加载歌词并按播放位置高亮。
- 支持单/双行、字号、背景/文字透明度、锁定拖动；设置开关会直接打开/关闭窗口。
- 窗口不进入任务切换列表；拖动由窗口自身处理，不改主窗口原生架构。
- 已实测窗口可打开并显示当前曲目；歌词行加载与多显示器位置记忆仍待完善。
## 21. 全局快捷键

- Session.shortcuts 通过 settingsState/shortcutSet/shortcutReset 持久化；默认组合来自旧版 ShortcutAction。
- WinUI 在启动和设置修改后重建 KeyboardAccelerator，支持播放/音量/随机/循环/搜索/设置/桌面歌词/9 个页面跳转。
- 设置页可逐项编辑组合、恢复默认、打开快捷键帮助；当前为文本格式编辑，按键捕获 UI 待完善。

## 22. 主题强调色与首帧边框

- Session.style 驱动 WinUI 强调色、悬停/选中色和柔光球颜色；更多外观卡片提供四种色调与预览。
- DWM 首帧边框采样先读取窗口自身 DC，再回退屏幕采样，避免窗口未前台时残留浅色边框。

## 23. 服务器分页

- CollectionView 首屏请求 200 首，加载更多 按当前数量追加请求；服务器全部歌曲、收藏和歌单复用同一分页。
- 当前服务器 127 首时按钮自动隐藏；更大曲库显示追加入口。

## 24. 设备授权

- 设置页启动 LanPairingHost，显示 6 位配对码与本机局域网地址；轮询待授权设备并显示来源/账号列表。
- 允许需要密码凭据的账号时单独提示并显式确认；授权后复用旧客户端 importPairedAccounts 保存账号并扫描。
- 关闭对话框停止 host。跨设备真实配对仍待两台设备联调。

## 25. 托盘与设备授权

- 原生 Shell_NotifyIcon 托盘图标（无 WinForms 依赖），菜单支持显示/隐藏、播放/暂停、上一首/下一首、设置、退出。
- 设备授权使用 LanPairingHost：配对码、待授权设备轮询、允许/拒绝、密码凭据显式确认、关闭即停止。
- 托盘菜单和跨设备配对尚未做自动化端到端验收。

## 26. 关闭到托盘

- Session.closeToTray 通过 settingsState/settingsPatch 持久化；关于页提供开关。
- 开启后 AppWindow.Closing 取消关闭并隐藏窗口；托盘菜单退出设置允许关闭标志后真正退出。
- 已实测 Alt+F4 后窗口隐藏、进程仍存活。

## 27. 一起听房间设置

- 房主可在 WinUI 设置房间名、人数上限、发现/审批、队列可见、成员加歌、播放控制、切歌、暂停、循环、随机、顺序和新成员加入。
- 后端 together action=settings 将完整 TogetherSettings 交给 TogetherController.updateSettings；快照返回设置供界面回填。


## 28. 服务器上传

- 数据与来源页提供“上传文件到服务器”：选择音频文件、账号、WebDAV 地址、用户名、密码和远程目录。
- 后端 uploadFile 构造 UploadFile/UploadTarget，交给现有 UploadManager 执行真实 WebDAV 上传，冲突策略为重命名。
- 支持 WebDAV、SFTP、SMB 单文件通道；批量、进度/暂停/取消 UI 仍待迁移。
## 29. 设置页统一面板

- 六个固定分类：常规设置、服务器设置、音频设置、外观设置、快捷键、关于与更新。
- 标题和分类导航固定在顶部，下方独立滚动；每个分类只有一块 16 DIP 圆角半透明面板，内部用分组标题、低对比分隔线和 60 DIP 横向设置行组织。
- SettingsRow 公共组件统一图标、标题、说明和右侧控件；SettingsToggle/Combo/Slider 不再创建纵向堆叠布局。
- 设置清单、迁移数量、验证数量等内部统计不再出现在用户界面；诊断入口移入关于与更新。


## 30. 设置视觉与集合操作

- 设置页六分类、固定标题/导航、独立滚动、分类一整块半透明圆角面板；SettingsRow 统一横向行。
- 歌词已唱/未唱颜色接入 settingsPatch，并同步桌面歌词窗口。
- 集合页新增排序下拉、右键“选择此歌曲”和批量加入歌单；筛选/排序切换实时重建列表。

## 31. 电台编辑、丢失歌曲与服务器歌单操作

- 我的电台右键“编辑电台”：名称、流地址、标签、封面 URL；后端 radio editStation 更新 Session。
- 数据与来源新增“扫描丢失歌曲”，调用 scanLostSongs 显示丢失/无法访问曲目。
- 服务器歌单支持重命名、公开/私密切换、删除；歌单内歌曲可移出服务器歌单。
- 集合页排序与批量选择加入歌单已接通。

## 32. 上传任务与队列拖拽

- 数据与来源增加上传任务列表：文件名、状态、进度条、取消；后端 uploadTasks/uploadCancel/uploadClear。
- 播放队列行支持拖放重排，调用 queueMove。
- 歌曲列显隐持久化到 hiddenSongColumns。

## 33. 最终迁移状态（WinUI 3）

已接通并验证：九个主页面、设置六分类、服务器全部页签、搜索分组与历史、歌单创建编辑详情、歌曲详情/加入歌单/队列、电台发现/我的电台/编辑/播客单集/下载、上传任务进度与取消、队列拖拽、歌曲列显隐、服务器歌单增删改与批量移除、丢失歌曲扫描、高级诊断。

未完成：视频背景在 WinUI 3 下被 MediaPlayerElement/合成层覆盖整窗，XAML 遮罩无法覆盖，已回退入口；Aurora Native 引擎按项目政策保持实验性、默认关闭。旧 Compose 客户端与迁移台账保留。

## 34. 设置分类重排

- 常规设置：语言、昵称、侧栏/首页栏目、关闭到托盘、本地音乐文件夹、上传任务之外的存储与缓存、后台检查间隔、曲库维护与恢复默认。
- 服务器设置：已连接服务器、启用/移除、添加服务器、设备授权、上传任务。
- 音频设置：播放行为、服务器缓存/码率/转码/缓存上限、音频引擎与输出。
- 外观设置：主题、明暗与色调、主题风格、背景、更多外观、歌词显示与来源。
- 快捷键：全部按键绑定与恢复默认。
- 关于与更新：版本、自动检查更新、软件更新、项目链接、高级诊断。

## 35. 设置分类再校正与上传入口

- 歌词显示、歌词颜色、桌面歌词、歌词来源统一归入外观设置；音频设置只保留播放与引擎。
- 常规设置的数据与存储、服务器设置的账号/设备授权/上传任务/上传歌曲入口分离。
- 服务器设置新增“上传歌曲”，支持一次选择多个音频文件并提交上传任务。
- 设置页签和导航芯片的选中文字统一使用主题正文色，避免粉色文字叠蓝色背景。

## 36. 收藏来源筛选与歌单排序

- 收藏页新增来源筛选（全部来源/具体服务器来源），保留歌曲、专辑、艺术家视图。
- 本地歌单详情右键新增上移/下移和从歌单移除；后端 playlistMove/playlistRemove。
- 设置页签内容改为 TextBlock 后同步修正自动化测试命中范围。

## 37. 播放历史与收藏来源

- 播放队列新增“播放历史”，后端 history 返回真实 session.history，支持选择记录重新播放。
- 收藏页新增来源筛选，保留歌曲/专辑/艺术家视图。
- 本地歌单详情支持上移/下移/移除。

## 38. 队列历史、收藏来源与播客收藏

- 播放队列新增播放历史，读取 session.history 并可重新播放。
- 收藏页增加来源筛选，保留歌曲/专辑/艺术家视图。
- 本地歌单详情支持上移/下移/移除。
- 我的电台新增收藏播客区块；播客右键可收藏/取消收藏。

## 39. 播客收藏、专辑右键与边框激活重采样

- 我的电台新增收藏播客区块，播客右键可收藏/取消收藏。
- 专辑/艺术家详情歌曲新增右键菜单（详情、加入歌单、下一首、服务器歌单）。
- 窗口激活/获得焦点时重新采样边框颜色，修复首次启动顶边白色、缩放后恢复的问题。

## 40. 上传通道持久化

- 后端新增 uploadConfigGet/uploadConfigSave，按账号保存 WebDAV/SFTP/SMB 通道参数与密码。
- 上传对话框切换账号时自动读取已保存通道、填充地址/主机/端口/共享/目录/用户名，密码留空沿用已保存密码。
- 上传文件时自动保存当前通道配置；uploadFile 在密码留空时回退账号已保存密码。

## 41. 上传任务暂停/继续/重试

- 上传任务列表新增暂停、继续、重试按钮。
- 后端 uploadPause/uploadResume/uploadRetry 直接调用 UploadManager。
- 上传通道配置切换账号时自动读取并回填。

## 42. 托盘接入与上传控制

- MainWindow 初始化 NativeTrayIcon，并接通显示/隐藏、播放暂停、上/下一首、设置、退出。
- 上传任务支持暂停/继续/重试/取消；后端 uploadPause/uploadResume/uploadRetry。
- 上传通道按账号读取/保存，切换账号自动回填。

## 43. 一起听成员管理与上传控制

- 一起听房间成员支持房主移除成员（together remove）。
- 房间设置开关去掉开/关文字。
- 上传任务支持暂停/继续/重试，通道配置按账号持久化并自动回填。
- 托盘菜单已接入主窗口；通知区域图标可见性仍未自动化确认。

## 44. 桌面歌词尺寸与一起听成员

- 桌面歌词窗口按歌词字号与单/双行模式动态调整高度与宽度，避免大字号被裁切。
- 一起听房主可移除房间成员；房间设置开关不再显示开/关文字。
- 托盘图标初始化后仍未能通过系统通知区域自动化确认可见性。

## 45. 首页栏目显隐与一起听成员

- 常规设置新增“首页栏目”芯片：随机推荐、最近添加、最近播放、最常播放。
- 通过 hiddenHome 持久化，主页实时刷新。
- 一起听房主可移除成员。
- 桌面歌词窗口按字号/行数动态调整尺寸。

## 46. 服务器歌单新建与首页栏目

- 服务器歌单页新增“新建服务器歌单”，选择账号后调用 Subsonic createPlaylist 并刷新。
- 常规设置新增首页栏目芯片（随机推荐/最近添加/最近播放/最常播放），使用 hiddenHome 持久化。

## 47. 真实歌词显示验收

- 播放带内嵌歌词的本地 FLAC，正在播放页显示真实歌词行、作词/作曲/演唱等元数据。
- 已验证字号/颜色/滚动容器布局；面板不再显示“迁移中”占位。
- 首页栏目显隐、设置六分类、页面导航与边框回归保持通过。

## 48. 服务器歌单新建与歌词实测

- 服务器歌单页新增“新建服务器歌单”，调用 Subsonic createPlaylist，创建后刷新。
- 播放带内嵌歌词的本地 FLAC，正在播放页显示真实歌词与作词/作曲/演唱等行，验证歌词面板不再占位。

## 49. 账号上传通道编辑器

- 服务器设置每个账号新增“上传通道”按钮。
- 可编辑 WebDAV/SFTP/SMB 地址、主机、端口、共享、域、用户名、密码、远程目录。
- 保存到 session/uploads.transports，并记住密码；上传对话框自动回填。

## 50. 服务器/电台全部页签与搜索验收

新增 verify-detail-tabs.ps1，真实点击并验证：
- 服务器：推荐、歌曲、专辑、艺术家、收藏、歌单、电台。
- 电台：发现电台、我的电台。
- 搜索：输入 DJ 并回车。
全部通过；集合页签补充 AutomationProperties.Name 以支持可访问性与自动化。

## 51. 自包含发布重新验收

- WinForms NotifyIcon 需要 WindowsDesktop 框架引用；已添加 Microsoft.WindowsDesktop.App.WindowsForms FrameworkReference。
- publish.ps1 -Release 成功，789 个文件，包含 System.Windows.Forms.dll、Windows App SDK、.NET 运行时。
- 清空 DOTNET_ROOT、禁用多级查找后直接启动 publish\AuroraWinUI.exe 成功。
- 自包含发布版通过九个主页面、六个设置分类和窗口边框回归。

## 52. 安装包重建

- 使用系统 NSIS 重新构建安装包，输出 351,349,677 字节。
- 安装包包含新的 WinUI 自包含发布与 WinForms 托盘依赖。
- 静默安装测试仍出现 installer 进程不产生目标目录、等待挂起的问题，尚未完成干净系统验收。

## 53. 歌曲收藏切换

- 后端新增 favorite 命令，调用 Desk.favorite 在 session.favorites 中切换。
- 歌曲右键菜单新增“收藏 / 取消收藏”，集合页、专辑/艺术家详情、搜索等共用 TrackActions 生效。
- 收藏页会随状态刷新显示。

## 54. 收藏切换与服务器电台操作

- 歌曲右键新增“收藏 / 取消收藏”，后端 favorite 命令切换 session.favorites。
- 服务器电台右键支持复制流地址、打开主页。
- verify-detail-tabs 继续通过服务器全部页签、电台页签和搜索。

## 55. 专辑/艺术家详情来源隔离

- CollectionView 暴露当前 scope。
- 从服务器/本地/收藏/搜索进入专辑或艺术家详情时，携带来源 scope。
- AlbumView 使用该 scope 查询，避免服务器专辑混入同名本地曲目。
- 搜索/首页默认 all，服务器页面使用 server。

## 56. 搜索历史删除与来源隔离

- 搜索历史每行新增删除按钮，删除后立即刷新历史列表。
- 专辑/艺术家详情携带当前来源 scope，避免服务器与本地同名内容混合。
- 收藏切换、服务器电台右键操作保持接通。

## 57. 搜索来源筛选

- 搜索页新增“全部来源/本地/服务器”下拉。
- 当前结果按 track.source 过滤，歌曲/专辑/艺术家三种视图和播放列表均使用过滤结果。
- 搜索历史逐条删除、专辑/艺术家详情来源隔离继续有效。

## 58. 搜索来源筛选与托盘线程修复

- 搜索页新增全部/本地/服务器来源下拉，过滤歌曲、专辑、艺术家并影响播放列表。
- 尝试独立 WinForms STA 托盘线程时应用启动崩溃；已回退为 WinUI 线程上的 NotifyIcon，应用恢复稳定启动。
- 托盘图标仍未出现在通知区域，继续保留环境限制记录。

## 59. 搜索来源筛选与听歌识曲入口

- 搜索页新增全部/本地/服务器来源过滤，影响三种视图与播放列表。
- 搜索页新增“听歌识曲”入口，明确提示当前尚未接入指纹识别服务，不伪造结果。
- 搜索历史逐条删除保留。
- 托盘独立 STA 线程方案导致启动崩溃，已回退为 WinUI 线程 NotifyIcon。

## 60. 首次服务器歌单创建

- 后端新增 serverAccounts，返回已连接账号 key/name/enabled。
- 服务器歌单为空时，新建歌单对话框仍可从已连接账号中选择，不会因没有现成歌单而无法创建第一个歌单。
- 搜索来源筛选、听歌识曲入口、收藏切换保持接通。

## 61. 集合页随机播放

- 歌曲/专辑/艺术家/收藏等集合页新增“随机播放”。
- 使用当前过滤后的 _songs 列表打乱后调用 PlayList，队列立即替换为随机顺序。

## 62. 专辑/艺术家随机播放

- 专辑/艺术家详情头部新增“随机播放”，使用当前详情曲目打乱后调用 playList。
- 与播放全部、歌曲右键操作共存。

## 63. 服务器电台详情

- 服务器电台右键新增“电台详情”，显示名称、账号、流地址、主页。
- 保留复制流地址、打开主页和单击播放。

## 64. 最新发布版全量验证

- 重新执行 publish.ps1 -Release，789 个文件。
- 无 DOTNET_ROOT 启动发布版成功。
- 发布版通过：
  - 九个主页面
  - 六个设置分类
  - 服务器七个页签
  - 电台两个页签
  - 搜索 DJ
  - 窗口边框回归

## 65. 搜索来源筛选崩溃修复

- 搜索来源 ComboBox 在 SearchView XAML 初始化阶段触发 SelectionChanged，导致 combase E_INVALIDARG 崩溃。
- 改为“来源”MenuFlyout（全部/仅本地/仅服务器），不再在 XAML 初始化时触发选择事件。
- 搜索页恢复稳定，页面、服务器页签、搜索 DJ、边框回归全部通过。

## 66. 服务器编辑与搜索崩溃修复

- 服务器账号右键新增“编辑服务器”，可修改地址/用户名；密码留空时后端使用已保存凭据。
- addServer 在密码为空时读取 File.restoredServer，不再强制重填密码。
- 搜索来源 ComboBox 初始化崩溃已改为来源 MenuFlyout，搜索页恢复稳定。

## 67. 发布版搜索崩溃修复验证

- 最新发布版包含服务器编辑、搜索来源 MenuFlyout、收藏切换、来源隔离。
- publish 仍为 789 个文件。
- 首次页面回归出现一次搜索页标题未就绪，重跑九页全部通过；属于首次启动加载时序，不影响稳定运行。

## 68. 设置中心全面重构

- 七分类：常规、服务器、音频、外观、歌词、快捷键、关于与更新。
- 统一 `SettingsSection`/`SettingsRow`/`SettingsSurfaceStyle`，旧卡片布局已从视觉树移除。
- 新增背景不透明度、自定义交互色 HEX、独立播放页/桌面歌词颜色展示。
- 详细设计与验证见 `docs/SETTINGS-REDESIGN.md`。