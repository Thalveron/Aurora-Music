using System;
using System.Collections.Generic;
using System.Numerics;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Library;

/// <summary>
/// Shared song row supporting both compact mode (Queue/Search/Album) and aligned 8-column
/// TableMode (CollectionView song and playlist tables).
/// </summary>
public sealed partial class SongRow : UserControl
{
    private bool _tableMode;
    private bool _selectionMode;
    private bool _isSelected;
    private bool _updatingCheck;
    private bool _isFavorite;
    private bool _isCurrent;
    private bool _isPlaying;
    private bool _spectrumAnimating;
    private bool _showFormat;
    private bool _isHovered;
    private bool _reorderEnabled;
    private bool _isDragging;
    private string _format = "";

    public bool ReorderEnabled
    {
        get => _reorderEnabled;
        set
        {
            _reorderEnabled = value;
            CanDrag = value;
            AllowDrop = value;
            TableDragGrip.Visibility = value && !_selectionMode ? Visibility.Visible : Visibility.Collapsed;
            UpdateDragGripVisual();
        }
    }

    public void SetDropIndicator(bool showTop, bool showBottom)
    {
        TableDropIndicatorTop.Visibility = showTop ? Visibility.Visible : Visibility.Collapsed;
        TableDropIndicatorBottom.Visibility = showBottom ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetUnavailableState(string? unavailableReason)
    {
        if (string.IsNullOrEmpty(unavailableReason))
        {
            TableGrid.Opacity = 1.0;
            TableFormatBadge.Opacity = 1.0;
            TableUnavailableBadge.Visibility = Visibility.Collapsed;
            return;
        }
        TableGrid.Opacity = 0.52;
        TableFormatBadge.Opacity = 0.60;
        TableUnavailableBadge.Visibility = Visibility.Visible;
        TableUnavailableText.Text = string.Equals(unavailableReason, "missing_file", StringComparison.Ordinal)
            ? LocalizationService.Get("Track missing file")
            : LocalizationService.Get("Track server offline");
    }

    public void SetDragging(bool dragging)
    {
        _isDragging = dragging;
        if (!dragging) SetDropIndicator(false, false);
        UpdateDragGripVisual();
    }

    private void UpdateDragGripVisual()
    {
        if (!_reorderEnabled) return;
        TableDragGrip.Opacity = _isDragging ? 1.0 : (_isHovered ? 0.78 : 0.26);
        var fill = (Brush)Application.Current.Resources[_isDragging ? "AccentBrush" : "MutedBrush"];
        foreach (var child in TableDragGrip.Children)
        {
            if (child is Microsoft.UI.Xaml.Shapes.Ellipse dot) dot.Fill = fill;
        }
    }

    public bool ShowBottomDivider
    {
        get => RowDivider.Visibility == Visibility.Visible;
        set => RowDivider.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public bool TableMode
    {
        get => _tableMode;
        set
        {
            _tableMode = value;
            CompactRoot.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            TableRowRoot.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            var fixedHeight = value ? 48.0 : 44.0;
            Height = fixedHeight;
            MinHeight = fixedHeight;
            MaxHeight = fixedHeight;
        }
    }

    public bool SelectionMode
    {
        get => _selectionMode;
        set
        {
            _selectionMode = value;
            TableIndexText.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
            TableSelectCheck.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            TableDragGrip.Visibility = _reorderEnabled && !value ? Visibility.Visible : Visibility.Collapsed;
            UpdateTableRowBackground();
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            _isSelected = value;
            _updatingCheck = true;
            TableSelectCheck.IsChecked = value;
            _updatingCheck = false;
            UpdateTableRowBackground();
        }
    }

    public string Index
    {
        get => IndexText.Text;
        set
        {
            IndexText.Text = value;
            TableIndexText.Text = value;
        }
    }

    public string Title
    {
        get => TitleText.Text;
        set
        {
            TitleText.Text = value;
            TableTitleText.Text = value;
            ToolTipService.SetToolTip(TableTitleText, value);
        }
    }

    public string Artist
    {
        get => ArtistText.Text;
        set
        {
            ArtistText.Text = value;
            TableArtistText.Text = value;
            ToolTipService.SetToolTip(TableArtistText, string.IsNullOrWhiteSpace(value) ? null : value);
        }
    }

    public string Album
    {
        get => TableAlbumText.Text;
        set
        {
            TableAlbumText.Text = value;
            ToolTipService.SetToolTip(TableAlbumText, string.IsNullOrWhiteSpace(value) ? null : value);
        }
    }

    public bool ShowCover
    {
        get => CoverHost.Visibility == Visibility.Visible;
        set => CoverHost.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public ImageSource? CoverSource
    {
        get => CoverImage.Source;
        set
        {
            CoverImage.Source = value;
            CoverPlaceholder.Visibility = value is null ? Visibility.Visible : Visibility.Collapsed;
            TableCoverImage.Source = value;
            TableCoverPlaceholder.Visibility = value is null ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    public bool ShowArtist
    {
        get => ArtistText.Visibility == Visibility.Visible;
        set => ArtistText.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public bool ShowFormat
    {
        get => _showFormat;
        set
        {
            _showFormat = value;
            UpdateFormatVisibility();
        }
    }

    private bool _plainFormatText;

    public bool PlainFormatText
    {
        get => _plainFormatText;
        set
        {
            if (_plainFormatText == value) return;
            _plainFormatText = value;
            if (value)
            {
                TableFormatBadge.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                TableFormatBadge.Padding = new Thickness(2, 0, 2, 0);
                TableFormatText.FontSize = 11.5;
                TableFormatText.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
                TableFormatText.Opacity = 0.72;
            }
            else
            {
                TableFormatBadge.Background = (Brush)Application.Current.Resources["HoverBrush"];
                TableFormatBadge.Padding = new Thickness(6, 2, 6, 2);
                TableFormatText.FontSize = 10.5;
                TableFormatText.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                TableFormatText.Opacity = 1.0;
            }
        }
    }

    public string Format
    {
        get => _format;
        set
        {
            _format = _plainFormatText ? (value ?? "").Trim() : (value ?? "").Trim().ToUpperInvariant();
            FormatText.Text = _format;
            TableFormatText.Text = _format;
            UpdateFormatVisibility();
        }
    }

    public void ApplyQualityBadge(TrackDto track)
    {
        var badge = TrackFormatters.FormatQualityBadge(track, compact: true);
        _format = badge.Text;
        FormatText.Text = badge.Text;
        TableFormatText.Text = badge.Text;
        var isDark = ThemedDialogs.IsAppDark;
        TrackFormatters.ApplyQualityBadgeStyle(FormatBadge, FormatText, badge.Style, isDark);
        TrackFormatters.ApplyQualityBadgeStyle(TableFormatBadge, TableFormatText, badge.Style, isDark);
        ThemedDialogs.SetToolTip(FormatBadge, badge.Tooltip);
        ThemedDialogs.SetToolTip(TableFormatBadge, badge.Tooltip);
        UpdateFormatVisibility();
    }

    /// <summary>
    /// Renders a localized, source-coded badge (Local / Server / Plugin / Radio) in the format/source column,
    /// used by cross-source views such as Recent Plays.
    /// </summary>
    public void ApplySourceBadge(TrackDto track)
    {
        var label = TrackFormatters.FormatSourceBadge(track);
        _format = label;
        FormatText.Text = label;
        TableFormatText.Text = label;

        var isDark = ThemedDialogs.IsAppDark;
        Brush fg;
        Brush bg;
        Brush border;
        if (track.IsRadio)
        {
            fg = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(255, 245, 190, 96)
                : Windows.UI.Color.FromArgb(255, 168, 98, 12));
            bg = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(32, 245, 190, 96)
                : Windows.UI.Color.FromArgb(24, 217, 132, 18));
            border = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(95, 245, 190, 96)
                : Windows.UI.Color.FromArgb(85, 192, 114, 14));
        }
        else if (track.IsPlugin)
        {
            fg = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(255, 196, 152, 255)
                : Windows.UI.Color.FromArgb(255, 114, 64, 186));
            bg = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(32, 178, 130, 255)
                : Windows.UI.Color.FromArgb(22, 124, 72, 200));
            border = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(95, 178, 130, 255)
                : Windows.UI.Color.FromArgb(82, 124, 72, 200));
        }
        else if (track.IsServer)
        {
            fg = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(255, 106, 196, 255)
                : Windows.UI.Color.FromArgb(255, 22, 108, 176));
            bg = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(30, 74, 176, 248)
                : Windows.UI.Color.FromArgb(22, 28, 122, 196));
            border = new SolidColorBrush(isDark
                ? Windows.UI.Color.FromArgb(92, 74, 176, 248)
                : Windows.UI.Color.FromArgb(82, 28, 122, 196));
        }
        else
        {
            fg = (Brush)Application.Current.Resources["MutedBrush"];
            bg = (Brush)Application.Current.Resources["HoverBrush"];
            border = new SolidColorBrush(Colors.Transparent);
        }

        ApplyBadgeBrushes(FormatBadge, FormatText, fg, bg, border);
        ApplyBadgeBrushes(TableFormatBadge, TableFormatText, fg, bg, border);

        var quality = TrackFormatters.FormatQualityBadge(track, compact: true);
        var tip = !string.IsNullOrWhiteSpace(quality.Tooltip) ? quality.Tooltip : label;
        ThemedDialogs.SetToolTip(FormatBadge, tip);
        ThemedDialogs.SetToolTip(TableFormatBadge, tip);
        UpdateFormatVisibility();
    }

    private static void ApplyBadgeBrushes(Border badge, TextBlock text, Brush fg, Brush bg, Brush border)
    {
        text.Foreground = fg;
        badge.Background = bg;
        badge.BorderBrush = border;
        badge.BorderThickness = new Thickness(1);
    }

    private void UpdateFormatVisibility()
    {
        var visible = _format.Length > 0;
        FormatBadge.Visibility = _showFormat && visible ? Visibility.Visible : Visibility.Collapsed;
        TableFormatBadge.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public bool ShowPlayCount
    {
        get => PlayCountText.Visibility == Visibility.Visible;
        set => PlayCountText.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public string PlayCountLabel
    {
        get => PlayCountText.Text;
        set
        {
            PlayCountText.Text = value;
            TablePlayCountText.Text = value;
        }
    }

    public bool ShowFavorite
    {
        get => FavoriteButton.Visibility == Visibility.Visible;
        set => FavoriteButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            _isFavorite = value;
            var glyph = value ? "\uEB52" : "\uEB51";
            var brush = value
                ? (Brush)Application.Current.Resources["AccentBrush"]
                : (Brush)Application.Current.Resources["MutedBrush"];
            FavoriteIcon.Glyph = glyph;
            FavoriteIcon.Foreground = brush;
            TableFavoriteIcon.Glyph = glyph;
            TableFavoriteIcon.Foreground = brush;
        }
    }

    public bool ShowDuration
    {
        get => DurationText.Visibility == Visibility.Visible;
        set => DurationText.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public string Duration
    {
        get => DurationText.Text;
        set
        {
            DurationText.Text = value;
            TableDurationText.Text = value;
        }
    }

    private Brush? _primaryBrushOverride;
    private Brush? _secondaryBrushOverride;
    private Brush? _faintBrushOverride;
    private Brush? _accentBrushOverride;

    private static readonly float[] StaticBarScales = [0.34f, 0.64f, 0.46f, 0.28f];
    private static readonly int[] BarDurationsMs = [540, 420, 620, 480];
    private static readonly (float Low, float Mid, float High)[] BarKeyframes =
    [
        (0.24f, 0.78f, 0.96f),
        (0.32f, 0.98f, 0.42f),
        (0.26f, 0.56f, 0.92f),
        (0.22f, 0.86f, 0.36f),
    ];

    /// <summary>Applies explicit surface-matched foreground brushes (e.g. inside NowPlaying queue drawer).</summary>
    public void ApplySurfacePalette(Brush primary, Brush secondary, Brush faint, Brush accent)
    {
        _primaryBrushOverride = primary;
        _secondaryBrushOverride = secondary;
        _faintBrushOverride = faint;
        _accentBrushOverride = accent;
        ApplyCurrentStateVisuals();
        DurationText.Foreground = faint;
    }

    public bool IsCurrent
    {
        get => _isCurrent;
        set
        {
            if (_isCurrent == value) return;
            _isCurrent = value;
            ApplyCurrentStateVisuals();
        }
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        set
        {
            if (_isPlaying == value) return;
            _isPlaying = value;
            UpdateSpectrumVisual();
        }
    }

    public void SetPlayingState(bool isCurrent, bool isPlaying)
    {
        var currentChanged = _isCurrent != isCurrent;
        var playingChanged = _isPlaying != isPlaying;
        _isCurrent = isCurrent;
        _isPlaying = isPlaying;
        if (currentChanged)
        {
            ApplyCurrentStateVisuals();
        }
        else if (playingChanged)
        {
            UpdateSpectrumVisual();
        }
    }

    private void ApplyCurrentStateVisuals()
    {
        var accent = _accentBrushOverride ?? (Brush)Application.Current.Resources["AccentBrush"];
        var primary = _primaryBrushOverride ?? (Brush)Application.Current.Resources["TextBrush"];
        var secondary = _secondaryBrushOverride ?? (Brush)Application.Current.Resources["MutedBrush"];
        var playingArtist = _accentBrushOverride ?? (Brush)Application.Current.Resources["PlayingArtistBrush"];
        var faint = _faintBrushOverride ?? (Brush)Application.Current.Resources["FaintBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];

        TitleText.Foreground = _isCurrent ? accent : primary;
        TitleText.FontWeight = _isCurrent ? FontWeights.Medium : FontWeights.Normal;
        TableTitleText.Foreground = _isCurrent ? accent : primary;
        TableTitleText.FontWeight = _isCurrent ? FontWeights.SemiBold : FontWeights.Normal;

        ArtistText.Foreground = _isCurrent ? playingArtist : secondary;
        TableArtistText.Foreground = _isCurrent ? playingArtist : muted;

        IndexText.Foreground = _isCurrent ? accent : faint;
        TableIndexText.Foreground = _isCurrent ? accent : muted;

        UpdateTableRowBackground();
        UpdateCompactRowBackground();
        UpdateSpectrumVisual();
    }

    private void UpdateCompactRowBackground()
    {
        RowButton.Background = _isCurrent
            ? (Brush)Application.Current.Resources["PlayingRowBackgroundBrush"]
            : new SolidColorBrush(Colors.Transparent);
    }

    private void UpdateSpectrumVisual()
    {
        var activeOverlay = _tableMode ? TableSpectrumOverlay : CompactSpectrumOverlay;
        var inactiveOverlay = _tableMode ? CompactSpectrumOverlay : TableSpectrumOverlay;
        inactiveOverlay.Visibility = Visibility.Collapsed;

        if (!_isCurrent)
        {
            activeOverlay.Visibility = Visibility.Collapsed;
            StopSpectrumAnimations();
            return;
        }

        activeOverlay.Visibility = Visibility.Visible;
        if (_isPlaying && IsLoaded)
        {
            StartSpectrumAnimations();
        }
        else
        {
            FreezeSpectrumBars();
        }
    }

    private Border[] ActiveSpectrumBars() => _tableMode
        ? [TableBar1, TableBar2, TableBar3, TableBar4]
        : [CompactBar1, CompactBar2, CompactBar3, CompactBar4];

    private void StartSpectrumAnimations()
    {
        if (_spectrumAnimating) return;
        try
        {
            var bars = ActiveSpectrumBars();
            for (var i = 0; i < bars.Length; i++)
            {
                var visual = ElementCompositionPreview.GetElementVisual(bars[i]);
                visual.CenterPoint = new Vector3(1.25f, 14.0f, 0f);
                var compositor = visual.Compositor;
                var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.42f, 0f), new Vector2(0.58f, 1f));
                var anim = compositor.CreateScalarKeyFrameAnimation();
                var (low, mid, high) = BarKeyframes[i];
                anim.InsertKeyFrame(0.00f, low);
                anim.InsertKeyFrame(0.35f, mid, ease);
                anim.InsertKeyFrame(0.68f, high, ease);
                anim.InsertKeyFrame(1.00f, low, ease);
                anim.Duration = TimeSpan.FromMilliseconds(BarDurationsMs[i]);
                anim.IterationBehavior = AnimationIterationBehavior.Forever;
                visual.StartAnimation("Scale.Y", anim);
            }
            _spectrumAnimating = true;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SongRow.StartSpectrumAnimations", $"Spectrum animation failed: {ex.Message}");
        }
    }

    private void FreezeSpectrumBars()
    {
        StopSpectrumAnimations();
        try
        {
            var bars = ActiveSpectrumBars();
            for (var i = 0; i < bars.Length; i++)
            {
                var visual = ElementCompositionPreview.GetElementVisual(bars[i]);
                visual.CenterPoint = new Vector3(1.25f, 14.0f, 0f);
                visual.Scale = new Vector3(1f, StaticBarScales[i], 1f);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SongRow.FreezeSpectrumBars", $"Freeze spectrum bars failed: {ex.Message}");
        }
    }

    private void StopSpectrumAnimations()
    {
        if (!_spectrumAnimating) return;
        _spectrumAnimating = false;
        try
        {
            StopBarSet(TableBar1, TableBar2, TableBar3, TableBar4);
            StopBarSet(CompactBar1, CompactBar2, CompactBar3, CompactBar4);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SongRow.StopSpectrumAnimations", $"Stop spectrum animation failed: {ex.Message}");
        }
    }

    private static void StopBarSet(params Border[] bars)
    {
        for (var i = 0; i < bars.Length; i++)
        {
            var visual = ElementCompositionPreview.GetElementVisual(bars[i]);
            visual.StopAnimation("Scale.Y");
        }
    }

    /// <summary>Plays a brief, soft GPU-composited highlight pulse on the row (used after locating current track).</summary>
    public void TriggerLocatePulse()
    {
        try
        {
            var overlay = _tableMode ? TableLocatePulseOverlay : CompactLocatePulseOverlay;
            var visual = ElementCompositionPreview.GetElementVisual(overlay);
            visual.StopAnimation("Opacity");
            var compositor = visual.Compositor;
            var easeOut = compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));
            var easeInOut = compositor.CreateCubicBezierEasingFunction(new Vector2(0.45f, 0f), new Vector2(0.55f, 1f));
            var anim = compositor.CreateScalarKeyFrameAnimation();
            anim.InsertKeyFrame(0.00f, 0f);
            anim.InsertKeyFrame(0.18f, 1f, easeOut);
            anim.InsertKeyFrame(0.46f, 0.78f, easeInOut);
            anim.InsertKeyFrame(1.00f, 0f, easeInOut);
            anim.Duration = TimeSpan.FromMilliseconds(950);
            visual.StartAnimation("Opacity", anim);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SongRow.TriggerLocatePulse", $"Locate pulse failed: {ex.Message}");
        }
    }

    public void ApplyTableColumns(IReadOnlySet<string> hidden)
    {
        SongTableColumns.ApplyWidths(TableGrid, hidden);
        TableArtistText.Visibility = SongTableColumns.IsVisible(SongTableColumns.Artist, hidden)
            ? Visibility.Visible : Visibility.Collapsed;
        TableAlbumText.Visibility = SongTableColumns.IsVisible(SongTableColumns.Album, hidden)
            ? Visibility.Visible : Visibility.Collapsed;
        TableFormatCell.Visibility = SongTableColumns.IsVisible(SongTableColumns.Format, hidden)
            ? Visibility.Visible : Visibility.Collapsed;
        TablePlayCountText.Visibility = SongTableColumns.IsVisible(SongTableColumns.Plays, hidden)
            ? Visibility.Visible : Visibility.Collapsed;
        TableDurationText.Visibility = SongTableColumns.IsVisible(SongTableColumns.Duration, hidden)
            ? Visibility.Visible : Visibility.Collapsed;
        TableFavoriteCell.Visibility = SongTableColumns.IsVisible(SongTableColumns.Favorite, hidden)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    public event EventHandler? Invoked;
    public event EventHandler? FavoriteToggled;
    public event EventHandler<bool>? SelectionToggled;

    public SongRow() : this(tableMode: false) { }

    public SongRow(bool tableMode)
    {
        InitializeComponent();
        TableMode = tableMode;
        var favTip = LocalizationService.Get("Favorite / Unfavorite");
        ToolTipService.SetToolTip(FavoriteButton, favTip);
        ToolTipService.SetToolTip(TableFavoriteButton, favTip);
        Loaded += SongRow_Loaded;
        Unloaded += SongRow_Unloaded;
    }

    private void SongRow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_isCurrent)
        {
            UpdateSpectrumVisual();
        }
    }

    private void SongRow_Unloaded(object sender, RoutedEventArgs e)
    {
        StopSpectrumAnimations();
        try
        {
            ElementCompositionPreview.GetElementVisual(TableLocatePulseOverlay).StopAnimation("Opacity");
            ElementCompositionPreview.GetElementVisual(CompactLocatePulseOverlay).StopAnimation("Opacity");
        }
        catch (Exception ex)
        {
            AppLogger.Diag("SongRow.Unloaded", $"Stop pulse cleanup failed: {ex.Message}");
        }
    }

    /// <summary>Resets transient visuals and cover reference when a ListView container is recycled.</summary>
    public void ResetForRecycle()
    {
        _isHovered = false;
        _isSelected = false;
        _isDragging = false;
        _isCurrent = false;
        _isPlaying = false;
        StopSpectrumAnimations();
        TableSpectrumOverlay.Visibility = Visibility.Collapsed;
        CompactSpectrumOverlay.Visibility = Visibility.Collapsed;
        try
        {
            var tablePulse = ElementCompositionPreview.GetElementVisual(TableLocatePulseOverlay);
            tablePulse.StopAnimation("Opacity");
            tablePulse.Opacity = 0f;
            var compactPulse = ElementCompositionPreview.GetElementVisual(CompactLocatePulseOverlay);
            compactPulse.StopAnimation("Opacity");
            compactPulse.Opacity = 0f;
        }
        catch (Exception ex)
        {
            AppLogger.Diag("SongRow.ResetForRecycle", $"Reset pulse failed: {ex.Message}");
        }
        SetDropIndicator(false, false);
        SetUnavailableState(null);
        _updatingCheck = true;
        TableSelectCheck.IsChecked = false;
        _updatingCheck = false;
        CoverSource = null;
        Tag = null;
        _format = "";
        FormatText.Text = "";
        TableFormatText.Text = "";
        ToolTipService.SetToolTip(FormatBadge, null);
        ToolTipService.SetToolTip(TableFormatBadge, null);
        UpdateFormatVisibility();
        ApplyCurrentStateVisuals();
        UpdateDragGripVisual();
    }

    public void AnimateFavoritePop()
    {
        try
        {
            var icon = _tableMode ? TableFavoriteIcon : FavoriteIcon;
            var visual = ElementCompositionPreview.GetElementVisual(icon);
            var w = (float)(icon.ActualWidth > 1.0 ? icon.ActualWidth : 14.0);
            var h = (float)(icon.ActualHeight > 1.0 ? icon.ActualHeight : 14.0);
            visual.CenterPoint = new Vector3(w * 0.5f, h * 0.5f, 0f);
            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.22f, 1f), new Vector2(0.36f, 1f));
            var anim = compositor.CreateVector3KeyFrameAnimation();
            anim.InsertKeyFrame(0.00f, new Vector3(1.0f, 1.0f, 1f));
            anim.InsertKeyFrame(0.45f, new Vector3(1.25f, 1.25f, 1f), ease);
            anim.InsertKeyFrame(1.00f, new Vector3(1.0f, 1.0f, 1f), ease);
            anim.Duration = TimeSpan.FromMilliseconds(180);
            visual.StartAnimation("Scale", anim);
        }
        catch (Exception ex)
        {
            AppLogger.Warn("SongRow.AnimateFavoritePop", $"Pop animation failed: {ex.Message}");
        }
    }

    private void RowButton_Click(object sender, RoutedEventArgs e) => Invoked?.Invoke(this, EventArgs.Empty);

    private void FavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        AnimateFavoritePop();
        FavoriteToggled?.Invoke(this, EventArgs.Empty);
    }

    private void TableFavoriteButton_Tapped(object sender, TappedRoutedEventArgs e) =>
        e.Handled = true;

    private void TableSelectCheck_Tapped(object sender, TappedRoutedEventArgs e) =>
        e.Handled = true;

    private void TableSelectCheck_Click(object sender, RoutedEventArgs e)
    {
        if (_updatingCheck) return;
        _isSelected = TableSelectCheck.IsChecked == true;
        UpdateTableRowBackground();
        SelectionToggled?.Invoke(this, _isSelected);
    }

    private void UpdateTableRowBackground()
    {
        if (_selectionMode && _isSelected)
        {
            TableRowRoot.Background = (Brush)Application.Current.Resources["SelectedBrush"];
        }
        else if (_isHovered)
        {
            TableRowRoot.Background = (Brush)Application.Current.Resources["HoverBrush"];
        }
        else if (_isCurrent)
        {
            TableRowRoot.Background = (Brush)Application.Current.Resources["PlayingRowBackgroundBrush"];
        }
        else
        {
            TableRowRoot.Background = new SolidColorBrush(Colors.Transparent);
        }
    }

    private void TableRowRoot_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _isHovered = true;
        UpdateTableRowBackground();
        UpdateDragGripVisual();
    }

    private void TableRowRoot_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isHovered = false;
        UpdateTableRowBackground();
        UpdateDragGripVisual();
    }

    private void TableRowRoot_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.GetCurrentPoint(TableRowRoot).Properties.IsLeftButtonPressed)
        {
            TableRowRoot.Background = (Brush)Application.Current.Resources["SelectedBrush"];
        }
    }

    private void TableRowRoot_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        UpdateTableRowBackground();
    }

    private void TableRowRoot_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (_selectionMode)
        {
            IsSelected = !_isSelected;
            SelectionToggled?.Invoke(this, _isSelected);
            return;
        }
        Invoked?.Invoke(this, EventArgs.Empty);
    }
}
