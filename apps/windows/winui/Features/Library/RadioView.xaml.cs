using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;
using Windows.UI;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Settings;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Library;

/// <summary>
/// Network radio and podcasts: compact two-row toolbar, horizontal frosted-glass live station cards
/// with green LIVE indicator, strictly equal-height 1:1 podcast grid cards, and full theme/i18n support.
/// </summary>
public sealed partial class RadioView : UserControl
{
    private static readonly string[] CategoryKeys =
    {
        "SLEEP", "EMOTION", "PHILOSOPHY", "HISTORY", "STORY", "SCIENCE", "MUSIC", "NEWS",
    };

    private BackendClient? _backend;
    private string _category = "SLEEP";
    private bool _mine;
    private bool _busy;
    private int _loadGeneration;
    private int _toastSeq;
    private readonly Dictionary<string, (IReadOnlyList<RadioStationDto> Stations, IReadOnlyList<PodcastShowDto> Podcasts)> _cache = new(StringComparer.Ordinal);
    private readonly HashSet<string> _savedStationUrls = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _savedPodcastIds = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<RadioStationDto> _stations = Array.Empty<RadioStationDto>();
    private IReadOnlyList<PodcastShowDto> _podcasts = Array.Empty<PodcastShowDto>();
    private IReadOnlyList<RadioSourceDto> _radioSources = Array.Empty<RadioSourceDto>();
    private bool _radioSourcesLoaded;
    private PodcastShowDto? _openShow;
    private const int RadioGridBatchSize = 36;
    private const int EpisodeBatchSize = 60;
    private Action? _appendMoreEpisodesAction;

    public RadioView()
    {
        InitializeComponent();
        ResultsScroll.ViewChanged += (_, _) =>
        {
            if (_appendMoreEpisodesAction is null || ResultsScroll.ScrollableHeight <= 0) return;
            if (ResultsScroll.VerticalOffset >= ResultsScroll.ScrollableHeight - 240)
            {
                _appendMoreEpisodesAction.Invoke();
            }
        };
        ActualThemeChanged += (_, _) =>
        {
            ApplyChromeSurfaces();
            UpdateTabStyles();
            BuildCategories();
            if (_openShow is null) RenderCurrent();
        };
        Loaded += async (_, _) =>
        {
            ApplyChromeSurfaces();
            try { await EnsureLoadedAsync(); }
            catch (Exception ex) { AppLogger.Warn("RadioView.Loaded", ex.Message); }
        };
        RefreshLocalization();
    }

    public void Configure(BackendClient backend)
    {
        _backend = backend;
        RefreshLocalization();
        _ = SyncSavedIdsAsync();
    }

    public void RefreshLocalization()
    {
        Header.Title = LocalizationService.Get("Radio");
        Header.Subtitle = LocalizationService.Get("Radio subtitle");
        DiscoverTab.Content = LocalizationService.Get("Discover");
        MineTab.Content = LocalizationService.Get("My radio");
        SearchBox.PlaceholderText = LocalizationService.Get("Search radio or podcasts");
        RefreshButton.RefreshLocalization();
        SourcesButtonText.Text = LocalizationService.IsChinese ? "电台源 / 导入" : "Sources / Import";
        ToolTipService.SetToolTip(SourcesButton, LocalizationService.IsChinese ? "管理公网 HTTPS 电台源或导入本地 M3U/PLS/JSON 列表" : "Manage HTTPS radio sources or import local M3U/PLS/JSON files");
        AddButtonText.Text = LocalizationService.Get("Add radio station");
        ToolTipService.SetToolTip(AddButton, LocalizationService.Get("Add radio station"));
        ApplyChromeSurfaces();
        UpdateTabStyles();
        BuildCategories();
        if (_openShow is null && (_stations.Count > 0 || _podcasts.Count > 0))
        {
            RenderCurrent();
        }
    }

    /// <summary>Consumes mouse side-button back when viewing a podcast's episode list.</summary>
    public bool TryGoBack()
    {
        if (_openShow is null) return false;
        _openShow = null;
        RenderCurrent();
        return true;
    }

    private void ApplyChromeSurfaces()
    {
        var dark = ActualTheme == ElementTheme.Dark;
        var pillBg = dark
            ? new SolidColorBrush(Color.FromArgb(32, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(170, 255, 255, 255));
        var pillBorder = dark
            ? new SolidColorBrush(Color.FromArgb(42, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(34, 16, 37, 72));
        SegmentedBar.Background = pillBg;
        SegmentedBar.BorderBrush = pillBorder;
        SourcesButton.Background = pillBg;
        SourcesButton.BorderBrush = pillBorder;
        AddButton.Background = pillBg;
        AddButton.BorderBrush = pillBorder;

        ToastBanner.Background = dark
            ? new SolidColorBrush(Color.FromArgb(236, 28, 32, 40))
            : new SolidColorBrush(Color.FromArgb(242, 255, 255, 255));
        ToastBanner.BorderBrush = dark
            ? new SolidColorBrush(Color.FromArgb(56, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(40, 16, 37, 72));
        ToastText.Foreground = dark
            ? new SolidColorBrush(Color.FromArgb(250, 242, 246, 252))
            : new SolidColorBrush(Color.FromArgb(250, 24, 42, 58));
    }

    private SolidColorBrush CardSurfaceBrush() =>
        ActualTheme == ElementTheme.Dark
            ? new SolidColorBrush(Color.FromArgb(34, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(196, 255, 255, 255));

    private SolidColorBrush CardBorderBrush() =>
        ActualTheme == ElementTheme.Dark
            ? new SolidColorBrush(Color.FromArgb(38, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(30, 16, 37, 72));

    private async Task SyncSavedIdsAsync()
    {
        if (_backend is null || !_backend.IsRunning) return;
        try
        {
            var mine = await _backend.RequestRadioMineAsync();
            _savedStationUrls.Clear();
            foreach (var st in mine.Stations)
            {
                if (!string.IsNullOrWhiteSpace(st.Url)) _savedStationUrls.Add(st.Url.Trim());
            }
            _savedPodcastIds.Clear();
            foreach (var p in mine.Podcasts)
            {
                if (!string.IsNullOrWhiteSpace(p.Id)) _savedPodcastIds.Add(p.Id);
            }
        }
        catch (Exception ex) { AppLogger.Diag("RadioView.LoadSavedIndex", ex.Message); }
    }

    public async Task EnsureLoadedAsync()
    {
        if (_backend is null) return;
        var key = CacheKey;
        if (_cache.TryGetValue(key, out var cached))
        {
            (_stations, _podcasts) = cached;
            if (_openShow is null) RenderCurrent();
            return;
        }
        await LoadAsync();
    }

    /// <summary>Called on a fresh sidebar navigation, never on history restore.</summary>
    public Task ResetToDefaultAsync()
    {
        _mine = false;
        _category = "SLEEP";
        _openShow = null;
        SearchBox.Text = "";
        UpdateTabStyles();
        BuildCategories();
        AddButton.Visibility = Visibility.Collapsed;
        CategoryScroll.Visibility = Visibility.Visible;
        ResultsScroll.ChangeView(null, 0, null, true);
        return EnsureLoadedAsync();
    }

    private string CacheKey => _mine ? "mine" : _category + "|" + SearchBox.Text.Trim();

    private void BuildCategories()
    {
        CategoryPanel.Children.Clear();
        CategoryScroll.Visibility = _mine ? Visibility.Collapsed : Visibility.Visible;
        var dark = ActualTheme == ElementTheme.Dark;
        var selectedBg = (Brush)Application.Current.Resources["SelectedBrush"];
        var accentBorder = (Brush)Application.Current.Resources["AccentBrush"];
        var idleBg = dark
            ? new SolidColorBrush(Color.FromArgb(24, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(165, 255, 255, 255));
        var idleBorder = dark
            ? new SolidColorBrush(Color.FromArgb(34, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(28, 16, 37, 72));

        foreach (var key in CategoryKeys)
        {
            var active = key == _category;
            var button = new Button
            {
                Content = LocalizationService.Get("RadioCat." + key),
                Tag = key,
                MinHeight = 32,
                FontSize = 12.5,
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(14, 4, 14, 4),
                Background = active ? selectedBg : idleBg,
                BorderBrush = active ? accentBorder : idleBorder,
                BorderThickness = new Thickness(1),
            };
            FeatureTypography.Apply(button, active, 13.5);
            var targetKey = key;
            button.Click += async (_, _) =>
            {
                if (_category == targetKey && !_mine && _openShow is null && string.IsNullOrWhiteSpace(SearchBox.Text)) return;
                _category = targetKey;
                _mine = false;
                _openShow = null;
                if (!string.IsNullOrWhiteSpace(SearchBox.Text)) SearchBox.Text = "";
                UpdateTabStyles();
                UpdateCategoryStyles();
                PrepareLoad();
                await LoadAsync();
            };
            CategoryPanel.Children.Add(button);
        }
    }

    private void UpdateCategoryStyles()
    {
        CategoryScroll.Visibility = _mine ? Visibility.Collapsed : Visibility.Visible;
        var dark = ActualTheme == ElementTheme.Dark;
        var selectedBg = (Brush)Application.Current.Resources["SelectedBrush"];
        var accentBorder = (Brush)Application.Current.Resources["AccentBrush"];
        var idleBg = dark
            ? new SolidColorBrush(Color.FromArgb(24, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(165, 255, 255, 255));
        var idleBorder = dark
            ? new SolidColorBrush(Color.FromArgb(34, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(28, 16, 37, 72));
        foreach (var child in CategoryPanel.Children)
        {
            if (child is not Button button || button.Tag is not string key) continue;
            var active = key == _category;
            button.Background = active ? selectedBg : idleBg;
            button.BorderBrush = active ? accentBorder : idleBorder;
            FeatureTypography.Apply(button, active, 13.5);
        }
    }

    private void UpdateTabStyles()
    {
        var selected = (Brush)Application.Current.Resources["SelectedBrush"];
        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var (button, active) in new[] { (DiscoverTab, !_mine), (MineTab, _mine) })
        {
            button.Background = active ? selected : transparent;
            FeatureTypography.Apply(button, active);
        }
        AddButton.Visibility = _mine ? Visibility.Visible : Visibility.Collapsed;
    }

    private void PrepareLoad()
    {
        _loadGeneration++;
        EmptyText.Visibility = Visibility.Collapsed;
        ResultsScroll.ChangeView(null, 0, null, true);
        ShowBusy(true);
    }

    private void ShowBusy(bool busy)
    {
        _busy = busy;
        BusyRing.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        BusyRing.IsActive = busy;
        RefreshButton.IsRefreshing = busy;
        if (busy) EmptyText.Visibility = Visibility.Collapsed;
    }

    private async Task LoadAsync(bool force = false)
    {
        if (_backend is null) return;
        var key = CacheKey;
        if (!force && _cache.TryGetValue(key, out var cached))
        {
            (_stations, _podcasts) = cached;
            RenderCurrent();
            ShowBusy(false);
            return;
        }

        var generation = ++_loadGeneration;
        ShowBusy(true);
        try
        {
            if (_mine)
            {
                var mine = await _backend.RequestRadioMineAsync();
                if (generation != _loadGeneration) return;
                _stations = mine.Stations;
                _podcasts = mine.Podcasts;
                _savedStationUrls.Clear();
                foreach (var st in _stations)
                {
                    if (!string.IsNullOrWhiteSpace(st.Url)) _savedStationUrls.Add(st.Url.Trim());
                }
                _savedPodcastIds.Clear();
                foreach (var p in _podcasts)
                {
                    if (!string.IsNullOrWhiteSpace(p.Id)) _savedPodcastIds.Add(p.Id);
                }
                _openShow = null;
            }
            else
            {
                var sourcesTask = _backend.RequestRadioSourcesAsync();
                var discoverTask = _backend.RequestRadioDiscoverAsync(_category, SearchBox.Text.Trim());
                await Task.WhenAll(sourcesTask, discoverTask);
                if (generation != _loadGeneration) return;
                _radioSources = await sourcesTask;
                _radioSourcesLoaded = true;
                var payload = await discoverTask;
                _stations = payload.Stations;
                _podcasts = payload.Podcasts;
            }
            _cache[key] = (_stations, _podcasts);
            RenderCurrent();
            if (force)
            {
                _ = ShowToastAsync(LocalizationService.IsChinese ? "电台与播客已刷新" : "Radio & podcasts refreshed");
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("RadioView.LoadAsync", $"Radio load failed (mine={_mine}, force={force}): {ex.Message}", ex);
            if (generation == _loadGeneration) RenderError(ex.Message);
        }
        finally
        {
            if (generation == _loadGeneration) ShowBusy(false);
        }
    }

    private sealed record ResponsiveGridEntry(WrapPanel Panel, double MinCardWidth, double HSpacing, int MinCols, int MaxCols, bool IsPodcast);
    private readonly List<ResponsiveGridEntry> _responsiveGrids = new();
    private double _lastRadioGridWidth;

    private void ResultsScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var w = ResultsScroll.ViewportWidth > 40 ? ResultsScroll.ViewportWidth : e.NewSize.Width;
        if (w <= 40 || Math.Abs(w - _lastRadioGridWidth) < 2.0) return;
        _lastRadioGridWidth = w;
        foreach (var entry in _responsiveGrids)
        {
            ApplyResponsiveGridWidth(entry, w);
        }
    }

    private static void ApplyResponsiveGridWidth(ResponsiveGridEntry entry, double viewportWidth)
    {
        var avail = Math.Max(220.0, viewportWidth - 12.0);
        var cols = Math.Clamp(
            (int)Math.Floor((avail + entry.HSpacing) / (entry.MinCardWidth + entry.HSpacing)),
            entry.MinCols,
            entry.MaxCols);
        var cardWidth = Math.Floor((avail - entry.HSpacing * (cols - 1)) / cols);
        if (cardWidth < 120) cardWidth = 120;

        foreach (var child in entry.Panel.Children)
        {
            if (child is Border card)
            {
                if (Math.Abs(card.Width - cardWidth) >= 1.0)
                {
                    card.Width = cardWidth;
                }
                if (entry.IsPodcast && card.Tag is Border coverBox)
                {
                    var coverSide = Math.Max(96.0, cardWidth - 22.0);
                    if (Math.Abs(coverBox.Width - coverSide) >= 1.0)
                    {
                        coverBox.Width = coverSide;
                        coverBox.Height = coverSide;
                    }
                }
            }
        }
    }

    private void RenderCurrent()
    {
        if (_mine) RenderMine();
        else RenderDiscover();
    }

    private void RenderDiscover()
    {
        _appendMoreEpisodesAction = null;
        ResultsPanel.Children.Clear();
        _responsiveGrids.Clear();

        var showSourcesGuide = _radioSourcesLoaded && _radioSources.Count == 0 && _stations.Count == 0;
        if (showSourcesGuide)
        {
            ResultsPanel.Children.Add(BuildNoRadioSourcesGuideCard());
        }

        AddSectionGrid(LocalizationService.Get("Live radio"),
            _stations.Select<RadioStationDto, Func<UIElement>>(station => () => BuildLiveStationCard(station, removable: false)).ToList(),
            horizontalSpacing: 12, verticalSpacing: 12, minCardWidth: 280, minCols: 1, maxCols: 4, isPodcast: false);
        AddSectionGrid(LocalizationService.Get("Podcasts"),
            _podcasts.Select<PodcastShowDto, Func<UIElement>>(show => () => BuildPodcastCard(show)).ToList(),
            horizontalSpacing: 14, verticalSpacing: 14, minCardWidth: 162, minCols: 2, maxCols: 7, isPodcast: true);
        var empty = !showSourcesGuide && _stations.Count == 0 && _podcasts.Count == 0;
        EmptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (empty) EmptyText.Text = LocalizationService.Get("No radio content found");
    }

    private Border BuildNoRadioSourcesGuideCard()
    {
        var card = new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = CardSurfaceBrush(),
            BorderBrush = CardBorderBrush(),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(20, 18, 20, 18),
            Margin = new Thickness(0, 4, 0, 8),
        };
        var stack = new StackPanel { Spacing = 10 };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleRow.Children.Add(new FontIcon
        {
            Glyph = "\uE774",
            FontSize = 16,
            Foreground = (Brush)Application.Current.Resources["AccentBrush"],
            VerticalAlignment = VerticalAlignment.Center,
        });
        titleRow.Children.Add(new TextBlock
        {
            Text = LocalizationService.IsChinese ? "尚未配置在线电台目录源" : "No online radio sources configured",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        });
        stack.Children.Add(titleRow);

        stack.Children.Add(new TextBlock
        {
            Text = LocalizationService.IsChinese
                ? "Aurora Music 默认不内置任何第三方电台源。请添加公网 HTTPS 电台目录源（支持 Radio Browser API、JSON 清单、M3U/M3U8、PLS），或导入本地播放列表文件以发现与收听网络电台。"
                : "Aurora Music ships with zero built-in third-party radio directories. Add a public HTTPS radio source (Radio Browser API, JSON list, M3U/M3U8, or PLS) or import a local playlist file to discover live stations.",
            FontSize = 12.5,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            TextWrapping = TextWrapping.Wrap,
        });

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 4, 0, 0) };
        var manageBtn = new Button
        {
            Content = LocalizationService.IsChinese ? "添加 / 管理电台源" : "Manage radio sources",
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 6, 14, 6),
            Background = (Brush)Application.Current.Resources["AccentBrush"],
            Foreground = (Brush)Application.Current.Resources["OnAccentBrush"],
            BorderThickness = new Thickness(0),
        };
        manageBtn.Click += async (_, _) => await ShowRadioSourcesDialogAsync();

        var importBtn = new Button
        {
            Content = LocalizationService.IsChinese ? "导入本地播放列表 (.m3u/.pls/.json)" : "Import local playlist (.m3u/.pls/.json)",
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 6, 14, 6),
        };
        importBtn.Click += async (_, _) => await ImportLocalRadioFileAsync();

        var addSingleBtn = new Button
        {
            Content = LocalizationService.IsChinese ? "手动添加单台" : "Add station manually",
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 6, 14, 6),
        };
        addSingleBtn.Click += async (_, _) => await ShowAddStationDialogAsync();

        actions.Children.Add(manageBtn);
        actions.Children.Add(importBtn);
        actions.Children.Add(addSingleBtn);
        stack.Children.Add(actions);
        card.Child = stack;
        return card;
    }

    private void RenderMine()
    {
        _appendMoreEpisodesAction = null;
        ResultsPanel.Children.Clear();
        _responsiveGrids.Clear();
        var query = SearchBox.Text.Trim();
        var stations = string.IsNullOrEmpty(query)
            ? _stations
            : _stations.Where(s =>
                s.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.Tags.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        var podcasts = string.IsNullOrEmpty(query)
            ? _podcasts
            : _podcasts.Where(p =>
                p.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Author.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        AddSectionGrid(LocalizationService.Get("My radio"),
            stations.Select<RadioStationDto, Func<UIElement>>(station => () => BuildLiveStationCard(station, removable: true)).ToList(),
            horizontalSpacing: 12, verticalSpacing: 12, minCardWidth: 280, minCols: 1, maxCols: 4, isPodcast: false);
        AddSectionGrid(LocalizationService.Get("Saved podcasts"),
            podcasts.Select<PodcastShowDto, Func<UIElement>>(show => () => BuildPodcastCard(show)).ToList(),
            horizontalSpacing: 14, verticalSpacing: 14, minCardWidth: 162, minCols: 2, maxCols: 7, isPodcast: true);
        var empty = stations.Count == 0 && podcasts.Count == 0;
        EmptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        if (empty)
        {
            EmptyText.Text = string.IsNullOrEmpty(query)
                ? LocalizationService.Get("No saved radio yet")
                : LocalizationService.Get("No radio content found");
        }
    }

    private void AddSectionGrid(
        string title,
        IReadOnlyList<Func<UIElement>> itemFactories,
        double horizontalSpacing,
        double verticalSpacing,
        double minCardWidth,
        int minCols,
        int maxCols,
        bool isPodcast)
    {
        if (itemFactories.Count == 0) return;
        var section = new StackPanel { Spacing = 8 };
        section.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)Application.Current.Resources["SectionTitleStyle"],
            Margin = new Thickness(2, 6, 0, 0),
        });
        var wrap = new WrapPanel
        {
            HorizontalSpacing = horizontalSpacing,
            VerticalSpacing = verticalSpacing,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        section.Children.Add(wrap);
        var entry = new ResponsiveGridEntry(wrap, minCardWidth, horizontalSpacing, minCols, maxCols, isPodcast);
        _responsiveGrids.Add(entry);

        var rendered = 0;
        Button? moreBtn = null;
        void AppendBatch()
        {
            if (moreBtn is not null)
            {
                section.Children.Remove(moreBtn);
                moreBtn = null;
            }
            var end = Math.Min(itemFactories.Count, rendered + RadioGridBatchSize);
            for (var i = rendered; i < end; i++)
            {
                wrap.Children.Add(itemFactories[i]());
            }
            rendered = end;
            var viewportW = ResultsScroll.ViewportWidth > 40
                ? ResultsScroll.ViewportWidth
                : (ResultsScroll.ActualWidth > 40 ? ResultsScroll.ActualWidth : _lastRadioGridWidth);
            if (viewportW > 40)
            {
                ApplyResponsiveGridWidth(entry, viewportW);
            }
            if (rendered < itemFactories.Count)
            {
                var btn = new Button
                {
                    Content = LocalizationService.IsChinese
                        ? $"加载更多（已显示 {rendered} / {itemFactories.Count}）"
                        : $"Load more ({rendered} / {itemFactories.Count})",
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(14, 6, 14, 6),
                    CornerRadius = new CornerRadius(8),
                    FontSize = 12.5,
                };
                btn.Click += (_, _) => AppendBatch();
                moreBtn = btn;
                section.Children.Add(btn);
            }
        }

        AppendBatch();
        ResultsPanel.Children.Add(section);
    }

    private Border BuildLiveStationCard(RadioStationDto station, bool removable)
    {
        var dark = ActualTheme == ElementTheme.Dark;
        var isSaved = _savedStationUrls.Contains(station.Url.Trim());

        var cardBorder = new Border
        {
            Width = 286,
            CornerRadius = new CornerRadius(12),
            Background = CardSurfaceBrush(),
            BorderBrush = CardBorderBrush(),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8, 8, 8),
        };

        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var cover = MakeCover(station.ArtworkUrl, 48, 10, "\uE7F4");
        Grid.SetColumn(cover, 0);
        grid.Children.Add(cover);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        var titleText = new TextBlock
        {
            Text = station.Name,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTipService.SetToolTip(titleText, station.Name);
        info.Children.Add(titleText);

        var metaParts = new[] { station.Tags, station.Codec, station.Bitrate > 0 ? $"{station.Bitrate}k" : "" }
            .Where(v => !string.IsNullOrWhiteSpace(v)).Take(2);
        var meta = string.Join(" · ", metaParts);
        info.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(meta) ? LocalizationService.Get("Live radio") : meta,
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(info, 1);
        grid.Children.Add(info);

        // Compact green-dot LIVE badge
        var liveBadge = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(7, 3, 7, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Background = dark
                ? new SolidColorBrush(Color.FromArgb(36, 34, 197, 94))
                : new SolidColorBrush(Color.FromArgb(26, 22, 163, 74)),
        };
        var liveRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        liveRow.Children.Add(new Border
        {
            Width = 6,
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = new SolidColorBrush(Color.FromArgb(255, 34, 197, 94)),
            VerticalAlignment = VerticalAlignment.Center,
        });
        liveRow.Children.Add(new TextBlock
        {
            Text = LocalizationService.Get("Live now"),
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = dark
                ? new SolidColorBrush(Color.FromArgb(255, 110, 231, 183))
                : new SolidColorBrush(Color.FromArgb(255, 21, 128, 61)),
            VerticalAlignment = VerticalAlignment.Center,
        });
        liveBadge.Child = liveRow;
        Grid.SetColumn(liveBadge, 2);
        grid.Children.Add(liveBadge);

        // Save / remove heart button
        var heartIcon = new FontIcon
        {
            Glyph = isSaved ? "\uEB52" : "\uEB51",
            FontSize = 12.5,
            Foreground = isSaved
                ? (Brush)Application.Current.Resources["AccentBrush"]
                : (Brush)Application.Current.Resources["MutedBrush"],
        };
        var favBtn = new Button
        {
            Content = heartIcon,
            Width = 28,
            Height = 28,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(favBtn, isSaved ? LocalizationService.Get("Unfavorite") : (LocalizationService.IsChinese ? "收藏到我的电台" : "Save to My radio"));
        favBtn.Click += async (_, _) =>
        {
            if (_backend is null) return;
            try
            {
                if (_savedStationUrls.Contains(station.Url.Trim()))
                {
                    await _backend.RemoveRadioStationAsync(station);
                    _savedStationUrls.Remove(station.Url.Trim());
                    heartIcon.Glyph = "\uEB51";
                    heartIcon.Foreground = (Brush)Application.Current.Resources["MutedBrush"];
                    _cache.Remove("mine");
                    _ = ShowToastAsync(LocalizationService.IsChinese ? $"已移除「{station.Name}」" : $"Removed {station.Name}");
                    if (_mine) await LoadAsync(true);
                }
                else
                {
                    await _backend.AddRadioStationAsync(station.Name, station.Url, station.ArtworkUrl);
                    _savedStationUrls.Add(station.Url.Trim());
                    heartIcon.Glyph = "\uEB52";
                    heartIcon.Foreground = (Brush)Application.Current.Resources["AccentBrush"];
                    _cache.Remove("mine");
                    _ = ShowToastAsync(LocalizationService.IsChinese ? $"已收藏到我的电台：{station.Name}" : $"Saved {station.Name}");
                }
            }
            catch (Exception ex)
            {
                _ = ShowToastAsync((LocalizationService.IsChinese ? "操作失败：" : "Failed: ") + ex.Message);
            }
        };
        Grid.SetColumn(favBtn, 3);
        grid.Children.Add(favBtn);

        var clickHost = new Button
        {
            Content = grid,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        clickHost.Click += async (_, _) =>
        {
            if (_backend is null) return;
            if (string.IsNullOrWhiteSpace(station.Url))
            {
                _ = ShowToastAsync(LocalizationService.IsChinese ? "该电台暂无可用流地址" : "Station stream unavailable");
                return;
            }
            try
            {
                await _backend.PlayRadioAsync(station.Id, station.Name, station.Tags, station.Homepage,
                    station.Url, "radio-browser", station.ArtworkUrl);
                _ = ShowToastAsync((LocalizationService.IsChinese ? "正在播放：" : "Playing: ") + station.Name);
            }
            catch (Exception ex)
            {
                _ = ShowToastAsync((LocalizationService.Get("Playback failed: ")) + ex.Message);
            }
        };

        if (removable)
        {
            var menu = ThemedDialogs.ApplyFlyoutTheme(new MenuFlyout());
            var remove = new MenuFlyoutItem { Text = LocalizationService.Get("Remove station") };
            remove.Click += async (_, _) =>
            {
                if (_backend is null) return;
                try
                {
                    await _backend.RemoveRadioStationAsync(station);
                    _savedStationUrls.Remove(station.Url.Trim());
                    _cache.Remove("mine");
                    await LoadAsync(true);
                    _ = ShowToastAsync(LocalizationService.IsChinese ? $"已移除「{station.Name}」" : $"Removed {station.Name}");
                }
                catch (Exception ex) { _ = ShowToastAsync(ex.Message); }
            };
            menu.Items.Add(remove);
            clickHost.ContextFlyout = menu;
        }

        cardBorder.Child = clickHost;
        return cardBorder;
    }

    private Border BuildPodcastCard(PodcastShowDto show)
    {
        var isSaved = _savedPodcastIds.Contains(show.Id);
        var cardBorder = new Border
        {
            Width = 166,
            CornerRadius = new CornerRadius(14),
            Background = CardSurfaceBrush(),
            BorderBrush = CardBorderBrush(),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
        };

        var stack = new StackPanel { Spacing = 6 };
        var cover = MakeCover(show.ArtworkUrl, 144, 10, "\uE720");
        cardBorder.Tag = cover;
        stack.Children.Add(cover);

        var title = new TextBlock
        {
            Text = show.Title,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTipService.SetToolTip(title, show.Title);
        stack.Children.Add(title);

        var epUnit = LocalizationService.IsChinese ? " 集" : " eps";
        var subText = string.IsNullOrWhiteSpace(show.Author)
            ? (show.EpisodeCount > 0 ? $"{show.EpisodeCount}{epUnit}" : LocalizationService.Get("Podcasts"))
            : (show.EpisodeCount > 0 ? $"{show.Author} · {show.EpisodeCount}{epUnit}" : show.Author);
        var subtitle = new TextBlock
        {
            Text = subText,
            FontSize = 11.5,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTipService.SetToolTip(subtitle, subText);
        stack.Children.Add(subtitle);

        var clickHost = new Button
        {
            Content = stack,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        var menu = ThemedDialogs.ApplyFlyoutTheme(new MenuFlyout());
        var favorite = new MenuFlyoutItem
        {
            Text = isSaved
                ? LocalizationService.Get("Unfavorite")
                : (LocalizationService.IsChinese ? "收藏播客" : "Save podcast"),
        };
        favorite.Click += async (_, _) =>
        {
            if (_backend is null) return;
            try
            {
                await _backend.ToggleFavoritePodcastAsync(show);
                if (!_savedPodcastIds.Remove(show.Id)) _savedPodcastIds.Add(show.Id);
                _cache.Remove("mine");
                _ = ShowToastAsync(_savedPodcastIds.Contains(show.Id)
                    ? (LocalizationService.IsChinese ? $"已收藏播客「{show.Title}」" : $"Saved {show.Title}")
                    : (LocalizationService.IsChinese ? $"已取消收藏「{show.Title}」" : $"Removed {show.Title}"));
                if (_mine) await LoadAsync(true);
            }
            catch (Exception ex) { _ = ShowToastAsync(ex.Message); }
        };
        menu.Items.Add(favorite);
        clickHost.ContextFlyout = menu;
        clickHost.Click += async (_, _) => await OpenPodcastAsync(show);

        cardBorder.Child = clickHost;
        return cardBorder;
    }

    private async Task OpenPodcastAsync(PodcastShowDto show)
    {
        if (_backend is null) return;
        _openShow = show;
        ShowBusy(true);
        try
        {
            var payload = await _backend.RequestRadioEpisodesAsync(show);
            if (_openShow?.Id != show.Id) return;
            ResultsPanel.Children.Clear();

            var headerBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 0, 0, 8) };
            var back = new Button
            {
                Content = "← " + LocalizationService.Get("Back to podcasts"),
                CornerRadius = new CornerRadius(8),
            };
            back.Click += (_, _) => TryGoBack();
            headerBar.Children.Add(back);

            var favBtn = new Button
            {
                Content = _savedPodcastIds.Contains(show.Id)
                    ? LocalizationService.Get("Unfavorite")
                    : (LocalizationService.IsChinese ? "收藏播客" : "Save podcast"),
                CornerRadius = new CornerRadius(8),
            };
            favBtn.Click += async (_, _) =>
            {
                try
                {
                    await _backend.ToggleFavoritePodcastAsync(show);
                    if (!_savedPodcastIds.Remove(show.Id)) _savedPodcastIds.Add(show.Id);
                    favBtn.Content = _savedPodcastIds.Contains(show.Id)
                        ? LocalizationService.Get("Unfavorite")
                        : (LocalizationService.IsChinese ? "收藏播客" : "Save podcast");
                    _cache.Remove("mine");
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("RadioView.ToggleFavoritePodcast", ex.Message);
                }
            };
            headerBar.Children.Add(favBtn);
            ResultsPanel.Children.Add(headerBar);

            var showHeader = new Grid { ColumnSpacing = 14, Margin = new Thickness(0, 0, 0, 10) };
            showHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            showHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var showCover = MakeCover(show.ArtworkUrl, 72, 12, "\uE720");
            showHeader.Children.Add(showCover);
            var showMeta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 4 };
            showMeta.Children.Add(new TextBlock
            {
                Text = show.Title,
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            });
            showMeta.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(show.Author)
                    ? $"{payload.Episodes.Count}" + (LocalizationService.IsChinese ? " 集" : " episodes")
                    : $"{show.Author} · {payload.Episodes.Count}" + (LocalizationService.IsChinese ? " 集" : " episodes"),
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            });
            Grid.SetColumn(showMeta, 1);
            showHeader.Children.Add(showMeta);
            ResultsPanel.Children.Add(showHeader);

            if (payload.Episodes.Count == 0)
            {
                ResultsPanel.Children.Add(new TextBlock
                {
                    Text = LocalizationService.IsChinese ? "这个播客暂时没有可播放的单集。" : "No playable episodes available.",
                    FontSize = 12.5,
                    Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                });
            }

            var episodes = payload.Episodes;
            var renderedEpisodes = 0;
            Button? moreEpisodesBtn = null;

            void AppendEpisodeBatch()
            {
                if (moreEpisodesBtn is not null)
                {
                    ResultsPanel.Children.Remove(moreEpisodesBtn);
                    moreEpisodesBtn = null;
                }
                var end = Math.Min(episodes.Count, renderedEpisodes + EpisodeBatchSize);
                for (var i = renderedEpisodes; i < end; i++)
                {
                    var episode = episodes[i];
                    var rowBorder = new Border
                    {
                        CornerRadius = new CornerRadius(10),
                        Background = CardSurfaceBrush(),
                        BorderBrush = CardBorderBrush(),
                        BorderThickness = new Thickness(1),
                        Padding = new Thickness(12, 9, 12, 9),
                    };
                    var row = new Button
                    {
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Padding = new Thickness(0),
                        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                        BorderThickness = new Thickness(0),
                    };
                    var rowGrid = new Grid { ColumnSpacing = 12 };
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var text = new TextBlock
                    {
                        Text = episode.Title,
                        FontSize = 13.5,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxLines = 1,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    ToolTipService.SetToolTip(text, episode.Title);
                    rowGrid.Children.Add(text);

                    if (episode.DurationMs > 0)
                    {
                        var ts = TimeSpan.FromMilliseconds(episode.DurationMs);
                        var dur = new TextBlock
                        {
                            Text = ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}" : $"{ts.Minutes:00}:{ts.Seconds:00}",
                            FontSize = 12,
                            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                            VerticalAlignment = VerticalAlignment.Center,
                        };
                        Grid.SetColumn(dur, 1);
                        rowGrid.Children.Add(dur);
                    }

                    row.Content = rowGrid;
                    row.Click += async (_, _) =>
                    {
                        try
                        {
                            await _backend.PlayRadioAsync(episode.Id, episode.Title, show.Author, show.Title,
                                episode.AudioUrl, "podcast", string.IsNullOrWhiteSpace(episode.ArtworkUrl) ? show.ArtworkUrl : episode.ArtworkUrl);
                            _ = ShowToastAsync((LocalizationService.IsChinese ? "正在播放：" : "Playing: ") + episode.Title);
                        }
                        catch (Exception ex)
                        {
                            _ = ShowToastAsync((LocalizationService.Get("Playback failed: ")) + ex.Message);
                        }
                    };
                    rowBorder.Child = row;
                    ResultsPanel.Children.Add(rowBorder);
                }
                renderedEpisodes = end;
                if (renderedEpisodes < episodes.Count)
                {
                    var btn = new Button
                    {
                        Content = LocalizationService.IsChinese
                            ? $"加载更多单集（已显示 {renderedEpisodes} / {episodes.Count}）"
                            : $"Load more episodes ({renderedEpisodes} / {episodes.Count})",
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Margin = new Thickness(0, 8, 0, 12),
                        Padding = new Thickness(18, 6, 18, 6),
                        CornerRadius = new CornerRadius(8),
                        FontSize = 12.5,
                    };
                    btn.Click += (_, _) => AppendEpisodeBatch();
                    moreEpisodesBtn = btn;
                    ResultsPanel.Children.Add(btn);
                    _appendMoreEpisodesAction = AppendEpisodeBatch;
                }
                else
                {
                    _appendMoreEpisodesAction = null;
                }
            }

            AppendEpisodeBatch();
            EmptyText.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            RenderError(ex.Message);
        }
        finally
        {
            ShowBusy(false);
        }
    }

    private static Border MakeCover(string url, double size, double radius, string fallbackGlyph)
    {
        var grid = new Grid();
        var placeholder = new FontIcon
        {
            Glyph = fallbackGlyph,
            FontSize = size * 0.38,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
        };
        grid.Children.Add(placeholder);

        var clean = ArtworkLoader.NormalizeRemoteUrl(url);
        if (clean is not null)
        {
            var img = new Image
            {
                Stretch = Stretch.UniformToFill,
                Width = size,
                Height = size,
            };
            grid.Children.Add(img);
            _ = LoadRadioCoverAsync(img, placeholder, clean, (int)Math.Ceiling(size * 1.5));
        }

        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(radius),
            Background = new SolidColorBrush(Color.FromArgb(0x28, 0x7A, 0x8F, 0xA8)),
            Child = grid,
        };
    }

    private static async Task LoadRadioCoverAsync(Image img, FontIcon placeholder, string url, int decodeWidth)
    {
        try
        {
            var bmp = await ArtworkLoader.LoadRemoteAsync(url, decodeWidth);
            if (bmp is not null)
            {
                img.Source = bmp;
                placeholder.Visibility = Visibility.Collapsed;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("RadioView.LoadRadioCoverAsync", ex.Message);
        }
    }

    private void RenderError(string message)
    {
        ResultsPanel.Children.Clear();
        EmptyText.Text = (LocalizationService.IsChinese ? "加载失败：" : "Load failed: ") + message;
        EmptyText.Visibility = Visibility.Visible;
    }

    private async Task ShowToastAsync(string message)
    {
        var seq = ++_toastSeq;
        ToastText.Text = message;
        ToastBanner.Visibility = Visibility.Visible;
        try
        {
            await Task.Delay(2600);
            if (seq == _toastSeq) ToastBanner.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex) { AppLogger.Diag("RadioView.ShowToast", ex.Message); }
    }

    private async void DiscoverTab_Click(object sender, RoutedEventArgs e)
    {
        if (!_mine && _openShow is null) return;
        _mine = false;
        _openShow = null;
        UpdateTabStyles();
        BuildCategories();
        PrepareLoad();
        try { await LoadAsync(); }
        catch (Exception ex) { AppLogger.Error("RadioView.DiscoverTab_Click", "Load discover failed", ex); }
    }

    private async void MineTab_Click(object sender, RoutedEventArgs e)
    {
        if (_mine && _openShow is null) return;
        _mine = true;
        _openShow = null;
        UpdateTabStyles();
        CategoryScroll.Visibility = Visibility.Collapsed;
        PrepareLoad();
        try { await LoadAsync(); }
        catch (Exception ex) { AppLogger.Error("RadioView.MineTab_Click", "Load mine failed", ex); }
    }

    private async void Search_Click(object sender, RoutedEventArgs e)
    {
        _openShow = null;
        if (_mine)
        {
            RenderMine();
            return;
        }
        PrepareLoad();
        try { await LoadAsync(true); }
        catch (Exception ex) { AppLogger.Error("RadioView.Search_Click", "Radio search failed", ex); }
    }

    private async void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_mine)
        {
            if (_openShow is null) RenderMine();
            return;
        }
        if (string.IsNullOrWhiteSpace(SearchBox.Text) && _openShow is null)
        {
            try { await LoadAsync(); }
            catch (Exception ex) { AppLogger.Error("RadioView.SearchBox_TextChanged", "Reload failed", ex); }
        }
    }

    private async void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter) return;
        e.Handled = true;
        _openShow = null;
        if (_mine)
        {
            RenderMine();
            return;
        }
        PrepareLoad();
        try { await LoadAsync(true); }
        catch (Exception ex) { AppLogger.Error("RadioView.SearchBox_KeyDown", "Radio search failed", ex); }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _openShow = null;
        PrepareLoad();
        try { await LoadAsync(true); }
        catch (Exception ex) { AppLogger.Error("RadioView.Refresh_Click", "Radio refresh failed", ex); }
    }

    private async void Sources_Click(object sender, RoutedEventArgs e)
    {
        try { await ShowRadioSourcesDialogAsync(); }
        catch (Exception ex) { AppLogger.Error("RadioView.Sources_Click", "Radio sources dialog failed", ex); }
    }

    private async void Add_Click(object sender, RoutedEventArgs e)
    {
        try { await ShowAddStationDialogAsync(); }
        catch (Exception ex) { AppLogger.Error("RadioView.Add_Click", "Add station dialog failed", ex); }
    }

    private async Task ShowAddStationDialogAsync()
    {
        if (_backend is null || XamlRoot is null) return;
        var name = new TextBox
        {
            Header = LocalizationService.Get("Station name"),
            PlaceholderText = LocalizationService.IsChinese ? "例如：城市爵士" : "e.g. City Jazz",
            CornerRadius = new CornerRadius(8),
        };
        var url = new TextBox
        {
            Header = LocalizationService.IsChinese ? "直播流地址 (HTTPS)" : "Stream URL (HTTPS)",
            PlaceholderText = "https://radio.example.com/live.mp3",
            CornerRadius = new CornerRadius(8),
        };
        var artwork = new TextBox
        {
            Header = LocalizationService.IsChinese ? "封面地址（可选，HTTPS）" : "Cover URL (optional, HTTPS)",
            PlaceholderText = "https://radio.example.com/cover.jpg",
            CornerRadius = new CornerRadius(8),
        };
        var statusText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["DangerBrush"],
            Visibility = Visibility.Collapsed,
        };
        var panel = new StackPanel { Width = 380, Spacing = 10 };
        panel.Children.Add(name);
        panel.Children.Add(url);
        panel.Children.Add(artwork);
        panel.Children.Add(statusText);

        var added = false;
        var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
        {
            Title = LocalizationService.Get("Add radio station"),
            Content = panel,
            PrimaryButtonText = LocalizationService.Get("Save"),
            CloseButtonText = LocalizationService.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        }, XamlRoot);

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var stationName = name.Text.Trim();
            var streamUrl = url.Text.Trim();
            if (string.IsNullOrWhiteSpace(stationName) || string.IsNullOrWhiteSpace(streamUrl))
            {
                args.Cancel = true;
                statusText.Text = LocalizationService.IsChinese
                    ? "请填写电台名称与公网 HTTPS 直播流地址"
                    : "Please enter both station name and public HTTPS stream URL";
                statusText.Visibility = Visibility.Visible;
                return;
            }
            var deferral = args.GetDeferral();
            try
            {
                await _backend.AddRadioStationAsync(stationName, streamUrl, artwork.Text.Trim());
                added = true;
            }
            catch (Exception ex)
            {
                args.Cancel = true;
                statusText.Text = ex.Message;
                statusText.Visibility = Visibility.Visible;
            }
            finally
            {
                deferral.Complete();
            }
        };

        await ThemedDialogs.ShowSafeAsync(dialog, XamlRoot, applyTheme: false, context: "RadioView.AddStation");
        if (!added) return;
        _cache.Remove("mine");
        _mine = true;
        _openShow = null;
        UpdateTabStyles();
        CategoryScroll.Visibility = Visibility.Collapsed;
        PrepareLoad();
        await LoadAsync(true);
        _ = ShowToastAsync(LocalizationService.IsChinese ? $"已添加电台「{name.Text.Trim()}」" : $"Added {name.Text.Trim()}");
    }

    private async Task ImportLocalRadioFileAsync()
    {
        if (_backend is null) return;
        var mainWin = Aurora.WinUI.App.Main;
        if (mainWin is null) return;
        try
        {
            var picker = new FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(mainWin));
            picker.FileTypeFilter.Add(".m3u");
            picker.FileTypeFilter.Add(".m3u8");
            picker.FileTypeFilter.Add(".pls");
            picker.FileTypeFilter.Add(".json");
            var file = await picker.PickSingleFileAsync();
            if (file is null || string.IsNullOrWhiteSpace(file.Path)) return;

            var payload = await _backend.ImportRadioFileAsync(file.Path);
            _cache.Remove("mine");
            _mine = true;
            _openShow = null;
            UpdateTabStyles();
            CategoryScroll.Visibility = Visibility.Collapsed;
            PrepareLoad();
            await LoadAsync(true);
            _ = ShowToastAsync(LocalizationService.IsChinese
                ? $"已导入 {payload.ImportedCount} 个电台到「我的电台」"
                : $"Imported {payload.ImportedCount} station(s) to My radio");
        }
        catch (Exception ex)
        {
            AppLogger.Warn("RadioView.ImportLocalRadioFileAsync", ex.Message, ex);
            _ = ShowToastAsync((LocalizationService.IsChinese ? "导入失败：" : "Import failed: ") + ex.Message);
        }
    }

    private async Task ShowRadioSourcesDialogAsync()
    {
        if (_backend is null || XamlRoot is null) return;
        try
        {
            _radioSources = await _backend.RequestRadioSourcesAsync();
            _radioSourcesLoaded = true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("RadioView.LoadSources", ex.Message);
        }

        var sourcesChanged = false;
        var listHost = new StackPanel { Spacing = 6 };
        var statusText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };

        void RebuildSourcesList()
        {
            listHost.Children.Clear();
            if (_radioSources.Count == 0)
            {
                listHost.Children.Add(new TextBlock
                {
                    Text = LocalizationService.IsChinese
                        ? "当前未配置在线电台源。可在下方添加公网 HTTPS 电台源或导入本地文件。"
                        : "No online radio sources configured yet. Add an HTTPS source below or import a local file.",
                    FontSize = 12,
                    Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                    TextWrapping = TextWrapping.Wrap,
                });
                return;
            }
            foreach (var src in _radioSources)
            {
                var captured = src;
                var itemCard = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 8, 10, 8),
                    Background = CardSurfaceBrush(),
                    BorderBrush = CardBorderBrush(),
                    BorderThickness = new Thickness(1),
                };
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var meta = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                meta.Children.Add(new TextBlock
                {
                    Text = $"{captured.Name} ({captured.Type})",
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    MaxLines = 1,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                meta.Children.Add(new TextBlock
                {
                    Text = captured.Url,
                    FontSize = 11,
                    Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                    MaxLines = 1,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                row.Children.Add(meta);

                var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                var toggle = new ToggleSwitch
                {
                    IsOn = captured.Enabled,
                    OnContent = "",
                    OffContent = "",
                    MinWidth = 0,
                };
                toggle.Toggled += async (_, _) =>
                {
                    if (_backend is null) return;
                    try
                    {
                        _radioSources = await _backend.ToggleRadioSourceAsync(captured.Id, toggle.IsOn);
                        sourcesChanged = true;
                    }
                    catch (Exception ex)
                    {
                        statusText.Text = ex.Message;
                        statusText.Foreground = (Brush)Application.Current.Resources["DangerBrush"];
                        statusText.Visibility = Visibility.Visible;
                    }
                };
                btns.Children.Add(toggle);

                var testBtn = new Button
                {
                    Content = new FontIcon { Glyph = "\uE9D9", FontSize = 12 },
                    Padding = new Thickness(7, 6, 7, 6),
                    CornerRadius = new CornerRadius(6),
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    BorderThickness = new Thickness(0),
                };
                ThemedDialogs.SetToolTip(testBtn, LocalizationService.IsChinese ? "测试连接" : "Test source");
                testBtn.Click += async (_, _) =>
                {
                    if (_backend is null) return;
                    testBtn.IsEnabled = false;
                    statusText.Text = LocalizationService.IsChinese ? "正在测试电台源…" : "Testing radio source…";
                    statusText.Foreground = (Brush)Application.Current.Resources["MutedBrush"];
                    statusText.Visibility = Visibility.Visible;
                    try
                    {
                        var (ok, msg) = await _backend.TestRadioSourceAsync(captured.Name, captured.Url, captured.Type);
                        statusText.Text = $"{captured.Name}: {msg}";
                        statusText.Foreground = (Brush)Application.Current.Resources[ok ? "OkBrush" : "DangerBrush"];
                    }
                    catch (Exception ex)
                    {
                        statusText.Text = ex.Message;
                        statusText.Foreground = (Brush)Application.Current.Resources["DangerBrush"];
                    }
                    finally
                    {
                        testBtn.IsEnabled = true;
                    }
                };
                btns.Children.Add(testBtn);

                var delBtn = new Button
                {
                    Content = new FontIcon { Glyph = "\uE74D", FontSize = 12 },
                    Padding = new Thickness(7, 6, 7, 6),
                    CornerRadius = new CornerRadius(6),
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    Foreground = (Brush)Application.Current.Resources["DangerBrush"],
                };
                ThemedDialogs.SetToolTip(delBtn, LocalizationService.IsChinese ? "移除电台源" : "Remove source");
                delBtn.Click += async (_, _) =>
                {
                    if (_backend is null) return;
                    try
                    {
                        _radioSources = await _backend.RemoveRadioSourceAsync(captured.Id);
                        sourcesChanged = true;
                        RebuildSourcesList();
                    }
                    catch (Exception ex)
                    {
                        statusText.Text = ex.Message;
                        statusText.Foreground = (Brush)Application.Current.Resources["DangerBrush"];
                        statusText.Visibility = Visibility.Visible;
                    }
                };
                btns.Children.Add(delBtn);

                Grid.SetColumn(btns, 1);
                row.Children.Add(btns);
                itemCard.Child = row;
                listHost.Children.Add(itemCard);
            }
        }

        RebuildSourcesList();

        var nameBox = new TextBox
        {
            PlaceholderText = LocalizationService.IsChinese ? "电台源名称（如：自建电台目录）" : "Radio source name",
            CornerRadius = new CornerRadius(8),
        };
        var typeCombo = ThemedDialogs.ThemeCombo(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch });
        foreach (var (label, val) in new[]
                 {
                     (LocalizationService.IsChinese ? "Radio Browser 兼容 API" : "Radio Browser API", "RADIO_BROWSER_API"),
                     (LocalizationService.IsChinese ? "JSON 电台清单" : "JSON Station List", "JSON_LIST"),
                     (LocalizationService.IsChinese ? "M3U / M3U8 播放列表" : "M3U / M3U8 Playlist", "M3U_PLAYLIST"),
                     (LocalizationService.IsChinese ? "PLS 播放列表" : "PLS Playlist", "PLS_PLAYLIST"),
                 })
        {
            typeCombo.Items.Add(new ComboBoxItem { Content = label, Tag = val });
        }
        typeCombo.SelectedIndex = 0;

        var urlBox = new TextBox
        {
            PlaceholderText = "https://radio.example.com",
            CornerRadius = new CornerRadius(8),
        };

        var actionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var testDraftBtn = new Button
        {
            Content = LocalizationService.IsChinese ? "测试地址" : "Test URL",
            CornerRadius = new CornerRadius(8),
        };
        testDraftBtn.Click += async (_, _) =>
        {
            if (_backend is null) return;
            testDraftBtn.IsEnabled = false;
            statusText.Text = LocalizationService.IsChinese ? "正在测试连接…" : "Testing connection…";
            statusText.Foreground = (Brush)Application.Current.Resources["MutedBrush"];
            statusText.Visibility = Visibility.Visible;
            try
            {
                var selType = (typeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "RADIO_BROWSER_API";
                var (ok, msg) = await _backend.TestRadioSourceAsync(nameBox.Text.Trim(), urlBox.Text.Trim(), selType);
                statusText.Text = msg;
                statusText.Foreground = (Brush)Application.Current.Resources[ok ? "OkBrush" : "DangerBrush"];
            }
            catch (Exception ex)
            {
                statusText.Text = ex.Message;
                statusText.Foreground = (Brush)Application.Current.Resources["DangerBrush"];
            }
            finally
            {
                testDraftBtn.IsEnabled = true;
            }
        };

        var addSrcBtn = new Button
        {
            Content = LocalizationService.IsChinese ? "添加电台源" : "Add source",
            CornerRadius = new CornerRadius(8),
            Background = (Brush)Application.Current.Resources["AccentBrush"],
            Foreground = (Brush)Application.Current.Resources["OnAccentBrush"],
            BorderThickness = new Thickness(0),
        };
        addSrcBtn.Click += async (_, _) =>
        {
            if (_backend is null) return;
            addSrcBtn.IsEnabled = false;
            try
            {
                var selType = (typeCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "RADIO_BROWSER_API";
                _radioSources = await _backend.AddRadioSourceAsync(nameBox.Text.Trim(), urlBox.Text.Trim(), selType);
                sourcesChanged = true;
                nameBox.Text = "";
                urlBox.Text = "";
                statusText.Text = LocalizationService.IsChinese ? "已添加电台源" : "Radio source added";
                statusText.Foreground = (Brush)Application.Current.Resources["OkBrush"];
                statusText.Visibility = Visibility.Visible;
                RebuildSourcesList();
            }
            catch (Exception ex)
            {
                statusText.Text = ex.Message;
                statusText.Foreground = (Brush)Application.Current.Resources["DangerBrush"];
                statusText.Visibility = Visibility.Visible;
            }
            finally
            {
                addSrcBtn.IsEnabled = true;
            }
        };

        ContentDialog? activeDialog = null;
        var importFileBtn = new Button
        {
            Content = LocalizationService.IsChinese ? "导入本地文件…" : "Import file…",
            CornerRadius = new CornerRadius(8),
        };
        var triggerImportAfterClose = false;
        importFileBtn.Click += (_, _) =>
        {
            triggerImportAfterClose = true;
            activeDialog?.Hide();
        };

        actionRow.Children.Add(addSrcBtn);
        actionRow.Children.Add(testDraftBtn);
        actionRow.Children.Add(importFileBtn);

        var rootPanel = new StackPanel { Width = 440, Spacing = 10 };
        rootPanel.Children.Add(new ScrollViewer
        {
            MaxHeight = 200,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = listHost,
        });
        rootPanel.Children.Add(new Border
        {
            Height = 1,
            Background = (Brush)Application.Current.Resources["HairlineBrush"],
            Opacity = 0.35,
            Margin = new Thickness(0, 2, 0, 2),
        });
        rootPanel.Children.Add(new TextBlock
        {
            Text = LocalizationService.IsChinese ? "添加公网 HTTPS 电台目录源" : "Add public HTTPS radio source",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
        });
        rootPanel.Children.Add(nameBox);
        rootPanel.Children.Add(typeCombo);
        rootPanel.Children.Add(urlBox);
        rootPanel.Children.Add(actionRow);
        rootPanel.Children.Add(statusText);

        activeDialog = ThemedDialogs.ApplyTheme(new ContentDialog
        {
            Title = LocalizationService.IsChinese ? "电台源管理与播放列表导入" : "Radio Sources & Playlist Import",
            Content = rootPanel,
            CloseButtonText = LocalizationService.IsChinese ? "完成" : "Done",
        }, XamlRoot);

        await ThemedDialogs.ShowSafeAsync(activeDialog, XamlRoot, applyTheme: false, context: "RadioView.Sources");

        if (triggerImportAfterClose)
        {
            await ImportLocalRadioFileAsync();
            return;
        }
        if (sourcesChanged)
        {
            _cache.Clear();
            _openShow = null;
            PrepareLoad();
            await LoadAsync(true);
        }
    }
}
