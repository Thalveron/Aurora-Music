# Aurora Music 永久开发规范

状态：**永久有效**
生效日期：2026-11-29
适用范围：Aurora Music 桌面版全部开发、测试、发布与文档

本规范取代此前关于专业音频硬件验证的所有“待完成”“阻塞”“验收门槛”表述。

## 1. 强制验收范围

当前项目的强制验收范围只包含：

- 软件可重复验证的音频路径；
- 软件可重复验证的位深、采样率、声道、音量、DSP、重采样与最终缓冲区；
- DSF/DFF 解析、DSD→PCM 与自研引擎 DoP 封包；
- 播放、队列、seek、gapless、设备枚举、掉线回退；
- 构建、打包、哈希、许可证与安装/便携产物校验；
- 无声自动化测试与发布检查。

## 2. 永久移出强制验收范围

以下项目**不是暂缓**，**不是等待硬件**，而是永久移出当前项目的强制验收范围：

- 真实 DAC 位完美 / SPDIF / ADC 回采验证；
- 专业 ASIO 声卡、专业 ASIO 驱动及其实时延迟/长跑验证；
- 真实 DSD DAC、Native DSD / DoP 硬件验证；
- 真实 USB DAC 热插拔、专业音频接口热稳定性；
- 依赖额外专业音频硬件的任何验收项。

这些项目不再作为：

- 未完成任务；
- 阻塞项；
- 发布门槛；
- 反复汇报的遗留项；
- 要求用户购买硬件的理由。

## 3. 验证原则

1. 能通过软件验证的，必须使用软件验证；
2. 软件无法验证的，保留如实记录，不冒充通过；
3. 不用“驱动接受请求”冒充“真实硬件验证”；
4. 不用固定静态文字冒充实时检测结果；
5. 自动化测试默认无声运行；
6. 不安装虚拟驱动，不修改系统安全策略，不购买专业硬件。

已完成的软件验证记录在：

- `docs/AUDIO-VERIFICATION-REPORT.md`
- `docs/AUDIO-ENGINE-BENCHMARK.md`
- `docs/FINAL-AUDIT.md`

## 4. 引擎政策

- **libmpv**：默认正式引擎，通过官方 C API 调用，不修改其音频核心；
- **Aurora Native（C++/WASAPI/ASIO）**：保留为实验性引擎，默认关闭；
- 单一活动引擎状态；
- 两套引擎独立配置；
- 切换时保留曲目、位置、队列、顺序、音量与暂停状态；
- 旧引擎先释放，再启动新引擎；
- native 失败回退 libmpv；
- 不强制实现 libmpv 本身不支持的专业功能（如 DFF/DoP 直通）；
- 不重复开发成熟引擎已实现的功能。

## 5. 界面信息分层

- 主设置页只展示用户实际会用到的功能设置与**软件可验证**状态；
- 真实硬件验证、端点探测、ASIO 驱动矩阵、DSD 硬件边界等技术信息统一放入**高级诊断**；
- 主设置页不得展示无实际使用价值的硬件验证状态或“等待硬件”提示；
- 高级诊断也不能把范围外项目标成未完成或通过。

## 6. 质量目标

继续保持并优先改进：

- 音质：不引入不必要的 DSP、重采样、格式转换或音量染色；
- 性能：低延迟、快速启动、稳定 seek/gapless；
- 资源：低内存、低句柄增长、低 CPU；
- 稳定性：长跑、掉线恢复、错误可操作；
- 可验证：软件 capture、逐字节对拍、可重复测试。

## 7. 文档规则

- 不再新增“需要专业硬件”的 TODO；
- 不再把范围外项目列为未完成任务；
- 不再反复汇报硬件验证缺失；
- 需要记录时，使用“范围外（out of scope）”而不是“未完成”；
- 任何新功能先判断是否可纯软件验证，再决定验收方式。

本规范随项目永久保留；如未来用户明确改变范围，必须由用户书面指令更新本文件。


## 窗口品牌区域（固定规范）

- 品牌标识只允许出现在窗口外壳标题栏左上角：16 DIP 图标 + 12.5 DIP Medium 名称，横向紧凑排列，左边距 16，与窗口控制按钮同一水平线。
- 侧边栏不得包含品牌标题、品牌图标或品牌容器；侧边栏直接从首页菜单开始。
- 组件固定为 `Controls/WindowBrand`，挂载点固定为 `MainWindow.xaml` 的 `TitleBarDragRegion`；各页面不得定义、覆盖或修改。
- 未经明确要求，不得改变位置、尺寸、字号、字重、间距或排列结构；变更必须同时更新 `docs/WINUI3-BRAND-SPEC.md` 并通过 `.devtools/verify-brand.ps1`。
- 必须保持原生拖动、四边/四角缩放、最小化、最大化、还原、系统动画和 Windows 11 贴靠布局。

## 全局导航与页面布局（固定规范）

- 九个主菜单及底部设置入口统一使用 16 DIP、Medium、Microsoft YaHei UI 的 `NavigationTextStyle`；分类标题 11.5 DIP。
- 菜单行高 40、间距 4、图标 20、图标文字间距 12、圆角 8，背景区域距侧栏左右边缘 8；状态变化只允许颜色/透明度，不允许字体、尺寸、位置或字重改变。
- 导航内容整体下移 14 DIP；页面统一使用 `PageLayoutStyle` 与 `PagePadding`，顶部起始位置一致，底部播放栏/标题栏不参与。
- 详细规范见 `docs/WINUI3-NAVIGATION-SPEC.md`；回归命令 `.devtools/verify-navigation.ps1`。未经明确要求不得修改。

## 原生窗口边框（固定规范）

- 顶部 1 像素系统描边必须不可见；浅色/深色/自定义主题、首次显示、缩放、最大化/还原、激活/失焦均适用。
- 保持 WinUI 3 原生 `WS_OVERLAPPEDWINDOW`、原生标题栏按钮、DWM 圆角/阴影/动画和 Snap；禁止移除 `WS_CAPTION` 或改为自定义无边框窗口。
- `DWMWA_WINDOW_CORNER_PREFERENCE` 必须先于 `DWMWA_BORDER_COLOR` 设置；`DWMWA_COLOR_NONE` 后按实际顶部背景采样设置原生 DWM 边框颜色。
- 禁止用 XAML 覆盖条、负边距、强制反复刷新、定时重绘或模拟缩放掩盖白线。
- 规范见 `docs/WINUI3-WINDOW-BORDER-SPEC.md`，回归命令 `.devtools/verify-window-border.ps1`。

## Windows client self-contained release

The WinUI 3 Windows client is published self-contained. The installer must carry the .NET
8 runtime, Windows App SDK runtime, app-local MSVC runtime and all native WinUI assets; the
user must not install any runtime or SDK manually. `desktop/winui/publish.ps1` and
`desktop/packaging/package.py` are the authoritative publish/installer entry points. A
release is not complete until the installer has been validated on a clean Windows 10 and
Windows 11 environment without those runtimes.