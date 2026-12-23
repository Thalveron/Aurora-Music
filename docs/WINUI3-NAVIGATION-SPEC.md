# WinUI 3 全局导航与页面布局规范

本规范是 Aurora Music WinUI 3 客户端导航与页面布局的固定契约。所有主菜单、设置入口、页面及内部子页面必须引用公共资源，不得逐页覆盖。

## 1. 导航字体

| 项目 | 规范 |
|---|---|
| 字体 | `Microsoft YaHei UI`（`NavigationFontFamily`，系统自动回退） |
| 字号 | 16 DIP（`NavFontSize`） |
| 字重 | Medium 500（`NavigationTextStyle`） |
| 颜色 | `NavTextBrush`，选中时 `TextBrush`；只变颜色，不变字重/字号 |
| 分类标题 | `NavigationCategoryStyle`，11.5 DIP，SemiBold，弱化颜色 |
| 设置入口 | 与九个主菜单共用 `NavigationTextStyle` |

九个主菜单：首页、音乐搜索、正在播放、一起听、本地音乐、音乐服务器、收藏、我的歌单、网络电台。

## 2. 导航尺寸

| 项目 | 规范 |
|---|---|
| 行高 | 40 DIP（`NavRowHeight`） |
| 行间距 | 4 DIP（`NavRowSpacing`） |
| 图标 | 20 DIP（`NavIconSize`） |
| 图标文字间距 | 12 DIP（`NavIconGap`） |
| 圆角 | 8 DIP（`NavCornerRadius`） |
| 选中背景左右内缩 | 8 DIP（`NavItemMargin`） |
| 导航内容顶部间距 | 14 DIP（`NavContentMargin`） |
| 分类标题左边距 | 16 DIP（`NavCategoryMargin`） |

菜单整行可点击；悬停、按下、选中背景使用同一行高与宽度，不允许状态切换改变组件尺寸。

## 3. 状态规则

允许变化：背景色、文字颜色、图标颜色、必要的透明度。

禁止变化：字体、字号、字重、行高、图标尺寸、内边距、外边距、对齐、位置、缩放、位移。不得使用 `TranslateTransform`、`ScaleTransform` 或状态相关的 `Margin/Padding`。

选中态仅使用半透明圆角背景，不再增加左侧竖条或右侧圆点。导航按钮使用无 `BackgroundTransition` 的专用模板，禁止对内容使用 `ObjectAnimationUsingKeyFrames`；背景变化不得让文字进入合成层而短暂失去 ClearType。

## 4. 页面布局

- 所有页面根节点使用 `Style="{StaticResource PageLayoutStyle}"`；该样式只引用 `PagePadding`。
- `PagePadding=30,22,30,24`：页面标题、说明、选项卡、工具栏和正文作为一个整体从同一顶部位置开始。
- 页面私有内容不得覆盖页面顶部 `Padding`；内部滚动只发生在正文区域。
- 设置页使用同一 `PagePadding`，分组卡片设计保持不变。
- 底部播放栏、标题栏和窗口按钮不参与页面下移。

## 5. 固定区域

窗口品牌区域严格遵循 `docs/WINUI3-BRAND-SPEC.md`：仅标题栏左上角 16 DIP 图标 + 12.5 DIP 名称。侧边栏不得出现品牌标题或品牌图标。

## 6. 变更政策

未经明确要求，不得修改本规范的字体、字号、字重、尺寸、间距、状态行为、页面顶部间距及品牌区域。新增页面必须自动继承 `PageLayoutStyle` 与导航组件，不允许复制一套局部样式。

## 7. 回归验证

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .devtools/verify-navigation.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .devtools/verify-brand.ps1
```

运行态还应验证：点击菜单前后标签 `BoundingRectangle` 不变；浅色/深色/自定义主题正常；不同 DPI 与窗口缩放无布局跳动；原生拖动、缩放、贴靠正常。
