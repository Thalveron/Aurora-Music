using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Ambient;
using AuroraWinUI.Features.Home;
using AuroraWinUI.Features.Library;
using AuroraWinUI.Features.NowPlaying;
using AuroraWinUI.Features.Together;

namespace AuroraWinUI.Features.Shell;

public sealed partial class MainWindow
{
    // ------------------------------------------------------------------ navigation

    /// <summary>
    /// One registry drives the whole sidebar. Order, groups, disabled entries and labels are
    /// taken from NavigationRegistry / LocalizationService; this method only builds controls.
    /// </summary>
    /// <summary>
    /// Builds the sidebar from NavigationRegistry only. No menu names, groups, order or icons
    /// are defined here; group headers disappear whenever all their children are hidden.
    /// </summary>
    private StackPanel? _quickPlaylistsHost;
    private readonly List<NavItem> _quickPlaylistNavItems = new();
    private IReadOnlyList<ServerPlaylistDto> _quickServerPlaylists = Array.Empty<ServerPlaylistDto>();
    private bool _quickPlaylistsExpanded;
    private bool _quickServerPlaylistsLoading;
    private string _activeQuickPlaylistKey = "";
    private string _quickPlaylistSignature = "";
    private int _quickServerSyncCount = -1;
    private int _quickServerEmptyRetries;
    private DateTime _quickServerRetryAfterUtc = DateTime.MinValue;

    private void BuildNav()
    {
        NavStack.Children.Clear();
        NavSettingsHost.Children.Clear();
        _navItems.Clear();
        _navIconEntries.Clear();
        _quickPlaylistNavItems.Clear();
        _quickPlaylistsHost = null;
        var categoryStyle = (Style)Application.Current.Resources["NavigationCategoryStyle"];
        var categoryMargin = (Thickness)Application.Current.Resources["NavCategoryMargin"];
        foreach (var group in NavigationRegistry.Groups)
        {
            var visible = OrderedGroupEntries(group).Where(entry => !IsNavHidden(entry.Route)).ToList();
            if (visible.Count == 0) continue;
            if (group.HeaderKey is not null)
            {
                NavStack.Children.Add(new TextBlock
                {
                    Text = LocalizationService.Get(group.HeaderKey),
                    Style = categoryStyle,
                    Margin = categoryMargin,
                });
            }
            foreach (var entry in visible)
            {
                NavStack.Children.Add(CreateNavItem(entry));
            }
        }

        if (!_hiddenPagesLocal.Contains("QUICK_PLAYLISTS"))
        {
            _quickPlaylistsHost = new StackPanel
            {
                Spacing = (double)Application.Current.Resources["NavRowSpacing"],
            };
            NavStack.Children.Add(_quickPlaylistsHost);
            RebuildQuickPlaylistsItems();
        }

        var settingsEntry = NavigationRegistry.SettingsEntry;
        var settings = new NavItem
        {
            NavKey = "settings",
            Glyph = settingsEntry.Glyph,
            Label = LocalizationService.Get(settingsEntry.LabelKey),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _navIconEntries["settings"] = settingsEntry;
        ApplyNavEntryIcon(settings, settingsEntry);
        settings.Invoked += (_, _) => NavigateMainRoute("settings");
        _navItems.Add(settings);
        NavSettingsHost.Children.Add(settings);
        UpdateAvailableBadgeUi();
        UpdateAmbientNavBadge();
        VersionText.Text = string.IsNullOrWhiteSpace(_state.Version) ? "" : "v" + _state.Version;
        SyncSidebarSelection();
    }

    private void UpdateAmbientNavBadge()
    {
        var playing = _ambientEngine.IsPlaying;
        foreach (var item in _navItems)
        {
            if (item.NavKey == "ambient")
            {
                item.SetBadgeVisible(playing);
            }
        }
    }

    private void RebuildQuickPlaylistsItems()
    {
        if (_quickPlaylistsHost is null) return;
        _quickPlaylistsHost.Children.Clear();
        _quickPlaylistNavItems.Clear();

        var categoryStyle = (Style)Application.Current.Resources["NavigationCategoryStyle"];
        var categoryMargin = (Thickness)Application.Current.Resources["NavCategoryMargin"];
        var navItemMargin = (Thickness)Application.Current.Resources["NavItemMargin"];
        var alignedLeftPadding = Math.Max(0, categoryMargin.Left - navItemMargin.Left);

        var headerGrid = new Grid { Margin = new Thickness(categoryMargin.Left, categoryMargin.Top, 6, categoryMargin.Bottom) };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headerTitle = new TextBlock
        {
            Text = LocalizationService.Get("Quick playlists"),
            Style = categoryStyle,
            Margin = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(headerTitle, 0);

        var addBtn = new Button
        {
            Content = new FontIcon
            {
                Glyph = "\uE710",
                FontSize = 11.5,
                Foreground = (Brush)Application.Current.Resources["NavCategoryBrush"],
            },
            Padding = new Thickness(5, 3, 5, 3),
            MinWidth = 22,
            MinHeight = 22,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0),
        };
        ThemedDialogs.SetToolTip(addBtn, LocalizationService.Get("New playlist"));
        addBtn.Click += async (_, _) => await CreateQuickPlaylistAsync();
        Grid.SetColumn(addBtn, 1);

        headerGrid.Children.Add(headerTitle);
        headerGrid.Children.Add(addBtn);
        _quickPlaylistsHost.Children.Add(headerGrid);

        var combined = new List<(string Key, string Label, bool IsServer, string Account, string ServerId)>();
        foreach (var local in _state.Playlists)
        {
            if (string.IsNullOrWhiteSpace(local.Name)) continue;
            combined.Add(("qp:local:" + local.Name, local.Name, false, "", ""));
        }
        foreach (var remote in _quickServerPlaylists)
        {
            if (string.IsNullOrWhiteSpace(remote.Name)) continue;
            combined.Add(($"qp:server:{remote.Account}:{remote.Id}", remote.Name, true, remote.Account, remote.Id));
        }

        if (combined.Count == 0)
        {
            _quickPlaylistsHost.Children.Add(new TextBlock
            {
                Text = LocalizationService.Get("No playlists yet short"),
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["FaintBrush"],
                Margin = new Thickness(categoryMargin.Left, 2, 8, 4),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            return;
        }

        const int defaultVisibleCount = 6;
        var showCount = _quickPlaylistsExpanded ? combined.Count : Math.Min(defaultVisibleCount, combined.Count);

        for (var i = 0; i < showCount; i++)
        {
            var p = combined[i];
            var item = new NavItem
            {
                NavKey = p.Key,
                Label = p.Label,
                HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            item.SetTextOnlyMode();
            var tipKind = p.IsServer
                ? LocalizationService.Get("Source server")
                : LocalizationService.Get("Local playlist");
            item.SetToolTipText($"{p.Label} · {tipKind}");
            item.Invoked += (_, _) =>
            {
                if (p.IsServer) OpenServerPlaylist(p.Account, p.ServerId, p.Label, "lists");
                else OpenPlaylist(p.Label);
            };
            _quickPlaylistNavItems.Add(item);
            _quickPlaylistsHost.Children.Add(item);
        }

        if (combined.Count > defaultVisibleCount)
        {
            var toggleLabel = _quickPlaylistsExpanded
                ? LocalizationService.Get("Show less")
                : string.Format(LocalizationService.Get("Show all ({0})"), combined.Count);
            var toggleBtn = new Button
            {
                Content = new TextBlock
                {
                    Text = toggleLabel,
                    FontSize = 11.5,
                    Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(alignedLeftPadding, 5, 6, 5),
                Margin = new Thickness(navItemMargin.Left, 1, 2, 2),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Colors.Transparent),
            };
            toggleBtn.Click += (_, _) =>
            {
                _quickPlaylistsExpanded = !_quickPlaylistsExpanded;
                RebuildQuickPlaylistsItems();
                SyncSidebarSelection();
            };
            _quickPlaylistsHost.Children.Add(toggleBtn);
        }

        SyncSidebarSelection();
    }

    private void SyncSidebarSelection()
    {
        var hasQuickSelection = !string.IsNullOrEmpty(_activeQuickPlaylistKey) &&
                                _quickPlaylistNavItems.Any(i => i.NavKey == _activeQuickPlaylistKey);
        foreach (var item in _navItems)
        {
            item.SetSelected(!hasQuickSelection && item.NavKey == _activeNav);
        }
        foreach (var qp in _quickPlaylistNavItems)
        {
            qp.SetSelected(hasQuickSelection && qp.NavKey == _activeQuickPlaylistKey);
        }
    }

    private async Task CreateQuickPlaylistAsync()
    {
        if (_backend is null) return;
        try
        {
            var created = await ThemedDialogs.ShowCreatePlaylistAsync(Root, _state.Accounts);
            if (created is null) return;
            var (name, accountKey) = created.Value;
            if (string.IsNullOrWhiteSpace(name)) return;
            if (string.IsNullOrEmpty(accountKey))
            {
                await _backend.EditPlaylistAsync("create", "", name);
            }
            else
            {
                await _backend.CreateServerPlaylistAsync(accountKey, name);
                await RefreshQuickServerPlaylistsAsync(force: true);
            }
            _playlistsView?.InvalidatePlaylistCache();
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.CreateQuickPlaylist", "Quick create playlist failed", ex);
        }
    }

    private void SyncQuickServerPlaylists(IReadOnlyList<ServerPlaylistDto> playlists)
    {
        _quickServerPlaylists = playlists;
        var connected = _state.Accounts.Count(a => a.Enabled && string.Equals(a.Status, "CONNECTED", StringComparison.OrdinalIgnoreCase));
        if (playlists.Count > 0)
        {
            _quickServerSyncCount = connected;
            _quickServerEmptyRetries = 0;
            _quickServerRetryAfterUtc = DateTime.MinValue;
        }
        RebuildQuickPlaylistsItems();
    }

    private async Task RefreshQuickServerPlaylistsAsync(bool force = false)
    {
        if (_backend is null || !_backend.IsRunning || _quickServerPlaylistsLoading) return;
        var connected = _state.Accounts.Count(a => a.Enabled && string.Equals(a.Status, "CONNECTED", StringComparison.OrdinalIgnoreCase));
        if (connected == 0)
        {
            _quickServerSyncCount = 0;
            _quickServerEmptyRetries = 0;
            _quickServerRetryAfterUtc = DateTime.MinValue;
            if (_quickServerPlaylists.Count > 0)
            {
                _quickServerPlaylists = Array.Empty<ServerPlaylistDto>();
                RebuildQuickPlaylistsItems();
            }
            return;
        }
        if (!force && _quickServerSyncCount == connected && _quickServerPlaylists.Count > 0) return;

        _quickServerPlaylistsLoading = true;
        try
        {
            var list = await _backend.RequestServerPlaylistsAsync();
            _quickServerPlaylists = list;
            if (list.Count > 0)
            {
                _quickServerSyncCount = connected;
                _quickServerEmptyRetries = 0;
                _quickServerRetryAfterUtc = DateTime.MinValue;
            }
            else
            {
                _quickServerEmptyRetries++;
                if (_quickServerEmptyRetries >= 6)
                {
                    _quickServerSyncCount = connected;
                }
                else
                {
                    _quickServerRetryAfterUtc = DateTime.UtcNow.AddSeconds(5);
                }
            }
            RebuildQuickPlaylistsItems();
        }
        catch (Exception ex)
        {
            _quickServerRetryAfterUtc = DateTime.UtcNow.AddSeconds(5);
            AppLogger.Diag("MainWindow.QuickServerPlaylists", $"Refresh server playlists skipped: {ex.Message}");
        }
        finally
        {
            _quickServerPlaylistsLoading = false;
        }
    }

    private NavItem CreateNavItem(NavEntry entry)
    {
        var item = new NavItem
        {
            NavKey = entry.Route,
            Glyph = entry.Glyph,
            Label = LocalizationService.Get(entry.LabelKey),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        _navIconEntries[entry.Route] = entry;
        ApplyNavEntryIcon(item, entry);
        item.SetCircleIcon(entry.CircleIcon);
        if (entry.DisabledHintKey is not null) item.SetSuffix(LocalizationService.Get(entry.DisabledHintKey));
        item.SetEnabled(entry.Enabled);
        if (entry.Enabled) item.Invoked += (_, _) => NavigateMainRoute(item.NavKey);
        _navItems.Add(item);
        return item;
    }

    private void ApplyNavEntryIcon(NavItem item, NavEntry entry)
    {
        item.SetIconColor(NavIconCatalog.ResolveColor(entry, _palette, _state.SidebarIconStyle));
        if (!string.IsNullOrWhiteSpace(entry.VectorIconKey))
        {
            item.SetVectorIcon(entry.VectorIconKey);
        }
    }
    private static HashSet<string> SplitCsv(string text) =>
        text.Split(",", StringSplitOptions.RemoveEmptyEntries).ToHashSet();

    private static string? PageNameForRoute(string route) => route switch
    {
        "home" => "HOME",
        "search" => "SEARCH",
        "playing" => "PLAYING",
        "together" => "TOGETHER",
        "local" => "LOCAL",
        "servers" => "REMOTE",
        "onlineLibrary" => "ONLINE_LIBRARY",
        "radios" => "RADIOS",
        "stars" => "STARS",
        "lists" => "LISTS",
        "recent" => "RECENT",
        "stats" => "STATS",
        "offlineCache" => "OFFLINE_CACHE",
        "ambient" => "AMBIENT",
        _ => null,
    };

    private List<NavEntry> OrderedGroupEntries(NavGroup group)
    {
        if (_navOrderLocal.Count == 0) return group.Items.ToList();
        var orderMap = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < _navOrderLocal.Count; i++) orderMap[_navOrderLocal[i]] = i;
        return group.Items
            .Select((entry, idx) =>
            {
                var page = PageNameForRoute(entry.Route);
                var rank = page is not null && orderMap.TryGetValue(page, out var pos) ? pos : 1000 + idx;
                return (entry, rank, idx);
            })
            .OrderBy(x => x.rank)
            .ThenBy(x => x.idx)
            .Select(x => x.entry)
            .ToList();
    }

    private bool IsNavHidden(string route)
    {
        var page = PageNameForRoute(route);
        return page is not null && _hiddenPagesLocal.Contains(page);
    }

    private sealed record NavLocation(
        string Kind,
        string Route,
        string Album = "",
        string Artist = "",
        string Playlist = "",
        string ServerAccount = "",
        string ServerPlaylistId = "",
        string SubTab = "",
        string Scope = "",
        string ArtistId = "")
    {
        public double ScrollOffset { get; set; }
    }

    private readonly List<NavLocation> _history = new();
    private int _historyIndex = -1;
    private NavLocation? _currentLocation;

    private void NavigateMainRoute(string route)
    {
        var subTab = route switch
        {
            "home" => _homeView?.CurrentSection ?? "RANDOM",
            "search" => _searchView?.CurrentTab ?? "songs",
            "local" => _collectionCache.TryGetValue("local|", out var localView) ? localView.CurrentTab.ToString() : "0",
            "servers" => _collectionCache.TryGetValue("server|", out var serverView) ? serverView.CurrentTab.ToString() : "0",
            "stars" => _collectionCache.TryGetValue("favorites|", out var favView) ? favView.CurrentTab.ToString() : "0",
            "settings" => _settingsTab,
            _ => "",
        };
        Navigate(new NavLocation("main", route, SubTab: subTab));
    }

    private void PushSubTabHistory(string subTab)
    {
        if (_restoringHistory || _currentLocation is null) return;
        var next = _currentLocation with { SubTab = subTab };
        if (next == _currentLocation) return;
        _currentLocation.ScrollOffset = CaptureCurrentScroll();
        if (_historyIndex < _history.Count - 1)
        {
            _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
        }
        _history.Add(next);
        _historyIndex = _history.Count - 1;
        ClearHistoryForCapacity();
        _currentLocation = next;
    }

    private void Navigate(NavLocation location)
    {
        if (_currentLocation == location) return;
        if (_currentLocation is not null)
        {
            _currentLocation.ScrollOffset = CaptureCurrentScroll();
        }
        if (_historyIndex < _history.Count - 1)
        {
            _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
        }
        _history.Add(location);
        _historyIndex = _history.Count - 1;
        ClearHistoryForCapacity();
        _currentLocation = location;
        ApplyLocation(location);
        UpdateBarLyricVisibility();
    }

    private void ApplyLocation(NavLocation location)
    {
        switch (location.Kind)
        {
            case "album":
                _albumScope = string.IsNullOrWhiteSpace(location.Scope) ? _albumScope : location.Scope;
                ApplyAlbum(location.Album, location.Artist, location.Route);
                break;
            case "artist":
                _artistScope = string.IsNullOrWhiteSpace(location.Scope) ? _artistScope : location.Scope;
                ApplyArtist(location.Artist, location.Route, location.ArtistId, location.ServerAccount);
                break;
            case "playlist":
                ApplyPlaylist(location.Playlist, location.SubTab);
                break;
            case "serverPlaylist":
                ApplyServerPlaylist(location.ServerAccount, location.ServerPlaylistId, location.Playlist, location.Route, location.SubTab);
                break;
            default:
                ApplyRoute(location.Route, location.SubTab);
                break;
        }
        RestoreScrollOffset(location);
        UpdateBarQueueButtonVisual();
    }

    private double CaptureCurrentScroll()
    {
        if (SettingsPanel.Visibility == Visibility.Visible) return SettingsScroll.VerticalOffset;
        return PageHost.Content switch
        {
            AuroraWinUI.Features.Home.HomeView home => home.CaptureScrollOffset(),
            AuroraWinUI.Features.Library.PlaylistsView playlists => playlists.CaptureScrollOffset(),
            AuroraWinUI.Features.Library.SearchView search => search.CaptureScrollOffset(),
            AuroraWinUI.Features.Library.OnlineLibraryView online => online.CaptureScrollOffset(),
            AuroraWinUI.Features.Library.RecentPlaysView recent => recent.CaptureScrollOffset(),
            AuroraWinUI.Features.Library.ListeningStatsView stats => stats.CaptureScrollOffset(),
            AuroraWinUI.Features.Library.OfflineCacheView offline => offline.CaptureScrollOffset(),
            AuroraWinUI.Features.Ambient.AmbientView ambient => ambient.CaptureScrollOffset(),
            AuroraWinUI.Features.Library.CollectionView collection => collection.CaptureScrollOffset(),
            AuroraWinUI.Features.Library.AlbumView album => album.CaptureScrollOffset(),
            _ => 0,
        };
    }

    private void RestoreScrollOffset(NavLocation location)
    {
        if (location.ScrollOffset <= 0) return;
        var offset = location.ScrollOffset;
        TryEnqueueIfAlive(() =>
        {
            if (SettingsPanel.Visibility == Visibility.Visible)
            {
                SettingsScroll.ChangeView(null, offset, null, true);
                return;
            }
            switch (PageHost.Content)
            {
                case AuroraWinUI.Features.Home.HomeView home: home.RestoreScrollOffset(offset); break;
                case AuroraWinUI.Features.Library.PlaylistsView playlists: playlists.RestoreScrollOffset(offset); break;
                case AuroraWinUI.Features.Library.SearchView search: search.RestoreScrollOffset(offset); break;
                case AuroraWinUI.Features.Library.OnlineLibraryView online: online.RestoreScrollOffset(offset); break;
                case AuroraWinUI.Features.Library.RecentPlaysView recent: recent.RestoreScrollOffset(offset); break;
                case AuroraWinUI.Features.Library.ListeningStatsView stats: stats.RestoreScrollOffset(offset); break;
                case AuroraWinUI.Features.Library.OfflineCacheView offline: offline.RestoreScrollOffset(offset); break;
                case AuroraWinUI.Features.Ambient.AmbientView ambient: ambient.RestoreScrollOffset(offset); break;
                case AuroraWinUI.Features.Library.CollectionView collection: collection.RestoreScrollOffset(offset); break;
                case AuroraWinUI.Features.Library.AlbumView album: album.RestoreScrollOffset(offset); break;
            }
        });
    }

    private void GoBack()
    {
        if (_activeNav == "radios" && _radioView is not null && _radioView.TryGoBack())
        {
            return;
        }
        if (TryDismissTopmostPopup()) return;
        if (_nowPlayingView?.TryCloseDrawer() == true) return;
        if (_fullPlayerOpen && _currentLocation is not { Route: "playing", SubTab: "expanded" })
        {
            SetExpandedPlayer(false);
            return;
        }
        if (_historyIndex <= 0)
        {
            if (_fullPlayerOpen) SetExpandedPlayer(false);
            return;
        }
        if (_currentLocation is not null) _currentLocation.ScrollOffset = CaptureCurrentScroll();
        _historyIndex--;
        _currentLocation = _history[_historyIndex];
        _restoringHistory = true;
        try
        {
            ApplyLocation(_currentLocation);
        }
        finally
        {
            _restoringHistory = false;
        }
    }

    private void GoForward()
    {
        if (TryDismissTopmostPopup()) return;
        if (_historyIndex >= _history.Count - 1) return;
        if (_currentLocation is not null) _currentLocation.ScrollOffset = CaptureCurrentScroll();
        _historyIndex++;
        _currentLocation = _history[_historyIndex];
        _restoringHistory = true;
        try
        {
            ApplyLocation(_currentLocation);
        }
        finally
        {
            _restoringHistory = false;
        }
    }

    private void OpenAlbum(string album, string artist, string returnRoute, string scope = "all")
    {
        var resolvedScope = string.IsNullOrWhiteSpace(scope) ? "all" : scope;
        _albumScope = resolvedScope;
        Navigate(new NavLocation("album", returnRoute, album, artist, Scope: resolvedScope));
    }

    private void OpenAlbumForTrack(TrackDto track)
    {
        try
        {
            if (!TrackActions.CanViewAlbum(track))
            {
                AppLogger.Diag("MainWindow.OpenAlbumForTrack", $"Ignored track without valid album metadata (sourceKind={track.SourceKind})");
                return;
            }
            var album = TrackActions.CleanAlbumName(track.Album);
            var artist = TrackActions.ResolveAlbumArtist(track);
            var scope = TrackActions.ResolveAlbumScope(track);
            var returnRoute = !string.IsNullOrWhiteSpace(_activeNav)
                && !string.Equals(_activeNav, "playing", StringComparison.Ordinal)
                ? _activeNav
                : (scope == "server" ? "servers" : "local");
            _activeNav = returnRoute;
            OpenAlbum(album, artist, returnRoute, scope);
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.OpenAlbumForTrack", $"Failed to open album view (sourceKind={track.SourceKind})", ex);
        }
    }

    private void OpenArtist(string artist, string returnRoute, string scope = "all", string artistId = "", string source = "")
    {
        var resolvedScope = string.IsNullOrWhiteSpace(scope) ? "all" : scope;
        _artistScope = resolvedScope;
        Navigate(new NavLocation("artist", returnRoute, Artist: artist, ServerAccount: source, Scope: resolvedScope, ArtistId: artistId));
    }

    private void OpenArtistForTrack(TrackDto track)
    {
        try
        {
            if (!TrackActions.CanViewArtist(track))
            {
                AppLogger.Diag("MainWindow.OpenArtistForTrack", $"Ignored track without valid artist metadata (sourceKind={track.SourceKind})");
                return;
            }
            var artist = TrackActions.ResolvePrimaryArtist(track);
            var scope = TrackActions.ResolveAlbumScope(track);
            var returnRoute = !string.IsNullOrWhiteSpace(_activeNav)
                && !string.Equals(_activeNav, "playing", StringComparison.Ordinal)
                ? _activeNav
                : (scope == "server" ? "servers" : "local");
            _activeNav = returnRoute;
            OpenArtist(artist, returnRoute, scope, track.ArtistId, track.Source);
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.OpenArtistForTrack", $"Failed to open artist view (sourceKind={track.SourceKind})", ex);
        }
    }

    private void OpenPlaylist(string name) =>
        Navigate(new NavLocation("playlist", "lists", Playlist: name, SubTab: "0"));

    private void OpenServerPlaylist(string account, string id, string name, string returnRoute = "lists") =>
        Navigate(new NavLocation("serverPlaylist", returnRoute, Playlist: name, ServerAccount: account, ServerPlaylistId: id, SubTab: "0"));

    private void ApplyRoute(string tag, string subTab = "")
    {
        _activeNav = tag;
        _activeQuickPlaylistKey = "";
        SyncSidebarSelection();
        HideAllPages();
        HomeTitle.Text = LocalizationService.Get("Home");
        SettingsTitle.Text = LocalizationService.Get("Settings");
        HomeStatusText.Text = LocalizationService.Get("Migration in progress");
        switch (tag)
        {
            case "home":
                ShowHome(subTab);
                TriggerServerSyncCheck("navigate");
                break;
            case "search":
                ShowSearch(subTab);
                break;
            case "playing":
                ShowNowPlaying(subTab);
                break;
            case "local":
                ShowCollection("local", LocalizationService.Get("Local music"),
                    LocalizationService.Get("Local subtitle"), showScan: true, showRefresh: true, subTab: subTab);
                break;
            case "servers":
                ShowCollection("server", LocalizationService.Get("Music servers"),
                    _state.Accounts.Count == 0 ? "尚未连接音乐服务器" : $"{_state.Accounts.Count} 个音乐服务器账号",
                    showRefresh: true, subTab: subTab);
                TriggerServerSyncCheck("navigate");
                break;
            case "stars":
                ShowCollection("favorites", LocalizationService.Get("Favorites"),
                    LocalizationService.Get("Favorites subtitle"), showRefresh: true, subTab: subTab);
                break;
            case "lists":
                ShowPlaylists();
                TriggerServerSyncCheck("navigate", includePlaylists: true);
                break;
            case "recent":
                ShowRecentPlays();
                break;
            case "stats":
                ShowListeningStats();
                break;
            case "offlineCache":
                ShowOfflineCache();
                break;
            case "onlineLibrary":
                ShowOnlineLibrary();
                break;
            case "radios":
                ShowRadio();
                break;
            case "ambient":
                ShowAmbient();
                break;
            case "queue":
                ShowQueue();
                break;
            case "together":
                ShowTogether();
                break;
            case "settings":
                SettingsPanel.Visibility = Visibility.Visible;
                _activeCollection = null;
                BuildMigrationStatusList();
                ApplySettingsTab(string.IsNullOrWhiteSpace(subTab) ? _settingsTab : subTab);
                UpdateContentCardBleed();
                break;
            default:
                ShowHome();
                break;
        }
    }

    private void HideAllPages()
    {
        if (_fullPlayerOpen) SetExpandedPlayer(false);
        _uploadTimer?.Stop();
        HomePanel.Visibility = Visibility.Collapsed;
        SettingsPanel.Visibility = Visibility.Collapsed;
        PageHost.Visibility = Visibility.Collapsed;
        SyncNowPlayingUiActive();
        UpdateContentCardBleed();
    }

    private void ShowCollection(string scope, string title, string subtitle,
        string playlist = "", bool showScan = false, bool showRefresh = false, string subTab = "")
    {
        var key = scope + "|" + playlist;
        if (!_collectionCache.TryGetValue(key, out var view))
        {
            view = new CollectionView();
            view.AlbumOpened += (album, artist) => OpenAlbum(album, artist, _activeNav, view.Scope);
            view.ArtistOpened += artist => OpenArtist(artist, _activeNav, view.Scope);
            view.TabChanged += tab => PushSubTabHistory(tab.ToString());
            view.ServerPlaylistOpened += (account, id, name) => OpenServerPlaylist(account, id, name, _activeNav);
            view.PickAndAddFolderRequested += PickAndAddFolderAsync;
            view.BackRequested += () => GoBack();
            view.PlaylistMutated += (acct, pid) =>
            {
                _playlistsView?.InvalidatePlaylistCache(acct, pid);
                _ = RefreshQuickServerPlaylistsAsync(force: true);
            };
            view.PlaylistDeleted += () =>
            {
                _collectionCache.Remove(key);
                if (_historyIndex > 0) GoBack();
                else NavigateMainRoute("lists");
            };
            view.Configure(_backend, scope, title, subtitle, playlist, showScan, showRefresh);
            view.AttachSettingsStore(_settingsStore);
            if (_collectionCache.Count >= MaxCachedCollections)
            {
                var oldest = _collectionCache.Keys.FirstOrDefault();
                if (oldest is not null) _collectionCache.Remove(oldest);
            }
            _collectionCache[key] = view;
        }
        else if (!_restoringHistory)
        {
            _ = view.RefreshAsync(silent: true);
        }
        if (int.TryParse(subTab, out var targetTab))
        {
            view.SetTabFromHistory(targetTab);
        }
        PageHost.Content = view;
        PageHost.Visibility = Visibility.Visible;
        _activeCollection = view;
        view.UpdateState(_state);
    }

    private void ApplyAlbum(string album, string artist, string returnRoute)
    {
        _albumName = album;
        _albumArtistName = artist;
        _albumReturnRoute = returnRoute;
        var key = "album|" + _albumScope + "|" + album + "|" + artist;
        if (!_albumCache.TryGetValue(key, out var view))
        {
            view = new AlbumView();
            view.BackRequested += GoBack;
            view.Configure(_backend, album, artist, _albumScope);
            if (_albumCache.Count >= MaxCachedAlbums)
            {
                var oldest = _albumCache.Keys.FirstOrDefault();
                if (oldest is not null)
                {
                    if (_albumCache.TryGetValue(oldest, out var evicted)) evicted.CancelPending();
                    _albumCache.Remove(oldest);
                }
            }
            _albumCache[key] = view;
        }
        _albumView = view;
        view.UpdateState(_state);
        HideAllPages();
        PageHost.Content = view;
        PageHost.Visibility = Visibility.Visible;
        _activeCollection = null;
        foreach (var item in _navItems) item.SetSelected(item.NavKey == returnRoute);
    }

    private void ApplyArtist(string artist, string returnRoute, string artistId = "", string source = "")
    {
        _albumName = "";
        _albumArtistName = artist;
        _albumReturnRoute = returnRoute;
        var key = "artist|" + _artistScope + "|" + artist + "|" + artistId + "|" + source;
        if (!_albumCache.TryGetValue(key, out var view))
        {
            view = new AlbumView();
            view.BackRequested += GoBack;
            view.AlbumOpened += (album, albumArtist) => OpenAlbum(album, albumArtist, returnRoute, _artistScope);
            view.ConfigureArtist(_backend, artist, _artistScope, artistId, source);
            if (_albumCache.Count >= MaxCachedAlbums)
            {
                var oldest = _albumCache.Keys.FirstOrDefault();
                if (oldest is not null)
                {
                    if (_albumCache.TryGetValue(oldest, out var evicted)) evicted.CancelPending();
                    _albumCache.Remove(oldest);
                }
            }
            _albumCache[key] = view;
        }
        _albumView = view;
        view.UpdateState(_state);
        HideAllPages();
        PageHost.Content = view;
        PageHost.Visibility = Visibility.Visible;
        _activeCollection = null;
        foreach (var item in _navItems) item.SetSelected(item.NavKey == returnRoute);
    }

    private void ApplyPlaylist(string name, string subTab = "")
    {
        HideAllPages();
        _activeNav = "lists";
        _activeQuickPlaylistKey = "qp:local:" + name;
        ShowCollection("playlist", name, "本地歌单", playlist: name, showRefresh: true, subTab: subTab);
        SyncSidebarSelection();
    }

    private void ApplyServerPlaylist(string account, string id, string name, string returnRoute = "lists", string subTab = "")
    {
        HideAllPages();
        var key = "serverPlaylist|" + account + "|" + id;
        if (!_collectionCache.TryGetValue(key, out var view))
        {
            view = new CollectionView();
            view.AlbumOpened += (album, artist) => OpenAlbum(album, artist, returnRoute, "all");
            view.ArtistOpened += artist => OpenArtist(artist, returnRoute, "all");
            view.TabChanged += tab => PushSubTabHistory(tab.ToString());
            view.BackRequested += () => GoBack();
            view.PlaylistMutated += (acct, pid) =>
            {
                _playlistsView?.InvalidatePlaylistCache(acct, pid);
                _ = RefreshQuickServerPlaylistsAsync(force: true);
            };
            view.PlaylistDeleted += () =>
            {
                _collectionCache.Remove(key);
                if (_historyIndex > 0) GoBack();
                else NavigateMainRoute("lists");
            };
            view.ConfigureServerPlaylist(_backend, account, id, name);
            if (_collectionCache.Count >= MaxCachedCollections)
            {
                var oldest = _collectionCache.Keys.FirstOrDefault();
                if (oldest is not null) _collectionCache.Remove(oldest);
            }
            _collectionCache[key] = view;
        }
        else if (!_restoringHistory)
        {
            _ = view.RefreshAsync(silent: true);
        }
        if (int.TryParse(subTab, out var targetTab))
        {
            view.SetTabFromHistory(targetTab);
        }
        PageHost.Content = view;
        PageHost.Visibility = Visibility.Visible;
        _activeCollection = view;
        view.UpdateState(_state);
        _activeNav = returnRoute;
        _activeQuickPlaylistKey = $"qp:server:{account}:{id}";
        SyncSidebarSelection();
    }

    private void ShowHome(string subTab = "")
    {
        var isNew = _homeView is null;
        if (_homeView is null)
        {
            _homeView = new HomeView();
            _homeView.AlbumOpened += (album, artist) => OpenAlbum(album, artist, "home");
            _homeView.SectionChanged += section => PushSubTabHistory(section);
            _homeView.Configure(_backend);
        }
        if (!string.IsNullOrWhiteSpace(subTab))
        {
            _homeView.SetSectionFromHistory(subTab);
        }
        _homeView.SetHandoffEntries(_latestHandoffEntries);
        PageHost.Content = _homeView;
        PageHost.Visibility = Visibility.Visible;
        _activeCollection = null;
        if (!isNew && !_restoringHistory)
        {
            _homeView.OnNavigatedTo();
        }
    }

    private bool _fullPlayerOpen;
    private bool _fullPlayerClosing;
    private int _fullPlayerAnimGen;

    private void SetExpandedPlayer(bool expanded)
    {
        if (_nowPlayingView is null) return;
        if (expanded)
        {
            var alreadyOpen = _fullPlayerOpen && !_fullPlayerClosing
                && FullPlayerHost.Visibility == Visibility.Visible
                && ReferenceEquals(FullPlayerHost.Content, _nowPlayingView);
            var interruptingClose = _fullPlayerClosing;
            _fullPlayerOpen = true;
            UpdateBarLyricVisibility();
            _fullPlayerClosing = false;
            var gen = ++_fullPlayerAnimGen;
            if (ReferenceEquals(PageHost.Content, _nowPlayingView)) PageHost.Content = null;
            FullPlayerHost.Content = _nowPlayingView;
            _nowPlayingView.SetExpanded(true);
            SyncNowPlayingUiActive();
            FullPlayerHost.Visibility = Visibility.Visible;
            if (alreadyOpen)
            {
                HideChromeForFullPlayer();
            }
            else
            {
                AnimateFullPlayer(true, gen, resetStart: !interruptingClose, () => HideChromeForFullPlayer());
            }
            ApplyFullPlayerCaptionColors(visible: true);
            ApplyDwm(!_nowPlayingView.IsLightSurfaceActive);
        }
        else
        {
            var wasOpen = _fullPlayerOpen;
            if (!wasOpen && _fullPlayerClosing) return; // collapse animation already in flight
            _fullPlayerOpen = false;
            UpdateBarLyricVisibility();
            var gen = ++_fullPlayerAnimGen;
            if (wasOpen && FullPlayerHost.Visibility == Visibility.Visible
                && ReferenceEquals(FullPlayerHost.Content, _nowPlayingView))
            {
                _fullPlayerClosing = true;
                AnimateFullPlayer(false, gen, resetStart: false, () =>
                {
                    _fullPlayerClosing = false;
                    FinishFullPlayerCollapse();
                });
            }
            else
            {
                _fullPlayerClosing = false;
                FinishFullPlayerCollapse();
            }
            SidebarPanel.Visibility = Visibility.Visible;
            SidebarChrome.Visibility = Visibility.Visible;
            PlayerBar.Visibility = Visibility.Visible;
            WindowBrandControl.Visibility = Visibility.Visible;
            ThemeToggleButton.Visibility = Visibility.Visible;
            Grid.SetColumn(ContentCard, 1);
            Grid.SetColumnSpan(ContentCard, 1);
            UpdateContentCardBleed();
        }
    }

    private void UpdateContentCardBleed()
    {
        // All 10 pages live strictly inside the unified inset rounded ContentCard (Row 1, Column 1)
        // below the 32px top title bar, so the outer shell and canvas frame never jump on page switch.
        Grid.SetRow(ContentCard, 1);
        Grid.SetRowSpan(ContentCard, 1);

        if (_fullPlayerOpen) return;
        var native = AppWindow.TitleBar;
        native.ButtonForegroundColor = _palette.Text;
        native.ButtonInactiveForegroundColor = _palette.Faint;
        native.ButtonHoverBackgroundColor = Color.FromArgb(0x26, _palette.Text.R, _palette.Text.G, _palette.Text.B);
        native.ButtonHoverForegroundColor = _palette.Text;
        native.ButtonPressedBackgroundColor = Color.FromArgb(0x44, _palette.Text.R, _palette.Text.G, _palette.Text.B);
        ThemeToggleIcon.Foreground = new SolidColorBrush(QuickToggleIconColor(_palette));
        ApplySidebarChrome(_palette, animate: true);
        ApplyDwm(ShouldUseDarkDwm());
    }

    private void ApplyFullPlayerCaptionColors(bool visible)
    {
        if (!_fullPlayerOpen) return;
        var native = AppWindow.TitleBar;
        if (visible)
        {
            var isLight = _nowPlayingView?.IsLightSurfaceActive == true;
            native.ButtonForegroundColor = isLight ? Color.FromArgb(255, 34, 38, 46) : Color.FromArgb(255, 240, 245, 255);
            native.ButtonInactiveForegroundColor = isLight ? Color.FromArgb(160, 34, 38, 46) : Color.FromArgb(160, 240, 245, 255);
            native.ButtonHoverBackgroundColor = isLight ? Color.FromArgb(0x18, 0, 0, 0) : Color.FromArgb(0x28, 255, 255, 255);
            native.ButtonHoverForegroundColor = isLight ? Colors.Black : Colors.White;
            native.ButtonPressedBackgroundColor = isLight ? Color.FromArgb(0x28, 0, 0, 0) : Color.FromArgb(0x44, 255, 255, 255);
        }
        else
        {
            var transparent = Color.FromArgb(0, 255, 255, 255);
            native.ButtonForegroundColor = transparent;
            native.ButtonInactiveForegroundColor = transparent;
            native.ButtonHoverBackgroundColor = transparent;
            native.ButtonHoverForegroundColor = transparent;
            native.ButtonPressedBackgroundColor = transparent;
        }
    }

    private void HideChromeForFullPlayer()
    {
        if (!_fullPlayerOpen) return;
        SidebarPanel.Visibility = Visibility.Collapsed;
        SidebarChrome.Visibility = Visibility.Collapsed;
        PlayerBar.Visibility = Visibility.Collapsed;
        WindowBrandControl.Visibility = Visibility.Collapsed;
        ThemeToggleButton.Visibility = Visibility.Collapsed;
    }

    private void FinishFullPlayerCollapse()
    {
        if (_nowPlayingView is null) return;
        _nowPlayingView.SetExpanded(false);
        if (ReferenceEquals(FullPlayerHost.Content, _nowPlayingView)) FullPlayerHost.Content = null;
        FullPlayerHost.Visibility = Visibility.Collapsed;
        var visual = ElementCompositionPreview.GetElementVisual(FullPlayerHost);
        visual.StopAnimation("Opacity");
        visual.StopAnimation("Scale");
        visual.Opacity = 1f;
        visual.Scale = Vector3.One;
        if (_activeNav == "playing" && !ReferenceEquals(PageHost.Content, _nowPlayingView)
            && _currentLocation is not { Route: "playing", SubTab: "expanded" }
            && _currentLocation?.Kind is not "album" and not "artist")
        {
            PageHost.Content = _nowPlayingView;
            PageHost.Visibility = Visibility.Visible;
            if (_state is not null) _nowPlayingView.UpdateState(_state);
        SyncNowPlayingUiActive();
        }
        UpdateContentCardBleed();
    }

    private void AnimateFullPlayer(bool open, int gen, bool resetStart, Action onCompleted)
    {
        var visual = ElementCompositionPreview.GetElementVisual(FullPlayerHost);
        var compositor = visual.Compositor;
        var root = Content as FrameworkElement;
        var width = (float)Math.Max(1, root?.ActualWidth ?? FullPlayerHost.ActualWidth);
        var height = (float)Math.Max(1, root?.ActualHeight ?? FullPlayerHost.ActualHeight);
        visual.CenterPoint = new Vector3(width / 2f, height / 2f, 0f);
        if (open && resetStart)
        {
            visual.StopAnimation("Opacity");
            visual.StopAnimation("Scale");
            visual.Opacity = 0f;
            visual.Scale = new Vector3(0.90f, 0.90f, 1f);
        }
        var easing = open
            ? compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f))
            : compositor.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0f), new Vector2(0.2f, 1f));
        var duration = TimeSpan.FromMilliseconds(open ? 260 : 220);
        var targetScale = open ? 1f : 0.90f;
        var targetOpacity = open ? 1f : 0f;

        var scale = compositor.CreateVector3KeyFrameAnimation();
        scale.InsertKeyFrame(1f, new Vector3(targetScale, targetScale, 1f), easing);
        scale.Duration = duration;
        var opacity = compositor.CreateScalarKeyFrameAnimation();
        opacity.InsertKeyFrame(1f, targetOpacity, easing);
        opacity.Duration = duration;

        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        visual.StartAnimation("Scale", scale);
        visual.StartAnimation("Opacity", opacity);
        batch.Completed += (_, _) =>
        {
            TryEnqueueIfAlive(() =>
            {
                if (gen != _fullPlayerAnimGen) return; // superseded by a newer open/close
                visual.Opacity = targetOpacity;
                visual.Scale = new Vector3(targetScale, targetScale, 1f);
                onCompleted();
            });
        };
        batch.End();
    }

    private void PlayerEscape(Microsoft.UI.Xaml.Input.KeyboardAccelerator sender, Microsoft.UI.Xaml.Input.KeyboardAcceleratorInvokedEventArgs args)
    {
        if (_nowPlayingView?.TryCloseDrawer() == true)
        {
            args.Handled = true;
            return;
        }
        if (!_fullPlayerOpen) return;
        ExitFullNowPlaying();
        args.Handled = true;
    }

    private void ShowNowPlaying(string subTab = "")
    {
        if (_nowPlayingView is null)
        {
            _nowPlayingView = new NowPlayingView();
            _nowPlayingView.Configure(_backend, _lyricsStore);
            _nowPlayingView.ExpansionRequested += expanded =>
            {
                if (!expanded) ExitFullNowPlaying();
                else OpenFullNowPlaying();
            };
            _nowPlayingView.BackRequested += ExitFullNowPlaying;
            _nowPlayingView.PreviousRequested += () => RequestRelativeTrackSwitch(-1);
            _nowPlayingView.NextRequested += () => RequestRelativeTrackSwitch(+1);
            _nowPlayingView.DesktopLyricsToggleRequested += async () =>
            {
                await ThemedDialogs.RunSafeAsync(async () =>
                {
                    if (_backend is null) return;
                    var next = !(_playbackSettings?.Overlay == true);
                    await PatchPlaybackAsync("overlay", next);
                    await SyncDesktopLyricsAsync(next);
                }, "MainWindow.DesktopLyricsToggle");
            };
            _nowPlayingView.ChromeVisibilityChanged += visible => ApplyFullPlayerCaptionColors(visible);
            _nowPlayingView.AmbientTopColorChanged += topColor =>
            {
                _fullPlayerTopColor = topColor;
                if (_fullPlayerOpen)
                {
                    ApplyFullPlayerCaptionColors(visible: true);
                    ApplyDwm(!(_nowPlayingView?.IsLightSurfaceActive == true));
                }
                else
                {
                    UpdateContentCardBleed();
                }
            };
            if (_playbackSettings != null) _nowPlayingView.ApplyPlaybackSettings(_playbackSettings);
            else _ = EnsureSettingsPlaybackAsync();
        }
        var wantExpanded = subTab == "expanded";
        if (!wantExpanded && !_fullPlayerClosing)
        {
            if (ReferenceEquals(FullPlayerHost.Content, _nowPlayingView)) FullPlayerHost.Content = null;
            PageHost.Content = _nowPlayingView;
            PageHost.Visibility = Visibility.Visible;
        }
        _activeCollection = null;
        if (_state is not null) _nowPlayingView.UpdateState(_state);
        SyncNowPlayingUiActive();
        SetExpandedPlayer(wantExpanded);
        UpdateContentCardBleed();
    }

    private void ShowSearch(string subTab = "")
    {
        if (_searchView is null)
        {
            _searchView = new SearchView();
            _searchView.Configure(_backend);
            _searchView.UpdateState(_state);
            _searchView.AlbumOpened += (album, artist) => OpenAlbum(album, artist, "search");
            _searchView.ArtistOpened += artist => OpenArtist(artist, "search");
            _searchView.TabChanged += tab => PushSubTabHistory(tab);
        }
        else
        {
            _searchView.UpdateState(_state);
        }
        if (!string.IsNullOrWhiteSpace(subTab))
        {
            _searchView.SetTabFromHistory(subTab);
        }
        PageHost.Content = _searchView;
        PageHost.Visibility = Visibility.Visible;
        _activeCollection = null;
        if (!_restoringHistory) TryEnqueueIfAlive(() => _searchView.FocusQuery());
    }

    private void ShowPlaylists()
    {
        if (_playlistsView is null)
        {
            _playlistsView = new PlaylistsView();
            _playlistsView.Configure(_backend);
            _playlistsView.PlaylistOpened += OpenPlaylist;
            _playlistsView.ServerPlaylistOpened += (account, id, name) => OpenServerPlaylist(account, id, name, "lists");
            _playlistsView.ServerPlaylistsUpdated += SyncQuickServerPlaylists;
        }
        if (!_restoringHistory) _playlistsView.Update(_state);
        PageHost.Content = _playlistsView;
        PageHost.Visibility = Visibility.Visible;
        _activeCollection = null;
    }

    private void ShowTogether()
    {
        if (_togetherView is null)
        {
            _togetherView = new TogetherView();
            _togetherView.Configure(_backend);
        }
        PageHost.Content = _togetherView;
        PageHost.Visibility = Visibility.Visible;
        _activeCollection = null;
        SyncTogetherUiActive();
        _ = _togetherView.EnsureLoadedAsync();
    }

    private void ShowQueue()
    {
        if (_queueView is null)
        {
            _queueView = new QueueView();
            _queueView.Configure(_backend);
        }
        _queueView.Update(_state);
        PageHost.Content = _queueView;
        PageHost.Visibility = Visibility.Visible;
        _activeCollection = null;
    }

    private void ShowOnlineLibrary()
    {
        if (_onlineLibraryView is null)
        {
            _onlineLibraryView = new OnlineLibraryView();
            _onlineLibraryView.OpenPluginSettingsRequested += () =>
                Navigate(new NavLocation("main", "settings", SubTab: "plugins"));
            _onlineLibraryView.OpenSearchRequested += () =>
                Navigate(new NavLocation("main", "search"));
            _onlineLibraryView.Configure(_backend);
        }
        else
        {
            _ = _onlineLibraryView.RefreshPluginsAsync();
        }
        PageHost.Content = _onlineLibraryView;
        PageHost.Visibility = Visibility.Visible;
        _activeCollection = null;
    }

    private void ShowRecentPlays()
    {
        if (_recentPlaysView is null)
        {
            _recentPlaysView = new RecentPlaysView();
            _recentPlaysView.Configure(_backend);
        }
        _recentPlaysView.UpdateState(_state);
        _ = _recentPlaysView.LoadAsync();
        PageHost.Content = _recentPlaysView;
        PageHost.Visibility = Visibility.Visible;
        _activeCollection = null;
    }

    private void ShowListeningStats()
    {
        if (_listeningStatsView is null)
        {
            _listeningStatsView = new ListeningStatsView();
            _listeningStatsView.Configure(_backend);
            _listeningStatsView.ArtistOpened += artist => OpenArtist(artist, "stats", "all");
            _listeningStatsView.SettingsRequested += () =>
            {
                NavigateMainRoute("settings");
                ApplySettingsTab("audio");
            };
        }
        _ = _listeningStatsView.LoadAsync();
        PageHost.Content = _listeningStatsView;
        PageHost.Visibility = Visibility.Visible;
        _activeCollection = null;
    }

    private void ShowOfflineCache()
    {
        if (_offlineCacheView is null)
        {
            _offlineCacheView = new OfflineCacheView();
            _offlineCacheView.Configure(_backend);
        }
        _ = _offlineCacheView.LoadAsync();
        PageHost.Content = _offlineCacheView;
        PageHost.Visibility = Visibility.Visible;
        _activeCollection = null;
    }

    private void ShowAmbient()
    {
        if (_ambientView is null)
        {
            _ambientView = new AmbientView(_ambientEngine, _hwnd);
        }
        PageHost.Content = _ambientView;
        PageHost.Visibility = Visibility.Visible;
        _activeCollection = null;
        SyncAmbientUiActive();
    }

    private void ShowRadio()
    {
        if (_radioView is null)
        {
            _radioView = new RadioView();
            _radioView.Configure(_backend);
        }
        PageHost.Content = _radioView;
        PageHost.Visibility = Visibility.Visible;
        _activeCollection = null;
        if (_restoringHistory) _ = _radioView.EnsureLoadedAsync();
        else _ = _radioView.ResetToDefaultAsync();
    }

}
