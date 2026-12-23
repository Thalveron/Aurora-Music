using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Shell;
using AuroraWinUI.Features.Together;

namespace AuroraWinUI.Features.NowPlaying;

/// <summary>Full playback queue: play, reorder and remove entries, clear the queue.</summary>
public sealed partial class QueueView : UserControl
{
    private BackendClient? _backend;
    private BackendState? _lastState;
    private string _signature = "";
    private readonly System.Collections.ObjectModel.ObservableCollection<QueueItem> _items = new();
    private readonly Dictionary<Grid, QueueRowSlot> _rowSlots = new();

    private sealed class QueueRowSlot
    {
        public required Grid DragGrip { get; init; }
        public required Border DropIndicatorTop { get; init; }
        public required Border DropIndicatorBottom { get; init; }
        public required TextBlock NumberText { get; init; }
        public required TextBlock TitleText { get; init; }
        public required TextBlock ArtistText { get; init; }
        public required Button PlayButton { get; init; }
        public required Button UpButton { get; init; }
        public required Button DownButton { get; init; }
        public required Button RemoveButton { get; init; }
        public QueueItem? Item { get; set; }
        public bool IsDragging { get; set; }
        public bool DropAfter { get; set; }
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

    public QueueView()
    {
        InitializeComponent();
        QueueList.ItemsSource = _items;
        RefreshLocalization();
    }

    public void RefreshLocalization()
    {
        Header.Title = T("播放队列", "Play queue");
        HistoryButton.Content = T("播放历史", "Play history");
        ClearButton.Content = T("清空队列", "Clear queue");
        EmptyText.Text = T("播放队列为空。", "The play queue is empty.");
        UpdateSubtitle();
    }

    private void UpdateSubtitle()
    {
        if (_lastState is null)
        {
            Header.Subtitle = T("调整接下来的播放顺序", "Manage upcoming songs");
            return;
        }
        var total = Math.Max(_lastState.QueueCount, _lastState.Queue.Count);
        var currentPos = Math.Clamp(_lastState.QueueIndex + 1, 1, Math.Max(1, total));
        Header.Subtitle = TF("{0} 首 · 当前第 {1} 首", "{0} songs · Track #{1}", total, currentPos);
    }

    public void Configure(BackendClient backend) => _backend = backend;

    public void Update(BackendState state)
    {
        _lastState = state;
        var signature = state.QueueIndex + "|" + state.QueueOffset + "|" + state.QueueCount + "|" + state.Shuffle + "|"
            + string.Join(",", state.Queue.Select(item => item.Index + ":" + item.Key));
        if (signature == _signature) return;
        _signature = signature;
        _items.Clear();
        EmptyText.Visibility = state.Queue.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateSubtitle();
        for (var i = 0; i < state.Queue.Count; i++)
        {
            _items.Add(state.Queue[i]);
        }
    }

    private void QueueList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        args.Handled = true;
        if (args.ItemContainer.ContentTemplateRoot is not Grid root) return;
        if (!_rowSlots.TryGetValue(root, out var slot))
        {
            if (root.FindName("DragGrip") is not Grid dragGrip ||
                root.FindName("DropIndicatorTop") is not Border dropTop ||
                root.FindName("DropIndicatorBottom") is not Border dropBottom ||
                root.FindName("NumberText") is not TextBlock numberText ||
                root.FindName("TitleText") is not TextBlock titleText ||
                root.FindName("ArtistText") is not TextBlock artistText ||
                root.FindName("PlayButton") is not Button playButton ||
                root.FindName("UpButton") is not Button upButton ||
                root.FindName("DownButton") is not Button downButton ||
                root.FindName("RemoveButton") is not Button removeButton)
            {
                return;
            }
            slot = new QueueRowSlot
            {
                DragGrip = dragGrip,
                DropIndicatorTop = dropTop,
                DropIndicatorBottom = dropBottom,
                NumberText = numberText,
                TitleText = titleText,
                ArtistText = artistText,
                PlayButton = playButton,
                UpButton = upButton,
                DownButton = downButton,
                RemoveButton = removeButton,
            };
            _rowSlots[root] = slot;

            void SetGripHighlight(double opacity, bool accent)
            {
                slot.DragGrip.Opacity = opacity;
                var fill = (Brush)Application.Current.Resources[accent ? "AccentBrush" : "MutedBrush"];
                foreach (var child in slot.DragGrip.Children)
                {
                    if (child is Microsoft.UI.Xaml.Shapes.Ellipse dot) dot.Fill = fill;
                }
            }

            root.PointerEntered += (_, _) =>
            {
                if (!slot.IsDragging) SetGripHighlight(0.75, accent: false);
            };
            root.PointerExited += (_, _) =>
            {
                if (!slot.IsDragging) SetGripHighlight(0.24, accent: false);
            };
            root.DragStarting += (_, e) =>
            {
                if (slot.Item is not { } current) return;
                slot.IsDragging = true;
                SetGripHighlight(1.0, accent: true);
                e.Data.SetText($"{current.Index}|{current.Key}");
                e.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
            };
            root.DropCompleted += (_, _) =>
            {
                slot.IsDragging = false;
                SetGripHighlight(0.24, accent: false);
                slot.DropIndicatorTop.Visibility = Visibility.Collapsed;
                slot.DropIndicatorBottom.Visibility = Visibility.Collapsed;
            };
            root.DragOver += (_, e) =>
            {
                e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
                var pos = e.GetPosition(root);
                var after = pos.Y >= root.ActualHeight * 0.5;
                slot.DropAfter = after;
                slot.DropIndicatorTop.Visibility = after ? Visibility.Collapsed : Visibility.Visible;
                slot.DropIndicatorBottom.Visibility = after ? Visibility.Visible : Visibility.Collapsed;
            };
            root.DragLeave += (_, _) =>
            {
                slot.DropIndicatorTop.Visibility = Visibility.Collapsed;
                slot.DropIndicatorBottom.Visibility = Visibility.Collapsed;
            };
            root.Drop += async (_, e) =>
            {
                slot.DropIndicatorTop.Visibility = Visibility.Collapsed;
                slot.DropIndicatorBottom.Visibility = Visibility.Collapsed;
                try
                {
                    if (_backend is null || slot.Item is not { } target) return;
                    if (!e.DataView.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text)) return;
                    var raw = await e.DataView.GetTextAsync();
                    var sep = raw.IndexOf('|');
                    var idxPart = sep >= 0 ? raw[..sep] : raw;
                    var fromKey = sep >= 0 ? raw[(sep + 1)..] : "";
                    if (!int.TryParse(idxPart, out var from) || from < 0) return;
                    var insertIndex = slot.DropAfter ? target.Index + 1 : target.Index;
                    var dest = from < insertIndex ? insertIndex - 1 : insertIndex;
                    var maxIdx = Math.Max(0, (_lastState is not null ? Math.Max(_lastState.QueueCount, _items.Count) : _items.Count) - 1);
                    dest = Math.Clamp(dest, 0, maxIdx);
                    if (from == dest) return;
                    e.Handled = true;
                    // Optimistic in-place reorder in visible window
                    var fromLocal = -1;
                    var toLocal = -1;
                    for (var i = 0; i < _items.Count; i++)
                    {
                        if (_items[i].Index == from) fromLocal = i;
                        if (_items[i].Index == dest) toLocal = i;
                    }
                    if (fromLocal >= 0 && toLocal >= 0 && fromLocal != toLocal)
                    {
                        _items.Move(fromLocal, toLocal);
                    }
                    await _backend.MoveQueueAsync(from, dest, fromKey);
                }
                catch (Exception ex) { AppLogger.Warn("QueueView.Drop", ex.Message); }
            };
            playButton.Click += async (_, _) =>
            {
                if (_backend is null || slot.Item is not { } current) return;
                try { await _backend.PlayQueueIndexAsync(current.Index, current.Key); }
                catch (Exception ex) { AppLogger.Warn("QueueView.Play", ex.Message); }
            };
            upButton.Click += async (_, _) =>
            {
                if (_backend is null || slot.Item is not { } current || current.Index <= 0) return;
                try { await _backend.MoveQueueAsync(current.Index, current.Index - 1, current.Key); }
                catch (Exception ex) { AppLogger.Warn("QueueView.Up", ex.Message); }
            };
            downButton.Click += async (_, _) =>
            {
                if (_backend is null || slot.Item is not { } current) return;
                try { await _backend.MoveQueueAsync(current.Index, current.Index + 1, current.Key); }
                catch (Exception ex) { AppLogger.Warn("QueueView.Down", ex.Message); }
            };
            removeButton.Click += async (_, _) =>
            {
                if (_backend is null || slot.Item is not { } current) return;
                try { await _backend.RemoveQueueAsync(current.Index, current.Key); }
                catch (Exception ex) { AppLogger.Warn("QueueView.Remove", ex.Message); }
            };
        }

        if (args.InRecycleQueue)
        {
            slot.Item = null;
            slot.IsDragging = false;
            slot.DragGrip.Opacity = 0.24;
            slot.DropIndicatorTop.Visibility = Visibility.Collapsed;
            slot.DropIndicatorBottom.Visibility = Visibility.Collapsed;
            slot.NumberText.Text = "";
            slot.TitleText.Text = "";
            slot.ArtistText.Text = "";
            return;
        }

        if (args.Item is not QueueItem item || _lastState is null) return;
        slot.Item = item;
        var absIndex = item.Index;
        var totalCount = Math.Max(_lastState.QueueCount, _lastState.Queue.Count);
        var current = absIndex == _lastState.QueueIndex;

        slot.NumberText.Text = (absIndex + 1).ToString();
        slot.TitleText.Text = item.Title;
        slot.TitleText.Foreground = current
            ? (Brush)Application.Current.Resources["AccentBrush"]
            : (Brush)Application.Current.Resources["TextBrush"];
        slot.ArtistText.Text = item.Artist;
        slot.UpButton.IsEnabled = absIndex > 0;
        slot.DownButton.IsEnabled = absIndex < totalCount - 1;
    }

    private async void History_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null) return;
        try
        {
            var tracks = await _backend.RequestHistoryAsync();
            if (tracks.Count == 0)
            {
                await ThemedDialogs.ShowSafeAsync(new ContentDialog
                {
                    Title = T("播放历史", "Play history"),
                    Content = T("还没有播放记录。", "No play history yet."),
                    CloseButtonText = T("关闭", "Close"),
                }, XamlRoot, context: "QueueView.HistoryEmpty");
                return;
            }
            var list = new ListView
            {
                Height = 320,
                SelectionMode = ListViewSelectionMode.Single,
                ItemsSource = tracks.Select((track, index) => (index + 1) + ". " + track.Title + " · " + track.Artist).ToList(),
            };
            list.SelectedIndex = 0;
            var dialog = new ContentDialog
            {
                Title = T("播放历史", "Play history"),
                Content = list,
                PrimaryButtonText = T("播放", "Play"),
                CloseButtonText = T("关闭", "Close"),
                DefaultButton = ContentDialogButton.Primary,
            };
            if (await ThemedDialogs.ShowSafeAsync(dialog, XamlRoot, context: "QueueView.History") != ContentDialogResult.Primary) return;
            var index2 = list.SelectedIndex;
            if (index2 < 0 || index2 >= tracks.Count) return;
            await _backend.PlayListAsync(tracks.Select(t => t.Key).ToList(), index2, tracks[index2].Key);
        }
        catch (Exception ex) { AppLogger.Error("QueueView.History_Click", "History dialog failed", ex); }
    }

    private async void Clear_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null) return;
        try { await _backend.ClearQueueAsync(); }
        catch (Exception ex) { AppLogger.Error("QueueView.Clear_Click", "Clear queue failed", ex); }
    }
}
