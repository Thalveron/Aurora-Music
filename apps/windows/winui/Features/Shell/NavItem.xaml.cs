using System;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using AuroraWinUI.Core;

namespace AuroraWinUI.Features.Shell;

/// <summary>
/// One navigation row. Geometry and state colors come from the global navigation tokens;
/// the per-entry color or vector shape is supplied by NavigationRegistry.
/// </summary>
public sealed partial class NavItem : UserControl
{
    private bool _enabled = true;
    private bool _circleIcon;
    private bool _isVectorIcon;
    private bool _isTextOnlyMode;
    private Color _iconColor = Color.FromArgb(0xFF, 0x8A, 0x8F, 0x98);

    public string NavKey { get; set; } = "";
    public event EventHandler? Invoked;

    public string Glyph
    {
        get => IconGlyph.Glyph;
        set => IconGlyph.Glyph = value;
    }

    public string Label
    {
        get => LabelText.Text;
        set
        {
            LabelText.Text = value;
            ToolTipService.SetToolTip(RootButton, value);
        }
    }

    public NavItem()
    {
        InitializeComponent();
        IconGlyph.Foreground = new SolidColorBrush(_iconColor);
    }

    public void SetBadgeVisible(bool visible) =>
        BadgeDot.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    public void SetActivityVisible(bool active, string? countText = null)
    {
        ActivityRing.IsActive = active;
        ActivityRing.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        SetSuffix(active ? countText : null);
    }

    public void SetTextOnlyMode()
    {
        _isTextOnlyMode = true;
        _isVectorIcon = false;
        _circleIcon = false;
        IconCircle.Visibility = Visibility.Collapsed;
        CustomIconHost.Visibility = Visibility.Collapsed;
        IconGlyph.Visibility = Visibility.Collapsed;
        IconSlot.Visibility = Visibility.Collapsed;
        IconColumn.Width = new GridLength(0);
        SuffixPanel.Visibility = Visibility.Collapsed;
        SuffixColumn.Width = new GridLength(0);
        ContentGrid.ColumnSpacing = 0;

        var navItemMargin = (Thickness)Application.Current.Resources["NavItemMargin"];
        var categoryMargin = (Thickness)Application.Current.Resources["NavCategoryMargin"];
        var leftPadding = Math.Max(0, categoryMargin.Left - navItemMargin.Left);
        RootButton.Margin = new Thickness(navItemMargin.Left, 0, 2, 0);
        RootButton.Padding = new Thickness(leftPadding, 0, 6, 0);
    }

    public void SetToolTipText(string text) => ThemedDialogs.SetToolTip(RootButton, text);

    public void SetVectorIcon(string vectorKey)
    {
        var size = (double)Application.Current.Resources["NavIconSize"];
        var brush = new SolidColorBrush(_iconColor);
        var element = NavIconCatalog.CreateVectorIconElement(vectorKey, size, brush);
        if (element is null)
        {
            _isVectorIcon = false;
            return;
        }
        _isVectorIcon = true;
        _circleIcon = false;
        IconCircle.Visibility = Visibility.Collapsed;
        IconGlyph.Visibility = Visibility.Collapsed;
        CustomIconHost.Content = element;
        CustomIconHost.Visibility = Visibility.Visible;
    }

    public void SetIconColor(Color color)
    {
        _iconColor = color;
        if (_isTextOnlyMode) return;
        var brush = new SolidColorBrush(_iconColor);
        if (_enabled)
        {
            if (_isVectorIcon)
            {
                NavIconCatalog.RecolorVectorHost(CustomIconHost.Content as FrameworkElement, brush);
            }
            else
            {
                IconGlyph.Foreground = _circleIcon ? new SolidColorBrush(Colors.White) : brush;
            }
        }
        if (IconCircle.Visibility == Visibility.Visible) IconCircle.Background = brush;
    }

    public void SetIconColor(string hex)
    {
        if (hex.Length != 7 || hex[0] != '#') return;
        SetIconColor(Color.FromArgb(
            0xFF,
            Convert.ToByte(hex.Substring(1, 2), 16),
            Convert.ToByte(hex.Substring(3, 2), 16),
            Convert.ToByte(hex.Substring(5, 2), 16)));
    }

    public void SetCircleIcon(bool circle)
    {
        if (_isVectorIcon) return;
        _circleIcon = circle;
        IconCircle.Visibility = circle ? Visibility.Visible : Visibility.Collapsed;
        IconCircle.Background = new SolidColorBrush(_iconColor);
        IconGlyph.Foreground = circle ? new SolidColorBrush(Colors.White) : new SolidColorBrush(_iconColor);
        IconGlyph.FontSize = circle ? 10 : (double)Application.Current.Resources["NavIconSize"];
    }

    public void SetSuffix(string? text)
    {
        SuffixText.Text = text ?? "";
        SuffixText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    public void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        RootButton.IsEnabled = enabled;
        Opacity = enabled ? 1.0 : 0.55;
        var brush = enabled
            ? new SolidColorBrush(_iconColor)
            : (Brush)Application.Current.Resources["NavDisabledBrush"];
        if (_isVectorIcon)
        {
            NavIconCatalog.RecolorVectorHost(CustomIconHost.Content as FrameworkElement, brush);
        }
        else if (_circleIcon)
        {
            IconCircle.Background = brush;
            IconGlyph.Foreground = new SolidColorBrush(Colors.White);
        }
        else
        {
            IconGlyph.Foreground = brush;
        }
    }

    public void SetSelected(bool selected)
    {
        var resources = Application.Current.Resources;
        if (!_enabled)
        {
            RootButton.Background = new SolidColorBrush(Colors.Transparent);
            return;
        }
        RootButton.Background = selected
            ? (Brush)resources["NavSelectedBrush"]
            : new SolidColorBrush(Colors.Transparent);
        LabelText.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
        LabelText.Foreground = selected
            ? (Brush)resources["ActiveHeadingBrush"]
            : (Brush)resources["NavTextBrush"];
        if (_isTextOnlyMode) return;
        var brush = new SolidColorBrush(_iconColor);
        if (_isVectorIcon)
        {
            NavIconCatalog.RecolorVectorHost(CustomIconHost.Content as FrameworkElement, brush);
        }
        else
        {
            IconGlyph.Foreground = _circleIcon ? new SolidColorBrush(Colors.White) : brush;
        }
    }

    private void RootButton_Click(object sender, RoutedEventArgs e)
    {
        if (_enabled) Invoked?.Invoke(this, EventArgs.Empty);
    }
}
