using System;

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Composition;
using QRCoder;
using Windows.Storage.Streams;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.UI;
using WinRT.Interop;
using Aurora.WinUI;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Ambient;
using AuroraWinUI.Features.Home;
using AuroraWinUI.Features.Library;
using AuroraWinUI.Features.NowPlaying;
using AuroraWinUI.Features.Settings;
using AuroraWinUI.Features.Together;
using AuroraWinUI.Features.Tray;

namespace AuroraWinUI.Features.Shell;

/// <summary>
/// The single WinUI 3 application window. It owns the native frame (AppWindow), the custom
/// title bar, the shell layout and the bridge to the headless audio backend.
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly BackendClient _backend = new();
    private NativeTrayIcon? _tray;
    private bool _allowClose;
    private readonly List<NavItem> _navItems = new();
    private CollectionView? _activeCollection;
    private HomeView? _homeView;
    private NowPlayingView? _nowPlayingView;
    private AlbumView? _albumView;
    private string _albumName = "";
    private string _albumArtistName = "";
    private string _albumReturnRoute = "home";
    private string _albumScope = "all";
    private string _artistScope = "all";
    private SearchView? _searchView;
    private PlaylistsView? _playlistsView;
    private RadioView? _radioView;
    private QueueView? _queueView;
    private TogetherView? _togetherView;
    private OnlineLibraryView? _onlineLibraryView;
    private RecentPlaysView? _recentPlaysView;
    private ListeningStatsView? _listeningStatsView;
    private OfflineCacheView? _offlineCacheView;
    private AmbientView? _ambientView;
    private readonly AmbientSoundEngine _ambientEngine = new();
    private int _lastLibraryRevision = -1;
    private int _lastFavoritesCount = -1;
    private string _restoredTrackKey = "";
    private long _restoredPositionMs;
    private long _restoredDurationMs;
    private bool _wasPlayingLastState;
    private long _lastSnapshotWriteUtcMs;
    private static readonly string LastPlaybackSnapshotPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AuroraMusicWindows", "last-playback.json");
    public ElementTheme AppElementTheme => Root?.RequestedTheme ?? (_palette.Dark ? ElementTheme.Dark : ElementTheme.Light);
    public XamlRoot? MainXamlRoot => Root?.XamlRoot;
    public IReadOnlyList<AccountInfo> CurrentAccounts => _state.Accounts;

    private readonly Dictionary<string, SolidColorBrush> _popupBrushes = new(StringComparer.Ordinal);
    private string _backendLanguage = "";
    private string _backendStatus = "";
    private bool _localizationLoading;
    private string? _queuedLanguage;
    private int _backgroundGeneration;
    private static readonly string[] DefaultHiddenPages = Array.Empty<string>();
    private static readonly string[] DefaultNavOrder =
    {
        "HOME", "SEARCH", "PLAYING", "TOGETHER", "LOCAL", "REMOTE", "STARS", "LISTS", "RECENT", "STATS", "OFFLINE_CACHE", "ONLINE_LIBRARY", "RADIOS", "AMBIENT",
    };
    private HashSet<string> _hiddenPagesLocal = CreateInitialHiddenPages();
    private List<string> _navOrderLocal = CreateInitialNavOrder();
    private string _navOrderSignature = string.Join(",", CreateInitialNavOrder());
    private HashSet<string> _hiddenHomeLocal = new(StringComparer.Ordinal);
    private bool _cornerPreferenceApplied;
    private bool _initialForegroundEnsured;
    private bool _userHiddenToTray;
    private string _navVisibilitySignature = string.Join(",", CreateInitialHiddenPages());
    private string _homeVisibilitySignature = "";
    private BackendState _state = CreateInitialBackendState();
    private BackendState? _pendingState;
    private BackendState? _latestReceivedState;
    private int _stateDispatchScheduled;
    private int _lastConnectedServerCount = -1;
    private DispatcherTimer? _homeRefreshDebounceTimer;
    private volatile bool _uiActive = true;
    private ThemePalette _palette = StartupThemeService.Current.Palette;

    private static HashSet<string> CreateInitialHiddenPages()
    {
        var saved = StartupThemeService.Current.HiddenPages;
        return saved is not null
            ? new HashSet<string>(saved, StringComparer.Ordinal)
            : new HashSet<string>(DefaultHiddenPages, StringComparer.Ordinal);
    }

    private static List<string> CreateInitialNavOrder()
    {
        var saved = StartupThemeService.Current.NavOrder;
        return saved is { Count: > 0 }
            ? new List<string>(saved)
            : new List<string>(DefaultNavOrder);
    }

    private static BackendState CreateInitialBackendState()
    {
        var t = StartupThemeService.Current;
        return new BackendState
        {
            Appearance = t.Appearance,
            ThemeFamily = t.ThemeFamily,
            Style = t.Style,
            AccentColorHex = t.AccentColorHex,
            HoverColor = t.HoverColor,
            SelectionColor = t.SelectionColor,
            HoverColorHex = t.HoverColorHex,
            SelectionColorHex = t.SelectionColorHex,
            SidebarIconStyle = t.SidebarIconStyle,
        };
    }
    private string _activeNav = "home";
    private string _lastColoredIconStyle = "COLORED";
    private readonly Dictionary<string, NavEntry> _navIconEntries = new(StringComparer.Ordinal);
    private string? _appearanceOverride;
    private string? _familyOverride;
    private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new();
    private string _themeSignature = "";
    private string _borderContentSignature = "";
    private string _queueSignature = "";
    private string _coverSignature = "";
    private string _backgroundSignature = "";
    private string _backgroundBlurSignature = "";
    private bool _seeking;
    private bool _draggingVolume;
    private long _seekingSinceTicks;
    private long _draggingVolumeSinceTicks;
    private long _lastStateAppliedTicks;
    private DispatcherTimer? _uiWatchdogTimer;
    private long _seekGuardUntilTicks;
    private long _volumeGuardUntilTicks;
    private long _lastBarVolumeSentTicks;
    private bool _updatingPosition;
    private bool _updatingVolume;
    private bool _hasCustomBackground;
    private int _coverLoadToken;
    private int _pendingVolume;
    private int _lastVolume = 70;
    private DispatcherTimer? _volumeTimer;

    private IntPtr _hwnd;
    private WndProc? _wndProc;
    private IntPtr _oldWndProc;
    private const int GWL_WNDPROC = -4;
    private const int WM_ERASEBKGND = 0x0014;
    private const int WM_GETMINMAXINFO = 0x24;
    private const int WM_DPICHANGED = 0x02E0;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_CAPTION_COLOR = 35;
    private Color _fullPlayerTopColor = Color.FromArgb(255, 0x1D, 0x29, 0x3E);
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _globalToastTimer;
    private Action? _globalToastAction;

    private void ShowGlobalToast(string message) =>
        ShowGlobalToast(message, InfoBarSeverity.Informational, null, null);

    public void ShowGlobalToast(
        string message,
        InfoBarSeverity severity = InfoBarSeverity.Informational,
        string? actionLabel = null,
        Action? onAction = null)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        void Present()
        {
            var dark = ThemedDialogs.IsAppDark;
            GlobalToastBanner.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
            GlobalToastBanner.Background = ThemedDialogs.SurfaceBrush(dark);
            GlobalToastBanner.BorderBrush = ThemedDialogs.SurfaceBorderBrush(dark);
            GlobalToastText.Foreground = ThemedDialogs.PrimaryTextBrush(dark);
            GlobalToastText.Text = message;

            var (glyph, iconColor) = severity switch
            {
                InfoBarSeverity.Success => ("\uE73E", dark ? Color.FromArgb(255, 0x6E, 0xE7, 0xB7) : Color.FromArgb(255, 0x11, 0x7A, 0x46)),
                InfoBarSeverity.Warning => ("\uE7BA", dark ? Color.FromArgb(255, 0xFB, 0xBF, 0x24) : Color.FromArgb(255, 0xB4, 0x53, 0x09)),
                InfoBarSeverity.Error => ("\uEA39", dark ? Color.FromArgb(255, 0xF8, 0x71, 0x71) : Color.FromArgb(255, 0xDC, 0x26, 0x26)),
                _ => ("\uE946", dark ? Color.FromArgb(255, 0x60, 0xA5, 0xFA) : Color.FromArgb(255, 0x25, 0x63, 0xEB)),
            };
            GlobalToastIcon.Glyph = glyph;
            GlobalToastIcon.Foreground = new SolidColorBrush(iconColor);

            _globalToastAction = onAction;
            if (!string.IsNullOrWhiteSpace(actionLabel) && onAction is not null)
            {
                GlobalToastActionButton.Content = actionLabel;
                GlobalToastActionButton.Visibility = Visibility.Visible;
            }
            else
            {
                GlobalToastActionButton.Visibility = Visibility.Collapsed;
            }

            GlobalToastBanner.Visibility = Visibility.Visible;
            if (_globalToastTimer is null)
            {
                _globalToastTimer = DispatcherQueue.CreateTimer();
                _globalToastTimer.IsRepeating = false;
                _globalToastTimer.Tick += (_, _) =>
                {
                    if (IsCleaningUp)
                    {
                        _globalToastTimer?.Stop();
                        return;
                    }
                    GlobalToastBanner.Visibility = Visibility.Collapsed;
                    _globalToastAction = null;
                };
            }
            _globalToastTimer.Interval = TimeSpan.FromMilliseconds(
                onAction is not null || severity == InfoBarSeverity.Error ? 5200 : 3000);
            _globalToastTimer.Stop();
            _globalToastTimer.Start();
        }
        if (DispatcherQueue.HasThreadAccess) Present();
        else DispatcherQueue.TryEnqueue(Present);
    }

    private void GlobalToastActionButton_Click(object sender, RoutedEventArgs e)
    {
        var act = _globalToastAction;
        _globalToastAction = null;
        _globalToastTimer?.Stop();
        GlobalToastBanner.Visibility = Visibility.Collapsed;
        try { act?.Invoke(); }
        catch (Exception ex) { AppLogger.Warn("MainWindow.GlobalToastAction", ex.Message); }
    }

    private void GlobalToastCloseButton_Click(object sender, RoutedEventArgs e)
    {
        _globalToastAction = null;
        _globalToastTimer?.Stop();
        GlobalToastBanner.Visibility = Visibility.Collapsed;
    }

    public async Task<string> GetConfiguredDownloadDirAsync()
    {
        if (!string.IsNullOrWhiteSpace(_playbackSettings?.DownloadDir))
        {
            return _playbackSettings.DownloadDir.Trim();
        }
        if (_backend is null) return "";
        try
        {
            var settings = await _settingsStore.LoadAsync(force: true, SettingsChangeKind.General);
            return settings?.DownloadDir?.Trim() ?? _playbackSettings?.DownloadDir?.Trim() ?? "";
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.GetConfiguredDownloadDirAsync", ex.Message);
            return _playbackSettings?.DownloadDir?.Trim() ?? "";
        }
    }

    public async Task<string?> PickDownloadDirectoryAsync()
    {
        if (_backend is null) return null;
        var picker = new Windows.Storage.Pickers.FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
        picker.FileTypeFilter.Add("*");
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null || string.IsNullOrWhiteSpace(folder.Path)) return null;
        await _settingsStore.PatchAsync("downloadDir", folder.Path, SettingsChangeKind.General);
        await _settingsStore.LoadAsync(force: true, SettingsChangeKind.General);
        BuildGeneralSettings();
        return folder.Path;
    }

    public void NavigateToDownloadSettings()
    {
        void Go()
        {
            NavigateMainRoute("settings");
            ApplySettingsTab("general");
        }
        if (DispatcherQueue.HasThreadAccess) Go();
        else DispatcherQueue.TryEnqueue(Go);
    }

    public async Task<(string DownloadQuality, bool AskDownloadQuality)> GetDownloadQualitySettingsAsync()
    {
        if (_playbackSettings is not null)
        {
            return (
                string.IsNullOrWhiteSpace(_playbackSettings.DownloadQuality) ? "original" : _playbackSettings.DownloadQuality,
                _playbackSettings.AskDownloadQuality);
        }
        if (_backend is null) return ("original", true);
        try
        {
            var settings = await _settingsStore.LoadAsync(force: true, SettingsChangeKind.General);
            return (
                string.IsNullOrWhiteSpace(settings?.DownloadQuality) ? "original" : settings.DownloadQuality,
                settings?.AskDownloadQuality ?? true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.GetDownloadQualitySettingsAsync", ex.Message);
            return ("original", true);
        }
    }

    public async Task SaveDownloadQualitySettingsAsync(string quality, bool askBeforeDownload)
    {
        if (_backend is null) return;
        var normalized = quality.Trim().ToLowerInvariant() is "320" or "192" or "128" ? quality.Trim().ToLowerInvariant() : "original";
        await _settingsStore.PatchAsync(
            new Dictionary<string, object?>
            {
                ["downloadQuality"] = normalized,
                ["askDownloadQuality"] = askBeforeDownload,
            },
            SettingsChangeKind.General);
        BuildGeneralStorageRows();
    }

    private void UpdateDownloadSidebarIndicator()
    {
        var active = DownloadManager.ActiveCount;
        void Apply()
        {
            if (IsCleaningUp) return;
            foreach (var item in _navItems)
            {
                if (item.NavKey == "offlineCache")
                {
                    item.SetActivityVisible(active > 0, active > 0 ? active.ToString() : null);
                    break;
                }
            }
        }
        if (DispatcherQueue.HasThreadAccess) Apply();
        else DispatcherQueue.TryEnqueue(Apply);
    }

    private void OnDownloadCompleted()
    {
        if (IsCleaningUp) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (IsCleaningUp) return;
            if (_offlineCacheView is not null)
            {
                _ = _offlineCacheView.LoadAsync(silent: true);
            }
        });
    }

    private void OnTrackRatingChanged(string trackKey, int rating)
    {
        if (string.IsNullOrWhiteSpace(trackKey)) return;
        var clamped = Math.Clamp(rating, 0, 5);
        void Sync()
        {
            if (_state?.Track is { } cur && string.Equals(cur.Key, trackKey, StringComparison.Ordinal))
            {
                cur.UserRating = clamped;
            }
            if (PageHost.Content is ITrackRatingConsumer activeConsumer)
            {
                activeConsumer.ApplyTrackRating(trackKey, clamped);
            }
            if (_albumView is not null && !ReferenceEquals(_albumView, PageHost.Content))
            {
                _albumView.ApplyTrackRating(trackKey, clamped);
            }
            if (_searchView is not null && !ReferenceEquals(_searchView, PageHost.Content))
            {
                _searchView.ApplyTrackRating(trackKey, clamped);
            }
        }
        if (DispatcherQueue.HasThreadAccess) Sync();
        else DispatcherQueue.TryEnqueue(Sync);
    }

    public MainWindow()
    {
        InitializeComponent();
        TrackActions.ViewAlbumRequested = OpenAlbumForTrack;
        TrackActions.ViewArtistRequested = OpenArtistForTrack;
        TrackActions.TrackRatingChanged = OnTrackRatingChanged;
        TrackActions.ToastRequested = ShowGlobalToast;
        DownloadManager.TasksChanged += UpdateDownloadSidebarIndicator;
        DownloadManager.DownloadCompleted += OnDownloadCompleted;
        Root.PreviewKeyDown += Root_PreviewKeyDown;
        Root.AddHandler(UIElement.PointerMovedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
        {
            if (_fullPlayerOpen) _nowPlayingView?.NotifyPointerActivity(e.GetCurrentPoint(Root).Position);
        }), handledEventsToo: true);
        Root.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) =>
        {
            if (_fullPlayerOpen) _nowPlayingView?.NotifyPointerActivity();
        }), handledEventsToo: true);
        // WinUI 3 Slider swallows PointerPressed/PointerReleased internally; handledEventsToo=true ensures
        // smooth dragging during playback without 50ms ApplyState updates pulling the thumb back.
        PositionSlider.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(PositionSlider_PointerPressed), handledEventsToo: true);
        PositionSlider.AddHandler(UIElement.PointerReleasedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(PositionSlider_PointerReleased), handledEventsToo: true);
        PositionSlider.AddHandler(UIElement.PointerCaptureLostEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(PositionSlider_PointerCaptureLost), handledEventsToo: true);
        VolumeSlider.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(VolumeSlider_PointerPressed), handledEventsToo: true);
        VolumeSlider.AddHandler(UIElement.PointerReleasedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(VolumeSlider_PointerReleased), handledEventsToo: true);
        VolumeSlider.AddHandler(UIElement.PointerCaptureLostEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler(VolumeSlider_PointerCaptureLost), handledEventsToo: true);
        BuildInteractionRows();
        BrandIdentity.Apply(this);
        AboutBrandText.Text = BrandIdentity.Name + " · WinUI 3 客户端";
        _hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        var appWindow = AppWindow;
        appWindow.Resize(new SizeInt32(1280, 840));
        CenterOnWorkArea(windowId);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarDragRegion);
        var titleBar = appWindow.TitleBar;
        titleBar.ExtendsContentIntoTitleBar = true;
        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonHoverBackgroundColor = Colors.Transparent;
        titleBar.ButtonPressedBackgroundColor = Colors.Transparent;
        if (NativeTrayIcon.ResolveIconPath() is { } iconPath)
        {
            try { AppWindow.SetIcon(iconPath); } catch { }
        }

        InstallWindowHooks();
        InstallBackButtonInput();
        ApplyTheme(animateChrome: false);
        _uiSettings.ColorValuesChanged += UiSettings_ColorValuesChanged;
        BackdropImage.SizeChanged += (_, _) => UpdateBackdropBlurSize();
        Root.Loaded += (_, _) =>
        {
            if (IsCleaningUp) return;
            UpdateTitleBarInset();
            ApplyDwm(ShouldUseDarkDwm(), forceFrameRefresh: true);
            EnsureInitialForegroundOnce();
            TryEnqueueIfAlive(() =>
            {
                ApplyDwm(ShouldUseDarkDwm(), forceFrameRefresh: true);
                EnsureInitialForegroundOnce();
            }, Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);
        };
        Activated += MainWindow_Activated;
        AppWindow.Closing += AppWindow_Closing;
        AppWindow.Changed += AppWindow_Changed;
        SizeChanged += MainWindow_SizeChanged;
        Closed += (_, _) =>
        {
            _ambientEngine.Dispose();
            CleanupOnExit();
            ScheduleDeferredApplicationExit();
        };
        _ambientEngine.PlayingChanged += _ => DispatcherQueue.TryEnqueue(UpdateAmbientNavBadge);

        _serverSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
        _serverSyncTimer.Tick += (_, _) =>
        {
            if (!IsCleaningUp && _uiActive) TriggerServerSyncCheck("poll");
        };
        _serverSyncTimer.Start();

        _handoffTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _handoffTimer.Tick += (_, _) =>
        {
            if (!IsCleaningUp && _uiActive) _ = PollHandoffNowAsync();
        };

        _volumeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        _volumeTimer.Tick += async (_, _) =>
        {
            _volumeTimer!.Stop();
            if (IsCleaningUp) return;
            await SafeSendCommandAsync("volume", ("value", _pendingVolume));
        };

        _backend.StateReceived += StateReceived;
        _uiWatchdogTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _uiWatchdogTimer.Tick += (_, _) =>
        {
            if (!IsCleaningUp) RunUiPlaybackWatchdog();
        };
        _uiWatchdogTimer.Start();
        _settingsStore.Configure(_backend);
        _settingsStore.SettingsChanged += OnPlaybackSettingsChanged;
        _lyricsStore.Configure(_backend);
        _lyricsStore.CuesChanged += LyricsStore_SyncBarLyric;
        _lyricsStore.LineChanged += LyricsStore_SyncBarLyric;
        _lyricsStore.ColorsChanged += LyricsStore_ApplyBarLyricColor;
        _backend.StatusChanged += StatusChanged;
        _backend.ErrorReceived += Backend_ErrorReceived;
        RestoreLastPlaybackSnapshotSynchronously();

        ApplyLocalizedChrome();
        BuildNav();
        NavigateMainRoute("home");
    }

    /// <summary>
    /// Shows and foregrounds the main window on cold start BEFORE creating the WinForms tray
    /// helper window or spawning the backend process, preventing foreground-lock theft.
    /// </summary>
    public void ActivateOnLaunch()
    {
        if (IsCleaningUp) return;
        _userHiddenToTray = false;
        BringWindowToForegroundCore();
        InitializeTray();
        _ = StartBackendAsync();
    }

    private void UiSettings_ColorValuesChanged(Windows.UI.ViewManagement.UISettings sender, object args)
    {
        TryEnqueueIfAlive(() =>
        {
            if (string.Equals(_appearanceOverride ?? _state.Appearance, "SYSTEM", StringComparison.OrdinalIgnoreCase))
            {
                ApplyTheme();
            }
        });
    }

    private void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        var activationState = args.WindowActivationState;
        TryEnqueueIfAlive(() =>
        {
            ApplyDwm(ShouldUseDarkDwm());
            UpdateUiActive();
            ScheduleBorderMatch();
            ResetTitleBarButtonStates(onlyIfCursorOutsideCaption: activationState == WindowActivationState.PointerActivated);
            if (activationState != WindowActivationState.Deactivated)
            {
                TriggerServerSyncCheck("foreground");
                SyncHandoffPolling(triggerImmediately: true);
                _ambientView?.OnWindowForegrounded();
            }
        });
    }

    private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowClose || IsCleaningUp) return;
        if (ShouldCloseToTray())
        {
            // Minimize to notification tray (removed from taskbar) and keep playback alive.
            args.Cancel = true;
            HideToTrayCore("AppWindow.Closing");
        }
        else
        {
            AppLogger.Diag(
                "MainWindow.Closing",
                $"Exiting on window close (closeToTray=false, settingsLoaded={_playbackSettings is not null})");
            _allowClose = true;
            // Clean up resources before WinUI destroys the window, but never call Application.Current.Exit()
            // synchronously inside AppWindow.Closing (which tears down CoreMessagingXP while Closing is active).
            CleanupOnExit();
        }
    }

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (IsCleaningUp) return;
        if (args.DidSizeChange || args.DidPresenterChange)
        {
            var forceRefresh = args.DidPresenterChange;
            TryEnqueueIfAlive(() => ApplyDwm(ShouldUseDarkDwm(), forceFrameRefresh: forceRefresh));
        }
        if (args.DidVisibilityChange || args.DidPresenterChange)
        {
            TryEnqueueIfAlive(UpdateUiActive);
        }
    }

    private void MainWindow_SizeChanged(object sender, WindowSizeChangedEventArgs args)
    {
        if (IsCleaningUp) return;
        UpdateTitleBarInset();
        ScheduleBorderMatch();
    }

    private void LyricsStore_SyncBarLyric() => TryEnqueueIfAlive(SyncBarLyricFromStore);
    private void LyricsStore_ApplyBarLyricColor() => TryEnqueueIfAlive(ApplyBarLyricColor);
    private void Backend_ErrorReceived(string message) => TryEnqueueIfAlive(() => _backendStatus = "引擎错误：" + message);

    private void DetachLifecycleEvents()
    {
        UnhookBarLyricRender();
        _uiSettings.ColorValuesChanged -= UiSettings_ColorValuesChanged;
        Activated -= MainWindow_Activated;
        SizeChanged -= MainWindow_SizeChanged;
        try
        {
            AppWindow.Closing -= AppWindow_Closing;
            AppWindow.Changed -= AppWindow_Changed;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("Shutdown", "Detach AppWindow events failed", ex);
        }
    }

    private void DetachBackendAndStoreEvents()
    {
        _backend.StateReceived -= StateReceived;
        _backend.StatusChanged -= StatusChanged;
        _backend.ErrorReceived -= Backend_ErrorReceived;
        _settingsStore.SettingsChanged -= OnPlaybackSettingsChanged;
        _lyricsStore.CuesChanged -= LyricsStore_SyncBarLyric;
        _lyricsStore.LineChanged -= LyricsStore_SyncBarLyric;
        _lyricsStore.ColorsChanged -= LyricsStore_ApplyBarLyricColor;
    }

    private void StateReceived(BackendState state)
    {
        if (IsCleaningUp) return;
        System.Threading.Interlocked.Exchange(ref _latestReceivedState, state);
        if (System.Threading.Interlocked.Exchange(ref _stateDispatchScheduled, 1) != 0) return;
        if (!TryEnqueueIfAlive(DrainLatestStateOnUi))
        {
            System.Threading.Interlocked.Exchange(ref _stateDispatchScheduled, 0);
        }
    }

    private void DrainLatestStateOnUi()
    {
        System.Threading.Interlocked.Exchange(ref _stateDispatchScheduled, 0);
        if (_cleanedUp != 0) return;
        var state = System.Threading.Interlocked.Exchange(ref _latestReceivedState, null);
        if (state is null) return;
        if (!_uiActive)
        {
            if (ShouldSuppressStaleTrackState(state)) return;
            _state = state;
            _pendingState = state;
            if (_desktopLyrics is not null)
            {
                _lyricsStore.UpdateFromState(state);
                _desktopLyrics.UpdateState(state, _playbackSettings);
            }
            return;
        }
        try
        {
            _backend.VerifyActualTrack(state);
            ApplyState(state);
        }
        catch (Exception ex)
        {
            AppLogger.Error("ApplyState", "Failed to apply backend state to UI", ex);
            // Even if an auxiliary UI panel failed, keep the playback icon truthful
            BarPlayIcon.Glyph = state.Playing ? "\uE769" : "\uE768";
            HeroPlayIcon.Glyph = state.Playing ? "\uE769" : "\uE768";
        }
    }

    private void ScheduleHomeLibraryRefresh()
    {
        if (_homeView is null || _cleanedUp != 0) return;
        if (_activeNav != "home")
        {
            _homeView.MarkDirty();
            return;
        }
        if (_homeRefreshDebounceTimer is null)
        {
            _homeRefreshDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _homeRefreshDebounceTimer.Tick += (_, _) =>
            {
                _homeRefreshDebounceTimer.Stop();
                if (_cleanedUp != 0 || _homeView is null) return;
                if (_activeNav == "home") _ = _homeView.LoadAsync(silent: true);
                else _homeView.MarkDirty();
            };
        }
        _homeRefreshDebounceTimer.Stop();
        _homeRefreshDebounceTimer.Start();
    }

    private void UpdateUiActive()
    {
        if (IsCleaningUp || _hwnd == IntPtr.Zero) return;
        OverlappedPresenter? presenter;
        bool visible;
        try
        {
            presenter = AppWindow.Presenter as OverlappedPresenter;
            visible = AppWindow.IsVisible;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.UpdateUiActive", "AppWindow state query skipped during teardown", ex);
            return;
        }
        var minimized = presenter?.State == OverlappedPresenterState.Minimized;
        var active = visible && !minimized;
        var presence = !visible ? "TRAY" : (minimized ? "IDLE" : "ACTIVE");
        if (_backend is not null)
        {
            _ = _backend.TrySendBestEffortAsync("presence", ("value", presence));
        }
        SyncBackgroundIntervals();
        if (active == _uiActive) return;
        _uiActive = active;
        if (!active)
        {
            _uploadTimer?.Stop();
            _serverSyncTimer?.Stop();
            _handoffTimer?.Stop();
            _uiWatchdogTimer?.Stop();
            UpdateBarLyricRenderHook();
            SyncNowPlayingUiActive();
        }
        else
        {
            if (SettingsPanel.Visibility == Visibility.Visible && _settingsTab == "servers") _uploadTimer?.Start();
            _serverSyncTimer?.Start();
            _uiWatchdogTimer?.Start();
            UpdateBarLyricRenderHook();
            SyncNowPlayingUiActive();
            TriggerServerSyncCheck("foreground");
            SyncHandoffPolling(triggerImmediately: true);
        }
        if (active && _pendingState is { } state)
        {
            _pendingState = null;
            ApplyState(state);
        }
    }

    private void SyncBackgroundIntervals()
    {
        if (_serverSyncTimer is null || IsCleaningUp || _hwnd == IntPtr.Zero) return;
        var s = _playbackSettings;
        OverlappedPresenter? presenter;
        bool visible;
        try
        {
            presenter = AppWindow.Presenter as OverlappedPresenter;
            visible = AppWindow.IsVisible;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.SyncBackgroundIntervals", "AppWindow query skipped during teardown", ex);
            return;
        }
        var sec = !visible
            ? Math.Clamp(s?.CheckTraySec ?? 60, 15, 3600)
            : (presenter?.State == OverlappedPresenterState.Minimized
                ? Math.Clamp(s?.CheckIdleSec ?? 30, 10, 3600)
                : Math.Clamp((s?.CheckActiveSec ?? 3) * 15, 15, 3600));
        var target = TimeSpan.FromSeconds(sec);
        if (_serverSyncTimer.Interval != target)
        {
            _serverSyncTimer.Interval = target;
        }
    }

    private void SyncNowPlayingUiActive()
    {
        var visible = _uiActive && (_fullPlayerOpen
            || (PageHost.Visibility == Visibility.Visible && ReferenceEquals(PageHost.Content, _nowPlayingView)));
        _nowPlayingView?.SetUiActive(visible);
        SyncTogetherUiActive();
        SyncAmbientUiActive();
    }

    private void SyncTogetherUiActive()
    {
        var visible = _uiActive && !_fullPlayerOpen
            && PageHost.Visibility == Visibility.Visible
            && ReferenceEquals(PageHost.Content, _togetherView);
        _togetherView?.SetUiActive(visible);
    }

    private void SyncAmbientUiActive()
    {
        var visible = _uiActive && !_fullPlayerOpen
            && PageHost.Visibility == Visibility.Visible
            && ReferenceEquals(PageHost.Content, _ambientView);
        _ambientView?.SetUiActive(visible);
    }

    private void StatusChanged(string status)
    {
        TryEnqueueIfAlive(() =>
        {
            _backendStatus = status;
            if (!string.IsNullOrWhiteSpace(status) && status.Contains("stopped", StringComparison.OrdinalIgnoreCase))
            {
                AppLogger.Error("MainWindow.StatusChanged", $"Backend exited unexpectedly: {status}");
                HeroArtist.Text = status;
            }
        });
    }

    private async Task StartBackendAsync()
    {
        var started = await _backend.StartAsync();
        if (!started)
        {
            _backendStatus = LocalizationService.Get("Audio engine not found");
        }
        else if (!IsCleaningUp)
        {
            TryEnqueueIfAlive(() =>
            {
                if (_activeNav == "home")
                {
                    _homeView?.EnsureInitialLoad();
                }
                _activeCollection?.OnBackendReady();
            });
        }
    }

    // ------------------------------------------------------------------ state

    private void ApplyState(BackendState state)
    {
        if (ShouldSuppressStaleTrackState(state))
        {
            _lastStateAppliedTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            return;
        }
        _state = state;
        _lastStateAppliedTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        SyncHandoffPolling(triggerImmediately: false);
        BarPlayIcon.Glyph = state.Playing ? "\uE769" : "\uE768";
        HeroPlayIcon.Glyph = state.Playing ? "\uE769" : "\uE768";
        _desktopLyrics?.UpdateState(state, _playbackSettings);
        if (!_lyricsSettingLoaded && _backend.IsRunning)
        {
            _lyricsSettingLoaded = true;
            _ = TryOpenPersistedDesktopLyricsAsync();
        }
        if (!_startupUpdateChecked && _backend.IsRunning)
        {
            _startupUpdateChecked = true;
            if (state.AutoUpdateCheck)
            {
                _ = RunStartupUpdateCheckAsync();
            }
        }
        var navSignature = state.HiddenPagesText;
        if (_navVisibilitySignature != navSignature)
        {
            _navVisibilitySignature = navSignature;
            _hiddenPagesLocal = SplitCsv(navSignature);
            BuildNav();
            if (SettingsPanel.Visibility == Visibility.Visible) BuildGeneralSettings();
            if (_activeNav != "settings" && IsNavHidden(_activeNav))
            {
                var fallback = new[]
                    {
                        "home", "search", "playing", "together", "local", "servers",
                        "stars", "lists", "recent", "stats", "offlineCache", "onlineLibrary", "radios", "ambient",
                    }
                    .FirstOrDefault(route => !IsNavHidden(route)) ?? "settings";
                NavigateMainRoute(fallback);
            }
        }
        var navOrderSig = state.NavOrderText;
        if (_navOrderSignature != navOrderSig)
        {
            _navOrderSignature = navOrderSig;
            _navOrderLocal = navOrderSig.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
            BuildNav();
            if (SettingsPanel.Visibility == Visibility.Visible) BuildGeneralSettings();
        }
        var homeSignature = state.HiddenHomeText;
        if (_homeVisibilitySignature != homeSignature)
        {
            _homeVisibilitySignature = homeSignature;
            _hiddenHomeLocal = SplitCsv(homeSignature);
            _ = _homeView?.LoadAsync(silent: true);
            if (SettingsPanel.Visibility == Visibility.Visible) BuildGeneralSettings();
        }
        var folderSignature = string.Join("|", state.Folders);
        if (_folderStateSignature != folderSignature)
        {
            _folderStateSignature = folderSignature;
            if (SettingsPanel.Visibility == Visibility.Visible) BuildGeneralSettings();
        }
        var appearanceSignature = string.Join("|", state.Appearance, state.ThemeFamily, state.Style,
            state.HoverColor, state.SelectionColor, state.HoverColorHex, state.SelectionColorHex, state.BackgroundMode, state.BackgroundUrl,
            state.BackgroundFile, state.SidebarIconStyle, state.AccentColorHex);
        if (_appearanceStateSignature != appearanceSignature)
        {
            _appearanceStateSignature = appearanceSignature;
            if (SettingsPanel.Visibility == Visibility.Visible) BuildAppearanceSettingsPage();
        }
        var serverSignature = string.Join("|", state.Accounts.Select(a =>
            $"{a.Key}:{a.Address}:{a.PublicAddress}:{a.Enabled}:{a.Status}:{a.Error}:{a.Label}:{a.DisplayName}:{a.ServerType}:{a.ServerVersion}:{a.ApiVersion}:{a.OpenSubsonic}:{a.SongCount}:{a.AlbumCount}:{a.Scanning}"));
        if (_serverStateSignature != serverSignature)
        {
            _serverStateSignature = serverSignature;
            if (SettingsPanel.Visibility == Visibility.Visible) BuildServerSettingsPage();
        }
        if (!string.IsNullOrEmpty(state.Language) && state.Language != _backendLanguage)
        {
            _backendLanguage = state.Language;
            _ = LoadLocalizationAsync(state.Language);
        }
        _backendStatus = LocalizationService.Get("Connected");

        var track = state.Track;
        HeroTitle.Text = track?.Title is { Length: > 0 } title ? title : T("未在播放", "Not playing");
        HeroArtist.Text = track is null ? T("选择一首歌曲开始播放", "Choose a song to start") : track.Artist;
        HeroAlbum.Text = track?.Album ?? "";
        BarTitle.Text = track?.Title is { Length: > 0 } barTitle ? barTitle : T("未在播放", "Not playing");
        BarArtist.Text = track is null ? T("选择一首歌曲开始播放", "Choose a song to start") : track.Artist;
        UpdateBarFormatBadge(track);
        UpdateBarFavorite(track);
        UpdateBarLyricState(state);

        HeroPlayIcon.Glyph = state.Playing ? "\uE769" : "\uE768";
        BarPlayIcon.Glyph = state.Playing ? "\uE769" : "\uE768";
        SyncTrayMenuState();

        var trackKey = state.Track?.Key ?? "";
        var effectiveLength = state.Length > 0
            ? state.Length
            : (state.Track?.DurationMs > 0
                ? state.Track.DurationMs
                : (trackKey == _restoredTrackKey ? _restoredDurationMs : 0));
        var effectivePosition = state.Position > 0
            ? state.Position
            : (!state.Playing && trackKey == _restoredTrackKey ? _restoredPositionMs : 0);
        if (effectiveLength > 0 && effectivePosition > effectiveLength)
        {
            effectivePosition = effectiveLength;
        }

        var isLiveStream = state.Track is not null
            && effectiveLength <= 0
            && (state.Track.Source is "radio" or "radio-browser" or "server-radio" or "Radio");

        if (isLiveStream)
        {
            DurationText.Text = LocalizationService.Get("Live now");
            PositionText.Text = state.Playing ? FormatTime(effectivePosition) : LocalizationService.Get("Live now");
            _updatingPosition = true;
            PositionSlider.IsEnabled = false;
            PositionSlider.Maximum = 1;
            PositionSlider.Value = 1;
            _updatingPosition = false;
        }
        else if (effectiveLength > 0)
        {
            PositionSlider.IsEnabled = true;
            DurationText.Text = FormatTime(effectiveLength);
            if (!_seeking && System.Diagnostics.Stopwatch.GetTimestamp() >= _seekGuardUntilTicks)
            {
                PositionText.Text = FormatTime(effectivePosition);
                _updatingPosition = true;
                PositionSlider.Maximum = Math.Max(1, effectiveLength);
                PositionSlider.Value = Math.Clamp(effectivePosition, 0, effectiveLength);
                _updatingPosition = false;
            }
        }
        else
        {
            PositionSlider.IsEnabled = false;
            DurationText.Text = "0:00";
            PositionText.Text = effectivePosition > 0 ? FormatTime(effectivePosition) : "0:00";
        }
        if (state.Playing || state.Position > 0)
        {
            var justPaused = _wasPlayingLastState && !state.Playing;
            PersistLastPlaybackSnapshot(state, effectivePosition, effectiveLength, force: justPaused);
        }
        _wasPlayingLastState = state.Playing;

        if (!_draggingVolume && !_updatingVolume &&
            System.Diagnostics.Stopwatch.GetTimestamp() >= _volumeGuardUntilTicks &&
            Math.Abs(VolumeSlider.Value - state.Volume) > 0.5)
        {
            _updatingVolume = true;
            VolumeSlider.Value = state.Volume;
            _updatingVolume = false;
        }

        ShuffleButton.Foreground = new SolidColorBrush(state.Shuffle ? _palette.Accent : _palette.Muted);
        var shuffleTip = state.Shuffle
            ? T("关闭随机播放", "Disable shuffle")
            : T("开启随机播放", "Enable shuffle");
        ToolTipService.SetToolTip(ShuffleButton, shuffleTip);
        LoopIcon.Glyph = state.Loop switch
        {
            "ONE" => "\uE8ED",
            "ALL" => "\uE8EE",
            _ => "\uE8EE",
        };
        LoopButton.Foreground = new SolidColorBrush(state.Loop == "OFF" ? _palette.Muted : _palette.Accent);
        var loopTip = state.Loop switch
        {
            "ONE" => T("单曲循环", "Repeat one"),
            "ALL" => T("列表循环", "Repeat all"),
            _ => T("关闭循环", "Repeat off"),
        };
        ToolTipService.SetToolTip(LoopButton, loopTip);
        VolumeIcon.Glyph = state.Volume == 0 ? "\uE74F" : "\uE767";
        ToolTipService.SetToolTip(BarMuteButton, state.Volume == 0 ? T("取消静音", "Unmute") : T("静音", "Mute"));

        LibraryCountText.Text = $"{state.LibraryCount} 首";
        QueueCountText.Text = $"队列 {state.QueueCount}";
        LibraryDetailText.Text = $"客户端已索引 {state.LibraryCount} 首歌曲 · 播放队列 {state.QueueCount} 首";
        var connectedAccounts = state.Accounts.Where(a => a.Enabled && a.Status == "CONNECTED").ToList();
        AccountText.Text = state.Accounts.Count == 0
            ? "尚未连接音乐服务器"
            : connectedAccounts.Count == 0
                ? "服务器连接中或连接失败（共 " + state.Accounts.Count + " 个账号）"
                : "已连接：" + string.Join("  ·  ", connectedAccounts.Select(a => a.Name));
        HomeSubtitle.Text = state.Accounts.Count == 0
            ? "本地音乐与播放队列"
            : "本地音乐与 " + connectedAccounts.Count + "/" + state.Accounts.Count + " 个音乐服务器";
        EngineInfoText.Text = $"引擎状态：{_backendStatus} · 曲库 {state.LibraryCount + state.RemoteCount} 首";

        _playlistsView?.Update(state);
        _recentPlaysView?.UpdateState(state);
        CheckSleepTimerTrackTransition(state);
        var qpSig = string.Join("|", state.Playlists.Select(p => p.Name + ":" + p.Count));
        if (_quickPlaylistSignature != qpSig)
        {
            _quickPlaylistSignature = qpSig;
            RebuildQuickPlaylistsItems();
        }
        var connectedServers = state.Accounts.Count(a => a.Enabled && string.Equals(a.Status, "CONNECTED", StringComparison.OrdinalIgnoreCase));
        if (connectedServers != _quickServerSyncCount ||
            (connectedServers > 0 && _quickServerPlaylists.Count == 0 && _quickServerEmptyRetries < 6 && DateTime.UtcNow >= _quickServerRetryAfterUtc))
        {
            _ = RefreshQuickServerPlaylistsAsync();
        }
        _queueView?.Update(state);
        _nowPlayingView?.UpdateState(state);
        _activeCollection?.UpdateState(state);
        _albumView?.UpdateState(state);
        _searchView?.UpdateState(state);
        _homeView?.SetDisplayName(state.DisplayName);
        if (_lastConnectedServerCount < 0)
        {
            _lastConnectedServerCount = connectedAccounts.Count;
            if (_activeNav == "home") _homeView?.EnsureInitialLoad();
            if (_activeCollection is not null) _activeCollection.OnBackendReady();
        }
        else if (connectedAccounts.Count != _lastConnectedServerCount)
        {
            var previousConnected = _lastConnectedServerCount;
            _lastConnectedServerCount = connectedAccounts.Count;
            if (connectedAccounts.Count > previousConnected)
            {
                _homeView?.OnConnectedServerCountChanged(connectedAccounts.Count);
                if (_activeCollection is { Scope: "server" })
                {
                    _ = _activeCollection.RefreshAsync(silent: true);
                }
            }
        }
        if (_lastLibraryRevision < 0)
        {
            _lastLibraryRevision = state.LibraryRevision;
            if (_activeCollection is not null) _activeCollection.OnBackendReady();
        }
        else if (state.LibraryRevision != _lastLibraryRevision)
        {
            _lastLibraryRevision = state.LibraryRevision;
            if (SettingsPanel.Visibility == Visibility.Visible) BuildGeneralLibraryRows();
            if (_activeCollection is not null && _activeCollection.Scope != "serverPlaylist")
            {
                _ = _activeCollection.RefreshAsync(silent: true);
            }
            ScheduleHomeLibraryRefresh();
            if (_activeNav == "lists") _ = _playlistsView?.RefreshServerPlaylistsAsync(force: false, silent: true);
        }
        if (_lastFavoritesCount < 0)
        {
            _lastFavoritesCount = state.FavoritesCount;
        }
        else if (state.FavoritesCount != _lastFavoritesCount)
        {
            _lastFavoritesCount = state.FavoritesCount;
            // Only silently sync the cached Favorites view when it is NOT currently active on screen,
            // so clicking a heart in Favorites / Server / Local never rebuilds the active list or jumps scroll.
            if (_collectionCache.TryGetValue("favorites|", out var favView)
                && !ReferenceEquals(_activeCollection, favView))
            {
                _ = favView.RefreshAsync(silent: true);
            }
        }

        var backgroundKey = state.BackgroundFile + "|" + state.BackgroundUrl + "|" + state.BackgroundVideoFile + "|" + state.BackgroundVideoUrl;
        _hasCustomBackground = !string.IsNullOrWhiteSpace(state.BackgroundFile) || !string.IsNullOrWhiteSpace(state.BackgroundUrl) || !string.IsNullOrWhiteSpace(state.BackgroundVideoFile) || !string.IsNullOrWhiteSpace(state.BackgroundVideoUrl);
        if (backgroundKey != _backgroundSignature)
        {
            _backgroundSignature = backgroundKey;
            ApplyBackdropImage(state);
        }
        var (effectiveOpacity, effectiveBlur) = ResolveEffectiveBackdropStyle(state);
        BackdropImage.Opacity = effectiveOpacity;
        var blurKey = effectiveBlur.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
            + "|" + (_hasCustomBackground ? "1" : "0")
            + "|" + (ShouldShowGlobalCoverBackdrop() ? "1" : "0");
        if (blurKey != _backgroundBlurSignature)
        {
            _backgroundBlurSignature = blurKey;
            _backdropBlurRadius = effectiveBlur;
            ApplyBackdropBlur();
        }

        var borderContent = state.Appearance + "|" + state.Style + "|" + state.BackgroundFile + "|" + state.BackgroundUrl;
        if (borderContent != _borderContentSignature)
        {
            _borderContentSignature = borderContent;
            ScheduleBorderMatch();
        }
        if (_appearanceOverride is not null &&
            string.Equals(_appearanceOverride, state.Appearance, StringComparison.OrdinalIgnoreCase))
        {
            _appearanceOverride = null;
        }
        if (_familyOverride is not null &&
            string.Equals(_familyOverride, state.ThemeFamily, StringComparison.OrdinalIgnoreCase))
        {
            _familyOverride = null;
        }
        var activeAppearance = _appearanceOverride ?? state.Appearance;
        var activeFamily = _familyOverride ?? state.ThemeFamily;
        var themeKey = activeAppearance + "|" + activeFamily + "|" + state.Style + "|" + state.AccentColorHex + "|" + _hasCustomBackground + "|" + state.HoverColor + "|" + state.SelectionColor + "|" + state.HoverColorHex + "|" + state.SelectionColorHex + "|" + state.SidebarIconStyle;
        if (themeKey != _themeSignature)
        {
            _themeSignature = themeKey;
            ApplyTheme();
        }

        var coverKey = state.CoverPath + "|" + state.CoverRevision;
        if (coverKey != _coverSignature)
        {
            if (state.VersionSwitch && string.IsNullOrWhiteSpace(state.CoverPath))
            {
                // Seamless same-song quality switch: keep current cover and dynamic shell tint intact.
            }
            else
            {
                _coverSignature = coverKey;
                ShowCover(state.CoverPath);
                _ = UpdateDynamicCoverShellTintAsync(state.CoverPath);
            }
        }
        if (!(state.VersionSwitch && string.IsNullOrWhiteSpace(state.CoverPath)))
        {
            _ = _lyricsStore.SyncColorsFromCoverAsync(
                (state.Track?.Key ?? "") + "|" + coverKey,
                state.CoverPath,
                _playbackSettings);
        }

        var queueKey = state.QueueIndex + "|" + string.Join(",", state.Queue.Select(item => item.Key));
        if (queueKey != _queueSignature)
        {
            _queueSignature = queueKey;
            if (HomePanel.Visibility == Visibility.Visible)
            {
                RebuildQueue(state);
            }
        }

        NowPlayingHint.Text = track?.Title is { Length: > 0 } ? "当前：" + track.Title : "";
    }

    private async void ShowCover(string path)
    {
        var token = ++_coverLoadToken;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            HeroCover.Source = null;
            BarCover.Source = null;
            return;
        }
        try
        {
            var bitmap = await ArtworkLoader.LoadAsync(path, 384);
            if (token != _coverLoadToken) return;
            HeroCover.Source = bitmap;
            BarCover.Source = bitmap;
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.ShowCover", $"cover failed: {path}", ex);
        }
    }

    private static void Log(string message)
    {
        try
        {
            var folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AuroraMusicWindows");
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "winui-client.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {AppLogger.Redact(message)}{Environment.NewLine}");
        }
        catch
        {
            // diagnostics only
        }
    }

    private void RebuildQueue(BackendState state)
    {
        QueueList.Children.Clear();
        for (var i = 0; i < state.Queue.Count && i < 60; i++)
        {
            var item = state.Queue[i];
            var absoluteIndex = _state.QueueIndex + i;
            var row = new SongRow
            {
                Index = (i + 1).ToString(),
                Title = string.IsNullOrWhiteSpace(item.Title) ? "未知曲目" : item.Title,
                Artist = item.Artist,
                Duration = FormatTime(item.DurationMs),
                IsCurrent = i == 0,
                ShowBottomDivider = false,
            };
            row.Invoked += async (_, _) =>
            {
                try { await _backend.SendAsync("playIndex", ("index", absoluteIndex)); }
                catch (Exception ex) { AppLogger.Warn("MainWindow.QueuePlayIndex", ex.Message); }
            };
            QueueList.Children.Add(row);
        }
        if (state.Queue.Count == 0)
        {
            QueueList.Children.Add(new TextBlock
            {
                Text = "队列为空。迁移阶段 1 请先在旧版客户端中把歌曲加入队列，新客户端会读取同一份会话。",
                FontSize = 12.5,
                Foreground = new SolidColorBrush(_palette.Muted),
                TextWrapping = TextWrapping.Wrap,
            });
        }
    }

    // ------------------------------------------------------------------ theme

    private Color QuickToggleIconColor(ThemePalette palette)
    {
        return _state.SidebarIconStyle switch
        {
            "MONOCHROME" => palette.Muted,
            "THEME" => palette.Accent,
            _ => palette.Dark
                ? Color.FromArgb(255, 0xFF, 0xC6, 0x5C)
                : Color.FromArgb(255, 0x6F, 0x7B, 0xFF),
        };
    }

    private void ApplyNavIconStyle()
    {
        if (_state.SidebarIconStyle is not ("MONOCHROME" or "THEME"))
        {
            _lastColoredIconStyle = _state.SidebarIconStyle;
        }
        foreach (var item in _navItems)
        {
            if (_navIconEntries.TryGetValue(item.NavKey, out var entry))
            {
                item.SetIconColor(NavIconCatalog.ResolveColor(entry, _palette, _state.SidebarIconStyle));
            }
        }
        if (_quickPlaylistNavItems.Count > 0)
        {
            var qpEntry = new NavEntry("quickPlaylist", "Quick playlists", "\uE8FD", "#0EA89B",
                FeatureStatus.BusinessConnected, IconColorDark: "#2EE2D0", VectorIconKey: "lists");
            var qpColor = NavIconCatalog.ResolveColor(qpEntry, _palette, _state.SidebarIconStyle);
            foreach (var qp in _quickPlaylistNavItems)
            {
                qp.SetIconColor(qpColor);
            }
        }
        if (SettingsPanel.Visibility == Visibility.Visible && _generalNavRows.Children.Count > 0)
        {
            BuildGeneralNavigationRows();
        }
    }

    private static string HexColor(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private bool IsSystemDark()
    {
        try
        {
            var bg = _uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background);
            return (bg.R * 299 + bg.G * 587 + bg.B * 114) < 128000;
        }
        catch
        {
            return Application.Current.RequestedTheme == ApplicationTheme.Dark;
        }
    }

    private void ApplyTheme(bool animateChrome = true)
    {
        var systemDark = IsSystemDark();
        var appearance = _appearanceOverride ?? _state.Appearance;
        var family = _familyOverride ?? _state.ThemeFamily;
        var palette = ThemePalettes.Resolve(appearance, family, systemDark);
        var accent = ParseHexColor(_state.AccentColorHex) ?? _state.Style switch
        {
            "SAKURA" => Color.FromArgb(255, 0xF2, 0x8F, 0xB8),
            "VIOLET" => Color.FromArgb(255, 0xA9, 0x8C, 0xFF),
            "MINT" => Color.FromArgb(255, 0x5F, 0xD6, 0xB0),
            "OCEAN" => Color.FromArgb(255, 0x7E, 0xA9, 0xFF),
            _ => palette.Accent,
        };
        if (accent != palette.Accent)
        {
            palette = palette with
            {
                Accent = accent,
                OnAccent = Color.FromArgb(255, 0x0A, 0x12, 0x1C),
                Hover = Color.FromArgb(0x33, accent.R, accent.G, accent.B),
                Selected = Color.FromArgb(0x55, accent.R, accent.G, accent.B),
                OrbA = accent,
                OrbB = Color.FromArgb(255, (byte)(accent.R / 2 + 0x50), (byte)(accent.G / 2 + 0x40), 0xFF),
            };
        }
        _palette = palette;

        Root.RequestedTheme = palette.Dark ? ElementTheme.Dark : ElementTheme.Light;

        SetBrush("TextBrush", palette.Text);
        SetBrush("HeadingBrush", palette.Dark ? Color.FromArgb(255, 248, 251, 255) : Color.FromArgb(255, 16, 37, 72));
        SetBrush("ActiveHeadingBrush", palette.Dark ? Color.FromArgb(255, 226, 241, 255) : Color.FromArgb(255, 35, 60, 152));
        if (Application.Current.Resources["DisplayHeadingBrush"] is LinearGradientBrush display)
        {
            display.GradientStops[0].Color = palette.Dark ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 23, 54, 116);
            display.GradientStops[1].Color = palette.Dark ? Color.FromArgb(255, 191, 220, 255) : Color.FromArgb(255, 81, 51, 165);
        }
        SetBrush("MutedBrush", palette.Muted);
        SetBrush("FaintBrush", palette.Faint);
        SetBrush("AccentBrush", palette.Accent);
        SetBrush("OnAccentBrush", palette.OnAccent);
        SetBrush("HairlineBrush", palette.Hairline);
        SetBrush("SongRowDividerBrush", palette.Dark
            ? Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x11, 0x00, 0x00, 0x00));
        SetBrush("AuroraScrollThumbBrush", palette.Dark
            ? Color.FromArgb(0x46, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x38, 0x18, 0x2A, 0x3A));
        SetBrush("AuroraScrollThumbHoverBrush", palette.Dark
            ? Color.FromArgb(0x78, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x66, 0x18, 0x2A, 0x3A));
        SetBrush("AuroraScrollThumbPressedBrush", palette.Dark
            ? Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x8C, 0x18, 0x2A, 0x3A));
        SetBrush("TableSurfaceBrush", Colors.Transparent);
        SetBrush("FieldBrush", palette.Field);
        SetBrush("HoverBrush", palette.Hover);
        SetBrush("SelectedBrush", palette.Selected);
        SetBrush("PlayingRowBackgroundBrush", Color.FromArgb(palette.Dark ? (byte)0x1E : (byte)0x16, palette.Accent.R, palette.Accent.G, palette.Accent.B));
        SetBrush("PlayingRowPulseBrush", Color.FromArgb(palette.Dark ? (byte)0x46 : (byte)0x36, palette.Accent.R, palette.Accent.G, palette.Accent.B));
        SetBrush("PlayingArtistBrush", Color.FromArgb(0xCC, palette.Accent.R, palette.Accent.G, palette.Accent.B));
        SetBrush("LocateFabBackgroundBrush", palette.Dark
            ? Color.FromArgb(0x78, palette.Card.R, palette.Card.G, palette.Card.B)
            : Color.FromArgb(0xA6, 0xFF, 0xFF, 0xFF));
        SetBrush("LocateFabHoverBackgroundBrush", palette.Dark
            ? Color.FromArgb(0xD8, palette.Card.R, palette.Card.G, palette.Card.B)
            : Color.FromArgb(0xEB, 0xFF, 0xFF, 0xFF));
        SetBrush("LocateFabBorderBrush", palette.Dark
            ? Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x24, 0x10, 0x25, 0x48));
        SetBrush("NavTextBrush", palette.Dark ? Color.FromArgb(255, 240, 245, 252) : Color.FromArgb(255, 24, 42, 64));
        SetBrush("NavCategoryBrush", palette.Dark ? Color.FromArgb(0x94, 0xE8, 0xF0, 0xFA) : Color.FromArgb(0x99, 0x26, 0x3A, 0x52));
        SetBrush("SubtitleBrush", palette.Dark ? Color.FromArgb(255, 222, 237, 255) : Color.FromArgb(255, 37, 62, 104));
        SetBrush("NavDisabledBrush", palette.Faint);
        SetBrush("NavHoverBrush", palette.Hover);
        SetBrush("NavSelectedBrush", palette.Selected);
        SetBrush("WindowBackgroundBrush", palette.Window);
        SetBrush("SidebarBackgroundBrush", palette.Sidebar);
        SetBrush("CardBackgroundBrush", palette.Card);
        SetBrush("SettingsPanelBrush", Color.FromArgb(0xE8, palette.Card.R, palette.Card.G, palette.Card.B));

        SetBrush("PlayerBackgroundBrush", palette.Player);
        SetBrush("ButtonBackgroundPointerOver", palette.Hover);
        SetBrush("ButtonBackgroundPressed", palette.Selected);
        if (!string.IsNullOrEmpty(_state.HoverColorHex) || !string.IsNullOrEmpty(_state.HoverColor))
        {
            var custom = ParseHexColor(_state.HoverColorHex);
            var hover = custom is { } c
                ? Color.FromArgb(0x1F, c.R, c.G, c.B)
                : InteractionColor(_state.HoverColor, 0x1F);
            SetBrush("HoverBrush", hover);
            SetBrush("NavHoverBrush", hover);
            SetBrush("ButtonBackgroundPointerOver", hover);
        }
        if (!string.IsNullOrEmpty(_state.SelectionColorHex) || !string.IsNullOrEmpty(_state.SelectionColor))
        {
            var custom = ParseHexColor(_state.SelectionColorHex);
            var selected = custom is { } c
                ? Color.FromArgb(0x44, c.R, c.G, c.B)
                : InteractionColor(_state.SelectionColor, 0x44);
            SetBrush("SelectedBrush", selected);
            SetBrush("NavSelectedBrush", selected);
            SetBrush("ButtonBackgroundPressed", selected);
        }
        SetBrush("ButtonForeground", palette.Text);
        SetBrush("ButtonForegroundPointerOver", palette.Accent);
        SetBrush("ButtonForegroundPressed", palette.Accent);
        SetBrush("SliderTrackValueFill", palette.Accent);
        SetBrush("SliderTrackValueFillPointerOver", palette.Accent);
        SetBrush("SliderTrackValueFillPressed", palette.Accent);
        SetBrush("SliderThumbBackground", palette.Accent);
        SetBrush("SliderThumbBackgroundPointerOver", palette.Accent);
        SetBrush("SliderTrackFill", Color.FromArgb(0x33, palette.Accent.R, palette.Accent.G, palette.Accent.B));
        SetBrush("SliderTrackFillPointerOver", Color.FromArgb(0x44, palette.Accent.R, palette.Accent.G, palette.Accent.B));
        SetBrush("TextControlBackground", palette.Field);
        SetBrush("TextControlBackgroundPointerOver", palette.Card);
        SetBrush("TextControlBackgroundFocused", palette.Window);
        SetBrush("TextControlBorderBrush", palette.Hairline);
        SetBrush("TextControlForeground", palette.Text);
        _trayMenu?.ApplyTheme(palette);
        _ambientView?.RefreshTheme();

        // Keep ALL WinUI popup surfaces (MenuFlyout, Flyout, ComboBox dropdown, ToolTip) strictly locked
        // to Aurora's own Dark/Light theme so Windows OS theme never bleeds through as dark-on-dark.
        var popupBg = palette.Dark ? Color.FromArgb(248, 28, 32, 40) : Color.FromArgb(252, 248, 250, 254);
        var popupBorder = palette.Dark ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(38, 16, 37, 72);
        var popupFg = palette.Dark ? Color.FromArgb(255, 242, 245, 250) : Color.FromArgb(255, 22, 38, 56);
        var popupHoverBg = palette.Dark ? Color.FromArgb(31, 255, 255, 255) : Color.FromArgb(20, 16, 37, 72);
        void UpsertBrush(string key, Color color)
        {
            if (_popupBrushes.TryGetValue(key, out var owned))
            {
                owned.Color = color;
            }
            else
            {
                var created = new SolidColorBrush(color);
                _popupBrushes[key] = created;
                Application.Current.Resources[key] = created;
            }
        }
        UpsertBrush("MenuFlyoutPresenterBackground", popupBg);
        UpsertBrush("MenuFlyoutPresenterBorderBrush", popupBorder);
        UpsertBrush("MenuFlyoutItemForeground", popupFg);
        UpsertBrush("MenuFlyoutItemForegroundPointerOver", popupFg);
        UpsertBrush("MenuFlyoutItemForegroundPressed", popupFg);
        UpsertBrush("MenuFlyoutItemBackgroundPointerOver", popupHoverBg);
        UpsertBrush("FlyoutPresenterBackground", popupBg);
        UpsertBrush("FlyoutPresenterBorderBrush", popupBorder);
        UpsertBrush("ComboBoxDropDownBackground", popupBg);
        UpsertBrush("ComboBoxDropDownBorderBrush", popupBorder);
        UpsertBrush("ComboBoxDropDownForeground", popupFg);
        UpsertBrush("ComboBoxItemForeground", popupFg);
        UpsertBrush("ComboBoxItemForegroundPointerOver", popupFg);
        UpsertBrush("ComboBoxItemForegroundSelected", popupFg);
        UpsertBrush("ToolTipBackground", popupBg);
        UpsertBrush("ToolTipBorderBrush", popupBorder);
        UpsertBrush("ToolTipForeground", popupFg);
        ThemedDialogs.SyncOpenPopups(Root.XamlRoot);

        Root.Background = new SolidColorBrush(palette.Window);
        AppTitleBar.Background = new SolidColorBrush(Colors.Transparent);
        SidebarPanel.Background = new SolidColorBrush(Colors.Transparent);
        PlayerBar.Background = new SolidColorBrush(Colors.Transparent);
        ApplySidebarChrome(palette, animate: animateChrome);
        var cardAlpha = palette.Glass ? (byte)0xC6 : (byte)0xE8;
        SetBrush("CardBackgroundBrush", Color.FromArgb(cardAlpha, palette.Card.R, palette.Card.G, palette.Card.B));
        SetBrush("FieldBrush", Color.FromArgb(palette.Glass ? (byte)0xB8 : (byte)0xFF, palette.Field.R, palette.Field.G, palette.Field.B));

        ApplyBackdrop();
        ApplyDwm(ShouldUseDarkDwm(), forceFrameRefresh: true);
        TryEnqueueIfAlive(() => ApplyDwm(ShouldUseDarkDwm(), forceFrameRefresh: true),
            Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);
        ApplyNavIconStyle();
        UpdateSleepTimerUi();

        ThemeToggleIcon.Glyph = palette.Dark ? "\uE706" : "\uE708";
        ThemeToggleIcon.Foreground = new SolidColorBrush(QuickToggleIconColor(palette));
        var toggleTip = palette.Dark
            ? T("切换到浅色模式", "Switch to light mode")
            : T("切换到深色模式", "Switch to dark mode");
        ToolTipService.SetToolTip(ThemeToggleButton, toggleTip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ThemeToggleButton, toggleTip);

        if (!_fullPlayerOpen)
        {
            var native = AppWindow.TitleBar;
            native.ButtonForegroundColor = palette.Text;
            native.ButtonInactiveForegroundColor = palette.Faint;
            native.ButtonHoverBackgroundColor = Color.FromArgb(0x26, palette.Text.R, palette.Text.G, palette.Text.B);
            native.ButtonHoverForegroundColor = palette.Text;
            native.ButtonPressedBackgroundColor = Color.FromArgb(0x44, palette.Text.R, palette.Text.G, palette.Text.B);
        }

        ShuffleButton.Foreground = new SolidColorBrush(_state.Shuffle ? palette.Accent : palette.Muted);
        LoopButton.Foreground = new SolidColorBrush(_state.Loop == "OFF" ? palette.Muted : palette.Accent);
        UpdateBarQueueButtonVisual();

        UpdateSettingsSelection();
        UpdateContentCardBleed();
        ApplyBarLyricColor();
    }

    private Color _shellTopColor = StartupThemeService.Current.Recessed.ShellOpaqueTop;
    private CompositionRoundedRectangleGeometry? _contentCardClipGeo;
    private CompositionGeometricClip? _contentCardClip;

    private Color? _dynamicCoverSeed;
    private int _coverShellGen;
    private bool _hasRecessedColors;
    private RecessedShellColors _currentRecessed;
    private RecessedShellColors _startRecessed;
    private RecessedShellColors _targetRecessed;
    private DateTime _recessedAnimStartUtc;
    private DispatcherTimer? _recessedAnimTimer;
    private const double RecessedAnimDurationMs = 260.0;

    private SolidColorBrush? _shellSurfaceBrush;
    private SolidColorBrush? _contentCanvasBrush;
    private LinearGradientBrush? _insetTopBrush;
    private LinearGradientBrush? _insetBottomBrush;
    private LinearGradientBrush? _insetLeftBrush;
    private LinearGradientBrush? _insetRightBrush;

    private bool IsGlobalCoverBackgroundEnabled => _playbackSettings?.GlobalCoverBackground ?? true;

    private bool ShouldUseDynamicCoverShell()
    {
        if (!IsGlobalCoverBackgroundEnabled) return false;
        if (!string.IsNullOrWhiteSpace(_state.AccentColorHex)) return false;
        return _dynamicCoverSeed is not null;
    }

    private bool ShouldShowGlobalCoverBackdrop() =>
        IsGlobalCoverBackgroundEnabled
        && !_hasCustomBackground
        && !string.IsNullOrWhiteSpace(_state.CoverPath)
        && File.Exists(_state.CoverPath);

    private (double Opacity, float BlurRadius) ResolveEffectiveBackdropStyle(BackendState state)
    {
        if (ShouldShowGlobalCoverBackdrop())
        {
            return (0.85, Math.Max(Math.Clamp(state.BackgroundBlur, 0f, 48f), 22f));
        }
        return (Math.Clamp(1 - state.BackgroundDim, 0.05, 1), Math.Clamp(state.BackgroundBlur, 0f, 48f));
    }

    private string _activeGlobalCoverBackdropPath = "";

    private async Task SyncGlobalCoverBackdropAsync(bool animate = true)
    {
        if (ShouldShowGlobalCoverBackdrop())
        {
            var coverPath = _state.CoverPath!;
            if (!string.Equals(_activeGlobalCoverBackdropPath, coverPath, StringComparison.Ordinal) ||
                BackdropImage.Visibility != Visibility.Visible)
            {
                var generation = ++_backgroundGeneration;
                try
                {
                    var image = await ArtworkLoader.LoadAsync(coverPath, 960);
                    if (generation != _backgroundGeneration || !ShouldShowGlobalCoverBackdrop()) return;
                    if (image is not null)
                    {
                        _activeGlobalCoverBackdropPath = coverPath;
                        _backdropBitmap = image as BitmapImage;
                        _backdropBlurUri = coverPath;
                        BackdropImage.Source = image;
                        var (opacity, blurRadius) = ResolveEffectiveBackdropStyle(_state);
                        BackdropImage.Opacity = opacity;
                        BackdropImage.Visibility = Visibility.Visible;
                        OrbA.Visibility = Visibility.Collapsed;
                        OrbB.Visibility = Visibility.Collapsed;
                        BackdropScrim.Background = GlobalScrim();
                        _backdropBlurRadius = blurRadius;
                        _backgroundBlurSignature = "";
                        ApplyBackdropBlur();
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("MainWindow.SyncGlobalCoverBackdrop", ex.Message);
                }
            }
            ApplySidebarChrome(_palette, animate: animate);
            return;
        }

        var hadGlobalCover = !string.IsNullOrEmpty(_activeGlobalCoverBackdropPath);
        _activeGlobalCoverBackdropPath = "";
        if (!_hasCustomBackground)
        {
            if (hadGlobalCover || BackdropImage.Visibility == Visibility.Visible)
            {
                BackdropImage.Visibility = Visibility.Collapsed;
                BackdropImage.Source = null;
                _backdropBitmap = null;
                _backdropBlurUri = "";
                _backdropBlurRadius = Math.Clamp(_state.BackgroundBlur, 0f, 48f);
                _backgroundBlurSignature = "";
                ClearBackdropBlur();
                ApplyBackdrop();
            }
            else
            {
                ApplySidebarChrome(_palette, animate: animate);
            }
        }
        else
        {
            ApplySidebarChrome(_palette, animate: animate);
        }
    }

    private async Task UpdateDynamicCoverShellTintAsync(string? coverPath)
    {
        if (!IsGlobalCoverBackgroundEnabled &&
            !string.Equals(_activeNav, "playing", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        var gen = ++_coverShellGen;
        try
        {
            if (string.IsNullOrWhiteSpace(coverPath) || !File.Exists(coverPath))
            {
                if (gen != _coverShellGen) return;
                _dynamicCoverSeed = null;
                _ = SyncGlobalCoverBackdropAsync(animate: true);
                return;
            }
            var pal = await CoverPaletteExtractor.ExtractAsync(coverPath).ConfigureAwait(false);
            if (gen != _coverShellGen) return;
            var seed = pal.AccentColor.A > 0 ? pal.AccentColor : pal.OrbPrimary;
            TryEnqueueIfAlive(() =>
            {
                if (gen != _coverShellGen) return;
                _dynamicCoverSeed = seed;
                _ = SyncGlobalCoverBackdropAsync(animate: true);
            });
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.UpdateDynamicCoverShellTint", ex.Message);
        }
    }

    private void ContentCard_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateContentCardClip(e.NewSize.Width, e.NewSize.Height);
    }

    private void UpdateContentCardClip(double width, double height)
    {
        if (ContentCard is null || width <= 0 || height <= 0) return;
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(ContentCard);
            if (_contentCardClipGeo is null || _contentCardClip is null)
            {
                var compositor = visual.Compositor;
                _contentCardClipGeo = compositor.CreateRoundedRectangleGeometry();
                _contentCardClipGeo.CornerRadius = new Vector2(12f, 12f);
                _contentCardClip = compositor.CreateGeometricClip(_contentCardClipGeo);
                visual.Clip = _contentCardClip;
            }
            _contentCardClipGeo.Size = new Vector2((float)width, (float)height);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.UpdateContentCardClip", ex.Message);
        }
    }

    private void ApplySidebarChrome(ThemePalette palette, bool animate = false)
    {
        var hasWallpaperOrGlass = _hasCustomBackground || palette.Glass || ShouldShowGlobalCoverBackdrop();
        var activeSeed = ShouldUseDynamicCoverShell() ? _dynamicCoverSeed : null;
        var appearance = _appearanceOverride ?? _state.Appearance;
        var target = RecessedShellPalette.Derive(palette, appearance, hasWallpaperOrGlass, activeSeed);

        // When global cover background is OFF, keep outer shell (titlebar/sidebar/player bar)
        // 100% locked to the active theme, while allowing ONLY the inner recessed shadow inside
        // the CornerRadius="12" Now Playing viewport to softly adapt to the playing cover.
        if (!IsGlobalCoverBackgroundEnabled &&
            string.Equals(_activeNav, "playing", StringComparison.OrdinalIgnoreCase) &&
            _dynamicCoverSeed is { } playingSeed)
        {
            var innerOnly = RecessedShellPalette.Derive(palette, appearance, hasWallpaperOrGlass, playingSeed);
            target = target with { ShadowBase = innerOnly.ShadowBase };
        }

        _shellTopColor = target.ShellOpaqueTop;

        var transparentBrush = new SolidColorBrush(Colors.Transparent);
        SetBrush("ShellDividerBrush", Colors.Transparent);
        SetBrush("ContentCanvasBorderBrush", Colors.Transparent);
        SetBrush("TableSurfaceBrush", Colors.Transparent);

        Application.Current.Resources["SidebarSurfaceBrush"] = transparentBrush;
        SidebarChrome.Background = transparentBrush;
        SidebarChrome.BorderBrush = transparentBrush;

        if (ContentCard is not null)
        {
            ContentCard.BorderThickness = new Thickness(0);
            ContentCard.BorderBrush = transparentBrush;
            if (ContentCard.ActualWidth > 0 && ContentCard.ActualHeight > 0)
            {
                UpdateContentCardClip(ContentCard.ActualWidth, ContentCard.ActualHeight);
            }
        }
        if (SettingsPanelSurface is not null)
        {
            SettingsPanelSurface.Background = transparentBrush;
        }
        if (SettingsPanel is not null)
        {
            SettingsPanel.BorderBrush = transparentBrush;
        }
        if (SettingsBlur is not null)
        {
            SettingsBlur.Visibility = Visibility.Collapsed;
        }
        if (PlayerBarHairline is not null)
        {
            PlayerBarHairline.Background = transparentBrush;
            PlayerBarHairline.Visibility = Visibility.Collapsed;
        }

        TransitionRecessedShell(target, animate && _hasRecessedColors);
        ApplyPlayerBarChrome(palette);
    }

    private void EnsureRecessedBrushes()
    {
        if (_shellSurfaceBrush is null)
        {
            _shellSurfaceBrush = new SolidColorBrush(Colors.Transparent);
            if (ShellSurface is not null) ShellSurface.Background = _shellSurfaceBrush;
        }
        if (_contentCanvasBrush is null)
        {
            _contentCanvasBrush = new SolidColorBrush(Colors.Transparent);
            if (ContentCard is not null) ContentCard.Background = _contentCanvasBrush;
        }
        if (_insetTopBrush is null)
        {
            _insetTopBrush = CreateEdgeGradientBrush(new Windows.Foundation.Point(0, 0), new Windows.Foundation.Point(0, 1));
            if (InsetShadowTop is not null) InsetShadowTop.Background = _insetTopBrush;
        }
        if (_insetBottomBrush is null)
        {
            _insetBottomBrush = CreateEdgeGradientBrush(new Windows.Foundation.Point(0, 1), new Windows.Foundation.Point(0, 0));
            if (InsetShadowBottom is not null) InsetShadowBottom.Background = _insetBottomBrush;
        }
        if (_insetLeftBrush is null)
        {
            _insetLeftBrush = CreateEdgeGradientBrush(new Windows.Foundation.Point(0, 0), new Windows.Foundation.Point(1, 0));
            if (InsetShadowLeft is not null) InsetShadowLeft.Background = _insetLeftBrush;
        }
        if (_insetRightBrush is null)
        {
            _insetRightBrush = CreateEdgeGradientBrush(new Windows.Foundation.Point(1, 0), new Windows.Foundation.Point(0, 0));
            if (InsetShadowRight is not null) InsetShadowRight.Background = _insetRightBrush;
        }
    }

    private static LinearGradientBrush CreateEdgeGradientBrush(Windows.Foundation.Point start, Windows.Foundation.Point end)
    {
        var brush = new LinearGradientBrush { StartPoint = start, EndPoint = end };
        brush.GradientStops.Add(new GradientStop { Offset = 0.0, Color = Colors.Transparent });
        brush.GradientStops.Add(new GradientStop { Offset = 0.30, Color = Colors.Transparent });
        brush.GradientStops.Add(new GradientStop { Offset = 0.66, Color = Colors.Transparent });
        brush.GradientStops.Add(new GradientStop { Offset = 1.0, Color = Colors.Transparent });
        return brush;
    }

    private static void UpdateEdgeGradientBrush(LinearGradientBrush? brush, Color baseColor, double peakAlpha)
    {
        if (brush is null || brush.GradientStops.Count < 4) return;
        static Color WithAlpha(Color c, double a) =>
            Color.FromArgb((byte)Math.Clamp((int)Math.Round(a * 255.0), 0, 255), c.R, c.G, c.B);
        brush.GradientStops[0].Color = WithAlpha(baseColor, peakAlpha);
        brush.GradientStops[1].Color = WithAlpha(baseColor, peakAlpha * 0.45);
        brush.GradientStops[2].Color = WithAlpha(baseColor, peakAlpha * 0.14);
        brush.GradientStops[3].Color = WithAlpha(baseColor, 0.0);
    }

    private void RenderRecessedShell(RecessedShellColors c)
    {
        EnsureRecessedBrushes();
        _currentRecessed = c;
        _hasRecessedColors = true;

        _shellSurfaceBrush!.Color = c.ShellColor;
        _contentCanvasBrush!.Color = c.ContentColor;
        SetBrush("ContentCanvasBrush", c.ContentColor);

        if (InsetShadowTop is not null) InsetShadowTop.Height = c.TopExtent;
        if (InsetShadowBottom is not null) InsetShadowBottom.Height = c.BottomExtent;
        if (InsetShadowLeft is not null) InsetShadowLeft.Width = c.SideExtent;
        if (InsetShadowRight is not null) InsetShadowRight.Width = c.SideExtent;

        UpdateEdgeGradientBrush(_insetTopBrush, c.ShadowBase, c.TopAlpha);
        UpdateEdgeGradientBrush(_insetBottomBrush, c.ShadowBase, c.BottomAlpha);
        UpdateEdgeGradientBrush(_insetLeftBrush, c.ShadowBase, c.LeftAlpha);
        UpdateEdgeGradientBrush(_insetRightBrush, c.ShadowBase, c.RightAlpha);
    }

    private void TransitionRecessedShell(RecessedShellColors target, bool animate)
    {
        if (!animate)
        {
            _recessedAnimTimer?.Stop();
            RenderRecessedShell(target);
            return;
        }
        _startRecessed = _currentRecessed;
        _targetRecessed = target;
        _recessedAnimStartUtc = DateTime.UtcNow;
        if (_recessedAnimTimer is null)
        {
            _recessedAnimTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _recessedAnimTimer.Tick += (_, _) =>
            {
                var elapsed = (DateTime.UtcNow - _recessedAnimStartUtc).TotalMilliseconds;
                var rawT = Math.Clamp(elapsed / RecessedAnimDurationMs, 0.0, 1.0);
                // Cubic ease-out for silky synchronized shell + shadow transition
                var eased = 1.0 - Math.Pow(1.0 - rawT, 3.0);
                RenderRecessedShell(RecessedShellColors.Lerp(_startRecessed, _targetRecessed, eased));
                if (rawT >= 1.0)
                {
                    _recessedAnimTimer.Stop();
                }
            };
        }
        if (!_recessedAnimTimer.IsEnabled)
        {
            _recessedAnimTimer.Start();
        }
    }

    private void ApplyPlayerBarChrome(ThemePalette palette)
    {
        var transparentBrush = new SolidColorBrush(Colors.Transparent);
        Application.Current.Resources["PlayerBarSurfaceBrush"] = transparentBrush;
        PlayerBarSurface.Background = transparentBrush;
        UpdateBarFavorite(_state.Track);
    }

    private readonly LyricsSessionStore _lyricsStore = new();
    private string _barCurrentLyric = "";

    private void UpdateBarFormatBadge(TrackInfo? track)
    {
        var badge = TrackFormatters.FormatQualityBadge(track);
        var hasVersions = track?.Versions is { Count: >= 2 };
        BarFormatText.Text = badge.Text;
        BarFormatChevron.Visibility = hasVersions ? Visibility.Visible : Visibility.Collapsed;
        BarFormatBadge.Visibility = badge.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (badge.Tooltip.Length > 0)
        {
            var tip = new ToolTip
            {
                Content = badge.Tooltip,
                RequestedTheme = ThemedDialogs.IsAppDark ? ElementTheme.Dark : ElementTheme.Light,
            };
            ToolTipService.SetToolTip(BarFormatBadge, tip);
        }
        else
        {
            ToolTipService.SetToolTip(BarFormatBadge, null);
        }

        var isDark = ThemedDialogs.IsAppDark;
        if (badge.Style == TrackFormatters.QualityVisualStyle.Premium)
        {
            var fg = new SolidColorBrush(isDark
                ? Color.FromArgb(255, 246, 200, 82)
                : Color.FromArgb(255, 168, 108, 0));
            BarFormatText.Foreground = fg;
            BarFormatChevron.Foreground = fg;
            BarFormatBadge.Background = new SolidColorBrush(isDark
                ? Color.FromArgb(34, 246, 200, 82)
                : Color.FromArgb(28, 204, 138, 0));
            BarFormatBadge.BorderBrush = new SolidColorBrush(isDark
                ? Color.FromArgb(105, 246, 200, 82)
                : Color.FromArgb(95, 184, 120, 0));
        }
        else if (badge.Style == TrackFormatters.QualityVisualStyle.Lossless)
        {
            var fg = new SolidColorBrush(isDark
                ? Color.FromArgb(255, 77, 212, 232)
                : Color.FromArgb(255, 11, 122, 148));
            BarFormatText.Foreground = fg;
            BarFormatChevron.Foreground = fg;
            BarFormatBadge.Background = new SolidColorBrush(isDark
                ? Color.FromArgb(34, 56, 198, 224)
                : Color.FromArgb(26, 14, 148, 178));
            BarFormatBadge.BorderBrush = new SolidColorBrush(isDark
                ? Color.FromArgb(102, 56, 198, 224)
                : Color.FromArgb(92, 14, 148, 178));
        }
        else
        {
            var fg = (Brush)Application.Current.Resources["MutedBrush"];
            BarFormatText.Foreground = fg;
            BarFormatChevron.Foreground = fg;
            BarFormatBadge.Background = (Brush)Application.Current.Resources["FieldBrush"];
            BarFormatBadge.BorderBrush = (Brush)Application.Current.Resources["HairlineBrush"];
        }
    }

    private void BarFormatBadge_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        var track = _state.Track;
        if (_backend is null || track is null) return;
        e.Handled = true;
        var flyout = TrackFormatters.BuildQualitySwitcherFlyout(track, key =>
        {
            _ = SwitchVersionSafeAsync(key);
        });
        flyout.ShowAt(BarFormatBadge);
    }

    private async Task SwitchVersionSafeAsync(string key)
    {
        if (_backend is null) return;
        try
        {
            _lyricsStore.PrepareVersionSwitch(key);
            await _backend.SwitchVersionAsync(key);
            _collectionCache.Clear();
            _homeView?.MarkDirty();
            _searchView?.RefreshIfActive();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.SwitchVersion", $"Failed switching version to {key}: {ex.Message}");
        }
    }

    private void UpdateBarFavorite(TrackInfo? track)
    {
        var hasTrack = track is not null && !string.IsNullOrWhiteSpace(track.Key);
        BarFavoriteButton.IsEnabled = hasTrack;
        BarFavoriteButton.Opacity = hasTrack ? 1.0 : 0.4;
        var fav = track?.IsFavorite == true;
        BarFavoriteIcon.Glyph = fav ? "\uEB52" : "\uEB51";
        BarFavoriteIcon.Foreground = new SolidColorBrush(fav ? _palette.Accent : _palette.Muted);
    }

    private async void BarFavorite_Click(object sender, RoutedEventArgs e)
    {
        var track = _state.Track;
        if (track is null || string.IsNullOrWhiteSpace(track.Key)) return;
        try
        {
            var nextFav = !track.IsFavorite;
            BarFavoriteIcon.Glyph = nextFav ? "\uEB52" : "\uEB51";
            BarFavoriteIcon.Foreground = new SolidColorBrush(nextFav ? _palette.Accent : _palette.Muted);
            await _backend.ToggleFavoriteAsync(track.Key);
        }
        catch (Exception ex) { AppLogger.Error("MainWindow.BarFavorite_Click", "Toggle favorite failed", ex); }
    }

    private void BarCoverButton_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        BarCoverExpandBadge.Opacity = 1.0;
    }

    private void BarCoverButton_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        BarCoverExpandBadge.Opacity = 0.0;
    }

    private void BarLyric_Click(object sender, RoutedEventArgs e)
    {
        if (_currentLocation is { Kind: "main", Route: "playing" } && string.IsNullOrEmpty(_currentLocation.SubTab)) return;
        Navigate(new NavLocation("main", "playing"));
    }

    private void PlayerBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        if (width > 0)
        {
            BarProgressHost.Width = Math.Clamp(width * 0.36, 240, 380);
        }
        UpdateBarLyricVisibility();
    }

    private long _barLyricPosAnchorMs;
    private long _barLyricPosAnchorTicks;
    private long _barLyricLastRenderTicks;
    private bool _barLyricRenderHooked;

    private void UpdateBarLyricState(BackendState state)
    {
        _barLyricPosAnchorMs = state.Position;
        _barLyricPosAnchorTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        _lyricsStore.UpdateFromState(state);
        SyncBarLyricFromStore();
    }

    private void SyncBarLyricFromStore()
    {
        var active = _lyricsStore.CurrentLineText;
        if (active != _barCurrentLyric)
        {
            _barCurrentLyric = active;
            BarLyricText.Text = active;
            ThemedDialogs.SetToolTip(
                BarLyricButton,
                string.IsNullOrWhiteSpace(active) ? T("打开正在播放", "Open Now Playing") : active);
            UpdateBarLyricVisibility();
        }
        ApplyBarLyricColor();
        UpdateBarLyricRenderHook();
    }

    private (Color Lit, Color Unsung) ResolveBarLyricColors()
    {
        var lit = _lyricsStore.ColorState.ActiveLitColor;
        var baseCol = _palette.Dark
            ? Color.FromArgb(255, 255, 255, 255)
            : _palette.Accent;
        var litLum = (0.2126 * lit.R + 0.7152 * lit.G + 0.0722 * lit.B) / 255.0;
        var compatible = _palette.Dark ? litLum >= 0.50 : litLum <= 0.48;
        var blend = compatible ? 0.65 : 0.20;
        var r = (byte)Math.Clamp((int)Math.Round(baseCol.R + (lit.R - baseCol.R) * blend), 0, 255);
        var g = (byte)Math.Clamp((int)Math.Round(baseCol.G + (lit.G - baseCol.G) * blend), 0, 255);
        var b = (byte)Math.Clamp((int)Math.Round(baseCol.B + (lit.B - baseCol.B) * blend), 0, 255);
        var resolvedLit = Color.FromArgb(255, r, g, b);
        var resolvedUnsung = _palette.Dark
            ? Color.FromArgb(104, 224, 232, 246)
            : Color.FromArgb(104, 42, 48, 60);
        return (resolvedLit, resolvedUnsung);
    }

    private double GetBarLyricInterpolatedPosMs()
    {
        if (_state.Playing && _barLyricPosAnchorTicks > 0)
        {
            var elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - _barLyricPosAnchorTicks)
                * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            return _barLyricPosAnchorMs + Math.Clamp(elapsedMs, 0.0, 4000.0);
        }
        return _barLyricPosAnchorMs;
    }

    private bool TryComputeActiveBarLyricProgress(double posMs, out double progress)
    {
        progress = 1.0;
        var cues = _lyricsStore.ActiveCues;
        var idx = _lyricsStore.CurrentLineIndex;
        if (idx < 0 || idx >= cues.Count) return false;
        var cue = cues[idx];
        var words = cue.Words;
        if (words is { Count: > 0 })
        {
            var totalChars = 0;
            for (var i = 0; i < words.Count; i++)
            {
                totalChars += Math.Max(1, (words[i].Text ?? "").Length);
            }
            if (totalChars <= 0) return false;

            var nextLineAt = idx + 1 < cues.Count && cues[idx + 1].At > cue.At
                ? (double)cues[idx + 1].At
                : (double)cue.At + Math.Max(1800.0, totalChars * 280.0);

            double litChars = 0.0;
            for (var i = 0; i < words.Count; i++)
            {
                var w = words[i];
                var wLen = Math.Max(1, (w.Text ?? "").Length);
                var wStart = (double)w.At;
                var wEnd = i + 1 < words.Count && words[i + 1].At > w.At
                    ? (double)words[i + 1].At
                    : Math.Max(wStart + Math.Max(180.0, wLen * 160.0), nextLineAt);
                if (posMs >= wEnd)
                {
                    litChars += wLen;
                }
                else if (posMs > wStart)
                {
                    var frac = Math.Clamp((posMs - wStart) / Math.Max(1.0, wEnd - wStart), 0.0, 1.0);
                    litChars += wLen * frac;
                    break;
                }
                else
                {
                    break;
                }
            }
            progress = Math.Clamp(litChars / totalChars, 0.0, 1.0);
            return true;
        }

        // Line-level timed LRC: smooth linear sweep across the active line duration.
        if (cue.At >= 0)
        {
            var lineStart = (double)cue.At;
            var fallbackDur = Math.Max(2600.0, Math.Max(1, (cue.Text ?? "").Trim().Length) * 280.0);
            var lineEnd = idx + 1 < cues.Count && cues[idx + 1].At > cue.At
                ? (double)cues[idx + 1].At
                : (_state.Length > cue.At ? Math.Min((double)_state.Length, lineStart + fallbackDur) : lineStart + fallbackDur);
            progress = Math.Clamp((posMs - lineStart) / Math.Max(300.0, lineEnd - lineStart), 0.0, 1.0);
            return true;
        }

        return false;
    }

    private void ApplyBarLyricColor()
    {
        if (BarLyricText is null) return;
        var (lit, unsung) = ResolveBarLyricColors();
        var posMs = GetBarLyricInterpolatedPosMs();
        if (TryComputeActiveBarLyricProgress(posMs, out var progress))
        {
            // Assign a fresh LinearGradientBrush so WinUI 3's DirectWrite text layer always repaints the sweep edge.
            var edge = Math.Min(1.0, progress + 0.055);
            var brush = new LinearGradientBrush
            {
                StartPoint = new Windows.Foundation.Point(0, 0.5),
                EndPoint = new Windows.Foundation.Point(1, 0.5),
            };
            brush.GradientStops.Add(new GradientStop { Offset = 0.0, Color = lit });
            brush.GradientStops.Add(new GradientStop { Offset = progress, Color = lit });
            brush.GradientStops.Add(new GradientStop { Offset = edge, Color = unsung });
            brush.GradientStops.Add(new GradientStop { Offset = 1.0, Color = unsung });
            BarLyricText.Foreground = brush;
        }
        else
        {
            BarLyricText.Foreground = new SolidColorBrush(lit);
        }
    }

    private void UpdateBarLyricRenderHook()
    {
        var cues = _lyricsStore.ActiveCues;
        var idx = _lyricsStore.CurrentLineIndex;
        var hasTimedCue = idx >= 0 && idx < cues.Count && (cues[idx].Words is { Count: > 0 } || cues[idx].At >= 0);
        var shouldRun = !IsCleaningUp
            && _uiActive
            && _state.Playing
            && BarLyricButton.Visibility == Visibility.Visible
            && hasTimedCue;

        if (shouldRun && !_barLyricRenderHooked)
        {
            _barLyricRenderHooked = true;
            _barLyricLastRenderTicks = 0;
            CompositionTarget.Rendering += OnBarLyricRendering;
        }
        else if (!shouldRun && _barLyricRenderHooked)
        {
            UnhookBarLyricRender();
        }
    }

    private void UnhookBarLyricRender()
    {
        if (!_barLyricRenderHooked) return;
        _barLyricRenderHooked = false;
        CompositionTarget.Rendering -= OnBarLyricRendering;
    }

    private void OnBarLyricRendering(object? sender, object e)
    {
        if (IsCleaningUp || !_uiActive || !_state.Playing || BarLyricButton.Visibility != Visibility.Visible)
        {
            UnhookBarLyricRender();
            return;
        }
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_barLyricLastRenderTicks > 0 &&
            (now - _barLyricLastRenderTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency < 30.0)
        {
            return;
        }
        _barLyricLastRenderTicks = now;
        ApplyBarLyricColor();
    }

    private void UpdateBarLyricVisibility()
    {
        var onFullPlayer = _fullPlayerOpen;
        var wideEnough = PlayerBar.ActualWidth >= 860;
        var hasText = !string.IsNullOrWhiteSpace(_barCurrentLyric);
        BarLyricButton.Visibility = !onFullPlayer && wideEnough && hasText ? Visibility.Visible : Visibility.Collapsed;
        UpdateBarLyricRenderHook();
    }

    private void OpenNowPlaying_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        e.Handled = true;
        OpenFullNowPlaying();
    }

    private void BarTrackInfo_Tapped(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (_currentLocation is { Kind: "main", Route: "playing" } && string.IsNullOrEmpty(_currentLocation.SubTab)) return;
        Navigate(new NavLocation("main", "playing"));
    }

    private void ToggleFullNowPlaying_Click(object sender, RoutedEventArgs e)
    {
        if (_fullPlayerOpen && ReferenceEquals(FullPlayerHost.Content, _nowPlayingView))
        {
            ExitFullNowPlaying();
        }
        else
        {
            OpenFullNowPlaying();
        }
    }

    private void OpenFullNowPlaying()
    {
        if (_currentLocation is { Route: "playing", SubTab: "expanded" })
        {
            SetExpandedPlayer(true);
            return;
        }
        Navigate(new NavLocation("main", "playing", SubTab: "expanded"));
    }

    private void ExitFullNowPlaying()
    {
        if (_currentLocation is { Route: "playing", SubTab: "expanded" } && _historyIndex > 0)
        {
            GoBack();
            return;
        }
        SetExpandedPlayer(false);
    }

    private void ApplyBackdrop()
    {
        ApplySidebarChrome(_palette);
        if (_hasCustomBackground || ShouldShowGlobalCoverBackdrop())
        {
            // The image is shown by ApplyBackdropImage / SyncGlobalCoverBackdropAsync;
            // the global scrim unifies every region over it.
            OrbA.Visibility = Visibility.Collapsed;
            OrbB.Visibility = Visibility.Collapsed;
            BackdropScrim.Background = GlobalScrim();
            ScheduleBorderMatch();
            return;
        }
        if (!_palette.Glass)
        {
            OrbA.Visibility = Visibility.Collapsed;
            OrbB.Visibility = Visibility.Collapsed;
            BackdropImage.Visibility = Visibility.Collapsed;
            BackdropBase.Background = new SolidColorBrush(_palette.Window);
            BackdropScrim.Background = new SolidColorBrush(Colors.Transparent);
            return;
        }
        BackdropImage.Visibility = Visibility.Collapsed;
        OrbA.Visibility = Visibility.Visible;
        OrbB.Visibility = Visibility.Visible;
        BackdropBase.Background = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1),
            GradientStops =
            {
                new GradientStop { Offset = 0, Color = _palette.GradientTop },
                new GradientStop { Offset = 1, Color = _palette.GradientBottom },
            },
        };
        OrbA.Fill = OrbBrush(_palette.OrbA);
        OrbB.Fill = OrbBrush(_palette.OrbB);
        BackdropScrim.Background = GlobalScrim();
        ScheduleBorderMatch();
    }

    /// <summary>
    /// One tint over the whole window keeps text readable on custom artwork. It is the only
    /// full-window overlay; regions never add their own scrim or panel background.
    /// </summary>
    private Brush GlobalScrim()
    {
        byte alpha;
        if (_hasCustomBackground)
        {
            alpha = _palette.Glass ? (byte)0x70 : _palette.Dark ? (byte)0x9A : (byte)0x8A;
        }
        else if (ShouldShowGlobalCoverBackdrop())
        {
            // High-contrast frosted veil over blurred song cover so text-dense pages (e.g. Settings) stay crisp.
            alpha = _palette.Dark ? (byte)0xA8 : (byte)0x9C;
        }
        else if (_palette.Glass)
        {
            alpha = 0x28;
        }
        else
        {
            return new SolidColorBrush(Colors.Transparent);
        }
        return new SolidColorBrush(Color.FromArgb(alpha, _palette.Window.R, _palette.Window.G, _palette.Window.B));
    }

    private async void ApplyBackdropImage(BackendState state)
    {
        var generation = ++_backgroundGeneration;
        try
        {
            BackdropImage.Visibility = Visibility.Collapsed;
            BackdropBase.Background = new SolidColorBrush(_palette.Window);
            if (!string.IsNullOrWhiteSpace(state.BackgroundFile) && File.Exists(state.BackgroundFile))
            {
                var image = await ArtworkLoader.LoadAsync(state.BackgroundFile, 1920);
                if (generation != _backgroundGeneration) return;
                if (image is not null)
                {
                    _backdropBitmap = image as BitmapImage;
                    _backdropBlurUri = state.BackgroundFile;
                    BackdropImage.Source = image;
                    BackdropImage.Visibility = Visibility.Visible;
                    BackdropScrim.Background = GlobalScrim();
                    ApplyBackdropBlur();
                    ScheduleBorderMatch();
                    return;
                }
            }
            if (!string.IsNullOrWhiteSpace(state.BackgroundUrl))
            {
                try
                {
                    var remoteImage = await ArtworkLoader.LoadRemoteAsync(state.BackgroundUrl, 1920);
                    if (generation != _backgroundGeneration) return;
                    if (remoteImage is not null)
                    {
                        _backdropBitmap = remoteImage as BitmapImage;
                        _backdropBlurUri = state.BackgroundUrl;
                        BackdropImage.Source = remoteImage;
                        BackdropImage.Visibility = Visibility.Visible;
                        BackdropScrim.Background = GlobalScrim();
                        ApplyBackdropBlur();
                        ScheduleBorderMatch();
                        return;
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("MainWindow.ApplyBackdropImage", $"Remote backdrop failed: {ex.Message}");
                    BackdropImage.Visibility = Visibility.Collapsed;
                }
            }
            // A custom background that cannot be decoded must not leave a blank white window.
            _hasCustomBackground = false;
            _backdropBitmap = null;
            _backdropBlurUri = "";
            ClearBackdropBlur();
            ApplyBackdrop();
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.ApplyBackdropImage", "ApplyBackdropImage failed", ex);
        }
    }

    private static RadialGradientBrush OrbBrush(Color color)
    {
        var brush = new RadialGradientBrush();
        brush.GradientStops.Add(new GradientStop { Offset = 0, Color = Color.FromArgb(0x66, color.R, color.G, color.B) });
        brush.GradientStops.Add(new GradientStop { Offset = 1, Color = Color.FromArgb(0x00, color.R, color.G, color.B) });
        return brush;
    }

    private static void SetBrush(string key, Color color)
    {
        if (Application.Current.Resources.TryGetValue(key, out var value) && value is SolidColorBrush brush)
        {
            brush.Color = color;
        }
    }

    private async Task SetAppearanceAsync(string appearance)
    {
        if (string.IsNullOrWhiteSpace(appearance)) return;
        _appearanceOverride = appearance;
        _themeSignature = "";
        ApplyTheme();
        if (SettingsPanel.Visibility == Visibility.Visible)
        {
            _buildingExtraSettings = true;
            try { BuildAppearanceThemeRows(); }
            finally { _buildingExtraSettings = false; }
        }
        if (_backend is not null)
        {
            await _backend.SendAsync("appearance", ("value", appearance));
        }
    }

    private async void ThemeToggle_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var next = _palette.Dark ? "LIGHT_BLUE" : "DARK";
            await SetAppearanceAsync(next);
        }
        catch (Exception ex) { AppLogger.Error("MainWindow.ThemeToggle_Click", "Theme toggle failed", ex); }
    }

    private async void Appearance_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string appearance }) return;
        try { await SetAppearanceAsync(appearance); }
        catch (Exception ex) { AppLogger.Error("MainWindow.Appearance_Click", "Appearance switch failed", ex); }
    }

    private async Task SetThemeFamilyAsync(string family)
    {
        if (string.IsNullOrWhiteSpace(family)) return;
        _familyOverride = family;
        _themeSignature = "";
        ApplyTheme();
        if (_backend is not null)
        {
            await _backend.SendAsync("themeFamily", ("value", family));
        }
    }

    private async void ThemeFamily_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string family }) return;
        try { await SetThemeFamilyAsync(family); }
        catch (Exception ex) { AppLogger.Error("MainWindow.ThemeFamily_Click", "Theme family switch failed", ex); }
    }

    private async void ChooseBackground_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FileOpenPicker();
            InitializeWithWindow.Initialize(picker, _hwnd);
            picker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
            foreach (var extension in new[] { ".png", ".jpg", ".jpeg", ".webp", ".bmp" })
            {
                picker.FileTypeFilter.Add(extension);
            }
            var file = await picker.PickSingleFileAsync();
            if (file is null) return;
            BackgroundPathText.Text = file.Path;
            await _backend.SendAsync("backgroundFile", ("value", file.Path));
        }
        catch (Exception ex) { AppLogger.Error("MainWindow.ChooseBackground_Click", "Choose background failed", ex); }
    }

    private async void ClearBackground_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _backgroundGeneration++;
            BackgroundPathText.Text = T("未设置自定义背景", "No custom background");
            _hasCustomBackground = false;
            _backgroundSignature = "|";
            _backdropBitmap = null;
            _backdropBlurUri = "";
            ClearBackdropBlur();
            BackdropImage.Source = null;
            BackdropImage.Visibility = Visibility.Collapsed;
            _themeSignature = "";
            ApplyTheme();
            await _backend.SendAsync("clearBackground");
        }
        catch (Exception ex) { AppLogger.Error("MainWindow.ClearBackground_Click", "Clear background failed", ex); }
    }

    private async Task LoadLocalizationAsync(string language)
    {
        if (_localizationLoading) { _queuedLanguage = language; return; }
        _localizationLoading = true;
        try
        {
            var payload = await _backend.RequestStringsAsync();
            if (payload.Values.Count == 0) { _backendLanguage = ""; return; }
            if (_queuedLanguage != null) return;
            LanguageCatalog.Options = payload.Languages;
            LocalizationService.Apply(payload.Language, LanguageCode(payload.Language), payload.Values);
            ApplyLocalizedChrome();
            // Enqueue at Low priority so any open language ComboBox popup closes cleanly before rebuilding settings UI.
            TryEnqueueIfAlive(ApplyLocalizationUi,
                Microsoft.UI.Dispatching.DispatcherQueuePriority.Low);
        }
        catch (Exception ex)
        {
            _backendLanguage = "";
            Log("localization failed: " + ex.Message);
        }
        finally
        {
            _localizationLoading = false;
            if (_queuedLanguage is { } next)
            {
                _queuedLanguage = null;
                _backendLanguage = next;
                _ = LoadLocalizationAsync(next);
            }
        }
    }

    private void ApplyLocalizationUi()
    {
        var location = _currentLocation ?? new NavLocation("main", "home");
        ApplyLocalizedChrome();
        _settingsCategoriesBuilt = false;
        BuildSettingsCategories();
        BuildNav();
        BuildGeneralSettings();
        BuildServerSettingsPage();
        BuildPluginsSettingsPage();
        BuildAudioSettingsPage();
        BuildAppearanceSettingsPage();
        BuildLyricsSettingsPage();
        BuildShortcutSettingsPage();
        BuildAboutSettingsPage();
        _searchView?.RefreshLocalization();
        _homeView?.RefreshLocalization();
        _nowPlayingView?.RefreshLocalization();
        _albumView?.RefreshLocalization();
        _playlistsView?.RefreshLocalization();
        _queueView?.RefreshLocalization();
        _radioView?.RefreshLocalization();
        _onlineLibraryView?.RefreshLocalization();
        _recentPlaysView?.RefreshLocalization();
        _listeningStatsView?.RefreshLocalization();
        _offlineCacheView?.RefreshLocalization();
        _ambientView?.RefreshLocalization();
        _togetherView?.RefreshLocalization();
        _desktopLyrics?.RefreshLocalization();
        _trayMenu?.RefreshLocalization();
        foreach (var cachedAlbum in _albumCache.Values)
        {
            cachedAlbum.RefreshLocalization();
        }
        foreach (var cachedCollection in _collectionCache.Values)
        {
            cachedCollection.RefreshLocalization();
        }
        if (_activeCollection is not null && !_collectionCache.Values.Contains(_activeCollection))
        {
            _activeCollection.RefreshLocalization();
        }
        ApplyLocation(location);
        BuildMigrationStatusList();
    }

    private static string LanguageCode(string language) => language switch
    {
        "CHINESE" => "zh-CN",
        "TRADITIONAL_TW" => "zh-TW",
        "TRADITIONAL_HK" => "zh-HK",
        "ENGLISH" => "en",
        "GERMAN" => "de",
        "FRENCH" => "fr",
        "RUSSIAN" => "ru",
        "SPANISH" => "es",
        "PORTUGUESE_PT" => "pt-PT",
        "PORTUGUESE_BR" => "pt-BR",
        "JAPANESE" => "ja",
        "KOREAN" => "ko",
        "DUTCH" => "nl",
        "ITALIAN" => "it",
        "POLISH" => "pl",
        "UKRAINIAN" => "uk",
        "CZECH" => "cs",
        "SWEDISH" => "sv",
        "HUNGARIAN" => "hu",
        _ => "en",
    };

    private void ApplyLocalizedChrome()
    {
        _trayMenu?.RefreshLocalization();
        ToolTipService.SetToolTip(BarCoverButton, T("展开全窗口播放页", "Expand full-window player"));
        ToolTipService.SetToolTip(BarTrackInfoHotspot, T("打开正在播放", "Open Now Playing"));
        ToolTipService.SetToolTip(BarFavoriteButton, T("收藏 / 取消收藏", "Favorite / Unfavorite"));
        ToolTipService.SetToolTip(ShuffleButton, T("随机播放", "Shuffle"));
        ToolTipService.SetToolTip(BarPrevButton, T("上一首", "Previous"));
        ToolTipService.SetToolTip(BarPlayButton, T("播放 / 暂停", "Play / Pause"));
        ToolTipService.SetToolTip(BarNextButton, T("下一首", "Next"));
        ToolTipService.SetToolTip(LoopButton, T("循环模式", "Loop mode"));
        ToolTipService.SetToolTip(BarLyricButton, T("打开正在播放", "Open Now Playing"));
        ToolTipService.SetToolTip(BarMuteButton, _state.Volume == 0 ? T("取消静音", "Unmute") : T("静音", "Mute"));
        ToolTipService.SetToolTip(BarQueueButton, T("播放队列", "Play queue"));
        UpdateSleepTimerUi();
        var toggleTip = _palette.Dark
            ? T("切换到浅色模式", "Switch to light mode")
            : T("切换到深色模式", "Switch to dark mode");
        ToolTipService.SetToolTip(ThemeToggleButton, toggleTip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ThemeToggleButton, toggleTip);
        if (_state.Track is null)
        {
            BarTitle.Text = T("未在播放", "Not playing");
            BarArtist.Text = T("选择一首歌曲开始播放", "Choose a song to start");
        }
    }

    /// <summary>Visible migration ledger: every registered route with its real status.</summary>
    private void BuildMigrationStatusList()
    {
        if (MigrationStatusList is null) return;
        MigrationStatusList.Children.Clear();
        foreach (var route in NavigationRegistry.Routes)
        {
            var row = new Grid { Padding = new Thickness(0, 3, 0, 3), ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var label = new TextBlock
            {
                Text = LocalizationService.Get(route.LabelKey),
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var key = new TextBlock
            {
                Text = route.Key,
                FontSize = 11,
                Foreground = (Brush)Application.Current.Resources["FaintBrush"],
                VerticalAlignment = VerticalAlignment.Center,
            };
            var status = new TextBlock
            {
                Text = LocalizationService.StatusText(route.Status),
                FontSize = 11,
                Foreground = route.Status == FeatureStatus.Verified
                    ? (Brush)Application.Current.Resources["OkBrush"]
                    : (Brush)Application.Current.Resources["MutedBrush"],
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(key, 1);
            Grid.SetColumn(status, 2);
            row.Children.Add(label);
            row.Children.Add(key);
            row.Children.Add(status);
            var note = NavigationRegistry.NoteOf(route.Key);
            if (!string.IsNullOrWhiteSpace(note)) ToolTipService.SetToolTip(row, note);
            MigrationStatusList.Children.Add(row);
        }
    }

    private void SettingsTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && tag != _settingsTab)
        {
            ApplySettingsTab(tag);
            PushSubTabHistory(tag);
        }
    }

    private void ApplySettingsTab(string tab)
    {
        BuildSettingsCategories();
        _settingsTab = tab;
        if (tab != "servers") _uploadTimer?.Stop();
        foreach (var pair in _settingsCategoryPanels)
        {
            pair.Value.Visibility = pair.Key == tab ? Visibility.Visible : Visibility.Collapsed;
        }
        var selected = (Brush)Application.Current.Resources["SelectedBrush"];
        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        foreach (var button in SettingsTabBar.Children.OfType<Button>())
        {
            var active = button.Tag as string == tab;
            var (glyph, label) = (button.Tag as string) switch
            {
                "general" => ("\uE713", T("常规", "General")),
                "servers" => ("\uE753", T("服务器", "Servers")),
                "plugins" => ("\uEA86", T("插件管理", "Plugin management")),
                "audio" => ("\uE767", T("音频", "Audio")),
                "appearance" => ("\uE790", T("外观", "Appearance")),
                "lyrics" => ("\uE8D2", T("歌词", "Lyrics")),
                "shortcuts" => ("\uE765", T("快捷键", "Shortcuts")),
                _ => ("\uE946", T("关于", "About")),
            };
            var isAbout = string.Equals(button.Tag as string, "about", StringComparison.Ordinal);
            if (button.Content is not StackPanel content || content.Tag as string != label)
            {
                var tabContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Tag = label };
                tabContent.Children.Add(new FontIcon { Glyph = glyph, FontSize = 15 });
                tabContent.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
                if (isAbout)
                {
                    _aboutUpdateBadgeDot = new Microsoft.UI.Xaml.Shapes.Ellipse
                    {
                        Width = 7,
                        Height = 7,
                        Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 229, 57, 53)),
                        VerticalAlignment = VerticalAlignment.Center,
                        Visibility = HasAvailableUpdate ? Visibility.Visible : Visibility.Collapsed,
                    };
                    tabContent.Children.Add(_aboutUpdateBadgeDot);
                }
                button.Content = tabContent;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
            }
            else if (isAbout && _aboutUpdateBadgeDot is not null)
            {
                _aboutUpdateBadgeDot.Visibility = HasAvailableUpdate ? Visibility.Visible : Visibility.Collapsed;
            }
            button.Background = active ? selected : transparent;
            FeatureTypography.Apply(button, active, 14);
            button.BorderThickness = new Thickness(0);

            if (active) button.StartBringIntoView();
        }
        _ = EnsureSettingsPlaybackAsync();
        if (tab == "plugins") _ = LoadPluginsSettingsAsync();
        SettingsScroll.ChangeView(null, 0, null, true);
    }

    private void BuildSettingsCategories()
    {
        if (_settingsCategoriesBuilt) return;
        BuildSettingsLayout();
        _settingsCategoriesBuilt = true;
    }

    private async void Diagnostics_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null) return;
        string text;
        try
        {
            var backendDiag = await _backend.RequestDiagnosticsAsync();
            var winuiVer = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "dev";
            text = backendDiag.TrimEnd()
                + Environment.NewLine
                + "── WinUI 客户端与日志 ──" + Environment.NewLine
                + $"WinUI 版本：{winuiVer}；当前主题：{(_palette.Dark ? "深色" : "浅色")}（{_state.Appearance}）" + Environment.NewLine
                + $"诊断日志目录：{AppLogger.LogDirectory}";
        }
        catch (Exception ex)
        {
            AppLogger.Error("MainWindow.Diagnostics_Click", "Failed loading diagnostics", ex);
            text = "诊断信息读取失败：" + ex.Message;
        }
        var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
        {
            Title = T("高级诊断", "Advanced diagnostics"),
            Content = new ScrollViewer
            {
                MaxHeight = 520,
                Content = new TextBlock
                {
                    Text = text,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12.5,
                    FontFamily = new FontFamily("Consolas, Microsoft YaHei UI"),
                    IsTextSelectionEnabled = true,
                },
            },
            PrimaryButtonText = T("复制诊断信息", "Copy diagnostics"),
            SecondaryButtonText = T("打开日志文件夹", "Open log folder"),
            CloseButtonText = T("关闭", "Close"),
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme,
        });
        var result = await ThemedDialogs.ShowSafeAsync(dialog, Root.XamlRoot, applyTheme: false, context: "MainWindow.Diagnostics");
        if (result == ContentDialogResult.Primary)
        {
            try
            {
                var dp = new Windows.ApplicationModel.DataTransfer.DataPackage();
                dp.SetText(text);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(dp);
            }
            catch (Exception ex)
            {
                AppLogger.Error("MainWindow.Diagnostics_Click", "Clipboard copy failed", ex);
            }
        }
        else if (result == ContentDialogResult.Secondary)
        {
            try
            {
                Directory.CreateDirectory(AppLogger.LogDirectory);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = AppLogger.LogDirectory,
                    UseShellExecute = true,
                });
            }
            catch (Exception ex)
            {
                AppLogger.Error("MainWindow.Diagnostics_Click", "Open log folder failed", ex);
            }
        }
    }

    private bool _buildingGeneral;
    private bool _buildingPlayback;
    private readonly PlaybackSettingsStore _settingsStore = new();
    private PlaybackSettingsDto? _playbackSettings => _settingsStore.Current;
    private string _settingsTab = "general";

    private void OnPlaybackSettingsChanged(PlaybackSettingsDto settings, SettingsChangeKind kind)
    {
        TryEnqueueIfAlive(() =>
        {
            try
            {
                _nowPlayingView?.ApplyPlaybackSettings(settings);
                _desktopLyrics?.UpdateState(_state, settings);
                if ((kind & (SettingsChangeKind.Lyrics | SettingsChangeKind.Overlay)) != 0)
                {
                    _ = _lyricsStore.SyncColorsFromCoverAsync(
                        (_state.Track?.Key ?? "") + "|" + _state.CoverPath + "|" + _state.CoverRevision,
                        _state.CoverPath,
                        settings,
                        force: true);
                }
                if ((kind & SettingsChangeKind.LyricSources) != 0)
                {
                    _lyricsStore.InvalidateOnlineCache();
                }
                if ((kind & SettingsChangeKind.LibraryView) != 0)
                {
                    _collectionCache.Clear();
                    if (_activeNav == "home" && _homeView is not null)
                    {
                        _ = _homeView.LoadAsync(silent: true);
                    }
                    else
                    {
                        _homeView?.MarkDirty();
                    }
                    _searchView?.RefreshIfActive();
                    if (_activeCollection is not null && !_activeCollection.IsLoaded)
                    {
                        _ = _activeCollection.ForceRefreshForVersionChangeAsync();
                    }
                }
                if ((kind & SettingsChangeKind.Shortcuts) != 0)
                {
                    ApplyShortcuts(settings);
                }
                if ((kind & SettingsChangeKind.Appearance) != 0)
                {
                    _ = SyncGlobalCoverBackdropAsync(animate: true);
                }
                if (SettingsPanel.Visibility == Visibility.Visible && !_buildingExtraSettings
                    && (kind & (SettingsChangeKind.Lyrics | SettingsChangeKind.Overlay)) != 0)
                {
                    BuildLyricsPagePreviewRows();
                    BuildLyricsDesktopPreviewRows();
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("MainWindow.OnPlaybackSettingsChanged", $"Broadcast failed ({kind})", ex);
            }
        });
    }
    private bool _settingsCategoriesBuilt;
    private readonly Dictionary<string, Border> _settingsCategoryPanels = new();
    private bool _buildingExtraSettings;
    private string _appearanceStateSignature = "";
    private string _serverStateSignature = "";
    private string _folderStateSignature = "";
    private AudioDevicesDto? _audioDevices;
    private DispatcherTimer? _uploadTimer;
    private DispatcherTimer? _serverSyncTimer;
    private DispatcherTimer? _handoffTimer;
    private bool _handoffPollingInFlight;
    private string _handoffAccountsSignature = "";
    private IReadOnlyList<NowPlayingEntryDto> _latestHandoffEntries = Array.Empty<NowPlayingEntryDto>();
    private StackPanel? _uploadTasksHost;

    private bool HasConnectedSubsonicAccount() =>
        _state.Accounts.Any(a =>
            a.Enabled
            && string.Equals(a.Status, "CONNECTED", StringComparison.OrdinalIgnoreCase)
            && (string.IsNullOrEmpty(a.Protocol) || string.Equals(a.Protocol, "SUBSONIC", StringComparison.OrdinalIgnoreCase)));

    private void SyncHandoffPolling(bool triggerImmediately)
    {
        if (IsCleaningUp)
        {
            _handoffTimer?.Stop();
            return;
        }
        var subsonicAccounts = _state.Accounts
            .Where(a => a.Enabled
                && string.Equals(a.Status, "CONNECTED", StringComparison.OrdinalIgnoreCase)
                && (string.IsNullOrEmpty(a.Protocol) || string.Equals(a.Protocol, "SUBSONIC", StringComparison.OrdinalIgnoreCase)))
            .Select(a => $"{a.Key}|{a.User}|{a.Address}")
            .OrderBy(s => s, StringComparer.Ordinal);
        var sig = string.Join(";", subsonicAccounts);
        var accountsChanged = !string.Equals(_handoffAccountsSignature, sig, StringComparison.Ordinal);
        if (accountsChanged)
        {
            _handoffAccountsSignature = sig;
            _latestHandoffEntries = Array.Empty<NowPlayingEntryDto>();
            _homeView?.SetHandoffEntries(_latestHandoffEntries, clearDismissed: true);
        }

        var canPoll = _uiActive && _backend.IsRunning && HasConnectedSubsonicAccount();
        if (!canPoll)
        {
            _handoffTimer?.Stop();
            if (!HasConnectedSubsonicAccount() && _latestHandoffEntries.Count > 0)
            {
                _latestHandoffEntries = Array.Empty<NowPlayingEntryDto>();
                _homeView?.SetHandoffEntries(_latestHandoffEntries, clearDismissed: true);
            }
            return;
        }

        if (_handoffTimer is not null && !_handoffTimer.IsEnabled)
        {
            _handoffTimer.Start();
        }
        if (triggerImmediately || accountsChanged)
        {
            _ = PollHandoffNowAsync();
        }
    }

    private async Task PollHandoffNowAsync()
    {
        if (IsCleaningUp || !_uiActive || !_backend.IsRunning || _handoffPollingInFlight || !HasConnectedSubsonicAccount())
        {
            return;
        }
        _handoffPollingInFlight = true;
        var sigAtStart = _handoffAccountsSignature;
        try
        {
            var entries = await _backend.RequestNowPlayingAsync();
            if (IsCleaningUp || !string.Equals(_handoffAccountsSignature, sigAtStart, StringComparison.Ordinal))
            {
                return;
            }
            _latestHandoffEntries = entries;
            TryEnqueueIfAlive(() => _homeView?.SetHandoffEntries(_latestHandoffEntries));
        }
        catch (Exception ex)
        {
            AppLogger.Diag("MainWindow.PollHandoffNowAsync", $"Handoff poll skipped: {ex.Message}");
        }
        finally
        {
            _handoffPollingInFlight = false;
        }
    }

    private void TriggerServerSyncCheck(string reason, bool includePlaylists = false)
    {
        if (!_backend.IsRunning) return;
        if (_state.Accounts.Count == 0 || !_state.Accounts.Any(a => a.Enabled)) return;
        var checkPlaylists = includePlaylists || _activeNav == "lists";
        _ = _backend.TriggerServerSyncCheckAsync(reason, includePlaylists: checkPlaylists);
    }
    private DesktopLyricsWindow? _desktopLyrics;
    private bool _lyricsSettingLoaded;

    private async Task TryOpenPersistedDesktopLyricsAsync()
    {
        if (_backend is null) return;
        try
        {
            var settings = await _settingsStore.LoadAsync();
            if (settings?.Overlay == true) await SyncDesktopLyricsAsync(true);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.TryOpenPersistedDesktopLyricsAsync", $"Optional desktop lyrics load failed: {ex.Message}");
        }
    }

    private async Task SyncDesktopLyricsAsync(bool show)
    {
        if (_backend is null) return;
        if (!show)
        {
            _desktopLyrics?.Close();
            _desktopLyrics = null;
            _trayMenu?.UpdateDesktopLyricsState(false);
            return;
        }
        await _settingsStore.LoadAsync();
        if (_desktopLyrics is null)
        {
            _desktopLyrics = new DesktopLyricsWindow();
            _desktopLyrics.Closed += async userInitiated =>
            {
                _desktopLyrics = null;
                _trayMenu?.UpdateDesktopLyricsState(false);
                if (!userInitiated || _cleanedUp != 0 || _allowClose) return;
                if (_backend is not null && _playbackSettings?.Overlay == true)
                {
                    try
                    {
                        await _settingsStore.PatchAsync("overlay", false, SettingsChangeKind.Overlay | SettingsChangeKind.Lyrics);
                        if (SettingsPanel.Visibility == Visibility.Visible) BuildLyricsSettingsPage();
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Warn("MainWindow.DesktopLyricsClosed", ex.Message);
                    }
                }
            };
            _desktopLyrics.PositionChanged += async (x, y) =>
            {
                await ThemedDialogs.RunSafeAsync(async () =>
                {
                    if (_backend is null) return;
                    await _settingsStore.PatchAsync(new Dictionary<string, object?>
                    {
                        ["overlayX"] = x,
                        ["overlayY"] = y,
                    }, SettingsChangeKind.Overlay);
                }, "MainWindow.DesktopLyricsPosition");
            };
            _desktopLyrics.PreviousRequested += () => TryEnqueueIfAlive(() => RequestRelativeTrackSwitch(-1));
            _desktopLyrics.PlayPauseRequested += () => TryEnqueueIfAlive(() => _ = SafeSendCommandAsync("toggle"));
            _desktopLyrics.NextRequested += () => TryEnqueueIfAlive(() => RequestRelativeTrackSwitch(+1));
            _desktopLyrics.LockToggleRequested += async locked =>
            {
                await ThemedDialogs.RunSafeAsync(async () =>
                {
                    if (_backend is null || IsCleaningUp) return;
                    await _settingsStore.PatchAsync("overlayLocked", locked, SettingsChangeKind.Overlay);
                    if (!IsCleaningUp && SettingsPanel.Visibility == Visibility.Visible) BuildLyricsSettingsPage();
                }, "MainWindow.DesktopLyricsLock");
            };
            _desktopLyrics.SettingsRequested += () =>
            {
                TryEnqueueIfAlive(() =>
                {
                    AppWindow.Show();
                    if (AppWindow.Presenter is OverlappedPresenter op && op.State == OverlappedPresenterState.Minimized)
                    {
                        op.Restore();
                    }
                    Activate();
                    SetExpandedPlayer(false);
                    Navigate(new NavLocation("main", "settings", "lyrics"));
                });
            };
        }
        var currentSettings = _playbackSettings;
        if (currentSettings is null) return;
        _desktopLyrics.Configure(_backend, currentSettings, _lyricsStore);
        _desktopLyrics.UpdateState(_state, currentSettings);
        _desktopLyrics.Activate();
        _trayMenu?.UpdateDesktopLyricsState(true);
    }

    private void BuildAppearanceSettings()
    {
        if (AppearanceSettingsHost is null || _buildingExtraSettings) return;
        _buildingExtraSettings = true;
        try
        {
            AppearanceSettingsHost.Children.Clear();
            AppearanceSettingsHost.Children.Add(SectionLabel("强调色调"));
            var paletteRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var (label, value) in new[]
                     {
                         ("樱花粉", "SAKURA"), ("深海蓝", "OCEAN"), ("紫罗兰", "VIOLET"), ("薄荷绿", "MINT"),
                     })
            {
                var button = new Button
                {
                    Content = label,
                    Tag = value,
                    CornerRadius = new CornerRadius(8),
                    Background = _state.Style == value
                        ? (Brush)Application.Current.Resources["SelectedBrush"]
                        : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                };
                button.Click += async (_, _) =>
                {
                    try
                    {
                        if (_backend is not null) await _backend.SendAsync("style", ("value", value));
                    }
                    catch (Exception ex) { AppLogger.Warn("MainWindow.SetStyle", ex.Message); }
                };
                paletteRow.Children.Add(button);
            }
            AppearanceSettingsHost.Children.Add(paletteRow);
            var previewRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 4, 0, 0) };
            previewRow.Children.Add(new FontIcon
            {
                Glyph = "\uE80F",
                FontSize = 20,
                Foreground = (Brush)Application.Current.Resources["AccentBrush"],
            });
            previewRow.Children.Add(new FontIcon
            {
                Glyph = "\uE8D6",
                FontSize = 20,
                Foreground = (Brush)Application.Current.Resources["AccentBrush"],
            });
            previewRow.Children.Add(new Border
            {
                Width = 120,
                Height = 26,
                CornerRadius = new CornerRadius(8),
                Background = (Brush)Application.Current.Resources["SelectedBrush"],
                Child = new TextBlock
                {
                    Text = "选中预览",
                    FontSize = 12,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            });
            AppearanceSettingsHost.Children.Add(previewRow);
            AppearanceSettingsHost.Children.Add(new TextBlock
            {
                Text = "背景效果：图片/URL 背景使用主题柔光与模糊合成；毛玻璃主题使用系统 Acrylic。",
                FontSize = 11.5,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                TextWrapping = TextWrapping.Wrap,
            });

            AppearanceSettingsHost.Children.Add(SectionLabel("侧栏图标"));
            var iconRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            foreach (var (label, value) in new[] { ("彩色", "COLORED"), ("单色", "MONOCHROME") })
            {
                var button = new Button
                {
                    Content = label,
                    Tag = value,
                    CornerRadius = new CornerRadius(8),
                    Background = _state.SidebarIconStyle == value
                        ? (Brush)Application.Current.Resources["SelectedBrush"]
                        : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                };
                button.Click += async (_, _) =>
                {
                    try
                    {
                        if (_backend is not null) await _backend.SetSidebarIconStyleAsync(value);
                    }
                    catch (Exception ex) { AppLogger.Warn("MainWindow.SetSidebarIconStyle", ex.Message); }
                };
                iconRow.Children.Add(button);
            }
            AppearanceSettingsHost.Children.Add(iconRow);
            var resetColors = new Button
            {
                Content = "恢复默认交互颜色",
                CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            resetColors.Click += async (_, _) =>
            {
                if (_backend is null) return;
                try
                {
                    await _backend.SendAsync("hoverColor", ("value", ""));
                    await _backend.SendAsync("selectionColor", ("value", ""));
                }
                catch (Exception ex) { AppLogger.Warn("MainWindow.ResetColors", ex.Message); }
            };
            AppearanceSettingsHost.Children.Add(resetColors);

            AppearanceSettingsHost.Children.Add(SectionLabel("播放页标题对齐"));
            var titleAlign = AuroraWinUI.Core.ThemedDialogs.ThemeCombo(new ComboBox { Width = 220, HorizontalAlignment = HorizontalAlignment.Left });
            foreach (var (label, value) in new[] { ("靠左", "LEFT"), ("居中", "CENTER"), ("靠右", "RIGHT") })
            {
                titleAlign.Items.Add(new ComboBoxItem { Content = label, Tag = value });
            }
            titleAlign.SelectedIndex = _playbackSettings?.TitleAlign switch
            {
                "CENTER" => 1,
                "RIGHT" => 2,
                _ => 0,
            };
            titleAlign.SelectionChanged += async (_, _) =>
            {
                if (_backend is null || _buildingExtraSettings) return;
                if (titleAlign.SelectedItem is ComboBoxItem item && item.Tag is string value)
                {
                    await _settingsStore.PatchAsync("titleAlign", value, SettingsChangeKind.Lyrics);
                }
            };
            AppearanceSettingsHost.Children.Add(titleAlign);

            AppearanceSettingsHost.Children.Add(SectionLabel("正在播放背景"));
            var mode = AuroraWinUI.Core.ThemedDialogs.ThemeCombo(new ComboBox { Width = 260, HorizontalAlignment = HorizontalAlignment.Left });
            foreach (var (label, value) in new[]
                     {
                         ("纯色", "PLAIN"), ("封面模糊", "BLUR"), ("动态模糊", "ANIMATED"),
                     })
            {
                mode.Items.Add(new ComboBoxItem { Content = label, Tag = value });
            }
            if (_state.BackgroundMode == "BLUR") mode.SelectedIndex = 1;
            else if (_state.BackgroundMode == "ANIMATED") mode.SelectedIndex = 2;
            else mode.SelectedIndex = 0;
            mode.SelectionChanged += async (_, _) =>
            {
                if (_backend is null || _buildingExtraSettings) return;
                if (mode.SelectedItem is ComboBoxItem item && item.Tag is string value)
                {
                    try { await _backend.SendAsync("backgroundMode", ("value", value)); }
                    catch (Exception ex) { AppLogger.Warn("MainWindow.SetBackgroundMode", ex.Message); }
                }
            };
            AppearanceSettingsHost.Children.Add(mode);

            AppearanceSettingsHost.Children.Add(SectionLabel("背景图片 URL"));
            var urlRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var url = new TextBox
            {
                Text = _state.BackgroundUrl,
                Width = 460,
                PlaceholderText = "https://…",
                CornerRadius = new CornerRadius(8),
            };
            var apply = new Button { Content = "应用", CornerRadius = new CornerRadius(8) };
            apply.Click += async (_, _) =>
            {
                try
                {
                    if (_backend is not null) await _backend.SendAsync("backgroundUrl", ("value", url.Text.Trim()));
                }
                catch (Exception ex) { AppLogger.Warn("MainWindow.SetBackgroundUrl", ex.Message); }
            };
            var clear = new Button { Content = "清除背景", CornerRadius = new CornerRadius(8) };
            clear.Click += async (_, _) =>
            {
                try
                {
                    if (_backend is not null) await _backend.SendAsync("clearBackground");
                }
                catch (Exception ex) { AppLogger.Warn("MainWindow.ClearBackground", ex.Message); }
            };
            urlRow.Children.Add(url);
            urlRow.Children.Add(apply);
            urlRow.Children.Add(clear);
            AppearanceSettingsHost.Children.Add(urlRow);

        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.BuildAppearanceSettings", ex.Message);
        }
        finally
        {
            _buildingExtraSettings = false;
        }
    }

    private async void BuildEngineSettings()
    {
        if (EngineSettingsHost is null || _buildingExtraSettings) return;
        _buildingExtraSettings = true;
        try
        {
            if (_playbackSettings is null) await _settingsStore.LoadAsync();
            if (_backend is not null) _audioDevices ??= await _backend.RequestAudioDevicesAsync();
            var s = _playbackSettings;
            if (s is null) return;
            EngineSettingsHost.Children.Clear();
            EngineSettingsHost.Children.Add(SectionLabel("libmpv 输出"));
            EngineSettingsHost.Children.Add(EngineCombo("输出模式", new[]
            {
                ("共享", "shared"), ("独占", "exclusive"),
            }, s.Mpv.OutputMode, "outputMode", true));
            EngineSettingsHost.Children.Add(EngineCombo("采样率", new[]
            {
                ("自动", "auto"), ("44.1 kHz", "44100"), ("48 kHz", "48000"),
                ("96 kHz", "96000"), ("192 kHz", "192000"),
            }, s.Mpv.SampleRate, "sampleRate", true));
            EngineSettingsHost.Children.Add(EngineCombo("采样格式", new[]
            {
                ("自动", "auto"), ("16-bit", "s16"), ("32-bit", "s32"), ("Float", "float"),
            }, s.Mpv.AudioFormat, "audioFormat", true));
            EngineSettingsHost.Children.Add(EngineCombo("缓冲策略", new[]
            {
                ("自动", "auto"), ("低延迟", "low"), ("均衡", "balanced"), ("安全", "safe"),
            }, s.Mpv.Buffer, "buffer", true));
            if (_audioDevices?.Mpv.Count > 0)
            {
                EngineSettingsHost.Children.Add(EngineDeviceCombo("输出设备", _audioDevices.Mpv,
                    s.Mpv.Device, "device", true));
            }
            EngineSettingsHost.Children.Add(EngineToggle("无缝播放", s.Mpv.Gapless, "gapless", true));

            var fadeDurationValue = new TextBlock
            {
                Text = $"{Math.Clamp(s.CrossfadeSeconds, 0.5, 5.0):0.0}s",
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                VerticalAlignment = VerticalAlignment.Center,
                Width = 38,
                TextAlignment = TextAlignment.Right,
            };
            var fadeSlider = new Slider
            {
                Minimum = 0.5,
                Maximum = 5.0,
                StepFrequency = 0.5,
                SmallChange = 0.5,
                LargeChange = 0.5,
                Value = Math.Clamp(Math.Round(s.CrossfadeSeconds * 2.0) / 2.0, 0.5, 5.0),
                Width = 170,
                IsEnabled = s.CrossfadeEnabled,
                VerticalAlignment = VerticalAlignment.Center,
            };
            var fadeSliderPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            fadeSliderPanel.Children.Add(fadeSlider);
            fadeSliderPanel.Children.Add(fadeDurationValue);

            var crossfadeToggle = new ToggleSwitch
            {
                IsOn = s.CrossfadeEnabled,
                OnContent = "",
                OffContent = "",
                MinWidth = 0,
            };
            crossfadeToggle.Toggled += async (_, _) =>
            {
                fadeSlider.IsEnabled = crossfadeToggle.IsOn;
                await PatchPlaybackAsync("crossfadeEnabled", crossfadeToggle.IsOn);
            };
            fadeSlider.ValueChanged += async (_, args) =>
            {
                var snapped = Math.Clamp(Math.Round(args.NewValue * 2.0) / 2.0, 0.5, 5.0);
                fadeDurationValue.Text = $"{snapped:0.0}s";
                await PatchPlaybackAsync("crossfadeSeconds", snapped);
            };
            EngineSettingsHost.Children.Add(new SettingsRow
            {
                Icon = "\uE995",
                Title = LocalizationService.Get("Track crossfade"),
                RowContent = crossfadeToggle,
            });
            EngineSettingsHost.Children.Add(new SettingsRow
            {
                Icon = "\uE916",
                Title = LocalizationService.Get("Crossfade duration"),
                RowContent = fadeSliderPanel,
            });
            var refresh = new Button
            {
                Content = "刷新音频设备",
                CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            refresh.Click += async (_, _) =>
            {
                if (_backend is null) return;
                try
                {
                    _audioDevices = await _backend.RequestAudioDevicesAsync();
                    BuildEngineSettings();
                }
                catch (Exception ex) { AppLogger.Warn("MainWindow.RefreshAudioDevices", ex.Message); }
            };
            EngineSettingsHost.Children.Add(refresh);
            EngineSettingsHost.Children.Add(SectionLabel("当前配置"));
            EngineSettingsHost.Children.Add(new TextBlock
            {
                Text = $"引擎 {s.ActiveAudioEngine}；libmpv {s.Mpv.OutputMode}/{s.Mpv.SampleRate}/" +
                       $"{s.Mpv.AudioFormat}/{s.Mpv.Buffer}",
                FontSize = 11.5,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                TextWrapping = TextWrapping.Wrap,
            });
        }
        catch
        {
            // Engine settings are optional; decode/playback must stay usable.
        }
        finally
        {
            _buildingExtraSettings = false;
        }
    }

    private ComboBox EngineDeviceCombo(string label, IReadOnlyList<AudioDeviceDto> devices,
        string selected, string key, bool nested)
    {
        var options = new List<(string Label, string Value)> { ("系统默认", "") };
        foreach (var device in devices)
        {
            options.Add((string.IsNullOrWhiteSpace(device.Name) ? device.Id : device.Name, device.Id));
        }
        return EngineCombo(label, options.ToArray(), selected, key, nested);
    }

    private ComboBox EngineCombo(string label, (string Label, string Value)[] options,
        string selected, string key, bool nested)
    {
        var combo = AuroraWinUI.Core.ThemedDialogs.ThemeCombo(new ComboBox { Header = label, Width = 280, HorizontalAlignment = HorizontalAlignment.Left });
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
                await PatchEngineAsync(key, value, nested);
            }
        };
        return combo;
    }

    private ToggleSwitch EngineToggle(string label, bool value, string key, bool nested)
    {
        var toggle = new ToggleSwitch { Header = label, IsOn = value, OnContent = "", OffContent = "", MinWidth = 0 };
        toggle.Toggled += async (_, _) =>
        {
            if (_buildingExtraSettings || _backend is null) return;
            await PatchEngineAsync(key, toggle.IsOn, nested);
        };
        return toggle;
    }

    private async Task PatchEngineAsync(string key, object value, bool nested)
    {
        if (_backend is null) return;
        var values = new Dictionary<string, object?>();
        if (nested)
        {
            values["mpv"] = new Dictionary<string, object?> { [key] = value };
        }
        else
        {
            values[key] = value;
        }
        await _settingsStore.PatchAsync(values, SettingsChangeKind.Playback);
    }

    private FrameworkElement FolderSettingRow(string label, string path, string key)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var value = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(path) ? "未设置" : path,
            FontSize = 12,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(value, 1);
        var pick = new Button
        {
            Content = "选择…",
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 2, 8, 2),
        };
        pick.Click += async (_, _) => await PickFolderAndSetAsync(key);
        Grid.SetColumn(pick, 2);
        row.Children.Add(value);
        row.Children.Add(pick);
        return row;
    }

    private FrameworkElement IntervalSettingRow(string label, int current, string key,
        (int Value, string Label)[] options)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var combo = AuroraWinUI.Core.ThemedDialogs.ThemeCombo(new ComboBox { Width = 220, HorizontalAlignment = HorizontalAlignment.Left });
        var selected = 0;
        for (var i = 0; i < options.Length; i++)
        {
            combo.Items.Add(new ComboBoxItem { Content = options[i].Label, Tag = options[i].Value.ToString() });
            if (options[i].Value == current) selected = i;
        }
        combo.SelectedIndex = selected;
        combo.SelectionChanged += async (_, _) =>
        {
            if (_buildingExtraSettings || _backend is null) return;
            if (combo.SelectedItem is ComboBoxItem item && int.TryParse(item.Tag as string, out var value))
            {
                await _settingsStore.PatchAsync(key, value, SettingsChangeKind.General);
            }
        };
        Grid.SetColumn(combo, 1);
        row.Children.Add(combo);
        return row;
    }

    private async Task PickFolderAndSetAsync(string key)
    {
        if (_backend is null) return;
        var picker = new Windows.Storage.Pickers.FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
        picker.FileTypeFilter.Add("*");
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;
        await _settingsStore.PatchAsync(key, folder.Path, SettingsChangeKind.General);
        BuildGeneralSettings();
    }

    private async Task EditUploadChannelAsync(AccountInfo account)
    {
        if (_backend is null) return;
        var label = $"{DisplayServerName(account)} · {DisplayAccountName(account)}";
        if (await UploadChannelDialog.ShowAsync(Root, _backend, account.Key, label))
        {
            await RefreshUploadChannelSummaryAsync(account.Key);
        }
    }

    private async void UploadFiles_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null || _state.Accounts.Count == 0) return;
        try
        {
            var picker = new Windows.Storage.Pickers.FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
            foreach (var extension in new[] { ".mp3", ".flac", ".m4a", ".opus", ".wav", ".ogg", ".lrc", ".srt", ".vtt", ".txt" })
            {
                picker.FileTypeFilter.Add(extension);
            }
            var files = await picker.PickMultipleFilesAsync();
            if (files.Count == 0) return;
            await UploadFilesAsync(files.Select(file => file.Path).ToList());
        }
        catch (Exception ex) { AppLogger.Error("MainWindow.UploadFiles_Click", "Upload files failed", ex); }
    }

    private async Task UploadFilesAsync(IReadOnlyList<string> paths)
    {
        if (_backend is null) return;
        if (_serverUploadStatus is null) return;
        if (_state.Accounts.Count == 0)
        {
            _serverUploadStatus.Text = T("请先添加服务器账号。", "Add a server account first.");
            _serverUploadStatus.Visibility = Visibility.Visible;
            return;
        }

        // Strict account binding: NEVER fall back silently to Accounts[0].
        var key = _uploadTargetAccount;
        var account = string.IsNullOrWhiteSpace(key)
            ? null
            : _state.Accounts.FirstOrDefault(a => a.Key == key);
        if (account is null || !account.Enabled)
        {
            _serverUploadStatus.Text = T("请先在上方明确选择一个已启用的目标服务器账号。",
                "Please select an enabled target server account above first.");
            _serverUploadStatus.Visibility = Visibility.Visible;
            return;
        }

        var config = await _backend.RequestUploadConfigAsync(account.Key);
        if (!config.Configured)
        {
            _serverUploadStatus.Text = T("该账号尚未配置上传通道，请先点击上方“配置上传通道”按钮完成配置。",
                "No upload channel is configured for this account. Click Configure upload channel above first.");
            _serverUploadStatus.Visibility = Visibility.Visible;
            return;
        }

        var existingPaths = paths.Where(File.Exists).ToList();
        if (existingPaths.Count == 0) return;

        // Pre-upload lyric encoding check (strict UTF-8 detection, non-destructive temp conversion)
        var nonUtf8Lyrics = new Dictionary<string, LyricEncodingHelper.InspectionResult>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in existingPaths)
        {
            if (!LyricEncodingHelper.IsLyricFile(p)) continue;
            var inspection = LyricEncodingHelper.Inspect(p);
            if (!inspection.IsUtf8)
            {
                nonUtf8Lyrics[p] = inspection;
            }
        }

        var convertNonUtf8 = false;
        if (nonUtf8Lyrics.Count > 0)
        {
            var listText = string.Join("\n", nonUtf8Lyrics.Values.Take(12)
                .Select(r => $"• {r.FileName}  [{r.DetectedEncodingName}]"));
            if (nonUtf8Lyrics.Count > 12)
            {
                listText += "\n" + T($"… 等共 {nonUtf8Lyrics.Count} 个非 UTF-8 歌词文件",
                    $"… and {nonUtf8Lyrics.Count} non-UTF-8 lyric files in total");
            }
            var body = new StackPanel { Spacing = 10 };
            body.Children.Add(new TextBlock
            {
                Text = T("检测到以下歌词文件不是 UTF-8 编码。非 UTF-8 编码可能导致歌词在某些播放器中显示乱码或异常，建议转换为 UTF-8 后上传（转换仅在临时副本中进行，不会修改本地原文件）：",
                    "The following lyric file(s) are not UTF-8 encoded. Non-UTF-8 encoding may cause garbled lyrics or timing issues in some players. Converting to UTF-8 before upload is recommended (your original local files will not be modified):"),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
            });
            body.Children.Add(new ScrollViewer
            {
                MaxHeight = 200,
                Content = new TextBlock
                {
                    Text = listText,
                    FontSize = 12.5,
                    Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                    TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true,
                },
            });

            var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
            {
                Title = T("歌词编码检测提示", "Lyric encoding check"),
                Content = body,
                PrimaryButtonText = T("一键转换为 UTF-8 并上传", "Convert to UTF-8 & upload"),
                SecondaryButtonText = T("原样上传", "Upload as-is"),
                CloseButtonText = T("取消", "Cancel"),
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.RequestedTheme,
            });
            var choice = await ThemedDialogs.ShowSafeAsync(dialog, Root.XamlRoot, applyTheme: false, context: "MainWindow.UploadTarget");
            if (choice == ContentDialogResult.None)
            {
                return;
            }
            convertNonUtf8 = choice == ContentDialogResult.Primary;
        }

        var submitted = 0;
        var convertedCount = 0;
        var lastRoute = "";
        var lastWarning = "";
        var failures = new List<string>();
        foreach (var path in existingPaths)
        {
            try
            {
                int lyricCodePage = 0;
                string? remoteName = Path.GetFileName(path);
                if (convertNonUtf8 && nonUtf8Lyrics.TryGetValue(path, out var insp))
                {
                    lyricCodePage = insp.DetectedEncoding.CodePage;
                    convertedCount++;
                }
                var (routeLabel, warning) = await _backend.UploadFileAsync(path, account.Key, config.Url, config.User, "",
                    string.IsNullOrWhiteSpace(config.BasePath) ? "/" : config.BasePath,
                    string.IsNullOrWhiteSpace(config.Kind) ? "webdav" : config.Kind,
                    config.Host, config.Port, config.Share, config.Domain, remoteName,
                    config.LanUrl, config.WanUrl, config.LanHost, lyricCodePage: lyricCodePage);
                if (!string.IsNullOrWhiteSpace(routeLabel)) lastRoute = routeLabel;
                if (!string.IsNullOrWhiteSpace(warning)) lastWarning = warning;
                submitted++;
            }
            catch (Exception ex)
            {
                failures.Add(Path.GetFileName(path) + ": " + ex.Message);
            }
        }
        var targetTag = $"{DisplayServerName(account)} · {DisplayAccountName(account)}";
        var routeSuffix = lastRoute == "LAN"
            ? T("（走局域网通道）", " (via LAN)")
            : (lastRoute == "WAN" ? T("（走公网通道）", " (via Public)") : "");
        var convSuffix = convertedCount > 0
            ? T($"（已自动转 UTF-8：{convertedCount} 份歌词）", $" ({convertedCount} lyric(s) converted to UTF-8)")
            : "";
        var warnSuffix = string.IsNullOrWhiteSpace(lastWarning) ? "" : " " + lastWarning;
        _serverUploadStatus.Text = failures.Count == 0
            ? T($"已提交 {submitted} 个上传任务到 {targetTag}{routeSuffix}{convSuffix}。",
                $"Submitted {submitted} upload task(s) to {targetTag}{routeSuffix}{convSuffix}.") + warnSuffix
            : T($"已提交 {submitted} 个到 {targetTag}{routeSuffix}，失败 {failures.Count} 个。",
                $"Submitted {submitted} to {targetTag}{routeSuffix}; failed {failures.Count}.") + " " + string.Join("; ", failures.Take(2));
        _serverUploadStatus.Visibility = Visibility.Visible;
        await RefreshUploadTasksAsync();
    }

    private async Task EditServerAsync(AccountInfo account)
    {
        if (_backend is null) return;
        await ServerAccountDialog.ShowEditAsync(Root, _backend, account, ServerDetailText(account));
    }

    private async void DeviceAuth_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null) return;
        DeviceAuthStartDto start;
        try
        {
            start = await _backend.StartDeviceAuthAsync();
        }
        catch (Exception ex)
        {
            var failed = ThemedDialogs.ApplyTheme(new ContentDialog
            {
                Title = T("无法开始授权", "Could not start authorization"),
                Content = new TextBlock { Text = ex.Message, TextWrapping = TextWrapping.Wrap },
                CloseButtonText = T("知道了", "OK"),
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.RequestedTheme,
            });
            await ThemedDialogs.ShowSafeAsync(failed, Root.XamlRoot, applyTheme: false, context: "MainWindow.DeviceAuthFailed");
            return;
        }

        var qr = new Image { Width = 176, Height = 176, HorizontalAlignment = HorizontalAlignment.Left };
        var qrError = new TextBlock
        {
            FontSize = 10,
            Foreground = (Brush)Application.Current.Resources["DangerBrush"],
            TextWrapping = TextWrapping.Wrap,
        };
        if (!string.IsNullOrWhiteSpace(start.Invite))
        {
            try
            {
                using var generator = new QRCodeGenerator();
                using var data = generator.CreateQrCode(start.Invite, QRCodeGenerator.ECCLevel.M);
                var png = new PngByteQRCode(data).GetGraphic(7);
                var stream = new InMemoryRandomAccessStream();
                var writer = new DataWriter(stream);
                writer.WriteBytes(png);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
                stream.Seek(0);
                var bitmap = new BitmapImage();
                await bitmap.SetSourceAsync(stream);
                qr.Source = bitmap;
                qr.Tag = stream;
            }
            catch (Exception ex)
            {
                qrError.Text = ex.Message;
            }
        }

        var code = new TextBlock
        {
            Text = start.Code,
            FontSize = 26,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            CharacterSpacing = 80,
        };
        var address = new TextBlock
        {
            Text = start.Host + ":" + start.Port,
            FontSize = 12.5,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
        };
        var pendingHost = new StackPanel { Spacing = 6 };
        var header = new Grid { ColumnSpacing = 16 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var qrColumn = new StackPanel { Spacing = 6 };
        qrColumn.Children.Add(qr);
        qrColumn.Children.Add(qrError);
        header.Children.Add(qrColumn);
        var info = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        info.Children.Add(new TextBlock
        {
            Text = T("在另一台设备输入授权码，或扫描二维码。", "Enter this code on the other device or scan the QR code."),
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
        });
        info.Children.Add(code);
        info.Children.Add(address);
        info.Children.Add(new TextBlock
        {
            Text = T("附近设备请求会显示在下方；允许前请核对设备与账号。",
                "Nearby requests appear below; verify the device and accounts before allowing."),
            FontSize = 11.5,
            Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            TextWrapping = TextWrapping.Wrap,
        });
        Grid.SetColumn(info, 1);
        header.Children.Add(info);
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(header);
        body.Children.Add(pendingHost);

        async Task RefreshPendingAsync()
        {
            try
            {
                var pending = await _backend.PollDeviceAuthAsync();
                pendingHost.Children.Clear();
                if (pending.Count == 0)
                {
                    pendingHost.Children.Add(new TextBlock
                    {
                        Text = T("暂无待授权设备", "No devices waiting for approval"),
                        FontSize = 12.5,
                        Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                    });
                    return;
                }
                foreach (var pairing in pending)
                {
                    var row = new Border
                    {
                        Background = (Brush)Application.Current.Resources["FieldBrush"],
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(10),
                    };
                    var grid = new Grid { ColumnSpacing = 8 };
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var text = new StackPanel { Spacing = 2 };
                    text.Children.Add(new TextBlock
                    {
                        Text = pairing.Source + (string.IsNullOrWhiteSpace(pairing.Source) ? "" : " · ") + pairing.Sas,
                        FontSize = 12.5,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    });
                    text.Children.Add(new TextBlock
                    {
                        Text = string.Join(", ", pairing.Accounts),
                        FontSize = 11.5,
                        Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                        TextWrapping = TextWrapping.Wrap,
                    });
                    grid.Children.Add(text);
                    var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                    var consent = new CheckBox
                    {
                        Content = T("允许密码", "Allow password"),
                        IsChecked = !pairing.RequiresPassword,
                        Visibility = pairing.RequiresPassword ? Visibility.Visible : Visibility.Collapsed,
                        VerticalAlignment = VerticalAlignment.Center,
                    };
                    actions.Children.Add(consent);
                    var allow = new Button
                    {
                        Content = T("允许", "Allow"),
                        Style = (Style)Application.Current.Resources["SettingsActionButtonStyle"],
                    };
                    allow.Click += async (_, _) =>
                    {
                        try
                        {
                            await _backend.DecideDeviceAuthAsync(pairing.Sas, true, consent.IsChecked == true);
                            await RefreshPendingAsync();
                        }
                        catch (Exception ex) { AppLogger.Warn("MainWindow.PairingAllow", ex.Message); }
                    };
                    actions.Children.Add(allow);
                    var reject = new Button
                    {
                        Content = T("拒绝", "Reject"),
                        Style = (Style)Application.Current.Resources["SettingsActionButtonStyle"],
                    };
                    reject.Click += async (_, _) =>
                    {
                        try
                        {
                            await _backend.DecideDeviceAuthAsync(pairing.Sas, false, false);
                            await RefreshPendingAsync();
                        }
                        catch (Exception ex) { AppLogger.Warn("MainWindow.PairingReject", ex.Message); }
                    };
                    actions.Children.Add(reject);
                    Grid.SetColumn(actions, 1);
                    grid.Children.Add(actions);
                    row.Child = grid;
                    pendingHost.Children.Add(row);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Diag("MainWindow.DeviceAuthPoll", $"Pending poll deferred: {ex.Message}");
            }
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += async (_, _) => await RefreshPendingAsync();
        var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
        {
            Title = T("局域网设备授权", "LAN device authorization"),
            Content = new ScrollViewer { MaxHeight = 540, Content = body },
            CloseButtonText = T("关闭", "Close"),
            XamlRoot = Root.XamlRoot,
            RequestedTheme = Root.RequestedTheme,
        });
        timer.Start();
        await RefreshPendingAsync();
        try
        {
            await ThemedDialogs.ShowSafeAsync(dialog, Root.XamlRoot, applyTheme: false, context: "MainWindow.DeviceAuth");
        }
        finally
        {
            timer.Stop();
            await ThemedDialogs.RunSafeAsync(() => _backend.StopDeviceAuthAsync(), "MainWindow.DeviceAuth.Stop");
        }
    }

    private async void AddServer_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null) return;
        try
        {
            var added = await ServerAccountDialog.ShowAddAsync(Root, _backend);
            if (!added) return;
            if (_collectionCache.TryGetValue("server|", out var serverView))
            {
                _ = serverView.RefreshAsync();
            }
            if (_playlistsView is not null) _ = _playlistsView.RefreshServerPlaylistsAsync();
            if (_homeView is not null) _ = _homeView.RefreshAsync();
        }
        catch (Exception ex) { AppLogger.Error("MainWindow.AddServer_Click", "Add server dialog failed", ex); }
    }

    private async Task RefreshUploadTasksAsync()
    {
        if (_backend is null || _uploadTasksHost is null) return;
        try
        {
            var tasks = await _backend.RequestUploadTasksAsync();
            _uploadTasksHost.Children.Clear();
            if (tasks.Count == 0)
            {
                _uploadTasksHost.Children.Add(new TextBlock
                {
                    Text = T("暂无上传任务", "No upload tasks"),
                    FontSize = 12.5,
                    Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                    Margin = new Thickness(2, 4, 0, 2),
                });
                return;
            }
            foreach (var task in tasks.Take(20))
            {
                var taskId = task.Id;
                var card = new Border
                {
                    Background = (Brush)Application.Current.Resources["FieldBrush"],
                    BorderBrush = (Brush)Application.Current.Resources["HairlineBrush"],
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12, 10, 12, 10),
                    Margin = new Thickness(0, 0, 0, 6),
                };
                var row = new Grid { ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                info.Children.Add(new TextBlock
                {
                    Text = task.Name,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                var percent = task.Size > 0 ? Math.Clamp(task.Sent * 100.0 / task.Size, 0, 100) : 0;
                var detail = task.Status switch
                {
                    "RUNNING" => T("上传中", "Uploading"),
                    "HASHING" => T("校验中", "Hashing"),
                    "QUEUED" => T("排队中", "Queued"),
                    "PAUSED" => T("已暂停", "Paused"),
                    "FAILED" => T("失败", "Failed"),
                    "CANCELLED" => T("已取消", "Cancelled"),
                    "DONE" => T("已完成", "Done"),
                    "SKIPPED" => T("已跳过", "Skipped"),
                    _ => T("等待中", "Waiting"),
                };
                var routeTag = task.RouteLabel == "LAN"
                    ? T("局域网", "LAN")
                    : (task.RouteLabel == "WAN" ? T("公网", "Public") : task.RouteLabel);
                var targetInfo = string.Join(" · ", new[] { task.ServerLabel, task.AccountLabel, routeTag }
                    .Where(s => !string.IsNullOrWhiteSpace(s)));
                if (!string.IsNullOrWhiteSpace(targetInfo)) detail = targetInfo + " · " + detail;
                detail += $" · {percent:0}%";
                if (task.Speed > 0) detail += " · " + FormatBytes((long)task.Speed) + "/s";
                if (!string.IsNullOrWhiteSpace(task.Error)) detail += " · " + task.Error;
                info.Children.Add(new TextBlock
                {
                    Text = detail,
                    FontSize = 11.5,
                    Foreground = (Brush)Application.Current.Resources["MutedBrush"],
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
                row.Children.Add(info);
                var progress = new ProgressBar
                {
                    Minimum = 0,
                    Maximum = 100,
                    Value = percent,
                    Width = 130,
                    Height = 4,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(progress, 1);
                row.Children.Add(progress);
                var actions = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                if (task.Status is "RUNNING" or "QUEUED" or "HASHING" or "PAUSED" or "FAILED" or "CANCELLED")
                {
                    var action = new Button
                    {
                        Content = task.Status switch
                        {
                            "PAUSED" => T("继续", "Resume"),
                            "FAILED" or "CANCELLED" => T("重试", "Retry"),
                            _ => T("暂停", "Pause"),
                        },
                        Style = (Style)Application.Current.Resources["SettingsActionButtonStyle"],
                        MinHeight = 30,
                        Padding = new Thickness(10, 0, 10, 0),
                    };
                    action.Click += async (_, _) =>
                    {
                        try
                        {
                            if (_backend is null) return;
                            if (task.Status == "PAUSED") await _backend.ResumeUploadAsync(taskId);
                            else if (task.Status is "FAILED" or "CANCELLED") await _backend.RetryUploadAsync(taskId);
                            else await _backend.PauseUploadAsync(taskId);
                            await RefreshUploadTasksAsync();
                        }
                        catch (Exception ex) { AppLogger.Warn("MainWindow.UploadAction", ex.Message); }
                    };
                    actions.Children.Add(action);
                }
                if (task.Status is not ("DONE" or "SKIPPED" or "FAILED" or "CANCELLED"))
                {
                    var cancel = new Button
                    {
                        Content = T("取消", "Cancel"),
                        Style = (Style)Application.Current.Resources["SettingsActionButtonStyle"],
                        MinHeight = 30,
                        Padding = new Thickness(10, 0, 10, 0),
                    };
                    cancel.Click += async (_, _) =>
                    {
                        try
                        {
                            if (_backend is not null) await _backend.CancelUploadAsync(taskId);
                            await RefreshUploadTasksAsync();
                        }
                        catch (Exception ex) { AppLogger.Warn("MainWindow.UploadCancel", ex.Message); }
                    };
                    actions.Children.Add(cancel);
                }
                Grid.SetColumn(actions, 2);
                row.Children.Add(actions);
                card.Child = row;
                _uploadTasksHost.Children.Add(card);
            }
        }
        catch
        {
            // Transient backend errors are retried by the next timer tick.
        }
    }

    private async void ScanLostSongs_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null) return;
        var progress = ThemedDialogs.ApplyTheme(new ContentDialog
        {
            Title = T("扫描丢失曲目", "Scan missing tracks"),
            Content = new TextBlock { Text = T("正在检查本地文件与服务器曲库…", "Checking local files and server catalogues…") },
            CloseButtonText = T("关闭", "Close"),
            XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme,
        });
        try
        {
            var progressTask = ThemedDialogs.ShowSafeAsync(progress);
            var result = await _backend.ScanLostSongsAsync();
            string text;
            if (result.Missing.Count == 0 && result.Inaccessible.Count == 0)
            {
                text = T("未发现丢失曲目", "No missing tracks found");
            }
            else
            {
                text = $"{T("丢失文件", "Missing files")}：{result.Missing.Count}\n{T("无法访问", "Inaccessible")}：{result.Inaccessible.Count}";
                if (result.Missing.Count > 0)
                {
                    text += "\n\n" + T("丢失文件", "Missing files") + "：\n" + string.Join("\n", result.Missing.Take(30)
                        .Select(s => s.Artist + " - " + s.Title));
                }
                if (result.Inaccessible.Count > 0)
                {
                    text += "\n\n" + T("无法访问", "Inaccessible") + "：\n" + string.Join("\n", result.Inaccessible.Take(30)
                        .Select(s => s.Artist + " - " + s.Title));
                }
            }
            progress.Hide();
            await progressTask;
            await ThemedDialogs.ShowSafeAsync(ThemedDialogs.ApplyTheme(new ContentDialog
            {
                Title = T("扫描丢失曲目", "Scan missing tracks"),
                Content = new ScrollViewer
                {
                    MaxHeight = 480,
                    Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
                },
                CloseButtonText = T("关闭", "Close"),
                XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme,
            }));
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.ScanLostSongs", ex.Message);
            try { progress.Hide(); } catch (Exception hideEx) { AppLogger.Diag("MainWindow.ScanLostSongs", hideEx.Message); }
            try
            {
                await ThemedDialogs.ShowSafeAsync(ThemedDialogs.ApplyTheme(new ContentDialog
                {
                    Title = T("扫描失败", "Scan failed"),
                    Content = new TextBlock { Text = ex.Message, TextWrapping = TextWrapping.Wrap },
                    CloseButtonText = T("关闭", "Close"),
                    XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme,
                }));
            }
            catch (Exception dlgEx) { AppLogger.Warn("MainWindow.ScanLostSongsDialog", dlgEx.Message); }
        }
    }

    private async Task RefreshLocalCollectionViewsAsync()
    {
        if (_collectionCache.TryGetValue("local|", out var localView))
        {
            await localView.RefreshAsync(silent: true);
        }
        if (_homeView is not null)
        {
            _ = _homeView.LoadAsync(silent: true);
        }
    }

    private async Task<bool> PickAndAddFolderAsync()
    {
        if (_backend is null) return false;
        var picker = new Windows.Storage.Pickers.FolderPicker();
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _hwnd);
        picker.FileTypeFilter.Add("*");
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return false;
        try
        {
            await _backend.AddFolderAsync(folder.Path);
            _backendStatus = "已导入文件夹：" + folder.Path;
            await RefreshLocalCollectionViewsAsync();
            return true;
        }
        catch (Exception ex)
        {
            _backendStatus = "导入文件夹失败：" + ex.Message;
            throw;
        }
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await PickAndAddFolderAsync();
        }
        catch
        {
            // Status already recorded in _backendStatus.
        }
    }

    private async void RestoreDefaults_Click(object sender, RoutedEventArgs e)
    {
        if (_backend is null) return;
        try
        {
            var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
            {
                Title = T("恢复默认设置", "Restore defaults"),
                Content = T("恢复主题、颜色、背景、歌词、播放与快捷键设置；服务器账号、音乐库、收藏、歌单和网络电台会保留。",
                    "Reset theme, colors, background, lyrics, playback and shortcuts. Accounts, library, favorites, playlists and radios are kept."),
                PrimaryButtonText = T("恢复", "Reset"),
                CloseButtonText = T("取消", "Cancel"),
                DefaultButton = ContentDialogButton.Close,
            }, Root.XamlRoot);
            if (await ThemedDialogs.ShowSafeAsync(dialog, Root.XamlRoot, applyTheme: false, context: "MainWindow.RestoreDefaults") != ContentDialogResult.Primary) return;
            await _backend.RestoreDefaultsAsync();
        }
        catch (Exception ex) { AppLogger.Error("MainWindow.RestoreDefaults_Click", "Restore defaults failed", ex); return; }
        await Task.Delay(250);
        try
        {
            await _settingsStore.LoadAsync(force: true, SettingsChangeKind.All);
            SyncBackgroundIntervals();
            _hiddenPagesLocal = new HashSet<string>(DefaultHiddenPages, StringComparer.Ordinal);
            _navOrderLocal = new List<string>(DefaultNavOrder);
            _hiddenHomeLocal.Clear();
            BuildNav();
            if (_homeView is not null) _ = _homeView.LoadAsync(silent: true);
            RefreshCurrentSettingsPage();
            if (_generalMaintenanceRows.Children.FirstOrDefault() is SettingsRow row)
            {
                row.Description = T("已恢复默认设置", "Defaults restored");
            }
        }
        catch (Exception ex) { AppLogger.Error("MainWindow.RestoreDefaults_Click", "Post-reset reload failed", ex); }
    }

    /// <summary>Playback and lyric settings backed by the session patch command.</summary>
    private void BuildLyricBehaviorSettings(PlaybackSettingsDto s)
    {
        if (LyricBehaviorHost is null) return;
        LyricBehaviorHost.Children.Clear();
            LyricBehaviorHost.Children.Add(SectionLabel("歌词"));
            LyricBehaviorHost.Children.Add(SettingsToggle("自动滚动到当前歌词", s.AutoScroll, "autoScroll"));
            LyricBehaviorHost.Children.Add(SettingsToggle("在线匹配歌词", s.OnlineLyrics, "onlineLyrics"));
            LyricBehaviorHost.Children.Add(SettingsToggle("在线匹配封面", s.OnlineArtwork, "onlineArtwork"));
            LyricBehaviorHost.Children.Add(SettingsCombo("歌词对齐", new[]
            {
                ("靠左", "LEFT"), ("居中", "CENTER"), ("靠右", "RIGHT"),
            }, s.LyricAlign, "lyricAlign"));
            LyricBehaviorHost.Children.Add(SettingsSlider("歌词字号", 12, 36, s.PlayerLyricFontSize > 0 ? s.PlayerLyricFontSize : 20, "playerLyricFontSize"));
            LyricBehaviorHost.Children.Add(SettingsSlider("歌词行距", 4, 32, s.PlayerLyricSpacing > 0 ? s.PlayerLyricSpacing : 20, "playerLyricSpacing"));

            LyricBehaviorHost.Children.Add(SectionLabel("歌词颜色"));
            LyricBehaviorHost.Children.Add(SettingsColor("已唱歌词颜色", s.Sung, "sung"));
            LyricBehaviorHost.Children.Add(SettingsColor("未唱歌词颜色", s.Unsung, "unsung"));

            LyricBehaviorHost.Children.Add(SectionLabel("桌面歌词"));
            LyricBehaviorHost.Children.Add(SettingsToggle("显示桌面歌词", s.Overlay, "overlay"));
            LyricBehaviorHost.Children.Add(SettingsToggle("锁定桌面歌词位置", s.OverlayLocked, "overlayLocked"));
            LyricBehaviorHost.Children.Add(SettingsCombo("桌面歌词字号", new[]
            {
                ("24", "24"), ("30", "30"), ("36", "36"), ("42", "42"),
            }, s.OverlayFontSize.ToString(), "overlayFontSize"));
            LyricBehaviorHost.Children.Add(SettingsCombo("歌词行数", new[]
            {
                ("单行", "ONE_LINE"), ("双行", "TWO_LINES"), ("上下行错落", "TWO_LINES_STAGGERED"),
            }, s.OverlayLyricsStyle, "overlayLyricsStyle"));
            LyricBehaviorHost.Children.Add(SettingsSlider("桌面歌词背景透明度", 0, 1, s.OverlayBackgroundOpacity, "overlayBackgroundOpacity", 0.05, true));
            LyricBehaviorHost.Children.Add(SettingsSlider("桌面歌词文字透明度", 0, 1, s.OverlayTextOpacity, "overlayTextOpacity", 0.05, true));

    }

    private async void BuildPlaybackSettings()
    {
        if (_backend is null || PlaybackSettingsHost is null || _buildingPlayback) return;
        _buildingPlayback = true;
        try
        {
            await _settingsStore.LoadAsync(force: true, SettingsChangeKind.All);
            BuildGeneralSettings();
            BuildServerSettingsPage();
            BuildAppearanceSettingsPage();
            BuildLyricsSettingsPage();
            BuildShortcutSettingsPage();
            try
            {
                if (_backend is not null) _audioDevices ??= await _backend.RequestAudioDevicesAsync();
            }
            catch (Exception ex)
            {
                AppLogger.Warn("MainWindow.LoadAudioDevices", ex.Message);
            }
            BuildAudioSettingsPage();
            var s = _playbackSettings;
            if (s is null) return;
            PlaybackSettingsHost.Children.Clear();
            PlaybackSettingsHost.Children.Add(SectionLabel("播放"));
            PlaybackSettingsHost.Children.Add(SettingsToggle("流错误后自动下一首", s.AutoNextOnError, "autoNextOnError"));
            PlaybackSettingsHost.Children.Add(SettingsToggle("启用服务器播放缓存", s.PlaybackCache, "playbackCache"));
            PlaybackSettingsHost.Children.Add(SettingsCombo("服务器码率", new[]
            {
                ("自动", "0"), ("64 kbps", "64"), ("96 kbps", "96"), ("128 kbps", "128"),
                ("192 kbps", "192"), ("256 kbps", "256"), ("320 kbps", "320"),
            }, s.Bitrate.ToString(), "bitrate"));
            PlaybackSettingsHost.Children.Add(SettingsCombo("转码格式", new[]
            {
                ("Opus", "opus"), ("MP3", "mp3"), ("FLAC", "flac"),
            }, s.Format, "format"));
            PlaybackSettingsHost.Children.Add(SettingsCombo("缓存上限", new[]
            {
                ("512 MB", "512"), ("1 GB", "1024"), ("2 GB", "2048"), ("4 GB", "4096"), ("8 GB", "8192"),
            }, s.CacheLimitMb.ToString(), "cacheLimitMb"));
            PlaybackSettingsHost.Children.Add(SettingsCombo("缓存保留", new[]
            {
                ("1 天", "24"), ("3 天", "72"), ("7 天", "168"), ("30 天", "720"),
            }, s.CacheRetentionHours.ToString(), "cacheRetentionHours"));
            PlaybackSettingsHost.Children.Add(SettingsCombo("记录播放阈值", new[]
            {
                ("30%", "30"), ("50%", "50"), ("70%", "70"), ("90%", "90"), ("100%", "100"),
            }, s.ScrobblePercent.ToString(), "scrobblePercent"));
            BuildLyricBehaviorSettings(s);

            var reset = new Button
            {
                Content = "恢复播放与歌词默认值",
                CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 8, 0, 0),
            };
            reset.Click += async (_, _) =>
            {
                if (_backend is null) return;
                try
                {
                    await _backend.PatchPlaybackSettingsAsync(new Dictionary<string, object?>
                    {
                        ["playerLyricStyle"] = "LUMINOUS",
                        ["playerLyricFontSize"] = 20,
                        ["playerLyricSpacing"] = 20,
                        ["playerLyricFollowCover"] = true,
                        ["overlayLyricFollowCover"] = true,
                        ["overlay"] = false,
                        ["overlayLocked"] = false,
                        ["overlayFontSize"] = 36,
                        ["overlayLyricsStyle"] = "TWO_LINES_STAGGERED",
                        ["overlayBackgroundOpacity"] = 0.0f,
                        ["overlayTextOpacity"] = 1.0f,
                        ["autoScroll"] = true,
                        ["lyricWaveAnimation"] = true,
                        ["lyricAlign"] = "LEFT",
                        ["onlineArtwork"] = false,
                    });
                }
                catch (Exception ex) { AppLogger.Warn("MainWindow.ResetPlaybackDefaults", ex.Message); }
            };
            PlaybackSettingsHost.Children.Add(reset);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("MainWindow.BuildPlaybackSettings", ex.Message);
        }
        finally
        {
            _buildingPlayback = false;
        }
    }

    private static TextBlock SectionLabel(string text) => new()
    {
        Text = text,
        Style = (Style)Application.Current.Resources["SettingsGroupTitleStyle"],
        Margin = new Thickness(0, 12, 0, 4),
    };

    private FrameworkElement SettingsToggle(string label, bool value, string key)
    {
        var toggle = new ToggleSwitch
        {
            IsOn = value,
            OnContent = "",
            OffContent = "",
            MinWidth = 0,
        };
        toggle.Toggled += async (_, _) =>
        {
            if (_buildingPlayback || _backend is null) return;
            await PatchPlaybackAsync(key, toggle.IsOn);
            if (key == "overlay") await SyncDesktopLyricsAsync(toggle.IsOn);
        };
        return new SettingsRow { Icon = SettingsIconFor(key), Title = label, RowContent = toggle };
    }

    private FrameworkElement SettingsCombo(string label, (string Label, string Value)[] options,
        string selected, string key)
    {
        var combo = AuroraWinUI.Core.ThemedDialogs.ThemeCombo(new ComboBox { Width = 240, HorizontalAlignment = HorizontalAlignment.Right });
        foreach (var (text, value) in options)
        {
            combo.Items.Add(new ComboBoxItem { Content = text, Tag = value });
        }
        for (var i = 0; i < options.Length; i++)
        {
            if (options[i].Value == selected)
            {
                combo.SelectedIndex = i;
                break;
            }
        }
        if (combo.SelectedIndex < 0) combo.SelectedIndex = 0;
        combo.SelectionChanged += async (_, _) =>
        {
            if (_buildingPlayback || _backend is null) return;
            if (combo.SelectedItem is ComboBoxItem item && item.Tag is string value)
            {
                await PatchPlaybackAsync(key, value);
            }
        };
        return new SettingsRow { Icon = SettingsIconFor(key), Title = label, RowContent = combo };
    }

    private FrameworkElement SettingsSlider(string label, double min, double max, double value, string key,
        double step = 1, bool floating = false)
    {
        var slider = new Slider
        {
            Minimum = min,
            Maximum = max,
            StepFrequency = step,
            Value = Math.Clamp(value, min, max),
            Width = 260,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        slider.ValueChanged += async (_, e) =>
        {
            if (_buildingPlayback || _backend is null) return;
            object payload = floating ? (float)Math.Round(e.NewValue, 2) : (int)Math.Round(e.NewValue);
            await PatchPlaybackAsync(key, payload);
        };
        return new SettingsRow { Icon = SettingsIconFor(key), Title = label, RowContent = slider };
    }

    private FrameworkElement SettingsColor(string label, int rgb, string key)
    {
        var swatch = new Border
        {
            Width = 28,
            Height = 28,
            CornerRadius = new CornerRadius(7),
            Background = new SolidColorBrush(Color.FromArgb(255,
                (byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF))),
            BorderBrush = (Brush)Application.Current.Resources["HairlineBrush"],
            BorderThickness = new Thickness(1),
        };
        var button = new Button
        {
            Content = swatch,
            Padding = new Thickness(4),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        button.Click += async (_, _) =>
        {
            await ThemedDialogs.RunSafeAsync(async () =>
            {
                var picker = new ColorPicker
                {
                    IsAlphaEnabled = false,
                    Color = Color.FromArgb(255,
                        (byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF)),
                };
                var dialog = ThemedDialogs.ApplyTheme(new ContentDialog
                {
                    Title = label,
                    Content = picker,
                    PrimaryButtonText = "保存",
                    CloseButtonText = "取消",
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = Root.XamlRoot, RequestedTheme = Root.RequestedTheme,
                });
                if (await ThemedDialogs.ShowSafeAsync(dialog, Root.XamlRoot, applyTheme: false, context: "MainWindow.ColorPicker") != ContentDialogResult.Primary) return;
                var color = picker.Color;
                var value = (color.R << 16) | (color.G << 8) | color.B;
                swatch.Background = new SolidColorBrush(Color.FromArgb(255, color.R, color.G, color.B));
                await PatchPlaybackAsync(key, value);
            }, "MainWindow.ColorPicker");
        };
        return new SettingsRow { Icon = "\uE790", Title = label, RowContent = button };
    }

    private static string SettingsIconFor(string key) => key switch
    {
        "bitrate" or "format" => "\uE8D6",
        "cacheLimitMb" or "cacheRetentionHours" or "playbackCache" => "\uE7B8",
        "onlineLyrics" or "playerLyricFontSize" or "playerLyricSpacing" or "lyricAlign" => "\uE8D2",
        "overlay" or "overlayFontSize" or "overlayLyricsStyle" or "overlayLocked" => "\uE7F4",
        _ => "\uE713",
    };

    private async Task PatchPlaybackAsync(string key, object value)
    {
        if (_backend is null) return;
        await _settingsStore.PatchAsync(key, value);
        if (key is "mergeVersions" or "versionPreference")
        {
            _collectionCache.Clear();
            _homeView?.MarkDirty();
            _searchView?.RefreshIfActive();
            if (_activeCollection is not null)
            {
                _ = _activeCollection.ForceRefreshForVersionChangeAsync();
            }
        }
    }

    private static Button CreateChip(string label, bool active, Action onClick)
    {
        var button = new Button
        {
            Content = label,
            FontSize = 12,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(0),
            Background = active
                ? (Brush)Application.Current.Resources["SelectedBrush"]
                : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Foreground = (Brush)Application.Current.Resources["TextBrush"],
        };
        button.Click += (_, _) => onClick();
        return button;
    }

    private static Color? ParseHexColor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var hex = value.Trim().TrimStart('#');
        if (hex.Length != 6 || !int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var rgb))
            return null;
        return Color.FromArgb(255, (byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));
    }

    private static Color InteractionColor(string name, byte alpha) => name switch
    {
        "PINK" => Color.FromArgb(alpha, 0xE0, 0x5C, 0x93),
        "BLUE" => Color.FromArgb(alpha, 0x1E, 0x5F, 0xBF),
        "PURPLE" => Color.FromArgb(alpha, 0x7A, 0x4F, 0xD0),
        "WHITE" => Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF),
        _ => Color.FromArgb(alpha, 0x28, 0x78, 0xD0),
    };

    private void BuildInteractionRows()
    {
        var options = new[]
        {
            ("PINK", "粉色"), ("LIGHT_BLUE", "浅蓝色"), ("BLUE", "蓝色"),
            ("PURPLE", "紫色"), ("WHITE", "白色"),
        };
        foreach (var (value, label) in options)
        {
            var hover = new Button { Content = label, Tag = value, CornerRadius = new CornerRadius(8), FontSize = 12 };
            hover.Click += async (_, _) =>
            {
                try { await _backend.SendAsync("hoverColor", ("value", value)); }
                catch (Exception ex) { AppLogger.Warn("MainWindow.SetHoverColor", ex.Message); }
            };
            HoverColorRow.Children.Add(hover);
            var selection = new Button { Content = label, Tag = value, CornerRadius = new CornerRadius(8), FontSize = 12 };
            selection.Click += async (_, _) =>
            {
                try { await _backend.SendAsync("selectionColor", ("value", value)); }
                catch (Exception ex) { AppLogger.Warn("MainWindow.SetSelectionColor", ex.Message); }
            };
            SelectionColorRow.Children.Add(selection);
        }
    }

    private static void StyleColorRow(StackPanel row, string current)
    {
        foreach (var child in row.Children)
        {
            if (child is not Button button || button.Tag is not string tag) continue;
            var selected = tag == current;
            button.Background = selected
                ? (Brush)Application.Current.Resources["SelectedBrush"]
                : new SolidColorBrush(Colors.Transparent);
            button.BorderThickness = new Thickness(1);
            button.BorderBrush = selected
                ? (Brush)Application.Current.Resources["AccentBrush"]
                : new SolidColorBrush(Colors.Transparent);
        }
    }

    private void UpdateSettingsSelection()
    {
        StyleColorRow(HoverColorRow, _state.HoverColor);
        StyleColorRow(SelectionColorRow, _state.SelectionColor);
        foreach (var child in AppearanceRow.Children)
        {
            if (child is not Button button || button.Tag is not string tag) continue;
            var selected = tag == (_appearanceOverride ?? _state.Appearance);
            button.Background = selected
                ? (Brush)Application.Current.Resources["SelectedBrush"]
                : new SolidColorBrush(Colors.Transparent);
            button.BorderThickness = new Thickness(1);
            button.BorderBrush = selected ? new SolidColorBrush(_palette.Accent) : new SolidColorBrush(Colors.Transparent);
        }
        foreach (var child in FamilyRow.Children)
        {
            if (child is not Button button || button.Tag is not string tag) continue;
            var selected = tag == (_familyOverride ?? _state.ThemeFamily);
            button.Background = selected
                ? (Brush)Application.Current.Resources["SelectedBrush"]
                : new SolidColorBrush(Colors.Transparent);
            button.BorderThickness = new Thickness(selected ? 1 : 0);
            button.BorderBrush = new SolidColorBrush(_palette.Accent);
        }
        BackgroundPathText.Text = !string.IsNullOrWhiteSpace(_state.BackgroundFile)
            ? _state.BackgroundFile
            : !string.IsNullOrWhiteSpace(_state.BackgroundUrl) ? _state.BackgroundUrl : "未设置自定义背景";
    }

    private void RestoreLastPlaybackSnapshotSynchronously()
    {
        try
        {
            if (!File.Exists(LastPlaybackSnapshotPath)) return;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(LastPlaybackSnapshotPath));
            var root = doc.RootElement;
            var key = root.TryGetProperty("trackKey", out var k) ? k.GetString() ?? "" : "";
            var title = root.TryGetProperty("title", out var t) ? t.GetString() ?? "" : "";
            var artist = root.TryGetProperty("artist", out var a) ? a.GetString() ?? "" : "";
            var pos = root.TryGetProperty("lastPositionMs", out var p) && p.TryGetInt64(out var pv) ? Math.Max(0, pv) : 0;
            var dur = root.TryGetProperty("lastDurationMs", out var d) && d.TryGetInt64(out var dv) ? Math.Max(0, dv) : 0;
            if (string.IsNullOrEmpty(key)) return;
            _restoredTrackKey = key;
            _restoredPositionMs = dur > 0 ? Math.Clamp(pos, 0, dur) : pos;
            _restoredDurationMs = dur;

            if (!string.IsNullOrWhiteSpace(title)) BarTitle.Text = title;
            if (!string.IsNullOrWhiteSpace(artist)) BarArtist.Text = artist;
            if (_restoredDurationMs > 0)
            {
                DurationText.Text = FormatTime(_restoredDurationMs);
                PositionText.Text = FormatTime(_restoredPositionMs);
                _updatingPosition = true;
                PositionSlider.Maximum = Math.Max(1, _restoredDurationMs);
                PositionSlider.Value = Math.Clamp(_restoredPositionMs, 0, _restoredDurationMs);
                _updatingPosition = false;
            }
            else if (_restoredPositionMs > 0)
            {
                PositionText.Text = FormatTime(_restoredPositionMs);
            }
        }
        catch (Exception ex) { AppLogger.Diag("MainWindow.RestorePlaybackSnapshot", ex.Message); }
    }

    private readonly object _snapshotWriteLock = new();

    private void PersistLastPlaybackSnapshot(BackendState state, long positionMs, long durationMs, bool force)
    {
        var track = state.Track;
        if (track is null || string.IsNullOrWhiteSpace(track.Key)) return;
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!force && nowMs - _lastSnapshotWriteUtcMs < 5000) return;
        _lastSnapshotWriteUtcMs = nowMs;
        _restoredTrackKey = track.Key;
        _restoredPositionMs = Math.Max(0, positionMs);
        _restoredDurationMs = Math.Max(0, durationMs);
        var payload = System.Text.Json.JsonSerializer.Serialize(new
        {
            trackKey = track.Key,
            title = track.Title ?? "",
            artist = track.Artist ?? "",
            lastPositionMs = _restoredPositionMs,
            lastDurationMs = _restoredDurationMs,
        });
        void WriteSnapshot()
        {
            string? tempPath = null;
            try
            {
                lock (_snapshotWriteLock)
                {
                    var dir = Path.GetDirectoryName(LastPlaybackSnapshotPath);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    tempPath = LastPlaybackSnapshotPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                    File.WriteAllText(tempPath, payload);
                    File.Move(tempPath, LastPlaybackSnapshotPath, overwrite: true);
                    tempPath = null;
                }
            }
            catch (Exception ex)
            {
                AppLogger.Diag("MainWindow.PersistLastPlaybackSnapshot", ex.Message);
            }
            finally
            {
                if (tempPath is not null)
                {
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); }
                    catch (Exception cleanupEx) { AppLogger.Diag("MainWindow.PersistLastPlaybackSnapshot.Cleanup", cleanupEx.Message); }
                }
            }
        }
        if (force)
        {
            WriteSnapshot();
        }
        else
        {
            _ = Task.Run(WriteSnapshot);
        }
    }

    private static string FormatTime(long milliseconds)
    {
        if (milliseconds < 0) milliseconds = 0;
        var total = TimeSpan.FromMilliseconds(milliseconds);
        return total.TotalHours >= 1
            ? $"{(int)total.TotalHours}:{total.Minutes:00}:{total.Seconds:00}"
            : $"{total.Minutes}:{total.Seconds:00}";
    }
}
