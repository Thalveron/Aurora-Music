# Aurora Music WinUI 3 — Settings Redesign

## Scope

The entire WinUI 3 settings centre was rebuilt as a single design system. The previous
card-per-feature layout is no longer rendered. Existing backend settings, account data,
library data, playback engines and window behaviour are unchanged.

## Information architecture

Seven fixed categories, in this order:

1. 常规设置
2. 服务器设置
3. 音频设置
4. 外观设置
5. 歌词设置
6. 快捷键
7. 关于与更新

Lyrics settings are no longer part of appearance. Each category owns one rounded
`SettingsSurfaceStyle` panel; sections are separated by group headings and hairline row
dividers, not nested cards.

## Shared components

- `Controls/SettingsSection.xaml` — title, optional description, optional header action and
  a rows host.
- `Controls/SettingsRow.xaml` — icon, title, optional description, right-aligned control and
  a hairline divider. The last row in a host hides its divider.
- `Theme/AuroraTheme.xaml` — `SettingsSurfaceStyle`, `SettingsTabButtonStyle`,
  `SettingsActionButtonStyle` (with a real ControlTemplate and hover/pressed/disabled states),
  `SettingsDangerButtonStyle`, combo/text/slider/value styles and typography tokens.
- `SettingsLayout.cs` — builds the seven category panels and section hosts.
- `SettingsGeneral.cs`, `SettingsServer.cs`, `SettingsAudio.cs`, `SettingsAppearance.cs`,
  `SettingsLyrics.cs`, `SettingsShortcuts.cs`, `SettingsAbout.cs` — page content.
- `SettingsLoad.cs` — loads real playback/engine settings and refreshes the pages without
  rebuilding the window.

The retired card controls remain only as detached rollback placeholders in
`SettingsLegacyFields.cs`; they are not added to the visual tree.

## Navigation chip sizing

The 常规设置 → 导航栏管理 chips use content-sized WrapPanel items (no fixed 216 DIP cell) with shortened labels
(首页/搜索/播放/一起听/本地/服务器/收藏/歌单/电台) while the full page name remains available
as a tooltip. No navigation route or visibility rule changed.

## Language selection

Changing the language from the settings ComboBox no longer rebuilds the WinUI popup tree
synchronously, which crashed CoreMessagingXP during testing. The choice is saved, the current
window stays stable, and a themed dialog asks the user to restart; the saved locale is applied
on the next start. All other settings continue to apply immediately.

## Pages

### 常规设置

Basic (language, nickname, close-to-tray), side navigation (grouped compact choice dots),
home sections, local library folders/scanning, storage folders and cache usage, background
check intervals, and a guarded restore-defaults action. Restore keeps accounts, library,
favorites, playlists and radios.

### 外观设置专属布局


外观页横跨设置面板可用宽度，使用单一表面内的标题和分隔线分区：

- 主题模式使用五张同宽、接近 16:10 的微缩界面预览；跟随系统使用浅/深分屏预览。
- 主题风格使用经典/毛玻璃等宽材质预览，颜色来自 `ThemePalettes` 的真实调色板。
- 强调色、悬停色、选中色合并为三行；自定义颜色入口位于预设色块末尾，颜色选择器与 HEX 输入共用同一逻辑。
- 交互预览使用当前调色板与交互色绘制导航、主要按钮、播放按钮和强调色图标。
- 自定义背景采用左预览/右设置的响应式 Grid；不透明度按真实 `backgroundDim` 反向显示，滑块不重建位图。
- 布局使用紧凑分段选择；恢复默认外观只保留一个确认操作。

全局设置行使用 14 DIP 正常字重和 48 DIP 行高；下拉框/输入框使用主题中性背景与细边框。


### 服务器设置

### 服务器设置专属布局

服务器页不是左右分栏的设置行页面，而是账号管理布局：

- **服务器账号**：12 DIP 圆角卡片，36 DIP 协议图标，服务器名称、账号、地址；右侧紧凑排列状态、启用开关和三点菜单。版本/API/协议放在“服务器详情”，上传通道、编辑、重连、移除统一放入菜单。
- **设备授权**：单张横向卡片，包含二维码、授权码、局域网发现和需要明确密码同意的设备审批。
- **歌曲上传**：目标服务器选择、真实拖放上传区、任务列表在同一个区域；不再有独立上传通道和上传任务分区。


The add-account dialog exposes all server families from the old client: Subsonic/Navidrome,
Jellyfin/Emby and Plex, with protocol-specific credential fields, optional WAN address,
Jellyfin Quick Connect and Plex browser authorization. Detected type/API/server versions are
persisted with the account.
Each account now supports an optional custom display name. A blank name falls back to the
connected server type (Subsonic, Navidrome, Jellyfin/Emby or Plex), never to the raw username.
The account row shows address, user, type, API version, server version and OpenSubsonic status;
the full capability note is available as a tooltip. Edit changes display name, address, username and password. Address/username changes are
validated before replacing the old account key, so they cannot leave a duplicate account.
A new password field re-validates the protocol login, stores the new credential and reconnects;
leaving it blank keeps the saved password. Removal now requires confirmation.

Structured account list with type icon, server name, address/account, live status pill
(connected/connecting/failed/disabled), enable toggle, upload channel, edit/remove menu.
Header action adds an account. Separate sections for device authorization, upload target/files/
channel configuration, and live upload tasks with speed and empty state.

### 音频设置

### 音频设置专属布局

音频页在设置面板内横向自适应拉伸，不再使用固定最大宽度或居中窄列。
主标题、分类选项卡、内容面板与分组标题共用左侧基准；功能分组通过标题、
细分隔线和 16～24 DIP 间距区分，不叠加重背景卡片：

- 顶部播放引擎为两张等宽自适应选择卡；选中态使用低饱和主题背景、细边框和一个勾选标记。
- 输出顺序固定为接口、模式、设备、采样率、采样格式；设备刷新并入设备行。
- libmpv 只显示 WASAPI 与共享/独占、采样率/格式；Aurora Native 只显示 WASAPI/ASIO 及其独占模式、DoP 能力。
- libmpv 的 DSD 开关明确标注为“DSD 曲目使用 Aurora Native（DoP）”，不描述为原生 DSD 直通。
- 服务器音质保留码率和转码格式；原始音质时格式禁用但保留选择。
- 下拉框使用主题中性背景和细边框，普通下拉框不再填充高饱和强调色。
- 播放缓存开关位于分组标题右侧；关闭只禁用配置，不删除缓存文件或配置值。
- 播放行为、恢复默认设置依次排列；不再重复展示配置摘要，重置包含音频各分组。



Active engine selector and engine-specific output controls. Only the active engine's options
are shown. Advanced, playback behaviour, server quality, cache, and a readable key/value
summary with a confirmed audio-only reset. Transcode format is disabled for original quality.
No unsupported DoP/DSD placeholder controls are shown.

### 外观设置

Five theme preview cards with selection badge, classic/glass preview cards, accent/hover/
selection swatches, custom HEX hover/selection colors with color picker and HEX validation,
custom background preview, local image/URL/clear, background opacity, layout controls and
appearance-only reset. All live theme changes update the existing window resources.

### 歌词设置

Online lyrics/artwork/auto-scroll switches, per-source list with enable, order, real connection
test, edit/delete/add, player alignment/font size/spacing/colors, a live player preview,
independent desktop overlay controls and preview, plus a lyric-only reset. Desktop and player
colors are stored independently by the backend.

### 快捷键

Grouped playback/volume/mode/lyrics-window/page shortcut rows. Keys are rendered as keycaps,
custom/default bindings are distinguished, conflicts are checked before saving, clear and
reset are available. Only the application-level shortcut model that exists in the backend is
presented; no fake global-hotkey toggle was added.

### 关于与更新

App icon/name/version/description, current/latest version, auto-check, real update check,
status and changelog, diagnostics entry, and real project/release/license/third-party links.
No website or version is invented.

## New real settings added for this redesign

- `backgroundDim` (0..1): dims a custom background image; persisted in the session and applied
  to the existing backdrop layer.
- `hoverColorHex` / `selectionColorHex`: optional `#RRGGBB` overrides for interaction colours;
  persisted in the session and applied by the WinUI palette. The enum presets remain available.
- Independent player lyric colours already existed in the backend and are now exposed
  (`playerLyricSung`/`playerLyricUnsung`).

## Verification

- `verify-pages.ps1` — nine sidebar pages.
- `verify-settings-tabs.ps1` — all seven categories and a real content marker per category.
- `verify-detail-tabs.ps1` — server tabs, radio tabs and search.
- `verify-window-border.ps1` — startup/resize/restore border sampling.
- Manual checks: light/dark theme switch, selection badge, background opacity 0→40%→0,
  scroll-to-bottom on About, 1000×700 narrow layout, update check, and settings while playback
  remains untouched.

## Known limits

- Custom backgrounds now also support a real 0–48 px Win2D Gaussian blur (`backgroundBlur`),
  rendered through a composition effect brush. The existing solid / cover soft-light / animated
  soft-light modes remain available.
- New labels use `T(zh, en)`. English keys present in the existing 19-locale backend table use their table translation (including English and Traditional Chinese);
  labels without an existing key fall back to English. The tab strip, section headers and page content are rebuilt when the language changes.
- `Microsoft.Graphics.Win2D` 1.3.2 is the only new runtime dependency and exists solely for the
  real background blur effect.


## Release verification

- `publish.ps1 -Release`: 791 files, self-contained, launched without DOTNET_ROOT.
- Release settings categories, nine pages, server/radio/search tabs and window border all pass.
- Build: 0 errors.
