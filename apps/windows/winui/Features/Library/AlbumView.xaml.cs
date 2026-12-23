using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Aurora.WinUI.Controls;
using Aurora.WinUI.Registry;
using Aurora.WinUI.Services;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace Aurora.WinUI.Views;

/// <summary>Album and artist detail view backed by real tracks; shared SongRow, AlbumCard, and CoverFrame.</summary>
public sealed partial class AlbumView : UserControl, ITrackRatingConsumer
{
    public void ApplyTrackRating(string trackKey, int rating)
    {
        if (string.IsNullOrWhiteSpace(trackKey)) return;
        var clamped = Math.Clamp(rating, 0, 5);
        foreach (var item in _tracks)
        {
            if (string.Equals(item.Key, trackKey, StringComparison.Ordinal)) item.UserRating = clamped;
        }
        foreach (var item in _visibleTracks)
        {
            if (string.Equals(item.Key, trackKey, StringComparison.Ordinal)) item.UserRating = clamped;
        }
    }
    private BackendClient? _backend;
    private CoverCache? _covers;
    private IReadOnlyList<TrackDto> _tracks = Array.Empty<TrackDto>();
    private readonly System.Collections.ObjectModel.ObservableCollection<TrackDto> _visibleTracks = new();
    private readonly Dictionary<SongRow, RowSlot> _rowSlots = new();
    private string _album = "";
    private string _artist = "";
    private string _artistId = "";
    private string _artistSource = "";
    private bool _artistMode;
    private int _artistAlbumCount;
    private const int ArtistAlbumsBatchSize = 24;
    private List<List<TrackDto>> _artistAlbumGroups = new();
    private int _artistAlbumsRenderedCount;
    private Button? _artistAlbumsLoadMoreBtn;
    private int _artistAlbumsGen;
    private CancellationToken _artistAlbumsCt;
    private string _artistBiography = "";
    private bool _artistBioExpanded;
    private bool _artistPhotoApplied;
    private int _loadGeneration;
    private bool _coverLoaded;
    private CancellationTokenSource? _loadCts;
    private string _scope = "all";
    private BackendState? _latestState;
    private string? _matchedCurrentTrackKey;
    private bool _isCurrentPlaying;
    private string _lastMatchTrackKey = "";
    private string _lastMatchTrackId = "";
    private int _lastMatchVersionsCount = -1;
    private int _lastMatchTracksCount = -1;
    private bool _lastMatchPlaying;
    private Button? _playAllButton;
    private RefreshButton? _refreshButton;
    private SpriteVisual? _artistBlurVisual;

    private sealed class RowSlot
    {
        public TrackDto? Track;
        public int Index;
        public long Generation;
    }

    public event Action? BackRequested;
    public event Action<string, string>? AlbumOpened;

    public AlbumView()
    {
        InitializeComponent();
        SongsList.ItemsSource = _visibleTracks;
        ArtistSongsList.ItemsSource = _visibleTracks;
        ArtistRefreshButton.Click += (_, _) => _ = ForceRefreshAsync();
        Loaded += AlbumView_Loaded;
        Unloaded += AlbumView_Unloaded;
        ActualThemeChanged += (_, _) => ApplyArtistChromeTheme();
    }

    private void AlbumView_Loaded(object sender, RoutedEventArgs e)
    {
        if (_artistMode)
        {
            ApplyArtistChromeTheme();
            EnsureArtistBackdropBlur();
        }
        if (!_coverLoaded && !_artistPhotoApplied && _tracks.Count > 0 && _covers is not null)
        {
            var hasCover = _artistMode ? ArtistAvatar.Source is not null : Cover.Source is not null;
            if (!hasCover)
            {
                var gen = Volatile.Read(ref _loadGeneration);
                var ct = EnsureActiveLoadToken();
                _ = LoadCoverWithFallbackAsync(_tracks, gen, ct);
            }
        }
    }

    private void AlbumView_Unloaded(object sender, RoutedEventArgs e)
    {
        CancelPendingLoad();
        DisposeArtistBackdropBlur();
        Loaded -= RestoreScrollOnLoaded;
    }

    private void EnsureArtistBackdropBlur()
    {
        if (!_artistMode || _artistBlurVisual is not null) return;
        try
        {
            var host = ElementCompositionPreview.GetElementVisual(ArtistBackdropBlurHost);
            var compositor = host.Compositor;
            using var factory = compositor.CreateEffectFactory(new GaussianBlurEffect
            {
                BlurAmount = 22f,
                BorderMode = EffectBorderMode.Hard,
                Source = new CompositionEffectSourceParameter("backdrop"),
            });
            var brush = factory.CreateBrush();
            brush.SetSourceParameter("backdrop", compositor.CreateBackdropBrush());
            _artistBlurVisual = compositor.CreateSpriteVisual();
            _artistBlurVisual.RelativeSizeAdjustment = Vector2.One;
            _artistBlurVisual.Brush = brush;
            ElementCompositionPreview.SetElementChildVisual(ArtistBackdropBlurHost, _artistBlurVisual);
        }
        catch (Exception ex)
        {
            AppLogger.Diag("AlbumView.EnsureArtistBackdropBlur", $"Composition blur unavailable: {ex.GetType().Name}: {ex.Message}");
            DisposeArtistBackdropBlur();
        }
    }

    private void DisposeArtistBackdropBlur()
    {
        if (_artistBlurVisual is null) return;
        try
        {
            ElementCompositionPreview.SetElementChildVisual(ArtistBackdropBlurHost, null);
            _artistBlurVisual.Brush?.Dispose();
            _artistBlurVisual.Dispose();
        }
        catch (Exception ex)
        {
            AppLogger.Diag("AlbumView.DisposeArtistBackdropBlur", $"Dispose blur visual failed: {ex.Message}");
        }
        _artistBlurVisual = null;
    }

    private void ApplyArtistChromeTheme()
    {
        var dark = ThemedDialogs.IsAppDark;
        var pageBgColor = dark
            ? Color.FromArgb(255, 22, 27, 38)
            : Color.FromArgb(255, 236, 243, 252);

        ArtistHeroBanner.Background = new SolidColorBrush(dark
            ? Color.FromArgb(255, 28, 34, 48)
            : Color.FromArgb(255, 218, 231, 248));

        // Smooth top-to-bottom fade into page surface so the hero blends naturally without a hard box edge.
        ArtistHeroScrim.Background = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(0, 1),
            GradientStops =
            {
                new GradientStop
                {
                    Offset = 0.0,
                    Color = dark ? Color.FromArgb(92, 14, 18, 28) : Color.FromArgb(80, 240, 246, 254),
                },
                new GradientStop
                {
                    Offset = 0.55,
                    Color = dark ? Color.FromArgb(172, 18, 23, 34) : Color.FromArgb(165, 238, 245, 253),
                },
                new GradientStop
                {
                    Offset = 1.0,
                    Color = Color.FromArgb(245, pageBgColor.R, pageBgColor.G, pageBgColor.B),
                },
            },
        };

        var primaryText = ThemedDialogs.PrimaryTextBrush(dark);
        var secondaryText = ThemedDialogs.SecondaryTextBrush(dark);
        ArtistEyebrowText.Foreground = secondaryText;
        ArtistNameText.Foreground = primaryText;

        // Floating back button
        var glassBg = new SolidColorBrush(dark
            ? Color.FromArgb(128, 20, 25, 36)
            : Color.FromArgb(190, 255, 255, 255));
        var glassHover = new SolidColorBrush(dark
            ? Color.FromArgb(175, 32, 40, 56)
            : Color.FromArgb(230, 255, 255, 255));
        var glassBorder = new SolidColorBrush(dark
            ? Color.FromArgb(64, 255, 255, 255)
            : Color.FromArgb(46, 16, 37, 72));
        ArtistBackButton.Background = glassBg;
        ArtistBackButton.BorderBrush = glassBorder;
        ArtistBackButton.Foreground = primaryText;
        ArtistBackButton.Resources["ButtonBackgroundPointerOver"] = glassHover;
        ArtistBackButton.Resources["ButtonBackgroundPressed"] = glassBg;
        ArtistBackButton.Resources["ButtonForegroundPointerOver"] = primaryText;
        ArtistBackButton.Resources["ButtonForegroundPressed"] = primaryText;
        ArtistBackButton.Resources["ButtonBorderBrushPointerOver"] = glassBorder;

        // Count pills
        var pillBg = new SolidColorBrush(dark
            ? Color.FromArgb(52, 255, 255, 255)
            : Color.FromArgb(32, 16, 37, 72));
        ArtistAlbumPill.Background = pillBg;
        ArtistSongPill.Background = pillBg;
        ArtistAlbumPillText.Foreground = primaryText;
        ArtistSongPillText.Foreground = primaryText;

        // High-contrast primary Play button (deep vivid blue + crisp white text in both Dark and Light)
        var playBg = new SolidColorBrush(dark
            ? Color.FromArgb(255, 37, 99, 235)
            : Color.FromArgb(255, 29, 99, 216));
        var playHover = new SolidColorBrush(dark
            ? Color.FromArgb(255, 59, 130, 246)
            : Color.FromArgb(255, 37, 114, 235));
        var playPress = new SolidColorBrush(dark
            ? Color.FromArgb(255, 29, 78, 216)
            : Color.FromArgb(255, 23, 82, 184));
        var whiteBrush = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255));
        ArtistPlayButton.Background = playBg;
        ArtistPlayButton.Foreground = whiteBrush;
        ArtistPlayButton.Resources["ButtonBackgroundPointerOver"] = playHover;
        ArtistPlayButton.Resources["ButtonBackgroundPressed"] = playPress;
        ArtistPlayButton.Resources["ButtonForegroundPointerOver"] = whiteBrush;
        ArtistPlayButton.Resources["ButtonForegroundPressed"] = whiteBrush;

        // Translucent secondary Shuffle button
        var shufBg = new SolidColorBrush(dark
            ? Color.FromArgb(42, 255, 255, 255)
            : Color.FromArgb(28, 16, 37, 72));
        var shufHover = new SolidColorBrush(dark
            ? Color.FromArgb(66, 255, 255, 255)
            : Color.FromArgb(46, 16, 37, 72));
        var shufPress = new SolidColorBrush(dark
            ? Color.FromArgb(32, 255, 255, 255)
            : Color.FromArgb(22, 16, 37, 72));
        var shufBorder = new SolidColorBrush(dark
            ? Color.FromArgb(68, 255, 255, 255)
            : Color.FromArgb(48, 16, 37, 72));
        ArtistShuffleButton.Background = shufBg;
        ArtistShuffleButton.BorderBrush = shufBorder;
        ArtistShuffleButton.Foreground = primaryText;
        ArtistShuffleIcon.Foreground = primaryText;
        ArtistShuffleLabel.Foreground = primaryText;
        ArtistShuffleButton.Resources["ButtonBackgroundPointerOver"] = shufHover;
        ArtistShuffleButton.Resources["ButtonBackgroundPressed"] = shufPress;
        ArtistShuffleButton.Resources["ButtonForegroundPointerOver"] = primaryText;
        ArtistShuffleButton.Resources["ButtonForegroundPressed"] = primaryText;
        ArtistShuffleButton.Resources["ButtonBorderBrushPointerOver"] = shufBorder;
        ArtistShuffleButton.Resources["ButtonBorderBrushPressed"] = shufBorder;

        // About bio card surface (subtle, no harsh border)
        ArtistBioCard.Background = new SolidColorBrush(dark
            ? Color.FromArgb(145, 32, 39, 54)
            : Color.FromArgb(200, 246, 250, 255));
    }

    public void CancelPending()
    {
        Interlocked.Increment(ref _loadGeneration);
        CancelPendingLoad();
    }

    private CancellationToken EnsureActiveLoadToken()
    {
        if (_loadCts is null || _loadCts.IsCancellationRequested)
        {
            CancelPendingLoad();
            _loadCts = new CancellationTokenSource();
        }
        return _loadCts.Token;
    }

    private void CancelPendingLoad()
    {
        var cts = Interlocked.Exchange(ref _loadCts, null);
        if (cts is null) return;
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
        try { cts.Dispose(); } catch (ObjectDisposedException) { }
    }

    public void Configure(BackendClient backend, string album, string artist, string scope = "all")
    {
        _artistMode = false;
        _scope = string.IsNullOrWhiteSpace(scope) ? "all" : scope;
        _backend = backend;
        _covers = CoverCache.For(backend);
        _album = album;
        _artist = artist;
        _artistId = "";
        _artistSource = "";
        AlbumModeRoot.Visibility = Visibility.Visible;
        ArtistModeRoot.Visibility = Visibility.Collapsed;
        SetupAlbumHeader(album, artist);
        _ = LoadAsync();
    }

    public void ConfigureArtist(BackendClient backend, string artist, string scope = "all", string artistId = "", string source = "")
    {
        _artistMode = true;
        _scope = string.IsNullOrWhiteSpace(scope) ? "all" : scope;
        _backend = backend;
        _covers = CoverCache.For(backend);
        _album = "";
        _artist = artist;
        _artistId = artistId ?? "";
        _artistSource = source ?? "";
        _artistBiography = "";
        _artistBioExpanded = false;
        _artistPhotoApplied = false;
        _artistAlbumCount = 0;

        AlbumModeRoot.Visibility = Visibility.Collapsed;
        ArtistModeRoot.Visibility = Visibility.Visible;
        ArtistNameText.Text = artist;
        ArtistAlbumPill.Visibility = Visibility.Collapsed;
        ArtistSongPillText.Text = "";
        ArtistBioCard.Visibility = Visibility.Collapsed;
        ArtistAlbumsSection.Visibility = Visibility.Collapsed;
        ArtistAlbumsPanel.Children.Clear();
        ArtistSongsSection.Visibility = Visibility.Collapsed;
        _visibleTracks.Clear();
        ArtistEmptyText.Visibility = Visibility.Collapsed;
        ArtistAvatar.Source = null;
        ArtistBackdropImage.Source = null;
        ApplyArtistChromeTheme();
        RefreshArtistLabels();
        if (IsLoaded) EnsureArtistBackdropBlur();
        _ = LoadAsync();
    }

    private void SetupAlbumHeader(string title, string subtitle)
    {
        BackButton.Visibility = Visibility.Visible;
        Header.Title = title;
        Header.Subtitle = subtitle;
        _playAllButton = new Button
        {
            Content = LocalizationService.Get("Play all"),
            CornerRadius = new CornerRadius(8),
        };
        _playAllButton.Click += (_, _) => _ = PlayAsync(0);
        _refreshButton = new RefreshButton();
        _refreshButton.Click += (_, _) => _ = ForceRefreshAsync();
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        actions.Children.Add(_playAllButton);
        actions.Children.Add(_refreshButton);
        Header.Actions = actions;
    }

    private void RefreshArtistLabels()
    {
        ArtistEyebrowText.Text = LocalizationService.Get("Artist");
        ArtistPlayLabel.Text = LocalizationService.Get("Play");
        ArtistShuffleLabel.Text = LocalizationService.Get("Shuffle");
        ArtistBioTitle.Text = LocalizationService.Get("About");
        ArtistAlbumsTitle.Text = LocalizationService.Get("Albums");
        ArtistSongsTitle.Text = LocalizationService.Get("Songs");
        ArtistBioToggleButton.Content = _artistBioExpanded
            ? LocalizationService.Get("Show less")
            : LocalizationService.Get("Show more");
        UpdateArtistStatPills();
    }

    private void UpdateArtistStatPills()
    {
        if (!_artistMode) return;
        if (_artistAlbumCount > 0)
        {
            ArtistAlbumPillText.Text = string.Format(LocalizationService.Get("{0} albums"), _artistAlbumCount);
            ArtistAlbumPill.Visibility = Visibility.Visible;
        }
        else
        {
            ArtistAlbumPill.Visibility = Visibility.Collapsed;
        }
        ArtistSongPillText.Text = string.Format(LocalizationService.Get("{0} songs"), _tracks.Count);
    }

    public void RefreshLocalization()
    {
        if (_artistMode)
        {
            RefreshArtistLabels();
            BuildArtistAlbums(Volatile.Read(ref _loadGeneration), EnsureActiveLoadToken());
            ArtistRefreshButton.RefreshLocalization();
            ArtistLocateCurrentButton.RefreshLocalization();
            return;
        }
        Header.Title = _album;
        Header.Subtitle = _artist;
        CountText.Text = string.Format(LocalizationService.Get("{0} songs"), _tracks.Count);
        if (_playAllButton is not null)
        {
            _playAllButton.Content = LocalizationService.Get("Play all");
        }
        _refreshButton?.RefreshLocalization();
        LocateCurrentButton.RefreshLocalization();
    }

    private async Task ForceRefreshAsync()
    {
        var activeRefresh = _artistMode ? ArtistRefreshButton : _refreshButton;
        if (_backend is null || activeRefresh is null || activeRefresh.IsRefreshing) return;
        activeRefresh.IsRefreshing = true;
        try
        {
            if (_scope is "server" or "all" && _latestState?.Accounts.Any(a => a.Enabled) == true)
            {
                try
                {
                    await _backend.RefreshServerAsync();
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("AlbumView.ForceRefreshAsync.RefreshServer", $"Server refresh failed: {ex.Message}");
                }
            }
            await LoadAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AlbumView.ForceRefreshAsync", $"Refresh failed: {ex.Message}", ex);
        }
        finally
        {
            activeRefresh.IsRefreshing = false;
        }
    }

    private async Task LoadAsync()
    {
        if (_backend is null) return;
        var gen = Interlocked.Increment(ref _loadGeneration);
        _coverLoaded = false;
        _artistPhotoApplied = false;
        Cover.Source = null;
        ArtistAvatar.Source = null;
        ArtistBackdropImage.Source = null;
        CancelPendingLoad();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var ct = cts.Token;

        if (_artistMode)
        {
            ArtistLoadingRing.IsActive = true;
            ArtistEmptyText.Visibility = Visibility.Collapsed;
        }
        else
        {
            LoadingRing.IsActive = true;
            EmptyText.Visibility = Visibility.Collapsed;
        }

        try
        {
            const int pageSize = 500;
            var allTracks = new List<TrackDto>();
            var offset = 0;
            var albumFilter = _artistMode ? "" : _album;
            while (true)
            {
                var page = await _backend.RequestTracksAsync(
                    _scope, "", "", offset, pageSize, album: albumFilter, artist: _artist, cancellationToken: ct);
                if (ct.IsCancellationRequested || gen != Volatile.Read(ref _loadGeneration)) return;
                if (page.Tracks.Count == 0) break;
                allTracks.AddRange(page.Tracks);
                offset += page.Tracks.Count;
                if (allTracks.Count >= page.Total || page.Tracks.Count < pageSize) break;
            }
            _tracks = allTracks;

            if (_artistMode)
            {
                BuildArtistAlbums(gen, ct);
                BuildArtistSongs();
                UpdateArtistStatPills();
                if (_tracks.Count > 0 && _covers is not null)
                {
                    _ = LoadCoverWithFallbackAsync(_tracks, gen, ct);
                }
                _ = LoadArtistInfoAsync(gen, ct);
            }
            else
            {
                CountText.Text = string.Format(LocalizationService.Get("{0} songs"), _tracks.Count);
                ArtistText.Text = _artist;
                BuildAlbumSongs();
                if (_tracks.Count > 0 && _covers is not null)
                {
                    _ = LoadCoverWithFallbackAsync(_tracks, gen, ct);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded or unloaded
        }
        catch (Exception ex)
        {
            if (gen != Volatile.Read(ref _loadGeneration)) return;
            AppLogger.Warn("AlbumView.LoadAsync", ex.Message);
            var msg = LocalizationService.IsChinese
                ? "加载失败：" + ex.Message
                : "Failed to load: " + ex.Message;
            if (_artistMode)
            {
                ArtistEmptyText.Text = msg;
                ArtistEmptyText.Visibility = Visibility.Visible;
            }
            else
            {
                EmptyText.Text = msg;
                EmptyText.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            if (gen == Volatile.Read(ref _loadGeneration))
            {
                LoadingRing.IsActive = false;
                ArtistLoadingRing.IsActive = false;
            }
        }
    }

    private async Task LoadArtistInfoAsync(int gen, CancellationToken ct)
    {
        if (_backend is null || !_artistMode || ct.IsCancellationRequested) return;
        try
        {
            var resolvedArtistId = _artistId;
            var resolvedSource = _artistSource;
            if (string.IsNullOrWhiteSpace(resolvedArtistId) || string.IsNullOrWhiteSpace(resolvedSource))
            {
                var serverTrack = _tracks.FirstOrDefault(t => t.IsServer && !string.IsNullOrWhiteSpace(t.ArtistId))
                    ?? _tracks.FirstOrDefault(t => t.IsServer);
                if (serverTrack is not null)
                {
                    if (string.IsNullOrWhiteSpace(resolvedArtistId)) resolvedArtistId = serverTrack.ArtistId;
                    if (string.IsNullOrWhiteSpace(resolvedSource)) resolvedSource = serverTrack.Source;
                }
            }

            var info = await _backend.RequestArtistInfoAsync(_artist, resolvedArtistId, resolvedSource, cancellationToken: ct);
            if (ct.IsCancellationRequested || gen != Volatile.Read(ref _loadGeneration)) return;

            ApplyArtistBiography(info.Biography);
            await ApplyArtistPhotoIfAvailableAsync(info.ImageUrl, gen, ct);
        }
        catch (OperationCanceledException)
        {
            // Superseded or unloaded
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AlbumView.LoadArtistInfoAsync", $"getArtistInfo2 failed ({ex.GetType().Name}): {ex.Message}");
        }
    }

    private void ApplyArtistBiography(string? rawBio)
    {
        var bio = (rawBio ?? "").Trim();
        _artistBiography = bio;
        _artistBioExpanded = false;
        if (bio.Length == 0)
        {
            ArtistBioCard.Visibility = Visibility.Collapsed;
            ArtistBioText.Text = "";
            ArtistBioToggleButton.Visibility = Visibility.Collapsed;
            return;
        }
        ArtistBioTitle.Text = LocalizationService.Get("About");
        ArtistBioText.Text = bio;
        ArtistBioText.MaxLines = 3;
        var needsExpand = bio.Length > 140 || bio.Count(c => c == '\n') >= 2;
        ArtistBioToggleButton.Visibility = needsExpand ? Visibility.Visible : Visibility.Collapsed;
        ArtistBioToggleButton.Content = LocalizationService.Get("Show more");
        ArtistBioCard.Visibility = Visibility.Visible;
    }

    private async Task ApplyArtistPhotoIfAvailableAsync(string? imageUrl, int gen, CancellationToken ct)
    {
        var url = (imageUrl ?? "").Trim();
        if (url.Length == 0 || ct.IsCancellationRequested) return;

        var image = await ArtworkLoader.LoadRemoteAsync(url, 600, ct);
        if (image is null || ct.IsCancellationRequested || gen != Volatile.Read(ref _loadGeneration) || !IsLoaded)
        {
            return;
        }
        _artistPhotoApplied = true;
        ArtistAvatar.Source = image;
        ArtistBackdropImage.Source = image;
    }

    private void BuildArtistAlbums(int gen, CancellationToken ct)
    {
        ArtistAlbumsPanel.Children.Clear();
        if (_artistAlbumsLoadMoreBtn is not null)
        {
            ArtistAlbumsSection.Children.Remove(_artistAlbumsLoadMoreBtn);
            _artistAlbumsLoadMoreBtn = null;
        }
        var groups = _tracks
            .Where(t => AlbumCardGrouper.CleanMeta(t.Album).Length > 0)
            .GroupBy(t =>
            {
                var gk = AlbumCardGrouper.GroupKey(t);
                return (gk.ArtistKey, AlbumKey: gk.RawAlbumKey);
            })
            .Select(g => g.ToList())
            .ToList();
        _artistAlbumGroups = groups;
        _artistAlbumsRenderedCount = 0;
        _artistAlbumsGen = gen;
        _artistAlbumsCt = ct;
        _artistAlbumCount = groups.Count;
        if (groups.Count == 0)
        {
            ArtistAlbumsSection.Visibility = Visibility.Collapsed;
            return;
        }
        ArtistAlbumsTitle.Text = LocalizationService.Get("Albums");
        ArtistAlbumsSection.Visibility = Visibility.Visible;
        AppendArtistAlbumsBatch();
    }

    private void AppendArtistAlbumsBatch()
    {
        if (_artistAlbumsLoadMoreBtn is not null)
        {
            ArtistAlbumsSection.Children.Remove(_artistAlbumsLoadMoreBtn);
            _artistAlbumsLoadMoreBtn = null;
        }
        var end = Math.Min(_artistAlbumGroups.Count, _artistAlbumsRenderedCount + ArtistAlbumsBatchSize);
        for (var i = _artistAlbumsRenderedCount; i < end; i++)
        {
            var list = _artistAlbumGroups[i];
            var first = list[0];
            var displayAlbum = AlbumCardGrouper.CleanMeta(first.Album);
            var displayArtist = AlbumCardGrouper.EffectiveArtist(first);
            var coverTrack = list.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.CoverId)) ?? first;
            var card = new AlbumCard
            {
                Title = displayAlbum,
                Subtitle = string.Format(LocalizationService.Get("{0} songs"), list.Count),
                CardWidth = 156,
            };
            card.Invoked += (_, _) => AlbumOpened?.Invoke(displayAlbum, displayArtist);
            ArtistAlbumsPanel.Children.Add(card);
            if (_covers is not null)
            {
                if (_covers.TryGetCached(coverTrack, 240) is { } cached)
                {
                    card.Source = cached;
                }
                else
                {
                    _ = LoadAlbumCardCoverAsync(card, coverTrack, _artistAlbumsGen, _artistAlbumsCt);
                }
            }
        }
        _artistAlbumsRenderedCount = end;
        if (_artistAlbumsRenderedCount < _artistAlbumGroups.Count)
        {
            var btn = new Button
            {
                Content = LocalizationService.IsChinese
                    ? $"显示更多专辑（已显示 {_artistAlbumsRenderedCount} / {_artistAlbumGroups.Count}）"
                    : $"Show more albums ({_artistAlbumsRenderedCount} / {_artistAlbumGroups.Count})",
                HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(14, 6, 14, 6),
                CornerRadius = new CornerRadius(8),
                FontSize = 12.5,
            };
            btn.Click += (_, _) => AppendArtistAlbumsBatch();
            _artistAlbumsLoadMoreBtn = btn;
            ArtistAlbumsSection.Children.Add(btn);
        }
    }

    private void BuildArtistSongs()
    {
        _visibleTracks.Clear();
        for (var i = 0; i < _tracks.Count; i++)
        {
            _visibleTracks.Add(_tracks[i]);
        }

        ArtistPlayButton.IsEnabled = _tracks.Count > 0;
        ArtistShuffleButton.IsEnabled = _tracks.Count > 0;
        if (_tracks.Count == 0)
        {
            ArtistSongsSection.Visibility = Visibility.Collapsed;
            ArtistEmptyText.Text = LocalizationService.IsChinese
                ? "这位艺人没有可播放的歌曲"
                : "No playable songs found for this artist";
            ArtistEmptyText.Visibility = Visibility.Visible;
            UpdatePlayingRowState(forceRecompute: true);
            return;
        }

        ArtistEmptyText.Visibility = Visibility.Collapsed;
        ArtistSongsTitle.Text = LocalizationService.Get("Songs");
        ArtistSongsSection.Visibility = Visibility.Visible;
        UpdatePlayingRowState(forceRecompute: true);
    }

    private void ArtistSongsList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        args.Handled = true;
        if (args.ItemContainer.ContentTemplateRoot is not SongRow row) return;
        if (!_rowSlots.TryGetValue(row, out var slot))
        {
            slot = new RowSlot();
            _rowSlots[row] = slot;
            row.Invoked += async (_, _) =>
            {
                if (slot.Track is not { } currentTrack) return;
                try { await PlayAsync(slot.Index, currentTrack.Key); }
                catch (Exception ex) { AppLogger.Warn("AlbumView.ArtistSongPlay", ex.Message); }
            };
            row.ContextRequested += (_, ctxArgs) =>
            {
                if (_backend is null || slot.Track is not { } currentTrack) return;
                var xamlRoot = row.XamlRoot ?? XamlRoot;
                if (xamlRoot is null) return;
                var flyout = TrackActions.Build(_backend, currentTrack, xamlRoot);
                if (ctxArgs.TryGetPosition(row, out var pt))
                {
                    flyout.ShowAt(row, new FlyoutShowOptions { Position = pt });
                }
                else
                {
                    flyout.ShowAt(row);
                }
                ctxArgs.Handled = true;
            };
        }

        if (args.InRecycleQueue)
        {
            slot.Generation++;
            slot.Track = null;
            row.ResetForRecycle();
            return;
        }

        if (args.Item is not TrackDto track) return;
        var index = args.ItemIndex;
        var slotGen = ++slot.Generation;
        slot.Track = track;
        slot.Index = index;

        row.ShowCover = true;
        row.Index = (index + 1).ToString();
        row.Title = string.IsNullOrWhiteSpace(track.Title) ? LocalizationService.Get("Unknown track") : track.Title;
        row.Artist = !string.IsNullOrWhiteSpace(track.Album) ? track.Album : track.Artist;
        row.ShowFormat = true;
        row.ApplyQualityBadge(track);
        row.Duration = TrackFormatters.FormatDuration(track.DurationMs);
        row.ShowPlayCount = track.PlayCount > 0;
        row.PlayCountLabel = track.PlayCount > 0 ? string.Format(LocalizationService.Get("{0} plays"), track.PlayCount) : "";
        ToolTipService.SetToolTip(row, !string.IsNullOrWhiteSpace(track.MergedSources)
            ? $"{track.Title} · {track.MergedSources}"
            : null);
        row.ShowBottomDivider = false;
        row.SetPlayingState(
            isCurrent: !string.IsNullOrEmpty(_matchedCurrentTrackKey)
                && string.Equals(track.Key, _matchedCurrentTrackKey, StringComparison.Ordinal),
            isPlaying: _isCurrentPlaying);

        if (_covers is not null)
        {
            if (_covers.TryGetCached(track, 96) is { } cached)
            {
                row.CoverSource = cached;
            }
            else
            {
                row.CoverSource = null;
                var loadGen = Volatile.Read(ref _loadGeneration);
                var ct = EnsureActiveLoadToken();
                _ = LoadSongRowCoverAsync(row, slot, track, slotGen, loadGen, ct);
            }
        }
    }

    private async Task LoadSongRowCoverAsync(SongRow row, RowSlot slot, TrackDto track, long slotGen, int loadGen, CancellationToken ct)
    {
        if (_covers is null || ct.IsCancellationRequested) return;
        try
        {
            var img = await _covers.GetAsync(track, 96, ct);
            if (ct.IsCancellationRequested || loadGen != Volatile.Read(ref _loadGeneration) || slot.Generation != slotGen || !IsLoaded) return;
            if (img is not null) row.CoverSource = img;
        }
        catch (OperationCanceledException)
        {
            // Superseded or unloaded
        }
        catch (Exception ex)
        {
            AppLogger.Diag("AlbumView.LoadSongRowCoverAsync", $"Row cover load failed: {ex.Message}");
        }
    }

    private async Task LoadAlbumCardCoverAsync(AlbumCard card, TrackDto track, int gen, CancellationToken ct)
    {
        if (_covers is null || ct.IsCancellationRequested) return;
        try
        {
            var img = await _covers.GetAsync(track, 240, ct);
            if (ct.IsCancellationRequested || gen != Volatile.Read(ref _loadGeneration) || !IsLoaded) return;
            if (img is not null) card.Source = img;
        }
        catch (OperationCanceledException)
        {
            // Superseded or unloaded
        }
        catch (Exception ex)
        {
            AppLogger.Diag("AlbumView.LoadAlbumCardCoverAsync", $"Cover load failed: {ex.Message}");
        }
    }

    private void BuildAlbumSongs()
    {
        _visibleTracks.Clear();
        for (var i = 0; i < _tracks.Count; i++)
        {
            _visibleTracks.Add(_tracks[i]);
        }
        EmptyText.Text = LocalizationService.IsChinese
            ? "这张专辑没有可播放的歌曲"
            : "No playable songs found in this album";
        EmptyText.Visibility = _tracks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdatePlayingRowState(forceRecompute: true);
    }

    public void UpdateState(BackendState state)
    {
        _latestState = state;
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
            || _visibleTracks.Count != _lastMatchTracksCount;

        if (!needsRecompute && isPlaying == _lastMatchPlaying)
        {
            return;
        }

        _lastMatchTrackKey = trackKey;
        _lastMatchTrackId = trackId;
        _lastMatchVersionsCount = versionsCount;
        _lastMatchTracksCount = _visibleTracks.Count;
        _lastMatchPlaying = isPlaying;
        _isCurrentPlaying = isPlaying;

        var matchedIdx = SongListLocator.FindPlayingTrackIndex(_visibleTracks, currentTrack);
        _matchedCurrentTrackKey = matchedIdx >= 0 ? _visibleTracks[matchedIdx].Key : null;

        if (_artistMode)
        {
            for (var i = 0; i < _visibleTracks.Count; i++)
            {
                if (ArtistSongsList.ContainerFromIndex(i) is ListViewItem { ContentTemplateRoot: SongRow row })
                {
                    row.SetPlayingState(i == matchedIdx, isPlaying);
                }
            }
            ArtistLocateCurrentButton.Visibility = matchedIdx >= 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            for (var i = 0; i < _visibleTracks.Count; i++)
            {
                if (SongsList.ContainerFromIndex(i) is ListViewItem { ContentTemplateRoot: SongRow row })
                {
                    row.SetPlayingState(i == matchedIdx, isPlaying);
                }
            }
            LocateCurrentButton.Visibility = matchedIdx >= 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void LocateCurrentButton_Click(object sender, RoutedEventArgs e)
    {
        var idx = SongListLocator.FindPlayingTrackIndex(_visibleTracks, _latestState?.Track);
        if (idx < 0) return;
        if (_artistMode)
        {
            SongListLocator.ScrollToCenter(ArtistSongsList, idx, estimatedItemHeight: 48.0);
        }
        else
        {
            SongListLocator.ScrollToCenter(SongsList, idx, estimatedItemHeight: 44.0);
        }
    }

    private void SongsList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        args.Handled = true;
        if (args.ItemContainer.ContentTemplateRoot is not SongRow row) return;
        if (!_rowSlots.TryGetValue(row, out var slot))
        {
            slot = new RowSlot();
            _rowSlots[row] = slot;
            row.Invoked += async (_, _) =>
            {
                if (slot.Track is not { } currentTrack) return;
                try { await PlayAsync(slot.Index, currentTrack.Key); }
                catch (Exception ex) { AppLogger.Warn("AlbumView.Play", ex.Message); }
            };
            row.ContextRequested += (_, ctxArgs) =>
            {
                if (_backend is null || slot.Track is not { } currentTrack) return;
                var xamlRoot = row.XamlRoot ?? XamlRoot;
                if (xamlRoot is null) return;
                var flyout = TrackActions.Build(_backend, currentTrack, xamlRoot);
                if (ctxArgs.TryGetPosition(row, out var pt))
                {
                    flyout.ShowAt(row, new FlyoutShowOptions { Position = pt });
                }
                else
                {
                    flyout.ShowAt(row);
                }
                ctxArgs.Handled = true;
            };
        }

        if (args.InRecycleQueue)
        {
            slot.Generation++;
            slot.Track = null;
            row.ResetForRecycle();
            return;
        }

        if (args.Item is not TrackDto track) return;
        var index = args.ItemIndex;
        slot.Generation++;
        slot.Track = track;
        slot.Index = index;

        row.Index = (index + 1).ToString();
        row.Title = string.IsNullOrWhiteSpace(track.Title) ? LocalizationService.Get("Unknown track") : track.Title;
        row.Artist = track.Artist;
        row.ShowFormat = true;
        row.ApplyQualityBadge(track);
        row.Duration = TrackFormatters.FormatDuration(track.DurationMs);
        row.ShowPlayCount = false;
        row.PlayCountLabel = "";
        ToolTipService.SetToolTip(row, null);
        row.ShowBottomDivider = false;
        row.SetPlayingState(
            isCurrent: !string.IsNullOrEmpty(_matchedCurrentTrackKey)
                && string.Equals(track.Key, _matchedCurrentTrackKey, StringComparison.Ordinal),
            isPlaying: _isCurrentPlaying);
    }

    private static List<TrackDto> BuildCoverCandidates(IReadOnlyList<TrackDto> tracks)
    {
        var result = new List<TrackDto>(Math.Min(tracks.Count, 8));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var pass = 0; pass < 2 && result.Count < 8; pass++)
        {
            for (var i = 0; i < tracks.Count && result.Count < 8; i++)
            {
                var track = tracks[i];
                var hasCoverId = !string.IsNullOrWhiteSpace(track.CoverId);
                if ((pass == 0) != hasCoverId) continue;
                var identity = CoverCache.IdentityFor(track);
                if (string.IsNullOrWhiteSpace(identity) || !seen.Add(identity)) continue;
                result.Add(track);
            }
        }
        return result;
    }

    private void ApplyFallbackArtwork(ImageSource image)
    {
        if (_artistMode)
        {
            if (!_artistPhotoApplied)
            {
                ArtistAvatar.Source = image;
                ArtistBackdropImage.Source = image;
            }
        }
        else
        {
            Cover.Source = image;
        }
        _coverLoaded = true;
    }

    private async Task LoadCoverWithFallbackAsync(IReadOnlyList<TrackDto> tracks, int gen, CancellationToken ct)
    {
        if (_covers is null || ct.IsCancellationRequested || tracks.Count == 0) return;
        var candidates = BuildCoverCandidates(tracks);
        if (candidates.Count == 0) return;

        for (var i = 0; i < candidates.Count; i++)
        {
            if (_covers.TryGetCached(candidates[i], 320) is { } cached)
            {
                if (gen == Volatile.Read(ref _loadGeneration))
                {
                    ApplyFallbackArtwork(cached);
                }
                return;
            }
        }

        try
        {
            for (var i = 0; i < candidates.Count; i++)
            {
                if (ct.IsCancellationRequested || gen != Volatile.Read(ref _loadGeneration)) return;
                var image = await _covers.GetAsync(candidates[i], 320, ct);
                if (ct.IsCancellationRequested || gen != Volatile.Read(ref _loadGeneration)) return;
                if (image is not null)
                {
                    if (IsLoaded)
                    {
                        ApplyFallbackArtwork(image);
                    }
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded or unloaded
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AlbumView.LoadCoverAsync", ex.Message);
        }
    }

    private async Task PlayAsync(int index, string? trackKey = null)
    {
        if (_backend is null || _tracks.Count == 0) return;
        var keys = _tracks.Select(t => t.Key).ToList();
        var clamped = Math.Clamp(index, 0, keys.Count - 1);
        var resolvedKey = !string.IsNullOrWhiteSpace(trackKey) ? trackKey : keys[clamped];
        var resolvedIndex = keys.IndexOf(resolvedKey);
        if (resolvedIndex < 0) resolvedIndex = clamped;
        await _backend.PlayListAsync(keys, resolvedIndex, resolvedKey);
    }

    private async Task PlayShuffledAsync()
    {
        if (_backend is null || _tracks.Count == 0) return;
        var keys = _tracks.Select(t => t.Key).ToList();
        var rng = Random.Shared;
        for (var i = keys.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (keys[i], keys[j]) = (keys[j], keys[i]);
        }
        await _backend.PlayListAsync(keys, 0, keys[0]);
    }

    private void ArtistPlay_Click(object sender, RoutedEventArgs e)
    {
        _ = PlayArtistSafeAsync(shuffle: false);
    }

    private void ArtistShuffle_Click(object sender, RoutedEventArgs e)
    {
        _ = PlayArtistSafeAsync(shuffle: true);
    }

    private async Task PlayArtistSafeAsync(bool shuffle)
    {
        try
        {
            if (shuffle) await PlayShuffledAsync();
            else await PlayAsync(0);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AlbumView.ArtistPlay", $"Play failed (shuffle={shuffle}): {ex.Message}");
        }
    }

    private void ArtistBioToggle_Click(object sender, RoutedEventArgs e)
    {
        _artistBioExpanded = !_artistBioExpanded;
        ArtistBioText.MaxLines = _artistBioExpanded ? 0 : 3;
        ArtistBioToggleButton.Content = _artistBioExpanded
            ? LocalizationService.Get("Show less")
            : LocalizationService.Get("Show more");
    }

    private double _pendingScroll = -1;

    private ScrollViewer? GetActiveScrollViewer() =>
        TrackFormatters.FindDescendant<ScrollViewer>(_artistMode ? ArtistSongsList : SongsList);

    public double CaptureScrollOffset() => GetActiveScrollViewer()?.VerticalOffset ?? 0;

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
        var sv = GetActiveScrollViewer();
        if (sv is null) return;
        var offset = _pendingScroll;
        _pendingScroll = -1;
        sv.ChangeView(null, offset, null, true);
    }

    private void Back_Click(object sender, RoutedEventArgs e) => BackRequested?.Invoke();
}
