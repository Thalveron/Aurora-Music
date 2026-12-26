using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Library;

/// <summary>Local and real server playlists displayed as compact 2x2 four-album-art square tiles.</summary>
public sealed partial class PlaylistsView : UserControl
{
    private const string ScopeAll = "__ALL__";
    private const string ScopeLocal = "__LOCAL__";
    private const int PlaylistSectionBatchSize = 36;

    private sealed record SelectablePlaylist(
        string SelectionKey,
        bool IsServer,
        string Name,
        string Account = "",
        string ServerId = "");

    private BackendClient? _backend;
    private CoverCache? _covers;
    private BackendState _lastState = new();
    private IReadOnlyList<ServerPlaylistDto> _serverPlaylists = Array.Empty<ServerPlaylistDto>();
    private readonly Dictionary<string, IReadOnlyList<string>> _serverCoverKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> _selectedKeys = new(StringComparer.Ordinal);
    private readonly List<(SelectablePlaylist Item, PlaylistMosaicCard Card)> _visibleCards = new();
    private string _activeScope = ScopeAll;
    private string _localSignature = "";
    private string _serverSyncSignature = "";
    private bool _loadingServer;
    private bool _multiSelectMode;
    private int _toastSeq;
    private readonly Button _multiSelectButton;
    private readonly FontIcon _multiSelectIcon;
    private readonly TextBlock _multiSelectText;
    private readonly RefreshButton _refreshButton;
    private readonly Button _createButton;

    public event Action<string>? PlaylistOpened;
    public event Action<string, string, string>? ServerPlaylistOpened;
    public event Action<IReadOnlyList<ServerPlaylistDto>>? ServerPlaylistsUpdated;

    public PlaylistsView()
    {
        InitializeComponent();
        Header.Title = LocalizationService.Get("My playlists");

        _multiSelectIcon = new FontIcon { Glyph = "\uE762", FontSize = 12.5 };
        _multiSelectText = new TextBlock { Text = "多选", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        var msPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        msPanel.Children.Add(_multiSelectIcon);
        msPanel.Children.Add(_multiSelectText);
        _multiSelectButton = new Button
        {
            Content = msPanel,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 5, 10, 5),
        };
        _multiSelectButton.Click += (_, _) => SetMultiSelectMode(!_multiSelectMode);

        _refreshButton = new RefreshButton();
        _refreshButton.Click += async (_, _) =>
        {
            try { await RefreshServerPlaylistsAsync(force: true); }
            catch (Exception ex) { AppLogger.Warn("PlaylistsView.Refresh", ex.Message); }
        };

        _createButton = new Button
        {
            Content = LocalizationService.Get("New playlist"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 5, 12, 5),
        };
        _createButton.Click += async (_, _) =>
        {
            try { await CreatePlaylistAsync(); }
            catch (Exception ex) { AppLogger.Warn("PlaylistsView.Create", ex.Message); }
        };

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(_multiSelectButton);
        actions.Children.Add(_refreshButton);
        actions.Children.Add(_createButton);
        Header.Actions = actions;
        UpdateSubtitle();
    }

    public void Configure(BackendClient backend)
    {
        _backend = backend;
        _covers = CoverCache.For(backend);
        RefreshLocalization();
    }

    public double CaptureScrollOffset() => PlaylistsScroll.VerticalOffset;

    public void RestoreScrollOffset(double offset)
    {
        if (offset <= 0) return;
        DispatcherQueue.TryEnqueue(() => PlaylistsScroll.ChangeView(null, offset, null, true));
    }

    public void RefreshLocalization()
    {
        Header.Title = LocalizationService.Get("My playlists");
        _refreshButton.RefreshLocalization();
        _createButton.Content = LocalizationService.Get("New playlist");
        BatchDeleteText.Text = LocalizationService.Get("Delete playlists");
        BatchCancelButton.Content = LocalizationService.Get("Cancel");
        UpdateSubtitle();
        UpdateBatchBar();
        Rebuild();
    }

    public void InvalidatePlaylistCache(string? serverAccount = null, string? serverId = null)
    {
        if (!string.IsNullOrEmpty(serverAccount) && !string.IsNullOrEmpty(serverId))
        {
            _serverCoverKeys.Remove(serverAccount + "|" + serverId);
        }
        else
        {
            _serverCoverKeys.Clear();
        }
        _ = RefreshServerPlaylistsAsync(force: false, silent: false);
    }

    private void UpdateSubtitle()
    {
        var total = _lastState.Playlists.Count + _serverPlaylists.Count;
        var baseText = LocalizationService.Get("Playlists subtitle");
        Header.Subtitle = LocalizationService.IsChinese
            ? $"{baseText} · 共 {total} 个"
            : $"{baseText} · {total} total";
    }

    public void Update(BackendState state)
    {
        _lastState = state;
        var localSignature = string.Join(",", state.Playlists.Select(p =>
            $"{p.Name}|{p.Count}|{p.IsPublic}|{string.Join(';', p.CoverKeys)}"));
        var serverSyncSignature = string.Join(",",
            state.Accounts.Where(a => a.Enabled).Select(a => $"{a.Key}:{a.Status}")) +
            $"|{state.ServerPlaylistsCount}";
        var localChanged = localSignature != _localSignature;
        if (localChanged)
        {
            _localSignature = localSignature;
            Rebuild();
        }
        if (serverSyncSignature != _serverSyncSignature)
        {
            _serverSyncSignature = serverSyncSignature;
            _ = RefreshServerPlaylistsAsync();
        }
        UpdateSubtitle();
    }

    public async Task RefreshServerPlaylistsAsync(bool force = false, bool silent = false)
    {
        if (_backend is null || !_backend.IsRunning || _loadingServer) return;
        _loadingServer = true;
        if (force)
        {
            _refreshButton.IsRefreshing = true;
            _serverCoverKeys.Clear();
        }
        try
        {
            if (force)
            {
                await _backend.RefreshServerAsync();
            }
            var fresh = await _backend.RequestServerPlaylistsAsync();
            var unchanged = !force && silent && fresh.Count == _serverPlaylists.Count && !fresh.Where((pl, idx) =>
                pl.Account != _serverPlaylists[idx].Account ||
                pl.Id != _serverPlaylists[idx].Id ||
                pl.Name != _serverPlaylists[idx].Name ||
                pl.Subtitle != _serverPlaylists[idx].Subtitle ||
                pl.IsPublic != _serverPlaylists[idx].IsPublic).Any();
            if (unchanged) return;
            _serverPlaylists = fresh;
            ServerPlaylistsUpdated?.Invoke(_serverPlaylists);
            foreach (var pl in _serverPlaylists)
            {
                if (pl.CoverKeys.Count > 0)
                {
                    _serverCoverKeys[pl.Account + "|" + pl.Id] = pl.CoverKeys;
                }
            }
            Rebuild();
            if (force)
            {
                _ = ShowToastAsync(LocalizationService.Get("Playlists refreshed"));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("PlaylistsView.RefreshServerPlaylistsAsync", $"Refresh server playlists failed (force={force})", ex);
            if (force)
            {
                _ = ShowToastAsync((LocalizationService.Get("Refresh failed: ")) + ex.Message);
            }
            if (!silent) Rebuild();
        }
        finally
        {
            _loadingServer = false;
            _refreshButton.IsRefreshing = false;
        }
    }

    private void SetMultiSelectMode(bool enabled)
    {
        _multiSelectMode = enabled;
        if (!enabled)
        {
            _selectedKeys.Clear();
        }
        foreach (var (item, card) in _visibleCards)
        {
            card.SelectionMode = enabled;
            card.IsSelected = enabled && _selectedKeys.Contains(item.SelectionKey);
        }
        UpdateBatchBar();
    }

    private void UpdateBatchBar()
    {
        _multiSelectText.Text = _multiSelectMode
            ? (LocalizationService.Get("Done"))
            : (LocalizationService.Get("Select"));
        if (_multiSelectMode)
        {
            _multiSelectButton.Background = (Brush)Application.Current.Resources["SelectedBrush"];
            _multiSelectIcon.Foreground = (Brush)Application.Current.Resources["AccentBrush"];
        }
        else
        {
            _multiSelectButton.ClearValue(Button.BackgroundProperty);
            _multiSelectIcon.ClearValue(FontIcon.ForegroundProperty);
        }

        BatchBar.Visibility = _multiSelectMode ? Visibility.Visible : Visibility.Collapsed;
        var count = _selectedKeys.Count;
        BatchCountText.Text = LocalizationService.IsChinese ? $"已选 {count} 个" : $"{count} selected";
        BatchDeleteButton.IsEnabled = count > 0;

        var visibleCount = _visibleCards.Count;
        var allSelected = visibleCount > 0 && _visibleCards.All(x => _selectedKeys.Contains(x.Item.SelectionKey));
        BatchSelectAllButton.IsEnabled = visibleCount > 0;
        BatchSelectAllButton.Content = allSelected
            ? LocalizationService.Get("Deselect all")
            : LocalizationService.Get("Select all");
    }

    private void BatchSelectAll_Click(object sender, RoutedEventArgs e)
    {
        if (_visibleCards.Count == 0) return;
        var allSelected = _visibleCards.All(x => _selectedKeys.Contains(x.Item.SelectionKey));
        if (allSelected)
        {
            foreach (var (item, card) in _visibleCards)
            {
                _selectedKeys.Remove(item.SelectionKey);
                card.IsSelected = false;
            }
        }
        else
        {
            foreach (var (item, card) in _visibleCards)
            {
                _selectedKeys.Add(item.SelectionKey);
                card.IsSelected = true;
            }
        }
        UpdateBatchBar();
    }

    private void BatchCancel_Click(object sender, RoutedEventArgs e) => SetMultiSelectMode(false);

    private async void BatchDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null || _selectedKeys.Count == 0) return;
        var targets = _visibleCards
            .Where(x => _selectedKeys.Contains(x.Item.SelectionKey))
            .Select(x => x.Item)
            .ToList();
        if (targets.Count == 0) return;

        var localTargets = targets.Where(t => !t.IsServer).ToList();
        var serverTargets = targets.Where(t => t.IsServer).ToList();
        var summaryParts = new List<string>();
        if (localTargets.Count > 0) summaryParts.Add($"{localTargets.Count} 个本地歌单");
        if (serverTargets.Count > 0) summaryParts.Add($"{serverTargets.Count} 个服务器歌单");
        var message = LocalizationService.IsChinese
            ? $"确定删除选中的 {string.Join("和 ", summaryParts)}（共 {targets.Count} 个）？"
            : $"Delete the {targets.Count} selected playlists?";
        var warning = serverTargets.Count > 0
            ? (LocalizationService.IsChinese
                ? "注意：服务器歌单删除后会立即从音乐服务器移除且无法恢复。"
                : "Warning: Server playlists will be permanently removed from the server.")
            : "";

        bool confirmed;
        try
        {
            confirmed = await ThemedDialogs.ShowConfirmDeleteAsync(
                this,
                LocalizationService.Get("Delete playlists"),
                message,
                warning,
                LocalizationService.Get("Delete"));
        }
        catch (Exception ex) { AppLogger.Warn("PlaylistsView.BatchDelete", ex.Message); return; }
        if (!confirmed) return;

        BatchDeleteButton.IsEnabled = false;
        var deleted = 0;
        var failed = 0;
        try
        {
            foreach (var item in targets)
            {
                try
                {
                    if (item.IsServer)
                    {
                        await _backend.EditServerPlaylistAsync(item.Account, item.ServerId, "delete");
                        _serverCoverKeys.Remove(item.Account + "|" + item.ServerId);
                    }
                    else
                    {
                        await _backend.EditPlaylistAsync("delete", item.Name, "");
                    }
                    deleted++;
                }
                catch (Exception itemEx)
                {
                    AppLogger.Warn("PlaylistsView.BatchDeleteItem", $"Failed deleting playlist '{item.Name}'", itemEx);
                    failed++;
                }
            }

            SetMultiSelectMode(false);
            if (serverTargets.Count > 0)
            {
                await RefreshServerPlaylistsAsync(force: false, silent: false);
            }
            UpdateSubtitle();
            _ = ShowToastAsync(failed == 0
                ? (LocalizationService.IsChinese ? $"已删除 {deleted} 个歌单" : $"Deleted {deleted} playlists")
                : (LocalizationService.IsChinese ? $"已删除 {deleted} 个歌单，{failed} 个失败" : $"Deleted {deleted}, {failed} failed"));
        }
        catch (Exception ex)
        {
            AppLogger.Error("PlaylistsView.BatchDelete", "Batch delete failed", ex);
            _ = ShowToastAsync((LocalizationService.IsChinese ? "批量删除失败：" : "Batch delete failed: ") + ex.Message);
        }
        finally
        {
            if (BatchDeleteButton is not null)
            {
                BatchDeleteButton.IsEnabled = _multiSelectMode && _selectedKeys.Count > 0;
            }
            UpdateBatchBar();
        }
    }

    private void BuildFilterBar(List<IGrouping<string, ServerPlaylistDto>> serverGroups)
    {
        FilterBar.Children.Clear();
        var validScopes = new HashSet<string>(StringComparer.Ordinal) { ScopeAll, ScopeLocal };
        foreach (var g in serverGroups) validScopes.Add(g.Key);
        if (!validScopes.Contains(_activeScope)) _activeScope = ScopeAll;

        void AddChip(string scopeKey, string label)
        {
            var selected = _activeScope == scopeKey;
            var btn = new Button
            {
                Content = label,
                CornerRadius = new CornerRadius(8),
                FontSize = 12.5,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(12, 5, 12, 5),
                Background = selected
                    ? (Brush)Application.Current.Resources["SelectedBrush"]
                    : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            };
            FeatureTypography.Apply(btn, selected);
            btn.Click += (_, _) =>
            {
                if (_activeScope == scopeKey) return;
                _activeScope = scopeKey;
                // Defer Rebuild to avoid clearing FilterBar synchronously inside its own child Click handler.
                DispatcherQueue.TryEnqueue(Rebuild);
            };
            FilterBar.Children.Add(btn);
        }

        AddChip(ScopeAll, LocalizationService.Get("All playlists"));
        AddChip(ScopeLocal, LocalizationService.IsChinese
            ? $"本地歌单 ({_lastState.Playlists.Count})"
            : $"Local ({_lastState.Playlists.Count})");
        foreach (var group in serverGroups)
        {
            var first = group.First();
            var title = string.IsNullOrWhiteSpace(first.AccountName)
                ? (_lastState.Accounts.FirstOrDefault(a => a.Key == group.Key)?.DisplayName ?? group.Key)
                : first.AccountName;
            AddChip(group.Key, $"{title} ({group.Count()})");
        }
    }

    private void Rebuild()
    {
        PlaylistList.Children.Clear();
        _visibleCards.Clear();
        var serverGroups = _serverPlaylists.GroupBy(p => p.Account).ToList();
        BuildFilterBar(serverGroups);
        UpdateSubtitle();

        var showLocal = _activeScope is ScopeAll or ScopeLocal;
        var hasLocal = showLocal && _lastState.Playlists.Count > 0;
        var visibleServerGroups = _activeScope == ScopeAll
            ? serverGroups
            : _activeScope == ScopeLocal
                ? new List<IGrouping<string, ServerPlaylistDto>>()
                : serverGroups.Where(g => g.Key == _activeScope).ToList();
        var hasServer = visibleServerGroups.Count > 0;

        EmptyText.Visibility = !hasLocal && !hasServer ? Visibility.Visible : Visibility.Collapsed;

        if (hasLocal)
        {
            AddPagedPlaylistSection(
                $"本地歌单 · {_lastState.Playlists.Count}",
                _lastState.Playlists,
                BuildLocalCard);
        }

        foreach (var group in visibleServerGroups)
        {
            var items = group.ToList();
            var first = items[0];
            var groupTitle = string.IsNullOrWhiteSpace(first.AccountName)
                ? (_lastState.Accounts.FirstOrDefault(a => a.Key == group.Key)?.DisplayName ?? group.Key)
                : first.AccountName;
            AddPagedPlaylistSection(
                $"服务器歌单 · {groupTitle} · {items.Count}",
                items,
                BuildServerCard);
        }

        // Drop any selected keys no longer present.
        var validKeys = _visibleCards.Select(x => x.Item.SelectionKey).ToHashSet(StringComparer.Ordinal);
        _selectedKeys.RemoveWhere(k => !validKeys.Contains(k));
        UpdateBatchBar();
    }

    private void AddPagedPlaylistSection<T>(string heading, IReadOnlyList<T> items, Func<T, PlaylistMosaicCard> cardFactory)
    {
        var section = new StackPanel { Spacing = 10 };
        section.Children.Add(SectionHeading(heading));
        var grid = new WrapPanel { HorizontalSpacing = 14, VerticalSpacing = 16, UniformFill = true, MinItemWidth = 152, MaxItemWidth = 216 };
        section.Children.Add(grid);
        var rendered = 0;
        Button? moreBtn = null;

        void AppendBatch()
        {
            if (moreBtn is not null)
            {
                section.Children.Remove(moreBtn);
                moreBtn = null;
            }
            var end = Math.Min(items.Count, rendered + PlaylistSectionBatchSize);
            for (var i = rendered; i < end; i++)
            {
                grid.Children.Add(cardFactory(items[i]));
            }
            rendered = end;
            if (rendered < items.Count)
            {
                var btn = new Button
                {
                    Content = LocalizationService.IsChinese
                        ? $"显示更多（已显示 {rendered} / {items.Count}）"
                        : $"Show more ({rendered} / {items.Count})",
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(14, 6, 14, 6),
                    CornerRadius = new CornerRadius(8),
                    FontSize = 12.5,
                };
                btn.Click += (_, _) =>
                {
                    AppendBatch();
                    UpdateBatchBar();
                };
                moreBtn = btn;
                section.Children.Add(btn);
            }
        }

        AppendBatch();
        PlaylistList.Children.Add(section);
    }

    private static TextBlock SectionHeading(string text) => new()
    {
        Text = text,
        FontSize = 12.5,
        FontWeight = FontWeights.SemiBold,
        Foreground = (Brush)Application.Current.Resources["MutedBrush"],
        Margin = new Thickness(4, 2, 0, 0),
    };

    private PlaylistMosaicCard BuildLocalCard(PlaylistInfo playlist)
    {
        var name = playlist.Name;
        var count = playlist.Count;
        var isPublic = playlist.IsPublic;
        var selKey = "local|" + name;
        var item = new SelectablePlaylist(selKey, IsServer: false, Name: name);
        var card = new PlaylistMosaicCard(name, $"{count} 首")
        {
            SelectionMode = _multiSelectMode,
            IsSelected = _multiSelectMode && _selectedKeys.Contains(selKey),
        };
        card.Click += (_, _) =>
        {
            if (_multiSelectMode)
            {
                if (!_selectedKeys.Remove(selKey)) _selectedKeys.Add(selKey);
                card.IsSelected = _selectedKeys.Contains(selKey);
                UpdateBatchBar();
                return;
            }
            PlaylistOpened?.Invoke(name);
        };

        var flyout = ThemedDialogs.ApplyFlyoutTheme(new MenuFlyout());
        var rename = new MenuFlyoutItem { Text = "重命名" };
        rename.Click += async (_, _) => await RenamePlaylistAsync(name);
        var visibility = new MenuFlyoutItem { Text = isPublic ? "设为私密" : "设为公开" };
        visibility.Click += async (_, _) =>
        {
            if (_backend is null) return;
            try
            {
                await _backend.SetPlaylistVisibilityAsync(name, !isPublic);
                _ = ShowToastAsync(isPublic ? "已设为私密歌单" : "已设为公开歌单");
            }
            catch (Exception ex) { _ = ShowToastAsync("修改可见性失败：" + ex.Message); }
        };
        var delete = new MenuFlyoutItem { Text = "删除" };
        delete.Click += async (_, _) => await DeletePlaylistAsync(name, count);
        flyout.Items.Add(rename);
        flyout.Items.Add(visibility);
        flyout.Items.Add(delete);
        card.ContextFlyout = flyout;

        if (playlist.CoverKeys.Count > 0)
        {
            _ = card.LoadCoversAsync(_covers, playlist.CoverKeys);
        }
        _visibleCards.Add((item, card));
        return card;
    }

    private PlaylistMosaicCard BuildServerCard(ServerPlaylistDto playlist)
    {
        var subtitle = string.IsNullOrWhiteSpace(playlist.Subtitle) ? "服务器歌单" : playlist.Subtitle;
        var selKey = "server|" + playlist.Account + "|" + playlist.Id;
        var item = new SelectablePlaylist(selKey, IsServer: true, Name: playlist.Name, Account: playlist.Account, ServerId: playlist.Id);
        var card = new PlaylistMosaicCard(playlist.Name, subtitle, badgeGlyph: "\uE753")
        {
            SelectionMode = _multiSelectMode,
            IsSelected = _multiSelectMode && _selectedKeys.Contains(selKey),
        };
        card.Click += (_, _) =>
        {
            if (_multiSelectMode)
            {
                if (!_selectedKeys.Remove(selKey)) _selectedKeys.Add(selKey);
                card.IsSelected = _selectedKeys.Contains(selKey);
                UpdateBatchBar();
                return;
            }
            ServerPlaylistOpened?.Invoke(playlist.Account, playlist.Id, playlist.Name);
        };

        var flyout = ThemedDialogs.ApplyFlyoutTheme(new MenuFlyout());
        var rename = new MenuFlyoutItem { Text = "重命名" };
        rename.Click += async (_, _) =>
        {
            var next = await ThemedDialogs.ShowRenamePlaylistAsync(this, "重命名服务器歌单", playlist.Name);
            if (next is null || _backend is null) return;
            try
            {
                await _backend.EditServerPlaylistAsync(playlist.Account, playlist.Id, "rename", next);
                await RefreshServerPlaylistsAsync();
                _ = ShowToastAsync($"已重命名为「{next}」");
            }
            catch (Exception ex) { _ = ShowToastAsync("重命名失败：" + ex.Message); }
        };
        var visibility = new MenuFlyoutItem { Text = playlist.IsPublic ? "设为私密" : "设为公开" };
        visibility.Click += async (_, _) =>
        {
            if (_backend is null) return;
            try
            {
                await _backend.EditServerPlaylistAsync(playlist.Account, playlist.Id, "public", isPublic: !playlist.IsPublic);
                await RefreshServerPlaylistsAsync();
                _ = ShowToastAsync(playlist.IsPublic ? "已设为私密歌单" : "已设为公开歌单");
            }
            catch (Exception ex) { _ = ShowToastAsync("修改可见性失败：" + ex.Message); }
        };
        var delete = new MenuFlyoutItem { Text = "删除服务器歌单" };
        delete.Click += async (_, _) =>
        {
            if (_backend is null) return;
            bool confirmed;
            try
            {
                confirmed = await ThemedDialogs.ShowConfirmDeleteAsync(
                    this,
                    "删除服务器歌单",
                    $"确定删除服务器歌单「{playlist.Name}」？",
                    "此操作会立即从音乐服务器删除该歌单且无法恢复。",
                    "确认删除");
            }
            catch (Exception ex) { AppLogger.Warn("PlaylistsView.DeleteServer", ex.Message); return; }
            if (!confirmed) return;
            try
            {
                await _backend.EditServerPlaylistAsync(playlist.Account, playlist.Id, "delete");
                _serverCoverKeys.Remove(playlist.Account + "|" + playlist.Id);
                await RefreshServerPlaylistsAsync();
                _ = ShowToastAsync($"已删除歌单「{playlist.Name}」");
            }
            catch (Exception ex) { _ = ShowToastAsync("删除歌单失败：" + ex.Message); }
        };
        flyout.Items.Add(rename);
        flyout.Items.Add(visibility);
        flyout.Items.Add(delete);
        card.ContextFlyout = flyout;

        _ = LoadServerCardCoversAsync(card, playlist);
        _visibleCards.Add((item, card));
        return card;
    }

    private async Task LoadServerCardCoversAsync(PlaylistMosaicCard card, ServerPlaylistDto playlist)
    {
        var cacheKey = playlist.Account + "|" + playlist.Id;
        if (_serverCoverKeys.TryGetValue(cacheKey, out var cached) && cached.Count > 0)
        {
            await card.LoadCoversAsync(_covers, cached);
            return;
        }
        if (playlist.CoverKeys.Count > 0)
        {
            _serverCoverKeys[cacheKey] = playlist.CoverKeys;
            await card.LoadCoversAsync(_covers, playlist.CoverKeys);
            return;
        }
        if (_backend is null) return;
        try
        {
            var keys = await _backend.RequestServerPlaylistCoversAsync(playlist.Account, playlist.Id);
            if (keys.Count > 0)
            {
                _serverCoverKeys[cacheKey] = keys;
                await card.LoadCoversAsync(_covers, keys);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Diag("PlaylistsView.LoadServerPlaylistMosaicAsync", ex.Message);
        }
    }

    private async Task CreatePlaylistAsync()
    {
        if (_backend is null) return;
        var result = await ThemedDialogs.ShowCreatePlaylistAsync(this, _lastState.Accounts);
        if (result is null) return;
        var (name, account) = result.Value;
        try
        {
            if (string.IsNullOrEmpty(account))
            {
                await _backend.EditPlaylistAsync("create", name, name);
            }
            else
            {
                await _backend.CreateServerPlaylistAsync(account, name);
                await RefreshServerPlaylistsAsync();
            }
            _ = ShowToastAsync($"已创建歌单「{name}」");
        }
        catch (Exception ex)
        {
            _ = ShowToastAsync("创建歌单失败：" + ex.Message);
        }
    }

    private async Task RenamePlaylistAsync(string oldName)
    {
        if (_backend is null) return;
        var next = await ThemedDialogs.ShowRenamePlaylistAsync(this, "重命名歌单", oldName);
        if (next is null || next == oldName) return;
        try
        {
            await _backend.EditPlaylistAsync("rename", oldName, next);
            _ = ShowToastAsync($"已重命名为「{next}」");
        }
        catch (Exception ex)
        {
            _ = ShowToastAsync("重命名失败：" + ex.Message);
        }
    }

    private async Task DeletePlaylistAsync(string name, int count)
    {
        if (_backend is null) return;
        bool confirmed;
        try
        {
            confirmed = await ThemedDialogs.ShowConfirmDeleteAsync(
                this,
                "删除本地歌单",
                $"确定删除本地歌单「{name}」（含 {count} 首歌曲记录）？",
                "仅删除歌单列表，不会删除磁盘上的音频文件。",
                "确认删除");
        }
        catch (Exception ex) { AppLogger.Warn("PlaylistsView.DeleteLocal", ex.Message); return; }
        if (!confirmed) return;
        try
        {
            await _backend.EditPlaylistAsync("delete", name, "");
            _ = ShowToastAsync($"已删除歌单「{name}」");
        }
        catch (Exception ex)
        {
            _ = ShowToastAsync("删除歌单失败：" + ex.Message);
        }
    }

    private async Task ShowToastAsync(string message)
    {
        var seq = ++_toastSeq;
        ToastText.Text = message;
        ToastBanner.Visibility = Visibility.Visible;
        try
        {
            await Task.Delay(2500);
            if (seq == _toastSeq) ToastBanner.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            AppLogger.Diag("PlaylistsView.LoadServerPlaylistMosaicAsync", ex.Message);
        }
    }
}
