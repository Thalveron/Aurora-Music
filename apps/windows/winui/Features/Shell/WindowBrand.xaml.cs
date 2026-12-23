using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AuroraWinUI.Features.Shell;

/// <summary>
/// Window-shell brand mark. This is the only allowed brand placement in the window chrome;
/// see docs/WINUI3-BRAND-SPEC.md and .devtools/verify-brand.ps1 before changing it.
/// </summary>
public sealed partial class WindowBrand : UserControl
{
    public WindowBrand()
    {
        InitializeComponent();
        BrandText.Text = BrandIdentity.Name;
        AutomationProperties.SetName(BrandText, BrandIdentity.Name);
        AutomationProperties.SetName(BrandIcon, BrandIdentity.Name);
    }
}
