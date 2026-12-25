using System;
using System.Collections.Generic;
using OverlayAssistant.Core.Geometry;
using OverlayAssistant.Core.Tracking;

namespace OverlayAssistant.Core.Tests;

/// <summary>
/// Projection of tracked balls from captured-frame pixels onto the overlay, and the rule that a
/// failure status is never projected as a ball.
/// </summary>
public static class TrackingOverlayGeometryTests
{
    private static readonly PhysicalRect FullFrame = new(0, 0, 1920, 1080);

    private static readonly PhysicalRect OverlayOnLeftMonitor = new(0, 0, 1920, 1080);

    public static void Run()
    {
        Scaling();
        RegionAndRadius();
        Refusals();
        Captions();
    }

    private static TrackedBall Ball(
        int id,
        double cx,
        double cy,
        double radius,
        TrackedBallState state = TrackedBallState.Active,
        bool observed = true) =>
        new(id, new PhysicalPoint(cx, cy), radius, state, 0.8, "white", 4, 0, 4, observed);

    private static BallTrackingResult Tracked(params TrackedBall[] tracks) =>
        BallTrackingResult.Create(
            BallTrackingStatus.Tracked,
            tracks,
            1,
            DateTimeOffset.UnixEpoch);

    private static void Scaling()
    {
        var result = Tracked(Ball(1, 100, 100, 8));

        var projected = TrackingOverlayGeometry.TryProject(
            result,
            null,
            FullFrame,
            640,
            480,
            OverlayOnLeftMonitor,
            1.0,
            out var balls,
            out var region,
            out var error);

        Check.True(projected, $"a tracked ball projects ({error})");
        Check.Equal(1, balls.Count, "one ball is projected");
        Check.Equal(0, region.Count, "no region is drawn when none was reported");
        Check.Close(300.0, balls[0].Centre.X, 0.001, "the x is scaled by the capture ratio");
        Check.Close(225.0, balls[0].Centre.Y, 0.001, "the y is scaled by the capture ratio");
        Check.Close(24.0, balls[0].Radius, 0.001, "the radius is scaled with the frame");
        Check.Equal(1, balls[0].TrackId, "the track id is carried to the drawable ball");
        Check.True(balls[0].Label.StartsWith("#1", StringComparison.Ordinal), "the label starts with the id");

        // DPI 2 means the overlay is twice as dense, so the same desktop point is half the DIPs.
        var hidpi = TrackingOverlayGeometry.TryProject(
            result,
            null,
            FullFrame,
            640,
            480,
            OverlayOnLeftMonitor,
            2.0,
            out var hidpiBalls,
            out _,
            out var hidpiError);

        Check.True(hidpi, $"a hidpi overlay projects ({hidpiError})");
        Check.Close(150.0, hidpiBalls[0].Centre.X, 0.001, "the DIP position is divided by the DPI scale");

        // An offset capture region maps into the desktop rectangle, not the whole screen.
        var offset = TrackingOverlayGeometry.TryProject(
            result,
            null,
            new PhysicalRect(960, 540, 960, 540),
            640,
            480,
            OverlayOnLeftMonitor,
            1.0,
            out var offsetBalls,
            out _,
            out var offsetError);

        Check.True(offset, $"an offset capture projects ({offsetError})");
        Check.Close(1110.0, offsetBalls[0].Centre.X, 0.001, "the capture origin is added before scaling");
        Check.Close(652.5, offsetBalls[0].Centre.Y, 0.001, "the capture origin is added before scaling");
    }

    private static void RegionAndRadius()
    {
        var region = new[]
        {
            new PhysicalPoint(0, 0),
            new PhysicalPoint(640, 0),
            new PhysicalPoint(640, 480),
            new PhysicalPoint(0, 480),
        };

        var result = Tracked(
            Ball(1, 10, 10, 1.0),
            Ball(2, 20, 20, 400.0),
            Ball(3, 30, 30, 8.0, TrackedBallState.Lost, observed: false));

        var projected = TrackingOverlayGeometry.TryProject(
            result,
            region,
            FullFrame,
            640,
            480,
            OverlayOnLeftMonitor,
            1.0,
            out var balls,
            out var projectedRegion,
            out var error);

        Check.True(projected, $"the batch projects ({error})");
        Check.Equal(3, balls.Count, "every track is projected, including the lost one");
        Check.Equal(4, projectedRegion.Count, "the playable region is projected");
        Check.Close(0.0, projectedRegion[0].X, 0.001, "the region corner is projected");
        Check.Close(1920.0, projectedRegion[2].X, 0.001, "the far region corner is projected");
        Check.Close(
            TrackingOverlayGeometry.MinDrawableRadiusDips,
            balls[0].Radius,
            0.001,
            "a tiny radius is clamped so the ball stays visible");
        Check.Close(
            TrackingOverlayGeometry.MaxDrawableRadiusDips,
            balls[1].Radius,
            0.001,
            "a huge radius is clamped so a bad detection cannot fill the screen");
        Check.Equal(TrackedBallState.Lost, balls[2].State, "the lost state is carried to the drawing");
        Check.False(balls[2].Observed, "an unobserved track is marked as predicted");
    }

    private static void Refusals()
    {
        var tracked = Tracked(Ball(1, 100, 100, 8));

        void Refused(
            BallTrackingResult? result,
            PhysicalRect captureBounds,
            int frameWidth,
            int frameHeight,
            PhysicalRect overlayBounds,
            string name)
        {
            var projected = TrackingOverlayGeometry.TryProject(
                result,
                null,
                captureBounds,
                frameWidth,
                frameHeight,
                overlayBounds,
                1.0,
                out var balls,
                out _,
                out var error);

            Check.False(projected, $"refused: {name}");
            Check.Equal(0, balls.Count, $"nothing is drawn for: {name}");
            Check.True(error.Length > 0, $"a reason is given for: {name}");
        }

        Refused(null, FullFrame, 640, 480, OverlayOnLeftMonitor, "a null result");
        Refused(
            BallTrackingResult.Create(
                BallTrackingStatus.NoTracks, Array.Empty<TrackedBall>(), 0, null),
            FullFrame,
            640,
            480,
            OverlayOnLeftMonitor,
            "no tracks");
        Refused(
            BallTrackingResult.Create(
                BallTrackingStatus.DetectionFailed,
                new[] { Ball(1, 100, 100, 8) },
                -1,
                null,
                error: "detection failed"),
            FullFrame,
            640,
            480,
            OverlayOnLeftMonitor,
            "a detection failure");
        Refused(
            BallTrackingResult.CreateFailure("tracker crashed"),
            FullFrame,
            640,
            480,
            OverlayOnLeftMonitor,
            "a tracker failure");
        Refused(tracked, PhysicalRect.Empty, 640, 480, OverlayOnLeftMonitor, "unknown capture bounds");
        Refused(tracked, FullFrame, 0, 480, OverlayOnLeftMonitor, "a frame without width");
        Refused(tracked, FullFrame, 640, 0, OverlayOnLeftMonitor, "a frame without height");
        Refused(tracked, FullFrame, 640, 480, PhysicalRect.Empty, "an unplaced overlay");
        Refused(
            tracked,
            new PhysicalRect(0, 0, double.PositiveInfinity, 1080),
            640,
            480,
            OverlayOnLeftMonitor,
            "non-finite capture bounds");

        Check.Throws<ArgumentNullException>(
            () => TrackingOverlayGeometry.DescribeCaption(null!),
            "a caption needs a result");
        Check.Throws<ArgumentOutOfRangeException>(
            () => new OverlayBall(Ball(1, 1, 1, 8), new PhysicalPoint(0, 0), 0.0),
            "a drawable radius must be positive");
    }

    private static void Captions()
    {
        var tracked = BallTrackingResult.Create(
            BallTrackingStatus.Tracked,
            new[]
            {
                Ball(1, 10, 10, 8),
                Ball(2, 20, 20, 8, TrackedBallState.Tentative),
                Ball(3, 30, 30, 8, TrackedBallState.Lost, observed: false),
            },
            2,
            DateTimeOffset.UnixEpoch);

        var caption = TrackingOverlayGeometry.DescribeCaption(tracked);
        Check.True(caption.Contains("3 ball(s) tracked", StringComparison.Ordinal), "the caption counts the tracks");
        Check.True(caption.Contains("1 active", StringComparison.Ordinal), "the caption counts active tracks");
        Check.True(caption.Contains("1 tentative", StringComparison.Ordinal), "the caption counts tentative tracks");
        Check.True(caption.Contains("1 lost", StringComparison.Ordinal), "the caption counts lost tracks");
        Check.False(
            caption.Contains("confirmed", StringComparison.OrdinalIgnoreCase),
            "the caption never claims a confirmation");

        var emptyCaption = TrackingOverlayGeometry.DescribeCaption(
            BallTrackingResult.Create(BallTrackingStatus.NoTracks, Array.Empty<TrackedBall>(), 0, null));
        Check.True(
            emptyCaption.Contains("No balls detected", StringComparison.Ordinal),
            "an analysed empty frame says so");

        var failedCaption = TrackingOverlayGeometry.DescribeCaption(
            BallTrackingResult.CreateFailure("tracker crashed"));
        Check.True(
            failedCaption.Contains("failed", StringComparison.Ordinal),
            "a failure is not described as an empty table");
        Check.False(
            failedCaption.Contains("No balls", StringComparison.Ordinal),
            "a failure never reads as 'no balls'");
    }
}
