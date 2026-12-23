using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aurora.WinUI.Controls;
using Aurora.WinUI.Registry;
using Aurora.WinUI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Aurora.WinUI.Views;

/// <summary>
/// Recent playback history page aggregating local, server, radio, and plugin tracks
/// in reverse chronological order with search, playback, context menu, and clear history.
/// </summary>
public sealed partial class RecentPlaysView : UserControl, ITrackRatingConsumer
{
    public void ApplyTrackRating(string trackKey, int rating)
    {
        if (string.IsNullOrWhiteSpace(trackKey)) return;
        var clamped = Math.Clamp(rating, 0, 5);
        foreach (var item in _allTracks)
        {
            if (string.Equals(item.Key, trackKey, StringComparison.Ordinal)) item.UserRating = clamped;
        }
        foreach (var item in _visibleSongs)
        {
            if (string.Equals(item.Key, trackKey, StringComparison.Ordinal)) item.UserRating = clamped;
        }
    }
    private BackendClient? _backend;
    private CoverCache? _covers;
    private BackendState? _latestState;
    private List<TrackDto> _allTracks = new();
    private readonly ObservableCollection<TrackDto> _visibleSongs = new();
    private readonly Dictionary<SongRow, SongRowSlot> _rowSlots = new();
    private CancellationTokenSource? _coverCts;
    private int _renderToken;
    private bool _loading;
    private string? _matchedCurrentTrackKey;
    private bool _isCurrentPlaying;
    private string _lastMatchTrackKey = "";
    private string _lastMatchTrackId = "";
    private int _lastMatchVersionsCount = -1;
    private int _lastMatchRenderToken = -1;
    private int _lastHistoryRevision = -1;
    private bool _lastMatchPlaying;

    private sealed class SongRowSlot
    {
        public TrackDto? Track;
        public int Index;
        public long Generation;
    }

    public RecentPlaysView()
    {
        InitializeComponent();
        SongsList.ItemsSource = _visibleSongs;
        ActualThemeChanged += (_, _) => RebindRealizedRows();
        Unloaded += (_, _) => CancelCoverLoads();
        RefreshLocalization();
    }

    private void CancelCoverLoads()
    {
        var cts = _coverCts;
        _coverCts = null;
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { AppLogger.Diag("RecentPlaysView.CancelCoverLoads", "CTS already disposed"); }
        cts.Dispose();
    }

    public void Configure(BackendClient backend)
    {
        _backend = backend;
        _covers = CoverCache.For(backend);
        RefreshLocalization();
    }

    public void UpdateState(BackendState state)
    {
        var previousKey = _latestState?.Track?.Key ?? "";
        var historyChanged = _lastHistoryRevision >= 0 && state.HistoryRevision != _lastHistoryRevision;
        _lastHistoryRevision = state.HistoryRevision;
        _latestState = state;
        var currentKey = state.Track?.Key ?? "";
        UpdatePlayingRowState(forceRecompute: false);
        if (IsLoaded && (historyChanged || (!string.IsNullOrEmpty(currentKey) && !string.Equals(previousKey, currentKey, StringComparison.Ordinal))))
        {
            _ = LoadAsync(silent: true);
        }
    }

    private void UpdatePlayingRowState(bool forceRecompute)
    {
        var currentTrack = _latestState?.Track;
        var isPlaying = _latestState?.Playing == true;
        var trackKey = currentTrack?.Key ?? "";
        var trackId = currentTrack?.Id ?? "";
        var versionsCount = currentTrack?.Versions.Count ?? 0;

        var needsRecompute = forceRecompute
            || !string.Equals(trackKey, _lastMatchTrackKey, StringComparison.Ordinal)
            || !string.Equals(trackId, _lastMatchTrackId, StringComparison.Ordinal)
            || versionsCount != _lastMatchVersionsCount
            || _renderToken != _lastMatchRenderToken;

        if (!needsRecompute && isPlaying == _lastMatchPlaying)
        {
            return;
        }

        _lastMatchTrackKey = trackKey;
        _lastMatchTrackId = trackId;
        _lastMatchVersionsCount = versionsCount;
        _lastMatchRenderToken = _renderToken;
        _lastMatchPlaying = isPlaying;
        _isCurrentPlaying = isPlaying;

        var matchedIdx = SongListLocator.FindPlayingTrackIndex(_visibleSongs, currentTrack);
        _matchedCurrentTrackKey = matchedIdx >= 0 ? _visibleSongs[matchedIdx].Key : null;

        for (var i = 0; i < _visibleSongs.Count; i++)
        {
            if (SongsList.ContainerFromIndex(i) is ListViewItem { ContentTemplateRoot: SongRow row })
            {
                row.SetPlayingState(i == matchedIdx, isPlaying);
            }
        }

        LocateCurrentButton.Visibility = matchedIdx >= 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LocateCurrentButton_Click(object sender, RoutedEventArgs e)
    {
        var idx = SongListLocator.FindPlayingTrackIndex(_visibleSongs, _latestState?.Track);
        if (idx >= 0)
        {
            SongListLocator.ScrollToCenter(SongsList, idx, estimatedItemHeight: 52.0);
        }
    }

    public void RefreshLocalization()
    {
        Header.Title = LocalizationService.Get("Recent plays");
        FilterBox.PlaceholderText = LocalizationService.Get("Search recent plays placeholder");
        PlayAllLabel.Text = LocalizationService.Get("Play all");
        RefreshButton.RefreshLocalization();
        ClearButton.Content = LocalizationService.Get("Clear history");
        HeaderTitleText.Text = LocalizationService.Get("Song title");
        HeaderArtistText.Text = LocalizationService.Get("Artist");
        HeaderAlbumText.Text = LocalizationService.Get("Album");
        HeaderFormatText.Text = LocalizationService.Get("Source");
        HeaderPlaysText.Text = LocalizationService.Get("Played time");
        HeaderDurationText.Text = LocalizationService.Get("Duration");
        HeaderFavoriteText.Text = LocalizationService.Get("Favorite");
        EmptyTitleText.Text = LocalizationService.Get("No recent plays yet");
        EmptyHintText.Text = LocalizationService.Get("Recent plays empty hint");
        UpdateSubtitle();
        RebindRealizedRows();
        LocateCurrentButton.RefreshLocalization();
    }

    public double CaptureScrollOffset() => FindScrollViewer(SongsList)?.VerticalOffset ?? 0;

    public void RestoreScrollOffset(double offset)
    {
        if (offset <= 0) return;
        DispatcherQueue.TryEnqueue(() => FindScrollViewer(SongsList)?.ChangeView(null, offset, null, true));
    }

    public async Task LoadAsync(bool silent = false)
    {
        if (_backend is null || _loading) return;
        _loading = true;
        if (!silent) RefreshButton.IsRefreshing = true;
        try
        {
            var tracks = await _backend.RequestHistoryAsync();
            _allTracks = tracks.ToList();
            ApplyFilter();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("RecentPlaysView.Load", $"Failed to load playback history: {ex.Message}", ex);
            if (!silent)
            {
                Header.Subtitle = LocalizationService.Get("Refresh failed: ") + ex.Message;
            }
        }
        finally
        {
            _loading = false;
            RefreshButton.IsRefreshing = false;
        }
    }

    private void ApplyFilter()
    {
        var query = (FilterBox.Text ?? "").Trim();
        var filtered = string.IsNullOrEmpty(query)
            ? _allTracks
            : _allTracks.Where(t =>
                t.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.Artist.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.Album.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.PluginName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                TrackFormatters.FormatSourceBadge(t).Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        CancelCoverLoads();
        _coverCts = new CancellationTokenSource();
        _renderToken++;

        _visibleSongs.Clear();
        foreach (var item in filtered)
        {
            _visibleSongs.Add(item);
        }

        var hasItems = _visibleSongs.Count > 0;
        SongsList.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        TableHeaderHost.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
        PlayAllButton.IsEnabled = hasItems;
        ClearButton.IsEnabled = _allTracks.Count > 0;
        UpdateSubtitle();
        UpdatePlayingRowState(forceRecompute: true);
    }

    private void UpdateSubtitle()
    {
        var total = _allTracks.Count;
        var shown = _visibleSongs.Count;
        var baseText = LocalizationService.Get("Recent plays subtitle");
        if (shown != total && !string.IsNullOrWhiteSpace(FilterBox.Text))
        {
            Header.Subtitle = $"{baseText} · {shown} / {total}";
        }
        else
        {
            Header.Subtitle = string.Format(LocalizationService.Get("Recent plays count"), total);
        }
    }

    private void SongsList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        args.Handled = true;
        try
        {
            if (args.ItemContainer?.ContentTemplateRoot is not SongRow row) return;
            if (!_rowSlots.TryGetValue(row, out var slot))
            {
                slot = new SongRowSlot();
                _rowSlots[row] = slot;
                WireRowHandlers(row, slot);
            }

            if (args.InRecycleQueue)
            {
                slot.Generation++;
                slot.Track = null;
                row.ResetForRecycle();
                return;
            }

            if (args.Item is not TrackDto track) return;
            BindRowInPlace(row, slot, track, args.ItemIndex);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("RecentPlaysView.ContainerContentChanging", $"Bind row failed: {ex.Message}");
        }
    }

    private void WireRowHandlers(SongRow row, SongRowSlot slot)
    {
        row.Invoked += async (_, _) =>
        {
            if (_backend is null || slot.Track is not { } track) return;
            try
            {
                if (track.IsRadio)
                {
                    await _backend.PlayListAsync(new[] { track.Key }, 0, track.Key);
                    return;
                }
                var keys = _visibleSongs.Select(t => t.Key).ToList();
                var idx = Math.Clamp(slot.Index, 0, Math.Max(0, keys.Count - 1));
                await _backend.PlayListAsync(keys, idx, track.Key);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("RecentPlaysView.Play", ex.Message);
            }
        };

        row.FavoriteToggled += async (_, _) =>
        {
            if (_backend is null || slot.Track is not { } track) return;
            var prev = track.IsFavorite;
            track.IsFavorite = !prev;
            row.IsFavorite = track.IsFavorite;
            try
            {
                await _backend.ToggleFavoriteAsync(track.Key);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("RecentPlaysView.Favorite", ex.Message);
                track.IsFavorite = prev;
                if (ReferenceEquals(slot.Track, track)) row.IsFavorite = prev;
            }
        };

        row.RightTapped += (_, args) =>
        {
            if (_backend is null || slot.Track is not { } track || XamlRoot is null) return;
            var flyout = TrackActions.Build(_backend, track, XamlRoot, () =>
            {
                track.IsFavorite = !track.IsFavorite;
                if (ReferenceEquals(slot.Track, track)) row.IsFavorite = track.IsFavorite;
            });
            flyout.ShowAt(row, args.GetPosition(row));
            args.Handled = true;
        };
    }

    private void BindRowInPlace(SongRow row, SongRowSlot slot, TrackDto track, int index)
    {
        var generation = ++slot.Generation;
        slot.Track = track;
        slot.Index = index;

        row.TableMode = true;
        row.SelectionMode = false;
        row.ShowBottomDivider = false;
        row.Index = (index + 1).ToString();
        row.Title = track.Title;
        row.Artist = CleanRecentArtist(track.Artist);
        row.Album = CleanRecentAlbum(track.Album);
        row.ApplySourceBadge(track);
        row.ShowFormat = true;
        row.PlayCountLabel = FormatPlayedAt(track.PlayedAt);
        row.Duration = track.DurationMs > 0
            ? TrackFormatters.FormatDuration(track.DurationMs)
            : (track.IsRadio ? "LIVE" : "—");
        row.IsFavorite = track.IsFavorite;
        row.SetPlayingState(
            isCurrent: !string.IsNullOrEmpty(_matchedCurrentTrackKey)
                && string.Equals(track.Key, _matchedCurrentTrackKey, StringComparison.Ordinal),
            isPlaying: _isCurrentPlaying);
        row.CoverSource = _covers?.TryGetCached(track, 96);

        if (_covers is not null && row.CoverSource is null && !string.IsNullOrEmpty(track.Key))
        {
            var token = _coverCts?.Token ?? CancellationToken.None;
            var renderToken = _renderToken;
            _ = LoadCoverAsync(row, slot, track, generation, renderToken, token);
        }
    }

    private async Task LoadCoverAsync(
        SongRow row,
        SongRowSlot slot,
        TrackDto track,
        long generation,
        int renderToken,
        CancellationToken ct)
    {
        if (_covers is null) return;
        try
        {
            var image = await _covers.GetAsync(track, 96, ct);
            if (image is null || ct.IsCancellationRequested || renderToken != _renderToken || slot.Generation != generation)
            {
                return;
            }
            DispatcherQueue.TryEnqueue(() =>
            {
                if (renderToken == _renderToken && slot.Generation == generation)
                {
                    row.CoverSource = image;
                }
            });
        }
        catch (OperationCanceledException)
        {
            // Cancelled due to filter change or view reload.
        }
        catch (Exception ex)
        {
            AppLogger.Diag("RecentPlaysView.Cover", $"Cover load failed for {track.Key}: {ex.Message}");
        }
    }

    private void RebindRealizedRows()
    {
        for (var i = 0; i < _visibleSongs.Count; i++)
        {
            if (SongsList.ContainerFromIndex(i) is ListViewItem { ContentTemplateRoot: SongRow row } &&
                _rowSlots.TryGetValue(row, out var slot) &&
                slot.Track is { } track)
            {
                row.ApplySourceBadge(track);
                row.PlayCountLabel = FormatPlayedAt(track.PlayedAt);
            }
        }
    }

    private static string CleanRecentAlbum(string? raw)
    {
        var trimmed = (raw ?? "").Trim();
        if (trimmed.Length == 0) return "—";
        if (trimmed.Equals("[Unknown Album]", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Unknown Album", StringComparison.OrdinalIgnoreCase))
        {
            return LocalizationService.Get("Unknown album");
        }
        return trimmed;
    }

    private static string CleanRecentArtist(string? raw)
    {
        var trimmed = (raw ?? "").Trim();
        if (trimmed.Length == 0) return "—";
        if (trimmed.Equals("[Unknown Artist]", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase))
        {
            return LocalizationService.Get("Unknown artist");
        }
        return trimmed;
    }

    private static string FormatPlayedAt(long playedAtRaw)
    {
        if (playedAtRaw <= 0) return "—";
        var playedAtMs = playedAtRaw < 10_000_000_000L ? playedAtRaw * 1000L : playedAtRaw;
        var playedLocal = DateTimeOffset.FromUnixTimeMilliseconds(playedAtMs).ToLocalTime();
        var nowLocal = DateTimeOffset.Now;
        var diff = nowLocal - playedLocal;
        if (diff.TotalMinutes < 1) return LocalizationService.Get("Just now");
        if (diff.TotalMinutes < 60) return string.Format(LocalizationService.Get("{0}m ago"), (int)diff.TotalMinutes);
        if (playedLocal.Date == nowLocal.Date) return string.Format(LocalizationService.Get("{0}h ago"), Math.Max(1, (int)diff.TotalHours));
        if (playedLocal.Date == nowLocal.Date.AddDays(-1)) return LocalizationService.Get("Yesterday");
        if (diff.TotalDays < 7) return string.Format(LocalizationService.Get("{0}d ago"), Math.Max(2, (int)diff.TotalDays));
        if (playedLocal.Year == nowLocal.Year)
        {
            return LocalizationService.IsChinese ? $"{playedLocal.Month}月{playedLocal.Day}日" : playedLocal.ToString("MMM d");
        }
        return playedLocal.ToString("yyyy/MM/dd");
    }

    private void ClearButton_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        ClearButton.Foreground = (Brush)Application.Current.Resources["DangerBrush"];
        ClearButton.BorderBrush = (Brush)Application.Current.Resources["DangerBrush"];
    }

    private void ClearButton_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        ClearButton.Foreground = (Brush)Application.Current.Resources["MutedBrush"];
        ClearButton.BorderBrush = (Brush)Application.Current.Resources["HairlineBrush"];
    }

    private void ToolbarGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        if (width <= 0) return;

        var actionsWidth = ToolbarActions.ActualWidth > 0 ? ToolbarActions.ActualWidth : 280;
        var narrow = width < Math.Max(620, actionsWidth + 230);

        if (narrow)
        {
            Grid.SetRow(SearchHost, 0);
            Grid.SetColumn(SearchHost, 0);
            Grid.SetColumnSpan(SearchHost, 2);
            SearchHost.HorizontalAlignment = HorizontalAlignment.Stretch;
            SearchHost.Width = double.NaN;
            SearchHost.MaxWidth = double.PositiveInfinity;

            Grid.SetRow(ToolbarActions, 1);
            Grid.SetColumn(ToolbarActions, 0);
            Grid.SetColumnSpan(ToolbarActions, 2);
            ToolbarActions.HorizontalAlignment = HorizontalAlignment.Right;
            ToolbarActions.Margin = new Thickness(0, 8, 0, 0);
        }
        else
        {
            Grid.SetRow(SearchHost, 0);
            Grid.SetColumn(SearchHost, 0);
            Grid.SetColumnSpan(SearchHost, 1);
            SearchHost.HorizontalAlignment = HorizontalAlignment.Left;
            SearchHost.MaxWidth = 420;
            var available = Math.Max(200, width - actionsWidth - 16);
            SearchHost.Width = Math.Min(420, available);

            Grid.SetRow(ToolbarActions, 0);
            Grid.SetColumn(ToolbarActions, 1);
            Grid.SetColumnSpan(ToolbarActions, 1);
            ToolbarActions.HorizontalAlignment = HorizontalAlignment.Right;
            ToolbarActions.Margin = new Thickness(0);
        }
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private async void PlayAll_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null || _visibleSongs.Count == 0) return;
        try
        {
            var keys = _visibleSongs.Select(t => t.Key).ToList();
            await _backend.PlayListAsync(keys, 0, keys[0]);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("RecentPlaysView.PlayAll", ex.Message);
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null || _allTracks.Count == 0 || XamlRoot is null) return;
        try
        {
            var dialog = new ContentDialog
            {
                Title = LocalizationService.Get("Clear history"),
                Content = new TextBlock
                {
                    Text = LocalizationService.Get("Clear history confirm message"),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemedDialogs.PrimaryTextBrush(ThemedDialogs.IsAppDark),
                },
                PrimaryButtonText = LocalizationService.Get("Clear history"),
                CloseButtonText = LocalizationService.Get("Cancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            var result = await ThemedDialogs.ShowSafeAsync(dialog, XamlRoot, destructive: true, context: "RecentPlaysView.ClearHistory");
            if (result != ContentDialogResult.Primary) return;

            await _backend.ClearHistoryAsync();
            _allTracks.Clear();
            ApplyFilter();
        }
        catch (Exception ex)
        {
            AppLogger.Error("RecentPlaysView.Clear", "Failed to clear playback history", ex);
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer sv) return sv;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found is not null) return found;
        }
        return null;
    }
}
