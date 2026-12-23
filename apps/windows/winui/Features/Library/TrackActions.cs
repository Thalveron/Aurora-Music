using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Aurora.WinUI;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Library;

/// <summary>Implemented by views that cache <see cref="TrackDto"/> lists so rating updates stay in sync.</summary>
public interface ITrackRatingConsumer
{
    void ApplyTrackRating(string trackKey, int rating);
}

/// <summary>Shared song context actions: details, view album, add to playlist, play next.</summary>
public static class TrackActions
{
    /// <summary>
    /// Host-level navigation handler wired by <see cref="MainWindow"/> so every menu entry
    /// (song lists, full-window NowPlaying top-right &amp; bottom-left menus) shares one album jump path.
    /// </summary>
    public static Action<TrackDto>? ViewAlbumRequested { get; set; }

    /// <summary>
    /// Host-level navigation handler wired by <see cref="MainWindow"/> so every menu entry
    /// (song lists, full-window NowPlaying top-right &amp; bottom-left menus) shares one artist jump path.
    /// </summary>
    public static Action<TrackDto>? ViewArtistRequested { get; set; }

    /// <summary>
    /// Host-level callback fired whenever a track's rating (0..5) is updated successfully,
    /// so active views and cached track lists can synchronize their in-memory <see cref="TrackDto.UserRating"/>.
    /// </summary>
    public static Action<string, int>? TrackRatingChanged { get; set; }

    /// <summary>
    /// Host-level lightweight toast notification callback wired by <see cref="MainWindow"/>.
    /// </summary>
    public static Action<string>? ToastRequested { get; set; }

    public static bool CanRate(TrackDto? track) =>
        track is not null
        && track.IsServer
        && track.CanRate
        && !string.IsNullOrWhiteSpace(track.Key);

    private static string FormatRatingOptionText(int stars)
    {
        var labelKey = stars switch
        {
            1 => "Rate 1 star",
            2 => "Rate 2 stars",
            3 => "Rate 3 stars",
            4 => "Rate 4 stars",
            _ => "Rate 5 stars",
        };
        var glyphs = new string('★', stars) + new string('☆', 5 - stars);
        return $"{LocalizationService.Get(labelKey)}  {glyphs}";
    }

    private static MenuFlyoutSubItem BuildRatingSubMenu(
        BackendClient backend,
        TrackDto track,
        Action<int>? onRatingUpdated,
        out Action syncState)
    {
        var canRate = CanRate(track);
        var sub = new MenuFlyoutSubItem
        {
            Text = LocalizationService.Get("Rate"),
            IsEnabled = canRate,
        };
        var starItems = new ToggleMenuFlyoutItem[5];
        var clearItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Get("Clear rating"),
        };

        void SyncItems()
        {
            var current = Math.Clamp(track.UserRating, 0, 5);
            for (var i = 0; i < 5; i++)
            {
                starItems[i].IsChecked = current == i + 1;
            }
            clearItem.IsEnabled = canRate && current > 0;
        }

        async Task ApplyRatingAsync(int targetRating)
        {
            if (!CanRate(track)) return;
            try
            {
                var applied = await backend.SetRatingAsync(track.Key, targetRating);
                track.UserRating = applied;
                SyncItems();
                onRatingUpdated?.Invoke(applied);
                TrackRatingChanged?.Invoke(track.Key, applied);
                var notice = applied > 0
                    ? string.Format(LocalizationService.Get("Rating updated ({0})"), new string('★', applied) + new string('☆', 5 - applied))
                    : LocalizationService.Get("Rating cleared");
                ToastRequested?.Invoke(notice);
            }
            catch (Exception ex)
            {
                SyncItems();
                AppLogger.Warn("TrackActions.Rate", $"Set rating failed (source={track.SourceKind}, rating={targetRating}): {ex.GetType().Name}: {ex.Message}");
                ToastRequested?.Invoke($"{LocalizationService.Get("Rating failed")}: {ex.Message}");
            }
        }

        if (canRate)
        {
            for (var stars = 1; stars <= 5; stars++)
            {
                var target = stars;
                var item = new ToggleMenuFlyoutItem
                {
                    Text = FormatRatingOptionText(target),
                };
                item.Click += async (_, _) => await ApplyRatingAsync(target);
                starItems[stars - 1] = item;
                sub.Items.Add(item);
            }
            sub.Items.Add(new MenuFlyoutSeparator());
            clearItem.Click += async (_, _) => await ApplyRatingAsync(0);
            sub.Items.Add(clearItem);
            SyncItems();
            syncState = SyncItems;
        }
        else
        {
            syncState = static () => { };
        }

        return sub;
    }

    public static string CleanAlbumName(string? raw)
    {
        var s = (raw ?? "").Trim();
        if (s.Length == 0
            || s.Equals("[Unknown Album]", StringComparison.OrdinalIgnoreCase)
            || s.Equals("Unknown Album", StringComparison.OrdinalIgnoreCase)
            || s.Equals("未知专辑", StringComparison.Ordinal)
            || s.Equals("None", StringComparison.OrdinalIgnoreCase)
            || s == "-"
            || s == "—")
        {
            return "";
        }
        return s;
    }

    public static string ResolveAlbumArtist(TrackDto track)
    {
        var raw = !string.IsNullOrWhiteSpace(track.AlbumArtist) ? track.AlbumArtist : track.Artist;
        var s = (raw ?? "").Trim();
        if (s.Length == 0
            || s.Equals("[Unknown Artist]", StringComparison.OrdinalIgnoreCase)
            || s.Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase)
            || s.Equals("未知艺术家", StringComparison.Ordinal)
            || s.Equals("None", StringComparison.OrdinalIgnoreCase)
            || s == "-"
            || s == "—")
        {
            return "";
        }
        return s;
    }

    public static string ResolveAlbumScope(TrackDto track)
    {
        if (track.IsServer) return "server";
        if (track.IsLocal) return "local";
        return "all";
    }

    public static bool CanViewAlbum(TrackDto? track) =>
        track is not null
        && !track.IsRadio
        && !track.IsPlugin
        && CleanAlbumName(track.Album).Length > 0;

    public static string CleanArtistName(string? raw)
    {
        var s = (raw ?? "").Trim();
        if (s.Length == 0
            || s.Equals("[Unknown Artist]", StringComparison.OrdinalIgnoreCase)
            || s.Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase)
            || s.Equals("未知艺术家", StringComparison.Ordinal)
            || s.Equals("未知艺人", StringComparison.Ordinal)
            || s.Equals("None", StringComparison.OrdinalIgnoreCase)
            || s == "-"
            || s == "—")
        {
            return "";
        }
        return s;
    }

    public static string ResolvePrimaryArtist(TrackDto track)
    {
        var raw = CleanArtistName(track.Artist);
        if (raw.Length == 0) raw = CleanArtistName(track.AlbumArtist);
        return raw;
    }

    public static bool CanViewArtist(TrackDto? track) =>
        track is not null
        && !track.IsRadio
        && !track.IsPlugin
        && ResolvePrimaryArtist(track).Length > 0;

    public static MenuFlyout Build(
        BackendClient backend,
        TrackDto track,
        XamlRoot xamlRoot,
        Action? onFavoriteToggled = null,
        Action<int>? onRatingUpdated = null)
    {
        var flyout = new MenuFlyout();
        ThemedDialogs.ApplyFlyoutTheme(flyout);
        var favorite = new MenuFlyoutItem { Text = LocalizationService.Get("Favorite / Unfavorite") };
        favorite.Click += async (_, _) =>
        {
            try
            {
                await backend.ToggleFavoriteAsync(track.Key);
                onFavoriteToggled?.Invoke();
            }
            catch (Exception ex) { AppLogger.Error("TrackActions.Favorite", "Toggle favorite failed", ex); }
        };
        var rateSub = BuildRatingSubMenu(backend, track, onRatingUpdated, out var syncRatingState);
        flyout.Opening += (_, _) => syncRatingState();
        var details = new MenuFlyoutItem { Text = LocalizationService.Get("Song details") };
        details.Click += async (_, _) =>
        {
            try { await ShowDetailsAsync(track, xamlRoot); }
            catch (Exception ex) { AppLogger.Error("TrackActions.Details", "Show details failed", ex); }
        };
        var canViewAlbum = CanViewAlbum(track) && ViewAlbumRequested is not null;
        var viewAlbum = new MenuFlyoutItem
        {
            Text = LocalizationService.Get("View album"),
            IsEnabled = canViewAlbum,
        };
        viewAlbum.Click += (_, _) =>
        {
            try
            {
                if (!CanViewAlbum(track)) return;
                ViewAlbumRequested?.Invoke(track);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("TrackActions.ViewAlbum", $"Navigate to album failed (source={track.SourceKind}): {ex.GetType().Name}: {ex.Message}");
            }
        };
        var canViewArtist = CanViewArtist(track) && ViewArtistRequested is not null;
        var viewArtist = new MenuFlyoutItem
        {
            Text = LocalizationService.Get("View artist"),
            IsEnabled = canViewArtist,
        };
        viewArtist.Click += (_, _) =>
        {
            try
            {
                if (!CanViewArtist(track)) return;
                ViewArtistRequested?.Invoke(track);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("TrackActions.ViewArtist", $"Navigate to artist failed (source={track.SourceKind}): {ex.GetType().Name}: {ex.Message}");
            }
        };
        var add = new MenuFlyoutItem { Text = LocalizationService.Get("Add to playlist…") };
        add.Click += async (_, _) =>
        {
            try { await AddToPlaylistAsync(backend, track, xamlRoot); }
            catch (Exception ex) { AppLogger.Error("TrackActions.AddToPlaylist", "Add to playlist failed", ex); }
        };
        var next = new MenuFlyoutItem { Text = LocalizationService.Get("Play next") };
        next.Click += async (_, _) =>
        {
            try { await backend.PlayNextAsync(track.Key); }
            catch (Exception ex) { AppLogger.Error("TrackActions.PlayNext", "Play next failed", ex); }
        };

        flyout.Items.Add(favorite);
        flyout.Items.Add(rateSub);
        flyout.Items.Add(details);
        flyout.Items.Add(viewAlbum);
        flyout.Items.Add(viewArtist);
        flyout.Items.Add(add);
        if (track.IsServer)
        {
            var serverAdd = new MenuFlyoutItem { Text = LocalizationService.Get("Add to server playlist…") };
            serverAdd.Click += async (_, _) =>
            {
                try { await AddToServerPlaylistAsync(backend, track, xamlRoot); }
                catch (Exception ex) { AppLogger.Error("TrackActions.AddToServerPlaylist", "Add to server playlist failed", ex); }
            };
            flyout.Items.Add(serverAdd);

            var download = new MenuFlyoutItem { Text = LocalizationService.Get("Download song") };
            download.Click += async (_, _) =>
            {
                try { await DownloadTrackAsync(backend, track, xamlRoot); }
                catch (Exception ex) { AppLogger.Error("TrackActions.Download", "Download song failed", ex); }
            };
            flyout.Items.Add(download);

            var shareAccounts = App.Main?.CurrentAccounts ?? Array.Empty<AccountInfo>();
            var matchedAccount = shareAccounts.FirstOrDefault(a => string.Equals(a.Key, track.Source, StringComparison.Ordinal));
            var supportsShare = matchedAccount is null
                || string.IsNullOrWhiteSpace(matchedAccount.Protocol)
                || string.Equals(matchedAccount.Protocol, "subsonic", StringComparison.OrdinalIgnoreCase);
            if (supportsShare)
            {
                var share = new MenuFlyoutItem { Text = LocalizationService.Get("Share") };
                share.Click += async (_, _) =>
                {
                    try
                    {
                        var accounts = App.Main?.CurrentAccounts ?? Array.Empty<AccountInfo>();
                        await ShareSongDialog.ShowAsync(backend, track, accounts, xamlRoot);
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Error("TrackActions.Share", "Share song failed", ex);
                    }
                };
                flyout.Items.Add(share);
            }
        }
        flyout.Items.Add(next);
        return flyout;
    }

    private static async Task DownloadTrackAsync(BackendClient backend, TrackDto track, XamlRoot xamlRoot)
    {
        var (downloaded, lyricsSaved, skipped, failed, directory, error) = await backend.DownloadBatchAsync(new[] { track.Key });
        if (!string.IsNullOrWhiteSpace(error) || (downloaded == 0 && skipped == 0 && failed > 0))
        {
            await ThemedDialogs.ShowSafeAsync(new ContentDialog
            {
                Title = LocalizationService.Get("Download song"),
                Content = new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(error)
                        ? (LocalizationService.IsChinese ? "下载失败，请检查服务器连接与下载目录设置。" : "Download failed. Please check server connection and download folder.")
                        : error,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemedDialogs.PrimaryTextBrush(ThemedDialogs.IsAppDark),
                },
                CloseButtonText = LocalizationService.Get("Close"),
            }, xamlRoot, context: "TrackActions.DownloadError");
            return;
        }

        if (skipped > 0 && downloaded == 0)
        {
            await ThemedDialogs.ShowSafeAsync(new ContentDialog
            {
                Title = LocalizationService.Get("Download song"),
                Content = new TextBlock
                {
                    Text = LocalizationService.IsChinese
                        ? $"该歌曲已存在于下载目录：{directory}"
                        : $"This track already exists in: {directory}",
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemedDialogs.PrimaryTextBrush(ThemedDialogs.IsAppDark),
                },
                CloseButtonText = LocalizationService.Get("Close"),
            }, xamlRoot, context: "TrackActions.DownloadSkipped");
        }
    }

    private static async Task ShowDetailsAsync(TrackDto track, XamlRoot xamlRoot)
    {
        var dark = ThemedDialogs.IsAppDark;
        var labelBrush = ThemedDialogs.SecondaryTextBrush(dark);
        var valueBrush = ThemedDialogs.PrimaryTextBrush(dark);
        var isHiRes = TrackFormatters.IsHiResAudio(track.Format, track.SamplingRate, track.BitDepth);
        var hiResBrush = new SolidColorBrush(dark
            ? Windows.UI.Color.FromArgb(255, 246, 200, 82)
            : Windows.UI.Color.FromArgb(255, 168, 108, 0));
        var dividerBrush = dark
            ? new SolidColorBrush(Windows.UI.Color.FromArgb(32, 255, 255, 255))
            : new SolidColorBrush(Windows.UI.Color.FromArgb(28, 16, 37, 72));
        var monoFont = new FontFamily("Consolas");

        static string OrDash(string? text) => string.IsNullOrWhiteSpace(text) ? "—" : text.Trim();

        var sourceDisplay = track.IsServer && !string.IsNullOrWhiteSpace(track.Source)
            ? track.Source.Trim()
            : TrackFormatters.FormatSourceBadge(track);

        var basicRows = new (string Label, string Value)[]
        {
            (LocalizationService.Get("Title"), string.IsNullOrWhiteSpace(track.Title) ? LocalizationService.Get("Unknown track") : track.Title),
            (LocalizationService.Get("Artist"), OrDash(TrackFormatters.CleanMeta(track.Artist))),
            (LocalizationService.Get("Album"), OrDash(TrackFormatters.CleanMeta(track.Album))),
            (LocalizationService.Get("Duration"), OrDash(TrackFormatters.FormatDuration(track.DurationMs))),
            (LocalizationService.Get("Source"), OrDash(sourceDisplay)),
        };

        var specRows = new (string Label, string Value, bool HighlightHiRes, bool SubtleMono)[]
        {
            (LocalizationService.Get("Format / Tier"), TrackFormatters.FormatQualityTier(track.Format, track.SamplingRate, track.BitDepth, track.ChannelCount, track.BitRate, track.Tier, track.FilePath, track.Title), isHiRes, false),
            (LocalizationService.Get("Bit depth / Sample rate"), TrackFormatters.FormatBitDepthAndSampleRate(track.BitDepth, track.SamplingRate), false, false),
            (LocalizationService.Get("Channels"), TrackFormatters.FormatChannelLabel(track.ChannelCount), false, false),
            (LocalizationService.Get("Bitrate"), TrackFormatters.FormatBitRateLabel(track.BitRate), false, false),
            (LocalizationService.Get("File size"), TrackFormatters.FormatFileSizeOrDash(track.FileBytes), false, false),
            (LocalizationService.Get("Path / Folder"), OrDash(track.FilePath), false, false),
        };

        var grid = new Grid { RowSpacing = 9, ColumnSpacing = 16, MinWidth = 380, MaxWidth = 460 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var rowIdx = 0;
        void AddRow(string labelText, string valueText, Brush? fg = null, Windows.UI.Text.FontWeight? weight = null, FontFamily? font = null, double fontSize = 13, double opacity = 1.0)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock
            {
                Text = labelText,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = labelBrush,
                VerticalAlignment = VerticalAlignment.Top,
            };
            var value = new TextBlock
            {
                Text = valueText,
                FontSize = fontSize,
                Foreground = fg ?? valueBrush,
                FontWeight = weight ?? FontWeights.Normal,
                Opacity = opacity,
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true,
            };
            if (font is not null) value.FontFamily = font;
            Grid.SetRow(label, rowIdx);
            Grid.SetRow(value, rowIdx);
            Grid.SetColumn(value, 1);
            grid.Children.Add(label);
            grid.Children.Add(value);
            rowIdx++;
        }

        void AddDivider()
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var line = new Border
            {
                Height = 1,
                Background = dividerBrush,
                Margin = new Thickness(0, 2, 0, 2),
            };
            Grid.SetRow(line, rowIdx);
            Grid.SetColumnSpan(line, 2);
            grid.Children.Add(line);
            rowIdx++;
        }

        foreach (var (label, value) in basicRows)
        {
            AddRow(label, value);
        }

        AddDivider();

        foreach (var (label, value, highlightHiRes, _) in specRows)
        {
            AddRow(
                label,
                value,
                fg: highlightHiRes ? hiResBrush : valueBrush,
                weight: highlightHiRes ? FontWeights.SemiBold : FontWeights.Normal);
        }

        AddDivider();

        AddRow(
            LocalizationService.Get("ID"),
            OrDash(track.Key),
            fg: labelBrush,
            font: monoFont,
            fontSize: 11.5,
            opacity: 0.62);

        var scroll = new ScrollViewer
        {
            Content = grid,
            MaxHeight = 460,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };

        var dialog = new ContentDialog
        {
            Title = LocalizationService.Get("Song details"),
            Content = scroll,
            CloseButtonText = LocalizationService.Get("Close"),
            DefaultButton = ContentDialogButton.None,
        };
        await ThemedDialogs.ShowSafeAsync(dialog, xamlRoot, context: "TrackActions.ShowDetails");
    }

    private static async Task AddToServerPlaylistAsync(BackendClient backend, TrackDto track, XamlRoot xamlRoot)
    {
        try
        {
            var playlists = await backend.RequestServerPlaylistsAsync();
            if (playlists.Count == 0)
            {
                await ThemedDialogs.ShowSafeAsync(new ContentDialog
                {
                    Title = LocalizationService.Get("Add to server playlist…").TrimEnd('…'),
                    Content = LocalizationService.IsChinese ? "当前没有可用的服务器歌单。" : "No server playlists available.",
                    CloseButtonText = LocalizationService.Get("Close"),
                }, xamlRoot, context: "TrackActions.NoServerPlaylists");
                return;
            }
            var list = new ListView
            {
                Height = 260,
                SelectionMode = ListViewSelectionMode.Single,
                ItemsSource = playlists.Select(p => p.Name + " · " + p.Account).ToList(),
            };
            list.SelectedIndex = 0;
            var dialog = new ContentDialog
            {
                Title = LocalizationService.Get("Add to server playlist…").TrimEnd('…'),
                Content = list,
                PrimaryButtonText = LocalizationService.IsChinese ? "加入" : "Add",
                CloseButtonText = LocalizationService.Get("Cancel"),
                DefaultButton = ContentDialogButton.Primary,
            };
            if (await ThemedDialogs.ShowSafeAsync(dialog, xamlRoot, context: "TrackActions.AddToServerPlaylist") != ContentDialogResult.Primary) return;
            var index = list.SelectedIndex;
            if (index < 0 || index >= playlists.Count) return;
            await backend.AddToServerPlaylistAsync(playlists[index].Account, playlists[index].Id, track.Key);
        }
        catch (Exception ex)
        {
            await ThemedDialogs.ShowSafeAsync(new ContentDialog
            {
                Title = LocalizationService.IsChinese ? "加入服务器歌单失败" : "Failed to add to server playlist",
                Content = new TextBlock { Text = ex.Message, TextWrapping = TextWrapping.Wrap, Foreground = ThemedDialogs.PrimaryTextBrush(ThemedDialogs.IsAppDark) },
                CloseButtonText = LocalizationService.Get("Close"),
            }, xamlRoot, context: "TrackActions.AddToServerPlaylistError");
        }
    }

    private static async Task AddToPlaylistAsync(BackendClient backend, TrackDto track, XamlRoot xamlRoot)
    {
        var playlists = await backend.RequestPlaylistsAsync();
        if (playlists.Count == 0)
        {
            var empty = new ContentDialog
            {
                Title = LocalizationService.Get("Add to playlist…").TrimEnd('…'),
                Content = LocalizationService.IsChinese ? "还没有本地歌单。请先在“我的歌单”中新建歌单。" : "No local playlists yet. Create one in My Playlists first.",
                CloseButtonText = LocalizationService.Get("OK"),
            };
            await ThemedDialogs.ShowSafeAsync(empty, xamlRoot, context: "TrackActions.NoLocalPlaylists");
            return;
        }
        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.Single,
            Height = 280,
            ItemsSource = playlists.Select(item => $"{item.Name}  ·  {item.Count}").ToList(),
        };
        list.SelectedIndex = 0;
        var dialog = new ContentDialog
        {
            Title = LocalizationService.Get("Add to playlist…").TrimEnd('…'),
            Content = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock
                    {
                        Text = string.IsNullOrWhiteSpace(track.Title) ? LocalizationService.Get("Unknown track") : track.Title,
                        FontSize = 13,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = ThemedDialogs.PrimaryTextBrush(ThemedDialogs.IsAppDark),
                    },
                    list,
                },
            },
            PrimaryButtonText = LocalizationService.IsChinese ? "加入" : "Add",
            CloseButtonText = LocalizationService.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await ThemedDialogs.ShowSafeAsync(dialog, xamlRoot, context: "TrackActions.AddToPlaylist") != ContentDialogResult.Primary) return;
        var index = list.SelectedIndex;
        if (index < 0 || index >= playlists.Count) return;
        await backend.AddToPlaylistAsync(playlists[index].Name, new[] { track.Key });
    }

    private static string FormatDuration(long milliseconds)
    {
        if (milliseconds <= 0) return "";
        var total = TimeSpan.FromMilliseconds(milliseconds);
        return total.TotalHours >= 1
            ? $"{(int)total.TotalHours}:{total.Minutes:00}:{total.Seconds:00}"
            : $"{total.Minutes}:{total.Seconds:00}";
    }
}
