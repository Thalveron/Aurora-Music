using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI;
using Windows.UI.ViewManagement;
using AuroraWinUI.Core;
using AuroraWinUI.Features.NowPlaying;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Together;

/// <summary>
/// Listen-Together lobby and dual-column room view backed by standalone `together-server`
/// via Kotlin `TogetherRemoteClient`. All dialogs, flyouts, ComboBoxes, and ToolTips
/// explicitly follow Aurora's in-app theme; all errors are redacted and logged via AppLogger.
/// </summary>
public sealed partial class TogetherView : UserControl
{
    private enum LeftTab { Queue, ServerRadio, PublicRadio }

    private sealed class QueueRowSlot
    {
        public required Grid Row;
        public required TextBlock NumText;
        public required TextBlock TitleText;
        public required TextBlock ArtistText;
        public required TextBlock RequesterText;
        public required TextBlock DurationText;
        public required Button PlayBtn;
        public required Button DelBtn;
        public required Border Divider;
        public int Index;
    }

    private sealed class MemberRowSlot
    {
        public required string MemberId;
        public required Grid Row;
        public required Border Avatar;
        public required TextBlock InitialText;
        public required TextBlock NameText;
        public required TextBlock MetaText;
        public required Button MoreBtn;
        public required MenuFlyoutItem TransferItem;
        public required MenuFlyoutItem KickItem;
    }

    private sealed class PermRowSlot
    {
        public required Grid Row;
        public required TextBlock LabelText;
        public required ToggleSwitch Toggle;
    }

    private BackendClient? _backend;
    private readonly Microsoft.UI.Dispatching.DispatcherQueue? _dispatcherQueue;
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(1.2) };
    private TogetherPayload? _state;
    private bool _polling;
    private bool _uiActive = true;
    private bool _isLoaded;
    private bool _isDisposed;
    private int _refreshGeneration;
    private long _visibilityCallbackToken;
    private bool _lanScanActive;
    private bool _lanScanTimedOut;
    private int _lanScanGeneration;
    private bool _dialogOpen;
    private bool _ambientRunning;
    private readonly UISettings _uiSettings = new();
    private bool _compositionPrepared;
    private bool _compositionSizeHooked;
    private bool _suppressPermissionToggle;
    private LeftTab _activeLeftTab = LeftTab.Queue;
    private bool _editingGuestPerms;
    private bool _permShowGuest;
    private string _lastCoverPath = "";
    private string _pendingCoverPath = "";
    private Button? _deployGuideButton;

    private TextBlock? _emptyQueueText;
    private readonly List<QueueRowSlot> _queueRows = new();
    private string _lastQueueFingerprint = "";
    private readonly Dictionary<string, MemberRowSlot> _memberRows = new(StringComparer.Ordinal);
    private PermRowSlot[]? _permRows;
    private readonly List<TextBlock> _reactionBlocks = new();

    private IReadOnlyList<TogetherRadioOptionDto> _serverRadios = Array.Empty<TogetherRadioOptionDto>();
    private IReadOnlyList<TogetherRadioOptionDto> _clientRadios = Array.Empty<TogetherRadioOptionDto>();
    private bool _radiosLoaded;

    private static readonly Color[] AvatarPalette =
    [
        Color.FromArgb(255, 66, 133, 244),
        Color.FromArgb(255, 219, 68, 55),
        Color.FromArgb(255, 15, 157, 88),
        Color.FromArgb(255, 171, 71, 188),
        Color.FromArgb(255, 244, 160, 0),
        Color.FromArgb(255, 0, 172, 193),
    ];

    public TogetherView()
    {
        _dispatcherQueue = DispatcherQueue;
        InitializeComponent();
        InitializeControls();
        _poll.Tick += Poll_Tick;
        Loaded += TogetherView_Loaded;
        Unloaded += TogetherView_Unloaded;
    }

    private void OnVisibilityPropertyChanged(DependencyObject sender, DependencyProperty dp)
    {
        if (_isDisposed) return;
        if (Visibility == Visibility.Visible && _uiActive && _isLoaded)
        {
            _poll.Start();
            ApplyPendingCoverIfNeeded();
            _ = SafeRefreshAsync();
        }
        else
        {
            _refreshGeneration++;
            _poll.Stop();
            if (_lanScanActive)
            {
                _lanScanActive = false;
                _lanScanGeneration++;
                _ = SyncLanDiscoveryAsync(active: false);
            }
        }
        SyncAmbientAnimations();
    }

    public void CleanupForExit()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _isLoaded = false;
        _uiActive = false;
        _refreshGeneration++;
        _poll.Stop();
        if (_visibilityCallbackToken != 0)
        {
            try { UnregisterPropertyChangedCallback(VisibilityProperty, _visibilityCallbackToken); }
            catch (Exception ex) { AppLogger.Warn("TogetherView.Cleanup", "Unregister Visibility callback failed", ex); }
            _visibilityCallbackToken = 0;
        }
        if (_backend is not null)
        {
            _backend.StateReceived -= Backend_StateReceived;
        }
        _ambientRunning = false;
        _compositionPrepared = false;
    }

    private static string T(string zh, string en)
    {
        var translated = LocalizationService.Get(en);
        if (!string.Equals(translated, en, StringComparison.Ordinal)) return translated;
        return LocalizationService.IsChinese ? zh : en;
    }

    private void InitializeControls()
    {
        Header.Title = T("一起听", "Listen Together");
        Header.Subtitle = T("和朋友实时同步播放同一首歌", "Sync playback with friends in real time");

        _deployGuideButton = new Button
        {
            Content = T("房间服务设置", "Room Server"),
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(14, 6, 14, 6),
            BorderThickness = new Thickness(0),
        };
        _deployGuideButton.Click += DeployGuide_Click;
        Header.Actions = _deployGuideButton;

        LoadPosterAssets();
        ApplyLocalizedStaticLabels();
        UpdateTabButtonStyles();
    }

    private static bool IsElementLive(FrameworkElement? el) =>
        el is not null && el.IsLoaded && el.XamlRoot is not null;

    private void PrepareCompositionVisuals()
    {
        if (_compositionPrepared || _isDisposed || !_isLoaded || XamlRoot is null) return;
        try
        {
            FrameworkElement[] translatable =
            [
                CreatePosterCard,
                JoinPosterCard,
                CreateAuroraBlob1,
                CreateAuroraBlob2,
                JoinCoreGlow,
                JoinWaveRing1,
                JoinWaveRing2,
                JoinWaveRing3,
            ];
            foreach (var el in translatable)
            {
                if (!IsElementLive(el)) continue;
                ElementCompositionPreview.SetIsTranslationEnabled(el, true);
                if (!_compositionSizeHooked)
                {
                    var captured = el;
                    captured.SizeChanged += (_, _) => UpdateVisualCenterPoint(captured);
                }
            }
            _compositionSizeHooked = true;

            // XAML keeps Opacity="1" so WinUI 3 always instantiates Composition visuals;
            // initialize resting hidden opacity on the Composition layer here.
            if (IsElementLive(CreateCardHoverOverlay)) ElementCompositionPreview.GetElementVisual(CreateCardHoverOverlay).Opacity = 0f;
            if (IsElementLive(JoinCardHoverOverlay)) ElementCompositionPreview.GetElementVisual(JoinCardHoverOverlay).Opacity = 0f;
            if (IsElementLive(JoinWaveRing1)) ElementCompositionPreview.GetElementVisual(JoinWaveRing1).Opacity = 0f;
            if (IsElementLive(JoinWaveRing2)) ElementCompositionPreview.GetElementVisual(JoinWaveRing2).Opacity = 0f;
            if (IsElementLive(JoinWaveRing3)) ElementCompositionPreview.GetElementVisual(JoinWaveRing3).Opacity = 0f;
            _compositionPrepared = true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("TogetherView.Composition", $"PrepareCompositionVisuals skipped: {ex.Message}", ex);
        }
    }

    private bool SafeSystemAnimationsEnabled()
    {
        try { return _uiSettings.AnimationsEnabled; }
        catch (Exception ex)
        {
            AppLogger.Warn("TogetherView.Anim", $"AnimationsEnabled query failed: {ex.Message}");
            return true;
        }
    }

    private static void UpdateVisualCenterPoint(FrameworkElement el)
    {
        if (!IsElementLive(el)) return;
        try
        {
            var w = el.ActualWidth > 0 ? el.ActualWidth : (double.IsNaN(el.Width) ? 0 : el.Width);
            var h = el.ActualHeight > 0 ? el.ActualHeight : (double.IsNaN(el.Height) ? 0 : el.Height);
            if (w <= 0 || h <= 0) return;
            var visual = ElementCompositionPreview.GetElementVisual(el);
            visual.CenterPoint = new Vector3((float)(w * 0.5), (float)(h * 0.5), 0f);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("TogetherView.Composition", $"UpdateVisualCenterPoint skipped: {ex.Message}", ex);
        }
    }

    private void LoadPosterAssets()
    {
        TryLoadPosterImage(CreateCardBgImage, "together_create_card.png");
        TryLoadPosterImage(JoinCardBgImage, "together_join_card.png");
    }

    private static void TryLoadPosterImage(Image target, string fileName)
    {
        try
        {
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", fileName);
            if (!System.IO.File.Exists(path)) return;
            var bmp = new BitmapImage
            {
                DecodePixelWidth = 960,
                UriSource = new Uri(path),
            };
            target.Source = bmp;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("TogetherView.PosterAsset", $"Skipped poster asset {fileName}: {ex.Message}");
        }
    }

    public void RefreshLocalization()
    {
        _lastQueueFingerprint = "";
        ApplyLocalizedStaticLabels();
        if (_state is { InRoom: true, Room: not null })
        {
            RenderRoom(_state, _state.Room);
        }
        else if (_state is not null)
        {
            RenderLobby(_state);
        }
    }

    private void ApplyLocalizedStaticLabels()
    {
        CreateCardTitle.Text = T("创建房间", "Create Room");
        CreateCardSubtitle.Text = T("创建私密空间，邀请好友同步听歌", "Create a private space and invite friends to listen together");
        CreateCardCtaButton.Content = T("立即创建", "Create Now");

        JoinCardTitle.Text = T("加入房间", "Join Room");
        JoinCardSubtitle.Text = T("输入邀请码、粘贴链接或发现附近", "Enter an invite code, paste a link, or discover nearby");
        JoinCardCtaButton.Content = T("立即加入", "Join Now");

        ScanLanPillText.Text = T("附近暂无房间 · 扫描局域网", "No nearby rooms · Scan LAN");
        FirewallHintText.Text = T(
            "首次创建或扫描局域网房间时，可能触发 Windows 防火墙提示，请允许 OpenJDK 访问专用网络",
            "First-time LAN room creation or scanning may prompt Windows Firewall — allow OpenJDK on Private networks");

        RoomNetworkBadge.Text = T("局域网 + 公网", "LAN + Public");
        CopyLinkButton.Content = T("复制邀请链接", "Copy Invite Link");
        ResetInviteButton.Content = T("重置邀请", "Reset Invite");
        TabQueueButton.Content = T("待播队列", "Queue");
        TabServerRadioButton.Content = T("服务器电台", "Server Radio");
        TabPublicRadioButton.Content = T("网络电台", "Internet Radio");
        AddTrackButton.Content = T("+ 添加歌曲", "+ Add Track");
        CustomRadioTitleBox.PlaceholderText = T("电台名称", "Station name");
        CustomRadioUrlBox.PlaceholderText = T("公开电台 URL (https://...)", "Public stream URL (https://...)");
        CustomRadioPlayButton.Content = T("切换", "Switch");
        PermissionsHeaderText.Text = T("权限管理", "Permissions");
        PresetRadioButton.Content = T("电台模式", "Radio");
        PresetPartyButton.Content = T("派对模式", "Party");
        PermMemberTabButton.Content = T("同服成员", "Members");
        PermGuestTabButton.Content = T("公网游客", "Guests");
        ReactionInputBox.PlaceholderText = T("发一条轻互动…", "Send a quick reaction...");
        ReactionSendButton.Content = T("发送", "Send");

        SetThemedToolTip(PrevTrackButton, T("上一首", "Previous"));
        SetThemedToolTip(PlayPauseButton, T("播放 / 暂停", "Play / Pause"));
        SetThemedToolTip(NextTrackButton, T("下一首", "Next"));
    }

    private static void SetThemedToolTip(FrameworkElement target, string text)
    {
        var dark = ThemedDialogs.IsAppDark;
        var tip = new ToolTip
        {
            Content = text,
            RequestedTheme = ThemedDialogs.CurrentAppTheme,
            Background = ThemedDialogs.SurfaceBrush(dark),
            BorderBrush = ThemedDialogs.SurfaceBorderBrush(dark),
            Foreground = ThemedDialogs.PrimaryTextBrush(dark),
        };
        ToolTipService.SetToolTip(target, tip);
    }

    public void SetUiActive(bool active)
    {
        if (_isDisposed) return;
        var changed = _uiActive != active;
        _uiActive = active;
        if (active && _isLoaded && Visibility == Visibility.Visible)
        {
            _poll.Start();
            ApplyPendingCoverIfNeeded();
            if (changed) _ = SafeRefreshAsync();
        }
        else
        {
            _refreshGeneration++;
            _poll.Stop();
            if (_lanScanActive)
            {
                _lanScanActive = false;
                _lanScanGeneration++;
                _ = SyncLanDiscoveryAsync(active: false);
            }
            ResetCardHoverVisual(CreatePosterCard, CreateCardHoverOverlay);
            ResetCardHoverVisual(JoinPosterCard, JoinCardHoverOverlay);
        }
        SyncAmbientAnimations(forceRestart: changed && active);
    }

    public void Configure(BackendClient backend)
    {
        if (_backend is not null)
        {
            _backend.StateReceived -= Backend_StateReceived;
        }
        _backend = backend;
        _backend.StateReceived += Backend_StateReceived;
    }

    private void Backend_StateReceived(BackendState state)
    {
        if (_isDisposed || string.IsNullOrWhiteSpace(state.CoverPath)) return;
        if (string.Equals(state.CoverPath, _pendingCoverPath, StringComparison.Ordinal)) return;
        _pendingCoverPath = state.CoverPath;
        if (!_isLoaded || !_uiActive) return;
        var path = state.CoverPath;
        try
        {
            _dispatcherQueue?.TryEnqueue(() =>
            {
                if (_isDisposed || !_isLoaded || !_uiActive || Visibility != Visibility.Visible) return;
                if (!string.Equals(_lastCoverPath, path, StringComparison.Ordinal))
                {
                    _lastCoverPath = path;
                    UpdateCurrentCover(path);
                }
            });
        }
        catch (Exception ex)
        {
            AppLogger.Warn("TogetherView.CoverDispatch", $"Enqueue skipped: {ex.Message}");
        }
    }

    private void ApplyPendingCoverIfNeeded()
    {
        if (_isDisposed || !_isLoaded || !_uiActive) return;
        if (!string.IsNullOrWhiteSpace(_pendingCoverPath) &&
            !string.Equals(_lastCoverPath, _pendingCoverPath, StringComparison.Ordinal))
        {
            _lastCoverPath = _pendingCoverPath;
            UpdateCurrentCover(_pendingCoverPath);
        }
    }

    private void UpdateCurrentCover(string path)
    {
        _ = LoadCurrentCoverAsync(path);
    }

    private async Task LoadCurrentCoverAsync(string path)
    {
        try
        {
            if (_isDisposed || !_isLoaded || !_uiActive) return;
            if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path))
            {
                CurrentCoverImage.Source = null;
                return;
            }
            var bmp = await ArtworkLoader.LoadAsync(path, 112);
            if (_isDisposed || !_isLoaded || !_uiActive) return;
            if (string.Equals(_lastCoverPath, path, StringComparison.Ordinal))
            {
                CurrentCoverImage.Source = bmp;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("TogetherView.UpdateCurrentCover", $"Cover load skipped: {ex.Message}");
        }
    }

    private async void TogetherView_Loaded(object sender, RoutedEventArgs e)
    {
        if (_isDisposed) return;
        try
        {
            _isLoaded = true;
            if (_visibilityCallbackToken == 0)
            {
                _visibilityCallbackToken = RegisterPropertyChangedCallback(VisibilityProperty, OnVisibilityPropertyChanged);
            }
            PrepareCompositionVisuals();
            ApplyPendingCoverIfNeeded();
            if (_uiActive && Visibility == Visibility.Visible) _poll.Start();
            SyncAmbientAnimations(forceRestart: true);
            await EnsureLoadedAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Error("TogetherView.Loaded", "Failed to initialize TogetherView", ex);
        }
    }

    private void TogetherView_Unloaded(object sender, RoutedEventArgs e)
    {
        _isLoaded = false;
        _refreshGeneration++;
        _poll.Stop();
        if (_visibilityCallbackToken != 0)
        {
            try { UnregisterPropertyChangedCallback(VisibilityProperty, _visibilityCallbackToken); }
            catch (Exception ex) { AppLogger.Warn("TogetherView.Unloaded", "Unregister Visibility callback failed", ex); }
            _visibilityCallbackToken = 0;
        }
        if (_lanScanActive)
        {
            _lanScanActive = false;
            _lanScanGeneration++;
            _ = SyncLanDiscoveryAsync(active: false);
        }
        ResetCardHoverVisual(CreatePosterCard, CreateCardHoverOverlay);
        ResetCardHoverVisual(JoinPosterCard, JoinCardHoverOverlay);
        SyncAmbientAnimations();
        _compositionPrepared = false;
    }

    private bool ShouldRunAmbientAnimations()
    {
        if (_isDisposed || !_isLoaded || !_uiActive || Visibility != Visibility.Visible || XamlRoot is null) return false;
        if (_dialogOpen) return false;
        if (_state is { InRoom: true, Room: not null }) return false;
        if (!SafeSystemAnimationsEnabled()) return false;
        return true;
    }

    private void SyncAmbientAnimations(bool forceRestart = false)
    {
        var inRoom = _state is { InRoom: true, Room: not null };
        var osAnim = SafeSystemAnimationsEnabled();
        var shouldRun = ShouldRunAmbientAnimations();
        if (shouldRun == _ambientRunning && !forceRestart) return;

        AppLogger.Diag(
            "TogetherView.Anim",
            $"Sync shouldRun={shouldRun} prev={_ambientRunning} force={forceRestart} loaded={_isLoaded} uiActive={_uiActive} vis={Visibility} dialog={_dialogOpen} inRoom={inRoom} osAnim={osAnim}");

        _ambientRunning = shouldRun;
        if (shouldRun)
        {
            StartAmbientCompositionAnimations();
        }
        else
        {
            StopAmbientCompositionAnimations();
        }
    }

    private void StartAmbientCompositionAnimations()
    {
        if (_isDisposed || !_isLoaded || XamlRoot is null) return;
        try
        {
            PrepareCompositionVisuals();
            UpdateVisualCenterPoint(CreatePosterCard);
            UpdateVisualCenterPoint(JoinPosterCard);
            UpdateVisualCenterPoint(CreateAuroraBlob1);
            UpdateVisualCenterPoint(CreateAuroraBlob2);
            UpdateVisualCenterPoint(JoinCoreGlow);
            UpdateVisualCenterPoint(JoinWaveRing1);
            UpdateVisualCenterPoint(JoinWaveRing2);
            UpdateVisualCenterPoint(JoinWaveRing3);

            var compositor = ElementCompositionPreview.GetElementVisual(this).Compositor;
            var easeInOut = compositor.CreateCubicBezierEasingFunction(new Vector2(0.42f, 0f), new Vector2(0.58f, 1f));
            var easeOut = compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));

            // Left card ("Create Room"): visibly flowing aurora glow drift + breathing (4.2s - 5.4s loop)
            StartBreathingBlob(
                compositor, easeInOut, CreateAuroraBlob1,
                scaleFrom: 0.96f, scaleTo: 1.24f, scaleSec: 4.4,
                offsetFrom: new Vector3(-38f, -26f, 0f), offsetTo: new Vector3(42f, 32f, 0f), offsetSec: 4.8,
                opacityFrom: 0.52f, opacityTo: 1.0f, opacitySec: 4.2);

            StartBreathingBlob(
                compositor, easeInOut, CreateAuroraBlob2,
                scaleFrom: 1.18f, scaleTo: 0.94f, scaleSec: 5.4,
                offsetFrom: new Vector3(36f, 28f, 0f), offsetTo: new Vector3(-42f, -24f, 0f), offsetSec: 5.2,
                opacityFrom: 0.48f, opacityTo: 0.96f, opacitySec: 4.9);

            // Right card ("Join Room"): 3 staggered concentric acoustic wave rings (3.3s loop) + core pulse
            StartWaveRing(compositor, easeOut, JoinWaveRing1, periodSec: 3.3, delaySec: 0.0, peakOpacity: 0.92f);
            StartWaveRing(compositor, easeOut, JoinWaveRing2, periodSec: 3.3, delaySec: 1.1, peakOpacity: 0.86f);
            StartWaveRing(compositor, easeOut, JoinWaveRing3, periodSec: 3.3, delaySec: 2.2, peakOpacity: 0.80f);

            StartBreathingBlob(
                compositor, easeInOut, JoinCoreGlow,
                scaleFrom: 0.90f, scaleTo: 1.18f, scaleSec: 3.3,
                offsetFrom: new Vector3(-10f, -8f, 0f), offsetTo: new Vector3(10f, 8f, 0f), offsetSec: 3.3,
                opacityFrom: 0.50f, opacityTo: 0.96f, opacitySec: 3.3);
        }
        catch (Exception ex)
        {
            _ambientRunning = false;
            AppLogger.Warn("TogetherView.Composition", $"StartAmbientCompositionAnimations skipped: {ex.Message}", ex);
        }
    }

    private static void StartBreathingBlob(
        Compositor compositor,
        CompositionEasingFunction ease,
        FrameworkElement element,
        float scaleFrom,
        float scaleTo,
        double scaleSec,
        Vector3 offsetFrom,
        Vector3 offsetTo,
        double offsetSec,
        float opacityFrom,
        float opacityTo,
        double opacitySec)
    {
        if (!IsElementLive(element)) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);

            var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
            scaleAnim.InsertKeyFrame(0f, new Vector3(scaleFrom, scaleFrom, 1f));
            scaleAnim.InsertKeyFrame(0.5f, new Vector3(scaleTo, scaleTo, 1f), ease);
            scaleAnim.InsertKeyFrame(1f, new Vector3(scaleFrom, scaleFrom, 1f), ease);
            scaleAnim.Duration = TimeSpan.FromSeconds(scaleSec);
            scaleAnim.IterationBehavior = AnimationIterationBehavior.Forever;
            visual.StartAnimation("Scale", scaleAnim);

            if (offsetFrom != offsetTo)
            {
                var transAnim = compositor.CreateVector3KeyFrameAnimation();
                transAnim.InsertKeyFrame(0f, offsetFrom);
                transAnim.InsertKeyFrame(0.5f, offsetTo, ease);
                transAnim.InsertKeyFrame(1f, offsetFrom, ease);
                transAnim.Duration = TimeSpan.FromSeconds(offsetSec);
                transAnim.IterationBehavior = AnimationIterationBehavior.Forever;
                visual.StartAnimation("Translation", transAnim);
            }

            var opAnim = compositor.CreateScalarKeyFrameAnimation();
            opAnim.InsertKeyFrame(0f, opacityFrom);
            opAnim.InsertKeyFrame(0.5f, opacityTo, ease);
            opAnim.InsertKeyFrame(1f, opacityFrom, ease);
            opAnim.Duration = TimeSpan.FromSeconds(opacitySec);
            opAnim.IterationBehavior = AnimationIterationBehavior.Forever;
            visual.StartAnimation("Opacity", opAnim);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("TogetherView.Composition", $"StartBreathingBlob skipped: {ex.Message}", ex);
        }
    }

    private static void StartWaveRing(
        Compositor compositor,
        CompositionEasingFunction easeOut,
        FrameworkElement ring,
        double periodSec,
        double delaySec,
        float peakOpacity)
    {
        if (!IsElementLive(ring)) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(ring);
            visual.Opacity = 0f;
            visual.Scale = new Vector3(0.75f, 0.75f, 1f);

            var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
            scaleAnim.InsertKeyFrame(0f, new Vector3(0.75f, 0.75f, 1f));
            scaleAnim.InsertKeyFrame(1f, new Vector3(1.38f, 1.38f, 1f), easeOut);
            scaleAnim.Duration = TimeSpan.FromSeconds(periodSec);
            scaleAnim.DelayTime = TimeSpan.FromSeconds(delaySec);
            scaleAnim.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            scaleAnim.IterationBehavior = AnimationIterationBehavior.Forever;
            visual.StartAnimation("Scale", scaleAnim);

            var opAnim = compositor.CreateScalarKeyFrameAnimation();
            opAnim.InsertKeyFrame(0f, 0f);
            opAnim.InsertKeyFrame(0.14f, peakOpacity, easeOut);
            opAnim.InsertKeyFrame(1f, 0f, easeOut);
            opAnim.Duration = TimeSpan.FromSeconds(periodSec);
            opAnim.DelayTime = TimeSpan.FromSeconds(delaySec);
            opAnim.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            opAnim.IterationBehavior = AnimationIterationBehavior.Forever;
            visual.StartAnimation("Opacity", opAnim);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("TogetherView.Composition", $"StartWaveRing skipped: {ex.Message}", ex);
        }
    }

    private void StopAmbientCompositionAnimations()
    {
        StopVisualAmbient(CreateAuroraBlob1, defaultOpacity: 0.72f);
        StopVisualAmbient(CreateAuroraBlob2, defaultOpacity: 0.68f);
        StopVisualAmbient(JoinCoreGlow, defaultOpacity: 0.62f);
        StopVisualAmbient(JoinWaveRing1, defaultOpacity: 0f);
        StopVisualAmbient(JoinWaveRing2, defaultOpacity: 0f);
        StopVisualAmbient(JoinWaveRing3, defaultOpacity: 0f);
    }

    private static void StopVisualAmbient(FrameworkElement el, float defaultOpacity)
    {
        if (!IsElementLive(el)) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(el);
            visual.StopAnimation("Scale");
            visual.StopAnimation("Translation");
            visual.StopAnimation("Opacity");
            visual.Scale = Vector3.One;
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            visual.Opacity = defaultOpacity;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("TogetherView.Composition", $"StopVisualAmbient skipped: {ex.Message}", ex);
        }
    }

    private async Task SyncLanDiscoveryAsync(bool active)
    {
        if (_backend is null) return;
        try
        {
            await _backend.TogetherSetDiscoveryAsync(active);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("TogetherView.Discovery", $"Discovery toggle skipped: {ex.Message}");
        }
    }

    private async void Poll_Tick(object? sender, object e)
    {
        await SafeRefreshAsync();
    }

    public async Task EnsureLoadedAsync()
    {
        if (_backend is null) return;
        await SafeRefreshAsync();
    }

    private async Task SafeRefreshAsync()
    {
        if (_backend is null || _polling || _isDisposed || !_isLoaded || !_uiActive || Visibility != Visibility.Visible) return;
        _polling = true;
        var gen = _refreshGeneration;
        try
        {
            var payload = await _backend.RequestTogetherStateAsync();
            if (_isDisposed || !_isLoaded || !_uiActive || Visibility != Visibility.Visible || gen != _refreshGeneration) return;
            Render(payload);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("TogetherView.Refresh", $"Poll failed: {ex.Message}");
        }
        finally
        {
            _polling = false;
        }
    }

    private void Render(TogetherPayload state)
    {
        _state = state;
        var inRoom = state.InRoom && state.Room is not null;

        LobbyScroll.Visibility = inRoom ? Visibility.Collapsed : Visibility.Visible;
        RoomRoot.Visibility = inRoom ? Visibility.Visible : Visibility.Collapsed;
        if (_deployGuideButton is not null)
        {
            _deployGuideButton.Visibility = !inRoom ? Visibility.Visible : Visibility.Collapsed;
        }

        if (!inRoom)
        {
            _radiosLoaded = false;
            RenderLobby(state);
            SyncAmbientAnimations();
            return;
        }

        _lanScanActive = false;
        _lanScanGeneration++;
        SyncAmbientAnimations();
        RenderRoom(state, state.Room!);
    }

    private void RenderLobby(TogetherPayload state)
    {
        CreateCardCtaButton.IsEnabled = !state.Busy;
        JoinCardCtaButton.IsEnabled = !state.Busy;
        ScanLanPillButton.IsEnabled = !state.Busy;

        var discoveredCount = state.DiscoveredLanRooms.Count;
        var scanning = _lanScanActive || state.Discovering;
        if (discoveredCount > 0)
        {
            _lanScanTimedOut = false;
            ScanLanPillText.Text = T($"发现 {discoveredCount} 个附近房间 · 点击加入", $"Found {discoveredCount} nearby rooms · Click to join");
            ScanLanPillIcon.Foreground = (Brush)Application.Current.Resources["AccentBrush"];
        }
        else if (scanning)
        {
            ScanLanPillText.Text = T("正在扫描局域网房间…", "Scanning LAN rooms...");
            ScanLanPillIcon.Foreground = (Brush)Application.Current.Resources["AccentBrush"];
        }
        else
        {
            ScanLanPillText.Text = _lanScanTimedOut
                ? T("附近暂无房间 · 点击扫描", "No nearby rooms · Click to scan")
                : T("附近暂无房间 · 扫描局域网", "No nearby rooms · Scan LAN");
            ScanLanPillIcon.Foreground = (Brush)Application.Current.Resources["MutedBrush"];
        }

        var statusMsg = string.IsNullOrWhiteSpace(state.Error) ? state.Status : state.Error;
        if (string.IsNullOrWhiteSpace(statusMsg))
        {
            LobbyStatusText.Visibility = Visibility.Collapsed;
            LobbyStatusText.Text = "";
        }
        else
        {
            LobbyStatusText.Visibility = Visibility.Visible;
            LobbyStatusText.Text = statusMsg;
            LobbyStatusText.Foreground = string.IsNullOrWhiteSpace(state.Error)
                ? (Brush)Application.Current.Resources["AccentBrush"]
                : (Brush)Application.Current.Resources["DangerBrush"];
        }
    }

    private void ResetCardHoverVisual(FrameworkElement card, Border overlay)
    {
        try
        {
            if (IsElementLive(card))
            {
                var cardVis = ElementCompositionPreview.GetElementVisual(card);
                cardVis.StopAnimation("Translation");
                cardVis.StopAnimation("Scale");
                cardVis.Properties.InsertVector3("Translation", Vector3.Zero);
                cardVis.Scale = Vector3.One;
            }
            if (IsElementLive(overlay))
            {
                var ovVis = ElementCompositionPreview.GetElementVisual(overlay);
                ovVis.StopAnimation("Opacity");
                ovVis.Opacity = 0f;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("TogetherView.Composition", $"ResetCardHoverVisual skipped: {ex.Message}", ex);
        }
    }

    private void AnimateCardHover(
        FrameworkElement card,
        Border overlay,
        float targetTranslateY,
        float targetScale,
        float targetOverlayOpacity,
        int durationMs)
    {
        if (_isDisposed || !_isLoaded || !_uiActive || !IsElementLive(card) || !IsElementLive(overlay)) return;
        try
        {
            PrepareCompositionVisuals();
            UpdateVisualCenterPoint(card);

            var cardVis = ElementCompositionPreview.GetElementVisual(card);
            var ovVis = ElementCompositionPreview.GetElementVisual(overlay);

            if (!SafeSystemAnimationsEnabled())
            {
                cardVis.Properties.InsertVector3("Translation", new Vector3(0f, targetTranslateY, 0f));
                cardVis.Scale = new Vector3(targetScale, targetScale, 1f);
                ovVis.Opacity = targetOverlayOpacity;
                return;
            }

            var compositor = cardVis.Compositor;
            var duration = TimeSpan.FromMilliseconds(durationMs);
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));

            var transAnim = compositor.CreateVector3KeyFrameAnimation();
            transAnim.InsertKeyFrame(1f, new Vector3(0f, targetTranslateY, 0f), ease);
            transAnim.Duration = duration;
            cardVis.StartAnimation("Translation", transAnim);

            var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
            scaleAnim.InsertKeyFrame(1f, new Vector3(targetScale, targetScale, 1f), ease);
            scaleAnim.Duration = duration;
            cardVis.StartAnimation("Scale", scaleAnim);

            var opAnim = compositor.CreateScalarKeyFrameAnimation();
            opAnim.InsertKeyFrame(1f, targetOverlayOpacity, ease);
            opAnim.Duration = duration;
            ovVis.StartAnimation("Opacity", opAnim);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("TogetherView.Composition", $"AnimateCardHover skipped: {ex.Message}", ex);
        }
    }

    private void CreateCard_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        AnimateCardHover(CreatePosterCard, CreateCardHoverOverlay, -4.0f, 1.014f, 1.0f, 160);
    }

    private void CreateCard_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        AnimateCardHover(CreatePosterCard, CreateCardHoverOverlay, 0.0f, 1.0f, 0.0f, 200);
    }

    private void CreateCard_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        AnimateCardHover(CreatePosterCard, CreateCardHoverOverlay, -1.0f, 0.992f, 0.85f, 80);
    }

    private async void CreateCard_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        AnimateCardHover(CreatePosterCard, CreateCardHoverOverlay, -4.0f, 1.014f, 1.0f, 140);
        if (e.Handled) return;
        await ThemedDialogs.RunSafeAsync(ShowCreateRoomDialogAsync, "TogetherView.CreateCard");
    }

    private async void CreateCardCta_Click(object sender, RoutedEventArgs e)
    {
        await ThemedDialogs.RunSafeAsync(ShowCreateRoomDialogAsync, "TogetherView.CreateCardCta");
    }

    private void JoinCard_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        AnimateCardHover(JoinPosterCard, JoinCardHoverOverlay, -4.0f, 1.014f, 1.0f, 160);
    }

    private void JoinCard_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        AnimateCardHover(JoinPosterCard, JoinCardHoverOverlay, 0.0f, 1.0f, 0.0f, 200);
    }

    private void JoinCard_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        AnimateCardHover(JoinPosterCard, JoinCardHoverOverlay, -1.0f, 0.992f, 0.85f, 80);
    }

    private async void JoinCard_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        AnimateCardHover(JoinPosterCard, JoinCardHoverOverlay, -4.0f, 1.014f, 1.0f, 140);
        if (e.Handled) return;
        await ThemedDialogs.RunSafeAsync(ShowJoinRoomDialogAsync, "TogetherView.JoinCard");
    }

    private async void JoinCardCta_Click(object sender, RoutedEventArgs e)
    {
        await ThemedDialogs.RunSafeAsync(ShowJoinRoomDialogAsync, "TogetherView.JoinCardCta");
    }

    private async void ScanLanPill_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null) return;
        try
        {
            if (_state is not null && _state.DiscoveredLanRooms.Count > 0)
            {
                await ShowJoinRoomDialogAsync();
                return;
            }
            var gen = ++_lanScanGeneration;
            _lanScanActive = true;
            _lanScanTimedOut = false;
            ScanLanPillText.Text = T("正在扫描局域网房间…", "Scanning LAN rooms...");
            ScanLanPillIcon.Foreground = (Brush)Application.Current.Resources["AccentBrush"];
            var payload = await _backend.TogetherSetDiscoveryAsync(true);
            Render(payload);
            _ = EndLanScanAfterTimeoutAsync(gen);
        }
        catch (Exception ex)
        {
            _lanScanActive = false;
            AppLogger.Error("TogetherView.ScanLan", "Failed starting LAN scan", ex);
        }
    }

    private async Task EndLanScanAfterTimeoutAsync(int scanGen)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(6.5));
            if (scanGen != _lanScanGeneration || !_lanScanActive) return;
            if (_state is { InRoom: true, Room: not null }) return;
            if ((_state?.DiscoveredLanRooms.Count ?? 0) > 0) return;

            _lanScanActive = false;
            _lanScanTimedOut = true;
            await SyncLanDiscoveryAsync(active: false);
            if (scanGen == _lanScanGeneration && _state is not null && !_state.InRoom)
            {
                ScanLanPillText.Text = T("附近暂无房间 · 点击扫描", "No nearby rooms · Click to scan");
                ScanLanPillIcon.Foreground = (Brush)Application.Current.Resources["MutedBrush"];
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("TogetherView.ScanTimeout", $"LAN scan timeout cleanup skipped: {ex.Message}");
        }
    }

    private void RenderRoom(TogetherPayload state, TogetherRoomSnapshotDto room)
    {
        RoomNameText.Text = room.Name;
        var isLanRoom = string.Equals(state.RoomMode, "lan", StringComparison.OrdinalIgnoreCase)
            || string.Equals(room.Mode, "lan", StringComparison.OrdinalIgnoreCase);
        var lanAddr = !string.IsNullOrWhiteSpace(room.LanAddress) ? room.LanAddress : state.ActiveLanAddress;
        RoomNetworkBadge.Text = isLanRoom
            ? (string.IsNullOrWhiteSpace(lanAddr) ? T("局域网直连", "LAN Direct") : T($"局域网直连 · {lanAddr}", $"LAN Direct · {lanAddr}"))
            : T("公网房间", "Public Room");
        PermGuestTabButton.Content = isLanRoom ? T("局域网访客", "LAN Guests") : T("公网游客", "Guests");
        RoomStatusBanner.Text = string.IsNullOrWhiteSpace(state.Error) ? state.Status : state.Error;
        RoomStatusBanner.Foreground = string.IsNullOrWhiteSpace(state.Error)
            ? (Brush)Application.Current.Resources["AccentBrush"]
            : (Brush)Application.Current.Resources["DangerBrush"];

        // Top action buttons
        var hasCode = room.Invite is not null && !string.IsNullOrWhiteSpace(room.Invite.InviteCode);
        var hasLink = room.Invite is not null && !string.IsNullOrWhiteSpace(room.Invite.InviteUrl);
        CopyCodeButton.Visibility = hasCode ? Visibility.Visible : Visibility.Collapsed;
        if (hasCode) CopyCodeButton.Content = T($"邀请码 {room.Invite!.InviteCode}", $"Code {room.Invite!.InviteCode}");
        CopyLinkButton.Visibility = hasLink ? Visibility.Visible : Visibility.Collapsed;
        ResetInviteButton.Visibility = room.IsHost ? Visibility.Visible : Visibility.Collapsed;
        LeaveOrDissolveButton.Content = room.IsHost ? T("解散房间", "Dissolve Room") : T("退出房间", "Leave Room");
        LeaveOrDissolveButton.Foreground = (Brush)Application.Current.Resources["DangerBrush"];

        // Current playback card
        var pb = room.Playback;
        var cur = pb.CurrentTrack;
        CurrentTrackTitle.Text = cur is null ? T("房主尚未开始播放", "Nothing playing yet") : cur.Title;
        CurrentTrackArtist.Text = cur is null
            ? T("点击「+ 添加歌曲」或切换电台开始一起听", "Add a track or switch to a radio station")
            : (cur.SourceType == "public_radio" || cur.SourceType == "subsonic_radio")
                ? T($"电台 · {cur.AddedByName}", $"Radio · {cur.AddedByName}")
                : $"{cur.Artist} · {FormatTime(pb.PositionMs)} / {FormatTime(cur.DurationMs)}";

        var syncLabel = state.SyncStatus switch
        {
            "buffering" => T("缓冲中", "Buffering"),
            "reconnecting" => T("重连中…", "Reconnecting..."),
            _ => state.RttMs > 0 ? T($"已同步 · {state.RttMs}ms", $"Synced · {state.RttMs}ms") : T("已同步", "Synced"),
        };
        SyncBadgeText.Text = syncLabel;
        SyncBadgeText.Foreground = state.SyncStatus == "reconnecting"
            ? (Brush)Application.Current.Resources["DangerBrush"]
            : (Brush)Application.Current.Resources["OkBrush"];

        PlayPauseIcon.Glyph = pb.Playing ? "\uE769" : "\uE768";
        PlayPauseButton.IsEnabled = room.CanControlPlayback;
        PrevTrackButton.IsEnabled = room.CanSkipTrack;
        NextTrackButton.IsEnabled = room.CanSkipTrack;

        // Tabs & Add Track button (strict guest boundaries!)
        AddTrackButton.Visibility = room.CanAddOwnTracks ? Visibility.Visible : Visibility.Collapsed;
        TabServerRadioButton.Visibility = room.IsGuest ? Visibility.Collapsed : Visibility.Visible;
        TabPublicRadioButton.Visibility = room.IsGuest ? Visibility.Collapsed : Visibility.Visible;
        if (room.IsGuest && _activeLeftTab != LeftTab.Queue)
        {
            _activeLeftTab = LeftTab.Queue;
            UpdateTabButtonStyles();
        }
        CustomRadioBar.Visibility = room.CanSwitchRadio ? Visibility.Visible : Visibility.Collapsed;

        RenderQueue(room);
        RenderMembers(state, room);
        RenderPermissions(room);
        RenderReactions(state, room);

        if (!_radiosLoaded && !room.IsGuest && _activeLeftTab != LeftTab.Queue)
        {
            _ = LoadRadiosAsync();
        }
    }

    private void RenderQueue(TogetherRoomSnapshotDto room)
    {
        var fp = new System.Text.StringBuilder(256);
        fp.Append(room.CanAddOwnTracks).Append('|')
          .Append(room.CanSkipTrack).Append('|')
          .Append(room.CanManageQueue).Append('|')
          .Append(room.Playback.CurrentIndex).Append('|')
          .Append(room.Playback.CurrentTrack?.Id).Append('|')
          .Append(room.HostMemberId).Append('|')
          .Append(room.Queue.Count);
        for (var i = 0; i < room.Queue.Count; i++)
        {
            var tr = room.Queue[i];
            fp.Append('\n').Append(tr.Id).Append('\t').Append(tr.Title).Append('\t')
              .Append(tr.Artist).Append('\t').Append(tr.DurationMs).Append('\t')
              .Append(tr.AddedByMemberId).Append('\t').Append(tr.AddedByName);
        }
        var nextFingerprint = fp.ToString();
        if (string.Equals(nextFingerprint, _lastQueueFingerprint, StringComparison.Ordinal)) return;
        _lastQueueFingerprint = nextFingerprint;

        if (_emptyQueueText is null)
        {
            _emptyQueueText = new TextBlock
            {
                FontSize = 12.5,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                Margin = new Thickness(6, 12, 6, 12),
                TextWrapping = TextWrapping.Wrap,
            };
            QueueListPanel.Children.Add(_emptyQueueText);
        }

        if (room.Queue.Count == 0)
        {
            _emptyQueueText.Text = room.CanAddOwnTracks
                ? T("待播队列为空，点击右上角「+ 添加歌曲」从你的曲库点歌。", "Queue is empty. Click '+ Add Track' to add songs.")
                : T("待播队列为空，等待房主或有权限的成员点歌。", "Queue is empty. Waiting for host to add tracks.");
            _emptyQueueText.Visibility = Visibility.Visible;
            for (var i = _queueRows.Count - 1; i >= 0; i--)
            {
                QueueListPanel.Children.Remove(_queueRows[i].Divider);
                QueueListPanel.Children.Remove(_queueRows[i].Row);
                _queueRows.RemoveAt(i);
            }
            return;
        }

        _emptyQueueText.Visibility = Visibility.Collapsed;
        var accentBrush = (Brush)Application.Current.Resources["AccentBrush"];
        var mutedBrush = (Brush)Application.Current.Resources["MutedBrush"];
        var textBrush = (Brush)Application.Current.Resources["TextBrush"];

        while (_queueRows.Count > room.Queue.Count)
        {
            var last = _queueRows[^1];
            QueueListPanel.Children.Remove(last.Divider);
            QueueListPanel.Children.Remove(last.Row);
            _queueRows.RemoveAt(_queueRows.Count - 1);
        }

        for (var i = 0; i < room.Queue.Count; i++)
        {
            var tr = room.Queue[i];
            var isCurrent = room.Playback.CurrentIndex == i && room.Playback.CurrentTrack?.Id == tr.Id;
            QueueRowSlot slot;
            if (i < _queueRows.Count)
            {
                slot = _queueRows[i];
            }
            else
            {
                slot = CreateQueueRowSlot();
                _queueRows.Add(slot);
                QueueListPanel.Children.Add(slot.Row);
                QueueListPanel.Children.Add(slot.Divider);
            }

            slot.Index = i;
            slot.NumText.Text = isCurrent ? "▶" : (i + 1).ToString();
            slot.NumText.Foreground = isCurrent ? accentBrush : mutedBrush;

            slot.TitleText.Text = tr.Title;
            slot.TitleText.FontWeight = isCurrent ? FontWeights.SemiBold : FontWeights.Normal;
            slot.TitleText.Foreground = isCurrent ? accentBrush : textBrush;

            var hasArtist = !string.IsNullOrWhiteSpace(tr.Artist);
            slot.ArtistText.Text = hasArtist ? tr.Artist : "";
            slot.ArtistText.Visibility = hasArtist ? Visibility.Visible : Visibility.Collapsed;

            slot.RequesterText.Text = tr.AddedByMemberId == room.HostMemberId
                ? T("房主", "Host")
                : (string.IsNullOrWhiteSpace(tr.AddedByName) ? T("成员", "Member") : tr.AddedByName);
            slot.DurationText.Text = FormatTime(tr.DurationMs);

            slot.PlayBtn.Visibility = (room.CanSkipTrack && !isCurrent) ? Visibility.Visible : Visibility.Collapsed;
            slot.DelBtn.Visibility = room.CanManageQueue ? Visibility.Visible : Visibility.Collapsed;
            slot.Divider.Visibility = (i < room.Queue.Count - 1) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private QueueRowSlot CreateQueueRowSlot()
    {
        var rowGrid = new Grid { ColumnSpacing = 10, Padding = new Thickness(6, 8, 6, 8) };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var numText = new TextBlock
        {
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        Grid.SetColumn(numText, 0);
        rowGrid.Children.Add(numText);

        var titleText = new TextBlock
        {
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };
        var artistText = new TextBlock
        {
            FontSize = 11.5,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };
        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        titleStack.Children.Add(titleText);
        titleStack.Children.Add(artistText);
        Grid.SetColumn(titleStack, 1);
        rowGrid.Children.Add(titleStack);

        var requesterText = new TextBlock
        {
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
        };
        var badge = new Border
        {
            Background = (Brush)Application.Current.Resources["FieldBrush"],
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(7, 2, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = requesterText,
        };
        Grid.SetColumn(badge, 2);
        rowGrid.Children.Add(badge);

        var durText = new TextBlock
        {
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 38,
            TextAlignment = TextAlignment.Right,
        };
        Grid.SetColumn(durText, 3);
        rowGrid.Children.Add(durText);

        var playBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE768", FontSize = 11 },
            Padding = new Thickness(6, 4, 6, 4),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
            BorderThickness = new Thickness(0),
        };
        SetThemedToolTip(playBtn, T("立即播放", "Play now"));

        var delBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE74D", FontSize = 11 },
            Padding = new Thickness(6, 4, 6, 4),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
            BorderThickness = new Thickness(0),
        };
        SetThemedToolTip(delBtn, T("从队列移除", "Remove from queue"));

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(playBtn);
        actions.Children.Add(delBtn);
        Grid.SetColumn(actions, 4);
        rowGrid.Children.Add(actions);

        var divider = new Border
        {
            Height = 1,
            Background = (Brush)Application.Current.Resources["SongRowDividerBrush"],
            Margin = new Thickness(6, 0, 6, 0),
        };

        var slot = new QueueRowSlot
        {
            Row = rowGrid,
            NumText = numText,
            TitleText = titleText,
            ArtistText = artistText,
            RequesterText = requesterText,
            DurationText = durText,
            PlayBtn = playBtn,
            DelBtn = delBtn,
            Divider = divider,
        };
        playBtn.Click += async (_, _) => await RunActionAsync(() => _backend!.TogetherControlAsync("index", index: slot.Index));
        delBtn.Click += async (_, _) => await RunActionAsync(() => _backend!.TogetherRemoveTrackAsync(slot.Index));
        return slot;
    }

    private void RenderMembers(TogetherPayload state, TogetherRoomSnapshotDto room)
    {
        var headerText = room.MaxMembers > 0
            ? T($"在线成员 ({room.Members.Count}/{room.MaxMembers})", $"Online Members ({room.Members.Count}/{room.MaxMembers})")
            : T($"在线成员 ({room.Members.Count})", $"Online Members ({room.Members.Count})");
        if (!string.Equals(MembersHeaderText.Text, headerText, StringComparison.Ordinal))
        {
            MembersHeaderText.Text = headerText;
        }

        var activeIds = new HashSet<string>(room.Members.Count, StringComparer.Ordinal);
        for (var i = 0; i < room.Members.Count; i++) activeIds.Add(room.Members[i].Id);

        List<string>? toRemove = null;
        foreach (var id in _memberRows.Keys)
        {
            if (!activeIds.Contains(id))
            {
                toRemove ??= new List<string>();
                toRemove.Add(id);
            }
        }
        if (toRemove is not null)
        {
            foreach (var id in toRemove)
            {
                var removed = _memberRows[id];
                _memberRows.Remove(id);
                MembersListPanel.Children.Remove(removed.Row);
            }
        }

        var transferText = T("转交房主", "Transfer Host");
        var kickText = T("踢出房间", "Kick Member");

        for (var i = 0; i < room.Members.Count; i++)
        {
            var member = room.Members[i];
            var isSelf = member.Id == room.Self.Id;
            if (!_memberRows.TryGetValue(member.Id, out var slot))
            {
                slot = CreateMemberRowSlot(member.Id);
                _memberRows[member.Id] = slot;
                if (i <= MembersListPanel.Children.Count) MembersListPanel.Children.Insert(i, slot.Row);
                else MembersListPanel.Children.Add(slot.Row);
            }
            else if (i < MembersListPanel.Children.Count && !ReferenceEquals(MembersListPanel.Children[i], slot.Row))
            {
                MembersListPanel.Children.Remove(slot.Row);
                MembersListPanel.Children.Insert(Math.Min(i, MembersListPanel.Children.Count), slot.Row);
            }

            var initial = string.IsNullOrWhiteSpace(member.Nickname) ? "?" : member.Nickname.Substring(0, 1).ToUpperInvariant();
            if (!string.Equals(slot.InitialText.Text, initial, StringComparison.Ordinal)) slot.InitialText.Text = initial;
            var targetOpacity = member.Online ? 1.0 : 0.55;
            if (Math.Abs(slot.Avatar.Opacity - targetOpacity) > 0.01) slot.Avatar.Opacity = targetOpacity;

            var nameDisplay = isSelf ? $"{member.Nickname} ({T("我", "You")})" : member.Nickname;
            if (!string.Equals(slot.NameText.Text, nameDisplay, StringComparison.Ordinal)) slot.NameText.Text = nameDisplay;
            var targetWeight = isSelf ? FontWeights.SemiBold : FontWeights.Normal;
            if (slot.NameText.FontWeight.Weight != targetWeight.Weight) slot.NameText.FontWeight = targetWeight;

            var roleBadge = member.Role switch
            {
                "host" => T("房主", "Host") + " · " + (member.Network == "lan" ? T("内网", "LAN") : T("公网", "Public")),
                "member" => T("同服", "Member") + " · " + (member.Network == "lan" ? T("内网", "LAN") : T("公网", "Public")),
                _ => T("游客", "Guest") + " · " + (member.Network == "lan" ? T("内网", "LAN") : T("公网", "Public")),
            };
            var latencyPart = isSelf && state.RttMs > 0 ? $" · {state.RttMs}ms" : "";
            var metaDisplay = roleBadge + latencyPart;
            if (!string.Equals(slot.MetaText.Text, metaDisplay, StringComparison.Ordinal)) slot.MetaText.Text = metaDisplay;

            var canManageMember = room.IsHost && !isSelf;
            slot.MoreBtn.Visibility = canManageMember ? Visibility.Visible : Visibility.Collapsed;
            slot.TransferItem.Visibility = member.Role == "member" ? Visibility.Visible : Visibility.Collapsed;
            if (!string.Equals(slot.TransferItem.Text, transferText, StringComparison.Ordinal)) slot.TransferItem.Text = transferText;
            if (!string.Equals(slot.KickItem.Text, kickText, StringComparison.Ordinal)) slot.KickItem.Text = kickText;
        }
    }

    private MemberRowSlot CreateMemberRowSlot(string memberId)
    {
        var color = AvatarPalette[(uint)memberId.GetHashCode() % (uint)AvatarPalette.Length];
        var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(2, 3, 2, 3) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var initialText = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var avatar = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(color),
            Child = initialText,
        };
        Grid.SetColumn(avatar, 0);
        row.Children.Add(avatar);

        var nameText = new TextBlock
        {
            FontSize = 12.5,
            Foreground = (Brush)Application.Current.Resources["TextBrush"],
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };
        var metaText = new TextBlock
        {
            FontSize = 11,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
        };
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        info.Children.Add(nameText);
        info.Children.Add(metaText);
        Grid.SetColumn(info, 1);
        row.Children.Add(info);

        var moreBtn = new Button
        {
            Content = new FontIcon { Glyph = "\uE712", FontSize = 12 },
            Padding = new Thickness(6, 4, 6, 4),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
            BorderThickness = new Thickness(0),
        };
        var flyout = new MenuFlyout();
        var transferItem = new MenuFlyoutItem { Text = T("转交房主", "Transfer Host") };
        transferItem.Click += async (_, _) => await RunActionAsync(() => _backend!.TogetherTransferHostAsync(memberId));
        flyout.Items.Add(transferItem);
        var kickItem = new MenuFlyoutItem { Text = T("踢出房间", "Kick Member") };
        kickItem.Click += async (_, _) => await RunActionAsync(() => _backend!.TogetherKickAsync(memberId));
        flyout.Items.Add(kickItem);
        ThemedDialogs.ApplyFlyoutTheme(flyout);
        moreBtn.Flyout = flyout;
        Grid.SetColumn(moreBtn, 2);
        row.Children.Add(moreBtn);

        return new MemberRowSlot
        {
            MemberId = memberId,
            Row = row,
            Avatar = avatar,
            InitialText = initialText,
            NameText = nameText,
            MetaText = metaText,
            MoreBtn = moreBtn,
            TransferItem = transferItem,
            KickItem = kickItem,
        };
    }

    private void RenderPermissions(TogetherRoomSnapshotDto room)
    {
        PresetButtonsPanel.Visibility = room.IsHost ? Visibility.Visible : Visibility.Collapsed;
        PermTargetTabs.Visibility = room.IsHost ? Visibility.Visible : Visibility.Collapsed;

        // Highlight active preset button
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var onAccent = (Brush)Application.Current.Resources["OnAccentBrush"];
        var field = (Brush)Application.Current.Resources["FieldBrush"];
        var text = (Brush)Application.Current.Resources["TextBrush"];

        var isRadioPreset = string.Equals(room.Permissions.Preset, "radio", StringComparison.OrdinalIgnoreCase);
        var isPartyPreset = string.Equals(room.Permissions.Preset, "party", StringComparison.OrdinalIgnoreCase);
        PresetRadioButton.Background = isRadioPreset ? accent : field;
        PresetRadioButton.Foreground = isRadioPreset ? onAccent : text;
        PresetPartyButton.Background = isPartyPreset ? accent : field;
        PresetPartyButton.Foreground = isPartyPreset ? onAccent : text;

        PermMemberTabButton.Background = !_editingGuestPerms ? accent : field;
        PermMemberTabButton.Foreground = !_editingGuestPerms ? onAccent : text;
        PermGuestTabButton.Background = _editingGuestPerms ? accent : field;
        PermGuestTabButton.Foreground = _editingGuestPerms ? onAccent : text;

        var showGuest = room.IsHost ? _editingGuestPerms : room.IsGuest;
        _permShowGuest = showGuest;
        var perms = showGuest ? room.Permissions.Guest : room.Permissions.Member;

        EnsurePermissionRowsBuilt();
        _suppressPermissionToggle = true;
        try
        {
            UpdatePermRow(0, T("控制播放（播放/暂停/进度）", "Control playback"), perms.ControlPlayback, room.IsHost);
            UpdatePermRow(1, T("切换歌曲", "Skip tracks"), perms.SkipTrack, room.IsHost);
            UpdatePermRow(2, T("添加自己账号歌曲", "Add own tracks"), !showGuest && perms.AddOwnTracks, room.IsHost && !showGuest);
            UpdatePermRow(3, T("管理全部队列", "Manage queue"), !showGuest && perms.ManageQueue, room.IsHost && !showGuest);
            UpdatePermRow(4, T("切换电台", "Switch radio"), !showGuest && perms.SwitchRadio, room.IsHost && !showGuest);
            UpdatePermRow(5, T("轻互动聊天", "Chat & reactions"), perms.ChatReaction, room.IsHost);
            UpdatePermRow(6, T("分享邀请", "Share invite"), perms.ShareInvite, room.IsHost);
        }
        finally
        {
            _suppressPermissionToggle = false;
        }
    }

    private void EnsurePermissionRowsBuilt()
    {
        if (_permRows is not null) return;
        Action<bool>[] handlers =
        [
            v => UpdateSinglePerm(_permShowGuest, p => p.ControlPlayback = v),
            v => UpdateSinglePerm(_permShowGuest, p => p.SkipTrack = v),
            v => UpdateSinglePerm(false, p => p.AddOwnTracks = v),
            v => UpdateSinglePerm(false, p => p.ManageQueue = v),
            v => UpdateSinglePerm(false, p => p.SwitchRadio = v),
            v => UpdateSinglePerm(_permShowGuest, p => p.ChatReaction = v),
            v => UpdateSinglePerm(_permShowGuest, p => p.ShareInvite = v),
        ];
        _permRows = new PermRowSlot[handlers.Length];
        for (var i = 0; i < handlers.Length; i++)
        {
            var onChanged = handlers[i];
            var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var txt = new TextBlock
            {
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["TextBrush"],
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(txt, 0);
            row.Children.Add(txt);

            var toggle = new ToggleSwitch
            {
                OnContent = "",
                OffContent = "",
                MinWidth = 0,
                VerticalAlignment = VerticalAlignment.Center,
            };
            toggle.Toggled += (_, _) =>
            {
                if (_suppressPermissionToggle) return;
                onChanged(toggle.IsOn);
            };
            Grid.SetColumn(toggle, 1);
            row.Children.Add(toggle);

            PermissionsListPanel.Children.Add(row);
            _permRows[i] = new PermRowSlot { Row = row, LabelText = txt, Toggle = toggle };
        }
    }

    private void UpdatePermRow(int index, string label, bool value, bool editable)
    {
        if (_permRows is null || index < 0 || index >= _permRows.Length) return;
        var slot = _permRows[index];
        if (!string.Equals(slot.LabelText.Text, label, StringComparison.Ordinal)) slot.LabelText.Text = label;
        var targetOpacity = editable || value ? 1.0 : 0.6;
        if (Math.Abs(slot.LabelText.Opacity - targetOpacity) > 0.01) slot.LabelText.Opacity = targetOpacity;
        if (slot.Toggle.IsEnabled != editable) slot.Toggle.IsEnabled = editable;
        if (slot.Toggle.IsOn != value) slot.Toggle.IsOn = value;
    }

    private void UpdateSinglePerm(bool forGuest, Action<TogetherRolePermissionsDto> mutate)
    {
        if (_backend is null || _state?.Room is null || !_state.Room.IsHost) return;
        var memberCopy = _state.Room.Permissions.Member.Clone();
        var guestCopy = _state.Room.Permissions.Guest.Clone();
        if (forGuest) mutate(guestCopy);
        else mutate(memberCopy);
        _ = RunActionAsync(() => _backend.TogetherSetPermissionsAsync(null, memberCopy, guestCopy));
    }

    private void RenderReactions(TogetherPayload state, TogetherRoomSnapshotDto room)
    {
        var canReact = room.CanChatReaction;
        ReactThumbButton.IsEnabled = canReact;
        ReactHeartButton.IsEnabled = canReact;
        ReactFireButton.IsEnabled = canReact;
        ReactClapButton.IsEnabled = canReact;
        ReactionInputBox.IsEnabled = canReact;
        ReactionSendButton.IsEnabled = canReact;

        var start = Math.Max(0, state.Reactions.Count - 3);
        var count = state.Reactions.Count - start;
        while (_reactionBlocks.Count < count)
        {
            var tb = new TextBlock
            {
                FontSize = 11.5,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            };
            _reactionBlocks.Add(tb);
            ReactionFeedPanel.Children.Add(tb);
        }
        for (var i = 0; i < _reactionBlocks.Count; i++)
        {
            var tb = _reactionBlocks[i];
            if (i < count)
            {
                var item = state.Reactions[start + i];
                var line = $"{item.FromName}: {item.Text}";
                if (!string.Equals(tb.Text, line, StringComparison.Ordinal)) tb.Text = line;
                tb.Visibility = Visibility.Visible;
            }
            else
            {
                tb.Visibility = Visibility.Collapsed;
            }
        }
    }

    private async Task LoadRadiosAsync()
    {
        if (_backend is null) return;
        try
        {
            _serverRadios = await _backend.TogetherGetRadiosAsync(serverRadios: true);
            _clientRadios = await _backend.TogetherGetRadiosAsync(serverRadios: false);
            _radiosLoaded = true;
            RenderRadioLists();
        }
        catch (Exception ex)
        {
            AppLogger.Error("TogetherView.LoadRadios", "Failed loading radio lists", ex);
        }
    }

    private void RenderRadioLists()
    {
        var canSwitch = _state?.Room?.CanSwitchRadio ?? false;

        ServerRadioPanel.Children.Clear();
        if (_serverRadios.Count == 0)
        {
            ServerRadioPanel.Children.Add(new TextBlock
            {
                Text = T("当前服务器暂无电台。", "No radio stations on this server."),
                FontSize = 12.5,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                Margin = new Thickness(6, 12, 6, 12),
            });
        }
        else
        {
            foreach (var r in _serverRadios)
            {
                ServerRadioPanel.Children.Add(BuildRadioRow(r.Title, r.Subtitle, canSwitch, () =>
                    _backend!.TogetherSwitchRadioAsync("subsonic_radio", r.Title, subsonicId: r.Id, coverArtId: r.CoverId)));
            }
        }

        PublicRadioListPanel.Children.Clear();
        if (_clientRadios.Count == 0)
        {
            PublicRadioListPanel.Children.Add(new TextBlock
            {
                Text = T("暂无收藏的网络电台，可在上方输入公开电台 URL 直接切换。", "No saved internet radios. Enter a public stream URL above."),
                FontSize = 12.5,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                Margin = new Thickness(6, 10, 6, 10),
                TextWrapping = TextWrapping.Wrap,
            });
        }
        else
        {
            foreach (var r in _clientRadios)
            {
                PublicRadioListPanel.Children.Add(BuildRadioRow(r.Title, r.Subtitle, canSwitch, () =>
                    _backend!.TogetherSwitchRadioAsync("public_radio", r.Title, publicStreamUrl: r.StreamUrl)));
            }
        }
    }

    private UIElement BuildRadioRow(string title, string subtitle, bool canSwitch, Func<Task<TogetherPayload>> onSwitch)
    {
        var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(6, 8, 6, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        stack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13,
            Foreground = (Brush)Application.Current.Resources["TextBrush"],
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        });
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            stack.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 11.5,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            });
        }
        Grid.SetColumn(stack, 0);
        row.Children.Add(stack);

        if (canSwitch)
        {
            var btn = new Button
            {
                Content = T("播放电台", "Switch"),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 4, 10, 4),
            };
            btn.Click += async (_, _) => await RunActionAsync(onSwitch);
            Grid.SetColumn(btn, 1);
            row.Children.Add(btn);
        }
        return row;
    }

    private void UpdateTabButtonStyles()
    {
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var onAccent = (Brush)Application.Current.Resources["OnAccentBrush"];
        var field = (Brush)Application.Current.Resources["FieldBrush"];
        var text = (Brush)Application.Current.Resources["TextBrush"];

        TabQueueButton.Background = _activeLeftTab == LeftTab.Queue ? accent : field;
        TabQueueButton.Foreground = _activeLeftTab == LeftTab.Queue ? onAccent : text;
        TabServerRadioButton.Background = _activeLeftTab == LeftTab.ServerRadio ? accent : field;
        TabServerRadioButton.Foreground = _activeLeftTab == LeftTab.ServerRadio ? onAccent : text;
        TabPublicRadioButton.Background = _activeLeftTab == LeftTab.PublicRadio ? accent : field;
        TabPublicRadioButton.Foreground = _activeLeftTab == LeftTab.PublicRadio ? onAccent : text;

        QueueListPanel.Visibility = _activeLeftTab == LeftTab.Queue ? Visibility.Visible : Visibility.Collapsed;
        ServerRadioPanel.Visibility = _activeLeftTab == LeftTab.ServerRadio ? Visibility.Visible : Visibility.Collapsed;
        PublicRadioPanel.Visibility = _activeLeftTab == LeftTab.PublicRadio ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task RunActionAsync(Func<Task<TogetherPayload>> action)
    {
        if (_backend is null || _isDisposed) return;
        try
        {
            var payload = await action();
            if (_isDisposed || !_isLoaded) return;
            Render(payload);
        }
        catch (Exception ex)
        {
            AppLogger.Error("TogetherView.Action", "Together action failed", ex);
            if (!_isDisposed && _isLoaded) RoomStatusBanner.Text = ex.Message;
        }
    }

    // ==================== EVENT HANDLERS ====================

    private async void DeployGuide_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null || _dialogOpen) return;
        _dialogOpen = true;
        SyncAmbientAnimations();
        try
        {
            var dark = ThemedDialogs.IsAppDark;
            var urlBox = new TextBox
            {
                Header = T("房间服务地址（支持局域网或公网）", "Room Server URL (LAN or Public)"),
                PlaceholderText = "https://your-domain/together",
                Text = _state?.ServerUrl ?? "",
                CornerRadius = new CornerRadius(8),
            };
            var testStatus = new TextBlock
            {
                FontSize = 12,
                Foreground = ThemedDialogs.SecondaryTextBrush(dark),
                TextWrapping = TextWrapping.Wrap,
            };
            var testBtn = new Button
            {
                Content = T("测试连通性", "Test Connection"),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 6, 12, 6),
            };
            testBtn.Click += async (_, _) =>
            {
                try
                {
                    testBtn.IsEnabled = false;
                    testStatus.Text = T("正在检测连通性…", "Testing connection...");
                    var res = await _backend.TogetherTestServerAsync(urlBox.Text.Trim());
                    testStatus.Text = res.Ok
                        ? T($"连接成功（延迟 {res.RttMs}ms）", $"Connected ({res.RttMs}ms)")
                        : T($"连接失败：{res.Error}", $"Connection failed: {res.Error}");
                }
                catch (Exception ex)
                {
                    AppLogger.Error("TogetherView.TestServer", "Test server failed", ex);
                    testStatus.Text = T("连接失败：", "Connection failed: ") + ex.Message;
                }
                finally
                {
                    testBtn.IsEnabled = true;
                }
            };

            const string deployCommands =
                "# 1. Docker Compose 一键部署（进入仓库 together-server/ 目录）\n" +
                "cp .env.example .env\n" +
                "sed -i \"s/replace-with-openssl-rand-hex-32/$(openssl rand -hex 32)/\" .env\n" +
                "# 编辑 .env：填写 SUBSONIC_BASE_URL、TOGETHER_PUBLIC_URL 与只读游客代理账号\n" +
                "docker compose up -d --build\n\n" +
                "# 2. 或使用 docker run 启动（仅绑定本机 127.0.0.1:8787）\n" +
                "docker run -d --name aurora-together --restart unless-stopped \\\n" +
                "  -p 127.0.0.1:8787:8787 --memory=64m \\\n" +
                "  -e TOGETHER_BASE_PATH=/together \\\n" +
                "  -e TOGETHER_PUBLIC_URL=https://your-domain/together \\\n" +
                "  -e SUBSONIC_BASE_URL=http://127.0.0.1:4533 \\\n" +
                "  -e SUBSONIC_GUEST_PROXY_USER=together-readonly \\\n" +
                "  -e SUBSONIC_GUEST_PROXY_PASS=CHANGE_ME \\\n" +
                "  -e TOGETHER_HMAC_SECRET=$(openssl rand -hex 32) \\\n" +
                "  aurora-music/together-server:latest\n\n" +
                "# 3. Caddy WSS 反向代理示例\n" +
                "your-domain {\n" +
                "    handle /together* {\n" +
                "        reverse_proxy 127.0.0.1:8787\n" +
                "    }\n" +
                "}";

            var codeBox = new TextBox
            {
                Text = deployCommands,
                IsReadOnly = true,
                AcceptsReturn = true,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11.5,
                MaxHeight = 230,
                CornerRadius = new CornerRadius(8),
            };
            var copyCmdBtn = new Button
            {
                Content = T("复制部署指令", "Copy Deploy Commands"),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 6, 12, 6),
            };
            copyCmdBtn.Click += (_, _) =>
            {
                testStatus.Text = CopyToClipboard(deployCommands)
                    ? T("部署指令已复制到剪贴板", "Deploy commands copied to clipboard")
                    : T("剪贴板正被占用，请重试", "Clipboard is busy, please try again");
            };

            var actionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            actionRow.Children.Add(testBtn);
            actionRow.Children.Add(copyCmdBtn);

            var contentPanel = new StackPanel { Spacing = 10, MinWidth = 520 };
            contentPanel.Children.Add(urlBox);
            contentPanel.Children.Add(actionRow);
            contentPanel.Children.Add(testStatus);
            contentPanel.Children.Add(new TextBlock
            {
                Text = T("一键部署指令（复制即用，请替换占位符）", "Quick Deploy Commands (replace placeholders)"),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemedDialogs.PrimaryTextBrush(dark),
            });
            contentPanel.Children.Add(codeBox);

            var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
            {
                Title = T("自建房间服务 / 部署指南", "Self-Hosted Room Server / Deploy Guide"),
                Content = new ScrollViewer { MaxHeight = 480, Content = contentPanel },
                PrimaryButtonText = T("保存地址", "Save URL"),
                CloseButtonText = T("关闭", "Close"),
                DefaultButton = ContentDialogButton.Primary,
            }, XamlRoot);

            if (await ThemedDialogs.ShowSafeAsync(dialog, XamlRoot, applyTheme: false, context: "TogetherView.ServerConfig") == ContentDialogResult.Primary)
            {
                await RunActionAsync(() => _backend.TogetherSetServerAsync(urlBox.Text.Trim()));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("TogetherView.DeployGuide", "Failed to open deploy guide dialog", ex);
        }
        finally
        {
            _dialogOpen = false;
            SyncAmbientAnimations();
        }
    }

    private async Task ShowCreateRoomDialogAsync()
    {
        if (_backend is null || _dialogOpen || (_state?.Busy ?? false)) return;
        _dialogOpen = true;
        SyncAmbientAnimations();
        var openDeployGuideAfter = false;
        try
        {
            var dark = ThemedDialogs.IsAppDark;
            var hasPublicServer = !string.IsNullOrWhiteSpace(_state?.ServerUrl);
            var isLoggedIn = _state?.LoggedIn ?? false;
            var selectedScope = hasPublicServer && isLoggedIn ? "public" : "lan";

            var roomNameBox = new TextBox
            {
                Header = T("房间名称", "Room Name"),
                PlaceholderText = T("例如：周末夜听", "e.g. Weekend Night"),
                CornerRadius = new CornerRadius(8),
            };

            var maxMembersCombo = ThemedDialogs.ThemeCombo(new ComboBox
            {
                Header = T("人数上限", "Max Members"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(8),
            });
            maxMembersCombo.Items.Add(new ComboBoxItem { Content = T("2 人", "2 members"), Tag = 2 });
            maxMembersCombo.Items.Add(new ComboBoxItem { Content = T("4 人", "4 members"), Tag = 4 });
            maxMembersCombo.Items.Add(new ComboBoxItem { Content = T("8 人", "8 members"), Tag = 8 });
            maxMembersCombo.Items.Add(new ComboBoxItem { Content = T("16 人", "16 members"), Tag = 16 });
            maxMembersCombo.Items.Add(new ComboBoxItem { Content = T("不限", "Unlimited"), Tag = 0 });
            maxMembersCombo.SelectedIndex = 2; // default 8

            var ttlCombo = ThemedDialogs.ThemeCombo(new ComboBox
            {
                Header = T("房间有效期", "Room Validity"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(8),
            });
            ttlCombo.Items.Add(new ComboBoxItem { Content = T("解散即失效", "Until dissolved"), Tag = "dissolve" });
            ttlCombo.Items.Add(new ComboBoxItem { Content = T("24 小时", "24 hours"), Tag = "24h" });
            ttlCombo.Items.Add(new ComboBoxItem { Content = T("7 天", "7 days"), Tag = "7d" });
            ttlCombo.Items.Add(new ComboBoxItem { Content = T("长期", "Permanent"), Tag = "permanent" });
            ttlCombo.SelectedIndex = 0;

            var twoCol = new Grid { ColumnSpacing = 12 };
            twoCol.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            twoCol.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(maxMembersCombo, 0);
            Grid.SetColumn(ttlCombo, 1);
            twoCol.Children.Add(maxMembersCombo);
            twoCol.Children.Add(ttlCombo);

            var presetCombo = ThemedDialogs.ThemeCombo(new ComboBox
            {
                Header = T("模式", "Mode"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(8),
            });
            presetCombo.Items.Add(new ComboBoxItem { Content = T("电台模式", "Radio mode"), Tag = "radio" });
            presetCombo.Items.Add(new ComboBoxItem { Content = T("派对模式", "Party mode"), Tag = "party" });
            presetCombo.SelectedIndex = 0;

            // Lightweight scope toggle: 仅局域网 ↔ 所有人
            var scopeHeader = new TextBlock
            {
                Text = T("范围", "Scope"),
                FontSize = 13,
                Foreground = ThemedDialogs.PrimaryTextBrush(dark),
            };
            var scopeLanBtn = new Button
            {
                Content = T("仅局域网", "LAN Only"),
                CornerRadius = new CornerRadius(999),
                Padding = new Thickness(16, 6, 16, 6),
                BorderThickness = new Thickness(0),
            };
            var scopePublicBtn = new Button
            {
                Content = T("所有人", "Everyone"),
                CornerRadius = new CornerRadius(999),
                Padding = new Thickness(16, 6, 16, 6),
                BorderThickness = new Thickness(0),
            };
            var scopeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            scopeRow.Children.Add(scopeLanBtn);
            scopeRow.Children.Add(scopePublicBtn);

            var scopeHint = new TextBlock
            {
                FontSize = 12,
                Foreground = ThemedDialogs.SecondaryTextBrush(dark),
                TextWrapping = TextWrapping.Wrap,
            };
            var configServerLink = new HyperlinkButton
            {
                Content = T("配置公网房间服务", "Configure Room Server"),
                Padding = new Thickness(0, 2, 0, 2),
                FontSize = 12,
                Visibility = Visibility.Collapsed,
            };
            var errorNotice = new TextBlock
            {
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["DangerBrush"],
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed,
            };

            void RefreshScopeUi()
            {
                var accent = (Brush)Application.Current.Resources["AccentBrush"];
                var onAccent = (Brush)Application.Current.Resources["OnAccentBrush"];
                var field = (Brush)Application.Current.Resources["FieldBrush"];
                var primary = ThemedDialogs.PrimaryTextBrush(dark);

                var isLan = selectedScope == "lan";
                scopeLanBtn.Background = isLan ? accent : field;
                scopeLanBtn.Foreground = isLan ? onAccent : primary;
                scopePublicBtn.Background = !isLan ? accent : field;
                scopePublicBtn.Foreground = !isLan ? onAccent : primary;

                errorNotice.Visibility = Visibility.Collapsed;
                if (isLan)
                {
                    scopeHint.Text = T("同一局域网设备可直接连接，无需部署房间服务；选择「长期」时不设倒计时。",
                        "Devices on the same LAN connect directly with no server; 'Permanent' never auto-expires.");
                    configServerLink.Visibility = Visibility.Collapsed;
                }
                else if (!hasPublicServer)
                {
                    scopeHint.Text = T("尚未配置公网房间服务（together-server），请先配置服务地址或改用「仅局域网」。",
                        "No public room server configured yet. Configure one first or use 'LAN Only'.");
                    configServerLink.Visibility = Visibility.Visible;
                }
                else if (!isLoggedIn)
                {
                    scopeHint.Text = T("创建公网房间需先登录同服务器账号，未登录用户可使用「仅局域网」。",
                        "Sign in to a music server to host public rooms, or use 'LAN Only'.");
                    configServerLink.Visibility = Visibility.Collapsed;
                }
                else
                {
                    scopeHint.Text = T("支持局域网与公网好友通过邀请链接或 6 位邀请码加入。",
                        "Friends on LAN or internet can join via invite link or 6-character code.");
                    configServerLink.Visibility = Visibility.Collapsed;
                }
            }

            scopeLanBtn.Click += (_, _) => { selectedScope = "lan"; RefreshScopeUi(); };
            scopePublicBtn.Click += (_, _) => { selectedScope = "public"; RefreshScopeUi(); };
            RefreshScopeUi();

            var content = new StackPanel { Spacing = 12, MinWidth = 420 };
            content.Children.Add(roomNameBox);
            content.Children.Add(twoCol);
            content.Children.Add(presetCombo);
            var scopeGroup = new StackPanel { Spacing = 6 };
            scopeGroup.Children.Add(scopeHeader);
            scopeGroup.Children.Add(scopeRow);
            scopeGroup.Children.Add(scopeHint);
            scopeGroup.Children.Add(configServerLink);
            content.Children.Add(scopeGroup);
            content.Children.Add(errorNotice);

            var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
            {
                Title = T("创建一起听房间", "Create Listen Together Room"),
                Content = content,
                PrimaryButtonText = T("立即创建", "Create"),
                CloseButtonText = T("取消", "Cancel"),
                DefaultButton = ContentDialogButton.Primary,
            }, XamlRoot);

            configServerLink.Click += (_, _) =>
            {
                openDeployGuideAfter = true;
                dialog.Hide();
            };

            dialog.PrimaryButtonClick += (_, args) =>
            {
                if (selectedScope == "public")
                {
                    if (!hasPublicServer)
                    {
                        errorNotice.Text = T("请先配置公网房间服务，或切换为「仅局域网」", "Configure a public room server first or switch to 'LAN Only'");
                        errorNotice.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }
                    if (!isLoggedIn)
                    {
                        errorNotice.Text = T("请先登录同服务器账号，或切换为「仅局域网」", "Sign in to a music server first or switch to 'LAN Only'");
                        errorNotice.Visibility = Visibility.Visible;
                        args.Cancel = true;
                        return;
                    }
                }
            };

            var result = await ThemedDialogs.ShowSafeAsync(dialog, XamlRoot, applyTheme: false, context: "TogetherView.CreateRoom");
            if (result == ContentDialogResult.Primary)
            {
                var maxMembers = (maxMembersCombo.SelectedItem as ComboBoxItem)?.Tag is int m ? m : 8;
                var ttlMode = (ttlCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "dissolve";
                var preset = (presetCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "radio";
                await RunActionAsync(() => _backend.TogetherCreateAsync(
                    roomNameBox.Text.Trim(),
                    "",
                    maxMembers,
                    ttlMode,
                    preset,
                    selectedScope));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("TogetherView.CreateRoom", "Create room dialog failed", ex);
            LobbyStatusText.Visibility = Visibility.Visible;
            LobbyStatusText.Text = ex.Message;
        }
        finally
        {
            _dialogOpen = false;
            SyncAmbientAnimations();
        }

        if (openDeployGuideAfter)
        {
            DeployGuide_Click(this, new RoutedEventArgs());
        }
    }

    private async Task ShowJoinRoomDialogAsync()
    {
        if (_backend is null || _dialogOpen || (_state?.Busy ?? false)) return;
        _dialogOpen = true;
        SyncAmbientAnimations();
        try
        {
            var dark = ThemedDialogs.IsAppDark;
            var selectedLanAddress = "";

            var smartInputBox = new TextBox
            {
                Header = T("邀请码 / 邀请链接", "Invite Code / Link"),
                PlaceholderText = T("输入 6 位邀请码，或粘贴邀请链接", "Enter 6-char code or paste invite link"),
                CornerRadius = new CornerRadius(8),
            };

            var nicknameBox = new TextBox
            {
                Header = T("我的昵称", "My Nickname"),
                PlaceholderText = T("输入房间内显示的昵称", "Enter display nickname"),
                Text = _state?.LoggedIn == true ? (_state.ServerUsername ?? "") : "",
                CornerRadius = new CornerRadius(8),
            };

            var selectedLanBanner = new TextBlock
            {
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["AccentBrush"],
                Visibility = Visibility.Collapsed,
                TextWrapping = TextWrapping.Wrap,
            };

            var errorNotice = new TextBlock
            {
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["DangerBrush"],
                Visibility = Visibility.Collapsed,
                TextWrapping = TextWrapping.Wrap,
            };

            var content = new StackPanel { Spacing = 12, MinWidth = 420 };
            content.Children.Add(smartInputBox);
            content.Children.Add(nicknameBox);
            content.Children.Add(selectedLanBanner);

            var discovered = _state?.DiscoveredLanRooms ?? Array.Empty<TogetherDiscoveredLanRoomDto>();
            if (discovered.Count > 0)
            {
                var nearbyHeader = new TextBlock
                {
                    Text = T("附近局域网房间（点击直连）", "Nearby LAN Rooms (Click to connect)"),
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ThemedDialogs.PrimaryTextBrush(dark),
                    Margin = new Thickness(0, 4, 0, 0),
                };
                var nearbyList = new StackPanel { Spacing = 6 };
                foreach (var room in discovered)
                {
                    var captured = room;
                    var capacityText = room.MaxMembers > 0
                        ? $"{room.MemberCount}/{room.MaxMembers}"
                        : T($"{room.MemberCount} 人", $"{room.MemberCount} online");
                    var row = new Grid { ColumnSpacing = 10 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var meta = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
                    meta.Children.Add(new TextBlock
                    {
                        Text = room.Name,
                        FontSize = 13,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = ThemedDialogs.PrimaryTextBrush(dark),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    });
                    meta.Children.Add(new TextBlock
                    {
                        Text = $"{room.HostName} · {capacityText}",
                        FontSize = 11.5,
                        Foreground = ThemedDialogs.SecondaryTextBrush(dark),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                    });
                    Grid.SetColumn(meta, 0);
                    row.Children.Add(meta);

                    var pickBtn = new Button
                    {
                        Content = T("直连", "Connect"),
                        CornerRadius = new CornerRadius(999),
                        Padding = new Thickness(12, 4, 12, 4),
                        FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    pickBtn.Click += (_, _) =>
                    {
                        selectedLanAddress = captured.Address;
                        selectedLanBanner.Text = T($"已选择附近房间「{captured.Name}」，请输入 6 位邀请码后点击加入",
                            $"Selected nearby room '{captured.Name}' — enter its 6-char code and click Join");
                        selectedLanBanner.Visibility = Visibility.Visible;
                        errorNotice.Visibility = Visibility.Collapsed;
                        smartInputBox.Focus(FocusState.Programmatic);
                    };
                    Grid.SetColumn(pickBtn, 1);
                    row.Children.Add(pickBtn);

                    nearbyList.Children.Add(new Border
                    {
                        Background = (Brush)Application.Current.Resources["FieldBrush"],
                        CornerRadius = new CornerRadius(10),
                        Padding = new Thickness(12, 8, 12, 8),
                        Child = row,
                    });
                }

                var nearbySection = new StackPanel { Spacing = 6 };
                nearbySection.Children.Add(nearbyHeader);
                nearbySection.Children.Add(new ScrollViewer { MaxHeight = 160, Content = nearbyList });
                content.Children.Add(nearbySection);
            }

            content.Children.Add(errorNotice);

            var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
            {
                Title = T("加入一起听房间", "Join Listen Together Room"),
                Content = content,
                PrimaryButtonText = T("立即加入", "Join"),
                CloseButtonText = T("取消", "Cancel"),
                DefaultButton = ContentDialogButton.Primary,
            }, XamlRoot);

            dialog.PrimaryButtonClick += (_, args) =>
            {
                if (string.IsNullOrWhiteSpace(smartInputBox.Text))
                {
                    errorNotice.Text = T("请输入 6 位邀请码，或粘贴邀请链接", "Enter a 6-char invite code or paste an invite link");
                    errorNotice.Visibility = Visibility.Visible;
                    args.Cancel = true;
                }
            };

            var result = await ThemedDialogs.ShowSafeAsync(dialog, XamlRoot, applyTheme: false, context: "TogetherView.JoinRoom");
            if (result == ContentDialogResult.Primary)
            {
                var invite = smartInputBox.Text.Trim();
                var nick = nicknameBox.Text.Trim();
                var mode = string.IsNullOrWhiteSpace(selectedLanAddress) ? "" : "lan";
                await RunActionAsync(() => _backend.TogetherJoinAsync(invite, nick, mode, selectedLanAddress));
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("TogetherView.JoinRoom", "Join room dialog failed", ex);
            LobbyStatusText.Visibility = Visibility.Visible;
            LobbyStatusText.Text = ex.Message;
        }
        finally
        {
            _dialogOpen = false;
            SyncAmbientAnimations();
        }
    }

    private void CopyInviteCode_Click(object sender, RoutedEventArgs e)
    {
        var code = _state?.Room?.Invite?.InviteCode;
        if (string.IsNullOrWhiteSpace(code)) return;
        RoomStatusBanner.Text = CopyToClipboard(code)
            ? T($"邀请码 {code} 已复制", $"Invite code {code} copied")
            : T("剪贴板正被占用，请重试", "Clipboard is busy, please try again");
    }

    private void CopyInviteLink_Click(object sender, RoutedEventArgs e)
    {
        var url = _state?.Room?.Invite?.InviteUrl;
        if (string.IsNullOrWhiteSpace(url)) return;
        RoomStatusBanner.Text = CopyToClipboard(url)
            ? T("邀请链接已复制到剪贴板", "Invite link copied to clipboard")
            : T("剪贴板正被占用，请重试", "Clipboard is busy, please try again");
    }

    private async void ResetInvite_Click(object sender, RoutedEventArgs e)
    {
        await RunActionAsync(() => _backend!.TogetherResetInviteAsync());
    }

    private async void LeaveOrDissolve_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null || _state?.Room is null) return;
        try
        {
            if (_state.Room.IsHost)
            {
                var confirm = new ContentDialog
                {
                    Title = T("解散一起听房间", "Dissolve Room"),
                    Content = T("解散后所有成员将立即断开，邀请链接与临时播放权限同步失效。", "All members will be disconnected and invite links invalidated immediately."),
                    PrimaryButtonText = T("确认解散", "Dissolve"),
                    CloseButtonText = T("取消", "Cancel"),
                    DefaultButton = ContentDialogButton.Close,
                };
                if (await ThemedDialogs.ShowSafeAsync(confirm, XamlRoot, destructive: true, context: "TogetherView.Dissolve") != ContentDialogResult.Primary) return;
                await RunActionAsync(() => _backend.TogetherDissolveAsync());
            }
            else
            {
                await RunActionAsync(() => _backend.TogetherLeaveAsync());
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error("TogetherView.LeaveOrDissolve", "Leave/dissolve failed", ex);
        }
    }

    private async void PlayPause_Click(object sender, RoutedEventArgs e)
    {
        var playing = _state?.Room?.Playback.Playing ?? false;
        await RunActionAsync(() => _backend!.TogetherControlAsync(playing ? "pause" : "play"));
    }

    private async void PrevTrack_Click(object sender, RoutedEventArgs e)
    {
        await RunActionAsync(() => _backend!.TogetherControlAsync("prev"));
    }

    private async void NextTrack_Click(object sender, RoutedEventArgs e)
    {
        await RunActionAsync(() => _backend!.TogetherControlAsync("next"));
    }

    private void TabQueue_Click(object sender, RoutedEventArgs e)
    {
        _activeLeftTab = LeftTab.Queue;
        UpdateTabButtonStyles();
    }

    private async void TabServerRadio_Click(object sender, RoutedEventArgs e)
    {
        _activeLeftTab = LeftTab.ServerRadio;
        UpdateTabButtonStyles();
        await ThemedDialogs.RunSafeAsync(LoadRadiosAsync, "TogetherView.TabServerRadio");
    }

    private async void TabPublicRadio_Click(object sender, RoutedEventArgs e)
    {
        _activeLeftTab = LeftTab.PublicRadio;
        UpdateTabButtonStyles();
        await ThemedDialogs.RunSafeAsync(LoadRadiosAsync, "TogetherView.TabPublicRadio");
    }

    private async void SwitchCustomPublicRadio_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null) return;
        var title = CustomRadioTitleBox.Text.Trim();
        var url = CustomRadioUrlBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(url))
        {
            RoomStatusBanner.Text = T("请输入公开电台 URL", "Enter a public radio stream URL");
            return;
        }
        if (string.IsNullOrWhiteSpace(title)) title = T("网络电台", "Internet Radio");
        await ThemedDialogs.RunSafeAsync(() => RunActionAsync(() => _backend.TogetherSwitchRadioAsync("public_radio", title, publicStreamUrl: url)), "TogetherView.SwitchCustomPublicRadio");
    }

    private async void AddTrack_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null || _state?.Room is null || !_state.Room.CanAddOwnTracks) return;
        try
        {
            var dark = ThemedDialogs.IsAppDark;
            var searchBox = new TextBox
            {
                PlaceholderText = T("搜索自己账号曲库中的歌名 / 歌手 / 专辑…", "Search songs in your server library..."),
                CornerRadius = new CornerRadius(8),
            };
            var listPanel = new StackPanel { Spacing = 4 };
            ContentDialog? activeDialog = null;

            async Task PopulateAsync(string q)
            {
                var tracks = await _backend.TogetherSearchTracksAsync(q);
                listPanel.Children.Clear();
                if (tracks.Count == 0)
                {
                    listPanel.Children.Add(new TextBlock
                    {
                        Text = T("未找到匹配的服务器曲目。", "No matching server tracks found."),
                        FontSize = 12,
                        Foreground = ThemedDialogs.SecondaryTextBrush(dark),
                        Margin = new Thickness(4, 12, 4, 12),
                    });
                    return;
                }
                foreach (var tr in tracks)
                {
                    var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(4, 5, 4, 5) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var meta = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                    meta.Children.Add(new TextBlock
                    {
                        Text = tr.Title,
                        FontSize = 13,
                        Foreground = ThemedDialogs.PrimaryTextBrush(dark),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxLines = 1,
                    });
                    meta.Children.Add(new TextBlock
                    {
                        Text = $"{tr.Artist} · {FormatTime(tr.DurationMs)}",
                        FontSize = 11.5,
                        Foreground = ThemedDialogs.SecondaryTextBrush(dark),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxLines = 1,
                    });
                    Grid.SetColumn(meta, 0);
                    row.Children.Add(meta);

                    var addBtn = new Button
                    {
                        Content = T("添加", "Add"),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(10, 4, 10, 4),
                    };
                    addBtn.Click += async (_, _) =>
                    {
                        await ThemedDialogs.RunSafeAsync(async () =>
                        {
                            addBtn.IsEnabled = false;
                            await RunActionAsync(() => _backend.TogetherAddTrackAsync(tr.Key, playNow: false));
                            addBtn.Content = T("已添加", "Added");
                        }, "TogetherView.AddTrack");
                    };
                    Grid.SetColumn(addBtn, 1);
                    row.Children.Add(addBtn);

                    listPanel.Children.Add(row);
                }
            }

            searchBox.TextChanged += async (_, _) =>
            {
                try { await PopulateAsync(searchBox.Text); }
                catch (Exception ex) { AppLogger.Warn("TogetherView.AddTrackSearch", ex.Message); }
            };

            var content = new StackPanel { Spacing = 10, MinWidth = 460 };
            content.Children.Add(searchBox);
            content.Children.Add(new ScrollViewer { MaxHeight = 360, Content = listPanel });

            activeDialog = new ContentDialog
            {
                Title = T("从我的曲库添加歌曲", "Add Track From Your Library"),
                Content = content,
                CloseButtonText = T("完成", "Done"),
                DefaultButton = ContentDialogButton.Close,
            };

            await PopulateAsync("");
            await ThemedDialogs.ShowSafeAsync(activeDialog, XamlRoot, context: "TogetherView.AddTrack");
        }
        catch (Exception ex)
        {
            AppLogger.Error("TogetherView.AddTrack", "Failed opening add-track dialog", ex);
        }
    }

    private async void ApplyRadioPreset_Click(object sender, RoutedEventArgs e)
    {
        await RunActionAsync(() => _backend!.TogetherSetPermissionsAsync("radio"));
    }

    private async void ApplyPartyPreset_Click(object sender, RoutedEventArgs e)
    {
        await RunActionAsync(() => _backend!.TogetherSetPermissionsAsync("party"));
    }

    private void PermMemberTab_Click(object sender, RoutedEventArgs e)
    {
        _editingGuestPerms = false;
        if (_state?.Room is not null) RenderPermissions(_state.Room);
    }

    private void PermGuestTab_Click(object sender, RoutedEventArgs e)
    {
        _editingGuestPerms = true;
        if (_state?.Room is not null) RenderPermissions(_state.Room);
    }

    private async void QuickReact_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string text && !string.IsNullOrWhiteSpace(text))
        {
            await RunActionAsync(() => _backend!.TogetherSendReactionAsync(text));
        }
    }

    private async void SendReaction_Click(object sender, RoutedEventArgs e)
    {
        await SendReactionInputAsync();
    }

    private async void ReactionInput_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            await SendReactionInputAsync();
        }
    }

    private async Task SendReactionInputAsync()
    {
        var text = ReactionInputBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(text)) return;
        ReactionInputBox.Text = "";
        await RunActionAsync(() => _backend!.TogetherSendReactionAsync(text));
    }

    private static bool CopyToClipboard(string text)
    {
        try
        {
            var package = new DataPackage();
            package.SetText(text);
            Clipboard.SetContent(package);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("TogetherView.Clipboard", $"Clipboard copy failed: {ex.Message}", ex);
            return false;
        }
    }

    private static string FormatTime(long milliseconds)
    {
        if (milliseconds <= 0) return "0:00";
        var total = TimeSpan.FromMilliseconds(milliseconds);
        return total.TotalHours >= 1
            ? $"{(int)total.TotalHours}:{total.Minutes:00}:{total.Seconds:00}"
            : $"{(int)total.TotalMinutes}:{total.Seconds:00}";
    }
}
