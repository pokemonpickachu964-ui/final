using System;
using System.Globalization;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Cue;

/// <summary>
/// A cue ball and/or stick segment ready to be drawn on the overlay, in overlay DIPs.
/// </summary>
/// <remarks>
/// Each part carries its own confidence flag instead of one global "confirmed" bit: a frame can
/// show a confirmed cue ball and only part of a stick, and the overlay must say which is which.
/// </remarks>
public sealed class OverlayCue
{
    public OverlayCue(
        PhysicalPoint? cueBallCentre,
        double cueBallRadius,
        bool cueBallConfirmed,
        double cueBallConfidence,
        PhysicalPoint? stickStart,
        PhysicalPoint? stickEnd,
        bool stickConfirmed,
        double stickConfidence,
        bool stickTruncated,
        string caption,
        string label)
    {
        if (cueBallRadius < 0.0 || double.IsNaN(cueBallRadius) || double.IsInfinity(cueBallRadius))
        {
            throw new ArgumentOutOfRangeException(
                nameof(cueBallRadius), cueBallRadius, "A drawable radius must be finite and non-negative.");
        }

        if (stickStart is null != (stickEnd is null))
        {
            throw new ArgumentException(
                "A stick segment needs both ends or neither.", nameof(stickEnd));
        }

        CueBallCentre = cueBallCentre;
        CueBallRadius = cueBallRadius;
        CueBallConfirmed = cueBallConfirmed;
        CueBallConfidence = cueBallConfidence;
        StickStart = stickStart;
        StickEnd = stickEnd;
        StickConfirmed = stickConfirmed;
        StickConfidence = stickConfidence;
        StickTruncated = stickTruncated;
        Caption = caption ?? string.Empty;
        Label = label ?? string.Empty;
    }

    public PhysicalPoint? CueBallCentre { get; }

    /// <summary>Radius in overlay DIPs; 0 when there is no cue ball to draw.</summary>
    public double CueBallRadius { get; }

    /// <summary>True only for a cue ball the detector confirmed.</summary>
    public bool CueBallConfirmed { get; }

    public double CueBallConfidence { get; }

    public PhysicalPoint? StickStart { get; }

    public PhysicalPoint? StickEnd { get; }

    /// <summary>True only for a fully visible, unambiguous stick.</summary>
    public bool StickConfirmed { get; }

    public double StickConfidence { get; }

    /// <summary>True when the stick runs out of the frame or the cloth.</summary>
    public bool StickTruncated { get; }

    /// <summary>Caption for the overlay corner (never "confirmed" for an uncertain answer).</summary>
    public string Caption { get; }

    /// <summary>Short label for the panel list.</summary>
    public string Label { get; }

    public bool HasCueBall => CueBallCentre is not null && CueBallRadius > 0.0;

    public bool HasStick => StickStart is not null && StickEnd is not null;
}

/// <summary>
/// Projects the cue answer from captured-frame pixels onto the overlay, in DIPs.
/// </summary>
/// <remarks>
/// The same three coordinate spaces as the table and ball overlays: the captured frame, the
/// desktop and the overlay. The scale is derived from the capture rectangle and the frame pixel
/// size, never assumed, because the capture may be a scaled copy of the region.
/// </remarks>
public static class CueOverlayGeometry
{
    /// <summary>Smallest cue-ball radius drawn, in DIPs, so a small capture stays visible.</summary>
    public const double MinDrawableRadiusDips = 3.0;

    /// <summary>Largest cue-ball radius drawn, in DIPs.</summary>
    public const double MaxDrawableRadiusDips = 240.0;

    /// <summary>
    /// Projects a cue result onto an overlay covering <paramref name="overlayBounds"/>.
    /// </summary>
    /// <returns>
    /// False (with nothing to draw) for a missing result, a failed frame, an empty frame or an
    /// unknown capture geometry - never a silently empty overlay that looks like "no cue".
    /// </returns>
    public static bool TryProject(
        CueDetectionResult? result,
        PhysicalRect captureBounds,
        int framePixelWidth,
        int framePixelHeight,
        PhysicalRect overlayBounds,
        double dpiScale,
        out OverlayCue? cue,
        out string error)
    {
        cue = null;
        error = string.Empty;

        if (result is null)
        {
            error = "There is no cue result to draw.";
            return false;
        }

        if (result.IsFailure)
        {
            error = string.Format(
                CultureInfo.InvariantCulture,
                "The cue status is {0}; nothing is drawn as a cue.",
                result.PayloadStatusString());
            return false;
        }

        if (result.IsEmptyFrame && !result.HasStick)
        {
            error = "No cue ball or stick was found in this frame.";
            return false;
        }

        if (captureBounds.IsEmpty)
        {
            error = "The captured rectangle is unknown, so the cue cannot be placed.";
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

        PhysicalPoint? centre = null;
        var radius = 0.0;
        var ballConfirmed = false;
        var ballConfidence = 0.0;

        if (result.CueBall is { } ball)
        {
            if (!TryProjectPoint(ball.Centre, captureBounds, overlayBounds, scale, scaleX, scaleY,
                    out var projected, out error))
            {
                return false;
            }

            centre = projected;
            radius = Math.Clamp(
                ball.Radius * radiusScale / scale, MinDrawableRadiusDips, MaxDrawableRadiusDips);
            ballConfirmed = result.HasCueBall;
            ballConfidence = ball.Confidence;
        }

        PhysicalPoint? stickStart = null;
        PhysicalPoint? stickEnd = null;
        var stickConfirmed = false;
        var stickConfidence = 0.0;
        var stickTruncated = false;

        if (result.HasStick && result.Stick is { } stick)
        {
            if (!TryProjectPoint(stick.Endpoints[0], captureBounds, overlayBounds, scale, scaleX,
                    scaleY, out var first, out error) ||
                !TryProjectPoint(stick.Endpoints[1], captureBounds, overlayBounds, scale, scaleX,
                    scaleY, out var second, out error))
            {
                return false;
            }

            stickStart = first;
            stickEnd = second;
            stickConfirmed = result.StickStatus == CueStickStatus.Detected &&
                             result.Status == CueDetectionStatus.CueDetected;
            stickConfidence = stick.Confidence;
            stickTruncated = stick.Truncated;
        }

        if (centre is null && stickStart is null)
        {
            error = "The cue result carries neither a cue ball nor a stick to draw.";
            return false;
        }

        cue = new OverlayCue(
            centre,
            radius,
            ballConfirmed,
            ballConfidence,
            stickStart,
            stickEnd,
            stickConfirmed,
            stickConfidence,
            stickTruncated,
            DescribeCaption(result),
            DescribeLabel(result));

        return true;
    }

    /// <summary>Caption for the overlay and the control panel; never "confirmed" for a tie.</summary>
    public static string DescribeCaption(CueDetectionResult result)
    {
        if (result is null)
        {
            throw new ArgumentNullException(nameof(result));
        }

        if (result.IsFailure)
        {
            return "Cue detection failed - the frame was not analysed";
        }

        if (result.HasCueBall && result.StickStatus == CueStickStatus.Detected)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "cue ball {0:0.00} + stick {1:0.00} (tip at ball)",
                result.CueBall!.Confidence,
                result.Stick?.Confidence ?? 0.0);
        }

        if (result.HasCueBall)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "cue ball {0:0.00} - stick {1}",
                result.CueBall!.Confidence,
                CueDetectionParser.ToPayloadString(result.StickStatus));
        }

        if (result.Status == CueDetectionStatus.NoCue)
        {
            return "No cue ball in this frame";
        }

        if (result.CueBall is { } candidate)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "cue ball uncertain: best candidate {0:0.00} ({1})",
                candidate.Confidence,
                candidate.ColourFamily);
        }

        return string.Format(
            CultureInfo.InvariantCulture,
            "cue uncertain: {0}",
            result.Error ?? result.PayloadStatusString());
    }

    /// <summary>Short per-part labels for the panel list.</summary>
    public static string DescribeLabel(CueDetectionResult result)
    {
        if (result is null)
        {
            throw new ArgumentNullException(nameof(result));
        }

        var ball = result.CueBall is { } candidate
            ? string.Format(
                CultureInfo.InvariantCulture,
                "cue {0} {1:0.00} {2}",
                result.HasCueBall ? "confirmed" : "uncertain",
                candidate.Confidence,
                candidate.ColourFamily)
            : "cue none";

        var stick = result.Stick is { } estimate
            ? string.Format(
                CultureInfo.InvariantCulture,
                "stick {0} {1:0.00} {2:0}deg {3:0}%{4}",
                CueDetectionParser.ToPayloadString(result.StickStatus),
                estimate.Confidence,
                estimate.OrientationDeg,
                Math.Round(estimate.VisibleFraction * 100.0),
                estimate.Truncated ? " truncated" : string.Empty)
            : string.Format(
                CultureInfo.InvariantCulture,
                "stick {0}",
                CueDetectionParser.ToPayloadString(result.StickStatus));

        return string.Format(
            CultureInfo.InvariantCulture,
            "{0} | {1} | {2}",
            ball,
            stick,
            CueDetectionParser.ToPayloadString(result.Association));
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
            error = "A projected cue position is not a finite number.";
            return false;
        }

        projected = new PhysicalPoint(overlayX, overlayY);
        return true;
    }
}
