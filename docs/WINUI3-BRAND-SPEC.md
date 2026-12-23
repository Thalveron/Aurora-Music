# WinUI 3 窗口品牌标识设计规范

本文件是 Aurora Music WinUI 3 窗口外壳的固定设计契约。品牌区域属于全局窗口外壳，不属于任何页面。

## 唯一实现

- 组件：`desktop/winui/Controls/WindowBrand.xaml`
- 唯一挂载点：`MainWindow.xaml` 的自定义标题栏 `TitleBarDragRegion`
- 名称来源：`BrandIdentity.Name`（编译期常量）
- 页面、侧边栏、设置页或其他组件不得定义第二份品牌标识。

## 固定布局

| 属性 | 规范值 |
|---|---|
| 图标 | 16 × 16 DIP，`Assets/aurora.png` |
| 名称字号 | 12.5 DIP |
| 字重 | Medium |
| 图标与文字间距 | 6 DIP |
| 左侧间距 | 16 DIP |
| 垂直位置 | 与右侧窗口控制按钮同一水平线，垂直居中 |
| 标题栏高度 | 32 DIP |
| 背景 | 透明，无独立标题栏背景、描边、分隔线、阴影 |
| 排列 | 图标在左、名称在右的紧凑横向组合 |

侧边栏不得包含品牌标题、品牌图标或品牌容器；侧边栏直接从首页菜单开始。

## 不得擅自修改

未经明确要求，不得修改本区域的：

- 位置、尺寸、字号、字重、间距、排列方式；
- 挂载组件或挂载位置；
- 标题栏结构及原生窗口行为。

任何相关变更必须同时更新本规范与回归测试，并保持原生拖动、四边/四角缩放、最小化、最大化、还原、系统动画和 Windows 11 贴靠布局。

## 回归测试

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .devtools/verify-brand.ps1
```

测试检查：WindowBrand 唯一挂载、侧边栏无品牌残留、16 DIP 图标、12.5 DIP 字号、固定间距、透明无边框、页面未重复定义。退出码非 0 表示品牌布局被破坏。
