using System;
using System.Collections.Generic;
using OverlayAssistant.Core.Capture;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Tests;

public static class CaptureRegionResolverTests
{
    private static readonly PhysicalRect Primary = new(0, 0, 1920, 1080);

    private static readonly PhysicalRect Secondary = new(-1920, 0, 1920, 1080);

    private static IReadOnlyList<PhysicalRect> Monitors => new[] { Primary, Secondary };

    public static void Run()
    {
        MonitorSelection();
        RegionValidation();
        Clipping();
        LayoutChanges();
        OutcomeInvariants();
    }

    private static void MonitorSelection()
    {
        Check.True(
            CaptureRegionResolver.TryResolve(ScreenCaptureRequest.PrimaryMonitor(), Monitors, out var primary, out var primaryError),
            $"the primary monitor resolves (error: {primaryError})");
        Check.Equal(Primary, primary, "the first monitor is treated as the primary display");

        Check.True(
            CaptureRegionResolver.TryResolve(ScreenCaptureRequest.ForMonitor(1), Monitors, out var secondary, out _),
            "the secondary monitor resolves");
        Check.Equal(Secondary, secondary, "the requested monitor index is used, including negative origins");

        Check.False(
            CaptureRegionResolver.TryResolve(ScreenCaptureRequest.ForMonitor(4), Monitors, out _, out var missingError),
            "a monitor index that does not exist is rejected");
        Check.True(missingError.Contains("does not exist", StringComparison.Ordinal), "the missing-monitor error explains itself");

        Check.False(
            CaptureRegionResolver.TryResolve(ScreenCaptureRequest.PrimaryMonitor(), Array.Empty<PhysicalRect>(), out _, out var noneError),
            "no displays is an error, not an empty capture");
        Check.True(noneError.Length > 0, "the no-display error has a message");

        Check.False(
            CaptureRegionResolver.TryResolve(ScreenCaptureRequest.PrimaryMonitor(), null!, out _, out _),
            "a null monitor list is rejected");

        Check.Throws<ArgumentOutOfRangeException>(
            () => ScreenCaptureRequest.ForMonitor(-1),
            "a negative monitor index cannot be constructed");
    }

    private static void RegionValidation()
    {
        var inside = new PhysicalRect(100, 200, 640, 480);
        Check.True(
            CaptureRegionResolver.TryResolve(ScreenCaptureRequest.ForRegion(inside), Monitors, out var resolved, out _),
            "a region inside a display resolves");
        Check.Equal(inside, resolved, "the requested region is kept");

        Check.False(
            CaptureRegionResolver.TryResolve(ScreenCaptureRequest.ForRegion(PhysicalRect.Empty), Monitors, out _, out var emptyError),
            "an empty region is rejected");
        Check.True(emptyError.Length > 0, "the empty-region error has a message");

        Check.False(
            CaptureRegionResolver.TryResolve(ScreenCaptureRequest.ForRegion(new PhysicalRect(10, 10, 40, 40)), Monitors, out _, out var smallError),
            "a region below the minimum size is rejected");
        Check.True(
            smallError.Contains("at least", StringComparison.OrdinalIgnoreCase),
            "the too-small error states the minimum");

        Check.False(
            CaptureRegionResolver.TryResolve(
                ScreenCaptureRequest.ForRegion(new PhysicalRect(9000, 9000, 400, 400)), Monitors, out _, out var offScreenError),
            "a region outside every display is rejected");
        Check.True(
            offScreenError.Contains("overlap", StringComparison.OrdinalIgnoreCase),
            "the off-screen error mentions the missing overlap");

        Check.False(
            CaptureRegionResolver.TryResolve(
                ScreenCaptureRequest.ForRegion(new PhysicalRect(0, 0, CaptureRegionResolver.MaxCapturePixels + 10, 400)),
                Monitors,
                out _,
                out var hugeError),
            "an absurdly large region is rejected");
        Check.True(hugeError.Contains("limit", StringComparison.OrdinalIgnoreCase), "the oversize error mentions the limit");

        var rounded = CaptureRegionResolver.TryResolve(
            ScreenCaptureRequest.ForRegion(new PhysicalRect(10.4, 20.6, 300.5, 200.4)),
            Monitors,
            out var fractional,
            out _);

        Check.True(rounded, "fractional region coordinates resolve");
        Check.Close(10, fractional.X, 1e-9, "the region origin is rounded to whole pixels");
        Check.Close(301, fractional.Width, 1e-9, "the region width is rounded to whole pixels");
    }

    private static void Clipping()
    {
        var spanning = new PhysicalRect(-500, 100, 3000, 800);
        Check.True(
            CaptureRegionResolver.TryClipToDisplays(spanning, Monitors, out var clipped),
            "a region spanning two monitors is clipped");
        Check.Close(-1920, clipped.X, 1e-9, "the clip starts at the left-most display");
        Check.Close(3840, clipped.Width, 1e-9, "the clip covers both displays");
        Check.Close(800, clipped.Height, 1e-9, "the clip keeps the requested height");

        Check.True(
            CaptureRegionResolver.TryClipToDisplays(Primary, Monitors, out var unchanged),
            "a region inside one display clips to itself");
        Check.Equal(Primary, unchanged, "clipping an on-screen region is a no-op");

        Check.False(
            CaptureRegionResolver.TryClipToDisplays(new PhysicalRect(9000, 9000, 400, 400), Monitors, out _),
            "a region outside every display cannot be clipped");
        Check.False(
            CaptureRegionResolver.TryClipToDisplays(PhysicalRect.Empty, Monitors, out _),
            "an empty region cannot be clipped");
    }

    private static void LayoutChanges()
    {
        Check.False(
            CaptureRegionResolver.IsDisplayLayoutChanged(Primary, Primary),
            "identical rectangles are not a layout change");
        Check.True(
            CaptureRegionResolver.IsDisplayLayoutChanged(Primary, new PhysicalRect(0, 0, 1280, 720)),
            "a resolution change is detected");
        Check.True(
            CaptureRegionResolver.IsDisplayLayoutChanged(Primary, Primary.Offset(1920, 0)),
            "a monitor move is detected");
        Check.False(
            CaptureRegionResolver.IsDisplayLayoutChanged(PhysicalRect.Empty, Primary),
            "an unresolved rectangle is not reported as a layout change");
    }

    private static void OutcomeInvariants()
    {
        var captured = ScreenCaptureOutcome.Captured("frame.png", Primary, 1920, 1080, DateTimeOffset.UtcNow);
        Check.True(captured.HasFrame, "a captured outcome has a frame");
        Check.Equal(ScreenCaptureStatus.Captured, captured.Status, "the captured status is set");
        Check.True(captured.Describe().Contains("1920x1080", StringComparison.Ordinal), "describe reports the pixel size");

        Check.Throws<ArgumentOutOfRangeException>(
            () => ScreenCaptureOutcome.Captured("frame.png", Primary, 0, 1080, DateTimeOffset.UtcNow),
            "a captured frame cannot have a zero width");
        Check.Throws<ArgumentException>(
            () => ScreenCaptureOutcome.Captured(" ", Primary, 1920, 1080, DateTimeOffset.UtcNow),
            "a captured frame needs a path");

        foreach (var status in new[]
                 {
                     ScreenCaptureStatus.Cancelled,
                     ScreenCaptureStatus.InvalidRequest,
                     ScreenCaptureStatus.DisplayChanged,
                     ScreenCaptureStatus.CaptureFailed,
                 })
        {
            var failure = ScreenCaptureOutcome.Failure(status, "reason");
            Check.False(failure.HasFrame, $"{status} never carries a frame");
            Check.Null(failure.FramePath, $"{status} has no frame path");
            Check.True(failure.Error is { Length: > 0 }, $"{status} keeps its reason");
        }

        Check.Throws<ArgumentOutOfRangeException>(
            () => ScreenCaptureOutcome.Failure(ScreenCaptureStatus.Captured, "nope"),
            "a failure outcome cannot claim the captured status");

        Check.Equal(ScreenCaptureStatus.Cancelled, ScreenCaptureOutcome.Cancelled().Status, "cancel has its own status");

        Check.Equal("primary monitor", ScreenCaptureRequest.PrimaryMonitor().Describe(), "the primary request describes itself");
        Check.Equal("monitor 2", ScreenCaptureRequest.ForMonitor(2).Describe(), "a monitor request describes itself");
        Check.True(
            ScreenCaptureRequest.ForRegion(Primary).Describe().Contains("region", StringComparison.Ordinal),
            "a region request describes itself");
    }
}
