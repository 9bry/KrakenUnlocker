using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wpf.Ui.Common;
using Wpf.Ui.Contracts;
using Wpf.Ui.Controls;
using Wpf.Ui.Services;

using KrakenUnlocker.Services;
using KrakenUnlocker.ViewModels.Pages;
using KrakenUnlocker.ViewModels.Windows;
using KrakenUnlocker.Views.Pages;
using KrakenUnlocker.Views.Windows;
using System.IO;
using System.Windows;

namespace KrakenUnlocker;

public partial class App
{
    private static readonly IHost Host = Microsoft.Extensions.Hosting.Host
        .CreateDefaultBuilder()
        .ConfigureServices((_, services) =>
        {
            services.AddHostedService<ApplicationHostService>();

            services.AddSingleton<MainWindow>();
            services.AddSingleton<MainWindowViewModel>();
            services.AddSingleton<INavigationService, NavigationService>();
            services.AddSingleton<ISnackbarService, KrakenSnackbarService>();
            services.AddSingleton<IContentDialogService, FallbackContentDialogService>();

            services.AddSingleton<HomePage>();
            services.AddSingleton<HomeViewModel>();
            services.AddSingleton<SettingsPage>();
            services.AddSingleton<SettingsViewModel>();
            services.AddSingleton<GamesPage>();
            services.AddSingleton<GamesViewModel>();
            services.AddSingleton<AchievementsPage>();
            services.AddSingleton<AchievementsViewModel>();
            services.AddSingleton<QueuePage>();
            services.AddSingleton<QueueViewModel>();
            services.AddSingleton<Xbox360Page>();
            services.AddSingleton<Xbox360ViewModel>();
            services.AddSingleton<PlaceholderPage>();
            services.AddSingleton<StatsPage>();
            services.AddSingleton<StatsViewModel>();
            services.AddSingleton<MiscPage>();
            services.AddSingleton<MiscViewModel>();
            services.AddSingleton<SpooferPage>();
            services.AddSingleton<SpooferViewModel>();
            services.AddSingleton<InfoPage>();
            services.AddSingleton<InfoViewModel>();
            services.AddSingleton<LicenseViewModel>();
            services.AddSingleton<DebugPage>();
            services.AddSingleton<DebugViewModel>();
        }).Build();

    public static T? GetService<T>() where T : class
    {
        return Host.Services.GetService(typeof(T)) as T;
    }

    private async void OnStartup(object sender, StartupEventArgs e)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        SetupExceptionHandling();

        // ── Protection checks FIRST — before anything loads ─────────────────────
        if (!ProtectionService.RunAllChecks())
        {
            System.Windows.Application.Current.Shutdown();
            return;
        }

        // ── Try restore previous session from stored token ────────────────────
        try { LicenseService.TryRestoreSession(); } catch { }

        // ── Update check FIRST — shows proper popup before integrity blocks ────
        await CheckForUpdateAsync();

        // ── Integrity check ───────────────────────────────────────────────────
        await CheckIntegrityAsync();

        await Host.StartAsync();

        ShutdownMode = ShutdownMode.OnLastWindowClose;
    }

    private static async Task CheckIntegrityAsync()
    {
        try
        {
            var result = await IntegrityService.CheckAsync();
            if (result != IntegrityService.IntegrityResult.Ok)
            {
                // Fail closed: Tampered (modified) OR Unverifiable (no baseline could be
                // established) both refuse to run.
                System.Windows.MessageBox.Show(
                    "This copy of KrakenXboxUnlocker could not be verified as authentic.\n\nEnsure you are online for the first launch, then download the official version from github.com/9bry/KrakenUnlocker if this persists.",
                    "Integrity Check Failed",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Error);
                System.Windows.Application.Current.Shutdown();
            }
        }
        catch { }
    }

    private static async Task CheckForUpdateAsync()
    {
        try
        {
            var result = await UpdateService.CheckForUpdateAsync();

            if (result.Severity == UpdateService.UpdateSeverity.None)
                return;

            UpdateBlocker.SetHardBlocked(result.LatestRelease);

            var updateWindow = new UpdateWindow(result.LatestRelease!, hardBlock: true);
            updateWindow.ShowDialog();

            System.Windows.Application.Current.Shutdown();
        }
        catch
        {
        }
    }

    private async void OnExit(object sender, ExitEventArgs e)
    {
        // Kill session on close — user must re-login next time
        LicenseService.Logout();
        await Host.StopAsync();
        Host.Dispose();
    }

    private void SetupExceptionHandling()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            ReportException(e.ExceptionObject as Exception ?? new Exception("Unknown unhandled exception"));
        };

        DispatcherUnhandledException += (_, e) =>
        {
            ReportException(e.Exception);
            e.Handled = true;
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            ReportException(e.Exception);
            e.SetObserved();
        };
    }

    private static string CrashLogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "KrakenXboxUnlocker", "crash.log");

    private static void AppendCrashLog(Exception exception)
    {
        try
        {
            var dir = Path.GetDirectoryName(CrashLogPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            var entry =
                "================================================\n" +
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  version {System.Reflection.Assembly.GetExecutingAssembly().GetName().Version}\n" +
                "------------------------------------------------\n" +
                exception + "\n";
            File.AppendAllText(CrashLogPath, entry);
        }
        catch
        {
            // Nunca lançar de dentro de um handler de exceção.
        }
    }

    private static void ReportException(Exception exception)
    {
        // Sempre persiste o erro, mesmo se o processo estiver morrendo.
        AppendCrashLog(exception);

        // Só abre diálogo quando ainda estamos vivos na thread de UI. Em exceções de
        // background (AppDomain path) o processo vai encerrar de qualquer forma — um
        // diálogo só pisca e some; o crash.log é o registro útil.
        try
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.HasShutdownStarted && dispatcher.CheckAccess())
                GetService<MainWindowViewModel>()?.ShowErrorDialog(exception);
        }
        catch
        {
        }
    }
}
