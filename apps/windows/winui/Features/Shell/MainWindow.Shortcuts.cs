using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;
using AuroraWinUI.Core;
using AuroraWinUI.Features.NowPlaying;
using AuroraWinUI.Features.Settings;
using AuroraWinUI.Features.Tray;

namespace AuroraWinUI.Features.Shell;

public sealed partial class MainWindow
{
    private static readonly string[] ShortcutPageRoutes =
        { "home", "search", "playing", "together", "local", "servers", "stars", "lists", "radios" };

    private static readonly Dictionary<string, string> ShortcutLabels = new()
    {
        ["playPause"] = "播放 / 暂停",
        ["next"] = "下一首",
        ["previous"] = "上一首",
        ["seekForward"] = "快进 5 秒",
        ["seekBack"] = "后退 5 秒",
        ["volumeUp"] = "增大音量",
        ["volumeDown"] = "减小音量",
        ["mute"] = "静音 / 取消静音",
        ["shuffle"] = "切换随机播放",
        ["loop"] = "切换循环模式",
        ["search"] = "音乐搜索",
        ["desktopLyrics"] = "显示 / 隐藏桌面歌词",
        ["lockLyrics"] = "锁定 / 解锁桌面歌词",
        ["toggleWindow"] = "显示 / 隐藏主窗口",
        ["settings"] = "设置",
        ["help"] = "快捷键帮助",
        ["page1"] = "切换到第 1 个菜单", ["page2"] = "切换到第 2 个菜单",
        ["page3"] = "切换到第 3 个菜单", ["page4"] = "切换到第 4 个菜单",
        ["page5"] = "切换到第 5 个菜单", ["page6"] = "切换到第 6 个菜单",
        ["page7"] = "切换到第 7 个菜单", ["page8"] = "切换到第 8 个菜单",
        ["page9"] = "切换到第 9 个菜单",
    };

    private static readonly HashSet<string> GlobalCapableShortcuts = new(StringComparer.Ordinal)
    {
        "playPause", "next", "previous", "volumeUp", "volumeDown",
        "mute", "desktopLyrics", "lockLyrics", "toggleWindow",
    };

    private static readonly Dictionary<string, string> DefaultShortcutPreset = new(StringComparer.Ordinal)
    {
        ["playPause"] = "Space",
        ["next"] = "Ctrl+Right",
        ["previous"] = "Ctrl+Left",
        ["seekForward"] = "Right",
        ["seekBack"] = "Left",
        ["volumeUp"] = "Ctrl+Up",
        ["volumeDown"] = "Ctrl+Down",
        ["mute"] = "Ctrl+M",
        ["shuffle"] = "Ctrl+S",
        ["loop"] = "Ctrl+R",
        ["search"] = "Ctrl+F",
        ["desktopLyrics"] = "Ctrl+L",
        ["lockLyrics"] = "Ctrl+Shift+L",
        ["toggleWindow"] = "Ctrl+Alt+Q",
        ["settings"] = "Ctrl+,",
        ["help"] = "F1",
        ["page1"] = "Ctrl+1", ["page2"] = "Ctrl+2", ["page3"] = "Ctrl+3",
        ["page4"] = "Ctrl+4", ["page5"] = "Ctrl+5", ["page6"] = "Ctrl+6",
        ["page7"] = "Ctrl+7", ["page8"] = "Ctrl+8", ["page9"] = "Ctrl+9",
    };

    private static readonly Dictionary<string, string> QqMusicShortcutPreset = new(StringComparer.Ordinal)
    {
        ["playPause"] = "Space",
        ["next"] = "Ctrl+Alt+Right",
        ["previous"] = "Ctrl+Alt+Left",
        ["seekForward"] = "Right",
        ["seekBack"] = "Left",
        ["volumeUp"] = "Ctrl+Alt+Up",
        ["volumeDown"] = "Ctrl+Alt+Down",
        ["mute"] = "Ctrl+Alt+S",
        ["shuffle"] = "Ctrl+Shift+S",
        ["loop"] = "Ctrl+Shift+R",
        ["search"] = "Ctrl+F",
        ["desktopLyrics"] = "Ctrl+Alt+D",
        ["lockLyrics"] = "Ctrl+Alt+E",
        ["toggleWindow"] = "Ctrl+Alt+Q",
        ["settings"] = "Ctrl+,",
        ["help"] = "F1",
        ["page1"] = "Ctrl+1", ["page2"] = "Ctrl+2", ["page3"] = "Ctrl+3",
        ["page4"] = "Ctrl+4", ["page5"] = "Ctrl+5", ["page6"] = "Ctrl+6",
        ["page7"] = "Ctrl+7", ["page8"] = "Ctrl+8", ["page9"] = "Ctrl+9",
    };

    private readonly Dictionary<(VirtualKey Key, VirtualKeyModifiers Modifiers), string> _activeShortcutBindings = new();
    private readonly Dictionary<int, string> _globalHotkeyIdToAction = new();
    private readonly HashSet<string> _globalHotkeyRegistered = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _globalHotkeyConflicts = new(StringComparer.Ordinal);
    private bool _isRecordingShortcut;
    private const int GlobalHotkeyBaseId = 0x5100;

    private string ResolveEffectiveShortcut(PlaybackSettingsDto settings, string id)
    {
        if (settings.Shortcuts.TryGetValue(id, out var custom) && !string.IsNullOrWhiteSpace(custom))
            return custom;
        if (settings.DefaultShortcuts.TryGetValue(id, out var fallback) && !string.IsNullOrWhiteSpace(fallback))
            return fallback;
        return DefaultShortcutPreset.TryGetValue(id, out var builtIn) ? builtIn : "";
    }

    private string DetectActiveShortcutPreset(PlaybackSettingsDto settings)
    {
        bool Matches(Dictionary<string, string> preset)
        {
            foreach (var (id, expected) in preset)
            {
                var effective = ResolveEffectiveShortcut(settings, id);
                if (!TryParseShortcut(effective, out var ek, out var em)) return false;
                if (!TryParseShortcut(expected, out var pk, out var pm)) return false;
                if (ek != pk || em != pm) return false;
            }
            return true;
        }
        if (Matches(DefaultShortcutPreset)) return "default";
        if (Matches(QqMusicShortcutPreset)) return "qqmusic";
        return "custom";
    }

    private bool IsTextInputFocused()
    {
        try
        {
            if (Root?.XamlRoot is null) return false;
            var focused = FocusManager.GetFocusedElement(Root.XamlRoot);
            if (focused is TextBox or PasswordBox or RichEditBox or AutoSuggestBox) return true;
            if (focused is ComboBox combo && combo.IsEditable) return true;
            if (focused is DependencyObject dep)
            {
                var current = VisualTreeHelper.GetParent(dep);
                while (current is not null)
                {
                    if (current is TextBox or PasswordBox or RichEditBox or AutoSuggestBox) return true;
                    if (current is ComboBox parentCombo && parentCombo.IsEditable) return true;
                    current = VisualTreeHelper.GetParent(current);
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static VirtualKeyModifiers GetCurrentModifiers()
    {
        var mods = VirtualKeyModifiers.None;
        if (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down))
            mods |= VirtualKeyModifiers.Control;
        if (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down))
            mods |= VirtualKeyModifiers.Shift;
        if (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(CoreVirtualKeyStates.Down))
            mods |= VirtualKeyModifiers.Menu;
        if (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.LeftWindows).HasFlag(CoreVirtualKeyStates.Down) ||
            InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.RightWindows).HasFlag(CoreVirtualKeyStates.Down))
            mods |= VirtualKeyModifiers.Windows;
        return mods;
    }

    /// <summary>
    /// Tunneling PreviewKeyDown handler on Root: intercepts bound shortcuts BEFORE focused
    /// Buttons, ToggleButtons, ListViewItems, NavigationViewItems, or ComboBoxes consume Space/Arrows.
    /// </summary>
    private void Root_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (_isRecordingShortcut) return;
        if (IsTextInputFocused()) return;

        var key = e.Key;
        if (key is VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl
            or VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift
            or VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu
            or VirtualKey.LeftWindows or VirtualKey.RightWindows)
        {
            return;
        }

        var mods = GetCurrentModifiers();
        if (_activeShortcutBindings.TryGetValue((key, mods), out var actionId))
        {
            e.Handled = true;
            ExecuteShortcut(actionId);
        }
    }

    private static bool IsGlobalHotkeyEligible(VirtualKey key, VirtualKeyModifiers modifiers)
    {
        var count = 0;
        if (modifiers.HasFlag(VirtualKeyModifiers.Control)) count++;
        if (modifiers.HasFlag(VirtualKeyModifiers.Menu)) count++;
        if (modifiers.HasFlag(VirtualKeyModifiers.Shift)) count++;
        if (modifiers.HasFlag(VirtualKeyModifiers.Windows)) count++;
        // Require at least 2 modifiers (e.g. Ctrl+Alt+Left) or Win modifier so single-key / common
        // editor shortcuts (Space, Left/Right, Ctrl+Left, Ctrl+S) never hijack other apps.
        if (count >= 2 || modifiers.HasFlag(VirtualKeyModifiers.Windows)) return true;
        // Also allow dedicated hardware media keys globally.
        var vk = (int)key;
        return vk is 0xB0 or 0xB1 or 0xB2 or 0xB3;
    }

    private static uint ToWin32Modifiers(VirtualKeyModifiers modifiers)
    {
        uint flags = MOD_NOREPEAT;
        if (modifiers.HasFlag(VirtualKeyModifiers.Control)) flags |= MOD_CONTROL;
        if (modifiers.HasFlag(VirtualKeyModifiers.Menu)) flags |= MOD_ALT;
        if (modifiers.HasFlag(VirtualKeyModifiers.Shift)) flags |= MOD_SHIFT;
        if (modifiers.HasFlag(VirtualKeyModifiers.Windows)) flags |= MOD_WIN;
        return flags;
    }

    private void UnregisterGlobalHotkeys()
    {
        if (_hwnd != IntPtr.Zero)
        {
            foreach (var hotkeyId in _globalHotkeyIdToAction.Keys)
            {
                try { UnregisterHotKey(_hwnd, hotkeyId); } catch { }
            }
        }
        _globalHotkeyIdToAction.Clear();
        _globalHotkeyRegistered.Clear();
        _globalHotkeyConflicts.Clear();
    }

    private void HandleGlobalHotkey(int hotkeyId)
    {
        if (_isRecordingShortcut) return;
        if (_globalHotkeyIdToAction.TryGetValue(hotkeyId, out var actionId))
        {
            ExecuteShortcut(actionId);
        }
    }

    private void ApplyShortcuts(PlaybackSettingsDto settings)
    {
        _activeShortcutBindings.Clear();
        UnregisterGlobalHotkeys();

        var nextGlobalId = GlobalHotkeyBaseId;
        foreach (var id in ShortcutLabels.Keys)
        {
            var combo = ResolveEffectiveShortcut(settings, id);
            if (!TryParseShortcut(combo, out var key, out var modifiers)) continue;

            _activeShortcutBindings[(key, modifiers)] = id;

            if (_hwnd != IntPtr.Zero && GlobalCapableShortcuts.Contains(id) && IsGlobalHotkeyEligible(key, modifiers))
            {
                var hotkeyId = nextGlobalId++;
                if (RegisterHotKey(_hwnd, hotkeyId, ToWin32Modifiers(modifiers), (uint)key))
                {
                    _globalHotkeyIdToAction[hotkeyId] = id;
                    _globalHotkeyRegistered.Add(id);
                }
                else
                {
                    var canonical = FormatShortcutCanonical(key, modifiers);
                    _globalHotkeyConflicts[id] = canonical;
                    AppLogger.Warn("MainWindow.Shortcuts", $"Global hotkey registration conflict for '{id}' ({canonical})");
                }
            }
        }
    }

    private static string FormatCapturedShortcut(VirtualKey key)
    {
        var mods = GetCurrentModifiers();
        return FormatShortcutCanonical(key, mods);
    }

    private static string FormatShortcutCanonical(VirtualKey key, VirtualKeyModifiers modifiers)
    {
        var parts = new List<string>();
        if (modifiers.HasFlag(VirtualKeyModifiers.Control)) parts.Add("Ctrl");
        if (modifiers.HasFlag(VirtualKeyModifiers.Shift)) parts.Add("Shift");
        if (modifiers.HasFlag(VirtualKeyModifiers.Menu)) parts.Add("Alt");
        if (modifiers.HasFlag(VirtualKeyModifiers.Windows)) parts.Add("Win");
        var keyName = (int)key switch
        {
            188 => ",",
            190 => ".",
            191 => "/",
            189 => "-",
            187 => "=",
            219 => "[",
            221 => "]",
            186 => ";",
            222 => "'",
            192 => "`",
            220 => "\\",
            >= (int)VirtualKey.Number0 and <= (int)VirtualKey.Number9
                => ((char)('0' + ((int)key - (int)VirtualKey.Number0))).ToString(),
            _ => key.ToString(),
        };
        parts.Add(keyName);
        return string.Join("+", parts);
    }

    private static bool TryParseShortcut(string combo, out VirtualKey key, out VirtualKeyModifiers modifiers)
    {
        key = VirtualKey.None;
        modifiers = VirtualKeyModifiers.None;
        if (string.IsNullOrWhiteSpace(combo)) return false;
        var parts = combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;
        foreach (var part in parts.Take(parts.Length - 1))
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl":
                case "control": modifiers |= VirtualKeyModifiers.Control; break;
                case "shift": modifiers |= VirtualKeyModifiers.Shift; break;
                case "alt": modifiers |= VirtualKeyModifiers.Menu; break;
                case "win":
                case "meta": modifiers |= VirtualKeyModifiers.Windows; break;
                default: return false;
            }
        }
        var name = parts[^1];
        switch (name.ToLowerInvariant())
        {
            case ",": case "comma": key = (VirtualKey)188; return true;
            case ".": case "period": key = (VirtualKey)190; return true;
            case "/": case "slash": key = (VirtualKey)191; return true;
            case "-": case "minus": key = (VirtualKey)189; return true;
            case "=": case "plus": case "equal": key = (VirtualKey)187; return true;
            case "[": key = (VirtualKey)219; return true;
            case "]": key = (VirtualKey)221; return true;
            case ";": key = (VirtualKey)186; return true;
            case "'": key = (VirtualKey)222; return true;
            case "`": key = (VirtualKey)192; return true;
            case "\\": key = (VirtualKey)220; return true;
            case "space": key = VirtualKey.Space; return true;
            case "esc": case "escape": key = VirtualKey.Escape; return true;
            case "enter": case "return": key = VirtualKey.Enter; return true;
            case "backspace": key = VirtualKey.Back; return true;
            case "del": case "delete": key = VirtualKey.Delete; return true;
        }
        if (name.Length == 1 && char.IsDigit(name[0]))
        {
            key = VirtualKey.Number0 + (name[0] - '0');
            return true;
        }
        return Enum.TryParse(name, true, out key) && key != VirtualKey.None;
    }

    private async void ExecuteShortcut(string id)
    {
        if (_backend is null) return;
        try
        {
            switch (id)
            {
                case "playPause": await _backend.SendAsync("toggle"); break;
                case "next": RequestRelativeTrackSwitch(+1); break;
                case "previous": RequestRelativeTrackSwitch(-1); break;
                case "seekForward":
                    await _backend.SendAsync("seek", ("position", Math.Clamp(_state.Position + 5000, 0, Math.Max(0, _state.Length))));
                    break;
                case "seekBack":
                    await _backend.SendAsync("seek", ("position", Math.Clamp(_state.Position - 5000, 0, Math.Max(0, _state.Length))));
                    break;
                case "volumeUp": await _backend.SetVolumeAsync(Math.Clamp(_state.Volume + 5, 0, 100)); break;
                case "volumeDown": await _backend.SetVolumeAsync(Math.Clamp(_state.Volume - 5, 0, 100)); break;
                case "mute":
                    if (_state.Volume > 0)
                    {
                        _lastVolume = _state.Volume;
                        await _backend.SendAsync("volume", ("value", 0));
                    }
                    else
                    {
                        await _backend.SendAsync("volume", ("value", Math.Max(1, _lastVolume)));
                    }
                    break;
                case "shuffle": await _backend.SendAsync("shuffle", ("value", !_state.Shuffle)); break;
                case "loop":
                    var nextLoop = _state.Loop switch { "OFF" => "ALL", "ALL" => "ONE", _ => "OFF" };
                    await _backend.SendAsync("loop", ("value", nextLoop));
                    break;
                case "search": NavigateMainRoute("search"); break;
                case "settings": NavigateMainRoute("settings"); break;
                case "desktopLyrics":
                    var show = !(_playbackSettings?.Overlay ?? false);
                    await PatchPlaybackAsync("overlay", show);
                    await SyncDesktopLyricsAsync(show);
                    break;
                case "lockLyrics":
                    var locked = !(_playbackSettings?.OverlayLocked ?? false);
                    await PatchPlaybackAsync("overlayLocked", locked);
                    break;
                case "toggleWindow":
                    if (AppWindow.IsVisible && (_hwnd == IntPtr.Zero || !IsIconic(_hwnd)))
                    {
                        AppWindow.Hide();
                        UpdateUiActive();
                    }
                    else
                    {
                        RestoreAndActivateWindow();
                    }
                    break;
                case "help": await ShowShortcutHelpAsync(); break;
                default:
                    if (id.StartsWith("page", StringComparison.Ordinal) &&
                        int.TryParse(id.AsSpan(4), out var page) &&
                        page >= 1)
                    {
                        var visibleRoutes = ShortcutPageRoutes.Where(r => !IsNavHidden(r)).ToList();
                        if (page <= visibleRoutes.Count)
                        {
                            NavigateMainRoute(visibleRoutes[page - 1]);
                        }
                    }
                    break;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.ExecuteShortcut", $"Shortcut '{id}' failed", ex);
        }
    }

    private async Task ShowShortcutHelpAsync()
    {
        var settings = _playbackSettings ?? await _backend.RequestPlaybackSettingsAsync();
        var text = string.Join(Environment.NewLine, ShortcutLabels.Select(pair =>
        {
            var combo = ResolveEffectiveShortcut(settings, pair.Key);
            var scope = _globalHotkeyRegistered.Contains(pair.Key)
                ? " [全局热键]"
                : _globalHotkeyConflicts.ContainsKey(pair.Key)
                    ? " [全局冲突，仅应用内]"
                    : " [仅应用内]";
            return $"{pair.Value}: {combo}{scope}";
        }));
        var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
        {
            Title = T("快捷键", "Shortcuts"),
            Content = new ScrollViewer
            {
                MaxHeight = 420,
                Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 13 },
            },
            CloseButtonText = T("关闭", "Close"),
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.RequestedTheme,
        });
        await ThemedDialogs.ShowSafeAsync(dialog, Root.XamlRoot, applyTheme: false, context: "MainWindow.ShortcutHelp");
    }

    private void BackAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        GoBack();
    }

    private void ForwardAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        GoForward();
    }
}
