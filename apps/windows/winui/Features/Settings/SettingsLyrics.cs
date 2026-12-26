using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Settings;

namespace AuroraWinUI.Features.Shell;

/// <summary>Lyrics sources, playback-page style, desktop overlay style and their previews.</summary>
public sealed partial class MainWindow
{
    private DispatcherTimer? _lyricPatchTimer;
    private Action? _lyricPendingPatch;

    private static Border LyricSample(StackPanel sample, bool desktop)
    {
        var backdrop = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1),
        };
        backdrop.GradientStops.Add(new GradientStop { Offset = 0, Color = Rgb(desktop ? 0x234B58 : 0x384463) });
        backdrop.GradientStops.Add(new GradientStop { Offset = 1, Color = Rgb(desktop ? 0x172337 : 0x191C35) });
        var stage = new Grid { MinHeight = 198, Padding = new Thickness(18, 16, 18, 16), RowSpacing = 10 };
        stage.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        stage.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var caption = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        caption.Children.Add(new FontIcon
        {
            Glyph = desktop ? "\uE7F4" : "\uE8D2", FontSize = 14,
            Foreground = new SolidColorBrush(Rgb(0xBBDAFF)),
        });
        caption.Children.Add(new TextBlock
        {
            Text = desktop ? T("桌面预览", "Desktop preview") : T("播放页预览", "Player preview"),
            Foreground = new SolidColorBrush(Rgb(0xD4E5FF)), FontSize = 13,
            FontWeight = FontWeights.SemiBold, CharacterSpacing = 45,
        });
        stage.Children.Add(caption);
        sample.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetRow(sample, 1);
        stage.Children.Add(sample);
        return new Border
        {
            Background = backdrop, CornerRadius = new CornerRadius(16),
            Margin = new Thickness(0, 6, 10, 6), VerticalAlignment = VerticalAlignment.Top, Child = stage,
        };
    }

    private void BuildLyricsSettingsPage()
    {
        _buildingExtraSettings = true;
        try
        {
            BuildLyricsSourceRows();
            BuildLyricsSourceListRows();
            BuildCoverSourceListRows();
            BuildLyricsPageRows();
            BuildLyricsPagePreviewRows();
            BuildLyricsDesktopRows();
            BuildLyricsDesktopPreviewRows();
            foreach (var host in new[] { _lyricsPageRows, _lyricsDesktopRows })
                foreach (var row in host.Children.OfType<SettingsRow>()) row.UseCompactLayout();
        }
        finally
        {
            _buildingExtraSettings = false;
        }
    }

    private void BuildLyricsSourceRows()
    {
        _lyricsSourceRows.Children.Clear();
        var s = _playbackSettings;
        if (s is null) return;
        AddSettingsRow(_lyricsSourceRows, LyricToggleRow(T("在线匹配歌词", "Match online lyrics"), "\uE8D2",
            s.OnlineLyrics, "onlineLyrics"));
        AddSettingsRow(_lyricsSourceRows, LyricToggleRow(T("在线匹配封面", "Match online artwork"), "\uE91B",
            s.OnlineArtwork, "onlineArtwork"));
        AddSettingsRow(_lyricsSourceRows, new SettingsRow
        {
            Icon = "\uE8A5",
            Title = T("歌词获取顺序", "Lyrics priority"),
            Description = T("按在线歌词源列表从上到下依次请求，失败自动尝试下一个。",
                "Sources are queried top to bottom; failures fall through to the next source."),
            RowContent = new TextBlock
            {
                Text = s.LyricSources.Count(source => source.Enabled) + " " + T("个来源已启用", "sources enabled"),
                Style = (Style)Application.Current.Resources["SettingsValueTextStyle"],
            },
        });
        AddSettingsRow(_lyricsSourceRows, new SettingsRow
        {
            Icon = "\uE91B",
            Title = T("封面获取顺序", "Cover art priority"),
            Description = T("按在线封面源列表从上到下依次匹配，失败自动回退。",
                "Cover sources are queried top to bottom; failures fall back to the next source."),
            RowContent = new TextBlock
            {
                Text = s.CoverSources.Count(source => source.Enabled) + " " + T("个来源已启用", "sources enabled"),
                Style = (Style)Application.Current.Resources["SettingsValueTextStyle"],
            },
        });
    }

    private Button IconAction(string glyph, string tip, bool enabled)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 13 },
            Width = 34,
            Height = 34,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            IsEnabled = enabled,
        };
        ToolTipService.SetToolTip(button, tip);
        AutomationProperties.SetName(button, tip);
        return button;
    }

    private SettingsRow LyricToggleRow(string title, string icon, bool value, string key, string? description = null)
    {
        var toggle = new ToggleSwitch { IsOn = value, OnContent = "", OffContent = "", MinWidth = 0 };
        toggle.Toggled += async (_, _) =>
        {
            if (_buildingExtraSettings || _backend is null) return;
            try
            {
                await PatchPlaybackAsync(key, toggle.IsOn);
                if (key == "overlay") await SyncDesktopLyricsAsync(toggle.IsOn);
                if (key == "onlineLyrics")
                {
                    _lyricsStore.InvalidateOnlineCache();
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("SettingsLyrics.LyricToggleRow", $"Toggle '{key}' failed", ex);
            }
        };
        return new SettingsRow { Icon = icon, Title = title, Description = description ?? "", RowContent = toggle };
    }

    private void BuildLyricsPageRows()
    {
        _lyricsPageRows.Children.Clear();
        var s = _playbackSettings;
        if (s is null) return;
        var styleCombo = AuroraWinUI.Core.ThemedDialogs.ThemeCombo(new ComboBox { Style = (Style)Application.Current.Resources["SettingsComboStyle"], Width = 160 });
        foreach (var (label, value) in new[]
                 {
                     (T("默认样式", "Default style"), "DEFAULT"),
                     (T("流光歌词", "Luminous lyrics"), "LUMINOUS"),
                 })
        {
            styleCombo.Items.Add(new ComboBoxItem { Content = label, Tag = value });
            if (string.Equals(s.PlayerLyricStyle, value, StringComparison.OrdinalIgnoreCase))
                styleCombo.SelectedIndex = styleCombo.Items.Count - 1;
        }
        if (styleCombo.SelectedIndex < 0) styleCombo.SelectedIndex = 1;
        styleCombo.SelectionChanged += async (_, _) =>
        {
            if (_buildingExtraSettings || _backend is null) return;
            if (styleCombo.SelectedItem is ComboBoxItem item && item.Tag is string value)
            {
                await ThemedDialogs.RunSafeAsync(async () =>
                {
                    await PatchPlaybackAsync("playerLyricStyle", value);
                    BuildLyricsPagePreviewRows();
                }, "SettingsLyrics.Style");
            }
        };
        AddSettingsRow(_lyricsPageRows, new SettingsRow
        {
            Icon = "\uE790",
            Title = T("歌词样式", "Lyric style"),
            Description = T("流光歌词：独立行弹性波浪滚动、景深模糊与封面聚类动态配色",
                "Luminous lyrics: staggered spring-wave scroll, depth blur & cover-clustered palette"),
            RowContent = styleCombo,
        });
        AddSettingsRow(_lyricsPageRows, LyricToggleRow(T("自动滚动到当前歌词", "Auto-scroll to current line"), "\uE74A",
            s.AutoScroll, "autoScroll"));
        AddSettingsRow(_lyricsPageRows, LyricToggleRow(
            T("歌词波浪动效", "Lyric wave animation"),
            "\uE945",
            s.LyricWaveAnimation,
            "lyricWaveAnimation",
            T("唱到当前句时启用弹性放大、柔和波浪浮动与级联滚动",
                "Enable elastic zoom, gentle wave float, and cascading scroll on the active line")));
        var align = AuroraWinUI.Core.ThemedDialogs.ThemeCombo(new ComboBox { Style = (Style)Application.Current.Resources["SettingsComboStyle"], Width = 160 });
        foreach (var (label, value) in new[] { (T("靠左", "Left"), "LEFT"), (T("居中", "Center"), "CENTER"), (T("靠右", "Right"), "RIGHT") })
        {
            align.Items.Add(new ComboBoxItem { Content = label, Tag = value });
            if (string.Equals(s.LyricAlign, value, StringComparison.OrdinalIgnoreCase)) align.SelectedIndex = align.Items.Count - 1;
        }
        if (align.SelectedIndex < 0) align.SelectedIndex = 0;
        align.SelectionChanged += async (_, _) =>
        {
            if (_buildingExtraSettings || _backend is null) return;
            if (align.SelectedItem is ComboBoxItem item && item.Tag is string value)
            {
                await ThemedDialogs.RunSafeAsync(async () =>
                {
                    await PatchPlaybackAsync("lyricAlign", value);
                    BuildLyricsPagePreviewRows();
                }, "SettingsLyrics.Align");
            }
        };
        AddSettingsRow(_lyricsPageRows, new SettingsRow
        {
            Icon = "\uE8A4",
            Title = T("歌词对齐方式", "Lyric alignment"),
            RowContent = align,
        });
        AddSettingsRow(_lyricsPageRows, LyricSliderRow(T("歌词字号", "Lyric font size"), "playerLyricFontSize",
            12, 36, s.PlayerLyricFontSize > 0 ? s.PlayerLyricFontSize : 20, " px"));
        AddSettingsRow(_lyricsPageRows, LyricSliderRow(T("歌词行距", "Lyric line spacing"), "playerLyricSpacing",
            4, 32, s.PlayerLyricSpacing > 0 ? s.PlayerLyricSpacing : 20, " px"));
        AddSettingsRow(_lyricsPageRows, LyricFollowCoverRow(
            T("跟随封面颜色", "Follow cover color"),
            T("自动提取当前专辑封面主色，柔和适配背景与歌词", "Automatically derives harmonious lyric colors from album artwork"),
            s.PlayerLyricFollowCover,
            "playerLyricFollowCover",
            isDesktop: false));
        AddSettingsRow(_lyricsPageRows, LyricColorRow(T("已唱歌词颜色", "Sung lyric color"),
            "playerLyricSung", s.PlayerLyricSung >= 0 ? s.PlayerLyricSung : 0xFFFFFF));
        AddSettingsRow(_lyricsPageRows, LyricColorRow(T("未唱歌词颜色", "Unsung lyric color"),
            "playerLyricUnsung", s.PlayerLyricUnsung >= 0 ? s.PlayerLyricUnsung : 0xA8B6C8));
    }

    private SettingsRow LyricFollowCoverRow(string title, string description, bool value, string key, bool isDesktop)
    {
        var toggle = new ToggleSwitch { IsOn = value, OnContent = "", OffContent = "", MinWidth = 0 };
        var resetBtn = new Button
        {
            Content = T("恢复跟随封面", "Use cover"),
            FontSize = 12,
            Padding = new Thickness(10, 4, 10, 4),
            CornerRadius = new CornerRadius(7),
            Visibility = value ? Visibility.Collapsed : Visibility.Visible,
        };
        toggle.Toggled += async (_, _) =>
        {
            if (_buildingExtraSettings || _backend is null) return;
            await ThemedDialogs.RunSafeAsync(async () =>
            {
                await _settingsStore.PatchAsync(key, toggle.IsOn, SettingsChangeKind.Lyrics | SettingsChangeKind.Overlay);
                resetBtn.Visibility = toggle.IsOn ? Visibility.Collapsed : Visibility.Visible;
            }, "SettingsLyrics.FollowCover");
        };
        resetBtn.Click += async (_, _) =>
        {
            if (_backend is null) return;
            await ThemedDialogs.RunSafeAsync(async () =>
            {
                var patch = isDesktop
                    ? new Dictionary<string, object?>
                    {
                        ["overlayLyricFollowCover"] = true,
                        ["sung"] = 0xFFFFFF,
                        ["unsung"] = 0xA8B6C8,
                    }
                    : new Dictionary<string, object?>
                    {
                        ["playerLyricFollowCover"] = true,
                        ["playerLyricSung"] = -1,
                        ["playerLyricUnsung"] = -1,
                    };
                await _settingsStore.PatchAsync(patch, SettingsChangeKind.Lyrics | SettingsChangeKind.Overlay);
                BuildLyricsSettingsPage();
            }, "SettingsLyrics.ResetFollowCover");
        };
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(resetBtn);
        panel.Children.Add(toggle);
        return new SettingsRow { Icon = "\uE790", Title = title, Description = description, RowContent = panel };
    }

    private SettingsRow LyricSliderRow(string title, string key, double min, double max, double value, string unit)
    {
        var label = new TextBlock
        {
            Text = Math.Round(value) + unit,
            Style = (Style)Application.Current.Resources["SettingsValueTextStyle"],
            MinWidth = 48,
            TextAlignment = TextAlignment.Right,
        };
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            StepFrequency = 1,
            Value = value,
            Style = (Style)Application.Current.Resources["SettingsSliderStyle"],
            Width = 156, MinWidth = 0,
        };
        slider.ValueChanged += (_, e) =>
        {
            label.Text = Math.Round(e.NewValue) + unit;
            if (_buildingExtraSettings || _backend is null) return;
            QueueLyricPatch(async () =>
            {
                await PatchPlaybackAsync(key, (int)Math.Round(e.NewValue));
                BuildLyricsPagePreviewRows();
            });
        };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(slider);
        content.Children.Add(label);
        return new SettingsRow { Icon = "\uE8D2", Title = title, RowContent = content };
    }

    private SettingsRow LyricColorRow(string title, string key, int rgb)
    {
        var swatch = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Rgb(rgb)),
            BorderBrush = (Brush)Application.Current.Resources["HairlineBrush"],
            BorderThickness = new Thickness(1),
        };
        var button = new Button
        {
            Content = swatch,
            Padding = new Thickness(3),
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        var code = new TextBlock
        {
            Text = $"#{rgb:X6}", VerticalAlignment = VerticalAlignment.Center,
            FontFamily = new FontFamily("Consolas"), FontSize = 13,
            Foreground = (Brush)Application.Current.Resources["SubtitleBrush"],
        };
        var selector = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        selector.Children.Add(code);
        selector.Children.Add(button);
        ToolTipService.SetToolTip(button, $"#{rgb:X6}");
        button.Click += async (_, _) =>
        {
            await ThemedDialogs.RunSafeAsync(async () =>
            {
                var picker = new ColorPicker
                {
                    IsAlphaEnabled = false,
                    Color = Rgb(rgb),
                };
                var value = new TextBox
                {
                    Text = $"#{rgb:X6}",
                    Width = 120,
                    PlaceholderText = "#RRGGBB",
                    Margin = new Thickness(0, 8, 0, 0),
                };
                var syncing = false;
                picker.ColorChanged += (_, args) =>
                {
                    if (syncing) return;
                    syncing = true;
                    value.Text = $"#{args.NewColor.R:X2}{args.NewColor.G:X2}{args.NewColor.B:X2}";
                    syncing = false;
                };
                value.TextChanged += (_, _) =>
                {
                    if (syncing) return;
                    var raw = value.Text.Trim().TrimStart('#');
                    if (raw.Length == 6 && int.TryParse(raw, System.Globalization.NumberStyles.HexNumber, null, out var parsedColor))
                    {
                        syncing = true;
                        picker.Color = Rgb(parsedColor);
                        syncing = false;
                    }
                };
                var panel = new StackPanel { Spacing = 6 };
                panel.Children.Add(picker);
                panel.Children.Add(value);
                var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
                {
                    Title = title,
                    Content = panel,
                    PrimaryButtonText = T("保存", "Save"),
                    CloseButtonText = T("取消", "Cancel"),
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme,
                });
                if (await ThemedDialogs.ShowSafeAsync(dialog, Root.XamlRoot, applyTheme: false, context: "SettingsLyrics.ColorPicker") != ContentDialogResult.Primary) return;
                var chosen = picker.Color;
                var hex = value.Text.Trim().TrimStart('#');
                if (hex.Length == 6 && int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var parsed))
                {
                    chosen = Rgb(parsed);
                }
                var number = (chosen.R << 16) | (chosen.G << 8) | chosen.B;
                code.Text = $"#{number:X6}";
                swatch.Background = new SolidColorBrush(chosen);
                ToolTipService.SetToolTip(button, $"#{number:X6}");
                var isPlayer = key.StartsWith("playerLyric", StringComparison.Ordinal);
                if (_backend is not null)
                {
                    await _settingsStore.PatchAsync(new Dictionary<string, object?>
                    {
                        [key] = number,
                        [isPlayer ? "playerLyricFollowCover" : "overlayLyricFollowCover"] = false,
                    }, SettingsChangeKind.Lyrics | SettingsChangeKind.Overlay);
                }
                BuildLyricsSettingsPage();
            }, "SettingsLyrics.ColorPicker");
        };
        return new SettingsRow { Icon = "\uE790", Title = title, RowContent = selector };
    }

    private void BuildLyricsPagePreviewRows()
    {
        _lyricsPagePreviewRows.Children.Clear();
        var s = _playbackSettings;
        if (s is null) return;
        var sung = s.PlayerLyricFollowCover
            ? _lyricsStore.ColorState.ActiveLitColor
            : Rgb(s.PlayerLyricSung >= 0 ? s.PlayerLyricSung : 0xFFFFFF);
        var unsung = s.PlayerLyricFollowCover
            ? _lyricsStore.ColorState.UnsungBaseColor
            : Rgb(s.PlayerLyricUnsung >= 0 ? s.PlayerLyricUnsung : 0xA8B6C8);
        var align = s.LyricAlign switch
        {
            "CENTER" => TextAlignment.Center,
            "RIGHT" => TextAlignment.Right,
            _ => TextAlignment.Left,
        };
        var panel = new StackPanel { Spacing = s.PlayerLyricSpacing > 0 ? s.PlayerLyricSpacing : 20 };
        panel.Children.Add(new TextBlock
        {
            Text = T("晚风穿过树影", "Evening breezes"),
            FontSize = s.PlayerLyricFontSize > 0 ? s.PlayerLyricFontSize : 20,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(sung),
            TextAlignment = align,
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(new TextBlock
        {
            Text = T("星光落在窗前", "Starlight at the window"),
            FontSize = s.PlayerLyricFontSize > 0 ? s.PlayerLyricFontSize : 20,
            Foreground = new SolidColorBrush(unsung),
            TextAlignment = align,
            TextWrapping = TextWrapping.Wrap,
        });
        if (s.PlayerLyricFollowCover)
        {
            panel.Children.Add(new TextBlock
            {
                Text = T("当前为「跟随封面颜色」模式，切歌时自动匹配柔和同色系", "Following album cover color automatically"),
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromArgb(165, 210, 224, 244)),
                TextAlignment = align,
                TextWrapping = TextWrapping.Wrap,
            });
        }
        _lyricsPagePreviewRows.Children.Add(panel);
    }

    private void BuildLyricsDesktopRows()
    {
        _lyricsDesktopRows.Children.Clear();
        var s = _playbackSettings;
        if (s is null) return;
        AddSettingsRow(_lyricsDesktopRows, LyricToggleRow(T("显示桌面歌词", "Show desktop lyrics"), "\uE7F4", s.Overlay, "overlay"));
        AddSettingsRow(_lyricsDesktopRows, LyricToggleRow(T("锁定桌面歌词位置", "Lock desktop lyric position"), "\uE72E", s.OverlayLocked, "overlayLocked"));
        var font = AuroraWinUI.Core.ThemedDialogs.ThemeCombo(new ComboBox { Style = (Style)Application.Current.Resources["SettingsComboStyle"], Width = 160 });
        foreach (var size in new[] { 24, 30, 36, 42 })
        {
            font.Items.Add(new ComboBoxItem { Content = size + " px", Tag = size.ToString() });
            if (s.OverlayFontSize == size) font.SelectedIndex = font.Items.Count - 1;
        }
        if (font.SelectedIndex < 0) font.SelectedIndex = 2;
        font.SelectionChanged += async (_, _) =>
        {
            if (_buildingExtraSettings || _backend is null) return;
            if (font.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag as string, out var size))
            {
                await ThemedDialogs.RunSafeAsync(async () =>
                {
                    await PatchPlaybackAsync("overlayFontSize", size);
                    BuildLyricsDesktopPreviewRows();
                }, "SettingsLyrics.FontSize");
            }
        };
        AddSettingsRow(_lyricsDesktopRows, new SettingsRow { Icon = "\uE8D2", Title = T("桌面歌词字号", "Desktop lyric size"), RowContent = font });
        var lines = AuroraWinUI.Core.ThemedDialogs.ThemeCombo(new ComboBox { Style = (Style)Application.Current.Resources["SettingsComboStyle"], Width = 220 });
        lines.Items.Add(new ComboBoxItem { Content = T("单行", "One line"), Tag = "ONE_LINE" });
        lines.Items.Add(new ComboBoxItem { Content = T("双行居中", "Two lines"), Tag = "TWO_LINES" });
        lines.Items.Add(new ComboBoxItem { Content = T("上下两行错落（左上右下）", "Two lines staggered (top-left / bottom-right)"), Tag = "TWO_LINES_STAGGERED" });
        lines.SelectedIndex = s.OverlayLyricsStyle switch
        {
            "ONE_LINE" => 0,
            "TWO_LINES" => 1,
            _ => 2,
        };
        lines.SelectionChanged += async (_, _) =>
        {
            if (_buildingExtraSettings || _backend is null) return;
            if (lines.SelectedItem is ComboBoxItem item && item.Tag is string value)
            {
                await ThemedDialogs.RunSafeAsync(async () =>
                {
                    await PatchPlaybackAsync("overlayLyricsStyle", value);
                    BuildLyricsDesktopPreviewRows();
                }, "SettingsLyrics.LinesStyle");
            }
        };
        AddSettingsRow(_lyricsDesktopRows, new SettingsRow { Icon = "\uE8A4", Title = T("歌词显示行数", "Lyric lines"), RowContent = lines });
        AddSettingsRow(_lyricsDesktopRows, LyricPercentSliderRow(T("背景不透明度", "Background opacity"), "overlayBackgroundOpacity", s.OverlayBackgroundOpacity));
        AddSettingsRow(_lyricsDesktopRows, LyricPercentSliderRow(T("文字不透明度", "Text opacity"), "overlayTextOpacity", s.OverlayTextOpacity));
    }

    private float? _previewBgOpacity;
    private float? _previewTextOpacity;

    private SettingsRow LyricPercentSliderRow(string title, string key, double value)
    {
        var pct = (int)Math.Round(Math.Clamp(value, 0, 1) * 100);
        var label = new TextBlock
        {
            Text = pct + "%",
            Style = (Style)Application.Current.Resources["SettingsValueTextStyle"],
            MinWidth = 48,
            TextAlignment = TextAlignment.Right,
        };
        var slider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            StepFrequency = 1,
            Value = pct,
            Style = (Style)Application.Current.Resources["SettingsSliderStyle"],
            Width = 156, MinWidth = 0,
        };
        slider.ValueChanged += (_, e) =>
        {
            var percentInt = (int)Math.Round(Math.Clamp(e.NewValue, 0, 100));
            label.Text = percentInt + "%";
            if (_buildingExtraSettings || _backend is null) return;
            var normalized = (float)(percentInt / 100.0);
            if (key == "overlayBackgroundOpacity")
            {
                _previewBgOpacity = normalized;
                _desktopLyrics?.ApplyLiveOpacity(normalized, null);
            }
            else if (key == "overlayTextOpacity")
            {
                _previewTextOpacity = normalized;
                _desktopLyrics?.ApplyLiveOpacity(null, normalized);
            }
            BuildLyricsDesktopPreviewRows();
            QueueLyricPatch(async () =>
            {
                await PatchPlaybackAsync(key, normalized);
                _previewBgOpacity = null;
                _previewTextOpacity = null;
                BuildLyricsDesktopPreviewRows();
            });
        };
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(slider);
        content.Children.Add(label);
        return new SettingsRow { Icon = "\uE790", Title = title, RowContent = content };
    }

    private void BuildLyricsDesktopPreviewRows()
    {
        _lyricsDesktopPreviewRows.Children.Clear();
        var s = _playbackSettings;
        if (s is null) return;
        var bgOpacity = _previewBgOpacity ?? Math.Clamp(s.OverlayBackgroundOpacity, 0f, 1f);
        var txtOpacity = _previewTextOpacity ?? Math.Clamp(s.OverlayTextOpacity, 0f, 1f);
        var background = Color.FromArgb((byte)Math.Round(bgOpacity * 255), 0x0B, 0x10, 0x18);
        var textAlpha = (byte)Math.Round(txtOpacity * 255);
        var sung = s.PlayerLyricFollowCover
            ? _lyricsStore.ColorState.EffectiveDesktopLit
            : Rgb(s.PlayerLyricSung >= 0 ? s.PlayerLyricSung : 0xFFFFFF);
        var unsung = s.PlayerLyricFollowCover
            ? _lyricsStore.ColorState.EffectiveDesktopUnsung
            : Rgb(s.PlayerLyricUnsung >= 0 ? s.PlayerLyricUnsung : 0xA8B6C8);
        var staggered = s.OverlayLyricsStyle == "TWO_LINES_STAGGERED";
        var panel = new StackPanel
        {
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Width = staggered ? 320 : double.NaN,
            Margin = new Thickness(18, 12, 18, 12),
        };
        var previewFontSize = Math.Min(s.OverlayFontSize > 0 ? s.OverlayFontSize : 36, 30);
        panel.Children.Add(new TextBlock
        {
            Text = T("晚风穿过树影", "Evening breezes"),
            FontSize = previewFontSize,
            FontWeight = FontWeights.Bold,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = staggered ? HorizontalAlignment.Left : HorizontalAlignment.Center,
            TextAlignment = staggered ? TextAlignment.Left : TextAlignment.Center,
            Foreground = new SolidColorBrush(Color.FromArgb(textAlpha, sung.R, sung.G, sung.B)),
        });
        if (s.OverlayLyricsStyle != "ONE_LINE")
        {
            panel.Children.Add(new TextBlock
            {
                Text = T("星光落在窗前", "Starlight at the window"),
                FontSize = previewFontSize,
                FontWeight = FontWeights.Bold,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = staggered ? HorizontalAlignment.Right : HorizontalAlignment.Center,
                TextAlignment = staggered ? TextAlignment.Right : TextAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromArgb((byte)Math.Round(textAlpha * 0.85), unsung.R, unsung.G, unsung.B)),
            });
        }
        _lyricsDesktopPreviewRows.Children.Add(new Border
        {
            MinHeight = 120,
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(background),
            Child = panel,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        });
    }

    private void BuildLyricsResetRows()
    {
        _lyricsResetRows.Children.Clear();
        var reset = ActionButton(T("恢复歌词默认设置", "Restore lyric defaults"));
        reset.Style = (Style)Application.Current.Resources["SettingsDangerButtonStyle"];
        reset.Click += async (_, _) =>
        {
            if (_backend is null) return;
            await ThemedDialogs.RunSafeAsync(async () =>
            {
                var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
                {
                    Title = T("恢复歌词默认设置", "Restore lyric defaults"),
                    Content = T("将恢复歌词来源开关、播放页样式与桌面歌词样式；不会删除自定义歌词源。",
                        "Lyric toggles, playback style and desktop style will be reset. Custom sources are kept."),
                    PrimaryButtonText = T("恢复", "Reset"),
                    CloseButtonText = T("取消", "Cancel"),
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme,
                });
                if (await ThemedDialogs.ShowSafeAsync(dialog, Root.XamlRoot, applyTheme: false, context: "SettingsLyrics.Reset") != ContentDialogResult.Primary) return;
                await _settingsStore.PatchAsync(new Dictionary<string, object?>
                {
                    ["onlineLyrics"] = false,
                    ["onlineArtwork"] = false,
                    ["playerLyricStyle"] = "LUMINOUS",
                    ["autoScroll"] = true,
                    ["lyricWaveAnimation"] = true,
                    ["lyricAlign"] = "LEFT",
                    ["playerLyricFontSize"] = 20,
                    ["playerLyricSpacing"] = 20,
                    ["playerLyricSung"] = 0xDB63FF,
                    ["playerLyricUnsung"] = 0x09A8EC,
                    ["playerLyricFollowCover"] = true,
                    ["overlayLyricFollowCover"] = true,
                    ["overlay"] = false,
                    ["overlayLocked"] = false,
                    ["overlayFontSize"] = 36,
                    ["overlayLyricsStyle"] = "TWO_LINES_STAGGERED",
                    ["overlayBackgroundOpacity"] = 0.0f,
                    ["overlayTextOpacity"] = 1.0f,
                    ["sung"] = 0xFFFFFF,
                    ["unsung"] = 0x7418FC,
                }, SettingsChangeKind.Lyrics | SettingsChangeKind.Overlay);
                await SyncDesktopLyricsAsync(false);
                BuildLyricsSettingsPage();
            }, "SettingsLyrics.Reset");
        };
        AddSettingsRow(_lyricsResetRows, new SettingsRow
        {
            Icon = "\uE777",
            Title = T("恢复歌词默认设置", "Restore lyric defaults"),
            Description = T("保留自定义歌词源与歌曲数据", "Keeps custom sources and song data"),
            RowContent = reset,
        });
    }

    private void QueueLyricPatch(Func<Task> action)
    {
        _lyricPendingPatch = () => _ = action();
        if (_lyricPatchTimer is null)
        {
            _lyricPatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
            _lyricPatchTimer.Tick += (_, _) =>
            {
                _lyricPatchTimer!.Stop();
                var pending = _lyricPendingPatch;
                _lyricPendingPatch = null;
                if (pending is not null) pending();
            };
        }
        _lyricPatchTimer.Stop();
        _lyricPatchTimer.Start();
    }

    private async Task EditLyricSourcePageAsync(LyricSourceDto? source, bool isNew)
    {
        if (_backend is null || _playbackSettings is null) return;
        var name = new TextBox { Text = source?.Name ?? "", PlaceholderText = T("来源名称（如：自建 LRCLIB）", "Source name") };
        var url = new TextBox { Text = source?.Url ?? "", PlaceholderText = "https://lyrics.example.com" };
        var type = AuroraWinUI.Core.ThemedDialogs.ThemeCombo(new ComboBox { Width = 320 });
        var initialType = (source?.Type ?? "LRCLIB").Trim().ToUpperInvariant() switch
        {
            "NETEASE" => "GENERIC_JSON",
            "LRCAPI" => "PLAIN_LRC",
            var other => other,
        };
        foreach (var (label, value) in new[]
                 {
                     ("LRCLIB（/api/get & /api/search）", "LRCLIB"),
                     (T("通用 JSON 歌词接口", "Generic JSON LRC"), "GENERIC_JSON"),
                     (T("纯文本 LRC 模板（{title}/{artist}）", "Plain-text LRC ({title}/{artist})"), "PLAIN_LRC"),
                 })
        {
            type.Items.Add(new ComboBoxItem { Content = label, Tag = value });
            if (initialType == value) type.SelectedIndex = type.Items.Count - 1;
        }
        if (type.SelectedIndex < 0) type.SelectedIndex = 0;

        var apiKeyHeaderBox = new TextBox
        {
            Text = source?.ApiKeyHeader ?? "",
            PlaceholderText = T("API Key 请求头名称（可选，如 X-API-Key）", "API key header name (optional, e.g. X-API-Key)"),
        };
        var apiKeyBox = new PasswordBox
        {
            PlaceholderText = source?.HasApiKey == true
                ? T("已保存加密密钥（留空保持不变）", "Encrypted key saved (leave blank to keep)")
                : T("API Key 密钥（可选，Windows DPAPI 加密保存）", "API key secret (optional, encrypted via DPAPI)"),
        };
        var clearApiKeyCheck = new CheckBox
        {
            Content = T("清除已保存的 API Key", "Clear saved API key"),
            Visibility = source?.HasApiKey == true ? Visibility.Visible : Visibility.Collapsed,
        };

        var hint = new TextBlock
        {
            Text = T("请输入 https:// 接口地址或模板（支持 {title}、{artist}、{album}、{duration} 占位符；仅私网字面量 IP 或 localhost 允许 http://）。",
                "Enter an https:// endpoint or template ({title}, {artist}, {album}, {duration}; http:// is allowed only for literal private LAN IPs or localhost)."),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
        };
        var statusText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };

        var testBtn = new Button
        {
            Content = T("测试连接", "Test connection"),
            CornerRadius = new CornerRadius(7),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        testBtn.Click += async (_, _) =>
        {
            if (!TryValidateLyricSourceUrl(url.Text, out var validUrl, out var err))
            {
                statusText.Text = err;
                statusText.Foreground = (Brush)Application.Current.Resources["DangerBrush"];
                statusText.Visibility = Visibility.Visible;
                return;
            }
            testBtn.IsEnabled = false;
            statusText.Text = T("正在测试连接…", "Testing connection…");
            statusText.Foreground = (Brush)Application.Current.Resources["MutedBrush"];
            statusText.Visibility = Visibility.Visible;
            try
            {
                var selectedType = (type.SelectedItem as ComboBoxItem)?.Tag as string ?? "LRCLIB";
                var draftKey = string.IsNullOrWhiteSpace(apiKeyBox.Password) ? null : apiKeyBox.Password.Trim();
                var msg = await _backend.TestLyricSourceAsync(
                    source?.Id ?? "preview",
                    name.Text.Trim(),
                    validUrl,
                    selectedType,
                    apiKeyHeaderBox.Text.Trim(),
                    draftKey);
                statusText.Text = msg;
                statusText.Foreground = (Brush)Application.Current.Resources[
                    msg.StartsWith(T("连接失败", "Connection failed"), StringComparison.Ordinal) ? "DangerBrush" : "OkBrush"];
            }
            catch (Exception ex)
            {
                AppLogger.Error("SettingsLyrics.EditSource.Test", $"Test failed for {validUrl}", ex);
                statusText.Text = T("测试失败：", "Test failed: ") + ex.Message;
                statusText.Foreground = (Brush)Application.Current.Resources["DangerBrush"];
            }
            finally
            {
                testBtn.IsEnabled = true;
            }
        };

        var panel = new StackPanel { Spacing = 10, MinWidth = 420 };
        panel.Children.Add(name);
        panel.Children.Add(url);
        panel.Children.Add(type);
        panel.Children.Add(apiKeyHeaderBox);
        panel.Children.Add(apiKeyBox);
        panel.Children.Add(clearApiKeyCheck);
        panel.Children.Add(hint);
        panel.Children.Add(testBtn);
        panel.Children.Add(statusText);

        var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
        {
            Title = isNew ? T("添加歌词来源", "Add lyric source") : T("编辑歌词来源", "Edit lyric source"),
            Content = panel,
            PrimaryButtonText = T("保存", "Save"),
            CloseButtonText = T("取消", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme,
        });
        dialog.PrimaryButtonClick += (_, clickArgs) =>
        {
            if (string.IsNullOrWhiteSpace(name.Text))
            {
                clickArgs.Cancel = true;
                statusText.Text = T("请输入歌词来源名称", "Please enter a source name");
                statusText.Foreground = (Brush)Application.Current.Resources["DangerBrush"];
                statusText.Visibility = Visibility.Visible;
                return;
            }
            if (!TryValidateLyricSourceUrl(url.Text, out string _, out var err))
            {
                clickArgs.Cancel = true;
                statusText.Text = err;
                statusText.Foreground = (Brush)Application.Current.Resources["DangerBrush"];
                statusText.Visibility = Visibility.Visible;
            }
        };
        if (await ThemedDialogs.ShowSafeAsync(dialog, Root.XamlRoot, applyTheme: false, context: "SettingsLyrics.AddSource") != ContentDialogResult.Primary) return;
        if (!TryValidateLyricSourceUrl(url.Text, out var cleanUrl, out _)) return;

        try
        {
            var sources = _playbackSettings.LyricSources.ToList();
            var selectedType = (type.SelectedItem as ComboBoxItem)?.Tag as string ?? "LRCLIB";
            var cleanHeader = apiKeyHeaderBox.Text.Trim();
            string? apiKeyUpdate = clearApiKeyCheck.IsChecked == true
                ? ""
                : (!string.IsNullOrWhiteSpace(apiKeyBox.Password) ? apiKeyBox.Password.Trim() : null);
            var hasKey = apiKeyUpdate is not null ? apiKeyUpdate.Length > 0 : (source?.HasApiKey ?? false);
            if (source is null)
            {
                sources.Add(new LyricSourceDto
                {
                    Id = "custom-" + Guid.NewGuid().ToString("N"),
                    Name = name.Text.Trim(),
                    Url = cleanUrl,
                    Type = selectedType,
                    Enabled = true,
                    BuiltIn = false,
                    ApiKeyHeader = cleanHeader,
                    HasApiKey = hasKey,
                    ApiKey = apiKeyUpdate,
                });
            }
            else
            {
                var index = sources.FindIndex(item => item.Id == source.Id);
                if (index < 0) return;
                sources[index] = new LyricSourceDto
                {
                    Id = source.Id,
                    Name = name.Text.Trim(),
                    Url = cleanUrl,
                    Type = selectedType,
                    Enabled = source.Enabled,
                    BuiltIn = source.BuiltIn,
                    ApiKeyHeader = cleanHeader,
                    HasApiKey = hasKey,
                    ApiKey = apiKeyUpdate,
                };
            }
            await _settingsStore.SetLyricSourcesAsync(sources);
            BuildLyricsSettingsPage();
        }
        catch (Exception ex)
        {
            AppLogger.Error("SettingsLyrics.EditSource.Save", $"Failed saving source {cleanUrl}", ex);
        }
    }

    private async Task EditCoverSourcePageAsync(CoverSourceDto? source, bool isNew)
    {
        if (_backend is null || _playbackSettings is null) return;
        var name = new TextBox
        {
            Text = source?.Name ?? "",
            PlaceholderText = T("来源名称（如：自建封面源）", "Cover source name"),
        };
        var url = new TextBox
        {
            Text = source?.Url ?? "",
            PlaceholderText = "https://covers.example.com/api/cover",
        };
        var type = AuroraWinUI.Core.ThemedDialogs.ThemeCombo(new ComboBox { Width = 340 });
        var initialType = string.IsNullOrWhiteSpace(source?.Type) ? "GENERIC_JSON" : source!.Type.Trim().ToUpperInvariant();
        foreach (var (label, value) in new[]
                 {
                     (T("通用 JSON 封面接口", "Generic JSON Cover API"), "GENERIC_JSON"),
                     ("MusicBrainz + Cover Art Archive", "MUSICBRAINZ_CAA"),
                     (T("图片直链模板（{title}/{artist}/{album}）", "Direct Image Template ({title}/{artist}/{album})"), "DIRECT_IMAGE"),
                 })
        {
            type.Items.Add(new ComboBoxItem { Content = label, Tag = value });
            if (initialType == value) type.SelectedIndex = type.Items.Count - 1;
        }
        if (type.SelectedIndex < 0) type.SelectedIndex = 0;

        var secondaryUrl = new TextBox
        {
            Text = source?.SecondaryUrl ?? "",
            PlaceholderText = T("二级 CAA 图片基地址（可选，如 https://caa.example.com）", "Secondary CAA base URL (optional, HTTPS)"),
            Visibility = (initialType == "MUSICBRAINZ_CAA" || !string.IsNullOrWhiteSpace(source?.SecondaryUrl))
                ? Visibility.Visible
                : Visibility.Collapsed,
        };
        type.SelectionChanged += (_, _) =>
        {
            var sel = (type.SelectedItem as ComboBoxItem)?.Tag as string ?? "GENERIC_JSON";
            secondaryUrl.Visibility = (sel == "MUSICBRAINZ_CAA" || !string.IsNullOrWhiteSpace(secondaryUrl.Text))
                ? Visibility.Visible
                : Visibility.Collapsed;
        };

        var apiKeyHeaderBox = new TextBox
        {
            Text = source?.ApiKeyHeader ?? "",
            PlaceholderText = T("API Key 请求头名称（可选，如 X-API-Key）", "API key header name (optional, e.g. X-API-Key)"),
        };
        var apiKeyBox = new PasswordBox
        {
            PlaceholderText = source?.HasApiKey == true
                ? T("已保存加密密钥（留空保持不变）", "Encrypted key saved (leave blank to keep)")
                : T("API Key 密钥（可选，Windows DPAPI 加密保存）", "API key secret (optional, encrypted via DPAPI)"),
        };
        var clearApiKeyCheck = new CheckBox
        {
            Content = T("清除已保存的 API Key", "Clear saved API key"),
            Visibility = source?.HasApiKey == true ? Visibility.Visible : Visibility.Collapsed,
        };

        var hint = new TextBlock
        {
            Text = T("封面源必须使用公网 https:// 地址或模板（支持 {title}、{artist}、{album}、{duration} 占位符；禁止内网或回环地址）。",
                "Cover sources require a public https:// endpoint or template ({title}, {artist}, {album}, {duration}; private/loopback hosts are blocked)."),
            FontSize = 11.5,
            TextWrapping = TextWrapping.Wrap,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
        };
        var statusText = new TextBlock
        {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };

        var testBtn = new Button
        {
            Content = T("测试连接", "Test connection"),
            CornerRadius = new CornerRadius(7),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        testBtn.Click += async (_, _) =>
        {
            if (!TryValidateCoverSourceUrl(url.Text, secondaryUrl.Text, out var validUrl, out var validSec, out var err))
            {
                statusText.Text = err;
                statusText.Foreground = (Brush)Application.Current.Resources["DangerBrush"];
                statusText.Visibility = Visibility.Visible;
                return;
            }
            testBtn.IsEnabled = false;
            statusText.Text = T("正在测试连接…", "Testing connection…");
            statusText.Foreground = (Brush)Application.Current.Resources["MutedBrush"];
            statusText.Visibility = Visibility.Visible;
            try
            {
                var selectedType = (type.SelectedItem as ComboBoxItem)?.Tag as string ?? "GENERIC_JSON";
                var draftKey = string.IsNullOrWhiteSpace(apiKeyBox.Password) ? null : apiKeyBox.Password.Trim();
                var msg = await _backend.TestCoverSourceAsync(
                    source?.Id ?? "preview",
                    name.Text.Trim(),
                    validUrl,
                    selectedType,
                    validSec,
                    apiKeyHeaderBox.Text.Trim(),
                    draftKey);
                statusText.Text = msg;
                var isErr = msg.StartsWith(T("连接失败", "Connection failed"), StringComparison.Ordinal) ||
                            msg.Contains("失败", StringComparison.Ordinal) ||
                            msg.Contains("failed", StringComparison.OrdinalIgnoreCase);
                statusText.Foreground = (Brush)Application.Current.Resources[isErr ? "DangerBrush" : "OkBrush"];
            }
            catch (Exception ex)
            {
                AppLogger.Error("SettingsLyrics.EditCoverSource.Test", $"Test failed for {validUrl}", ex);
                statusText.Text = T("测试失败：", "Test failed: ") + ex.Message;
                statusText.Foreground = (Brush)Application.Current.Resources["DangerBrush"];
            }
            finally
            {
                testBtn.IsEnabled = true;
            }
        };

        var panel = new StackPanel { Spacing = 10, MinWidth = 420 };
        panel.Children.Add(name);
        panel.Children.Add(type);
        panel.Children.Add(url);
        panel.Children.Add(secondaryUrl);
        panel.Children.Add(apiKeyHeaderBox);
        panel.Children.Add(apiKeyBox);
        panel.Children.Add(clearApiKeyCheck);
        panel.Children.Add(hint);
        panel.Children.Add(testBtn);
        panel.Children.Add(statusText);

        var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
        {
            Title = isNew ? T("添加封面来源", "Add cover source") : T("编辑封面来源", "Edit cover source"),
            Content = panel,
            PrimaryButtonText = T("保存", "Save"),
            CloseButtonText = T("取消", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.RequestedTheme,
        });
        dialog.PrimaryButtonClick += (_, clickArgs) =>
        {
            if (string.IsNullOrWhiteSpace(name.Text))
            {
                clickArgs.Cancel = true;
                statusText.Text = T("请输入封面来源名称", "Please enter a cover source name");
                statusText.Foreground = (Brush)Application.Current.Resources["DangerBrush"];
                statusText.Visibility = Visibility.Visible;
                return;
            }
            if (!TryValidateCoverSourceUrl(url.Text, secondaryUrl.Text, out string _, out string _, out var err))
            {
                clickArgs.Cancel = true;
                statusText.Text = err;
                statusText.Foreground = (Brush)Application.Current.Resources["DangerBrush"];
                statusText.Visibility = Visibility.Visible;
            }
        };
        if (await ThemedDialogs.ShowSafeAsync(dialog, Root.XamlRoot, applyTheme: false, context: "SettingsLyrics.AddCoverSource") != ContentDialogResult.Primary) return;
        if (!TryValidateCoverSourceUrl(url.Text, secondaryUrl.Text, out var cleanUrl, out var cleanSecondary, out _)) return;

        try
        {
            var sources = _playbackSettings.CoverSources.ToList();
            var selectedType = (type.SelectedItem as ComboBoxItem)?.Tag as string ?? "GENERIC_JSON";
            var cleanHeader = apiKeyHeaderBox.Text.Trim();
            string? apiKeyUpdate = clearApiKeyCheck.IsChecked == true
                ? ""
                : (!string.IsNullOrWhiteSpace(apiKeyBox.Password) ? apiKeyBox.Password.Trim() : null);
            var hasKey = apiKeyUpdate is not null ? apiKeyUpdate.Length > 0 : (source?.HasApiKey ?? false);
            if (source is null)
            {
                sources.Add(new CoverSourceDto
                {
                    Id = "cover-" + Guid.NewGuid().ToString("N"),
                    Name = name.Text.Trim(),
                    Url = cleanUrl,
                    Type = selectedType,
                    Enabled = true,
                    SecondaryUrl = cleanSecondary,
                    ApiKeyHeader = cleanHeader,
                    HasApiKey = hasKey,
                    ApiKey = apiKeyUpdate,
                });
            }
            else
            {
                var index = sources.FindIndex(item => item.Id == source.Id);
                if (index < 0) return;
                sources[index] = new CoverSourceDto
                {
                    Id = source.Id,
                    Name = name.Text.Trim(),
                    Url = cleanUrl,
                    Type = selectedType,
                    Enabled = source.Enabled,
                    SecondaryUrl = cleanSecondary,
                    ApiKeyHeader = cleanHeader,
                    HasApiKey = hasKey,
                    ApiKey = apiKeyUpdate,
                };
            }
            await _settingsStore.SetCoverSourcesAsync(sources);
            BuildLyricsSettingsPage();
        }
        catch (Exception ex)
        {
            AppLogger.Error("SettingsLyrics.EditCoverSource.Save", $"Failed saving cover source {cleanUrl}", ex);
        }
    }

    private static bool TryValidateCoverSourceUrl(
        string? raw,
        string? rawSecondary,
        out string normalized,
        out string normalizedSecondary,
        out string error)
    {
        normalized = "";
        normalizedSecondary = "";
        error = "";
        var trimmed = (raw ?? "").Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            error = T("请输入封面源地址", "Please enter a cover source URL");
            return false;
        }
        var probeA = System.Text.RegularExpressions.Regex.Replace(
            trimmed, @"\{(?:title|artist|album|duration)\}", "sample",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var probeB = System.Text.RegularExpressions.Regex.Replace(
            trimmed, @"\{(?:title|artist|album|duration)\}", "other",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!Uri.TryCreate(probeA, UriKind.Absolute, out var uriA) ||
            !Uri.TryCreate(probeB, UriKind.Absolute, out var uriB) ||
            uriA.Scheme != Uri.UriSchemeHttps)
        {
            error = T("封面源必须使用 https:// 公网地址", "Cover sources must use a public https:// URL");
            return false;
        }
        if (!string.Equals(uriA.Scheme, uriB.Scheme, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uriA.Host, uriB.Host, StringComparison.OrdinalIgnoreCase) ||
            uriA.Port != uriB.Port)
        {
            error = T("占位符不允许出现在协议、域名或端口中", "Placeholders are not allowed in URL scheme, host, or port");
            return false;
        }
        if (string.IsNullOrWhiteSpace(uriA.Host) || !string.IsNullOrEmpty(uriA.UserInfo) || !string.IsNullOrEmpty(uriA.Fragment))
        {
            error = T("地址格式无效：请勿包含账号或 # 片段", "Invalid URL: omit credentials and fragments");
            return false;
        }
        if (IsPrivateLyricHost(uriA.Host) || IsRestrictedCoverHost(uriA.Host))
        {
            error = T("封面源禁止使用本机、内网或保留域名，请填写公网 HTTPS 地址", "Private, loopback, or reserved local hosts are not allowed for cover sources");
            return false;
        }
        var secTrimmed = (rawSecondary ?? "").Trim().TrimEnd('/');
        if (!string.IsNullOrEmpty(secTrimmed))
        {
            if (!Uri.TryCreate(secTrimmed, UriKind.Absolute, out var secUri) ||
                secUri.Scheme != Uri.UriSchemeHttps ||
                string.IsNullOrWhiteSpace(secUri.Host) ||
                !string.IsNullOrEmpty(secUri.UserInfo) ||
                !string.IsNullOrEmpty(secUri.Fragment) ||
                IsPrivateLyricHost(secUri.Host) ||
                IsRestrictedCoverHost(secUri.Host))
            {
                error = T("二级图片基地址必须为有效的公网 HTTPS 地址", "Secondary base URL must be a valid public HTTPS URL");
                return false;
            }
            normalizedSecondary = secTrimmed;
        }
        normalized = trimmed;
        return true;
    }

    private static bool IsRestrictedCoverHost(string host)
    {
        var clean = (host ?? "").Trim().Trim('[', ']').ToLowerInvariant();
        if (clean.Length == 0 ||
            clean is "localhost" or "::1" or "::" ||
            clean.EndsWith(".local", StringComparison.Ordinal) ||
            clean.EndsWith(".localhost", StringComparison.Ordinal) ||
            clean.EndsWith(".internal", StringComparison.Ordinal) ||
            clean.EndsWith(".lan", StringComparison.Ordinal) ||
            clean.EndsWith(".home", StringComparison.Ordinal))
        {
            return true;
        }
        if (System.Net.IPAddress.TryParse(clean, out var ip))
        {
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (System.Net.IPAddress.IsLoopback(ip)) return true;
            var b = ip.GetAddressBytes();
            if (b.Length == 4)
            {
                return b[0] == 0 || b[0] == 10 || b[0] == 127 ||
                       (b[0] == 169 && b[1] == 254) ||
                       (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                       (b[0] == 192 && b[1] == 168) ||
                       (b[0] == 100 && b[1] >= 64 && b[1] <= 127) ||
                       b[0] >= 224;
            }
            if (b.Length == 16)
            {
                return (b[0] & 0xFE) == 0xFC || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80) || b[0] == 0xFF;
            }
        }
        return false;
    }

    private static bool TryValidateLyricSourceUrl(string? raw, out string normalized, out string error)
    {
        normalized = "";
        error = "";
        var trimmed = (raw ?? "").Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            error = T("请输入歌词源地址", "Please enter a lyric source URL");
            return false;
        }
        var probe = System.Text.RegularExpressions.Regex.Replace(
            trimmed, @"\{(?:title|artist|album|duration)\}", "sample",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var probeOther = System.Text.RegularExpressions.Regex.Replace(
            trimmed, @"\{(?:title|artist|album|duration)\}", "other",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var hasTemplate = !string.Equals(probe, trimmed, StringComparison.Ordinal);
        if (!Uri.TryCreate(probe, UriKind.Absolute, out var uri) ||
            !Uri.TryCreate(probeOther, UriKind.Absolute, out var uriOther) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            error = T("歌词源地址必须以 http:// 或 https:// 开头", "URL must start with http:// or https://");
            return false;
        }
        if (!string.Equals(uri.Scheme, uriOther.Scheme, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(uri.Host, uriOther.Host, StringComparison.OrdinalIgnoreCase) ||
            uri.Port != uriOther.Port)
        {
            error = T("占位符不允许出现在协议、域名或端口中", "Placeholders are not allowed in URL scheme, host, or port");
            return false;
        }
        if (string.IsNullOrWhiteSpace(uri.Host) || !string.IsNullOrEmpty(uri.UserInfo) ||
            (!hasTemplate && !string.IsNullOrEmpty(uri.Query)) || !string.IsNullOrEmpty(uri.Fragment))
        {
            error = T("地址格式无效：请勿包含账号或 # 片段", "Invalid URL: omit credentials and fragments");
            return false;
        }
        if (uri.Scheme == Uri.UriSchemeHttp && !IsPrivateLyricHost(uri.Host))
        {
            error = T("公网歌词源必须使用 HTTPS 地址（仅本机或私网字面量 IP 允许 HTTP）", "Public lyric sources require HTTPS (HTTP is only allowed for localhost or literal private LAN IPs)");
            return false;
        }
        normalized = trimmed;
        return true;
    }

    internal static bool IsPrivateLyricHost(string host)
    {
        var raw = (host ?? "").Trim();
        if (raw.Length == 0 || raw.Contains('@')) return false;
        foreach (var ch in raw)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch)) return false;
        }
        var normalized = raw.ToLowerInvariant().Trim('[', ']');
        if (normalized is "localhost" or "::1") return true;
        if (normalized.Contains(':')) return false;
        var parts = normalized.Split('.');
        if (parts.Length != 4) return false;
        Span<int> octets = stackalloc int[4];
        for (var i = 0; i < 4; i++)
        {
            var part = parts[i];
            if (part.Length is 0 or > 3) return false;
            if (part.Length > 1 && part[0] == '0') return false;
            for (var j = 0; j < part.Length; j++)
            {
                if (part[j] < '0' || part[j] > '9') return false;
            }
            if (!int.TryParse(part, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var val) ||
                val < 0 || val > 255)
            {
                return false;
            }
            octets[i] = val;
        }
        var a = octets[0];
        var b = octets[1];
        return a == 127 ||
               a == 10 ||
               (a == 192 && b == 168) ||
               (a == 172 && b >= 16 && b <= 31);
    }

    private static Color Rgb(int rgb) => Color.FromArgb(255,
        (byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));
}
