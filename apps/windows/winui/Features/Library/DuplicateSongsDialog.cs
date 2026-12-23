using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Library;

/// <summary>
/// Wide, theme-aware read-only dialog for inspecting duplicate songs in Local Music or
/// Music Server -> Songs, with Strict / Same-Title / Cross-Account mode switching, full
/// non-truncated wrapped display, quality badges, click-to-audition playback, open-location /
/// server-ID inspection, and report copy.
/// </summary>
public static class DuplicateSongsDialog
{
    private const int HResultAccessDenied = unchecked((int)0x80070005);
    private const int MaxRenderedGroups = 200;

    private static string T(string zh, string en)
    {
        var translated = LocalizationService.Get(en);
        if (!string.Equals(translated, en, StringComparison.Ordinal)) return translated;
        return LocalizationService.IsChinese ? zh : en;
    }

    private static string TF(string zhFmt, string enKey, params object[] args)
    {
        var template = LocalizationService.Get(enKey);
        if (string.Equals(template, enKey, StringComparison.Ordinal) && LocalizationService.IsChinese)
        {
            template = zhFmt;
        }
        try { return string.Format(template, args); }
        catch { return template; }
    }

    public static async Task ShowAsync(
        XamlRoot xamlRoot,
        string scopeLabel,
        Func<Task<IReadOnlyList<TrackDto>>> loadTracksAsync,
        Func<TrackDto, Task> onAuditionAsync)
    {
        var dark = ThemedDialogs.IsAppDark;
        var primaryBrush = ThemedDialogs.PrimaryTextBrush(dark);
        var secondaryBrush = ThemedDialogs.SecondaryTextBrush(dark);
        var cardBg = dark
            ? new SolidColorBrush(Color.FromArgb(255, 36, 41, 52))
            : new SolidColorBrush(Color.FromArgb(255, 255, 255, 255));
        var cardBorder = dark
            ? new SolidColorBrush(Color.FromArgb(42, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(30, 16, 37, 72));
        var dividerBrush = dark
            ? new SolidColorBrush(Color.FromArgb(28, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(22, 16, 37, 72));
        var rowHoverBg = dark
            ? new SolidColorBrush(Color.FromArgb(24, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(14, 16, 37, 72));
        var playingBg = dark
            ? new SolidColorBrush(Color.FromArgb(36, 56, 189, 248))
            : new SolidColorBrush(Color.FromArgb(24, 14, 116, 144));
        var highDupFg = new SolidColorBrush(dark
            ? Color.FromArgb(255, 251, 146, 60)
            : Color.FromArgb(255, 194, 65, 12));
        var highDupBg = new SolidColorBrush(dark
            ? Color.FromArgb(34, 251, 146, 60)
            : Color.FromArgb(26, 234, 88, 12));
        var highDupBorder = new SolidColorBrush(dark
            ? Color.FromArgb(95, 251, 146, 60)
            : Color.FromArgb(80, 234, 88, 12));
        var accountFg = new SolidColorBrush(dark
            ? Color.FromArgb(255, 125, 211, 252)
            : Color.FromArgb(255, 3, 105, 161));
        var accountBg = new SolidColorBrush(dark
            ? Color.FromArgb(32, 56, 189, 248)
            : Color.FromArgb(22, 2, 132, 199));
        var accountBorder = new SolidColorBrush(dark
            ? Color.FromArgb(90, 56, 189, 248)
            : Color.FromArgb(72, 2, 132, 199));
        var pillInactiveBg = dark
            ? new SolidColorBrush(Color.FromArgb(255, 44, 50, 62))
            : new SolidColorBrush(Color.FromArgb(255, 234, 239, 247));
        var accentBrush = Application.Current.Resources.TryGetValue("AccentBrush", out var ab) && ab is Brush b
            ? b
            : new SolidColorBrush(Color.FromArgb(255, 14, 165, 233));
        var monoFont = new FontFamily("Consolas");

        var dialogWidth = Math.Clamp(xamlRoot.Size.Width - 64, 660, 920);
        var scrollMaxHeight = Math.Clamp(xamlRoot.Size.Height - 260, 320, 560);

        IReadOnlyList<TrackDto> allTracks = Array.Empty<TrackDto>();
        var currentMode = DuplicateMatchMode.Strict;
        DuplicateDetectionResult? currentResult = null;
        string activeAuditionKey = "";
        var rowBorders = new List<(string Key, Border Row, FontIcon PlayGlyph)>();

        var rootPanel = new StackPanel
        {
            Spacing = 12,
            Width = dialogWidth,
        };

        // Top bar: summary stats on left, 3-mode switcher on right
        var headerGrid = new Grid { ColumnSpacing = 14 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var statsStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        var summaryText = new TextBlock
        {
            Text = T("正在扫描重复歌曲…", "Scanning for duplicate songs…"),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = primaryBrush,
            TextWrapping = TextWrapping.Wrap,
        };
        var modeHintText = new TextBlock
        {
            Text = T("规范化歌名与歌手一致且时长差 ≤ 2 秒；逐项核对完整歌名、歌手、文件大小与格式", "Same normalized title & artist, duration diff ≤ 2s; compares full title, artist, size & format"),
            FontSize = 12,
            Foreground = secondaryBrush,
            TextWrapping = TextWrapping.Wrap,
        };
        statsStack.Children.Add(summaryText);
        statsStack.Children.Add(modeHintText);
        Grid.SetColumn(statsStack, 0);
        headerGrid.Children.Add(statsStack);

        var modeSwitchHost = new Border
        {
            Background = pillInactiveBg,
            BorderBrush = cardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(3),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var modeSwitchPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
        };
        var strictBtn = new Button
        {
            Content = T("严格重复", "Strict duplicates"),
            FontSize = 12,
            Padding = new Thickness(10, 5, 10, 5),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
        };
        var sameTitleBtn = new Button
        {
            Content = T("同名歌曲", "Same title"),
            FontSize = 12,
            Padding = new Thickness(10, 5, 10, 5),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
        };
        var crossAccountBtn = new Button
        {
            Content = T("跨账号", "Cross-account"),
            FontSize = 12,
            Padding = new Thickness(10, 5, 10, 5),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
        };
        ThemedDialogs.SetToolTip(crossAccountBtn, T("扫描同一服务器下不同账号间的重复歌曲", "Scan duplicate songs across different accounts on the same server"));
        modeSwitchPanel.Children.Add(strictBtn);
        modeSwitchPanel.Children.Add(sameTitleBtn);
        modeSwitchPanel.Children.Add(crossAccountBtn);
        modeSwitchHost.Child = modeSwitchPanel;
        Grid.SetColumn(modeSwitchHost, 1);
        headerGrid.Children.Add(modeSwitchHost);
        rootPanel.Children.Add(headerGrid);

        // Inline status banner (clipboard copy / audition feedback)
        var statusText = new TextBlock
        {
            FontSize = 12,
            Foreground = secondaryBrush,
            Visibility = Visibility.Collapsed,
            TextWrapping = TextWrapping.Wrap,
        };
        rootPanel.Children.Add(statusText);

        // Loading indicator
        var loadingPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 36, 0, 36),
        };
        var ring = new ProgressRing { IsActive = true, Width = 22, Height = 22 };
        loadingPanel.Children.Add(ring);
        loadingPanel.Children.Add(new TextBlock
        {
            Text = T("正在扫描曲库重复项…", "Scanning library for duplicates…"),
            FontSize = 13,
            Foreground = secondaryBrush,
            VerticalAlignment = VerticalAlignment.Center,
        });
        rootPanel.Children.Add(loadingPanel);

        // Empty state
        var emptyText = new TextBlock
        {
            Text = T("未发现重复歌曲", "No duplicate songs found"),
            FontSize = 13,
            Foreground = secondaryBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(24, 36, 24, 36),
            Visibility = Visibility.Collapsed,
        };
        rootPanel.Children.Add(emptyText);

        // Results container
        var listStack = new StackPanel { Spacing = 10, Padding = new Thickness(0, 0, 8, 0) };
        var scrollViewer = new ScrollViewer
        {
            Content = listStack,
            MaxHeight = scrollMaxHeight,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Visibility = Visibility.Collapsed,
        };
        rootPanel.Children.Add(scrollViewer);

        void UpdateModeButtonStyles()
        {
            var transparent = new SolidColorBrush(Colors.Transparent);
            var white = new SolidColorBrush(Colors.White);

            strictBtn.Background = currentMode == DuplicateMatchMode.Strict ? accentBrush : transparent;
            strictBtn.Foreground = currentMode == DuplicateMatchMode.Strict ? white : primaryBrush;

            sameTitleBtn.Background = currentMode == DuplicateMatchMode.SameTitle ? accentBrush : transparent;
            sameTitleBtn.Foreground = currentMode == DuplicateMatchMode.SameTitle ? white : primaryBrush;

            crossAccountBtn.Background = currentMode == DuplicateMatchMode.CrossAccount ? accentBrush : transparent;
            crossAccountBtn.Foreground = currentMode == DuplicateMatchMode.CrossAccount ? white : primaryBrush;

            modeHintText.Text = currentMode switch
            {
                DuplicateMatchMode.Strict => T(
                    "规范化歌名与歌手一致且时长差 ≤ 2 秒；逐项核对完整歌名、歌手、文件大小与格式",
                    "Same normalized title & artist, duration diff ≤ 2s; compares full title, artist, size & format"),
                DuplicateMatchMode.SameTitle => T(
                    "规范化歌名一致即列出，便于排查标错歌手或版本差异",
                    "Matches normalized title to spot mislabeled artists or extra versions"),
                DuplicateMatchMode.CrossAccount => T(
                    "按同一服务器地址（去 #账号 规范化）匹配不同账号下重复的歌曲",
                    "Matches duplicate songs across different accounts on the same normalized server address"),
                _ => "",
            };
        }

        void UpdateAuditionHighlights()
        {
            foreach (var (key, row, glyph) in rowBorders)
            {
                var isPlaying = !string.IsNullOrEmpty(activeAuditionKey) &&
                                string.Equals(key, activeAuditionKey, StringComparison.Ordinal);
                row.Background = isPlaying ? playingBg : new SolidColorBrush(Colors.Transparent);
                glyph.Glyph = isPlaying ? "\uE767" : "\uE768";
                glyph.Foreground = isPlaying ? accentBrush : secondaryBrush;
            }
        }

        void RenderResults()
        {
            UpdateModeButtonStyles();
            listStack.Children.Clear();
            rowBorders.Clear();

            var result = DuplicateSongDetector.Detect(allTracks, currentMode);
            currentResult = result;

            if (result.GroupCount == 0)
            {
                summaryText.Text = TF("已扫描 {0} 首歌曲，未发现重复", "Scanned {0} songs, no duplicates found", result.TotalScanned);
                if (currentMode == DuplicateMatchMode.CrossAccount)
                {
                    emptyText.Text = DuplicateSongDetector.HasMultipleAccountsOnSameServer(allTracks)
                        ? T("同一服务器下的不同账号间未发现重复歌曲。", "No duplicate songs found across accounts on the same server.")
                        : T("当前仅检测到单个账号（或本地曲库）；连接同一服务器的 2 个及以上账号后即可进行跨账号查重。", "Only one server account (or local library) detected. Connect 2 or more accounts on the same server to scan cross-account duplicates.");
                }
                else if (currentMode == DuplicateMatchMode.Strict)
                {
                    emptyText.Text = T("未发现符合严格规则的重复歌曲，可切换「同名歌曲」进一步排查。", "No strict duplicates found. Switch to \"Same title\" to check suspected duplicates.");
                }
                else
                {
                    emptyText.Text = T("当前曲库未发现同名歌曲。", "No same-title songs found in this library.");
                }
                emptyText.Visibility = Visibility.Visible;
                scrollViewer.Visibility = Visibility.Collapsed;
                return;
            }

            summaryText.Text = TF(
                "共发现 {0} 组重复，涉及 {1} 首歌曲",
                "Found {0} duplicate groups involving {1} songs",
                result.GroupCount,
                result.TotalDuplicateSongs);
            emptyText.Visibility = Visibility.Collapsed;
            scrollViewer.Visibility = Visibility.Visible;

            var renderCount = Math.Min(result.Groups.Count, MaxRenderedGroups);
            for (var gIdx = 0; gIdx < renderCount; gIdx++)
            {
                var group = result.Groups[gIdx];
                var card = new Border
                {
                    Background = cardBg,
                    BorderBrush = cardBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(14, 11, 14, 9),
                };
                var cardStack = new StackPanel { Spacing = 8 };

                // Group header (full wrapped title & artist, zero truncation)
                var groupHeader = new Grid { ColumnSpacing = 10 };
                groupHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                groupHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var titleStack = new StackPanel { Spacing = 2 };
                titleStack.Children.Add(new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(group.DisplayTitle) ? LocalizationService.Get("Unknown track") : group.DisplayTitle,
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = primaryBrush,
                    TextWrapping = TextWrapping.Wrap,
                });
                if (!string.IsNullOrWhiteSpace(group.DisplayArtist))
                {
                    titleStack.Children.Add(new TextBlock
                    {
                        Text = group.DisplayArtist,
                        FontSize = 12,
                        Foreground = secondaryBrush,
                        TextWrapping = TextWrapping.Wrap,
                    });
                }
                Grid.SetColumn(titleStack, 0);
                groupHeader.Children.Add(titleStack);

                var groupRightBadges = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    VerticalAlignment = VerticalAlignment.Top,
                };
                if (currentMode == DuplicateMatchMode.CrossAccount)
                {
                    var groupAccounts = group.Items
                        .Select(it => DuplicateSongDetector.ExtractAccountName(it.Track.Source))
                        .Where(a => a.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    foreach (var acc in groupAccounts)
                    {
                        groupRightBadges.Children.Add(CreatePill($"#{acc}", accountFg, accountBg, accountBorder));
                    }
                }
                if (group.HasHighDuplicate)
                {
                    groupRightBadges.Children.Add(CreatePill(
                        T("高度重复", "High duplicate"),
                        highDupFg, highDupBg, highDupBorder));
                }
                groupRightBadges.Children.Add(new TextBlock
                {
                    Text = TF("{0} 首", "{0} songs", group.Items.Count),
                    FontSize = 11.5,
                    Foreground = secondaryBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                Grid.SetColumn(groupRightBadges, 1);
                groupHeader.Children.Add(groupRightBadges);
                cardStack.Children.Add(groupHeader);

                // Track rows
                for (var i = 0; i < group.Items.Count; i++)
                {
                    if (i > 0)
                    {
                        cardStack.Children.Add(new Border
                        {
                            Height = 1,
                            Background = dividerBrush,
                            Margin = new Thickness(0, 1, 0, 1),
                        });
                    }

                    var item = group.Items[i];
                    var track = item.Track;
                    var rowBorder = new Border
                    {
                        CornerRadius = new CornerRadius(7),
                        Padding = new Thickness(9, 8, 9, 8),
                        Background = new SolidColorBrush(Colors.Transparent),
                    };

                    var rowGrid = new Grid { ColumnSpacing = 12 };
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    // Audition play icon
                    var playGlyph = new FontIcon
                    {
                        Glyph = "\uE768",
                        FontSize = 12,
                        Foreground = secondaryBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    var playBadge = new Border
                    {
                        Width = 26,
                        Height = 26,
                        CornerRadius = new CornerRadius(13),
                        Background = pillInactiveBg,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, 2, 0, 0),
                        Child = playGlyph,
                    };
                    ThemedDialogs.SetToolTip(playBadge, T("点击试听对比", "Click to audition"));
                    Grid.SetColumn(playBadge, 0);
                    rowGrid.Children.Add(playBadge);

                    // Middle: full title + artist, quality/format/size/bitrate/album/duration, full wrapped path & account/ID
                    var infoStack = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };

                    // Line 1: badges (Quality, High duplicate, Account) + full title & artist
                    var badgeAndTitleGrid = new Grid { ColumnSpacing = 8 };
                    badgeAndTitleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    badgeAndTitleGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    var badgesPanel = new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 6,
                        VerticalAlignment = VerticalAlignment.Top,
                    };
                    var qualityInfo = TrackFormatters.FormatQualityBadge(track, compact: true);
                    if (!string.IsNullOrWhiteSpace(qualityInfo.Text))
                    {
                        var qText = new TextBlock
                        {
                            Text = qualityInfo.Text,
                            FontSize = 11,
                            FontWeight = FontWeights.SemiBold,
                        };
                        var qBorder = new Border
                        {
                            CornerRadius = new CornerRadius(4),
                            Padding = new Thickness(6, 1, 6, 1),
                            VerticalAlignment = VerticalAlignment.Center,
                            Child = qText,
                        };
                        TrackFormatters.ApplyQualityBadgeStyle(qBorder, qText, qualityInfo.Style, dark);
                        if (!string.IsNullOrWhiteSpace(qualityInfo.Tooltip))
                        {
                            ThemedDialogs.SetToolTip(qBorder, qualityInfo.Tooltip);
                        }
                        badgesPanel.Children.Add(qBorder);
                    }

                    var accountName = DuplicateSongDetector.ExtractAccountName(track.Source);
                    if (track.IsServer && accountName.Length > 0)
                    {
                        badgesPanel.Children.Add(CreatePill($"#{accountName}", accountFg, accountBg, accountBorder));
                    }

                    if (item.IsHighDuplicate)
                    {
                        badgesPanel.Children.Add(CreatePill(
                            T("高度重复", "High duplicate"),
                            highDupFg, highDupBg, highDupBorder));
                    }

                    Grid.SetColumn(badgesPanel, 0);
                    badgeAndTitleGrid.Children.Add(badgesPanel);

                    var fullTitle = string.IsNullOrWhiteSpace(track.Title) ? LocalizationService.Get("Unknown track") : track.Title.Trim();
                    var fullArtist = TrackFormatters.CleanMeta(track.Artist);
                    var titleArtistLine = fullArtist.Length > 0 ? $"{fullTitle} — {fullArtist}" : fullTitle;
                    var titleArtistBlock = new TextBlock
                    {
                        Text = titleArtistLine,
                        FontSize = 12.5,
                        FontWeight = FontWeights.Medium,
                        Foreground = primaryBrush,
                        TextWrapping = TextWrapping.Wrap,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    Grid.SetColumn(titleArtistBlock, 1);
                    badgeAndTitleGrid.Children.Add(titleArtistBlock);
                    infoStack.Children.Add(badgeAndTitleGrid);

                    // Line 2: Format / Bitrate / File size / Album / Duration (full wrap, zero truncation)
                    var metaParts = new List<string>(6);
                    var fmt = (track.Format ?? "").Trim().ToUpperInvariant();
                    if (fmt.Length > 0) metaParts.Add(fmt);
                    if (track.BitRate > 0) metaParts.Add($"{track.BitRate} kbps");
                    if (track.FileBytes > 0) metaParts.Add(TrackFormatters.FormatBytes(track.FileBytes));
                    var album = TrackFormatters.CleanMeta(track.Album);
                    if (album.Length > 0) metaParts.Add(album);
                    var dur = TrackFormatters.FormatDuration(track.DurationMs);
                    if (dur.Length > 0) metaParts.Add(dur);

                    if (metaParts.Count > 0)
                    {
                        infoStack.Children.Add(new TextBlock
                        {
                            Text = string.Join(" · ", metaParts),
                            FontSize = 12,
                            Foreground = secondaryBrush,
                            TextWrapping = TextWrapping.Wrap,
                        });
                    }

                    // Line 3: Full path / relative directory & server account / ID (wrapped, selectable, zero truncation)
                    var displayPath = DuplicateSongDetector.ResolveDisplayPath(track);
                    string locationLine;
                    if (track.IsServer)
                    {
                        var locParts = new List<string>(3);
                        if (!string.IsNullOrWhiteSpace(track.Source)) locParts.Add(track.Source.Trim());
                        if (!string.IsNullOrWhiteSpace(track.Id)) locParts.Add($"ID: {track.Id.Trim()}");
                        if (displayPath.Length > 0) locParts.Add(displayPath);
                        locationLine = locParts.Count > 0 ? string.Join(" · ", locParts) : "—";
                    }
                    else
                    {
                        locationLine = displayPath.Length > 0 ? displayPath : "—";
                    }

                    infoStack.Children.Add(new TextBlock
                    {
                        Text = locationLine,
                        FontSize = 11.5,
                        FontFamily = monoFont,
                        Foreground = secondaryBrush,
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true,
                    });

                    Grid.SetColumn(infoStack, 1);
                    rowGrid.Children.Add(infoStack);

                    // Right action button (strictly read-only)
                    if (track.IsLocal && displayPath.Length > 0)
                    {
                        var capturedPath = displayPath;
                        var openBtn = new Button
                        {
                            Content = T("打开所在位置", "Open file location"),
                            FontSize = 11.5,
                            Padding = new Thickness(9, 4, 9, 4),
                            CornerRadius = new CornerRadius(6),
                            Background = pillInactiveBg,
                            Foreground = primaryBrush,
                            BorderBrush = cardBorder,
                            BorderThickness = new Thickness(1),
                            VerticalAlignment = VerticalAlignment.Top,
                            Margin = new Thickness(0, 2, 0, 0),
                        };
                        openBtn.Click += (_, _) => OpenFileLocation(capturedPath);
                        Grid.SetColumn(openBtn, 2);
                        rowGrid.Children.Add(openBtn);
                    }
                    else if (track.IsServer && (!string.IsNullOrWhiteSpace(track.Id) || displayPath.Length > 0))
                    {
                        var capturedInfo = string.IsNullOrWhiteSpace(displayPath)
                            ? track.Id.Trim()
                            : $"{track.Id.Trim()} | {displayPath}";
                        var copyIdBtn = new Button
                        {
                            Content = T("复制 ID", "Copy ID"),
                            FontSize = 11.5,
                            Padding = new Thickness(9, 4, 9, 4),
                            CornerRadius = new CornerRadius(6),
                            Background = pillInactiveBg,
                            Foreground = primaryBrush,
                            BorderBrush = cardBorder,
                            BorderThickness = new Thickness(1),
                            VerticalAlignment = VerticalAlignment.Top,
                            Margin = new Thickness(0, 2, 0, 0),
                        };
                        ThemedDialogs.SetToolTip(copyIdBtn, T("复制服务器 ID 与路径以便在后台清理", "Copy server ID & path for server-side cleanup"));
                        copyIdBtn.Click += (_, _) =>
                        {
                            var ok = TryCopyTextToClipboard(capturedInfo, "DuplicateSongsDialog.CopyServerId");
                            statusText.Text = ok
                                ? T("已复制服务器曲目信息到剪贴板", "Server track info copied to clipboard")
                                : T("剪贴板被占用或无权限访问，请稍后重试", "Clipboard access denied; please try again");
                            statusText.Visibility = Visibility.Visible;
                        };
                        Grid.SetColumn(copyIdBtn, 2);
                        rowGrid.Children.Add(copyIdBtn);
                    }

                    rowBorder.Child = rowGrid;

                    var capturedTrack = track;
                    rowBorder.PointerEntered += (_, _) =>
                    {
                        if (!string.Equals(activeAuditionKey, capturedTrack.Key, StringComparison.Ordinal))
                        {
                            rowBorder.Background = rowHoverBg;
                        }
                    };
                    rowBorder.PointerExited += (_, _) =>
                    {
                        if (!string.Equals(activeAuditionKey, capturedTrack.Key, StringComparison.Ordinal))
                        {
                            rowBorder.Background = new SolidColorBrush(Colors.Transparent);
                        }
                    };
                    rowBorder.Tapped += async (_, e) =>
                    {
                        if (e.OriginalSource is DependencyObject src && IsInsideButton(src, rowBorder)) return;
                        try
                        {
                            activeAuditionKey = capturedTrack.Key;
                            UpdateAuditionHighlights();
                            await onAuditionAsync(capturedTrack);
                        }
                        catch (Exception ex)
                        {
                            AppLogger.Warn("DuplicateSongsDialog.Audition", $"Audition playback failed: {ex.Message}");
                        }
                    };

                    rowBorders.Add((track.Key, rowBorder, playGlyph));
                    cardStack.Children.Add(rowBorder);
                }

                card.Child = cardStack;
                listStack.Children.Add(card);
            }

            if (result.Groups.Count > MaxRenderedGroups)
            {
                listStack.Children.Add(new TextBlock
                {
                    Text = TF("仅展示前 {0} 组，点击「复制清单」可导出全部 {1} 组完整报告。", "Showing first {0} groups. Click \"Copy list\" to export all {1} groups.", MaxRenderedGroups, result.Groups.Count),
                    FontSize = 12,
                    Foreground = secondaryBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 8),
                });
            }

            UpdateAuditionHighlights();
        }

        strictBtn.Click += (_, _) =>
        {
            if (currentMode == DuplicateMatchMode.Strict) return;
            currentMode = DuplicateMatchMode.Strict;
            RenderResults();
        };
        sameTitleBtn.Click += (_, _) =>
        {
            if (currentMode == DuplicateMatchMode.SameTitle) return;
            currentMode = DuplicateMatchMode.SameTitle;
            RenderResults();
        };
        crossAccountBtn.Click += (_, _) =>
        {
            if (currentMode == DuplicateMatchMode.CrossAccount) return;
            currentMode = DuplicateMatchMode.CrossAccount;
            RenderResults();
        };

        var dialog = new ContentDialog
        {
            Title = $"{T("查找重复歌曲", "Find duplicate songs")} · {scopeLabel}",
            Content = rootPanel,
            SecondaryButtonText = T("复制清单", "Copy list"),
            CloseButtonText = LocalizationService.Get("Close"),
            DefaultButton = ContentDialogButton.None,
        };
        dialog.Resources["ContentDialogMaxWidth"] = dialogWidth + 64;

        dialog.SecondaryButtonClick += (_, args) =>
        {
            args.Cancel = true;
            if (currentResult is null || currentResult.GroupCount == 0)
            {
                statusText.Text = T("当前没有可复制的重复歌曲清单", "No duplicate list to copy");
                statusText.Visibility = Visibility.Visible;
                return;
            }
            var modeLabel = currentMode switch
            {
                DuplicateMatchMode.Strict => T("严格重复", "Strict duplicates"),
                DuplicateMatchMode.SameTitle => T("同名歌曲", "Same title"),
                DuplicateMatchMode.CrossAccount => T("跨账号", "Cross-account"),
                _ => T("严格重复", "Strict duplicates"),
            };
            var report = DuplicateSongDetector.BuildPlainTextReport(
                currentResult,
                scopeLabel,
                modeLabel,
                T("高度重复", "High duplicate"));
            var copied = TryCopyTextToClipboard(report, "DuplicateSongsDialog.CopyReport");
            statusText.Text = copied
                ? T("已复制重复歌曲清单到剪贴板", "Duplicate song list copied to clipboard")
                : T("剪贴板被占用或无权限访问，请稍后重试", "Clipboard access denied; please try again");
            statusText.Visibility = Visibility.Visible;
        };

        dialog.Opened += async (_, _) =>
        {
            try
            {
                allTracks = await loadTracksAsync();
                loadingPanel.Visibility = Visibility.Collapsed;
                ring.IsActive = false;
                RenderResults();
            }
            catch (Exception ex)
            {
                AppLogger.Warn("DuplicateSongsDialog.Load", $"Failed loading tracks for duplicate scan: {ex.Message}");
                loadingPanel.Visibility = Visibility.Collapsed;
                ring.IsActive = false;
                summaryText.Text = T("扫描失败，请稍后重试", "Scan failed, please try again");
                emptyText.Text = ex.Message;
                emptyText.Visibility = Visibility.Visible;
            }
        };

        await ThemedDialogs.ShowSafeAsync(dialog, xamlRoot, context: "DuplicateSongsDialog.ShowAsync");
    }

    private static Border CreatePill(string text, Brush fg, Brush bg, Brush border) => new()
    {
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(6, 1, 6, 1),
        Background = bg,
        BorderBrush = border,
        BorderThickness = new Thickness(1),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = text,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = fg,
        },
    };

    private static bool IsInsideButton(DependencyObject source, DependencyObject stopAt)
    {
        var cur = source;
        while (cur is not null && !ReferenceEquals(cur, stopAt))
        {
            if (cur is Button) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    private static void OpenFileLocation(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = true });
            }
            else
            {
                var dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("DuplicateSongsDialog.OpenLocation", $"Failed to open file location: {ex.GetType().Name}");
        }
    }

    private static bool TryCopyTextToClipboard(string text, string logCategory)
    {
        try
        {
            var pkg = new DataPackage();
            pkg.SetText(text);
            Clipboard.SetContent(pkg);
            Clipboard.Flush();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            AppLogger.Warn(logCategory, "Clipboard access denied (E_ACCESSDENIED)");
            return false;
        }
        catch (COMException ex)
        {
            var tag = ex.HResult == HResultAccessDenied ? "E_ACCESSDENIED" : $"0x{ex.HResult:X8}";
            AppLogger.Warn(logCategory, $"Clipboard COM error ({tag})");
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Warn(logCategory, $"Clipboard copy failed: {ex.GetType().Name}");
            return false;
        }
    }
}
