# Settings refactor — current design

The WinUI 3 settings centre was fully rebuilt. The authoritative implementation and design
notes are in [SETTINGS-REDESIGN.md](SETTINGS-REDESIGN.md).

## Current categories

1. 常规设置
2. 服务器设置
3. 音频设置
4. 外观设置
5. 歌词设置
6. 快捷键
7. 关于与更新

The old card-based layout and its category mapping are retired. The visible settings surface
is built by `SettingsLayout.cs` and the `Settings*.cs` page files, using `SettingsSection` and
`SettingsRow`. The previous WPF-style card controls are no longer part of the XAML visual tree;
`SettingsLegacyFields.cs` only keeps detached placeholders for the rollback builders.

## Verification

`dotnet build`, `verify-settings-tabs.ps1`, `verify-pages.ps1`,
`verify-detail-tabs.ps1` and `verify-window-border.ps1` pass. Additional manual checks covered
light/dark themes, custom background opacity (0 → 40% → 0), narrow 1000×700 layout,
scroll-to-bottom, About update check and the About project links.
