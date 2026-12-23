using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AuroraWinUI.Features.Shell;

/// <summary>Shared page title/subtitle row. Pages must use this instead of a local header.</summary>
public sealed partial class PageHeader : UserControl
{
    public string Title
    {
        get => TitleText.Text;
        set => TitleText.Text = value;
    }

    public string Subtitle
    {
        get => SubtitleText.Text;
        set => SubtitleText.Text = value;
    }

    public object? Actions
    {
        get => ActionsHost.Content;
        set => ActionsHost.Content = value;
    }

    public object? SubtitleTrailing
    {
        get => SubtitleTrailingHost.Content;
        set => SubtitleTrailingHost.Content = value;
    }

    public PageHeader()
    {
        InitializeComponent();
    }
}
