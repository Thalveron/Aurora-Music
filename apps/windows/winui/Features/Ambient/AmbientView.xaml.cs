using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Threading.Tasks;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Storage.Pickers;
using Windows.UI;
using Windows.UI.ViewManagement;
using WinRT.Interop;
using AuroraWinUI.Core;
using AuroraWinUI.Features.NowPlaying;
using AuroraWinUI.Features.Shell;
using AuroraWinUI.Features.Tray;

namespace AuroraWinUI.Features.Ambient;

/// <summary>
/// Cinematic 10-track ambient soundscape mixer.
/// Pairs low-saturation dark atmospheric posters and crisp vector line icons with real local audio
/// recordings (seamless equal-power looping) and built-in procedural synthesis fallbacks.
/// </summary>
public sealed partial class AmbientView : UserControl
{
    private const double CardHeight = 190.0;

    // Crisp 24x24 line-art vector SVG paths (no mismatched font glyphs)
    private const string PathRain =
        "M6.5 14.5H17.5A3.8 3.8 0 0 0 18 7A5.3 5.3 0 0 0 7.4 6.5A3.6 3.6 0 0 0 6.5 14.5Z M8 17.8L7 20.8 M12 17.8L11 20.8 M16 17.8L15 20.8";
    private const string PathThunder =
        "M6.5 14H17.5A3.8 3.8 0 0 0 18 6.5A5.3 5.3 0 0 0 7.4 6A3.6 3.6 0 0 0 6.5 14Z M13 13.5L10.4 17.8H13.4L11.4 21.8";
    private const string PathOcean =
        "M2.5 9.5C4.5 7.5 6.5 7.5 8.5 9.5C10.5 11.5 12.5 11.5 14.5 9.5C16.5 7.5 18.5 7.5 21.5 9.5 M2.5 15.5C4.5 13.5 6.5 13.5 8.5 15.5C10.5 17.5 12.5 17.5 14.5 15.5C16.5 13.5 18.5 13.5 21.5 15.5";
    private const string PathStream =
        "M12 3.5C12 3.5 7.2 9 7.2 12.6A4.8 4.8 0 0 0 16.8 12.6C16.8 9 12 3.5 12 3.5Z M3.5 20C6.2 18.8 9.2 21.2 12 20C14.8 18.8 17.8 21.2 20.5 20";
    private const string PathFireplace =
        "M12 3C13.8 6.2 17 8.4 17 13A5 5 0 0 1 7 13C7 10.2 8.7 8.1 10 6.8C10 8.5 10.9 9.5 12 9.5C12.8 7.6 12.6 5.2 12 3Z M12 18A2.2 2.2 0 0 1 9.8 15.8C9.8 14.5 10.9 13.6 12 12.6C13.1 13.6 14.2 14.5 14.2 15.8A2.2 2.2 0 0 1 12 18Z";
    private const string PathWind =
        "M3 8.5H14.5A2.5 2.5 0 1 0 12 6 M3 12.5H18.5A2.5 2.5 0 1 1 16 15 M3 16.5H11.5A2 2 0 1 1 9.5 18.5";
    private const string PathNight =
        "M18.5 14.5A7 7 0 0 1 9.5 5.5A7.2 7.2 0 1 0 18.5 14.5Z M16.5 4.5V7.5 M15 6H18 M20 9.5V11.5 M19 10.5H21";
    private const string PathCafe =
        "M4 10H16V15A5 5 0 0 1 11 20H9A5 5 0 0 1 4 15V10Z M16 11.5H18A2.5 2.5 0 0 1 18 16.5H16 M7 6.8C7 5.4 8 5.4 8 4 M10.5 6.8C10.5 5.4 11.5 5.4 11.5 4 M14 6.8C14 5.4 15 5.4 15 4";
    private const string PathPink =
        "M3 12H5.5L7.5 7.5L10.5 16.5L13.5 6L16.5 15.5L18.5 12H21";
    private const string PathBrown =
        "M3 11.5C5 8 7 8 9 11.5C11 15 13 15 15 11.5C17 8 19 8 21 11.5 M4 16.5C6.5 14.5 9.5 14.5 12 16.5C14.5 18.5 17.5 18.5 20 16.5";

    private sealed record SoundCardMeta(
        int Index,
        string TitleKey,
        string DescKey,
        string VectorPath,
        string BaseStartHex,
        string BaseMidHex,
        string BaseEndHex,
        string MutedAccentHex);

    private sealed class SoundCardUi
    {
        public required SoundCardMeta Meta { get; init; }
        public required Grid CardRoot { get; init; }
        public required Border PosterLayer { get; init; }
        public required ImageBrush PosterBrush { get; init; }
        public required Border GlowOverlay { get; init; }
        public required Border ActiveRimOverlay { get; init; }
        public required Border SourceBadge { get; init; }
        public required TextBlock SourceBadgeText { get; init; }
        public required TextBlock TitleText { get; init; }
        public required TextBlock DescText { get; init; }
        public required Button MoreButton { get; init; }
        public required ToggleSwitch Toggle { get; init; }
        public required Slider VolumeSlider { get; init; }
        public required TextBlock VolumeText { get; init; }
        public string? LoadedPosterPath { get; set; }
        public bool IsMenuOpen { get; set; }
        public bool IsAnimating { get; set; }
    }

    // 10 muted, low-saturation cinematic dark palettes (fallback art + subtle filmic accent)
    private static readonly SoundCardMeta[] SoundCards =
    {
        new(AmbientSoundEngine.RainIndex, "Ambient rain", "Ambient rain desc", PathRain,
            "#0D131A", "#141D27", "#1A2633", "#8BA8C4"),
        new(AmbientSoundEngine.ThunderIndex, "Ambient thunder", "Ambient thunder desc", PathThunder,
            "#0D1016", "#151923", "#1E2331", "#96A3BA"),
        new(AmbientSoundEngine.OceanIndex, "Ambient ocean", "Ambient ocean desc", PathOcean,
            "#0B1318", "#122029", "#192C36", "#81A6B5"),
        new(AmbientSoundEngine.StreamIndex, "Ambient stream", "Ambient stream desc", PathStream,
            "#0D1513", "#15231F", "#1E2F2A", "#86A89C"),
        new(AmbientSoundEngine.FireplaceIndex, "Ambient fireplace", "Ambient fireplace desc", PathFireplace,
            "#15100E", "#221814", "#2E2019", "#C49E7E"),
        new(AmbientSoundEngine.BreezeIndex, "Ambient breeze", "Ambient breeze desc", PathWind,
            "#0F1515", "#172222", "#202E2E", "#8EA6A4"),
        new(AmbientSoundEngine.NightIndex, "Ambient night", "Ambient night desc", PathNight,
            "#0B0E17", "#121726", "#192032", "#95A2C9"),
        new(AmbientSoundEngine.CafeIndex, "Ambient cafe", "Ambient cafe desc", PathCafe,
            "#151210", "#211B17", "#2C231D", "#BCA68F"),
        new(AmbientSoundEngine.PinkIndex, "Ambient pink noise", "Ambient pink noise desc", PathPink,
            "#141117", "#1F1A23", "#29222D", "#B29DB2"),
        new(AmbientSoundEngine.BrownIndex, "Ambient brown noise", "Ambient brown noise desc", PathBrown,
            "#0D1016", "#151922", "#1E222D", "#949CB5"),
    };

    private readonly AmbientSoundEngine _engine;
    private readonly IntPtr _ownerHwnd;
    private readonly List<SoundCardUi> _cardUis = new();
    private readonly UISettings _uiSettings = new();
    private int _currentColumns = 5;
    private string? _activePresetKey;
    private bool _syncingUi;
    private bool _uiActive = true;
    private bool _animationsEnabled = true;
    private DispatcherTimer? _countdownTimer;
    private DateTimeOffset? _countdownEndUtc;
    private bool _followMainSleepTimer;

    public bool FollowMainSleepTimer => _followMainSleepTimer;

    public AmbientView(AmbientSoundEngine engine, IntPtr ownerHwnd = default)
    {
        _engine = engine;
        _ownerHwnd = ownerHwnd;
        InitializeComponent();
        RefreshAnimationsPreference();
        BuildPresetIcons();
        BuildSoundCards();

        _engine.PlayingChanged += OnEnginePlayingChanged;
        _engine.AudioError += OnEngineAudioError;
        _engine.TrackSourcesChanged += OnEngineTrackSourcesChanged;

        ActualThemeChanged += (_, _) => RefreshTheme();

        Unloaded += (_, _) =>
        {
            StopAllCardAnimations();
            if (!_countdownEndUtc.HasValue) _countdownTimer?.Stop();
        };

        Loaded += (_, _) =>
        {
            RefreshAnimationsPreference();
            ApplyControlChromeTheme();
            _engine.RescanAudioFiles();
            RefreshPosters(forceReload: false);
            SyncAllUiFromEngine();
            if (_countdownEndUtc.HasValue && _countdownTimer is not null && !_countdownTimer.IsEnabled)
            {
                _countdownTimer.Start();
            }
            UpdateTimerUi();
        };

        ApplyControlChromeTheme();
        RefreshPosters(forceReload: false);
        SyncAllUiFromEngine();
        RefreshLocalization();
    }

    public double CaptureScrollOffset() => AmbientScroll.VerticalOffset;

    public void RestoreScrollOffset(double offset)
    {
        if (offset <= 0) return;
        DispatcherQueue.TryEnqueue(() => AmbientScroll.ChangeView(null, offset, null, true));
    }

    public void SetUiActive(bool active)
    {
        if (_uiActive == active) return;
        _uiActive = active;
        if (!active)
        {
            StopAllCardAnimations();
            return;
        }

        RefreshAnimationsPreference();
        _engine.RescanAudioFiles();
        RefreshPosters(forceReload: false);
        UpdateAllCardVisualStates();
    }

    /// <summary>
    /// Called when the main window returns to foreground; rescans user custom overrides if changed externally.
    /// </summary>
    public void OnWindowForegrounded()
    {
        if (!IsLoaded || !_uiActive) return;
        _engine.RescanAudioFiles();
        UpdateAllCardSourceBadges();
    }

    public void OnMainSleepTimerExpired()
    {
        if (_followMainSleepTimer && _engine.IsPlaying)
        {
            _engine.Pause();
            _followMainSleepTimer = false;
            UpdateTimerUi();
        }
    }

    public void RefreshLocalization()
    {
        Header.Title = LocalizationService.Get("Ambient sounds");
        Header.Subtitle = LocalizationService.Get("Ambient sounds subtitle");
        MasterVolumeLabel.Text = LocalizationService.Get("Master volume");
        PresetsLabel.Text = LocalizationService.Get("Quick scenes");
        PresetRainyNightText.Text = LocalizationService.Get("Scene focus rainy night");
        PresetSeasideText.Text = LocalizationService.Get("Scene seaside relax");
        PresetQuietSleepText.Text = LocalizationService.Get("Scene quiet sleep");
        PresetForestStreamText.Text = LocalizationService.Get("Scene forest stream");
        PresetCafeText.Text = LocalizationService.Get("Scene cafe afternoon");
        TimerBtnText.Text = LocalizationService.Get("Countdown timer");

        foreach (var ui in _cardUis)
        {
            ui.TitleText.Text = LocalizationService.Get(ui.Meta.TitleKey);
            ui.DescText.Text = LocalizationService.Get(ui.Meta.DescKey);
            ThemedDialogs.SetToolTip(ui.MoreButton, LocalizationService.Get("Ambient card menu tooltip"));
        }

        UpdateAllCardSourceBadges();
        UpdateMasterButtonUi();
        UpdateTimerUi();
    }

    /// <summary>
    /// Refreshes all toolbar pill surfaces, borders, foregrounds, and active preset accents immediately
    /// when the user switches between Light, Dark, Glass, or custom accent themes without leaving the page.
    /// </summary>
    public void RefreshTheme()
    {
        ApplyControlChromeTheme();
    }

    private void RefreshAnimationsPreference()
    {
        try
        {
            _animationsEnabled = _uiSettings.AnimationsEnabled;
        }
        catch (Exception ex)
        {
            AppLogger.Diag("AmbientView", $"AnimationsEnabled query fallback: {ex.Message}");
            _animationsEnabled = true;
        }
    }

    private void BuildPresetIcons()
    {
        var dark = IsDarkThemeActive();
        PresetRainyIconHost.Content = CreateVectorIcon(PathRain, NavIconCatalog.ParseHex(dark ? "#8BA8C4" : "#3B6488"), 13.5, 1.75);
        PresetSeasideIconHost.Content = CreateVectorIcon(PathOcean, NavIconCatalog.ParseHex(dark ? "#81A6B5" : "#2D6A7B"), 13.5, 1.75);
        PresetSleepIconHost.Content = CreateVectorIcon(PathNight, NavIconCatalog.ParseHex(dark ? "#95A2C9" : "#4A588A"), 13.5, 1.75);
        PresetForestIconHost.Content = CreateVectorIcon(PathStream, NavIconCatalog.ParseHex(dark ? "#86A89C" : "#2F6C58"), 13.5, 1.75);
        PresetCafeIconHost.Content = CreateVectorIcon(PathCafe, NavIconCatalog.ParseHex(dark ? "#BCA68F" : "#7C583B"), 13.5, 1.75);
    }

    private static bool IsDarkThemeActive() => ThemedDialogs.IsAppDark;

    private static Color ResolveAccentColor(bool dark)
    {
        if (Application.Current.Resources.TryGetValue("AccentBrush", out var obj)
            && obj is SolidColorBrush sb)
        {
            return sb.Color;
        }
        return dark ? Color.FromArgb(0xFF, 0x7E, 0xA9, 0xFF) : Color.FromArgb(0xFF, 0x28, 0x78, 0xD0);
    }

    private void SetLocalBrushColor(string key, Color color)
    {
        if (Resources.TryGetValue(key, out var obj) && obj is SolidColorBrush brush)
        {
            brush.Color = color;
        }
    }

    private static UIElement CreateVectorIcon(string pathData, Color strokeColor, double size, double strokeThickness)
    {
        try
        {
            var hex = $"#{strokeColor.A:X2}{strokeColor.R:X2}{strokeColor.G:X2}{strokeColor.B:X2}";
            var xaml =
                "<Viewbox xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
                $"Width=\"{size.ToString(CultureInfo.InvariantCulture)}\" Height=\"{size.ToString(CultureInfo.InvariantCulture)}\" Stretch=\"Uniform\">" +
                "<Canvas Width=\"24\" Height=\"24\">" +
                $"<Path Data=\"{pathData}\" Stroke=\"{hex}\" " +
                $"StrokeThickness=\"{strokeThickness.ToString(CultureInfo.InvariantCulture)}\" " +
                "StrokeStartLineCap=\"Round\" StrokeEndLineCap=\"Round\" StrokeLineJoin=\"Round\" />" +
                "</Canvas></Viewbox>";
            var element = (UIElement)XamlReader.Load(xaml);
            if (element is FrameworkElement fe)
            {
                fe.HorizontalAlignment = HorizontalAlignment.Center;
                fe.VerticalAlignment = VerticalAlignment.Center;
            }
            return element;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AmbientView.CreateVectorIcon", $"Vector icon parse fallback: {ex.Message}");
            return new FontIcon
            {
                Glyph = "\uE8D6",
                FontSize = size,
                Foreground = new SolidColorBrush(strokeColor),
            };
        }
    }

    private void ApplyControlChromeTheme()
    {
        var dark = IsDarkThemeActive();

        AudioErrorBanner.Background = new SolidColorBrush(dark
            ? Color.FromArgb(0x28, 0xD9, 0x77, 0x06)
            : Color.FromArgb(0x1E, 0xB4, 0x53, 0x09));

        if (dark)
        {
            // Dark mode: crisp translucent light-glass pills
            SetLocalBrushColor("AmbientPillBg", Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
            SetLocalBrushColor("AmbientPillBgHover", Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
            SetLocalBrushColor("AmbientPillBgPressed", Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF));
            SetLocalBrushColor("AmbientPillBorder", Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF));
            SetLocalBrushColor("AmbientPillBorderHover", Color.FromArgb(0x32, 0xFF, 0xFF, 0xFF));
            SetLocalBrushColor("AmbientPillFg", Color.FromArgb(0xF2, 0xF1, 0xF5, 0xF9));
        }
        else
        {
            // Light mode: soft slate mist fill (6% / Hover 11% / Pressed 15%) + delicate 10% border + high-contrast ink
            SetLocalBrushColor("AmbientPillBg", Color.FromArgb(0x0F, 0x0F, 0x17, 0x2A));
            SetLocalBrushColor("AmbientPillBgHover", Color.FromArgb(0x1C, 0x0F, 0x17, 0x2A));
            SetLocalBrushColor("AmbientPillBgPressed", Color.FromArgb(0x26, 0x0F, 0x17, 0x2A));
            SetLocalBrushColor("AmbientPillBorder", Color.FromArgb(0x1A, 0x0F, 0x17, 0x2A));
            SetLocalBrushColor("AmbientPillBorderHover", Color.FromArgb(0x30, 0x0F, 0x17, 0x2A));
            SetLocalBrushColor("AmbientPillFg", Color.FromArgb(0xFF, 0x0F, 0x1E, 0x36));
        }

        var fgBrush = (Brush)Resources["AmbientPillFg"];
        TimerIcon.Foreground = fgBrush;
        TimerBtnText.Foreground = fgBrush;

        BuildPresetIcons();
        UpdatePresetButtonsVisualState();
        UpdateMasterButtonUi();
    }

    private void UpdatePresetButtonsVisualState()
    {
        var dark = IsDarkThemeActive();
        var accent = ResolveAccentColor(dark);
        var defaultStyle = (Style)Resources["AmbientPillButtonStyle"];
        var activeStyle = (Style)Resources["AmbientMasterPillButtonStyle"];
        var defaultFg = (Brush)Resources["AmbientPillFg"];

        var activeBg = new SolidColorBrush(Color.FromArgb(dark ? (byte)0x30 : (byte)0x1E, accent.R, accent.G, accent.B));
        var activeBorder = new SolidColorBrush(Color.FromArgb(dark ? (byte)0x8A : (byte)0x75, accent.R, accent.G, accent.B));
        var activeFg = new SolidColorBrush(dark
            ? Color.FromArgb(0xFF, 0xF8, 0xFA, 0xFC)
            : Color.FromArgb(0xFF, 0x0F, 0x1E, 0x36));

        (string Key, Button Btn, TextBlock Text)[] presets =
        {
            ("rainy", PresetRainyNightBtn, PresetRainyNightText),
            ("seaside", PresetSeasideBtn, PresetSeasideText),
            ("sleep", PresetQuietSleepBtn, PresetQuietSleepText),
            ("forest", PresetForestStreamBtn, PresetForestStreamText),
            ("cafe", PresetCafeBtn, PresetCafeText),
        };

        foreach (var (key, btn, text) in presets)
        {
            var isActive = _engine.IsPlaying && string.Equals(_activePresetKey, key, StringComparison.Ordinal);
            if (isActive)
            {
                btn.Style = activeStyle;
                btn.Background = activeBg;
                btn.BorderBrush = activeBorder;
                btn.Foreground = activeFg;
                text.Foreground = activeFg;
            }
            else
            {
                btn.Style = defaultStyle;
                btn.ClearValue(Control.BackgroundProperty);
                btn.ClearValue(Control.BorderBrushProperty);
                btn.ClearValue(Control.ForegroundProperty);
                text.Foreground = defaultFg;
            }
        }
    }

    private void CardsGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var desiredCols = e.NewSize.Width < 860 ? 2 : 5;
        if (desiredCols != _currentColumns)
        {
            _currentColumns = desiredCols;
            ApplyCardGridLayout();
        }
    }

    private void ApplyCardGridLayout()
    {
        CardsGrid.ColumnDefinitions.Clear();
        CardsGrid.RowDefinitions.Clear();

        for (var c = 0; c < _currentColumns; c++)
        {
            CardsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        var rowCount = (int)Math.Ceiling(_cardUis.Count / (double)_currentColumns);
        for (var r = 0; r < rowCount; r++)
        {
            CardsGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(CardHeight) });
        }

        for (var i = 0; i < _cardUis.Count; i++)
        {
            var card = _cardUis[i].CardRoot;
            Grid.SetRow(card, i / _currentColumns);
            Grid.SetColumn(card, i % _currentColumns);
        }
    }

    private void BuildSoundCards()
    {
        CardsGrid.Children.Clear();
        _cardUis.Clear();

        for (var i = 0; i < SoundCards.Length; i++)
        {
            var meta = SoundCards[i];
            var cStart = NavIconCatalog.ParseHex(meta.BaseStartHex);
            var cMid = NavIconCatalog.ParseHex(meta.BaseMidHex);
            var cEnd = NavIconCatalog.ParseHex(meta.BaseEndHex);
            var accent = NavIconCatalog.ParseHex(meta.MutedAccentHex);

            // Layer 0: Low-saturation dark cinematic fallback backdrop
            var fallbackBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
            };
            fallbackBrush.GradientStops.Add(new GradientStop { Offset = 0.0, Color = cStart });
            fallbackBrush.GradientStops.Add(new GradientStop { Offset = 0.55, Color = cMid });
            fallbackBrush.GradientStops.Add(new GradientStop { Offset = 1.0, Color = cEnd });

            var fallbackBackdrop = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = fallbackBrush,
                BorderThickness = new Thickness(0),
            };

            // Layer 0b: Subtle low-saturation atmospheric mist highlight (depth even without photo)
            var fallbackGlowBrush = new RadialGradientBrush
            {
                Center = new Point(0.22, 0.18),
                GradientOrigin = new Point(0.22, 0.18),
                RadiusX = 0.85,
                RadiusY = 0.85,
            };
            fallbackGlowBrush.GradientStops.Add(new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x20, accent.R, accent.G, accent.B) });
            fallbackGlowBrush.GradientStops.Add(new GradientStop { Offset = 0.65, Color = Color.FromArgb(0x08, accent.R, accent.G, accent.B) });
            fallbackGlowBrush.GradientStops.Add(new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x00, accent.R, accent.G, accent.B) });

            var fallbackMist = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = fallbackGlowBrush,
                IsHitTestVisible = false,
            };

            // Layer 1: Real atmospheric poster photography (hardware-clipped cleanly to 14px rounded corners via ImageBrush)
            var posterBrush = new ImageBrush
            {
                Stretch = Stretch.UniformToFill,
                AlignmentX = AlignmentX.Center,
                AlignmentY = AlignmentY.Center,
            };
            var posterLayer = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = posterBrush,
                Opacity = 0.54,
                IsHitTestVisible = false,
            };

            // Layer 2: Cinematic dark grading & soft bottom black scrim (ensures crisp white legibility at night)
            var scrimBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
            };
            scrimBrush.GradientStops.Add(new GradientStop { Offset = 0.00, Color = Color.FromArgb(0x58, 0x07, 0x0A, 0x0F) });
            scrimBrush.GradientStops.Add(new GradientStop { Offset = 0.40, Color = Color.FromArgb(0x6E, 0x08, 0x0B, 0x11) });
            scrimBrush.GradientStops.Add(new GradientStop { Offset = 0.76, Color = Color.FromArgb(0xC8, 0x06, 0x09, 0x0E) });
            scrimBrush.GradientStops.Add(new GradientStop { Offset = 1.00, Color = Color.FromArgb(0xEA, 0x05, 0x07, 0x0B) });

            var darkScrim = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = scrimBrush,
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                IsHitTestVisible = false,
            };

            // Layer 3: GPU-animated soft active highlight veil
            var glowBrush = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.12),
                GradientOrigin = new Point(0.5, 0.12),
                RadiusX = 0.92,
                RadiusY = 0.88,
            };
            glowBrush.GradientStops.Add(new GradientStop { Offset = 0.0, Color = Color.FromArgb(0x34, accent.R, accent.G, accent.B) });
            glowBrush.GradientStops.Add(new GradientStop { Offset = 0.58, Color = Color.FromArgb(0x10, accent.R, accent.G, accent.B) });
            glowBrush.GradientStops.Add(new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x00, accent.R, accent.G, accent.B) });

            var glowOverlay = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = glowBrush,
                IsHitTestVisible = false,
            };
            ElementCompositionPreview.GetElementVisual(glowOverlay).Opacity = 0f;

            // Layer 4: GPU-animated subtle luminous rim (active state only)
            var rimBrush = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(1, 1),
            };
            rimBrush.GradientStops.Add(new GradientStop { Offset = 0.0, Color = Color.FromArgb(0xC8, accent.R, accent.G, accent.B) });
            rimBrush.GradientStops.Add(new GradientStop { Offset = 0.5, Color = Color.FromArgb(0x52, 0xFF, 0xFF, 0xFF) });
            rimBrush.GradientStops.Add(new GradientStop { Offset = 1.0, Color = Color.FromArgb(0x78, accent.R, accent.G, accent.B) });

            var activeRimOverlay = new Border
            {
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(1.25),
                BorderBrush = rimBrush,
                IsHitTestVisible = false,
            };
            ElementCompositionPreview.GetElementVisual(activeRimOverlay).Opacity = 0f;

            // Layer 5: Minimal glass content overlay
            var vectorIcon = CreateVectorIcon(meta.VectorPath, Color.FromArgb(0xEB, 0xF1, 0xF5, 0xF9), 18, 1.65);
            var iconBadge = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.FromArgb(0x4A, 0x07, 0x0A, 0x10)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Child = vectorIcon,
            };

            var sourceBadgeText = new TextBlock
            {
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(0xD8, 0xE2, 0xE8, 0xF0)),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var sourceBadge = new Border
            {
                CornerRadius = new CornerRadius(99),
                Padding = new Thickness(7, 2, 7, 2),
                Background = new SolidColorBrush(Color.FromArgb(0x52, 0x06, 0x09, 0x0E)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
                Child = sourceBadgeText,
            };

            var topLeft = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center,
            };
            topLeft.Children.Add(iconBadge);
            topLeft.Children.Add(sourceBadge);

            var moreBtn = new Button
            {
                Width = 28,
                Height = 28,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(99),
                BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Color.FromArgb(0x00, 0x00, 0x00, 0x00)),
                RequestedTheme = ElementTheme.Dark,
                Opacity = 0.34,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Content = new FontIcon
                {
                    Glyph = "\uE712",
                    FontSize = 12.5,
                    Foreground = new SolidColorBrush(Color.FromArgb(0xE8, 0xF1, 0xF5, 0xF9)),
                },
            };

            var toggle = new ToggleSwitch
            {
                OnContent = "",
                OffContent = "",
                MinWidth = 0,
                RequestedTheme = ElementTheme.Dark,
                Opacity = 0.90,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var topRight = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right,
            };
            topRight.Children.Add(moreBtn);
            topRight.Children.Add(toggle);

            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(topLeft, 0);
            Grid.SetColumn(topRight, 1);
            headerGrid.Children.Add(topLeft);
            headerGrid.Children.Add(topRight);

            var titleText = new TextBlock
            {
                Text = LocalizationService.Get(meta.TitleKey),
                FontSize = 15.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(0xFA, 0xF8, 0xFA, 0xFC)),
                MaxLines = 1,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var descText = new TextBlock
            {
                Text = LocalizationService.Get(meta.DescKey),
                FontSize = 11.5,
                LineHeight = 16,
                Foreground = new SolidColorBrush(Color.FromArgb(0xBC, 0xDC, 0xE3, 0xEC)),
                MaxLines = 2,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var textBlockStack = new StackPanel
            {
                Spacing = 3,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 8),
            };
            textBlockStack.Children.Add(titleText);
            textBlockStack.Children.Add(descText);

            var volIcon = new FontIcon
            {
                Glyph = "\uE994",
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromArgb(0x9A, 0xE2, 0xE8, 0xF0)),
                VerticalAlignment = VerticalAlignment.Center,
            };
            var slider = new Slider
            {
                Minimum = 0,
                Maximum = 100,
                Value = Math.Round(_engine.GetTrackVolume(meta.Index) * 100.0),
                Style = (Style)Application.Current.Resources["SlimPlayerSliderStyle"],
                Foreground = new SolidColorBrush(Color.FromArgb(0xD8, accent.R, accent.G, accent.B)),
                Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            };
            var volText = new TextBlock
            {
                Text = $"{(int)Math.Round(_engine.GetTrackVolume(meta.Index) * 100.0)}%",
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 0xE2, 0xE8, 0xF0)),
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Right,
            };
            Typography.SetNumeralAlignment(volText, FontNumeralAlignment.Tabular);

            var volGrid = new Grid { ColumnSpacing = 6, VerticalAlignment = VerticalAlignment.Bottom };
            volGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            volGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            volGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            Grid.SetColumn(volIcon, 0);
            Grid.SetColumn(slider, 1);
            Grid.SetColumn(volText, 2);
            volGrid.Children.Add(volIcon);
            volGrid.Children.Add(slider);
            volGrid.Children.Add(volText);

            var contentGrid = new Grid
            {
                Padding = new Thickness(14, 13, 14, 12),
            };
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            contentGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(headerGrid, 0);
            Grid.SetRow(textBlockStack, 1);
            Grid.SetRow(volGrid, 2);
            contentGrid.Children.Add(headerGrid);
            contentGrid.Children.Add(textBlockStack);
            contentGrid.Children.Add(volGrid);

            var cardRoot = new Grid
            {
                CornerRadius = new CornerRadius(14),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            cardRoot.Children.Add(fallbackBackdrop);
            cardRoot.Children.Add(fallbackMist);
            cardRoot.Children.Add(posterLayer);
            cardRoot.Children.Add(darkScrim);
            cardRoot.Children.Add(glowOverlay);
            cardRoot.Children.Add(activeRimOverlay);
            cardRoot.Children.Add(contentGrid);

            CardsGrid.Children.Add(cardRoot);

            var ui = new SoundCardUi
            {
                Meta = meta,
                CardRoot = cardRoot,
                PosterLayer = posterLayer,
                PosterBrush = posterBrush,
                GlowOverlay = glowOverlay,
                ActiveRimOverlay = activeRimOverlay,
                SourceBadge = sourceBadge,
                SourceBadgeText = sourceBadgeText,
                TitleText = titleText,
                DescText = descText,
                MoreButton = moreBtn,
                Toggle = toggle,
                VolumeSlider = slider,
                VolumeText = volText,
            };
            _cardUis.Add(ui);

            var capturedIdx = meta.Index;
            cardRoot.PointerEntered += (_, _) =>
            {
                moreBtn.Opacity = 0.96;
            };
            cardRoot.PointerExited += (_, _) =>
            {
                if (!ui.IsMenuOpen)
                {
                    moreBtn.Opacity = 0.34;
                }
            };

            moreBtn.Click += (_, _) => ShowCardOptionsFlyout(ui);

            toggle.Toggled += (_, _) =>
            {
                if (_syncingUi) return;
                _activePresetKey = null;
                _engine.SetTrackEnabled(capturedIdx, toggle.IsOn, autoStart: true);
                UpdateAllCardVisualStates();
                UpdatePresetButtonsVisualState();
                UpdateMasterButtonUi();
            };

            slider.ValueChanged += (_, args) =>
            {
                var pct = (int)Math.Round(args.NewValue);
                volText.Text = $"{pct}%";
                if (_syncingUi) return;
                _engine.SetTrackVolume(capturedIdx, (float)(args.NewValue / 100.0));
            };
        }

        ApplyCardGridLayout();
    }

    private void RefreshPosters(bool forceReload)
    {
        foreach (var ui in _cardUis)
        {
            var path = AmbientFileResolver.FindPosterPath(ui.Meta.Index);
            if (!forceReload && string.Equals(ui.LoadedPosterPath, path, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            ui.LoadedPosterPath = path;
            if (string.IsNullOrWhiteSpace(path))
            {
                ui.PosterBrush.ImageSource = null;
                continue;
            }

            try
            {
                var bmp = new BitmapImage
                {
                    DecodePixelWidth = 560,
                    CreateOptions = forceReload ? BitmapCreateOptions.IgnoreImageCache : BitmapCreateOptions.None,
                    UriSource = new Uri(path),
                };
                ui.PosterBrush.ImageSource = bmp;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("AmbientView.RefreshPosters", $"Failed loading poster for slot {ui.Meta.Index}: {ex.Message}");
                ui.PosterBrush.ImageSource = null;
                ui.LoadedPosterPath = null;
            }
        }
    }

    private void SyncAllUiFromEngine()
    {
        _syncingUi = true;
        try
        {
            var masterPct = (int)Math.Round(_engine.MasterVolume * 100.0);
            MasterVolumeSlider.Value = masterPct;
            MasterVolumeValue.Text = $"{masterPct}%";
            foreach (var ui in _cardUis)
            {
                ui.Toggle.IsOn = _engine.IsTrackEnabled(ui.Meta.Index);
                var pct = (int)Math.Round(_engine.GetTrackVolume(ui.Meta.Index) * 100.0);
                ui.VolumeSlider.Value = pct;
                ui.VolumeText.Text = $"{pct}%";
            }
            UpdateAllCardSourceBadges();
            UpdateAllCardVisualStates();
            UpdateMasterButtonUi();
        }
        finally
        {
            _syncingUi = false;
        }
    }

    private void UpdateAllCardSourceBadges()
    {
        var customLabel = LocalizationService.Get("Ambient source custom");
        foreach (var ui in _cardUis)
        {
            var file = _engine.GetTrackSampleFile(ui.Meta.Index);
            if (file is { IsUserCustom: true })
            {
                ui.SourceBadgeText.Text = customLabel;
                ui.SourceBadge.Visibility = Visibility.Visible;
            }
            else
            {
                ui.SourceBadgeText.Text = "";
                ui.SourceBadge.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void UpdateAllCardVisualStates()
    {
        foreach (var ui in _cardUis)
        {
            UpdateCardVisualState(ui);
        }
    }

    private void UpdateCardVisualState(SoundCardUi ui)
    {
        var enabled = _engine.IsTrackEnabled(ui.Meta.Index);
        var activePlaying = enabled && _engine.IsPlaying;
        var shouldAnimate = activePlaying && IsLoaded && _uiActive && _animationsEnabled;

        // Gently lift poster photo luminance when active; keep moody & low-glare when idle
        ui.PosterLayer.Opacity = activePlaying ? 0.84 : (enabled ? 0.68 : 0.54);

        if (shouldAnimate)
        {
            StartCardBreathingAnimation(ui);
            return;
        }

        StopCardBreathingAnimation(ui);

        try
        {
            var glowVisual = ElementCompositionPreview.GetElementVisual(ui.GlowOverlay);
            var rimVisual = ElementCompositionPreview.GetElementVisual(ui.ActiveRimOverlay);

            if (activePlaying && IsLoaded && _uiActive)
            {
                glowVisual.Opacity = 0.56f;
                rimVisual.Opacity = 0.68f;
            }
            else if (enabled && !_engine.IsPlaying)
            {
                glowVisual.Opacity = 0f;
                rimVisual.Opacity = 0.28f;
            }
            else
            {
                glowVisual.Opacity = 0f;
                rimVisual.Opacity = 0f;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AmbientView.UpdateCardVisualState", $"Visual state update warning: {ex.Message}");
        }
    }

    private void StartCardBreathingAnimation(SoundCardUi ui)
    {
        if (ui.IsAnimating) return;

        try
        {
            var glowVisual = ElementCompositionPreview.GetElementVisual(ui.GlowOverlay);
            var rimVisual = ElementCompositionPreview.GetElementVisual(ui.ActiveRimOverlay);
            var compositor = glowVisual.Compositor;

            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.42f, 0f), new Vector2(0.58f, 1f));
            var duration = TimeSpan.FromMilliseconds(4400 + ui.Meta.Index * 240);

            var glowAnim = compositor.CreateScalarKeyFrameAnimation();
            glowAnim.InsertKeyFrame(0.00f, 0.25f);
            glowAnim.InsertKeyFrame(0.50f, 0.88f, ease);
            glowAnim.InsertKeyFrame(1.00f, 0.25f, ease);
            glowAnim.Duration = duration;
            glowAnim.IterationBehavior = AnimationIterationBehavior.Forever;

            var rimAnim = compositor.CreateScalarKeyFrameAnimation();
            rimAnim.InsertKeyFrame(0.00f, 0.34f);
            rimAnim.InsertKeyFrame(0.50f, 0.86f, ease);
            rimAnim.InsertKeyFrame(1.00f, 0.34f, ease);
            rimAnim.Duration = duration;
            rimAnim.IterationBehavior = AnimationIterationBehavior.Forever;

            glowVisual.StartAnimation("Opacity", glowAnim);
            rimVisual.StartAnimation("Opacity", rimAnim);
            ui.IsAnimating = true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AmbientView.StartCardBreathingAnimation", $"GPU glow animation fallback: {ex.Message}");
            ui.IsAnimating = false;
        }
    }

    private static void StopCardBreathingAnimation(SoundCardUi ui)
    {
        if (!ui.IsAnimating) return;
        ui.IsAnimating = false;
        try
        {
            ElementCompositionPreview.GetElementVisual(ui.GlowOverlay).StopAnimation("Opacity");
            ElementCompositionPreview.GetElementVisual(ui.ActiveRimOverlay).StopAnimation("Opacity");
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AmbientView.StopCardBreathingAnimation", $"Stop GPU animation warning: {ex.Message}");
        }
    }

    private void StopAllCardAnimations()
    {
        foreach (var ui in _cardUis)
        {
            StopCardBreathingAnimation(ui);
        }
    }

    private void UpdateMasterButtonUi()
    {
        var playing = _engine.IsPlaying;

        MasterToggleIcon.Glyph = playing ? "\uE769" : "\uE768";
        MasterToggleText.Text = playing
            ? LocalizationService.Get("Pause all")
            : LocalizationService.Get("Play all");

        if (playing)
        {
            var accent = (Brush)Application.Current.Resources["AccentBrush"];
            var onAccent = (Brush)Application.Current.Resources["OnAccentBrush"];
            MasterToggleBtn.Style = (Style)Resources["AmbientMasterPillButtonStyle"];
            MasterToggleBtn.Background = accent;
            MasterToggleBtn.BorderBrush = accent;
            MasterToggleIcon.Foreground = onAccent;
            MasterToggleText.Foreground = onAccent;
        }
        else
        {
            var fg = (Brush)Resources["AmbientPillFg"];
            MasterToggleBtn.Style = (Style)Resources["AmbientPillButtonStyle"];
            MasterToggleBtn.ClearValue(Control.BackgroundProperty);
            MasterToggleBtn.ClearValue(Control.BorderBrushProperty);
            MasterToggleIcon.Foreground = fg;
            MasterToggleText.Foreground = fg;
        }
    }

    private void OnEnginePlayingChanged(bool playing)
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (playing)
            {
                AudioErrorBanner.Visibility = Visibility.Collapsed;
                AudioErrorText.Text = "";
            }
            else
            {
                _activePresetKey = null;
            }
            UpdatePresetButtonsVisualState();
            UpdateMasterButtonUi();
            UpdateAllCardVisualStates();
            if (!playing && _countdownEndUtc.HasValue)
            {
                CancelCountdown();
            }
        });
    }

    private void OnEngineTrackSourcesChanged()
    {
        DispatcherQueue?.TryEnqueue(UpdateAllCardSourceBadges);
    }

    private void OnEngineAudioError(string message)
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            AudioErrorText.Text = LocalizationService.IsChinese
                ? $"音频输出暂不可用（{message}），已自动暂停白噪音。"
                : $"Audio output unavailable ({message}). Ambient sound has been paused.";
            AudioErrorBanner.Visibility = Visibility.Visible;
            UpdateMasterButtonUi();
            UpdateAllCardVisualStates();
        });
    }

    private void MasterToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_engine.IsPlaying)
        {
            _engine.Pause();
        }
        else
        {
            _engine.Start();
            SyncAllUiFromEngine();
        }
    }

    private void MasterVolumeSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        var pct = (int)Math.Round(e.NewValue);
        if (MasterVolumeValue is not null)
        {
            MasterVolumeValue.Text = $"{pct}%";
        }
        if (_syncingUi) return;
        _engine.MasterVolume = (float)(e.NewValue / 100.0);
    }

    private void ShowCardOptionsFlyout(SoundCardUi ui)
    {
        var slotIndex = ui.Meta.Index;
        var hasCustomFile = AmbientFileResolver.HasUserSlotFile(slotIndex);
        var flyout = new MenuFlyout();
        ThemedDialogs.ApplyFlyoutTheme(flyout);

        var replaceItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Get("Ambient replace audio"),
            Icon = new FontIcon { Glyph = "\uE8E5" },
        };
        replaceItem.Click += (_, _) => _ = PickAndReplaceSlotAudioAsync(slotIndex);
        flyout.Items.Add(replaceItem);

        var restoreItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Get("Ambient restore default"),
            Icon = new FontIcon { Glyph = "\uE777" },
            IsEnabled = hasCustomFile,
        };
        restoreItem.Click += (_, _) => _ = RestoreSlotDefaultAudioAsync(slotIndex);
        flyout.Items.Add(restoreItem);

        ui.IsMenuOpen = true;
        ui.MoreButton.Opacity = 0.96;
        flyout.Closed += (_, _) =>
        {
            ui.IsMenuOpen = false;
            ui.MoreButton.Opacity = 0.34;
        };

        flyout.ShowAt(ui.MoreButton);
    }

    private async Task PickAndReplaceSlotAudioAsync(int slotIndex)
    {
        try
        {
            var picker = new FileOpenPicker
            {
                SuggestedStartLocation = PickerLocationId.MusicLibrary,
                ViewMode = PickerViewMode.List,
            };
            if (_ownerHwnd != IntPtr.Zero)
            {
                InitializeWithWindow.Initialize(picker, _ownerHwnd);
            }
            picker.FileTypeFilter.Add(".ogg");
            picker.FileTypeFilter.Add(".flac");
            picker.FileTypeFilter.Add(".mp3");
            picker.FileTypeFilter.Add(".wav");

            var file = await picker.PickSingleFileAsync();
            if (file is null || string.IsNullOrWhiteSpace(file.Path)) return;

            var selectedPath = file.Path;
            var (ok, errorCode) = await Task.Run(() =>
            {
                var success = _engine.ReplaceSlotAudioFile(slotIndex, selectedPath, out var err);
                return (success, err);
            });

            if (ok)
            {
                AudioErrorBanner.Visibility = Visibility.Collapsed;
                AudioErrorText.Text = "";
                UpdateAllCardSourceBadges();
                UpdateAllCardVisualStates();
            }
            else
            {
                AppLogger.Warn("AmbientView.ReplaceAudio", $"Slot {slotIndex} replacement rejected ({errorCode})");
                AudioErrorText.Text = LocalizationService.Get("Ambient replace audio failed");
                AudioErrorBanner.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AmbientView.ReplaceAudio", $"File picker replacement failed for slot {slotIndex}", ex);
            AudioErrorText.Text = LocalizationService.Get("Ambient replace audio failed");
            AudioErrorBanner.Visibility = Visibility.Visible;
        }
    }

    private async Task RestoreSlotDefaultAudioAsync(int slotIndex)
    {
        try
        {
            var ok = await Task.Run(() => _engine.RestoreSlotDefaultAudio(slotIndex, out _));
            if (ok)
            {
                AudioErrorBanner.Visibility = Visibility.Collapsed;
                AudioErrorText.Text = "";
            }
            UpdateAllCardSourceBadges();
            UpdateAllCardVisualStates();
        }
        catch (Exception ex)
        {
            AppLogger.Warn("AmbientView.RestoreDefault", $"Restore default audio failed for slot {slotIndex}", ex);
        }
    }

    // Track order: 0:Rain, 1:Thunder, 2:Ocean, 3:Stream, 4:Fireplace, 5:Wind, 6:Night, 7:Cafe, 8:Pink, 9:Brown
    private void PresetRainyNight_Click(object sender, RoutedEventArgs e)
    {
        _activePresetKey = "rainy";
        _engine.ApplyPreset(new[] { 0.72f, 0.28f, 0f, 0f, 0.36f, 0f, 0f, 0f, 0.18f, 0f }, autoPlay: true);
        SyncAllUiFromEngine();
        UpdatePresetButtonsVisualState();
    }

    private void PresetSeaside_Click(object sender, RoutedEventArgs e)
    {
        _activePresetKey = "seaside";
        _engine.ApplyPreset(new[] { 0f, 0f, 0.78f, 0f, 0f, 0.40f, 0f, 0f, 0f, 0f }, autoPlay: true);
        SyncAllUiFromEngine();
        UpdatePresetButtonsVisualState();
    }

    private void PresetQuietSleep_Click(object sender, RoutedEventArgs e)
    {
        _activePresetKey = "sleep";
        _engine.ApplyPreset(new[] { 0.28f, 0f, 0f, 0f, 0f, 0.18f, 0.32f, 0f, 0f, 0.62f }, autoPlay: true);
        SyncAllUiFromEngine();
        UpdatePresetButtonsVisualState();
    }

    private void PresetForestStream_Click(object sender, RoutedEventArgs e)
    {
        _activePresetKey = "forest";
        _engine.ApplyPreset(new[] { 0f, 0f, 0f, 0.72f, 0f, 0.38f, 0.24f, 0f, 0f, 0f }, autoPlay: true);
        SyncAllUiFromEngine();
        UpdatePresetButtonsVisualState();
    }

    private void PresetCafe_Click(object sender, RoutedEventArgs e)
    {
        _activePresetKey = "cafe";
        _engine.ApplyPreset(new[] { 0.34f, 0f, 0f, 0f, 0f, 0f, 0f, 0.68f, 0.16f, 0f }, autoPlay: true);
        SyncAllUiFromEngine();
        UpdatePresetButtonsVisualState();
    }

    private void TimerBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement anchor) return;
        var flyout = new MenuFlyout();
        ThemedDialogs.ApplyFlyoutTheme(flyout);

        var isOff = !_countdownEndUtc.HasValue && !_followMainSleepTimer;
        var offItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Get("Off"),
            Icon = isOff ? new FontIcon { Glyph = "\uE73E" } : null,
        };
        offItem.Click += (_, _) => CancelCountdown();
        flyout.Items.Add(offItem);
        flyout.Items.Add(new MenuFlyoutSeparator());

        int[] presets = { 15, 30, 60 };
        foreach (var mins in presets)
        {
            var captured = mins;
            var item = new MenuFlyoutItem
            {
                Text = string.Format(LocalizationService.Get("{0} minutes"), captured),
            };
            item.Click += (_, _) => StartCountdown(captured);
            flyout.Items.Add(item);
        }

        flyout.Items.Add(new MenuFlyoutSeparator());
        var followItem = new MenuFlyoutItem
        {
            Text = LocalizationService.Get("Follow sleep timer"),
            Icon = _followMainSleepTimer ? new FontIcon { Glyph = "\uE73E" } : null,
        };
        followItem.Click += (_, _) =>
        {
            _countdownTimer?.Stop();
            _countdownEndUtc = null;
            _followMainSleepTimer = true;
            UpdateTimerUi();
        };
        flyout.Items.Add(followItem);

        flyout.ShowAt(anchor);
    }

    private void StartCountdown(int minutes)
    {
        _followMainSleepTimer = false;
        _countdownEndUtc = DateTimeOffset.UtcNow.AddMinutes(minutes);
        if (_countdownTimer is null)
        {
            _countdownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _countdownTimer.Tick += CountdownTimer_Tick;
        }
        if (!_countdownTimer.IsEnabled) _countdownTimer.Start();
        UpdateTimerUi();
    }

    private void CancelCountdown()
    {
        _countdownTimer?.Stop();
        _countdownEndUtc = null;
        _followMainSleepTimer = false;
        UpdateTimerUi();
    }

    private void CountdownTimer_Tick(object? sender, object e)
    {
        if (!_countdownEndUtc.HasValue)
        {
            _countdownTimer?.Stop();
            UpdateTimerUi();
            return;
        }
        if (DateTimeOffset.UtcNow >= _countdownEndUtc.Value)
        {
            CancelCountdown();
            if (_engine.IsPlaying) _engine.Pause();
            return;
        }
        UpdateTimerUi();
    }

    public void CleanupForExit()
    {
        StopAllCardAnimations();
        _engine.PlayingChanged -= OnEnginePlayingChanged;
        _engine.AudioError -= OnEngineAudioError;
        _engine.TrackSourcesChanged -= OnEngineTrackSourcesChanged;
        _countdownTimer?.Stop();
        _countdownEndUtc = null;
        _followMainSleepTimer = false;
    }

    private void UpdateTimerUi()
    {
        if (!IsLoaded) return;
        if (_followMainSleepTimer)
        {
            TimerStatusText.Text = LocalizationService.Get("Follow sleep timer");
            TimerStatusText.Visibility = Visibility.Visible;
        }
        else if (_countdownEndUtc.HasValue)
        {
            var rem = _countdownEndUtc.Value - DateTimeOffset.UtcNow;
            if (rem < TimeSpan.Zero) rem = TimeSpan.Zero;
            TimerStatusText.Text = $"{(int)rem.TotalMinutes:D2}:{rem.Seconds:D2}";
            TimerStatusText.Visibility = Visibility.Visible;
        }
        else
        {
            TimerStatusText.Text = "";
            TimerStatusText.Visibility = Visibility.Collapsed;
        }
    }
}
