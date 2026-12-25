using System;
using System.Text;
using System.Threading;
using System.Windows;
using OverlayAssistant.App.Services;
using OverlayAssistant.Core.Capture;
using OverlayAssistant.Core.Detection;
using OverlayAssistant.Core.Diagnostics;
using OverlayAssistant.Core.Hotkeys;

namespace OverlayAssistant.App.Views;

/// <summary>
/// Small movable control panel. It is a normal, interactive window, so every control keeps
/// working while the overlay itself is click-through.
/// </summary>
public partial class ControlPanelWindow : Window
{
    private const double NudgeStepDips = 16.0;

    private readonly OverlayHost _host;
    private readonly InMemoryLogSink _log;
    private readonly TableDetectionService _detection;
    private CancellationTokenSource? _detectionCancellation;
    // Starts suppressed so control events raised inside InitializeComponent cannot
    // overwrite the settings that were just loaded from disk.
    private bool _suppressControlEvents = true;

    public ControlPanelWindow(OverlayHost host, InMemoryLogSink log, TableDetectionService detection)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _detection = detection ?? throw new ArgumentNullException(nameof(detection));

        InitializeComponent();

        _host.StateChanged += OnHostStateChanged;
        _host.HotkeysChanged += OnHotkeysChanged;
        _log.EntryWritten += OnLogEntryWritten;

        // Control events fired during InitializeComponent are already ignored because the
        // flag starts true; sync the widgets, then allow user interaction.
        SyncControlsFromSettings();
        _suppressControlEvents = false;

        Closed += (_, _) =>
        {
            _detectionCancellation?.Cancel();
            _host.StateChanged -= OnHostStateChanged;
            _host.HotkeysChanged -= OnHotkeysChanged;
            _log.EntryWritten -= OnLogEntryWritten;
        };

        UpdateStateText();
        RenderHotkeyStatus();
    }

    private void SyncControlsFromSettings()
    {
        var settings = _host.Settings;

        AlwaysOnTopCheck.IsChecked = settings.AlwaysOnTop;
        LockCheck.IsChecked = settings.PositionLocked;
        ClickThroughCheck.IsChecked = settings.ClickThrough;
        OpacitySlider.Value = Math.Round(settings.Opacity * 100.0);
        OpacityValueText.Text = $"{Math.Round(settings.Opacity * 100.0):0}%";
        ShowHideHotkeyBox.Text = settings.ShowHideHotkey;
        StartStopHotkeyBox.Text = settings.StartStopHotkey;
        StartStopButton.Content = _host.IsRunning ? "Stop overlay" : "Start overlay";
        ShowHideButton.Content = _host.IsOverlayVisible ? "Hide overlay" : "Show overlay";
    }

    private void OnHostStateChanged()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _suppressControlEvents = true;
            SyncControlsFromSettings();
            _suppressControlEvents = false;
            UpdateStateText();
        }));
    }

    private void OnHotkeysChanged()
    {
        Dispatcher.BeginInvoke(new Action(RenderHotkeyStatus));
    }

    private void OnLogEntryWritten(LogEntry entry)
    {
        Dispatcher.BeginInvoke(new Action(() => LogText.Text = entry.Format()));
    }

    private void UpdateStateText()
    {
        StateText.Text = _host.DescribeState();
    }

    private void RenderHotkeyStatus()
    {
        var builder = new StringBuilder();

        foreach (var result in _host.LastHotkeyResults)
        {
            var label = result.Action == HotkeyAction.ToggleShowHide ? "Show/hide" : "Start/stop";

            if (result.Success)
            {
                builder.AppendLine($"{label}: {result.Spec?.ToDisplayString() ?? "(none)"} registered.");
            }
            else
            {
                var code = result.NativeErrorCode is null ? string.Empty : $" (Win32 {result.NativeErrorCode})";
                var conflict = result.IsConflict ? " CONFLICT: " : " FAILED: ";
                builder.AppendLine($"{label}:{conflict}{result.Error}{code}");
            }
        }

        HotkeyStatusText.Text = builder.Length == 0 ? "Not registered yet." : builder.ToString().TrimEnd();
    }

    private void StartStopButton_Click(object sender, RoutedEventArgs e)
    {
        _host.ToggleRunning();
        SyncControlsFromSettings();
        UpdateStateText();
    }

    private void ShowHideButton_Click(object sender, RoutedEventArgs e)
    {
        _host.ToggleVisibility();
        SyncControlsFromSettings();
        UpdateStateText();
    }

    private void ResetPositionButton_Click(object sender, RoutedEventArgs e)
    {
        _host.ResetPosition();
        UpdateStateText();
    }

    private void AlwaysOnTopCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressControlEvents)
        {
            return;
        }

        _host.UpdateSettings(settings => settings.AlwaysOnTop = AlwaysOnTopCheck.IsChecked == true);
        UpdateStateText();
    }

    private void LockCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressControlEvents)
        {
            return;
        }

        _host.UpdateSettings(settings => settings.PositionLocked = LockCheck.IsChecked == true);
        UpdateStateText();
    }

    private void ClickThroughCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressControlEvents)
        {
            return;
        }

        _host.UpdateSettings(settings => settings.ClickThrough = ClickThroughCheck.IsChecked == true);
        UpdateStateText();
    }

    private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressControlEvents || OpacityValueText is null)
        {
            return;
        }

        var percent = Math.Round(e.NewValue);
        OpacityValueText.Text = $"{percent:0}%";
        _host.UpdateSettings(settings => settings.Opacity = percent / 100.0);
        UpdateStateText();
    }

    private void ApplyHotkeysButton_Click(object sender, RoutedEventArgs e)
    {
        _host.ApplyHotkeys(ShowHideHotkeyBox.Text, StartStopHotkeyBox.Text);
        RenderHotkeyStatus();
        UpdateStateText();
    }

    private void NudgeLeft_Click(object sender, RoutedEventArgs e) => Nudge(-NudgeStepDips, 0);

    private void NudgeRight_Click(object sender, RoutedEventArgs e) => Nudge(NudgeStepDips, 0);

    private void NudgeUp_Click(object sender, RoutedEventArgs e) => Nudge(0, -NudgeStepDips);

    private void NudgeDown_Click(object sender, RoutedEventArgs e) => Nudge(0, NudgeStepDips);

    private async void DetectTableButton_Click(object sender, RoutedEventArgs e)
    {
        if (_detectionCancellation is not null)
        {
            return;
        }

        if (!_detection.IsConfigured)
        {
            DetectionStatusText.Text = "Detection is not configured: run from a repository checkout " +
                                      "with Python available, or set OVERLAY_DETECTOR_PYTHON.";
            return;
        }

        _detectionCancellation = new CancellationTokenSource();
        DetectTableButton.IsEnabled = false;
        ClearDetectionButton.IsEnabled = false;
        CancelDetectionButton.IsEnabled = true;
        DetectionStatusText.Text = "Capturing the primary monitor and running the detector...";

        try
        {
            var run = await _detection
                .CaptureAndDetectAsync(ScreenCaptureRequest.PrimaryMonitor(), _detectionCancellation.Token)
                .ConfigureAwait(true);

            ApplyDetectionRun(run);
        }
        catch (OperationCanceledException)
        {
            _host.ClearDetection();
            DetectionStatusText.Text = "Capture/detection cancelled.";
        }
        catch (Exception ex)
        {
            // A broken run must never leave a stale boundary on the desktop.
            _host.ClearDetection();
            DetectionStatusText.Text = $"Detection failed: {ex.Message}";
        }
        finally
        {
            _detectionCancellation.Dispose();
            _detectionCancellation = null;
            DetectTableButton.IsEnabled = true;
            ClearDetectionButton.IsEnabled = true;
            CancelDetectionButton.IsEnabled = false;
        }
    }

    private void ApplyDetectionRun(TableDetectionRun run)
    {
        DetectionStatusText.Text = run.Describe();

        if (!run.Detected || run.Detection is null)
        {
            // "not found" and "capture/processing error" both clear the overlay; the text says which.
            _host.ClearDetection();
            return;
        }

        var projected = DetectionOverlayGeometry.TryProject(
            run.Detection,
            run.Capture.CapturedBounds,
            run.Capture.PixelWidth,
            run.Capture.PixelHeight,
            _host.OverlayBounds,
            _host.OverlayDpiScale,
            out var overlayPoints,
            out var projectionError);

        if (!projected)
        {
            _host.ClearDetection();
            DetectionStatusText.Text = $"{run.Describe()} | boundary not drawn: {projectionError}";
            return;
        }

        _host.ShowDetection(overlayPoints, DetectionOverlayGeometry.DescribeCaption(run.Detection));
    }

    private void ClearDetectionButton_Click(object sender, RoutedEventArgs e)
    {
        _host.ClearDetection();
        DetectionStatusText.Text = "Detection cleared; no boundary is drawn.";
    }

    private void CancelDetectionButton_Click(object sender, RoutedEventArgs e)
    {
        _detectionCancellation?.Cancel();
        DetectionStatusText.Text = "Cancelling capture/detection...";
    }

    private void Nudge(double deltaX, double deltaY)
    {
        _host.Nudge(deltaX, deltaY);
        SyncControlsFromSettings();
        UpdateStateText();
    }
}
