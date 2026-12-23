using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;
using Windows.UI;
using WinRT.Interop;
using AuroraWinUI.Core;
using AuroraWinUI.Features.NowPlaying;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Tray;

/// <summary>
/// QQ Music-style modern WinUI 3 mini tray control panel.
/// Reused as a single hidden top-most tool window across right-clicks and
/// idempotently destroyed on UI thread during MainWindow.CleanupOnExit().
/// </summary>
public sealed class TrayMenuWindow : Window
{
    private const double PanelDipWidth = 240.0;
    private const double DefaultDipHeight = 318.0;
    private const double EdgeMarginDip = 8.0;

    private readonly IntPtr _hwnd;
    private int _disposed;
    private bool _isVisible;
    private long _lastShownTicks;
    private bool _updatingVolume;
    private bool _draggingVolume;
    private long _lastVolumeSentTicks;
    private long _volumeGuardUntilTicks;

    private ThemePalette? _palette;
    private bool _isPlaying;
    private bool _isFavorite;
    private bool _hasTrack;
    private string _trackTitle = "Aurora Music";
    private string _trackSubtitle = "";
    private string _loopMode = "OFF";
    private bool _shuffle;
    private int _volume = 80;
    private bool _desktopLyricsOn;

    // Visual tree elements
    private readonly Border _rootBorder;
    private readonly Button _prevButton;
    private readonly Button _playPauseButton;
    private readonly FontIcon _playPauseIcon;
    private readonly Button _nextButton;
    private readonly Button _favoriteButton;
    private readonly FontIcon _favoriteIcon;
    private readonly TextBlock _titleText;
    private readonly Button _playModeButton;
    private readonly FontIcon _playModeIcon;
    private readonly Button _muteButton;
    private readonly FontIcon _muteIcon;
    private readonly Slider _volumeSlider;
    private readonly Border _dividerTop;
    private readonly Button _lyricsButton;
    private readonly Border _lyricsBadge;
    private readonly TextBlock _lyricsGlyph;
    private readonly TextBlock _lyricsLabel;
    private readonly Ellipse _lyricsActiveDot;
    private readonly Button _showMainButton;
    private readonly FontIcon _showMainIcon;
    private readonly TextBlock _showMainLabel;
    private readonly Button _settingsButton;
    private readonly FontIcon _settingsIcon;
    private readonly TextBlock _settingsLabel;
    private readonly Border _dividerBottom;
    private readonly Button _exitButton;
    private readonly FontIcon _exitIcon;
    private readonly TextBlock _exitLabel;

    public event Action? PreviousRequested;
    public event Action? PlayPauseRequested;
    public event Action? NextRequested;
    public event Action? FavoriteToggleRequested;
    public event Action? PlayModeCycleRequested;
    public event Action? MuteToggleRequested;
    public event Action<int, bool>? VolumeChanged;
    public event Action? DesktopLyricsToggleRequested;
    public event Action? ShowMainWindowRequested;
    public event Action? SettingsRequested;
    public event Action? ExitRequested;

    public TrayMenuWindow(ThemePalette initialPalette)
    {
        Title = "Aurora Music";
        _hwnd = WindowNative.GetWindowHandle(this);

        // Configure borderless, non-resizable, always-on-top tool window
        AppWindow.IsShownInSwitchers = false;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsResizable = false;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsAlwaysOnTop = true;
            presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        }

        ApplyToolWindowStyles();
        ApplyRoundedCornersOnce();

        // Build visual tree
        _rootBorder = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 14, 10, 8),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };

        var escAccel = new KeyboardAccelerator { Key = VirtualKey.Escape };
        escAccel.Invoked += (_, args) =>
        {
            args.Handled = true;
            HidePanel();
        };
        _rootBorder.KeyboardAccelerators.Add(escAccel);
        _rootBorder.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Escape)
            {
                e.Handled = true;
                HidePanel();
            }
        };

        var rootStack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 0,
        };

        // 1. Top pure icon transport row (Prev / Play-Pause / Next)
        var transportRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 16,
            Margin = new Thickness(0, 0, 0, 12),
        };

        _prevButton = CreateCircleIconButton(34, "\uE892", 14.5, out _);
        _prevButton.Click += (_, _) => PreviousRequested?.Invoke();

        _playPauseIcon = new FontIcon { Glyph = "\uE768", FontSize = 18 };
        _playPauseButton = new Button
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(22),
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Content = _playPauseIcon,
        };
        if (Application.Current.Resources.TryGetValue("PlayerBarPlayButtonStyle", out var playStyleObj) &&
            playStyleObj is Style playStyle)
        {
            _playPauseButton.Style = playStyle;
        }
        _playPauseButton.Click += (_, _) => PlayPauseRequested?.Invoke();

        _nextButton = CreateCircleIconButton(34, "\uE893", 14.5, out _);
        _nextButton.Click += (_, _) => NextRequested?.Invoke();

        transportRow.Children.Add(_prevButton);
        transportRow.Children.Add(_playPauseButton);
        transportRow.Children.Add(_nextButton);
        rootStack.Children.Add(transportRow);

        // 2. Song quick row: [Heart] [Centered Title] [Play Mode]
        var songRow = new Grid
        {
            Margin = new Thickness(2, 0, 2, 10),
            ColumnSpacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        songRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        songRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        songRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _favoriteButton = CreateCircleIconButton(28, "\uEB51", 14, out _favoriteIcon);
        _favoriteButton.Click += (_, _) => FavoriteToggleRequested?.Invoke();
        Grid.SetColumn(_favoriteButton, 0);

        _titleText = new TextBlock
        {
            Text = "Aurora Music",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(_titleText, 1);

        _playModeButton = CreateCircleIconButton(28, "\uE8EE", 14, out _playModeIcon);
        _playModeButton.Click += (_, _) => PlayModeCycleRequested?.Invoke();
        Grid.SetColumn(_playModeButton, 2);

        songRow.Children.Add(_favoriteButton);
        songRow.Children.Add(_titleText);
        songRow.Children.Add(_playModeButton);
        rootStack.Children.Add(songRow);

        // 3. Volume row: [Mute/Speaker] [Compact Slider]
        var volumeRow = new Grid
        {
            Margin = new Thickness(2, 0, 4, 8),
            ColumnSpacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
        };
        volumeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        volumeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _muteButton = CreateCircleIconButton(28, "\uE767", 14, out _muteIcon);
        _muteButton.Click += (_, _) => MuteToggleRequested?.Invoke();
        Grid.SetColumn(_muteButton, 0);

        _volumeSlider = new Slider
        {
            Minimum = 0,
            Maximum = 100,
            StepFrequency = 1,
            Value = 80,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsThumbToolTipEnabled = false,
        };
        if (Application.Current.Resources.TryGetValue("SlimPlayerSliderStyle", out var sliderStyleObj) &&
            sliderStyleObj is Style sliderStyle)
        {
            _volumeSlider.Style = sliderStyle;
        }
        _volumeSlider.ValueChanged += OnVolumeSliderValueChanged;
        _volumeSlider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnVolumeSliderPointerPressed), true);
        _volumeSlider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnVolumeSliderPointerReleased), true);
        _volumeSlider.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnVolumeSliderPointerCaptureLost), true);
        Grid.SetColumn(_volumeSlider, 1);

        volumeRow.Children.Add(_muteButton);
        volumeRow.Children.Add(_volumeSlider);
        rootStack.Children.Add(volumeRow);

        // Subtle divider between playback controls and action rows
        _dividerTop = new Border
        {
            Height = 1,
            Margin = new Thickness(4, 2, 4, 6),
        };
        rootStack.Children.Add(_dividerTop);

        // 4. Concise action rows
        var actionsStack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 2,
        };

        _lyricsActiveDot = new Ellipse
        {
            Width = 6,
            Height = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        _lyricsGlyph = new TextBlock
        {
            Text = "词",
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            LineHeight = 11,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 0.5),
        };
        _lyricsBadge = new Border
        {
            Width = 16,
            Height = 16,
            CornerRadius = new CornerRadius(3.5),
            BorderThickness = new Thickness(1.3),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = _lyricsGlyph,
        };
        _lyricsButton = CreateActionRowButtonWithIcon(_lyricsBadge, out _lyricsLabel, _lyricsActiveDot);
        _lyricsButton.Click += (_, _) => DesktopLyricsToggleRequested?.Invoke();

        _showMainButton = CreateActionRowButton("\uE8A7", out _showMainIcon, out _showMainLabel);
        _showMainButton.Click += (_, _) =>
        {
            HidePanel();
            ShowMainWindowRequested?.Invoke();
        };

        _settingsButton = CreateActionRowButton("\uE713", out _settingsIcon, out _settingsLabel);
        _settingsButton.Click += (_, _) =>
        {
            HidePanel();
            SettingsRequested?.Invoke();
        };

        _dividerBottom = new Border
        {
            Height = 1,
            Margin = new Thickness(4, 4, 4, 4),
        };

        _exitButton = CreateActionRowButton("\uE7E8", out _exitIcon, out _exitLabel);
        _exitButton.Click += (_, _) =>
        {
            HidePanel();
            ExitRequested?.Invoke();
        };

        actionsStack.Children.Add(_lyricsButton);
        actionsStack.Children.Add(_showMainButton);
        actionsStack.Children.Add(_settingsButton);
        actionsStack.Children.Add(_dividerBottom);
        actionsStack.Children.Add(_exitButton);
        rootStack.Children.Add(actionsStack);

        _rootBorder.Child = rootStack;
        Content = _rootBorder;

        Activated += OnWindowActivated;
        AppWindow.Closing += OnAppWindowClosing;

        ApplyTheme(initialPalette);
        RefreshLocalization();

        // Keep hidden initially without stealing focus
        AppWindow.Hide();
    }

    private static Button CreateCircleIconButton(double size, string glyph, double glyphSize, out FontIcon icon)
    {
        icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = glyphSize,
        };
        var btn = new Button
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2.0),
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
            BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Content = icon,
        };
        if (Application.Current.Resources.TryGetValue("IconButtonStyle", out var styleObj) &&
            styleObj is Style iconStyle)
        {
            btn.Style = iconStyle;
            btn.Width = size;
            btn.Height = size;
            btn.CornerRadius = new CornerRadius(size / 2.0);
        }
        return btn;
    }

    private static Button CreateActionRowButton(
        string glyph,
        out FontIcon icon,
        out TextBlock label,
        FrameworkElement? trailingElement = null)
    {
        icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 15,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        return CreateActionRowButtonWithIcon(icon, out label, trailingElement);
    }

    private static Button CreateActionRowButtonWithIcon(
        FrameworkElement iconElement,
        out TextBlock label,
        FrameworkElement? trailingElement = null)
    {
        label = new TextBlock
        {
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Left,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        };

        var rowGrid = new Grid
        {
            ColumnSpacing = 10,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
        };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (trailingElement is not null)
        {
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(trailingElement, 2);
            rowGrid.Children.Add(trailingElement);
        }

        Grid.SetColumn(iconElement, 0);
        Grid.SetColumn(label, 1);
        rowGrid.Children.Add(iconElement);
        rowGrid.Children.Add(label);

        var btn = new Button
        {
            Height = 34,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(10, 0, 10, 0),
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
            BorderThickness = new Thickness(0),
            Content = rowGrid,
        };
        if (Application.Current.Resources.TryGetValue("NavButtonStyle", out var styleObj) &&
            styleObj is Style navStyle)
        {
            btn.Style = navStyle;
            // NavButtonStyle inherits Width="36" from IconButtonStyle; clear it so the row stretches full width.
            btn.Width = double.NaN;
            btn.Height = 34;
            btn.HorizontalAlignment = HorizontalAlignment.Stretch;
            btn.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            btn.VerticalContentAlignment = VerticalAlignment.Center;
            btn.Padding = new Thickness(10, 0, 10, 0);
            btn.CornerRadius = new CornerRadius(8);
        }
        return btn;
    }

    public void ShowAt(int screenX, int screenY)
    {
        if (Volatile.Read(ref _disposed) != 0 || _hwnd == IntPtr.Zero) return;
        try
        {
            var pt = new POINT { X = screenX, Y = screenY };
            var hMon = MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST);
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(hMon, ref mi))
            {
                mi.rcWork = new RECT { Left = 0, Top = 0, Right = 1920, Bottom = 1040 };
            }

            var dpi = ResolveMonitorDpi(hMon);
            var scale = dpi / 96.0;

            _rootBorder.Measure(new Size(PanelDipWidth, double.PositiveInfinity));
            var desiredHeight = _rootBorder.DesiredSize.Height;
            var dipHeight = desiredHeight > 120.0 && desiredHeight < 600.0
                ? Math.Ceiling(desiredHeight)
                : DefaultDipHeight;

            var physW = Math.Max(160, (int)Math.Round(PanelDipWidth * scale));
            var physH = Math.Max(200, (int)Math.Round(dipHeight * scale));
            var margin = Math.Max(4, (int)Math.Round(EdgeMarginDip * scale));

            var work = mi.rcWork;
            var minX = work.Left + margin;
            var maxX = Math.Max(minX, work.Right - physW - margin);
            var x = Math.Clamp(screenX - (physW / 2), minX, maxX);

            var minY = work.Top + margin;
            var maxY = Math.Max(minY, work.Bottom - physH - margin);
            // Pop up directly above the cursor / tray icon, clamped inside the monitor work area.
            var preferredY = Math.Min(screenY - physH - margin, maxY);
            if (preferredY < minY)
            {
                // Taskbar is at the top of the screen: place right below the cursor.
                preferredY = Math.Max(screenY + margin, minY);
            }
            var y = Math.Clamp(preferredY, minY, maxY);

            AppWindow.MoveAndResize(new RectInt32(x, y, physW, physH));

            _lastShownTicks = Stopwatch.GetTimestamp();
            _isVisible = true;
            AppWindow.Show(true);
            SetWindowPos(_hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
            SetForegroundWindow(_hwnd);
            Activate();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("TrayMenuWindow.ShowAt", "Failed to show tray control panel", ex);
        }
    }

    public void HidePanel()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _draggingVolume = false;
        if (!_isVisible && !AppWindow.IsVisible) return;
        _isVisible = false;
        try
        {
            AppWindow.Hide();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("TrayMenuWindow.HidePanel", "Failed to hide tray control panel", ex);
        }
    }

    public void ApplyTheme(ThemePalette palette)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _palette = palette;
        try
        {
            var theme = palette.Dark ? ElementTheme.Dark : ElementTheme.Light;
            _rootBorder.RequestedTheme = theme;

            var surface = ResolveOpaqueSurface(palette);
            var borderColor = palette.Dark
                ? Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)
                : Color.FromArgb(0x20, 0x00, 0x00, 0x00);
            var dividerColor = palette.Dark
                ? Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)
                : Color.FromArgb(0x14, 0x00, 0x00, 0x00);
            var dangerColor = palette.Dark
                ? Color.FromArgb(255, 0xF4, 0x72, 0x72)
                : Color.FromArgb(255, 0xC4, 0x2B, 0x1C);

            _rootBorder.Background = new SolidColorBrush(surface);
            _rootBorder.BorderBrush = new SolidColorBrush(borderColor);

            var textBrush = new SolidColorBrush(palette.Text);
            var mutedBrush = new SolidColorBrush(palette.Muted);
            var accentBrush = new SolidColorBrush(palette.Accent);
            var onAccentBrush = new SolidColorBrush(palette.Dark ? Color.FromArgb(255, 0xFF, 0xFF, 0xFF) : palette.OnAccent);
            var dividerBrush = new SolidColorBrush(dividerColor);
            var dangerBrush = new SolidColorBrush(dangerColor);

            _prevButton.Foreground = textBrush;
            _nextButton.Foreground = textBrush;
            _playPauseButton.Background = accentBrush;
            _playPauseButton.Foreground = onAccentBrush;
            _playPauseIcon.Foreground = onAccentBrush;

            _titleText.Foreground = textBrush;
            _muteButton.Foreground = mutedBrush;
            _muteIcon.Foreground = _volume == 0 ? mutedBrush : textBrush;

            _dividerTop.Background = dividerBrush;
            _dividerBottom.Background = dividerBrush;

            _showMainIcon.Foreground = mutedBrush;
            _showMainLabel.Foreground = textBrush;
            _settingsIcon.Foreground = mutedBrush;
            _settingsLabel.Foreground = textBrush;
            _exitIcon.Foreground = dangerBrush;
            _exitLabel.Foreground = textBrush;

            _lyricsActiveDot.Fill = accentBrush;

            ApplyDynamicAccentStates();
            ApplyDwmTheme(palette.Dark, surface, borderColor);
            UpdateTooltips();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("TrayMenuWindow.ApplyTheme", "Theme update failed", ex);
        }
    }

    public void UpdateState(
        bool isPlaying,
        string? trackTitle,
        string? trackArtist,
        bool isFavorite,
        bool hasTrack,
        string? loopMode,
        bool shuffle,
        int volume,
        bool desktopLyricsOn)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _isPlaying = isPlaying;
        _hasTrack = hasTrack;
        _isFavorite = hasTrack && isFavorite;
        _trackTitle = !string.IsNullOrWhiteSpace(trackTitle) ? trackTitle : "Aurora Music";
        _trackSubtitle = !string.IsNullOrWhiteSpace(trackArtist) ? trackArtist : "";
        _loopMode = string.IsNullOrWhiteSpace(loopMode) ? "OFF" : loopMode;
        _shuffle = shuffle;
        _volume = Math.Clamp(volume, 0, 100);
        _desktopLyricsOn = desktopLyricsOn;

        _playPauseIcon.Glyph = _isPlaying ? "\uE769" : "\uE768";
        _titleText.Text = _trackTitle;

        _favoriteButton.IsEnabled = _hasTrack;
        _favoriteButton.Opacity = _hasTrack ? 1.0 : 0.4;
        _favoriteIcon.Glyph = _isFavorite ? "\uEB52" : "\uEB51";

        _playModeIcon.Glyph = _shuffle
            ? "\uE8B1"
            : _loopMode == "ONE"
                ? "\uE8ED"
                : "\uE8EE";

        _muteIcon.Glyph = _volume == 0 ? "\uE74F" : "\uE767";

        if (!_draggingVolume &&
            Stopwatch.GetTimestamp() >= _volumeGuardUntilTicks &&
            Math.Abs(_volumeSlider.Value - _volume) > 0.5)
        {
            _updatingVolume = true;
            _volumeSlider.Value = _volume;
            _updatingVolume = false;
        }

        _lyricsActiveDot.Visibility = _desktopLyricsOn ? Visibility.Visible : Visibility.Collapsed;
        UpdateDesktopLyricsLabel();

        ApplyDynamicAccentStates();
        UpdateTooltips();
    }

    public void UpdateDesktopLyricsState(bool desktopLyricsOn)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        _desktopLyricsOn = desktopLyricsOn;
        _lyricsActiveDot.Visibility = _desktopLyricsOn ? Visibility.Visible : Visibility.Collapsed;
        UpdateDesktopLyricsLabel();
        ApplyDynamicAccentStates();
        UpdateTooltips();
    }

    public void RefreshLocalization()
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        var (glyph, isCjk) = LocalizationService.DesktopLyricsBadgeGlyph();
        _lyricsGlyph.Text = glyph;
        _lyricsGlyph.FontWeight = isCjk ? FontWeights.SemiBold : FontWeights.Bold;
        _lyricsGlyph.Margin = isCjk ? new Thickness(0, 0, 0, 0.5) : new Thickness(0);
        UpdateDesktopLyricsLabel();
        _showMainLabel.Text = T("显示主窗口", "Show main window");
        _settingsLabel.Text = T("设置", "Settings");
        _exitLabel.Text = T("退出 Aurora Music", "Exit Aurora Music");
        UpdateTooltips();
    }

    private void UpdateDesktopLyricsLabel()
    {
        _lyricsLabel.Text = _desktopLyricsOn
            ? T("隐藏桌面歌词", "Hide desktop lyrics")
            : T("显示桌面歌词", "Show desktop lyrics");
    }

    /// <summary>
    /// Idempotent teardown called on the UI thread from MainWindow.CleanupOnExit()
    /// BEFORE MainWindow.Close() and Application.Current.Exit(), preventing CoreMessagingXP.dll 0xc000027b.
    /// </summary>
    public void CloseForExit()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _isVisible = false;
        _draggingVolume = false;

        PreviousRequested = null;
        PlayPauseRequested = null;
        NextRequested = null;
        FavoriteToggleRequested = null;
        PlayModeCycleRequested = null;
        MuteToggleRequested = null;
        VolumeChanged = null;
        DesktopLyricsToggleRequested = null;
        ShowMainWindowRequested = null;
        SettingsRequested = null;
        ExitRequested = null;

        try { Activated -= OnWindowActivated; }
        catch (Exception ex) { AppLogger.Diag("TrayMenuWindow.CloseForExit", $"Detach Activated skipped: {ex.Message}"); }
        try { AppWindow.Closing -= OnAppWindowClosing; }
        catch (Exception ex) { AppLogger.Diag("TrayMenuWindow.CloseForExit", $"Detach Closing skipped: {ex.Message}"); }
        try { AppWindow.Hide(); }
        catch (Exception ex) { AppLogger.Diag("TrayMenuWindow.CloseForExit", $"Hide skipped: {ex.Message}"); }
        try { Content = null; }
        catch (Exception ex) { AppLogger.Diag("TrayMenuWindow.CloseForExit", $"Content clear skipped: {ex.Message}"); }
        try { Close(); }
        catch (Exception ex)
        {
            AppLogger.Warn("TrayMenuWindow.CloseForExit", "Close during exit failed", ex);
        }
    }

    private void ApplyDynamicAccentStates()
    {
        var palette = _palette;
        if (palette is null) return;

        var accentBrush = new SolidColorBrush(palette.Accent);
        var mutedBrush = new SolidColorBrush(palette.Muted);
        var textBrush = new SolidColorBrush(palette.Text);

        _favoriteIcon.Foreground = _isFavorite ? accentBrush : mutedBrush;
        var modeActive = _shuffle || _loopMode != "OFF";
        _playModeIcon.Foreground = modeActive ? accentBrush : mutedBrush;
        _muteIcon.Foreground = _volume == 0 ? mutedBrush : textBrush;

        var badgeInactiveStroke = new SolidColorBrush(Color.FromArgb(0x99, palette.Muted.R, palette.Muted.G, palette.Muted.B));
        var badgeActiveFill = new SolidColorBrush(Color.FromArgb(0x24, palette.Accent.R, palette.Accent.G, palette.Accent.B));
        _lyricsBadge.Background = _desktopLyricsOn ? badgeActiveFill : new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        _lyricsBadge.BorderBrush = _desktopLyricsOn ? accentBrush : badgeInactiveStroke;
        _lyricsGlyph.Foreground = _desktopLyricsOn ? accentBrush : mutedBrush;
        _lyricsLabel.Foreground = _desktopLyricsOn ? accentBrush : textBrush;
        _lyricsLabel.FontWeight = _desktopLyricsOn ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void UpdateTooltips()
    {
        var theme = _palette?.Dark == true ? ElementTheme.Dark : ElementTheme.Light;
        SetThemedToolTip(_prevButton, T("上一首", "Previous"), theme);
        SetThemedToolTip(_playPauseButton, _isPlaying ? T("暂停", "Pause") : T("播放", "Play"), theme);
        SetThemedToolTip(_nextButton, T("下一首", "Next"), theme);
        SetThemedToolTip(_favoriteButton, _isFavorite ? T("取消收藏", "Unfavorite") : T("收藏", "Favorite"), theme);
        SetThemedToolTip(_lyricsButton, _desktopLyricsOn ? T("关闭桌面歌词", "Hide desktop lyrics") : T("开启桌面歌词", "Show desktop lyrics"), theme);

        var modeTip = _shuffle
            ? T("随机播放", "Shuffle")
            : _loopMode switch
            {
                "ONE" => T("单曲循环", "Repeat one"),
                "ALL" => T("列表循环", "Repeat all"),
                _ => T("关闭循环", "Repeat off"),
            };
        SetThemedToolTip(_playModeButton, modeTip, theme);
        SetThemedToolTip(_muteButton, _volume == 0 ? T("取消静音", "Unmute") : T("静音", "Mute"), theme);

        var titleTip = string.IsNullOrWhiteSpace(_trackSubtitle)
            ? _trackTitle
            : $"{_trackTitle} — {_trackSubtitle}";
        SetThemedToolTip(_titleText, titleTip, theme);
    }

    private static void SetThemedToolTip(DependencyObject target, string text, ElementTheme theme)
    {
        ToolTipService.SetToolTip(target, new ToolTip
        {
            Content = text,
            RequestedTheme = theme,
        });
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            var elapsedMs = (Stopwatch.GetTimestamp() - _lastShownTicks) * 1000.0 / Stopwatch.Frequency;
            if (elapsedMs >= 80.0)
            {
                HidePanel();
            }
        }
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            args.Cancel = true;
            HidePanel();
        }
    }

    private void OnVolumeSliderPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _draggingVolume = true;
    }

    private void OnVolumeSliderPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        CommitVolumeDrag();
    }

    private void OnVolumeSliderPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_draggingVolume) CommitVolumeDrag();
    }

    private void CommitVolumeDrag()
    {
        if (!_draggingVolume) return;
        _draggingVolume = false;
        _volumeGuardUntilTicks = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 0.35);
        var val = Math.Clamp((int)Math.Round(_volumeSlider.Value), 0, 100);
        _volume = val;
        _muteIcon.Glyph = val == 0 ? "\uE74F" : "\uE767";
        VolumeChanged?.Invoke(val, true);
    }

    private void OnVolumeSliderValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_updatingVolume || Volatile.Read(ref _disposed) != 0) return;
        var val = Math.Clamp((int)Math.Round(e.NewValue), 0, 100);
        _volume = val;
        _muteIcon.Glyph = val == 0 ? "\uE74F" : "\uE767";
        if (!_draggingVolume)
        {
            _volumeGuardUntilTicks = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 0.35);
            VolumeChanged?.Invoke(val, true);
            return;
        }

        var now = Stopwatch.GetTimestamp();
        if ((now - _lastVolumeSentTicks) * 1000.0 / Stopwatch.Frequency >= 35.0)
        {
            _lastVolumeSentTicks = now;
            VolumeChanged?.Invoke(val, false);
        }
    }

    private static Color ResolveOpaqueSurface(ThemePalette palette)
    {
        var card = palette.Card;
        if (card.A == 255) return card;
        // Alpha-blend translucent Glass card over Window background so WinUI Window has no black bleed.
        var a = card.A / 255.0;
        var inv = 1.0 - a;
        var bg = palette.Window;
        var r = (byte)Math.Clamp((int)Math.Round(card.R * a + bg.R * inv), 0, 255);
        var g = (byte)Math.Clamp((int)Math.Round(card.G * a + bg.G * inv), 0, 255);
        var b = (byte)Math.Clamp((int)Math.Round(card.B * a + bg.B * inv), 0, 255);
        return Color.FromArgb(255, r, g, b);
    }

    private void ApplyToolWindowStyles()
    {
        if (_hwnd == IntPtr.Zero) return;
        var exStyle = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
        exStyle = (exStyle | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW;
        SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(exStyle));
    }

    private void ApplyRoundedCornersOnce()
    {
        if (_hwnd == IntPtr.Zero) return;
        var corners = DWMWCP_ROUND;
        DwmSetWindowAttribute(_hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corners, sizeof(int));
    }

    private void ApplyDwmTheme(bool dark, Color surface, Color border)
    {
        if (_hwnd == IntPtr.Zero || Volatile.Read(ref _disposed) != 0) return;
        var darkVal = dark ? 1 : 0;
        DwmSetWindowAttribute(_hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkVal, sizeof(int));

        var captionRef = ColorRef(surface);
        DwmSetWindowAttributeUInt(_hwnd, DWMWA_CAPTION_COLOR, ref captionRef, sizeof(uint));

        // Blend border over surface to supply a clean opaque RGB border to DWM on Windows 11.
        var a = border.A / 255.0;
        var inv = 1.0 - a;
        var br = (byte)Math.Clamp((int)Math.Round(border.R * a + surface.R * inv), 0, 255);
        var bg = (byte)Math.Clamp((int)Math.Round(border.G * a + surface.G * inv), 0, 255);
        var bb = (byte)Math.Clamp((int)Math.Round(border.B * a + surface.B * inv), 0, 255);
        var borderRef = ColorRef(Color.FromArgb(255, br, bg, bb));
        DwmSetWindowAttributeUInt(_hwnd, DWMWA_BORDER_COLOR, ref borderRef, sizeof(uint));
    }

    private uint ResolveMonitorDpi(IntPtr hMonitor)
    {
        try
        {
            if (hMonitor != IntPtr.Zero &&
                GetDpiForMonitor(hMonitor, MDT_EFFECTIVE_DPI, out var dpiX, out _) == 0 &&
                dpiX >= 96)
            {
                return dpiX;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Diag("TrayMenuWindow.ResolveMonitorDpi", $"GetDpiForMonitor fallback: {ex.Message}");
        }
        try
        {
            if (_hwnd != IntPtr.Zero)
            {
                var wDpi = GetDpiForWindow(_hwnd);
                if (wDpi >= 96) return wDpi;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Diag("TrayMenuWindow.ResolveMonitorDpi", $"GetDpiForWindow fallback: {ex.Message}");
        }
        return 96;
    }

    private static uint ColorRef(Color color) =>
        (uint)((color.B << 16) | (color.G << 8) | color.R);

    private static string T(string zh, string en)
    {
        var translated = LocalizationService.Get(en);
        if (!string.Equals(translated, en, StringComparison.Ordinal)) return translated;
        return LocalizationService.IsChinese ? zh : en;
    }

    // Win32 & DWM P/Invoke
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x00000080L;
    private const long WS_EX_APPWINDOW = 0x00040000L;
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int MDT_EFFECTIVE_DPI = 0;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWCP_ROUND = 2;
    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_SHOWWINDOW = 0x0040;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll", EntryPoint = "DwmSetWindowAttribute")]
    private static extern int DwmSetWindowAttributeUInt(IntPtr hwnd, int attr, ref uint attrValue, int attrSize);
}
