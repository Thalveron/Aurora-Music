using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Aurora.WinUI;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Library;

/// <summary>
/// Unified modern Add / Edit Server dialog:
/// - 540px wide, 16px rounded corners, 24px padding, top-right close '×'
/// - Compact 2-column form with crisp 1px bordered rounded inputs and standard eye-icon password toggle
/// - Single server URL input with automatic parallel server-type detection and collapsible manual override
/// - Full theme support (Light, Light Blue, Dark, with or without wallpaper)
/// </summary>
public static class ServerAccountDialog
{
    private static string T(string zh, string en)
    {
        var translated = LocalizationService.Get(en);
        if (!string.Equals(translated, en, StringComparison.Ordinal)) return translated;
        return LocalizationService.IsChinese ? zh : en;
    }

    public static Task<bool> ShowAddAsync(FrameworkElement host, BackendClient backend) =>
        ShowInternalAsync(host, backend, existing: null, detailText: null);

    public static Task<bool> ShowEditAsync(FrameworkElement host, BackendClient backend, AccountInfo existing, string? detailText) =>
        ShowInternalAsync(host, backend, existing, detailText);

    private static async Task<bool> ShowInternalAsync(
        FrameworkElement host,
        BackendClient backend,
        AccountInfo? existing,
        string? detailText)
    {
        var succeeded = false;
        var isEdit = existing is not null;
        var dark = ThemedDialogs.IsAppDark;

        var surfaceBg = new SolidColorBrush(dark ? Color.FromArgb(250, 26, 30, 38) : Color.FromArgb(252, 250, 252, 255));
        var surfaceBorder = new SolidColorBrush(dark ? Color.FromArgb(44, 255, 255, 255) : Color.FromArgb(30, 16, 37, 72));
        var fieldBg = new SolidColorBrush(dark ? Color.FromArgb(255, 34, 39, 49) : Color.FromArgb(255, 255, 255, 255));
        var fieldBorder = new SolidColorBrush(dark ? Color.FromArgb(52, 255, 255, 255) : Color.FromArgb(48, 16, 37, 72));
        var accentBrush = (Brush)Application.Current.Resources["AccentBrush"];
        var onAccentBrush = (Brush)Application.Current.Resources["OnAccentBrush"];
        var textBrush = new SolidColorBrush(dark ? Color.FromArgb(255, 240, 244, 252) : Color.FromArgb(255, 24, 33, 52));
        var mutedBrush = new SolidColorBrush(dark ? Color.FromArgb(185, 198, 208, 224) : Color.FromArgb(185, 76, 89, 112));
        var hairlineBrush = new SolidColorBrush(dark ? Color.FromArgb(32, 255, 255, 255) : Color.FromArgb(24, 16, 37, 72));
        var dangerBrush = (Brush)Application.Current.Resources["DangerBrush"];
        var selectedBg = (Brush)Application.Current.Resources["SelectedBrush"];

        // Existing account values (for Edit mode)
        var origAddress = "";
        var origPublicAddress = "";
        var origUser = "";
        if (existing is not null)
        {
            var parts = existing.Key.Split('#');
            origAddress = !string.IsNullOrWhiteSpace(existing.Address) ? existing.Address : (parts.Length > 0 ? parts[0] : existing.Key);
            origPublicAddress = existing.PublicAddress ?? "";
            origUser = !string.IsNullOrWhiteSpace(existing.User) ? existing.User : (parts.Length > 1 ? parts[1] : "");
        }

        // Helper: styled rounded 1px bordered TextBox with accent focus ring
        (StackPanel Wrapper, TextBox Input) BuildTextField(string label, string placeholder, string initial = "")
        {
            var box = new TextBox
            {
                Text = initial,
                PlaceholderText = placeholder,
                BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Foreground = textBrush,
                FontSize = 13.5,
                Padding = new Thickness(12, 8, 12, 8),
                MinHeight = 38,
            };
            var frame = new Border
            {
                CornerRadius = new CornerRadius(9),
                Background = fieldBg,
                BorderBrush = fieldBorder,
                BorderThickness = new Thickness(1),
                Child = box,
            };
            box.GotFocus += (_, _) => frame.BorderBrush = accentBrush;
            box.LostFocus += (_, _) => frame.BorderBrush = fieldBorder;

            var col = new StackPanel { Spacing = 5 };
            col.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = textBrush,
            });
            col.Children.Add(frame);
            return (col, box);
        }

        // Helper: custom password field with standard eye icon (\uE7B3 / \uED1A) — never shows WinUI's default chevron/triangle
        var passwordVisible = false;
        var pwdBox = new PasswordBox
        {
            PlaceholderText = isEdit
                ? T("留空则保留已保存密码", "Leave blank to keep saved password")
                : T("密码或应用密码 / Token", "Password or app password / token"),
            PasswordRevealMode = PasswordRevealMode.Hidden,
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Foreground = textBrush,
            FontSize = 13.5,
            Padding = new Thickness(12, 8, 4, 8),
            MinHeight = 38,
        };
        var pwdPlainBox = new TextBox
        {
            PlaceholderText = pwdBox.PlaceholderText,
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Foreground = textBrush,
            FontSize = 13.5,
            Padding = new Thickness(12, 8, 4, 8),
            MinHeight = 38,
            Visibility = Visibility.Collapsed,
        };
        var syncingPwd = false;
        pwdBox.PasswordChanged += (_, _) =>
        {
            if (syncingPwd || !passwordVisible) return;
            syncingPwd = true;
            pwdPlainBox.Text = pwdBox.Password;
            syncingPwd = false;
        };
        pwdPlainBox.TextChanged += (_, _) =>
        {
            if (syncingPwd || !passwordVisible) return;
            syncingPwd = true;
            pwdBox.Password = pwdPlainBox.Text;
            syncingPwd = false;
        };
        var eyeIcon = new FontIcon
        {
            Glyph = "\uE7B3",
            FontSize = 14,
            Foreground = mutedBrush,
        };
        var eyeButton = new Button
        {
            Content = eyeIcon,
            Width = 34,
            Height = 34,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 3, 0),
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(eyeButton, T("显示密码", "Show password"));
        eyeButton.Click += (_, _) =>
        {
            passwordVisible = !passwordVisible;
            syncingPwd = true;
            pwdPlainBox.Text = passwordVisible ? pwdBox.Password : string.Empty;
            syncingPwd = false;
            pwdBox.Visibility = passwordVisible ? Visibility.Collapsed : Visibility.Visible;
            pwdPlainBox.Visibility = passwordVisible ? Visibility.Visible : Visibility.Collapsed;
            eyeIcon.Glyph = passwordVisible ? "\uED1A" : "\uE7B3";
            ToolTipService.SetToolTip(eyeButton, passwordVisible
                ? T("隐藏密码", "Hide password")
                : T("显示密码", "Show password"));
        };
        var pwdInnerGrid = new Grid();
        pwdInnerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pwdInnerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pwdInnerGrid.Children.Add(pwdBox);
        pwdInnerGrid.Children.Add(pwdPlainBox);
        Grid.SetColumn(eyeButton, 1);
        pwdInnerGrid.Children.Add(eyeButton);
        var pwdFrame = new Border
        {
            CornerRadius = new CornerRadius(9),
            Background = fieldBg,
            BorderBrush = fieldBorder,
            BorderThickness = new Thickness(1),
            Child = pwdInnerGrid,
        };
        pwdBox.GotFocus += (_, _) => pwdFrame.BorderBrush = accentBrush;
        pwdBox.LostFocus += (_, _) => pwdFrame.BorderBrush = fieldBorder;
        pwdPlainBox.GotFocus += (_, _) => pwdFrame.BorderBrush = accentBrush;
        pwdPlainBox.LostFocus += (_, _) => pwdFrame.BorderBrush = fieldBorder;
        var pwdWrapper = new StackPanel { Spacing = 5 };
        pwdWrapper.Children.Add(new TextBlock
        {
            Text = isEdit ? T("新密码（可选）", "New password (optional)") : T("密码 / 应用密码", "Password / App password"),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = textBrush,
        });
        pwdWrapper.Children.Add(pwdFrame);

        string GetPassword() => passwordVisible ? pwdPlainBox.Text : pwdBox.Password;
        void SetPassword(string value)
        {
            syncingPwd = true;
            pwdBox.Password = value;
            pwdPlainBox.Text = value;
            syncingPwd = false;
        }

        // Fields
        var (addrField, addrBox) = BuildTextField(
            T("服务器地址", "Server address"),
            "https://music.example.com",
            origAddress);
        var (nameField, nameBox) = BuildTextField(
            T("显示名称（可选）", "Display name (optional)"),
            T("留空自动填入服务器类型", "Auto-fills server type if blank"),
            existing?.Label ?? "");
        var (pubField, pubBox) = BuildTextField(
            LocalizationService.Get("Public access URL (for sharing)"),
            "https://music.example.com:8443",
            origPublicAddress);
        var (userField, userBox) = BuildTextField(
            T("用户名", "Username"),
            T("登录账号", "Account username"),
            origUser);

        // Two-column helper
        static Grid TwoCol(FrameworkElement left, FrameworkElement right)
        {
            var g = new Grid { ColumnSpacing = 14 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(left);
            Grid.SetColumn(right, 1);
            g.Children.Add(right);
            return g;
        }

        // Collapsible manual type override (Add mode only, collapsed by default)
        string? manualProtocol = null; // null = auto-detect
        var manualPanel = new StackPanel { Spacing = 8, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 2, 0, 0) };
        var typePills = new WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8 };
        var pillEntries = new (string Label, string Protocol)[]
        {
            ("Navidrome / Subsonic", "subsonic"),
            ("Jellyfin", "jellyfin"),
            ("Emby", "emby"),
            ("Plex", "plex"),
        };
        var pillButtons = new List<(Button Btn, string Protocol)>();

        var quickAuthButton = new Button
        {
            Content = T("快速登录授权", "Quick sign-in"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 5, 12, 5),
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Left,
            Visibility = Visibility.Collapsed,
        };
        var quickAuthStatus = new TextBlock
        {
            FontSize = 12,
            Foreground = mutedBrush,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };

        void RefreshManualPills()
        {
            foreach (var (btn, proto) in pillButtons)
            {
                var active = manualProtocol == proto;
                btn.Background = active ? selectedBg : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                btn.BorderBrush = active ? accentBrush : fieldBorder;
                btn.Foreground = textBrush;
            }
            var showQuick = manualProtocol is "jellyfin" or "plex";
            quickAuthButton.Visibility = showQuick ? Visibility.Visible : Visibility.Collapsed;
            if (manualProtocol == "jellyfin")
                quickAuthButton.Content = T("Jellyfin 快速登录", "Jellyfin Quick Connect");
            else if (manualProtocol == "plex")
                quickAuthButton.Content = T("Plex 登录", "Sign in with Plex");
        }

        foreach (var (label, proto) in pillEntries)
        {
            var p = proto;
            var btn = new Button
            {
                Content = label,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 5, 12, 5),
                FontSize = 12,
                BorderThickness = new Thickness(1),
                BorderBrush = fieldBorder,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Foreground = textBrush,
            };
            btn.Click += (_, _) =>
            {
                manualProtocol = manualProtocol == p ? null : p;
                RefreshManualPills();
            };
            pillButtons.Add((btn, p));
            typePills.Children.Add(btn);
        }

        using var dialogCts = new System.Threading.CancellationTokenSource();
        var quickAuthBusy = false;
        quickAuthButton.Click += async (_, _) =>
        {
            if (quickAuthBusy || dialogCts.IsCancellationRequested) return;
            var addr = addrBox.Text.Trim();
            if (manualProtocol == "jellyfin" && string.IsNullOrWhiteSpace(addr))
            {
                quickAuthStatus.Text = T("请先填写服务器地址。", "Enter the server address first.");
                quickAuthStatus.Visibility = Visibility.Visible;
                return;
            }
            quickAuthBusy = true;
            quickAuthButton.IsEnabled = false;
            try
            {
                if (manualProtocol == "jellyfin")
                {
                    var start = await backend.StartJellyfinQuickConnectAsync(addr);
                    if (dialogCts.IsCancellationRequested) return;
                    quickAuthStatus.Text = T("快速登录代码：", "Quick Connect code: ") + start.Code +
                        T("。请在打开的网页中确认授权。", ". Approve it on the opened server page.");
                    quickAuthStatus.Visibility = Visibility.Visible;
                    await Windows.System.Launcher.LaunchUriAsync(new Uri(start.WebUrl));
                    using var pollTimer = new System.Threading.PeriodicTimer(TimeSpan.FromSeconds(2));
                    for (var i = 0; i < 60 && await pollTimer.WaitForNextTickAsync(dialogCts.Token); i++)
                    {
                        var token = await backend.PollJellyfinQuickConnectAsync(addr, start.Secret);
                        if (!string.IsNullOrWhiteSpace(token))
                        {
                            SetPassword(token);
                            quickAuthStatus.Text = T("授权成功，已自动填入 Token，点击“连接”即可完成。",
                                "Authorized. Token filled in; click Connect to finish.");
                            return;
                        }
                    }
                    quickAuthStatus.Text = T("等待授权超时。", "Timed out waiting for authorization.");
                }
                else if (manualProtocol == "plex")
                {
                    var start = await backend.StartPlexAuthAsync();
                    if (dialogCts.IsCancellationRequested) return;
                    quickAuthStatus.Text = T("Plex 授权代码：", "Plex code: ") + start.Code +
                        T("。请在浏览器打开 plex.tv/link 并输入代码。", ". Open plex.tv/link and enter the code.");
                    quickAuthStatus.Visibility = Visibility.Visible;
                    await Windows.System.Launcher.LaunchUriAsync(new Uri(start.Link));
                    using var pollTimer = new System.Threading.PeriodicTimer(TimeSpan.FromSeconds(2));
                    for (var i = 0; i < 60 && await pollTimer.WaitForNextTickAsync(dialogCts.Token); i++)
                    {
                        var poll = await backend.PollPlexAuthAsync(start.Id);
                        if (!string.IsNullOrWhiteSpace(poll.Token))
                        {
                            SetPassword(poll.Token);
                            if (!string.IsNullOrWhiteSpace(poll.Address)) addrBox.Text = poll.Address;
                            if (!string.IsNullOrWhiteSpace(poll.PublicAddress)) pubBox.Text = poll.PublicAddress;
                            if (string.IsNullOrWhiteSpace(nameBox.Text) && !string.IsNullOrWhiteSpace(poll.Name))
                                nameBox.Text = poll.Name;
                            quickAuthStatus.Text = T("Plex 授权成功，已填入信息，点击“连接”完成添加。",
                                "Plex authorized. Details filled in; click Connect to finish.");
                            return;
                        }
                    }
                    quickAuthStatus.Text = T("等待 Plex 授权超时。", "Timed out waiting for Plex authorization.");
                }
            }
            catch (OperationCanceledException)
            {
                AppLogger.Diag("ServerAccountDialog.QuickAuth", "Quick auth polling cancelled on dialog close");
            }
            catch (Exception ex)
            {
                quickAuthStatus.Text = T("授权失败：", "Authorization failed: ") + ex.Message;
                quickAuthStatus.Visibility = Visibility.Visible;
            }
            finally
            {
                quickAuthBusy = false;
                quickAuthButton.IsEnabled = true;
            }
        };

        manualPanel.Children.Add(typePills);
        manualPanel.Children.Add(quickAuthButton);
        manualPanel.Children.Add(quickAuthStatus);

        var manualToggle = new Button
        {
            Content = T("无法识别？手动指定类型", "Can't detect? Choose type manually"),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 2, 0, 2),
            FontSize = 12,
            Foreground = mutedBrush,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        manualToggle.Click += (_, _) =>
        {
            manualPanel.Visibility = manualPanel.Visibility == Visibility.Visible
                ? Visibility.Collapsed
                : Visibility.Visible;
        };

        var errorBanner = new TextBlock
        {
            Foreground = dangerBrush,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };

        // Top header with title, clean subtitle, and top-right '×' close button
        ContentDialog? dialog = null;
        var closeBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE711", FontSize = 12, Foreground = mutedBrush },
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Top,
        };
        ToolTipService.SetToolTip(closeBtn, T("关闭", "Close"));
        closeBtn.Click += (_, _) => dialog?.Hide();

        var headerText = new StackPanel { Spacing = 3 };
        headerText.Children.Add(new TextBlock
        {
            Text = isEdit ? T("编辑服务器", "Edit server") : T("添加服务器账号", "Add server account"),
            FontSize = 19,
            FontWeight = FontWeights.SemiBold,
            Foreground = textBrush,
        });
        headerText.Children.Add(new TextBlock
        {
            Text = isEdit && !string.IsNullOrWhiteSpace(detailText)
                ? detailText
                : T("支持 Navidrome、Subsonic、Jellyfin、Emby 与 Plex，输入地址自动识别",
                    "Supports Navidrome, Subsonic, Jellyfin, Emby and Plex — auto-detected from URL"),
            FontSize = 12.5,
            Foreground = mutedBrush,
            TextWrapping = TextWrapping.Wrap,
        });

        var headerGrid = new Grid { ColumnSpacing = 12 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.Children.Add(headerText);
        Grid.SetColumn(closeBtn, 1);
        headerGrid.Children.Add(closeBtn);

        // Form body
        var form = new StackPanel { Spacing = 14 };
        form.Children.Add(addrField);
        if (isEdit)
        {
            form.Children.Add(TwoCol(nameField, pubField));
            form.Children.Add(TwoCol(userField, pwdWrapper));
        }
        else
        {
            form.Children.Add(TwoCol(nameField, pubField));
            form.Children.Add(TwoCol(userField, pwdWrapper));
            form.Children.Add(manualToggle);
            form.Children.Add(manualPanel);
        }
        var lanHttpConsent = new CheckBox
        {
            Content = T("我信任此局域网，允许以明文 HTTP 传输凭据", "I trust this LAN and allow cleartext HTTP credentials"),
            FontSize = 12,
            Foreground = mutedBrush,
            Visibility = Visibility.Collapsed,
            IsChecked = isEdit && origAddress.StartsWith("http://", StringComparison.OrdinalIgnoreCase),
        };
        form.Children.Add(lanHttpConsent);
        form.Children.Add(errorBanner);

        // Footer with 1px hairline + status + right-aligned Cancel & Connect/Save
        var statusRing = new ProgressRing { Width = 16, Height = 16, IsActive = false, Visibility = Visibility.Collapsed };
        var statusText = new TextBlock
        {
            FontSize = 12,
            Foreground = mutedBrush,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        var statusPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        statusPanel.Children.Add(statusRing);
        statusPanel.Children.Add(statusText);

        var cancelBtn = new Button
        {
            Content = T("取消", "Cancel"),
            MinWidth = 84,
            Height = 36,
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = fieldBorder,
            BorderThickness = new Thickness(1),
            Foreground = textBrush,
            FontSize = 13,
        };
        cancelBtn.Click += (_, _) => dialog?.Hide();

        var submitBtn = new Button
        {
            Content = isEdit ? T("保存", "Save") : T("连接", "Connect"),
            MinWidth = 96,
            Height = 36,
            CornerRadius = new CornerRadius(9),
            Background = accentBrush,
            BorderBrush = accentBrush,
            BorderThickness = new Thickness(1),
            Foreground = onAccentBrush,
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
        };

        var busy = false;
        void SetBusy(bool value, string message = "")
        {
            busy = value;
            submitBtn.IsEnabled = !value;
            cancelBtn.IsEnabled = !value;
            closeBtn.IsEnabled = !value;
            statusRing.IsActive = value;
            statusRing.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            statusText.Text = message;
            statusText.Visibility = value && !string.IsNullOrEmpty(message) ? Visibility.Visible : Visibility.Collapsed;
        }

        async Task SubmitAsync()
        {
            if (busy) return;
            errorBanner.Visibility = Visibility.Collapsed;

            var rawAddr = addrBox.Text.Trim();
            var cleanUser = userBox.Text.Trim();
            var cleanPwd = GetPassword();
            var cleanName = nameBox.Text.Trim();
            var cleanPub = pubBox.Text.Trim();

            if (string.IsNullOrWhiteSpace(rawAddr))
            {
                errorBanner.Text = T("请输入服务器地址。", "Please enter a server address.");
                errorBanner.Visibility = Visibility.Visible;
                addrBox.Focus(FocusState.Programmatic);
                return;
            }
            var probeUrl = rawAddr.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || rawAddr.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? rawAddr
                : "https://" + rawAddr;
            if (!Uri.TryCreate(probeUrl, UriKind.Absolute, out var parsedUri)
                || (parsedUri.Scheme != Uri.UriSchemeHttp && parsedUri.Scheme != Uri.UriSchemeHttps)
                || string.IsNullOrWhiteSpace(parsedUri.Host)
                || !string.IsNullOrEmpty(parsedUri.UserInfo))
            {
                errorBanner.Text = T("服务器地址格式无效，请输入完整域名或 IP 地址。",
                    "Invalid server address format. Please enter a valid domain or IP address.");
                errorBanner.Visibility = Visibility.Visible;
                addrBox.Focus(FocusState.Programmatic);
                return;
            }
            if (parsedUri.Scheme == Uri.UriSchemeHttp && !IsPrivateHost(parsedUri.Host))
            {
                errorBanner.Text = T("公网服务器必须使用 HTTPS，已阻止明文 HTTP 连接。",
                    "Public servers require HTTPS. Cleartext HTTP is blocked.");
                errorBanner.Visibility = Visibility.Visible;
                addrBox.Focus(FocusState.Programmatic);
                return;
            }
            if (parsedUri.Scheme == Uri.UriSchemeHttp && IsPrivateHost(parsedUri.Host))
            {
                lanHttpConsent.Visibility = Visibility.Visible;
                if (lanHttpConsent.IsChecked != true)
                {
                    errorBanner.Text = T("局域网明文 HTTP 连接请先勾选下方信任确认后再提交。",
                        "Please confirm the LAN cleartext HTTP checkbox below before connecting.");
                    errorBanner.Visibility = Visibility.Visible;
                    return;
                }
            }
            else
            {
                lanHttpConsent.Visibility = Visibility.Collapsed;
            }
            var normalizedAddr = parsedUri.GetLeftPart(UriPartial.Path).TrimEnd('/');

            var normalizedPub = "";
            if (!string.IsNullOrWhiteSpace(cleanPub))
            {
                var pubProbe = cleanPub.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || cleanPub.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    ? cleanPub
                    : "https://" + cleanPub;
                if (!Uri.TryCreate(pubProbe, UriKind.Absolute, out var pubUri)
                    || pubUri.Scheme != Uri.UriSchemeHttps
                    || string.IsNullOrWhiteSpace(pubUri.Host)
                    || !string.IsNullOrEmpty(pubUri.UserInfo)
                    || IsPrivateHost(pubUri.Host))
                {
                    errorBanner.Text = T("备用公网地址必须为有效的公网 HTTPS 地址。",
                        "Backup public address must be a valid public HTTPS URL.");
                    errorBanner.Visibility = Visibility.Visible;
                    pubBox.Focus(FocusState.Programmatic);
                    return;
                }
                normalizedPub = pubUri.GetLeftPart(UriPartial.Path).TrimEnd('/');
            }

            try
            {
                if (isEdit && existing is not null)
                {
                    var normOrigAddr = NormalizeForCompare(origAddress);
                    var normOrigPub = NormalizeForCompare(origPublicAddress);
                    var endpointChanged = !string.Equals(normalizedAddr, normOrigAddr, StringComparison.OrdinalIgnoreCase)
                        || (!string.IsNullOrEmpty(normalizedPub) && !string.Equals(normalizedPub, normOrigPub, StringComparison.OrdinalIgnoreCase))
                        || !string.Equals(cleanUser, origUser, StringComparison.Ordinal);
                    if (endpointChanged && string.IsNullOrEmpty(cleanPwd))
                    {
                        errorBanner.Text = T("修改服务器地址或用户名时，请重新输入密码或 API Key。",
                            "Re-enter the password or API key when changing the server address or username.");
                        errorBanner.Visibility = Visibility.Visible;
                        return;
                    }
                    SetBusy(true, T("正在保存…", "Saving…"));
                    if (!endpointChanged && string.Equals(normalizedPub, normOrigPub, StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(cleanPwd))
                    {
                        await backend.RenameServerAsync(existing.Key, cleanName);
                    }
                    else
                    {
                        await backend.UpdateServerAsync(existing.Key, cleanName, normalizedAddr, cleanUser, cleanPwd, normalizedPub);
                    }
                    succeeded = true;
                    dialog?.Hide();
                    return;
                }

                string targetProtocol;
                string targetAddress = normalizedAddr;
                string autoLabel = cleanName;

                if (!string.IsNullOrWhiteSpace(manualProtocol))
                {
                    targetProtocol = manualProtocol;
                }
                else
                {
                    SetBusy(true, T("正在识别服务器类型…", "Detecting server type…"));
                    var detect = await backend.DetectServerTypeAsync(normalizedAddr);
                    if (!detect.Detected || string.IsNullOrWhiteSpace(detect.Protocol))
                    {
                        SetBusy(false);
                        errorBanner.Text = string.IsNullOrWhiteSpace(detect.Error)
                            ? T("无法自动识别服务器类型，请检查地址或在下方手动指定类型。",
                                "Could not detect the server type automatically. Check the address or choose a type manually below.")
                            : detect.Error;
                        errorBanner.Visibility = Visibility.Visible;
                        manualPanel.Visibility = Visibility.Visible;
                        return;
                    }
                    targetProtocol = detect.Protocol;
                    if (!string.IsNullOrWhiteSpace(detect.Address)) targetAddress = detect.Address;
                    if (string.IsNullOrWhiteSpace(autoLabel) && !string.IsNullOrWhiteSpace(detect.DisplayType))
                    {
                        autoLabel = detect.DisplayType;
                    }
                }

                SetBusy(true, T("正在连接服务器…", "Connecting to server…"));
                await backend.AddServerAsync(
                    targetProtocol,
                    targetAddress,
                    cleanUser,
                    cleanPwd,
                    autoLabel,
                    targetProtocol is "jellyfin" or "emby" ? cleanUser : "",
                    normalizedPub);
                succeeded = true;
                dialog?.Hide();
            }
            catch (Exception ex)
            {
                SetBusy(false);
                errorBanner.Text = ex.Message;
                errorBanner.Visibility = Visibility.Visible;
                if (!isEdit) manualPanel.Visibility = Visibility.Visible;
            }
        }

        submitBtn.Click += async (_, _) => await ThemedDialogs.RunSafeAsync(SubmitAsync, "ServerAccountDialog.Submit");

        // Enter submits from text fields
        void WireEnter(UIElement el)
        {
            el.KeyDown += async (_, args) =>
            {
                if (args.Key == Windows.System.VirtualKey.Enter)
                {
                    args.Handled = true;
                    await ThemedDialogs.RunSafeAsync(SubmitAsync, "ServerAccountDialog.EnterSubmit");
                }
            };
        }
        WireEnter(addrBox);
        WireEnter(nameBox);
        WireEnter(pubBox);
        WireEnter(userBox);
        WireEnter(pwdBox);
        WireEnter(pwdPlainBox);

        var buttonsPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        buttonsPanel.Children.Add(cancelBtn);
        buttonsPanel.Children.Add(submitBtn);

        var footerGrid = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footerGrid.Children.Add(statusPanel);
        Grid.SetColumn(buttonsPanel, 1);
        footerGrid.Children.Add(buttonsPanel);

        var footerWrap = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        footerWrap.Children.Add(new Border { Height = 1, Background = hairlineBrush });
        footerWrap.Children.Add(footerGrid);

        var rootPanel = new StackPanel
        {
            Spacing = 16,
            Width = 500,
        };
        rootPanel.Children.Add(headerGrid);
        rootPanel.Children.Add(form);
        rootPanel.Children.Add(footerWrap);

        dialog = new ContentDialog
        {
            Content = rootPanel,
            XamlRoot = host.XamlRoot,
            RequestedTheme = host.ActualTheme,
            Background = surfaceBg,
            BorderBrush = surfaceBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(24, 22, 24, 22),
        };
        dialog.Resources["ContentDialogMaxWidth"] = 560.0;
        dialog.Resources["ContentDialogMinWidth"] = 540.0;
        dialog.Closed += (_, _) => dialogCts.Cancel();
        await ThemedDialogs.ShowSafeAsync(dialog, host.XamlRoot, applyTheme: false, context: "ServerAccountDialog");
        return succeeded;
    }

    private static string NormalizeForCompare(string raw)
    {
        var trimmed = raw.Trim();
        if (string.IsNullOrEmpty(trimmed)) return "";
        var probe = trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : "https://" + trimmed;
        return Uri.TryCreate(probe, UriKind.Absolute, out var uri)
            ? uri.GetLeftPart(UriPartial.Path).TrimEnd('/')
            : trimmed.TrimEnd('/');
    }

    private static bool IsPrivateHost(string host)
    {
        var clean = host.Trim().Trim('[', ']').ToLowerInvariant();
        if (clean == "localhost") return true;
        if (!System.Net.IPAddress.TryParse(clean, out var ip)) return false;
        if (System.Net.IPAddress.IsLoopback(ip)) return true;
        var bytes = ip.GetAddressBytes();
        if (bytes.Length == 4)
        {
            return bytes[0] == 10
                || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 169 && bytes[1] == 254);
        }
        return bytes.Length == 16 && ((bytes[0] & 0xFE) == 0xFC || (bytes[0] == 0xFE && (bytes[1] & 0xC0) == 0x80));
    }
}
