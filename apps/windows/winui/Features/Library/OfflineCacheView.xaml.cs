using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Library;

/// <summary>
/// Offline Cache & Downloads management page.
/// Reuses a stable virtualized ListView template updated in-place in ContainerContentChanging.
/// Never deletes the currently playing file or user local library folders.
/// </summary>
public sealed partial class OfflineCacheView : UserControl
{
    private BackendClient? _backend;
    private OfflineSummaryDto _summary = new();
    private readonly ObservableCollection<OfflineItemDto> _visibleItems = new();
    private readonly Dictionary<Grid, RowSlot> _slots = new();
    private string _sortMode = "recent";
    private string _statusFilter = "all";
    private bool _loading;

    private sealed class RowSlot
    {
        public OfflineItemDto? Item;
        public TextBlock? Title;
        public TextBlock? Artist;
        public TextBlock? Source;
        public Border? FormatBadge;
        public TextBlock? Format;
        public TextBlock? Size;
        public TextBlock? Time;
        public Button? FolderBtn;
        public Button? DeleteBtn;
    }

    public OfflineCacheView()
    {
        InitializeComponent();
        ItemsList.ItemsSource = _visibleItems;
        DownloadManager.TasksChanged += OnDownloadTasksChanged;
        Unloaded += (_, _) => DownloadManager.TasksChanged -= OnDownloadTasksChanged;
        Loaded += (_, _) =>
        {
            DownloadManager.TasksChanged -= OnDownloadTasksChanged;
            DownloadManager.TasksChanged += OnDownloadTasksChanged;
            RefreshDownloadQueue();
        };
        RefreshLocalization();
        UpdateSortButtons();
    }

    public void Configure(BackendClient backend)
    {
        _backend = backend;
        RefreshLocalization();
    }

    public double CaptureScrollOffset() => FindScrollViewer(ItemsList)?.VerticalOffset ?? 0;

    public void RestoreScrollOffset(double offset)
    {
        if (offset <= 0) return;
        DispatcherQueue.TryEnqueue(() => FindScrollViewer(ItemsList)?.ChangeView(null, offset, null, true));
    }

    public void RefreshLocalization()
    {
        Header.Title = LocalizationService.Get("Offline cache & downloads");
        Header.Subtitle = LocalizationService.Get("Offline cache subtitle");
        KpiTotalLabel.Text = LocalizationService.Get("Total storage used");
        KpiAudioLabel.Text = LocalizationService.Get("Audio cache size");
        KpiArtworkLabel.Text = LocalizationService.Get("Artwork cache size");
        KpiItemsLabel.Text = LocalizationService.Get("Cached & downloaded tracks");
        FilterBox.PlaceholderText = LocalizationService.Get("Search offline items placeholder");
        FilterAllBtn.Content = LocalizationService.Get("Filter all");
        FilterNormalBtn.Content = LocalizationService.Get("Filter cached tracks");
        FilterOrphanBtn.Content = _summary.OrphanCount > 0
            ? $"{LocalizationService.Get("Filter orphan cache")} ({_summary.OrphanCount})"
            : LocalizationService.Get("Filter orphan cache");
        SortRecentBtn.Content = LocalizationService.Get("Sort by time");
        SortSizeBtn.Content = LocalizationService.Get("Sort by size");
        RefreshBtn.RefreshLocalization();
        ClearMenuLabel.Text = LocalizationService.Get("Clear cache menu");
        ColTitle.Text = LocalizationService.Get("Song title");
        ColArtist.Text = LocalizationService.Get("Artist");
        ColSource.Text = LocalizationService.Get("Source");
        ColFormat.Text = LocalizationService.Get("Format");
        ColSize.Text = LocalizationService.Get("File size");
        ColTime.Text = LocalizationService.Get("Modified time");
        ColActions.Text = LocalizationService.Get("Actions");
        EmptyTitleText.Text = LocalizationService.Get("No offline items yet");
        EmptyHintText.Text = LocalizationService.Get("Offline cache empty hint");
        DownloadQueueTitle.Text = LocalizationService.Get("Download queue");
        ClearCompletedDownloadsBtn.Content = LocalizationService.Get("Clear completed downloads");
        UpdateKpis();
        RebindRealizedRows();
        RefreshDownloadQueue();
    }

    private void OnDownloadTasksChanged()
    {
        if (DispatcherQueue.HasThreadAccess) RefreshDownloadQueue();
        else DispatcherQueue.TryEnqueue(RefreshDownloadQueue);
    }

    private void ClearCompletedDownloads_Click(object sender, RoutedEventArgs e)
    {
        DownloadManager.ClearFinished();
    }

    private void RefreshDownloadQueue()
    {
        var tasks = DownloadManager.SnapshotTasks();
        if (tasks.Count == 0)
        {
            DownloadQueueCard.Visibility = Visibility.Collapsed;
            DownloadQueueList.Children.Clear();
            return;
        }

        DownloadQueueCard.Visibility = Visibility.Visible;
        var activeCount = tasks.Count(t => t.Status is DownloadTaskStatus.Queued or DownloadTaskStatus.Downloading);
        DownloadQueueCount.Text = activeCount > 0 ? $"({activeCount}/{tasks.Count})" : $"({tasks.Count})";
        ClearCompletedDownloadsBtn.IsEnabled = tasks.Any(t => t.Status is DownloadTaskStatus.Completed or DownloadTaskStatus.Failed);

        var dark = ThemedDialogs.IsAppDark;
        var headingBrush = (Brush)Application.Current.Resources["HeadingBrush"];
        var mutedBrush = (Brush)Application.Current.Resources["MutedBrush"];
        var successBrush = new SolidColorBrush(dark
            ? Windows.UI.Color.FromArgb(255, 0x6E, 0xE7, 0xB7)
            : Windows.UI.Color.FromArgb(255, 0x11, 0x7A, 0x46));
        var errorBrush = new SolidColorBrush(dark
            ? Windows.UI.Color.FromArgb(255, 0xF8, 0x71, 0x71)
            : Windows.UI.Color.FromArgb(255, 0xDC, 0x26, 0x26));
        var accentBrush = (Brush)Application.Current.Resources["AccentBrush"];

        DownloadQueueList.Children.Clear();
        foreach (var task in tasks.Take(20))
        {
            var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(6, 4, 6, 4) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { Spacing = 3 };
            var titleText = string.IsNullOrWhiteSpace(task.Artist)
                ? task.Title
                : $"{task.Title} · {task.Artist}";
            left.Children.Add(new TextBlock
            {
                Text = titleText,
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                Foreground = headingBrush,
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });

            if (task.Status == DownloadTaskStatus.Downloading)
            {
                left.Children.Add(new ProgressBar
                {
                    Minimum = 0,
                    Maximum = 100,
                    Value = task.ProgressPercent,
                    IsIndeterminate = task.ProgressPercent <= 0,
                    Height = 3,
                });
            }
            else if (task.Status == DownloadTaskStatus.Failed && !string.IsNullOrWhiteSpace(task.ErrorMessage))
            {
                left.Children.Add(new TextBlock
                {
                    Text = task.ErrorMessage,
                    FontSize = 11.5,
                    Foreground = errorBrush,
                    MaxLines = 1,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
            }

            var (statusText, statusBrush) = task.Status switch
            {
                DownloadTaskStatus.Queued => (LocalizationService.Get("Download status queued"), mutedBrush),
                DownloadTaskStatus.Downloading => (
                    task.ProgressPercent > 0
                        ? string.Format(LocalizationService.Get("Download status downloading percent"), task.ProgressPercent)
                        : LocalizationService.Get("Download status downloading"),
                    accentBrush),
                DownloadTaskStatus.Completed => (LocalizationService.Get("Download status completed"), successBrush),
                _ => (LocalizationService.Get("Download status failed"), errorBrush),
            };
            var statusLabel = new TextBlock
            {
                Text = statusText,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = statusBrush,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(statusLabel, 1);

            row.Children.Add(left);
            row.Children.Add(statusLabel);

            if (task.Status == DownloadTaskStatus.Completed &&
                (!string.IsNullOrWhiteSpace(task.FilePath) || !string.IsNullOrWhiteSpace(task.Directory)))
            {
                var capturedFile = task.FilePath;
                var capturedDir = task.Directory;
                var openBtn = new Button
                {
                    Width = 28,
                    Height = 28,
                    Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(0),
                    Background = new SolidColorBrush(Colors.Transparent),
                    Content = new FontIcon { Glyph = "\uE838", FontSize = 13, Foreground = mutedBrush },
                    VerticalAlignment = VerticalAlignment.Center,
                };
                ToolTipService.SetToolTip(openBtn, LocalizationService.Get("Open folder"));
                openBtn.Click += (_, _) => DownloadManager.OpenFolderOrSelectFile(capturedFile, capturedDir);
                Grid.SetColumn(openBtn, 2);
                row.Children.Add(openBtn);
            }

            DownloadQueueList.Children.Add(row);
        }
    }

    public async Task LoadAsync(bool silent = false)
    {
        if (_backend is null || _loading) return;
        _loading = true;
        if (!silent) RefreshBtn.IsRefreshing = true;
        try
        {
            _summary = await _backend.RequestOfflineSummaryAsync();
            Header.Subtitle = LocalizationService.Get("Offline cache subtitle");
            UpdateKpis();
            ApplyFilterAndSort();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("OfflineCacheView.Load", $"Failed to load offline cache summary: {ex.Message}", ex);
            if (!silent)
            {
                Header.Subtitle = LocalizationService.Get("Refresh failed: ") + ex.Message;
            }
        }
        finally
        {
            _loading = false;
            RefreshBtn.IsRefreshing = false;
        }
    }

    private void UpdateKpis()
    {
        KpiTotalValue.Text = FormatBytes(_summary.TotalBytes);
        KpiAudioValue.Text = FormatBytes(_summary.AudioCacheBytes);
        KpiArtworkValue.Text = FormatBytes(_summary.ArtworkCacheBytes);
        KpiItemsValue.Text = _summary.ItemCount.ToString("N0");
        ClearMenuBtn.IsEnabled = _summary.AudioCacheBytes > 0 || _summary.ArtworkCacheBytes > 0 || _summary.OrphanCount > 0;
        FilterOrphanBtn.Content = _summary.OrphanCount > 0
            ? $"{LocalizationService.Get("Filter orphan cache")} ({_summary.OrphanCount})"
            : LocalizationService.Get("Filter orphan cache");
    }

    private void UpdateSortButtons()
    {
        var selected = (Brush)Application.Current.Resources["SelectedBrush"];
        var transparent = new SolidColorBrush(Colors.Transparent);
        var activeFg = (Brush)Application.Current.Resources["ActiveHeadingBrush"];
        var mutedFg = (Brush)Application.Current.Resources["MutedBrush"];

        void StyleBtn(Button b, bool active)
        {
            b.Background = active ? selected : transparent;
            b.Foreground = active ? activeFg : mutedFg;
            b.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }

        StyleBtn(FilterAllBtn, _statusFilter == "all");
        StyleBtn(FilterNormalBtn, _statusFilter == "normal");
        StyleBtn(FilterOrphanBtn, _statusFilter == "orphan");
        StyleBtn(SortRecentBtn, _sortMode == "recent");
        StyleBtn(SortSizeBtn, _sortMode == "size");
    }

    private void ApplyFilterAndSort()
    {
        var q = (FilterBox.Text ?? "").Trim();
        IEnumerable<OfflineItemDto> query = _summary.Items;
        if (_statusFilter == "normal")
        {
            query = query.Where(item => !item.IsOrphan);
        }
        else if (_statusFilter == "orphan")
        {
            query = query.Where(item => item.IsOrphan);
        }
        if (!string.IsNullOrEmpty(q))
        {
            query = query.Where(item =>
                item.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.Artist.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                item.Format.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                FormatSourceLabel(item).Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        query = _sortMode == "size"
            ? query.OrderByDescending(i => i.SizeBytes).ThenByDescending(i => i.ModifiedAt)
            : query.OrderByDescending(i => i.ModifiedAt).ThenByDescending(i => i.SizeBytes);

        _visibleItems.Clear();
        foreach (var item in query)
        {
            _visibleItems.Add(item);
        }

        var hasItems = _visibleItems.Count > 0;
        ItemsList.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        TableHeaderHost.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        EmptyState.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ItemsList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        args.Handled = true;
        try
        {
            if (args.ItemContainer?.ContentTemplateRoot is not Grid root) return;
            if (!_slots.TryGetValue(root, out var slot))
            {
                slot = new RowSlot
                {
                    Title = root.FindName("RowTitle") as TextBlock,
                    Artist = root.FindName("RowArtist") as TextBlock,
                    Source = root.FindName("RowSource") as TextBlock,
                    FormatBadge = root.FindName("RowFormatBadge") as Border,
                    Format = root.FindName("RowFormat") as TextBlock,
                    Size = root.FindName("RowSize") as TextBlock,
                    Time = root.FindName("RowTime") as TextBlock,
                    FolderBtn = root.FindName("RowFolderBtn") as Button,
                    DeleteBtn = root.FindName("RowDeleteBtn") as Button,
                };
                _slots[root] = slot;
                WireRowEvents(root, slot);
            }

            if (args.InRecycleQueue)
            {
                slot.Item = null;
                return;
            }

            if (args.Item is not OfflineItemDto item) return;
            BindSlot(slot, item);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("OfflineCacheView.ContainerContentChanging", $"Bind row failed: {ex.Message}");
        }
    }

    private void WireRowEvents(Grid root, RowSlot slot)
    {
        root.PointerEntered += (_, _) => root.Background = (Brush)Application.Current.Resources["HoverBrush"];
        root.PointerExited += (_, _) => root.Background = new SolidColorBrush(Colors.Transparent);
        root.DoubleTapped += async (_, _) =>
        {
            if (_backend is null || slot.Item is not { } item) return;
            try
            {
                await _backend.PlayOfflineItemAsync(item);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("OfflineCacheView.Play", ex.Message);
            }
        };

        if (slot.FolderBtn is not null)
        {
            slot.FolderBtn.Click += (_, _) =>
            {
                if (slot.Item is not { } item || string.IsNullOrWhiteSpace(item.FilePath)) return;
                OpenContainingFolder(item.FilePath);
            };
        }

        if (slot.DeleteBtn is not null)
        {
            slot.DeleteBtn.Click += async (_, _) =>
            {
                if (slot.Item is not { } item) return;
                await DeleteItemAsync(item);
            };
        }
    }

    private void BindSlot(RowSlot slot, OfflineItemDto item)
    {
        slot.Item = item;
        if (slot.Title is not null)
        {
            slot.Title.Text = item.IsOrphan
                ? string.Format(LocalizationService.Get("Orphan cache title"), item.Title)
                : item.Title;
            slot.Title.Foreground = item.Playing
                ? (Brush)Application.Current.Resources["AccentBrush"]
                : item.IsOrphan
                    ? (Brush)Application.Current.Resources["MutedBrush"]
                    : (Brush)Application.Current.Resources["HeadingBrush"];
        }
        if (slot.Artist is not null)
        {
            slot.Artist.Text = item.IsOrphan
                ? LocalizationService.Get("Unlinked metadata")
                : (string.IsNullOrWhiteSpace(item.Artist) ? "—" : item.Artist);
        }
        if (slot.Source is not null) slot.Source.Text = FormatSourceLabel(item);
        if (slot.Format is not null && slot.FormatBadge is not null)
        {
            if (item.IsOrphan)
            {
                slot.Format.Text = LocalizationService.Get("Filter orphan cache");
                TrackFormatters.ApplyQualityBadgeStyle(slot.FormatBadge, slot.Format, TrackFormatters.QualityVisualStyle.Neutral, ThemedDialogs.IsAppDark);
                ThemedDialogs.SetToolTip(slot.FormatBadge, LocalizationService.Get("Unlinked metadata"));
            }
            else
            {
                var synthTrack = new TrackDto
                {
                    Title = item.Title,
                    Format = item.Format,
                    Tier = item.Tier,
                    SamplingRate = item.SamplingRate,
                    BitDepth = item.BitDepth,
                    ChannelCount = item.ChannelCount,
                    BitRate = item.BitRate,
                    FilePath = item.FilePath,
                };
                var badge = TrackFormatters.FormatQualityBadge(synthTrack, compact: true);
                slot.Format.Text = badge.Text;
                TrackFormatters.ApplyQualityBadgeStyle(slot.FormatBadge, slot.Format, badge.Style, ThemedDialogs.IsAppDark);
                var tip = badge.Tooltip;
                if (item.IsRaw)
                {
                    var rawHint = LocalizationService.Get("RAW original passthrough");
                    tip = string.IsNullOrWhiteSpace(tip) ? rawHint : $"{tip} · {rawHint}";
                }
                ThemedDialogs.SetToolTip(slot.FormatBadge, tip);
            }
        }
        if (slot.Size is not null) slot.Size.Text = FormatBytes(item.SizeBytes);
        if (slot.Time is not null)
        {
            slot.Time.Text = item.ModifiedAt > 0
                ? DateTimeOffset.FromUnixTimeMilliseconds(item.ModifiedAt).ToLocalTime().ToString("MM-dd HH:mm")
                : "—";
        }
        if (slot.FolderBtn is not null)
        {
            ToolTipService.SetToolTip(slot.FolderBtn, LocalizationService.Get("Open folder"));
        }
        if (slot.DeleteBtn is not null)
        {
            slot.DeleteBtn.IsEnabled = !item.Playing;
            ToolTipService.SetToolTip(slot.DeleteBtn,
                item.Playing
                    ? LocalizationService.Get("Cannot delete playing file")
                    : LocalizationService.Get("Delete"));
        }
    }

    private void RebindRealizedRows()
    {
        for (var i = 0; i < _visibleItems.Count; i++)
        {
            if (ItemsList.ContainerFromIndex(i) is ListViewItem { ContentTemplateRoot: Grid root } &&
                _slots.TryGetValue(root, out var slot) &&
                slot.Item is { } item)
            {
                BindSlot(slot, item);
            }
        }
    }

    private static string FormatSourceLabel(OfflineItemDto item)
    {
        if (item.IsOrphan) return LocalizationService.Get("Filter orphan cache");
        if (!string.IsNullOrWhiteSpace(item.PluginName)) return item.PluginName;
        if (string.Equals(item.Kind, "download", StringComparison.OrdinalIgnoreCase))
        {
            return LocalizationService.Get("Downloaded file");
        }
        return LocalizationService.Get("Audio cache item");
    }

    private static void OpenContainingFolder(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = true });
            }
            else
            {
                var dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("OfflineCacheView.OpenFolder", $"Failed to open folder: {ex.Message}");
        }
    }

    private async Task DeleteItemAsync(OfflineItemDto item)
    {
        if (_backend is null || XamlRoot is null || item.Playing) return;
        try
        {
            var dialog = new ContentDialog
            {
                Title = LocalizationService.Get("Delete offline item"),
                Content = new TextBlock
                {
                    Text = string.Format(LocalizationService.Get("Delete offline item confirm"), item.Title),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemedDialogs.PrimaryTextBrush(ThemedDialogs.IsAppDark),
                },
                PrimaryButtonText = LocalizationService.Get("Delete"),
                CloseButtonText = LocalizationService.Get("Cancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            var res = await ThemedDialogs.ShowSafeAsync(dialog, XamlRoot, destructive: true, context: "OfflineCacheView.DeleteItem");
            if (res != ContentDialogResult.Primary) return;

            var (deleted, error) = await _backend.DeleteOfflineItemAsync(item.Kind, item.FilePath);
            if (!deleted && !string.IsNullOrWhiteSpace(error))
            {
                AppLogger.Warn("OfflineCacheView.DeleteItem", error);
            }
            await LoadAsync(silent: true);
        }
        catch (Exception ex)
        {
            AppLogger.Error("OfflineCacheView.DeleteItem", "Failed to delete offline item", ex);
        }
    }

    private void ClearMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement anchor) return;
        var flyout = ThemedDialogs.ApplyFlyoutTheme(new MenuFlyout());

        if (_summary.OrphanCount > 0)
        {
            var orphanItem = new MenuFlyoutItem
            {
                Text = $"{LocalizationService.Get("Clear orphan cache")} ({_summary.OrphanCount} · {FormatBytes(_summary.OrphanBytes)})",
                Icon = new FontIcon { Glyph = "\uE74D" },
            };
            orphanItem.Click += (_, _) => _ = ClearOrphanAsync();
            flyout.Items.Add(orphanItem);
        }

        var artworkItem = new MenuFlyoutItem
        {
            Text = $"{LocalizationService.Get("Clear artwork cache")} ({FormatBytes(_summary.ArtworkCacheBytes)})",
            Icon = new FontIcon { Glyph = "\uEB9F" },
            IsEnabled = _summary.ArtworkCacheBytes > 0,
        };
        artworkItem.Click += (_, _) => _ = ClearArtworkAsync();
        flyout.Items.Add(artworkItem);

        var audioItem = new MenuFlyoutItem
        {
            Text = $"{LocalizationService.Get("Clear audio cache")} ({FormatBytes(_summary.AudioCacheBytes)})",
            Icon = new FontIcon { Glyph = "\uE8D6" },
            IsEnabled = _summary.AudioCacheBytes > 0,
        };
        audioItem.Click += (_, _) => _ = ClearAudioAsync();
        flyout.Items.Add(audioItem);

        flyout.ShowAt(anchor);
    }

    private async Task ClearAudioAsync()
    {
        if (_backend is null || XamlRoot is null) return;
        try
        {
            var sizeLabel = FormatBytes(_summary.AudioCacheBytes);
            var dialog = new ContentDialog
            {
                Title = LocalizationService.Get("Clear audio cache"),
                Content = new TextBlock
                {
                    Text = string.Format(LocalizationService.Get("Clear audio cache confirm with size"), sizeLabel),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemedDialogs.PrimaryTextBrush(ThemedDialogs.IsAppDark),
                },
                PrimaryButtonText = LocalizationService.Get("Clear audio cache"),
                CloseButtonText = LocalizationService.Get("Cancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            var res = await ThemedDialogs.ShowSafeAsync(dialog, XamlRoot, destructive: true, context: "OfflineCacheView.ClearAudio");
            if (res != ContentDialogResult.Primary) return;

            await _backend.ClearAudioCacheAsync();
            await LoadAsync(silent: true);
        }
        catch (Exception ex)
        {
            AppLogger.Error("OfflineCacheView.ClearAudio", "Failed to clear audio cache", ex);
        }
    }

    private async Task ClearArtworkAsync()
    {
        if (_backend is null || XamlRoot is null) return;
        try
        {
            var sizeLabel = FormatBytes(_summary.ArtworkCacheBytes);
            var dialog = new ContentDialog
            {
                Title = LocalizationService.Get("Clear artwork cache"),
                Content = new TextBlock
                {
                    Text = string.Format(LocalizationService.Get("Clear artwork cache confirm with size"), sizeLabel),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemedDialogs.PrimaryTextBrush(ThemedDialogs.IsAppDark),
                },
                PrimaryButtonText = LocalizationService.Get("Clear artwork cache"),
                CloseButtonText = LocalizationService.Get("Cancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            var res = await ThemedDialogs.ShowSafeAsync(dialog, XamlRoot, destructive: true, context: "OfflineCacheView.ClearArtwork");
            if (res != ContentDialogResult.Primary) return;

            await _backend.ClearArtworkCacheAsync();
            await LoadAsync(silent: true);
        }
        catch (Exception ex)
        {
            AppLogger.Error("OfflineCacheView.ClearArtwork", "Failed to clear artwork cache", ex);
        }
    }

    private async Task ClearOrphanAsync()
    {
        if (_backend is null || XamlRoot is null || _summary.OrphanCount <= 0) return;
        try
        {
            var sizeLabel = FormatBytes(_summary.OrphanBytes);
            var dialog = new ContentDialog
            {
                Title = LocalizationService.Get("Clear orphan cache"),
                Content = new TextBlock
                {
                    Text = string.Format(LocalizationService.Get("Clear orphan cache confirm"), _summary.OrphanCount, sizeLabel),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = ThemedDialogs.PrimaryTextBrush(ThemedDialogs.IsAppDark),
                },
                PrimaryButtonText = LocalizationService.Get("Clear orphan cache"),
                CloseButtonText = LocalizationService.Get("Cancel"),
                DefaultButton = ContentDialogButton.Close,
            };
            var res = await ThemedDialogs.ShowSafeAsync(dialog, XamlRoot, destructive: true, context: "OfflineCacheView.ClearOrphan");
            if (res != ContentDialogResult.Primary) return;

            await _backend.ClearOrphanCacheAsync();
            await LoadAsync(silent: true);
        }
        catch (Exception ex)
        {
            AppLogger.Error("OfflineCacheView.ClearOrphan", "Failed to clear orphan cache", ex);
        }
    }

    private void ToolbarGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        if (width <= 0) return;
        var compact = width < 860;
        if (compact)
        {
            Grid.SetRow(SearchHost, 0);
            Grid.SetColumn(SearchHost, 0);
            Grid.SetColumnSpan(SearchHost, 2);
            SearchHost.HorizontalAlignment = HorizontalAlignment.Stretch;
            SearchHost.Width = double.NaN;
            SearchHost.MaxWidth = double.PositiveInfinity;

            Grid.SetRow(ActionHost, 0);
            Grid.SetColumn(ActionHost, 2);
            Grid.SetColumnSpan(ActionHost, 1);

            Grid.SetRow(FilterSortHost, 1);
            Grid.SetColumn(FilterSortHost, 0);
            Grid.SetColumnSpan(FilterSortHost, 3);
            FilterSortHost.Margin = new Thickness(0, 8, 0, 0);
        }
        else
        {
            Grid.SetRow(SearchHost, 0);
            Grid.SetColumn(SearchHost, 0);
            Grid.SetColumnSpan(SearchHost, 1);
            SearchHost.HorizontalAlignment = HorizontalAlignment.Left;
            SearchHost.MaxWidth = 340;
            var filterW = FilterSortHost.ActualWidth > 0 ? FilterSortHost.ActualWidth : 360;
            var actionW = ActionHost.ActualWidth > 0 ? ActionHost.ActualWidth : 150;
            var avail = Math.Max(200, width - filterW - actionW - 28);
            SearchHost.Width = Math.Min(340, avail);

            Grid.SetRow(FilterSortHost, 0);
            Grid.SetColumn(FilterSortHost, 1);
            Grid.SetColumnSpan(FilterSortHost, 1);
            FilterSortHost.Margin = new Thickness(0);

            Grid.SetRow(ActionHost, 0);
            Grid.SetColumn(ActionHost, 2);
            Grid.SetColumnSpan(ActionHost, 1);
        }
    }

    private void FilterAll_Click(object sender, RoutedEventArgs e)
    {
        _statusFilter = "all";
        UpdateSortButtons();
        ApplyFilterAndSort();
    }

    private void FilterNormal_Click(object sender, RoutedEventArgs e)
    {
        _statusFilter = "normal";
        UpdateSortButtons();
        ApplyFilterAndSort();
    }

    private void FilterOrphan_Click(object sender, RoutedEventArgs e)
    {
        _statusFilter = "orphan";
        UpdateSortButtons();
        ApplyFilterAndSort();
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilterAndSort();

    private void SortRecent_Click(object sender, RoutedEventArgs e)
    {
        _sortMode = "recent";
        UpdateSortButtons();
        ApplyFilterAndSort();
    }

    private void SortSize_Click(object sender, RoutedEventArgs e)
    {
        _sortMode = "size";
        UpdateSortButtons();
        ApplyFilterAndSort();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await LoadAsync();

    internal static string FormatBytes(long bytes) => TrackFormatters.FormatBytes(bytes);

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
