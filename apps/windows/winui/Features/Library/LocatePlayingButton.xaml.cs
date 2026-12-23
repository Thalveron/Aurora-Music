using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Features.Library;

/// <summary>
/// Floating circular concentric-target button shown at the bottom-right of song lists
/// to center-scroll directly to the currently playing track.
/// </summary>
public sealed partial class LocatePlayingButton : UserControl
{
    private bool _hovered;

    public event RoutedEventHandler? Click;

    public LocatePlayingButton()
    {
        InitializeComponent();
        RefreshLocalization();
        ActualThemeChanged += (_, _) => RefreshLocalization();
    }

    public void RefreshLocalization()
    {
        var label = LocalizationService.Get("Locate currently playing");
        ThemedDialogs.SetToolTip(ActionButton, label);
        AutomationProperties.SetName(ActionButton, label);
    }

    private void ActionButton_Click(object sender, RoutedEventArgs e) =>
        Click?.Invoke(this, e);

    private void ActionButton_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _hovered = true;
        UpdateIconBrush();
    }

    private void ActionButton_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _hovered = false;
        UpdateIconBrush();
    }

    private void UpdateIconBrush()
    {
        ActionButton.Opacity = _hovered ? 1.0 : 0.46;
        var brush = (Brush)Application.Current.Resources[_hovered ? "AccentBrush" : "MutedBrush"];
        OuterRing.Stroke = brush;
        CenterDot.Fill = brush;
        TickTop.Stroke = brush;
        TickBottom.Stroke = brush;
        TickLeft.Stroke = brush;
        TickRight.Stroke = brush;
    }
}
