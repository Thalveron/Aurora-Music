using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Core;

/// <summary>
/// The one rounded album-art surface used by the hero, the player bar and every future cover
/// grid. It keeps the placeholder and the clipping in a single place so pages cannot diverge.
/// </summary>
public sealed partial class CoverFrame : UserControl
{
    private bool _glassPlaceholder;

    public ImageSource? Source
    {
        get => Picture.Source;
        set
        {
            Picture.Source = value;
            PlaceholderGlyph.Visibility = value is null ? Visibility.Visible : Visibility.Collapsed;
            ApplyPlaceholderChrome();
        }
    }

    /// <summary>
    /// Refined frosted-glass placeholder style (subtle white gradient + 1px soft rim) used on
    /// the Now Playing / Full-Window stage instead of a heavy tinted box.
    /// </summary>
    public bool GlassPlaceholder
    {
        get => _glassPlaceholder;
        set
        {
            _glassPlaceholder = value;
            ApplyPlaceholderChrome();
        }
    }

    public double CoverCornerRadius
    {
        get => Frame.CornerRadius.TopLeft;
        set => Frame.CornerRadius = new CornerRadius(value);
    }

    public double PlaceholderSize
    {
        get => PlaceholderGlyph.FontSize;
        set => PlaceholderGlyph.FontSize = value;
    }

    public string PlaceholderIcon
    {
        get => PlaceholderGlyph.Glyph;
        set => PlaceholderGlyph.Glyph = value;
    }

    public CoverFrame()
    {
        InitializeComponent();
    }

    private void ApplyPlaceholderChrome()
    {
        if (!_glassPlaceholder) return;
        if (Picture.Source is not null)
        {
            Frame.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            Frame.BorderThickness = new Thickness(0);
            return;
        }
        var bg = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
        };
        bg.GradientStops.Add(new GradientStop { Color = Color.FromArgb(40, 255, 255, 255), Offset = 0 });
        bg.GradientStops.Add(new GradientStop { Color = Color.FromArgb(18, 224, 238, 255), Offset = 0.55 });
        bg.GradientStops.Add(new GradientStop { Color = Color.FromArgb(12, 180, 210, 245), Offset = 1 });
        Frame.Background = bg;
        Frame.BorderBrush = new SolidColorBrush(Color.FromArgb(48, 255, 255, 255));
        Frame.BorderThickness = new Thickness(1);
        PlaceholderGlyph.Foreground = new SolidColorBrush(Color.FromArgb(138, 236, 244, 255));
    }
}
