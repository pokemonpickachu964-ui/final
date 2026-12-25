using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using OverlayAssistant.Core.Capture;
using OverlayAssistant.Core.Detection;
using OverlayAssistant.Core.Diagnostics;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Tests;

public static class TableDetectionCoordinatorTests
{
    private static readonly PhysicalRect Monitor = new(0, 0, 1920, 1080);

    public static void Run()
    {
        CaptureFailureStopsDetection();
        Cancellation();
        Success();
        NotFound();
        ErrorResults();
    }

    private static (TableDetectionCoordinator Coordinator, FakeScreenCapture Capture, FakeDetectorClient Detector, InMemoryLogSink Log)
        Build(Func<ScreenCaptureRequest, string, ScreenCaptureOutcome> captureHandler,
              Func<string, TableDetectionResult> detectorHandler)
    {
        var log = new InMemoryLogSink();
        var capture = new FakeScreenCapture(captureHandler);
        var detector = new FakeDetectorClient(detectorHandler);
        return (new TableDetectionCoordinator(capture, detector, log), capture, detector, log);
    }

    private static ScreenCaptureOutcome SuccessfulCapture(string path) =>
        ScreenCaptureOutcome.Captured(path, Monitor, 1920, 1080, DateTimeOffset.UtcNow);

    private static void CaptureFailureStopsDetection()
    {
        var (coordinator, capture, detector, _) = Build(
            (_, _) => ScreenCaptureOutcome.Failure(ScreenCaptureStatus.CaptureFailed, "BitBlt failed"),
            _ => throw new InvalidOperationException("detection must not run without a frame"));

        var frame = Path.Combine(Path.GetTempPath(), "coordinator-" + Guid.NewGuid().ToString("N") + ".png");
        var run = coordinator
            .RunAsync(ScreenCaptureRequest.PrimaryMonitor(), frame, CancellationToken.None)
            .GetAwaiter().GetResult();

        Check.Equal(1, capture.CaptureCalls, "the capture ran once");
        Check.Equal(0, detector.DetectCalls, "detection is not attempted when the capture failed");
        Check.Null(run.Detection, "a failed capture yields no detection result");
        Check.False(run.Detected, "a failed capture is not a detection");
        Check.Equal(ScreenCaptureStatus.CaptureFailed, run.Capture.Status, "the capture status is preserved");
        Check.True(run.Describe().Contains("no detection attempted", StringComparison.Ordinal), "describe says no detection ran");

        // A throwing capture is contained, not propagated.
        var (throwing, _, throwingDetector, _) = Build(
            (_, _) => throw new InvalidOperationException("GDI exploded"),
            _ => throw new InvalidOperationException("detection must not run"));

        var thrownRun = throwing
            .RunAsync(ScreenCaptureRequest.PrimaryMonitor(), frame, CancellationToken.None)
            .GetAwaiter().GetResult();

        Check.Equal(ScreenCaptureStatus.CaptureFailed, thrownRun.Capture.Status, "a throwing capture becomes a capture failure");
        Check.True(
            thrownRun.Capture.Error is { Length: > 0 } && thrownRun.Capture.Error!.Contains("GDI exploded", StringComparison.Ordinal),
            "the exception message is kept");
        Check.Equal(0, throwingDetector.DetectCalls, "no detection runs after a capture exception");
        Check.Null(thrownRun.Detection, "no detection result after a capture exception");
    }

    private static void Cancellation()
    {
        var (coordinator, capture, detector, _) = Build(
            (_, path) => SuccessfulCapture(path),
            _ => TableDetectionResult.CreateNotFound(0.1, null, DateTimeOffset.UtcNow, "nothing"));

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        var frame = Path.Combine(Path.GetTempPath(), "coordinator-" + Guid.NewGuid().ToString("N") + ".png");
        var run = coordinator
            .RunAsync(ScreenCaptureRequest.PrimaryMonitor(), frame, cancelled.Token)
            .GetAwaiter().GetResult();

        Check.Equal(ScreenCaptureStatus.Cancelled, run.Capture.Status, "a pre-cancelled run reports cancellation");
        Check.Equal(0, capture.CaptureCalls, "no capture starts when already cancelled");
        Check.Equal(0, detector.DetectCalls, "no detection starts when already cancelled");
        Check.Null(run.Detection, "a cancelled run has no detection result");

        // A cancelled capture service (its own outcome) also stops the pipeline.
        var (cancelledCapture, _, cancelledDetector, _) = Build(
            (_, _) => ScreenCaptureOutcome.Cancelled(),
            _ => throw new InvalidOperationException("detection must not run after cancellation"));

        var cancelledRun = cancelledCapture
            .RunAsync(ScreenCaptureRequest.PrimaryMonitor(), frame, CancellationToken.None)
            .GetAwaiter().GetResult();

        Check.Equal(ScreenCaptureStatus.Cancelled, cancelledRun.Capture.Status, "the cancelled status is preserved");
        Check.Equal(0, cancelledDetector.DetectCalls, "no detection runs after a cancelled capture");
        Check.Null(cancelledRun.Detection, "a cancelled capture yields no detection");
    }

    private static void Success()
    {
        var corners = new List<PhysicalPoint>
        {
            new(120, 100), new(1740, 100), new(1740, 980), new(120, 980),
        };

        string? detectorFrame = null;

        var (coordinator, _, _, log) = Build(
            (request, path) =>
            {
                Check.Equal(CaptureTargetKind.PrimaryMonitor, request.Kind, "the primary monitor request is passed through");
                File.WriteAllBytes(path, new byte[] { 1, 2, 3 });
                return ScreenCaptureOutcome.Captured(path, Monitor, 1920, 1080, DateTimeOffset.UtcNow);
            },
            path =>
            {
                detectorFrame = path;
                return TableDetectionResult.CreateFound(0.91, corners, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
            });

        var frame = Path.Combine(Path.GetTempPath(), "coordinator-" + Guid.NewGuid().ToString("N") + ".png");

        try
        {
            var run = coordinator
                .RunAsync(ScreenCaptureRequest.PrimaryMonitor(), frame, CancellationToken.None)
                .GetAwaiter().GetResult();

            Check.True(run.Capture.HasFrame, "the capture produced a frame");
            Check.NotNull(run.Detection, "the detection result is attached");
            Check.True(run.Detected, "a found detection marks the run as detected");
            Check.Equal(TableDetectionStatus.Found, run.Detection!.Status, "the found status is preserved");
            Check.Equal(4, run.Detection.Boundary.Count, "the boundary survives the pipeline");
            Check.Equal(frame, detectorFrame, "the detector receives the captured frame path");
            Check.True(run.Describe().Contains("found", StringComparison.Ordinal), "describe reports the detection");
            Check.True(log.Contains(LogLevel.Info, "Capturing the desktop"), "the capture step is logged");
            Check.True(log.Contains(LogLevel.Info, "Table detection result"), "the detection step is logged");
        }
        finally
        {
            if (File.Exists(frame))
            {
                File.Delete(frame);
            }
        }
    }

    private static void NotFound()
    {
        var (coordinator, _, _, _) = Build(
            (_, path) => SuccessfulCapture(path),
            _ => TableDetectionResult.CreateNotFound(0.32, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "no table"));

        var frame = Path.Combine(Path.GetTempPath(), "coordinator-" + Guid.NewGuid().ToString("N") + ".png");
        var run = coordinator
            .RunAsync(ScreenCaptureRequest.ForRegion(Monitor), frame, CancellationToken.None)
            .GetAwaiter().GetResult();

        Check.Equal(TableDetectionStatus.NotFound, run.Detection!.Status, "not-found is carried through");
        Check.False(run.Detected, "a not-found run is not detected");
        Check.Equal(0, run.Detection.Boundary.Count, "no boundary is invented");
    }

    private static void ErrorResults()
    {
        var (coordinator, _, _, _) = Build(
            (_, path) => SuccessfulCapture(path),
            _ => TableDetectionResult.CreateFailure(TableDetectionStatus.ProcessingError, "interpreter missing"));

        var frame = Path.Combine(Path.GetTempPath(), "coordinator-" + Guid.NewGuid().ToString("N") + ".png");
        var run = coordinator
            .RunAsync(ScreenCaptureRequest.PrimaryMonitor(), frame, CancellationToken.None)
            .GetAwaiter().GetResult();

        Check.False(run.Detected, "a processing error is not a detection");
        Check.True(run.Detection!.IsError, "the error status is preserved");
        Check.Equal(0, run.Detection.Boundary.Count, "an error carries no boundary");

        Check.Throws<ArgumentNullException>(
            () => new TableDetectionRun(null!, null),
            "a run always needs a capture outcome");

        Check.Throws<ArgumentNullException>(
            () => coordinator.RunAsync(null!, frame, CancellationToken.None).GetAwaiter().GetResult(),
            "a null request is a programming error");
        Check.Throws<ArgumentException>(
            () => coordinator.RunAsync(ScreenCaptureRequest.PrimaryMonitor(), " ", CancellationToken.None).GetAwaiter().GetResult(),
            "a blank frame path is a programming error");
    }
}
