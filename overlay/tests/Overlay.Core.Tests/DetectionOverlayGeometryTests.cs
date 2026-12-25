using System;
using System.Collections.Generic;
using OverlayAssistant.Core.Detection;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Tests;

public static class DetectionOverlayGeometryTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 6, 7, 8, 9, TimeSpan.Zero);

    private static TableDetectionResult Found(double x0 = 60, double y0 = 50, double x1 = 580, double y1 = 430) =>
        TableDetectionResult.CreateFound(
            0.88,
            new List<PhysicalPoint>
            {
                new(x0, y0), new(x1, y0), new(x1, y1), new(x0, y1),
            },
            Now,
            Now);

    public static void Run()
    {
        ExactProjection();
        DpiScaling();
        MonitorOffsets();
        PartialCapture();
        FrameScaling();
        Refusals();
        Captions();
        ResultInvariants();
    }

    private static void ExactProjection()
    {
        var overlay = new PhysicalRect(0, 0, 640, 480);
        var projected = DetectionOverlayGeometry.TryProject(
            Found(), overlay, 640, 480, overlay, 1.0, out var points, out var error);

        Check.True(projected, $"a found boundary projects at 100% DPI (error: {error})");
        Check.Equal(4, points.Count, "four corners are projected");
        Check.Close(60, points[0].X, 1e-9, "the top-left corner keeps its X");
        Check.Close(50, points[0].Y, 1e-9, "the top-left corner keeps its Y");
        Check.Close(580, points[2].X, 1e-9, "the bottom-right corner keeps its X");
        Check.Close(430, points[2].Y, 1e-9, "the bottom-right corner keeps its Y");
    }

    private static void DpiScaling()
    {
        var overlay = new PhysicalRect(0, 0, 2880, 1620);
        var projected = DetectionOverlayGeometry.TryProject(
            Found(), overlay, 2880, 1620, overlay, 1.5, out var points, out var error);

        Check.True(projected, $"a found boundary projects at 150% DPI (error: {error})");
        Check.Close(40, points[0].X, 1e-6, "physical pixels are divided by the DPI scale");
        Check.Close(100.0 / 3.0, points[0].Y, 1e-6, "the vertical scale matches");

        // A DPI scale of zero or nonsense must not produce NaN coordinates.
        var guarded = DetectionOverlayGeometry.TryProject(
            Found(), overlay, 2880, 1620, overlay, 0.0, out var guardedPoints, out _);
        Check.True(guarded, "an invalid DPI scale still projects");
        Check.Close(60, guardedPoints[0].X, 1e-9, "an invalid DPI scale falls back to 100%");
    }

    private static void MonitorOffsets()
    {
        var overlay = new PhysicalRect(-1920, 0, 1920, 1080);
        var projected = DetectionOverlayGeometry.TryProject(
            Found(), overlay, 1920, 1080, overlay, 1.0, out var points, out var error);

        Check.True(projected, $"a boundary on a negative-origin monitor projects (error: {error})");
        Check.Close(60, points[0].X, 1e-9, "the monitor origin cancels out");
    }

    private static void PartialCapture()
    {
        var capture = new PhysicalRect(100, 200, 640, 480);
        var overlay = new PhysicalRect(0, 0, 1920, 1080);

        var projected = DetectionOverlayGeometry.TryProject(
            Found(), capture, 640, 480, overlay, 1.0, out var points, out var error);

        Check.True(projected, $"a region capture projects onto a full-monitor overlay (error: {error})");
        Check.Close(160, points[0].X, 1e-9, "the capture origin is added to X");
        Check.Close(250, points[0].Y, 1e-9, "the capture origin is added to Y");
    }

    private static void FrameScaling()
    {
        // The capture rectangle is 1920x1080 but the frame was saved at 640x360.
        var capture = new PhysicalRect(0, 0, 1920, 1080);
        var projected = DetectionOverlayGeometry.TryProject(
            Found(64, 36, 576, 324), capture, 640, 360, capture, 1.0, out var points, out var error);

        Check.True(projected, $"a scaled frame projects (error: {error})");
        Check.Close(192, points[0].X, 1e-9, "frame pixels are scaled to desktop pixels (X)");
        Check.Close(108, points[0].Y, 1e-9, "frame pixels are scaled to desktop pixels (Y)");
        Check.Close(1728, points[2].X, 1e-9, "the far corner scales too");
    }

    private static void Refusals()
    {
        var overlay = new PhysicalRect(0, 0, 640, 480);

        Check.False(
            DetectionOverlayGeometry.TryProject(null, overlay, 640, 480, overlay, 1.0, out var nonePoints, out var noneError),
            "a missing result is not drawn");
        Check.Equal(0, nonePoints.Count, "a missing result projects no points");
        Check.True(noneError.Length > 0, "the refusal explains itself");

        var notFound = TableDetectionResult.CreateNotFound(0.3, Now, Now, "no table");
        Check.False(
            DetectionOverlayGeometry.TryProject(notFound, overlay, 640, 480, overlay, 1.0, out _, out var notFoundError),
            "a not-found result is never drawn");
        Check.True(notFoundError.Contains("not", StringComparison.OrdinalIgnoreCase), "the refusal names the status");

        var failure = TableDetectionResult.CreateFailure(TableDetectionStatus.ProcessingError, "boom");
        Check.False(
            DetectionOverlayGeometry.TryProject(failure, overlay, 640, 480, overlay, 1.0, out _, out _),
            "a processing-error result is never drawn");

        Check.False(
            DetectionOverlayGeometry.TryProject(Found(), PhysicalRect.Empty, 640, 480, overlay, 1.0, out _, out _),
            "an unknown capture rectangle is refused");
        Check.False(
            DetectionOverlayGeometry.TryProject(Found(), overlay, 0, 480, overlay, 1.0, out _, out _),
            "a frame without a pixel size is refused");
        Check.False(
            DetectionOverlayGeometry.TryProject(Found(), overlay, 640, 480, PhysicalRect.Empty, 1.0, out _, out _),
            "an unplaced overlay is refused");
    }

    private static void Captions()
    {
        var found = DetectionOverlayGeometry.DescribeCaption(Found());
        Check.True(found.Contains("0.88", StringComparison.Ordinal), "a found caption states the confidence");
        Check.True(found.Contains("boundary", StringComparison.OrdinalIgnoreCase), "a found caption names the boundary");

        var missing = DetectionOverlayGeometry.DescribeCaption(
            TableDetectionResult.CreateNotFound(0.2, Now, Now, "no table"));
        Check.Equal("No table detected", missing, "a failed detection has an explicit caption");

        Check.Throws<ArgumentNullException>(
            () => DetectionOverlayGeometry.DescribeCaption(null!),
            "a caption requires a result");
    }

    private static void ResultInvariants()
    {
        Check.Throws<ArgumentOutOfRangeException>(
            () => TableDetectionResult.CreateFound(1.2, new List<PhysicalPoint> { new(0, 0), new(1, 0), new(1, 1), new(0, 1) }, Now, Now),
            "confidence above 1 cannot be constructed");
        Check.Throws<ArgumentException>(
            () => TableDetectionResult.CreateFound(0.5, new List<PhysicalPoint> { new(0, 0), new(1, 1) }, Now, Now),
            "a boundary with two corners cannot be constructed");
        Check.Throws<ArgumentException>(
            () => TableDetectionResult.CreateFound(
                0.5,
                new List<PhysicalPoint> { new(double.NaN, 0), new(1, 0), new(1, 1), new(0, 1) },
                Now,
                Now),
            "a non-finite corner cannot be constructed");
        Check.Throws<ArgumentOutOfRangeException>(
            () => TableDetectionResult.CreateFailure(TableDetectionStatus.Found, "nope"),
            "a failure cannot use the found status");

        var found = Found();
        Check.True(found.Found, "a complete found result is drawable");
        Check.False(found.IsError, "a found result is not an error");
    }
}
