using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage.Pickers;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Library;
using AuroraWinUI.Features.Settings;

namespace AuroraWinUI.Features.Shell;

/// <summary>
/// Settings -> Plugin management page: import local .js files, import remote .js or
/// subscription .json URLs, refresh subscriptions, toggle/reorder/update/delete plugins,
/// and inspect redacted error summaries.
/// </summary>
public sealed partial class MainWindow
{
    private PluginsStatePayload _pluginsState = new();
    private bool _pluginsBusy;
    private bool _pluginsMutating;
    private bool _pluginsDialogOpen;
    private string _pluginsBannerMessage = "";
    private bool _pluginsBannerIsError;

    private async Task LoadPluginsSettingsAsync()
    {
        if (_backend is null) return;
        try
        {
            var payload = await _backend.RequestPluginsStateAsync();
            DispatcherQueue.TryEnqueue(() =>
            {
                _pluginsState = payload;
                BuildPluginsSettingsPage();
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error("SettingsPlugins.LoadPluginsSettingsAsync", "Failed to load plugins state", ex);
        }
    }

    private void NotifyPluginsChanged()
    {
        _ = _onlineLibraryView?.RefreshPluginsAsync(forceReload: true);
        _ = _searchView?.RefreshPluginsAsync();
        _homeView?.RefreshOnlineHotTracks();
    }

    private void RunPluginUiTask(string tag, Func<Task> action)
    {
        _ = ExecutePluginUiTaskAsync(tag, action);
    }

    private async Task ExecutePluginUiTaskAsync(string tag, Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            AppLogger.Error(tag, "Unhandled plugin UI action error", ex);
        }
    }

    private void BuildPluginsSettingsPage()
    {
        BuildPluginsActionsRows();
        BuildPluginsOptionsRows();
        BuildPluginsListRows();
        BuildPluginsSubscriptionsRows();
    }

    private void BuildPluginsActionsRows()
    {
        _pluginsActionRows.Children.Clear();

        var bar = new WrapPanel
        {
            HorizontalSpacing = 8,
            VerticalSpacing = 8,
            Margin = new Thickness(0, 2, 0, 2),
        };

        var importFileBtn = ActionButton(T("导入本地文件", "Import local files"));
        importFileBtn.IsEnabled = !_pluginsBusy;
        importFileBtn.Click += (_, _) => RunPluginUiTask("SettingsPlugins.ImportLocal", ImportLocalPluginFileAsync);

        var importUrlBtn = ActionButton(T("通过 URL 导入", "Import from URL"));
        importUrlBtn.IsEnabled = !_pluginsBusy;
        importUrlBtn.Click += (_, _) => RunPluginUiTask("SettingsPlugins.ImportUrlDialog", ShowImportPluginUrlDialogAsync);

        var hasSubscriptions = _pluginsState.Subscriptions.Count > 0;
        var remotePluginCount = _pluginsState.Plugins.Count(p => !string.IsNullOrWhiteSpace(p.SrcUrl));
        var hasRefreshable = hasSubscriptions || remotePluginCount > 0;

        var refreshSubsBtn = ActionButton(_pluginsBusy
            ? T("正在刷新…", "Refreshing…")
            : T("刷新全部订阅", "Refresh all subscriptions"));
        refreshSubsBtn.IsEnabled = !_pluginsBusy && hasRefreshable;
        refreshSubsBtn.Click += (_, _) => RunPluginUiTask("SettingsPlugins.RefreshSubs", RefreshAllPluginSubscriptionsAsync);
        // Wrap in a Grid so ToolTip remains hoverable even when the button itself is disabled.
        var refreshSubsWrap = new Grid();
        refreshSubsWrap.Children.Add(refreshSubsBtn);
        ThemedDialogs.SetToolTip(
            refreshSubsWrap,
            hasRefreshable
                ? LocalizationService.Get("Refresh subscriptions and remote URL plugins")
                : LocalizationService.Get("No remote subscriptions or updatable URL plugins"));

        var exportAllBtn = ActionButton(T("导出全部插件", "Export all plugins"));
        exportAllBtn.IsEnabled = !_pluginsBusy && _pluginsState.Plugins.Count > 0;
        exportAllBtn.Click += (_, _) => RunPluginUiTask("SettingsPlugins.ExportAll", ExportAllPluginsAsync);

        bar.Children.Add(importFileBtn);
        bar.Children.Add(importUrlBtn);
        bar.Children.Add(refreshSubsWrap);
        bar.Children.Add(exportAllBtn);
        _pluginsActionRows.Children.Add(bar);

        _pluginsActionRows.Children.Add(new TextBlock
        {
            Text = T(
                "支持自动识别 MusicFree (.js)、洛雪音乐 LX (.js) 音源脚本、标准订阅清单与插件备份 (.json)。Aurora Music 不内置任何第三方音源插件。",
                "Automatically detects MusicFree (.js), LX Music (.js) audio source scripts, subscription manifests, and plugin backups (.json). Aurora Music bundles no third-party audio source plugins."),
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
        });

        if (!string.IsNullOrWhiteSpace(_pluginsBannerMessage))
        {
            var isDark = ThemedDialogs.IsAppDark;
            var bannerBg = _pluginsBannerIsError
                ? new SolidColorBrush(isDark
                    ? Windows.UI.Color.FromArgb(0xFF, 0x4A, 0x1A, 0x22)
                    : Windows.UI.Color.FromArgb(0xFF, 0xFD, 0xE7, 0xE9))
                : (Brush)Application.Current.Resources["FieldBrush"];
            var bannerBorder = _pluginsBannerIsError
                ? new SolidColorBrush(isDark
                    ? Windows.UI.Color.FromArgb(0xFF, 0xE6, 0x67, 0x73)
                    : Windows.UI.Color.FromArgb(0xFF, 0xD1, 0x34, 0x38))
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var bannerFg = _pluginsBannerIsError
                ? new SolidColorBrush(isDark
                    ? Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xEC, 0xEE)
                    : Windows.UI.Color.FromArgb(0xFF, 0x8E, 0x14, 0x18))
                : (Brush)Application.Current.Resources["AccentBrush"];
            var banner = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 8, 0, 0),
                Background = bannerBg,
                BorderBrush = bannerBorder,
                BorderThickness = _pluginsBannerIsError ? new Thickness(1) : new Thickness(0),
                Child = new TextBlock
                {
                    Text = _pluginsBannerMessage,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                    Foreground = bannerFg,
                },
            };
            _pluginsActionRows.Children.Add(banner);
        }
    }

    private void BuildPluginsOptionsRows()
    {
        _pluginsOptionsRows.Children.Clear();
        var lxToggle = new ToggleSwitch
        {
            IsOn = _pluginsState.AutoResolveWithLx,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
        };
        var lxReverting = false;
        lxToggle.Toggled += (_, _) =>
        {
            if (lxReverting || _backend is null) return;
            var desired = lxToggle.IsOn;
            lxToggle.IsEnabled = false;
            RunPluginUiTask("SettingsPlugins.LxToggle", async () =>
            {
                try
                {
                    var updated = await _backend.SetAutoResolveWithLxAsync(desired);
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        _pluginsState = updated;
                        lxToggle.IsEnabled = true;
                    });
                }
                catch (Exception ex)
                {
                    AppLogger.Error("SettingsPlugins.LxToggle", "Failed to update LX auto-resolve", ex);
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        lxReverting = true;
                        lxToggle.IsOn = !desired;
                        lxReverting = false;
                        lxToggle.IsEnabled = true;
                    });
                }
            });
        };
        AddSettingsRow(_pluginsOptionsRows, new SettingsRow
        {
            Icon = "\uE8D6",
            Title = T("缺失直链时自动调用 LX 音源插件解析", "Auto-resolve stream URL with LX plugins"),
            Description = T(
                "当搜索或曲库结果未能直接返回可播放链接时，按优先级尝试使用已启用的 LX 音源解析插件补全直链",
                "When a search result has no direct stream URL, automatically try enabled LX audio source plugins by priority"),
            RowContent = lxToggle,
        });
    }

    private void BuildPluginsListRows()
    {
        _pluginsListRows.Children.Clear();
        var plugins = _pluginsState.Plugins.OrderBy(p => p.Priority).ToList();
        if (plugins.Count == 0)
        {
            _pluginsListRows.Children.Add(new TextBlock
            {
                Text = T(
                    "尚未安装任何插件。点击上方「导入本地文件」或「通过 URL 导入」添加兼容插件。",
                    "No plugins installed yet. Use \"Import local files\" or \"Import from URL\" above to add compatible plugins."),
                FontSize = 12.5,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 6),
            });
            return;
        }

        for (var i = 0; i < plugins.Count; i++)
        {
            var plugin = plugins[i];
            var isFirst = i == 0;
            var isLast = i == plugins.Count - 1;
            _pluginsListRows.Children.Add(BuildPluginCard(plugin, isFirst, isLast));
        }
    }

    private FrameworkElement BuildPluginCard(PluginInfo plugin, bool isFirst, bool isLast)
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 8),
            Background = (Brush)Application.Current.Resources["CardBackgroundBrush"],
        };
        var root = new Grid { ColumnSpacing = 12 };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleRow.Children.Add(new TextBlock
        {
            Text = plugin.Name,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        titleRow.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 1, 6, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Background = (Brush)Application.Current.Resources["SelectedBrush"],
            Child = new TextBlock
            {
                Text = plugin.IsLxMusic
                    ? $"{plugin.ProtocolBadge} · {T("音源解析插件", "Audio source resolver plugin")}"
                    : plugin.ProtocolBadge,
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["AccentBrush"],
            },
        });
        if (!string.IsNullOrWhiteSpace(plugin.Version))
        {
            titleRow.Children.Add(new TextBlock
            {
                Text = "v" + plugin.Version,
                FontSize = 11.5,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        left.Children.Add(titleRow);

        var metaParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(plugin.Author))
            metaParts.Add($"{T("作者", "Author")}: {plugin.Author}");
        if (!string.IsNullOrWhiteSpace(plugin.Description))
            metaParts.Add(plugin.Description);
        if (metaParts.Count > 0)
        {
            left.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", metaParts),
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                TextWrapping = TextWrapping.Wrap,
            });
        }

        if (!string.IsNullOrWhiteSpace(plugin.LastError))
        {
            var isDark = ThemedDialogs.IsAppDark;
            var errBg = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(0xFF, 0x52, 0x1D, 0x26)
                : Windows.UI.Color.FromArgb(0xFF, 0xFD, 0xE2, 0xE4));
            var errBgHover = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(0xFF, 0x6A, 0x26, 0x32)
                : Windows.UI.Color.FromArgb(0xFF, 0xFA, 0xCD, 0xD2));
            var errBgPress = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(0xFF, 0x44, 0x16, 0x1F)
                : Windows.UI.Color.FromArgb(0xFF, 0xF5, 0xB8, 0xBF));
            var errBorder = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(0xFF, 0xF0, 0x6A, 0x76)
                : Windows.UI.Color.FromArgb(0xFF, 0xD1, 0x34, 0x38));
            var errFg = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xEC, 0xEE)
                : Windows.UI.Color.FromArgb(0xFF, 0x8E, 0x14, 0x18));

            var errContent = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
            };
            errContent.Children.Add(new FontIcon
            {
                Glyph = "\uE7BA",
                FontSize = 12,
                Foreground = errFg,
                VerticalAlignment = VerticalAlignment.Center,
            });
            errContent.Children.Add(new TextBlock
            {
                Text = T("查看最近错误摘要", "View last error summary"),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = errFg,
                VerticalAlignment = VerticalAlignment.Center,
            });

            var errBtn = new Button
            {
                Content = errContent,
                Padding = new Thickness(10, 5, 11, 5),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Background = errBg,
                BorderBrush = errBorder,
                Foreground = errFg,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 4, 0, 0),
            };
            errBtn.Resources["ButtonBackgroundPointerOver"] = errBgHover;
            errBtn.Resources["ButtonBackgroundPressed"] = errBgPress;
            errBtn.Resources["ButtonBorderBrushPointerOver"] = errBorder;
            errBtn.Resources["ButtonBorderBrushPressed"] = errBorder;
            errBtn.Resources["ButtonForegroundPointerOver"] = errFg;
            errBtn.Resources["ButtonForegroundPressed"] = errFg;
            errBtn.Click += (_, _) => RunPluginUiTask("SettingsPlugins.ShowError", () => ShowPluginErrorDialogAsync(plugin));
            left.Children.Add(errBtn);
        }

        Grid.SetColumn(left, 0);

        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var upBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE74A", FontSize = 11 },
            IsEnabled = !isFirst && !_pluginsBusy,
            Padding = new Thickness(7, 6, 7, 6),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        ThemedDialogs.SetToolTip(upBtn, T("提高优先级", "Increase priority"));
        upBtn.Click += (_, _) => RunPluginUiTask("SettingsPlugins.MoveUp", () => MovePluginAsync(plugin.Id, -1));

        var downBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE74B", FontSize = 11 },
            IsEnabled = !isLast && !_pluginsBusy,
            Padding = new Thickness(7, 6, 7, 6),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        ThemedDialogs.SetToolTip(downBtn, T("降低优先级", "Decrease priority"));
        downBtn.Click += (_, _) => RunPluginUiTask("SettingsPlugins.MoveDown", () => MovePluginAsync(plugin.Id, 1));

        var testBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE9D9", FontSize = 12 },
            IsEnabled = !_pluginsBusy,
            Padding = new Thickness(7, 6, 7, 6),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        ThemedDialogs.SetToolTip(testBtn, T("检测插件可用性", "Test plugin availability"));
        testBtn.Click += (_, _) => RunPluginUiTask("SettingsPlugins.TestPlugin", () => TestPluginAvailabilityAsync(plugin));
        controls.Children.Add(testBtn);

        var hasSrcUrl = !string.IsNullOrWhiteSpace(plugin.SrcUrl);
        var updateBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE72C", FontSize = 12 },
            IsEnabled = hasSrcUrl && !_pluginsBusy,
            Padding = new Thickness(7, 6, 7, 6),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        };
        if (hasSrcUrl)
        {
            updateBtn.Click += (_, _) => RunPluginUiTask("SettingsPlugins.CheckUpdate", () => CheckPluginUpdateAsync(plugin));
        }
        var updateWrap = new Grid();
        updateWrap.Children.Add(updateBtn);
        ThemedDialogs.SetToolTip(
            updateWrap,
            hasSrcUrl
                ? T("检查更新", "Check for updates")
                : LocalizationService.Get("Local plugin without remote update URL"));
        controls.Children.Add(updateWrap);

        var toggle = new ToggleSwitch
        {
            IsOn = plugin.Enabled,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            IsEnabled = !_pluginsBusy,
        };
        var toggleReverting = false;
        toggle.Toggled += (_, _) =>
        {
            if (toggleReverting || _backend is null) return;
            var desired = toggle.IsOn;
            toggle.IsEnabled = false;
            RunPluginUiTask("SettingsPlugins.Toggle", async () =>
            {
                try
                {
                    var updated = await _backend.SetPluginEnabledAsync(plugin.Id, desired);
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        _pluginsState = updated;
                        BuildPluginsListRows();
                        NotifyPluginsChanged();
                    });
                }
                catch (Exception ex)
                {
                    AppLogger.Error("SettingsPlugins.Toggle", "Toggle plugin failed", ex);
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        toggleReverting = true;
                        toggle.IsOn = !desired;
                        toggleReverting = false;
                        toggle.IsEnabled = !_pluginsBusy;
                    });
                }
            });
        };

        var deleteBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE74D", FontSize = 12 },
            IsEnabled = !_pluginsBusy,
            Padding = new Thickness(7, 6, 7, 6),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Foreground = (Brush)Application.Current.Resources["DangerBrush"],
        };
        ThemedDialogs.SetToolTip(deleteBtn, T("删除插件", "Remove plugin"));
        deleteBtn.Click += (_, _) => RunPluginUiTask("SettingsPlugins.Remove", () => ConfirmRemovePluginAsync(plugin));

        controls.Children.Add(upBtn);
        controls.Children.Add(downBtn);
        controls.Children.Add(toggle);
        controls.Children.Add(deleteBtn);
        Grid.SetColumn(controls, 1);

        root.Children.Add(left);
        root.Children.Add(controls);
        card.Child = root;
        return card;
    }

    private void BuildPluginsSubscriptionsRows()
    {
        _pluginsSubRows.Children.Clear();
        if (_pluginsState.Subscriptions.Count == 0)
        {
            _pluginsSubRows.Children.Add(new TextBlock
            {
                Text = T("暂无订阅清单", "No plugin subscriptions"),
                FontSize = 12.5,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            });
            return;
        }
        foreach (var sub in _pluginsState.Subscriptions)
        {
            var box = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 6),
                Background = (Brush)Application.Current.Resources["CardBackgroundBrush"],
            };
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var stack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(new TextBlock
            {
                Text = $"{sub.Name} ({sub.PluginCount})",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            stack.Children.Add(new TextBlock
            {
                Text = sub.Url,
                FontSize = 11.5,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            if (!string.IsNullOrWhiteSpace(sub.LastError))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = sub.LastError,
                    FontSize = 11.5,
                    Foreground = (Brush)Application.Current.Resources["DangerBrush"],
                    TextWrapping = TextWrapping.Wrap,
                });
            }
            Grid.SetColumn(stack, 0);

            var capturedSub = sub;
            var removeSubBtn = new Button
            {
                Content = new FontIcon { Glyph = "\uE74D", FontSize = 12 },
                IsEnabled = !_pluginsBusy,
                Padding = new Thickness(7, 6, 7, 6),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Foreground = (Brush)Application.Current.Resources["DangerBrush"],
            };
            ThemedDialogs.SetToolTip(removeSubBtn, T("删除订阅", "Remove subscription"));
            removeSubBtn.Click += (_, _) => RunPluginUiTask("SettingsPlugins.RemoveSub", () => ConfirmRemoveSubscriptionAsync(capturedSub));
            Grid.SetColumn(removeSubBtn, 1);

            row.Children.Add(stack);
            row.Children.Add(removeSubBtn);
            box.Child = row;
            _pluginsSubRows.Children.Add(box);
        }
    }

    private async Task ImportLocalPluginFileAsync()
    {
        if (_backend is null || _pluginsBusy) return;
        try
        {
            var picker = new FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            picker.FileTypeFilter.Add(".js");
            picker.FileTypeFilter.Add(".json");
            var files = await picker.PickMultipleFilesAsync();
            if (files is null || files.Count == 0) return;

            var paths = files
                .Select(f => f?.Path ?? "")
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .ToList();
            if (paths.Count == 0) return;

            _pluginsBusy = true;
            _pluginsBannerMessage = T("正在导入插件…", "Importing plugin…");
            _pluginsBannerIsError = false;
            BuildPluginsSettingsPage();

            var result = paths.Count == 1
                ? await _backend.ImportPluginFileAsync(paths[0])
                : await _backend.ImportPluginFilesAsync(paths);
            DispatcherQueue.TryEnqueue(() =>
            {
                _pluginsBusy = false;
                _pluginsState = result;
                ApplyImportOutcomeBanner(result);
                BuildPluginsSettingsPage();
                NotifyPluginsChanged();
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error("SettingsPlugins.ImportLocalPluginFileAsync", "Import local plugin failed", ex);
            DispatcherQueue.TryEnqueue(() =>
            {
                _pluginsBusy = false;
                _pluginsBannerMessage = T("插件导入失败", "Plugin import failed");
                _pluginsBannerIsError = true;
                BuildPluginsSettingsPage();
            });
        }
    }

    private async Task ExportAllPluginsAsync()
    {
        if (_backend is null || _pluginsBusy) return;
        try
        {
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                SuggestedFileName = $"aurora-plugins-backup-{DateTime.Now:yyyyMMdd}",
            };
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
            picker.FileTypeChoices.Add(T("Aurora 插件备份 (.json)", "Aurora plugin backup (.json)"), new List<string> { ".json" });

            var file = await picker.PickSaveFileAsync();
            if (file is null || string.IsNullOrWhiteSpace(file.Path)) return;

            _pluginsBusy = true;
            _pluginsBannerMessage = T("正在导出插件备份…", "Exporting plugin backup…");
            _pluginsBannerIsError = false;
            BuildPluginsSettingsPage();

            var result = await _backend.ExportPluginsBackupAsync(file.Path);
            DispatcherQueue.TryEnqueue(() =>
            {
                _pluginsBusy = false;
                _pluginsState = result;
                if (!string.IsNullOrWhiteSpace(result.Error))
                {
                    _pluginsBannerMessage = $"{T("插件导出失败", "Plugin export failed")}: {result.Error}";
                    _pluginsBannerIsError = true;
                }
                else
                {
                    var count = result.Message.StartsWith("exported:", StringComparison.Ordinal)
                        && int.TryParse(result.Message["exported:".Length..], out var parsed)
                        ? parsed
                        : result.Plugins.Count;
                    _pluginsBannerMessage = string.Format(
                        T("已导出 {0} 个插件到备份文件", "Exported {0} plugin(s) to backup file"),
                        count);
                    _pluginsBannerIsError = false;
                }
                BuildPluginsSettingsPage();
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error("SettingsPlugins.ExportAllPluginsAsync", "Export plugins backup failed", ex);
            DispatcherQueue.TryEnqueue(() =>
            {
                _pluginsBusy = false;
                _pluginsBannerMessage = T("插件导出失败", "Plugin export failed");
                _pluginsBannerIsError = true;
                BuildPluginsSettingsPage();
            });
        }
    }

    private async Task ShowImportPluginUrlDialogAsync()
    {
        if (_backend is null || _pluginsBusy || _pluginsDialogOpen || MainXamlRoot is null) return;
        _pluginsDialogOpen = true;
        ContentDialogResult res;
        string url;
        try
        {
            var input = new TextBox
            {
                Style = (Style)Application.Current.Resources["SettingsTextInputStyle"],
                PlaceholderText = "https://example.com/plugins.json",
                Width = 420,
            };
            var body = new StackPanel { Spacing = 8 };
            body.Children.Add(new TextBlock
            {
                Text = T(
                    "输入单个插件 (.js) 或插件订阅清单 (.json) 的公网 HTTPS 地址：",
                    "Enter a public HTTPS URL for a single plugin (.js) or subscription manifest (.json):"),
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            });
            body.Children.Add(input);

            var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
            {
                Title = T("通过 URL 导入插件", "Import plugin from URL"),
                Content = body,
                PrimaryButtonText = T("导入", "Import"),
                CloseButtonText = T("取消", "Cancel"),
                DefaultButton = ContentDialogButton.Primary,
            }, MainXamlRoot);

            res = await ThemedDialogs.ShowSafeAsync(dialog, MainXamlRoot, applyTheme: false, context: "SettingsPlugins.ImportUrl") ?? ContentDialogResult.None;
            url = input.Text.Trim();
        }
        finally
        {
            _pluginsDialogOpen = false;
        }
        if (res != ContentDialogResult.Primary || string.IsNullOrEmpty(url)) return;

        _pluginsBusy = true;
        _pluginsBannerMessage = T("正在拉取并校验插件…", "Fetching and validating plugin…");
        _pluginsBannerIsError = false;
        BuildPluginsSettingsPage();

        try
        {
            var payload = await _backend.ImportPluginUrlAsync(url);
            DispatcherQueue.TryEnqueue(() =>
            {
                _pluginsBusy = false;
                _pluginsState = payload;
                ApplyImportOutcomeBanner(payload);
                BuildPluginsSettingsPage();
                NotifyPluginsChanged();
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error("SettingsPlugins.ImportUrl", "Import plugin URL failed", ex);
            DispatcherQueue.TryEnqueue(() =>
            {
                _pluginsBusy = false;
                _pluginsBannerMessage = T("插件导入失败", "Plugin import failed");
                _pluginsBannerIsError = true;
                BuildPluginsSettingsPage();
            });
        }
    }

    private async Task RefreshAllPluginSubscriptionsAsync()
    {
        if (_backend is null || _pluginsBusy) return;
        _pluginsBusy = true;
        _pluginsBannerMessage = LocalizationService.Get("Refreshing subscriptions and remote plugins…");
        _pluginsBannerIsError = false;
        BuildPluginsSettingsPage();

        try
        {
            var payload = await _backend.RefreshPluginSubscriptionsAsync();
            DispatcherQueue.TryEnqueue(() =>
            {
                _pluginsBusy = false;
                _pluginsState = payload;
                ApplyRefreshOutcomeBanner(payload);
                BuildPluginsSettingsPage();
                NotifyPluginsChanged();
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error("SettingsPlugins.RefreshSubs", "Refresh subscriptions failed", ex);
            var errDetail = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
            DispatcherQueue.TryEnqueue(() =>
            {
                _pluginsBusy = false;
                _pluginsBannerMessage = $"{T("订阅刷新失败", "Subscription refresh failed")}: {errDetail}";
                _pluginsBannerIsError = true;
                BuildPluginsSettingsPage();
            });
        }
    }

    private void ApplyRefreshOutcomeBanner(PluginsStatePayload payload)
    {
        if (!string.IsNullOrWhiteSpace(payload.Error))
        {
            _pluginsBannerMessage = $"{T("订阅刷新失败", "Subscription refresh failed")}: {payload.Error}";
            _pluginsBannerIsError = true;
            return;
        }
        var o = payload.ImportOutcome;
        if (o is not null)
        {
            var refreshedCount = o.Added + o.Updated + o.Skipped;
            var summary = string.Format(
                LocalizationService.Get("Refreshed {0} subscription(s)/plugin(s) ({1} updated, {2} up to date), {3} failed"),
                refreshedCount,
                o.Added + o.Updated,
                o.Skipped,
                o.Failed.Count);
            if (o.Failed.Count > 0)
            {
                var detail = string.Join("；", o.Failed.Take(3));
                if (o.Failed.Count > 3) detail += "…";
                summary += "\n" + detail;
                AppLogger.Warn("SettingsPlugins.RefreshSubs", $"Partial refresh failures ({o.Failed.Count}): {detail}");
            }
            _pluginsBannerMessage = summary;
            _pluginsBannerIsError = o.Failed.Count > 0;
        }
        else
        {
            _pluginsBannerMessage = T("插件列表已更新", "Plugin list updated");
            _pluginsBannerIsError = false;
        }
    }

    private async Task TestPluginAvailabilityAsync(PluginInfo plugin)
    {
        if (_backend is null || _pluginsBusy) return;
        _pluginsBusy = true;
        _pluginsBannerMessage = string.Format(
            T("正在检测插件「{0}」可用性…", "Testing plugin \"{0}\" availability…"),
            plugin.Name);
        _pluginsBannerIsError = false;
        BuildPluginsSettingsPage();
        try
        {
            var res = await _backend.TestPluginAsync(plugin.Id);
            DispatcherQueue.TryEnqueue(() =>
            {
                _pluginsBusy = false;
                var detailSuffix = string.IsNullOrWhiteSpace(res.Detail) ? "" : $" · {res.Detail}";
                if (res.Available)
                {
                    _pluginsBannerMessage = $"{plugin.Name}: {T("检测可用", "Available")} ({res.Protocol}, {res.LatencyMs} ms){detailSuffix}";
                    _pluginsBannerIsError = false;
                }
                else
                {
                    _pluginsBannerMessage = $"{plugin.Name}: {T("检测不可用", "Unavailable")}{detailSuffix}";
                    _pluginsBannerIsError = true;
                }
                BuildPluginsSettingsPage();
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error("SettingsPlugins.TestPluginAvailabilityAsync", "Plugin test failed", ex);
            DispatcherQueue.TryEnqueue(() =>
            {
                _pluginsBusy = false;
                _pluginsBannerMessage = $"{plugin.Name}: {T("检测失败", "Test failed")} ({ex.Message})";
                _pluginsBannerIsError = true;
                BuildPluginsSettingsPage();
            });
        }
    }

    private async Task CheckPluginUpdateAsync(PluginInfo plugin)
    {
        if (_backend is null || _pluginsBusy) return;
        _pluginsBusy = true;
        _pluginsBannerMessage = T("正在检查插件更新…", "Checking plugin update…");
        _pluginsBannerIsError = false;
        BuildPluginsSettingsPage();
        try
        {
            var payload = await _backend.CheckPluginUpdateAsync(plugin.Id);
            DispatcherQueue.TryEnqueue(() =>
            {
                _pluginsBusy = false;
                _pluginsState = payload;
                if (!string.IsNullOrWhiteSpace(payload.Error))
                {
                    _pluginsBannerMessage = $"{T("检查更新失败", "Update check failed")} ({plugin.Name}): {payload.Error}";
                    _pluginsBannerIsError = true;
                }
                else
                {
                    _pluginsBannerMessage = payload.Message.StartsWith("updated:", StringComparison.Ordinal)
                        ? $"{T("插件已更新", "Plugin updated")}: {plugin.Name} ({payload.Message["updated:".Length..]})"
                        : $"{plugin.Name}: {T("已是最新版本", "Already up to date")}";
                    _pluginsBannerIsError = false;
                }
                BuildPluginsSettingsPage();
                NotifyPluginsChanged();
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error("SettingsPlugins.CheckUpdate", "Check plugin update failed", ex);
            DispatcherQueue.TryEnqueue(() =>
            {
                _pluginsBusy = false;
                _pluginsBannerMessage = T("检查更新失败", "Update check failed");
                _pluginsBannerIsError = true;
                BuildPluginsSettingsPage();
            });
        }
    }

    private async Task MovePluginAsync(string pluginId, int direction)
    {
        if (_backend is null || _pluginsBusy || _pluginsMutating) return;
        _pluginsMutating = true;
        try
        {
            var payload = await _backend.MovePluginAsync(pluginId, direction);
            DispatcherQueue.TryEnqueue(() =>
            {
                _pluginsState = payload;
                BuildPluginsListRows();
                NotifyPluginsChanged();
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error("SettingsPlugins.MovePlugin", "Move plugin failed", ex);
        }
        finally
        {
            _pluginsMutating = false;
        }
    }

    private async Task ConfirmRemovePluginAsync(PluginInfo plugin)
    {
        if (_backend is null || _pluginsDialogOpen || MainXamlRoot is null) return;
        _pluginsDialogOpen = true;
        ContentDialogResult confirm;
        try
        {
            var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
            {
                Title = T("删除插件", "Remove plugin"),
                Content = new TextBlock
                {
                    Text = string.Format(T("确定要删除插件「{0}」吗？其本地脚本与缓存状态将被一并清理。", "Remove plugin \"{0}\"? Its local script and cached state will be cleaned up."), plugin.Name),
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = T("删除", "Remove"),
                CloseButtonText = T("取消", "Cancel"),
            }, MainXamlRoot, destructive: true);
            confirm = await ThemedDialogs.ShowSafeAsync(dialog, MainXamlRoot, destructive: true, applyTheme: false, context: "SettingsPlugins.ConfirmDelete") ?? ContentDialogResult.None;
        }
        finally
        {
            _pluginsDialogOpen = false;
        }
        if (confirm != ContentDialogResult.Primary) return;

        try
        {
            var payload = await _backend.RemovePluginAsync(plugin.Id);
            DispatcherQueue.TryEnqueue(() =>
            {
                _pluginsState = payload;
                _pluginsBannerMessage = $"{T("已删除插件", "Plugin removed")}: {plugin.Name}";
                _pluginsBannerIsError = false;
                BuildPluginsSettingsPage();
                NotifyPluginsChanged();
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error("SettingsPlugins.RemovePlugin", "Remove plugin failed", ex);
        }
    }

    private async Task ConfirmRemoveSubscriptionAsync(PluginSubscriptionInfo sub)
    {
        if (_backend is null || _pluginsDialogOpen || MainXamlRoot is null) return;
        _pluginsDialogOpen = true;
        ContentDialogResult confirm;
        try
        {
            var displayName = string.IsNullOrWhiteSpace(sub.Name) ? sub.Url : sub.Name;
            var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
            {
                Title = T("删除订阅", "Remove subscription"),
                Content = new TextBlock
                {
                    Text = string.Format(
                        T("确定要删除订阅「{0}」吗？已安装的插件会保留，后续将不再自动刷新该订阅地址。", "Remove subscription \"{0}\"? Installed plugins will be kept, and this URL will no longer be refreshed."),
                        displayName),
                    TextWrapping = TextWrapping.Wrap,
                },
                PrimaryButtonText = T("删除", "Remove"),
                CloseButtonText = T("取消", "Cancel"),
            }, MainXamlRoot, destructive: true);
            confirm = await ThemedDialogs.ShowSafeAsync(dialog, MainXamlRoot, destructive: true, applyTheme: false, context: "SettingsPlugins.ConfirmDelete") ?? ContentDialogResult.None;
        }
        finally
        {
            _pluginsDialogOpen = false;
        }
        if (confirm != ContentDialogResult.Primary) return;

        try
        {
            var payload = await _backend.RemovePluginSubscriptionAsync(sub.Url);
            DispatcherQueue.TryEnqueue(() =>
            {
                _pluginsState = payload;
                _pluginsBannerMessage = $"{T("已删除订阅", "Subscription removed")}: {(string.IsNullOrWhiteSpace(sub.Name) ? sub.Url : sub.Name)}";
                _pluginsBannerIsError = false;
                BuildPluginsSettingsPage();
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error("SettingsPlugins.RemoveSubscription", "Remove plugin subscription failed", ex);
        }
    }

    private async Task ShowPluginErrorDialogAsync(PluginInfo plugin)
    {
        if (_pluginsDialogOpen || MainXamlRoot is null) return;
        _pluginsDialogOpen = true;
        try
        {
            var raw = (plugin.LastError ?? "").Trim();
            var isTimeout = raw.Contains("Timed out waiting for", StringComparison.OrdinalIgnoreCase) ||
                raw.Contains("TimeoutCancellationException", StringComparison.OrdinalIgnoreCase) ||
                raw.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
                raw.Contains("HttpTimeoutException", StringComparison.OrdinalIgnoreCase);
            var friendly = isTimeout
                ? AuroraWinUI.Core.LocalizationService.Get("Plugin request timed out")
                : raw;
            AppLogger.Diag("SettingsPlugins.ShowPluginError", $"Showing plugin error for '{plugin.Name}': {raw}");

            var dark = ThemedDialogs.IsAppDark;
            var stack = new StackPanel { Spacing = 10, MaxWidth = 440 };
            stack.Children.Add(new TextBlock
            {
                Text = friendly,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
                Foreground = ThemedDialogs.PrimaryTextBrush(dark),
            });
            if (isTimeout && !string.IsNullOrEmpty(raw))
            {
                stack.Children.Add(new Expander
                {
                    Header = AuroraWinUI.Core.LocalizationService.Get("Technical details"),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = new TextBlock
                    {
                        Text = raw,
                        FontSize = 11.5,
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true,
                        Foreground = ThemedDialogs.SecondaryTextBrush(dark),
                    },
                });
            }

            var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
            {
                Title = $"{plugin.Name} · {T("最近错误摘要", "Last error summary")}",
                Content = stack,
                CloseButtonText = T("关闭", "Close"),
            }, MainXamlRoot);
            await ThemedDialogs.ShowSafeAsync(dialog, MainXamlRoot, applyTheme: false, context: "SettingsPlugins.Info");
        }
        finally
        {
            _pluginsDialogOpen = false;
        }
    }

    private void ApplyImportOutcomeBanner(PluginsStatePayload payload)
    {
        if (!string.IsNullOrWhiteSpace(payload.Error))
        {
            _pluginsBannerMessage = $"{T("插件导入失败", "Plugin import failed")}: {payload.Error}";
            _pluginsBannerIsError = true;
            return;
        }
        var o = payload.ImportOutcome;
        if (o is not null)
        {
            var summary = string.Format(
                T("已导入 {0} 个插件，更新 {1} 个，跳过 {2} 个", "Imported {0} plugin(s), updated {1}, skipped {2}"),
                o.Added, o.Updated, o.Skipped);
            if (o.Failed.Count > 0)
            {
                summary += string.Format(T("，失败 {0} 个", ", failed {0}"), o.Failed.Count);
            }
            _pluginsBannerMessage = summary;
            _pluginsBannerIsError = o.Failed.Count > 0 && o.Added == 0 && o.Updated == 0;
        }
        else
        {
            _pluginsBannerMessage = T("插件列表已更新", "Plugin list updated");
            _pluginsBannerIsError = false;
        }
    }
}
