using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Settings;

namespace AuroraWinUI.Features.Shell;

/// <summary>
/// Server-manager layout: account rows, one LAN authorization row and one integrated upload
/// area. All controls still drive the existing account, pairing and upload backends.
/// </summary>
public sealed partial class MainWindow
{
    private string _uploadTargetAccount = "";
    private TextBlock? _serverUploadStatus;
    private TextBlock? _uploadChannelSummary;
    private readonly HashSet<string> _scanningAccounts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _accountScanFeedback = new(StringComparer.Ordinal);

    private void BuildServerSettingsPage()
    {
        BuildServerAccountsRows();
        BuildServerDeviceRows();
        BuildServerUploadRows();
        _uploadTasksHost = _serverTaskRows;
        BuildServerTaskRows();
    }

    private static Border ServerRow(UIElement child)
    {
        var row = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 9, 10, 9),
            Child = child,
        };
        SettingsRow.ApplyHover(row, brush => row.Background = brush);
        return row;
    }

    private static string ServerGlyph(AccountInfo account) => account.Protocol switch
    {
        "jellyfin" => "\uE7F4",
        "plex" => "\uE8B7",
        _ => "\uE968",
    };

    private static string DisplayServerName(AccountInfo account)
    {
        var name = string.IsNullOrWhiteSpace(account.DisplayName) ? account.Name : account.DisplayName;
        if (!string.IsNullOrWhiteSpace(name)) return name;
        var type = string.IsNullOrWhiteSpace(account.ServerType) ? account.Protocol : account.ServerType;
        return string.IsNullOrWhiteSpace(type) ? T("服务器", "Server") : type;
    }

    private static string DisplayAccountName(AccountInfo account) =>
        string.IsNullOrWhiteSpace(account.User) ? T("未设置账号", "No account") : account.User;

    private void BuildServerAccountsRows()
    {
        _serverAccountsRows.Children.Clear();
        if (_state.Accounts.Count == 0)
        {
            _serverAccountsRows.Children.Add(new TextBlock
            {
                Text = T("暂无服务器账号，使用右上角“添加服务器”连接。",
                    "No server accounts yet. Use Add server in the top-right corner."),
                FontSize = 12.5,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                Margin = new Thickness(2, 2, 0, 4),
                TextWrapping = TextWrapping.Wrap,
            });
            return;
        }

        foreach (var account in _state.Accounts)
        {
            var item = account;
            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconHost = new Border
            {
                Width = 36,
                Height = 36,
                CornerRadius = new CornerRadius(10),
                Child = new FontIcon
                {
                    Glyph = ServerGlyph(item),
                    FontSize = 18,
                    Foreground = (Brush)Application.Current.Resources["AccentBrush"],
                },
                VerticalAlignment = VerticalAlignment.Center,
            };
            grid.Children.Add(iconHost);

            var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(new TextBlock
            {
                Text = DisplayServerName(item),
                Style = (Microsoft.UI.Xaml.Style)Microsoft.UI.Xaml.Application.Current.Resources["SectionTitleStyle"],
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            info.Children.Add(new TextBlock
            {
                Text = T("账号：", "Account: ") + DisplayAccountName(item),
                FontSize = 12.5,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var addressText = string.IsNullOrWhiteSpace(item.Address) ? item.Key : item.Address;
            var addressLine = new TextBlock
            {
                Text = addressText,
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["FaintBrush"],
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ToolTipService.SetToolTip(addressLine, addressText);
            info.Children.Add(addressLine);

            var isAccountScanning = _scanningAccounts.Contains(item.Key) || item.Scanning;
            string statsText;
            if (isAccountScanning)
            {
                statsText = T("正在扫描服务器真实歌曲数量…", "Scanning real server song count…");
            }
            else if (_accountScanFeedback.TryGetValue(item.Key, out var feedback) && !string.IsNullOrWhiteSpace(feedback))
            {
                statsText = feedback;
            }
            else if (item.Status == "CONNECTED")
            {
                statsText = T($"{item.SongCount} 首歌曲 · {item.AlbumCount} 张专辑",
                    $"{item.SongCount} songs · {item.AlbumCount} albums");
            }
            else
            {
                statsText = "";
            }
            if (!string.IsNullOrEmpty(statsText))
            {
                info.Children.Add(new TextBlock
                {
                    Text = statsText,
                    FontSize = 11.5,
                    Foreground = (Brush)Application.Current.Resources[isAccountScanning ? "AccentBrush" : "MutedBrush"],
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
            }
            Grid.SetColumn(info, 1);
            grid.Children.Add(info);

            var status = StatusPill(item);
            Grid.SetColumn(status, 2);
            grid.Children.Add(status);

            var scanBtn = new Button
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 4, 10, 4),
                VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = item.Enabled && !isAccountScanning,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    Children =
                    {
                        new FontIcon { Glyph = "\uE72C", FontSize = 12 },
                        new TextBlock
                        {
                            Text = isAccountScanning ? T("扫描中…", "Scanning…") : T("扫描", "Scan"),
                            FontSize = 12,
                            VerticalAlignment = VerticalAlignment.Center,
                        },
                    },
                },
            };
            ToolTipService.SetToolTip(scanBtn, T("立即扫描该服务器的真实歌曲和专辑数量", "Scan this server for real song and album counts"));
            scanBtn.Click += async (_, _) => await ScanServerAccountUiAsync(item);
            Grid.SetColumn(scanBtn, 3);
            grid.Children.Add(scanBtn);

            var toggle = new ToggleSwitch
            {
                IsOn = item.Enabled,
                OnContent = "",
                OffContent = "",
                MinWidth = 0,
                VerticalAlignment = VerticalAlignment.Center,
            };
            toggle.Toggled += async (_, _) =>
            {
                try
                {
                    if (_backend is not null) await _backend.ToggleServerAsync(item.Key, toggle.IsOn);
                }
                catch (Exception ex) { AppLogger.Warn("SettingsServer.ToggleServer", ex.Message); }
            };
            Grid.SetColumn(toggle, 4);
            grid.Children.Add(toggle);

            var more = new Button
            {
                Content = new FontIcon { Glyph = "\uE712", FontSize = 14 },
                Width = 32,
                Height = 32,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
            };
            ToolTipService.SetToolTip(more, T("服务器操作", "Server actions"));
            AutomationProperties.SetName(more, T("服务器操作", "Server actions"));
            var menu = ThemedDialogs.ApplyFlyoutTheme(new MenuFlyout());
            var details = new MenuFlyoutItem { Text = T("服务器详情", "Server details") };
            details.Click += async (_, _) => await ThemedDialogs.RunSafeAsync(
                () => ShowServerDetailsAsync(item),
                "SettingsServer.Details");
            var edit = new MenuFlyoutItem { Text = T("修改账号信息", "Edit account") };
            edit.Click += async (_, _) => await ThemedDialogs.RunSafeAsync(
                () => EditServerAsync(item),
                "SettingsServer.Edit");
            var reconnect = new MenuFlyoutItem { Text = T("重新连接", "Reconnect") };
            reconnect.Click += async (_, _) =>
            {
                try
                {
                    if (_backend is not null) await _backend.ReconnectServerAsync();
                }
                catch (Exception ex) { AppLogger.Warn("SettingsServer.Reconnect", ex.Message); }
            };
            var remove = new MenuFlyoutItem { Text = T("移除账号", "Remove account") };
            remove.Click += async (_, _) =>
            {
                try { await RemoveServerAsync(item); }
                catch (Exception ex) { AppLogger.Warn("SettingsServer.RemoveServer", ex.Message); }
            };
            menu.Items.Add(details);
            menu.Items.Add(edit);
            menu.Items.Add(reconnect);
            menu.Items.Add(new MenuFlyoutSeparator());
            menu.Items.Add(remove);
            more.Flyout = menu;
            Grid.SetColumn(more, 5);
            grid.Children.Add(more);

            _serverAccountsRows.Children.Add(ServerRow(grid));
        }
    }

    private async Task ScanServerAccountUiAsync(AccountInfo item)
    {
        if (_backend is null || _scanningAccounts.Contains(item.Key)) return;
        _scanningAccounts.Add(item.Key);
        _accountScanFeedback.Remove(item.Key);
        BuildServerAccountsRows();
        try
        {
            var (songs, albums, _) = await _backend.ScanServerAccountAsync(item.Key);
            _accountScanFeedback[item.Key] = T(
                $"扫描完成：{songs} 首歌曲 · {albums} 张专辑",
                $"Scan complete: {songs} songs · {albums} albums");
        }
        catch (Exception ex)
        {
            _accountScanFeedback[item.Key] = T("扫描失败：", "Scan failed: ") + ex.Message;
        }
        finally
        {
            _scanningAccounts.Remove(item.Key);
            BuildServerAccountsRows();
        }
    }

    private async Task RemoveServerAsync(AccountInfo item)
    {
        if (_backend is null) return;
        var confirm = ThemedDialogs.ApplyTheme(new ContentDialog
        {
            Title = T("移除服务器？", "Remove server?"),
            Content = new TextBlock
            {
                Text = T("将移除服务器账号“", "The server account \"") +
                    DisplayServerName(item) +
                    T("”。本地文件、音乐库和收藏不会被删除。",
                        "\" will be removed. Local files, the library and favorites are kept."),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12.5,
            },
            PrimaryButtonText = T("移除", "Remove"),
            CloseButtonText = T("取消", "Cancel"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.RequestedTheme,
        });
        try
        {
            if (await ThemedDialogs.ShowSafeAsync(confirm) == ContentDialogResult.Primary)
            {
                await _backend.RemoveServerAsync(item.Key);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SettingsServer.RemoveServerAsync", ex.Message);
        }
    }

    private async Task ShowServerDetailsAsync(AccountInfo item)
    {
        var panel = new StackPanel { Spacing = 8 };
        void AddLine(string label, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(116) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            });
            var text = new TextBlock
            {
                Text = value,
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            };
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            panel.Children.Add(row);
        }

        var isDialogClosed = false;
        var extensionsExpanded = false;
        Expander? currentExpander = null;

        void Populate(ServerDetailsDto? live, bool isLoading)
        {
            if (isDialogClosed) return;
            if (currentExpander is not null)
            {
                extensionsExpanded = currentExpander.IsExpanded;
                currentExpander = null;
            }
            panel.Children.Clear();
            var addr = live is not null && !string.IsNullOrWhiteSpace(live.Address) ? live.Address : (string.IsNullOrWhiteSpace(item.Address) ? item.Key : item.Address);
            var pubAddr = live is not null ? live.PublicAddress : item.PublicAddress;
            var user = live is not null && !string.IsNullOrWhiteSpace(live.User) ? live.User : item.User;
            var protocol = live is not null && !string.IsNullOrWhiteSpace(live.Protocol) ? live.Protocol : item.Protocol;
            var serverType = live is not null && !string.IsNullOrWhiteSpace(live.ServerType) ? live.ServerType : item.ServerType;
            var apiVer = live is not null && !string.IsNullOrWhiteSpace(live.ApiVersion) ? live.ApiVersion : item.ApiVersion;
            var serverVer = live is not null && !string.IsNullOrWhiteSpace(live.ServerVersion) ? live.ServerVersion : item.ServerVersion;
            var openSub = live?.OpenSubsonic ?? item.OpenSubsonic;
            var rawStatus = live is not null && !string.IsNullOrWhiteSpace(live.Status) ? live.Status : item.Status;
            var statusLabel = rawStatus switch
            {
                "CONNECTED" => T("已连接", "Connected"),
                "FAILED" => T("连接失败", "Connection failed"),
                "DISABLED" => T("已停用", "Disabled"),
                _ => T("连接中", "Connecting"),
            };
            var songs = live?.SongCount ?? item.SongCount;
            var albums = live?.AlbumCount ?? item.AlbumCount;
            var note = live is not null ? live.Note : item.Note;
            var error = live is not null ? live.Error : item.Error;

            AddLine(T("服务器地址", "Address"), addr);
            AddLine(T("公网地址", "WAN address"), pubAddr);
            AddLine(T("账号", "Account"), user);
            AddLine(T("协议", "Protocol"), protocol);
            AddLine(T("服务器类型", "Server type"), serverType);
            AddLine("API", apiVer);
            AddLine(T("服务端版本", "Server version"), serverVer);
            AddLine("OpenSubsonic", openSub ? T("是", "Yes") : "");
            AddLine(T("连接状态", "Status"), statusLabel);
            if (live is not null && live.LatencyMs > 0)
            {
                AddLine(T("实时延迟", "Latency"), $"{live.LatencyMs} ms");
            }
            AddLine(T("曲库统计", "Library"), T($"{songs} 首歌曲 · {albums} 张专辑", $"{songs} songs · {albums} albums"));
            AddLine(T("说明", "Note"), note);
            AddLine(T("错误", "Error"), error);

            var extensions = live?.OpenSubsonicExtensions ?? Array.Empty<OpenSubsonicExtensionDto>();
            if (openSub || extensions.Count > 0)
            {
                var headerLabel = extensions.Count > 0
                    ? $"{AuroraWinUI.Core.LocalizationService.Get("Supported extensions")} ({extensions.Count})"
                    : AuroraWinUI.Core.LocalizationService.Get("Supported extensions");

                UIElement extContent;
                if (isLoading)
                {
                    var extLoading = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        Padding = new Thickness(2, 4, 2, 4),
                    };
                    extLoading.Children.Add(new ProgressRing { Width = 14, Height = 14, IsActive = true });
                    extLoading.Children.Add(new TextBlock
                    {
                        Text = T("正在获取服务器实时信息…", "Fetching live server details…"),
                        FontSize = 12,
                        Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                        VerticalAlignment = VerticalAlignment.Center,
                    });
                    extContent = extLoading;
                }
                else if (extensions.Count > 0)
                {
                    var extList = new StackPanel { Spacing = 6, Padding = new Thickness(2, 2, 10, 2) };
                    foreach (var ext in extensions)
                    {
                        var row = new Grid { ColumnSpacing = 12 };
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                        var nameTb = new TextBlock
                        {
                            Text = ext.Name,
                            FontSize = 12,
                            Foreground = (Brush)Application.Current.Resources["TextBrush"],
                            TextTrimming = TextTrimming.CharacterEllipsis,
                            VerticalAlignment = VerticalAlignment.Center,
                        };
                        var verTb = new TextBlock
                        {
                            Text = ext.VersionsText,
                            FontSize = 11.5,
                            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                            HorizontalAlignment = HorizontalAlignment.Right,
                            VerticalAlignment = VerticalAlignment.Center,
                        };
                        Grid.SetColumn(verTb, 1);
                        row.Children.Add(nameTb);
                        row.Children.Add(verTb);
                        extList.Children.Add(row);
                    }
                    extContent = new ScrollViewer
                    {
                        MaxHeight = 190,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                        Content = extList,
                    };
                }
                else
                {
                    extContent = new TextBlock
                    {
                        Text = AuroraWinUI.Core.LocalizationService.Get("No extensions reported"),
                        FontSize = 12,
                        Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                        Padding = new Thickness(2, 2, 2, 2),
                    };
                }

                var expander = new Expander
                {
                    Header = new TextBlock
                    {
                        Text = headerLabel,
                        FontSize = 12.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = (Brush)Application.Current.Resources["TextBrush"],
                    },
                    Content = extContent,
                    IsExpanded = extensionsExpanded,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(0, 6, 0, 0),
                    CornerRadius = new CornerRadius(8),
                    RequestedTheme = Root.RequestedTheme,
                };
                currentExpander = expander;
                panel.Children.Add(expander);
            }
            else if (isLoading)
            {
                var loadingRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(0, 6, 0, 2) };
                loadingRow.Children.Add(new ProgressRing { Width = 14, Height = 14, IsActive = true });
                loadingRow.Children.Add(new TextBlock
                {
                    Text = T("正在获取服务器实时信息…", "Fetching live server details…"),
                    FontSize = 12,
                    Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                    VerticalAlignment = VerticalAlignment.Center,
                });
                panel.Children.Add(loadingRow);
            }
        }

        Populate(live: null, isLoading: true);

        ContentDialog? dialog = null;
        var dark = ThemedDialogs.IsAppDark;
        var closeButton = new Button
        {
            Content = T("关闭", "Close"),
            HorizontalAlignment = HorizontalAlignment.Right,
            MinWidth = 96,
            Padding = new Thickness(20, 6, 20, 6),
            Margin = new Thickness(0, 14, 0, 0),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light,
            Background = dark
                ? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 45, 51, 63))
                : new SolidColorBrush(Windows.UI.Color.FromArgb(255, 234, 239, 247)),
            Foreground = ThemedDialogs.PrimaryTextBrush(dark),
            BorderBrush = dark
                ? new SolidColorBrush(Windows.UI.Color.FromArgb(56, 255, 255, 255))
                : new SolidColorBrush(Windows.UI.Color.FromArgb(40, 16, 37, 72)),
        };
        closeButton.Click += (_, _) => dialog?.Hide();
        var escAccelerator = new KeyboardAccelerator { Key = VirtualKey.Escape };
        escAccelerator.Invoked += (_, args) =>
        {
            args.Handled = true;
            dialog?.Hide();
        };
        closeButton.KeyboardAccelerators.Add(escAccelerator);

        var dialogBody = new Grid { Width = 440 };
        dialogBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        dialogBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var scrollViewer = new ScrollViewer
        {
            MaxHeight = 440,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = panel,
        };
        Grid.SetRow(scrollViewer, 0);
        Grid.SetRow(closeButton, 1);
        dialogBody.Children.Add(scrollViewer);
        dialogBody.Children.Add(closeButton);
        dialogBody.PreviewKeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Escape)
            {
                args.Handled = true;
                dialog?.Hide();
            }
        };

        dialog = ThemedDialogs.ApplyTheme(new ContentDialog
        {
            Title = DisplayServerName(item),
            Content = dialogBody,
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.RequestedTheme,
        });
        dialog.Closed += (_, _) => isDialogClosed = true;

        _ = Task.Run(async () =>
        {
            ServerDetailsDto? live = null;
            if (_backend is not null)
            {
                try
                {
                    live = await _backend.RequestServerDetailsAsync(item.Key);
                }
                catch (Exception ex)
                {
                    AppLogger.Warn(
                        "SettingsServer.ShowServerDetails",
                        $"Live server details fetch failed ({ex.GetType().Name}): {ex.Message}");
                }
            }
            DispatcherQueue.TryEnqueue(() => Populate(live, isLoading: false));
        });

        await ThemedDialogs.ShowSafeAsync(dialog, Root.XamlRoot, context: "SettingsServer.ShowServerDetails");
    }

    private static string ServerDetailText(AccountInfo account)
    {
        var type = string.IsNullOrWhiteSpace(account.ServerType)
            ? account.Protocol switch
            {
                "jellyfin" => "Jellyfin",
                "plex" => "Plex",
                _ => "Subsonic",
            }
            : account.ServerType;
        if (type.Length > 0) type = char.ToUpperInvariant(type[0]) + type[1..];
        var parts = new List<string> { type };
        if (!string.IsNullOrWhiteSpace(account.ApiVersion)) parts.Add("API " + account.ApiVersion);
        if (!string.IsNullOrWhiteSpace(account.ServerVersion) &&
            !string.Equals(account.ServerVersion, account.ApiVersion, StringComparison.OrdinalIgnoreCase))
        {
            parts.Add(T("服务端 ", "Server ") + account.ServerVersion);
        }
        if (account.OpenSubsonic) parts.Add("OpenSubsonic");
        return string.Join(" · ", parts);
    }

    private Border StatusPill(AccountInfo account)
    {
        var status = account.Status switch
        {
            "CONNECTED" => (T("已连接", "Connected"), "OkBrush"),
            "FAILED" => (T("连接失败", "Connection failed"), "DangerBrush"),
            "DISABLED" => (T("已停用", "Disabled"), "FaintBrush"),
            _ => (T("连接中", "Connecting"), "AccentBrush"),
        };
        var color = (Brush)Application.Current.Resources[status.Item2];
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        content.Children.Add(new Border
        {
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = color,
            VerticalAlignment = VerticalAlignment.Center,
        });
        content.Children.Add(new TextBlock
        {
            Text = status.Item1,
            FontSize = 12,
            Foreground = color,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var pill = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 4, 8, 4),
            Child = content,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        if (!string.IsNullOrWhiteSpace(account.Error)) ToolTipService.SetToolTip(pill, account.Error);
        return pill;
    }

    private void BuildServerDeviceRows()
    {
        _serverDeviceRows.Children.Clear();
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        grid.Children.Add(new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(10),
            Child = new FontIcon
            {
                Glyph = "\uE8D7",
                FontSize = 20,
                Foreground = (Brush)Application.Current.Resources["AccentBrush"],
            },
            VerticalAlignment = VerticalAlignment.Center,
        });
        var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock
        {
            Text = T("局域网设备授权", "LAN device authorization"),
            Style = (Microsoft.UI.Xaml.Style)Microsoft.UI.Xaml.Application.Current.Resources["SectionTitleStyle"],
        });
        info.Children.Add(new TextBlock
        {
            Text = T("让同一局域网内的其他客户端通过授权码安全连接。",
                "Let other LAN clients connect securely with a pairing code."),
            FontSize = 12.5,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            TextWrapping = TextWrapping.Wrap,
        });
        Grid.SetColumn(info, 1);
        grid.Children.Add(info);

        var auth = PrimaryServerButton(T("开始授权", "Start authorization"));
        auth.Click += DeviceAuth_Click;
        Grid.SetColumn(auth, 2);
        grid.Children.Add(auth);
        _serverDeviceRows.Children.Add(ServerRow(grid));
    }

    private static Button PrimaryServerButton(string text)
    {
        var button = new Button
        {
            Content = new TextBlock
            {
                Text = text,
                Foreground = (Brush)Application.Current.Resources["OnAccentBrush"],
                FontSize = 13,
            },
            Style = (Style)Application.Current.Resources["SettingsActionButtonStyle"],
            MinHeight = 34,
            Padding = new Thickness(14, 0, 14, 0),
        };
        button.Background = (Brush)Application.Current.Resources["AccentBrush"];
        button.Foreground = (Brush)Application.Current.Resources["OnAccentBrush"];
        button.BorderBrush = (Brush)Application.Current.Resources["AccentBrush"];
        return button;
    }

    private void BuildServerUploadRows()
    {
        _serverUploadRows.Children.Clear();
        _serverUploadRows.Margin = new Thickness(10, 6, 10, 0);

        var targetRow = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 0, 0, 6) };
        targetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        targetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        targetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        targetRow.Children.Add(new TextBlock
        {
            Text = T("目标服务器与账号", "Target server & account"),
            Style = (Style)Application.Current.Resources["SettingsRowTitleStyle"],
            VerticalAlignment = VerticalAlignment.Center,
        });
        var target = AuroraWinUI.Core.ThemedDialogs.ThemeCombo(new ComboBox
        {
            Style = (Style)Application.Current.Resources["SettingsComboStyle"],
            MinWidth = 240,
            MaxWidth = 360,
        });
        foreach (var account in _state.Accounts)
        {
            var addr = string.IsNullOrWhiteSpace(account.Address) ? "" : $" ({account.Address})";
            var disabledTag = account.Enabled ? "" : " [" + T("已停用", "Disabled") + "]";
            var label = $"{DisplayServerName(account)} · {DisplayAccountName(account)}{addr}{disabledTag}";
            var cbItem = new ComboBoxItem
            {
                Content = label,
                Tag = account.Key,
                IsEnabled = account.Enabled,
            };
            ToolTipService.SetToolTip(cbItem, label);
            target.Items.Add(cbItem);
        }
        if (!_state.Accounts.Any(a => a.Key == _uploadTargetAccount && a.Enabled))
        {
            _uploadTargetAccount = _state.Accounts.FirstOrDefault(a => a.Enabled)?.Key ?? "";
        }
        for (var i = 0; i < target.Items.Count; i++)
        {
            if (target.Items[i] is ComboBoxItem item && item.Tag as string == _uploadTargetAccount)
            {
                target.SelectedIndex = i;
                break;
            }
        }
        target.IsEnabled = _state.Accounts.Count > 0;
        var configChannelBtn = ActionButton(T("配置上传通道", "Configure upload channel"));
        configChannelBtn.IsEnabled = !string.IsNullOrWhiteSpace(_uploadTargetAccount);
        configChannelBtn.Click += async (_, _) =>
        {
            var selected = _state.Accounts.FirstOrDefault(a => a.Key == _uploadTargetAccount);
            if (selected is null) return;
            await EditUploadChannelAsync(selected);
        };
        target.SelectionChanged += (_, _) =>
        {
            if (target.SelectedItem is ComboBoxItem item)
            {
                _uploadTargetAccount = item.Tag as string ?? "";
                configChannelBtn.IsEnabled = !string.IsNullOrWhiteSpace(_uploadTargetAccount);
                _ = RefreshUploadChannelSummaryAsync(_uploadTargetAccount);
            }
        };
        Grid.SetColumn(target, 1);
        targetRow.Children.Add(target);
        Grid.SetColumn(configChannelBtn, 2);
        targetRow.Children.Add(configChannelBtn);
        _serverUploadRows.Children.Add(targetRow);

        _uploadChannelSummary = new TextBlock
        {
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            Margin = new Thickness(0, 0, 0, 10),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        _serverUploadRows.Children.Add(_uploadChannelSummary);
        if (!string.IsNullOrWhiteSpace(_uploadTargetAccount))
        {
            _ = RefreshUploadChannelSummaryAsync(_uploadTargetAccount);
        }

        var drop = new Border
        {
            AllowDrop = true,
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(14, 203, 221, 250)),
            CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, 0, 8),
        };
        var dropGrid = new Grid { ColumnSpacing = 14 };
        dropGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        dropGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dropGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        dropGrid.Children.Add(new Border
        {
            Width = 40,
            Height = 40,
            CornerRadius = new CornerRadius(10),
            Background = (Brush)Application.Current.Resources["SelectedBrush"],
            Child = new FontIcon
            {
                Glyph = "\uE898",
                FontSize = 20,
                Foreground = (Brush)Application.Current.Resources["AccentBrush"],
            },
            VerticalAlignment = VerticalAlignment.Center,
        });
        var dropInfo = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        dropInfo.Children.Add(new TextBlock
        {
            Text = T("拖放音频或歌词文件到这里", "Drop audio or lyric files here"),
            Style = (Style)Application.Current.Resources["SettingsRowTitleStyle"],
        });
        dropInfo.Children.Add(new TextBlock
        {
            Text = T("支持 MP3、FLAC、M4A、Opus、WAV、OGG 及 LRC、SRT、VTT、TXT 歌词",
                "MP3, FLAC, M4A, Opus, WAV, OGG and LRC, SRT, VTT, TXT lyrics"),
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            TextWrapping = TextWrapping.Wrap,
        });
        Grid.SetColumn(dropInfo, 1);
        dropGrid.Children.Add(dropInfo);
        var choose = ActionButton(T("选择文件", "Choose files"));
        choose.Click += UploadFiles_Click;
        Grid.SetColumn(choose, 2);
        dropGrid.Children.Add(choose);
        dropGrid.Margin = new Thickness(16);
        var surface = new Grid();
        surface.Children.Add(new Microsoft.UI.Xaml.Shapes.Rectangle
        {
            RadiusX = 10, RadiusY = 10, StrokeThickness = 1,
            Stroke = (Brush)Application.Current.Resources["MutedBrush"],
            StrokeDashArray = new DoubleCollection { 5, 4 },
            Opacity = 0.42, IsHitTestVisible = false,
        });
        surface.Children.Add(dropGrid);
        drop.Child = surface;

        drop.DragOver += (_, e) =>
        {
            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                e.AcceptedOperation = DataPackageOperation.Copy;
                e.DragUIOverride.Caption = T("添加到上传任务", "Add to upload queue");
            }
        };
        drop.Drop += async (_, e) =>
        {
            try
            {
                if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
                var items = await e.DataView.GetStorageItemsAsync();
                var files = items.OfType<StorageFile>()
                    .Where(file => IsSupportedUploadFile(file.Name))
                    .Select(file => file.Path)
                    .Where(path => !string.IsNullOrWhiteSpace(path))
                    .ToList();
                if (files.Count == 0)
                {
                    if (_serverUploadStatus is not null)
                    {
                        _serverUploadStatus.Text = T("没有可上传的音频或歌词文件。", "No supported audio or lyric files were dropped.");
                        _serverUploadStatus.Visibility = Visibility.Visible;
                    }
                    return;
                }
                await UploadFilesAsync(files);
            }
            catch (Exception ex) { AppLogger.Warn("SettingsServer.Drop", ex.Message); }
        };
        if (_state.Accounts.Count == 0)
        {
            choose.IsEnabled = false;
        }
        _serverUploadRows.Children.Add(drop);

        _serverUploadStatus = new TextBlock
        {
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        _serverUploadRows.Children.Add(_serverUploadStatus);
        _serverTaskRows.Margin = new Thickness(0, 4, 0, 0);
        _serverUploadRows.Children.Add(_serverTaskRows);
    }

    private static bool IsSupportedUploadFile(string name)
    {
        var extension = Path.GetExtension(name);
        return extension.Equals(".mp3", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".flac", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".m4a", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".opus", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".wav", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".ogg", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".lrc", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".srt", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".vtt", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".txt", StringComparison.OrdinalIgnoreCase);
    }

    private void BuildServerTaskRows()
    {
        _serverTaskRows.Children.Clear();
        _uploadTasksHost = _serverTaskRows;
        if (_uploadTimer is null)
        {
            _uploadTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            _uploadTimer.Tick += async (_, _) =>
            {
                if (IsCleaningUp || SettingsPanel.Visibility != Visibility.Visible || _settingsTab != "servers")
                {
                    _uploadTimer?.Stop();
                    return;
                }
                await RefreshUploadTasksAsync();
            };
        }
        _uploadTimer.Start();
        _ = RefreshUploadTasksAsync();
    }

    private async Task RefreshUploadChannelSummaryAsync(string accountKey)
    {
        if (_backend is null || _uploadChannelSummary is null || string.IsNullOrWhiteSpace(accountKey)) return;
        try
        {
            var cfg = await _backend.RequestUploadConfigAsync(accountKey);
            if (_uploadTargetAccount != accountKey || _uploadChannelSummary is null) return;
            if (!cfg.Configured)
            {
                _uploadChannelSummary.Text = T("当前账号尚未配置上传通道，请先点击右侧“配置上传通道”。",
                    "No upload channel configured for this account yet. Click Configure upload channel first.");
                _uploadChannelSummary.Foreground = (Brush)Application.Current.Resources["DangerBrush"];
                _uploadChannelSummary.Visibility = Visibility.Visible;
                return;
            }
            var kindName = cfg.Kind switch { "sftp" => "SFTP", "smb" => "SMB", _ => "WebDAV" };
            var hasLan = cfg.Kind == "sftp" ? !string.IsNullOrWhiteSpace(cfg.LanHost) : !string.IsNullOrWhiteSpace(cfg.LanUrl);
            var hasWan = cfg.Kind == "sftp" ? !string.IsNullOrWhiteSpace(cfg.Host) : (!string.IsNullOrWhiteSpace(cfg.WanUrl) || !string.IsNullOrWhiteSpace(cfg.Url));
            var routeDesc = (hasLan, hasWan) switch
            {
                (true, true) => T("局域网 + 公网自动切换", "LAN + Public auto-switch"),
                (true, false) => T("仅局域网直连", "LAN only"),
                (false, true) => T("公网地址", "Public address"),
                _ => "",
            };
            var dirDesc = string.IsNullOrWhiteSpace(cfg.BasePath) ? "/" : cfg.BasePath;
            _uploadChannelSummary.Text = T($"当前上传通道：{kindName} · {routeDesc} · 目录 {dirDesc}",
                $"Upload channel: {kindName} · {routeDesc} · Folder {dirDesc}");
            _uploadChannelSummary.Foreground = (Brush)Application.Current.Resources["MutedBrush"];
            _uploadChannelSummary.Visibility = Visibility.Visible;
        }
        catch
        {
            // ignore transient lookup failures
        }
    }
}
