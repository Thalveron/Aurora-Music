using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AuroraWinUI.Features.Shell;

internal static class FeatureTypography
{
    // Lock FontFamily, FontSize, FontWeight, CharacterSpacing, and BorderThickness across all states
    // so tab selection changes ONLY background pill + foreground color with zero text shift or jitter.
    internal static void Apply(Button button, bool active, double size = 14)
    {
        var resources = Application.Current.Resources;
        button.FontFamily = (FontFamily)resources["NavigationFontFamily"];
        button.FontSize = size;
        button.FontWeight = FontWeights.Normal;
        button.CharacterSpacing = 10;
        button.BorderThickness = new Thickness(0);
        button.Foreground = (Brush)resources[active ? "ActiveHeadingBrush" : "HeadingBrush"];
        if (button.Content is StackPanel panel)
        {
            foreach (var child in panel.Children)
            {
                if (child is not TextBlock label) continue;
                label.FontFamily = button.FontFamily;
                label.FontSize = size;
                label.FontWeight = FontWeights.Normal;
                label.CharacterSpacing = button.CharacterSpacing;
                label.Foreground = button.Foreground;
            }
        }
    }
}
