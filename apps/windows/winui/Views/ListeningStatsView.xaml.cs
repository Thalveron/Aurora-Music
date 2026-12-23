using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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
using Windows.ApplicationModel.DataTransfer;
using Windows.Foundation;
using Windows.Storage.Streams;
using Windows.UI;

namespace Aurora.WinUI.Views;

/// <summary>
/// Listening statistics page with segmented period switch (This week / This month / All time),
/// KPI summary cards, Top Songs (double-click to play), Top Artists rankings, and local 1080x1920
/// PNG listening poster generation.
/// </summary>
public sealed partial class ListeningStatsView : UserControl
{
    private BackendClient? _backend;
    private CoverCache? _covers;
    private string _period = "all";
    private ListeningStatsDto? _stats;
    private CancellationTokenSource? _coverCts;
    private int _renderSeq;
    private int _loadSeq;
    private bool _posterBusy;

    public event Action<string>? ArtistOpened;
    public event Action? SettingsRequested;

    public ListeningStatsView()
    {
        InitializeComponent();
        Unloaded += (_, _) => CancelCoverLoads();
        RefreshLocalization();
        UpdatePeriodButtons();
    }

    private void CancelCoverLoads()
    {
        var cts = _coverCts;
        _coverCts = null;
        if (cts is null) return;
        try { cts.Cancel(); }
        catch (ObjectDisposedException) { AppLogger.Diag("ListeningStatsView.CancelCoverLoads", "CTS already disposed"); }
        cts.Dispose();
    }

    public void Configure(BackendClient backend)
    {
        _backend = backend;
        _covers = CoverCache.For(backend);
        RefreshLocalization();
    }

    public double CaptureScrollOffset() => StatsScroll.VerticalOffset;

    public void RestoreScrollOffset(double offset)
    {
        if (offset <= 0) return;
        DispatcherQueue.TryEnqueue(() => StatsScroll.ChangeView(null, offset, null, true));
    }

    public void RefreshLocalization()
    {
        TitleText.Text = LocalizationService.Get("Listening stats");
        UpdateSubtitleText();
        RefreshBtn.RefreshLocalization();
        ThemedDialogs.SetToolTip(StatsSettingsBtn, LocalizationService.Get("Stats source and scrobble settings"));
        ToolTipService.SetToolTip(ScopeInfoBadge, new ToolTip
        {
            Content = LocalizationService.Get("Listening stats subtitle"),
            RequestedTheme = ThemedDialogs.IsAppDark ? ElementTheme.Dark : ElementTheme.Light,
        });
        WeekTab.Content = LocalizationService.Get("This week");
        MonthTab.Content = LocalizationService.Get("This month");
        AllTab.Content = LocalizationService.Get("All time");
        SharePosterLabel.Text = LocalizationService.Get("Generate poster");
        KpiPlaysLabel.Text = LocalizationService.Get("Total plays");
        KpiDurationLabel.Text = LocalizationService.Get("Total listening time");
        KpiTracksLabel.Text = LocalizationService.Get("Unique tracks");
        KpiArtistsLabel.Text = LocalizationService.Get("Unique artists");
        TopSongsTitle.Text = LocalizationService.Get("Top songs");
        TopSongsHint.Text = LocalizationService.Get("Double-click to play");
        TopArtistsTitle.Text = LocalizationService.Get("Top artists");
        EmptyTitleText.Text = LocalizationService.Get("No listening stats yet");
        EmptyHintText.Text = LocalizationService.Get("Listening stats empty hint");
        if (_stats is not null) Render(_stats);
        else SetDurationInlines(0);
    }

    public async Task LoadAsync(string? period = null, bool manualRefresh = false)
    {
        if (_backend is null) return;
        if (!string.IsNullOrWhiteSpace(period))
        {
            _period = period;
        }
        UpdatePeriodButtons();
        if (manualRefresh) RefreshBtn.IsRefreshing = true;
        var loadSeq = ++_loadSeq;
        try
        {
            var data = await _backend.RequestListeningStatsAsync(_period);
            if (loadSeq != _loadSeq) return;
            _stats = data;
            Render(data);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("ListeningStatsView.Load", $"Failed to load listening stats: {ex.Message}", ex);
            if (manualRefresh)
            {
                SubtitleText.Text = LocalizationService.Get("Refresh failed: ") + ex.Message;
            }
        }
        finally
        {
            if (manualRefresh) RefreshBtn.IsRefreshing = false;
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (RefreshBtn.IsRefreshing) return;
        try
        {
            await LoadAsync(period: null, manualRefresh: true);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("ListeningStatsView.Refresh_Click", $"Manual refresh failed: {ex.Message}", ex);
        }
    }

    private void UpdatePeriodButtons()
    {
        var accent = (Brush)Application.Current.Resources["SelectedBrush"];
        var transparent = new SolidColorBrush(Colors.Transparent);
        var activeFg = (Brush)Application.Current.Resources["ActiveHeadingBrush"];
        var mutedFg = (Brush)Application.Current.Resources["MutedBrush"];

        void StyleTab(Button btn, bool active)
        {
            btn.Background = active ? accent : transparent;
            btn.Foreground = active ? activeFg : mutedFg;
            btn.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        StyleTab(WeekTab, _period == "week");
        StyleTab(MonthTab, _period == "month");
        StyleTab(AllTab, _period == "all");
    }

    private void UpdateSubtitleText()
    {
        var source = _stats?.StatsSource ?? "merged";
        SubtitleText.Text = source switch
        {
            "local" => LocalizationService.Get("Listening stats source local subtitle"),
            "server" => LocalizationService.Get("Listening stats source server subtitle"),
            _ => LocalizationService.Get("Listening stats friendly subtitle"),
        };
    }

    private void StatsSettings_Click(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke();

    private void Render(ListeningStatsDto data)
    {
        UpdateSubtitleText();
        CancelCoverLoads();
        _coverCts = new CancellationTokenSource();
        var ct = _coverCts.Token;
        var seq = ++_renderSeq;

        KpiPlaysValue.Text = data.TotalPlays.ToString("N0");
        SetDurationInlines(data.TotalDurationMs);
        KpiTracksValue.Text = data.UniqueTracks.ToString("N0");
        KpiArtistsValue.Text = data.UniqueArtists.ToString("N0");

        var hasData = data.TotalPlays > 0 && (data.TopSongs.Count > 0 || data.TopArtists.Count > 0);
        EmptyCard.Visibility = hasData ? Visibility.Collapsed : Visibility.Visible;
        RankingsGrid.Visibility = hasData ? Visibility.Visible : Visibility.Collapsed;
        SharePosterBtn.IsEnabled = hasData && !_posterBusy;

        TopSongsList.Children.Clear();
        TopArtistsList.Children.Clear();
        if (!hasData) return;

        var songKeys = data.TopSongs.Select(s => s.Track.Key).ToList();
        var artistTopTrack = new Dictionary<string, TrackDto>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < data.TopSongs.Count; i++)
        {
            var entry = data.TopSongs[i];
            var artistKey = (entry.Track.Artist ?? "").Trim();
            if (artistKey.Length > 0 && !artistTopTrack.ContainsKey(artistKey))
            {
                artistTopTrack[artistKey] = entry.Track;
            }
            var capturedIndex = i;
            var row = BuildTopSongRow(entry, i + 1, songKeys, capturedIndex, seq, ct);
            TopSongsList.Children.Add(row);
        }

        var maxArtistPlays = Math.Max(1, data.TopArtists.Count > 0 ? data.TopArtists[0].Plays : 1);
        for (var i = 0; i < data.TopArtists.Count; i++)
        {
            var artist = data.TopArtists[i];
            artistTopTrack.TryGetValue(artist.Name.Trim(), out var repTrack);
            TopArtistsList.Children.Add(BuildTopArtistRow(artist, i + 1, maxArtistPlays, repTrack, seq, ct));
        }
    }

    private void SetDurationInlines(long durationMs)
    {
        KpiDurationValue.Inlines.Clear();
        var heading = (Brush)Application.Current.Resources["HeadingBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];

        void AddNum(string text) => KpiDurationValue.Inlines.Add(new Run
        {
            Text = text,
            FontSize = 30,
            FontWeight = FontWeights.SemiBold,
            Foreground = heading,
        });

        void AddUnit(string text) => KpiDurationValue.Inlines.Add(new Run
        {
            Text = text,
            FontSize = 13,
            FontWeight = FontWeights.Normal,
            Foreground = muted,
        });

        if (durationMs <= 0)
        {
            AddNum("0");
            AddUnit(" " + LocalizationService.Get("Unit min"));
            return;
        }
        var totalMinutes = Math.Max(1L, (long)Math.Round(durationMs / 60000.0));
        if (totalMinutes < 60)
        {
            AddNum(totalMinutes.ToString("N0"));
            AddUnit(" " + LocalizationService.Get("Unit min"));
            return;
        }
        var hours = totalMinutes / 60;
        var mins = totalMinutes % 60;
        AddNum(hours.ToString("N0"));
        AddUnit(" " + LocalizationService.Get("Unit hour") + " ");
        if (mins > 0)
        {
            AddNum(mins.ToString("N0"));
            AddUnit(" " + LocalizationService.Get("Unit min"));
        }
    }

    private static Brush RankBrush(int rank) => rank switch
    {
        1 => new SolidColorBrush(Color.FromArgb(255, 245, 196, 81)),  // Gold
        2 => new SolidColorBrush(Color.FromArgb(255, 184, 196, 214)), // Silver
        3 => new SolidColorBrush(Color.FromArgb(255, 210, 138, 84)),  // Bronze
        _ => (Brush)Application.Current.Resources["MutedBrush"],
    };

    private UIElement BuildTopSongRow(
        TopSongStatDto entry,
        int rank,
        IReadOnlyList<string> allKeys,
        int index,
        int seq,
        CancellationToken ct)
    {
        var track = entry.Track;
        var rowGrid = new Grid
        {
            Padding = new Thickness(8, 7, 10, 7),
            CornerRadius = new CornerRadius(10),
            ColumnSpacing = 11,
            Background = new SolidColorBrush(Colors.Transparent),
        };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var rankText = new TextBlock
        {
            Text = rank.ToString(),
            FontSize = rank <= 3 ? 14 : 12.5,
            FontWeight = rank <= 3 ? FontWeights.Bold : FontWeights.Normal,
            Foreground = RankBrush(rank),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Typography.SetNumeralAlignment(rankText, FontNumeralAlignment.Tabular);
        Grid.SetColumn(rankText, 0);

        var cover = new CoverFrame
        {
            Width = 40,
            Height = 40,
            CoverCornerRadius = 7,
            PlaceholderSize = 14,
        };
        Grid.SetColumn(cover, 1);

        var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        meta.Children.Add(new TextBlock
        {
            Text = track.Title,
            FontSize = 13.5,
            FontWeight = FontWeights.Medium,
            Foreground = (Brush)Application.Current.Resources["HeadingBrush"],
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        meta.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(track.Artist) ? "—" : track.Artist,
            FontSize = 11.5,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        Grid.SetColumn(meta, 2);

        // Clean right-aligned tabular count + subtle unit (no heavy solid pill)
        var playsText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Right,
            MinWidth = 52,
        };
        Typography.SetNumeralAlignment(playsText, FontNumeralAlignment.Tabular);
        playsText.Inlines.Add(new Run
        {
            Text = entry.PeriodPlays.ToString("N0"),
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["HeadingBrush"],
        });
        playsText.Inlines.Add(new Run
        {
            Text = " " + LocalizationService.Get("Unit plays"),
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
        });
        Grid.SetColumn(playsText, 3);

        rowGrid.Children.Add(rankText);
        rowGrid.Children.Add(cover);
        rowGrid.Children.Add(meta);
        rowGrid.Children.Add(playsText);

        rowGrid.PointerEntered += (_, _) => rowGrid.Background = (Brush)Application.Current.Resources["HoverBrush"];
        rowGrid.PointerExited += (_, _) => rowGrid.Background = new SolidColorBrush(Colors.Transparent);
        rowGrid.DoubleTapped += async (_, _) =>
        {
            if (_backend is null) return;
            try
            {
                await _backend.PlayListAsync(allKeys, index, track.Key);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("ListeningStatsView.PlaySong", ex.Message);
            }
        };
        rowGrid.RightTapped += (_, args) =>
        {
            if (_backend is null || XamlRoot is null) return;
            var flyout = TrackActions.Build(_backend, track, XamlRoot);
            flyout.ShowAt(rowGrid, args.GetPosition(rowGrid));
            args.Handled = true;
        };

        if (_covers is not null && !string.IsNullOrEmpty(track.Key))
        {
            var cached = _covers.TryGetCached(track, 80);
            if (cached is not null) cover.Source = cached;
            else _ = LoadRowCoverAsync(cover, track, seq, ct);
        }

        return rowGrid;
    }

    private async Task LoadRowCoverAsync(CoverFrame cover, TrackDto track, int seq, CancellationToken ct)
    {
        if (_covers is null) return;
        try
        {
            var img = await _covers.GetAsync(track, 80, ct);
            if (img is null || ct.IsCancellationRequested || seq != _renderSeq) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (seq == _renderSeq) cover.Source = img;
            });
        }
        catch (OperationCanceledException)
        {
            // Cancelled due to period switch.
        }
        catch (Exception ex)
        {
            AppLogger.Diag("ListeningStatsView.Cover", $"Cover load failed: {ex.Message}");
        }
    }

    private UIElement BuildTopArtistRow(
        TopArtistStatDto artist,
        int rank,
        int maxPlays,
        TrackDto? representativeTrack,
        int seq,
        CancellationToken ct)
    {
        var ratio = Math.Clamp((double)artist.Plays / maxPlays, 0.05, 1.0);
        var container = new Grid
        {
            ColumnSpacing = 10,
            Padding = new Thickness(8, 6, 8, 6),
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Colors.Transparent),
        };
        container.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        container.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        container.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var rankText = new TextBlock
        {
            Text = rank.ToString(),
            FontSize = rank <= 3 ? 13.5 : 12.5,
            FontWeight = rank <= 3 ? FontWeights.Bold : FontWeights.Normal,
            Foreground = RankBrush(rank),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Typography.SetNumeralAlignment(rankText, FontNumeralAlignment.Tabular);
        Grid.SetColumn(rankText, 0);

        // Circular artist avatar (top track cover or monogram circle)
        var avatarHost = new Grid { Width = 34, Height = 34, VerticalAlignment = VerticalAlignment.Center };
        var monogram = string.IsNullOrWhiteSpace(artist.Name) ? "?" : artist.Name.Trim().Substring(0, 1).ToUpperInvariant();
        var monogramBg = new Border
        {
            Width = 34,
            Height = 34,
            CornerRadius = new CornerRadius(17),
            Background = (Brush)Application.Current.Resources["HoverBrush"],
            Child = new TextBlock
            {
                Text = monogram,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)Application.Current.Resources["HeadingBrush"],
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        avatarHost.Children.Add(monogramBg);

        var hasAvatarSource = (representativeTrack is not null && !string.IsNullOrEmpty(representativeTrack.Key))
            || !string.IsNullOrWhiteSpace(artist.CoverKey);
        if (hasAvatarSource && _covers is not null)
        {
            var avatarCover = new CoverFrame
            {
                Width = 34,
                Height = 34,
                CoverCornerRadius = 17,
                PlaceholderSize = 12,
                Visibility = Visibility.Collapsed,
            };
            avatarHost.Children.Add(avatarCover);
            var cached = (representativeTrack is not null ? _covers.TryGetCached(representativeTrack, 80) : null)
                ?? (!string.IsNullOrWhiteSpace(artist.CoverKey) ? _covers.TryGetCached(artist.CoverKey, 80) : null);
            if (cached is not null)
            {
                avatarCover.Source = cached;
                avatarCover.Visibility = Visibility.Visible;
            }
            else
            {
                _ = LoadArtistAvatarAsync(avatarCover, representativeTrack, artist.CoverKey, seq, ct);
            }
        }
        Grid.SetColumn(avatarHost, 1);

        var rightStack = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var header = new Grid { ColumnSpacing = 8 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var nameText = new TextBlock
        {
            Text = artist.Name,
            FontSize = 13,
            FontWeight = FontWeights.Medium,
            Foreground = (Brush)Application.Current.Resources["HeadingBrush"],
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(nameText, 0);

        var countText = new TextBlock
        {
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Typography.SetNumeralAlignment(countText, FontNumeralAlignment.Tabular);
        countText.Inlines.Add(new Run
        {
            Text = artist.Plays.ToString("N0"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["HeadingBrush"],
        });
        countText.Inlines.Add(new Run
        {
            Text = " " + LocalizationService.Get("Unit plays"),
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
        });
        Grid.SetColumn(countText, 1);

        header.Children.Add(nameText);
        header.Children.Add(countText);
        rightStack.Children.Add(header);

        // Slim 4px rounded aurora-blue gradient bar
        var barTrack = new Grid
        {
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = (Brush)Application.Current.Resources["HoverBrush"],
        };
        barTrack.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
        barTrack.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, 1.0 - ratio), GridUnitType.Star) });

        var auroraGradient = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
        };
        auroraGradient.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 42, 123, 228), Offset = 0 });
        auroraGradient.GradientStops.Add(new GradientStop { Color = Color.FromArgb(255, 86, 194, 255), Offset = 1 });

        var barFill = new Border
        {
            CornerRadius = new CornerRadius(2),
            Background = auroraGradient,
            Opacity = rank <= 3 ? 0.96 : 0.68,
        };
        Grid.SetColumn(barFill, 0);
        barTrack.Children.Add(barFill);
        rightStack.Children.Add(barTrack);

        Grid.SetColumn(rightStack, 2);
        container.Children.Add(rankText);
        container.Children.Add(avatarHost);
        container.Children.Add(rightStack);

        container.PointerEntered += (_, _) => container.Background = (Brush)Application.Current.Resources["HoverBrush"];
        container.PointerExited += (_, _) => container.Background = new SolidColorBrush(Colors.Transparent);
        container.Tapped += (_, _) => ArtistOpened?.Invoke(artist.Name);

        return container;
    }

    private async Task LoadArtistAvatarAsync(CoverFrame cover, TrackDto? track, string fallbackCoverKey, int seq, CancellationToken ct)
    {
        if (_covers is null) return;
        try
        {
            ImageSource? img = null;
            if (!string.IsNullOrWhiteSpace(fallbackCoverKey))
            {
                img = await _covers.GetAsync(fallbackCoverKey, 80, ct);
            }
            if (img is null && track is not null && !string.IsNullOrEmpty(track.Key)
                && !string.Equals(track.Key, fallbackCoverKey, StringComparison.Ordinal))
            {
                img = await _covers.GetAsync(track, 80, ct);
            }
            if (img is null || ct.IsCancellationRequested || seq != _renderSeq) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (seq == _renderSeq)
                {
                    cover.Source = img;
                    cover.Visibility = Visibility.Visible;
                }
            });
        }
        catch (OperationCanceledException)
        {
            AppLogger.Diag("ListeningStatsView.ArtistAvatar", "Avatar load canceled due to view refresh");
        }
        catch (Exception ex)
        {
            AppLogger.Diag("ListeningStatsView.ArtistAvatar", $"Avatar load failed: {ex.Message}");
        }
    }

    private async void SharePoster_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null || _stats is null || _stats.TotalPlays <= 0 || XamlRoot is null || _posterBusy) return;
        _posterBusy = true;
        SharePosterBtn.IsEnabled = false;
        try
        {
            var stats = _stats;
            var topSongs = stats.TopSongs.Take(3).ToList();
            var songItems = new List<ListeningPosterRenderer.PosterSongItem>(topSongs.Count);
            foreach (var entry in topSongs)
            {
                string? coverPath = null;
                if (!string.IsNullOrWhiteSpace(entry.Track.Key))
                {
                    try { coverPath = await _backend.RequestCoverAsync(entry.Track.Key, 6000); }
                    catch (Exception ex) { AppLogger.Diag("ListeningPoster.CoverFetch", ex.Message); }
                }
                songItems.Add(new ListeningPosterRenderer.PosterSongItem
                {
                    Title = entry.Track.Title,
                    Artist = entry.Track.Artist,
                    Plays = entry.PeriodPlays,
                    CoverPath = coverPath,
                });
            }

            var artistItems = stats.TopArtists.Take(3)
                .Select(a => new ListeningPosterRenderer.PosterArtistItem { Name = a.Name, Plays = a.Plays })
                .ToList();

            var periodLabel = _period switch
            {
                "week" => LocalizationService.Get("This week"),
                "month" => LocalizationService.Get("This month"),
                _ => LocalizationService.Get("All time"),
            };

            var logoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "aurora.png");
            var posterInput = new ListeningPosterRenderer.PosterInput
            {
                ReportTitle = LocalizationService.Get("My listening report"),
                PeriodLabel = periodLabel,
                TotalPlays = stats.TotalPlays,
                TotalPlaysLabel = LocalizationService.Get("Total plays"),
                DurationValue = FormatListeningDurationPlain(stats.TotalDurationMs),
                DurationLabel = LocalizationService.Get("Total listening time"),
                UniqueTracks = stats.UniqueTracks,
                UniqueTracksLabel = LocalizationService.Get("Unique tracks"),
                UniqueArtists = stats.UniqueArtists,
                UniqueArtistsLabel = LocalizationService.Get("Unique artists"),
                TopSongsHeading = LocalizationService.Get("Top songs") + " TOP 3",
                TopArtistsHeading = LocalizationService.Get("Top artists") + " TOP 3",
                PlaysUnitFormat = LocalizationService.Get("{0} plays"),
                TopSongs = songItems,
                TopArtists = artistItems,
                LogoPath = File.Exists(logoPath) ? logoPath : null,
                DateLabel = DateTime.Now.ToString("yyyy-MM-dd"),
            };

            var pngBytes = await Task.Run(() => ListeningPosterRenderer.RenderPng(posterInput));
            await ShowPosterPreviewDialogAsync(pngBytes);
        }
        catch (Exception ex)
        {
            AppLogger.Error("ListeningStatsView.SharePoster", "Failed to generate listening poster", ex);
        }
        finally
        {
            _posterBusy = false;
            SharePosterBtn.IsEnabled = _stats is not null && _stats.TotalPlays > 0;
        }
    }

    private async Task ShowPosterPreviewDialogAsync(byte[] pngBytes)
    {
        if (XamlRoot is null) return;
        var previewBmp = new BitmapImage();
        using (var ras = new InMemoryRandomAccessStream())
        {
            using (var writer = new DataWriter(ras.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(pngBytes);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            ras.Seek(0);
            await previewBmp.SetSourceAsync(ras);
        }

        var statusText = new TextBlock
        {
            FontSize = 12,
            Foreground = ThemedDialogs.SecondaryTextBrush(ThemedDialogs.IsAppDark),
            HorizontalAlignment = HorizontalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };

        var imageFrame = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            BorderBrush = (Brush)Application.Current.Resources["HairlineBrush"],
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new Image
            {
                Source = previewBmp,
                MaxHeight = 460,
                Stretch = Stretch.Uniform,
            },
        };

        var body = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
        body.Children.Add(imageFrame);
        body.Children.Add(statusText);

        var dialog = new ContentDialog
        {
            Title = LocalizationService.Get("My listening report"),
            Content = body,
            PrimaryButtonText = LocalizationService.Get("Save as PNG"),
            SecondaryButtonText = LocalizationService.Get("Copy image"),
            CloseButtonText = LocalizationService.Get("Close"),
            DefaultButton = ContentDialogButton.Primary,
        };

        dialog.SecondaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            await ThemedDialogs.RunSafeAsync(async () =>
            {
                var copied = await TryCopyPngToClipboardAsync(pngBytes);
                statusText.Text = copied
                    ? LocalizationService.Get("Poster copied to clipboard")
                    : LocalizationService.Get("Clipboard copy failed");
                statusText.Visibility = Visibility.Visible;
            }, "ListeningStatsView.CopyPoster");
        };

        var result = await ThemedDialogs.ShowSafeAsync(dialog, XamlRoot, context: "ListeningStatsView.PosterPreview");
        if (result == ContentDialogResult.Primary)
        {
            SavePngWithDialog(pngBytes);
        }
    }

    private static async Task<bool> TryCopyPngToClipboardAsync(byte[] pngBytes)
    {
        try
        {
            var ras = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(ras.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(pngBytes);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
            }
            ras.Seek(0);
            var pkg = new DataPackage();
            pkg.SetBitmap(RandomAccessStreamReference.CreateFromStream(ras));
            Clipboard.SetContent(pkg);
            Clipboard.Flush();
            return true;
        }
        catch (UnauthorizedAccessException ex)
        {
            AppLogger.Warn("ListeningPoster.Clipboard", $"Clipboard access denied: {ex.Message}");
            return false;
        }
        catch (COMException ex)
        {
            AppLogger.Warn("ListeningPoster.Clipboard", $"Clipboard COM error (0x{ex.HResult:X8})");
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("ListeningPoster.Clipboard", $"Failed to copy poster to clipboard: {ex.Message}");
            return false;
        }
    }

    private void SavePngWithDialog(byte[] pngBytes)
    {
        try
        {
            using var sfd = new System.Windows.Forms.SaveFileDialog
            {
                Filter = "PNG Image (*.png)|*.png",
                DefaultExt = "png",
                FileName = $"Aurora-Music-Report-{_period}-{DateTime.Now:yyyyMMdd}.png",
                OverwritePrompt = true,
            };
            if (sfd.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(sfd.FileName))
            {
                File.WriteAllBytes(sfd.FileName, pngBytes);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("ListeningPoster.SavePng", "Failed to save listening poster PNG", ex);
        }
    }

    private static string FormatListeningDurationPlain(long durationMs)
    {
        if (durationMs <= 0) return string.Format(LocalizationService.Get("{0} min"), 0);
        var totalMinutes = (long)Math.Round(durationMs / 60000.0);
        if (totalMinutes < 60)
        {
            return string.Format(LocalizationService.Get("{0} min"), Math.Max(1, totalMinutes));
        }
        var hours = totalMinutes / 60;
        var mins = totalMinutes % 60;
        return mins > 0
            ? string.Format(LocalizationService.Get("{0}h {1}m"), hours, mins)
            : string.Format(LocalizationService.Get("{0}h"), hours);
    }

    private async void WeekTab_Click(object sender, RoutedEventArgs e) => await LoadAsync("week");
    private async void MonthTab_Click(object sender, RoutedEventArgs e) => await LoadAsync("month");
    private async void AllTab_Click(object sender, RoutedEventArgs e) => await LoadAsync("all");
}
