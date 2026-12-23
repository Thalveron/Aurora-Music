using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aurora.WinUI.Controls;
using Aurora.WinUI.Registry;
using Aurora.WinUI.Services;
using Microsoft.UI;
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
/// Online music library powered by user-installed third-party plugins (MusicFree / LX Music).
/// Adapts layout to plugin capabilities: chart cover grid when top lists exist, soft centered
/// empty state when absent or LX resolver-only, and clean list view for all searches.
/// </summary>
public sealed partial class OnlineLibraryView : UserControl
{
    private BackendClient? _backend;
    private List<PluginInfo> _enabledPlugins = new();
    private string _selectedPluginId = "";
    private readonly List<PluginTrackDto> _searchTracks = new();
    private readonly List<PluginTrackDto> _chartTracks = new();
    private readonly Dictionary<string, IReadOnlyList<PluginTopListDto>> _topListsCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<PluginTrackDto>> _chartTracksCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Button> _tabButtons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Button> _chartButtons = new(StringComparer.Ordinal);
    private readonly HashSet<string> _downloadedTrackKeys = new(StringComparer.Ordinal);

    private string _currentQuery = "";
    private int _currentPage = 1;
    private bool _isEnd = true;
    private const int SearchRenderBatchSize = 60;
    private int _renderedSearchTrackCount;
    private string _selectedChartId = "";
    private int _searchSeq;
    private int _chartSeq;
    private int _toastSeq;
    private int _coverRenderToken;
    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _chartCts;
    private CancellationTokenSource? _coverCts;

    public event Action? OpenPluginSettingsRequested;
    public event Action? OpenSearchRequested;

    public OnlineLibraryView()
    {
        InitializeComponent();
        ResultsScroll.ViewChanged += ResultsScroll_ViewChanged;
        ActualThemeChanged += (_, _) => ApplyControlSurfaces();
        Loaded += (_, _) => ApplyControlSurfaces();
        Unloaded += (_, _) =>
        {
            CancelSearch();
            CancelChartLoad();
            CancelCoverLoads();
        };
    }

    public void Configure(BackendClient backend)
    {
        _backend = backend;
        RefreshLocalization();
        ApplyControlSurfaces();
        _ = RefreshPluginsAsync();
    }

    public double CaptureScrollOffset()
    {
        if (ResultsScroll.Visibility == Visibility.Visible) return ResultsScroll.VerticalOffset;
        return FindScrollViewer(ChartsGrid)?.VerticalOffset ?? 0;
    }

    public void RestoreScrollOffset(double offset)
    {
        if (offset <= 0) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (ResultsScroll.Visibility == Visibility.Visible)
            {
                ResultsScroll.ChangeView(null, offset, null, true);
            }
            else
            {
                FindScrollViewer(ChartsGrid)?.ChangeView(null, offset, null, true);
            }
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

    private void CancelSearch()
    {
        try { _searchCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _searchCts?.Dispose(); } catch (ObjectDisposedException) { }
        _searchCts = null;
    }

    private CancellationToken ResetSearchCts()
    {
        CancelSearch();
        _searchCts = new CancellationTokenSource();
        return _searchCts.Token;
    }

    private void CancelChartLoad()
    {
        try { _chartCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _chartCts?.Dispose(); } catch (ObjectDisposedException) { }
        _chartCts = null;
    }

    private CancellationToken ResetChartCts()
    {
        CancelChartLoad();
        _chartCts = new CancellationTokenSource();
        return _chartCts.Token;
    }

    public void RefreshLocalization()
    {
        Header.Title = LocalizationService.Get("Online library");
        Header.Subtitle = LocalizationService.Get("Online library subtitle");
        ManagePluginsButton.Content = LocalizationService.Get("Plugin management");
        EmptyTitleText.Text = LocalizationService.Get("Online library empty title");
        EmptyBodyText.Text = LocalizationService.Get("Online library empty hint");
        EmptyGoToPluginsButton.Content = LocalizationService.Get("Go to plugin management");
        QuickSearchBox.PlaceholderText = LocalizationService.Get("Plugin quick search placeholder");
        QuickSearchButton.Content = LocalizationService.Get("Search action");
        SearchingText.Text = LocalizationService.Get("Searching...");
        LoadMoreButton.Content = LocalizationService.Get("Load more");
        PluginErrorPillText.Text = LocalizationService.Get("Plugin status error");
        GoToSearchButton.Content = LocalizationService.Get("Go to music search");
        GoToPluginsSecondaryButton.Content = LocalizationService.Get("Plugin management");
        UpdateActivePluginMeta();
        UpdateSearchCount();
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

        ManagePluginsButton.Background = btnBg;
        ManagePluginsButton.BorderBrush = btnBorder;
        QuickSearchButton.Background = btnBg;
        QuickSearchButton.BorderBrush = btnBorder;
        LoadMoreButton.Background = btnBg;
        LoadMoreButton.BorderBrush = btnBorder;
        GoToSearchButton.Background = btnBg;
        GoToSearchButton.BorderBrush = btnBorder;
        GoToPluginsSecondaryButton.Background = btnBg;
        GoToPluginsSecondaryButton.BorderBrush = btnBorder;
        ChartScrollLeftButton.Background = btnBg;
        ChartScrollLeftButton.BorderBrush = btnBorder;
        ChartScrollRightButton.Background = btnBg;
        ChartScrollRightButton.BorderBrush = btnBorder;

        PluginErrorPill.Background = dark
            ? new SolidColorBrush(Color.FromArgb(46, 245, 158, 11))
            : new SolidColorBrush(Color.FromArgb(32, 217, 119, 6));
        PluginErrorPill.Foreground = dark
            ? new SolidColorBrush(Color.FromArgb(255, 251, 191, 36))
            : new SolidColorBrush(Color.FromArgb(255, 180, 83, 9));

        ToastBanner.Background = dark
            ? new SolidColorBrush(Color.FromArgb(232, 30, 34, 42))
            : new SolidColorBrush(Color.FromArgb(238, 255, 255, 255));
        ToastBanner.BorderBrush = dark
            ? new SolidColorBrush(Color.FromArgb(64, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(46, 16, 37, 72));
        ToastText.Foreground = dark
            ? new SolidColorBrush(Color.FromArgb(245, 244, 247, 252))
            : new SolidColorBrush(Color.FromArgb(245, 24, 42, 58));

        UpdateTabVisuals();
        UpdateChartTabVisuals();
    }

    public async Task RefreshPluginsAsync(bool forceReload = false)
    {
        if (_backend is null) return;
        try
        {
            var payload = await _backend.RequestPluginsStateAsync();
            // Hide pure audio-source resolver plugins (e.g. LX Music scripts that do not support search or charts);
            // they are managed exclusively in Settings -> Plugin Management.
            var enabled = payload.Plugins
                .Where(p => p.Enabled && p.SupportsSearch && !p.IsLxMusic)
                .OrderBy(p => p.Priority)
                .ToList();
            DispatcherQueue.TryEnqueue(() => ApplyPlugins(enabled, forceReload));
        }
        catch (Exception ex)
        {
            AppLogger.Error("OnlineLibraryView.RefreshPluginsAsync", "Failed to load plugins", ex);
        }
    }

    private static bool ArePluginListsEquivalent(IReadOnlyList<PluginInfo> a, IReadOnlyList<PluginInfo> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i].Id, b[i].Id, StringComparison.Ordinal) ||
                !string.Equals(a[i].Name, b[i].Name, StringComparison.Ordinal) ||
                !string.Equals(a[i].Version, b[i].Version, StringComparison.Ordinal) ||
                !string.Equals(a[i].LastError, b[i].LastError, StringComparison.Ordinal) ||
                a[i].Priority != b[i].Priority)
            {
                return false;
            }
        }
        return true;
    }

    private void ApplyPlugins(List<PluginInfo> enabled, bool forceReload)
    {
        if (forceReload)
        {
            _topListsCache.Clear();
            _chartTracksCache.Clear();
        }
        if (!forceReload && _enabledPlugins.Count > 0 && ArePluginListsEquivalent(_enabledPlugins, enabled))
        {
            return;
        }
        _enabledPlugins = enabled;
        if (_enabledPlugins.Count == 0)
        {
            NoPluginsState.Visibility = Visibility.Visible;
            PluginHeaderSection.Visibility = Visibility.Collapsed;
            SearchInputRow.Visibility = Visibility.Collapsed;
            ContentArea.Visibility = Visibility.Collapsed;
            _selectedPluginId = "";
            return;
        }

        NoPluginsState.Visibility = Visibility.Collapsed;
        PluginHeaderSection.Visibility = Visibility.Visible;
        ContentArea.Visibility = Visibility.Visible;

        if (_enabledPlugins.All(p => p.Id != _selectedPluginId))
        {
            var firstSearchable = _enabledPlugins.FirstOrDefault(p => p.SupportsSearch);
            _selectedPluginId = (firstSearchable ?? _enabledPlugins[0]).Id;
        }

        BuildPluginTabs();
        SelectPlugin(_selectedPluginId, preserveState: !forceReload);
    }

    private void BuildPluginTabs()
    {
        PluginTabBar.Children.Clear();
        _tabButtons.Clear();
        foreach (var plugin in _enabledPlugins)
        {
            var btn = new Button
            {
                Content = new TextBlock
                {
                    Text = plugin.Name,
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                Tag = plugin.Id,
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 6, 12, 6),
                BorderThickness = new Thickness(0),
            };
            var id = plugin.Id;
            btn.Click += (_, _) => SelectPlugin(id, preserveState: false);
            ThemedDialogs.SetToolTip(btn, plugin.IsLxMusic
                ? $"{plugin.Name} · {LocalizationService.Get("Audio source resolver plugin")}"
                : $"{plugin.Name} · {plugin.ProtocolBadge}");
            _tabButtons[id] = btn;
            PluginTabBar.Children.Add(btn);
        }
        UpdateTabVisuals();
    }

    private void UpdateTabVisuals()
    {
        var selectedBg = (Brush)Application.Current.Resources["SelectedBrush"];
        var transparent = new SolidColorBrush(Colors.Transparent);
        var accentFg = (Brush)Application.Current.Resources["AccentBrush"];
        var normalFg = (Brush)Application.Current.Resources["MutedBrush"];
        foreach (var (id, btn) in _tabButtons)
        {
            var isSelected = id == _selectedPluginId;
            btn.Background = isSelected ? selectedBg : transparent;
            btn.Foreground = isSelected ? accentFg : normalFg;
        }
    }

    private void SelectPlugin(string pluginId, bool preserveState)
    {
        var changed = _selectedPluginId != pluginId;
        _selectedPluginId = pluginId;
        UpdateTabVisuals();
        UpdateActivePluginMeta();

        var active = _enabledPlugins.FirstOrDefault(p => p.Id == _selectedPluginId);
        if (active is null) return;

        SearchInputRow.Visibility = active.SupportsSearch ? Visibility.Visible : Visibility.Collapsed;

        if (!active.SupportsSearch)
        {
            CancelSearch();
            CancelChartLoad();
            _searchTracks.Clear();
            ResultsList.Children.Clear();
            ChartsArea.Visibility = Visibility.Collapsed;
            ResultsScroll.Visibility = Visibility.Collapsed;
            LoadingRing.IsActive = false;
            LoadingRing.Visibility = Visibility.Collapsed;
            ShowPluginEmptyState(
                glyph: "\uE946",
                title: LocalizationService.Get("Audio source resolver plugin"),
                subtitle: LocalizationService.Get("LX resolver usage hint"),
                showGoToSearch: true,
                showGoToPlugins: true);
            return;
        }

        var query = QuickSearchBox.Text.Trim();
        if (!string.IsNullOrEmpty(query))
        {
            if (changed || !preserveState || _searchTracks.Count == 0)
            {
                _ = SearchAsync(reset: true);
            }
            return;
        }

        // Empty query: show charts if plugin supports topLists, otherwise soft empty state
        if (changed || !preserveState || (ChartsArea.Visibility != Visibility.Visible && PluginEmptyState.Visibility != Visibility.Visible))
        {
            _currentQuery = "";
            _searchTracks.Clear();
            ResultsList.Children.Clear();
            ResultCountText.Visibility = Visibility.Collapsed;
            ResultsScroll.Visibility = Visibility.Collapsed;
            _ = LoadChartsForActivePluginAsync(active);
        }
    }

    private void UpdateActivePluginMeta()
    {
        var active = _enabledPlugins.FirstOrDefault(p => p.Id == _selectedPluginId);
        if (active is null) return;

        var parts = new List<string> { active.Name };
        if (!string.IsNullOrWhiteSpace(active.Version)) parts.Add("v" + active.Version);
        if (!string.IsNullOrWhiteSpace(active.Author)) parts.Add(active.Author);
        parts.Add(active.IsLxMusic
            ? $"{active.ProtocolBadge} · {LocalizationService.Get("Audio source resolver plugin")}"
            : active.ProtocolBadge);
        ActivePluginMetaText.Text = string.Join(" · ", parts);

        var hasError = !string.IsNullOrWhiteSpace(active.LastError);
        PluginErrorPill.Visibility = hasError ? Visibility.Visible : Visibility.Collapsed;
        PluginErrorPillText.Text = LocalizationService.Get("Plugin status error");
        if (hasError)
        {
            ThemedDialogs.SetToolTip(PluginErrorPill, LocalizationService.Get("Click to view error details"));
        }
    }

    private static string FormatPluginError(string? rawError, out bool isFriendlyOverride)
    {
        var raw = (rawError ?? "").Trim();
        if (raw.Contains("Timed out waiting for", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("TimeoutCancellationException", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("timed out", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("HttpTimeoutException", StringComparison.OrdinalIgnoreCase))
        {
            isFriendlyOverride = true;
            return LocalizationService.Get("Plugin request timed out");
        }
        isFriendlyOverride = false;
        return raw;
    }

    private void ClearPluginErrorInMemory(string pluginId)
    {
        var target = _enabledPlugins.FirstOrDefault(p => p.Id == pluginId);
        if (target is null || string.IsNullOrWhiteSpace(target.LastError)) return;
        target.LastError = "";
        if (_selectedPluginId == pluginId)
        {
            UpdateActivePluginMeta();
        }
    }

    private async void PluginErrorPill_Click(object sender, RoutedEventArgs e)
    {
        var active = _enabledPlugins.FirstOrDefault(p => p.Id == _selectedPluginId);
        if (active is null || string.IsNullOrWhiteSpace(active.LastError) || XamlRoot is null) return;
        try
        {
            var rawDetail = active.LastError.Trim();
            var friendly = FormatPluginError(rawDetail, out var hasTechnicalDetail);
            AppLogger.Diag("OnlineLibraryView.PluginError", $"Showing plugin error for '{active.Name}': {rawDetail}");

            var dark = ThemedDialogs.IsAppDark;
            var stack = new StackPanel { Spacing = 10, MaxWidth = 440 };
            stack.Children.Add(new TextBlock
            {
                Text = friendly,
                TextWrapping = TextWrapping.Wrap,
                Foreground = ThemedDialogs.PrimaryTextBrush(dark),
            });
            if (hasTechnicalDetail && !string.Equals(friendly, rawDetail, StringComparison.Ordinal))
            {
                stack.Children.Add(new Expander
                {
                    Header = LocalizationService.Get("Technical details"),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = new TextBlock
                    {
                        Text = rawDetail,
                        FontSize = 11.5,
                        TextWrapping = TextWrapping.Wrap,
                        IsTextSelectionEnabled = true,
                        Foreground = ThemedDialogs.SecondaryTextBrush(dark),
                    },
                });
            }

            var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
            {
                Title = $"{active.Name} · {LocalizationService.Get("Plugin status error")}",
                Content = stack,
                CloseButtonText = LocalizationService.Get("Close"),
                XamlRoot = XamlRoot,
            });
            await ThemedDialogs.ShowSafeAsync(dialog, XamlRoot, applyTheme: false, context: "OnlineLibraryView.ErrorDetail");
        }
        catch (Exception ex)
        {
            AppLogger.Warn("OnlineLibraryView.PluginErrorPill_Click", ex.Message);
        }
    }

    // ------------------------------------------------------------------ Charts (Adaptive)

    private async Task LoadChartsForActivePluginAsync(PluginInfo plugin)
    {
        if (_backend is null) return;
        var seq = ++_chartSeq;
        var ct = ResetChartCts();

        ChartsArea.Visibility = Visibility.Collapsed;
        PluginEmptyState.Visibility = Visibility.Collapsed;
        ResultsScroll.Visibility = Visibility.Collapsed;

        IReadOnlyList<PluginTopListDto> lists;
        if (_topListsCache.TryGetValue(plugin.Id, out var cached))
        {
            lists = cached;
        }
        else
        {
            LoadingRing.IsActive = true;
            LoadingRing.Visibility = Visibility.Visible;
            try
            {
                lists = await _backend.RequestPluginTopListsAsync(plugin.Id, timeoutMs: 12000, cancellationToken: ct);
                if (seq != _chartSeq || ct.IsCancellationRequested) return;
                _topListsCache[plugin.Id] = lists;
                if (lists.Count > 0) ClearPluginErrorInMemory(plugin.Id);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("OnlineLibraryView.LoadCharts", $"topLists skipped for '{plugin.Name}': {ex.Message}");
                if (seq != _chartSeq || ct.IsCancellationRequested) return;
                lists = Array.Empty<PluginTopListDto>();
            }
            finally
            {
                if (seq == _chartSeq)
                {
                    LoadingRing.IsActive = false;
                    LoadingRing.Visibility = Visibility.Collapsed;
                }
            }
        }

        if (seq != _chartSeq || ct.IsCancellationRequested || !string.IsNullOrWhiteSpace(QuickSearchBox.Text)) return;

        // Strictly adaptive: only show chart bar + cover grid when plugin returns non-empty top lists
        if (lists.Count == 0)
        {
            ChartsArea.Visibility = Visibility.Collapsed;
            ShowPluginEmptyState(
                glyph: "\uE8D6",
                title: LocalizationService.Get("Plugin no charts title"),
                subtitle: LocalizationService.Get("Plugin no charts hint"),
                showGoToSearch: true,
                showGoToPlugins: false);
            return;
        }

        BuildChartTabs(plugin.Id, lists);
        ChartsArea.Visibility = Visibility.Visible;
        PluginEmptyState.Visibility = Visibility.Collapsed;

        var preferred = PickPreferredChart(lists);
        await SelectChartAsync(plugin.Id, preferred, lists, seq, ct);
    }

    private static PluginTopListDto PickPreferredChart(IReadOnlyList<PluginTopListDto> lists)
    {
        string[] keywords = { "音乐", "热歌", "飙升", "新歌", "热门", "每周", "入站", "music", "hot", "top" };
        foreach (var kw in keywords)
        {
            var found = lists.FirstOrDefault(x =>
                x.Title.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                x.Description.Contains(kw, StringComparison.OrdinalIgnoreCase));
            if (found is not null) return found;
        }
        return lists[0];
    }

    private void BuildChartTabs(string pluginId, IReadOnlyList<PluginTopListDto> lists)
    {
        ChartTabBar.Children.Clear();
        _chartButtons.Clear();
        foreach (var item in lists.Take(14))
        {
            var label = string.IsNullOrWhiteSpace(item.Title) ? item.Id : item.Title;
            var btn = new Button
            {
                Content = new TextBlock
                {
                    Text = label,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                },
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 6, 12, 6),
                MinHeight = 30,
                VerticalAlignment = VerticalAlignment.Center,
                BorderThickness = new Thickness(0),
            };
            var captured = item;
            btn.Click += (_, _) =>
            {
                if (_selectedChartId == captured.Id) return;
                var seq = ++_chartSeq;
                var ct = ResetChartCts();
                _ = SelectChartAsync(pluginId, captured, lists, seq, ct);
            };
            _chartButtons[item.Id] = btn;
            ChartTabBar.Children.Add(btn);
        }
        UpdateChartTabVisuals();
        ChartTabScroll.ChangeView(0, null, null, disableAnimation: true);
        DispatcherQueue.TryEnqueue(UpdateChartScrollButtons);
    }

    private void HorizontalTabScroll_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not ScrollViewer sv || sv.ScrollableWidth <= 1) return;
        var delta = e.GetCurrentPoint(sv).Properties.MouseWheelDelta;
        if (delta == 0) return;
        var target = Math.Clamp(sv.HorizontalOffset - delta * 0.75, 0, sv.ScrollableWidth);
        sv.ChangeView(target, null, null, disableAnimation: false);
        e.Handled = true;
    }

    private void ChartScrollLeft_Click(object sender, RoutedEventArgs e)
    {
        var target = Math.Max(0, ChartTabScroll.HorizontalOffset - 220);
        ChartTabScroll.ChangeView(target, null, null, disableAnimation: false);
    }

    private void ChartScrollRight_Click(object sender, RoutedEventArgs e)
    {
        var target = Math.Min(ChartTabScroll.ScrollableWidth, ChartTabScroll.HorizontalOffset + 220);
        ChartTabScroll.ChangeView(target, null, null, disableAnimation: false);
    }

    private void ChartTabScroll_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e) =>
        UpdateChartScrollButtons();

    private void ChartTabScroll_SizeChanged(object sender, SizeChangedEventArgs e) =>
        UpdateChartScrollButtons();

    private void UpdateChartScrollButtons()
    {
        var hasOverflow = ChartTabScroll.ScrollableWidth > 2;
        ChartScrollLeftButton.Visibility = hasOverflow && ChartTabScroll.HorizontalOffset > 2
            ? Visibility.Visible
            : Visibility.Collapsed;
        ChartScrollRightButton.Visibility = hasOverflow && ChartTabScroll.HorizontalOffset < ChartTabScroll.ScrollableWidth - 2
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void UpdateChartTabVisuals()
    {
        var selectedBg = (Brush)Application.Current.Resources["SelectedBrush"];
        var transparent = new SolidColorBrush(Colors.Transparent);
        var accentFg = (Brush)Application.Current.Resources["AccentBrush"];
        var normalFg = (Brush)Application.Current.Resources["MutedBrush"];
        foreach (var (id, btn) in _chartButtons)
        {
            var isSelected = id == _selectedChartId;
            btn.Background = isSelected ? selectedBg : transparent;
            btn.Foreground = isSelected ? accentFg : normalFg;
        }
    }

    private async Task SelectChartAsync(
        string pluginId,
        PluginTopListDto chart,
        IReadOnlyList<PluginTopListDto> allLists,
        int seq,
        CancellationToken ct)
    {
        if (_backend is null) return;
        _selectedChartId = chart.Id;
        UpdateChartTabVisuals();

        var cacheKey = $"{pluginId}|{chart.Id}";
        if (_chartTracksCache.TryGetValue(cacheKey, out var cached))
        {
            RenderChartGrid(cached);
            return;
        }

        ClearChartsGrid();
        ChartsLoadingRing.IsActive = true;
        ChartsLoadingRing.Visibility = Visibility.Visible;

        try
        {
            var tracks = await _backend.RequestPluginTopListDetailAsync(pluginId, chart, page: 1, timeoutMs: 13000, cancellationToken: ct);
            if (seq != _chartSeq || ct.IsCancellationRequested) return;
            if (tracks.Count > 0) ClearPluginErrorInMemory(pluginId);

            // If initial preferred chart returned empty (e.g. upstream WBI restriction), try up to 2 fallback charts
            if (tracks.Count == 0 && allLists.Count > 1)
            {
                foreach (var alt in allLists.Where(x => x.Id != chart.Id).Take(2))
                {
                    var altTracks = await _backend.RequestPluginTopListDetailAsync(pluginId, alt, page: 1, timeoutMs: 12000, cancellationToken: ct);
                    if (seq != _chartSeq || ct.IsCancellationRequested) return;
                    if (altTracks.Count > 0)
                    {
                        _selectedChartId = alt.Id;
                        UpdateChartTabVisuals();
                        cacheKey = $"{pluginId}|{alt.Id}";
                        tracks = altTracks;
                        ClearPluginErrorInMemory(pluginId);
                        break;
                    }
                }
            }

            _chartTracksCache[cacheKey] = tracks;
            RenderChartGrid(tracks);
        }
        catch (OperationCanceledException)
        {
            // Cancelled by tab switch or search
        }
        catch (Exception ex)
        {
            AppLogger.Warn("OnlineLibraryView.SelectChartAsync", ex.Message);
            if (seq == _chartSeq && !ct.IsCancellationRequested)
            {
                RenderChartGrid(Array.Empty<PluginTrackDto>());
            }
        }
        finally
        {
            if (seq == _chartSeq)
            {
                ChartsLoadingRing.IsActive = false;
                ChartsLoadingRing.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void CancelCoverLoads()
    {
        try { _coverCts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _coverCts?.Dispose(); } catch (ObjectDisposedException) { }
        _coverCts = null;
    }

    private CancellationToken ResetCoverCts()
    {
        CancelCoverLoads();
        _coverCts = new CancellationTokenSource();
        return _coverCts.Token;
    }

    private void ClearChartsGrid()
    {
        _coverRenderToken++;
        CancelCoverLoads();
        foreach (var item in ChartsGrid.Items)
        {
            if (item is AlbumCard oldCard)
            {
                oldCard.Source = null;
            }
        }
        ChartsGrid.Items.Clear();
    }

    private void RenderChartGrid(IReadOnlyList<PluginTrackDto> tracks)
    {
        _chartTracks.Clear();
        ClearChartsGrid();
        var coverToken = ++_coverRenderToken;
        var coverCt = ResetCoverCts();

        if (tracks.Count == 0)
        {
            ChartsArea.Visibility = Visibility.Collapsed;
            ShowPluginEmptyState(
                glyph: "\uE8D6",
                title: LocalizationService.Get("Plugin no charts title"),
                subtitle: LocalizationService.Get("Plugin no charts hint"),
                showGoToSearch: true,
                showGoToPlugins: false);
            return;
        }

        PluginEmptyState.Visibility = Visibility.Collapsed;
        ChartsArea.Visibility = Visibility.Visible;

        foreach (var track in tracks.Take(60))
        {
            _chartTracks.Add(track);
            if (track.IsDownloaded) _downloadedTrackKeys.Add(track.Key);
            var card = new AlbumCard
            {
                Title = string.IsNullOrWhiteSpace(track.Title) ? LocalizationService.Get("Unknown track") : track.Title,
                Subtitle = string.IsNullOrWhiteSpace(track.Artist) ? track.PluginName : track.Artist,
                CardWidth = _chartsCardWidth,
            };
            AttachCardCover(card, track.ArtworkUrl, coverToken, coverCt);
            var captured = track;
            card.Invoked += (_, _) => _ = PlayTrackAsync(captured, _chartTracks, null);
            card.ContextFlyout = BuildRowMenuFlyout(captured, _chartTracks);
            ChartsGrid.Items.Add(card);
        }
    }

    private double _chartsCardWidth = 156;
    private int _chartsGridCols;

    private void ChartsGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width - ChartsGrid.Padding.Left - ChartsGrid.Padding.Right;
        if (width <= 0) return;
        var metrics = ResponsiveCardGrid.Compute(width, minCardWidth: 152, maxCardWidth: 216, horizontalGap: 14, textFooterHeight: 58);
        if (Math.Abs(metrics.CardWidth - _chartsCardWidth) < 1.5 && metrics.Columns == _chartsGridCols)
        {
            if (ChartsGrid.ItemsPanelRoot is ItemsWrapGrid existing && Math.Abs(existing.ItemWidth - metrics.SlotWidth) >= 1.5)
            {
                existing.ItemWidth = metrics.SlotWidth;
                existing.ItemHeight = metrics.SlotHeight;
            }
            return;
        }
        _chartsCardWidth = metrics.CardWidth;
        _chartsGridCols = metrics.Columns;
        if (ChartsGrid.ItemsPanelRoot is ItemsWrapGrid wrap)
        {
            wrap.ItemWidth = metrics.SlotWidth;
            wrap.ItemHeight = metrics.SlotHeight;
        }
        foreach (var item in ChartsGrid.Items)
        {
            if (item is AlbumCard card) card.SetCardSize(metrics.CardWidth);
        }
    }

    private void AttachCardCover(AlbumCard card, string? url, int coverToken, CancellationToken ct)
    {
        var clean = ArtworkLoader.NormalizeRemoteUrl(url);
        if (clean is null || ct.IsCancellationRequested) return;
        _ = LoadCardCoverAsync(card, clean, coverToken, ct);
    }

    private async Task LoadCardCoverAsync(AlbumCard card, string url, int coverToken, CancellationToken ct)
    {
        try
        {
            if (ct.IsCancellationRequested || coverToken != _coverRenderToken) return;
            var image = await ArtworkLoader.LoadRemoteAsync(url, 224, ct);
            if (!ct.IsCancellationRequested && coverToken == _coverRenderToken && image is not null)
            {
                card.Source = image;
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on tab switch/unload
        }
        catch (Exception ex)
        {
            AppLogger.Warn("OnlineLibraryView.LoadCardCoverAsync", ex.Message);
        }
    }

    private void ShowPluginEmptyState(string glyph, string title, string subtitle, bool showGoToSearch, bool showGoToPlugins)
    {
        PluginEmptyIcon.Glyph = glyph;
        PluginEmptyTitle.Text = title;
        PluginEmptySubtitle.Text = subtitle;
        GoToSearchButton.Visibility = showGoToSearch ? Visibility.Visible : Visibility.Collapsed;
        GoToPluginsSecondaryButton.Visibility = showGoToPlugins ? Visibility.Visible : Visibility.Collapsed;
        PluginEmptyActions.Visibility = (showGoToSearch || showGoToPlugins) ? Visibility.Visible : Visibility.Collapsed;
        PluginEmptyState.Visibility = Visibility.Visible;
    }

    // ------------------------------------------------------------------ Search (Always List View)

    private void ManagePlugins_Click(object sender, RoutedEventArgs e)
    {
        OpenPluginSettingsRequested?.Invoke();
    }

    private void GoToSearch_Click(object sender, RoutedEventArgs e)
    {
        OpenSearchRequested?.Invoke();
    }

    private void QuickSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(QuickSearchBox.Text) && !string.IsNullOrEmpty(_currentQuery))
        {
            CancelSearch();
            _searchSeq++;
            _currentQuery = "";
            _searchTracks.Clear();
            ResultsList.Children.Clear();
            LoadMoreButton.Visibility = Visibility.Collapsed;
            ResultCountText.Visibility = Visibility.Collapsed;
            SetSearchingUi(false);
            ResultsScroll.Visibility = Visibility.Collapsed;

            var active = _enabledPlugins.FirstOrDefault(p => p.Id == _selectedPluginId);
            if (active is not null && active.SupportsSearch)
            {
                _ = LoadChartsForActivePluginAsync(active);
            }
        }
    }

    private void QuickSearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            e.Handled = true;
            _ = SearchAsync(reset: true);
        }
    }

    private void QuickSearch_Click(object sender, RoutedEventArgs e)
    {
        _ = SearchAsync(reset: true);
    }

    private void ResultsScroll_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_renderedSearchTrackCount >= _searchTracks.Count) return;
        if (ResultsScroll.ScrollableHeight <= 0) return;
        if (ResultsScroll.VerticalOffset >= ResultsScroll.ScrollableHeight - 240)
        {
            AppendNextSearchBatch();
        }
    }

    private void AppendNextSearchBatch()
    {
        if (_renderedSearchTrackCount >= _searchTracks.Count) return;
        var end = Math.Min(_searchTracks.Count, _renderedSearchTrackCount + SearchRenderBatchSize);
        for (var i = _renderedSearchTrackCount; i < end; i++)
        {
            ResultsList.Children.Add(BuildSearchTrackRow(_searchTracks[i], i + 1));
        }
        _renderedSearchTrackCount = end;
        UpdateLoadMoreButtonState();
    }

    private void UpdateLoadMoreButtonState()
    {
        var hasBuffered = _renderedSearchTrackCount < _searchTracks.Count;
        var show = (hasBuffered || !_isEnd) && _searchTracks.Count > 0;
        LoadMoreButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        LoadMoreButton.Content = hasBuffered
            ? (LocalizationService.IsChinese
                ? $"加载更多（已显示 {_renderedSearchTrackCount} / {_searchTracks.Count}）"
                : $"Load more ({_renderedSearchTrackCount} / {_searchTracks.Count})")
            : LocalizationService.Get("Load more");
    }

    private void LoadMore_Click(object sender, RoutedEventArgs e)
    {
        if (_renderedSearchTrackCount < _searchTracks.Count)
        {
            AppendNextSearchBatch();
            return;
        }
        _ = SearchAsync(reset: false);
    }

    private void SetSearchingUi(bool searching)
    {
        InlineSearchRing.IsActive = searching;
        SearchingStrip.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        SearchingText.Text = LocalizationService.Get("Searching...");
    }

    private void UpdateSearchCount()
    {
        if (string.IsNullOrWhiteSpace(_currentQuery))
        {
            ResultCountText.Visibility = Visibility.Collapsed;
            return;
        }
        ResultCountText.Text = LocalizationService.IsChinese
            ? $"{_searchTracks.Count} 个结果"
            : $"{_searchTracks.Count} results";
        ResultCountText.Visibility = _searchTracks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task SearchAsync(bool reset)
    {
        if (_backend is null || string.IsNullOrWhiteSpace(_selectedPluginId)) return;
        var active = _enabledPlugins.FirstOrDefault(p => p.Id == _selectedPluginId);
        if (active is null || !active.SupportsSearch) return;

        var query = QuickSearchBox.Text.Trim();
        if (string.IsNullOrEmpty(query))
        {
            CancelSearch();
            _currentQuery = "";
            _searchTracks.Clear();
            _renderedSearchTrackCount = 0;
            ResultsList.Children.Clear();
            ResultCountText.Visibility = Visibility.Collapsed;
            ResultsScroll.Visibility = Visibility.Collapsed;
            await LoadChartsForActivePluginAsync(active);
            return;
        }

        CancelChartLoad();
        var seq = ++_searchSeq;
        var ct = ResetSearchCts();
        if (reset)
        {
            _currentQuery = query;
            _currentPage = 1;
            _searchTracks.Clear();
            _renderedSearchTrackCount = 0;
            ResultsList.Children.Clear();
        }
        else
        {
            _currentPage++;
        }

        ChartsArea.Visibility = Visibility.Collapsed;
        PluginEmptyState.Visibility = Visibility.Collapsed;
        ResultsScroll.Visibility = Visibility.Visible;
        LoadMoreButton.Visibility = Visibility.Collapsed;
        SetSearchingUi(true);

        try
        {
            var resp = await _backend.SearchPluginsAsync(
                _selectedPluginId,
                _currentQuery,
                _currentPage,
                "music",
                timeoutMs: 13000,
                pluginTimeoutMs: 11000,
                cancellationToken: ct);
            if (seq != _searchSeq || ct.IsCancellationRequested) return;

            var group = resp.Results.FirstOrDefault();
            DispatcherQueue.TryEnqueue(() =>
            {
                if (seq != _searchSeq) return;
                SetSearchingUi(false);

                if (group is null)
                {
                    if (_searchTracks.Count == 0)
                    {
                        ResultsScroll.Visibility = Visibility.Collapsed;
                        ShowPluginEmptyState("\uE721", LocalizationService.Get("No search results"), "", false, false);
                    }
                    return;
                }
                if (!string.IsNullOrWhiteSpace(group.Error))
                {
                    AppLogger.Warn("OnlineLibraryView.SearchAsync", $"Plugin search error: {group.Error}");
                    var friendlyErr = FormatPluginError(group.Error, out _);
                    if (_searchTracks.Count == 0)
                    {
                        ResultsScroll.Visibility = Visibility.Collapsed;
                        ShowPluginEmptyState("\uE7BA", LocalizationService.Get("Plugin search failed"), friendlyErr, true, false);
                    }
                    else
                    {
                        ShowToast($"{LocalizationService.Get("Plugin search failed")}: {friendlyErr}");
                    }
                    return;
                }

                ClearPluginErrorInMemory(_selectedPluginId);
                _isEnd = group.IsEnd;
                foreach (var item in group.Items)
                {
                    if (item.IsDownloaded) _downloadedTrackKeys.Add(item.Key);
                    _searchTracks.Add(item);
                }
                AppendNextSearchBatch();
                UpdateSearchCount();
                if (_searchTracks.Count == 0)
                {
                    ResultsScroll.Visibility = Visibility.Collapsed;
                    ShowPluginEmptyState("\uE721", LocalizationService.Get("No search results"), "", false, false);
                }
                UpdateLoadMoreButtonState();
            });
        }
        catch (OperationCanceledException)
        {
            // Cancelled by newer query or tab switch
        }
        catch (Exception ex)
        {
            AppLogger.Error("OnlineLibraryView.SearchAsync", "Plugin search failed", ex);
            if (seq != _searchSeq || ct.IsCancellationRequested) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (seq != _searchSeq) return;
                SetSearchingUi(false);
                if (_searchTracks.Count == 0)
                {
                    ResultsScroll.Visibility = Visibility.Collapsed;
                    ShowPluginEmptyState("\uE7BA", LocalizationService.Get("Plugin search failed"), ex.Message, true, false);
                }
            });
        }
    }

    private FrameworkElement BuildSearchTrackRow(PluginTrackDto track, int index)
    {
        var rowHost = new Grid();
        rowHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowHost.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var rowBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Height = 52,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 6, 10, 6),
        };

        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var idxText = new TextBlock
        {
            Text = index.ToString(),
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["FaintBrush"],
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        Typography.SetNumeralAlignment(idxText, FontNumeralAlignment.Tabular);
        Grid.SetColumn(idxText, 0);

        // 38x38 thumbnail with smooth fallback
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
        AttachThumbnail(coverImg, placeholder, track.ArtworkUrl);
        Grid.SetColumn(coverFrame, 1);

        // 2-line title + secondary artist/album
        var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(track.Title) ? LocalizationService.Get("Unknown track") : track.Title,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        });
        var subParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(track.Artist)) subParts.Add(track.Artist.Trim());
        if (!string.IsNullOrWhiteSpace(track.Album)) subParts.Add(track.Album.Trim());
        if (subParts.Count > 0)
        {
            info.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", subParts),
                FontSize = 11.5,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            });
        }
        Grid.SetColumn(info, 2);

        // Optional quality badge
        var qualityLabel = InferQualityBadge(track.Qualities);
        if (qualityLabel.Length > 0)
        {
            var qualityBadge = new Border
            {
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 2, 6, 2),
                Background = (Brush)Application.Current.Resources["HoverBrush"],
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = qualityLabel,
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)Application.Current.Resources["AccentBrush"],
                },
            };
            Grid.SetColumn(qualityBadge, 3);
            grid.Children.Add(qualityBadge);
        }

        // Right-aligned tabular duration
        var duration = new TextBlock
        {
            Text = track.DurationMs > 0 ? FormatDuration(track.DurationMs) : "",
            FontSize = 11.5,
            MinWidth = 42,
            TextAlignment = TextAlignment.Right,
            Foreground = (Brush)Application.Current.Resources["FaintBrush"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        Typography.SetNumeralAlignment(duration, FontNumeralAlignment.Tabular);
        Grid.SetColumn(duration, 4);

        grid.Children.Add(idxText);
        grid.Children.Add(coverFrame);
        grid.Children.Add(info);
        grid.Children.Add(duration);
        rowBtn.Content = grid;

        var captured = track;
        rowBtn.Click += (_, _) => _ = PlayTrackAsync(captured, _searchTracks, rowBtn);
        rowBtn.ContextFlyout = BuildRowMenuFlyout(captured, _searchTracks);

        // Download icon button
        var isDownloaded = track.IsDownloaded || _downloadedTrackKeys.Contains(track.Key);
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
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0),
            Content = dlIcon,
        };
        ThemedDialogs.SetToolTip(dlBtn, LocalizationService.Get(isDownloaded ? "Downloaded" : "Download"));
        dlBtn.Click += (_, _) => _ = DownloadTrackAsync(captured, dlBtn);

        // More actions button
        var moreBtn = new Button
        {
            Width = 34,
            Height = 34,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 2, 0),
            Content = new FontIcon
            {
                Glyph = "\uE712",
                FontSize = 14,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            },
            Flyout = BuildRowMenuFlyout(captured, _searchTracks),
        };
        ThemedDialogs.SetToolTip(moreBtn, LocalizationService.Get("More actions"));

        Grid.SetColumn(rowBtn, 0);
        Grid.SetColumn(dlBtn, 1);
        Grid.SetColumn(moreBtn, 2);
        rowHost.Children.Add(rowBtn);
        rowHost.Children.Add(dlBtn);
        rowHost.Children.Add(moreBtn);
        return rowHost;
    }

    private MenuFlyout BuildRowMenuFlyout(PluginTrackDto track, IReadOnlyList<PluginTrackDto> queue)
    {
        var flyout = ThemedDialogs.ApplyFlyoutTheme(new MenuFlyout());
        var playItem = new MenuFlyoutItem { Text = LocalizationService.Get("Play") };
        playItem.Click += (_, _) => _ = PlayTrackAsync(track, queue, null);
        var dlItem = new MenuFlyoutItem { Text = LocalizationService.Get("Download") };
        dlItem.Click += (_, _) => _ = DownloadTrackAsync(track, null);
        flyout.Items.Add(playItem);
        flyout.Items.Add(dlItem);
        return flyout;
    }

    private void AttachThumbnail(Image image, FontIcon placeholder, string? url)
    {
        var clean = ArtworkLoader.NormalizeRemoteUrl(url);
        if (clean is null) return;
        var seq = _searchSeq;
        if (_coverCts is null || _coverCts.IsCancellationRequested)
        {
            _coverCts = new CancellationTokenSource();
        }
        var ct = _coverCts.Token;
        _ = LoadThumbnailAsync(image, placeholder, clean, seq, ct);
    }

    private async Task LoadThumbnailAsync(Image image, FontIcon placeholder, string url, int seq, CancellationToken ct)
    {
        try
        {
            if (ct.IsCancellationRequested || seq != _searchSeq) return;
            var bmp = await ArtworkLoader.LoadRemoteAsync(url, 80, ct);
            if (!ct.IsCancellationRequested && seq == _searchSeq && bmp is not null)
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
            AppLogger.Warn("OnlineLibraryView.LoadThumbnailAsync", ex.Message);
        }
    }

    private static string InferQualityBadge(IReadOnlyList<string> qualities)
    {
        if (qualities.Count == 0) return "";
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

    private async Task PlayTrackAsync(PluginTrackDto track, IReadOnlyList<PluginTrackDto> queue, Button? trigger)
    {
        if (_backend is null) return;
        if (trigger is not null) trigger.IsEnabled = false;
        try
        {
            var res = await _backend.PlayPluginTrackAsync(track, queue);
            if (!res.Ok)
            {
                if (string.Equals(res.ErrorKind, "cancelled", StringComparison.Ordinal)) return;
                AppLogger.Warn(
                    "OnlineLibraryView.PlayTrackAsync",
                    $"Resolve failed for '{track.Title}' (plugin={track.PluginName}, kind={res.ErrorKind}): {res.Error}");
                var msg = res.ErrorKind switch
                {
                    "timeout" => LocalizationService.Get("Plugin request timed out"),
                    "network" => LocalizationService.Get("Plugin network error"),
                    "no_url" => LocalizationService.Get("Plugin no playable url"),
                    _ => FormatPluginError(res.Error, out _) is { Length: > 0 } friendly
                        ? $"{LocalizationService.Get("Plugin playback failed")}: {friendly}"
                        : LocalizationService.Get("Plugin no playable url"),
                };
                ShowToast(msg);
            }
            else
            {
                DispatcherQueue.TryEnqueue(() => ClearPluginErrorInMemory(track.PluginId));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("OnlineLibraryView.PlayTrackAsync", "Failed to play plugin track", ex);
            ShowToast(LocalizationService.Get("Plugin playback failed"));
        }
        finally
        {
            if (trigger is not null)
            {
                DispatcherQueue.TryEnqueue(() => trigger.IsEnabled = true);
            }
        }
    }

    private async Task DownloadTrackAsync(PluginTrackDto track, Button? trigger)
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
                ShowToast(res.LyricsSaved
                    ? LocalizationService.Get("Downloaded with lyrics")
                    : LocalizationService.Get("Download succeeded"));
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
            AppLogger.Error("OnlineLibraryView.DownloadTrackAsync", "Plugin track download failed", ex);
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
            AppLogger.Warn("OnlineLibraryView.ShowToast", ex.Message);
        }
    }

    private static string FormatDuration(long ms)
    {
        var ts = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        return ts.TotalHours >= 1 ? ts.ToString(@"h\:mm\:ss") : ts.ToString(@"m\:ss");
    }
}
