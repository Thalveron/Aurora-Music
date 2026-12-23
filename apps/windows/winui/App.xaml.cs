using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using AuroraWinUI.Core;
using AuroraWinUI.Features.Shell;

namespace Aurora.WinUI;

public partial class App : Application
{
    public static MainWindow? Main { get; private set; }
    private readonly StartupThemeSnapshot _startupTheme;

    public App()
    {
        // Register legacy East Asian / Windows code pages (GB18030, Big5, Shift_JIS, EUC-KR, etc.).
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        AppLogger.Initialize(typeof(App).Assembly.GetName().Version?.ToString(3));

        UnhandledException += (_, args) =>
        {
            AppLogger.Fatal("App.UnhandledException", args.Message ?? "Unhandled XAML exception", args.Exception);
            AppLogger.Flush();
            CleanupOnProcessExit();
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            var ex = args.ExceptionObject as Exception;
            AppLogger.Fatal("AppDomain.UnhandledException", $"IsTerminating={args.IsTerminating}: {args.ExceptionObject}", ex);
            AppLogger.Flush();
            if (args.IsTerminating) CleanupOnProcessExit();
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            AppLogger.Error("TaskScheduler.UnobservedTaskException", "Unobserved task exception", args.Exception);
            args.SetObserved();
        };

        // Initialize localization and saved theme synchronously BEFORE InitializeComponent().
        // Keep App() constructor free of WinUI DependencyObject allocations (SolidColorBrush/Resources),
        // which are applied in OnLaunched() right before MainWindow is constructed.
        AuroraWinUI.Core.LocalizationService.InitializeSynchronously();
        _startupTheme = StartupThemeService.InitializeSynchronously();
        try
        {
            RequestedTheme = _startupTheme.IsDark ? ApplicationTheme.Dark : ApplicationTheme.Light;
        }
        catch (Exception ex)
        {
            AppLogger.Warn("App.StartupTheme", "Could not set Application.RequestedTheme", ex);
        }
        InitializeComponent();
    }

    public static void ActivateExistingWindow()
    {
        Main?.RestoreAndActivateWindow();
    }

    public static void RequestGracefulExit()
    {
        Main?.RequestExit();
    }

    public static void CleanupOnProcessExit()
    {
        Main?.CleanupOnExit();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            try
            {
                StartupThemeService.ApplyToApplicationResources(Resources, _startupTheme);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("App.OnLaunched", "Pre-applying startup theme brushes failed", ex);
            }
            Main = new MainWindow();
            Main.ActivateOnLaunch();
        }
        catch (Exception ex)
        {
            AppLogger.Fatal("App.OnLaunched", "Startup failed", ex);
            AppLogger.Flush();
            throw;
        }
    }
}
