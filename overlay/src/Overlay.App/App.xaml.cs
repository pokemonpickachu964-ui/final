using System;
using System.Windows;
using System.Windows.Threading;
using OverlayAssistant.App.Interop;
using OverlayAssistant.App.Services;
using OverlayAssistant.App.Views;
using OverlayAssistant.Core.Diagnostics;
using OverlayAssistant.Core.Settings;

namespace OverlayAssistant.App;

/// <summary>
/// Application entry point. Wires logging, settings, the control panel and the overlay, and
/// converts any startup failure into a visible message plus a log entry instead of a silent
/// crash.
/// </summary>
public partial class App : Application
{
    private FileLogSink? _fileLog;
    private InMemoryLogSink? _memoryLog;
    private CompositeLogSink? _log;
    private OverlayHost? _host;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            _memoryLog = new InMemoryLogSink();
            _fileLog = new FileLogSink(AppPaths.LogPath);
            _log = new CompositeLogSink(_memoryLog, _fileLog);

            _log.Info(
                "Overlay assistant starting.",
                $"version={typeof(App).Assembly.GetName().Version} log={AppPaths.LogPath}");

            if (_fileLog.LastError is not null)
            {
                _memoryLog.Warn("The log file could not be opened; logging to memory only.", _fileLog.LastError);
            }

            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;

            var store = new OverlaySettingsStore(AppPaths.SettingsPath, _log);
            OverlaySettings settings = store.Load();

            _host = new OverlayHost(settings, _log, store);

            var detection = new TableDetectionService(_log);
            var ballTracking = new BallTrackingService(_log);
            var cue = new CueDetectionService(_log);
            var events = new ShotEventService(_log);
            var ballPlacement = new BallPlacementService(_log);
            var panel = new ControlPanelWindow(
                _host, _memoryLog, detection, ballTracking, cue, events, ballPlacement);
            MainWindow = panel;
            panel.Show();

            // The panel handle exists only after Show(), and hotkeys are registered against it.
            _host.Initialize(WindowInterop.GetHandle(panel));

            _log.Info("Startup complete.");
        }
        catch (Exception ex)
        {
            HandleStartupFailure(ex);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _host?.Dispose();
            _log?.Info("Overlay assistant exiting.");
        }
        catch (Exception ex)
        {
            _log?.Error("Error during shutdown.", ex);
        }
        finally
        {
            _fileLog?.Dispose();
        }

        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _log?.Error("Unhandled UI exception.", e.Exception);

        MessageBox.Show(
            $"An unexpected error occurred:\n\n{e.Exception.Message}\n\nDetails were written to:\n{AppPaths.LogPath}",
            "Overlay assistant",
            MessageBoxButton.OK,
            MessageBoxImage.Error);

        // Keep the panel alive; a single failed interaction should not kill the session.
        e.Handled = true;
    }

    private void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        _log?.Error("Unhandled application exception.", e.ExceptionObject as Exception);
    }

    private void HandleStartupFailure(Exception exception)
    {
        _log?.Error("Startup failed.", exception);

        MessageBox.Show(
            "The overlay could not start.\n\n" +
            exception.Message +
            "\n\nDetails were written to:\n" +
            AppPaths.LogPath,
            "Overlay assistant",
            MessageBoxButton.OK,
            MessageBoxImage.Error);

        Shutdown(1);
    }
}
