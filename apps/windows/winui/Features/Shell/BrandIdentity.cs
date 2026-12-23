using Microsoft.UI.Xaml;

namespace AuroraWinUI.Features.Shell;

/// <summary>
/// Single compiled source of the product identity. Window title, taskbar/task-switcher name,
/// accessibility name and the sidebar brand all read this value; no page or XAML carries a
/// second display copy of the name. Changing the product name requires editing this assembly
/// and rebuilding, not patching a XAML/resource file.
/// </summary>
internal static class BrandIdentity
{
    public const string Name = "Aurora Music";

    public static void Apply(Window window)
    {
        window.Title = Name;
    }
}
