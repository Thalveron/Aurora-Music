using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Settings;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Library;

/// <summary>
/// One flat catalogue page (local, server, favorites, playlist). All tabs share the same
/// PageHeader, filter box, SongRow and CoverFrame; no page defines its own background.
/// </summary>
public sealed partial class CollectionView : UserControl, ITrackRatingConsumer
{
    public void ApplyTrackRating(string trackKey, int rating)
    {
        if (string.IsNullOrWhiteSpace(trackKey)) return;
        var clamped = Math.Clamp(rating, 0, 5);
        static void Patch(IEnumerable<TrackDto>? list, string key, int value)
        {
            if (list is null) return;
            foreach (var item in list)
            {
                if (string.Equals(item.Key, key, StringComparison.Ordinal))
                {
                    item.UserRating = value;
                }
            }
        }
        Patch(_tracks, trackKey, clamped);
        Patch(_songs, trackKey, clamped);
        Patch(_visibleSongs, trackKey, clamped);
        Patch(_cachedServerAllTracks, trackKey, clamped);
        Patch(_cachedServerFavTracks, trackKey, clamped);
    }
    private BackendClient? _backend;
    private PlaybackSettingsStore? _settingsStore;
    private bool _settingsSubscribed;
    private bool _loadingMoreBatches;
    private BackendState? _latestState;
    private string _defaultSubtitle = "";
    private string _scope = "local";
    private string _playlist = "";
    private IReadOnlyList<TrackDto> _tracks = Array.Empty<TrackDto>();
    private List<TrackDto> _songs = new();
    private int _tab;
    private IReadOnlyList<ServerPlaylistDto> _serverPlaylists = Array.Empty<ServerPlaylistDto>();
    private IReadOnlyList<ServerRadioDto> _serverRadios = Array.Empty<ServerRadioDto>();
    private int _total;
    private string _sortMode = "default";
    private string _favoriteSource = "";
    private string _qualityFilter = "";
    private bool _loadingAllForQualityFilter;
    private bool _buildingSources;
    private bool _multiSelectMode;
    private bool _updatingSelectAll;
    private bool _pendingSilentRefresh;
    private bool _pendingBackendReadyLoad;
    private bool _hasLoadedOnce;
    private int _toastToken;
    private readonly HashSet<string> _selectedKeys = new();
    private string _openServerPlaylistAccount = "";
    private string _openServerPlaylistId = "";
    private string _openServerPlaylistName = "";
    private readonly HashSet<string> _hiddenColumns = new();
    private readonly Dictionary<string, int> _recommendationOrder = new(StringComparer.Ordinal);
    private int _filteredPlaylistsCount;
    private int _filteredRadiosCount;
    private const int ServerPlaylistsBatchSize = 36;
    private const int ServerRadiosBatchSize = 60;
    private Action? _appendMoreServerPlaylists;
    private Action? _appendMoreServerRadios;
    private bool _serverScrollHooked;
    private const int PageSize = 200;
    private bool _busy;
    private bool _standaloneServerPlaylist;
    private int _loadToken;
    private int _songRenderToken;
    private int _gridRenderToken;
    private int _tracksRevision;
    private int _playlistsRevision;
    private int _radiosRevision;
    private string _renderedSongsKey = "";
    private string _renderedAlbumsKey = "";
    private string _renderedArtistsKey = "";
    private string _renderedPlaylistsKey = "";
    private string _renderedRadiosKey = "";
    private IReadOnlyList<TrackDto>? _cachedServerAllTracks;
    private int _cachedServerAllTotal;
    private IReadOnlyList<TrackDto>? _cachedServerFavTracks;
    private int _cachedServerFavTotal;
    private bool _serverPlaylistsLoaded;
    private bool _serverRadiosLoaded;
    private CancellationTokenSource? _coverCts;
    private CoverCache? _covers;

    private sealed class CoverLoadBinding
    {
        public required TrackDto Track { get; init; }
        public required int RenderToken { get; init; }
        public long RowGeneration { get; init; }
        public bool IsGrid { get; init; }
        public bool Loading { get; set; }
        public long FailedTicks { get; set; }
    }

    private const long CoverFailureCooldownMs = 15_000;

    private sealed class SongRowSlot
    {
        public TrackDto? Track;
        public int Index;
        public long Generation;
        public CoverLoadBinding? CoverBinding;
        public bool DropAfter;
    }

    private bool IsPlaylistDetailView =>
        !string.IsNullOrEmpty(_playlist) || !string.IsNullOrEmpty(_openServerPlaylistId);

    private bool CanDragReorderPlaylist =>
        IsPlaylistDetailView
        && !_multiSelectMode
        && string.Equals(_sortMode, "default", StringComparison.Ordinal)
        && string.IsNullOrWhiteSpace(FilterBox.Text)
        && string.IsNullOrWhiteSpace(_qualityFilter);

    public string Scope => _scope;

    private double _pendingScroll = -1;
    private readonly System.Collections.ObjectModel.ObservableCollection<TrackDto> _visibleSongs = new();
    private string? _matchedCurrentTrackKey;
    private bool _isCurrentPlaying;
    private string _lastMatchTrackKey = "";
    private string _lastMatchTrackId = "";
    private int _lastMatchVersionsCount = -1;
    private string _lastMatchRenderKey = "";
    private bool _lastMatchPlaying;
    private bool _pendingLocateAfterBatchLoad;

    private IEnumerable<SongRow> RealizedSongRows()
    {
        for (var i = 0; i < _visibleSongs.Count; i++)
        {
            if (SongsList.ContainerFromIndex(i) is ListViewItem { ContentTemplateRoot: SongRow row })
            {
                yield return row;
            }
        }
    }

    public double CaptureScrollOffset()
    {
        if (SongsTableContainer.Visibility == Visibility.Visible) return FindScrollViewer(SongsList)?.VerticalOffset ?? 0;
        if (AlbumsGrid.Visibility == Visibility.Visible) return FindScrollViewer(AlbumsGrid)?.VerticalOffset ?? 0;
        if (ArtistsGrid.Visibility == Visibility.Visible) return FindScrollViewer(ArtistsGrid)?.VerticalOffset ?? 0;
        if (ServerPlaylistsScroll.Visibility == Visibility.Visible) return ServerPlaylistsScroll.VerticalOffset;
        if (ServerRadiosScroll.Visibility == Visibility.Visible) return ServerRadiosScroll.VerticalOffset;
        return 0;
    }

    public void RestoreScrollOffset(double offset)
    {
        if (offset <= 0) return;
        _pendingScroll = offset;
        Loaded -= RestoreScrollOnLoaded;
        Loaded += RestoreScrollOnLoaded;
        DispatcherQueue.TryEnqueue(ApplyPendingScroll);
    }

    private void RestoreScrollOnLoaded(object sender, RoutedEventArgs e) => ApplyPendingScroll();

    private void ApplyPendingScroll()
    {
        if (_pendingScroll < 0) return;
        var offset = _pendingScroll;
        _pendingScroll = -1;
        if (SongsTableContainer.Visibility == Visibility.Visible) FindScrollViewer(SongsList)?.ChangeView(null, offset, null, true);
        else if (AlbumsGrid.Visibility == Visibility.Visible) FindScrollViewer(AlbumsGrid)?.ChangeView(null, offset, null, true);
        else if (ArtistsGrid.Visibility == Visibility.Visible) FindScrollViewer(ArtistsGrid)?.ChangeView(null, offset, null, true);
        else if (ServerPlaylistsScroll.Visibility == Visibility.Visible) ServerPlaylistsScroll.ChangeView(null, offset, null, true);
        else if (ServerRadiosScroll.Visibility == Visibility.Visible) ServerRadiosScroll.ChangeView(null, offset, null, true);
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

    public event Action<string, string>? AlbumOpened;
    public event Action<string>? ArtistOpened;
    public event Action<int>? TabChanged;
    public event Action<string, string, string>? ServerPlaylistOpened;
    public event Func<Task<bool>>? PickAndAddFolderRequested;
    public event Action? BackRequested;
    public event Action<string, string>? PlaylistMutated;
    public event Action? PlaylistDeleted;

    public int CurrentTab => _tab;

    public void SetTabFromHistory(int tab)
    {
        if (tab == _tab && string.IsNullOrEmpty(_openServerPlaylistId)) return;
        SetTabInternal(tab, notifyHistory: false);
    }

    public CollectionView()
    {
        InitializeComponent();
        SongsList.ItemsSource = _visibleSongs;
        ThemedDialogs.ThemeCombo(SortBox);
        ThemedDialogs.ThemeCombo(FavoriteSourceBox);
        AlbumsGrid.ContainerContentChanging += Grid_ContainerContentChanging;
        ArtistsGrid.ContainerContentChanging += Grid_ContainerContentChanging;
        Loaded += CollectionView_Loaded;
        Unloaded += CollectionView_Unloaded;
    }

    private void CollectionView_Loaded(object sender, RoutedEventArgs e)
    {
        SongTableColumns.Changed -= OnGlobalColumnsChanged;
        SongTableColumns.Changed += OnGlobalColumnsChanged;
        SubscribeSettingsStore();
        ApplyColumns();
        EnsureActiveCoverCts();
        ResumeVisibleCovers();
    }

    private void CollectionView_Unloaded(object sender, RoutedEventArgs e)
    {
        SongTableColumns.Changed -= OnGlobalColumnsChanged;
        UnsubscribeSettingsStore();
        CancelPendingCovers();
    }

    public void AttachSettingsStore(PlaybackSettingsStore store)
    {
        if (ReferenceEquals(_settingsStore, store)) return;
        UnsubscribeSettingsStore();
        _settingsStore = store;
        if (IsLoaded) SubscribeSettingsStore();
    }

    private void SubscribeSettingsStore()
    {
        if (_settingsStore is null || _settingsSubscribed) return;
        _settingsStore.SettingsChanged += OnPlaybackSettingsChanged;
        _settingsSubscribed = true;
    }

    private void UnsubscribeSettingsStore()
    {
        if (_settingsStore is null || !_settingsSubscribed) return;
        _settingsStore.SettingsChanged -= OnPlaybackSettingsChanged;
        _settingsSubscribed = false;
    }

    private void OnPlaybackSettingsChanged(PlaybackSettingsDto settings, SettingsChangeKind kind)
    {
        if (!kind.HasFlag(SettingsChangeKind.LibraryView)) return;
        DispatcherQueue?.TryEnqueue(() =>
        {
            _ = ForceRefreshForVersionChangeAsync();
        });
    }

    public Task ForceRefreshForVersionChangeAsync()
    {
        _cachedServerAllTracks = Array.Empty<TrackDto>();
        _cachedServerAllTotal = 0;
        _cachedServerFavTracks = Array.Empty<TrackDto>();
        _cachedServerFavTotal = 0;
        _renderedSongsKey = "";
        _renderedAlbumsKey = "";
        _renderedArtistsKey = "";
        return RefreshAsync(silent: false, forceRebuild: true);
    }

    private void EnsureActiveCoverCts()
    {
        if (_coverCts is null || _coverCts.IsCancellationRequested)
        {
            CancelPendingCovers();
            _coverCts = new CancellationTokenSource();
        }
    }

    private CancellationToken ResetCoverCancellation()
    {
        CancelPendingCovers();
        _coverCts = new CancellationTokenSource();
        return _coverCts.Token;
    }

    private void CancelPendingCovers()
    {
        try { _coverCts?.Cancel(); } catch { }
        try { _coverCts?.Dispose(); } catch { }
        _coverCts = null;
    }

    private void Grid_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        try
        {
            if (args.InRecycleQueue) return;
            if (args.Item is AlbumCard card && card.Source is null)
            {
                if (card.Tag is CoverLoadBinding binding && _covers?.TryGetCached(binding.Track, 224) is { } cached)
                {
                    card.Source = cached;
                    card.EffectiveViewportChanged -= GridCard_EffectiveViewportChanged;
                    return;
                }
                DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    if (IsLoaded && card.Source is null) TriggerGridCardCover(card);
                });
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("CollectionView.Grid_ContainerContentChanging", "Container bind failed", ex);
        }
    }

    private readonly Dictionary<SongRow, SongRowSlot> _rowSlots = new();

    private void ResumeVisibleCovers()
    {
        EnsureActiveCoverCts();
        if (SongsTableContainer.Visibility == Visibility.Visible)
        {
            foreach (var row in RealizedSongRows())
            {
                if (_rowSlots.TryGetValue(row, out var slot)
                    && slot.Track is not null
                    && row.CoverSource is null
                    && row.IsLoaded)
                {
                    var binding = slot.CoverBinding;
                    if (binding is null || binding.RenderToken != _songRenderToken || binding.RowGeneration != slot.Generation)
                    {
                        binding = new CoverLoadBinding
                        {
                            Track = slot.Track,
                            RenderToken = _songRenderToken,
                            RowGeneration = slot.Generation,
                            IsGrid = false,
                        };
                        slot.CoverBinding = binding;
                    }
                    TriggerRowCover(row, slot, binding);
                }
            }
        }
        if (AlbumsGrid.Visibility == Visibility.Visible)
        {
            ResumeGridCovers(AlbumsGrid);
        }
        if (ArtistsGrid.Visibility == Visibility.Visible)
        {
            ResumeGridCovers(ArtistsGrid);
        }
    }

    private void ResumeGridCovers(GridView grid)
    {
        var count = grid.Items.Count;
        if (count == 0) return;
        var triggered = 0;
        if (grid.ItemsPanelRoot is ItemsWrapGrid wrap && wrap.FirstVisibleIndex >= 0 && wrap.LastVisibleIndex >= wrap.FirstVisibleIndex)
        {
            var start = Math.Max(0, wrap.FirstVisibleIndex - 6);
            var end = Math.Min(count - 1, wrap.LastVisibleIndex + 12);
            for (var i = start; i <= end; i++)
            {
                if (grid.Items[i] is AlbumCard card && card.Source is null)
                {
                    TriggerGridCardCover(card);
                    triggered++;
                }
            }
        }
        if (triggered == 0)
        {
            foreach (var card in grid.Items.OfType<AlbumCard>())
            {
                if (card.Source is null && card.IsLoaded) TriggerGridCardCover(card);
            }
        }
    }

    private void OnGlobalColumnsChanged(IReadOnlyCollection<string> hidden)
    {
        _hiddenColumns.Clear();
        foreach (var col in hidden) _hiddenColumns.Add(col);
        ApplyColumns();
    }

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

    public void RefreshLocalization()
    {
        if (_scope == "local")
        {
            Header.Title = LocalizationService.Get("Local music");
            _defaultSubtitle = LocalizationService.Get("Local subtitle");
        }
        else if (_scope == "server")
        {
            Header.Title = LocalizationService.Get("Music servers");
            if (_latestState is not null && string.IsNullOrEmpty(_openServerPlaylistId))
            {
                _defaultSubtitle = BuildServerSubtitle(_latestState);
            }
        }
        else if (_scope == "favorites")
        {
            Header.Title = LocalizationService.Get("Favorites");
            _defaultSubtitle = LocalizationService.Get("Favorites subtitle");
        }
        else if (_scope == "serverPlaylist")
        {
            _defaultSubtitle = T("服务器歌单", "Server playlist");
        }
        UpdateHeaderSubtitle();

        SongsTab.Content = LocalizationService.Get("Songs");
        AlbumsTab.Content = LocalizationService.Get("Albums");
        ArtistsTab.Content = LocalizationService.Get("Artists");
        RecommendationsTab.Content = LocalizationService.Get("Server discover");
        FavoritesTab.Content = LocalizationService.Get("Favorites");
        ServerPlaylistsTab.Content = LocalizationService.Get("Playlists");
        ServerRadiosTab.Content = LocalizationService.Get("Radio");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SongsTab, LocalizationService.Get("Songs"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(AlbumsTab, LocalizationService.Get("Albums"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ArtistsTab, LocalizationService.Get("Artists"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(RecommendationsTab, LocalizationService.Get("Server discover"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(FavoritesTab, LocalizationService.Get("Favorites"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ServerPlaylistsTab, LocalizationService.Get("Playlists"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ServerRadiosTab, LocalizationService.Get("Radio"));
        PlayAllButton.Content = LocalizationService.Get("Play all");
        LoadMoreButton.Content = LocalizationService.Get("Load more");
        ColumnsText.Text = T("列", "Columns");
        ToolTipService.SetToolTip(ColumnsButton, T("自定义显示列", "Customize columns"));
        ToolTipService.SetToolTip(MultiSelectButton, T("批量多选歌曲", "Select multiple songs"));
        ToolTipService.SetToolTip(BackButton, T("返回", "Back"));
        ToolTipService.SetToolTip(PlaylistMoreButton, T("歌单操作", "Playlist actions"));
        ToolTipService.SetToolTip(HeaderSelectAllCheck, T("全选 / 取消全选当前列表", "Select / deselect all"));
        FilterBox.PlaceholderText = LocalizationService.Get("Search in current list");
        ScanButton.Content = LocalizationService.Get("Scan folder");
        RefreshButton.RefreshLocalization();

        HeaderTitleText.Text = SongTableColumns.All[1].LocalizedLabel();
        HeaderArtistText.Text = SongTableColumns.All[2].LocalizedLabel();
        HeaderAlbumText.Text = SongTableColumns.All[3].LocalizedLabel();
        HeaderFormatText.Text = SongTableColumns.All[4].LocalizedLabel();
        ToolTipService.SetToolTip(HeaderFormatButton, T("按音质筛选", "Filter by quality"));
        ToolTipService.SetToolTip(QualityFilterClearButton, T("清除音质筛选", "Clear quality filter"));
        HeaderPlaysText.Text = SongTableColumns.All[5].LocalizedLabel();
        HeaderDurationText.Text = SongTableColumns.All[6].LocalizedLabel();
        HeaderFavoriteText.Text = SongTableColumns.All[7].LocalizedLabel();

        BatchAddToPlaylistText.Text = T("加入歌单", "Add to playlist");
        BatchRemovePlaylistText.Text = T("移除歌单", "Remove");
        BatchCancelButton.Content = T("取消", "Cancel");

        if (SortBox.Items.Count >= 6)
        {
            if (SortBox.Items[0] is ComboBoxItem c0) c0.Content = LocalizationService.Get("Default sort");
            if (SortBox.Items[1] is ComboBoxItem c1) c1.Content = LocalizationService.Get("Title");
            if (SortBox.Items[2] is ComboBoxItem c2) c2.Content = LocalizationService.Get("Artist");
            if (SortBox.Items[3] is ComboBoxItem c3) c3.Content = LocalizationService.Get("Album");
            if (SortBox.Items[4] is ComboBoxItem c4) c4.Content = LocalizationService.Get("Play count");
            if (SortBox.Items[5] is ComboBoxItem c5) c5.Content = LocalizationService.Get("Duration");
        }
        UpdateBatchBar();
        UpdateHeaderFormatIndicator();
        UpdateHeaderSubtitle();
        UpdateSongsFooter();
        LocateCurrentButton.RefreshLocalization();
    }

    public void Configure(BackendClient backend, string scope, string title, string subtitle,
        string playlist = "", bool showScan = false, bool showRefresh = false)
    {
        _backend = backend;
        _covers = CoverCache.For(backend);
        _scope = scope;
        _playlist = playlist;
        _qualityFilter = "";
        _defaultSubtitle = subtitle;
        Header.Title = title;
        RefreshLocalization();
        UpdateHeaderSubtitle();
        ScanButton.Visibility = showScan ? Visibility.Visible : Visibility.Collapsed;
        RefreshButton.Visibility = (showRefresh || scope == "playlist") ? Visibility.Visible : Visibility.Collapsed;
        BackButton.Visibility = scope == "playlist" ? Visibility.Visible : Visibility.Collapsed;
        PlaylistMoreButton.Visibility = scope == "playlist" ? Visibility.Visible : Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(SongsTab, "歌曲");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(AlbumsTab, "专辑");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ArtistsTab, "艺术家");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(RecommendationsTab, LocalizationService.Get("Server discover"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(FavoritesTab, "收藏");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ServerPlaylistsTab, "歌单");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ServerRadiosTab, "电台");
        RecommendationsTab.Visibility = scope == "server" ? Visibility.Visible : Visibility.Collapsed;
        FavoritesTab.Visibility = scope == "server" ? Visibility.Visible : Visibility.Collapsed;
        ServerPlaylistsTab.Visibility = scope == "server" ? Visibility.Visible : Visibility.Collapsed;
        ServerRadiosTab.Visibility = scope == "server" ? Visibility.Visible : Visibility.Collapsed;
        FavoriteSourceBox.Visibility = scope == "favorites" ? Visibility.Visible : Visibility.Collapsed;
        UpdateTabs();
        _ = LoadColumnsAsync();
        _ = RefreshAsync();
    }

    public void UpdateState(BackendState state)
    {
        _latestState = state;
        if (_scope == "server" && string.IsNullOrEmpty(_openServerPlaylistId))
        {
            _defaultSubtitle = BuildServerSubtitle(state);
            UpdateHeaderSubtitle();
            if (_total == 0 && _tab is not 4 and not 5)
            {
                EmptyText.Text = BuildServerEmptyText(state);
            }
        }
        if (_pendingBackendReadyLoad && _backend?.IsRunning == true)
        {
            OnBackendReady();
        }
        UpdatePlayingRowState(forceRecompute: false);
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
            || !string.Equals(_renderedSongsKey, _lastMatchRenderKey, StringComparison.Ordinal);

        if (!needsRecompute && isPlaying == _lastMatchPlaying)
        {
            return;
        }

        _lastMatchTrackKey = trackKey;
        _lastMatchTrackId = trackId;
        _lastMatchVersionsCount = versionsCount;
        _lastMatchRenderKey = _renderedSongsKey;
        _lastMatchPlaying = isPlaying;
        _isCurrentPlaying = isPlaying;

        var isSongList = _tab is 0 or 3;
        var matchedIdx = isSongList
            ? SongListLocator.FindPlayingTrackIndex(_visibleSongs, currentTrack)
            : -1;
        _matchedCurrentTrackKey = matchedIdx >= 0 ? _visibleSongs[matchedIdx].Key : null;

        for (var i = 0; i < _visibleSongs.Count; i++)
        {
            if (SongsList.ContainerFromIndex(i) is ListViewItem { ContentTemplateRoot: SongRow row })
            {
                row.SetPlayingState(i == matchedIdx, isPlaying);
            }
        }

        LocateCurrentButton.Visibility = isSongList && matchedIdx >= 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (_pendingLocateAfterBatchLoad && matchedIdx >= 0 && isSongList)
        {
            _pendingLocateAfterBatchLoad = false;
            SongListLocator.ScrollToCenter(SongsList, matchedIdx, estimatedItemHeight: 48.0);
        }
    }

    private async void LocateCurrentButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_tab is not 0 and not 3) return;
            var currentTrack = _latestState?.Track;
            if (currentTrack is null) return;

            var idx = SongListLocator.FindPlayingTrackIndex(_visibleSongs, currentTrack);
            if (idx >= 0)
            {
                SongListLocator.ScrollToCenter(SongsList, idx, estimatedItemHeight: 48.0);
                return;
            }

            if (_loadingMoreBatches)
            {
                _pendingLocateAfterBatchLoad = true;
                return;
            }

            if (_tracks.Count < _total && _backend is not null && !_busy)
            {
                await LoadRemainingBatchesForLocateAsync();
                idx = SongListLocator.FindPlayingTrackIndex(_visibleSongs, _latestState?.Track);
                if (idx >= 0 && IsLoaded)
                {
                    SongListLocator.ScrollToCenter(SongsList, idx, estimatedItemHeight: 48.0);
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("CollectionView.LocateCurrentButton_Click", $"Locate failed: {ex.Message}");
        }
    }

    private async Task LoadRemainingBatchesForLocateAsync()
    {
        if (_backend is null || _busy || _tracks.Count >= _total) return;
        _busy = true;
        _loadingMoreBatches = true;
        UpdateSongsFooter();
        try
        {
            var activeScope = _scope == "server" && _tab == 3 ? "serverFavorites" : _scope;
            const int batchSize = 2000;
            var all = new List<TrackDto>(_tracks);
            var loadedTotal = _total;
            var offset = all.Count;
            for (var p = 0; p < 60 && all.Count < loadedTotal; p++)
            {
                var nextPage = await _backend.RequestTracksAsync(activeScope, "", _playlist, offset, batchSize);
                if (!IsLoaded) return;
                loadedTotal = nextPage.Total;
                if (nextPage.Tracks.Count == 0) break;
                all.AddRange(nextPage.Tracks);
                offset += nextPage.Tracks.Count;
            }
            ApplyLoadedTracks(all, loadedTotal, preserveScroll: true, prevScroll: CaptureScrollOffset());
        }
        catch (Exception ex)
        {
            AppLogger.Warn("CollectionView.LoadRemainingBatchesForLocateAsync", $"Batch load failed: {ex.Message}");
        }
        finally
        {
            _busy = false;
            _loadingMoreBatches = false;
            UpdateSongsFooter();
        }
    }

    /// <summary>Called when the backend process becomes ready or sends its first state snapshot during cold start.</summary>
    public void OnBackendReady()
    {
        if (_backend is null || !_backend.IsRunning) return;
        if (!_pendingBackendReadyLoad && (_hasLoadedOnce || _busy)) return;
        _pendingBackendReadyLoad = false;
        _ = LoadColumnsAsync();
        _ = RefreshAsync(silent: _hasLoadedOnce);
    }

    private static string BuildServerSubtitle(BackendState state)
    {
        if (state.Accounts.Count == 0) return T("尚未连接音乐服务器", "No music server connected");
        var enabled = state.Accounts.Where(a => a.Enabled).ToList();
        var connected = enabled.Count(a => a.Status == "CONNECTED");
        var scanning = state.Scanning ? T(" · 正在扫描曲库…", " · Scanning library…") : "";
        return TF("已连接 {0}/{1} 个音乐服务器", "Connected {0}/{1} music servers", connected, enabled.Count) + scanning;
    }

    private static string BuildServerEmptyText(BackendState? state)
    {
        if (state is null || state.Accounts.Count == 0)
        {
            return T(
                "尚未添加音乐服务器，请先在“设置 → 服务器管理”中添加并连接服务器。",
                "No music server added yet. Add and connect one in Settings → Servers.");
        }
        var enabled = state.Accounts.Where(a => a.Enabled).ToList();
        if (enabled.Count == 0)
        {
            return T(
                "所有服务器账号均已停用，请在“设置 → 服务器管理”中启用。",
                "All server accounts are disabled. Enable one in Settings → Servers.");
        }
        if (state.Scanning || enabled.Any(a => a.Status == "CONNECTING"))
        {
            return T(
                "正在连接服务器并读取真实歌曲，请稍候…",
                "Connecting to server and loading tracks…");
        }
        var connected = enabled.Count(a => a.Status == "CONNECTED");
        if (connected == 0)
        {
            var err = enabled.Select(a => a.Error).FirstOrDefault(e => !string.IsNullOrWhiteSpace(e));
            return string.IsNullOrWhiteSpace(err)
                ? T("服务器连接失败，请检查地址、账号密码或网络后点击“刷新”。", "Server connection failed. Check address, credentials or network and click Refresh.")
                : T("服务器连接失败：", "Server connection failed: ") + err;
        }
        return T(
            "当前已连接服务器暂无歌曲，可点击右上角“刷新”重新扫描。",
            "No songs on the connected server yet. Click Refresh above to rescan.");
    }

    public void ConfigureServerPlaylist(BackendClient backend, string account, string id, string name)
    {
        _backend = backend;
        _covers = CoverCache.For(backend);
        _scope = "serverPlaylist";
        _playlist = "";
        _standaloneServerPlaylist = true;
        _openServerPlaylistAccount = account;
        _openServerPlaylistId = id;
        _openServerPlaylistName = name;
        _defaultSubtitle = T("服务器歌单", "Server playlist");
        Header.Title = name;
        RefreshLocalization();
        UpdateHeaderSubtitle();
        ScanButton.Visibility = Visibility.Collapsed;
        RefreshButton.Visibility = Visibility.Visible;
        BackButton.Visibility = Visibility.Visible;
        PlaylistMoreButton.Visibility = Visibility.Visible;
        RecommendationsTab.Visibility = Visibility.Collapsed;
        FavoritesTab.Visibility = Visibility.Collapsed;
        ServerPlaylistsTab.Visibility = Visibility.Collapsed;
        ServerRadiosTab.Visibility = Visibility.Collapsed;
        FavoriteSourceBox.Visibility = Visibility.Collapsed;
        _tab = 0;
        UpdateTabs();
        _ = LoadColumnsAsync();
        _ = RefreshAsync();
    }

    public async Task RefreshAsync(bool silent = false, bool forceRebuild = false,
        bool forceServerRefresh = false, bool throwOnError = false)
    {
        if (_backend is null) return;
        if (!_backend.IsRunning)
        {
            _pendingBackendReadyLoad = true;
            if (!silent && !_hasLoadedOnce)
            {
                LoadingRing.IsActive = true;
                EmptyText.Text = _scope == "server"
                    ? T("正在连接服务器并读取真实歌曲，请稍候…", "Connecting to server and loading tracks…")
                    : T("正在启动音频引擎并加载曲库，请稍候…", "Starting audio engine and loading library…");
                EmptyText.Visibility = Visibility.Visible;
            }
            AppLogger.Diag("CollectionView.RefreshAsync", $"Deferred scope={_scope} tab={_tab} until backend is ready");
            return;
        }
        if (silent && !forceRebuild && _multiSelectMode)
        {
            _pendingSilentRefresh = true;
            return;
        }
        var token = ++_loadToken;
        _pendingBackendReadyLoad = false;
        _busy = true;
        _loadingMoreBatches = false;
        if (!silent)
        {
            LoadingRing.IsActive = true;
            EmptyText.Visibility = Visibility.Collapsed;
        }
        try
        {
            if ((_scope == "server" || _scope == "serverPlaylist") && !string.IsNullOrEmpty(_openServerPlaylistId))
            {
                var playlistPage = await _backend.RequestServerPlaylistTracksAsync(
                    _openServerPlaylistAccount, _openServerPlaylistId, refresh: forceServerRefresh);
                if (token != _loadToken) return;
                if (silent && !forceRebuild && TracksEqual(_tracks, _total, playlistPage.Tracks, playlistPage.Total)) return;
                var scroll = silent && !forceRebuild ? CaptureScrollOffset() : 0;
                _tracks = playlistPage.Tracks;
                _total = playlistPage.Total;
                _tracksRevision++;
                _hasLoadedOnce = true;
                if (forceRebuild)
                {
                    _renderedSongsKey = "";
                    _renderedAlbumsKey = "";
                    _renderedArtistsKey = "";
                }
                Build();
                if (silent && !forceRebuild && scroll > 0) RestoreScrollOffset(scroll);
                return;
            }
            if (_scope == "server" && _tab == 4)
            {
                await LoadServerPlaylistsAsync(silent, forceRebuild, throwOnError);
                return;
            }
            if (_scope == "server" && _tab == 5)
            {
                await LoadServerRadiosAsync(throwOnError);
                return;
            }
            var activeScope = _scope == "server" && _tab == 3 ? "serverFavorites" : _scope;
            const int batchSize = 2000;
            var page = await _backend.RequestTracksAsync(activeScope, "", _playlist, 0, batchSize);
            if (token != _loadToken) return;
            var loadedTotal = page.Total;
            var all = new List<TrackDto>(Math.Max(loadedTotal, page.Tracks.Count));
            all.AddRange(page.Tracks);

            var prevScroll = silent && !forceRebuild ? CaptureScrollOffset() : 0;
            if (all.Count < loadedTotal)
            {
                // Render the first batch immediately with a clear loading footer, then stream remaining batches.
                _loadingMoreBatches = true;
                ApplyLoadedTracks(all.ToList(), loadedTotal, preserveScroll: silent && !forceRebuild, prevScroll: prevScroll);
                var offset = all.Count;
                for (var p = 0; p < 60 && all.Count < loadedTotal; p++)
                {
                    var nextPage = await _backend.RequestTracksAsync(activeScope, "", _playlist, offset, batchSize);
                    if (token != _loadToken) return;
                    loadedTotal = nextPage.Total;
                    if (nextPage.Tracks.Count == 0) break;
                    all.AddRange(nextPage.Tracks);
                    offset += nextPage.Tracks.Count;
                }
                _loadingMoreBatches = false;
                ApplyLoadedTracks(all, loadedTotal, preserveScroll: true, prevScroll: CaptureScrollOffset());
                return;
            }

            if (silent && !forceRebuild && TracksEqual(_tracks, _total, all, loadedTotal))
            {
                UpdateSongsFooter();
                return;
            }
            if (forceRebuild)
            {
                _renderedSongsKey = "";
                _renderedAlbumsKey = "";
                _renderedArtistsKey = "";
            }
            ApplyLoadedTracks(all, loadedTotal, preserveScroll: silent && !forceRebuild, prevScroll: prevScroll);
        }
        catch (Exception ex)
        {
            if (token != _loadToken) return;
            _loadingMoreBatches = false;
            if (ex is System.IO.IOException && !_backend.IsRunning)
            {
                _pendingBackendReadyLoad = true;
                AppLogger.Diag("CollectionView.RefreshAsync", $"Backend not ready yet for scope={_scope}: {ex.Message}");
                if (!silent && !_hasLoadedOnce)
                {
                    EmptyText.Text = _scope == "server"
                        ? T("正在连接服务器并读取真实歌曲，请稍候…", "Connecting to server and loading tracks…")
                        : T("正在启动音频引擎并加载曲库，请稍候…", "Starting audio engine and loading library…");
                    EmptyText.Visibility = Visibility.Visible;
                }
                if (throwOnError) throw;
                return;
            }
            AppLogger.Warn("CollectionView.RefreshAsync", $"Failed loading scope={_scope} tab={_tab}", ex);
            if (!silent && _tracks.Count == 0)
            {
                EmptyText.Text = LocalizationService.Get("Refresh failed: ") + ex.Message;
                EmptyText.Visibility = Visibility.Visible;
            }
            if (throwOnError) throw;
        }
        finally
        {
            if (token == _loadToken)
            {
                _busy = false;
                _loadingMoreBatches = false;
                LoadingRing.IsActive = _pendingBackendReadyLoad && !_hasLoadedOnce;
                UpdateSongsFooter();
            }
        }
    }

    private void ApplyLoadedTracks(IReadOnlyList<TrackDto> loadedTracks, int loadedTotal, bool preserveScroll, double prevScroll)
    {
        _tracks = loadedTracks;
        _total = loadedTotal;
        _tracksRevision++;
        if (_scope == "server")
        {
            if (_tab == 3)
            {
                _cachedServerFavTracks = _tracks;
                _cachedServerFavTotal = _total;
            }
            else
            {
                _cachedServerAllTracks = _tracks;
                _cachedServerAllTotal = _total;
            }
        }
        _hasLoadedOnce = true;
        if (_scope == "favorites") BuildFavoriteSources();
        Build();
        if (preserveScroll && prevScroll > 0) RestoreScrollOffset(prevScroll);
        else if (!preserveScroll) RestoreScrollOffset(0);
    }

    private static bool TracksEqual(IReadOnlyList<TrackDto> a, int totalA, IReadOnlyList<TrackDto> b, int totalB)
    {
        if (totalA != totalB || a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            var x = a[i];
            var y = b[i];
            if (x.Key != y.Key || x.Title != y.Title || x.Artist != y.Artist || x.Album != y.Album
                || x.IsFavorite != y.IsFavorite || x.PlayCount != y.PlayCount || x.CoverId != y.CoverId
                || x.Tier != y.Tier || x.Format != y.Format || x.SamplingRate != y.SamplingRate || x.BitDepth != y.BitDepth)
            {
                return false;
            }
        }
        return true;
    }

    private void BuildFavoriteSources()
    {
        _buildingSources = true;
        FavoriteSourceBox.Items.Clear();
        FavoriteSourceBox.Items.Add(new ComboBoxItem { Content = LocalizationService.Get("All sources"), Tag = "" });
        FavoriteSourceBox.Items.Add(new ComboBoxItem { Content = LocalizationService.Get("Local only"), Tag = "local" });
        FavoriteSourceBox.Items.Add(new ComboBoxItem { Content = LocalizationService.Get("Server only"), Tag = "server" });
        FavoriteSourceBox.Items.Add(new ComboBoxItem { Content = LocalizationService.Get("Online music"), Tag = "plugin" });
        FavoriteSourceBox.SelectedIndex = 0;
        foreach (var item in FavoriteSourceBox.Items.OfType<ComboBoxItem>())
        {
            if (item.Tag as string == _favoriteSource)
            {
                FavoriteSourceBox.SelectedItem = item;
                break;
            }
        }
        _buildingSources = false;
    }

    private void FavoriteSource_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_buildingSources) return;
        _favoriteSource = (FavoriteSourceBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        Build();
    }

    private static bool IsPlaceholderMeta(string? raw)
    {
        var s = raw?.Trim() ?? "";
        return s.Length == 0
            || s.Equals("[Unknown Artist]", StringComparison.OrdinalIgnoreCase)
            || s.Equals("[Unknown Album]", StringComparison.OrdinalIgnoreCase)
            || s.Equals("Unknown Artist", StringComparison.OrdinalIgnoreCase)
            || s.Equals("Unknown Album", StringComparison.OrdinalIgnoreCase)
            || s.Equals("None", StringComparison.OrdinalIgnoreCase);
    }

    private static string DisplayMeta(string? raw) => IsPlaceholderMeta(raw) ? "-" : raw!.Trim();

    private void EnsureRecommendationOrder(IReadOnlyList<TrackDto> tracks)
    {
        if (_recommendationOrder.Count > 0 && tracks.All(t => _recommendationOrder.ContainsKey(t.Key))) return;
        var rng = new Random();
        foreach (var track in tracks)
        {
            if (!_recommendationOrder.ContainsKey(track.Key))
            {
                _recommendationOrder[track.Key] = rng.Next();
            }
        }
    }

    private void Build()
    {
        var query = FilterBox.Text.Trim();
        var filtered = string.IsNullOrEmpty(query)
            ? _tracks.ToList()
            : _tracks.Where(t =>
                t.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.Artist.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.AlbumArtist.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                t.Album.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        if (!string.IsNullOrEmpty(_favoriteSource))
        {
            filtered = _favoriteSource switch
            {
                "local" => filtered.Where(t => t.IsLocal).ToList(),
                "server" => filtered.Where(t => t.IsServer).ToList(),
                "plugin" => filtered.Where(t => t.IsPlugin).ToList(),
                _ => filtered.Where(t => t.Source == _favoriteSource).ToList(),
            };
        }
        if (!string.IsNullOrEmpty(_qualityFilter))
        {
            filtered = filtered.Where(t => TrackFormatters.MatchesQualityFilter(t, _qualityFilter)).ToList();
        }
        filtered = _sortMode switch
        {
            "title" => filtered.OrderBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase).ToList(),
            "artist" => filtered.OrderBy(t => IsPlaceholderMeta(t.Artist) ? 1 : 0)
                .ThenBy(t => t.Artist, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase).ToList(),
            "album" => filtered.OrderBy(t => IsPlaceholderMeta(t.Album) ? 1 : 0)
                .ThenBy(t => t.Album, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase).ToList(),
            "plays" => filtered.OrderByDescending(t => t.PlayCount)
                .ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase).ToList(),
            "duration" => filtered.OrderBy(t => t.DurationMs)
                .ThenBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase).ToList(),
            _ => filtered,
        };
        if (_tab == 6)
        {
            EnsureRecommendationOrder(filtered);
            filtered = filtered.OrderBy(t => _recommendationOrder.TryGetValue(t.Key, out var order) ? order : int.MaxValue).ToList();
        }
        _songs = filtered;

        var isSongList = _tab is 0 or 3;
        SongsTableContainer.Visibility = isSongList ? Visibility.Visible : Visibility.Collapsed;
        ColumnsButton.Visibility = isSongList ? Visibility.Visible : Visibility.Collapsed;
        MultiSelectButton.Visibility = isSongList ? Visibility.Visible : Visibility.Collapsed;
        SortBox.Visibility = _tab is 4 or 5 ? Visibility.Collapsed : Visibility.Visible;
        if (!isSongList && _multiSelectMode)
        {
            _multiSelectMode = false;
            _selectedKeys.Clear();
        }
        AlbumsGrid.Visibility = _tab is 1 or 6 ? Visibility.Visible : Visibility.Collapsed;
        ArtistsGrid.Visibility = _tab == 2 ? Visibility.Visible : Visibility.Collapsed;
        ServerPlaylistsScroll.Visibility = _tab == 4 ? Visibility.Visible : Visibility.Collapsed;
        ServerRadiosScroll.Visibility = _tab == 5 ? Visibility.Visible : Visibility.Collapsed;
        PlayAllButton.Visibility = _tab is 4 or 5 ? Visibility.Collapsed : Visibility.Visible;
        PlayAllButton.IsEnabled = filtered.Count > 0;
        LoadMoreButton.Visibility = Visibility.Collapsed;
        if (_tab == 4)
        {
            var plKey = $"{_playlistsRevision}|{query}";
            if (_renderedPlaylistsKey != plKey)
            {
                BuildServerPlaylists();
                _renderedPlaylistsKey = plKey;
            }
            else
            {
                EmptyText.Visibility = _filteredPlaylistsCount == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            UpdateHeaderSubtitle();
            UpdateBatchBar();
            return;
        }
        if (_tab == 5)
        {
            var rdKey = $"{_radiosRevision}|{query}";
            if (_renderedRadiosKey != rdKey)
            {
                BuildServerRadios();
                _renderedRadiosKey = rdKey;
            }
            else
            {
                EmptyText.Visibility = _filteredRadiosCount == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            UpdateHeaderSubtitle();
            UpdateBatchBar();
            return;
        }
        UpdateHeaderSubtitle();
        UpdateBatchBar();
        EmptyText.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = _total == 0
            ? (_scope == "server"
                ? (_tab == 3 ? LocalizationService.Get("Favorites empty hint") : BuildServerEmptyText(_latestState))
                : _scope == "favorites"
                    ? LocalizationService.Get("Favorites empty hint")
                    : _scope is "playlist" or "serverPlaylist"
                        ? "这个歌单里还没有歌曲。"
                        : _scope == "local"
                            ? LocalizationService.Get("Local empty hint")
                            : "这里还没有歌曲。可在设置中扫描音乐文件夹或连接服务器。")
            : (!string.IsNullOrEmpty(_qualityFilter) && string.IsNullOrEmpty(query)
                ? T("没有符合所选音质的歌曲。", "No songs match the selected quality")
                : "没有匹配的歌曲。");

        var dataKey = $"{_tracksRevision}|{_sortMode}|{_favoriteSource}|{_qualityFilter}|{query}|{_multiSelectMode}|{string.Join(",", _hiddenColumns)}";
        switch (_tab)
        {
            case 1:
            case 6:
            {
                var albumKey = $"{dataKey}|rec={_tab == 6}";
                if (_renderedAlbumsKey != albumKey)
                {
                    BuildAlbums(filtered);
                    _renderedAlbumsKey = albumKey;
                }
                else
                {
                    EnsureActiveCoverCts();
                    DispatcherQueue?.TryEnqueue(ResumeVisibleCovers);
                }
                break;
            }
            case 2:
                if (_renderedArtistsKey != dataKey)
                {
                    BuildArtists(filtered);
                    _renderedArtistsKey = dataKey;
                }
                else
                {
                    EnsureActiveCoverCts();
                    DispatcherQueue?.TryEnqueue(ResumeVisibleCovers);
                }
                break;
            default:
                if (_renderedSongsKey != dataKey)
                {
                    BuildSongs(filtered, dataKey);
                }
                else
                {
                    EnsureActiveCoverCts();
                    DispatcherQueue?.TryEnqueue(ResumeVisibleCovers);
                    UpdatePlayingRowState(forceRecompute: true);
                }
                break;
        }
    }

    private void BuildSongs(IReadOnlyList<TrackDto> tracks, string renderKey)
    {
        ++_songRenderToken;
        _renderedSongsKey = renderKey;
        ResetCoverCancellation();
        ApplyHeaderColumns();
        foreach (var slot in _rowSlots.Values)
        {
            slot.Generation++;
            slot.CoverBinding = null;
        }
        _visibleSongs.Clear();
        for (var i = 0; i < tracks.Count; i++)
        {
            _visibleSongs.Add(tracks[i]);
        }
        UpdateBatchBar();
        UpdateHeaderFormatIndicator();
        UpdateHeaderSubtitle();
        UpdateSongsFooter();
        UpdatePlayingRowState(forceRecompute: true);
    }

    private void UpdateSongsFooter()
    {
        if (SongsFooterPanel is null || SongsFooterText is null || SongsFooterRing is null) return;
        var isSongList = _tab is 0 or 3;
        if (!isSongList || (_songs.Count == 0 && !_loadingMoreBatches))
        {
            SongsFooterRing.IsActive = false;
            SongsFooterRing.Visibility = Visibility.Collapsed;
            SongsFooterPanel.Visibility = Visibility.Collapsed;
            return;
        }
        var totalDisplay = Math.Max(_total, _songs.Count);
        if (_loadingMoreBatches && _tracks.Count < totalDisplay)
        {
            SongsFooterRing.Visibility = Visibility.Visible;
            SongsFooterRing.IsActive = true;
            SongsFooterText.Text = TF("正在加载更多…（已显示 {0} / {1} 首）", "Loading more… ({0} / {1} shown)", _songs.Count, totalDisplay);
        }
        else
        {
            SongsFooterRing.IsActive = false;
            SongsFooterRing.Visibility = Visibility.Collapsed;
            SongsFooterText.Text = TF("已显示 {0} / {1} 首", "Showing {0} / {1} songs", _songs.Count, totalDisplay);
        }
        SongsFooterPanel.Visibility = Visibility.Visible;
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
                WireSongRowHandlers(row, slot);
            }

            if (args.InRecycleQueue)
            {
                slot.Generation++;
                slot.Track = null;
                slot.CoverBinding = null;
                row.ResetForRecycle();
                return;
            }

            if (args.Item is not TrackDto track) return;
            BindSongRowInPlace(row, slot, track, args.ItemIndex, _songRenderToken);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("CollectionView.SongsList_ContainerContentChanging", "Song row bind failed", ex);
        }
    }

    private void WireSongRowHandlers(SongRow row, SongRowSlot slot)
    {
        row.Loaded += (_, _) =>
        {
            if (slot.Track is not null && row.CoverSource is null && row.IsLoaded && slot.CoverBinding is { } pending)
            {
                TriggerRowCover(row, slot, pending);
            }
        };
        row.Invoked += async (_, _) =>
        {
            if (slot.Track is not { } currentTrack) return;
            if (currentTrack.IsUnavailable)
            {
                var hint = string.Equals(currentTrack.UnavailableReason, "missing_file", StringComparison.Ordinal)
                    ? LocalizationService.Get("Unavailable local file hint")
                    : LocalizationService.Get("Unavailable server offline hint");
                Aurora.WinUI.App.Main?.ShowGlobalToast(hint, InfoBarSeverity.Warning);
                return;
            }
            try { await PlayTrackAsync(currentTrack.Key, slot.Index); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { AppLogger.Warn("CollectionView.Play", ex.Message); }
        };
        row.SelectionToggled += (_, selected) =>
        {
            if (slot.Track is not { } currentTrack) return;
            if (selected) _selectedKeys.Add(currentTrack.Key);
            else _selectedKeys.Remove(currentTrack.Key);
            UpdateBatchBar();
        };
        row.FavoriteToggled += async (_, _) =>
        {
            if (_backend is null || slot.Track is not { } currentTrack) return;
            var prevFav = row.IsFavorite;
            var nextFav = !prevFav;
            var removeIndex = _visibleSongs.IndexOf(currentTrack);
            ApplyFavoriteOptimistic(row, slot, currentTrack, nextFav);
            try
            {
                await _backend.ToggleFavoriteAsync(currentTrack.Key);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("CollectionView.Favorite", ex.Message);
                currentTrack.IsFavorite = prevFav;
                if (ReferenceEquals(slot.Track, currentTrack))
                {
                    row.IsFavorite = prevFav;
                }
                if (!nextFav && (_scope == "favorites" || (_scope == "server" && _tab == 3)))
                {
                    var restoreList = _tracks.ToList();
                    if (!restoreList.Any(t => t.Key == currentTrack.Key))
                    {
                        var insertAt = Math.Clamp(removeIndex, 0, restoreList.Count);
                        restoreList.Insert(insertAt, currentTrack);
                        _tracks = restoreList;
                        _songs.Insert(Math.Clamp(removeIndex, 0, _songs.Count), currentTrack);
                        _total++;
                        _visibleSongs.Insert(Math.Clamp(removeIndex, 0, _visibleSongs.Count), currentTrack);
                        EmptyText.Visibility = Visibility.Collapsed;
                        UpdateHeaderSubtitle();
                    }
                }
                _ = ShowToastAsync(T("收藏操作失败，已恢复", "Favorite update failed"));
            }
        };
        row.DragStarting += (_, e) =>
        {
            if (!CanDragReorderPlaylist || slot.Track is not { } currentTrack)
            {
                e.Cancel = true;
                return;
            }
            var fromIndex = _visibleSongs.IndexOf(currentTrack);
            if (fromIndex < 0)
            {
                e.Cancel = true;
                return;
            }
            row.SetDragging(true);
            e.Data.SetText($"{fromIndex}|{currentTrack.Key}");
            e.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
        };
        row.DropCompleted += (_, _) =>
        {
            row.SetDragging(false);
        };
        row.DragOver += (_, e) =>
        {
            if (!CanDragReorderPlaylist || slot.Track is null)
            {
                e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.None;
                return;
            }
            e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
            var pos = e.GetPosition(row);
            var after = pos.Y >= row.ActualHeight * 0.5;
            slot.DropAfter = after;
            row.SetDropIndicator(showTop: !after, showBottom: after);
        };
        row.DragLeave += (_, _) =>
        {
            row.SetDropIndicator(false, false);
        };
        row.Drop += async (_, e) =>
        {
            row.SetDropIndicator(false, false);
            try
            {
                if (!CanDragReorderPlaylist || _backend is null || slot.Track is not { } targetTrack) return;
                if (!e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text)) return;
                var raw = await e.DataView.GetTextAsync();
                var sep = raw.IndexOf('|');
                var idxPart = sep >= 0 ? raw[..sep] : raw;
                if (!int.TryParse(idxPart, out var from) || from < 0 || from >= _visibleSongs.Count) return;
                var targetIndex = _visibleSongs.IndexOf(targetTrack);
                if (targetIndex < 0) return;
                var insertAt = slot.DropAfter ? targetIndex + 1 : targetIndex;
                var dest = from < insertAt ? insertAt - 1 : insertAt;
                dest = Math.Clamp(dest, 0, _visibleSongs.Count - 1);
                if (from == dest) return;
                e.Handled = true;
                await CommitPlaylistReorderAsync(from, dest);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("CollectionView.Drop", ex.Message);
            }
        };
        row.ContextRequested += (_, ctxArgs) =>
        {
            if (_backend is null || slot.Track is not { } currentTrack) return;
            var xamlRoot = row.XamlRoot ?? XamlRoot;
            if (xamlRoot is null) return;
            var actions = BuildTrackContextFlyout(row, slot, currentTrack, xamlRoot);
            if (ctxArgs.TryGetPosition(row, out var pt))
            {
                actions.ShowAt(row, new FlyoutShowOptions { Position = pt });
            }
            else
            {
                actions.ShowAt(row);
            }
            ctxArgs.Handled = true;
        };
    }

    private void ApplyFavoriteOptimistic(SongRow row, SongRowSlot slot, TrackDto track, bool nextFav)
    {
        track.IsFavorite = nextFav;
        if (ReferenceEquals(slot.Track, track))
        {
            row.IsFavorite = nextFav;
        }
        if (!nextFav && (_scope == "favorites" || (_scope == "server" && _tab == 3)))
        {
            _tracks = _tracks.Where(t => t.Key != track.Key).ToList();
            _songs.RemoveAll(t => t.Key == track.Key);
            _total = Math.Max(0, _total - 1);
            _visibleSongs.Remove(track);
            UpdateHeaderSubtitle();
            if (_visibleSongs.Count == 0)
            {
                EmptyText.Text = LocalizationService.Get("Favorites empty hint");
                EmptyText.Visibility = Visibility.Visible;
            }
        }
    }

    private MenuFlyout BuildTrackContextFlyout(SongRow row, SongRowSlot slot, TrackDto track, XamlRoot xamlRoot)
    {
        var actions = TrackActions.Build(_backend!, track, xamlRoot, onFavoriteToggled: () =>
        {
            if (ReferenceEquals(slot.Track, track)) row.AnimateFavoritePop();
            ApplyFavoriteOptimistic(row, slot, track, !track.IsFavorite);
        });
        var select = new MenuFlyoutItem { Text = _selectedKeys.Contains(track.Key) ? "取消选择" : "选择此歌曲" };
        select.Click += (_, _) =>
        {
            if (!_multiSelectMode) SetMultiSelectMode(true);
            if (!_selectedKeys.Remove(track.Key)) _selectedKeys.Add(track.Key);
            var isNowSelected = _selectedKeys.Contains(track.Key);
            if (ReferenceEquals(slot.Track, track)) row.IsSelected = isNowSelected;
            select.Text = isNowSelected ? "取消选择" : "选择此歌曲";
            UpdateBatchBar();
        };
        if (!string.IsNullOrEmpty(_playlist))
        {
            var playlistIndex = _tracks.ToList().IndexOf(track);
            if (playlistIndex > 0)
            {
                var up = new MenuFlyoutItem { Text = "上移" };
                up.Click += async (_, _) =>
                {
                    try
                    {
                        await _backend!.MoveInPlaylistAsync(_playlist, track.Key, playlistIndex - 1);
                        await RefreshAsync();
                    }
                    catch (Exception ex) { AppLogger.Warn("CollectionView.MoveUp", ex.Message); }
                };
                actions.Items.Add(up);
            }
            if (playlistIndex >= 0 && playlistIndex < _tracks.Count - 1)
            {
                var down = new MenuFlyoutItem { Text = "下移" };
                down.Click += async (_, _) =>
                {
                    try
                    {
                        await _backend!.MoveInPlaylistAsync(_playlist, track.Key, playlistIndex + 1);
                        await RefreshAsync();
                    }
                    catch (Exception ex) { AppLogger.Warn("CollectionView.MoveDown", ex.Message); }
                };
                actions.Items.Add(down);
            }
            var removeLocal = new MenuFlyoutItem { Text = "从歌单移除" };
            removeLocal.Click += async (_, _) =>
            {
                try
                {
                    await _backend!.RemoveFromPlaylistAsync(_playlist, new[] { track.Key });
                    await RefreshAsync();
                    PlaylistMutated?.Invoke("", "");
                }
                catch (Exception ex) { AppLogger.Warn("CollectionView.RemoveFromLocalPlaylist", ex.Message); }
            };
            actions.Items.Add(removeLocal);
        }
        if (!string.IsNullOrEmpty(_openServerPlaylistId))
        {
            var sourceIndex = _tracks.ToList().IndexOf(track);
            var removeServer = new MenuFlyoutItem { Text = "从服务器歌单移除" };
            removeServer.Click += async (_, _) =>
            {
                try
                {
                    await _backend!.EditServerPlaylistAsync(_openServerPlaylistAccount,
                        _openServerPlaylistId, "removeSong", index: sourceIndex);
                    await OpenServerPlaylistAsync(_openServerPlaylistAccount,
                        _openServerPlaylistId, _openServerPlaylistName);
                    PlaylistMutated?.Invoke(_openServerPlaylistAccount, _openServerPlaylistId);
                }
                catch (Exception ex) { AppLogger.Warn("CollectionView.RemoveFromServerPlaylist", ex.Message); }
            };
            actions.Items.Add(removeServer);
        }
        actions.Items.Add(new MenuFlyoutSeparator());
        actions.Items.Add(select);
        return actions;
    }

    private void BindSongRowInPlace(SongRow row, SongRowSlot slot, TrackDto track, int index, int renderToken)
    {
        slot.Generation++;
        slot.Track = track;
        slot.Index = index;
        slot.CoverBinding = null;

        row.Tag = track.Key;
        row.SelectionMode = _multiSelectMode;
        row.ReorderEnabled = CanDragReorderPlaylist;
        row.IsSelected = _multiSelectMode && _selectedKeys.Contains(track.Key);
        row.Index = (index + 1).ToString();
        row.Title = string.IsNullOrWhiteSpace(track.Title) ? "未知曲目" : track.Title;
        row.Artist = DisplayMeta(track.Artist);
        row.Album = DisplayMeta(track.Album);
        row.ApplyQualityBadge(track);
        row.SetUnavailableState(track.UnavailableReason);
        row.PlayCountLabel = FormatPlayCount(track);
        row.IsFavorite = track.IsFavorite;
        row.Duration = TrackFormatters.FormatDuration(track.DurationMs);
        row.ShowBottomDivider = false;
        row.ApplyTableColumns(_hiddenColumns);
        row.SetPlayingState(
            isCurrent: !string.IsNullOrEmpty(_matchedCurrentTrackKey)
                && string.Equals(track.Key, _matchedCurrentTrackKey, StringComparison.Ordinal),
            isPlaying: _isCurrentPlaying);

        if (_covers is not null)
        {
            if (_covers.TryGetCached(track, 72) is { } cachedCover)
            {
                row.CoverSource = cachedCover;
            }
            else
            {
                row.CoverSource = null;
                var rowBinding = new CoverLoadBinding
                {
                    Track = track,
                    RenderToken = renderToken,
                    RowGeneration = slot.Generation,
                    IsGrid = false,
                };
                slot.CoverBinding = rowBinding;
                // Defer async cover fetch out of ListView::MeasureOverride / ContainerContentChanging
                // so no IPC, lock, or STA wait can ever re-enter XAML layout and trigger 0xC000027B.
                DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    if (IsLoaded && row.IsLoaded && ReferenceEquals(slot.CoverBinding, rowBinding))
                    {
                        TriggerRowCover(row, slot, rowBinding);
                    }
                });
            }
        }
        else
        {
            row.CoverSource = null;
        }
    }

    private async Task CommitPlaylistReorderAsync(int from, int dest)
    {
        if (_backend is null || from == dest || from < 0 || dest < 0 || from >= _visibleSongs.Count || dest >= _visibleSongs.Count)
        {
            return;
        }
        var previousOrder = _tracks.ToList();
        _visibleSongs.Move(from, dest);
        var updated = _visibleSongs.ToList();
        _tracks = updated;
        _songs = updated;
        _tracksRevision++;
        for (var i = 0; i < _visibleSongs.Count; i++)
        {
            if (SongsList.ContainerFromIndex(i) is ListViewItem { ContentTemplateRoot: SongRow realizedRow } &&
                _rowSlots.TryGetValue(realizedRow, out var realizedSlot))
            {
                realizedSlot.Index = i;
                realizedRow.Index = (i + 1).ToString();
            }
        }
        UpdatePlayingRowState(forceRecompute: true);
        try
        {
            if (!string.IsNullOrEmpty(_playlist))
            {
                await _backend.MovePlaylistSongAsync(_playlist, from, dest);
            }
            else if (!string.IsNullOrEmpty(_openServerPlaylistId))
            {
                var songIds = updated.Select(t => t.Id).Where(id => !string.IsNullOrWhiteSpace(id)).ToList();
                await _backend.ReorderServerPlaylistAsync(
                    _openServerPlaylistAccount,
                    _openServerPlaylistId,
                    _openServerPlaylistName,
                    songIds,
                    previousOrder.Count);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("CollectionView.CommitPlaylistReorder", ex.Message);
            _tracks = previousOrder;
            _songs = previousOrder;
            _tracksRevision++;
            _visibleSongs.Clear();
            foreach (var item in previousOrder) _visibleSongs.Add(item);
            _ = ShowToastAsync(LocalizationService.Get("Playlist reorder failed") + ": " + ex.Message);
        }
    }

    private void TriggerRowCover(SongRow row, SongRowSlot slot, CoverLoadBinding binding)
    {
        if (_covers is null
            || row.CoverSource is not null
            || binding.RenderToken != _songRenderToken
            || slot.Generation != binding.RowGeneration)
        {
            return;
        }
        if (_covers.TryGetCached(binding.Track, 72) is { } cached)
        {
            if (row.IsLoaded && slot.Generation == binding.RowGeneration && slot.Track?.Key == binding.Track.Key)
            {
                row.CoverSource = cached;
            }
            return;
        }
        if (binding.Loading) return;
        if (binding.FailedTicks > 0 && (Environment.TickCount64 - binding.FailedTicks) < CoverFailureCooldownMs) return;
        EnsureActiveCoverCts();
        CancellationToken ct;
        try
        {
            ct = _coverCts?.Token ?? CancellationToken.None;
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        if (ct.IsCancellationRequested) return;
        binding.Loading = true;
        _ = LoadRowCoverAsync(row, slot, binding, ct);
    }

    private async Task LoadRowCoverAsync(SongRow row, SongRowSlot slot, CoverLoadBinding binding, CancellationToken ct)
    {
        try
        {
            if (_covers is null || ct.IsCancellationRequested || binding.RenderToken != _songRenderToken) return;
            var image = await _covers.GetAsync(binding.Track, 72, ct);
            if (!ct.IsCancellationRequested && binding.RenderToken == _songRenderToken)
            {
                if (image is null)
                {
                    binding.FailedTicks = Environment.TickCount64;
                }
                else if (row.IsLoaded
                    && slot.Generation == binding.RowGeneration
                    && slot.Track is not null
                    && string.Equals(slot.Track.Key, binding.Track.Key, StringComparison.Ordinal))
                {
                    binding.FailedTicks = 0;
                    row.CoverSource = image;
                }
            }
        }
        finally
        {
            binding.Loading = false;
        }
    }

    private static string FormatPlayCount(TrackDto track)
    {
        if (track.PlayCountServer) return T($"{track.PlayCount} 次", track.PlayCount.ToString());
        return track.PlayCount > 0 ? T($"{track.PlayCount} 次", track.PlayCount.ToString()) : "-";
    }

    private void BuildAlbums(IReadOnlyList<TrackDto> tracks)
    {
        var token = ++_gridRenderToken;
        ResetCoverCancellation();
        foreach (var item in AlbumsGrid.Items)
        {
            if (item is AlbumCard oldCard)
            {
                oldCard.EffectiveViewportChanged -= GridCard_EffectiveViewportChanged;
                oldCard.Loaded -= GridCard_Loaded;
                oldCard.Source = null;
            }
        }
        AlbumsGrid.Items.Clear();
        var groups = tracks
            .Where(t => AlbumCardGrouper.CleanMeta(t.Album).Length > 0)
            .GroupBy(t =>
            {
                var gk = AlbumCardGrouper.GroupKey(t);
                return (gk.ArtistKey, AlbumKey: gk.RawAlbumKey);
            })
            .ToList();
        var initialIndex = 0;
        foreach (var group in groups)
        {
            var list = group.ToList();
            var first = list[0];
            var displayAlbum = AlbumCardGrouper.CleanMeta(first.Album);
            var displayArtist = AlbumCardGrouper.EffectiveArtist(first);
            var coverTrack = list.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.CoverId)) ?? first;
            var card = new AlbumCard
            {
                Title = displayAlbum,
                Subtitle = displayArtist + " · " + TF("{0} 首", "{0} songs", list.Count),
                CardWidth = _albumGridCardWidth,
                Tag = new CoverLoadBinding { Track = coverTrack, RenderToken = token, IsGrid = true },
            };
            card.Invoked += (_, _) => AlbumOpened?.Invoke(displayAlbum, displayArtist);
            AttachLazyGridCover(card, coverTrack, preTrigger: initialIndex < 24);
            AlbumsGrid.Items.Add(card);
            initialIndex++;
        }
    }

    private void BuildArtists(IReadOnlyList<TrackDto> tracks)
    {
        var token = ++_gridRenderToken;
        ResetCoverCancellation();
        foreach (var item in ArtistsGrid.Items)
        {
            if (item is AlbumCard oldCard)
            {
                oldCard.EffectiveViewportChanged -= GridCard_EffectiveViewportChanged;
                oldCard.Loaded -= GridCard_Loaded;
                oldCard.Source = null;
            }
        }
        ArtistsGrid.Items.Clear();
        var groups = tracks
            .Select(t => (Track: t, Artist: AlbumCardGrouper.CleanMeta(t.Artist)))
            .Where(x => x.Artist.Length > 0)
            .GroupBy(x => x.Artist, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var initialIndex = 0;
        foreach (var group in groups)
        {
            var list = group.Select(x => x.Track).ToList();
            var displayArtist = group.First().Artist;
            var coverTrack = list.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.CoverId)) ?? list[0];
            var card = new AlbumCard
            {
                Title = displayArtist,
                Subtitle = TF("{0} 首", "{0} songs", list.Count),
                CardWidth = _artistGridCardWidth,
                ArtworkCornerRadius = Math.Floor(_artistGridCardWidth / 2.0),
                Tag = new CoverLoadBinding { Track = coverTrack, RenderToken = token, IsGrid = true },
            };
            card.Invoked += (_, _) => ArtistOpened?.Invoke(displayArtist);
            AttachLazyGridCover(card, coverTrack, preTrigger: initialIndex < 24);
            ArtistsGrid.Items.Add(card);
            initialIndex++;
        }
    }

    private double _albumGridCardWidth = 156;
    private int _albumGridCols;
    private double _artistGridCardWidth = 156;
    private int _artistGridCols;

    private void ArtworkGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not GridView grid) return;
        var isArtist = ReferenceEquals(grid, ArtistsGrid);
        var width = e.NewSize.Width - grid.Padding.Left - grid.Padding.Right;
        if (width <= 0) return;

        var metrics = ResponsiveCardGrid.Compute(width, minCardWidth: 152, maxCardWidth: 216, horizontalGap: 14, textFooterHeight: 58);
        ref var lastWidth = ref (isArtist ? ref _artistGridCardWidth : ref _albumGridCardWidth);
        ref var lastCols = ref (isArtist ? ref _artistGridCols : ref _albumGridCols);

        if (Math.Abs(metrics.CardWidth - lastWidth) < 1.5 && metrics.Columns == lastCols)
        {
            if (grid.ItemsPanelRoot is ItemsWrapGrid existing && Math.Abs(existing.ItemWidth - metrics.SlotWidth) >= 1.5)
            {
                existing.ItemWidth = metrics.SlotWidth;
                existing.ItemHeight = metrics.SlotHeight;
            }
            return;
        }

        lastWidth = metrics.CardWidth;
        lastCols = metrics.Columns;
        if (grid.ItemsPanelRoot is ItemsWrapGrid wrap)
        {
            wrap.ItemWidth = metrics.SlotWidth;
            wrap.ItemHeight = metrics.SlotHeight;
        }
        var radius = isArtist ? Math.Floor(metrics.CardWidth / 2.0) : 12.0;
        foreach (var item in grid.Items)
        {
            if (item is AlbumCard card)
            {
                card.SetCardSize(metrics.CardWidth);
                if (isArtist) card.ArtworkCornerRadius = radius;
            }
        }
    }

    private void AttachLazyGridCover(AlbumCard card, TrackDto coverTrack, bool preTrigger = false)
    {
        if (_covers?.TryGetCached(coverTrack, 224) is { } cached)
        {
            card.Source = cached;
            return;
        }
        card.EffectiveViewportChanged += GridCard_EffectiveViewportChanged;
        card.Loaded += GridCard_Loaded;
        if (preTrigger)
        {
            TriggerGridCardCover(card);
        }
    }

    private void GridCard_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is AlbumCard card && card.Source is null)
        {
            DispatcherQueue.TryEnqueue(() => TriggerGridCardCover(card));
        }
    }

    private void GridCard_EffectiveViewportChanged(FrameworkElement sender, EffectiveViewportChangedEventArgs args)
    {
        if (sender is not AlbumCard card) return;
        if (card.Source is not null)
        {
            card.EffectiveViewportChanged -= GridCard_EffectiveViewportChanged;
            return;
        }
        if (args.EffectiveViewport.Height > 0 || args.BringIntoViewDistanceY <= 480)
        {
            // Keep subscribed until card.Source actually loads so cards whose fetch was
            // cancelled on tab/page switch automatically retry when scrolled back into view.
            DispatcherQueue.TryEnqueue(() => TriggerGridCardCover(card));
        }
    }

    private void TriggerGridCardCover(AlbumCard card)
    {
        if (_covers is null || card.Source is not null) return;
        if (card.Tag is not CoverLoadBinding binding || !binding.IsGrid || binding.RenderToken != _gridRenderToken) return;
        if (_covers.TryGetCached(binding.Track, 224) is { } cached)
        {
            card.Source = cached;
            card.EffectiveViewportChanged -= GridCard_EffectiveViewportChanged;
            return;
        }
        if (binding.Loading) return;
        if (binding.FailedTicks > 0 && (Environment.TickCount64 - binding.FailedTicks) < CoverFailureCooldownMs) return;
        EnsureActiveCoverCts();
        CancellationToken ct;
        try
        {
            ct = _coverCts?.Token ?? CancellationToken.None;
        }
        catch (ObjectDisposedException)
        {
            return;
        }
        if (ct.IsCancellationRequested) return;
        binding.Loading = true;
        _ = LoadCoverAsync(card, binding, ct);
    }

    private async Task LoadCoverAsync(AlbumCard card, CoverLoadBinding binding, CancellationToken ct)
    {
        try
        {
            if (_covers is null || ct.IsCancellationRequested || binding.RenderToken != _gridRenderToken) return;
            var image = await _covers.GetAsync(binding.Track, 224, ct);
            if (!ct.IsCancellationRequested && binding.RenderToken == _gridRenderToken)
            {
                if (image is null)
                {
                    binding.FailedTicks = Environment.TickCount64;
                }
                else if (card.IsLoaded)
                {
                    binding.FailedTicks = 0;
                    card.Source = image;
                    card.EffectiveViewportChanged -= GridCard_EffectiveViewportChanged;
                }
            }
        }
        finally
        {
            binding.Loading = false;
        }
    }

    private async Task PlayAsync(int index)
    {
        if (_backend is null || _songs.Count == 0) return;
        var keys = _songs.Select(t => t.Key).ToList();
        var clamped = Math.Clamp(index, 0, keys.Count - 1);
        await _backend.PlayListAsync(keys, clamped, keys[clamped]);
    }

    private async Task PlayTrackAsync(string trackKey, int fallbackIndex)
    {
        if (_backend is null || _songs.Count == 0) return;
        var keys = _songs.Select(t => t.Key).ToList();
        var idx = !string.IsNullOrWhiteSpace(trackKey) ? keys.IndexOf(trackKey) : -1;
        if (idx < 0) idx = Math.Clamp(fallbackIndex, 0, keys.Count - 1);
        var resolvedKey = !string.IsNullOrWhiteSpace(trackKey) ? trackKey : keys[idx];
        await _backend.PlayListAsync(keys, idx, resolvedKey);
    }

    private async Task PlayListAsync(IReadOnlyList<string> keys, int index)
    {
        if (_backend is null || keys.Count == 0) return;
        var clamped = Math.Clamp(index, 0, keys.Count - 1);
        await _backend.PlayListAsync(keys, clamped, keys[clamped]);
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_tracks.Count > 0 || _tab == 4 || _tab == 5) Build();
    }

    private void SortBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SortBox.SelectedItem is ComboBoxItem item && item.Tag is string mode)
        {
            _sortMode = mode;
            if (_tracks.Count > 0) Build();
        }
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null) return;
        var originalLabel = ScanButton.Content;
        ScanButton.IsEnabled = false;
        try
        {
            var hasFolders = _latestState is not null && _latestState.Folders.Count > 0;
            if (!hasFolders && PickAndAddFolderRequested is not null)
            {
                var added = await PickAndAddFolderRequested.Invoke();
                if (!added) return;
                await RefreshAsync();
                _ = ShowToastAsync($"{LocalizationService.Get("Local scan finished")} · {_total}{(LocalizationService.Get(" songs"))}");
                return;
            }
            ScanButton.Content = LocalizationService.Get("Scanning…");
            await _backend.ScanFoldersAsync();
            await RefreshAsync();
            _ = ShowToastAsync($"{LocalizationService.Get("Local scan finished")} · {_total}{(LocalizationService.Get(" songs"))}");
        }
        catch (Exception ex)
        {
            _ = ShowToastAsync(LocalizationService.Get("Local scan failed: ") + ex.Message);
        }
        finally
        {
            ScanButton.Content = originalLabel;
            ScanButton.IsEnabled = true;
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke();

    private void PlaylistMore_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null || !IsPlaylistDetailView) return;
        var flyout = ThemedDialogs.ApplyFlyoutTheme(new MenuFlyout());
        var rename = new MenuFlyoutItem { Text = LocalizationService.Get("Rename playlist") };
        rename.Click += async (_, _) =>
        {
            var currentName = !string.IsNullOrEmpty(_openServerPlaylistName) ? _openServerPlaylistName : _playlist;
            var next = await ThemedDialogs.ShowRenamePlaylistAsync(
                this,
                !string.IsNullOrEmpty(_openServerPlaylistId) ? "重命名服务器歌单" : "重命名歌单",
                currentName);
            if (next is null || next == currentName) return;
            try
            {
                if (!string.IsNullOrEmpty(_openServerPlaylistId))
                {
                    await _backend.EditServerPlaylistAsync(_openServerPlaylistAccount, _openServerPlaylistId, "rename", next);
                    _openServerPlaylistName = next;
                    Header.Title = next;
                    UpdateHeaderSubtitle();
                    PlaylistMutated?.Invoke(_openServerPlaylistAccount, _openServerPlaylistId);
                }
                else if (!string.IsNullOrEmpty(_playlist))
                {
                    await _backend.EditPlaylistAsync("rename", _playlist, next);
                    _playlist = next;
                    Header.Title = next;
                    UpdateHeaderSubtitle();
                    PlaylistMutated?.Invoke("", "");
                }
                _ = ShowToastAsync($"已重命名为「{next}」");
            }
            catch (Exception ex) { _ = ShowToastAsync("重命名失败：" + ex.Message); }
        };
        var delete = new MenuFlyoutItem { Text = LocalizationService.Get("Delete playlist") };
        delete.Click += async (_, _) =>
        {
            var currentName = !string.IsNullOrEmpty(_openServerPlaylistName) ? _openServerPlaylistName : _playlist;
            var isServer = !string.IsNullOrEmpty(_openServerPlaylistId);
            bool confirmed;
            try
            {
                confirmed = await ThemedDialogs.ShowConfirmDeleteAsync(
                    this,
                    isServer ? "删除服务器歌单" : "删除本地歌单",
                    $"确定删除「{currentName}」？",
                    isServer
                        ? "此操作会立即从音乐服务器删除该歌单且无法恢复。"
                        : "仅删除歌单列表，不会删除磁盘上的音频文件。",
                    "确认删除");
            }
            catch (Exception ex) { AppLogger.Warn("CollectionView.DeletePlaylist", ex.Message); return; }
            if (!confirmed) return;
            try
            {
                if (isServer)
                {
                    await _backend.EditServerPlaylistAsync(_openServerPlaylistAccount, _openServerPlaylistId, "delete");
                    PlaylistMutated?.Invoke(_openServerPlaylistAccount, _openServerPlaylistId);
                }
                else if (!string.IsNullOrEmpty(_playlist))
                {
                    await _backend.EditPlaylistAsync("delete", _playlist, "");
                    PlaylistMutated?.Invoke("", "");
                }
                PlaylistDeleted?.Invoke();
            }
            catch (Exception ex) { _ = ShowToastAsync("删除歌单失败：" + ex.Message); }
        };
        flyout.Items.Add(rename);
        var unavailableTracks = _tracks.Where(t => t.IsUnavailable).ToList();
        if (unavailableTracks.Count > 0 && string.IsNullOrEmpty(_openServerPlaylistId) && !string.IsNullOrEmpty(_playlist))
        {
            var removeUnavailable = new MenuFlyoutItem
            {
                Text = string.Format(LocalizationService.Get("Remove unavailable tracks"), unavailableTracks.Count),
            };
            removeUnavailable.Click += async (_, _) =>
            {
                var count = unavailableTracks.Count;
                bool confirmed;
                try
                {
                    confirmed = await ThemedDialogs.ShowConfirmDeleteAsync(
                        this,
                        LocalizationService.Get("Remove unavailable tracks title"),
                        string.Format(LocalizationService.Get("Remove unavailable tracks confirm"), count),
                        LocalizationService.Get("Remove unavailable tracks note"),
                        LocalizationService.Get("Remove"));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    AppLogger.Warn("CollectionView.RemoveUnavailableConfirm", ex.Message);
                    return;
                }
                if (!confirmed) return;
                try
                {
                    var keys = unavailableTracks.Select(t => t.Key).Distinct().ToList();
                    await _backend.RemoveFromPlaylistAsync(_playlist, keys);
                    PlaylistMutated?.Invoke("", "");
                    await RefreshAsync(silent: true);
                    Aurora.WinUI.App.Main?.ShowGlobalToast(
                        string.Format(LocalizationService.Get("Removed unavailable tracks toast"), count),
                        InfoBarSeverity.Success);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    AppLogger.Error("CollectionView.RemoveUnavailable", "Failed to remove unavailable tracks", ex);
                    Aurora.WinUI.App.Main?.ShowGlobalToast(
                        $"{LocalizationService.Get("Operation failed")}: {ex.Message}",
                        InfoBarSeverity.Error);
                }
            };
            flyout.Items.Add(removeUnavailable);
        }
        flyout.Items.Add(delete);
        flyout.ShowAt(PlaylistMoreButton);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null || RefreshButton.IsRefreshing) return;
        _cachedServerAllTracks = null;
        _cachedServerFavTracks = null;
        _serverPlaylistsLoaded = false;
        _serverRadiosLoaded = false;
        _renderedSongsKey = "";
        _renderedAlbumsKey = "";
        _renderedArtistsKey = "";
        _renderedPlaylistsKey = "";
        _renderedRadiosKey = "";
        RefreshButton.IsRefreshing = true;
        try
        {
            if (IsPlaylistDetailView)
            {
                await RefreshAsync(
                    silent: false,
                    forceRebuild: true,
                    forceServerRefresh: !string.IsNullOrEmpty(_openServerPlaylistId),
                    throwOnError: true);
                PlaylistMutated?.Invoke(_openServerPlaylistAccount, _openServerPlaylistId);
                _ = ShowToastAsync(LocalizationService.Get("Playlists refreshed"));
                return;
            }
            if (_scope == "local")
            {
                await RefreshAsync(silent: false, forceRebuild: true, throwOnError: true);
                _ = ShowToastAsync(T("本地曲库已刷新", "Local library refreshed"));
                return;
            }
            if (_scope == "favorites")
            {
                await RefreshAsync(silent: false, forceRebuild: true, throwOnError: true);
                _ = ShowToastAsync(T("收藏已刷新", "Favorites refreshed"));
                return;
            }
            _recommendationOrder.Clear();
            await _backend.RefreshServerAsync();
            await RefreshAsync(silent: false, forceRebuild: true, throwOnError: true);
            if (_tab == 4)
            {
                PlaylistMutated?.Invoke("", "");
            }
            _ = ShowToastAsync(LocalizationService.IsChinese ? "服务器曲库已刷新" : "Server library refreshed");
        }
        catch (Exception ex)
        {
            AppLogger.Warn("CollectionView.Refresh_Click", $"Refresh failed (scope={_scope}, tab={_tab})", ex);
            _ = ShowToastAsync(LocalizationService.Get("Refresh failed: ") + ex.Message);
        }
        finally
        {
            RefreshButton.IsRefreshing = false;
        }
    }

    private void SongsTab_Click(object sender, RoutedEventArgs e) => SetTab(0);
    private void AlbumsTab_Click(object sender, RoutedEventArgs e) => SetTab(1);
    private void ArtistsTab_Click(object sender, RoutedEventArgs e) => SetTab(2);
    private void RecommendationsTab_Click(object sender, RoutedEventArgs e) => SetTab(6);
    private void FavoritesTab_Click(object sender, RoutedEventArgs e) => SetTab(3);
    private void ServerPlaylistsTab_Click(object sender, RoutedEventArgs e) => SetTab(4);
    private void ServerRadiosTab_Click(object sender, RoutedEventArgs e) => SetTab(5);

    private async Task LoadServerPlaylistsAsync(bool silent = false, bool forceRebuild = false, bool throwOnError = false)
    {
        if (_backend is null) return;
        try
        {
            var fresh = await _backend.RequestServerPlaylistsAsync();
            if (!forceRebuild && silent && ServerPlaylistsEqual(_serverPlaylists, fresh)) return;
            var scroll = silent && !forceRebuild ? CaptureScrollOffset() : 0;
            _serverPlaylists = fresh;
            _serverPlaylistsLoaded = true;
            _playlistsRevision++;
            if (forceRebuild) _renderedPlaylistsKey = "";
            Build();
            if (silent && !forceRebuild && scroll > 0) RestoreScrollOffset(scroll);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("CollectionView.LoadServerPlaylistsAsync", $"Failed loading server playlists: {ex.Message}", ex);
            if (!silent && _serverPlaylists.Count == 0)
            {
                EmptyText.Text = LocalizationService.Get("Refresh failed: ") + ex.Message;
                EmptyText.Visibility = Visibility.Visible;
            }
            if (throwOnError) throw;
        }
    }

    private static bool ServerPlaylistsEqual(IReadOnlyList<ServerPlaylistDto> a, IReadOnlyList<ServerPlaylistDto> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (a[i].Account != b[i].Account || a[i].Id != b[i].Id || a[i].Name != b[i].Name
                || a[i].Subtitle != b[i].Subtitle || a[i].IsPublic != b[i].IsPublic)
            {
                return false;
            }
        }
        return true;
    }

    private void BuildServerPlaylists()
    {
        ServerPlaylistsList.Children.Clear();
        var query = FilterBox.Text.Trim();
        var visiblePlaylists = string.IsNullOrEmpty(query)
            ? _serverPlaylists.ToList()
            : _serverPlaylists.Where(p =>
                p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Subtitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.AccountName.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        _filteredPlaylistsCount = visiblePlaylists.Count;
        EmptyText.Visibility = visiblePlaylists.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = _serverPlaylists.Count == 0
            ? (_latestState is not null && _latestState.Accounts.Count(a => a.Enabled && a.Status == "CONNECTED") == 0
                ? BuildServerEmptyText(_latestState)
                : "当前服务器没有可显示的歌单。")
            : "没有匹配的服务器歌单。";
        var newPlaylist = new Button
        {
            Content = "新建服务器歌单",
            CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 6),
        };
        newPlaylist.Click += async (_, _) =>
        {
            if (_backend is null) return;
            try
            {
                var allAccounts = await _backend.RequestServerAccountsAsync();
                if (!IsLoaded) return;
                var accounts = allAccounts
                    .Where(a => a.Enabled && a.Status == "CONNECTED" &&
                        !string.Equals(a.Protocol, "plex", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var accountBox = AuroraWinUI.Core.ThemedDialogs.ThemeCombo(new ComboBox { Header = "服务器账号", Width = 320 });
                foreach (var account in accounts)
                {
                    var label = string.IsNullOrWhiteSpace(account.DisplayName) ? account.Key : account.DisplayName;
                    accountBox.Items.Add(new ComboBoxItem { Content = label, Tag = account.Key });
                }
                if (accountBox.Items.Count > 0) accountBox.SelectedIndex = 0;
                var nameBox = new TextBox { Header = "歌单名称" };
                var panel = new StackPanel { Spacing = 8 };
                panel.Children.Add(accountBox);
                panel.Children.Add(nameBox);
                if (accounts.Count == 0) panel.Children.Add(new TextBlock { Text = "没有可写入歌单的已连接服务器账号。" });
                var dialog = new ContentDialog
                {
                    Title = "新建服务器歌单",
                    Content = panel,
                    PrimaryButtonText = "创建",
                    CloseButtonText = "取消",
                    DefaultButton = ContentDialogButton.Primary,
                };
                if (await ThemedDialogs.ShowSafeAsync(dialog, XamlRoot, context: "CollectionView.CreateServerPlaylist") != ContentDialogResult.Primary) return;
                if (accountBox.SelectedItem is not ComboBoxItem selected || string.IsNullOrWhiteSpace(nameBox.Text)) return;
                await _backend.CreateServerPlaylistAsync(selected.Tag as string ?? "", nameBox.Text.Trim());
                await LoadServerPlaylistsAsync();
                _ = ShowToastAsync($"已创建歌单「{nameBox.Text.Trim()}」");
            }
            catch (Exception ex)
            {
                AppLogger.Warn("CollectionView.CreateServerPlaylist", ex.Message);
                _ = ShowToastAsync("创建歌单失败：" + ex.Message);
            }
        };
        ServerPlaylistsList.Children.Add(newPlaylist);
        if (!_serverScrollHooked)
        {
            _serverScrollHooked = true;
            ServerPlaylistsScroll.ViewChanged += (_, _) =>
            {
                if (_appendMoreServerPlaylists is null || ServerPlaylistsScroll.ScrollableHeight <= 0) return;
                if (ServerPlaylistsScroll.VerticalOffset >= ServerPlaylistsScroll.ScrollableHeight - 240)
                {
                    _appendMoreServerPlaylists.Invoke();
                }
            };
            ServerRadiosScroll.ViewChanged += (_, _) =>
            {
                if (_appendMoreServerRadios is null || ServerRadiosScroll.ScrollableHeight <= 0) return;
                if (ServerRadiosScroll.VerticalOffset >= ServerRadiosScroll.ScrollableHeight - 240)
                {
                    _appendMoreServerRadios.Invoke();
                }
            };
        }

        var grid = new WrapPanel { HorizontalSpacing = 14, VerticalSpacing = 16, UniformFill = true, MinItemWidth = 152, MaxItemWidth = 216 };
        ServerPlaylistsList.Children.Add(grid);
        var rendered = 0;
        Button? moreBtn = null;

        void AppendBatch()
        {
            if (moreBtn is not null)
            {
                ServerPlaylistsList.Children.Remove(moreBtn);
                moreBtn = null;
            }
            var end = Math.Min(visiblePlaylists.Count, rendered + ServerPlaylistsBatchSize);
            for (var i = rendered; i < end; i++)
            {
                var item = visiblePlaylists[i];
                var name = item.Name;
                var account = item.Account;
                var id = item.Id;
                var subtitle = string.IsNullOrWhiteSpace(item.Subtitle) ? "服务器歌单" : item.Subtitle;
                var card = new PlaylistMosaicCard(name, subtitle, badgeGlyph: "\uE753");
                card.Click += async (_, _) =>
                {
                    try
                    {
                        if (ServerPlaylistOpened is not null)
                        {
                            ServerPlaylistOpened.Invoke(account, id, name);
                        }
                        else
                        {
                            await OpenServerPlaylistAsync(account, id, name);
                        }
                    }
                    catch (Exception ex) { AppLogger.Warn("CollectionView.OpenServerPlaylist", ex.Message); }
                };
                var menu = ThemedDialogs.ApplyFlyoutTheme(new MenuFlyout());
                var rename = new MenuFlyoutItem { Text = "重命名" };
                rename.Click += async (_, _) =>
                {
                    var box = new TextBox { Text = name };
                    ContentDialogResult res;
                    try
                    {
                        var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
                        {
                            Title = "重命名服务器歌单",
                            Content = box,
                            PrimaryButtonText = "保存",
                            CloseButtonText = "取消",
                            DefaultButton = ContentDialogButton.Primary,
                        }, XamlRoot);
                        res = await ThemedDialogs.ShowSafeAsync(dialog, XamlRoot, applyTheme: false, context: "CollectionView.RenamePlaylist") ?? ContentDialogResult.None;
                    }
                    catch (Exception ex) { AppLogger.Warn("CollectionView.RenameDialog", ex.Message); return; }
                    if (res == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text))
                    {
                        try
                        {
                            await _backend!.EditServerPlaylistAsync(account, id, "rename", box.Text.Trim());
                            await LoadServerPlaylistsAsync();
                            _ = ShowToastAsync($"已重命名为「{box.Text.Trim()}」");
                        }
                        catch (Exception ex) { _ = ShowToastAsync("重命名失败：" + ex.Message); }
                    }
                };
                var visibility = new MenuFlyoutItem { Text = item.IsPublic ? "设为私密" : "设为公开" };
                visibility.Click += async (_, _) =>
                {
                    try
                    {
                        await _backend!.EditServerPlaylistAsync(account, id, "public", isPublic: !item.IsPublic);
                        await LoadServerPlaylistsAsync();
                        _ = ShowToastAsync(item.IsPublic ? "已设为私密歌单" : "已设为公开歌单");
                    }
                    catch (Exception ex) { _ = ShowToastAsync("修改可见性失败：" + ex.Message); }
                };
                var delete = new MenuFlyoutItem { Text = "删除服务器歌单" };
                delete.Click += async (_, _) =>
                {
                    try
                    {
                        var dialog = new ContentDialog
                        {
                            Title = "删除服务器歌单",
                            Content = "确定删除“" + name + "”？此操作会修改服务器数据。",
                            PrimaryButtonText = "删除",
                            CloseButtonText = "取消",
                            DefaultButton = ContentDialogButton.Close,
                        };
                        if (await ThemedDialogs.ShowSafeAsync(dialog, XamlRoot, destructive: true, context: "CollectionView.DeleteServerPlaylist") != ContentDialogResult.Primary) return;
                        await _backend!.EditServerPlaylistAsync(account, id, "delete");
                        await LoadServerPlaylistsAsync();
                        _ = ShowToastAsync($"已删除歌单「{name}」");
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Warn("CollectionView.DeleteServerPlaylist", ex.Message);
                        _ = ShowToastAsync("删除歌单失败：" + ex.Message);
                    }
                };
                menu.Items.Add(rename);
                menu.Items.Add(visibility);
                menu.Items.Add(delete);
                card.ContextFlyout = menu;
                grid.Children.Add(card);
                _ = LoadServerPlaylistCardCoversAsync(card, item);
            }
            rendered = end;
            if (rendered < visiblePlaylists.Count)
            {
                var btn = new Button
                {
                    Content = LocalizationService.IsChinese
                        ? $"加载更多（已显示 {rendered} / {visiblePlaylists.Count}）"
                        : $"Load more ({rendered} / {visiblePlaylists.Count})",
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 12, 0, 8),
                    Padding = new Thickness(18, 6, 18, 6),
                    CornerRadius = new CornerRadius(8),
                    FontSize = 12.5,
                };
                btn.Click += (_, _) => AppendBatch();
                moreBtn = btn;
                ServerPlaylistsList.Children.Add(btn);
                _appendMoreServerPlaylists = AppendBatch;
            }
            else
            {
                _appendMoreServerPlaylists = null;
            }
        }

        AppendBatch();
    }

    private async Task LoadServerPlaylistCardCoversAsync(PlaylistMosaicCard card, ServerPlaylistDto item)
    {
        if (item.CoverKeys.Count > 0)
        {
            await card.LoadCoversAsync(_covers, item.CoverKeys);
            return;
        }
        if (_backend is null) return;
        try
        {
            var keys = await _backend.RequestServerPlaylistCoversAsync(item.Account, item.Id);
            if (keys.Count > 0) await card.LoadCoversAsync(_covers, keys);
        }
        catch (Exception ex)
        {
            AppLogger.Diag("CollectionView.LoadServerPlaylistMosaicAsync", ex.Message);
        }
    }

    public async Task OpenServerPlaylistAsync(string account, string id, string name)
    {
        if (_backend is null) return;
        var token = ++_loadToken;
        _busy = true;
        LoadingRing.IsActive = true;
        EmptyText.Visibility = Visibility.Collapsed;
        try
        {
            var page = await _backend.RequestServerPlaylistTracksAsync(account, id);
            if (token != _loadToken) return;
            _openServerPlaylistAccount = account;
            _openServerPlaylistId = id;
            _openServerPlaylistName = name;
            _tracks = page.Tracks;
            _total = page.Total;
            _tracksRevision++;
            _hasLoadedOnce = true;
            _tab = 0;
            UpdateTabs();
            Build();
        }
        catch (Exception ex)
        {
            if (token != _loadToken) return;
            EmptyText.Text = "加载歌单失败：" + ex.Message;
            EmptyText.Visibility = Visibility.Visible;
        }
        finally
        {
            if (token == _loadToken)
            {
                _busy = false;
                LoadingRing.IsActive = false;
            }
        }
    }

    private async Task LoadServerRadiosAsync(bool throwOnError = false)
    {
        if (_backend is null) return;
        try
        {
            _serverRadios = await _backend.RequestServerRadiosAsync();
            _serverRadiosLoaded = true;
            _radiosRevision++;
            _renderedRadiosKey = "";
            Build();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("CollectionView.LoadServerRadiosAsync", $"Failed loading server radios: {ex.Message}", ex);
            if (_serverRadios.Count == 0)
            {
                EmptyText.Text = LocalizationService.Get("Refresh failed: ") + ex.Message;
                EmptyText.Visibility = Visibility.Visible;
            }
            if (throwOnError) throw;
        }
    }

    private void BuildServerRadios()
    {
        ServerRadiosList.Children.Clear();
        var query = FilterBox.Text.Trim();
        var visibleRadios = string.IsNullOrEmpty(query)
            ? _serverRadios.ToList()
            : _serverRadios.Where(r =>
                r.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.Url.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        _filteredRadiosCount = visibleRadios.Count;
        EmptyText.Visibility = visibleRadios.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = _serverRadios.Count == 0
            ? (_latestState is not null && _latestState.Accounts.Count(a => a.Enabled && a.Status == "CONNECTED") == 0
                ? BuildServerEmptyText(_latestState)
                : "当前服务器没有可显示的电台。")
            : "没有匹配的服务器电台。";
        if (!_serverScrollHooked)
        {
            _serverScrollHooked = true;
            ServerPlaylistsScroll.ViewChanged += (_, _) =>
            {
                if (_appendMoreServerPlaylists is null || ServerPlaylistsScroll.ScrollableHeight <= 0) return;
                if (ServerPlaylistsScroll.VerticalOffset >= ServerPlaylistsScroll.ScrollableHeight - 240)
                {
                    _appendMoreServerPlaylists.Invoke();
                }
            };
            ServerRadiosScroll.ViewChanged += (_, _) =>
            {
                if (_appendMoreServerRadios is null || ServerRadiosScroll.ScrollableHeight <= 0) return;
                if (ServerRadiosScroll.VerticalOffset >= ServerRadiosScroll.ScrollableHeight - 240)
                {
                    _appendMoreServerRadios.Invoke();
                }
            };
        }
        var rendered = 0;
        Button? moreBtn = null;

        void AppendBatch()
        {
            if (moreBtn is not null)
            {
                ServerRadiosList.Children.Remove(moreBtn);
                moreBtn = null;
            }
            var end = Math.Min(visibleRadios.Count, rendered + ServerRadiosBatchSize);
            for (var i = rendered; i < end; i++)
            {
                var radio = visibleRadios[i];
                var button = new Button
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 8, 10, 8),
                };
                var grid = new Grid { ColumnSpacing = 10 };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var icon = new FontIcon
                {
                    Glyph = "\uE7F4",
                    FontSize = 18,
                    Foreground = (Brush)Application.Current.Resources["AccentBrush"],
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var text = new StackPanel { Spacing = 2 };
                text.Children.Add(new TextBlock
                {
                    Text = radio.Name,
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxLines = 1,
                });
                text.Children.Add(new TextBlock
                {
                    Text = "服务器电台",
                    FontSize = 11.5,
                    Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                });
                Grid.SetColumn(text, 1);
                grid.Children.Add(icon);
                grid.Children.Add(text);
                button.Content = grid;
                button.Click += async (_, _) =>
                {
                    if (_backend is null) return;
                    if (string.IsNullOrWhiteSpace(radio.Url))
                    {
                        _ = ShowToastAsync("该电台缺少播放地址");
                        return;
                    }
                    try
                    {
                        await _backend.PlayRadioAsync(radio.Id, radio.Name, "服务器电台", radio.Homepage,
                            radio.Url, "server-radio");
                    }
                    catch (Exception ex)
                    {
                        _ = ShowToastAsync("电台播放失败：" + ex.Message);
                    }
                };
                ServerRadiosList.Children.Add(button);
            }
            rendered = end;
            if (rendered < visibleRadios.Count)
            {
                var btn = new Button
                {
                    Content = LocalizationService.IsChinese
                        ? $"加载更多（已显示 {rendered} / {visibleRadios.Count}）"
                        : $"Load more ({rendered} / {visibleRadios.Count})",
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 10, 0, 8),
                    Padding = new Thickness(18, 6, 18, 6),
                    CornerRadius = new CornerRadius(8),
                    FontSize = 12.5,
                };
                btn.Click += (_, _) => AppendBatch();
                moreBtn = btn;
                ServerRadiosList.Children.Add(btn);
                _appendMoreServerRadios = AppendBatch;
            }
            else
            {
                _appendMoreServerRadios = null;
            }
        }

        AppendBatch();
    }

    private async void LoadMore_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null || _busy || _tracks.Count >= _total) return;
        _busy = true;
        LoadMoreButton.IsEnabled = false;
        try
        {
            var scope = _scope == "server" && _tab == 3 ? "serverFavorites" : _scope;
            var page = await _backend.RequestTracksAsync(scope, "", _playlist, _tracks.Count, PageSize);
            if (!IsLoaded) return;
            _tracks = _tracks.Concat(page.Tracks).ToList();
            _total = page.Total;
            _tracksRevision++;
            _hasLoadedOnce = true;
            Build();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("CollectionView.LoadMore", ex.Message);
            if (IsLoaded) _ = ShowToastAsync(T("加载更多失败：", "Failed to load more: ") + ex.Message);
        }
        finally
        {
            _busy = false;
            LoadMoreButton.IsEnabled = true;
        }
    }

    private async Task LoadColumnsAsync()
    {
        if (_backend is null || !_backend.IsRunning) return;
        try
        {
            _hiddenColumns.Clear();
            foreach (var column in await _backend.RequestHiddenSongColumnsAsync()) _hiddenColumns.Add(column);
            ApplyColumns();
        }
        catch (Exception ex) { AppLogger.Diag("CollectionView.LoadColumnsAsync", ex.Message); }
    }

    private void ApplyHeaderColumns()
    {
        SongTableColumns.ApplyWidths(TableHeaderGrid, _hiddenColumns);
        HeaderArtistText.Visibility = SongTableColumns.IsVisible(SongTableColumns.Artist, _hiddenColumns)
            ? Visibility.Visible : Visibility.Collapsed;
        HeaderAlbumText.Visibility = SongTableColumns.IsVisible(SongTableColumns.Album, _hiddenColumns)
            ? Visibility.Visible : Visibility.Collapsed;
        HeaderFormatButton.Visibility = SongTableColumns.IsVisible(SongTableColumns.Format, _hiddenColumns)
            ? Visibility.Visible : Visibility.Collapsed;
        HeaderPlaysText.Visibility = SongTableColumns.IsVisible(SongTableColumns.Plays, _hiddenColumns)
            ? Visibility.Visible : Visibility.Collapsed;
        HeaderDurationText.Visibility = SongTableColumns.IsVisible(SongTableColumns.Duration, _hiddenColumns)
            ? Visibility.Visible : Visibility.Collapsed;
        HeaderFavoriteText.Visibility = SongTableColumns.IsVisible(SongTableColumns.Favorite, _hiddenColumns)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyColumns()
    {
        ApplyHeaderColumns();
        foreach (var row in RealizedSongRows())
        {
            row.ApplyTableColumns(_hiddenColumns);
        }
    }

    private void Columns_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null) return;
        var flyout = ThemedDialogs.ApplyFlyoutTheme(new MenuFlyout());
        flyout.Items.Add(new ToggleMenuFlyoutItem
        {
            Text = T("# 序号（常驻）", "# Index (pinned)"),
            IsChecked = true,
            IsEnabled = false,
        });
        flyout.Items.Add(new ToggleMenuFlyoutItem
        {
            Text = T("歌名（常驻）", "Title (pinned)"),
            IsChecked = true,
            IsEnabled = false,
        });
        flyout.Items.Add(new MenuFlyoutSeparator());

        foreach (var col in SongTableColumns.All)
        {
            if (!col.CanHide) continue;
            var key = col.Key;
            var item = new ToggleMenuFlyoutItem
            {
                Text = col.LocalizedLabel(),
                IsChecked = !_hiddenColumns.Contains(key),
            };
            item.Click += async (_, _) =>
            {
                if (item.IsChecked) _hiddenColumns.Remove(key);
                else _hiddenColumns.Add(key);
                ApplyColumns();
                SongTableColumns.NotifyChanged(_hiddenColumns.ToArray());
                try
                {
                    await _backend.SetSongColumnAsync(key);
                }
                catch (Exception ex) { AppLogger.Warn("CollectionView.SetSongColumn", ex.Message); }
            };
            flyout.Items.Add(item);
        }

        var supportsDuplicateScan =
            (_scope == "local" && _tab == 0) ||
            (_scope == "server" && _tab == 0 && string.IsNullOrEmpty(_openServerPlaylistId));
        if (supportsDuplicateScan)
        {
            flyout.Items.Add(new MenuFlyoutSeparator());
            var findDuplicates = new MenuFlyoutItem
            {
                Text = T("查找重复歌曲", "Find duplicate songs"),
            };
            findDuplicates.Click += async (_, _) =>
            {
                try
                {
                    await ShowDuplicateSongsAsync();
                }
                catch (Exception ex)
                {
                    AppLogger.Error("CollectionView.FindDuplicates", "Failed to open duplicate songs dialog", ex);
                }
            };
            flyout.Items.Add(findDuplicates);
        }

        flyout.ShowAt(ColumnsButton);
    }

    private async Task ShowDuplicateSongsAsync()
    {
        if (_backend is null || XamlRoot is null) return;
        var scope = _scope;
        var scopeLabel = scope == "server"
            ? LocalizationService.Get("Music servers")
            : LocalizationService.Get("Local music");

        await DuplicateSongsDialog.ShowAsync(
            XamlRoot,
            scopeLabel,
            () => LoadAllTracksForDuplicateScanAsync(scope),
            async track =>
            {
                if (_backend is null || string.IsNullOrWhiteSpace(track.Key)) return;
                await _backend.PlayListAsync(new[] { track.Key }, 0, track.Key);
            });
    }

    private async Task<IReadOnlyList<TrackDto>> LoadAllTracksForDuplicateScanAsync(string scope)
    {
        if (_backend is null) return Array.Empty<TrackDto>();
        if (_hasLoadedOnce && string.Equals(_scope, scope, StringComparison.Ordinal) && _tracks.Count >= _total && _total > 0)
        {
            return _tracks;
        }

        const int batchSize = 2000;
        const int maxPages = 60;
        var all = new List<TrackDto>();
        var offset = 0;
        var expectedTotal = int.MaxValue;

        for (var pageIndex = 0; pageIndex < maxPages && all.Count < expectedTotal; pageIndex++)
        {
            var page = await _backend.RequestTracksAsync(scope, "", "", offset, batchSize);
            expectedTotal = page.Total;
            if (page.Tracks.Count == 0) break;
            all.AddRange(page.Tracks);
            offset += page.Tracks.Count;
        }
        return all;
    }

    private void UpdateHeaderSubtitle()
    {
        var baseSubtitle = !string.IsNullOrEmpty(_openServerPlaylistId)
            ? (_standaloneServerPlaylist ? T("服务器歌单", "Server playlist") : _openServerPlaylistName)
            : _defaultSubtitle;

        string countPart;
        if (_tab == 4)
        {
            var hasFilter = !string.IsNullOrWhiteSpace(FilterBox.Text);
            countPart = hasFilter
                ? TF("{0} / {1} 个服务器歌单", "{0} / {1} server playlists", _filteredPlaylistsCount, _serverPlaylists.Count)
                : TF("{0} 个服务器歌单", "{0} server playlists", _serverPlaylists.Count);
        }
        else if (_tab == 5)
        {
            var hasFilter = !string.IsNullOrWhiteSpace(FilterBox.Text);
            countPart = hasFilter
                ? TF("{0} / {1} 个服务器电台", "{0} / {1} server radios", _filteredRadiosCount, _serverRadios.Count)
                : TF("{0} 个服务器电台", "{0} server radios", _serverRadios.Count);
        }
        else if (_hasLoadedOnce || _total > 0 || _tracks.Count > 0)
        {
            var hasFilter = !string.IsNullOrWhiteSpace(FilterBox.Text)
                || !string.IsNullOrEmpty(_favoriteSource)
                || !string.IsNullOrEmpty(_qualityFilter);
            countPart = hasFilter
                ? TF("{0} / {1} 首", "{0} / {1} songs", _songs.Count, _total)
                : TF("{0} 首", "{0} songs", _total);
        }
        else
        {
            countPart = "";
        }

        if (string.IsNullOrWhiteSpace(baseSubtitle))
        {
            Header.Subtitle = countPart;
        }
        else if (string.IsNullOrEmpty(countPart))
        {
            Header.Subtitle = baseSubtitle;
        }
        else
        {
            Header.Subtitle = $"{baseSubtitle} · {countPart}";
        }

        var showQualityChip = (_tab is 0 or 3) && !string.IsNullOrEmpty(_qualityFilter);
        QualityFilterChip.Visibility = showQualityChip ? Visibility.Visible : Visibility.Collapsed;
        if (showQualityChip)
        {
            var tierName = TrackFormatters.FormatTierDisplayName(_qualityFilter);
            QualityFilterChipText.Text = $"· {tierName} {TF("{0} 首", "{0} songs", _songs.Count)}";
        }
    }

    private void UpdateHeaderFormatIndicator()
    {
        var active = !string.IsNullOrEmpty(_qualityFilter);
        var brushKey = active ? "AccentBrush" : "MutedBrush";
        var brush = Application.Current.Resources.TryGetValue(brushKey, out var b) && b is Brush resolved
            ? resolved
            : null;
        if (brush is not null)
        {
            HeaderFormatText.Foreground = brush;
            HeaderFormatChevron.Foreground = brush;
        }
        HeaderFormatText.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        HeaderFormatChevron.Opacity = active ? 1.0 : 0.55;
    }

    private async Task<bool> EnsureAllTracksLoadedForQualityAsync()
    {
        if (_backend is null || !_backend.IsRunning) return false;
        if ((_scope == "server" || _scope == "serverPlaylist") && !string.IsNullOrEmpty(_openServerPlaylistId))
        {
            return true;
        }
        if (_tracks.Count >= _total && (_total > 0 || _hasLoadedOnce))
        {
            return true;
        }
        if (_loadingAllForQualityFilter) return false;
        _loadingAllForQualityFilter = true;
        var token = _loadToken;
        try
        {
            var activeScope = _scope == "server" && _tab == 3 ? "serverFavorites" : _scope;
            const int batchSize = 2000;
            const int maxPages = 60;
            var all = new List<TrackDto>(Math.Max(_total, _tracks.Count));
            all.AddRange(_tracks);
            var offset = all.Count;
            var expectedTotal = _total > 0 ? _total : int.MaxValue;

            for (var pageIndex = 0; pageIndex < maxPages && all.Count < expectedTotal; pageIndex++)
            {
                var page = await _backend.RequestTracksAsync(activeScope, "", _playlist, offset, batchSize);
                if (token != _loadToken || !IsLoaded) return false;
                expectedTotal = page.Total;
                if (page.Tracks.Count == 0) break;
                all.AddRange(page.Tracks);
                offset += page.Tracks.Count;
            }

            if (token != _loadToken || !IsLoaded) return false;
            _tracks = all;
            _total = expectedTotal == int.MaxValue ? all.Count : expectedTotal;
            _tracksRevision++;
            if (_scope == "server")
            {
                if (_tab == 3)
                {
                    _cachedServerFavTracks = _tracks;
                    _cachedServerFavTotal = _total;
                }
                else
                {
                    _cachedServerAllTracks = _tracks;
                    _cachedServerAllTotal = _total;
                }
            }
            _hasLoadedOnce = true;
            Build();
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("CollectionView.EnsureAllTracksLoadedForQualityAsync", "Failed loading full tracks for quality filter", ex);
            return false;
        }
        finally
        {
            _loadingAllForQualityFilter = false;
        }
    }

    private async void HeaderFormat_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is not FrameworkElement anchor || _backend is null) return;
            if (_tracks.Count < _total)
            {
                await EnsureAllTracksLoadedForQualityAsync();
                if (!IsLoaded) return;
            }

            IEnumerable<TrackDto> countBase = _tracks;
            if (!string.IsNullOrEmpty(_favoriteSource))
            {
                countBase = _favoriteSource switch
                {
                    "local" => countBase.Where(t => t.IsLocal),
                    "server" => countBase.Where(t => t.IsServer),
                    "plugin" => countBase.Where(t => t.IsPlugin),
                    _ => countBase.Where(t => t.Source == _favoriteSource),
                };
            }
            var fullList = countBase as IReadOnlyList<TrackDto> ?? countBase.ToList();
            var tierCounts = TrackFormatters.ComputeQualityTierCounts(fullList);

            var flyout = ThemedDialogs.ApplyFlyoutTheme(new MenuFlyout());
            var allItem = new ToggleMenuFlyoutItem
            {
                Text = T("全部音质", "All qualities"),
                IsChecked = string.IsNullOrEmpty(_qualityFilter),
                KeyboardAcceleratorTextOverride = fullList.Count.ToString(),
            };
            allItem.Click += (_, _) => SetQualityFilter("");
            flyout.Items.Add(allItem);
            flyout.Items.Add(new MenuFlyoutSeparator());

            foreach (var tier in tierCounts)
            {
                var tierKey = tier.TierKey;
                var item = new ToggleMenuFlyoutItem
                {
                    Text = tier.DisplayName,
                    IsChecked = string.Equals(_qualityFilter, tierKey, StringComparison.OrdinalIgnoreCase),
                    KeyboardAcceleratorTextOverride = tier.Count.ToString(),
                };
                item.Click += (_, _) => SetQualityFilter(tierKey);
                flyout.Items.Add(item);
            }

            flyout.ShowAt(anchor);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("CollectionView.HeaderFormat_Click", "Failed to open quality filter menu", ex);
        }
    }

    private void QualityFilterClear_Click(object sender, RoutedEventArgs e)
    {
        SetQualityFilter("");
    }

    private void SetQualityFilter(string tierKey)
    {
        var normalized = tierKey?.Trim() ?? "";
        if (string.Equals(_qualityFilter, normalized, StringComparison.OrdinalIgnoreCase)) return;
        _qualityFilter = normalized;
        UpdateHeaderFormatIndicator();
        Build();
    }

    private void MultiSelect_Click(object sender, RoutedEventArgs e)
    {
        SetMultiSelectMode(!_multiSelectMode);
    }

    private void BatchCancel_Click(object sender, RoutedEventArgs e)
    {
        SetMultiSelectMode(false);
    }

    private void SetMultiSelectMode(bool enabled)
    {
        _multiSelectMode = enabled;
        if (!enabled)
        {
            _selectedKeys.Clear();
        }
        foreach (var row in RealizedSongRows())
        {
            row.SelectionMode = enabled;
            var key = row.Tag as string ?? "";
            row.IsSelected = enabled && _selectedKeys.Contains(key);
        }
        UpdateBatchBar();
        if (!enabled && _pendingSilentRefresh)
        {
            _pendingSilentRefresh = false;
            _ = RefreshAsync(silent: true);
        }
    }

    private void UpdateBatchBar()
    {
        var isSongList = _tab is 0 or 3;
        MultiSelectButton.Visibility = isSongList ? Visibility.Visible : Visibility.Collapsed;
        MultiSelectText.Text = _multiSelectMode ? T("取消多选", "Cancel") : T("多选", "Multi-select");
        if (_multiSelectMode)
        {
            MultiSelectButton.Background = (Brush)Application.Current.Resources["SelectedBrush"];
            MultiSelectIcon.Foreground = (Brush)Application.Current.Resources["AccentBrush"];
        }
        else
        {
            MultiSelectButton.ClearValue(Button.BackgroundProperty);
            MultiSelectIcon.ClearValue(FontIcon.ForegroundProperty);
        }

        BatchActionBar.Visibility = isSongList && _multiSelectMode ? Visibility.Visible : Visibility.Collapsed;
        HeaderIndexText.Visibility = _multiSelectMode ? Visibility.Collapsed : Visibility.Visible;
        HeaderSelectAllCheck.Visibility = _multiSelectMode ? Visibility.Visible : Visibility.Collapsed;

        var selectedCount = _selectedKeys.Count;
        BatchSelectedCountText.Text = TF("已选 {0} 首", "{0} selected", selectedCount);
        var hasSelection = selectedCount > 0;
        BatchAddToPlaylistButton.IsEnabled = hasSelection;
        var isFavoritesView = _scope == "favorites" || (_scope == "server" && _tab == 3);
        BatchFavoriteText.Text = isFavoritesView
            ? LocalizationService.Get("Unfavorite")
            : T("收藏", "Favorite");
        BatchFavoriteIcon.Glyph = isFavoritesView ? "\uE006" : "\uEB51";
        BatchFavoriteButton.IsEnabled = hasSelection;
        var canDownloadScope = _scope != "local";
        BatchDownloadButton.Visibility = canDownloadScope ? Visibility.Visible : Visibility.Collapsed;
        BatchDownloadButton.IsEnabled = hasSelection && canDownloadScope;
        BatchDownloadText.Text = LocalizationService.Get("Download");
        BatchRemovePlaylistButton.Visibility = IsPlaylistDetailView ? Visibility.Visible : Visibility.Collapsed;
        BatchRemovePlaylistButton.IsEnabled = hasSelection && IsPlaylistDetailView;

        _updatingSelectAll = true;
        if (_songs.Count == 0)
        {
            HeaderSelectAllCheck.IsChecked = false;
            HeaderSelectAllCheck.IsEnabled = false;
        }
        else
        {
            HeaderSelectAllCheck.IsEnabled = true;
            var visibleSelected = _songs.Count(t => _selectedKeys.Contains(t.Key));
            HeaderSelectAllCheck.IsChecked = visibleSelected == 0
                ? false
                : visibleSelected == _songs.Count
                    ? true
                    : null;
        }
        _updatingSelectAll = false;
    }

    private void HeaderSelectAll_Click(object sender, RoutedEventArgs e)
    {
        if (_updatingSelectAll || _songs.Count == 0) return;
        var allVisibleSelected = _songs.All(t => _selectedKeys.Contains(t.Key));
        if (allVisibleSelected)
        {
            foreach (var track in _songs) _selectedKeys.Remove(track.Key);
        }
        else
        {
            foreach (var track in _songs) _selectedKeys.Add(track.Key);
        }
        foreach (var row in RealizedSongRows())
        {
            var key = row.Tag as string ?? "";
            row.IsSelected = _selectedKeys.Contains(key);
        }
        UpdateBatchBar();
        UpdateHeaderFormatIndicator();
        UpdateHeaderSubtitle();
        UpdateSongsFooter();
    }

    private async void BatchAddToPlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null || _selectedKeys.Count == 0) return;
        var keys = _selectedKeys.ToList();
        var flyout = ThemedDialogs.ApplyFlyoutTheme(new MenuFlyout());

        IReadOnlyList<PlaylistInfo> localPlaylists = Array.Empty<PlaylistInfo>();
        try { localPlaylists = await _backend.RequestPlaylistsAsync(); }
        catch (Exception ex) { AppLogger.Warn("CollectionView.BatchAddToPlaylist", $"Local playlists failed: {ex.Message}"); }

        IReadOnlyList<ServerPlaylistDto> serverPlaylists = Array.Empty<ServerPlaylistDto>();
        if (_scope is "server" or "serverPlaylist"
            || (_latestState?.Accounts.Any(a => a.Enabled && a.Status == "CONNECTED") == true))
        {
            try { serverPlaylists = await _backend.RequestServerPlaylistsAsync(timeoutMs: 8000); }
            catch (Exception ex) { AppLogger.Warn("CollectionView.BatchAddToPlaylist", $"Server playlists failed: {ex.Message}"); }
        }

        if (!IsLoaded) return;

        if (localPlaylists.Count == 0 && serverPlaylists.Count == 0)
        {
            flyout.Items.Add(new MenuFlyoutItem
            {
                Text = "暂无可用歌单，请先在“我的歌单”中新建",
                IsEnabled = false,
            });
            flyout.ShowAt(BatchAddToPlaylistButton);
            return;
        }

        foreach (var playlist in localPlaylists)
        {
            var targetName = playlist.Name;
            var item = new MenuFlyoutItem { Text = $"{targetName}（{playlist.Count} 首）" };
            item.Click += async (_, _) =>
            {
                try
                {
                    await _backend.AddToPlaylistAsync(targetName, keys);
                    SetMultiSelectMode(false);
                    _ = ShowToastAsync($"已加入歌单「{targetName}」（{keys.Count} 首）");
                }
                catch (Exception ex)
                {
                    _ = ShowToastAsync("加入歌单失败：" + ex.Message);
                }
            };
            flyout.Items.Add(item);
        }

        if (serverPlaylists.Count > 0)
        {
            if (localPlaylists.Count > 0) flyout.Items.Add(new MenuFlyoutSeparator());
            foreach (var sp in serverPlaylists)
            {
                var target = sp;
                var label = string.IsNullOrWhiteSpace(target.AccountName)
                    ? $"{target.Name}（服务器）"
                    : $"{target.Name}（{target.AccountName}）";
                var item = new MenuFlyoutItem { Text = label };
                item.Click += async (_, _) =>
                {
                    var added = 0;
                    foreach (var key in keys)
                    {
                        try
                        {
                            await _backend.AddToServerPlaylistAsync(target.Account, target.Id, key);
                            added++;
                        }
                        catch (Exception ex)
                        {
                            AppLogger.Warn("CollectionView.AddToServerPlaylist", $"Failed adding {key} to {target.Name}: {ex.Message}");
                        }
                    }
                    SetMultiSelectMode(false);
                    _ = ShowToastAsync(added > 0
                        ? $"已加入服务器歌单「{target.Name}」（{added} 首）"
                        : "加入服务器歌单失败");
                };
                flyout.Items.Add(item);
            }
        }

        if (IsLoaded) flyout.ShowAt(BatchAddToPlaylistButton);
    }

    private async void BatchFavorite_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null || _selectedKeys.Count == 0) return;
        var keys = _selectedKeys.ToList();
        var isFavoritesView = _scope == "favorites" || (_scope == "server" && _tab == 3);
        BatchFavoriteButton.IsEnabled = false;
        try
        {
            if (isFavoritesView)
            {
                var removed = await _backend.UnfavoriteBatchAsync(keys);
                var keySet = new HashSet<string>(keys);
                _tracks = _tracks.Where(t => !keySet.Contains(t.Key)).ToList();
                _total = Math.Max(0, _total - removed);
                _tracksRevision++;
                SetMultiSelectMode(false);
                Build();
                _ = ShowToastAsync(LocalizationService.IsChinese
                    ? $"已取消收藏 {Math.Max(removed, keys.Count)} 首歌曲"
                    : $"Removed {Math.Max(removed, keys.Count)} songs from favorites");
                await RefreshAsync(silent: true);
                return;
            }
            var (added, skipped) = await _backend.FavoriteBatchAsync(keys);
            var addedSet = new HashSet<string>(keys);
            foreach (var t in _tracks)
            {
                if (addedSet.Contains(t.Key)) t.IsFavorite = true;
            }
            foreach (var row in RealizedSongRows())
            {
                var key = row.Tag as string ?? "";
                if (addedSet.Contains(key)) row.IsFavorite = true;
            }
            SetMultiSelectMode(false);
            var msg = added > 0 && skipped > 0
                ? $"已收藏 {added} 首歌曲（{skipped} 首已在收藏中）"
                : added > 0
                    ? $"已收藏 {added} 首歌曲"
                    : "所选歌曲均已收藏";
            _ = ShowToastAsync(msg);
            await RefreshAsync(silent: true);
        }
        catch (Exception ex)
        {
            _ = ShowToastAsync((isFavoritesView ? "批量取消收藏失败：" : "批量收藏失败：") + ex.Message);
            UpdateBatchBar();
        }
    }

    private async void BatchDownload_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null || _selectedKeys.Count == 0) return;
        var keys = _selectedKeys.ToList();
        BatchDownloadButton.IsEnabled = false;
        try
        {
            var res = await DownloadManager.DownloadServerBatchAsync(_backend, keys, XamlRoot);
            if (res is not null && (res.Downloaded > 0 || (res.Skipped > 0 && res.Failed == 0)))
            {
                SetMultiSelectMode(false);
            }
            else
            {
                UpdateBatchBar();
            }
        }
        catch (OperationCanceledException)
        {
            UpdateBatchBar();
        }
        catch (Exception ex)
        {
            AppLogger.Error("CollectionView.BatchDownload_Click", "Batch download failed", ex);
            _ = ShowToastAsync((LocalizationService.Get("Download failed: ")) + ex.Message);
            UpdateBatchBar();
        }
    }

    private async void BatchRemovePlaylist_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null || !IsPlaylistDetailView || _selectedKeys.Count == 0) return;
        var keys = _selectedKeys.ToList();
        var playlistTitle = !string.IsNullOrEmpty(_openServerPlaylistName) ? _openServerPlaylistName : _playlist;
        try
        {
            var confirmed = await ThemedDialogs.ShowConfirmDeleteAsync(
                this,
                "从歌单移除",
                $"确定从「{playlistTitle}」移除选中的 {keys.Count} 首歌曲？",
                !string.IsNullOrEmpty(_openServerPlaylistId)
                    ? "此操作会同步更新服务器歌单内容。"
                    : "",
                "移除");
            if (!confirmed) return;

            if (!string.IsNullOrEmpty(_openServerPlaylistId))
            {
                var trackList = _tracks.ToList();
                var indices = keys
                    .Select(key => trackList.FindIndex(t => t.Key == key))
                    .Where(index => index >= 0)
                    .Distinct()
                    .OrderByDescending(index => index)
                    .ToList();
                foreach (var index in indices)
                {
                    await _backend.EditServerPlaylistAsync(_openServerPlaylistAccount, _openServerPlaylistId,
                        "removeSong", index: index);
                }
                SetMultiSelectMode(false);
                _ = ShowToastAsync($"已从歌单移除 {indices.Count} 首歌曲");
                await OpenServerPlaylistAsync(_openServerPlaylistAccount, _openServerPlaylistId, _openServerPlaylistName);
                PlaylistMutated?.Invoke(_openServerPlaylistAccount, _openServerPlaylistId);
            }
            else if (!string.IsNullOrEmpty(_playlist))
            {
                await _backend.RemoveFromPlaylistAsync(_playlist, keys);
                SetMultiSelectMode(false);
                _ = ShowToastAsync($"已从歌单移除 {keys.Count} 首歌曲");
                await RefreshAsync();
                PlaylistMutated?.Invoke("", "");
            }
        }
        catch (Exception ex)
        {
            _ = ShowToastAsync("移除失败：" + ex.Message);
            UpdateBatchBar();
        }
    }

    private async Task ShowToastAsync(string message)
    {
        var token = ++_toastToken;
        ToastText.Text = message;
        ToastBanner.Visibility = Visibility.Visible;
        await Task.Delay(2400);
        if (token == _toastToken)
        {
            ToastBanner.Visibility = Visibility.Collapsed;
        }
    }

    private void PlayAll_Click(object sender, RoutedEventArgs e) => _ = PlayAsync(0);

    private async void Shuffle_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null || _songs.Count == 0) return;
        try
        {
            var keys = _songs.OrderBy(_ => Guid.NewGuid()).Select(t => t.Key).ToList();
            await _backend.PlayListAsync(keys, 0);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("CollectionView.Shuffle", ex.Message);
            if (IsLoaded) _ = ShowToastAsync(T("播放失败：", "Playback failed: ") + ex.Message);
        }
    }

    private void SetTab(int tab) => SetTabInternal(tab, notifyHistory: true);

    private void SetTabInternal(int tab, bool notifyHistory)
    {
        var previousTab = _tab;
        var leavingServerPlaylist = !_standaloneServerPlaylist && !string.IsNullOrEmpty(_openServerPlaylistId);
        if (tab == previousTab && !leavingServerPlaylist) return;
        if (leavingServerPlaylist)
        {
            _openServerPlaylistAccount = "";
            _openServerPlaylistId = "";
            _openServerPlaylistName = "";
            _qualityFilter = "";
            UpdateHeaderFormatIndicator();
        }
        else if (_scope == "server" && ((previousTab == 3 && tab != 3) || (previousTab != 3 && tab == 3)))
        {
            _qualityFilter = "";
            UpdateHeaderFormatIndicator();
        }
        if (_multiSelectMode)
        {
            _multiSelectMode = false;
            _selectedKeys.Clear();
        }
        if (tab == 6)
        {
            _recommendationOrder.Clear();
        }
        _tab = tab;
        UpdateTabs();
        UpdateHeaderSubtitle();
        if (notifyHistory)
        {
            TabChanged?.Invoke(tab);
        }

        // Fast-path memory cache switching for server scope (never re-fetch on tab click when already loaded).
        if (_scope == "server" && !leavingServerPlaylist)
        {
            if (previousTab == 3 && tab is 0 or 1 or 2 or 6)
            {
                _cachedServerFavTracks = _tracks;
                _cachedServerFavTotal = _total;
                if (_cachedServerAllTracks is not null)
                {
                    _tracks = _cachedServerAllTracks;
                    _total = _cachedServerAllTotal;
                    _tracksRevision++;
                    Build();
                    AnimateActiveTabSurface();
                    return;
                }
            }
            else if (previousTab is 0 or 1 or 2 or 6 && tab == 3)
            {
                _cachedServerAllTracks = _tracks;
                _cachedServerAllTotal = _total;
                if (_cachedServerFavTracks is not null)
                {
                    _tracks = _cachedServerFavTracks;
                    _total = _cachedServerFavTotal;
                    _tracksRevision++;
                    Build();
                    AnimateActiveTabSurface();
                    return;
                }
            }
            else if (tab == 4 && _serverPlaylistsLoaded)
            {
                Build();
                AnimateActiveTabSurface();
                return;
            }
            else if (tab == 5 && _serverRadiosLoaded)
            {
                Build();
                AnimateActiveTabSurface();
                return;
            }
        }

        if (tab is 3 or 4 or 5 || leavingServerPlaylist || previousTab == 3)
        {
            _ = RefreshAsync();
        }
        else
        {
            Build();
            AnimateActiveTabSurface();
        }
    }

    private void AnimateActiveTabSurface()
    {
        UIElement? target = _tab switch
        {
            1 or 6 => AlbumsGrid,
            2 => ArtistsGrid,
            4 => ServerPlaylistsScroll,
            5 => ServerRadiosScroll,
            _ => SongsTableContainer,
        };
        if (target is null) return;
        try
        {
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(target);
            var compositor = visual.Compositor;
            var anim = compositor.CreateScalarKeyFrameAnimation();
            anim.InsertKeyFrame(0f, 0.86f);
            anim.InsertKeyFrame(1f, 1f);
            anim.Duration = TimeSpan.FromMilliseconds(110);
            visual.StartAnimation("Opacity", anim);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("CollectionView.AnimateActiveTabSurface", ex.Message);
        }
    }

    private void UpdateTabs()
    {
        var selected = (Brush)Application.Current.Resources["SelectedBrush"];
        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var (button, index) in new[]
                 {
                     (SongsTab, 0), (AlbumsTab, 1), (ArtistsTab, 2),
                     (RecommendationsTab, 6), (FavoritesTab, 3), (ServerPlaylistsTab, 4), (ServerRadiosTab, 5),
                 })
        {
            var active = index == _tab;
            button.Background = active ? selected : transparent;
            FeatureTypography.Apply(button, active);
            button.BorderThickness = new Thickness(0);
        }
    }

    private static string FormatTime(long milliseconds)
    {
        if (milliseconds <= 0) return "";
        var total = TimeSpan.FromMilliseconds(milliseconds);
        return total.TotalHours >= 1
            ? $"{(int)total.TotalHours}:{total.Minutes:00}:{total.Seconds:00}"
            : $"{total.Minutes}:{total.Seconds:00}";
    }
}
