using Microsoft.UI.Xaml.Controls;
using AuroraWinUI.Features.Settings;

namespace AuroraWinUI.Features.Shell;

/// <summary>
/// Placeholders for the retired card-based settings controls. The live settings pages are built
/// from SettingsSection/SettingsRow and never attach these hosts; keeping them avoids touching
/// the old rollback-only builder code while the migration ledger is still retained.
/// </summary>
public sealed partial class MainWindow
{
    private TextBlock GeneralSettingsTitle = new();
    private StackPanel GeneralSettingsHost = new();
    private StackPanel GeneralDataSettingsHost = new();
    private StackPanel PlaybackSettingsHost = new();
    private StackPanel LyricBehaviorHost = new();
    private StackPanel LyricSourcesHost = new();
    private StackPanel ServerSettingsHost = new();
    private StackPanel ShortcutSettingsHost = new();
    private StackPanel AppearanceSettingsHost = new();
    private StackPanel EngineSettingsHost = new();
    private StackPanel AboutSettingsHost = new();
    private StackPanel AppearanceRow = new();
    private StackPanel HoverColorRow = new();
    private StackPanel SelectionColorRow = new();
    private StackPanel FamilyRow = new();
    private TextBlock BackgroundPathText = new();
    private TextBlock AboutBrandText = new();
    private TextBlock EngineInfoText = new();
    private StackPanel MigrationStatusList = new();
}
