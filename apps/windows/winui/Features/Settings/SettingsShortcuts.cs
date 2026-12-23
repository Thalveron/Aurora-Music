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

/// <summary>Grouped shortcut editor with preset switching, scope badges, keycap visuals and conflict detection.</summary>
public sealed partial class MainWindow
{
    private void BuildShortcutSettingsPage()
    {
        _shortcutsCategoryRows.Children.Clear();
        var s = _playbackSettings;
        if (s is null)
        {
            _shortcutsCategoryRows.Children.Add(new SettingsRow
            {
                Icon = "\uE765",
                Title = T("正在加载快捷键…", "Loading shortcuts…"),
            });
            return;
        }

        // Top preset bar: switch between Default (Modern Player) and QQ Music Classic, plus Restore Default.
        var activePreset = DetectActiveShortcutPreset(s);
        var presetCombo = ThemedDialogs.ThemeCombo(new ComboBox
        {
            Style = (Style)Application.Current.Resources["SettingsComboStyle"],
            Width = 220,
            MinHeight = 34,
        });
        presetCombo.Items.Add(new ComboBoxItem { Content = T("默认（现代播放器）", "Default (Modern player)"), Tag = "default" });
        presetCombo.Items.Add(new ComboBoxItem { Content = T("QQ 音乐经典风格", "QQ Music classic"), Tag = "qqmusic" });
        if (activePreset == "custom")
        {
            presetCombo.Items.Add(new ComboBoxItem { Content = T("自定义方案", "Custom"), Tag = "custom" });
        }
        presetCombo.SelectedIndex = activePreset switch
        {
            "default" => 0,
            "qqmusic" => 1,
            _ => 2,
        };
        var suppressPresetChange = false;
        presetCombo.SelectionChanged += async (_, _) =>
        {
            await ThemedDialogs.RunSafeAsync(async () =>
            {
                if (suppressPresetChange || _backend is null) return;
                if (presetCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
                {
                    suppressPresetChange = true;
                    try
                    {
                        if (tag == "default")
                        {
                            await _settingsStore.ResetShortcutsAsync();
                            BuildShortcutSettingsPage();
                        }
                        else if (tag == "qqmusic")
                        {
                            await _settingsStore.SetShortcutsBatchAsync(new Dictionary<string, string>(QqMusicShortcutPreset));
                            BuildShortcutSettingsPage();
                        }
                    }
                    finally
                    {
                        suppressPresetChange = false;
                    }
                }
            }, "SettingsShortcuts.PresetChanged");
        };

        var resetTop = ActionButton(T("恢复默认", "Restore defaults"));
        resetTop.Click += async (_, _) =>
        {
            await ThemedDialogs.RunSafeAsync(async () =>
            {
                if (_backend is null) return;
                await _settingsStore.ResetShortcutsAsync();
                BuildShortcutSettingsPage();
            }, "SettingsShortcuts.ResetDefaults");
        };

        var presetActions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        presetActions.Children.Add(presetCombo);
        presetActions.Children.Add(resetTop);

        var conflictCount = _globalHotkeyConflicts.Count;
        var presetDesc = conflictCount > 0
            ? T($"有 {conflictCount} 个全局热键与其他软件冲突（已自动回退为仅应用内生效），可点击对应行重新绑定。",
                $"{conflictCount} global hotkey(s) conflict with another app and fell back to in-app only.")
            : T("含双修饰键（如 Ctrl+Alt）的播放/歌词/窗口快捷键支持全局热键（后台/最小化生效）；单键仅应用内生效，输入文本框时自动暂停拦截。",
                "Multi-modifier playback/lyrics/window shortcuts work globally in the background; bare keys work in-app only and pause while typing.");

        AddSettingsRow(_shortcutsCategoryRows, new SettingsRow
        {
            Icon = "\uE771",
            Title = T("预设方案", "Shortcut preset"),
            Description = presetDesc,
            RowContent = presetActions,
        });

        AddShortcutSection(T("播放控制", "Playback"), new[]
        {
            ("playPause", T("播放 / 暂停", "Play / pause")),
            ("previous", T("上一首", "Previous track")),
            ("next", T("下一首", "Next track")),
            ("seekBack", T("后退 5 秒", "Seek back 5 seconds")),
            ("seekForward", T("快进 5 秒", "Seek forward 5 seconds")),
        }, s);
        AddShortcutSection(T("音量控制", "Volume"), new[]
        {
            ("volumeUp", T("增大音量", "Volume up")),
            ("volumeDown", T("减小音量", "Volume down")),
            ("mute", T("静音 / 取消静音", "Mute / unmute")),
        }, s);
        AddShortcutSection(T("播放模式", "Playback modes"), new[]
        {
            ("shuffle", T("切换随机播放", "Toggle shuffle")),
            ("loop", T("切换循环模式", "Cycle loop mode")),
        }, s);
        AddShortcutSection(T("歌词与窗口", "Lyrics and window"), new[]
        {
            ("desktopLyrics", T("显示 / 隐藏桌面歌词", "Toggle desktop lyrics")),
            ("lockLyrics", T("锁定 / 解锁桌面歌词", "Lock / unlock desktop lyrics")),
            ("toggleWindow", T("显示 / 隐藏主窗口", "Show / hide main window")),
            ("search", T("打开音乐搜索", "Open search")),
            ("settings", T("打开设置", "Open settings")),
            ("help", T("快捷键帮助", "Shortcut help")),
        }, s);
        AddShortcutSection(T("页面导航", "Page navigation"), new[]
        {
            ("page1", T("切换到第 1 个菜单", "Go to menu 1")),
            ("page2", T("切换到第 2 个菜单", "Go to menu 2")),
            ("page3", T("切换到第 3 个菜单", "Go to menu 3")),
            ("page4", T("切换到第 4 个菜单", "Go to menu 4")),
            ("page5", T("切换到第 5 个菜单", "Go to menu 5")),
            ("page6", T("切换到第 6 个菜单", "Go to menu 6")),
            ("page7", T("切换到第 7 个菜单", "Go to menu 7")),
            ("page8", T("切换到第 8 个菜单", "Go to menu 8")),
            ("page9", T("切换到第 9 个菜单", "Go to menu 9")),
        }, s);
    }

    private void AddShortcutSection(string title, (string Id, string Label)[] items, PlaybackSettingsDto settings)
    {
        _shortcutsCategoryRows.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)Application.Current.Resources["SettingsRowTitleStyle"],
            Foreground = (Brush)Application.Current.Resources["NavCategoryBrush"],
            Margin = new Thickness(38, 14, 0, 4),
        });
        foreach (var (id, label) in items)
        {
            var custom = settings.Shortcuts.TryGetValue(id, out var value) ? value : "";
            var combo = ResolveEffectiveShortcut(settings, id);
            var keycaps = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
            };
            foreach (var key in combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                keycaps.Children.Add(Keycap(key));
            }
            if (keycaps.Children.Count == 0)
            {
                keycaps.Children.Add(new TextBlock
                {
                    Text = T("未设置", "Not set"),
                    Style = (Style)Application.Current.Resources["SettingsValueTextStyle"],
                });
            }

            string scopeText;
            if (_globalHotkeyConflicts.TryGetValue(id, out var conflictCombo))
            {
                scopeText = T($"全局热键冲突（{conflictCombo} 已被其他程序占用，当前仅应用内生效）",
                    $"Global hotkey conflict ({conflictCombo} in use by another app; in-app only)");
            }
            else if (_globalHotkeyRegistered.Contains(id))
            {
                scopeText = T("全局热键（后台 / 最小化生效）", "Global hotkey (works in background)");
            }
            else if (GlobalCapableShortcuts.Contains(id))
            {
                scopeText = T("仅应用内生效（设为 Ctrl+Alt+键 可启用全局热键）", "In-app only (use Ctrl+Alt+key for global)");
            }
            else
            {
                scopeText = T("仅应用内生效", "In-app only");
            }

            var change = ActionButton(T("更改", "Change"));
            change.Click += async (_, _) => await ThemedDialogs.RunSafeAsync(
                () => EditShortcutPageAsync(id, label, combo),
                "SettingsShortcuts.Edit");
            var clear = IconAction("\uE74D", T("恢复默认", "Reset"), !string.IsNullOrWhiteSpace(custom));
            clear.Click += async (_, _) =>
            {
                await ThemedDialogs.RunSafeAsync(async () =>
                {
                    if (_backend is null) return;
                    await _settingsStore.SetShortcutAsync(id, "");
                    BuildShortcutSettingsPage();
                }, "SettingsShortcuts.Clear");
            };
            var right = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
            };
            right.Children.Add(keycaps);
            right.Children.Add(change);
            right.Children.Add(clear);
            AddSettingsRow(_shortcutsCategoryRows, new SettingsRow
            {
                Icon = _globalHotkeyRegistered.Contains(id) ? "\uE774" : "\uE765",
                Title = label,
                Description = scopeText,
                RowContent = right,
            });
        }
    }

    private Border Keycap(string key)
    {
        return new Border
        {
            MinWidth = 26,
            Height = 26,
            Padding = new Thickness(7, 0, 7, 0),
            CornerRadius = new CornerRadius(6),
            Background = (Brush)Application.Current.Resources["FieldBrush"],
            BorderBrush = (Brush)Application.Current.Resources["HairlineBrush"],
            BorderThickness = new Thickness(1),
            Child = new TextBlock
            {
                Text = key,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
            },
        };
    }

    private async Task EditShortcutPageAsync(string id, string label, string current)
    {
        if (_backend is null || _playbackSettings is null) return;
        _isRecordingShortcut = true;
        try
        {
            var box = new TextBox
            {
                Text = current,
                PlaceholderText = T("点击此处后直接按下组合键（如 Ctrl+Alt+Left）", "Focus here and press keys (e.g. Ctrl+Alt+Left)"),
                Style = (Style)Application.Current.Resources["SettingsTextInputStyle"],
                Width = 340,
                IsReadOnly = false,
            };
            var error = new TextBlock
            {
                Foreground = (Brush)Application.Current.Resources["DangerBrush"],
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed,
            };
            box.PreviewKeyDown += (_, e) =>
            {
                var vk = e.Key;
                if (vk == Windows.System.VirtualKey.Escape || vk == Windows.System.VirtualKey.Tab)
                {
                    return;
                }
                if (vk is Windows.System.VirtualKey.Control or Windows.System.VirtualKey.LeftControl or Windows.System.VirtualKey.RightControl
                    or Windows.System.VirtualKey.Shift or Windows.System.VirtualKey.LeftShift or Windows.System.VirtualKey.RightShift
                    or Windows.System.VirtualKey.Menu or Windows.System.VirtualKey.LeftMenu or Windows.System.VirtualKey.RightMenu
                    or Windows.System.VirtualKey.LeftWindows or Windows.System.VirtualKey.RightWindows)
                {
                    e.Handled = true;
                    return;
                }
                var captured = FormatCapturedShortcut(vk);
                if (!string.IsNullOrEmpty(captured))
                {
                    e.Handled = true;
                    box.Text = captured;
                    box.SelectionStart = box.Text.Length;
                    error.Visibility = Visibility.Collapsed;
                }
            };
            var panel = new StackPanel { Spacing = 8 };
            var hint = GlobalCapableShortcuts.Contains(id)
                ? T("聚焦输入框后直接按下按键组合即可录入。使用双修饰键（如 Ctrl+Alt+方向键/字母）将自动注册为系统全局热键（后台/最小化生效）。",
                    "Focus the box and press your key combination. Multi-modifier combinations (e.g. Ctrl+Alt+Key) automatically register as global hotkeys.")
                : T("聚焦输入框后直接按下按键组合即可录入（仅应用内生效，输入文本框时自动跳过）。",
                    "Focus the box and press your key combination (in-app only; pauses while typing).");
            panel.Children.Add(new TextBlock
            {
                Text = hint,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            });
            panel.Children.Add(box);
            panel.Children.Add(error);
            var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
            {
                Title = T("更改快捷键 · ", "Change shortcut · ") + label,
                Content = panel,
                PrimaryButtonText = T("保存", "Save"),
                CloseButtonText = T("取消", "Cancel"),
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.RequestedTheme,
            });
            while (await ThemedDialogs.ShowSafeAsync(dialog, Root.XamlRoot, applyTheme: false, context: "SettingsShortcuts.Record") == ContentDialogResult.Primary)
            {
                var raw = box.Text.Trim();
                if (!TryParseShortcut(raw, out var parsedKey, out var parsedMods))
                {
                    error.Text = T("无法识别该组合，请直接在输入框内按下按键或使用 Ctrl+Alt+Left 格式。",
                        "Invalid key combination; press the keys directly or use Ctrl+Alt+Left format.");
                    error.Visibility = Visibility.Visible;
                    continue;
                }
                var combo = FormatShortcutCanonical(parsedKey, parsedMods);
                string? conflict = null;
                foreach (var actionId in ShortcutLabels.Keys)
                {
                    if (actionId == id) continue;
                    var effective = ResolveEffectiveShortcut(_playbackSettings, actionId);
                    if (TryParseShortcut(effective, out var ek, out var em) && ek == parsedKey && em == parsedMods)
                    {
                        conflict = ShortcutLabels.TryGetValue(actionId, out var name) ? name : actionId;
                        break;
                    }
                }
                if (conflict is not null)
                {
                    error.Text = T("该组合已被“", "This combination is already used by “") + conflict + T("”使用，未保存。", "”.");
                    error.Visibility = Visibility.Visible;
                    continue;
                }
                await _settingsStore.SetShortcutAsync(id, combo);
                BuildShortcutSettingsPage();
                return;
            }
        }
        finally
        {
            _isRecordingShortcut = false;
        }
    }
}
