using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Aurora.WinUI;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Settings;

namespace AuroraWinUI.Features.Shell;

/// <summary>Application identity, update status, diagnostics and project links.</summary>
public sealed partial class MainWindow
{
    private UpdateCheckDto? _lastUpdate;
    private bool _checkingUpdate;
    private bool _downloadingUpdate;
    private bool _cancellingUpdate;
    private bool _startupUpdateChecked;
    private long _updateDownloadedBytes;
    private long _updateTotalBytes;
    private string _updateRoute = "";
    private ProgressBar? _updateProgressBar;
    private TextBlock? _updateProgressText;
    private TextBlock? _updateRouteText;
    private ProgressBar? _dialogProgressBar;
    private TextBlock? _dialogProgressText;
    private TextBlock? _dialogRouteText;

    private void BuildAboutSettingsPage()
    {
        BuildAboutAppRows();
        BuildAboutUpdateRows();
        BuildAboutDiagnosticsRows();
        BuildAboutProjectRows();
    }

    private void BuildAboutAppRows()
    {
        _aboutAppRows.Children.Clear();
        var grid = new Grid
        {
            ColumnSpacing = 16,
            Padding = new Thickness(38, 12, 0, 14),
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var icon = new Border
        {
            Width = 60,
            Height = 60,
            CornerRadius = new CornerRadius(30),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Image
            {
                Source = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "aurora.png"))),
                Stretch = Stretch.Uniform,
            },
        };
        grid.Children.Add(icon);
        var info = new StackPanel
        {
            Spacing = 3,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        info.Children.Add(new TextBlock
        {
            Text = "Aurora Music",
            Style = (Style)Application.Current.Resources["PageTitleStyle"],
            HorizontalAlignment = HorizontalAlignment.Left,
            TextAlignment = TextAlignment.Left,
        });
        var versionText = "v" + (string.IsNullOrWhiteSpace(_state.Version) ? "dev" : _state.Version);
        info.Children.Add(new TextBlock
        {
            Text = $"{versionText}  ·  {T("发行商：Aurora Music", "Publisher: Aurora Music")}",
            FontSize = 13,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            HorizontalAlignment = HorizontalAlignment.Left,
            TextAlignment = TextAlignment.Left,
        });
        info.Children.Add(new TextBlock
        {
            Text = T("原生、轻量的 Windows 桌面音乐播放器，支持本地曲库、音乐服务器、网络电台与同步歌词。",
                "A native, lightweight Windows music player with local library, music servers, radio and synced lyrics."),
            FontSize = 12.5,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 620,
            HorizontalAlignment = HorizontalAlignment.Left,
            TextAlignment = TextAlignment.Left,
        });
        Grid.SetColumn(info, 1);
        grid.Children.Add(info);
        _aboutAppRows.Children.Add(grid);
    }

    private static string FormatUpdateSize(long bytes)
    {
        if (bytes <= 0) return "";
        if (bytes >= 1024L * 1024L * 1024L)
            return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
        if (bytes >= 1024L * 1024L)
            return $"{bytes / (1024.0 * 1024.0):F1} MB";
        if (bytes >= 1024L)
            return $"{bytes / 1024.0:F0} KB";
        return $"{bytes} B";
    }

    private string FormatUpdateRouteCaption(string? route) => route switch
    {
        "direct" => T("当前线路：GitHub 官方", "Route: GitHub Official"),
        "mirror" => T("当前线路：加速镜像", "Route: Accelerated Mirror"),
        _ => "",
    };

    private string FormatUpdateRouteShort(string? route) => route switch
    {
        "direct" => T("GitHub 官方", "GitHub Official"),
        "mirror" => T("加速镜像", "Accelerated Mirror"),
        _ => "",
    };

    private string BuildUpdateProgressCaption()
    {
        if (_cancellingUpdate)
            return T("正在取消下载...", "Cancelling download...");
        if (_updateTotalBytes > 0)
        {
            var percent = Math.Clamp((int)(_updateDownloadedBytes * 100L / _updateTotalBytes), 0, 100);
            return $"{T("正在下载更新", "Downloading update")} {percent}% ({FormatUpdateSize(_updateDownloadedBytes)} / {FormatUpdateSize(_updateTotalBytes)})";
        }
        return T("正在准备下载更新...", "Preparing update download...");
    }

    private void BuildAboutUpdateRows()
    {
        _aboutUpdateRows.Children.Clear();
        _updateProgressBar = null;
        _updateProgressText = null;
        _updateRouteText = null;

        var auto = new ToggleSwitch
        {
            IsOn = _state.AutoUpdateCheck,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
        };
        auto.Toggled += async (_, _) =>
        {
            try
            {
                if (_backend is not null) await _backend.SetAutoUpdateCheckAsync(auto.IsOn);
            }
            catch (Exception ex) { AppLogger.Warn("SettingsAbout.AutoUpdate", ex.Message); }
        };
        AddSettingsRow(_aboutUpdateRows, new SettingsRow
        {
            Icon = "\uE895",
            Title = T("自动检查更新", "Check for updates automatically"),
            Description = T("启动时自动检查新版本（支持官方直连与镜像加速）", "Automatically check for updates on startup (GitHub Direct & Mirror)"),
            RowContent = auto,
        });

        var check = ActionButton(_checkingUpdate ? T("检查中...", "Checking...") : T("检查更新", "Check for updates"));
        check.IsEnabled = !_checkingUpdate && !_downloadingUpdate;
        check.Click += async (_, _) =>
        {
            try { await CheckUpdatePageAsync(); }
            catch (Exception ex) { AppLogger.Warn("SettingsAbout.CheckUpdateClick", ex.Message); }
        };
        AddSettingsRow(_aboutUpdateRows, new SettingsRow
        {
            Icon = "\uE896",
            Title = T("当前版本", "Current version"),
            Description = "v" + (string.IsNullOrWhiteSpace(_state.Version) ? "dev" : _state.Version),
            RowContent = check,
        });

        if (_downloadingUpdate)
        {
            var bar = new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = _updateTotalBytes > 0 ? Math.Clamp(_updateDownloadedBytes * 100.0 / _updateTotalBytes, 0, 100) : 0,
                IsIndeterminate = _updateTotalBytes <= 0,
                Width = 220,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var caption = new TextBlock
            {
                Text = BuildUpdateProgressCaption(),
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            };
            var routeText = new TextBlock
            {
                Text = FormatUpdateRouteCaption(_updateRoute),
                FontSize = 11,
                Opacity = 0.78,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                Visibility = string.IsNullOrEmpty(_updateRoute) ? Visibility.Collapsed : Visibility.Visible,
            };
            _updateProgressBar = bar;
            _updateProgressText = caption;
            _updateRouteText = routeText;

            var cancelBtn = ActionButton(T("取消下载", "Cancel download"));
            cancelBtn.IsEnabled = !_cancellingUpdate;
            cancelBtn.Click += async (_, _) =>
            {
                try
                {
                    _cancellingUpdate = true;
                    cancelBtn.IsEnabled = false;
                    UpdateProgressIndicators();
                    if (_backend is not null) await _backend.CancelUpdateDownloadAsync();
                }
                catch (Exception ex) { AppLogger.Warn("SettingsAbout.CancelDownload", ex.Message); }
            };

            var progressPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var barStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            barStack.Children.Add(bar);
            barStack.Children.Add(caption);
            barStack.Children.Add(routeText);
            progressPanel.Children.Add(barStack);
            progressPanel.Children.Add(cancelBtn);

            var dlDesc = _lastUpdate is not null && !string.IsNullOrWhiteSpace(_lastUpdate.Version)
                ? "v" + _lastUpdate.Version
                : "";
            AddSettingsRow(_aboutUpdateRows, new SettingsRow
            {
                Icon = "\uE777",
                Title = T("最新版本", "Latest version"),
                Description = dlDesc,
                RowContent = progressPanel,
            });
            return;
        }

        var routeHint = FormatUpdateRouteShort(_lastUpdate?.Route);
        var routeSuffix = string.IsNullOrEmpty(routeHint) ? "" : $" · {routeHint}";
        var latestDesc = _checkingUpdate
            ? T("正在检查更新...", "Checking for updates...")
            : _lastUpdate is null
                ? T("尚未检查", "Not checked")
                : _lastUpdate.Kind switch
                {
                    "available" => "v" + _lastUpdate.Version +
                        (_lastUpdate.AssetBytes > 0 ? $" · {FormatUpdateSize(_lastUpdate.AssetBytes)}" : "") + routeSuffix,
                    "upToDate" => T("已是最新", "Up to date") + routeSuffix,
                    "noRelease" => T("暂无发布版本", "No releases"),
                    "rateLimited" => T("请求过于频繁", "Rate limited"),
                    "networkError" => FormatUpdateNetworkError(_lastUpdate.Error),
                    "cancelled" => T("已取消下载", "Download cancelled") +
                        (!string.IsNullOrWhiteSpace(_lastUpdate.Version) ? $" · v{_lastUpdate.Version}" : ""),
                    "noAsset" => "v" + _lastUpdate.Version + T("（无安装包）", " (no installer)"),
                    "missingChecksum" => T("缺少校验信息", "Checksum missing"),
                    _ => string.IsNullOrWhiteSpace(_lastUpdate.Error)
                        ? T("检查失败", "Check failed")
                        : T("检查失败", "Check failed") + " · " + _lastUpdate.Error,
                };

        object? latestAction = null;
        if (!_checkingUpdate && _lastUpdate is not null &&
            (_lastUpdate.Kind == "available" || _lastUpdate.Kind == "cancelled") &&
            !string.IsNullOrWhiteSpace(_lastUpdate.AssetUrl))
        {
            var target = _lastUpdate;
            var downloadBtn = ActionButton(T("下载最新版本", "Download latest version"));
            downloadBtn.Click += async (_, _) =>
            {
                try { await ShowUpdateDialogAsync(target, startImmediately: true); }
                catch (Exception ex) { AppLogger.Warn("SettingsAbout.DownloadClick", ex.Message); }
            };
            latestAction = downloadBtn;
        }

        AddSettingsRow(_aboutUpdateRows, new SettingsRow
        {
            Icon = "\uE777",
            Title = T("最新版本", "Latest version"),
            Description = latestDesc,
            RowContent = latestAction,
        });
    }

    private Microsoft.UI.Xaml.Shapes.Ellipse? _aboutUpdateBadgeDot;

    private bool HasAvailableUpdate =>
        _lastUpdate is { Kind: "available" } && !string.IsNullOrWhiteSpace(_lastUpdate.Version);

    private void UpdateAvailableBadgeUi()
    {
        var show = HasAvailableUpdate;
        foreach (var item in _navItems)
        {
            if (item.NavKey == "settings")
            {
                item.SetBadgeVisible(show);
            }
        }
        if (_aboutUpdateBadgeDot is not null)
        {
            _aboutUpdateBadgeDot.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private static string UpdatePromptStatePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AuroraMusicWindows",
        "update-prompt-state.json");

    private static string ReadLastPromptedUpdateVersion()
    {
        try
        {
            if (!File.Exists(UpdatePromptStatePath)) return "";
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(UpdatePromptStatePath));
            return doc.RootElement.TryGetProperty("lastPromptedVersion", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String
                ? v.GetString() ?? ""
                : "";
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SettingsAbout.ReadLastPromptedVersion", ex.Message);
            return "";
        }
    }

    private static void SaveLastPromptedUpdateVersion(string version)
    {
        if (string.IsNullOrWhiteSpace(version)) return;
        try
        {
            var dir = Path.GetDirectoryName(UpdatePromptStatePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = System.Text.Json.JsonSerializer.Serialize(new System.Collections.Generic.Dictionary<string, string>
            {
                ["lastPromptedVersion"] = version.Trim(),
            });
            var tempPath = UpdatePromptStatePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, UpdatePromptStatePath, overwrite: true);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SettingsAbout.SaveLastPromptedVersion", ex.Message);
        }
    }

    private async Task RunStartupUpdateCheckAsync()
    {
        try
        {
            await Task.Delay(3000);
            if (_cleanedUp != 0 || _backend is null || _checkingUpdate || _downloadingUpdate || !_state.AutoUpdateCheck) return;
            var result = await _backend.CheckUpdateAsync();
            DispatcherQueue.TryEnqueue(async () =>
            {
                try
                {
                    if (_cleanedUp != 0) return;
                    _lastUpdate = result;
                    if (!string.IsNullOrEmpty(result.Route)) _updateRoute = result.Route;
                    if (result.Kind == "networkError")
                    {
                        AppLogger.Warn("SettingsAbout.StartupUpdateCheck", $"Startup update check failed: {result.Error}");
                    }
                    UpdateAvailableBadgeUi();
                    if (SettingsPanel.Visibility == Visibility.Visible) BuildAboutUpdateRows();
                    if (result.Kind == "available" && !string.IsNullOrWhiteSpace(result.AssetUrl))
                    {
                        var lastPrompted = ReadLastPromptedUpdateVersion();
                        if (!string.Equals(lastPrompted, result.Version, StringComparison.OrdinalIgnoreCase))
                        {
                            await ShowUpdateDialogAsync(result, startImmediately: false);
                            SaveLastPromptedUpdateVersion(result.Version);
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("SettingsAbout.StartupUpdateDialog", ex.Message);
                }
            });
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SettingsAbout.StartupUpdateCheck", ex.Message);
        }
    }

    private async Task CheckUpdatePageAsync()
    {
        if (_backend is null || _checkingUpdate || _downloadingUpdate) return;
        _checkingUpdate = true;
        BuildAboutUpdateRows();
        try
        {
            _lastUpdate = await _backend.CheckUpdateAsync();
            _updateRoute = _lastUpdate.Route;
            if (_lastUpdate.Kind == "networkError")
            {
                AppLogger.Warn("SettingsAbout.CheckUpdate", $"Update check networkError: {_lastUpdate.Error}");
            }
            UpdateAvailableBadgeUi();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SettingsAbout.CheckUpdate", ex.Message);
            _lastUpdate = new UpdateCheckDto { Kind = "networkError", Error = ex.Message };
        }
        finally
        {
            _checkingUpdate = false;
            BuildAboutUpdateRows();
        }
    }

    private static string FormatUpdateNetworkError(string? detail)
    {
        var baseText = T("网络连接失败", "Network error");
        if (string.IsNullOrWhiteSpace(detail)) return baseText;
        var clean = detail.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (string.Equals(clean, baseText, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(clean, "Network connection failed", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(clean, "网络连接失败", StringComparison.OrdinalIgnoreCase))
        {
            return baseText;
        }
        if (clean.Length > 48) clean = clean[..48] + "…";
        return $"{baseText} · {clean}";
    }

    private void UpdateProgressIndicators()
    {
        var pct = _updateTotalBytes > 0 ? Math.Clamp(_updateDownloadedBytes * 100.0 / _updateTotalBytes, 0, 100) : 0;
        var indeterminate = _updateTotalBytes <= 0;
        var caption = BuildUpdateProgressCaption();
        var routeCaption = FormatUpdateRouteCaption(_updateRoute);
        var routeVis = string.IsNullOrEmpty(routeCaption) ? Visibility.Collapsed : Visibility.Visible;

        if (_updateProgressBar is not null)
        {
            _updateProgressBar.IsIndeterminate = indeterminate;
            if (!indeterminate) _updateProgressBar.Value = pct;
        }
        if (_updateProgressText is not null) _updateProgressText.Text = caption;
        if (_updateRouteText is not null)
        {
            _updateRouteText.Text = routeCaption;
            _updateRouteText.Visibility = routeVis;
        }

        if (_dialogProgressBar is not null)
        {
            _dialogProgressBar.IsIndeterminate = indeterminate;
            if (!indeterminate) _dialogProgressBar.Value = pct;
        }
        if (_dialogProgressText is not null) _dialogProgressText.Text = caption;
        if (_dialogRouteText is not null)
        {
            _dialogRouteText.Text = routeCaption;
            _dialogRouteText.Visibility = routeVis;
        }
    }

    private void OnUpdateDownloadProgress(long downloaded, long total, string route)
    {
        _updateDownloadedBytes = downloaded;
        _updateTotalBytes = total;
        if (!string.IsNullOrWhiteSpace(route)) _updateRoute = route;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_downloadingUpdate) return;
            UpdateProgressIndicators();
        });
    }

    private async Task ShowUpdateDialogAsync(UpdateCheckDto target, bool startImmediately)
    {
        if (_backend is null || _downloadingUpdate) return;
        _updateRoute = target.Route;

        var contentStack = new StackPanel { Spacing = 10, MinWidth = 380, MaxWidth = 460 };
        var summary = new TextBlock
        {
            Text = $"v{target.Version}" + (target.AssetBytes > 0 ? $" · {FormatUpdateSize(target.AssetBytes)}" : ""),
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
        };
        contentStack.Children.Add(summary);

        if (!string.IsNullOrWhiteSpace(target.Notes))
        {
            contentStack.Children.Add(new ScrollViewer
            {
                MaxHeight = 200,
                Content = new TextBlock
                {
                    Text = target.Notes,
                    FontSize = 12.5,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                },
            });
        }

        var progressSection = new StackPanel
        {
            Spacing = 6,
            Visibility = startImmediately ? Visibility.Visible : Visibility.Collapsed,
        };
        var dialogBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            IsIndeterminate = true,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var dialogCaption = new TextBlock
        {
            Text = T("正在准备下载更新...", "Preparing update download..."),
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
        };
        progressSection.Children.Add(dialogBar);
        progressSection.Children.Add(dialogCaption);
        contentStack.Children.Add(progressSection);

        var dialogRoute = new TextBlock
        {
            Text = FormatUpdateRouteCaption(_updateRoute),
            FontSize = 11.5,
            Opacity = 0.78,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            Visibility = string.IsNullOrEmpty(_updateRoute) ? Visibility.Collapsed : Visibility.Visible,
        };
        contentStack.Children.Add(dialogRoute);

        _dialogProgressBar = dialogBar;
        _dialogProgressText = dialogCaption;
        _dialogRouteText = dialogRoute;

        var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
        {
            Title = T("软件更新", "Software updates"),
            Content = contentStack,
            PrimaryButtonText = startImmediately ? "" : T("立即更新", "Update now"),
            CloseButtonText = startImmediately ? T("取消下载", "Cancel download") : T("稍后再说", "Later"),
            DefaultButton = startImmediately ? ContentDialogButton.None : ContentDialogButton.Primary,
        }, Root.XamlRoot);

        string? downloadedPath = null;
        Exception? downloadError = null;
        bool cancelled = false;

        async Task BeginDownloadAsync()
        {
            if (_downloadingUpdate || _backend is null) return;
            _downloadingUpdate = true;
            _cancellingUpdate = false;
            _updateDownloadedBytes = 0;
            _updateTotalBytes = target.AssetBytes;
            _backend.UpdateDownloadProgress += OnUpdateDownloadProgress;
            progressSection.Visibility = Visibility.Visible;
            dialog.PrimaryButtonText = "";
            dialog.CloseButtonText = T("取消下载", "Cancel download");
            BuildAboutUpdateRows();
            UpdateProgressIndicators();

            try
            {
                downloadedPath = await _backend.DownloadUpdateAsync(target);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            catch (Exception ex)
            {
                downloadError = ex;
            }
            finally
            {
                _backend.UpdateDownloadProgress -= OnUpdateDownloadProgress;
                _downloadingUpdate = false;
                _cancellingUpdate = false;
                DispatcherQueue.TryEnqueue(() =>
                {
                    BuildAboutUpdateRows();
                    dialog.Hide();
                });
            }
        }

        dialog.PrimaryButtonClick += (sender, args) =>
        {
            args.Cancel = true;
            _ = BeginDownloadAsync();
        };

        dialog.CloseButtonClick += async (sender, args) =>
        {
            if (_downloadingUpdate)
            {
                args.Cancel = true;
                if (_cancellingUpdate) return;
                _cancellingUpdate = true;
                UpdateProgressIndicators();
                try
                {
                    if (_backend is not null) await _backend.CancelUpdateDownloadAsync();
                }
                catch (Exception ex) { AppLogger.Warn("SettingsAbout.DialogCancel", ex.Message); }
            }
        };

        if (startImmediately)
        {
            dialog.Opened += (sender, args) => _ = BeginDownloadAsync();
        }

        try
        {
            await ThemedDialogs.ShowSafeAsync(dialog, Root.XamlRoot, applyTheme: false, context: "SettingsAbout.UpdateDialog");
        }
        finally
        {
            _dialogProgressBar = null;
            _dialogProgressText = null;
            _dialogRouteText = null;
        }

        if (cancelled)
        {
            _lastUpdate = new UpdateCheckDto
            {
                Kind = "cancelled",
                Version = target.Version,
                Notes = target.Notes,
                Page = target.Page,
                AssetUrl = target.AssetUrl,
                AssetName = target.AssetName,
                AssetSha256 = target.AssetSha256,
                AssetBytes = target.AssetBytes,
                Route = _updateRoute,
            };
            BuildAboutUpdateRows();
            return;
        }

        if (downloadError is not null)
        {
            AppLogger.Warn("SettingsAbout.DownloadUpdate", downloadError.Message);
            await ThemedDialogs.ShowSafeAsync(new ContentDialog
            {
                Title = T("更新失败", "Update failed"),
                Content = new TextBlock { Text = downloadError.Message, TextWrapping = TextWrapping.Wrap, MaxWidth = 480 },
                CloseButtonText = T("关闭", "Close"),
            }, Root.XamlRoot, context: "SettingsAbout.UpdateDownloadFailed");
            return;
        }

        if (!string.IsNullOrWhiteSpace(downloadedPath))
        {
            try
            {
                await _backend.InstallUpdateAsync(downloadedPath);
                RequestExit();
            }
            catch (BackendClient.UpdateInstallPermissionException permEx)
            {
                AppLogger.Warn("SettingsAbout.InstallUpdatePermission", permEx.Message);
                var body = new StackPanel { Spacing = 8, MaxWidth = 480 };
                body.Children.Add(new TextBlock
                {
                    Text = T(
                        "当前安装目录无写入权限，无法静默覆盖升级。请以管理员身份运行已校验的安装包，或手动覆盖安装。",
                        "The current install directory is not writable for silent updates. Please run the verified installer as administrator or overwrite manually."),
                    TextWrapping = TextWrapping.Wrap,
                });
                body.Children.Add(new TextBlock
                {
                    Text = $"{T("安装目录：", "Install directory:")} {permEx.InstallRoot}\n{T("安装包路径：", "Installer path:")} {permEx.InstallerPath}",
                    FontSize = 12,
                    Opacity = 0.82,
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                });
                var guideDialog = new ContentDialog
                {
                    Title = T("需要更高权限或手动安装", "Administrator permission or manual install required"),
                    Content = body,
                    PrimaryButtonText = T("打开安装包位置", "Open installer folder"),
                    CloseButtonText = T("关闭", "Close"),
                    DefaultButton = ContentDialogButton.Primary,
                };
                var choice = await ThemedDialogs.ShowSafeAsync(guideDialog, Root.XamlRoot, context: "SettingsAbout.InstallPermissionGuide");
                if (choice == ContentDialogResult.Primary)
                {
                    try
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = "explorer.exe",
                            Arguments = $"/select,\"{permEx.InstallerPath}\"",
                            UseShellExecute = true,
                        });
                    }
                    catch (Exception openEx)
                    {
                        AppLogger.Warn("SettingsAbout.OpenInstallerFolder", "Failed to reveal update installer", openEx);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("SettingsAbout.InstallUpdate", ex.Message);
                var errDialog = new ContentDialog
                {
                    Title = T("更新失败", "Update failed"),
                    Content = new TextBlock { Text = ex.Message, TextWrapping = TextWrapping.Wrap, MaxWidth = 480 },
                    CloseButtonText = T("关闭", "Close"),
                };
                await ThemedDialogs.ShowSafeAsync(errDialog, Root.XamlRoot, context: "SettingsAbout.InstallUpdateError");
            }
        }
    }

    private void BuildAboutDiagnosticsRows()
    {
        _aboutDiagnosticsRows.Children.Clear();
        var diag = ActionButton(T("打开诊断信息", "Open diagnostics"));
        diag.Click += Diagnostics_Click;
        AddSettingsRow(_aboutDiagnosticsRows, new SettingsRow
        {
            Icon = "\uE9D9",
            Title = T("高级诊断", "Advanced diagnostics"),
            Description = T("查看音频引擎、播放状态、缓存与运行时的软件诊断信息。",
                "Inspect software diagnostics for the audio engine, playback, cache and runtime."),
            RowContent = diag,
        });
    }

    private static UIElement CreateAuroraBrandIcon() => new Border
    {
        Width = 20,
        Height = 20,
        CornerRadius = new CornerRadius(10),
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
        BorderThickness = new Thickness(0),
        Padding = new Thickness(0),
        VerticalAlignment = VerticalAlignment.Center,
        HorizontalAlignment = HorizontalAlignment.Center,
        Child = new Image
        {
            Source = new BitmapImage(new Uri(Path.Combine(AppContext.BaseDirectory, "Assets", "aurora.png"))),
            Stretch = Stretch.Uniform,
        },
    };

    private static UIElement CreateGitHubIcon()
    {
        const string githubPath =
            "M12 0.3C5.37 0.3 0 5.67 0 12.3c0 5.3 3.44 9.8 8.21 11.39.6.11.82-.26.82-.58 " +
            "0-.29-.01-1.05-.02-2.05-3.34.73-4.04-1.61-4.04-1.61-.55-1.39-1.33-1.76-1.33-1.76 " +
            "-1.09-.74.08-.73.08-.73 1.2.09 1.84 1.24 1.84 1.24 1.07 1.83 2.81 1.3 3.49 1 " +
            ".11-.78.42-1.3.76-1.6-2.67-.3-5.47-1.33-5.47-5.93 0-1.31.47-2.38 1.24-3.22 " +
            "-.12-.3-.54-1.52.12-3.18 0 0 1.01-.32 3.3 1.23a11.5 11.5 0 0 1 6.01 0 " +
            "c2.29-1.55 3.3-1.23 3.3-1.23.66 1.66.24 2.88.12 3.18.77.84 1.24 1.91 1.24 3.22 " +
            "0 4.61-2.81 5.63-5.48 5.92.43.37.81 1.1.81 2.22 0 1.61-.01 2.9-.01 3.3 " +
            "0 .32.22.7.83.58C20.57 22.1 24 17.6 24 12.3 24 5.67 18.63.3 12 .3Z";
        var geometry = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), githubPath);
        return new Viewbox
        {
            Width = 17,
            Height = 17,
            Stretch = Stretch.Uniform,
            Child = new PathIcon
            {
                Data = geometry,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            },
        };
    }

    private void BuildAboutProjectRows()
    {
        _aboutProjectRows.Children.Clear();
        var websiteRow = LinkRow(
            T("官方网站", "Official website"),
            AppLinks.WebsiteDisplay,
            "\uE774",
            AppLinks.Website);
        websiteRow.CustomIcon = CreateAuroraBrandIcon();
        AddSettingsRow(_aboutProjectRows, websiteRow);

        var githubRow = LinkRow(
            "GitHub",
            AppLinks.GitHubDisplay,
            "\uE943",
            AppLinks.GitHubRepo);
        githubRow.CustomIcon = CreateGitHubIcon();
        AddSettingsRow(_aboutProjectRows, githubRow);

        AddSettingsRow(_aboutProjectRows, LinkRow(
            T("问题反馈", "Report an issue"),
            AppLinks.Issues,
            "\uE939",
            AppLinks.Issues));

        var viewLicenses = ActionButton(T("查看", "View"));
        viewLicenses.Click += async (_, _) =>
        {
            try { await ShowLicensesDialogAsync(); }
            catch (Exception ex) { AppLogger.Warn("SettingsAbout.LicensesDialog", ex.Message); }
        };
        AddSettingsRow(_aboutProjectRows, new SettingsRow
        {
            Icon = "\uEA18",
            Title = T("开源许可与声明", "Open-source license & notices"),
            Description = "Apache-2.0 · libmpv · OpenJDK · Kotlin · WinUI 3",
            RowContent = viewLicenses,
        });
    }

    private async Task ShowLicensesDialogAsync()
    {
        var stack = new StackPanel { Spacing = 12, MaxWidth = 520 };
        stack.Children.Add(new TextBlock
        {
            Text = T(
                "Aurora Music 基于 Apache License 2.0 开源协议发布，并在保留原始版权与声明的前提下基于 Chora 项目深度定制演进。",
                "Aurora Music is released under the Apache License 2.0 and is a customized distribution based on Chora with original notices preserved."),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
        });

        stack.Children.Add(new TextBlock
        {
            Text = T("核心开源组件署名", "Key third-party components"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
        });

        var components = new[]
        {
            "• libmpv (LGPL-2.1+ / FFmpeg LGPL-3.0) — Windows audio playback engine",
            "• OpenJDK / Eclipse Temurin 21 (GPLv2 + Classpath Exception) — Bundled JVM runtime",
            "• Kotlin & kotlinx (Apache-2.0) — Backend core & serialization",
            "• WinUI 3 / Windows App SDK & .NET 8 (MIT) — Native Windows desktop UI",
            "• Microsoft.Graphics.Win2D (MIT) — Background blur & rendering",
            "• FFmpeg & libsoxr (LGPL-2.1+) — Audio decoding & resampling",
            "• jaudiotagger (LGPL-2.1+), JSch (BSD), QuickJS (MIT) — Metadata, SFTP & plugin sandbox",
        };
        stack.Children.Add(new TextBlock
        {
            Text = string.Join("\n", components),
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            IsTextSelectionEnabled = true,
        });

        var linksPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var licenseLink = ActionButton("LICENSE");
        licenseLink.Click += async (_, _) =>
        {
            try { await Windows.System.Launcher.LaunchUriAsync(new Uri(AppLinks.License)); }
            catch (Exception ex) { AppLogger.Warn("SettingsAbout.LaunchLicense", ex.Message); }
        };
        var depsLink = ActionButton("DEPENDENCIES.md");
        depsLink.Click += async (_, _) =>
        {
            try { await Windows.System.Launcher.LaunchUriAsync(new Uri(AppLinks.ThirdPartyNotices)); }
            catch (Exception ex) { AppLogger.Warn("SettingsAbout.LaunchDeps", ex.Message); }
        };
        linksPanel.Children.Add(licenseLink);
        linksPanel.Children.Add(depsLink);
        stack.Children.Add(linksPanel);

        var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
        {
            Title = T("开源许可与声明", "Open-source license & notices"),
            Content = new ScrollViewer
            {
                MaxHeight = 460,
                Content = stack,
            },
            CloseButtonText = T("关闭", "Close"),
        }, Root.XamlRoot);
        await ThemedDialogs.ShowSafeAsync(dialog, Root.XamlRoot, applyTheme: false, context: "SettingsAbout.Licenses");
    }

    private SettingsRow LinkRow(string title, string description, string icon, string url)
    {
        var open = ActionButton("");
        open.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children =
            {
                new TextBlock { Text = T("打开", "Open"), VerticalAlignment = VerticalAlignment.Center },
                new FontIcon { Glyph = "\uE8A7", FontSize = 12 },
            },
        };
        open.Click += async (_, _) =>
        {
            try { await Windows.System.Launcher.LaunchUriAsync(new Uri(url)); }
            catch (Exception ex) { AppLogger.Warn("SettingsAbout.LaunchUri", ex.Message); }
        };
        return new SettingsRow { Icon = icon, Title = title, Description = description, RowContent = open };
    }
}
