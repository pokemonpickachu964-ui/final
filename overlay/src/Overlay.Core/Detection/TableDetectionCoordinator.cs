using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using OverlayAssistant.Core.Capture;
using OverlayAssistant.Core.Diagnostics;

namespace OverlayAssistant.Core.Detection;

/// <summary>One capture-plus-detection attempt: what was captured and what the detector said.</summary>
public sealed class TableDetectionRun
{
    public TableDetectionRun(ScreenCaptureOutcome capture, TableDetectionResult? detection)
    {
        Capture = capture ?? throw new ArgumentNullException(nameof(capture));
        Detection = detection;
    }

    public ScreenCaptureOutcome Capture { get; }

    /// <summary>
    /// Null whenever the capture did not produce a frame. This is the rule that keeps the UI
    /// honest: no capture means no detection, never a placeholder boundary.
    /// </summary>
    public TableDetectionResult? Detection { get; }

    public bool Detected => Detection?.Found == true;

    public string Describe()
    {
        var capture = Capture.Describe();
        return Detection is null
            ? $"{capture} | no detection attempted"
            : string.Format(CultureInfo.InvariantCulture, "{0} | {1}", capture, Detection.Describe());
    }
}

/// <summary>
/// Capture and detection are separate components and stay that way: the coordinator only
/// sequences them, and refuses to run detection on a frame it did not capture.
/// </summary>
public sealed class TableDetectionCoordinator
{
    private readonly IScreenCaptureService _capture;
    private readonly ITableDetectorClient _detector;
    private readonly ILogSink _log;

    public TableDetectionCoordinator(
        IScreenCaptureService capture,
        ITableDetectorClient detector,
        ILogSink log)
    {
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _detector = detector ?? throw new ArgumentNullException(nameof(detector));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <param name="framePath">Where the capture writes its PNG (the caller owns cleanup).</param>
    public async Task<TableDetectionRun> RunAsync(
        ScreenCaptureRequest request,
        string framePath,
        CancellationToken cancellationToken)
    {
        if (request is null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        if (string.IsNullOrWhiteSpace(framePath))
        {
            throw new ArgumentException("A frame path is required.", nameof(framePath));
        }

        if (cancellationToken.IsCancellationRequested)
        {
            _log.Info("Table detection skipped: cancelled before the capture started.");
            return new TableDetectionRun(ScreenCaptureOutcome.Cancelled(), null);
        }

        _log.Info("Capturing the desktop for table detection.", request.Describe());

        ScreenCaptureOutcome capture;
        try
        {
            capture = await _capture
                .CaptureAsync(request, framePath, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _log.Info("Table detection cancelled during capture.");
            return new TableDetectionRun(ScreenCaptureOutcome.Cancelled(), null);
        }
        catch (Exception ex)
        {
            _log.Error("Screen capture threw; no detection is attempted.", ex);
            capture = ScreenCaptureOutcome.Failure(ScreenCaptureStatus.CaptureFailed, ex.Message);
        }

        _log.Info("Screen capture result.", capture.Describe());

        if (!capture.HasFrame)
        {
            // Deliberately no detection result: a capture failure is not "no table here".
            return new TableDetectionRun(capture, null);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            _log.Info("Table detection skipped: cancelled after the capture.");
            return new TableDetectionRun(
                ScreenCaptureOutcome.Cancelled(capture.CapturedAt), null);
        }

        var detection = await _detector
            .DetectAsync(capture.FramePath!, capture.CapturedAt, cancellationToken)
            .ConfigureAwait(false);

        _log.Info("Table detection result.", detection.Describe());
        return new TableDetectionRun(capture, detection);
    }
}
