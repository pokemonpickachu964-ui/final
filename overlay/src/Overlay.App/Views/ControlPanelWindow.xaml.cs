using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using OverlayAssistant.App.Services;
using OverlayAssistant.Core.Capture;
using OverlayAssistant.Core.Cue;
using OverlayAssistant.Core.Detection;
using OverlayAssistant.Core.Diagnostics;
using OverlayAssistant.Core.Events;
using OverlayAssistant.Core.Hotkeys;
using OverlayAssistant.Core.Selection;
using OverlayAssistant.Core.Tracking;

namespace OverlayAssistant.App.Views;

/// <summary>
/// Small movable control panel. It is a normal, interactive window, so every control keeps
/// working while the overlay itself is click-through.
/// </summary>
public partial class ControlPanelWindow : Window
{
    private const double NudgeStepDips = 16.0;

    private static readonly TimeSpan TrackInterval = TimeSpan.FromMilliseconds(300);

    private readonly OverlayHost _host;
    private readonly InMemoryLogSink _log;
    private readonly TableDetectionService _detection;
    private readonly BallTrackingService _ballTracking;
    private readonly CueDetectionService _cue;
    private readonly ShotEventService _events;
    private readonly BallPlacementService _ballPlacement;

    // The cue/target positions and which source supplies them. Shared with the placement window,
    // which writes clicks into it; this panel decides what is drawn and what may run.
    private readonly BallPositionSet _positions = new();
    private BallPlacementWindow? _placementWindow;
    private readonly CancellationTokenSource _trackCancellation = new();
    private DispatcherTimer? _trackTimer;
    private bool _trackBusy;
    private bool _showTrackLabels = true;
    private bool _showCueLabels = true;
    private bool _cueBusy;
    private bool _eventBusy;
    private bool _showEventPanel = true;
    private bool _autoAnalyseEvents;
    private CancellationTokenSource? _detectionCancellation;
    // Starts suppressed so control events raised inside InitializeComponent cannot
    // overwrite the settings that were just loaded from disk.
    private bool _suppressControlEvents = true;

    public ControlPanelWindow(
        OverlayHost host,
        InMemoryLogSink log,
        TableDetectionService detection,
        BallTrackingService ballTracking,
        CueDetectionService cue,
        ShotEventService events,
        BallPlacementService ballPlacement)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _detection = detection ?? throw new ArgumentNullException(nameof(detection));
        _ballTracking = ballTracking ?? throw new ArgumentNullException(nameof(ballTracking));
        _cue = cue ?? throw new ArgumentNullException(nameof(cue));
        _events = events ?? throw new ArgumentNullException(nameof(events));
        _ballPlacement = ballPlacement ?? throw new ArgumentNullException(nameof(ballPlacement));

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
            StopContinuousTracking();
            _trackCancellation.Cancel();
            _trackCancellation.Dispose();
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
        TrackIdsCheck.IsChecked = _showTrackLabels;
        CueLabelsCheck.IsChecked = _showCueLabels;
        EventPanelCheck.IsChecked = _showEventPanel;
        AutoEventCheck.IsChecked = _autoAnalyseEvents;
        SyncPositionControls();
    }

    /// <summary>
    /// Mirrors the position state into the widgets. Radio buttons raise Checked as soon as they are
    /// set, so this is only ever called with <see cref="_suppressControlEvents"/> handled by the
    /// caller.
    /// </summary>
    private void SyncPositionControls()
    {
        ManualModeRadio.IsChecked = _positions.Mode == BallPositionMode.Manual;
        AutomaticModeRadio.IsChecked = _positions.Mode == BallPositionMode.Automatic;
        OpenPlacementButton.Content = _placementWindow is null
            ? "Open placement window"
            : "Show placement window";
        RenderPositionState();
    }

    /// <summary>Says which source is active and where every position came from.</summary>
    private void RenderPositionState(string note = "")
    {
        var manual = _positions.Mode == BallPositionMode.Manual;

        PositionModeText.Text = manual
            ? "Active mode: manual placement - the cue ball and the target ball come from your clicks. " +
              "Automatic detection does not supply them while they are placed."
            : "Active mode: automatic detection - positions come from the cue detector and the tracker. " +
              "Manual clicks are stored but not used and not drawn.";

        ManualPositionsText.Text = note.Length == 0
            ? _positions.Describe()
            : $"{_positions.Describe()} | {note}";
        ClearManualPositionsButton.IsEnabled = _positions.HasAny;
        DetectCueButton.IsEnabled = !_positions.BlocksAutomatic(BallRole.Cue);
    }

    private void PositionModeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_suppressControlEvents)
        {
            return;
        }

        var mode = ManualModeRadio.IsChecked == true
            ? BallPositionMode.Manual
            : BallPositionMode.Automatic;

        if (_positions.Mode == mode)
        {
            return;
        }

        _positions.SetMode(mode);
        var note = ApplyManualPositions();
        RenderPositionState(note);
        UpdateStateText();
    }

    private void OpenPlacementButton_Click(object sender, RoutedEventArgs e)
    {
        if (_placementWindow is not null)
        {
            _placementWindow.Activate();
            return;
        }

        // Opening the window is an explicit request for manual positions.
        if (_positions.Mode != BallPositionMode.Manual)
        {
            _positions.SetMode(BallPositionMode.Manual);
            RenderPositionState(ApplyManualPositions());
        }

        var window = new BallPlacementWindow(_ballPlacement, _positions, _log) { Owner = this };
        window.PositionsChanged += OnPlacementPositionsChanged;
        window.Closed += (_, _) =>
        {
            window.PositionsChanged -= OnPlacementPositionsChanged;
            _placementWindow = null;
            SyncPositionControls();
        };

        _placementWindow = window;
        window.Show();
        SyncPositionControls();
    }

    private void OnPlacementPositionsChanged()
    {
        var note = ApplyManualPositions();

        // A click switches the shared set to manual, so the radio buttons - which are the visible
        // statement of the active mode - have to follow it rather than keep saying "automatic".
        _suppressControlEvents = true;
        ManualModeRadio.IsChecked = _positions.Mode == BallPositionMode.Manual;
        AutomaticModeRadio.IsChecked = _positions.Mode == BallPositionMode.Automatic;
        _suppressControlEvents = false;

        RenderPositionState(note);
    }

    /// <summary>
    /// Projects the positions that are actually in force onto the overlay and shows them, or clears
    /// the overlay when none are in force. Automatic output for a role a click now owns is cleared,
    /// so two sources can never be on screen for the same ball.
    /// </summary>
    private string ApplyManualPositions()
    {
        var active = _positions.ActivePositions;
        var note = string.Empty;

        if (active.Count == 0)
        {
            _host.ClearManualPositions();
        }
        else
        {
            // A marker is only meaningful on the overlay, and an overlay that was never placed has no
            // origin to project onto, so start it first instead of refusing every position.
            if (!_host.IsRunning || _host.OverlayBounds.IsEmpty)
            {
                _host.StartOverlay();
            }

            if (!PlacementCoordinateMapper.TryProjectAll(
                    active,
                    _host.OverlayBounds,
                    _host.OverlayDpiScale,
                    out var balls,
                    out var error))
            {
                _host.ClearManualPositions();
                note = $"not drawn: {error}";
            }
            else
            {
                _host.ShowManualPositions(balls, PlacementCoordinateMapper.DescribeCaption(active));
            }
        }

        if (_positions.BlocksAutomatic(BallRole.Cue))
        {
            // The cue ball is now a manual position: the detector's claim is withdrawn, not merged.
            if (_host.HasCue)
            {
                _host.ClearCue();
            }

            CueStatusText.Text = _positions.DescribeAutomaticBlock(BallRole.Cue);
        }

        return note;
    }

    private static string Append(string first, string second) =>
        first.Length == 0 ? second : $"{first}; {second}";

    private void ClearManualPositionsButton_Click(object sender, RoutedEventArgs e)
    {
        var removed = _positions.ClearAll();
        var note = ApplyManualPositions();

        RenderPositionState(removed == 0
            ? Append(note, "there was nothing to clear.")
            : Append(
                note,
                $"{removed} manual position{(removed == 1 ? string.Empty : "s")} cleared; " +
                "automatic detection is available for those balls again."));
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

    private async void TrackFrameButton_Click(object sender, RoutedEventArgs e)
    {
        await TrackOnceAsync().ConfigureAwait(true);
    }

    private void TrackContinuousButton_Click(object sender, RoutedEventArgs e)
    {
        if (_trackTimer is null)
        {
            StartContinuousTracking();
        }
        else
        {
            StopContinuousTracking();
        }
    }

    private void ClearBallsButton_Click(object sender, RoutedEventArgs e)
    {
        StopContinuousTracking();
        _host.ClearTracking();
        _ballTracking.ResetTracking();
        BallTrackingStatusText.Text = "Tracked balls cleared; the next frame numbers its tracks from 1.";
        BallTrackingListText.Text = string.Empty;
    }

    private void TrackIdsCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressControlEvents)
        {
            return;
        }

        _showTrackLabels = TrackIdsCheck.IsChecked == true;
        _host.SetTrackLabelsVisible(_showTrackLabels);
    }

    private void StartContinuousTracking()
    {
        if (!_ballTracking.IsConfigured)
        {
            BallTrackingStatusText.Text = "Ball tracking is not configured: run from a repository " +
                                          "checkout with Python available, or set OVERLAY_DETECTOR_PYTHON.";
            return;
        }

        _trackTimer = new DispatcherTimer { Interval = TrackInterval };
        _trackTimer.Tick += OnTrackTimerTick;
        _trackTimer.Start();
        TrackContinuousButton.Content = "Stop continuous tracking";
        BallTrackingStatusText.Text = "Continuous tracking started (one capture every 300 ms).";
    }

    private void StopContinuousTracking()
    {
        if (_trackTimer is null)
        {
            return;
        }

        _trackTimer.Stop();
        _trackTimer.Tick -= OnTrackTimerTick;
        _trackTimer = null;
        TrackContinuousButton.Content = "Start continuous tracking";
    }

    private async void OnTrackTimerTick(object? sender, EventArgs e)
    {
        await TrackOnceAsync().ConfigureAwait(true);
    }

    /// <summary>Captures one frame, tracks it and renders the result. Never runs concurrently.</summary>
    private async Task TrackOnceAsync()
    {
        if (_trackBusy)
        {
            return;
        }

        if (!_ballTracking.IsConfigured)
        {
            BallTrackingStatusText.Text = "Ball tracking is not configured: run from a repository " +
                                          "checkout with Python available, or set OVERLAY_DETECTOR_PYTHON.";
            return;
        }

        _trackBusy = true;
        TrackFrameButton.IsEnabled = false;

        try
        {
            var update = await _ballTracking
                .CaptureAndTrackAsync(_trackCancellation.Token)
                .ConfigureAwait(true);

            ApplyTrackingUpdate(update);

            if (_autoAnalyseEvents)
            {
                await AnalyseEventsAsync().ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            StopContinuousTracking();
            BallTrackingStatusText.Text =
                "Ball tracking cancelled. The last drawn tracks were kept, not converted to 'no balls'.";
        }
        catch (Exception ex)
        {
            // A broken run must never leave stale circles looking fresh, but it must also not
            // claim the table is empty; the previous render is kept and the text says why.
            StopContinuousTracking();
            BallTrackingStatusText.Text = $"Ball tracking failed: {ex.Message}";
        }
        finally
        {
            _trackBusy = false;
            TrackFrameButton.IsEnabled = true;
        }
    }

    private void ApplyTrackingUpdate(BallTrackingUpdate update)
    {
        var text = update.Describe();

        if (update.SessionRestarted)
        {
            text += " | session restarted: track ids start again at 1";
        }

        BallTrackingStatusText.Text = text;

        var tracking = update.Tracking;

        if (tracking is null)
        {
            // No capture or no tracker run: keep whatever was drawn and say so.
            BallTrackingListText.Text = "No frame was analysed; the previous ids are unchanged.";
            return;
        }

        // Cheap and synchronous: one payload is appended to the bounded window for the next
        // shot-event analysis. Nothing is analysed and no process is started here.
        if (!tracking.IsFailure)
        {
            _events.AddTrackingFrame(tracking);
        }

        if (tracking.IsFailure)
        {
            // Detection failed: the ids stay valid, so the overlay is left alone on purpose.
            BallTrackingListText.Text = "Detection failed - ids kept, not aged.";
            return;
        }

        if (!tracking.HasTracks)
        {
            _host.ClearTracking();
            BallTrackingListText.Text = "No tracks in this frame (the frame was analysed).";
            return;
        }

        var projected = TrackingOverlayGeometry.TryProject(
            tracking,
            update.Detection?.Boundary,
            update.Capture.CapturedBounds,
            update.Capture.PixelWidth,
            update.Capture.PixelHeight,
            _host.OverlayBounds,
            _host.OverlayDpiScale,
            out var balls,
            out var region,
            out var projectionError);

        if (!projected)
        {
            BallTrackingStatusText.Text = $"{text} | not drawn: {projectionError}";
            return;
        }

        _host.ShowTracking(balls, region, TrackingOverlayGeometry.DescribeCaption(tracking));
        BallTrackingListText.Text = string.Join(
            " | ",
            balls.Select(ball => ball.Label));
    }

    private async void DetectCueButton_Click(object sender, RoutedEventArgs e)
    {
        await DetectCueAsync().ConfigureAwait(true);
    }

    private void ClearCueButton_Click(object sender, RoutedEventArgs e)
    {
        _host.ClearCue();
        CueStatusText.Text = "Cue cleared; no cue ball or stick is drawn.";
        CueListText.Text = string.Empty;
    }

    private async void AnalyseEventsButton_Click(object sender, RoutedEventArgs e)
    {
        await AnalyseEventsAsync().ConfigureAwait(true);
    }

    private void ClearEventLogButton_Click(object sender, RoutedEventArgs e)
    {
        _events.Log.Clear();
        _events.ResetWindow();
        _host.ClearEvents();
        EventStatusText.Text = "Session log cleared; the next analysis starts a new history.";
        EventListText.Text = string.Empty;
    }

    private void EventPanelCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressControlEvents)
        {
            return;
        }

        _showEventPanel = EventPanelCheck.IsChecked == true;
        _host.SetEventPanelVisible(_showEventPanel);

        if (!_showEventPanel)
        {
            EventStatusText.Text = "Event panel hidden; analysis and logging continue.";
            return;
        }

        // Show the history again straight away rather than waiting for the next analysis.
        var summary = _events.Log.Summary();
        _host.ShowEvents(summary.Recent, DescribeEventCaption(summary));
    }

    private void AutoEventCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressControlEvents)
        {
            return;
        }

        _autoAnalyseEvents = AutoEventCheck.IsChecked == true;
    }

    /// <summary>
    /// Runs the shot-event detector over the buffered frames and shows the answer. One analysis at
    /// a time; a failure is shown as a failure and never as "no event".
    /// </summary>
    private async Task AnalyseEventsAsync()
    {
        if (_eventBusy)
        {
            return;
        }

        if (!_events.IsConfigured)
        {
            EventStatusText.Text = "Shot-event detection is not configured: run from a repository " +
                                   "checkout with Python available, or set OVERLAY_DETECTOR_PYTHON.";
            return;
        }

        if (_events.BufferedFrames < 4)
        {
            EventStatusText.Text = $"{_events.BufferedFrames} tracked frame(s) buffered; at least " +
                                   "4 are needed before any event can be decided.";
            return;
        }

        _eventBusy = true;
        AnalyseEventsButton.IsEnabled = false;

        try
        {
            var result = await _events
                .AnalyzeAsync(CancellationToken.None)
                .ConfigureAwait(true);

            ApplyEventResult(result);
        }
        catch (Exception ex)
        {
            // The previous panel stays as it is; this is a failure, not an empty history.
            EventStatusText.Text = $"Shot-event analysis failed: {ex.Message}";
            _host.ShowEvents(
                _events.Log.Summary().Recent,
                "analysis failed - see the log");
        }
        finally
        {
            _eventBusy = false;
            AnalyseEventsButton.IsEnabled = true;
        }
    }

    private void ApplyEventResult(ShotEventResult result)
    {
        EventStatusText.Text = result.Describe();

        var summary = _events.Log.Summary();
        EventListText.Text = summary.Recent.Count == 0
            ? string.Empty
            : string.Join(Environment.NewLine, summary.Recent.Select(entry => entry.Describe()));

        _host.ShowEvents(summary.Recent, DescribeEventCaption(summary));
    }

    private static string DescribeEventCaption(SessionLogSummary summary)
    {
        var shots = summary.StatusCounts.TryGetValue("shot_likely", out var found) ? found : 0;
        var motion = summary.StatusCounts.TryGetValue("motion_possible", out var possible)
            ? possible
            : 0;

        return $"{summary.Total} entr{(summary.Total == 1 ? "y" : "ies")} | " +
               $"{shots} shot, {motion} uncertain";
    }

    private void CueLabelsCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressControlEvents)
        {
            return;
        }

        _showCueLabels = CueLabelsCheck.IsChecked == true;
        _host.SetCueLabelsVisible(_showCueLabels);
    }

    /// <summary>Captures one frame, detects the cue in it and renders the answer.</summary>
    private async Task DetectCueAsync()
    {
        if (_cueBusy)
        {
            return;
        }

        if (_positions.BlocksAutomatic(BallRole.Cue))
        {
            // Defence in depth: the button is disabled too, but no path may run the detector for a
            // ball the person placed by hand.
            CueStatusText.Text = _positions.DescribeAutomaticBlock(BallRole.Cue);
            return;
        }

        if (!_cue.IsConfigured)
        {
            CueStatusText.Text = "Cue detection is not configured: run from a repository " +
                                 "checkout with Python available, or set OVERLAY_DETECTOR_PYTHON.";
            return;
        }

        _cueBusy = true;
        DetectCueButton.IsEnabled = false;

        try
        {
            var update = await _cue
                .CaptureAndDetectAsync(_trackCancellation.Token)
                .ConfigureAwait(true);

            ApplyCueUpdate(update);
        }
        catch (OperationCanceledException)
        {
            CueStatusText.Text =
                "Cue detection cancelled. The last drawn cue was kept, not converted to 'no cue'.";
        }
        catch (Exception ex)
        {
            // A broken run must not leave stale cue markings looking fresh, and it must not claim
            // the table has no cue either: the previous render is kept and the text says why.
            CueStatusText.Text = $"Cue detection failed: {ex.Message}";
        }
        finally
        {
            _cueBusy = false;
            DetectCueButton.IsEnabled = !_positions.BlocksAutomatic(BallRole.Cue);
        }
    }

    private void ApplyCueUpdate(CueDetectionUpdate update)
    {
        CueStatusText.Text = update.Describe();

        var detection = update.Detection;

        if (detection is null)
        {
            // No capture or no detector run: keep whatever was drawn and say so.
            CueListText.Text = "No frame was analysed; the drawn cue is unchanged.";
            return;
        }

        if (detection.IsFailure)
        {
            // A failure is its own answer: nothing is drawn and nothing is cleared silently.
            CueListText.Text = $"The frame was not analysed ({detection.PayloadStatusString()}).";
            return;
        }

        if (!detection.HasCueBall && !detection.HasStick)
        {
            _host.ClearCue();
            CueListText.Text = "No cue ball and no stick in this frame (the frame was analysed).";
            return;
        }

        var projected = CueOverlayGeometry.TryProject(
            detection,
            update.Capture.CapturedBounds,
            update.Capture.PixelWidth,
            update.Capture.PixelHeight,
            _host.OverlayBounds,
            _host.OverlayDpiScale,
            out var cue,
            out var projectionError);

        if (!projected || cue is null)
        {
            CueStatusText.Text = $"{CueStatusText.Text} | not drawn: {projectionError}";
            return;
        }

        _host.ShowCue(cue, CueOverlayGeometry.DescribeCaption(detection));
        CueListText.Text = CueOverlayGeometry.DescribeLabel(detection);
    }

    private void Nudge(double deltaX, double deltaY)
    {
        _host.Nudge(deltaX, deltaY);
        SyncControlsFromSettings();
        UpdateStateText();
    }
}
