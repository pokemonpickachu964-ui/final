using System;
using System.Collections.Generic;
using System.Globalization;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Tracking;

/// <summary>One ball ready to be drawn on the overlay, in overlay DIPs.</summary>
public sealed class OverlayBall
{
    public OverlayBall(
        TrackedBall track,
        PhysicalPoint centre,
        double radius)
    {
        Track = track ?? throw new ArgumentNullException(nameof(track));

        if (double.IsNaN(radius) || double.IsInfinity(radius) || radius <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(radius), radius, "A drawable radius must be finite and positive.");
        }

        Centre = centre;
        Radius = radius;
    }

    /// <summary>The track this circle came from; the id and state are read from it.</summary>
    public TrackedBall Track { get; }

    public PhysicalPoint Centre { get; }

    /// <summary>Radius in overlay DIPs, already scaled from the captured frame.</summary>
    public double Radius { get; }

    public int TrackId => Track.TrackId;

    public TrackedBallState State => Track.State;

    /// <summary>True when the centre is a measurement; false means it is a prediction.</summary>
    public bool Observed => Track.Observed;

    /// <summary>Label drawn next to the circle.</summary>
    public string Label => Track.Describe();
}

/// <summary>
/// Projects tracked balls and the playable region from captured-frame pixels onto the overlay,
/// in DIPs.
/// </summary>
/// <remarks>
/// Same three coordinate spaces as <see cref="Detection.DetectionOverlayGeometry"/>: the frame, the
/// desktop and the overlay. The scaling is derived from the capture rectangle and the frame size,
/// never assumed, because the capture may be a scaled copy of the region.
/// </remarks>
public static class TrackingOverlayGeometry
{
    /// <summary>Smallest radius drawn, in DIPs, so a distant ball stays visible.</summary>
    public const double MinDrawableRadiusDips = 3.0;

    /// <summary>Largest radius drawn, in DIPs; a bogus detection cannot fill the screen.</summary>
    public const double MaxDrawableRadiusDips = 240.0;

    /// <summary>
    /// Projects the tracks of <paramref name="result"/> onto an overlay covering
    /// <paramref name="overlayBounds"/>. Returns false (and empty lists) for anything that must not
    /// be drawn, including every failure status.
    /// </summary>
    public static bool TryProject(
        BallTrackingResult? result,
        IReadOnlyList<PhysicalPoint>? regionBoundary,
        PhysicalRect captureBounds,
        int framePixelWidth,
        int framePixelHeight,
        PhysicalRect overlayBounds,
        double dpiScale,
        out IReadOnlyList<OverlayBall> balls,
        out IReadOnlyList<PhysicalPoint> projectedRegion,
        out string error)
    {
        balls = Array.Empty<OverlayBall>();
        projectedRegion = Array.Empty<PhysicalPoint>();
        error = string.Empty;

        if (result is null)
        {
            error = "There is no tracking result to draw.";
            return false;
        }

        if (!result.HasTracks)
        {
            error = string.Format(
                CultureInfo.InvariantCulture,
                "The tracking status is {0}; nothing is drawn as a ball.",
                BallTrackingParser.ToPayloadString(result.Status));
            return false;
        }

        if (captureBounds.IsEmpty)
        {
            error = "The captured rectangle is unknown, so the balls cannot be placed.";
            return false;
        }

        if (framePixelWidth <= 0 || framePixelHeight <= 0)
        {
            error = "The captured frame has no pixel size.";
            return false;
        }

        if (overlayBounds.IsEmpty)
        {
            error = "The overlay has not been placed on a monitor yet.";
            return false;
        }

        var scale = CoordinateMapper.NormalizeDpiScale(dpiScale);
        var scaleX = captureBounds.Width / framePixelWidth;
        var scaleY = captureBounds.Height / framePixelHeight;
        var radiusScale = Math.Min(scaleX, scaleY);

        var drawable = new List<OverlayBall>(result.Tracks.Count);

        foreach (var track in result.Tracks)
        {
            if (!TryProjectPoint(track.Centre, captureBounds, overlayBounds, scale, scaleX, scaleY,
                    out var centre, out error))
            {
                return false;
            }

            var radius = Math.Clamp(
                track.Radius * radiusScale / scale,
                MinDrawableRadiusDips,
                MaxDrawableRadiusDips);

            drawable.Add(new OverlayBall(track, centre, radius));
        }

        balls = drawable.AsReadOnly();

        if (regionBoundary is { Count: 4 })
        {
            var corners = new PhysicalPoint[4];
            for (var index = 0; index < 4; index++)
            {
                if (!TryProjectPoint(regionBoundary[index], captureBounds, overlayBounds, scale,
                        scaleX, scaleY, out var corner, out error))
                {
                    balls = Array.Empty<OverlayBall>();
                    return false;
                }

                corners[index] = corner;
            }

            projectedRegion = Array.AsReadOnly(corners);
        }

        return true;
    }

    /// <summary>Caption for the control panel and the overlay (never "confirmed" for a failure).</summary>
    public static string DescribeCaption(BallTrackingResult result)
    {
        if (result is null)
        {
            throw new ArgumentNullException(nameof(result));
        }

        if (!result.HasTracks)
        {
            return result.Status == BallTrackingStatus.NoTracks
                ? "No balls detected in this frame"
                : "Ball tracking failed - the frame was not analysed";
        }

        return string.Format(
            CultureInfo.InvariantCulture,
            "{0} ball(s) tracked - {1} active, {2} tentative, {3} lost (ids from the tracker)",
            result.Tracks.Count,
            result.ActiveCount,
            result.TentativeCount,
            result.LostCount);
    }

    private static bool TryProjectPoint(
        PhysicalPoint point,
        PhysicalRect captureBounds,
        PhysicalRect overlayBounds,
        double dpiScale,
        double scaleX,
        double scaleY,
        out PhysicalPoint projected,
        out string error)
    {
        projected = PhysicalPoint.Zero;
        error = string.Empty;

        var desktopX = captureBounds.X + (point.X * scaleX);
        var desktopY = captureBounds.Y + (point.Y * scaleY);
        var overlayX = (desktopX - overlayBounds.X) / dpiScale;
        var overlayY = (desktopY - overlayBounds.Y) / dpiScale;

        if (double.IsNaN(overlayX) || double.IsNaN(overlayY) ||
            double.IsInfinity(overlayX) || double.IsInfinity(overlayY))
        {
            error = "A projected ball position is not a finite number.";
            return false;
        }

        projected = new PhysicalPoint(overlayX, overlayY);
        return true;
    }
}
