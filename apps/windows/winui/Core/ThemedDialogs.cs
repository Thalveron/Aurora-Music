using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Aurora.WinUI;
using AuroraWinUI.Features.Shell;

namespace AuroraWinUI.Core;

/// <summary>
/// Theme-aware rounded dialogs for playlist creation, renaming, and destructive confirmation
/// across Light, Light Blue, and Dark themes (with or without wallpaper).
/// </summary>
public static class ThemedDialogs
{
    private static readonly SemaphoreSlim DialogGate = new(1, 1);

    public static ElementTheme CurrentAppTheme => App.Main?.AppElementTheme ?? ElementTheme.Dark;

    /// <summary>
    /// Serializes ContentDialog.ShowAsync() across the window so rapid clicks or overlapping
    /// prompts never throw COMException ("Only a single ContentDialog can be open at any time").
    /// </summary>
    public static async Task<ContentDialogResult?> ShowSafeAsync(
        ContentDialog dialog,
        XamlRoot? xamlRoot = null,
        bool destructive = false,
        string context = "ThemedDialogs.ShowSafeAsync",
        bool applyTheme = true)
    {
        var resolvedRoot = xamlRoot ?? dialog.XamlRoot ?? App.Main?.MainXamlRoot;
        if (resolvedRoot is null) return null;
        if (!await DialogGate.WaitAsync(0))
        {
            AppLogger.Diag(context, "Skipped overlapping ContentDialog request while another dialog is open");
            return null;
        }
        try
        {
            if (applyTheme)
            {
                ApplyTheme(dialog, resolvedRoot, destructive);
            }
            else if (dialog.XamlRoot is null)
            {
                dialog.XamlRoot = resolvedRoot;
            }
            return await dialog.ShowAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Warn(context, $"ContentDialog failed: {ex.Message}");
            return null;
        }
        finally
        {
            DialogGate.Release();
        }
    }

    public static async Task RunSafeAsync(Func<Task> action, string context)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            AppLogger.Diag(context, "Async UI action cancelled");
        }
        catch (Exception ex)
        {
            AppLogger.Error(context, $"Unhandled async UI error: {ex.Message}", ex);
        }
    }

    public static bool IsAppDark => CurrentAppTheme == ElementTheme.Dark;

    public static SolidColorBrush PrimaryTextBrush(bool dark) => dark
        ? new SolidColorBrush(Color.FromArgb(255, 242, 245, 250))
        : new SolidColorBrush(Color.FromArgb(255, 22, 38, 56));

    public static SolidColorBrush SecondaryTextBrush(bool dark) => dark
        ? new SolidColorBrush(Color.FromArgb(204, 198, 208, 224))
        : new SolidColorBrush(Color.FromArgb(215, 76, 94, 118));

    /// <summary>
    /// Applies Aurora's unified dark/light theme, rounded frame, and button styles to any ContentDialog.
    /// Always follows the app's own Dark/Light theme (never falls back to Windows OS theme or a dark stage subtree).
    /// </summary>
    public static ContentDialog ApplyTheme(ContentDialog dialog, XamlRoot? xamlRoot = null, bool destructive = false)
    {
        var dark = IsAppDark;
        dialog.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        dialog.CornerRadius = new CornerRadius(14);
        dialog.BorderThickness = new Thickness(1);
        dialog.Background = dark
            ? new SolidColorBrush(Color.FromArgb(248, 28, 32, 40))
            : new SolidColorBrush(Color.FromArgb(252, 248, 250, 254));
        dialog.BorderBrush = dark
            ? new SolidColorBrush(Color.FromArgb(46, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(38, 16, 37, 72));
        dialog.Foreground = PrimaryTextBrush(dark);
        var resolvedRoot = xamlRoot ?? App.Main?.MainXamlRoot;
        if (resolvedRoot is not null) dialog.XamlRoot = resolvedRoot;

        var (primaryBg, primaryHoverBg, primaryPressedBg, primaryFg) = ResolvePrimaryButtonBrushes(dark, destructive);

        dialog.Resources["AccentButtonBackground"] = primaryBg;
        dialog.Resources["AccentButtonBackgroundPointerOver"] = primaryHoverBg;
        dialog.Resources["AccentButtonBackgroundPressed"] = primaryPressedBg;
        dialog.Resources["AccentButtonForeground"] = primaryFg;
        dialog.Resources["AccentButtonForegroundPointerOver"] = primaryFg;
        dialog.Resources["AccentButtonForegroundPressed"] = primaryFg;
        dialog.Resources["AccentButtonBorderBrush"] = primaryBg;
        dialog.Resources["AccentButtonBorderBrushPointerOver"] = primaryHoverBg;
        dialog.Resources["AccentButtonBorderBrushPressed"] = primaryPressedBg;

        var primaryStyle = new Style(typeof(Button));
        primaryStyle.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, ElementTheme.Dark));
        primaryStyle.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(8)));
        primaryStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(16, 6, 16, 6)));
        primaryStyle.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.SemiBold));
        primaryStyle.Setters.Add(new Setter(Control.BackgroundProperty, primaryBg));
        primaryStyle.Setters.Add(new Setter(Control.ForegroundProperty, primaryFg));
        primaryStyle.Setters.Add(new Setter(Control.BorderBrushProperty, primaryBg));
        primaryStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        dialog.PrimaryButtonStyle = primaryStyle;

        var closeBg = dark
            ? new SolidColorBrush(Color.FromArgb(255, 45, 51, 63))
            : new SolidColorBrush(Color.FromArgb(255, 234, 239, 247));
        var closeHoverBg = dark
            ? new SolidColorBrush(Color.FromArgb(255, 58, 66, 82))
            : new SolidColorBrush(Color.FromArgb(255, 222, 230, 242));
        var closePressedBg = dark
            ? new SolidColorBrush(Color.FromArgb(255, 38, 43, 54))
            : new SolidColorBrush(Color.FromArgb(255, 210, 220, 236));
        var closeFg = PrimaryTextBrush(dark);
        var closeBorder = dark
            ? new SolidColorBrush(Color.FromArgb(56, 255, 255, 255))
            : new SolidColorBrush(Color.FromArgb(40, 16, 37, 72));

        dialog.Resources["ButtonBackground"] = closeBg;
        dialog.Resources["ButtonBackgroundPointerOver"] = closeHoverBg;
        dialog.Resources["ButtonBackgroundPressed"] = closePressedBg;
        dialog.Resources["ButtonForeground"] = closeFg;
        dialog.Resources["ButtonForegroundPointerOver"] = closeFg;
        dialog.Resources["ButtonForegroundPressed"] = closeFg;
        dialog.Resources["ButtonBorderBrush"] = closeBorder;
        dialog.Resources["ButtonBorderBrushPointerOver"] = closeBorder;
        dialog.Resources["ButtonBorderBrushPressed"] = closeBorder;

        var closeStyle = new Style(typeof(Button));
        closeStyle.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, dark ? ElementTheme.Dark : ElementTheme.Light));
        closeStyle.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(8)));
        closeStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(16, 6, 16, 6)));
        closeStyle.Setters.Add(new Setter(Control.BackgroundProperty, closeBg));
        closeStyle.Setters.Add(new Setter(Control.ForegroundProperty, closeFg));
        closeStyle.Setters.Add(new Setter(Control.BorderBrushProperty, closeBorder));
        closeStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        if (string.IsNullOrEmpty(dialog.PrimaryButtonText)
            && string.IsNullOrEmpty(dialog.SecondaryButtonText)
            && !string.IsNullOrEmpty(dialog.CloseButtonText))
        {
            closeStyle.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right));
            closeStyle.Setters.Add(new Setter(FrameworkElement.WidthProperty, double.NaN));
            closeStyle.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 96.0));
        }
        dialog.CloseButtonStyle = closeStyle;
        dialog.SecondaryButtonStyle = closeStyle;

        // WinUI ContentDialog's PrimaryAsDefaultButton visual state can reapply AccentButtonStyle
        // or inherit dialog-level ButtonBackground/ButtonForeground resources; enforce high-contrast
        // brushes directly on the realized PrimaryButton element once opened.
        TypedEventHandler<ContentDialog, ContentDialogOpenedEventArgs>? openedHandler = null;
        openedHandler = (sender, _) =>
        {
            sender.Opened -= openedHandler;
            var primaryBtn = FindVisualChildByName<Button>(sender, "PrimaryButton");
            if (primaryBtn is null) return;
            primaryBtn.Resources["ButtonBackground"] = primaryBg;
            primaryBtn.Resources["ButtonBackgroundPointerOver"] = primaryHoverBg;
            primaryBtn.Resources["ButtonBackgroundPressed"] = primaryPressedBg;
            primaryBtn.Resources["ButtonForeground"] = primaryFg;
            primaryBtn.Resources["ButtonForegroundPointerOver"] = primaryFg;
            primaryBtn.Resources["ButtonForegroundPressed"] = primaryFg;
            primaryBtn.Resources["ButtonBorderBrush"] = primaryBg;
            primaryBtn.Resources["ButtonBorderBrushPointerOver"] = primaryHoverBg;
            primaryBtn.Resources["ButtonBorderBrushPressed"] = primaryPressedBg;
            primaryBtn.Resources["AccentButtonBackground"] = primaryBg;
            primaryBtn.Resources["AccentButtonBackgroundPointerOver"] = primaryHoverBg;
            primaryBtn.Resources["AccentButtonBackgroundPressed"] = primaryPressedBg;
            primaryBtn.Resources["AccentButtonForeground"] = primaryFg;
            primaryBtn.Resources["AccentButtonForegroundPointerOver"] = primaryFg;
            primaryBtn.Resources["AccentButtonForegroundPressed"] = primaryFg;
            primaryBtn.Resources["AccentButtonBorderBrush"] = primaryBg;
            primaryBtn.Background = primaryBg;
            primaryBtn.Foreground = primaryFg;
            primaryBtn.BorderBrush = primaryBg;
            primaryBtn.FontWeight = FontWeights.SemiBold;
        };
        dialog.Opened += openedHandler;
        return dialog;
    }

    private static (SolidColorBrush Bg, SolidColorBrush Hover, SolidColorBrush Pressed, SolidColorBrush Fg)
        ResolvePrimaryButtonBrushes(bool dark, bool destructive)
    {
        var fg = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255));
        if (destructive)
        {
            return (
                new SolidColorBrush(Color.FromArgb(255, 206, 54, 58)),
                new SolidColorBrush(Color.FromArgb(255, 224, 68, 72)),
                new SolidColorBrush(Color.FromArgb(255, 178, 42, 46)),
                fg);
        }

        Color baseColor = dark
            ? Color.FromArgb(255, 43, 123, 240)
            : Color.FromArgb(255, 29, 108, 224);

        if (Application.Current.Resources.TryGetValue("AccentBrush", out var accentObj) &&
            accentObj is SolidColorBrush accentBrush &&
            accentBrush.Color.A >= 200)
        {
            var c = accentBrush.Color;
            // Ensure WCAG contrast >= 4.5:1 against white text (relative luminance <= 0.18).
            if (RelativeLuminance(c) <= 0.22)
            {
                baseColor = Color.FromArgb(255, c.R, c.G, c.B);
            }
            else
            {
                // Darken bright/pastel accent so white button label stays crisp in both Light & Dark themes.
                baseColor = ScaleRgb(c, 0.62);
                if (RelativeLuminance(baseColor) > 0.22)
                {
                    baseColor = dark
                        ? Color.FromArgb(255, 43, 123, 240)
                        : Color.FromArgb(255, 29, 108, 224);
                }
            }
        }

        var hoverColor = dark ? LightenRgb(baseColor, 0.12) : ScaleRgb(baseColor, 0.90);
        var pressedColor = ScaleRgb(baseColor, 0.78);
        return (
            new SolidColorBrush(baseColor),
            new SolidColorBrush(hoverColor),
            new SolidColorBrush(pressedColor),
            fg);
    }

    private static double RelativeLuminance(Color c)
    {
        static double Channel(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
    }

    private static Color ScaleRgb(Color c, double factor) => Color.FromArgb(
        255,
        (byte)Math.Clamp((int)Math.Round(c.R * factor), 0, 255),
        (byte)Math.Clamp((int)Math.Round(c.G * factor), 0, 255),
        (byte)Math.Clamp((int)Math.Round(c.B * factor), 0, 255));

    private static Color LightenRgb(Color c, double amount) => Color.FromArgb(
        255,
        (byte)Math.Clamp((int)Math.Round(c.R + (255 - c.R) * amount), 0, 255),
        (byte)Math.Clamp((int)Math.Round(c.G + (255 - c.G) * amount), 0, 255),
        (byte)Math.Clamp((int)Math.Round(c.B + (255 - c.B) * amount), 0, 255));

    private static T? FindVisualChildByName<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T fe && string.Equals(fe.Name, name, StringComparison.Ordinal))
            {
                return fe;
            }
            var nested = FindVisualChildByName<T>(child, name);
            if (nested is not null) return nested;
        }
        return null;
    }

    public static SolidColorBrush SurfaceBrush(bool dark) => dark
        ? new SolidColorBrush(Color.FromArgb(248, 28, 32, 40))
        : new SolidColorBrush(Color.FromArgb(252, 248, 250, 254));

    public static SolidColorBrush SurfaceBorderBrush(bool dark) => dark
        ? new SolidColorBrush(Color.FromArgb(46, 255, 255, 255))
        : new SolidColorBrush(Color.FromArgb(38, 16, 37, 72));

    private static Style BuildMenuFlyoutPresenterStyle(bool dark)
    {
        var style = new Style(typeof(MenuFlyoutPresenter));
        style.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, dark ? ElementTheme.Dark : ElementTheme.Light));
        style.Setters.Add(new Setter(Control.BackgroundProperty, SurfaceBrush(dark)));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, SurfaceBorderBrush(dark)));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.ForegroundProperty, PrimaryTextBrush(dark)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(10)));
        return style;
    }

    private static Style BuildFlyoutPresenterStyle(bool dark)
    {
        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, dark ? ElementTheme.Dark : ElementTheme.Light));
        style.Setters.Add(new Setter(Control.BackgroundProperty, SurfaceBrush(dark)));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, SurfaceBorderBrush(dark)));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.ForegroundProperty, PrimaryTextBrush(dark)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(10)));
        return style;
    }

    public static MenuFlyout ApplyFlyoutTheme(MenuFlyout flyout)
    {
        void ApplyItems(IList<MenuFlyoutItemBase> items, ElementTheme theme, Brush fg)
        {
            foreach (var item in items)
            {
                item.RequestedTheme = theme;
                item.Foreground = fg;
                if (item is MenuFlyoutSubItem sub)
                {
                    ApplyItems(sub.Items, theme, fg);
                }
            }
        }
        void Refresh()
        {
            var dark = IsAppDark;
            flyout.MenuFlyoutPresenterStyle = BuildMenuFlyoutPresenterStyle(dark);
            var theme = dark ? ElementTheme.Dark : ElementTheme.Light;
            var fg = PrimaryTextBrush(dark);
            ApplyItems(flyout.Items, theme, fg);
        }
        Refresh();
        flyout.Opening += (_, _) => Refresh();
        return flyout;
    }

    public static Flyout ApplyFlyoutTheme(Flyout flyout)
    {
        void Refresh()
        {
            var dark = IsAppDark;
            flyout.FlyoutPresenterStyle = BuildFlyoutPresenterStyle(dark);
            if (flyout.Content is FrameworkElement fe)
            {
                fe.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
            }
        }
        Refresh();
        flyout.Opening += (_, _) => Refresh();
        return flyout;
    }

    public static void SetToolTip(DependencyObject target, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            ToolTipService.SetToolTip(target, null);
            return;
        }
        var tip = new ToolTip { Content = text };
        void Apply()
        {
            var dark = IsAppDark;
            tip.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
            tip.Background = SurfaceBrush(dark);
            tip.BorderBrush = SurfaceBorderBrush(dark);
            tip.Foreground = PrimaryTextBrush(dark);
        }
        Apply();
        tip.Opened += (_, _) => Apply();
        ToolTipService.SetToolTip(target, tip);
    }

    public static ComboBox ThemeCombo(ComboBox box)
    {
        box.RequestedTheme = CurrentAppTheme;
        box.DropDownOpened += (_, _) =>
        {
            box.RequestedTheme = CurrentAppTheme;
            box.DispatcherQueue.TryEnqueue(() => SyncOpenPopups(box.XamlRoot));
        };
        box.DropDownClosed += (_, _) => box.ClearValue(FrameworkElement.RequestedThemeProperty);
        box.Loaded += (_, _) => box.ClearValue(FrameworkElement.RequestedThemeProperty);
        return box;
    }

    public static void SyncOpenPopups(XamlRoot? xamlRoot)
    {
        if (xamlRoot is null) return;
        var theme = CurrentAppTheme;
        var dark = theme == ElementTheme.Dark;
        try
        {
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot))
            {
                popup.RequestedTheme = theme;
                if (popup.Child is FrameworkElement child)
                {
                    child.RequestedTheme = theme;
                    if (child is Border border && VisualTreeHelper.GetParent(popup) is ComboBox)
                    {
                        border.Background = SurfaceBrush(dark);
                        border.BorderBrush = SurfaceBorderBrush(dark);
                    }
                    if (child is MenuFlyoutPresenter mfp)
                    {
                        mfp.Background = SurfaceBrush(dark);
                        mfp.BorderBrush = SurfaceBorderBrush(dark);
                        mfp.Foreground = PrimaryTextBrush(dark);
                    }
                    else if (child is FlyoutPresenter fp)
                    {
                        fp.Background = SurfaceBrush(dark);
                        fp.BorderBrush = SurfaceBorderBrush(dark);
                        fp.Foreground = PrimaryTextBrush(dark);
                    }
                    else if (child is ToolTip tip)
                    {
                        tip.Background = SurfaceBrush(dark);
                        tip.BorderBrush = SurfaceBorderBrush(dark);
                        tip.Foreground = PrimaryTextBrush(dark);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn("ThemedDialogs.SyncOpenPopups", $"Failed syncing open popups: {ex.Message}");
        }
    }

    private static void ApplyThemeChrome(ContentDialog dialog, FrameworkElement host, bool destructive = false)
    {
        ApplyTheme(dialog, host.XamlRoot, destructive);
    }

    private static TextBlock FieldLabel(string text, bool dark) => new()
    {
        Text = text,
        FontSize = 12,
        FontWeight = FontWeights.SemiBold,
        Foreground = dark
            ? new SolidColorBrush(Color.FromArgb(210, 210, 218, 232))
            : new SolidColorBrush(Color.FromArgb(220, 48, 68, 92)),
        Margin = new Thickness(0, 0, 0, 4),
    };

    public static async Task<(string Name, string AccountKey)?> ShowCreatePlaylistAsync(
        FrameworkElement host,
        IReadOnlyList<AccountInfo> accounts)
    {
        var dark = IsAppDark;
        var targetBox = AuroraWinUI.Core.ThemedDialogs.ThemeCombo(new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(8),
            MinHeight = 36,
        });
        targetBox.Items.Add(new ComboBoxItem { Content = LocalizationService.Get("Local playlist"), Tag = "" });
        foreach (var acct in accounts.Where(a =>
                     a.Enabled && string.Equals(a.Status, "CONNECTED", StringComparison.OrdinalIgnoreCase) &&
                     !string.Equals(a.Protocol, "plex", StringComparison.OrdinalIgnoreCase)))
        {
            var label = string.IsNullOrWhiteSpace(acct.DisplayName) ? acct.Key : acct.DisplayName;
            targetBox.Items.Add(new ComboBoxItem
            {
                Content = LocalizationService.Get("Server · ") + label,
                Tag = acct.Key,
            });
        }
        targetBox.SelectedIndex = 0;

        var nameBox = new TextBox
        {
            PlaceholderText = LocalizationService.Get("e.g. Late night drive"),
            CornerRadius = new CornerRadius(8),
            MinHeight = 36,
            Padding = new Thickness(10, 7, 10, 7),
        };
        var errorText = new TextBlock
        {
            Text = LocalizationService.Get("Enter playlist name"),
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 220, 76, 76)),
            Visibility = Visibility.Collapsed,
        };

        var panel = new StackPanel { Width = 360, Spacing = 12 };
        var targetGroup = new StackPanel();
        targetGroup.Children.Add(FieldLabel(LocalizationService.Get("Save to"), dark));
        targetGroup.Children.Add(targetBox);
        panel.Children.Add(targetGroup);

        var nameGroup = new StackPanel { Spacing = 4 };
        nameGroup.Children.Add(FieldLabel(LocalizationService.Get("Playlist name"), dark));
        nameGroup.Children.Add(nameBox);
        nameGroup.Children.Add(errorText);
        panel.Children.Add(nameGroup);

        var dialog = new ContentDialog
        {
            Title = LocalizationService.Get("New playlist"),
            Content = panel,
            PrimaryButtonText = LocalizationService.Get("Create"),
            CloseButtonText = LocalizationService.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = false,
        };
        ApplyThemeChrome(dialog, host, destructive: false);

        var submittedByEnter = false;
        nameBox.TextChanged += (_, _) =>
        {
            var valid = !string.IsNullOrWhiteSpace(nameBox.Text);
            dialog.IsPrimaryButtonEnabled = valid;
            if (valid) errorText.Visibility = Visibility.Collapsed;
        };
        nameBox.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            if (string.IsNullOrWhiteSpace(nameBox.Text))
            {
                errorText.Visibility = Visibility.Visible;
                return;
            }
            submittedByEnter = true;
            dialog.Hide();
        };
        dialog.Opened += (_, _) => nameBox.Focus(FocusState.Programmatic);

        var result = await ShowSafeAsync(dialog, host.XamlRoot, applyTheme: false, context: "ThemedDialogs.CreatePlaylist");
        if (result != ContentDialogResult.Primary && !submittedByEnter) return null;
        var name = nameBox.Text.Trim();
        if (name.Length == 0) return null;
        var account = (targetBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        return (name, account);
    }

    public static async Task<string?> ShowRenamePlaylistAsync(
        FrameworkElement host,
        string title,
        string currentName)
    {
        var dark = IsAppDark;
        var nameBox = new TextBox
        {
            Text = currentName,
            CornerRadius = new CornerRadius(8),
            MinHeight = 36,
            Padding = new Thickness(10, 7, 10, 7),
        };
        var errorText = new TextBlock
        {
            Text = LocalizationService.Get("Enter playlist name"),
            FontSize = 11.5,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 220, 76, 76)),
            Visibility = Visibility.Collapsed,
        };

        var panel = new StackPanel { Width = 360, Spacing = 6 };
        panel.Children.Add(FieldLabel(LocalizationService.Get("New playlist name"), dark));
        panel.Children.Add(nameBox);
        panel.Children.Add(errorText);

        var dialog = new ContentDialog
        {
            Title = title,
            Content = panel,
            PrimaryButtonText = LocalizationService.Get("Save"),
            CloseButtonText = LocalizationService.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(currentName),
        };
        ApplyThemeChrome(dialog, host, destructive: false);

        var submittedByEnter = false;
        nameBox.TextChanged += (_, _) =>
        {
            var valid = !string.IsNullOrWhiteSpace(nameBox.Text);
            dialog.IsPrimaryButtonEnabled = valid;
            if (valid) errorText.Visibility = Visibility.Collapsed;
        };
        nameBox.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            if (string.IsNullOrWhiteSpace(nameBox.Text))
            {
                errorText.Visibility = Visibility.Visible;
                return;
            }
            submittedByEnter = true;
            dialog.Hide();
        };
        dialog.Opened += (_, _) =>
        {
            nameBox.Focus(FocusState.Programmatic);
            nameBox.SelectAll();
        };

        var result = await ShowSafeAsync(dialog, host.XamlRoot, applyTheme: false, context: "ThemedDialogs.RenamePlaylist");
        if (result != ContentDialogResult.Primary && !submittedByEnter) return null;
        var next = nameBox.Text.Trim();
        return next.Length > 0 ? next : null;
    }

    public static async Task<bool> ShowConfirmDeleteAsync(
        FrameworkElement host,
        string title,
        string message,
        string warningNote = "",
        string confirmText = "")
    {
        var dark = IsAppDark;
        var panel = new StackPanel { Width = 360, Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 13.5,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 20,
        });
        if (!string.IsNullOrWhiteSpace(warningNote))
        {
            panel.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8, 10, 8),
                Background = dark
                    ? new SolidColorBrush(Color.FromArgb(46, 224, 82, 82))
                    : new SolidColorBrush(Color.FromArgb(26, 206, 54, 58)),
                BorderBrush = dark
                    ? new SolidColorBrush(Color.FromArgb(90, 240, 102, 102))
                    : new SolidColorBrush(Color.FromArgb(72, 206, 54, 58)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = warningNote,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = dark
                        ? new SolidColorBrush(Color.FromArgb(255, 255, 184, 184))
                        : new SolidColorBrush(Color.FromArgb(255, 168, 32, 36)),
                },
            });
        }

        var dialog = new ContentDialog
        {
            Title = title,
            Content = panel,
            PrimaryButtonText = string.IsNullOrEmpty(confirmText)
                ? (LocalizationService.Get("Delete"))
                : confirmText,
            CloseButtonText = LocalizationService.Get("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        ApplyThemeChrome(dialog, host, destructive: true);
        return await ShowSafeAsync(dialog, host.XamlRoot, destructive: true, applyTheme: false, context: "ThemedDialogs.ConfirmDelete") == ContentDialogResult.Primary;
    }
}
