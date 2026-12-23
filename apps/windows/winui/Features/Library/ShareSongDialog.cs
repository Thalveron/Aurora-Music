using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Library;

/// <summary>
/// Unified single-track server share dialog (Subsonic/Navidrome createShare) with expiry
/// selection, automatic LAN-to-public URL rewrite, optional persistence, and clipboard copy.
/// </summary>
public static class ShareSongDialog
{
    public static bool IsPrivateOrLocalUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return true;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return true;
        var host = (uri.Host ?? "").Trim().Trim('[', ']').ToLowerInvariant();
        if (string.IsNullOrEmpty(host)) return true;
        if (host is "localhost" or "::1") return true;
        if (host.EndsWith(".local", StringComparison.Ordinal)
            || host.EndsWith(".lan", StringComparison.Ordinal)
            || host.EndsWith(".home", StringComparison.Ordinal)
            || !host.Contains('.'))
        {
            return true;
        }
        var parts = host.Split('.');
        if (parts.Length == 4
            && int.TryParse(parts[0], out var a)
            && int.TryParse(parts[1], out var b)
            && int.TryParse(parts[2], out _)
            && int.TryParse(parts[3], out _))
        {
            return a == 127 || a == 10 || (a == 192 && b == 168) || (a == 172 && b is >= 16 and <= 31) || (a == 169 && b == 254);
        }
        return false;
    }

    public static Task ShowAsync(
        BackendClient backend,
        TrackDto track,
        IReadOnlyList<AccountInfo> accounts,
        XamlRoot xamlRoot) =>
        ShowAsync(backend, track.Key, track.Title, track.Artist, track.Source, accounts, xamlRoot);

    public static async Task ShowAsync(
        BackendClient backend,
        string trackKey,
        string title,
        string artist,
        string sourceAccountKey,
        IReadOnlyList<AccountInfo> accounts,
        XamlRoot xamlRoot)
    {
        var dark = ThemedDialogs.IsAppDark;
        var primaryBrush = ThemedDialogs.PrimaryTextBrush(dark);
        var secondaryBrush = ThemedDialogs.SecondaryTextBrush(dark);
        var account = accounts.FirstOrDefault(a => string.Equals(a.Key, sourceAccountKey, StringComparison.Ordinal));
        var hasSavedPublic = !string.IsNullOrWhiteSpace(account?.PublicAddress);
        var isLanOnly = account is not null && !hasSavedPublic && IsPrivateOrLocalUrl(account.Address);

        var panel = new StackPanel { Spacing = 12, MinWidth = 380 };

        // Track summary
        var trackSummary = new StackPanel { Spacing = 2 };
        trackSummary.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(title) ? LocalizationService.Get("Unknown track") : title,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = primaryBrush,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        });
        if (!string.IsNullOrWhiteSpace(artist))
        {
            trackSummary.Children.Add(new TextBlock
            {
                Text = artist,
                FontSize = 12,
                Foreground = secondaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            });
        }
        panel.Children.Add(trackSummary);

        // Expiry selector
        var expiryPanel = new StackPanel { Spacing = 6 };
        expiryPanel.Children.Add(new TextBlock
        {
            Text = LocalizationService.Get("Share link expiry"),
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = primaryBrush,
        });
        var expiryCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(8),
            RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light,
        };
        expiryCombo.Items.Add(new ComboBoxItem { Content = LocalizationService.Get("Share expiry 24h"), Tag = "24h" });
        expiryCombo.Items.Add(new ComboBoxItem { Content = LocalizationService.Get("Share expiry 7d"), Tag = "7d" });
        expiryCombo.Items.Add(new ComboBoxItem { Content = LocalizationService.Get("Share expiry 30d"), Tag = "30d" });
        expiryCombo.Items.Add(new ComboBoxItem { Content = LocalizationService.Get("Share expiry permanent"), Tag = "forever" });
        expiryCombo.SelectedIndex = 1; // Default: 7 days
        expiryPanel.Children.Add(expiryCombo);
        panel.Children.Add(expiryPanel);

        // Public URL section
        TextBox? publicUrlBox = null;
        CheckBox? rememberCheck = null;
        var validationError = new TextBlock
        {
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 224, 72, 72)),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };

        if (isLanOnly)
        {
            var warningBorder = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8),
                Background = dark
                    ? new SolidColorBrush(Color.FromArgb(36, 245, 166, 35))
                    : new SolidColorBrush(Color.FromArgb(28, 217, 119, 6)),
                BorderBrush = dark
                    ? new SolidColorBrush(Color.FromArgb(90, 245, 166, 35))
                    : new SolidColorBrush(Color.FromArgb(72, 217, 119, 6)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = LocalizationService.Get("Share LAN warning"),
                    FontSize = 12,
                    Foreground = primaryBrush,
                    TextWrapping = TextWrapping.Wrap,
                },
            };
            panel.Children.Add(warningBorder);

            var urlPanel = new StackPanel { Spacing = 6 };
            urlPanel.Children.Add(new TextBlock
            {
                Text = LocalizationService.Get("Public access URL (for sharing)"),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = primaryBrush,
            });
            publicUrlBox = new TextBox
            {
                PlaceholderText = "https://music.example.com:8443",
                CornerRadius = new CornerRadius(8),
                RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light,
            };
            urlPanel.Children.Add(publicUrlBox);

            rememberCheck = new CheckBox
            {
                Content = LocalizationService.Get("Remember as server public share URL"),
                IsChecked = false,
                RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light,
            };
            urlPanel.Children.Add(rememberCheck);
            panel.Children.Add(urlPanel);
        }
        else if (hasSavedPublic && account is not null)
        {
            panel.Children.Add(new TextBlock
            {
                Text = string.Format(LocalizationService.Get("Share using public URL"), account.PublicAddress),
                FontSize = 11.5,
                Foreground = secondaryBrush,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        panel.Children.Add(validationError);

        var optionsDialog = new ContentDialog
        {
            Title = LocalizationService.Get("Share song"),
            Content = panel,
            PrimaryButtonText = LocalizationService.Get("Create share link"),
            CloseButtonText = LocalizationService.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };

        string enteredPublicUrl = "";
        bool rememberPublicUrl = false;
        optionsDialog.PrimaryButtonClick += (_, args) =>
        {
            if (publicUrlBox is not null)
            {
                var raw = publicUrlBox.Text.Trim();
                if (!string.IsNullOrEmpty(raw))
                {
                    if (raw.Any(char.IsControl)
                        || !Uri.TryCreate(raw, UriKind.Absolute, out var uri)
                        || uri.Scheme != Uri.UriSchemeHttps
                        || string.IsNullOrWhiteSpace(uri.Host)
                        || !string.IsNullOrEmpty(uri.UserInfo)
                        || !string.IsNullOrEmpty(uri.Query)
                        || !string.IsNullOrEmpty(uri.Fragment)
                        || IsPrivateOrLocalUrl(raw))
                    {
                        validationError.Text = LocalizationService.IsChinese
                            ? "公网分享地址必须为有效的公网 HTTPS 地址（不含账号信息、查询参数或控制字符）。"
                            : "Public share URL must be a valid public HTTPS URL without credentials, query parameters, or control characters.";
                        validationError.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }
                    enteredPublicUrl = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
                    rememberPublicUrl = rememberCheck?.IsChecked == true;
                }
            }
            validationError.Visibility = Visibility.Collapsed;
        };

        var dialogResult = await ThemedDialogs.ShowSafeAsync(
            optionsDialog, xamlRoot, context: "ShareSongDialog.Options");
        if (dialogResult != ContentDialogResult.Primary) return;

        var tag = (expiryCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "7d";
        long? expiresMs = tag switch
        {
            "24h" => DateTimeOffset.UtcNow.AddHours(24).ToUnixTimeMilliseconds(),
            "7d" => DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeMilliseconds(),
            "30d" => DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeMilliseconds(),
            _ => null,
        };

        string finalUrl;
        try
        {
            var created = await backend.CreateShareAsync(
                trackKey,
                expiresMs: expiresMs,
                shareBaseUrl: enteredPublicUrl,
                savePublicAddress: rememberPublicUrl);
            finalUrl = created.Url;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("ShareSongDialog.CreateShare", $"Create share failed: {ex.Message}");
            var errDialog = new ContentDialog
            {
                Title = LocalizationService.Get("Share failed"),
                Content = new TextBlock
                {
                    Text = ex.Message,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = primaryBrush,
                },
                CloseButtonText = LocalizationService.Get("Close"),
            };
            await ThemedDialogs.ShowSafeAsync(errDialog, xamlRoot, context: "ShareSongDialog.Error");
            return;
        }

        CopyToClipboard(finalUrl);

        var resultPanel = new StackPanel { Spacing = 10, MinWidth = 380 };
        resultPanel.Children.Add(new TextBlock
        {
            Text = LocalizationService.Get("Share link copied"),
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 34, 197, 94)),
            FontWeight = FontWeights.SemiBold,
        });
        var linkBox = new TextBox
        {
            Text = finalUrl,
            IsReadOnly = true,
            CornerRadius = new CornerRadius(8),
            RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light,
        };
        resultPanel.Children.Add(linkBox);

        var resultDialog = new ContentDialog
        {
            Title = LocalizationService.Get("Share link created"),
            Content = resultPanel,
            PrimaryButtonText = LocalizationService.Get("Open in browser"),
            SecondaryButtonText = LocalizationService.Get("Copy link"),
            CloseButtonText = LocalizationService.Get("Close"),
            DefaultButton = ContentDialogButton.Close,
        };
        var action = await ThemedDialogs.ShowSafeAsync(
            resultDialog, xamlRoot, context: "ShareSongDialog.Result");
        if (action == ContentDialogResult.Primary)
        {
            if (TryValidateLaunchShareUri(finalUrl, out var launchUri))
            {
                try { await Launcher.LaunchUriAsync(launchUri); }
                catch (Exception ex) { AppLogger.Warn("ShareSongDialog.OpenBrowser", $"Open URL failed: {ex.Message}"); }
            }
            else
            {
                AppLogger.Warn("ShareSongDialog.OpenBrowser", "Blocked unsafe share URL before browser launch");
                var blockedDialog = new ContentDialog
                {
                    Title = LocalizationService.Get("Share failed"),
                    Content = new TextBlock
                    {
                        Text = LocalizationService.IsChinese
                            ? "已阻止打开不安全的分享链接（仅允许不含凭据或控制字符的有效链接，公网地址须使用 HTTPS）。"
                            : "Blocked opening an unsafe share URL (only valid credential-free links are allowed; public links must use HTTPS).",
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = primaryBrush,
                    },
                    CloseButtonText = LocalizationService.Get("Close"),
                };
                await ThemedDialogs.ShowSafeAsync(blockedDialog, xamlRoot, context: "ShareSongDialog.BlockedUrl");
            }
        }
        else if (action == ContentDialogResult.Secondary)
        {
            CopyToClipboard(finalUrl);
        }
    }

    private static readonly HashSet<string> SensitiveQueryKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "u", "p", "t", "s", "password", "pass", "token", "salt",
        "api_key", "apikey", "access_token", "x-plex-token", "x-emby-token",
    };

    private static bool TryValidateLaunchShareUri(string? rawUrl, out Uri validUri)
    {
        validUri = null!;
        if (string.IsNullOrWhiteSpace(rawUrl)) return false;
        var trimmed = rawUrl.Trim();
        if (trimmed.Any(char.IsControl)) return false;
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return false;
        if (string.IsNullOrWhiteSpace(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo)) return false;
        var isHttps = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        var isHttp = string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);
        if (!isHttps && !(isHttp && IsPrivateOrLocalUrl(trimmed))) return false;
        if (!string.IsNullOrEmpty(uri.Query))
        {
            var query = uri.Query.TrimStart('?');
            foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                var key = eq >= 0 ? part[..eq] : part;
                if (SensitiveQueryKeys.Contains(key)) return false;
            }
        }
        validUri = uri;
        return true;
    }

    private static void CopyToClipboard(string text)
    {
        try
        {
            var pkg = new DataPackage();
            pkg.SetText(text);
            Clipboard.SetContent(pkg);
            Clipboard.Flush();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("ShareSongDialog.CopyToClipboard", $"Clipboard copy failed: {ex.Message}");
        }
    }
}
