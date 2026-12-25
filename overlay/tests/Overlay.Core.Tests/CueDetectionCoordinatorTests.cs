using System;
using System.IO;
using System.Threading;
using OverlayAssistant.Core.Capture;
using OverlayAssistant.Core.Cue;
using OverlayAssistant.Core.Diagnostics;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Tests;

/// <summary>
/// The cue coordinator: capture then detect, and the rule that a frame that was never captured is
/// never reported as "no cue ball".
/// </summary>
public static class CueDetectionCoordinatorTests
{
    private static readonly PhysicalRect Monitor = new(0, 0, 1920, 1080);

    public static void Run()
    {
        Detects();
        CaptureFailure();
        CaptureThrows();
        CancelledBeforeCapture();
        CaptureWithoutFrame();
    }

    private static CueDetectionResult DetectedResult()
    {
        CueDetectionParser.TryParse(CuePayloads.Detected, out var result, out _);
        return result!;
    }

    private static ScreenCaptureOutcome Captured(string framePath) =>
        ScreenCaptureOutcome.Captured(
            framePath, Monitor, 640, 480, new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero));

    private static CueDetectionUpdate Run(
        Func<ScreenCaptureRequest, string, ScreenCaptureOutcome> capture,
        out FakeCueDetector detector,
        CancellationToken token = default,
        string framePath = "frame.png")
    {
        var log = new InMemoryLogSink();
        var fakeCapture = new FakeScreenCapture(capture);
        detector = new FakeCueDetector(_ => DetectedResult());

        var coordinator = new CueDetectionCoordinator(fakeCapture, detector, log);
        return coordinator
            .RunAsync(ScreenCaptureRequest.PrimaryMonitor(), framePath, token)
            .GetAwaiter()
            .GetResult();
    }

    private static void Detects()
    {
        var framePath = Path.Combine(Path.GetTempPath(), "cue-frame.png");
        var update = Run((_, path) => Captured(path), out var detector, framePath: framePath);

        Check.True(update.Capture.HasFrame, "the capture produced a frame");
        Check.NotNull(update.Detection, "the frame was detected");
        Check.True(update.HasCue, "the cue ball is reported");
        Check.Equal(1, detector.DetectCalls, "the detector runs once");
        Check.Equal(framePath, detector.LastFramePath, "the captured frame is handed over");
        Check.Equal(new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero),
            detector.LastCapturedAt, "the capture timestamp is handed over");
        Check.True(update.Describe().Contains("cue", StringComparison.Ordinal),
            "the summary mentions the cue");
    }

    private static void CaptureFailure()
    {
        var update = Run(
            (_, _) => ScreenCaptureOutcome.Failure(ScreenCaptureStatus.CaptureFailed, "no screen"),
            out var detector);

        Check.False(update.Capture.HasFrame, "the capture failed");
        Check.Null(update.Detection, "no detection is attempted without a frame");
        Check.False(update.HasCue, "a failed capture claims no cue ball");
        Check.Equal(0, detector.DetectCalls, "the detector is not started");
        Check.True(update.Describe().Contains("not detected", StringComparison.Ordinal),
            "the summary says nothing was detected");
    }

    private static void CaptureThrows()
    {
        var update = Run(
            (_, _) => throw new InvalidOperationException("gdi exploded"), out var detector);

        Check.False(update.Capture.HasFrame, "a throwing capture produces no frame");
        Check.Null(update.Detection, "no detection is attempted after a throw");
        Check.Equal(0, detector.DetectCalls, "the detector is not started");
        Check.True(update.Describe().Contains("gdi exploded", StringComparison.Ordinal),
            "the capture error is reported");
    }

    private static void CancelledBeforeCapture()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var update = Run((_, path) => Captured(path), out var detector, cancellation.Token);

        Check.False(update.Capture.HasFrame, "a cancelled run captures nothing");
        Check.Null(update.Detection, "a cancelled run detects nothing");
        Check.Equal(0, detector.DetectCalls, "the detector is not started");
        Check.True(update.Detection is null, "a cancelled run is never reported as no cue");
    }

    private static void CaptureWithoutFrame()
    {
        var update = Run((_, _) => ScreenCaptureOutcome.Cancelled(), out var detector);

        Check.Null(update.Detection, "a cancelled capture produces no detection");
        Check.Equal(0, detector.DetectCalls, "the detector is not started");
    }
}
