using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Settings;

/// <summary>
/// One horizontal settings row: icon, title/description, and a right-aligned control.
/// All settings pages reuse this component so future rows inherit the same geometry.
/// </summary>
public sealed partial class SettingsRow : UserControl
{
    internal static void ApplyHover(FrameworkElement host, System.Action<Microsoft.UI.Xaml.Media.Brush> paint)
    {
        var clear = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var hover = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(18, 190, 210, 240));
        paint(clear);
        host.PointerEntered += (_, _) => paint(hover);
        host.PointerExited += (_, _) => paint(clear);
        host.Unloaded += (_, _) => paint(clear);
    }

    private double _stackBelow = 600;
    private const double StackHysteresis = 20;
    private bool? _lastStacked;

    internal void UseCompactLayout()
    {
        _stackBelow = 415;
        LayoutGrid.MinHeight = 46;
        LayoutGrid.Padding = new Thickness(10, 5, 10, 5);
        ShowDivider = false;
        if (ActualWidth > 0) ApplyResponsiveLayout(ActualWidth);
    }

    public SettingsRow()
    {
        InitializeComponent();
        ApplyHover(LayoutGrid, brush => LayoutGrid.Background = brush);
        SizeChanged += (_, args) => ApplyResponsiveLayout(args.NewSize.Width);
    }

    private void ApplyResponsiveLayout(double width)
    {
        if (width <= 0 || double.IsNaN(width) || double.IsInfinity(width)) return;
        bool stack = RowContent is not ToggleSwitch
            && (_lastStacked == true ? width < _stackBelow + StackHysteresis : width < _stackBelow);
        if (_lastStacked == stack) return;
        _lastStacked = stack;
        Grid.SetColumnSpan(Labels, stack ? 2 : 1);
        Grid.SetRow(RowContentHost, stack ? 1 : 0);
        Grid.SetColumn(RowContentHost, stack ? 1 : 2);
        Grid.SetColumnSpan(RowContentHost, stack ? 2 : 1);
        RowContentHost.HorizontalAlignment = stack ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        RowContentHost.Margin = new Thickness(0, stack ? 8 : 0, 0, 0);
    }

    public string Icon
    {
        get => RowIcon.Glyph;
        set => RowIcon.Glyph = string.IsNullOrWhiteSpace(value) ? "\uE713" : value;
    }

    public UIElement? CustomIcon
    {
        get => CustomIconHost.Content as UIElement;
        set
        {
            CustomIconHost.Content = value;
            var hasCustom = value is not null;
            CustomIconHost.Visibility = hasCustom ? Visibility.Visible : Visibility.Collapsed;
            RowIcon.Visibility = hasCustom ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    public string Title
    {
        get => RowTitle.Text;
        set
        {
            RowTitle.Text = value;
            ToolTipService.SetToolTip(RowTitle, value);
        }
    }

    public string Description
    {
        get => RowDescription.Text;
        set
        {
            RowDescription.Text = value;
            RowDescription.Visibility = string.IsNullOrWhiteSpace(value)
                ? Visibility.Collapsed
                : Visibility.Visible;
            if (!string.IsNullOrWhiteSpace(value)) ToolTipService.SetToolTip(RowDescription, value);
        }
    }

    public object? RowContent
    {
        get => RowContentHost.Content;
        set
        {
            RowContentHost.Content = value;
            if (ActualWidth > 0) ApplyResponsiveLayout(ActualWidth);
        }
    }

    public bool ShowDivider
    {
        get => Divider.Visibility == Visibility.Visible;
        set => Divider.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }
}
