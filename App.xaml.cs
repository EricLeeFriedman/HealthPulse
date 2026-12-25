using HealthPulse.Services;
using HealthPulse.ViewModels;
using Microsoft.Extensions.Logging;

namespace HealthPulse;

public partial class App : Application
{
    readonly AppShell shell;
    readonly HealthExportService exporter;
    readonly ILogger<App> logger;
    readonly TodayViewModel today;
    readonly RemoteLog remoteLog;

    public App(AppShell shell, HealthExportService exporter, ErrorLog errors, ILogger<App> logger, TodayViewModel today,
        RemoteLog remoteLog)
    {
        InitializeComponent();
        this.shell = shell;
        this.today = today;
        this.remoteLog = remoteLog;
        this.exporter = exporter;
        this.logger = logger;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            errors.Record("Background task", args.Exception);
            args.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception exception)
                errors.Record("Crash", exception);
        };
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var window = new Window(shell);
        window.Activated += (_, _) => _ = AutoExportAsync();
        // Coming back from the background doesn't re-run the page's OnAppearing, so reload Today here:
        // it moves to the new day if the date changed while the app was away.
        window.Resumed += (_, _) => _ = today.LoadAsync();
        return window;
    }

    async Task AutoExportAsync()
    {
        try
        {
            // Entries logged through Gemini come in first, so the export has them.
            await remoteLog.CollectAsync();
            await exporter.ExportIfDueAsync();
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Automatic export failed");
        }
    }
}
