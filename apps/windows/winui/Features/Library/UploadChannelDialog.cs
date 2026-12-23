using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Library;

/// <summary>
/// Modern 540px rounded Upload Channel configuration dialog (matching ServerAccountDialog):
/// - WebDAV (recommended) with LAN + WAN HTTPS auto-switching
/// - SFTP (backup) with LAN + WAN host auto-switching
/// - Legacy SMB shown only when an existing account already uses SMB
/// - Dynamic fields, eye-icon password toggle, plain-HTTP WAN warning, Test Connection + Cancel + Save
/// </summary>
public static class UploadChannelDialog
{
    private static string T(string zh, string en)
    {
        var translated = LocalizationService.Get(en);
        if (!string.Equals(translated, en, StringComparison.Ordinal)) return translated;
        return LocalizationService.IsChinese ? zh : en;
    }

    public static async Task<bool> ShowAsync(
        FrameworkElement host,
        BackendClient backend,
        string accountKey,
        string accountDisplayLabel)
    {
        var existing = await backend.RequestUploadConfigAsync(accountKey);
        var saved = false;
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
        var successBrush = new SolidColorBrush(dark ? Color.FromArgb(255, 84, 214, 146) : Color.FromArgb(255, 22, 138, 76));
        var warnBrush = new SolidColorBrush(dark ? Color.FromArgb(255, 248, 198, 88) : Color.FromArgb(255, 180, 108, 12));
        var selectedBg = (Brush)Application.Current.Resources["SelectedBrush"];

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

        // Password field with eye-icon reveal toggle
        var passwordVisible = false;
        var pwdPlaceholder = existing.HasPassword
            ? T("已保存密码，留空则不修改", "Password saved — leave blank to keep")
            : T("输入通道密码", "Enter channel password");
        var pwdBox = new PasswordBox
        {
            PlaceholderText = pwdPlaceholder,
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
            PlaceholderText = pwdPlaceholder,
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
        var eyeIcon = new FontIcon { Glyph = "\uE7B3", FontSize = 14, Foreground = mutedBrush };
        var eyeBtn = new Button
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
        ToolTipService.SetToolTip(eyeBtn, T("显示密码", "Show password"));
        eyeBtn.Click += (_, _) =>
        {
            passwordVisible = !passwordVisible;
            syncingPwd = true;
            pwdPlainBox.Text = passwordVisible ? pwdBox.Password : string.Empty;
            syncingPwd = false;
            pwdBox.Visibility = passwordVisible ? Visibility.Collapsed : Visibility.Visible;
            pwdPlainBox.Visibility = passwordVisible ? Visibility.Visible : Visibility.Collapsed;
            eyeIcon.Glyph = passwordVisible ? "\uED1A" : "\uE7B3";
            ToolTipService.SetToolTip(eyeBtn, passwordVisible ? T("隐藏密码", "Hide password") : T("显示密码", "Show password"));
        };
        var pwdInner = new Grid();
        pwdInner.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pwdInner.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pwdInner.Children.Add(pwdBox);
        pwdInner.Children.Add(pwdPlainBox);
        Grid.SetColumn(eyeBtn, 1);
        pwdInner.Children.Add(eyeBtn);
        var pwdFrame = new Border
        {
            CornerRadius = new CornerRadius(9),
            Background = fieldBg,
            BorderBrush = fieldBorder,
            BorderThickness = new Thickness(1),
            Child = pwdInner,
        };
        pwdBox.GotFocus += (_, _) => pwdFrame.BorderBrush = accentBrush;
        pwdBox.LostFocus += (_, _) => pwdFrame.BorderBrush = fieldBorder;
        pwdPlainBox.GotFocus += (_, _) => pwdFrame.BorderBrush = accentBrush;
        pwdPlainBox.LostFocus += (_, _) => pwdFrame.BorderBrush = fieldBorder;
        var pwdField = new StackPanel { Spacing = 5 };
        pwdField.Children.Add(new TextBlock
        {
            Text = T("密码", "Password"),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = textBrush,
        });
        pwdField.Children.Add(pwdFrame);
        string GetPassword() => passwordVisible ? pwdPlainBox.Text : pwdBox.Password;

        // Form fields
        var initialWan = existing.WanUrl == existing.LanUrl ? "" : existing.WanUrl;
        var (lanUrlField, lanUrlBox) = BuildTextField(
            T("局域网 WebDAV 地址（可选，在家优先直连）", "LAN WebDAV URL (optional, preferred on LAN)"),
            "http://192.168.1.10:5244/dav",
            existing.LanUrl);
        var (wanUrlField, wanUrlBox) = BuildTextField(
            T("公网安全 WebDAV 地址（出门自动切换 HTTPS）", "Public HTTPS WebDAV URL (auto-fallback)"),
            "https://dav.example.com",
            initialWan);

        var httpWarnBanner = new TextBlock
        {
            Text = T("提示：公网地址只允许 HTTPS。",
                "Warning: The public address requires HTTPS."),
            Foreground = warnBrush,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        void UpdateHttpWarning()
        {
            var wan = wanUrlBox.Text.Trim();
            httpWarnBanner.Visibility = wan.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        wanUrlBox.TextChanged += (_, _) => UpdateHttpWarning();
        UpdateHttpWarning();

        var initialBasePath = string.IsNullOrWhiteSpace(existing.BasePath) ? "/" : existing.BasePath;
        var (webdavBasePathField, webdavBasePathBox) = BuildTextField(
            T("远程目录", "Remote folder"),
            "/music",
            initialBasePath);

        var (lanHostField, lanHostBox) = BuildTextField(
            T("局域网主机（可选）", "LAN host (optional)"),
            "192.168.1.10",
            existing.LanHost);
        var (sftpHostField, sftpHostBox) = BuildTextField(
            T("公网主机 / 域名", "Public host / domain"),
            "nas.example.com",
            existing.Host);
        var (portField, portBox) = BuildTextField(
            T("端口", "Port"),
            "22",
            existing.Port > 0 ? existing.Port.ToString() : "22");
        var (sftpBasePathField, sftpBasePathBox) = BuildTextField(
            T("远程目录", "Remote folder"),
            "/music",
            initialBasePath);

        var (smbHostField, smbHostBox) = BuildTextField(
            T("主机", "Host"),
            "192.168.1.10",
            existing.Host);
        var (shareField, shareBox) = BuildTextField(
            T("共享名", "Share name"),
            "music",
            existing.Share);
        var (domainField, domainBox) = BuildTextField(
            T("域（可选）", "Domain (optional)"),
            "",
            existing.Domain);
        var (smbBasePathField, smbBasePathBox) = BuildTextField(
            T("远程目录", "Remote folder"),
            "/music",
            initialBasePath);

        var (userField, userBox) = BuildTextField(
            T("用户名", "Username"),
            T("上传账号", "Upload username"),
            existing.User);

        // Channel selector pills
        var currentKind = string.IsNullOrWhiteSpace(existing.Kind) ? "webdav" : existing.Kind.ToLowerInvariant();
        var kinds = new List<(string Id, string Label)>
        {
            ("webdav", T("WebDAV（推荐）", "WebDAV (Recommended)")),
            ("sftp", T("SFTP（备用）", "SFTP (Backup)")),
        };
        if (currentKind == "smb")
        {
            kinds.Add(("smb", T("SMB（旧版）", "SMB (Legacy)")));
        }

        var kindBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var kindButtons = new List<(string Id, Button Btn)>();

        // Build 3 completely independent panels once — toggle Visibility only (zero reparenting)
        var webdavGroup = new StackPanel { Spacing = 12 };
        webdavGroup.Children.Add(lanUrlField);
        webdavGroup.Children.Add(wanUrlField);
        webdavGroup.Children.Add(httpWarnBanner);
        webdavGroup.Children.Add(webdavBasePathField);

        var sftpGroup = new StackPanel { Spacing = 12 };
        sftpGroup.Children.Add(TwoCol(lanHostField, sftpHostField));
        var (pinField, pinBox) = BuildTextField(
            T("首次连接请向管理员核对主机指纹，填入后测试", "Verify the host fingerprint with your administrator, enter it and test"),
            "SHA256:…", "");
        sftpGroup.Children.Add(pinField);
        sftpGroup.Children.Add(TwoCol(portField, sftpBasePathField));

        var smbGroup = new StackPanel { Spacing = 12 };
        smbGroup.Children.Add(TwoCol(smbHostField, shareField));
        smbGroup.Children.Add(TwoCol(domainField, smbBasePathField));

        var dynamicFieldsHost = new StackPanel { Spacing = 12 };
        dynamicFieldsHost.Children.Add(webdavGroup);
        dynamicFieldsHost.Children.Add(sftpGroup);
        dynamicFieldsHost.Children.Add(smbGroup);

        var routeHint = new TextBlock
        {
            FontSize = 12,
            Foreground = mutedBrush,
            TextWrapping = TextWrapping.Wrap,
        };

        string ActiveHost() => currentKind == "smb" ? smbHostBox.Text.Trim() : sftpHostBox.Text.Trim();
        string ActiveBasePath()
        {
            var raw = currentKind switch
            {
                "sftp" => sftpBasePathBox.Text,
                "smb" => smbBasePathBox.Text,
                _ => webdavBasePathBox.Text,
            };
            return string.IsNullOrWhiteSpace(raw) ? "/" : raw.Trim();
        }

        void UpdateChannelVisibility()
        {
            foreach (var (id, btn) in kindButtons)
            {
                var active = id == currentKind;
                btn.Background = active ? selectedBg : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                btn.BorderBrush = active ? accentBrush : fieldBorder;
                btn.Foreground = textBrush;
                btn.FontWeight = FontWeights.Normal;
            }
            webdavGroup.Visibility = currentKind == "webdav" ? Visibility.Visible : Visibility.Collapsed;
            sftpGroup.Visibility = currentKind == "sftp" ? Visibility.Visible : Visibility.Collapsed;
            smbGroup.Visibility = currentKind == "smb" ? Visibility.Visible : Visibility.Collapsed;

            routeHint.Text = currentKind switch
            {
                "sftp" => T("自动选路：同时填写局域网与公网主机时，上传前自动探测局域网（2 秒超时），不可达时自动走公网。",
                    "Auto-routing: probes LAN host first (2s timeout), automatically falls back to public host."),
                "smb" => T("SMB 仅适用于局域网共享目录。", "SMB is intended for local network shares."),
                _ => T("自动选路：在家优先 2 秒探测局域网直连，出门自动切换公网 HTTPS 加密上传。",
                    "Auto-routing: prefers LAN (2s probe) at home, automatically switches to public HTTPS when away."),
            };
            UpdateHttpWarning();
        }

        foreach (var (id, label) in kinds)
        {
            var captured = id;
            var btn = new Button
            {
                Content = label,
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(14, 6, 14, 6),
                FontSize = 12.5,
                BorderThickness = new Thickness(1),
                BorderBrush = fieldBorder,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Foreground = textBrush,
            };
            btn.Click += (_, _) =>
            {
                if (currentKind == captured) return;
                currentKind = captured;
                UpdateChannelVisibility();
            };
            kindButtons.Add((captured, btn));
            kindBar.Children.Add(btn);
        }
        UpdateChannelVisibility();

        var feedbackBanner = new TextBlock
        {
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };

        void ShowFeedback(string message, Brush brush)
        {
            feedbackBanner.Text = message;
            feedbackBanner.Foreground = brush;
            feedbackBanner.Visibility = Visibility.Visible;
        }

        // Header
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
            Text = T("配置上传通道", "Configure upload channel"),
            FontSize = 19,
            FontWeight = FontWeights.SemiBold,
            Foreground = textBrush,
        });
        headerText.Children.Add(new TextBlock
        {
            Text = T("目标账号：", "Target account: ") + accountDisplayLabel,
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

        // Form
        var form = new StackPanel { Spacing = 12 };
        form.Children.Add(kindBar);
        form.Children.Add(dynamicFieldsHost);
        form.Children.Add(TwoCol(userField, pwdField));
        form.Children.Add(routeHint);
        form.Children.Add(feedbackBanner);

        // Footer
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

        var testBtn = new Button
        {
            Content = T("测试连接", "Test connection"),
            MinWidth = 88,
            Height = 36,
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = fieldBorder,
            BorderThickness = new Thickness(1),
            Foreground = textBrush,
            FontSize = 13,
        };
        var cancelBtn = new Button
        {
            Content = T("取消", "Cancel"),
            MinWidth = 76,
            Height = 36,
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderBrush = fieldBorder,
            BorderThickness = new Thickness(1),
            Foreground = textBrush,
            FontSize = 13,
        };
        cancelBtn.Click += (_, _) => dialog?.Hide();

        var saveBtn = new Button
        {
            Content = T("保存", "Save"),
            MinWidth = 88,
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
            testBtn.IsEnabled = !value;
            saveBtn.IsEnabled = !value;
            cancelBtn.IsEnabled = !value;
            closeBtn.IsEnabled = !value;
            statusRing.IsActive = value;
            statusRing.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            statusText.Text = message;
            statusText.Visibility = value && !string.IsNullOrEmpty(message) ? Visibility.Visible : Visibility.Collapsed;
        }

        bool ValidateInputs(out int parsedPort)
        {
            parsedPort = 22;
            var cleanUser = userBox.Text.Trim();
            if (currentKind == "webdav")
            {
                if (string.IsNullOrWhiteSpace(lanUrlBox.Text) && string.IsNullOrWhiteSpace(wanUrlBox.Text))
                {
                    ShowFeedback(T("请至少填写一个局域网或公网 WebDAV 地址。", "Enter at least one LAN or public WebDAV URL."), dangerBrush);
                    return false;
                }
                if (string.IsNullOrWhiteSpace(cleanUser))
                {
                    ShowFeedback(T("请填写 WebDAV 用户名。", "Enter the WebDAV username."), dangerBrush);
                    return false;
                }
            }
            else if (currentKind == "sftp")
            {
                if (string.IsNullOrWhiteSpace(lanHostBox.Text) && string.IsNullOrWhiteSpace(sftpHostBox.Text))
                {
                    ShowFeedback(T("请至少填写一个局域网或公网 SFTP 主机。", "Enter at least one LAN or public SFTP host."), dangerBrush);
                    return false;
                }
                if (string.IsNullOrWhiteSpace(cleanUser))
                {
                    ShowFeedback(T("请填写 SFTP 用户名。", "Enter the SFTP username."), dangerBrush);
                    return false;
                }
                if (!int.TryParse(portBox.Text.Trim(), out parsedPort) || parsedPort <= 0 || parsedPort > 65535)
                {
                    parsedPort = 22;
                }
            }
            else
            {
                if (string.IsNullOrWhiteSpace(smbHostBox.Text) || string.IsNullOrWhiteSpace(shareBox.Text))
                {
                    ShowFeedback(T("请填写 SMB 主机与共享名。", "Enter the SMB host and share name."), dangerBrush);
                    return false;
                }
            }
            return true;
        }

        testBtn.Click += async (_, _) =>
        {
            if (busy) return;
            feedbackBanner.Visibility = Visibility.Collapsed;
            if (!ValidateInputs(out var parsedPort)) return;
            SetBusy(true, T("正在测试连接…", "Testing connection…"));
            try
            {
                var res = await backend.TestUploadConfigAsync(
                    accountKey,
                    currentKind,
                    lanUrlBox.Text.Trim(),
                    wanUrlBox.Text.Trim(),
                    lanHostBox.Text.Trim(),
                    ActiveHost(),
                    parsedPort,
                    shareBox.Text.Trim(),
                    domainBox.Text.Trim(),
                    userBox.Text.Trim(),
                    ActiveBasePath(),
                    GetPassword(), fingerprint: pinBox.Text.Trim());
                SetBusy(false);
                if (res.Ok)
                {
                    var routeText = res.RouteLabel == "LAN"
                        ? T("局域网", "LAN")
                        : (res.RouteLabel == "WAN" ? T("公网", "Public") : res.RouteLabel);
                    var msg = T("连接成功", "Connection succeeded") +
                        (string.IsNullOrWhiteSpace(routeText) ? "" : $" · {routeText}") +
                        (string.IsNullOrWhiteSpace(res.Endpoint) ? "" : $" ({res.Endpoint})");
                    if (!string.IsNullOrWhiteSpace(res.Warning)) msg += "\n" + res.Warning;
                    ShowFeedback(msg, string.IsNullOrWhiteSpace(res.Warning) ? successBrush : warnBrush);
                }
                else
                {
                    ShowFeedback(T("连接失败：", "Connection failed: ") + res.Error, dangerBrush);
                }
            }
            catch (Exception ex)
            {
                SetBusy(false);
                ShowFeedback(T("连接失败：", "Connection failed: ") + ex.Message, dangerBrush);
            }
        };

        saveBtn.Click += async (_, _) =>
        {
            if (busy) return;
            feedbackBanner.Visibility = Visibility.Collapsed;
            if (!ValidateInputs(out var parsedPort)) return;
            SetBusy(true, T("正在保存…", "Saving…"));
            try
            {
                await backend.SaveUploadConfigAsync(
                    accountKey,
                    currentKind,
                    wanUrlBox.Text.Trim(),
                    lanUrlBox.Text.Trim(),
                    wanUrlBox.Text.Trim(),
                    lanHostBox.Text.Trim(),
                    ActiveHost(),
                    parsedPort,
                    shareBox.Text.Trim(),
                    domainBox.Text.Trim(),
                    userBox.Text.Trim(),
                    ActiveBasePath(),
                    GetPassword(),
                    fingerprint: pinBox.Text.Trim());
                saved = true;
                dialog?.Hide();
            }
            catch (Exception ex)
            {
                SetBusy(false);
                ShowFeedback(T("保存失败：", "Save failed: ") + ex.Message, dangerBrush);
            }
        };

        var buttonsPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        buttonsPanel.Children.Add(testBtn);
        buttonsPanel.Children.Add(cancelBtn);
        buttonsPanel.Children.Add(saveBtn);

        var footerGrid = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footerGrid.Children.Add(statusPanel);
        Grid.SetColumn(buttonsPanel, 1);
        footerGrid.Children.Add(buttonsPanel);

        var footerWrap = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        footerWrap.Children.Add(new Border { Height = 1, Background = hairlineBrush });
        footerWrap.Children.Add(footerGrid);

        var rootPanel = new StackPanel { Spacing = 14, Width = 500 };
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
        await ThemedDialogs.ShowSafeAsync(dialog, host.XamlRoot, applyTheme: false, context: "UploadChannelDialog");
        return saved;
    }
}
