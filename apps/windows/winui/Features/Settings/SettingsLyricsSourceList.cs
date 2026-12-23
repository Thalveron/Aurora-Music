using System;
using System.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Settings;

namespace AuroraWinUI.Features.Shell;

public sealed partial class MainWindow
{
    private void BuildLyricsSourceListRows()
    {
        _lyricsSourceListRows.Children.Clear();
        var s = _playbackSettings;
        if (s is null) return;
        var sources = s.LyricSources.ToList();
        if (sources.Count == 0)
        {
            AddSettingsRow(_lyricsSourceListRows, new SettingsRow
            {
                Icon = "\uE8D2",
                Title = T("没有可用的歌词源", "No lyric sources"),
                Description = T("添加自定义 HTTP 歌词源后即可使用在线歌词。",
                    "Add a custom HTTP lyric source to use online lyrics."),
            });
        }
        for (var index = 0; index < sources.Count; index++)
        {
            var item = sources[index];
            var row = new Grid
            {
                MinHeight = 68,
                ColumnSpacing = 10,
                Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(10),
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var info = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
            var displayName = item.BuiltIn && (string.Equals(item.Id, "netease", StringComparison.OrdinalIgnoreCase) || item.Name == "网易云音乐")
                ? T("网易云音乐", "NetEase Cloud Music")
                : item.Name;
            info.Children.Add(new TextBlock
            {
                Text = displayName,
                Style = (Style)Application.Current.Resources["SettingsRowTitleStyle"], MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var urlLine = new TextBlock
            {
                Text = item.Url,
                FontSize = 11.5,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ToolTipService.SetToolTip(urlLine, item.Url);
            info.Children.Add(urlLine);
            var status = new TextBlock
            {
                Text = item.Enabled ? T("已启用", "Enabled") : T("已停用", "Disabled"),
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = item.Enabled
                    ? (Brush)Application.Current.Resources["OkBrush"]
                    : (Brush)Application.Current.Resources["FaintBrush"],
            };
            info.Children.Add(status);
            row.Children.Add(info);

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 1,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var toggle = new ToggleSwitch
            {
                IsOn = item.Enabled,
                OnContent = "",
                OffContent = "",
                MinWidth = 0,
                Margin = new Thickness(0, 0, 3, 0),
            };
            toggle.Toggled += async (_, _) =>
            {
                if (_buildingExtraSettings || _backend is null) return;
                try
                {
                    item.Enabled = toggle.IsOn;
                    await _settingsStore.SetLyricSourcesAsync(sources);
                    BuildLyricsSettingsPage();
                }
                catch (Exception ex)
                {
                    AppLogger.Error("SettingsLyricsSourceList.Toggle", $"Failed toggling {item.Name}", ex);
                }
            };
            actions.Children.Add(toggle);

            var test = IconAction("\uE9D9", T("测试连接", "Test connection"), true);
            test.Click += async (_, _) =>
            {
                if (_backend is null) return;
                test.IsEnabled = false;
                status.Text = T("测试中…", "Testing…");
                status.Foreground = (Brush)Application.Current.Resources["MutedBrush"];
                try
                {
                    var message = await _backend.TestLyricSourceAsync(item.Id, item.Name, item.Url, item.Type);
                    status.Text = message;
                    status.Foreground = (Brush)Application.Current.Resources[
                        message.StartsWith(T("连接失败", "Connection failed"), StringComparison.Ordinal)
                            ? "DangerBrush" : "OkBrush"];
                }
                catch (Exception ex)
                {
                    AppLogger.Error("SettingsLyricsSourceList.Test", $"Test failed for {item.Name} ({item.Url})", ex);
                    status.Text = T("测试失败：", "Test failed: ") + ex.Message;
                    status.Foreground = (Brush)Application.Current.Resources["DangerBrush"];
                }
                finally
                {
                    test.IsEnabled = true;
                }
            };
            actions.Children.Add(test);

            var capturedIdx = index;
            var up = IconAction("\uE74A", T("上移", "Move up"), index > 0);
            up.Click += async (_, _) =>
            {
                if (_backend is null || capturedIdx <= 0) return;
                try
                {
                    (sources[capturedIdx - 1], sources[capturedIdx]) = (sources[capturedIdx], sources[capturedIdx - 1]);
                    await _settingsStore.SetLyricSourcesAsync(sources);
                    BuildLyricsSettingsPage();
                }
                catch (Exception ex)
                {
                    AppLogger.Error("SettingsLyricsSourceList.MoveUp", "Move up failed", ex);
                }
            };
            var down = IconAction("\uE74B", T("下移", "Move down"), index < sources.Count - 1);
            down.Click += async (_, _) =>
            {
                if (_backend is null || capturedIdx >= sources.Count - 1) return;
                try
                {
                    (sources[capturedIdx + 1], sources[capturedIdx]) = (sources[capturedIdx], sources[capturedIdx + 1]);
                    await _settingsStore.SetLyricSourcesAsync(sources);
                    BuildLyricsSettingsPage();
                }
                catch (Exception ex)
                {
                    AppLogger.Error("SettingsLyricsSourceList.MoveDown", "Move down failed", ex);
                }
            };
            actions.Children.Add(up);
            actions.Children.Add(down);

            var more = IconAction("\uE712", T("更多", "More"), true);
            var menu = ThemedDialogs.ApplyFlyoutTheme(new MenuFlyout());
            var edit = new MenuFlyoutItem { Text = T("编辑来源", "Edit source") };
            edit.Click += async (_, _) => await EditLyricSourcePageAsync(item, false);
            menu.Items.Add(edit);
            if (!item.BuiltIn)
            {
                var delete = new MenuFlyoutItem { Text = T("移除来源", "Remove source") };
                delete.Click += async (_, _) =>
                {
                    if (_backend is null) return;
                    try
                    {
                        sources.Remove(item);
                        await _settingsStore.SetLyricSourcesAsync(sources);
                        BuildLyricsSettingsPage();
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Error("SettingsLyricsSourceList.Delete", $"Delete failed for {item.Name}", ex);
                    }
                };
                menu.Items.Add(delete);
            }
            more.Flyout = menu;
            actions.Children.Add(more);
            Grid.SetColumn(actions, 1);
            row.Children.Add(actions);

            AdaptSettingsControl(row, info, actions, 490);
            SettingsRow.ApplyHover(row, brush => row.Background = brush);
            _lyricsSourceListRows.Children.Add(row);
            _lyricsSourceListRows.Children.Add(new Border
            {
                Height = 1,
                Background = (Brush)Application.Current.Resources["HairlineBrush"],
                Opacity = 0.25,
                Margin = new Thickness(10, 0, 10, 0),
            });
        }
        var add = ActionButton(T("添加歌词源", "Add lyric source"));
        add.Click += async (_, _) => await EditLyricSourcePageAsync(null, true);
        AddSettingsRow(_lyricsSourceListRows, new SettingsRow
        {
            Icon = "\uE710",
            Title = T("自定义歌词源", "Custom lyric source"),
            Description = T("支持兼容网易云、LRCLIB 或 LrcAPI 的 HTTP 接口", "HTTP endpoints compatible with NetEase, LRCLIB or LrcAPI"),
            RowContent = add,
        });
    }
}
