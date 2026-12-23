using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Core;

/// <summary>
/// Unified fixed-size circular icon refresh button with GPU-composited center rotation
/// while refreshing, zero layout shift, and app-themed tooltip feedback.
/// </summary>
public sealed partial class RefreshButton : UserControl
{
    private bool _isRefreshing;

    public event RoutedEventHandler? Click;

    public bool IsRefreshing
    {
        get => _isRefreshing;
        set
        {
            if (_isRefreshing == value) return;
            _isRefreshing = value;
            ApplyRefreshingState();
        }
    }

    public RefreshButton()
    {
        InitializeComponent();
        RefreshLocalization();
        ActualThemeChanged += (_, _) =>
        {
            RefreshLocalization();
            UpdateIconBrush();
        };
        Loaded += (_, _) =>
        {
            if (_isRefreshing)
            {
                SettleStoryboard.Stop();
                SpinStoryboard.Begin();
            }
        };
        Unloaded += (_, _) =>
        {
            SpinStoryboard.Stop();
            SettleStoryboard.Stop();
            IconRotate.Angle = 0;
        };
    }

    public void RefreshLocalization()
    {
        var label = _isRefreshing
            ? LocalizationService.Get("Refreshing…")
            : LocalizationService.Get("Refresh");
        ThemedDialogs.SetToolTip(RootGrid, label);
        AutomationProperties.SetName(ActionButton, label);
    }

    private void ActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isRefreshing) return;
        Click?.Invoke(this, e);
    }

    private void ApplyRefreshingState()
    {
        ActionButton.IsEnabled = !_isRefreshing;
        UpdateIconBrush();
        RefreshLocalization();

        if (_isRefreshing)
        {
            SettleStoryboard.Stop();
            if (IsLoaded)
            {
                SpinStoryboard.Begin();
            }
        }
        else
        {
            var currentAngle = IconRotate.Angle % 360.0;
            SpinStoryboard.Stop();
            if (IsLoaded && currentAngle > 1.0 && currentAngle < 359.0)
            {
                IconRotate.Angle = currentAngle;
                SettleAnimation.From = currentAngle;
                SettleAnimation.To = 360.0;
                SettleStoryboard.Begin();
            }
            else
            {
                SettleStoryboard.Stop();
                IconRotate.Angle = 0;
            }
        }
    }

    private void SettleStoryboard_Completed(object? sender, object e)
    {
        if (!_isRefreshing)
        {
            SettleStoryboard.Stop();
            IconRotate.Angle = 0;
        }
    }

    private void UpdateIconBrush()
    {
        var key = _isRefreshing ? "AccentBrush" : "MutedBrush";
        if (Application.Current.Resources.TryGetValue(key, out var res) && res is Brush brush)
        {
            RefreshIcon.Foreground = brush;
        }
    }
}
