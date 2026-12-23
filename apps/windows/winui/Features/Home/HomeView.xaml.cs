using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Library;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Home;

/// <summary>
/// Home with the four original sections and real data: Discover, Recently added,
/// Recently played, Most played. Uses a fixed data-bound ObservableCollection with
/// in-place diff updates so cold startup, tab switches, and refreshes never tear down
/// the GridView visual tree or flash the page.
/// </summary>
public sealed partial class HomeView : UserControl
{
    private static readonly string[] SectionOrder = { "RANDOM", "RECENT", "PLAYED", "FREQUENT" };
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);

    private readonly Dictionary<string, string> _sectionLabels = new()
    {
        ["RANDOM"] = "Random picks",
        ["RECENT"] = "Recently added",
        ["PLAYED"] = "Recently played",
        ["FREQUENT"] = "Most played",
    };

    private sealed class CardSpec
    {
        public required string CardId { get; init; }
        public required string Title { get; init; }
        public required string Subtitle { get; init; }
        public required bool IsOnline { get; init; }
        public string RawAlbum { get; init; } = "";
        public string Artist { get; init; } = "";
        public IReadOnlyList<string> TrackKeys { get; init; } = Array.Empty<string>();
        public TrackDto? CoverTrack { get; init; }
        public PluginTrackDto? OnlineTrack { get; init; }
        public string CoverIdentity { get; init; } = "";
        public string RemoteCoverUrl { get; init; } = "";
    }

    // Fixed collection bound once to AlbumsGrid.ItemsSource — never reassigned or cleared on refresh.
    private readonly ObservableCollection<HomeCardItem> _cards = new();

    private BackendClient? _backend;
    private CoverCache? _covers;
    private HomeData? _data;
    private List<PluginTrackDto> _onlineHotTracks = new();
    private string _section = "RANDOM";
    private string _displayName = "";
    private string _homeSignature = "";
    private string _tabsSignature = "";
    private bool _refreshing;
    private bool _cacheDirty;
    private bool _isClosed;
    private bool _applyingCards;
    private bool _pendingHomeReload;
    private bool _pendingHomeReloadSilent = true;
    private Task? _inFlightHomeTask;
    private int _homeLoadRequestId;
    private int _onlineHotRequestId;
    private long _lastLoadedTicks;
    private long _lastFailedTicks;
    private double _savedScrollOffset;

    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _onlineHotCts;
    private CancellationTokenSource? _coverCts;
    private ScrollViewer? _gridScrollViewer;
    private int _inFlightCoverLoads;
    private const int MaxConcurrentViewportCovers = 18;

    private Button? _playAll;
    private RefreshButton? _refresh;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _statusClearTimer;
    private readonly HashSet<string> _dismissedHandoffKeys = new(StringComparer.Ordinal);
    private NowPlayingEntryDto? _activeHandoff;
    private string _handoffCoverTrackKey = "";
    private bool _handoffBusy;

    public event Action<string, string>? AlbumOpened;
    public event Action<string>? SectionChanged;

    public string CurrentSection => _section;

    public HomeView()
    {
        InitializeComponent();
        AlbumsGrid.ItemsSource = _cards;
        AlbumsGrid.ContainerContentChanging += AlbumsGrid_ContainerContentChanging;
        Loaded += HomeView_Loaded;
        Unloaded += HomeView_Unloaded;
    }

    public void MarkClosed()
    {
        _isClosed = true;
        _statusClearTimer?.Stop();
        _statusClearTimer = null;
        DetachGridScrollViewer();
        Interlocked.Increment(ref _homeLoadRequestId);
        Interlocked.Increment(ref _onlineHotRequestId);
        CancelPendingLoad();
        CancelPendingOnlineHot();
        CancelPendingCovers();
    }

    public void SetDisplayName(string? displayName)
    {
        var normalized = (displayName ?? "").Trim();
        if (string.Equals(_displayName, normalized, StringComparison.Ordinal)) return;
        _displayName = normalized;
        if (_data is not null && !_isClosed) Header.Subtitle = BuildSubtitle(_data);
    }

    public void SetSectionFromHistory(string section)
    {
        if (string.IsNullOrWhiteSpace(section) || section == _section) return;
        _section = section;
        EnsureTabsBuilt();
        RebuildCurrentSectionInPlace();
    }

    public double CaptureScrollOffset() => FindScrollViewer(AlbumsGrid)?.VerticalOffset ?? _savedScrollOffset;

    public void RestoreScrollOffset(double offset)
    {
        if (offset <= 0 || _isClosed) return;
        _savedScrollOffset = offset;
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (_isClosed) return;
            FindScrollViewer(AlbumsGrid)?.ChangeView(null, offset, null, true);
        });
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

    private void HomeView_Loaded(object sender, RoutedEventArgs e)
    {
        if (_isClosed) return;
        if (_coverCts is null || _coverCts.IsCancellationRequested)
        {
            _coverCts = new CancellationTokenSource();
        }
        AttachGridScrollViewer();
        if (_savedScrollOffset > 0)
        {
            var offset = _savedScrollOffset;
            DispatcherQueue?.TryEnqueue(() =>
            {
                if (_isClosed) return;
                AttachGridScrollViewer();
                (_gridScrollViewer ?? FindScrollViewer(AlbumsGrid))?.ChangeView(null, offset, null, true);
                ResumeMissingCovers();
            });
        }
        else
        {
            DispatcherQueue?.TryEnqueue(() =>
            {
                if (_isClosed) return;
                AttachGridScrollViewer();
                ResumeMissingCovers();
            });
        }
    }

    private void HomeView_Unloaded(object sender, RoutedEventArgs e)
    {
        var sv = _gridScrollViewer ?? FindScrollViewer(AlbumsGrid);
        if (sv is not null)
        {
            _savedScrollOffset = sv.VerticalOffset;
        }
        DetachGridScrollViewer();
        CancelPendingCovers();
    }

    private void AttachGridScrollViewer()
    {
        var sv = FindScrollViewer(AlbumsGrid);
        if (sv is null || ReferenceEquals(_gridScrollViewer, sv)) return;
        DetachGridScrollViewer();
        _gridScrollViewer = sv;
        _gridScrollViewer.ViewChanged += GridScrollViewer_ViewChanged;
    }

    private void DetachGridScrollViewer()
    {
        if (_gridScrollViewer is null) return;
        _gridScrollViewer.ViewChanged -= GridScrollViewer_ViewChanged;
        _gridScrollViewer = null;
    }

    private void GridScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_isClosed) return;
        ResumeMissingCovers();
    }

    /// <summary>
    /// Called when switching back to Home from another route.
    /// Keeps existing in-memory cards and scroll offset untouched (zero flicker),
    /// only triggering a silent in-place refresh if never loaded, marked dirty, or cache expired.
    /// </summary>
    public void OnNavigatedTo()
    {
        if (_isClosed || _backend is null) return;
        if (_data is null)
        {
            EnsureInitialLoad();
            return;
        }
        ResumeMissingCovers();
        var cacheExpired = _lastLoadedTicks > 0
            && (Environment.TickCount64 - _lastLoadedTicks) > (long)CacheTtl.TotalMilliseconds;
        if (_cacheDirty || cacheExpired)
        {
            _cacheDirty = false;
            _ = LoadAsync(silent: true);
        }
    }

    public void MarkDirty() => _cacheDirty = true;

    public void EnsureInitialLoad()
    {
        if (_isClosed || _backend is null || !_backend.IsRunning || _data is not null || _refreshing) return;
        if (_inFlightHomeTask is not null && !_inFlightHomeTask.IsCompleted) return;
        if (_lastFailedTicks > 0 && (Environment.TickCount64 - _lastFailedTicks) < 3000) return;
        _ = LoadAsync(silent: false);
    }

    public void OnConnectedServerCountChanged(int connectedCount)
    {
        if (_isClosed || _backend is null || connectedCount <= 0) return;
        if (!IsLoaded)
        {
            _cacheDirty = true;
            return;
        }
        if (_data is null || _data.Connected < connectedCount)
        {
            _ = LoadAsync(silent: true);
        }
    }

    private void CancelPendingLoad()
    {
        var cts = Interlocked.Exchange(ref _loadCts, null);
        if (cts is null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        try { cts.Dispose(); } catch (ObjectDisposedException) { }
    }

    private void CancelPendingOnlineHot()
    {
        var cts = Interlocked.Exchange(ref _onlineHotCts, null);
        if (cts is null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        try { cts.Dispose(); } catch (ObjectDisposedException) { }
    }

    private (int RequestId, CancellationToken Token) BeginLoadRequest()
    {
        var reqId = Interlocked.Increment(ref _homeLoadRequestId);
        CancelPendingLoad();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        return (reqId, cts.Token);
    }

    private (int RequestId, CancellationToken Token) BeginOnlineHotRequest()
    {
        var reqId = Interlocked.Increment(ref _onlineHotRequestId);
        CancelPendingOnlineHot();
        var cts = new CancellationTokenSource();
        _onlineHotCts = cts;
        return (reqId, cts.Token);
    }

    private bool IsOnlineHotCurrent(int reqId, CancellationToken ct) =>
        !_isClosed && !ct.IsCancellationRequested && reqId == Volatile.Read(ref _onlineHotRequestId);

    private CancellationToken EnsureCoverToken()
    {
        if (_coverCts is null || _coverCts.IsCancellationRequested)
        {
            CancelPendingCovers();
            _coverCts = new CancellationTokenSource();
        }
        return _coverCts.Token;
    }

    private void CancelPendingCovers()
    {
        var cts = Interlocked.Exchange(ref _coverCts, null);
        if (cts is null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        try { cts.Dispose(); } catch (ObjectDisposedException) { }
    }

    private void AlbumsGrid_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        try
        {
            if (args.InRecycleQueue || _isClosed) return;
            if (args.Item is HomeCardItem card && card.Cover is null && !card.CoverLoading)
            {
                if (!card.IsOnline && card.CoverTrack is not null && _covers?.TryGetCached(card.CoverTrack, 224) is { } cached)
                {
                    card.Cover = cached;
                    return;
                }
                DispatcherQueue?.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    if (!_isClosed && card.Cover is null && !card.CoverLoading)
                    {
                        TriggerItemCover(card, bypassConcurrencyCap: false);
                    }
                });
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("HomeView.AlbumsGrid_ContainerContentChanging", "Home card bind failed", ex);
        }
    }

    /// <summary>
    /// Dynamically resumes missing covers for the currently visible viewport (plus a small
    /// lookahead buffer) at any scroll position, with no hard card-index cutoff.
    /// </summary>
    private void ResumeMissingCovers()
    {
        if (_isClosed || _cards.Count == 0) return;

        var total = _cards.Count;
        if (AlbumsGrid.ItemsPanelRoot is ItemsWrapGrid wrap
            && wrap.FirstVisibleIndex >= 0
            && wrap.LastVisibleIndex >= wrap.FirstVisibleIndex)
        {
            var first = Math.Clamp(wrap.FirstVisibleIndex, 0, total - 1);
            var last = Math.Clamp(wrap.LastVisibleIndex, first, total - 1);

            // Prioritize strictly visible cards first.
            for (var i = first; i <= last; i++)
            {
                var card = _cards[i];
                if (card.Cover is null && !card.CoverLoading)
                {
                    TriggerItemCover(card, bypassConcurrencyCap: false);
                }
            }

            // Pre-warm a small lookahead/lookbehind buffer around the visible viewport.
            var bufStart = Math.Max(0, first - 6);
            var bufEnd = Math.Min(total - 1, last + 12);
            for (var i = bufStart; i <= bufEnd; i++)
            {
                if (i >= first && i <= last) continue;
                var card = _cards[i];
                if (card.Cover is null && !card.CoverLoading)
                {
                    TriggerItemCover(card, bypassConcurrencyCap: false);
                }
            }
            return;
        }

        // Fallback before ItemsWrapGrid reports visible indices: trigger all realized containers.
        var anyRealized = false;
        for (var i = 0; i < total; i++)
        {
            if (AlbumsGrid.ContainerFromIndex(i) is not null)
            {
                anyRealized = true;
                var card = _cards[i];
                if (card.Cover is null && !card.CoverLoading)
                {
                    TriggerItemCover(card, bypassConcurrencyCap: false);
                }
            }
        }
        if (!anyRealized)
        {
            var initial = Math.Min(total, MaxConcurrentViewportCovers);
            for (var i = 0; i < initial; i++)
            {
                var card = _cards[i];
                if (card.Cover is null && !card.CoverLoading)
                {
                    TriggerItemCover(card, bypassConcurrencyCap: false);
                }
            }
        }
    }

    public void Configure(BackendClient backend)
    {
        _backend = backend;
        _covers = CoverCache.For(backend);
        BuildActions();
        Header.Title = LocalizationService.Get("Home");
        Header.Subtitle = "";
        if (backend.IsRunning)
        {
            _ = LoadAsync(silent: false);
        }
        else
        {
            EmptyText.Text = LocalizationService.IsChinese
                ? "正在连接音频引擎…"
                : "Connecting to the audio engine…";
            EmptyText.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Manual or source-change refresh; updates existing cards in-place without clearing.</summary>
    public Task RefreshAsync()
    {
        if (!IsLoaded)
        {
            _cacheDirty = true;
            return Task.CompletedTask;
        }
        return LoadAsync(silent: true);
    }

    public void RefreshLocalization()
    {
        if (_isClosed) return;
        BuildActions();
        Header.Title = LocalizationService.Get("Home");
        if (_data is not null) Header.Subtitle = BuildSubtitle(_data);
        RefreshHandoffLocalization();
        _tabsSignature = "";
        EnsureTabsBuilt();
        RebuildCurrentSectionInPlace();
    }

    private void RefreshHandoffLocalization()
    {
        HandoffStatusText.Text = LocalizationService.Get("Playing now");
        HandoffContinueText.Text = LocalizationService.Get("Continue on this device");
        ThemedDialogs.SetToolTip(HandoffDismissButton, LocalizationService.Get("Dismiss handoff"));
    }

    public void SetHandoffEntries(IReadOnlyList<NowPlayingEntryDto> entries, bool clearDismissed = false)
    {
        if (_isClosed) return;
        if (clearDismissed)
        {
            _dismissedHandoffKeys.Clear();
        }
        NowPlayingEntryDto? next = null;
        for (var i = 0; i < entries.Count; i++)
        {
            var candidate = entries[i];
            if (!_dismissedHandoffKeys.Contains(candidate.DismissKey))
            {
                next = candidate;
                break;
            }
        }
        _activeHandoff = next;
        if (next is null)
        {
            HandoffCard.Visibility = Visibility.Collapsed;
            _handoffCoverTrackKey = "";
            HandoffCoverImage.Source = null;
            HandoffCoverPlaceholder.Visibility = Visibility.Visible;
            return;
        }
        RefreshHandoffLocalization();
        HandoffDeviceText.Text = next.PlayerName;
        HandoffTitleText.Text = next.Track.Title;
        HandoffArtistText.Text = string.IsNullOrWhiteSpace(next.Track.Album)
            ? next.Track.Artist
            : $"{next.Track.Artist} · {next.Track.Album}";
        UpdateHandoffProgress(next);
        HandoffCard.Visibility = Visibility.Visible;
        if (!string.Equals(_handoffCoverTrackKey, next.Track.Key, StringComparison.Ordinal))
        {
            _handoffCoverTrackKey = next.Track.Key;
            HandoffCoverImage.Source = null;
            HandoffCoverPlaceholder.Visibility = Visibility.Visible;
            _ = LoadHandoffCoverAsync(next.Track);
        }
    }

    private void UpdateHandoffProgress(NowPlayingEntryDto entry)
    {
        if (entry.Track.DurationMs <= 0)
        {
            HandoffProgressHost.Visibility = Visibility.Collapsed;
            return;
        }
        var elapsedMs = Math.Max(0.0, entry.MinutesAgo * 60_000.0);
        var ratio = Math.Clamp(elapsedMs / entry.Track.DurationMs, 0.06, 0.94);
        HandoffProgressHost.Visibility = Visibility.Visible;
        var totalWidth = HandoffProgressHost.ActualWidth;
        HandoffProgressFill.Width = totalWidth > 0 ? totalWidth * ratio : 0;
    }

    private void HandoffProgressHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_activeHandoff is not null)
        {
            UpdateHandoffProgress(_activeHandoff);
        }
    }

    private async Task LoadHandoffCoverAsync(TrackDto track)
    {
        var covers = _covers;
        if (covers is null || _isClosed) return;
        try
        {
            var bmp = covers.TryGetCached(track, 96) ?? await covers.GetAsync(track, 96, CancellationToken.None);
            if (_isClosed || !string.Equals(_handoffCoverTrackKey, track.Key, StringComparison.Ordinal)) return;
            RunOnUi(() =>
            {
                if (_isClosed || !string.Equals(_handoffCoverTrackKey, track.Key, StringComparison.Ordinal)) return;
                if (bmp is not null)
                {
                    HandoffCoverImage.Source = bmp;
                    HandoffCoverPlaceholder.Visibility = Visibility.Collapsed;
                }
            });
        }
        catch (Exception ex)
        {
            AppLogger.Diag("HomeView.LoadHandoffCoverAsync", $"Cover load skipped: {ex.Message}");
        }
    }

    private void HandoffDismiss_Click(object sender, RoutedEventArgs e)
    {
        if (_activeHandoff is not null)
        {
            _dismissedHandoffKeys.Add(_activeHandoff.DismissKey);
            _activeHandoff = null;
        }
        HandoffCard.Visibility = Visibility.Collapsed;
    }

    private async void HandoffContinue_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null || _activeHandoff is null || _handoffBusy) return;
        var target = _activeHandoff;
        _handoffBusy = true;
        HandoffContinueButton.IsEnabled = false;
        try
        {
            await _backend.PlayHandoffAsync(target.Track.Key);
            _dismissedHandoffKeys.Add(target.DismissKey);
            if (ReferenceEquals(_activeHandoff, target))
            {
                _activeHandoff = null;
                HandoffCard.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("HomeView.HandoffContinue_Click", $"Handoff playback failed: {ex.Message}", ex);
            if (_data is not null && !_isClosed)
            {
                var baseSubtitle = BuildSubtitle(_data);
                Header.Subtitle = baseSubtitle + " · " + LocalizationService.Get("Refresh failed: ") + ex.Message;
                ScheduleClearRefreshStatus(_homeSignature, baseSubtitle, Volatile.Read(ref _homeLoadRequestId));
            }
        }
        finally
        {
            _handoffBusy = false;
            HandoffContinueButton.IsEnabled = true;
        }
    }

    public void RefreshOnlineHotTracks()
    {
        if (_isClosed || _backend is null) return;
        if (!IsLoaded)
        {
            _cacheDirty = true;
            return;
        }
        _ = RefreshOnlineHotTracksOnlyAsync();
    }

    private void BuildActions()
    {
        _playAll = new Button
        {
            Content = LocalizationService.Get("Play all"),
            CornerRadius = new CornerRadius(8),
            IsEnabled = CurrentTracks.Count > 0 || (_section == "RANDOM" && _onlineHotTracks.Count > 0),
        };
        _playAll.Click += (_, _) => _ = PlaySectionAsync();

        _refresh = new RefreshButton
        {
            IsRefreshing = _refreshing,
        };
        _refresh.Click += (_, _) => _ = ForceRefreshAsync();

        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(_playAll);
        panel.Children.Add(_refresh);
        Header.Actions = panel;
    }

    private void SetRefreshButtonBusy(bool busy)
    {
        _refreshing = busy;
        if (_refresh is not null)
        {
            _refresh.IsRefreshing = busy;
        }
    }

    private async Task ForceRefreshAsync()
    {
        if (_backend is null || _isClosed || _refreshing) return;
        _cacheDirty = false;
        _pendingHomeReload = false;
        var (reqId, ct) = BeginLoadRequest();
        SetRefreshButtonBusy(true);
        try
        {
            try
            {
                await _backend.RefreshServerAsync();
            }
            catch (Exception ex)
            {
                AppLogger.Warn("HomeView.ForceRefreshAsync.RefreshServer", ex.Message);
            }
            if (!IsRequestCurrent(reqId, ct)) return;

            var homeTask = _backend.RequestHomeAsync(refresh: true, cancellationToken: ct);
            var hotTask = FetchOnlineHotSafeAsync(forceRefresh: true, ct);
            await Task.WhenAll(homeTask, hotTask);
            if (!IsRequestCurrent(reqId, ct)) return;

            var data = homeTask.Result;
            var hot = hotTask.Result;
            RunOnUi(() =>
            {
                if (!IsRequestCurrent(reqId, ct)) return;
                _data = data;
                if (hot is not null) _onlineHotTracks = hot;
                _homeSignature = BuildHomeSignature(data);
                _lastLoadedTicks = Environment.TickCount64;
                _lastFailedTicks = 0;

                EnsureValidSection(data);
                EnsureTabsBuilt();
                RebuildCurrentSectionInPlace();

                var baseSubtitle = BuildSubtitle(data);
                Header.Subtitle = baseSubtitle + " · " + LocalizationService.Get("Home refreshed");
                var snapshot = _homeSignature;
                ScheduleClearRefreshStatus(snapshot, baseSubtitle, reqId);
            });
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer refresh click
        }
        catch (Exception ex)
        {
            AppLogger.Error("HomeView.ForceRefreshAsync", "Home refresh failed", ex);
            RunOnUi(() =>
            {
                if (!IsRequestCurrent(reqId, ct)) return;
                var errMsg = LocalizationService.Get("Home refresh failed: ") + ex.Message;
                if (_data is null && _cards.Count == 0)
                {
                    EmptyText.Text = errMsg;
                    EmptyText.Visibility = Visibility.Visible;
                }
                else if (_data is not null)
                {
                    Header.Subtitle = BuildSubtitle(_data) + " · " + errMsg;
                }
            });
        }
        finally
        {
            RunOnUi(() =>
            {
                if (!_isClosed)
                {
                    SetRefreshButtonBusy(false);
                }
            });
        }
    }

    private void ScheduleClearRefreshStatus(string expectedSignature, string baseSubtitle, int reqId)
    {
        _statusClearTimer?.Stop();
        var dq = DispatcherQueue;
        if (dq is null) return;
        var timer = dq.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(2500);
        timer.IsRepeating = false;
        timer.Tick += (s, _) =>
        {
            s.Stop();
            if (_isClosed) return;
            if (reqId == Volatile.Read(ref _homeLoadRequestId) && _homeSignature == expectedSignature && !_refreshing)
            {
                Header.Subtitle = baseSubtitle;
            }
        };
        _statusClearTimer = timer;
        timer.Start();
    }

    public Task LoadAsync(bool silent = false)
    {
        if (_backend is null || _isClosed || _refreshing) return Task.CompletedTask;
        if (!IsLoaded && _data is not null && silent)
        {
            _cacheDirty = true;
            return Task.CompletedTask;
        }
        if (_inFlightHomeTask is { IsCompleted: false } existing)
        {
            _pendingHomeReload = true;
            _pendingHomeReloadSilent = _pendingHomeReloadSilent && silent;
            return existing;
        }
        var task = RunSingleFlightLoadLoopAsync(silent);
        _inFlightHomeTask = task;
        return task;
    }

    private async Task RunSingleFlightLoadLoopAsync(bool initialSilent)
    {
        var silent = initialSilent;
        try
        {
            while (!_isClosed && _backend is not null && !_refreshing)
            {
                _pendingHomeReload = false;
                _pendingHomeReloadSilent = true;
                await ExecuteSingleLoadAsync(silent);
                if (!_pendingHomeReload || _isClosed || _refreshing) break;
                silent = _pendingHomeReloadSilent;
            }
        }
        finally
        {
            _inFlightHomeTask = null;
        }
    }

    private async Task ExecuteSingleLoadAsync(bool silent)
    {
        if (_backend is null || _isClosed) return;
        var (reqId, ct) = BeginLoadRequest();
        var isColdEmpty = _data is null && _cards.Count == 0;
        if (!silent && isColdEmpty)
        {
            LoadingRing.IsActive = true;
            EmptyText.Visibility = Visibility.Collapsed;
        }

        try
        {
            var homeTask = _backend.RequestHomeAsync(refresh: false, cancellationToken: ct);
            var needHot = _onlineHotTracks.Count == 0;
            Task<List<PluginTrackDto>?>? hotTask = needHot ? FetchOnlineHotSafeAsync(forceRefresh: false, ct) : null;

            var data = await homeTask;
            if (!IsRequestCurrent(reqId, ct)) return;

            var hotAlreadyMerged = false;
            if (hotTask is not null && hotTask.IsCompletedSuccessfully)
            {
                var hot = await hotTask;
                if (hot is not null) _onlineHotTracks = hot;
                hotAlreadyMerged = true;
            }

            var signature = BuildHomeSignature(data);
            var skipHomeApply = silent && signature == _homeSignature && _cards.Count > 0 && hotAlreadyMerged;

            if (!skipHomeApply)
            {
                RunOnUi(() =>
                {
                    if (!IsRequestCurrent(reqId, ct)) return;
                    _homeSignature = signature;
                    _data = data;
                    _lastLoadedTicks = Environment.TickCount64;
                    _lastFailedTicks = 0;
                    Header.Subtitle = BuildSubtitle(data);
                    EnsureValidSection(data);
                    EnsureTabsBuilt();
                    RebuildCurrentSectionInPlace();
                    LoadingRing.IsActive = false;
                });
            }

            // Merge online hot tracks in-place as soon as they arrive without blocking initial render.
            if (hotTask is not null && !hotAlreadyMerged)
            {
                var hot = await hotTask;
                if (!IsRequestCurrent(reqId, ct) || hot is null || hot.Count == 0) return;

                var changed = hot.Count != _onlineHotTracks.Count ||
                    !hot.Select(x => x.Key).SequenceEqual(_onlineHotTracks.Select(x => x.Key));
                if (!changed) return;

                RunOnUi(() =>
                {
                    if (!IsRequestCurrent(reqId, ct)) return;
                    _onlineHotTracks = hot;
                    if (_section == "RANDOM")
                    {
                        MergeOnlineCardsInPlace();
                    }
                });
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer request
        }
        catch (Exception ex)
        {
            _lastFailedTicks = Environment.TickCount64;
            AppLogger.Error("HomeView.LoadAsync", "Failed to load Home", ex);
            RunOnUi(() =>
            {
                if (!IsRequestCurrent(reqId, ct)) return;
                if (!silent && _data is null && _cards.Count == 0)
                {
                    EmptyText.Text = LocalizationService.Get("Home refresh failed: ") + ex.Message;
                    EmptyText.Visibility = Visibility.Visible;
                }
            });
        }
        finally
        {
            RunOnUi(() =>
            {
                if (!_isClosed)
                {
                    LoadingRing.IsActive = false;
                }
            });
        }
    }

    private async Task RefreshOnlineHotTracksOnlyAsync()
    {
        if (_backend is null || _isClosed) return;
        var (hotReqId, ct) = BeginOnlineHotRequest();
        try
        {
            var hot = await FetchOnlineHotSafeAsync(forceRefresh: true, ct);
            if (!IsOnlineHotCurrent(hotReqId, ct) || hot is null) return;

            var changed = hot.Count != _onlineHotTracks.Count ||
                !hot.Select(x => x.Key).SequenceEqual(_onlineHotTracks.Select(x => x.Key));
            if (!changed) return;

            RunOnUi(() =>
            {
                if (!IsOnlineHotCurrent(hotReqId, ct)) return;
                _onlineHotTracks = hot;
                if (_section == "RANDOM")
                {
                    RebuildCurrentSectionInPlace();
                }
            });
        }
        catch (OperationCanceledException)
        {
            // Expected
        }
        catch (Exception ex)
        {
            AppLogger.Warn("HomeView.RefreshOnlineHotTracksOnlyAsync", ex.Message);
        }
    }

    private async Task<List<PluginTrackDto>?> FetchOnlineHotSafeAsync(bool forceRefresh, CancellationToken ct)
    {
        if (_backend is null || ct.IsCancellationRequested) return null;
        try
        {
            var items = await _backend.RequestPluginHotTracksAsync(
                force: forceRefresh,
                limit: 20,
                timeoutMs: 8000,
                cancellationToken: ct);
            if (ct.IsCancellationRequested) return null;
            return items
                .Where(pt => pt is not null && !string.IsNullOrWhiteSpace(pt.Title))
                .ToList();
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception ex)
        {
            // Never let a single plugin failure or timeout break Home
            AppLogger.Warn("HomeView.FetchOnlineHotSafeAsync", ex.Message);
            return null;
        }
    }

    private bool IsRequestCurrent(int reqId, CancellationToken ct) =>
        !_isClosed && !ct.IsCancellationRequested && reqId == Volatile.Read(ref _homeLoadRequestId);

    private void RunOnUi(Action action)
    {
        if (_isClosed) return;
        if (DispatcherQueue is null) return;
        if (DispatcherQueue.HasThreadAccess)
        {
            action();
        }
        else
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!_isClosed) action();
            });
        }
    }

    private void EnsureValidSection(HomeData data)
    {
        var visible = SectionOrder.Where(key => !data.Hidden.Contains(key)).ToList();
        if (visible.Count == 0) visible = SectionOrder.ToList();
        if (!visible.Contains(_section)) _section = visible[0];
    }

    private static string BuildHomeSignature(HomeData data)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(data.Connected).Append('|').Append(data.Songs).Append('|')
            .Append(data.Albums).Append('|').Append(data.Playlists).Append('|')
            .Append(string.Join(",", data.Hidden)).Append('|')
            .Append(data.AlbumTrackCounts.Count).Append('|')
            .Append(data.AlbumTrackCounts.Values.Sum());
        foreach (var section in SectionOrder)
        {
            sb.Append('#').Append(section).Append(':');
            if (data.Sections.TryGetValue(section, out var list))
            {
                sb.Append(list.Count).Append(':');
                foreach (var t in list.Take(60))
                {
                    sb.Append(t.Key).Append(',');
                }
            }
        }
        return sb.ToString();
    }

    private string BuildSubtitle(HomeData data)
    {
        var prefix = string.IsNullOrWhiteSpace(_displayName) ? "" : _displayName + " · ";
        if (LocalizationService.IsChinese)
        {
            return $"{prefix}已连接 {data.Connected} 个服务器 · {data.Songs} 首歌曲 · {data.Albums} 张专辑 · {data.Playlists} 个歌单";
        }
        return $"{prefix}{data.Connected} servers · {data.Songs} songs · {data.Albums} albums · {data.Playlists} playlists";
    }

    private void EnsureTabsBuilt()
    {
        if (_data is null) return;
        var visible = SectionOrder.Where(key => !_data.Hidden.Contains(key)).ToList();
        if (visible.Count == 0) visible = SectionOrder.ToList();
        var sig = string.Join(",", visible) + "|" + LocalizationService.LanguageCode;
        if (_tabsSignature == sig && SectionBar.Children.Count == visible.Count)
        {
            UpdateTabStyles();
            return;
        }
        _tabsSignature = sig;
        SectionBar.Children.Clear();
        foreach (var key in visible)
        {
            var button = new Button
            {
                Content = LocalizationService.Get(_sectionLabels[key]),
                Tag = key,
                CornerRadius = new CornerRadius(8),
                FontSize = 12.5,
            };
            var selected = key == _section;
            button.Background = selected
                ? (Brush)Application.Current.Resources["SelectedBrush"]
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            FeatureTypography.Apply(button, selected);
            button.BorderThickness = new Thickness(0);
            var value = key;
            button.Click += (_, _) =>
            {
                if (_section == value || _isClosed) return;
                _section = value;
                UpdateTabStyles();
                SectionChanged?.Invoke(value);
                DispatcherQueue?.TryEnqueue(RebuildCurrentSectionInPlace);
            };
            SectionBar.Children.Add(button);
        }
    }

    private void UpdateTabStyles()
    {
        var selectedBg = (Brush)Application.Current.Resources["SelectedBrush"];
        var idleBg = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var child in SectionBar.Children)
        {
            if (child is not Button button || button.Tag is not string key) continue;
            var selected = key == _section;
            button.Background = selected ? selectedBg : idleBg;
            FeatureTypography.Apply(button, selected);
        }
    }

    private IReadOnlyList<TrackDto> CurrentTracks =>
        _data?.Sections.TryGetValue(_section, out var tracks) == true
            ? tracks
            : Array.Empty<TrackDto>();

    private static string CleanMeta(string? raw)
    {
        var s = raw?.Trim() ?? "";
        if (s.Length == 0
            || s.Equals("[Unknown Album]", StringComparison.OrdinalIgnoreCase)
            || s.Equals("[Unknown Artist]", StringComparison.OrdinalIgnoreCase)
            || s.Equals("Unknown Album", StringComparison.OrdinalIgnoreCase)
            || s.Equals("None", StringComparison.OrdinalIgnoreCase))
        {
            return "";
        }
        return s;
    }

    private static string NormalizeTrackSignature(string? title, string? artist)
    {
        var t = (title ?? "").Trim().ToLowerInvariant();
        if (t.Length == 0) return "";
        var a = (artist ?? "").Trim().ToLowerInvariant();
        return $"{t}|{a}";
    }

    private (List<CardSpec> BaseSpecs, List<CardSpec> OnlineSpecs) BuildCardSpecs()
    {
        var tracks = CurrentTracks;
        var groups = tracks
            .GroupBy(AlbumCardGrouper.GroupKey)
            .Take(160)
            .ToList();

        var baseSpecs = new List<CardSpec>(Math.Min(groups.Count, 120));
        var seenSignatures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenAlbumKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenCoverIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var songsSuffix = LocalizationService.Get(" songs");
        var albumCounts = _data?.AlbumTrackCounts;

        foreach (var group in groups)
        {
            if (baseSpecs.Count >= 120) break;
            var list = group.ToList();
            var first = list[0];
            var artist = AlbumCardGrouper.EffectiveArtist(first);
            var rawAlbum = AlbumCardGrouper.CleanMeta(first.Album);
            var displayAlbum = rawAlbum.Length > 0 ? rawAlbum : (first.Title?.Trim() ?? "");
            var albumDedupKey = rawAlbum.Length > 0
                ? AlbumCardGrouper.CountKey(rawAlbum, artist)
                : $"track|{displayAlbum.ToLowerInvariant()}|{artist.ToLowerInvariant()}";
            if (!seenAlbumKeys.Add(albumDedupKey)) continue;

            var coverTrack = list.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.CoverId)) ?? first;
            var coverId = CoverCache.IdentityFor(coverTrack);
            // Strictly deduplicate album cards with identical album artwork in RANDOM (and same-album duplicates everywhere).
            if (!string.IsNullOrWhiteSpace(coverTrack.CoverId) && coverId.StartsWith("cover:", StringComparison.Ordinal))
            {
                var coverDedupKey = _section == "RANDOM"
                    ? coverId
                    : $"{coverId}|{rawAlbum.ToLowerInvariant()}";
                if (!seenCoverIds.Add(coverDedupKey)) continue;
            }

            var displayCount = AlbumCardGrouper.ResolveDisplayTrackCount(rawAlbum, artist, list.Count, albumCounts);
            foreach (var t in list)
            {
                var sig = NormalizeTrackSignature(t.Title, t.Artist);
                if (sig.Length > 0) seenSignatures.Add(sig);
            }
            var keys = list.Select(t => t.Key).ToList();
            baseSpecs.Add(new CardSpec
            {
                CardId = $"local|{artist}|{rawAlbum}|{displayAlbum}",
                Title = displayAlbum,
                Subtitle = (string.IsNullOrWhiteSpace(artist) ? "" : artist + " · ") +
                           displayCount + songsSuffix,
                IsOnline = false,
                RawAlbum = rawAlbum,
                Artist = artist,
                TrackKeys = keys,
                CoverTrack = coverTrack,
                CoverIdentity = coverId,
            });
        }

        var onlineSpecs = new List<CardSpec>();
        if (_section == "RANDOM" && _onlineHotTracks.Count > 0)
        {
            var hotLabel = LocalizationService.Get("Online hot");
            foreach (var pt in _onlineHotTracks)
            {
                if (string.IsNullOrWhiteSpace(pt.Title)) continue;
                var sig = NormalizeTrackSignature(pt.Title, pt.Artist);
                if (sig.Length > 0 && !seenSignatures.Add(sig)) continue;

                var artistName = CleanMeta(pt.Artist);
                var sourceTag = string.IsNullOrWhiteSpace(pt.PluginName)
                    ? hotLabel
                    : $"{hotLabel} · {pt.PluginName}";
                var sub = string.IsNullOrEmpty(artistName) ? sourceTag : $"{artistName} · {sourceTag}";
                var cleanUrl = ArtworkLoader.NormalizeRemoteUrl(pt.ArtworkUrl) ?? "";
                onlineSpecs.Add(new CardSpec
                {
                    CardId = $"online|{pt.Key}",
                    Title = pt.Title,
                    Subtitle = sub,
                    IsOnline = true,
                    OnlineTrack = pt,
                    CoverIdentity = cleanUrl.Length > 0 ? "remote:" + cleanUrl : "",
                    RemoteCoverUrl = cleanUrl,
                });
            }
        }

        return (baseSpecs, onlineSpecs);
    }

    private static List<CardSpec> InterleaveSpecs(List<CardSpec> baseSpecs, List<CardSpec> onlineSpecs)
    {
        if (onlineSpecs.Count == 0) return baseSpecs;
        var merged = new List<CardSpec>(baseSpecs.Count + onlineSpecs.Count);
        var bi = 0;
        var oi = 0;
        while (bi < baseSpecs.Count || oi < onlineSpecs.Count)
        {
            for (var k = 0; k < 2 && bi < baseSpecs.Count; k++)
            {
                merged.Add(baseSpecs[bi++]);
            }
            if (oi < onlineSpecs.Count)
            {
                merged.Add(onlineSpecs[oi++]);
            }
        }
        return merged;
    }

    private void RebuildCurrentSectionInPlace()
    {
        if (_isClosed || _applyingCards) return;
        if (DispatcherQueue is null || !DispatcherQueue.HasThreadAccess)
        {
            RunOnUi(RebuildCurrentSectionInPlace);
            return;
        }

        _applyingCards = true;
        try
        {
            var (baseSpecs, onlineSpecs) = BuildCardSpecs();
            var desired = InterleaveSpecs(baseSpecs, onlineSpecs);
            ApplyCardsInPlace(desired);
            UpdateEmptyAndPlayState();
        }
        catch (Exception ex)
        {
            AppLogger.Error("HomeView.RebuildCurrentSectionInPlace", "Failed to update Home grid", ex);
        }
        finally
        {
            _applyingCards = false;
        }
    }

    /// <summary>
    /// Cold-start background merge: inserts newly arrived online hot cards at interleaved
    /// positions without modifying or reloading any existing local/server HomeCardItem.
    /// </summary>
    private void MergeOnlineCardsInPlace()
    {
        if (_isClosed || _applyingCards) return;
        if (DispatcherQueue is null || !DispatcherQueue.HasThreadAccess)
        {
            RunOnUi(MergeOnlineCardsInPlace);
            return;
        }

        // If grid already contains online cards or is empty, fall back to clean in-place diff.
        if (_cards.Count == 0 || _cards.Any(c => c.IsOnline))
        {
            RebuildCurrentSectionInPlace();
            return;
        }

        _applyingCards = true;
        try
        {
            var (_, onlineSpecs) = BuildCardSpecs();
            if (onlineSpecs.Count == 0) return;

            var insertIndex = 2;
            var inserted = 0;
            foreach (var spec in onlineSpecs)
            {
                var item = CreateCardItem(spec);
                var idx = Math.Min(insertIndex, _cards.Count);
                _cards.Insert(idx, item);
                if (idx < 24)
                {
                    TriggerItemCover(item);
                }
                insertIndex = idx + 3; // 2 existing local cards + 1 inserted online card
                inserted++;
            }
            if (inserted > 0)
            {
                UpdateEmptyAndPlayState();
                DispatcherQueue?.TryEnqueue(ResumeMissingCovers);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("HomeView.MergeOnlineCardsInPlace", "Failed to merge online hot cards", ex);
        }
        finally
        {
            _applyingCards = false;
        }
    }

    /// <summary>
    /// Updates the fixed _cards ObservableCollection in place:
    /// - Never calls _cards.Clear() when updating non-empty content;
    /// - Preserves existing decoded Cover when CoverIdentity is unchanged (zero flicker);
    /// - Only appends new items or trims trailing excess.
    /// </summary>
    private void ApplyCardsInPlace(IReadOnlyList<CardSpec> desired)
    {
        var common = Math.Min(_cards.Count, desired.Count);

        for (var i = 0; i < common; i++)
        {
            var card = _cards[i];
            var spec = desired[i];
            var coverChanged = !string.Equals(card.CoverIdentity, spec.CoverIdentity, StringComparison.Ordinal);

            card.CardId = spec.CardId;
            card.IsOnline = spec.IsOnline;
            card.RawAlbum = spec.RawAlbum;
            card.Artist = spec.Artist;
            card.TrackKeys = spec.TrackKeys;
            card.CoverTrack = spec.CoverTrack;
            card.OnlineTrack = spec.OnlineTrack;
            card.RemoteCoverUrl = spec.RemoteCoverUrl;
            card.Title = spec.Title;
            card.Subtitle = spec.Subtitle;

            if (coverChanged)
            {
                card.CoverIdentity = spec.CoverIdentity;
                card.CoverLoading = false;
                card.CoverFailedTicks = 0;
                if (!spec.IsOnline && spec.CoverTrack is not null && _covers?.TryGetCached(spec.CoverTrack, 224) is { } cached)
                {
                    card.Cover = cached;
                }
                else
                {
                    card.Cover = null;
                    if (i < 24)
                    {
                        TriggerItemCover(card);
                    }
                }
            }
            else if (card.Cover is null && i < 24 && !card.CoverLoading)
            {
                TriggerItemCover(card);
            }
        }

        for (var i = common; i < desired.Count; i++)
        {
            var item = CreateCardItem(desired[i]);
            _cards.Add(item);
            item.CardWidth = _gridCardWidth;
            if (item.Cover is null && i < 24)
            {
                TriggerItemCover(item);
            }
        }

        for (var i = _cards.Count - 1; i >= desired.Count; i--)
        {
            _cards.RemoveAt(i);
        }

        DispatcherQueue?.TryEnqueue(ResumeMissingCovers);
    }

    private HomeCardItem CreateCardItem(CardSpec spec)
    {
        ImageSource? initialCover = null;
        if (!spec.IsOnline && spec.CoverTrack is not null)
        {
            initialCover = _covers?.TryGetCached(spec.CoverTrack, 224);
        }

        return new HomeCardItem
        {
            CardId = spec.CardId,
            CardWidth = _gridCardWidth,
            IsOnline = spec.IsOnline,
            RawAlbum = spec.RawAlbum,
            Artist = spec.Artist,
            TrackKeys = spec.TrackKeys,
            CoverTrack = spec.CoverTrack,
            OnlineTrack = spec.OnlineTrack,
            CoverIdentity = spec.CoverIdentity,
            RemoteCoverUrl = spec.RemoteCoverUrl,
            Title = spec.Title,
            Subtitle = spec.Subtitle,
            Cover = initialCover,
        };
    }

    private void UpdateEmptyAndPlayState()
    {
        var totalVisible = _cards.Count;
        var hasPlayable = CurrentTracks.Count > 0 || (_section == "RANDOM" && _onlineHotTracks.Count > 0);
        if (_playAll is not null) _playAll.IsEnabled = hasPlayable;

        if (totalVisible == 0)
        {
            EmptyText.Text = LocalizationService.IsChinese
                ? "该栏目暂无歌曲。可在本地音乐中扫描文件夹，或连接音乐服务器。"
                : "No songs in this section yet. Scan a folder in Local music or connect a music server.";
            EmptyText.Visibility = Visibility.Visible;
        }
        else
        {
            EmptyText.Text = "";
            EmptyText.Visibility = Visibility.Collapsed;
        }
    }

    private const long CoverFailureCooldownMs = 15_000;

    private void TriggerItemCover(HomeCardItem card, bool bypassConcurrencyCap = true)
    {
        if (_isClosed || card.Cover is not null || card.CoverLoading) return;
        if (card.CoverFailedTicks > 0 && (Environment.TickCount64 - card.CoverFailedTicks) < CoverFailureCooldownMs) return;
        var expectedIdentity = card.CoverIdentity;
        if (string.IsNullOrEmpty(expectedIdentity)) return;

        if (!card.IsOnline && card.CoverTrack is not null && _covers is not null)
        {
            if (_covers.TryGetCached(card.CoverTrack, 224) is { } cached)
            {
                card.Cover = cached;
                return;
            }
        }

        if (!bypassConcurrencyCap && Volatile.Read(ref _inFlightCoverLoads) >= MaxConcurrentViewportCovers)
        {
            return;
        }

        var ct = EnsureCoverToken();
        if (ct.IsCancellationRequested) return;
        card.CoverLoading = true;
        Interlocked.Increment(ref _inFlightCoverLoads);
        _ = LoadItemCoverAsync(card, expectedIdentity, ct);
    }

    private async Task LoadItemCoverAsync(HomeCardItem card, string expectedIdentity, CancellationToken ct)
    {
        ImageSource? image = null;
        try
        {
            if (_isClosed || ct.IsCancellationRequested) return;

            if (card.IsOnline)
            {
                var url = card.RemoteCoverUrl;
                if (!string.IsNullOrEmpty(url))
                {
                    image = await ArtworkLoader.LoadRemoteAsync(url, 224, ct);
                }
            }
            else if (_covers is not null && card.CoverTrack is not null)
            {
                image = await _covers.GetAsync(card.CoverTrack, 224, ct);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on unload
        }
        catch (Exception ex)
        {
            AppLogger.Warn("HomeView.LoadItemCoverAsync", ex.Message);
        }
        finally
        {
            var remaining = Interlocked.Decrement(ref _inFlightCoverLoads);
            RunOnUi(() =>
            {
                if (_isClosed) return;
                if (string.Equals(card.CoverIdentity, expectedIdentity, StringComparison.Ordinal))
                {
                    card.CoverLoading = false;
                    if (image is not null && !ct.IsCancellationRequested)
                    {
                        card.CoverFailedTicks = 0;
                        card.Cover = image;
                    }
                    else if (image is null && !ct.IsCancellationRequested)
                    {
                        card.CoverFailedTicks = Environment.TickCount64;
                    }
                }
                else if (card.Cover is null && !card.CoverLoading)
                {
                    // Card was repurposed to a different album while this request was in flight; load its new cover.
                    TriggerItemCover(card, bypassConcurrencyCap: false);
                }
                if (remaining < MaxConcurrentViewportCovers / 2 && !ct.IsCancellationRequested)
                {
                    ResumeMissingCovers();
                }
            });
        }
    }

    private double _gridCardWidth = 156;
    private int _gridColumns;

    private void AlbumsGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width - AlbumsGrid.Padding.Left - AlbumsGrid.Padding.Right;
        if (width <= 0) return;
        var metrics = ResponsiveCardGrid.Compute(width, minCardWidth: 152, maxCardWidth: 216, horizontalGap: 14, textFooterHeight: 58);
        if (Math.Abs(metrics.CardWidth - _gridCardWidth) < 1.5 && metrics.Columns == _gridColumns)
        {
            if (AlbumsGrid.ItemsPanelRoot is ItemsWrapGrid existing && Math.Abs(existing.ItemWidth - metrics.SlotWidth) >= 1.5)
            {
                existing.ItemWidth = metrics.SlotWidth;
                existing.ItemHeight = metrics.SlotHeight;
            }
            return;
        }
        _gridCardWidth = metrics.CardWidth;
        _gridColumns = metrics.Columns;
        if (AlbumsGrid.ItemsPanelRoot is ItemsWrapGrid wrap)
        {
            wrap.ItemWidth = metrics.SlotWidth;
            wrap.ItemHeight = metrics.SlotHeight;
        }
        foreach (var card in _cards)
        {
            card.CardWidth = metrics.CardWidth;
        }
    }

    private void CardButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosed) return;
        if (sender is not FrameworkElement el || el.DataContext is not HomeCardItem card) return;
        try
        {
            if (card.IsOnline && card.OnlineTrack is not null)
            {
                _ = PlayOnlineHotTrackAsync(card.OnlineTrack);
            }
            else if (!string.IsNullOrEmpty(card.RawAlbum))
            {
                AlbumOpened?.Invoke(card.RawAlbum, card.Artist);
            }
            else if (card.TrackKeys.Count > 0)
            {
                _ = PlayListAsync(card.TrackKeys, 0);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("HomeView.CardButton_Click", "Failed to invoke Home card", ex);
        }
    }

    private async Task PlayOnlineHotTrackAsync(PluginTrackDto track)
    {
        if (_backend is null || _isClosed) return;
        try
        {
            var res = await _backend.PlayPluginTrackAsync(track, _onlineHotTracks);
            if (!res.Ok && !string.Equals(res.ErrorKind, "cancelled", StringComparison.Ordinal))
            {
                AppLogger.Warn("HomeView.PlayOnlineHotTrackAsync", res.Error);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("HomeView.PlayOnlineHotTrackAsync", "Failed to play online hot track", ex);
        }
    }

    private async Task PlaySectionAsync()
    {
        if (_isClosed) return;
        var keys = CurrentTracks.Select(t => t.Key).ToList();
        if (keys.Count > 0)
        {
            await PlayListAsync(keys, 0);
        }
        else if (_section == "RANDOM" && _onlineHotTracks.Count > 0)
        {
            await PlayOnlineHotTrackAsync(_onlineHotTracks[0]);
        }
    }

    private async Task PlayListAsync(IReadOnlyList<string> keys, int index)
    {
        if (_backend is null || _isClosed || keys.Count == 0) return;
        try
        {
            var clamped = Math.Clamp(index, 0, keys.Count - 1);
            await _backend.PlayListAsync(keys, clamped, keys[clamped]);
        }
        catch (Exception ex)
        {
            AppLogger.Error("HomeView.PlayListAsync", "Failed to play Home track list", ex);
        }
    }
}
