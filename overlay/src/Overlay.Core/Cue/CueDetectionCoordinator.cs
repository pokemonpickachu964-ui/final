using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using OverlayAssistant.Core.Capture;
using OverlayAssistant.Core.Diagnostics;

namespace OverlayAssistant.Core.Cue;

/// <summary>One capture-detect attempt for the cue: the frame and what was found in it.</summary>
public sealed class CueDetectionUpdate
{
    public CueDetectionUpdate(ScreenCaptureOutcome capture, CueDetectionResult? detection)
    {
        Capture = capture ?? throw new ArgumentNullException(nameof(capture));
        Detection = detection;
    }

    public ScreenCaptureOutcome Capture { get; }

    /// <summary>Null whenever no frame was captured: no capture means no detection was attempted.</summary>
    public CueDetectionResult? Detection { get; }

    /// <summary>True only when the cue ball was confirmed in this frame.</summary>
    public bool HasCue => Detection?.HasCueBall == true;

    public string Describe()
    {
        var capture = Capture.Describe();
        var detection = Detection?.Describe() ?? "not detected";

        return string.Format(CultureInfo.InvariantCulture, "{0} | {1}", capture, detection);
    }
}

/// <summary>
/// Sequences screen capture and the Python cue detector, and refuses to detect when there is no
/// frame to detect in.
/// </summary>
/// <remarks>
/// <para>
/// Vision stays in Python; this class only orders the two calls and reports what happened. The cue
/// detector runs the ball detector itself (the cue ball is one of the detected balls), so no ball
/// detection happens here.
/// </para>
/// <para>
/// A capture failure returns no detection at all, which the panel must show as "no frame", never as
/// "no cue ball on the table".
/// </para>
/// </remarks>
public sealed class CueDetectionCoordinator
{
    private readonly IScreenCaptureService _capture;
    private readonly ICueDetectorClient _detector;
    private readonly ILogSink _log;

    public CueDetectionCoordinator(
        IScreenCaptureService capture,
        ICueDetectorClient detector,
        ILogSink log)
    {
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _detector = detector ?? throw new ArgumentNullException(nameof(detector));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    /// <param name="framePath">Where the capture writes its PNG (the caller owns cleanup).</param>
    public async Task<CueDetectionUpdate> RunAsync(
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
            _log.Info("Cue detection skipped: cancelled before the capture started.");
            return new CueDetectionUpdate(ScreenCaptureOutcome.Cancelled(), null);
        }

        _log.Info("Capturing the desktop for cue detection.", request.Describe());

        ScreenCaptureOutcome capture;
        try
        {
            capture = await _capture
                .CaptureAsync(request, framePath, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _log.Info("Cue detection cancelled during capture.");
            return new CueDetectionUpdate(ScreenCaptureOutcome.Cancelled(), null);
        }
        catch (Exception ex)
        {
            _log.Error("Screen capture threw; no cue detection is attempted.", ex);
            capture = ScreenCaptureOutcome.Failure(ScreenCaptureStatus.CaptureFailed, ex.Message);
        }

        _log.Info("Screen capture result.", capture.Describe());

        if (!capture.HasFrame)
        {
            // Nothing was captured, so nothing was examined: this is not "no cue".
            return new CueDetectionUpdate(capture, null);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            _log.Info("Cue detection skipped: cancelled after the capture.");
            return new CueDetectionUpdate(ScreenCaptureOutcome.Cancelled(capture.CapturedAt), null);
        }

        var detection = await _detector
            .DetectAsync(capture.FramePath!, capture.CapturedAt, cancellationToken)
            .ConfigureAwait(false);

        _log.Info("Cue detection result.", detection.Describe());

        return new CueDetectionUpdate(capture, detection);
    }
}
