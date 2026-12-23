using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aurora.WinUI.Controls;
using Aurora.WinUI.Registry;
using Aurora.WinUI.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace Aurora.WinUI.Views;

/// <summary>
/// Global search with song/album/artist result modes, source filtering (all/local/server),
/// real cover thumbnails, and local search history.
/// </summary>
public sealed partial class SearchView : UserControl, ITrackRatingConsumer
{
    public void ApplyTrackRating(string trackKey, int rating)
    {
        if (string.IsNullOrWhiteSpace(trackKey)) return;
        var clamped = Math.Clamp(rating, 0, 5);
        foreach (var item in _results)
        {
            if (string.Equals(item.Key, trackKey, StringComparison.Ordinal)) item.UserRating = clamped;
        }
        foreach (var item in _filtered)
        {
            if (string.Equals(item.Key, trackKey, StringComparison.Ordinal)) item.UserRating = clamped;
        }
    }
    private BackendClient? _backend;
    private CoverCache? _covers;
    private readonly List<TrackDto> _results = new();
    private readonly HashSet<string> _seenTrackKeys = new(StringComparer.Ordinal);
    private List<TrackDto> _filtered = new();
    private string _lastQuery = "";
    private string _mode = "songs";
    private string _sourceMode = "all";
    private string _sortMode = "default";
    private int _connectedServers;
    private int _searchSeq;
    private int _renderToken;
    private int _toastSeq;
    private bool _isSearching;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _coverCts;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(360) };
    private readonly string _historyPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AuroraMusicWindows", "search-history.txt");

    public event Action<string, string>? AlbumOpened;
    public event Action<string>? ArtistOpened;
    public event Action<string>? TabChanged;

    public string CurrentTab => _mode;

    private readonly MenuFlyoutItem _sourceAllItem = new();
    private readonly MenuFlyoutItem _sourceLocalItem = new();
    private readonly MenuFlyoutItem _sourceServerItem = new();
    private MenuFlyout _sourceFlyout = null!;
    private readonly MenuFlyoutItem _sortDefaultItem = new();
    private readonly MenuFlyoutItem _sortQualityItem = new();
    private MenuFlyout _sortFlyout = null!;
    private List<PluginInfo> _searchablePlugins = new();
    private readonly Dictionary<string, string> _pluginNameById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PluginTrackDto> _pluginTrackMap = new(StringComparer.Ordinal);
    private List<PluginTrackDto> _pluginTracksOrdered = new();
    private readonly Dictionary<string, bool> _favoriteOverrides = new(StringComparer.Ordinal);
    private readonly HashSet<string> _downloadedTrackKeys = new(StringComparer.Ordinal);
    private const int RenderBatchSize = 80;
    private int _renderedItemCount;
    private List<(string Album, string Artist, List<TrackDto> Tracks)> _cachedAlbums = new();
    private List<(string Artist, List<TrackDto> Tracks)> _cachedArtists = new();
    private Button? _loadMoreButton;
    private readonly object _historyLock = new();

    public SearchView()
    {
        InitializeComponent();
        _sourceFlyout = ThemedDialogs.ApplyFlyoutTheme(new MenuFlyout());
        _sourceAllItem.Click += SourceAll_Click;
        _sourceLocalItem.Click += SourceLocal_Click;
        _sourceServerItem.Click += SourceServer_Click;
        RebuildSourceFlyout();
        SourceButton.Flyout = _sourceFlyout;

        _sortFlyout = ThemedDialogs.ApplyFlyoutTheme(new MenuFlyout());
        _sortDefaultItem.Click += (_, _) => SetSort("default");
        _sortQualityItem.Click += (_, _) => SetSort("quality");
        _sortFlyout.Items.Add(_sortDefaultItem);
        _sortFlyout.Items.Add(_sortQualityItem);
        SortButton.Flyout = _sortFlyout;
        _debounce.Tick += async (_, _) =>
        {
            _debounce.Stop();
            if (!IsLoaded) return;
            try
            {
                await SearchAsync();
            }
            catch (Exception ex)
            {
                AppLogger.Warn("SearchView.Debounce", ex.Message);
            }
        };
        ActualThemeChanged += (_, _) => ApplyControlSurfaces();
        Loaded += SearchView_Loaded;
        Unloaded += SearchView_Unloaded;
        ResultsScroll.ViewChanged += ResultsScroll_ViewChanged;
        SetMode("songs", notify: false);
    }

    private void SearchView_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyControlSurfaces();
        if (_coverCts is null || _coverCts.IsCancellationRequested)
        {
            _coverCts = new CancellationTokenSource();
        }
        // Only show history when there is no active search query/result so back navigation
        // from Album/Artist detail pages preserves the user's search results.
        if (string.IsNullOrWhiteSpace(QueryBox.Text) && _results.Count == 0)
        {
            ShowHistory();
        }
    }

    private void SearchView_Unloaded(object sender, RoutedEventArgs e)
    {
        _debounce.Stop();
        CancelPendingSearch();
        CancelPendingCovers();
    }

    private CancellationToken ResetSearchCancellation()
    {
        CancelPendingSearch();
        _searchCts = new CancellationTokenSource();
        return _searchCts.Token;
    }

    private void CancelPendingSearch()
    {
        try { _searchCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _searchCts?.Dispose(); } catch (ObjectDisposedException) { }
        _searchCts = null;
    }

    private CancellationToken ResetCoverCancellation()
    {
        CancelPendingCovers();
        _coverCts = new CancellationTokenSource();
        return _coverCts.Token;
    }

    private void CancelPendingCovers()
    {
        try { _coverCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _coverCts?.Dispose(); } catch (ObjectDisposedException) { }
        _coverCts = null;
    }

    private void SetSearchingUi(bool searching)
    {
        _isSearching = searching;
        var label = LocalizationService.Get("Searching...");
        SearchingText.Text = label;
        FooterSearchingText.Text = label;
        InlineSearchRing.IsActive = searching;
        SearchingStrip.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        var showFooter = searching && ResultsList.Children.Count > 0;
        FooterSearchRing.IsActive = showFooter;
        FooterSearchingStrip.Visibility = showFooter ? Visibility.Visible : Visibility.Collapsed;
        if (searching)
        {
            HintText.Visibility = Visibility.Collapsed;
        }
    }

    public void Configure(BackendClient backend)
    {
        _backend = backend;
        _covers = CoverCache.For(backend);
        RefreshLocalization();
        ApplyControlSurfaces();
        _ = RefreshPluginsAsync();
    }

    public async Task RefreshPluginsAsync()
    {
        if (_backend is null) return;
        try
        {
            var payload = await _backend.RequestPluginsStateAsync();
            var searchable = payload.Plugins
                .Where(p => p.Enabled && p.SupportsSearch)
                .OrderBy(p => p.Priority)
                .ToList();
            var allNames = payload.Plugins
                .Where(p => !string.IsNullOrWhiteSpace(p.Id) && !string.IsNullOrWhiteSpace(p.Name))
                .ToDictionary(p => p.Id, p => p.Name, StringComparer.Ordinal);
            DispatcherQueue.TryEnqueue(() =>
            {
                _searchablePlugins = searchable;
                _pluginNameById.Clear();
                foreach (var kv in allNames) _pluginNameById[kv.Key] = kv.Value;
                if (_sourceMode.StartsWith("plugin:", StringComparison.Ordinal))
                {
                    var id = _sourceMode["plugin:".Length..];
                    if (_searchablePlugins.All(p => p.Id != id))
                    {
                        _sourceMode = "all";
                    }
                }
                RebuildSourceFlyout();
                SourceButtonText.Text = SourceLabel(_sourceMode);
            });
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SearchView.RefreshPluginsAsync", ex.Message);
        }
    }

    private void RebuildSourceFlyout()
    {
        _sourceFlyout.Items.Clear();
        _sourceFlyout.Items.Add(_sourceAllItem);
        _sourceFlyout.Items.Add(_sourceLocalItem);
        _sourceFlyout.Items.Add(_sourceServerItem);
        if (_searchablePlugins.Count > 0)
        {
            _sourceFlyout.Items.Add(new MenuFlyoutSeparator());
            foreach (var plugin in _searchablePlugins)
            {
                var item = new MenuFlyoutItem { Text = plugin.Name };
                var mode = "plugin:" + plugin.Id;
                item.Click += (_, _) => SetSource(mode);
                _sourceFlyout.Items.Add(item);
            }
        }
    }

    public void UpdateState(BackendState state)
    {
        _connectedServers = state.Accounts.Count(a =>
            a.Enabled && string.Equals(a.Status, "CONNECTED", StringComparison.OrdinalIgnoreCase));
    }

    public void RefreshLocalization()
    {
        Header.Title = LocalizationService.Get("Search");
        Header.Subtitle = LocalizationService.Get("Search subtitle");
        QueryBox.PlaceholderText = LocalizationService.Get("Search placeholder");
        SearchButton.Content = LocalizationService.Get("Search action");
        _sourceAllItem.Text = LocalizationService.Get("All sources");
        _sourceLocalItem.Text = LocalizationService.Get("Local only");
        _sourceServerItem.Text = LocalizationService.Get("Server only");
        SourceButtonText.Text = SourceLabel(_sourceMode);
        _sortDefaultItem.Text = LocalizationService.Get("Default sort");
        _sortQualityItem.Text = LocalizationService.Get("Best quality first");
        SortButtonText.Text = SortLabel(_sortMode);
        SongsTab.Content = LocalizationService.Get("Songs");
        AlbumsTab.Content = LocalizationService.Get("Albums");
        ArtistsTab.Content = LocalizationService.Get("Artists");
        ClearHistoryButton.Content = LocalizationService.Get("Clear search history");
        SearchingText.Text = LocalizationService.Get("Searching...");
        FooterSearchingText.Text = LocalizationService.Get("Searching...");
        HeaderSongText.Text = LocalizationService.Get("Search col song");
        HeaderQualityText.Text = LocalizationService.Get("Search col quality");
        HeaderSourceText.Text = LocalizationService.Get("Search col source");
        HeaderFavoriteText.Text = LocalizationService.Get("Search col favorite");
        HeaderDurationText.Text = LocalizationService.Get("Search col duration");
        ToolTipService.SetToolTip(RecognizeButton, LocalizationService.Get("Song recognition (coming soon)"));

        if (string.IsNullOrWhiteSpace(QueryBox.Text))
        {
            ShowHistory();
        }
        else if (_results.Count > 0 || !string.IsNullOrEmpty(_lastQuery))
        {
            UpdateResultCount();
            RenderResults();
        }
        else
        {
            HintText.Text = LocalizationService.Get("Search hint");
        }
    }

    private void ApplyControlSurfaces()
    {
        var dark = ActualTheme == ElementTheme.Dark;
        var btnBg = dark
            ? new SolidColorBrush(Color.FromArgb(44, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(204, 255, 255, 255));
        var btnBorder = dark
            ? new SolidColorBrush(Color.FromArgb(56, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(44, 16, 37, 72));
        SearchButton.Background = btnBg;
        SearchButton.BorderBrush = btnBorder;
        SourceButton.Background = btnBg;
        SourceButton.BorderBrush = btnBorder;
        SortButton.Background = btnBg;
        SortButton.BorderBrush = btnBorder;

        ToastBanner.Background = dark
            ? new SolidColorBrush(Color.FromArgb(232, 30, 34, 42))
            : new SolidColorBrush(Color.FromArgb(238, 255, 255, 255));
        ToastBanner.BorderBrush = dark
            ? new SolidColorBrush(Color.FromArgb(64, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(46, 16, 37, 72));
        ToastText.Foreground = dark
            ? new SolidColorBrush(Color.FromArgb(245, 244, 247, 252))
            : new SolidColorBrush(Color.FromArgb(245, 24, 42, 58));
    }

    private string SourceLabel(string mode)
    {
        if (mode.StartsWith("plugin:", StringComparison.Ordinal))
        {
            var id = mode["plugin:".Length..];
            var found = _searchablePlugins.FirstOrDefault(p => p.Id == id);
            if (found is not null) return found.Name;
        }
        return mode switch
        {
            "local" => LocalizationService.Get("Local only"),
            "server" => LocalizationService.Get("Server only"),
            _ => LocalizationService.Get("All sources"),
        };
    }

    private void QueryBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _debounce.Stop();
        if (string.IsNullOrWhiteSpace(QueryBox.Text))
        {
            _searchSeq++;
            CancelPendingSearch();
            _lastQuery = "";
            _results.Clear();
            _seenTrackKeys.Clear();
            _filtered.Clear();
            SetSearchingUi(false);
            ShowHistory();
        }
        else
        {
            _debounce.Start();
        }
    }

    private double _pendingScroll = -1;

    public double CaptureScrollOffset() => ResultsScroll.VerticalOffset;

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
        ResultsScroll.ChangeView(null, offset, null, true);
    }

    public void FocusQuery() => QueryBox.Focus(FocusState.Programmatic);

    public void RefreshIfActive()
    {
        if (_backend is null) return;
        if (!string.IsNullOrWhiteSpace(_lastQuery) || !string.IsNullOrWhiteSpace(QueryBox.Text))
        {
            _ = SearchAsync();
        }
    }

    public void SetTabFromHistory(string mode)
    {
        if (string.IsNullOrWhiteSpace(mode) || mode == _mode) return;
        SetMode(mode, notify: false);
    }

    private async void QueryBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            e.Handled = true;
            _debounce.Stop();
            try { await SearchAsync(); }
            catch (Exception ex) { AppLogger.Error("SearchView.QueryBox_KeyDown", "Search failed", ex); }
        }
    }

    private async void Search_Click(object sender, RoutedEventArgs e)
    {
        _debounce.Stop();
        try { await SearchAsync(); }
        catch (Exception ex) { AppLogger.Error("SearchView.Search_Click", "Search failed", ex); }
    }

    private void Recognize_Click(object sender, RoutedEventArgs e)
    {
        ShowToast(LocalizationService.Get("Song recognition coming soon message"));
    }

    private async void ShowToast(string message)
    {
        var seq = ++_toastSeq;
        ToastText.Text = message;
        ToastBanner.Visibility = Visibility.Visible;
        try
        {
            await Task.Delay(2800);
            if (_toastSeq == seq)
            {
                ToastBanner.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SearchView.ShowToast", ex.Message);
        }
    }

    private async Task SearchAsync()
    {
        if (_backend is null) return;
        var query = QueryBox.Text.Trim();
        if (query.Length == 0)
        {
            _searchSeq++;
            CancelPendingSearch();
            _lastQuery = "";
            _results.Clear();
            _seenTrackKeys.Clear();
            _filtered.Clear();
            SetSearchingUi(false);
            ShowHistory();
            return;
        }

        var seq = ++_searchSeq;
        var searchCt = ResetSearchCancellation();
        _lastQuery = query;
        _results.Clear();
        _seenTrackKeys.Clear();
        _filtered.Clear();
        _pluginTrackMap.Clear();
        _pluginTracksOrdered.Clear();
        _favoriteOverrides.Clear();
        _downloadedTrackKeys.Clear();
        ResultsList.Children.Clear();
        SongsHeaderRow.Visibility = Visibility.Collapsed;
        ResultCount.Text = "";
        ClearHistoryButton.Visibility = Visibility.Collapsed;
        HintText.Visibility = Visibility.Collapsed;
        SetSearchingUi(true);
        RememberQuery(query);

        var isSinglePlugin = _sourceMode.StartsWith("plugin:", StringComparison.Ordinal);
        var scope = _sourceMode switch
        {
            "local" => "local",
            "server" => "server",
            _ => "search",
        };

        try
        {
            if (isSinglePlugin)
            {
                var pluginId = _sourceMode["plugin:".Length..];
                var plugin = _searchablePlugins.FirstOrDefault(p => p.Id == pluginId);
                var pluginName = plugin?.Name ?? pluginId;
                await SearchSinglePluginAndAppendAsync(pluginId, pluginName, query, seq, searchCt);
            }
            else if (_sourceMode == "all" && _searchablePlugins.Count > 0)
            {
                // Local + server first (fast), concurrently with independent per-plugin searches
                var baseTask = SearchBaseAndAppendAsync(scope, query, seq, searchCt);
                var pluginTasks = _searchablePlugins
                    .Select(p => SearchSinglePluginAndAppendAsync(p.Id, p.Name, query, seq, searchCt))
                    .ToList();

                var allTasks = new List<Task>(pluginTasks.Count + 1) { baseTask };
                allTasks.AddRange(pluginTasks);
                await Task.WhenAll(allTasks);
            }
            else
            {
                await SearchBaseAndAppendAsync(scope, query, seq, searchCt);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (seq != _searchSeq || searchCt.IsCancellationRequested) return;
            AppLogger.Warn("SearchView.SearchAsync", $"Search error: {ex.Message}");
            if (_results.Count == 0)
            {
                ResultsList.Children.Clear();
                ResultCount.Text = "";
                HintText.Text = LocalizationService.Get("Search failed: ") + ex.Message;
                HintText.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            if (seq == _searchSeq && !searchCt.IsCancellationRequested)
            {
                SetSearchingUi(false);
                UpdateResultCount();
                EnsureEmptyStateIfFinished();
            }
        }
    }

    private async Task SearchBaseAndAppendAsync(string scope, string query, int seq, CancellationToken ct)
    {
        if (_backend is null) return;
        try
        {
            var page = await _backend.RequestTracksAsync(scope, query, "", 0, 500, cancellationToken: ct);
            if (seq != _searchSeq || ct.IsCancellationRequested) return;
            if (page.Tracks.Count > 0)
            {
                AppendTracksIncremental(page.Tracks, seq);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled by newer search
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SearchView.SearchBase", $"Local/server search failed: {ex.Message}");
        }
    }

    private async Task SearchSinglePluginAndAppendAsync(
        string pluginId,
        string pluginName,
        string query,
        int seq,
        CancellationToken ct)
    {
        if (_backend is null) return;
        try
        {
            var resp = await _backend.SearchPluginsAsync(
                pluginId,
                query,
                page: 1,
                searchType: "music",
                timeoutMs: 13000,
                pluginTimeoutMs: 11000,
                cancellationToken: ct);
            if (seq != _searchSeq || ct.IsCancellationRequested) return;
            var pluginDtos = CollectPluginTracks(resp, out var failedNames);
            if (failedNames.Count > 0)
            {
                AppLogger.Warn("SearchView.PluginSearch", $"Plugin '{pluginName}' search degraded: {string.Join(", ", failedNames)}");
            }
            if (pluginDtos.Count > 0)
            {
                AppendTracksIncremental(pluginDtos, seq);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelled by newer search
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SearchView.PluginSearch", $"Plugin '{pluginName}' search failed/timed out: {ex.Message}");
        }
    }

    private void AppendTracksIncremental(IReadOnlyList<TrackDto> incoming, int seq)
    {
        if (seq != _searchSeq || incoming.Count == 0) return;

        var added = new List<TrackDto>(incoming.Count);
        foreach (var track in incoming)
        {
            if (_seenTrackKeys.Add(track.Key))
            {
                _results.Add(track);
                added.Add(track);
            }
        }
        if (added.Count == 0) return;

        var prevFilteredCount = _filtered.Count;
        ApplyFilter();
        HintText.Visibility = Visibility.Collapsed;
        UpdateResultCount();

        if (_mode == "songs")
        {
            if (_sortMode == "quality")
            {
                RenderResults();
            }
            else
            {
                SongsHeaderRow.Visibility = _filtered.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                var coverToken = _renderToken;
                if (_coverCts is null || _coverCts.IsCancellationRequested)
                {
                    _coverCts = new CancellationTokenSource();
                }
                var coverCt = _coverCts.Token;

                var targetLimit = Math.Max(RenderBatchSize, _renderedItemCount);
                if (prevFilteredCount < targetLimit)
                {
                    RemoveLoadMoreButton();
                    var end = Math.Min(_filtered.Count, targetLimit);
                    for (var i = Math.Max(prevFilteredCount, _renderedItemCount); i < end; i++)
                    {
                        ResultsList.Children.Add(BuildSearchSongRow(_filtered[i], i, coverToken, coverCt));
                    }
                    _renderedItemCount = Math.Max(_renderedItemCount, end);
                }
                UpdateLoadMoreButton(_filtered.Count);
            }
            if (_isSearching)
            {
                FooterSearchRing.IsActive = true;
                FooterSearchingStrip.Visibility = Visibility.Visible;
            }
        }
        else
        {
            RenderResults();
        }
    }

    private void EnsureEmptyStateIfFinished()
    {
        if (_isSearching) return;
        var isEmpty = _mode switch
        {
            "albums" => GroupAlbums().Count == 0,
            "artists" => GroupArtists().Count == 0,
            _ => _filtered.Count == 0,
        };
        if (isEmpty && !string.IsNullOrWhiteSpace(_lastQuery))
        {
            var key = _mode switch
            {
                "albums" => "No matching albums",
                "artists" => "No matching artists",
                _ => "No matching songs",
            };
            ShowNoResults(key);
        }
    }

    private List<TrackDto> CollectPluginTracks(PluginSearchResponse response, out List<string> failedNames)
    {
        failedNames = new List<string>();
        var list = new List<TrackDto>();
        foreach (var group in response.Results)
        {
            if (!string.IsNullOrWhiteSpace(group.Error))
            {
                failedNames.Add(string.IsNullOrWhiteSpace(group.PluginName) ? group.PluginId : group.PluginName);
                continue;
            }
            foreach (var item in group.Items)
            {
                _pluginTrackMap[item.Key] = item;
                _pluginTracksOrdered.Add(item);
                if (item.IsDownloaded)
                {
                    _downloadedTrackKeys.Add(item.Key);
                }
                list.Add(new TrackDto
                {
                    Id = item.Id,
                    Key = item.Key,
                    Title = item.Title,
                    Artist = item.Artist,
                    Album = item.Album,
                    DurationMs = item.DurationMs,
                    Source = "plugin:" + item.PluginId,
                    Format = InferPluginQualityBadge(item.Qualities),
                    IsFavorite = item.IsFavorite,
                });
            }
        }
        return list;
    }

    private static string InferPluginQualityBadge(IReadOnlyList<string> qualities)
    {
        if (qualities.Count == 0) return "";
        foreach (var q in qualities)
        {
            var low = q.Trim().ToLowerInvariant();
            if (low == "master" || low.Contains("atmos")) return "Master";
        }
        foreach (var q in qualities)
        {
            var low = q.Trim().ToLowerInvariant();
            if (low.Contains("hires") || low.Contains("hi-res") || low == "flac24bit") return "Hi-Res";
        }
        foreach (var q in qualities)
        {
            var low = q.Trim().ToLowerInvariant();
            if (low == "super" || low == "sq" || low == "flac" || low == "lossless") return "SQ";
        }
        foreach (var q in qualities)
        {
            var low = q.Trim().ToLowerInvariant();
            if (low == "high" || low == "hq" || low == "320k") return "HQ";
        }
        return "";
    }

    private int QualityRank(TrackDto track)
    {
        var best = FormatQualityRank(track.Format);
        if (_pluginTrackMap.TryGetValue(track.Key, out var pt) && pt.Qualities.Count > 0)
        {
            foreach (var q in pt.Qualities)
            {
                var r = FormatQualityRank(q);
                if (r > best) best = r;
            }
        }
        return best;
    }

    private static int FormatQualityRank(string? raw)
    {
        var s = (raw ?? "").Trim().ToLowerInvariant();
        if (s.Length == 0) return 0;
        if (s.Contains("master") || s.Contains("atmos") || s.Contains("dsd") || s == "dsf" || s == "dff") return 6;
        if (s.Contains("hires") || s.Contains("hi-res") || s.Contains("24bit") || s.Contains("24-bit") || s == "wav") return 5;
        if (s == "sq" || s == "super" || s.Contains("flac") || s == "alac" || s == "ape" || s.Contains("lossless")) return 4;
        if (s == "hq" || s == "high" || s.Contains("320")) return 3;
        if (s == "standard" || s.Contains("192") || s == "aac" || s == "m4a" || s == "mp3" || s == "ogg" || s == "opus") return 2;
        if (s == "low" || s.Contains("128")) return 1;
        return 1;
    }

    private static string SortLabel(string mode) => mode == "quality"
        ? LocalizationService.Get("Best quality first")
        : LocalizationService.Get("Default sort");

    private void SetSort(string mode)
    {
        if (_sortMode == mode) return;
        _sortMode = mode;
        SortButtonText.Text = SortLabel(mode);
        if (_results.Count > 0)
        {
            ApplyFilter();
            RenderResults();
        }
    }

    private void ApplyFilter()
    {
        var list = _sourceMode switch
        {
            "local" => _results.Where(t => string.IsNullOrWhiteSpace(t.Source)).ToList(),
            "server" => _results.Where(t => !string.IsNullOrWhiteSpace(t.Source) && !t.Source.StartsWith("plugin:", StringComparison.Ordinal)).ToList(),
            _ => _results.ToList(),
        };
        if (_sortMode == "quality")
        {
            list = list
                .Select((t, idx) => (Track: t, Rank: QualityRank(t), Index: idx))
                .OrderByDescending(x => x.Rank)
                .ThenBy(x => x.Index)
                .Select(x => x.Track)
                .ToList();
        }
        _filtered = list;
    }

    private void UpdateResultCount()
    {
        if (string.IsNullOrWhiteSpace(QueryBox.Text))
        {
            ResultCount.Text = "";
            return;
        }
        var count = _mode switch
        {
            "albums" => GroupAlbums().Count,
            "artists" => GroupArtists().Count,
            _ => _filtered.Count,
        };
        ResultCount.Text = LocalizationService.IsChinese
            ? $"{count} 个结果"
            : $"{count} results";
    }

    private void SourceAll_Click(object sender, RoutedEventArgs e) => SetSource("all");
    private void SourceLocal_Click(object sender, RoutedEventArgs e) => SetSource("local");
    private void SourceServer_Click(object sender, RoutedEventArgs e) => SetSource("server");

    private void SetSource(string mode)
    {
        var changed = _sourceMode != mode;
        _sourceMode = mode;
        SourceButtonText.Text = SourceLabel(mode);
        if (string.IsNullOrWhiteSpace(QueryBox.Text))
        {
            ShowHistory();
            return;
        }
        if (changed)
        {
            _debounce.Stop();
            CancelPendingSearch();
            _results.Clear();
            _seenTrackKeys.Clear();
            _filtered.Clear();
            ResultsList.Children.Clear();
            _ = SearchAsync();
        }
    }

    private void ResultsScroll_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_loadMoreButton is null) return;
        if (ResultsScroll.ScrollableHeight <= 0) return;
        if (ResultsScroll.VerticalOffset >= ResultsScroll.ScrollableHeight - 240)
        {
            AppendNextRenderBatch();
        }
    }

    private void RemoveLoadMoreButton()
    {
        if (_loadMoreButton is not null)
        {
            ResultsList.Children.Remove(_loadMoreButton);
            _loadMoreButton = null;
        }
    }

    private void UpdateLoadMoreButton(int totalCount)
    {
        RemoveLoadMoreButton();
        if (_renderedItemCount >= totalCount) return;
        var label = LocalizationService.IsChinese
            ? $"加载更多（已显示 {_renderedItemCount} / {totalCount}）"
            : $"Load more ({_renderedItemCount} / {totalCount})";
        var btn = new Button
        {
            Content = label,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 12),
            Padding = new Thickness(18, 6, 18, 6),
            CornerRadius = new CornerRadius(8),
            FontSize = 12.5,
        };
        btn.Click += (_, _) => AppendNextRenderBatch();
        _loadMoreButton = btn;
        ResultsList.Children.Add(btn);
    }

    private void AppendNextRenderBatch()
    {
        var token = _renderToken;
        if (_coverCts is null || _coverCts.IsCancellationRequested)
        {
            _coverCts = new CancellationTokenSource();
        }
        var ct = _coverCts.Token;
        RemoveLoadMoreButton();

        switch (_mode)
        {
            case "albums":
            {
                var unit = LocalizationService.Get(" songs");
                var end = Math.Min(_cachedAlbums.Count, _renderedItemCount + RenderBatchSize);
                for (var i = _renderedItemCount; i < end; i++)
                {
                    var (album, artist, tracks) = _cachedAlbums[i];
                    var coverTrack = tracks.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.CoverId)) ?? tracks[0];
                    ResultsList.Children.Add(BuildResultRow(
                        "\uE8F1", album, artist, tracks.Count + unit,
                        coverTrack, circular: false, token, ct,
                        () => AlbumOpened?.Invoke(album, artist)));
                }
                _renderedItemCount = end;
                UpdateLoadMoreButton(_cachedAlbums.Count);
                break;
            }
            case "artists":
            {
                var role = LocalizationService.Get("Artist");
                var unit = LocalizationService.Get(" songs");
                var end = Math.Min(_cachedArtists.Count, _renderedItemCount + RenderBatchSize);
                for (var i = _renderedItemCount; i < end; i++)
                {
                    var (artist, tracks) = _cachedArtists[i];
                    var coverTrack = tracks.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.CoverId)) ?? tracks[0];
                    ResultsList.Children.Add(BuildResultRow(
                        "\uE77B", artist, role, tracks.Count + unit,
                        coverTrack, circular: true, token, ct,
                        () => ArtistOpened?.Invoke(artist)));
                }
                _renderedItemCount = end;
                UpdateLoadMoreButton(_cachedArtists.Count);
                break;
            }
            default:
            {
                var end = Math.Min(_filtered.Count, _renderedItemCount + RenderBatchSize);
                for (var i = _renderedItemCount; i < end; i++)
                {
                    ResultsList.Children.Add(BuildSearchSongRow(_filtered[i], i, token, ct));
                }
                _renderedItemCount = end;
                UpdateLoadMoreButton(_filtered.Count);
                break;
            }
        }
    }

    private void RenderResults()
    {
        var token = ++_renderToken;
        var ct = ResetCoverCancellation();
        _renderedItemCount = 0;
        _loadMoreButton = null;
        ResultsList.Children.Clear();
        HintText.Visibility = Visibility.Collapsed;
        UpdateResultCount();

        switch (_mode)
        {
            case "albums":
                RenderAlbums(token, ct);
                break;
            case "artists":
                RenderArtists(token, ct);
                break;
            default:
                RenderSongs(token, ct);
                break;
        }
    }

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

    private void RenderSongs(int token, CancellationToken ct)
    {
        if (_filtered.Count == 0)
        {
            SongsHeaderRow.Visibility = Visibility.Collapsed;
            if (!_isSearching)
            {
                ShowNoResults("No matching songs");
            }
            return;
        }

        SongsHeaderRow.Visibility = Visibility.Visible;
        var end = Math.Min(_filtered.Count, RenderBatchSize);
        for (var i = 0; i < end; i++)
        {
            ResultsList.Children.Add(BuildSearchSongRow(_filtered[i], i, token, ct));
        }
        _renderedItemCount = end;
        UpdateLoadMoreButton(_filtered.Count);
    }

    private string ResolvePluginDisplayName(TrackDto track, PluginTrackDto? pluginTrack)
    {
        if (pluginTrack is not null && !string.IsNullOrWhiteSpace(pluginTrack.PluginName))
        {
            return pluginTrack.PluginName.Trim();
        }
        var pluginId = pluginTrack?.PluginId ?? "";
        if (string.IsNullOrWhiteSpace(pluginId) &&
            !string.IsNullOrWhiteSpace(track.Source) &&
            track.Source.StartsWith("plugin:", StringComparison.Ordinal))
        {
            pluginId = track.Source["plugin:".Length..];
        }
        if (!string.IsNullOrWhiteSpace(pluginId))
        {
            if (_pluginNameById.TryGetValue(pluginId, out var knownName) && !string.IsNullOrWhiteSpace(knownName))
            {
                return knownName;
            }
            var found = _searchablePlugins.FirstOrDefault(p => p.Id == pluginId);
            if (found is not null && !string.IsNullOrWhiteSpace(found.Name))
            {
                return found.Name;
            }
            return pluginId;
        }
        return LocalizationService.Get("Online music");
    }

    private FrameworkElement BuildSearchSongRow(TrackDto track, int index, int token, CancellationToken ct)
    {
        var hasPluginDto = _pluginTrackMap.TryGetValue(track.Key, out var pluginTrack);
        var isPlugin = hasPluginDto ||
            (!string.IsNullOrWhiteSpace(track.Source) && track.Source.StartsWith("plugin:", StringComparison.Ordinal));
        var isServer = !isPlugin && !string.IsNullOrWhiteSpace(track.Source);

        var rowHost = new Grid
        {
            Height = 52,
        };

        var rowBtn = new Button
        {
            Style = (Style)Application.Current.Resources["SoftRowButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
        };

        var grid = new Grid
        {
            ColumnSpacing = 8,
            Padding = new Thickness(10, 6, 10, 6),
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(108) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });

        var idxText = new TextBlock
        {
            Text = (index + 1).ToString(),
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["FaintBrush"],
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false,
        };
        Typography.SetNumeralAlignment(idxText, FontNumeralAlignment.Tabular);
        Grid.SetColumn(idxText, 0);

        // Song cell: 38x38 cover thumbnail + two-line title & artist/album
        var songCell = new Grid
        {
            ColumnSpacing = 10,
            IsHitTestVisible = false,
        };
        songCell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        songCell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var coverFrame = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(6),
            Background = (Brush)Application.Current.Resources["HoverBrush"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        var coverGrid = new Grid();
        var placeholder = new FontIcon
        {
            Glyph = "\uE8D6",
            FontSize = 15,
            Foreground = (Brush)Application.Current.Resources["FaintBrush"],
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var coverImg = new Image { Stretch = Stretch.UniformToFill };
        coverGrid.Children.Add(placeholder);
        coverGrid.Children.Add(coverImg);
        coverFrame.Child = coverGrid;
        Grid.SetColumn(coverFrame, 0);

        if (isPlugin && pluginTrack is not null)
        {
            AttachRemoteThumbnail(coverImg, placeholder, pluginTrack.ArtworkUrl, token, ct);
        }
        else if (_covers is not null)
        {
            if (_covers.TryGetCached(track, 96) is { } cached)
            {
                coverImg.Source = cached;
                placeholder.Visibility = Visibility.Collapsed;
            }
            else
            {
                _ = LoadThumbCoverAsync(coverImg, placeholder, track, token, ct);
            }
        }

        var titleText = string.IsNullOrWhiteSpace(track.Title)
            ? LocalizationService.Get("Unknown track")
            : track.Title;
        var artist = CleanMeta(track.Artist);
        var album = CleanMeta(track.Album);
        var sub = string.IsNullOrEmpty(album)
            ? artist
            : (string.IsNullOrEmpty(artist) ? album : $"{artist} · {album}");

        var isDownloaded = isPlugin && (_downloadedTrackKeys.Contains(track.Key) || (pluginTrack?.IsDownloaded == true));
        var textStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 2,
        };
        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleRow.Children.Add(new TextBlock
        {
            Text = titleText,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (isDownloaded)
        {
            var isDark = ActualTheme == ElementTheme.Dark;
            var dlBadgeBg = new SolidColorBrush(isDark
                ? Color.FromArgb(0xFF, 0x1A, 0x35, 0x28)
                : Color.FromArgb(0xFF, 0xE6, 0xF6, 0xEC));
            var dlBadgeFg = new SolidColorBrush(isDark
                ? Color.FromArgb(0xFF, 0x6E, 0xE7, 0xB7)
                : Color.FromArgb(0xFF, 0x11, 0x7A, 0x46));
            titleRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1, 5, 1),
                Background = dlBadgeBg,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = LocalizationService.Get("Downloaded"),
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = dlBadgeFg,
                },
            });
        }
        textStack.Children.Add(titleRow);
        if (!string.IsNullOrWhiteSpace(sub))
        {
            textStack.Children.Add(new TextBlock
            {
                Text = sub,
                FontSize = 11.5,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            });
        }
        Grid.SetColumn(textStack, 1);

        songCell.Children.Add(coverFrame);
        songCell.Children.Add(textStack);
        Grid.SetColumn(songCell, 1);

        // Col 2: Unified real audio quality badge (Hi-Res gold accent + full spec tooltip)
        var badge = TrackFormatters.FormatQualityBadge(track, compact: true);
        if (badge.Text.Length > 0)
        {
            var qualityText = new TextBlock
            {
                Text = badge.Text,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            };
            var qualityBadge = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 2, 6, 2),
                MaxWidth = 104,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = qualityText,
            };
            TrackFormatters.ApplyQualityBadgeStyle(qualityBadge, qualityText, badge.Style, ThemedDialogs.IsAppDark);
            ThemedDialogs.SetToolTip(qualityBadge, badge.Tooltip);
            Grid.SetColumn(qualityBadge, 2);
            grid.Children.Add(qualityBadge);
        }

        // Col 3: Source pill (exact plugin name matching Online Library, or Local / Music server)
        var sourceLabel = isPlugin
            ? ResolvePluginDisplayName(track, pluginTrack)
            : (isServer ? LocalizationService.Get("Music server") : LocalizationService.Get("Source local"));
        var sourceBadge = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(7, 2, 7, 2),
            Background = (Brush)Application.Current.Resources["HoverBrush"],
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 100,
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = sourceLabel,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            },
        };
        Grid.SetColumn(sourceBadge, 3);

        // Col 4: Favorite heart button
        var isFav = _favoriteOverrides.TryGetValue(track.Key, out var favOverride) ? favOverride : track.IsFavorite;
        var favIcon = new FontIcon
        {
            Glyph = isFav ? "\uEB52" : "\uEB51",
            FontSize = 13.5,
            Foreground = (Brush)Application.Current.Resources[isFav ? "AccentBrush" : "MutedBrush"],
        };
        var favBtn = new Button
        {
            Width = 34,
            Height = 34,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Content = favIcon,
        };
        ToolTipService.SetToolTip(favBtn, LocalizationService.Get("Favorite / Unfavorite"));
        var favTrackKey = track.Key;
        favBtn.Click += async (_, _) =>
        {
            if (_backend is null) return;
            var prevFav = isFav;
            isFav = !isFav;
            _favoriteOverrides[favTrackKey] = isFav;
            favIcon.Glyph = isFav ? "\uEB52" : "\uEB51";
            favIcon.Foreground = (Brush)Application.Current.Resources[isFav ? "AccentBrush" : "MutedBrush"];
            try
            {
                var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(favIcon);
                visual.CenterPoint = new System.Numerics.Vector3(7f, 7f, 0f);
                var comp = visual.Compositor;
                var ease = comp.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0.22f, 1f), new System.Numerics.Vector2(0.36f, 1f));
                var anim = comp.CreateVector3KeyFrameAnimation();
                anim.InsertKeyFrame(0.00f, new System.Numerics.Vector3(1.0f, 1.0f, 1f));
                anim.InsertKeyFrame(0.45f, new System.Numerics.Vector3(1.25f, 1.25f, 1f), ease);
                anim.InsertKeyFrame(1.00f, new System.Numerics.Vector3(1.0f, 1.0f, 1f), ease);
                anim.Duration = TimeSpan.FromMilliseconds(180);
                visual.StartAnimation("Scale", anim);
            }
            catch (Exception ex) { AppLogger.Warn("SearchView.FavoritePop", ex.Message); }
            try
            {
                await _backend.ToggleFavoriteAsync(favTrackKey);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("SearchView.Favorite", ex.Message);
                isFav = prevFav;
                _favoriteOverrides[favTrackKey] = prevFav;
                favIcon.Glyph = prevFav ? "\uEB52" : "\uEB51";
                favIcon.Foreground = (Brush)Application.Current.Resources[prevFav ? "AccentBrush" : "MutedBrush"];
            }
        };
        Grid.SetColumn(favBtn, 4);

        // Col 5: Right-aligned tabular duration
        var durationText = new TextBlock
        {
            Text = FormatTime(track.DurationMs),
            FontSize = 11.5,
            TextAlignment = TextAlignment.Right,
            HorizontalAlignment = HorizontalAlignment.Right,
            Foreground = (Brush)Application.Current.Resources["FaintBrush"],
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        Typography.SetNumeralAlignment(durationText, FontNumeralAlignment.Tabular);
        Grid.SetColumn(durationText, 5);

        grid.Children.Add(idxText);
        grid.Children.Add(songCell);
        grid.Children.Add(sourceBadge);
        grid.Children.Add(favBtn);
        grid.Children.Add(durationText);

        // Col 6: Download icon button ONLY for downloadable online plugin results
        if (isPlugin && pluginTrack is not null)
        {
            var dlIcon = new FontIcon
            {
                Glyph = isDownloaded ? "\uE73E" : "\uE896",
                FontSize = 14,
                Foreground = isDownloaded
                    ? new SolidColorBrush(ActualTheme == ElementTheme.Dark
                        ? Color.FromArgb(0xFF, 0x6E, 0xE7, 0xB7)
                        : Color.FromArgb(0xFF, 0x11, 0x7A, 0x46))
                    : (Brush)Application.Current.Resources["MutedBrush"],
            };
            var dlBtn = new Button
            {
                Width = 34,
                Height = 34,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Content = dlIcon,
            };
            ToolTipService.SetToolTip(dlBtn, LocalizationService.Get(isDownloaded ? "Downloaded" : "Download"));
            var captured = pluginTrack;
            dlBtn.Click += async (_, _) => await DownloadPluginTrackAsync(captured, dlBtn);
            Grid.SetColumn(dlBtn, 6);
            grid.Children.Add(dlBtn);
        }

        var trackKey = track.Key;
        var rowIndex = index;
        rowBtn.Click += async (_, _) =>
        {
            try { await PlayAsync(rowIndex, trackKey); }
            catch (Exception ex) { AppLogger.Warn("SearchView.Play", ex.Message); }
        };

        if (!isPlugin && _backend is not null)
        {
            rowBtn.ContextFlyout = TrackActions.Build(_backend, track, XamlRoot);
        }
        else if (isPlugin && pluginTrack is not null)
        {
            var flyout = ThemedDialogs.ApplyFlyoutTheme(new MenuFlyout());
            var playItem = new MenuFlyoutItem { Text = LocalizationService.Get("Play") };
            playItem.Click += async (_, _) =>
            {
                try { await PlayAsync(rowIndex, trackKey); }
                catch (Exception ex) { AppLogger.Warn("SearchView.Play", ex.Message); }
            };
            var dlItem = new MenuFlyoutItem { Text = LocalizationService.Get("Download") };
            dlItem.Click += async (_, _) => await DownloadPluginTrackAsync(pluginTrack, null);
            flyout.Items.Add(playItem);
            flyout.Items.Add(dlItem);
            rowBtn.ContextFlyout = flyout;
        }

        rowHost.Children.Add(rowBtn);
        rowHost.Children.Add(grid);
        return rowHost;
    }

    private void AttachRemoteThumbnail(Image image, FontIcon placeholder, string? url, int token, CancellationToken ct)
    {
        var clean = ArtworkLoader.NormalizeRemoteUrl(url);
        if (clean is null || ct.IsCancellationRequested) return;
        _ = LoadRemoteThumbAsync(image, placeholder, clean, token, ct);
    }

    private async Task LoadRemoteThumbAsync(Image image, FontIcon placeholder, string url, int token, CancellationToken ct)
    {
        try
        {
            if (ct.IsCancellationRequested || token != _renderToken) return;
            var bmp = await ArtworkLoader.LoadRemoteAsync(url, 80, ct);
            if (!ct.IsCancellationRequested && token == _renderToken && bmp is not null)
            {
                image.Source = bmp;
                placeholder.Visibility = Visibility.Collapsed;
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on new search/unload
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SearchView.LoadRemoteThumbAsync", ex.Message);
        }
    }

    private async Task DownloadPluginTrackAsync(PluginTrackDto track, Button? trigger)
    {
        if (_backend is null) return;
        if (trigger is not null) trigger.IsEnabled = false;
        ShowToast(string.Format(LocalizationService.Get("Downloading track"), track.Title));
        try
        {
            var res = await _backend.DownloadPluginTrackAsync(track);
            if (res.Ok)
            {
                _downloadedTrackKeys.Add(track.Key);
                if (trigger is not null)
                {
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (trigger.Content is FontIcon icon)
                        {
                            icon.Glyph = "\uE73E";
                            icon.Foreground = new SolidColorBrush(ActualTheme == ElementTheme.Dark
                                ? Color.FromArgb(0xFF, 0x6E, 0xE7, 0xB7)
                                : Color.FromArgb(0xFF, 0x11, 0x7A, 0x46));
                        }
                        ThemedDialogs.SetToolTip(trigger, LocalizationService.Get("Downloaded"));
                    });
                }
                else
                {
                    RenderResults();
                }
                var msg = res.LyricsSaved
                    ? LocalizationService.Get("Downloaded with lyrics")
                    : LocalizationService.Get("Download succeeded");
                ShowToast(msg);
            }
            else
            {
                var err = string.IsNullOrWhiteSpace(res.Error)
                    ? LocalizationService.Get("Download failed")
                    : $"{LocalizationService.Get("Download failed: ")}{res.Error}";
                ShowToast(err);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("SearchView.DownloadPluginTrackAsync", "Plugin track download failed", ex);
            ShowToast(LocalizationService.Get("Download failed: ") + ex.Message);
        }
        finally
        {
            if (trigger is not null)
            {
                DispatcherQueue.TryEnqueue(() => trigger.IsEnabled = true);
            }
        }
    }

    private List<(string Album, string Artist, List<TrackDto> Tracks)> GroupAlbums()
    {
        return _filtered
            .Select(t => (Track: t, Album: CleanMeta(t.Album), Artist: CleanMeta(t.AlbumArtist).Length > 0 ? CleanMeta(t.AlbumArtist) : CleanMeta(t.Artist)))
            .Where(x => x.Album.Length > 0)
            .GroupBy(x => (Album: x.Album, Artist: x.Artist), new AlbumGroupComparer())
            .OrderBy(g => g.Key.Album, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => (g.Key.Album, g.Key.Artist, g.Select(x => x.Track).ToList()))
            .ToList();
    }

    private sealed class AlbumGroupComparer : IEqualityComparer<(string Album, string Artist)>
    {
        public bool Equals((string Album, string Artist) x, (string Album, string Artist) y) =>
            string.Equals(x.Album, y.Album, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.Artist, y.Artist, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string Album, string Artist) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Album),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Artist));
    }

    private List<(string Artist, List<TrackDto> Tracks)> GroupArtists()
    {
        return _filtered
            .Select(t => (Track: t, Artist: CleanMeta(t.Artist)))
            .Where(x => x.Artist.Length > 0)
            .GroupBy(x => x.Artist, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => (g.First().Artist, g.Select(x => x.Track).ToList()))
            .ToList();
    }

    private void RenderAlbums(int token, CancellationToken ct)
    {
        SongsHeaderRow.Visibility = Visibility.Collapsed;
        _cachedAlbums = GroupAlbums();
        if (_cachedAlbums.Count == 0)
        {
            if (!_isSearching)
            {
                ShowNoResults("No matching albums");
            }
            return;
        }
        var unit = LocalizationService.Get(" songs");
        var end = Math.Min(_cachedAlbums.Count, RenderBatchSize);
        for (var i = 0; i < end; i++)
        {
            var (album, artist, tracks) = _cachedAlbums[i];
            var coverTrack = tracks.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.CoverId)) ?? tracks[0];
            ResultsList.Children.Add(BuildResultRow(
                "\uE8F1", album, artist, tracks.Count + unit,
                coverTrack, circular: false, token, ct,
                () => AlbumOpened?.Invoke(album, artist)));
        }
        _renderedItemCount = end;
        UpdateLoadMoreButton(_cachedAlbums.Count);
    }

    private void RenderArtists(int token, CancellationToken ct)
    {
        SongsHeaderRow.Visibility = Visibility.Collapsed;
        _cachedArtists = GroupArtists();
        if (_cachedArtists.Count == 0)
        {
            if (!_isSearching)
            {
                ShowNoResults("No matching artists");
            }
            return;
        }
        var role = LocalizationService.Get("Artist");
        var unit = LocalizationService.Get(" songs");
        var end = Math.Min(_cachedArtists.Count, RenderBatchSize);
        for (var i = 0; i < end; i++)
        {
            var (artist, tracks) = _cachedArtists[i];
            var coverTrack = tracks.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.CoverId)) ?? tracks[0];
            ResultsList.Children.Add(BuildResultRow(
                "\uE77B", artist, role, tracks.Count + unit,
                coverTrack, circular: true, token, ct,
                () => ArtistOpened?.Invoke(artist)));
        }
        _renderedItemCount = end;
        UpdateLoadMoreButton(_cachedArtists.Count);
    }

    private void ShowNoResults(string defaultKey)
    {
        if (_sourceMode == "server" && _connectedServers == 0)
        {
            ShowEmpty(LocalizationService.Get("No server connected for search"));
        }
        else
        {
            ShowEmpty(LocalizationService.Get(defaultKey));
        }
    }

    private Button BuildResultRow(
        string glyph,
        string title,
        string subtitle,
        string count,
        TrackDto coverTrack,
        bool circular,
        int token,
        CancellationToken ct,
        Action action)
    {
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 7, 10, 7),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var coverFrame = new Border
        {
            Width = 40,
            Height = 40,
            CornerRadius = new CornerRadius(circular ? 20 : 6),
            Background = (Brush)Application.Current.Resources["CardBackgroundBrush"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        var coverGrid = new Grid();
        var placeholder = new FontIcon
        {
            Glyph = glyph,
            FontSize = 17,
            Foreground = (Brush)Application.Current.Resources["AccentBrush"],
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var image = new Image
        {
            Stretch = Stretch.UniformToFill,
        };
        coverGrid.Children.Add(placeholder);
        coverGrid.Children.Add(image);
        coverFrame.Child = coverGrid;

        if (_covers is not null)
        {
            if (_covers.TryGetCached(coverTrack, 96) is { } cached)
            {
                image.Source = cached;
                placeholder.Visibility = Visibility.Collapsed;
            }
            else
            {
                _ = LoadThumbCoverAsync(image, placeholder, coverTrack, token, ct);
            }
        }

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        text.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            text.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 11.5,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            });
        }
        var countText = new TextBlock
        {
            Text = count,
            FontSize = 11.5,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(coverFrame, 0);
        Grid.SetColumn(text, 1);
        Grid.SetColumn(countText, 2);
        grid.Children.Add(coverFrame);
        grid.Children.Add(text);
        grid.Children.Add(countText);
        button.Content = grid;
        button.Click += (_, _) => action();
        return button;
    }

    private async Task LoadThumbCoverAsync(Image image, FontIcon placeholder, TrackDto track, int token, CancellationToken ct)
    {
        try
        {
            if (_covers is null || ct.IsCancellationRequested || token != _renderToken) return;
            var bmp = await _covers.GetAsync(track, 96, ct);
            if (!ct.IsCancellationRequested && token == _renderToken && bmp is not null)
            {
                image.Source = bmp;
                placeholder.Visibility = Visibility.Collapsed;
            }
        }
        catch (OperationCanceledException)
        {
            // Cover load cancelled by newer render
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SearchView.LoadThumbCoverAsync", ex.Message);
        }
    }

    private void ShowHistory()
    {
        SongsHeaderRow.Visibility = Visibility.Collapsed;
        ResultsList.Children.Clear();
        ResultCount.Text = "";
        var history = ReadHistory();
        ClearHistoryButton.Visibility = history.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        HintText.Visibility = Visibility.Collapsed;
        if (history.Count == 0)
        {
            ShowEmpty(LocalizationService.Get("Search hint"));
            return;
        }
        ResultsList.Children.Add(new TextBlock
        {
            Text = LocalizationService.Get("Search history"),
            Style = (Style)Application.Current.Resources["SettingsRowTitleStyle"],
            Margin = new Thickness(0, 4, 0, 6),
        });
        foreach (var query in history)
        {
            var rowGrid = new Grid { ColumnSpacing = 8 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var row = new Button
            {
                Content = query,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(10, 8, 10, 8),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
            };
            row.Click += async (_, _) =>
            {
                await ThemedDialogs.RunSafeAsync(async () =>
                {
                    _debounce.Stop();
                    QueryBox.Text = query;
                    await SearchAsync();
                }, "SearchView.HistoryClick");
            };
            rowGrid.Children.Add(row);
            var remove = new Button
            {
                Content = new FontIcon { Glyph = "\uE74D", FontSize = 12 },
                Padding = new Thickness(8),
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
            };
            remove.Click += (_, _) =>
            {
                RemoveHistory(query);
                ShowHistory();
            };
            Grid.SetColumn(remove, 1);
            rowGrid.Children.Add(remove);
            ResultsList.Children.Add(rowGrid);
        }
    }

    private void ShowEmpty(string message)
    {
        SongsHeaderRow.Visibility = Visibility.Collapsed;
        ResultsList.Children.Clear();
        HintText.Text = message;
        HintText.Visibility = Visibility.Visible;
    }

    private void WriteHistoryAtomic(IEnumerable<string> lines)
    {
        string? tempPath = null;
        try
        {
            lock (_historyLock)
            {
                var dir = Path.GetDirectoryName(_historyPath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                tempPath = _historyPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllLines(tempPath, lines);
                File.Move(tempPath, _historyPath, overwrite: true);
                tempPath = null;
            }
        }
        finally
        {
            if (tempPath is not null)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); }
                catch (Exception cleanupEx) { AppLogger.Diag("SearchView.WriteHistoryAtomic.Cleanup", cleanupEx.Message); }
            }
        }
    }

    private void RemoveHistory(string query)
    {
        try
        {
            var remaining = ReadHistory().Where(item => item != query).ToList();
            WriteHistoryAtomic(remaining);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SearchView.RemoveHistory", ex.Message);
        }
    }

    private List<string> ReadHistory()
    {
        try
        {
            if (!File.Exists(_historyPath)) return new List<string>();
            return File.ReadAllLines(_historyPath)
                .Where(line => !string.IsNullOrWhiteSpace(line))
                .Take(8)
                .ToList();
        }
        catch (Exception ex)
        {
            AppLogger.Diag("SearchView.ReadHistory", ex.Message);
            return new List<string>();
        }
    }

    private void RememberQuery(string query)
    {
        try
        {
            var history = ReadHistory().Where(item => !string.Equals(item, query, StringComparison.OrdinalIgnoreCase)).ToList();
            history.Insert(0, query);
            WriteHistoryAtomic(history.Take(8));
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SearchView.RememberQuery", ex.Message);
        }
    }

    private void ClearHistory_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (File.Exists(_historyPath)) File.Delete(_historyPath);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SearchView.ClearHistory", ex.Message);
        }
        ShowHistory();
    }

    private void SongsTab_Click(object sender, RoutedEventArgs e) => SetMode("songs", notify: true);
    private void AlbumsTab_Click(object sender, RoutedEventArgs e) => SetMode("albums", notify: true);
    private void ArtistsTab_Click(object sender, RoutedEventArgs e) => SetMode("artists", notify: true);

    private void SetMode(string mode, bool notify)
    {
        var changed = _mode != mode;
        _mode = mode;
        StyleTab(SongsTab, mode == "songs");
        StyleTab(AlbumsTab, mode == "albums");
        StyleTab(ArtistsTab, mode == "artists");
        if (!string.IsNullOrWhiteSpace(QueryBox.Text))
        {
            ClearHistoryButton.Visibility = Visibility.Collapsed;
            RenderResults();
        }
        if (notify && changed)
        {
            TabChanged?.Invoke(mode);
        }
    }

    private void StyleTab(Button button, bool active)
    {
        button.Background = active
            ? (Brush)Application.Current.Resources["SelectedBrush"]
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        FeatureTypography.Apply(button, active);
    }

    private async Task PlayAsync(int index, string? trackKey = null)
    {
        if (_backend is null || _filtered.Count == 0) return;
        var keys = _filtered.Select(t => t.Key).ToList();
        var clamped = Math.Clamp(index, 0, keys.Count - 1);
        var resolvedKey = !string.IsNullOrWhiteSpace(trackKey) ? trackKey : keys[clamped];
        if (_pluginTrackMap.TryGetValue(resolvedKey, out var pluginTrack))
        {
            var res = await _backend.PlayPluginTrackAsync(pluginTrack, _pluginTracksOrdered);
            if (!res.Ok)
            {
                if (string.Equals(res.ErrorKind, "cancelled", StringComparison.Ordinal)) return;
                AppLogger.Warn(
                    "SearchView.PlayAsync",
                    $"Resolve failed for '{pluginTrack.Title}' (plugin={pluginTrack.PluginName}, kind={res.ErrorKind}): {res.Error}");
                var msg = res.ErrorKind switch
                {
                    "timeout" => LocalizationService.Get("Plugin request timed out"),
                    "network" => LocalizationService.Get("Plugin network error"),
                    "no_url" => LocalizationService.Get("Plugin no playable url"),
                    _ => string.IsNullOrWhiteSpace(res.Error)
                        ? LocalizationService.Get("Plugin no playable url")
                        : $"{LocalizationService.Get("Plugin playback failed")}: {res.Error}",
                };
                ShowToast(msg);
            }
            return;
        }
        var resolvedIndex = keys.IndexOf(resolvedKey);
        if (resolvedIndex < 0) resolvedIndex = clamped;
        await _backend.PlayListAsync(keys, resolvedIndex, resolvedKey);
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
