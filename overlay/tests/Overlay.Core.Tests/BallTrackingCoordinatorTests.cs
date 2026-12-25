using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OverlayAssistant.Core.Capture;
using OverlayAssistant.Core.Diagnostics;
using OverlayAssistant.Core.Geometry;
using OverlayAssistant.Core.Tracking;

namespace OverlayAssistant.Core.Tests;

/// <summary>
/// Sequencing rules: capture feeds detection, detection feeds the payload session, the session
/// feeds the tracker - and no step is allowed to turn a failure into "no balls".
/// </summary>
public static class BallTrackingCoordinatorTests
{
    private static readonly PhysicalRect Monitor = new(0, 0, 1920, 1080);

    private static readonly DateTimeOffset CapturedAt =
        new(2026, 12, 25, 12, 0, 0, 250, TimeSpan.Zero);

    public static void Run()
    {
        SessionBasics();
        CaptureFailures();
        DetectionFailures();
        SessionGrowth();
        Descriptions();
    }

    private static ScreenCaptureOutcome Captured(string path) =>
        ScreenCaptureOutcome.Captured(path, Monitor, 1920, 1080, CapturedAt);

    private static BallDetectionResult Found(DateTimeOffset at) =>
        BallDetectionResult.CreateBallsFound(
            new[] { new DetectedBall(new PhysicalPoint(100, 120), 8.0, 0.9, "white") },
            0.9,
            null,
            at,
            at,
            BallPayloads.TwoBalls);

    private static BallTrackingResult Tracked(int frameIndex = 0) =>
        BallTrackingResult.Create(
            BallTrackingStatus.Tracked,
            new[]
            {
                new TrackedBall(
                    1,
                    new PhysicalPoint(100, 120),
                    8.0,
                    TrackedBallState.Active,
                    0.9,
                    "white",
                    3,
                    0,
                    3,
                    true),
            },
            frameIndex,
            CapturedAt);

    private static BallTrackingCoordinator Build(
        Func<ScreenCaptureRequest, string, ScreenCaptureOutcome> capture,
        Func<string, BallDetectionResult>? detection,
        Func<IReadOnlyList<string>, BallTrackingResult>? tracker,
        out FakeScreenCapture captureFake,
        out FakeBallDetector detectorFake,
        out FakeBallTracker trackerFake,
        TrackingSession? session = null,
        ILogSink? log = null)
    {
        captureFake = new FakeScreenCapture(capture);
        detectorFake = new FakeBallDetector(detection ?? (_ => Found(CapturedAt)));
        trackerFake = new FakeBallTracker(tracker ?? (_ => Tracked()));

        return new BallTrackingCoordinator(
            captureFake,
            detectorFake,
            trackerFake,
            session ?? new TrackingSession(),
            log ?? new InMemoryLogSink());
    }

    private static void SessionBasics()
    {
        var session = new TrackingSession(3);
        Check.True(session.IsEmpty, "a new session is empty");
        Check.Equal(TrackingSessionAppend.Appended, session.Append(BallPayloads.TwoBalls),
            "the first payload is appended");
        Check.Equal(1, session.Count, "the session counts its payloads");
        Check.Equal(BallPayloads.TwoBalls, session.Payloads[0], "payloads are kept in order");

        session.Append(BallPayloads.NoBalls);
        session.Append(BallPayloads.NoTable);
        Check.True(session.IsFull, "the session reports being full");

        Check.Equal(
            TrackingSessionAppend.Restarted,
            session.Append(BallPayloads.TwoBalls),
            "a full session reports the restart instead of silently renumbering");
        Check.Equal(1, session.Count, "a restarted session keeps only the newest payload");

        session.Reset();
        Check.True(session.IsEmpty, "reset empties the session");
        Check.Throws<ArgumentException>(() => session.Append("  "), "a blank payload is refused");
        Check.Throws<ArgumentOutOfRangeException>(
            () => new TrackingSession(0), "a session needs room for at least one payload");
        Check.True(session.Describe().Contains("0/3", StringComparison.Ordinal),
            "the description reports the fill level");
    }

    private static void CaptureFailures()
    {
        var coordinator = Build(
            (_, _) => ScreenCaptureOutcome.Failure(ScreenCaptureStatus.CaptureFailed, "no desktop"),
            null,
            null,
            out var capture,
            out var detector,
            out var tracker);

        var update = coordinator
            .RunAsync(ScreenCaptureRequest.PrimaryMonitor(), "/tmp/frame.png", CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        Check.Equal(1, capture.CaptureCalls, "the capture is attempted once");
        Check.Equal(0, detector.DetectCalls, "no detection is attempted without a frame");
        Check.Equal(0, tracker.Calls, "no tracker run happens without a frame");
        Check.Null(update.Detection, "no detection result is invented");
        Check.Null(update.Tracking, "no tracking result is invented");
        Check.False(update.HasTracks, "a capture failure has no tracks");
        Check.True(
            update.Describe().Contains("no detection attempted", StringComparison.Ordinal),
            "the description says nothing was attempted");
        Check.Equal(0, coordinator.Session.Count, "a capture failure does not enter the session");

        // A cancelled request never reaches the capture.
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelled = Build(
                (_, _) => Captured("/tmp/frame.png"),
                null,
                null,
                out var cancelledCapture,
                out var cancelledDetector,
                out _)
            .RunAsync(ScreenCaptureRequest.PrimaryMonitor(), "/tmp/frame.png", cancellation.Token)
            .GetAwaiter()
            .GetResult();

        Check.Equal(0, cancelledCapture.CaptureCalls, "a cancelled request does not capture");
        Check.Equal(0, cancelledDetector.DetectCalls, "a cancelled request does not detect");
        Check.Null(cancelled.Tracking, "a cancelled request reports no tracking");
        Check.Equal(ScreenCaptureStatus.Cancelled, cancelled.Capture.Status, "the capture is cancelled");

        // A capture that throws is a failure, not an exception escaping the coordinator.
        var throwing = Build(
                (_, _) => throw new InvalidOperationException("gdi exploded"),
                null,
                null,
                out _,
                out var throwingDetector,
                out _)
            .RunAsync(ScreenCaptureRequest.PrimaryMonitor(), "/tmp/frame.png", CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        Check.Equal(0, throwingDetector.DetectCalls, "a throwing capture does not reach detection");
        Check.Null(throwing.Detection, "a throwing capture produces no detection");
        Check.True(
            throwing.Capture.Error is { Length: > 0 },
            "the capture error is reported");
    }

    private static void DetectionFailures()
    {
        // A clean negative frame still enters the session and reaches the tracker.
        var clean = Build(
            (_, path) => Captured(path),
            _ => BallDetectionResult.CreateNoBalls(0.8, null, CapturedAt, CapturedAt, "empty", BallPayloads.NoBalls),
            _ => BallTrackingResult.Create(
                BallTrackingStatus.NoTracks, Array.Empty<TrackedBall>(), 0, CapturedAt),
            out _,
            out _,
            out var cleanTracker);

        var cleanUpdate = clean
            .RunAsync(ScreenCaptureRequest.PrimaryMonitor(), "/tmp/frame.png", CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        Check.Equal(1, cleanTracker.Calls, "a negative frame is still tracked");
        Check.Equal(1, clean.Session.Count, "the negative payload enters the session");
        Check.Equal(BallTrackingStatus.NoTracks, cleanUpdate.Tracking!.Status, "the tracker answers no tracks");
        Check.False(cleanUpdate.HasTracks, "no tracks means nothing is drawn");

        // A detection failure with a payload must reach the tracker so ids are kept, not aged.
        var failed = Build(
            (_, path) => Captured(path),
            _ => BallDetectionResult.CreateFailure(
                BallDetectionStatus.ProcessingError, "detector exploded", BallPayloads.ProcessingError),
            _ => BallTrackingResult.Create(
                BallTrackingStatus.DetectionFailed,
                new[]
                {
                    new TrackedBall(1, new PhysicalPoint(5, 5), 4, TrackedBallState.Active, 0.5,
                        "white", 3, 0, 3, false),
                },
                -1,
                null,
                error: "detection reported 'processing_error'; tracks are kept unverified"),
            out _,
            out _,
            out var failedTracker);

        var failedUpdate = failed
            .RunAsync(ScreenCaptureRequest.PrimaryMonitor(), "/tmp/frame.png", CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        Check.Equal(1, failedTracker.Calls, "a failed detection with a payload is replayed to the tracker");
        Check.Equal(BallPayloads.ProcessingError, failedTracker.LastPayloads[0],
            "the failure payload is what the tracker reads");
        Check.Equal(
            BallTrackingStatus.DetectionFailed,
            failedUpdate.Tracking!.Status,
            "the tracker reports the detection failure");
        Check.False(failedUpdate.HasTracks, "a detection failure draws nothing new");
        Check.True(failedUpdate.Tracking.Tracks.Count == 1, "the kept id is still reported");

        // A shell-side detection failure has no payload: the tracker must not be asked at all.
        var noPayload = Build(
            (_, path) => Captured(path),
            _ => BallDetectionResult.CreateFailure(
                BallDetectionStatus.ProcessingError, "payload was rejected"),
            null,
            out _,
            out _,
            out var noPayloadTracker);

        var noPayloadUpdate = noPayload
            .RunAsync(ScreenCaptureRequest.PrimaryMonitor(), "/tmp/frame.png", CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        Check.Equal(0, noPayloadTracker.Calls, "the tracker is not asked without a payload");
        Check.Equal(0, noPayload.Session.Count, "an unreadable payload is not stored");
        Check.Equal(
            BallTrackingStatus.DetectionFailed,
            noPayloadUpdate.Tracking!.Status,
            "the update reports the detection failure, not no_tracks");
        Check.False(noPayloadUpdate.HasTracks, "the failure draws nothing");

        // A found frame reaches the tracker with exactly one payload.
        var found = Build(
            (_, path) => Captured(path),
            _ => Found(CapturedAt),
            _ => Tracked(),
            out _,
            out var foundDetector,
            out var foundTracker);

        var foundUpdate = found
            .RunAsync(ScreenCaptureRequest.PrimaryMonitor(), "/tmp/frame.png", CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        Check.Equal(1, foundDetector.DetectCalls, "the detector runs once per captured frame");
        Check.Equal("/tmp/frame.png", foundDetector.LastFramePath, "the detector gets the captured frame");
        Check.Equal(1, foundTracker.Calls, "the tracker runs once per frame");
        Check.True(foundUpdate.HasTracks, "a tracked frame is drawable");
        Check.Equal(1, foundUpdate.Tracking!.Tracks.Count, "the track is carried through");
    }

    private static void SessionGrowth()
    {
        var session = new TrackingSession(2);
        var coordinator = Build(
            (_, path) => Captured(path),
            _ => Found(CapturedAt),
            _ => Tracked(),
            out _,
            out _,
            out var tracker,
            session);

        var first = coordinator
            .RunAsync(ScreenCaptureRequest.PrimaryMonitor(), "/tmp/a.png", CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        Check.False(first.SessionRestarted, "the first frame does not restart the session");
        Check.Equal(1, tracker.LastPayloads.Count, "the tracker replays the whole prefix");

        coordinator
            .RunAsync(ScreenCaptureRequest.PrimaryMonitor(), "/tmp/b.png", CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        Check.Equal(2, tracker.LastPayloads.Count, "the prefix grows by one frame");

        var third = coordinator
            .RunAsync(ScreenCaptureRequest.PrimaryMonitor(), "/tmp/c.png", CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        Check.True(third.SessionRestarted, "a full session reports the restart");
        Check.Equal(1, tracker.LastPayloads.Count, "after a restart the tracker replays one frame");
        Check.Equal(1, coordinator.Session.Count, "the session restarted from the newest frame");

        coordinator.Reset();
        Check.Equal(0, coordinator.Session.Count, "reset clears the replay prefix");
        Check.Equal(0, coordinator.Payloads.Count, "the payload view is empty after reset");

        Check.Throws<ArgumentException>(
            () => coordinator
                .RunAsync(ScreenCaptureRequest.PrimaryMonitor(), "  ", CancellationToken.None)
                .GetAwaiter()
                .GetResult(),
            "a blank frame path is refused");
        Check.Throws<ArgumentNullException>(
            () => coordinator
                .RunAsync(null!, "/tmp/frame.png", CancellationToken.None)
                .GetAwaiter()
                .GetResult(),
            "a null request is refused");
    }

    private static void Descriptions()
    {
        var update = new BallTrackingUpdate(
            Captured("/tmp/frame.png"),
            Found(CapturedAt),
            Tracked());

        var text = update.Describe();
        Check.True(text.Contains("captured", StringComparison.Ordinal), "the description names the capture");
        Check.True(text.Contains("balls found", StringComparison.Ordinal), "the description names the detection");
        Check.True(text.Contains("tracked", StringComparison.Ordinal), "the description names the tracking");

        var empty = new BallTrackingUpdate(
            ScreenCaptureOutcome.Failure(ScreenCaptureStatus.CaptureFailed, "no desktop"),
            null,
            null);
        Check.True(
            empty.Describe().Contains("not tracked", StringComparison.Ordinal),
            "a capture failure says the frame was not tracked");

        Check.Throws<ArgumentNullException>(
            () => new BallTrackingUpdate(null!, null, null),
            "an update needs a capture outcome");
    }
}
