using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using OverlayAssistant.Core.Capture;
using OverlayAssistant.Core.Diagnostics;

namespace OverlayAssistant.Core.Tracking;

/// <summary>One capture-detect-track attempt: the frame, the balls found in it and the tracks.</summary>
public sealed class BallTrackingUpdate
{
    public BallTrackingUpdate(
        ScreenCaptureOutcome capture,
        BallDetectionResult? detection,
        BallTrackingResult? tracking,
        bool sessionRestarted = false)
    {
        Capture = capture ?? throw new ArgumentNullException(nameof(capture));
        Detection = detection;
        Tracking = tracking;
        SessionRestarted = sessionRestarted;
    }

    public ScreenCaptureOutcome Capture { get; }

    /// <summary>Null whenever the capture produced no frame: no capture means no detection.</summary>
    public BallDetectionResult? Detection { get; }

    /// <summary>Null when the tracker was not run, so an empty overlay is never implied.</summary>
    public BallTrackingResult? Tracking { get; }

    /// <summary>True when the session hit its cap, so track ids restart at 1 from this frame.</summary>
    public bool SessionRestarted { get; }

    /// <summary>True only when the tracker returned at least one live track.</summary>
    public bool HasTracks => Tracking?.HasTracks == true;

    public string Describe()
    {
        var capture = Capture.Describe();
        var detection = Detection?.Describe() ?? "no detection attempted";
        var tracking = Tracking?.Describe() ?? "not tracked";

        return string.Format(
            CultureInfo.InvariantCulture,
            "{0} | {1} | {2}",
            capture,
            detection,
            tracking);
    }
}

/// <summary>
/// Sequences the four independent pieces - screen capture, ball detection, the payload session and
/// the tracker - and refuses to run a step when the one before it produced nothing usable.
/// </summary>
/// <remarks>
/// <para>
/// A capture failure returns no detection and no tracking. A detection failure is still appended to
/// the session when the detector produced a payload, because the tracker reads that payload as
/// "this frame says nothing about the balls" and keeps the ids alive instead of ageing them out.
/// </para>
/// <para>
/// Vision and association stay in Python; this class only orders calls and reports what happened.
/// </para>
/// </remarks>
public sealed class BallTrackingCoordinator
{
    private readonly IScreenCaptureService _capture;
    private readonly IBallDetectorClient _detector;
    private readonly IBallTrackerClient _tracker;
    private readonly TrackingSession _session;
    private readonly ILogSink _log;

    public BallTrackingCoordinator(
        IScreenCaptureService capture,
        IBallDetectorClient detector,
        IBallTrackerClient tracker,
        TrackingSession session,
        ILogSink log)
    {
        _capture = capture ?? throw new ArgumentNullException(nameof(capture));
        _detector = detector ?? throw new ArgumentNullException(nameof(detector));
        _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public TrackingSession Session => _session;

    /// <param name="framePath">Where the capture writes its PNG (the caller owns cleanup).</param>
    public async Task<BallTrackingUpdate> RunAsync(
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
            _log.Info("Ball tracking skipped: cancelled before the capture started.");
            return new BallTrackingUpdate(ScreenCaptureOutcome.Cancelled(), null, null);
        }

        _log.Info("Capturing the desktop for ball tracking.", request.Describe());

        ScreenCaptureOutcome capture;
        try
        {
            capture = await _capture
                .CaptureAsync(request, framePath, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _log.Info("Ball tracking cancelled during capture.");
            return new BallTrackingUpdate(ScreenCaptureOutcome.Cancelled(), null, null);
        }
        catch (Exception ex)
        {
            _log.Error("Screen capture threw; no ball detection is attempted.", ex);
            capture = ScreenCaptureOutcome.Failure(ScreenCaptureStatus.CaptureFailed, ex.Message);
        }

        _log.Info("Screen capture result.", capture.Describe());

        if (!capture.HasFrame)
        {
            // No frame means the balls were never examined; the previous ids stay untouched.
            return new BallTrackingUpdate(capture, null, null);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            _log.Info("Ball tracking skipped: cancelled after the capture.");
            return new BallTrackingUpdate(
                ScreenCaptureOutcome.Cancelled(capture.CapturedAt), null, null);
        }

        var detection = await _detector
            .DetectAsync(capture.FramePath!, capture.CapturedAt, cancellationToken)
            .ConfigureAwait(false);

        _log.Info("Ball detection result.", detection.Describe());

        var restarted = false;

        if (detection.IsUsableByTracker)
        {
            restarted = _session.Append(detection.Payload!) == TrackingSessionAppend.Restarted;
            if (restarted)
            {
                _log.Warn(
                    "Ball tracking session restarted.",
                    $"{_session.Describe()} Track ids start again at 1.");
            }
        }
        else
        {
            _log.Warn(
                "The detection payload cannot be replayed into the tracker.",
                "Track ids are kept as they were; this frame is not counted as a miss.");
        }

        if (_session.IsEmpty)
        {
            // Nothing the tracker could read: report the detection failure instead of asking the
            // tracker, because an empty payload list would come back as "invalid input".
            return new BallTrackingUpdate(
                capture,
                detection,
                BallTrackingResult.Create(
                    BallTrackingStatus.DetectionFailed,
                    Array.Empty<TrackedBall>(),
                    -1,
                    null,
                    error: detection.IsError
                        ? detection.Describe()
                        : "No detection payload was produced for this frame."));
        }

        var tracking = await _tracker
            .TrackAsync(_session.Payloads, cancellationToken)
            .ConfigureAwait(false);

        _log.Info("Ball tracking result.", tracking.Describe());

        return new BallTrackingUpdate(capture, detection, tracking, restarted);
    }

    /// <summary>Forgets the tracked history; the next update starts at id 1.</summary>
    public void Reset()
    {
        _session.Reset();
        _log.Info("Ball tracking session cleared.");
    }

    /// <summary>The payloads currently replayed on every update (oldest first).</summary>
    public IReadOnlyList<string> Payloads => _session.Payloads;
}
