using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AuroraWinUI.Features.Settings;

/// <summary>
/// A titled group inside the one-piece settings surface. Group headers, description,
/// optional trailing action, and a host for reusable settings rows.
/// </summary>
public sealed partial class SettingsSection : UserControl
{
    public SettingsSection()
    {
        InitializeComponent();
    }

    public string Header
    {
        get => HeaderText.Text;
        set => HeaderText.Text = value;
    }

    public string Subtitle
    {
        get => SubtitleText.Text;
        set
        {
            SubtitleText.Text = value;
            SubtitleText.Visibility = string.IsNullOrWhiteSpace(value)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
    }

    public object? Action
    {
        get => ActionHost.Content;
        set
        {
            ActionHost.Content = value;
            ActionHost.Visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    public StackPanel Rows => RowsHost;

    public void Clear() => RowsHost.Children.Clear();

    public void Add(UIElement element) => RowsHost.Children.Add(element);
}
