using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Settings;

namespace AuroraWinUI.Features.Shell;

/// <summary>
/// Professional audio settings layout. It exposes the existing playback model only:
/// </summary>
public sealed partial class MainWindow
{

    private void BuildAudioSettingsPage()
    {
        _buildingExtraSettings = true;
        try
        {
            BuildAudioOutputRows();
            BuildAudioEqRows();
            BuildAudioAdvancedRows();
            BuildAudioServerQualityRows();
            BuildAudioCacheRows();
            BuildAudioBehaviorRows();
        }
        finally
        {
            _buildingExtraSettings = false;
        }
    }

    private StackPanel AudioGroup(string glyph, string title, StackPanel rows, UIElement? action = null)
    {
        var header = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 0, 0, 6) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 20,
            Foreground = (Brush)Application.Current.Resources["AccentBrush"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        header.Children.Add(icon);
        var titleText = new TextBlock
        {
            Text = title,
            Style = (Microsoft.UI.Xaml.Style)Microsoft.UI.Xaml.Application.Current.Resources["SectionTitleStyle"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(titleText, 1);
        header.Children.Add(titleText);
        var actionHost = new ContentControl
        {
            Content = action,
            HorizontalContentAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = action is null ? Visibility.Collapsed : Visibility.Visible,
        };
        Grid.SetColumn(actionHost, 2);
        header.Children.Add(actionHost);
        var panel = new StackPanel { Spacing = 0 };
        panel.Children.Add(header);
        panel.Children.Add(new Border
        {
            Height = 1,
            Background = (Brush)Application.Current.Resources["HairlineBrush"],
            Opacity = 0.7,
            Margin = new Thickness(0, 0, 0, 2),
        });
        panel.Children.Add(rows);
        return panel;
    }

    private Border AudioRow(string title, string? description, FrameworkElement control, string? tooltip = null)
    {
        var grid = new Grid
        {
            ColumnSpacing = 16,
            MinHeight = string.IsNullOrWhiteSpace(description) ? 44 : 56,
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var info = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)Application.Current.Resources["SettingsRowTitleStyle"],
            TextWrapping = TextWrapping.Wrap,
        });
        if (!string.IsNullOrWhiteSpace(description))
        {
            info.Children.Add(new TextBlock
            {
                Text = description,
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                TextWrapping = TextWrapping.Wrap,
            });
        }
        grid.Children.Add(info);
        control.HorizontalAlignment = HorizontalAlignment.Right;
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        grid.Children.Add(control);
        AdaptSettingsControl(grid, info, control);
        var row = new Border
        {
            BorderBrush = (Brush)Application.Current.Resources["HairlineBrush"],
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(0, 4, 0, 4),
            Child = grid,
        };
        if (!string.IsNullOrWhiteSpace(tooltip)) ToolTipService.SetToolTip(row, tooltip);
        return row;
    }

    private Border AudioValueRow(string title, string value, string? description = null)
    {
        var text = new TextBlock
        {
            Text = value,
            FontSize = 13,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            MaxWidth = 260,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(text, value);
        return AudioRow(title, description, text);
    }

    private ComboBox AudioCombo((string Label, string Value)[] options, string selected,
        Func<string, Task> changed)
    {
        var combo = AuroraWinUI.Core.ThemedDialogs.ThemeCombo(new ComboBox
        {
            Style = (Style)Application.Current.Resources["SettingsComboStyle"],
            Width = 200,
            MinHeight = 34,
            FontSize = 13,
            Background = (Brush)Application.Current.Resources["WindowBackgroundBrush"],
            BorderBrush = (Brush)Application.Current.Resources["HairlineBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(10, 0, 28, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
        });
        for (var i = 0; i < options.Length; i++)
        {
            combo.Items.Add(new ComboBoxItem { Content = options[i].Label, Tag = options[i].Value });
            if (options[i].Value == selected) combo.SelectedIndex = i;
        }
        if (combo.SelectedIndex < 0) combo.SelectedIndex = 0;
        combo.SelectionChanged += async (_, _) =>
        {
            if (_buildingExtraSettings || _backend is null) return;
            if (combo.SelectedItem is ComboBoxItem item && item.Tag is string value)
            {
                await ThemedDialogs.RunSafeAsync(() => changed(value), "SettingsAudio.Combo");
            }
        };
        return combo;
    }

    private ToggleSwitch AudioToggle(bool value, Func<bool, Task> changed, bool enabled = true,
        string? tooltip = null)
    {
        var toggle = new ToggleSwitch
        {
            IsOn = value,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
            IsEnabled = enabled,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (!string.IsNullOrWhiteSpace(tooltip)) ToolTipService.SetToolTip(toggle, tooltip);
        toggle.Toggled += async (_, _) =>
        {
            if (_buildingExtraSettings || _backend is null) return;
            await ThemedDialogs.RunSafeAsync(() => changed(toggle.IsOn), "SettingsAudio.Toggle");
        };
        return toggle;
    }

    private void BuildAudioOutputRows()
    {
        _audioOutputRows.Children.Clear();
        var s = _playbackSettings;
        if (s is null) return;
            _audioOutputRows.Children.Add(AudioValueRow(T("音频输出接口", "Audio output interface"), "WASAPI"));
            var outputCombo = AudioCombo(
                new[]
                {
                    (T("共享模式（默认）", "Shared (default)"), "shared"),
                    (T("WASAPI 独占模式", "WASAPI Exclusive"), "exclusive"),
                },
                s.Mpv.OutputMode,
                value => PatchEngineAsync("outputMode", value, true));
            outputCombo.Width = 220;
            _audioOutputRows.Children.Add(AudioRow(
                T("音频输出模式", "Audio output mode"),
                T("独占播放期间其它应用可能无法通过同一设备出声；若设备不支持将自动回退至共享模式。",
                    "Other apps may be unable to play audio on the same device during exclusive playback; falls back to shared mode automatically if unsupported."),
                outputCombo));
            _audioOutputRows.Children.Add(AudioDeviceRow(T("音频输出设备", "Audio output device"),
                _audioDevices?.Mpv ?? Array.Empty<AudioDeviceDto>(), s.Mpv.Device, "device"));
            _audioOutputRows.Children.Add(AudioRow(T("输出采样率", "Output sample rate"), null,
                AudioCombo(new[]
                {
                    (T("自动（跟随源）", "Auto (follow source)"), "auto"), ("44.1 kHz", "44100"), ("48 kHz", "48000"),
                    ("96 kHz", "96000"), ("192 kHz", "192000"),
                }, s.Mpv.SampleRate, value => PatchEngineAsync("sampleRate", value, true))));
            _audioOutputRows.Children.Add(AudioRow(T("输出采样格式", "Output sample format"), null,
                AudioCombo(new[]
                {
                    (T("自动", "Auto"), "auto"), (T("16-bit 整数", "16-bit int"), "s16"),
                    (T("24/32-bit 整数", "24/32-bit int"), "s32"), (T("32-bit 浮点", "32-bit float"), "float"),
                }, s.Mpv.AudioFormat, value => PatchEngineAsync("audioFormat", value, true))));
    }

    private Border AudioDeviceRow(string title, IReadOnlyList<AudioDeviceDto> devices, string selected,
        string key)
    {
        var options = new List<(string Label, string Value)> { (T("系统默认", "System default"), "") };
        options.AddRange(devices.Select(device =>
            (string.IsNullOrWhiteSpace(device.Name) ? device.Id : device.Name, device.Id)));
        if (!string.IsNullOrWhiteSpace(selected) && options.All(option => option.Value != selected))
        {
            options.Add((selected, selected));
        }
        var combo = AudioCombo(options.ToArray(), selected,
            value => PatchEngineAsync(key, value, true));
        var refresh = new Button
        {
            Content = new FontIcon { Glyph = "\uE72C", FontSize = 12 },
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(7),
            Background = (Brush)Application.Current.Resources["FieldBrush"],
            BorderBrush = (Brush)Application.Current.Resources["HairlineBrush"],
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(refresh, T("刷新音频设备", "Refresh audio devices"));
        refresh.Click += async (_, _) =>
        {
            await ThemedDialogs.RunSafeAsync(async () =>
            {
                if (_backend is null) return;
                _audioDevices = await _backend.RequestAudioDevicesAsync();
                BuildAudioSettingsPage();
            }, "SettingsAudio.RefreshDevices");
        };
        var control = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        control.Children.Add(combo);
        control.Children.Add(refresh);
        return AudioRow(title, null, control);
    }

    private static readonly string[] EqBandLabels = { "31", "62", "125", "250", "500", "1k", "2k", "4k", "8k", "16k" };
    private static readonly (string Key, string Zh, string En, double[] Bands)[] EqPresets =
    {
        ("FLAT", "关闭 / 平直", "Off / Flat", new double[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }),
        ("POP", "流行", "Pop", new double[] { -1, 2, 4, 3, 1, -1, 1, 2, 3, 2 }),
        ("VOCAL", "人声", "Vocal", new double[] { -2, -1, 0, 2, 4, 4, 3, 1, 0, -1 }),
        ("BASS_BOOST", "低音增强", "Bass boost", new double[] { 6, 5, 4, 2, 0, 0, 0, 0, 1, 1 }),
        ("ROCK", "摇滚", "Rock", new double[] { 4, 3, 1, -1, -1, 1, 3, 4, 4, 3 }),
        ("ACOUSTIC", "原声", "Acoustic", new double[] { 2, 2, 1, 1, 2, 2, 3, 3, 2, 1 }),
    };

    private DispatcherTimer? _eqPatchTimer;
    private double[]? _pendingEqBands;
    private string _pendingEqPreset = "CUSTOM";
    private bool _pendingEqEnabled;

    private void ScheduleEqPatch(bool enabled, string preset, double[] bands)
    {
        _pendingEqEnabled = enabled;
        _pendingEqPreset = preset;
        _pendingEqBands = (double[])bands.Clone();
        if (_eqPatchTimer is null)
        {
            _eqPatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            _eqPatchTimer.Tick += async (_, _) =>
            {
                _eqPatchTimer.Stop();
                if (_backend is null || _pendingEqBands is null) return;
                try
                {
                    await _settingsStore.PatchAsync(new Dictionary<string, object?>
                    {
                        ["mpv"] = new Dictionary<string, object?>
                        {
                            ["eqEnabled"] = _pendingEqEnabled,
                            ["eqPreset"] = _pendingEqPreset,
                            ["eqBands"] = _pendingEqBands,
                        },
                    });
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("SettingsAudio.EqPatch", $"Failed to apply EQ settings: {ex.Message}");
                }
            };
        }
        _eqPatchTimer.Stop();
        _eqPatchTimer.Start();
    }

    private void BuildAudioEqRows()
    {
        _audioEqRows.Children.Clear();
        var s = _playbackSettings;
        if (s is null) return;

        var eqEnabled = s.Mpv.EqEnabled;
        var eqPreset = string.IsNullOrWhiteSpace(s.Mpv.EqPreset) ? "FLAT" : s.Mpv.EqPreset;
        var bands = new double[10];
        if (s.Mpv.EqBands is { Length: >= 10 })
        {
            Array.Copy(s.Mpv.EqBands, bands, 10);
        }

        if (_audioEqActionHost is not null)
        {
            var headerPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
            var resetFlatBtn = new Button
            {
                Content = T("重置平直", "Reset flat"),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 12,
                IsEnabled = eqEnabled || bands.Any(b => Math.Abs(b) >= 0.05),
            };
            resetFlatBtn.Click += async (_, _) =>
            {
                if (_backend is null) return;
                try
                {
                    await _settingsStore.PatchAsync(new Dictionary<string, object?>
                    {
                        ["mpv"] = new Dictionary<string, object?>
                        {
                            ["eqEnabled"] = false,
                            ["eqPreset"] = "FLAT",
                            ["eqBands"] = new double[10],
                        },
                    });
                    BuildAudioSettingsPage();
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("SettingsAudio.EqReset", ex.Message);
                }
            };
            var enableToggle = AudioToggle(eqEnabled, async value =>
            {
                await _settingsStore.PatchAsync(new Dictionary<string, object?>
                {
                    ["mpv"] = new Dictionary<string, object?>
                    {
                        ["eqEnabled"] = value,
                        ["eqPreset"] = value ? eqPreset : "FLAT",
                        ["eqBands"] = bands,
                    },
                });
                BuildAudioSettingsPage();
            });
            headerPanel.Children.Add(resetFlatBtn);
            headerPanel.Children.Add(enableToggle);
            _audioEqActionHost.Content = headerPanel;
        }

        // Preset selector chips
        var presetWrap = new WrapPanel { HorizontalSpacing = 8, VerticalSpacing = 8, Margin = new Thickness(0, 8, 0, 10) };
        var selectedBrush = (Brush)Application.Current.Resources["SelectedBrush"];
        var accentBrush = (Brush)Application.Current.Resources["AccentBrush"];
        var fieldBrush = (Brush)Application.Current.Resources["FieldBrush"];
        var hairlineBrush = (Brush)Application.Current.Resources["HairlineBrush"];

        foreach (var preset in EqPresets)
        {
            var captured = preset;
            var isCurrent = (captured.Key == "FLAT" && !eqEnabled) || (eqEnabled && eqPreset == captured.Key);
            var chip = new Button
            {
                Content = T(captured.Zh, captured.En),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 5, 12, 5),
                FontSize = 12.5,
                Background = isCurrent ? selectedBrush : fieldBrush,
                BorderBrush = isCurrent ? accentBrush : hairlineBrush,
                BorderThickness = new Thickness(1),
            };
            chip.Click += async (_, _) =>
            {
                if (_backend is null) return;
                try
                {
                    var nextEnabled = captured.Key != "FLAT";
                    await _settingsStore.PatchAsync(new Dictionary<string, object?>
                    {
                        ["mpv"] = new Dictionary<string, object?>
                        {
                            ["eqEnabled"] = nextEnabled,
                            ["eqPreset"] = captured.Key,
                            ["eqBands"] = captured.Bands,
                        },
                    });
                    BuildAudioSettingsPage();
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("SettingsAudio.EqPreset", ex.Message);
                }
            };
            presetWrap.Children.Add(chip);
        }

        var isCustom = eqEnabled && eqPreset == "CUSTOM";
        var customBadge = new Border
        {
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(12, 5, 12, 5),
            Background = isCustom ? selectedBrush : fieldBrush,
            BorderBrush = isCustom ? accentBrush : hairlineBrush,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = isCustom ? 1.0 : 0.65,
            Child = new TextBlock
            {
                Text = T("自定义", "Custom"),
                FontSize = 12.5,
                Foreground = (Brush)Application.Current.Resources["HeadingBrush"],
            },
        };
        presetWrap.Children.Add(customBadge);
        _audioEqRows.Children.Add(presetWrap);

        // 10-band vertical sliders
        var slidersGrid = new Grid
        {
            ColumnSpacing = 6,
            Margin = new Thickness(0, 2, 0, 8),
            Opacity = eqEnabled ? 1.0 : 0.55,
        };
        for (var i = 0; i < 10; i++)
        {
            slidersGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var idx = i;
            var colStack = new StackPanel
            {
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            var dbText = new TextBlock
            {
                Text = FormatDb(bands[idx]),
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(dbText, FontNumeralAlignment.Tabular);

            var slider = new Slider
            {
                Orientation = Orientation.Vertical,
                Minimum = -12,
                Maximum = 12,
                StepFrequency = 0.5,
                Value = bands[idx],
                Height = 136,
                HorizontalAlignment = HorizontalAlignment.Center,
                IsEnabled = eqEnabled,
            };
            slider.ValueChanged += (_, args) =>
            {
                var val = Math.Round(args.NewValue * 2.0) / 2.0;
                dbText.Text = FormatDb(val);
                if (_buildingExtraSettings || _backend is null) return;
                bands[idx] = val;
                customBadge.Background = selectedBrush;
                customBadge.BorderBrush = accentBrush;
                customBadge.Opacity = 1.0;
                ScheduleEqPatch(true, "CUSTOM", bands);
            };

            var freqText = new TextBlock
            {
                Text = EqBandLabels[idx],
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                HorizontalAlignment = HorizontalAlignment.Center,
            };

            colStack.Children.Add(dbText);
            colStack.Children.Add(slider);
            colStack.Children.Add(freqText);
            Grid.SetColumn(colStack, idx);
            slidersGrid.Children.Add(colStack);
        }
        _audioEqRows.Children.Add(slidersGrid);

        _audioEqRows.Children.Add(new TextBlock
        {
            Text = T("关闭时彻底移除音频滤镜、零额外开销；增益提升时自动启用防削波保护避免爆音。",
                "Filter is completely removed when off for zero overhead; automatic anti-clipping headroom protects boosts from distortion."),
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        });
    }

    private static string FormatDb(double db)
    {
        if (Math.Abs(db) < 0.05) return "0";
        return db > 0 ? $"+{db:0.#}" : $"{db:0.#}";
    }

    private void BuildAudioAdvancedRows()
    {
        _audioAdvancedRows.Children.Clear();
        var s = _playbackSettings;
        if (s is null) return;
            _audioAdvancedRows.Children.Add(AudioRow(T("缓冲策略", "Buffer strategy"), null,
                AudioCombo(new[]
                {
                    (T("自动", "Auto"), "auto"), (T("低延迟", "Low latency"), "low"),
                    (T("平衡", "Balanced"), "balanced"), (T("稳定", "Safe"), "safe"),
                }, s.Mpv.Buffer, value => PatchEngineAsync("buffer", value, true))));
            _audioAdvancedRows.Children.Add(AudioRow(T("无缝播放", "Gapless playback"), null,
                AudioToggle(s.Mpv.Gapless, value => PatchEngineAsync("gapless", value, true))));
    }

    private void BuildAudioServerQualityRows()
    {
        _audioServerQualityRows.Children.Clear();
        var s = _playbackSettings;
        if (s is null) return;
        _audioServerQualityRows.Children.Add(AudioRow(T("服务器播放码率", "Server playback bitrate"), null,
            AudioCombo(new[]
            {
                (T("原始音质（不转码）", "Original quality (no transcode)"), "0"), ("64 kbps", "64"), ("96 kbps", "96"),
                ("128 kbps", "128"), ("192 kbps", "192"), ("256 kbps", "256"), ("320 kbps", "320"),
            }, s.Bitrate.ToString(), async value =>
            {
                await PatchPlaybackAsync("bitrate", int.Parse(value));
                BuildAudioServerQualityRows();
            })));
        var format = AudioCombo(new[] { ("Opus", "opus"), ("MP3", "mp3"), ("FLAC", "flac") },
            s.Format, value => PatchPlaybackAsync("format", value));
        format.IsEnabled = s.Bitrate > 0;
        var formatRow = AudioRow(T("转码格式", "Transcode format"),
            s.Bitrate > 0
                ? null
                : T("原始音质不转码，转码格式当前不适用；切回转码后恢复此前选择。",
                    "Original quality is not transcoded; the format is not applicable and the previous choice returns when transcoding is enabled."),
            format);
        formatRow.Opacity = s.Bitrate > 0 ? 1 : 0.62;
        _audioServerQualityRows.Children.Add(formatRow);
    }

    private void BuildAudioCacheRows()
    {
        _audioCacheRows.Children.Clear();
        var s = _playbackSettings;
        if (s is null) return;
        if (_audioCacheActionHost is not null)
        {
            _audioCacheActionHost.Content = AudioToggle(s.PlaybackCache, async value =>
            {
                await PatchPlaybackAsync("playbackCache", value);
                BuildAudioCacheRows();
            }, true, T("关闭后保留现有缓存文件与配置值。", "Turning it off keeps existing cache files and saved values."));
        }
        var limit = AudioCombo(new[]
        {
            ("512 MB", "512"), ("1 GB", "1024"), ("2 GB", "2048"), ("4 GB", "4096"), ("8 GB", "8192"),
        }, s.CacheLimitMb.ToString(), value => PatchPlaybackAsync("cacheLimitMb", int.Parse(value)));
        limit.IsEnabled = s.PlaybackCache;
        var limitRow = AudioRow(T("缓存容量上限", "Cache limit"), null, limit);
        limitRow.Opacity = s.PlaybackCache ? 1 : 0.55;
        _audioCacheRows.Children.Add(limitRow);
        var retention = AudioCombo(new[]
        {
            (T("1 天", "1 day"), "24"), (T("3 天", "3 days"), "72"), (T("7 天", "7 days"), "168"), (T("30 天", "30 days"), "720"),
        }, s.CacheRetentionHours.ToString(), value => PatchPlaybackAsync("cacheRetentionHours", int.Parse(value)));
        retention.IsEnabled = s.PlaybackCache;
        var retentionRow = AudioRow(T("缓存保留时间", "Cache retention"), null, retention);
        retentionRow.Opacity = s.PlaybackCache ? 1 : 0.55;
        _audioCacheRows.Children.Add(retentionRow);
    }

    private void BuildAudioBehaviorRows()
    {
        _audioBehaviorRows.Children.Clear();
        var s = _playbackSettings;
        if (s is null) return;
        _audioBehaviorRows.Children.Add(AudioRow(T("播放失败时自动切换下一首", "Play next track on error"), null,
            AudioToggle(s.AutoNextOnError, value => PatchPlaybackAsync("autoNextOnError", value))));
        var scrobbleVal = s.ScrobblePercent is 50 or 60 or 75 or 80 or 90 or 100
            ? s.ScrobblePercent.ToString()
            : s.ScrobblePercent switch { <= 55 => "50", <= 67 => "60", <= 77 => "75", <= 85 => "80", <= 95 => "90", _ => "100" };
        _audioBehaviorRows.Children.Add(AudioRow(
            T("播放记录上报阈值", "Playback record threshold"),
            T("同时控制服务器 scrobble 上报与播放器本地播放记录的触发进度（单曲最长播放满 4 分钟即触发）",
                "Controls both server scrobble reporting and local playback history threshold (capped at 4 minutes per track)"),
            AudioCombo(new[]
            {
                ("50%", "50"), ("60%", "60"), ("75%", "75"), ("80%", "80"), ("90%", "90"), ("100%", "100"),
            }, scrobbleVal, value => PatchPlaybackAsync("scrobblePercent", int.Parse(value)))));
        _audioBehaviorRows.Children.Add(AudioRow(
            T("听歌统计数据源", "Listening stats data source"),
            T("选择「听歌统计」页面使用的播放记录统计口径",
                "Choose which playback data source is used by Listening stats"),
            AudioCombo(new[]
            {
                (T("合并本地与服务器（默认）", "Merged local & server (default)"), "merged"),
                (T("仅播放器本地", "Local player only"), "local"),
                (T("仅服务器", "Server only"), "server"),
            }, string.IsNullOrWhiteSpace(s.StatsSource) ? "merged" : s.StatsSource, value => PatchPlaybackAsync("statsSource", value))));
        _audioBehaviorRows.Children.Add(AudioRow(
            T("合并多版本重复歌曲", "Merge duplicate song versions"),
            T("开启后在歌曲列表与搜索结果中折叠同一首歌的多音质版本为一行，点播后仍可通过音质徽章切换全部版本",
                "Collapse duplicate quality versions of the same song into one row in song lists and search results; switch all versions anytime from the quality badge"),
            AudioToggle(s.MergeVersions, value => PatchPlaybackAsync("mergeVersions", value))));
        _audioBehaviorRows.Children.Add(AudioRow(
            T("多版本默认优先", "Default version priority"),
            null,
            AudioCombo(new[]
            {
                (T("最高音质优先", "Highest quality first"), "highest"),
                (T("臻品母带优先", "Master first"), "master"),
                (T("臻品全景声优先", "Spatial Audio first"), "spatial"),
                (T("Hi-Res 优先", "Hi-Res first"), "hires"),
                (T("SQ无损优先", "SQ Lossless first"), "lossless"),
                (T("标准音质优先", "Standard quality first"), "lossy"),
            }, s.VersionPreference, value => PatchPlaybackAsync("versionPreference", value))));
    }

    private void BuildAudioResetRows()
    {
        _audioResetRows.Children.Clear();
        var reset = ActionButton(T("恢复音频默认设置", "Restore audio defaults"));
        reset.Style = (Style)Application.Current.Resources["SettingsDangerButtonStyle"];
        reset.HorizontalAlignment = HorizontalAlignment.Left;
        reset.Click += async (_, _) =>
        {
            await ThemedDialogs.RunSafeAsync(async () =>
            {
                if (_backend is null) return;
                var confirm = ThemedDialogs.ApplyTheme(new ContentDialog
                {
                    Title = T("恢复音频默认设置？", "Restore audio defaults?"),
                    Content = new TextBlock
                    {
                        Text = T("仅重置播放引擎、输出、高级音频、服务器音质、播放缓存与播放行为；不会删除缓存文件、曲库或账号。",
                            "Resets engine, output, advanced audio, server quality, playback cache and behaviour only. Cache files, library and accounts are kept."),
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 12.5,
                    },
                    PrimaryButtonText = T("恢复", "Restore"),
                    CloseButtonText = T("取消", "Cancel"),
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = Root.XamlRoot,
                    RequestedTheme = Root.RequestedTheme,
                });
                if (await ThemedDialogs.ShowSafeAsync(confirm, Root.XamlRoot, applyTheme: false, context: "SettingsAudio.Reset") != ContentDialogResult.Primary) return;
                await _settingsStore.PatchAsync(new Dictionary<string, object?>
                {
                    ["mpv"] = new Dictionary<string, object?>
                    {
                        ["outputMode"] = "shared",
                        ["device"] = "",
                        ["sampleRate"] = "auto",
                        ["audioFormat"] = "auto",
                        ["buffer"] = "balanced",
                        ["gapless"] = true,
                        ["eqEnabled"] = false,
                        ["eqPreset"] = "FLAT",
                        ["eqBands"] = new double[10],
                    },
                    ["bitrate"] = 0,
                    ["format"] = "opus",
                    ["playbackCache"] = true,
                    ["cacheLimitMb"] = 2048,
                    ["cacheRetentionHours"] = 168,
                    ["autoNextOnError"] = false,
                    ["scrobblePercent"] = 100,
                    ["statsSource"] = "merged",
                    ["mergeVersions"] = false,
                    ["versionPreference"] = "highest",
                });
                BuildAudioSettingsPage();
            }, "SettingsAudio.ResetAll");
        };
        _audioResetRows.Children.Add(reset);
    }
}
