using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Settings;

namespace AuroraWinUI.Features.Shell;

/// <summary>
/// General settings page: basic app behavior, navigation/home visibility, library folders,
/// storage, background intervals and maintenance. All rows use the shared settings design.
/// </summary>
public sealed partial class MainWindow
{
    private static string T(string zh, string en)
    {
        var translated = LocalizationService.Get(en);
        if (!string.Equals(translated, en, StringComparison.Ordinal)) return translated;
        return LocalizationService.IsChinese ? zh : en;
    }

    private void BuildGeneralSettings() => BuildGeneralSettingsPage();

    private void BuildGeneralSettingsPage()
    {
        BuildGeneralBasicRows();
        BuildGeneralNavigationRows();
        BuildGeneralHomeRows();
        BuildGeneralLibraryRows();
        BuildGeneralStorageRows();
        BuildGeneralBackgroundRows();
        BuildGeneralMaintenanceRows();
    }

    private void BuildGeneralBasicRows()
    {
        _generalBasicRows.Children.Clear();
        _buildingGeneral = true;
        try
        {
            var language = AuroraWinUI.Core.ThemedDialogs.ThemeCombo(new ComboBox
            {
                Style = (Style)Application.Current.Resources["SettingsComboStyle"],
                Width = 240,
            });
            foreach (var option in LanguageCatalog.Options) language.Items.Add(option.Label);
            for (var i = 0; i < LanguageCatalog.Options.Count; i++)
            {
                if (LanguageCatalog.Options[i].Name == _state.Language)
                {
                    language.SelectedIndex = i;
                    break;
                }
            }
            language.SelectionChanged += async (_, _) =>
            {
                if (_buildingGeneral || _backend is null) return;
                var index = language.SelectedIndex;
                if (index < 0 || index >= LanguageCatalog.Options.Count) return;
                var option = LanguageCatalog.Options[index];
                if (option.Name == _state.Language) return;
                try
                {
                    var enumName = LanguageEnumName(option);
                    var code = LanguageCode(enumName);
                    LocalizationService.SwitchImmediate(enumName, code);
                    ApplyLocalizedChrome();
                    await _backend.SetLanguageAsync(enumName);
                    _backendLanguage = enumName;
                    await LoadLocalizationAsync(enumName);
                }
                catch (Exception ex)
                {
                    AppLogger.Error("SettingsGeneral.LanguageChanged", "Hot-switch language failed", ex);
                }
            };
            AddSettingsRow(_generalBasicRows, new SettingsRow
            {
                Icon = "\uE8C1",
                Title = T("界面语言", "Language"),
                Description = T("修改后立即生效", "Changes apply immediately"),
                RowContent = language,
            });

            var nickname = new TextBox
            {
                Style = (Style)Application.Current.Resources["SettingsTextInputStyle"],
                Width = 220,
                MaxLength = 80,
                Text = _state.DisplayName,
                PlaceholderText = T("未设置", "Not set"),
            };
            var saveNickname = ActionButton(T("保存", "Save"));
            SettingsRow? nicknameRow = null;
            async Task SaveNicknameAsync()
            {
                if (_backend is null) return;
                var value = nickname.Text.Trim();
                if (value.Length > 80) value = value[..80];
                nickname.Text = value;
                await _backend.SetNicknameAsync(value);
                _homeView?.SetDisplayName(value);
                if (nicknameRow is not null)
                {
                    nicknameRow.Description = string.IsNullOrEmpty(value)
                        ? T("已清空显示名称", "Display name cleared")
                        : T("显示名称已保存", "Display name saved");
                }
            }
            saveNickname.Click += async (_, _) => await SaveNicknameAsync();
            nickname.KeyDown += async (_, args) =>
            {
                if (args.Key == Windows.System.VirtualKey.Enter)
                {
                    args.Handled = true;
                    await SaveNicknameAsync();
                }
            };
            var nicknameContent = Horizontal(nickname, saveNickname);
            nicknameRow = new SettingsRow
            {
                Icon = "\uE77B",
                Title = T("个人昵称", "Display name"),
                Description = T("显示在首页与账号区域", "Shown on the home page and account area"),
                RowContent = nicknameContent,
            };
            AddSettingsRow(_generalBasicRows, nicknameRow);

            var tray = new ToggleSwitch
            {
                IsOn = ShouldCloseToTray(),
                OnContent = "",
                OffContent = "",
                MinWidth = 0,
            };
            tray.Toggled += async (_, _) =>
            {
                if (_backend is not null)
                {
                    await ThemedDialogs.RunSafeAsync(() => PatchPlaybackAsync("closeToTray", tray.IsOn), "SettingsGeneral.CloseToTray");
                }
            };
            AddSettingsRow(_generalBasicRows, new SettingsRow
            {
                Icon = "\uE7F4",
                Title = T("关闭窗口时最小化到托盘", "Close to tray"),
                Description = T("关闭主窗口后继续在后台播放", "Keep playing in the background after closing"),
                RowContent = tray,
            });
        }
        finally
        {
            _buildingGeneral = false;
        }
    }

    private string? _pendingNavNotice;
    private string? _pendingHomeNotice;

    private void BuildGeneralNavigationRows()
    {
        _generalNavRows.Children.Clear();
        var navNotice = new TextBlock
        {
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            Margin = new Thickness(38, 4, 0, 0),
            Text = _pendingNavNotice ?? "",
            Visibility = string.IsNullOrEmpty(_pendingNavNotice) ? Visibility.Collapsed : Visibility.Visible,
        };
        var allPageNames = NavigationRegistry.Groups
            .SelectMany(g => g.Items)
            .Select(e => PageNameForRoute(e.Route))
            .Where(p => p is not null)
            .Select(p => p!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        foreach (var group in NavigationRegistry.Groups)
        {
            if (group.HeaderKey is not null)
            {
                _generalNavRows.Children.Add(new TextBlock
                {
                    Text = LocalizationService.Get(group.HeaderKey),
                    Style = (Style)Application.Current.Resources["SettingsRowTitleStyle"],
                    Foreground = (Brush)Application.Current.Resources["NavCategoryBrush"],
                    Margin = new Thickness(38, 8, 0, 4),
                });
            }
            var wrap = new WrapPanel
            {
                HorizontalSpacing = 8,
                VerticalSpacing = 8,
                Margin = new Thickness(38, 0, 0, 4),
            };
            var ordered = OrderedGroupEntries(group);
            for (var itemIdx = 0; itemIdx < ordered.Count; itemIdx++)
            {
                var entry = ordered[itemIdx];
                var page = PageNameForRoute(entry.Route);
                if (page is null) continue;
                var visible = !_hiddenPagesLocal.Contains(page);
                var fullLabel = LocalizationService.Get(entry.LabelKey);
                var chip = NavigationChip(ShortNavigationLabel(entry.LabelKey), visible, async () =>
                {
                    var hidden = new HashSet<string>(_hiddenPagesLocal, StringComparer.Ordinal);
                    if (!hidden.Contains(page))
                    {
                        var remaining = allPageNames.Count(p => !hidden.Contains(p) && p != page);
                        if (remaining < 1)
                        {
                            _pendingNavNotice = T("至少保留一个导航项可见", "Keep at least one navigation item visible");
                            navNotice.Text = _pendingNavNotice;
                            navNotice.Visibility = Visibility.Visible;
                            DispatcherQueue.TryEnqueue(BuildGeneralNavigationRows);
                            return;
                        }
                        hidden.Add(page);
                    }
                    else
                    {
                        hidden.Remove(page);
                    }
                    _pendingNavNotice = null;
                    navNotice.Visibility = Visibility.Collapsed;
                    _hiddenPagesLocal = hidden;
                    BuildNav();
                    if (_backend is not null) await _backend.SetHiddenPagesAsync(hidden);
                }, fullLabel, entry);

                if (ordered.Count > 1)
                {
                    var itemGroup = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 2,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    itemGroup.Children.Add(chip);

                    var canLeft = itemIdx > 0;
                    var canRight = itemIdx < ordered.Count - 1;
                    var capturedGroup = group;
                    var capturedPage = page;

                    var leftBtn = new Button
                    {
                        Content = new FontIcon { Glyph = "\uE76B", FontSize = 10 },
                        IsEnabled = canLeft,
                        Padding = new Thickness(5, 4, 5, 4),
                        MinWidth = 22,
                        MinHeight = 24,
                        CornerRadius = new CornerRadius(6),
                        BorderThickness = new Thickness(0),
                        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    };
                    ToolTipService.SetToolTip(leftBtn, T("向前移动", "Move earlier"));
                    leftBtn.Click += async (_, _) => await ThemedDialogs.RunSafeAsync(
                        () => MoveNavEntryAsync(capturedGroup, capturedPage, -1),
                        "SettingsGeneral.MoveNavLeft");

                    var rightBtn = new Button
                    {
                        Content = new FontIcon { Glyph = "\uE76C", FontSize = 10 },
                        IsEnabled = canRight,
                        Padding = new Thickness(5, 4, 5, 4),
                        MinWidth = 22,
                        MinHeight = 24,
                        CornerRadius = new CornerRadius(6),
                        BorderThickness = new Thickness(0),
                        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    };
                    ToolTipService.SetToolTip(rightBtn, T("向后移动", "Move later"));
                    rightBtn.Click += async (_, _) => await ThemedDialogs.RunSafeAsync(
                        () => MoveNavEntryAsync(capturedGroup, capturedPage, 1),
                        "SettingsGeneral.MoveNavRight");

                    itemGroup.Children.Add(leftBtn);
                    itemGroup.Children.Add(rightBtn);
                    wrap.Children.Add(itemGroup);
                }
                else
                {
                    wrap.Children.Add(chip);
                }
            }
            if (wrap.Children.Count > 0) _generalNavRows.Children.Add(wrap);
        }

        // Dynamic Quick Playlists sidebar group visibility toggle
        _generalNavRows.Children.Add(new TextBlock
        {
            Text = LocalizationService.Get("Quick playlists"),
            Style = (Style)Application.Current.Resources["SettingsRowTitleStyle"],
            Foreground = (Brush)Application.Current.Resources["NavCategoryBrush"],
            Margin = new Thickness(38, 8, 0, 4),
        });
        var qpWrap = new WrapPanel
        {
            HorizontalSpacing = 8,
            VerticalSpacing = 8,
            Margin = new Thickness(38, 0, 0, 4),
        };
        var qpVisible = !_hiddenPagesLocal.Contains("QUICK_PLAYLISTS");
        var qpNavEntry = new NavEntry("quickPlaylists", "Quick playlists", "\uE8FD", "#0EA89B",
            FeatureStatus.BusinessConnected, IconColorDark: "#2EE2D0", VectorIconKey: "lists");
        qpWrap.Children.Add(NavigationChip(LocalizationService.Get("Show quick playlists in sidebar"), qpVisible, async () =>
        {
            var hidden = new HashSet<string>(_hiddenPagesLocal, StringComparer.Ordinal);
            if (!hidden.Add("QUICK_PLAYLISTS")) hidden.Remove("QUICK_PLAYLISTS");
            _hiddenPagesLocal = hidden;
            BuildNav();
            if (_backend is not null) await _backend.SetHiddenPagesAsync(hidden);
        }, LocalizationService.Get("Quick playlists"), qpNavEntry));
        _generalNavRows.Children.Add(qpWrap);

        _generalNavRows.Children.Add(navNotice);
    }

    private async Task MoveNavEntryAsync(NavGroup group, string page, int delta)
    {
        var allOrdered = new List<string>();
        foreach (var g in NavigationRegistry.Groups)
        {
            var pages = OrderedGroupEntries(g)
                .Select(e => PageNameForRoute(e.Route))
                .Where(p => p is not null)
                .Select(p => p!)
                .ToList();
            if (ReferenceEquals(g, group))
            {
                var idx = pages.IndexOf(page);
                if (idx >= 0)
                {
                    var target = Math.Clamp(idx + delta, 0, pages.Count - 1);
                    if (target != idx)
                    {
                        pages.RemoveAt(idx);
                        pages.Insert(target, page);
                    }
                }
            }
            allOrdered.AddRange(pages);
        }
        _navOrderLocal = allOrdered;
        _navOrderSignature = string.Join(",", allOrdered);
        BuildNav();
        BuildGeneralNavigationRows();
        if (_backend is not null) await _backend.SetNavOrderAsync(allOrdered);
    }

    private void BuildGeneralHomeRows()
    {
        _generalHomeRows.Children.Clear();
        var homeNotice = new TextBlock
        {
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            Margin = new Thickness(38, 6, 0, 0),
            Text = _pendingHomeNotice ?? "",
            Visibility = string.IsNullOrEmpty(_pendingHomeNotice) ? Visibility.Collapsed : Visibility.Visible,
        };
        var wrap = new WrapPanel
        {
            HorizontalSpacing = 8,
            VerticalSpacing = 8,
            Margin = new Thickness(38, 2, 0, 0),
        };
        var sections = new[]
        {
            ("随机推荐", "Random picks", "RANDOM"),
            ("最近添加", "Recently added", "RECENT"),
            ("最近播放", "Recently played", "PLAYED"),
            ("最常播放", "Most played", "FREQUENT"),
        };
        foreach (var (zh, en, section) in sections)
        {
            var visible = !_hiddenHomeLocal.Contains(section);
            wrap.Children.Add(NavigationChip(T(zh, en), visible, async () =>
            {
                var hidden = new HashSet<string>(_hiddenHomeLocal, StringComparer.Ordinal);
                if (!hidden.Contains(section))
                {
                    var remaining = sections.Count(s => !hidden.Contains(s.Item3) && s.Item3 != section);
                    if (remaining < 1)
                    {
                        _pendingHomeNotice = T("至少保留一个首页栏目可见", "Keep at least one home section visible");
                        homeNotice.Text = _pendingHomeNotice;
                        homeNotice.Visibility = Visibility.Visible;
                        DispatcherQueue.TryEnqueue(BuildGeneralHomeRows);
                        return;
                    }
                    hidden.Add(section);
                }
                else
                {
                    hidden.Remove(section);
                }
                _pendingHomeNotice = null;
                homeNotice.Visibility = Visibility.Collapsed;
                _hiddenHomeLocal = hidden;
                if (_backend is not null) await _backend.SetHiddenHomeAsync(hidden);
                if (_homeView is not null) _ = _homeView.LoadAsync(silent: true);
            }));
        }
        _generalHomeRows.Children.Add(wrap);
        _generalHomeRows.Children.Add(homeNotice);
    }

    private void BuildGeneralLibraryRows()
    {
        _generalLibraryRows.Children.Clear();
        foreach (var folder in _state.Folders)
        {
            var path = folder;
            var folderCount = _state.FolderSongCounts.TryGetValue(path, out var cnt) ? cnt : 0;
            var remove = ActionButton(T("移除", "Remove"));
            remove.Style = (Style)Application.Current.Resources["SettingsDangerButtonStyle"];
            remove.Click += async (_, _) =>
            {
                if (_backend is not null)
                {
                    await ThemedDialogs.RunSafeAsync(async () =>
                    {
                        await _backend.RemoveFolderAsync(path);
                        BuildGeneralLibraryRows();
                    }, "SettingsGeneral.RemoveFolder");
                }
            };
            AddSettingsRow(_generalLibraryRows, new SettingsRow
            {
                Icon = "\uE8B7",
                Title = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar)),
                Description = $"{path} · {string.Format(LocalizationService.Get("Song count label"), folderCount)}",
                RowContent = remove,
            });
        }
        if (_state.Folders.Count == 0)
        {
            AddSettingsRow(_generalLibraryRows, new SettingsRow
            {
                Icon = "\uE8B7",
                Title = T("尚未添加本地音乐文件夹", "No local music folders"),
                Description = T("添加文件夹后会自动扫描曲库", "Add a folder to build your library"),
            });
        }

        var add = ActionButton(T("添加文件夹", "Add folder"));
        add.Click += AddFolder_Click;
        var rescan = ActionButton(T("重新扫描", "Rescan"));
        SettingsRow? maintenanceRow = null;
        rescan.Click += async (_, _) =>
        {
            await ThemedDialogs.RunSafeAsync(async () =>
            {
                if (_backend is null) return;
                rescan.IsEnabled = false;
                if (maintenanceRow is not null)
                {
                    maintenanceRow.Description = T("正在重新扫描本地文件夹…", "Rescanning local folders…");
                }
                try
                {
                    await _backend.ScanFoldersAsync();
                    await RefreshLocalCollectionViewsAsync();
                    BuildGeneralLibraryRows();
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("SettingsGeneral.RescanFolders", $"Rescan failed, falling back to scanFolders: {ex.Message}");
                    await ThemedDialogs.RunSafeAsync(() => _backend.SendAsync("scanFolders"), "SettingsGeneral.RescanFallback");
                }
                finally
                {
                    rescan.IsEnabled = true;
                }
            }, "SettingsGeneral.Rescan");
        };
        var lost = ActionButton(T("扫描丢失曲目", "Scan missing"));
        lost.Click += ScanLostSongs_Click;
        maintenanceRow = new SettingsRow
        {
            Icon = "\uE710",
            Title = T("曲库维护", "Library maintenance"),
            Description = string.Format(LocalizationService.Get("Local library maintenance count"), _state.LocalSongCount),
            RowContent = Horizontal(add, rescan, lost),
        };
        AddSettingsRow(_generalLibraryRows, maintenanceRow);
    }

    private void BuildGeneralStorageRows()
    {
        _generalStorageRows.Children.Clear();
        var wasBuildingGeneral = _buildingGeneral;
        _buildingGeneral = true;
        try
        {
        _generalStorageRows.Children.Add(FolderPathRow(
            T("服务器音乐下载目录", "Server download folder"),
            _playbackSettings?.DownloadDir ?? "", "downloadDir", "\uE896"));

        var qualityOptions = new[]
        {
            ("highest", LocalizationService.Get("Download quality highest default")),
            ("spatial", LocalizationService.Get("Download quality tier spatial")),
            ("master", LocalizationService.Get("Download quality tier master")),
            ("hires", LocalizationService.Get("Download quality tier hires")),
            ("lossless", LocalizationService.Get("Download quality tier lossless")),
            ("standard", LocalizationService.Get("Download quality tier standard")),
        };
        var currentQuality = PlaybackSettingsDto.NormalizeDownloadQuality(_playbackSettings?.DownloadQuality);
        var qualityCombo = ThemedDialogs.ThemeCombo(new ComboBox
        {
            Style = (Style)Application.Current.Resources["SettingsComboStyle"],
            Width = 240,
        });
        var selectedQualityIdx = 0;
        for (var i = 0; i < qualityOptions.Length; i++)
        {
            qualityCombo.Items.Add(new ComboBoxItem { Content = qualityOptions[i].Item2, Tag = qualityOptions[i].Item1 });
            if (string.Equals(qualityOptions[i].Item1, currentQuality, StringComparison.OrdinalIgnoreCase))
            {
                selectedQualityIdx = i;
            }
        }
        qualityCombo.SelectedIndex = selectedQualityIdx;
        qualityCombo.SelectionChanged += async (_, _) =>
        {
            if (_buildingGeneral || _buildingExtraSettings || _backend is null) return;
            if (qualityCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
            {
                await ThemedDialogs.RunSafeAsync(
                    () => _settingsStore.PatchAsync("downloadQuality", tag, SettingsChangeKind.General),
                    "SettingsGeneral.DownloadQuality");
            }
        };
        AddSettingsRow(_generalStorageRows, new SettingsRow
        {
            Icon = "\uE9E9",
            Title = LocalizationService.Get("Default download quality"),
            Description = LocalizationService.Get("Default download quality desc"),
            RowContent = qualityCombo,
        });

        var askToggle = new ToggleSwitch
        {
            IsOn = _playbackSettings?.AskDownloadQuality ?? true,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
        };
        askToggle.Toggled += async (_, _) =>
        {
            if (_buildingGeneral || _buildingExtraSettings || _backend is null) return;
            await ThemedDialogs.RunSafeAsync(
                () => _settingsStore.PatchAsync("askDownloadQuality", askToggle.IsOn, SettingsChangeKind.General),
                "SettingsGeneral.AskDownloadQuality");
        };
        AddSettingsRow(_generalStorageRows, new SettingsRow
        {
            Icon = "\uE897",
            Title = LocalizationService.Get("Ask quality before downloading"),
            Description = LocalizationService.Get("Ask quality before downloading desc"),
            RowContent = askToggle,
        });
        var customCacheDir = _playbackSettings?.CacheDirectory ?? "";
        var effectiveCacheDir = !string.IsNullOrWhiteSpace(customCacheDir)
            ? customCacheDir
            : (_playbackSettings?.EffectiveCacheDir ?? "");
        var cacheDisplay = !string.IsNullOrWhiteSpace(customCacheDir)
            ? customCacheDir
            : (!string.IsNullOrWhiteSpace(effectiveCacheDir)
                ? effectiveCacheDir
                : T("默认缓存目录", "Default cache folder"));
        _generalStorageRows.Children.Add(FolderPathRow(
            T("播放缓存目录", "Playback cache folder"),
            cacheDisplay, "cacheDirectory", "\uE7B8"));

        var used = Math.Max(_playbackSettings?.CacheUsedBytes ?? 0L, DirectorySize(effectiveCacheDir));
        var clear = ActionButton(T("清理播放缓存", "Clear cache"));
        SettingsRow? cacheSizeRow = null;
        clear.Click += async (_, _) =>
        {
            await ThemedDialogs.RunSafeAsync(async () =>
            {
                if (_backend is null) return;
                clear.IsEnabled = false;
                try
                {
                    await _backend.ClearCacheAsync();
                    await _settingsStore.LoadAsync(force: true, SettingsChangeKind.General);
                    BuildGeneralStorageRows();
                    if (_generalStorageRows.Children.LastOrDefault() is SettingsRow refreshedRow)
                    {
                        var remaining = Math.Max(_playbackSettings?.CacheUsedBytes ?? 0L, DirectorySize(_playbackSettings?.EffectiveCacheDir ?? ""));
                        refreshedRow.Description = remaining > 0
                            ? $"{T("播放缓存已清理", "Cache cleared")} · {FormatBytes(remaining)}"
                            : T("播放缓存已清理", "Cache cleared");
                    }
                }
                finally
                {
                    clear.IsEnabled = true;
                }
            }, "SettingsGeneral.ClearCache");
        };
        cacheSizeRow = new SettingsRow
        {
            Icon = "\uE74D",
            Title = T("当前缓存占用空间", "Cache size"),
            Description = used > 0 ? FormatBytes(used) : T("暂无缓存数据", "No cache data"),
            RowContent = clear,
        };
        AddSettingsRow(_generalStorageRows, cacheSizeRow);
        }
        finally
        {
            _buildingGeneral = wasBuildingGeneral;
        }
    }

    private void BuildGeneralBackgroundRows()
    {
        _generalBackgroundRows.Children.Clear();
        _generalBackgroundRows.Children.Add(IntervalRow(T("活动检查间隔", "Active check interval"),
            _playbackSettings?.CheckActiveSec ?? 3, "checkActiveSec",
            new[] { (1, "1 " + T("秒", "s")), (3, "3 " + T("秒", "s")), (5, "5 " + T("秒", "s")), (10, "10 " + T("秒", "s")) }));
        _generalBackgroundRows.Children.Add(IntervalRow(T("空闲检查间隔", "Idle check interval"),
            _playbackSettings?.CheckIdleSec ?? 30, "checkIdleSec",
            new[] { (10, "10 " + T("秒", "s")), (30, "30 " + T("秒", "s")), (60, "60 " + T("秒", "s")), (120, "120 " + T("秒", "s")) }));
        _generalBackgroundRows.Children.Add(IntervalRow(T("托盘检查间隔", "Tray check interval"),
            _playbackSettings?.CheckTraySec ?? 60, "checkTraySec",
            new[] { (30, "30 " + T("秒", "s")), (60, "60 " + T("秒", "s")), (120, "2 " + T("分钟", "min")), (300, "5 " + T("分钟", "min")) }));
    }

    private void BuildGeneralMaintenanceRows()
    {
        _generalMaintenanceRows.Children.Clear();
        var openLogs = ActionButton(T("打开日志文件夹", "Open log folder"));
        openLogs.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(AppLogger.LogDirectory);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"\"{AppLogger.LogDirectory}\"",
                    UseShellExecute = true,
                });
            }
            catch (Exception ex)
            {
                AppLogger.Error("SettingsGeneral", "Failed to open log folder", ex);
            }
        };
        AddSettingsRow(_generalMaintenanceRows, new SettingsRow
        {
            Icon = "\uE8B7",
            Title = T("诊断日志", "Diagnostic logs"),
            Description = T("查看本地错误与状态诊断日志（自动保留最近 14 天）",
                "Open local error and diagnostic logs (automatically kept for 14 days)"),
            RowContent = openLogs,
        });

        var restore = ActionButton(T("恢复默认设置", "Restore defaults"));
        restore.Style = (Style)Application.Current.Resources["SettingsDangerButtonStyle"];
        restore.Click += RestoreDefaults_Click;
        AddSettingsRow(_generalMaintenanceRows, new SettingsRow
        {
            Icon = "\uE777",
            Title = T("恢复默认设置", "Restore defaults"),
            Description = T("恢复主题、颜色、背景、歌词、播放与快捷键设置；服务器账号、音乐库、收藏、歌单和电台会保留。",
                "Reset theme, colors, background, lyrics, playback and shortcuts; accounts, library, favorites, playlists and radios are kept."),
            RowContent = restore,
        });
    }

    private static string ShortNavigationLabel(string key) => key switch
    {
        "Home" => T("首页", "Home"),
        "Search" => T("搜索", "Search"),
        "Now playing" => T("播放", "Playing"),
        "Listen together" => T("一起听", "Together"),
        "Local music" => T("本地", "Local"),
        "Music servers" => T("服务器", "Servers"),
        "Favorites" => T("收藏", "Favorites"),
        "My playlists" => T("歌单", "Playlists"),
        "Recent plays" => T("最近播放", "Recent"),
        "Listening stats" => T("听歌统计", "Stats"),
        "Offline cache & downloads" => T("离线缓存", "Cache"),
        "Radio" => T("电台", "Radio"),
        "Ambient sounds" => T("白噪音", "Ambient"),
        _ => LocalizationService.Get(key),
    };

    private static string LanguageEnumName(LanguageOption option) => option.Label switch
    {
        "简体中文" => "CHINESE",
        "繁體中文（台灣）" => "TRADITIONAL_TW",
        "繁體中文（香港）" => "TRADITIONAL_HK",
        "English" => "ENGLISH",
        "Deutsch" => "GERMAN",
        "Français" => "FRENCH",
        "Русский" => "RUSSIAN",
        "Español" => "SPANISH",
        "Português (Portugal)" => "PORTUGUESE_PT",
        "Português (Brasil)" => "PORTUGUESE_BR",
        "日本語" => "JAPANESE",
        "한국어" => "KOREAN",
        "Nederlands" => "DUTCH",
        "Italiano" => "ITALIAN",
        "Polski" => "POLISH",
        "Українська" => "UKRAINIAN",
        "Čeština" => "CZECH",
        "Svenska" => "SWEDISH",
        "Magyar" => "HUNGARIAN",
        _ => option.Name,
    };

    private Button NavigationChip(string label, bool selected, Func<Task> action, string? fullLabel = null, NavEntry? navEntry = null)
    {
        var check = new Border
        {
            Width = 11,
            Height = 11,
            CornerRadius = new CornerRadius(6),
            Background = selected
                ? (Brush)Application.Current.Resources["AccentBrush"]
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = (Brush)Application.Current.Resources["FaintBrush"],
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var text = new TextBlock
        {
            Text = label, Style = (Style)Application.Current.Resources["SettingsRowTitleStyle"],
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 7,
            VerticalAlignment = VerticalAlignment.Center,
        };
        content.Children.Add(check);
        if (navEntry is not null)
        {
            var iconSize = Application.Current.Resources.TryGetValue("NavIconSize", out var rawSize) && rawSize is double d
                ? d
                : 21.0;
            var iconHost = new Grid
            {
                Width = 22,
                Height = 22,
                VerticalAlignment = VerticalAlignment.Center,
            };
            iconHost.Children.Add(NavIconCatalog.CreateNavEntryIcon(navEntry, iconSize, _palette, _state.SidebarIconStyle));
            content.Children.Add(iconHost);
        }
        content.Children.Add(text);
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Height = 38,
            Padding = new Thickness(12, 0, 10, 0),
            CornerRadius = new CornerRadius(7),
            BorderThickness = new Thickness(1),
            BorderBrush = selected
                ? (Brush)Application.Current.Resources["AccentBrush"]
                : (Brush)Application.Current.Resources["HairlineBrush"],
            Background = selected
                ? (Brush)Application.Current.Resources["SelectedBrush"]
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Foreground = (Brush)Application.Current.Resources["TextBrush"],
        };
        ToolTipService.SetToolTip(button, string.IsNullOrWhiteSpace(fullLabel) ? label : fullLabel);
        button.Click += async (_, _) =>
        {
            var next = check.Background is not SolidColorBrush { Color.A: > 0 };
            check.Background = next
                ? (Brush)Application.Current.Resources["AccentBrush"]
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            button.BorderBrush = next
                ? (Brush)Application.Current.Resources["AccentBrush"]
                : (Brush)Application.Current.Resources["HairlineBrush"];
            button.Background = next
                ? (Brush)Application.Current.Resources["SelectedBrush"]
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            await ThemedDialogs.RunSafeAsync(action, "SettingsGeneral.NavChip");
        };
        return button;
    }

    private SettingsRow FolderPathRow(string title, string path, string key, string icon)
    {
        var display = string.IsNullOrWhiteSpace(path) ? T("未设置", "Not set") : path;
        var pick = ActionButton(T("选择…", "Choose…"));
        pick.Click += async (_, _) => await PickFolderAndSetAsync(key);
        var row = new SettingsRow
        {
            Icon = icon,
            Title = title,
            Description = display,
            RowContent = pick,
        };
        if (!string.IsNullOrWhiteSpace(path))
        {
            ToolTipService.SetToolTip(row, path);
        }
        return row;
    }

    private SettingsRow IntervalRow(string title, int current, string key, (int Value, string Label)[] options)
    {
        var combo = AuroraWinUI.Core.ThemedDialogs.ThemeCombo(new ComboBox
        {
            Style = (Style)Application.Current.Resources["SettingsComboStyle"],
            Width = 160,
        });
        var selected = 0;
        for (var i = 0; i < options.Length; i++)
        {
            combo.Items.Add(new ComboBoxItem { Content = options[i].Label, Tag = options[i].Value.ToString() });
            if (options[i].Value == current) selected = i;
        }
        combo.SelectedIndex = selected;
        combo.SelectionChanged += async (_, _) =>
        {
            if (_buildingExtraSettings || _backend is null) return;
            if (combo.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag as string, out var value))
            {
                await ThemedDialogs.RunSafeAsync(async () =>
                {
                    value = Math.Clamp(value, 1, 3600);
                    await _settingsStore.PatchAsync(key, value, SettingsChangeKind.General);
                    SyncBackgroundIntervals();
                }, "SettingsGeneral.Interval");
            }
        };
        return new SettingsRow
        {
            Icon = "\uE823",
            Title = title,
            RowContent = combo,
        };
    }

    private static Button ActionButton(string text) => new()
    {
        Content = text,
        Style = (Style)Application.Current.Resources["SettingsActionButtonStyle"],
    };

    private static StackPanel Horizontal(params UIElement[] children)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }

    private static void AddSettingsRow(StackPanel host, SettingsRow? row)
    {
        if (row is null) return;
        host.Children.Add(row);
    }

    private static long DirectorySize(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return 0;
        try
        {
            var info = new DirectoryInfo(path);
            if (!info.Exists) return 0;
            return info.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch
        {
            return 0;
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0") + " KB";
        if (bytes < 1024L * 1024 * 1024) return (bytes / 1024.0 / 1024.0).ToString("0.0") + " MB";
        return (bytes / 1024.0 / 1024.0 / 1024.0).ToString("0.00") + " GB";
    }
}
