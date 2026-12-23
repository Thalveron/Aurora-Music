using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using Windows.UI;
using Aurora.WinUI;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Library;
using AuroraWinUI.Features.Settings;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.NowPlaying;

/// <summary>
/// Immersive Now Playing view inspired by QQ Music full-window playback:
/// dynamic album-art color extraction ambient gradient, large diffused-shadow cover on the left,
/// scrollbar-free edge-faded white/gray lyrics on the right, transparent integrated bottom bar
/// in full-window mode, and a right-side translucent queue drawer.
/// </summary>
public sealed partial class NowPlayingView : UserControl
{
    private static readonly Color HoverLyricColor = Color.FromArgb(228, 255, 255, 255);
    private const double PaletteTransitionDurationMs = 500.0;

    private BackendClient? _backend;
    private LyricsSessionStore? _lyricsStore;
    private BackendState? _state;
    private int _paletteRequest;
    public bool Expanded { get; private set; }
    public event Action<bool>? ExpansionRequested;
    public event Action? BackRequested;
    public event Action<bool>? ChromeVisibilityChanged;
    public event Action<Color>? AmbientTopColorChanged;
    public event Action? DesktopLyricsToggleRequested;

    private readonly DispatcherTimer _idleHideTimer = new() { Interval = TimeSpan.FromMilliseconds(5000) };
    private bool _chromeHidden;
    private int _chromeFadeGen;
    private bool _flyoutOpen;
    private Point _lastPointerPos = new(-9999, -9999);

    private string _coverKey = "";
    private string _lastAppliedCoverPath = "";
    private bool _matchingCover;
    private int _coverHintGen;
    private string _queueSignature = "";
    private string _lyricsKey = "";
    private IReadOnlyList<CueDto> _cues = Array.Empty<CueDto>();
    private readonly List<TextBlock> _lyricBlocks = new();
    private int _activeLyric = -1;
    private PlaybackSettingsDto? _settings;
    private LuminousPalette _palette = LuminousPalette.Default;
    private LuminousPalette _paletteFrom = LuminousPalette.Default;
    private LuminousPalette _paletteTarget = LuminousPalette.Default;
    private long _paletteTransitionStartTicks;
    private bool _paletteTransitionActive;
    private bool _wasLuminousStyle;

    private bool IsLuminousStyle =>
        !string.Equals(_settings?.PlayerLyricStyle, "DEFAULT", StringComparison.OrdinalIgnoreCase);

    public bool IsLightSurfaceActive => _palette.IsLightSurface;

    private LinearGradientBrush? _activeSweepBrush;
    private long _positionAnchorMs;
    private long _positionAnchorTicks;
    private bool _renderHooked;
    private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new();
    private readonly Dictionary<TextBlock, Storyboard> _blockStoryboards = new();
    private int _activeWordIndex = -1;
    private double _activeLineBaseOpacity = 1.0;
    private int _queuedLineIndex = int.MinValue;

    private bool _cachedSystemAnimationsEnabled = true;

    private bool SafeSystemAnimationsEnabled() => _cachedSystemAnimationsEnabled;

    private void RefreshSystemAnimationsEnabled()
    {
        try { _cachedSystemAnimationsEnabled = _uiSettings.AnimationsEnabled; }
        catch (Exception ex)
        {
            AppLogger.Warn("NowPlayingView.SafeSystemAnimationsEnabled", $"Query AnimationsEnabled failed: {ex.Message}");
            _cachedSystemAnimationsEnabled = true;
        }
    }

    private Color ResolveHoverLyricColor() => _palette.IsLightSurface
        ? Color.FromArgb(236, _palette.ChromePrimary.R, _palette.ChromePrimary.G, _palette.ChromePrimary.B)
        : HoverLyricColor;

    private static Color ResolveContrastIconColor(Color bg)
    {
        var lum = (0.299 * bg.R + 0.587 * bg.G + 0.114 * bg.B) / 255.0;
        return lum > 0.62 ? Color.FromArgb(255, 18, 22, 30) : Color.FromArgb(255, 255, 255, 255);
    }

    private bool IsWaveAnimationEffective =>
        (_settings?.LyricWaveAnimation ?? true) && SafeSystemAnimationsEnabled();

    private bool _seeking;
    private bool _draggingVolume;
    private bool _updatingPosition;
    private bool _updatingVolume;
    private long _seekGuardUntilTicks;
    private long _volumeGuardUntilTicks;
    private long _lastVolumeSentTicks;
    private int _pendingStageVolume = -1;
    private int _lastAudibleVolume = 80;

    private readonly DitheredBackdropRenderer _backdropRenderer = new();
    private System.Threading.CancellationTokenSource? _coverCts;
    private long _lastRenderErrorTicks;
    private long _lastPaletteFrameTicks;
    private bool _queueDirty;
    private readonly SolidColorBrush _titleBrush = new(Color.FromArgb(255, 255, 255, 255));
    private readonly SolidColorBrush _metaBrush = new(Color.FromArgb(184, 255, 255, 255));
    public event Action? PreviousRequested;
    public event Action? NextRequested;
    private Color _bgTop = LuminousPalette.Default.BgTop;
    private Color _bgMid = LuminousPalette.Default.BgMid;
    private Color _bgBottom = LuminousPalette.Default.BgBottom;
    private Color _bgOrbA = LuminousPalette.Default.OrbPrimary;
    private Color _bgOrbB = LuminousPalette.Default.OrbSecondary;
    private bool _bgDarkScrim = true;
    private long _lastAnimBackdropTicks;

    public NowPlayingView()
    {
        InitializeComponent();
        ApplyPaletteImmediate(LuminousPalette.Default);
        _idleHideTimer.Tick += (_, _) =>
        {
            _idleHideTimer.Stop();
            if (CanAutoHideChrome()) SetImmersiveChromeVisible(false);
        };
        Stage.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(Stage_PointerMoved), handledEventsToo: true);
        Stage.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(Stage_PointerPressed), handledEventsToo: true);

        // WinUI 3 Slider swallows PointerPressed/PointerReleased internally; handledEventsToo=true is required
        // so dragging never fights 50ms playback state updates.
        StagePositionSlider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(StagePositionSlider_PointerPressed), handledEventsToo: true);
        StagePositionSlider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(StagePositionSlider_PointerReleased), handledEventsToo: true);
        StagePositionSlider.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(StagePositionSlider_PointerCaptureLost), handledEventsToo: true);

        StageVolumeSlider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(StageVolumeSlider_PointerPressed), handledEventsToo: true);
        StageVolumeSlider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(StageVolumeSlider_PointerReleased), handledEventsToo: true);
        StageVolumeSlider.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(StageVolumeSlider_PointerCaptureLost), handledEventsToo: true);
        LuminousLyrics.SeekRequested += async at =>
        {
            await ThemedDialogs.RunSafeAsync(async () =>
            {
                if (at >= 0 && _backend is not null) await _backend.SendAsync("seek", ("position", at));
            }, "NowPlayingView.LyricSeek");
        };
        LuminousLyrics.AnimationRequested += UpdateRenderHook;
        Loaded += (_, _) => UpdateRenderHook();
        Unloaded += (_, _) =>
        {
            UnhookRender();
            CancelAllBlockWaveAnimations();
            LuminousLyrics.PauseAnimations();
            _idleHideTimer.Stop();
        };
    }

    public void CleanupForExit()
    {
        UnhookRender();
        CancelAllBlockWaveAnimations();
        _idleHideTimer.Stop();
        if (_lyricsStore is not null)
        {
            _lyricsStore.CuesChanged -= OnStoreCuesChanged;
            _lyricsStore.LineChanged -= OnStoreLineChanged;
        }
        LuminousLyrics.CleanupForExit();
    }

    public void Configure(BackendClient backend, LyricsSessionStore lyricsStore)
    {
        _backend = backend;
        _lyricsStore = lyricsStore;
        _lyricsStore.CuesChanged += OnStoreCuesChanged;
        _lyricsStore.LineChanged += OnStoreLineChanged;
        RefreshLocalization();
        SyncFromLyricsStore();
    }

    private void OnStoreCuesChanged()
    {
        DispatcherQueue.TryEnqueue(SyncFromLyricsStore);
    }

    private void OnStoreLineChanged()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_lyricsStore is null) return;
            ApplyActiveLineIndex(_lyricsStore.CurrentLineIndex, force: false);
        });
    }

    private static string T(string zh, string en)
    {
        var translated = LocalizationService.Get(en);
        if (!string.Equals(translated, en, StringComparison.Ordinal)) return translated;
        return LocalizationService.IsChinese ? zh : en;
    }

    public void RefreshLocalization()
    {
        QueueDrawerTitle.Text = LocalizationService.Get("Queue");
        SetExpanded(Expanded);
        UpdateMatchLabel();
        ToolTipService.SetToolTip(CollapseBackButton, T("收起并返回 (Esc)", "Collapse and return (Esc)"));
        UpdateDesktopLyricsVisual();
        ToolTipService.SetToolTip(OnlineButton, T("在线匹配歌词", "Match online lyrics"));
        ToolTipService.SetToolTip(StageLyricsQuickButton, T("在线匹配歌词", "Match online lyrics"));
        var shareTip = LocalizationService.Get("Share");
        ThemedDialogs.SetToolTip(TopShareButton, shareTip);
        AutomationProperties.SetName(TopShareButton, shareTip);
        ThemedDialogs.SetToolTip(StageShareButton, shareTip);
        AutomationProperties.SetName(StageShareButton, shareTip);
        ToolTipService.SetToolTip(ExpandButton, T("全窗口播放", "Full window"));
        ToolTipService.SetToolTip(StageFavoriteButton, T("收藏 / 取消收藏", "Favorite / Unfavorite"));
        ToolTipService.SetToolTip(StageMoreButton, T("更多操作", "More actions"));
        ToolTipService.SetToolTip(StagePrevButton, T("上一首", "Previous"));
        ToolTipService.SetToolTip(StagePlayButton, T("播放 / 暂停", "Play / Pause"));
        ToolTipService.SetToolTip(StageNextButton, T("下一首", "Next"));
        ToolTipService.SetToolTip(StageVolumeButton, T("音量", "Volume"));
        ToolTipService.SetToolTip(FlyoutMuteButton, _state?.Volume == 0 ? T("取消静音", "Unmute") : T("静音", "Mute"));
        ToolTipService.SetToolTip(StageQueueButton, T("播放队列", "Play queue"));
        ToolTipService.SetToolTip(QueueDrawerCloseButton, T("关闭队列", "Close queue"));
        if (_state?.Track is null) TitleText.Text = T("未在播放", "Not playing");
        UpdateLoopVisual(_state?.Loop ?? "ALL", _state?.Shuffle == true);
    }

    public void SetExpanded(bool value)
    {
        Expanded = value;
        Stage.Margin = new Thickness(0);
        Stage.CornerRadius = new CornerRadius(0);
        AmbientBackdrop.Margin = value ? new Thickness(-1) : new Thickness(0, -1, -1, 0);
        TopBar.Padding = value ? new Thickness(24, 42, 24, 0) : new Thickness(22, 14, 22, 0);
        CollapseBackButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        DesktopLyricsButton.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
        OnlineButton.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
        TopShareButton.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
        TopMoreButton.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
        ExpandButton.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
        FullBottomBar.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        QueueDrawerPanel.Padding = value ? new Thickness(18, 46, 14, 18) : new Thickness(18, 18, 14, 18);
        if (!value)
        {
            CloseQueueDrawer();
            _idleHideTimer.Stop();
            SetImmersiveChromeVisible(true);
        }
        else
        {
            SetImmersiveChromeVisible(true);
            RestartIdleTimer();
        }

        ExpandIcon.Glyph = "\uE740";
        AutomationProperties.SetName(ExpandButton, T("全窗口播放", "Full window"));
        ApplyLyricAppearance();
        if (IsLuminousStyle) LuminousLyrics.RefreshView();
        UpdateCoverDimensions(Stage.ActualWidth, Stage.ActualHeight);
        DispatcherQueue.TryEnqueue(UpdateLyricEdgeFade);
    }

    private bool CanAutoHideChrome() =>
        Expanded && !_seeking && !_draggingVolume && !_flyoutOpen && QueueDrawerOverlay.Visibility != Visibility.Visible;

    private void RestartIdleTimer()
    {
        _idleHideTimer.Stop();
        if (CanAutoHideChrome()) _idleHideTimer.Start();
    }

    private void WakeImmersiveChrome()
    {
        if (!Expanded) return;
        if (_chromeHidden) SetImmersiveChromeVisible(true);
        RestartIdleTimer();
    }

    private void SetImmersiveChromeVisible(bool visible)
    {
        _chromeHidden = !visible;
        var gen = ++_chromeFadeGen;
        if (visible)
        {
            TopBar.Visibility = Visibility.Visible;
            if (Expanded) FullBottomBar.Visibility = Visibility.Visible;
            TopBar.IsHitTestVisible = true;
            FullBottomBar.IsHitTestVisible = true;
            TopBar.Opacity = 1.0;
            FullBottomBar.Opacity = 1.0;
        }
        else
        {
            TopBar.IsHitTestVisible = false;
            FullBottomBar.IsHitTestVisible = false;
            CloseOpenToolTips();
            TopBar.Opacity = 0.0;
            FullBottomBar.Opacity = 0.0;
            _ = CollapseChromeAfterFadeAsync(gen);
        }
        ChromeVisibilityChanged?.Invoke(visible);
    }

    private async Task CollapseChromeAfterFadeAsync(int gen)
    {
        await Task.Delay(340);
        if (gen != _chromeFadeGen || !_chromeHidden || !Expanded) return;
        CloseOpenToolTips();
        TopBar.Visibility = Visibility.Collapsed;
        FullBottomBar.Visibility = Visibility.Collapsed;
    }

    private void CloseOpenToolTips()
    {
        try
        {
            if (XamlRoot is null) return;
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot))
            {
                if (popup.Child is ToolTip tip)
                {
                    tip.IsOpen = false;
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("NowPlayingView.DismissOpenToolTips", $"Dismiss failed: {ex.Message}");
        }
    }

    public void NotifyPointerActivity(Point? position = null)
    {
        if (!Expanded) return;
        if (position is { } pt)
        {
            if (Math.Abs(pt.X - _lastPointerPos.X) < 3.0 && Math.Abs(pt.Y - _lastPointerPos.Y) < 3.0) return;
            _lastPointerPos = pt;
        }
        WakeImmersiveChrome();
    }

    private void Stage_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!Expanded) return;
        var pt = e.GetCurrentPoint(Stage).Position;
        NotifyPointerActivity(pt);
    }

    private void Stage_PointerPressed(object sender, PointerRoutedEventArgs e) => WakeImmersiveChrome();

    private void Stage_PointerEntered(object sender, PointerRoutedEventArgs e) => WakeImmersiveChrome();

    private void Stage_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!CanAutoHideChrome()) return;
        RestartIdleTimer();
    }

    private void VolumeFlyout_Opened(object sender, object e)
    {
        _flyoutOpen = true;
        _idleHideTimer.Stop();
        if (_chromeHidden) SetImmersiveChromeVisible(true);
        if (sender is Flyout flyout)
        {
            ThemedDialogs.ApplyFlyoutTheme(flyout);
        }
        var fg = ThemedDialogs.PrimaryTextBrush(ThemedDialogs.IsAppDark);
        StageVolumeText.Foreground = fg;
        FlyoutVolumeIcon.Foreground = fg;
        ThemedDialogs.SyncOpenPopups(XamlRoot);
    }

    private void VolumeFlyout_Closed(object sender, object e)
    {
        _flyoutOpen = false;
        RestartIdleTimer();
    }

    public bool TryCloseDrawer()
    {
        if (QueueDrawerOverlay.Visibility != Visibility.Visible) return false;
        CloseQueueDrawer();
        return true;
    }

    private void CloseQueueDrawer()
    {
        QueueDrawerOverlay.Visibility = Visibility.Collapsed;
        foreach (var child in QueueList.Children)
        {
            if (child is SongRow row) row.SetPlayingState(false, false);
        }
        QueueList.Children.Clear();
        _queueDirty = true;
    }

    private void Expand_Click(object sender, RoutedEventArgs e) => ExpansionRequested?.Invoke(!Expanded);

    private void CollapseBack_Click(object sender, RoutedEventArgs e)
    {
        if (TryCloseDrawer()) return;
        BackRequested?.Invoke();
    }

    private void Stage_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        UpdateCoverDimensions(args.NewSize.Width, args.NewSize.Height);
        UpdateLyricEdgeFade();
    }

    private void FullBottomBar_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        var w = args.NewSize.Width;
        if (w > 0)
        {
            StageProgressHost.Width = Math.Clamp(w * 0.36, 280, 480);
        }
    }

    private void UpdateCoverDimensions(double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        var verticalReserve = Expanded ? 220.0 : 140.0;
        var maxSide = Expanded ? 380.0 : 330.0;
        var side = Math.Clamp(Math.Min((width - 140) * 0.32, height - verticalReserve), 210, maxSide);
        Cover.Width = Cover.Height = side;
        CoverShadowOuter.Width = side * 0.90;
        CoverShadowOuter.Height = side * 0.90;
        CoverShadowInner.Width = side * 0.95;
        CoverShadowInner.Height = side * 0.95;
        CoverAmbientHalo.Width = side * 1.28;
        CoverAmbientHalo.Height = side * 1.28;

        var horizontalPad = width < 1050 ? 28.0 : 48.0;
        var colGap = width < 1050 ? 40.0 : Expanded ? 84.0 : 56.0;
        Body.Padding = new Thickness(horizontalPad, 8, horizontalPad, 8);
        Body.ColumnSpacing = colGap;

        var maxLyricsWidth = Expanded ? 520.0 : 460.0;
        var availLyricsWidth = width - side - colGap - horizontalPad * 2;
        LyricsColumn.Width = Math.Clamp(availLyricsWidth, 260, maxLyricsWidth);
        LyricsColumn.Height = Math.Clamp(height - (Expanded ? 190.0 : 110.0), 280, Expanded ? 600 : 540);
        TitleText.FontSize = side < 260 ? 24 : Expanded ? 32 : 27;
    }

    private void LyricsSizeChanged(object sender, SizeChangedEventArgs args)
    {
        HighlightLyric(_state?.Position ?? 0, force: true);
        UpdateLyricEdgeFade();
    }

    private void LyricsScroll_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        UpdateLyricEdgeFade();
    }

    private void UpdateMatchLabel()
    {
        var preferred = _lyricsStore?.UseOnline == true;
        var saving = _lyricsStore?.IsSavingToggle == true;
        var canMatch = !saving && _state?.CanMatchLyrics == true;
        var tip = LocalizationService.Get("Match online lyrics");
        var accent = _palette.AccentColor;
        var inactiveIcon = _palette.ChromePrimary;
        var inactiveBg = _palette.ChromePillBg;
        var pillBorder = _palette.IsLightSurface
            ? Color.FromArgb(0x28, _palette.ChromePrimary.R, _palette.ChromePrimary.G, _palette.ChromePrimary.B)
            : Color.FromArgb(0x22, 255, 255, 255);

        var activeBorder = Color.FromArgb(0x66, accent.R, accent.G, accent.B);
        var activeBg = Color.FromArgb(0x30, accent.R, accent.G, accent.B);

        OnlineButton.Background = new SolidColorBrush(preferred ? activeBg : inactiveBg);
        OnlineButton.BorderBrush = new SolidColorBrush(preferred ? activeBorder : pillBorder);
        OnlineButton.IsEnabled = canMatch;
        OnlineIcon.Foreground = new SolidColorBrush(preferred ? accent : inactiveIcon);
        ToolTipService.SetToolTip(OnlineButton, tip);
        AutomationProperties.SetName(OnlineButton, tip);

        StageLyricsQuickButton.IsEnabled = canMatch;
        StageLyricsQuickIcon.Foreground = new SolidColorBrush(preferred ? accent : inactiveIcon);
        ToolTipService.SetToolTip(StageLyricsQuickButton, tip);
        AutomationProperties.SetName(StageLyricsQuickButton, tip);
    }

    private async void Online_Click(object sender, RoutedEventArgs e)
    {
        if (_lyricsStore is null || _state?.CanMatchLyrics != true) return;
        await _lyricsStore.ToggleOnlineAsync();
    }

    private async void Share_Click(object sender, RoutedEventArgs e)
    {
        var track = _state?.Track;
        if (_backend is null || track is null || string.IsNullOrWhiteSpace(track.Key) || XamlRoot is null) return;
        if (!string.Equals(track.SourceKind, "SERVER", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(track.Source))
        {
            return;
        }
        try
        {
            var accounts = _state?.Accounts is { Count: > 0 } stateAccounts
                ? stateAccounts
                : (App.Main?.CurrentAccounts ?? Array.Empty<AccountInfo>());
            await ShareSongDialog.ShowAsync(
                _backend,
                track.Key,
                track.Title,
                track.Artist,
                track.Source,
                accounts,
                XamlRoot);
        }
        catch (Exception ex)
        {
            AppLogger.Error("NowPlayingView.Share_Click", "Share song failed", ex);
        }
    }

    private void StageFormatBadge_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        var track = _state?.Track;
        if (_backend is null || track is null) return;
        e.Handled = true;
        var flyout = TrackFormatters.BuildQualitySwitcherFlyout(track, key =>
        {
            _ = SwitchStageVersionAsync(key);
        });
        flyout.ShowAt(StageFormatBadge);
    }

    private async Task SwitchStageVersionAsync(string key)
    {
        if (_backend is null) return;
        try
        {
            _lyricsStore?.PrepareVersionSwitch(key);
            await _backend.SwitchVersionAsync(key);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("NowPlayingView.SwitchVersion", $"Failed switching version to {key}: {ex.Message}");
        }
    }

    private void DesktopLyrics_Click(object sender, RoutedEventArgs e)
    {
        DesktopLyricsToggleRequested?.Invoke();
    }

    private void UpdateDesktopLyricsVisual()
    {
        var enabled = _settings?.Overlay == true;
        var accent = _palette.AccentColor;
        var inactiveIcon = _palette.IsLightSurface
            ? _palette.ChromePrimary
            : Color.FromArgb(204, 255, 255, 255);
        var inactiveBg = _palette.ChromePillBg;
        var inactiveBorder = _palette.IsLightSurface
            ? Color.FromArgb(0x28, _palette.ChromePrimary.R, _palette.ChromePrimary.G, _palette.ChromePrimary.B)
            : Color.FromArgb(0x22, 255, 255, 255);
        var activeBg = Color.FromArgb(0x2E, accent.R, accent.G, accent.B);
        var activeBorder = Color.FromArgb(0x66, accent.R, accent.G, accent.B);
        var badgeInactiveStroke = Color.FromArgb(0x8A, inactiveIcon.R, inactiveIcon.G, inactiveIcon.B);
        var badgeActiveFill = Color.FromArgb(0x28, accent.R, accent.G, accent.B);
        var tip = enabled
            ? T("关闭桌面歌词", "Hide desktop lyrics")
            : T("开启桌面歌词", "Show desktop lyrics");

        var (glyph, isCjk) = LocalizationService.DesktopLyricsBadgeGlyph();
        var badgeWeight = isCjk ? FontWeights.SemiBold : FontWeights.Bold;
        var badgeMargin = isCjk ? new Thickness(0, 0, 0, 0.5) : new Thickness(0);

        DesktopLyricsButton.Background = new SolidColorBrush(enabled ? activeBg : inactiveBg);
        DesktopLyricsButton.BorderBrush = new SolidColorBrush(enabled ? activeBorder : inactiveBorder);
        DesktopLyricsBadge.Background = new SolidColorBrush(enabled ? badgeActiveFill : Color.FromArgb(0, 0, 0, 0));
        DesktopLyricsBadge.BorderBrush = new SolidColorBrush(enabled ? accent : badgeInactiveStroke);
        DesktopLyricsGlyph.Text = glyph;
        DesktopLyricsGlyph.FontWeight = badgeWeight;
        DesktopLyricsGlyph.Margin = badgeMargin;
        DesktopLyricsGlyph.Foreground = new SolidColorBrush(enabled ? accent : inactiveIcon);
        ToolTipService.SetToolTip(DesktopLyricsButton, tip);
        AutomationProperties.SetName(DesktopLyricsButton, tip);

        StageDesktopLyricsBadge.Background = new SolidColorBrush(enabled ? badgeActiveFill : Color.FromArgb(0, 0, 0, 0));
        StageDesktopLyricsBadge.BorderBrush = new SolidColorBrush(enabled ? accent : badgeInactiveStroke);
        StageDesktopLyricsGlyph.Text = glyph;
        StageDesktopLyricsGlyph.FontWeight = badgeWeight;
        StageDesktopLyricsGlyph.Margin = badgeMargin;
        StageDesktopLyricsGlyph.Foreground = new SolidColorBrush(enabled ? accent : inactiveIcon);
        ToolTipService.SetToolTip(StageDesktopLyricsButton, tip);
        AutomationProperties.SetName(StageDesktopLyricsButton, tip);
    }

    private void ShowEmpty(string message)
    {
        EmptyText.Text = message;
        EmptyPanel.Visibility = Visibility.Visible;
    }

    public void ApplyPlaybackSettings(PlaybackSettingsDto settings)
    {
        var prevLuminous = IsLuminousStyle;
        _settings = settings;
        var nowLuminous = IsLuminousStyle;
        ApplyTitleAlignment();
        SyncLyricStyleMode(styleChanged: prevLuminous != nowLuminous);
        UpdateDesktopLyricsVisual();
        ApplyLyricAppearance();
        HighlightLyric(_state?.Position ?? 0, force: true);
        PublishSharedLyricColors();
        UpdateRenderHook();
    }

    private void SyncLyricStyleMode(bool styleChanged)
    {
        var luminous = IsLuminousStyle;
        LyricsScroll.Visibility = luminous ? Visibility.Collapsed : Visibility.Visible;
        LuminousLyrics.Visibility = luminous ? Visibility.Visible : Visibility.Collapsed;

        if (luminous)
        {
            LuminousLyrics.SetWaveAnimationEnabled(IsWaveAnimationEffective);
            LuminousLyrics.SetTypography(
                ResolveInactiveFontSize() + 2.0,
                Math.Max(18.0, (_settings?.PlayerLyricSpacing > 0 ? Math.Clamp(_settings.PlayerLyricSpacing, 12, 34) : 20.0) + 4.0),
                ResolveLyricAlignment(),
                _settings?.AutoScroll != false);
            if (styleChanged || !_wasLuminousStyle)
            {
                _wasLuminousStyle = true;
                ApplyPaletteImmediate(_palette);
                LuminousLyrics.SetCues(_cues, _activeLyric, GetInterpolatedPositionMs(), _state?.Length ?? 0);
            }
        }
        else if (styleChanged || _wasLuminousStyle)
        {
            _wasLuminousStyle = false;
            ApplyPaletteImmediate(_palette);
        }
    }

    private void ScheduleStageTheme(bool isLight)
    {
        var target = isLight ? ElementTheme.Light : ElementTheme.Dark;
        if (Stage.RequestedTheme == target) return;
        // Never mutate RequestedTheme synchronously inside CompositionTarget.Rendering;
        // doing so in WinUI 3 triggers a re-entrant XAML theme walk and 0xc000027b crash.
        DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                if (IsLoaded && Stage.RequestedTheme != target)
                {
                    Stage.RequestedTheme = target;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("NowPlayingView.ScheduleStageTheme", "Stage.RequestedTheme update failed", ex);
            }
        });
    }

    private void StartPaletteTransition(LuminousPalette target)
    {
        if (target == _paletteTarget && !_paletteTransitionActive) return;
        _paletteFrom = _palette;
        _paletteTarget = target;
        _paletteTransitionStartTicks = Stopwatch.GetTimestamp();
        _paletteTransitionActive = true;
        if (!IsLoaded)
        {
            _paletteTransitionActive = false;
            ApplyPaletteImmediate(target);
            return;
        }
        UpdateRenderHook();
    }

    private void ApplyPaletteImmediate(LuminousPalette palette, bool isTransitionFrame = false)
    {
        _palette = palette;

        _bgTop = palette.BgTop;
        _bgMid = palette.BgMid;
        _bgBottom = palette.BgBottom;
        _bgOrbA = palette.OrbPrimary;
        _bgOrbB = palette.OrbSecondary;
        _bgDarkScrim = !palette.IsLightSurface;
        RenderDitheredBackdrop(lowRes: isTransitionFrame);

        _titleBrush.Color = palette.SungColor;
        _metaBrush.Color = Color.FromArgb(210, palette.NormalLyricColor.R, palette.NormalLyricColor.G, palette.NormalLyricColor.B);
        if (!ReferenceEquals(TitleText.Foreground, _titleBrush)) TitleText.Foreground = _titleBrush;
        if (!ReferenceEquals(MetaText.Foreground, _metaBrush)) MetaText.Foreground = _metaBrush;
        if (IsLuminousStyle)
        {
            var effectiveLyricPalette = (_settings?.PlayerLyricFollowCover ?? true)
                ? palette
                : palette with
                {
                    SungColor = palette.IsLightSurface ? Color.FromArgb(255, 22, 26, 36) : Color.FromArgb(255, 255, 255, 255),
                    SweepEdgeColor = palette.IsLightSurface ? Color.FromArgb(255, 48, 56, 74) : Color.FromArgb(255, 255, 255, 255),
                    UnsungActiveColor = palette.IsLightSurface ? Color.FromArgb(175, 42, 48, 62) : Color.FromArgb(145, 224, 232, 246),
                    NormalLyricColor = palette.IsLightSurface ? Color.FromArgb(255, 52, 58, 72) : Color.FromArgb(255, 214, 224, 240),
                };
            LuminousLyrics.SetPalette(effectiveLyricPalette);
        }

        // During intermediate transition frames, ONLY update backdrop + title/meta + lyrics canvas.
        // Never allocate 25+ brushes, call ToolTipService.SetToolTip, or fire ColorsChanged/ApplyDwm at 60fps.
        if (isTransitionFrame) return;

        ScheduleStageTheme(palette.IsLightSurface);
        CoverHaloStop.Color = palette.IsLightSurface
            ? Color.FromArgb(0x36, palette.AccentColor.R, palette.AccentColor.G, palette.AccentColor.B)
            : Color.FromArgb(0x66, palette.BgBottom.R, palette.BgBottom.G, palette.BgBottom.B);

        var primaryBrush = new SolidColorBrush(palette.ChromePrimary);
        var secondaryBrush = new SolidColorBrush(palette.ChromeSecondary);
        var pillBgBrush = new SolidColorBrush(palette.ChromePillBg);
        var pillBorderBrush = new SolidColorBrush(palette.IsLightSurface
            ? Color.FromArgb(0x28, palette.ChromePrimary.R, palette.ChromePrimary.G, palette.ChromePrimary.B)
            : Color.FromArgb(0x22, 255, 255, 255));

        LyricsHint.Foreground = secondaryBrush;
        EmptyText.Foreground = secondaryBrush;

        // Top & bottom controls all follow extracted cover palette with guaranteed contrast
        CollapseBackButton.Background = pillBgBrush;
        CollapseBackIcon.Foreground = primaryBrush;
        TopMoreButton.Background = pillBgBrush;
        TopMoreButton.BorderBrush = pillBorderBrush;
        TopMoreIcon.Foreground = primaryBrush;
        TopShareButton.Background = pillBgBrush;
        TopShareButton.BorderBrush = pillBorderBrush;
        TopShareIcon.Foreground = primaryBrush;
        StageShareIcon.Foreground = primaryBrush;
        var shareTip = LocalizationService.Get("Share");
        ThemedDialogs.SetToolTip(TopShareButton, shareTip);
        AutomationProperties.SetName(TopShareButton, shareTip);
        ThemedDialogs.SetToolTip(StageShareButton, shareTip);
        AutomationProperties.SetName(StageShareButton, shareTip);
        var moreTip = LocalizationService.Get("More actions");
        ToolTipService.SetToolTip(TopMoreButton, moreTip);
        AutomationProperties.SetName(TopMoreButton, moreTip);
        ToolTipService.SetToolTip(StageMoreButton, moreTip);
        AutomationProperties.SetName(StageMoreButton, moreTip);
        ExpandButton.Background = pillBgBrush;
        ExpandButton.BorderBrush = pillBorderBrush;
        ExpandIcon.Foreground = primaryBrush;

        BottomTrackText.Foreground = primaryBrush;
        StageMoreIcon.Foreground = primaryBrush;
        StagePrevIcon.Foreground = primaryBrush;
        StageNextIcon.Foreground = primaryBrush;
        StageVolumeIcon.Foreground = primaryBrush;
        StagePositionText.Foreground = secondaryBrush;
        StageDurationText.Foreground = secondaryBrush;
        StagePositionSlider.Background = new SolidColorBrush(palette.IsLightSurface
            ? Color.FromArgb(0x2C, palette.ChromePrimary.R, palette.ChromePrimary.G, palette.ChromePrimary.B)
            : Color.FromArgb(0x2E, 255, 255, 255));
        StagePositionSlider.Foreground = new SolidColorBrush(
            palette.IsLightSurface || IsLuminousStyle ? palette.AccentColor : Color.FromArgb(240, 255, 255, 255));
        StagePlayButton.Background = new SolidColorBrush(palette.AccentColor);
        StagePlayIcon.Foreground = new SolidColorBrush(ResolveContrastIconColor(palette.AccentColor));
        _stagePillBgBrush = pillBgBrush;
        _stagePillBorderBrush = pillBorderBrush;
        _stagePrimaryBrush = primaryBrush;
        _stageIsLightSurface = palette.IsLightSurface;
        ApplyStageFormatBadgeStyle();
        StageQueueButton.Background = pillBgBrush;
        StageQueueIcon.Foreground = primaryBrush;
        QueueCount.Foreground = primaryBrush;

        PublishSharedLyricColors();
        SyncQueueDrawerTheme();
        UpdateMatchLabel();
        UpdateDesktopLyricsVisual();
        UpdateFavoriteVisual(_state?.Track?.IsFavorite == true);
        UpdateLoopVisual(_state?.Loop ?? "ALL", _state?.Shuffle == true);
        AmbientTopColorChanged?.Invoke(palette.BgTop);
        if (!IsLuminousStyle && _settings?.PlayerLyricFollowCover != false)
        {
            RefreshLyricColorsOnly();
        }
    }

    private TrackFormatters.QualityVisualStyle _stageBadgeStyle;
    private bool _stageIsLightSurface;
    private Brush? _stagePillBgBrush;
    private Brush? _stagePillBorderBrush;
    private Brush? _stagePrimaryBrush;

    private void ApplyStageFormatBadgeStyle()
    {
        if (_stageBadgeStyle == TrackFormatters.QualityVisualStyle.Premium)
        {
            var fg = new SolidColorBrush(_stageIsLightSurface
                ? Color.FromArgb(255, 168, 108, 0)
                : Color.FromArgb(255, 246, 200, 82));
            StageFormatText.Foreground = fg;
            StageFormatChevron.Foreground = fg;
            StageFormatBadge.Background = new SolidColorBrush(_stageIsLightSurface
                ? Color.FromArgb(30, 204, 138, 0)
                : Color.FromArgb(38, 246, 200, 82));
            StageFormatBadge.BorderBrush = new SolidColorBrush(_stageIsLightSurface
                ? Color.FromArgb(100, 184, 120, 0)
                : Color.FromArgb(110, 246, 200, 82));
        }
        else if (_stageBadgeStyle == TrackFormatters.QualityVisualStyle.Lossless)
        {
            var fg = new SolidColorBrush(_stageIsLightSurface
                ? Color.FromArgb(255, 11, 122, 148)
                : Color.FromArgb(255, 77, 212, 232));
            StageFormatText.Foreground = fg;
            StageFormatChevron.Foreground = fg;
            StageFormatBadge.Background = new SolidColorBrush(_stageIsLightSurface
                ? Color.FromArgb(28, 14, 148, 178)
                : Color.FromArgb(36, 56, 198, 224));
            StageFormatBadge.BorderBrush = new SolidColorBrush(_stageIsLightSurface
                ? Color.FromArgb(95, 14, 148, 178)
                : Color.FromArgb(108, 56, 198, 224));
        }
        else
        {
            var fg = _stagePrimaryBrush ?? new SolidColorBrush(Color.FromArgb(216, 255, 255, 255));
            StageFormatBadge.Background = _stagePillBgBrush ?? new SolidColorBrush(Color.FromArgb(22, 255, 255, 255));
            StageFormatBadge.BorderBrush = _stagePillBorderBrush ?? new SolidColorBrush(Color.FromArgb(46, 255, 255, 255));
            StageFormatText.Foreground = fg;
            StageFormatChevron.Foreground = fg;
        }
    }

    private static Color Rgb(int rgb, byte alpha = 255) => Color.FromArgb(alpha,
        (byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));

    private Color ResolveActiveLyricColor()
    {
        if (_settings?.PlayerLyricFollowCover != false) return _palette.SungColor;
        return _settings.PlayerLyricSung >= 0
            ? Rgb(_settings.PlayerLyricSung, 255)
            : LuminousPalette.Default.SungColor;
    }

    private Color ResolveInactiveLyricColor()
    {
        if (_settings?.PlayerLyricFollowCover != false) return _palette.UnsungActiveColor;
        return _settings.PlayerLyricUnsung >= 0
            ? Rgb(_settings.PlayerLyricUnsung, 165)
            : LuminousPalette.Default.UnsungActiveColor;
    }

    private TextAlignment ResolveLyricAlignment() => (_settings?.LyricAlign ?? "LEFT").ToUpperInvariant() switch
    {
        "CENTER" => TextAlignment.Center,
        "RIGHT" => TextAlignment.Right,
        _ => TextAlignment.Left,
    };

    private double ResolveInactiveFontSize()
    {
        var baseSize = _settings?.PlayerLyricFontSize > 0
            ? Math.Clamp(_settings.PlayerLyricFontSize, 12, 36)
            : 20.0;
        return Expanded ? Math.Max(20.0, baseSize + 1.5) : Math.Max(14.0, baseSize);
    }

    private void PublishSharedLyricColors()
    {
        if (_lyricsStore is null) return;
        if (_settings?.PlayerLyricFollowCover == false)
        {
            var sungRgb = _settings.PlayerLyricSung >= 0 ? _settings.PlayerLyricSung : 0xFFFFFF;
            var unsungRgb = _settings.PlayerLyricUnsung >= 0 ? _settings.PlayerLyricUnsung : 0xA8B6C8;
            _lyricsStore.UpdateColors(LyricColorState.FromRgb(sungRgb, unsungRgb));
            return;
        }
        _lyricsStore.UpdateColors(new LyricColorState(
            _palette.SungColor,
            _palette.UnsungActiveColor,
            _palette.SweepEdgeColor,
            _palette.DesktopSungColor,
            _palette.DesktopUnsungColor,
            _palette.DesktopGlowColor));
    }

    private void RefreshLyricColorsOnly()
    {
        if (_lyricBlocks.Count == 0) return;
        var sung = ResolveActiveLyricColor();
        var unsung = ResolveInactiveLyricColor();
        var inactiveBrush = new SolidColorBrush(unsung);
        for (var i = 0; i < _lyricBlocks.Count; i++)
        {
            if (i == _activeLyric)
            {
                if (_activeSweepBrush is not null)
                {
                    var prog = LyricSweepHelper.ComputeLineProgress(_cues, i, GetInterpolatedPositionMs(), _state?.Length ?? 0);
                    LyricSweepHelper.UpdateSweepBrush(_activeSweepBrush, sung, unsung, prog);
                }
                else
                {
                    _lyricBlocks[i].Foreground = new SolidColorBrush(sung);
                }
            }
            else
            {
                _lyricBlocks[i].Foreground = inactiveBrush;
            }
        }
    }

    private void ApplyLyricAppearance()
    {
        var waveEnabled = IsWaveAnimationEffective;
        if (IsLuminousStyle)
        {
            LuminousLyrics.SetWaveAnimationEnabled(waveEnabled);
            var lumFont = ResolveInactiveFontSize() + 2.0;
            var lumSpacing = Math.Max(18.0, (_settings?.PlayerLyricSpacing > 0 ? Math.Clamp(_settings.PlayerLyricSpacing, 12, 34) : 20.0) + 4.0);
            LuminousLyrics.SetTypography(lumFont, lumSpacing, ResolveLyricAlignment(), _settings?.AutoScroll != false);
            return;
        }
        if (_lyricBlocks.Count == 0) return;

        var baseFontSize = ResolveInactiveFontSize();
        var spacing = _settings?.PlayerLyricSpacing > 0
            ? Math.Clamp(_settings.PlayerLyricSpacing, 4, 32)
            : 20.0;
        if (Expanded) spacing = Math.Max(16.0, spacing);
        var align = ResolveLyricAlignment();

        LyricsList.Spacing = spacing;
        var sung = ResolveActiveLyricColor();
        var unsung = ResolveInactiveLyricColor();
        var inactiveBrush = new SolidColorBrush(unsung);

        var hAlign = align switch
        {
            TextAlignment.Center => HorizontalAlignment.Center,
            TextAlignment.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Left,
        };
        for (var i = 0; i < _lyricBlocks.Count; i++)
        {
            var isCurrent = i == _activeLyric;
            var block = _lyricBlocks[i];
            block.HorizontalAlignment = hAlign;
            block.TextAlignment = align;
            // Keep FontSize & FontWeight strictly constant across active/inactive lines so line
            // transitions never trigger XAML layout reflow; all zoom/wave runs on GPU Composition.
            block.FontSize = baseFontSize;
            block.FontWeight = FontWeights.SemiBold;
            if (isCurrent)
            {
                var prog = LyricSweepHelper.ComputeLineProgress(_cues, i, GetInterpolatedPositionMs(), _state?.Length ?? 0);
                _activeSweepBrush = LyricSweepHelper.CreateSweepBrush(sung, unsung, prog);
                block.Foreground = _activeSweepBrush;
                AnimateBlockScale(block, waveEnabled ? 1.08f : 1.0f, immediate: true);
                ResetBlockWaveTransform(block);
            }
            else
            {
                block.Foreground = inactiveBrush;
                AnimateBlockScale(block, 1.0f, immediate: true);
                ResetBlockWaveTransform(block);
            }
        }
        DispatcherQueue.TryEnqueue(UpdateLyricEdgeFade);
    }

    private double GetInterpolatedPositionMs()
    {
        if (_state is null) return 0;
        if (!_state.Playing || _positionAnchorTicks == 0) return _state.Position;
        var elapsedMs = (Stopwatch.GetTimestamp() - _positionAnchorTicks) * 1000.0 / Stopwatch.Frequency;
        var estimated = _positionAnchorMs + Math.Clamp(elapsedMs, 0.0, 2000.0);
        return _state.Length > 0 ? Math.Min(_state.Length, estimated) : estimated;
    }

    private string _backgroundMode = "BLUR";

    private void RenderDitheredBackdrop(
        bool lowRes = false,
        float orbAX = 0.18f,
        float orbAY = 0.18f,
        float orbBX = 0.82f,
        float orbBY = 0.84f)
    {
        var showOrbs = !string.Equals(_backgroundMode, "PLAIN", StringComparison.Ordinal);
        var w = lowRes ? 480 : 768;
        var h = lowRes ? 270 : 432;
        var bmp = _backdropRenderer.Render(
            _bgTop, _bgMid, _bgBottom,
            _bgOrbA, _bgOrbB,
            showOrbs, _bgDarkScrim,
            orbAX, orbAY, orbBX, orbBY,
            w, h);
        if (!ReferenceEquals(DitheredBackdropImage.Source, bmp))
        {
            DitheredBackdropImage.Source = bmp;
        }
    }

    private void ApplyTitleAlignment()
    {
        // Always lock title, artist/album, and hint strictly to the same left edge as the lyrics column
        // so the song title never drifts off-axis from the lyrics below.
        TitleText.HorizontalAlignment = HorizontalAlignment.Left;
        TitleText.TextAlignment = TextAlignment.Left;
        MetaText.HorizontalAlignment = HorizontalAlignment.Left;
        MetaText.TextAlignment = TextAlignment.Left;
        LyricsHint.HorizontalAlignment = HorizontalAlignment.Left;
        LyricsHint.TextAlignment = TextAlignment.Left;
    }

    private void ApplyBackgroundMode(string? mode)
    {
        var normalized = string.IsNullOrWhiteSpace(mode) ? "BLUR" : mode.Trim().ToUpperInvariant();
        if (normalized != "PLAIN" && normalized != "BLUR" && normalized != "ANIMATED") normalized = "BLUR";
        var changed = !string.Equals(_backgroundMode, normalized, StringComparison.Ordinal);
        _backgroundMode = normalized;

        if (changed)
        {
            RenderDitheredBackdrop(lowRes: false);
            UpdateRenderHook();
        }
    }

    private bool _uiActive = true;

    public void SetUiActive(bool active)
    {
        if (_uiActive == active) return;
        _uiActive = active;
        if (!active)
        {
            CancelAllBlockWaveAnimations();
            LuminousLyrics.PauseAnimations();
        }
        UpdateRenderHook();
    }

    private void UpdateRenderHook()
    {
        var playing = _state?.Playing == true;
        var need = IsLoaded && _uiActive && (
            _paletteTransitionActive
            || (playing && string.Equals(_backgroundMode, "ANIMATED", StringComparison.Ordinal))
            || (playing && _cues.Count > 0)
            || (IsLuminousStyle && LuminousLyrics.NeedsAnimation));
        if (need && !_renderHooked)
        {
            RefreshSystemAnimationsEnabled();
            _renderHooked = true;
            CompositionTarget.Rendering += OnCompositionRendering;
        }
        else if (!need && _renderHooked)
        {
            UnhookRender();
        }
    }

    private void UnhookRender()
    {
        if (!_renderHooked) return;
        _renderHooked = false;
        CompositionTarget.Rendering -= OnCompositionRendering;
    }

    private void OnCompositionRendering(object? sender, object e)
    {
        try
        {
            OnCompositionRenderingCore();
        }
        catch (Exception ex)
        {
            var now = Stopwatch.GetTimestamp();
            if ((now - _lastRenderErrorTicks) > Stopwatch.Frequency * 2)
            {
                _lastRenderErrorTicks = now;
                AppLogger.Error("NowPlayingView.OnCompositionRendering", "Render frame exception", ex);
            }
        }
    }

    private void OnCompositionRenderingCore()
    {
        var nowTicks = Stopwatch.GetTimestamp();
        if (string.Equals(_backgroundMode, "ANIMATED", StringComparison.Ordinal) &&
            !_paletteTransitionActive)
        {
            var animElapsedMs = (nowTicks - _lastAnimBackdropTicks) * 1000.0 / Stopwatch.Frequency;
            if (animElapsedMs >= 50.0)
            {
                _lastAnimBackdropTicks = nowTicks;
                var sec = (double)nowTicks / Stopwatch.Frequency;
                var ax = 0.18f + (float)(Math.Sin(sec * 0.36) * 0.06);
                var ay = 0.18f + (float)(Math.Cos(sec * 0.27) * 0.05);
                var bx = 0.82f + (float)(Math.Cos(sec * 0.31) * 0.06);
                var by = 0.84f + (float)(Math.Sin(sec * 0.24) * 0.05);
                RenderDitheredBackdrop(lowRes: true, ax, ay, bx, by);
            }
        }

        var palFrameElapsedMs = (nowTicks - _lastPaletteFrameTicks) * 1000.0 / Stopwatch.Frequency;
        if (_paletteTransitionActive)
        {
            var elapsedMs = (nowTicks - _paletteTransitionStartTicks) * 1000.0 / Stopwatch.Frequency;
            var rawT = Math.Clamp(elapsedMs / PaletteTransitionDurationMs, 0.0, 1.0);
            var eased = 1.0 - Math.Pow(1.0 - rawT, 3.0);
            if (rawT >= 1.0)
            {
                _paletteTransitionActive = false;
                _lastPaletteFrameTicks = nowTicks;
                ApplyPaletteImmediate(_paletteTarget, isTransitionFrame: false);
            }
            else if (palFrameElapsedMs >= 40.0)
            {
                _lastPaletteFrameTicks = nowTicks;
                ApplyPaletteImmediate(LuminousPalette.Lerp(_paletteFrom, _paletteTarget, eased), isTransitionFrame: true);
            }
        }

        if (_state?.Playing == true && _cues.Count > 0)
        {
            var pos = GetInterpolatedPositionMs();
            if (_lyricsStore is not null)
            {
                _lyricsStore.SyncPosition((long)pos);
                var targetIdx = _lyricsStore.CurrentLineIndex;
                if (targetIdx != _activeLyric && targetIdx != _queuedLineIndex)
                {
                    _queuedLineIndex = targetIdx;
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        _queuedLineIndex = int.MinValue;
                        if (IsLoaded) ApplyActiveLineIndex(targetIdx, force: false);
                    });
                }
            }
            if (!IsLuminousStyle && _activeLyric >= 0 && _activeLyric < _lyricBlocks.Count && _activeSweepBrush is not null)
            {
                var prog = LyricSweepHelper.ComputeLineProgress(_cues, _activeLyric, pos, _state.Length);
                LyricSweepHelper.UpdateSweepBrush(_activeSweepBrush, ResolveActiveLyricColor(), ResolveInactiveLyricColor(), prog);
                StepDefaultActiveLineBreathOrWordLift(_activeLyric, pos, nowTicks);
            }
        }

        if (IsLuminousStyle)
        {
            LuminousLyrics.StepFrame(GetInterpolatedPositionMs(), _state?.Length ?? 0, _state?.Playing == true);
        }

        UpdateRenderHook();
    }

    private void StepDefaultActiveLineBreathOrWordLift(int activeIndex, double posMs, long nowTicks)
    {
        if (!IsWaveAnimationEffective || activeIndex < 0 || activeIndex >= _lyricBlocks.Count || activeIndex >= _cues.Count)
        {
            return;
        }
        var block = _lyricBlocks[activeIndex];
        var cue = _cues[activeIndex];
        if (cue.Words.Count > 0)
        {
            var wordIdx = -1;
            for (var w = 0; w < cue.Words.Count; w++)
            {
                if (cue.Words[w].At <= posMs) wordIdx = w;
                else break;
            }
            if (wordIdx != _activeWordIndex && wordIdx >= 0)
            {
                _activeWordIndex = wordIdx;
                TriggerWordMicroLift(block);
            }
        }
        else
        {
            // Standard line-by-line LRC: subtle breathing shimmer while playing
            var sec = (double)nowTicks / Stopwatch.Frequency;
            var breath = 0.935 + 0.065 * (0.5 + 0.5 * Math.Sin(sec * 2.8));
            block.Opacity = Math.Clamp(_activeLineBaseOpacity * breath, 0.0, 1.0);
        }
    }

    private CompositeTransform EnsureBlockTransform(TextBlock block)
    {
        var anchorX = ResolveLyricAlignment() switch
        {
            TextAlignment.Center => 0.5,
            TextAlignment.Right => 1.0,
            _ => 0.0,
        };
        block.RenderTransformOrigin = new Point(anchorX, 0.5);
        if (block.RenderTransform is CompositeTransform ct) return ct;
        var created = new CompositeTransform();
        block.RenderTransform = created;
        return created;
    }

    private void StopBlockStoryboard(TextBlock block)
    {
        if (_blockStoryboards.TryGetValue(block, out var existing))
        {
            try { existing.Stop(); }
            catch (Exception ex) { AppLogger.Warn("NowPlayingView.StopBlockStoryboard", ex.Message); }
            _blockStoryboards.Remove(block);
        }
    }

    private void RunBlockStoryboard(TextBlock block, Storyboard sb)
    {
        StopBlockStoryboard(block);
        _blockStoryboards[block] = sb;
        sb.Completed += (_, _) =>
        {
            if (_blockStoryboards.TryGetValue(block, out var cur) && ReferenceEquals(cur, sb))
            {
                _blockStoryboards.Remove(block);
            }
        };
        sb.Begin();
    }

    private void TriggerWordMicroLift(TextBlock block)
    {
        try
        {
            var ct = EnsureBlockTransform(block);
            var sb = new Storyboard();
            var lift = new DoubleAnimationUsingKeyFrames();
            lift.KeyFrames.Add(new EasingDoubleKeyFrame
            {
                KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(85)),
                Value = -2.6,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
            lift.KeyFrames.Add(new EasingDoubleKeyFrame
            {
                KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(220)),
                Value = 0.0,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
            });
            Storyboard.SetTarget(lift, ct);
            Storyboard.SetTargetProperty(lift, "TranslateY");
            sb.Children.Add(lift);
            RunBlockStoryboard(block, sb);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("NowPlayingView.TriggerWordMicroLift", $"Word lift failed: {ex.Message}");
        }
    }

    private void AnimateBlockScale(TextBlock block, float targetScale, bool immediate = false, bool elasticActivate = false)
    {
        try
        {
            var ct = EnsureBlockTransform(block);
            if (immediate || !IsWaveAnimationEffective)
            {
                StopBlockStoryboard(block);
                ct.ScaleX = targetScale;
                ct.ScaleY = targetScale;
                return;
            }
            var sb = new Storyboard();
            var sx = new DoubleAnimationUsingKeyFrames();
            var sy = new DoubleAnimationUsingKeyFrames();
            if (elasticActivate && targetScale > 1.01f)
            {
                var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
                var easeInOut = new CubicEase { EasingMode = EasingMode.EaseInOut };
                void AddScaleFrames(DoubleAnimationUsingKeyFrames anim)
                {
                    anim.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 1.0 });
                    anim.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(210), Value = targetScale + 0.016, EasingFunction = easeOut });
                    anim.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(330), Value = targetScale - 0.007, EasingFunction = easeInOut });
                    anim.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(420), Value = targetScale, EasingFunction = easeOut });
                }
                AddScaleFrames(sx);
                AddScaleFrames(sy);
            }
            else
            {
                var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
                sx.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(280), Value = targetScale, EasingFunction = easeOut });
                sy.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(280), Value = targetScale, EasingFunction = easeOut });
            }
            Storyboard.SetTarget(sx, ct);
            Storyboard.SetTargetProperty(sx, "ScaleX");
            Storyboard.SetTarget(sy, ct);
            Storyboard.SetTargetProperty(sy, "ScaleY");
            sb.Children.Add(sx);
            sb.Children.Add(sy);
            RunBlockStoryboard(block, sb);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("NowPlayingView.AnimateBlockScale", $"Scale animation failed: {ex.Message}");
        }
    }

    private void AnimateActiveLineWaveEntry(TextBlock block, int lineIndex, float targetScale)
    {
        if (!IsWaveAnimationEffective) return;
        try
        {
            var ct = EnsureBlockTransform(block);
            var sb = new Storyboard();
            var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
            var easeInOut = new CubicEase { EasingMode = EasingMode.EaseInOut };

            // Layer 1: Elastic zoom (1.0 -> 1.096 -> 1.073 -> 1.08) with left-mid anchor
            void AddScale(string prop)
            {
                var anim = new DoubleAnimationUsingKeyFrames();
                anim.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 1.0 });
                anim.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(210), Value = targetScale + 0.016, EasingFunction = easeOut });
                anim.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(330), Value = targetScale - 0.007, EasingFunction = easeInOut });
                anim.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(420), Value = targetScale, EasingFunction = easeOut });
                Storyboard.SetTarget(anim, ct);
                Storyboard.SetTargetProperty(anim, prop);
                sb.Children.Add(anim);
            }
            AddScale("ScaleX");
            AddScale("ScaleY");

            // Layer 2a: Buoyant wave float (+8px -> -3.2px -> +0.6px -> 0px)
            var ty = new DoubleAnimationUsingKeyFrames();
            ty.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = 8.0 });
            ty.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(195), Value = -3.2, EasingFunction = easeOut });
            ty.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(330), Value = 0.6, EasingFunction = easeInOut });
            ty.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(430), Value = 0.0, EasingFunction = easeOut });
            Storyboard.SetTarget(ty, ct);
            Storyboard.SetTargetProperty(ty, "TranslateY");
            sb.Children.Add(ty);

            // Layer 2b: Graceful water-ripple wobble (±1.65° -> -0.65° -> +0.18° -> 0°)
            var tiltDir = (lineIndex % 2 == 0) ? 1.0 : -1.0;
            var rot = new DoubleAnimationUsingKeyFrames();
            rot.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = tiltDir * 1.65 });
            rot.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(190), Value = -tiltDir * 0.65, EasingFunction = easeOut });
            rot.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(330), Value = tiltDir * 0.18, EasingFunction = easeInOut });
            rot.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = TimeSpan.FromMilliseconds(440), Value = 0.0, EasingFunction = easeOut });
            Storyboard.SetTarget(rot, ct);
            Storyboard.SetTargetProperty(rot, "Rotation");
            sb.Children.Add(rot);

            RunBlockStoryboard(block, sb);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("NowPlayingView.AnimateActiveLineWaveEntry", $"Wave entry failed: {ex.Message}");
        }
    }

    private void AnimateCascadingNeighbors(int activeIndex, int prevIndex)
    {
        if (!IsWaveAnimationEffective || _lyricBlocks.Count == 0) return;
        var scrollDir = activeIndex >= prevIndex ? 1.0 : -1.0;
        var start = Math.Max(0, activeIndex - 5);
        var end = Math.Min(_lyricBlocks.Count - 1, activeIndex + 7);
        for (var i = start; i <= end; i++)
        {
            if (i == activeIndex) continue;
            var dist = Math.Abs(i - activeIndex);
            var delayMs = Math.Min(dist, 6) * 38; // 38ms per line stagger (35-45ms band)
            try
            {
                var block = _lyricBlocks[i];
                var ct = EnsureBlockTransform(block);
                var sb = new Storyboard();
                var ty = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(delayMs) };
                ty.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = TimeSpan.Zero, Value = scrollDir * 14.0 });
                ty.KeyFrames.Add(new EasingDoubleKeyFrame
                {
                    KeyTime = TimeSpan.FromMilliseconds(420),
                    Value = 0.0,
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                });
                Storyboard.SetTarget(ty, ct);
                Storyboard.SetTargetProperty(ty, "TranslateY");
                sb.Children.Add(ty);
                RunBlockStoryboard(block, sb);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("NowPlayingView.AnimateCascadingNeighbors", $"Cascade failed: {ex.Message}");
            }
        }
    }

    private void ResetBlockWaveTransform(TextBlock block)
    {
        try
        {
            StopBlockStoryboard(block);
            if (block.RenderTransform is CompositeTransform ct)
            {
                ct.TranslateY = 0.0;
                ct.Rotation = 0.0;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("NowPlayingView.ResetBlockWaveTransform", $"Reset transform failed: {ex.Message}");
        }
    }

    private void CancelAllBlockWaveAnimations()
    {
        for (var i = 0; i < _lyricBlocks.Count; i++)
        {
            try
            {
                var block = _lyricBlocks[i];
                StopBlockStoryboard(block);
                if (block.RenderTransform is CompositeTransform ct)
                {
                    ct.TranslateY = 0.0;
                    ct.Rotation = 0.0;
                    var targetScale = (i == _activeLyric && IsWaveAnimationEffective) ? 1.08 : 1.0;
                    ct.ScaleX = targetScale;
                    ct.ScaleY = targetScale;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn("NowPlayingView.CancelAllBlockWaveAnimations", $"Cancel wave failed: {ex.Message}");
            }
        }
        _blockStoryboards.Clear();
    }

    private static bool IsValidAlbumName(string? album)
    {
        if (string.IsNullOrWhiteSpace(album)) return false;
        var trimmed = album.Trim();
        return !trimmed.Equals("[Unknown Album]", StringComparison.OrdinalIgnoreCase)
            && !trimmed.Equals("Unknown Album", StringComparison.OrdinalIgnoreCase)
            && !trimmed.Equals("None", StringComparison.OrdinalIgnoreCase)
            && !trimmed.Equals("null", StringComparison.OrdinalIgnoreCase)
            && trimmed != "-";
    }

    public void ApplyOptimisticTrack(QueueItem track)
    {
        var title = !string.IsNullOrWhiteSpace(track.Title) ? track.Title : T("未在播放", "Not playing");
        var artist = track.Artist?.Trim() ?? "";
        var album = track.Album?.Trim() ?? "";
        TitleText.Text = title;
        MetaText.Text = IsValidAlbumName(album) && !string.IsNullOrEmpty(artist)
            ? $"{artist}  ·  {album}"
            : !string.IsNullOrEmpty(artist)
                ? artist
                : IsValidAlbumName(album) ? album : "";
        BottomTrackText.Text = string.IsNullOrEmpty(artist) ? title : $"{title} - {artist}";
        _positionAnchorMs = 0;
        _positionAnchorTicks = Stopwatch.GetTimestamp();
        if (track.DurationMs > 0)
        {
            StagePositionSlider.IsEnabled = true;
            StageDurationText.Text = FormatTime(track.DurationMs);
            StagePositionText.Text = "0:00";
            _updatingPosition = true;
            StagePositionSlider.Maximum = Math.Max(1, track.DurationMs);
            StagePositionSlider.Value = 0;
            _updatingPosition = false;
        }
        else
        {
            StagePositionText.Text = "0:00";
        }
    }

    public void UpdateState(BackendState state)
    {
        _state = state;
        ApplyBackgroundMode(state.BackgroundMode);
        var track = state.Track;
        var title = track?.Title is { Length: > 0 } t ? t : T("未在播放", "Not playing");
        var artist = track?.Artist?.Trim() ?? "";
        var album = track?.Album?.Trim() ?? "";

        TitleText.Text = title;
        MetaText.Text = IsValidAlbumName(album) && !string.IsNullOrEmpty(artist)
            ? $"{artist}  ·  {album}"
            : !string.IsNullOrEmpty(artist)
                ? artist
                : IsValidAlbumName(album) ? album : "";
        BottomTrackText.Text = string.IsNullOrEmpty(artist) ? title : $"{title} - {artist}";

        StagePlayIcon.Glyph = state.Playing ? "\uE769" : "\uE768";
        StageFavoriteButton.IsEnabled = track is not null && !string.IsNullOrWhiteSpace(track.Key);
        StageMoreButton.IsEnabled = StageFavoriteButton.IsEnabled;
        UpdateFavoriteVisual(track?.IsFavorite == true);
        UpdateLoopVisual(state.Loop, state.Shuffle);

        var badge = TrackFormatters.FormatQualityBadge(track);
        _stageBadgeStyle = badge.Style;
        StageFormatText.Text = badge.Text;
        StageFormatChevron.Visibility = track?.Versions is { Count: >= 2 } ? Visibility.Visible : Visibility.Collapsed;
        StageFormatBadge.Visibility = badge.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (badge.Tooltip.Length > 0)
        {
            var tip = new ToolTip
            {
                Content = badge.Tooltip,
                RequestedTheme = ThemedDialogs.IsAppDark ? ElementTheme.Dark : ElementTheme.Light,
            };
            ToolTipService.SetToolTip(StageFormatBadge, tip);
        }
        else
        {
            ToolTipService.SetToolTip(StageFormatBadge, null);
        }
        ApplyStageFormatBadgeStyle();

        // Progress bar sync (use Track.DurationMs fallback so cold-start paused state never flashes 0:00)
        var effectiveLength = state.Length > 0 ? state.Length : (state.Track?.DurationMs ?? 0);
        var isLiveStream = state.Track is not null
            && effectiveLength <= 0
            && (state.Track.Source is "radio" or "radio-browser" or "server-radio" or "Radio");
        if (isLiveStream)
        {
            StageDurationText.Text = LocalizationService.Get("Live now");
            StagePositionText.Text = state.Playing ? FormatTime(state.Position) : LocalizationService.Get("Live now");
            _updatingPosition = true;
            StagePositionSlider.IsEnabled = false;
            StagePositionSlider.Maximum = 1;
            StagePositionSlider.Value = 1;
            _updatingPosition = false;
        }
        else if (effectiveLength > 0)
        {
            StagePositionSlider.IsEnabled = true;
            StageDurationText.Text = FormatTime(effectiveLength);
            if (!_seeking && Stopwatch.GetTimestamp() >= _seekGuardUntilTicks)
            {
                StagePositionText.Text = FormatTime(state.Position);
                _updatingPosition = true;
                StagePositionSlider.Maximum = Math.Max(1, effectiveLength);
                StagePositionSlider.Value = Math.Clamp(state.Position, 0, effectiveLength);
                _updatingPosition = false;
            }
        }
        else
        {
            StagePositionSlider.IsEnabled = false;
            StageDurationText.Text = "0:00";
            StagePositionText.Text = state.Position > 0 ? FormatTime(state.Position) : "0:00";
        }

        // Volume sync (never fight the user while dragging or within 350ms post-drag guard)
        if (state.Volume > 0) _lastAudibleVolume = state.Volume;
        var volGlyph = state.Volume == 0 ? "\uE74F" : "\uE767";
        StageVolumeIcon.Glyph = volGlyph;
        FlyoutVolumeIcon.Glyph = volGlyph;
        if (!_draggingVolume && Stopwatch.GetTimestamp() >= _volumeGuardUntilTicks)
        {
            StageVolumeText.Text = $"{state.Volume}%";
            if (!_updatingVolume && Math.Abs(StageVolumeSlider.Value - state.Volume) > 0.5)
            {
                _updatingVolume = true;
                StageVolumeSlider.Value = state.Volume;
                _updatingVolume = false;
            }
        }

        QueueCount.Text = state.QueueCount.ToString();
        QueueDrawerCount.Text = $"({state.QueueCount})";

        var key = track?.Key ?? "";
        TopMoreButton.IsEnabled = track != null && !string.IsNullOrWhiteSpace(key);
        var shareAccount = track is not null && !string.IsNullOrWhiteSpace(track.Source)
            ? state.Accounts.FirstOrDefault(a => string.Equals(a.Key, track.Source, StringComparison.Ordinal))
            : null;
        var isSubsonicShareable = shareAccount is null
            || string.IsNullOrWhiteSpace(shareAccount.Protocol)
            || string.Equals(shareAccount.Protocol, "subsonic", StringComparison.OrdinalIgnoreCase);
        var canShare = track != null
            && !string.IsNullOrWhiteSpace(key)
            && string.Equals(track.SourceKind, "SERVER", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(track.Source)
            && isSubsonicShareable;
        TopShareButton.IsEnabled = canShare;
        StageShareButton.IsEnabled = canShare;
        UpdateMatchLabel();

        var coverKey = key + "|" + state.CoverPath + "|" + state.CoverRevision;
        if (_coverKey != coverKey)
        {
            _coverKey = coverKey;
            if (track != null)
            {
                var path = state.CoverPath ?? "";
                if (state.VersionSwitch && (string.IsNullOrWhiteSpace(path) || string.Equals(path, _lastAppliedCoverPath, StringComparison.Ordinal)))
                {
                    // Seamless same-song quality switch: keep existing cover and ambient backdrop palette intact.
                }
                else if (!string.IsNullOrWhiteSpace(path) && string.Equals(path, _lastAppliedCoverPath, StringComparison.Ordinal) && Cover.Source is not null)
                {
                    // Identical cover file already rendered; avoid redundant decode/fade flicker.
                }
                else
                {
                    _lastAppliedCoverPath = path;
                    _ = SetCoverAndPaletteAsync(coverKey, path, ++_paletteRequest);
                }
            }
            else
            {
                _lastAppliedCoverPath = "";
                Cover.Source = null;
                StartPaletteTransition(LuminousPalette.Default);
            }
        }

        _positionAnchorMs = state.Position;
        _positionAnchorTicks = Stopwatch.GetTimestamp();
        if (_lyricsStore is not null)
        {
            ApplyActiveLineIndex(_lyricsStore.CurrentLineIndex, force: false);
        }
        if (!state.Playing)
        {
            if (_activeLyric >= 0 && _activeLyric < _lyricBlocks.Count)
            {
                _lyricBlocks[_activeLyric].Opacity = _activeLineBaseOpacity;
            }
            LuminousLyrics.PauseAnimations();
        }
        UpdateRenderHook();

        var queueSignature = state.QueueIndex + ":" + string.Join("|", state.Queue.Select(item => item.Key + ":" + item.Title));
        if (queueSignature != _queueSignature)
        {
            _queueSignature = queueSignature;
            if (QueueDrawerOverlay.Visibility == Visibility.Visible)
            {
                _queueDirty = false;
                BuildQueue(state);
            }
            else
            {
                _queueDirty = true;
            }
        }
    }

    private void UpdateFavoriteVisual(bool isFavorite)
    {
        var accent = _palette.AccentColor;
        var inactive = _palette.ChromePrimary;
        StageFavoriteIcon.Glyph = isFavorite ? "\uEB52" : "\uEB51";
        StageFavoriteIcon.Foreground = new SolidColorBrush(isFavorite ? accent : inactive);
    }

    private void UpdateLoopVisual(string loop, bool shuffle)
    {
        var accent = _palette.AccentColor;
        var inactive = _palette.ChromeSecondary;
        StageShuffleIcon.Foreground = new SolidColorBrush(shuffle ? accent : inactive);
        var shuffleTip = shuffle
            ? T("关闭随机播放", "Disable shuffle")
            : T("开启随机播放", "Enable shuffle");
        ToolTipService.SetToolTip(StageShuffleButton, shuffleTip);
        AutomationProperties.SetName(StageShuffleButton, shuffleTip);

        var isOne = string.Equals(loop, "ONE", StringComparison.OrdinalIgnoreCase);
        var isAll = string.Equals(loop, "ALL", StringComparison.OrdinalIgnoreCase);
        StageLoopIcon.Glyph = isOne ? "\uE8ED" : "\uE8EE";
        StageLoopIcon.Foreground = new SolidColorBrush((isOne || isAll) ? accent : inactive);
        var loopTip = isOne
            ? T("单曲循环", "Repeat one")
            : isAll
                ? T("列表循环", "Repeat all")
                : T("关闭循环", "Repeat off");
        ToolTipService.SetToolTip(StageLoopButton, loopTip);
        AutomationProperties.SetName(StageLoopButton, loopTip);
    }

    private async Task SetCoverAndPaletteAsync(string key, string path, int paletteRequest)
    {
        System.Threading.CancellationTokenSource cts;
        try
        {
            _coverCts?.Cancel();
            _coverCts?.Dispose();
        }
        catch (ObjectDisposedException) { }
        catch (Exception ex)
        {
            AppLogger.Warn("NowPlayingView.SetCoverAndPaletteAsync", $"Cancel previous cover CTS failed: {ex.Message}");
        }
        cts = new System.Threading.CancellationTokenSource();
        _coverCts = cts;
        var ct = cts.Token;

        try
        {
            var imageTask = ArtworkLoader.LoadAsync(path, 768, ct);
            var paletteTask = LuminousPaletteExtractor.ExtractAsync(path);

            var image = await imageTask;
            if (ct.IsCancellationRequested || _coverKey != key) return;
            Cover.Source = image;

            var palette = await paletteTask;
            if (ct.IsCancellationRequested || paletteRequest != _paletteRequest || _coverKey != key) return;
            StartPaletteTransition(palette);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            AppLogger.Error("NowPlayingView.SetCoverAndPaletteAsync", $"Failed for {key}", ex);
        }
    }

    private void SyncFromLyricsStore()
    {
        UpdateMatchLabel();
        if (_lyricsStore is null || string.IsNullOrWhiteSpace(_lyricsStore.TrackKey))
        {
            LyricsList.Children.Clear();
            _lyricBlocks.Clear();
            _cues = Array.Empty<CueDto>();
            _activeLyric = -1;
            _lyricsKey = "";
            LuminousLyrics.SetCues(Array.Empty<CueDto>(), -1, 0, 0);
            LyricsHint.Text = "";
            LyricsHint.Visibility = Visibility.Collapsed;
            ShowEmpty(LocalizationService.Get("Choose a song to start"));
            return;
        }

        var cues = _lyricsStore.ActiveCues;
        var cueSignature = _lyricsStore.TrackKey + "|" + (_lyricsStore.ActiveIsOnline ? "1" : "0") + "|" + cues.Count;

        if (_lyricsStore.IsLoading && cues.Count == 0)
        {
            LyricsList.Children.Clear();
            _lyricBlocks.Clear();
            _cues = Array.Empty<CueDto>();
            _activeLyric = -1;
            _lyricsKey = "";
            LuminousLyrics.SetCues(Array.Empty<CueDto>(), -1, 0, 0);
            LyricsHint.Visibility = Visibility.Collapsed;
            ShowEmpty(_lyricsStore.UseOnline
                ? LocalizationService.Get("Matching online lyrics…")
                : LocalizationService.Get("Loading lyrics…"));
            return;
        }

        var isUntimed = cues.Count > 0 && cues.All(c => c.At < 0);
        if (_lyricsStore.UseOnline)
        {
            if (_lyricsStore.ActiveIsOnline)
            {
                LyricsHint.Text = isUntimed
                    ? LocalizationService.Get("Online lyrics · This song only") + " · " + LocalizationService.Get("Untimed lyrics · Scroll manually to read")
                    : LocalizationService.Get("Online lyrics · This song only");
                LyricsHint.Visibility = Visibility.Visible;
            }
            else if (_lyricsStore.OnlineMatchFailed)
            {
                LyricsHint.Text = isUntimed
                    ? LocalizationService.Get("No accurate online lyrics found") + " · " + LocalizationService.Get("Untimed lyrics · Scroll manually to read")
                    : LocalizationService.Get("No accurate online lyrics found");
                LyricsHint.Visibility = Visibility.Visible;
            }
            else if (_lyricsStore.IsLoading)
            {
                LyricsHint.Text = LocalizationService.Get("Matching online lyrics…");
                LyricsHint.Visibility = Visibility.Visible;
            }
            else if (isUntimed)
            {
                LyricsHint.Text = LocalizationService.Get("Untimed lyrics · Scroll manually to read");
                LyricsHint.Visibility = Visibility.Visible;
            }
            else
            {
                LyricsHint.Visibility = Visibility.Collapsed;
            }
        }
        else if (isUntimed)
        {
            LyricsHint.Text = LocalizationService.Get("Untimed lyrics · Scroll manually to read");
            LyricsHint.Visibility = Visibility.Visible;
        }
        else
        {
            LyricsHint.Text = "";
            LyricsHint.Visibility = Visibility.Collapsed;
        }

        if (cues.Count == 0)
        {
            LyricsList.Children.Clear();
            _lyricBlocks.Clear();
            _cues = Array.Empty<CueDto>();
            _activeLyric = -1;
            _lyricsKey = "";
            LuminousLyrics.SetCues(Array.Empty<CueDto>(), -1, 0, 0);
            ShowEmpty(_lyricsStore.LoadFailed
                ? LocalizationService.Get("Could not load lyrics")
                : LocalizationService.Get("No lyrics found"));
            return;
        }

        EmptyPanel.Visibility = Visibility.Collapsed;
        if (cueSignature != _lyricsKey || !ReferenceEquals(_cues, cues))
        {
            _lyricsKey = cueSignature;
            LyricsList.Children.Clear();
            _lyricBlocks.Clear();
            _cues = cues;
            _activeLyric = -1;
            for (var i = 0; i < cues.Count; i++)
            {
                var index = i;
                var cue = cues[i];
                var align = ResolveLyricAlignment();
                var hAlign = align switch
                {
                    TextAlignment.Center => HorizontalAlignment.Center,
                    TextAlignment.Right => HorizontalAlignment.Right,
                    _ => HorizontalAlignment.Left,
                };
                var block = new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(cue.Text) ? " " : cue.Text,
                    FontSize = ResolveInactiveFontSize(),
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = hAlign,
                    TextWrapping = TextWrapping.Wrap,
                    TextAlignment = align,
                    Foreground = new SolidColorBrush(ResolveInactiveLyricColor()),
                    Padding = new Thickness(0, 3, 0, 3),
                    RenderTransform = new CompositeTransform(),
                };
                var at = cue.At;
                block.Tapped += async (_, _) =>
                {
                    try
                    {
                        if (at >= 0 && _backend is not null) await _backend.SendAsync("seek", ("position", at));
                    }
                    catch (Exception ex) { AppLogger.Warn("NowPlayingView.LyricSeek", ex.Message); }
                };
                block.PointerEntered += (_, _) =>
                {
                    if (index != _activeLyric) block.Foreground = new SolidColorBrush(ResolveHoverLyricColor());
                };
                block.PointerExited += (_, _) =>
                {
                    if (index != _activeLyric) block.Foreground = new SolidColorBrush(ResolveInactiveLyricColor());
                };
                _lyricBlocks.Add(block);
                LyricsList.Children.Add(block);
            }
            ApplyLyricAppearance();
            LyricsScroll.ChangeView(null, 0, null, disableAnimation: true);
            LuminousLyrics.SetCues(_cues, _lyricsStore.CurrentLineIndex, GetInterpolatedPositionMs(), _state?.Length ?? 0);
        }
        DispatcherQueue.TryEnqueue(() =>
        {
            ApplyActiveLineIndex(_lyricsStore.CurrentLineIndex, force: true);
            UpdateLyricEdgeFade();
        });
    }

    private void HighlightLyric(long position, bool force = false)
    {
        if (_lyricsStore is not null)
        {
            _lyricsStore.SyncPosition(position);
            ApplyActiveLineIndex(_lyricsStore.CurrentLineIndex, force);
            return;
        }
        if (_cues.Count == 0) return;
        var index = -1;
        for (var i = 0; i < _cues.Count; i++)
        {
            if (_cues[i].At < 0) continue;
            if (_cues[i].At <= position) index = i;
            else break;
        }
        ApplyActiveLineIndex(index, force);
    }

    private void ApplyActiveLineIndex(int index, bool force = false)
    {
        if (_cues.Count == 0) return;
        if (index == _activeLyric && !force) return;

        var waveEnabled = IsWaveAnimationEffective;
        if (IsLuminousStyle)
        {
            _activeLyric = index;
            LuminousLyrics.SetWaveAnimationEnabled(waveEnabled);
            LuminousLyrics.SetActiveIndex(index, GetInterpolatedPositionMs(), _state?.Length ?? 0, snapImmediate: force || !waveEnabled);
            UpdateRenderHook();
            return;
        }

        var prevIndex = _activeLyric;
        var jumpSize = prevIndex < 0 ? 99 : Math.Abs(index - prevIndex);
        var isFastJump = force || jumpSize > 6 || !waveEnabled;
        if (isFastJump)
        {
            CancelAllBlockWaveAnimations();
        }

        var activeColor = ResolveActiveLyricColor();
        var inactiveColor = ResolveInactiveLyricColor();

        if (prevIndex >= 0 && prevIndex < _lyricBlocks.Count)
        {
            var prev = _lyricBlocks[prevIndex];
            prev.Foreground = new SolidColorBrush(inactiveColor);
            AnimateBlockScale(prev, 1.0f, immediate: isFastJump);
            ResetBlockWaveTransform(prev);
        }
        _activeLyric = index;
        _activeWordIndex = -1;
        if (index >= 0 && index < _lyricBlocks.Count)
        {
            var current = _lyricBlocks[index];
            var prog = LyricSweepHelper.ComputeLineProgress(_cues, index, GetInterpolatedPositionMs(), _state?.Length ?? 0);
            _activeSweepBrush = LyricSweepHelper.CreateSweepBrush(activeColor, inactiveColor, prog);
            current.Foreground = _activeSweepBrush;

            var targetScale = waveEnabled ? 1.08f : 1.0f;
            if (!isFastJump && _uiActive && IsLoaded)
            {
                AnimateActiveLineWaveEntry(current, index, targetScale);
                if (prevIndex >= 0)
                {
                    AnimateCascadingNeighbors(index, prevIndex);
                }
            }
            else
            {
                AnimateBlockScale(current, targetScale, immediate: true);
            }

            if (_settings?.AutoScroll != false)
            {
                try
                {
                    var point = current.TransformToVisual(LyricsList).TransformPoint(new Point(0, 0));
                    var targetOffset = Math.Max(0, point.Y - LyricsScroll.ViewportHeight * 0.36);
                    LyricsScroll.ChangeView(null, targetOffset, null, disableAnimation: force || !waveEnabled);
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("NowPlayingView.HighlightLyric", $"Scroll to lyric failed: {ex.Message}");
                }
            }
        }
        else
        {
            _activeSweepBrush = null;
        }
        UpdateRenderHook();
        DispatcherQueue.TryEnqueue(UpdateLyricEdgeFade);
    }

    /// <summary>
    /// Smoothly fades lyric lines near the top and bottom edges of the viewport directly into
    /// the dynamic multi-color ambient gradient with zero solid-color band seams.
    /// </summary>
    private void UpdateLyricEdgeFade()
    {
        if (_lyricBlocks.Count == 0) return;
        var viewportHeight = LyricsScroll.ViewportHeight;
        if (viewportHeight <= 0) return;

        const double topFadeZone = 68.0;
        const double bottomFadeZone = 84.0;
        var scrollOffset = LyricsScroll.VerticalOffset;
        var topFadeStrength = Math.Clamp(scrollOffset / 48.0, 0.0, 1.0);

        for (var i = 0; i < _lyricBlocks.Count; i++)
        {
            var block = _lyricBlocks[i];
            try
            {
                var yInList = block.TransformToVisual(LyricsList).TransformPoint(new Point(0, 0)).Y;
                var centerY = yInList + block.ActualHeight * 0.5 - scrollOffset;
                double opacity = 1.0;
                if (centerY < topFadeZone && topFadeStrength > 0.001)
                {
                    var linear = Math.Clamp(centerY / topFadeZone, 0.0, 1.0);
                    opacity = 1.0 - topFadeStrength * (1.0 - linear);
                }
                else if (centerY > viewportHeight - bottomFadeZone)
                {
                    opacity = Math.Clamp((viewportHeight - centerY) / bottomFadeZone, 0.0, 1.0);
                }
                var faded = opacity * opacity;
                if (i == _activeLyric) _activeLineBaseOpacity = faded;
                block.Opacity = faded;
            }
            catch
            {
                block.Opacity = 1.0;
            }
        }
    }

    private (SolidColorBrush Primary, SolidColorBrush Secondary, SolidColorBrush Faint, Brush Accent) ResolveQueueDrawerBrushes(bool dark)
    {
        if (dark)
        {
            return (
                new SolidColorBrush(Color.FromArgb(0xFF, 0xF2, 0xF6, 0xFC)),
                new SolidColorBrush(Color.FromArgb(0xFF, 0xB4, 0xC2, 0xD8)),
                new SolidColorBrush(Color.FromArgb(0xFF, 0x8A, 0x9A, 0xB4)),
                new SolidColorBrush(Color.FromArgb(0xFF, 0x7C, 0xC4, 0xFF)));
        }
        return (
            new SolidColorBrush(Color.FromArgb(0xFF, 0x14, 0x1B, 0x29)),
            new SolidColorBrush(Color.FromArgb(0xFF, 0x4B, 0x59, 0x70)),
            new SolidColorBrush(Color.FromArgb(0xFF, 0x64, 0x74, 0x8B)),
            (Brush)Application.Current.Resources["AccentBrush"]);
    }

    private void SyncQueueDrawerTheme()
    {
        var dark = ThemedDialogs.IsAppDark;
        QueueDrawerOverlay.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        QueueDrawerScrim.Background = new SolidColorBrush(dark
            ? Color.FromArgb(0x5A, 0x00, 0x00, 0x00)
            : Color.FromArgb(0x36, 0x0F, 0x17, 0x2A));
        QueueDrawerPanel.Background = new SolidColorBrush(dark
            ? Color.FromArgb(0xF0, 0x12, 0x18, 0x26)
            : Color.FromArgb(0xF6, 0xF7, 0xFA, 0xFE));
        QueueDrawerPanel.BorderBrush = new SolidColorBrush(dark
            ? Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x22, 0x16, 0x20, 0x33));
        QueueDrawerTitle.Foreground = new SolidColorBrush(dark
            ? Color.FromArgb(0xFF, 0xF5, 0xF8, 0xFF)
            : Color.FromArgb(0xFF, 0x14, 0x1B, 0x29));
        QueueDrawerCount.Foreground = new SolidColorBrush(dark
            ? Color.FromArgb(0xFF, 0xAE, 0xBD, 0xD4)
            : Color.FromArgb(0xFF, 0x52, 0x60, 0x78));
        QueueDrawerCloseButton.Background = new SolidColorBrush(dark
            ? Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x14, 0x14, 0x1B, 0x29));
        QueueDrawerCloseIcon.Foreground = new SolidColorBrush(dark
            ? Color.FromArgb(0xFF, 0xE6, 0xEE, 0xFA)
            : Color.FromArgb(0xFF, 0x1E, 0x29, 0x3B));

        var (primary, secondary, faint, accent) = ResolveQueueDrawerBrushes(dark);
        for (var i = 0; i < QueueList.Children.Count; i++)
        {
            if (QueueList.Children[i] is SongRow row)
            {
                row.ApplySurfacePalette(primary, secondary, faint, accent);
            }
        }
    }

    private void BuildQueue(BackendState state)
    {
        SyncQueueDrawerTheme();
        var (primary, secondary, faint, accent) = ResolveQueueDrawerBrushes(ThemedDialogs.IsAppDark);
        QueueList.Children.Clear();
        var items = state.Queue.Where(q => q.Index >= state.QueueIndex).ToList();
        if (items.Count == 0) items = state.Queue.ToList();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var absIndex = item.Index;
            var trackKey = item.Key;
            var row = new SongRow
            {
                Index = (absIndex + 1).ToString(),
                Title = item.Title,
                Artist = item.Artist,
                ShowBottomDivider = false,
            };
            row.SetPlayingState(absIndex == state.QueueIndex, state.Playing);
            row.ApplySurfacePalette(primary, secondary, faint, accent);
            row.Invoked += async (_, _) =>
            {
                try
                {
                    if (_backend is not null) await _backend.PlayQueueIndexAsync(absIndex, trackKey);
                }
                catch (Exception ex) { AppLogger.Warn("NowPlayingView.QueuePlay", ex.Message); }
            };
            QueueList.Children.Add(row);
        }
    }

    // ------------------------------------------------------------------ integrated bottom bar handlers

    private async void Previous_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (PreviousRequested is not null) { PreviousRequested.Invoke(); return; }
            if (_backend is not null) await _backend.SendAsync("previous");
        }
        catch (Exception ex) { AppLogger.Error("NowPlayingView.Previous_Click", "Previous failed", ex); }
    }

    private async void TogglePlay_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_backend is not null) await _backend.SendAsync("toggle");
        }
        catch (Exception ex) { AppLogger.Error("NowPlayingView.TogglePlay_Click", "Toggle failed", ex); }
    }

    private async void Next_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (NextRequested is not null) { NextRequested.Invoke(); return; }
            if (_backend is not null) await _backend.SendAsync("next");
        }
        catch (Exception ex) { AppLogger.Error("NowPlayingView.Next_Click", "Next failed", ex); }
    }

    private async void Shuffle_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null) return;
        try
        {
            var nextShuffle = !(_state?.Shuffle == true);
            UpdateLoopVisual(_state?.Loop ?? "OFF", nextShuffle);
            await _backend.SendAsync("shuffle", ("value", nextShuffle ? "true" : "false"));
        }
        catch (Exception ex) { AppLogger.Error("NowPlayingView.Shuffle_Click", "Shuffle toggle failed", ex); }
    }

    private async void Loop_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null) return;
        try
        {
            var current = (_state?.Loop ?? "OFF").ToUpperInvariant();
            var nextLoop = current switch
            {
                "OFF" => "ALL",
                "ALL" => "ONE",
                _ => "OFF",
            };
            UpdateLoopVisual(nextLoop, _state?.Shuffle == true);
            await _backend.SendAsync("loop", ("value", nextLoop));
        }
        catch (Exception ex) { AppLogger.Error("NowPlayingView.Loop_Click", "Loop toggle failed", ex); }
    }

    private async void Favorite_Click(object sender, RoutedEventArgs e)
    {
        var key = _state?.Track?.Key;
        if (_backend is null || string.IsNullOrWhiteSpace(key)) return;
        try
        {
            UpdateFavoriteVisual(!(_state?.Track?.IsFavorite == true));
            await _backend.ToggleFavoriteAsync(key);
        }
        catch (Exception ex) { AppLogger.Error("NowPlayingView.Favorite_Click", "Favorite toggle failed", ex); }
    }

    private void TopMore_Click(object sender, RoutedEventArgs e) => ShowTrackMoreMenu(TopMoreButton);

    private void More_Click(object sender, RoutedEventArgs e) => ShowTrackMoreMenu(StageMoreButton);

    private void ShowTrackMoreMenu(FrameworkElement anchor)
    {
        var track = _state?.Track;
        if (_backend is null || track is null || string.IsNullOrWhiteSpace(track.Key)) return;
        var dto = new TrackDto
        {
            Id = track.Id,
            Key = track.Key,
            Title = track.Title,
            Artist = track.Artist,
            ArtistId = track.ArtistId,
            Album = track.Album,
            AlbumArtist = track.AlbumArtist,
            DurationMs = track.DurationMs,
            Source = track.Source,
            SourceKind = track.SourceKind,
            PluginId = track.PluginId,
            PluginName = track.PluginName,
            Format = track.Format,
            Tier = track.Tier,
            SamplingRate = track.SamplingRate,
            BitDepth = track.BitDepth,
            ChannelCount = track.ChannelCount,
            BitRate = track.BitRate,
            FileBytes = track.FileBytes,
            FilePath = track.FilePath,
            IsFavorite = track.IsFavorite,
            UserRating = track.UserRating,
            CanRate = track.CanRate,
        };
        var menu = TrackActions.Build(_backend, dto, XamlRoot, onRatingUpdated: rating =>
        {
            if (_state?.Track is { } cur && string.Equals(cur.Key, dto.Key, StringComparison.Ordinal))
            {
                cur.UserRating = rating;
            }
        });
        menu.Items.Add(new MenuFlyoutSeparator());
        var matchCoverItem = new MenuFlyoutItem
        {
            Text = _matchingCover
                ? T("正在在线匹配封面…", "Matching online artwork…")
                : T("在线匹配封面", "Match online artwork"),
            Icon = new FontIcon { Glyph = "\uE91B" },
            IsEnabled = !_matchingCover,
        };
        matchCoverItem.Click += (_, _) => _ = MatchCurrentTrackCoverAsync(dto);
        menu.Items.Add(matchCoverItem);
        menu.Opened += (_, _) =>
        {
            _flyoutOpen = true;
            _idleHideTimer.Stop();
            if (_chromeHidden) SetImmersiveChromeVisible(true);
        };
        menu.Closed += (_, _) =>
        {
            _flyoutOpen = false;
            RestartIdleTimer();
        };
        menu.ShowAt(anchor);
    }

    private async Task MatchCurrentTrackCoverAsync(TrackDto track)
    {
        if (_backend is null || _matchingCover) return;
        _matchingCover = true;
        ShowTransientCoverHint(T("正在在线匹配封面…", "Matching online artwork…"), autoClearMs: 0);
        try
        {
            var (matched, path, reason) = await _backend.RequestMatchCoverAsync(track.Key);
            if (matched && !string.IsNullOrWhiteSpace(path))
            {
                CoverCache.For(_backend).Invalidate(track);
                if (string.Equals(_state?.Track?.Key, track.Key, StringComparison.Ordinal))
                {
                    var forcedKey = track.Key + "|" + path + "|matched-" + Environment.TickCount64;
                    _coverKey = forcedKey;
                    _ = SetCoverAndPaletteAsync(forcedKey, path, ++_paletteRequest);
                }
                ShowTransientCoverHint(T("封面已更新", "Cover artwork updated"), autoClearMs: 3000);
            }
            else if (string.Equals(reason, "network_error", StringComparison.Ordinal))
            {
                AppLogger.Warn("NowPlayingView.MatchCover", $"Single-track cover match network error reason={reason}");
                ShowTransientCoverHint(T("在线匹配封面失败，请检查网络连接", "Online artwork match failed. Please check your network."), autoClearMs: 4000);
            }
            else
            {
                ShowTransientCoverHint(T("未找到匹配的在线封面", "No matching online artwork found"), autoClearMs: 3500);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("NowPlayingView.MatchCover", $"Single-track cover match failed: {ex.GetType().Name}: {ex.Message}");
            ShowTransientCoverHint(T("在线匹配封面失败，请检查网络连接", "Online artwork match failed. Please check your network."), autoClearMs: 4000);
        }
        finally
        {
            _matchingCover = false;
        }
    }

    private void ShowTransientCoverHint(string message, int autoClearMs)
    {
        var gen = ++_coverHintGen;
        LyricsHint.Text = message;
        LyricsHint.Visibility = Visibility.Visible;
        if (autoClearMs > 0)
        {
            _ = ClearTransientCoverHintAsync(gen, autoClearMs);
        }
    }

    private async Task ClearTransientCoverHintAsync(int gen, int delayMs)
    {
        try
        {
            await Task.Delay(delayMs);
            if (gen != _coverHintGen) return;
            SyncFromLyricsStore();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("NowPlayingView.ClearTransientCoverHintAsync", $"Hint clear failed: {ex.Message}");
        }
    }

    private async void Mute_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null || _state is null) return;
        try
        {
            var next = _state.Volume == 0 ? Math.Max(20, _lastAudibleVolume) : 0;
            await _backend.SendAsync("volume", ("value", next));
        }
        catch (Exception ex) { AppLogger.Error("NowPlayingView.Mute_Click", "Mute toggle failed", ex); }
    }

    private void StageVolumeSlider_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _draggingVolume = true;
        _idleHideTimer.Stop();
    }

    private async void StageVolumeSlider_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        try { await CommitStageVolumeAsync(); }
        catch (Exception ex) { AppLogger.Error("NowPlayingView.StageVolumeSlider_PointerReleased", "Volume commit failed", ex); }
    }

    private async void StageVolumeSlider_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        try { if (_draggingVolume) await CommitStageVolumeAsync(); }
        catch (Exception ex) { AppLogger.Error("NowPlayingView.StageVolumeSlider_PointerCaptureLost", "Volume commit failed", ex); }
    }

    private async Task CommitStageVolumeAsync()
    {
        if (!_draggingVolume) return;
        _draggingVolume = false;
        _volumeGuardUntilTicks = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 0.35);
        RestartIdleTimer();
        if (_backend is not null)
        {
            var value = (int)Math.Round(StageVolumeSlider.Value);
            _pendingStageVolume = -1;
            await _backend.SendAsync("volume", ("value", value));
        }
    }

    private async void StageVolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_updatingVolume || _backend is null) return;
        try
        {
            var value = (int)Math.Round(e.NewValue);
            StageVolumeText.Text = $"{value}%";
            if (!_draggingVolume)
            {
                _volumeGuardUntilTicks = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 0.35);
                await _backend.SendAsync("volume", ("value", value));
                return;
            }
            _pendingStageVolume = value;
            var now = Stopwatch.GetTimestamp();
            if ((now - _lastVolumeSentTicks) * 1000.0 / Stopwatch.Frequency >= 35.0)
            {
                _lastVolumeSentTicks = now;
                _pendingStageVolume = -1;
                await _backend.SendAsync("volume", ("value", value));
            }
        }
        catch (Exception ex) { AppLogger.Error("NowPlayingView.StageVolumeSlider_ValueChanged", "Volume change failed", ex); }
    }

    private void StagePositionSlider_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _seeking = true;
        _idleHideTimer.Stop();
    }

    private async void StagePositionSlider_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        try { await CommitSeekAsync(); }
        catch (Exception ex) { AppLogger.Error("NowPlayingView.StagePositionSlider_PointerReleased", "Seek commit failed", ex); }
    }

    private async void StagePositionSlider_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        try { if (_seeking) await CommitSeekAsync(); }
        catch (Exception ex) { AppLogger.Error("NowPlayingView.StagePositionSlider_PointerCaptureLost", "Seek commit failed", ex); }
    }

    private async void StagePositionSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_updatingPosition) return;
        try
        {
            var target = (long)Math.Round(e.NewValue);
            StagePositionText.Text = FormatTime(target);
            if (!_seeking && _backend is not null && Math.Abs(target - (_state?.Position ?? 0)) > 1500)
            {
                _seekGuardUntilTicks = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 0.35);
                await _backend.SendAsync("seek", ("position", target));
            }
        }
        catch (Exception ex) { AppLogger.Error("NowPlayingView.StagePositionSlider_ValueChanged", "Seek failed", ex); }
    }

    private async Task CommitSeekAsync()
    {
        if (!_seeking) return;
        _seeking = false;
        _seekGuardUntilTicks = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 0.35);
        RestartIdleTimer();
        if (_backend is not null)
        {
            await _backend.SendAsync("seek", ("position", (long)Math.Round(StagePositionSlider.Value)));
        }
    }

    private void QueueDrawerToggle_Click(object sender, RoutedEventArgs e)
    {
        var opening = QueueDrawerOverlay.Visibility != Visibility.Visible;
        if (opening)
        {
            QueueDrawerOverlay.Visibility = Visibility.Visible;
            SyncQueueDrawerTheme();
            if ((_queueDirty || QueueList.Children.Count == 0) && _state is not null)
            {
                _queueDirty = false;
                BuildQueue(_state);
            }
            _idleHideTimer.Stop();
            if (_chromeHidden) SetImmersiveChromeVisible(true);
        }
        else
        {
            CloseQueueDrawer();
            RestartIdleTimer();
        }
    }

    private void QueueDrawerClose_Click(object sender, RoutedEventArgs e)
    {
        CloseQueueDrawer();
        RestartIdleTimer();
    }

    private void QueueDrawerScrim_Tapped(object sender, TappedRoutedEventArgs e)
    {
        CloseQueueDrawer();
        RestartIdleTimer();
    }

    private static string FormatTime(long milliseconds)
    {
        if (milliseconds <= 0) return "0:00";
        var total = TimeSpan.FromMilliseconds(milliseconds);
        return total.TotalHours >= 1
            ? $"{(int)total.TotalHours}:{total.Minutes:00}:{total.Seconds:00}"
            : $"{total.Minutes}:{total.Seconds:00}";
    }
}
