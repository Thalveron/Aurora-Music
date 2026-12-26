using System;
using System.Collections.Generic;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using AuroraWinUI.Features.Settings;

namespace AuroraWinUI.Features.Shell;

/// <summary>
/// Settings categories share a single glass surface and responsive row layout.
/// </summary>
public sealed partial class MainWindow
{
    private StackPanel _generalBasicRows = new();
    private StackPanel _generalNavRows = new();
    private StackPanel _generalHomeRows = new();
    private StackPanel _generalLibraryRows = new();
    private StackPanel _generalStorageRows = new();
    private StackPanel _generalBackgroundRows = new();
    private StackPanel _generalMaintenanceRows = new();

    private StackPanel _serverAccountsRows = new();
    private StackPanel _serverDeviceRows = new();
    private StackPanel _serverUploadRows = new();
    private StackPanel _serverTaskRows = new();

    private StackPanel _pluginsActionRows = new();
    private StackPanel _pluginsOptionsRows = new();
    private StackPanel _pluginsListRows = new();
    private StackPanel _pluginsSubRows = new();

    private StackPanel _audioOutputRows = new();
    private StackPanel _audioEqRows = new();
    private ContentControl? _audioEqActionHost;
    private StackPanel _audioAdvancedRows = new();
    private StackPanel _audioBehaviorRows = new();
    private StackPanel _audioServerQualityRows = new();
    private StackPanel _audioCacheRows = new();
    private StackPanel _audioResetRows = new();
    private ContentControl? _audioCacheActionHost;

    private StackPanel _appearanceThemeRows = new();
    private StackPanel _appearanceFamilyRows = new();
    private StackPanel _appearanceColorRows = new();
    private StackPanel _appearanceBackgroundRows = new();
    private StackPanel _appearanceLayoutRows = new();
    private StackPanel _appearanceResetRows = new();

    private StackPanel _lyricsSourceRows = new();
    private StackPanel _lyricsSourceListRows = new();
    private StackPanel _coverSourceListRows = new();
    private StackPanel _lyricsPageRows = new();
    private StackPanel _lyricsPagePreviewRows = new();
    private StackPanel _lyricsDesktopRows = new();
    private StackPanel _lyricsDesktopPreviewRows = new();
    private StackPanel _lyricsResetRows = new();

    private StackPanel _shortcutsCategoryRows = new();

    private StackPanel _aboutAppRows = new();
    private StackPanel _aboutUpdateRows = new();
    private StackPanel _aboutDiagnosticsRows = new();
    private StackPanel _aboutProjectRows = new();

    private readonly Dictionary<string, StackPanel> _settingsCategorySections = new();

    private void BuildSettingsLayout()
    {
        SettingsCategoryHost.Children.Clear();
        // Rebuilt categories must not reuse controls still parented by the previous layout.
        if (_settingsCategoryPanels.Count > 0)
        {
            _generalBasicRows = new();
            _generalNavRows = new();
            _generalHomeRows = new();
            _generalLibraryRows = new();
            _generalStorageRows = new();
            _generalBackgroundRows = new();
            _generalMaintenanceRows = new();
            _serverAccountsRows = new();
            _serverDeviceRows = new();
            _serverUploadRows = new();
            _serverTaskRows = new();
            _pluginsActionRows = new();
            _pluginsOptionsRows = new();
            _pluginsListRows = new();
            _pluginsSubRows = new();
            _audioOutputRows = new();
            _audioEqRows = new();
            _audioAdvancedRows = new();
            _audioBehaviorRows = new();
            _audioServerQualityRows = new();
            _audioCacheRows = new();
            _audioResetRows = new();
            _appearanceThemeRows = new();
            _appearanceFamilyRows = new();
            _appearanceColorRows = new();
            _appearanceBackgroundRows = new();
            _appearanceLayoutRows = new();
            _appearanceResetRows = new();
            _lyricsSourceRows = new();
            _lyricsSourceListRows = new();
            _coverSourceListRows = new();
            _lyricsPageRows = new();
            _lyricsPagePreviewRows = new();
            _lyricsDesktopRows = new();
            _lyricsDesktopPreviewRows = new();
            _lyricsResetRows = new();
            _shortcutsCategoryRows = new();
            _aboutAppRows = new();
            _aboutUpdateRows = new();
            _aboutDiagnosticsRows = new();
            _aboutProjectRows = new();
        }
        _settingsCategoryPanels.Clear();
        _settingsCategorySections.Clear();

        BuildGeneralCategory();
        BuildServerCategory();
        BuildPluginsCategory();
        BuildAudioCategory();
        BuildAppearanceCategory();
        BuildLyricsCategory();
        BuildShortcutsCategory();
        BuildAboutCategory();
    }

    private StackPanel CreateCategoryPanel(string tag)
    {
        var rows = new StackPanel { Spacing = 14 };
        var panel = new Border
        {
            Margin = new Thickness(0, 0, 0, 20),
            Visibility = Visibility.Collapsed,
        };
        panel.Child = rows;
        _settingsCategoryPanels[tag] = panel;
        _settingsCategorySections[tag] = rows;
        SettingsCategoryHost.Children.Add(panel);
        return rows;
    }

    private static void AppendSettingsGroup(StackPanel page, UIElement group)
    {
        if (page.Children.Count > 0)
            page.Children.Add(new Border
            {
                Height = 1, Margin = new Thickness(10, 0, 10, 0),
                Background = (Brush)Application.Current.Resources["HairlineBrush"],
                Opacity = 0.48,
            });
        page.Children.Add(group);
    }

    private static void AdaptSettingsControl(Grid grid, FrameworkElement label, FrameworkElement control, double breakpoint = 600)
    {
        const double hysteresis = 20;
        bool? lastStacked = null;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.SizeChanged += (_, args) =>
        {
            var width = args.NewSize.Width;
            if (width <= 0 || double.IsNaN(width) || double.IsInfinity(width)) return;
            bool stacked = control is not ToggleSwitch
                && (lastStacked == true ? width < breakpoint + hysteresis : width < breakpoint);
            if (lastStacked == stacked) return;
            lastStacked = stacked;
            Grid.SetColumnSpan(label, stacked ? 2 : 1);
            Grid.SetRow(control, stacked ? 1 : 0);
            Grid.SetColumn(control, stacked ? 0 : 1);
            Grid.SetColumnSpan(control, stacked ? 2 : 1);
            control.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            grid.RowSpacing = stacked ? 8 : 0;
        };
    }

    private static SettingsSection AddSection(StackPanel category, string header, string subtitle,
        StackPanel rows, object? action = null)
    {
        var section = new SettingsSection
        {
            Header = header,
            Subtitle = subtitle,
            Action = action,
        };
        section.Rows.Children.Add(rows);
        AppendSettingsGroup(category, section);
        return section;
    }

    private void BuildGeneralCategory()
    {
        var category = CreateCategoryPanel("general");
        AddSection(category, T("基本设置", "Basic settings"), "", _generalBasicRows);
        AddSection(category, T("本地音乐管理", "Local music"), "", _generalLibraryRows);
        AddSection(category, T("数据与存储", "Data and storage"), "", _generalStorageRows);
        AddSection(category, T("导航栏管理", "Sidebar navigation"), "", _generalNavRows);
        AddSection(category, T("首页栏目管理", "Home sections"), "", _generalHomeRows);
        AddSection(category, T("后台运行", "Background running"), "", _generalBackgroundRows);
        AddSection(category, T("恢复与维护", "Reset and maintenance"), "", _generalMaintenanceRows);
    }

    private void BuildServerCategory()
    {
        var category = CreateCategoryPanel("servers");
        var addText = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        addText.Children.Add(new FontIcon
        {
            Glyph = "\uE710",
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["OnAccentBrush"],
        });
        addText.Children.Add(new TextBlock
        {
            Text = T("添加服务器", "Add server"),
            Foreground = (Brush)Application.Current.Resources["OnAccentBrush"],
            FontSize = 13,
        });
        var add = new Button
        {
            Content = addText,
            Style = (Style)Application.Current.Resources["SettingsActionButtonStyle"],
            Padding = new Thickness(14, 0, 14, 0),
        };
        add.Background = (Brush)Application.Current.Resources["AccentBrush"];
        add.Foreground = (Brush)Application.Current.Resources["OnAccentBrush"];
        add.BorderBrush = (Brush)Application.Current.Resources["AccentBrush"];
        add.Click += AddServer_Click;
        AddSection(category, T("服务器账号", "Server accounts"), "", _serverAccountsRows, add);
        AppendSettingsGroup(category, _serverDeviceRows);
        AddSection(category, T("歌曲上传", "Song uploads"), "", _serverUploadRows);
    }

    private void BuildPluginsCategory()
    {
        var category = CreateCategoryPanel("plugins");
        AddSection(category, T("插件导入与订阅", "Plugin import & subscriptions"), "", _pluginsActionRows);
        AddSection(category, T("解析选项", "Resolution options"), "", _pluginsOptionsRows);
        AddSection(category, T("已安装插件", "Installed plugins"), "", _pluginsListRows);
        AddSection(category, T("订阅清单", "Subscriptions"), "", _pluginsSubRows);
    }

    private void BuildAudioCategory()
    {
        var page = CreateCategoryPanel("audio");
        AppendSettingsGroup(page, AudioGroup("\uE7F5", T("音频输出 · libmpv", "Audio output · libmpv"), _audioOutputRows));
        var eqAction = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _audioEqActionHost = eqAction;
        AppendSettingsGroup(page, AudioGroup("\uE9E9", T("10 段均衡器 (EQ)", "10-band Equalizer (EQ)"), _audioEqRows, eqAction));
        AppendSettingsGroup(page, new Expander
        {
            Header = T("高级音频", "Advanced audio"),
            Content = _audioAdvancedRows,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            IsExpanded = false,
        });
        AppendSettingsGroup(page, AudioGroup("\uE8D6", T("服务器音质", "Server quality"), _audioServerQualityRows));
        var cacheAction = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
        };
        _audioCacheActionHost = cacheAction;
        AppendSettingsGroup(page, AudioGroup("\uE7B8", T("播放缓存", "Playback cache"), _audioCacheRows, cacheAction));
        AppendSettingsGroup(page, AudioGroup("\uE893", T("播放行为", "Playback behaviour"), _audioBehaviorRows));

    }

    // Switch columns without reparenting controls or losing their input state.
    private static Grid SettingsColumns(FrameworkElement first, FrameworkElement second, double breakpoint,
        double firstWeight = 1, double secondWeight = 1)
    {
        var layout = new Grid { ColumnSpacing = 24 };
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(firstWeight, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(secondWeight, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(second, 1);
        layout.Children.Add(first);
        layout.Children.Add(second);
        const double hysteresis = 20;
        bool? lastNarrow = null;
        layout.SizeChanged += (_, e) =>
        {
            var width = e.NewSize.Width;
            if (width <= 0 || double.IsNaN(width) || double.IsInfinity(width)) return;
            bool narrow = lastNarrow == true ? width < breakpoint + hysteresis : width < breakpoint;
            if (lastNarrow == narrow) return;
            lastNarrow = narrow;
            Grid.SetColumnSpan(first, narrow ? 2 : 1);
            Grid.SetColumn(second, narrow ? 0 : 1);
            Grid.SetColumnSpan(second, narrow ? 2 : 1);
            Grid.SetRow(second, narrow ? 1 : 0);
            layout.RowSpacing = narrow ? 8 : 0;
        };
        return layout;
    }

    private ContentControl _resetPaletteHost = new();

    private void BuildAppearanceCategory()
    {
        var page = CreateCategoryPanel("appearance");
        var theme = new StackPanel();
        theme.Children.Add(SettingsColumns(_appearanceThemeRows, _appearanceFamilyRows, 760));
        AddSection(page, T("主题与风格", "Theme and style"), "", theme);
        _resetPaletteHost = new ContentControl();
        AddSection(page, T("界面配色", "Interface colours"), "", _appearanceColorRows, _resetPaletteHost);
        _appearanceBackgroundRows.Margin = new Thickness(10, 4, 10, 0);
        AddSection(page, T("背景图片", "Background image"), "", _appearanceBackgroundRows);
        AddSection(page, T("界面布局", "Interface layout"), "", _appearanceLayoutRows);
    }

    private void BuildLyricsCategory()
    {
        var page = CreateCategoryPanel("lyrics");
        void AddEditor(string title, StackPanel controls, StackPanel preview, bool desktop)
        {
            var body = new StackPanel();
            var sample = LyricSample(preview, desktop);
            body.Children.Add(SettingsColumns(controls, sample, 800, 56, 44));
            AddSection(page, title, "", body);
        }
        AddEditor(T("播放页歌词", "Now playing lyrics"), _lyricsPageRows, _lyricsPagePreviewRows, false);
        AddEditor(T("桌面歌词", "Desktop lyrics"), _lyricsDesktopRows, _lyricsDesktopPreviewRows, true);
        AddSection(page, T("歌词来源", "Lyrics sources"), "", _lyricsSourceRows);
        AddSection(page, T("在线歌词源管理", "Online lyric sources"), "", _lyricsSourceListRows);
        AddSection(page, T("在线封面源管理", "Online cover sources"), "", _coverSourceListRows);
    }

    private void BuildShortcutsCategory()
    {
        var category = CreateCategoryPanel("shortcuts");
        AddSection(category, T("按键绑定", "Key bindings"), T("应用快捷键；重复组合会明确提示", "Application shortcuts; duplicates are reported"), _shortcutsCategoryRows);
    }

    private void BuildAboutCategory()
    {
        var category = CreateCategoryPanel("about");
        AddSection(category, T("应用信息", "Application"), "", _aboutAppRows);
        AddSection(category, T("软件更新", "Software updates"), "", _aboutUpdateRows);
        AddSection(category, T("高级诊断", "Diagnostics"), T("音频与运行性能诊断入口", "Audio and runtime diagnostic entry points"), _aboutDiagnosticsRows);
        AddSection(category, T("项目信息", "Project"), "", _aboutProjectRows);
    }
}
