using System;
using System.Collections.Generic;
using System.Globalization;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Selection;

/// <summary>
/// How a captured frame is laid out inside a panel that shows it: the scale that was applied, the
/// displayed size and the empty band left over on each axis.
/// </summary>
/// <remarks>
/// The aspect ratio is preserved, exactly like <c>Stretch="Uniform"</c>: the frame is scaled by the
/// smaller of the two ratios and centred, so the leftover band is split evenly. Those offsets are
/// not decoration - a click is measured from the panel's corner, so a click inside the band is not
/// on the table and must be refused rather than clamped silently.
/// </remarks>
public readonly struct ImageFit
{
    public ImageFit(double scale, double offsetX, double offsetY, double displayWidth, double displayHeight)
    {
        Scale = scale;
        OffsetX = offsetX;
        OffsetY = offsetY;
        DisplayWidth = displayWidth;
        DisplayHeight = displayHeight;
    }

    /// <summary>Displayed DIPs per frame pixel.</summary>
    public double Scale { get; }

    /// <summary>Left edge of the image inside the panel, in DIPs.</summary>
    public double OffsetX { get; }

    /// <summary>Top edge of the image inside the panel, in DIPs.</summary>
    public double OffsetY { get; }

    public double DisplayWidth { get; }

    public double DisplayHeight { get; }

    public bool IsUsable =>
        Scale > 0.0 && DisplayWidth > 0.0 && DisplayHeight > 0.0 &&
        !double.IsNaN(Scale) && !double.IsInfinity(Scale);

    public override string ToString() => string.Format(
        CultureInfo.InvariantCulture,
        "scale={0:0.####} display={1:0.##}x{2:0.##} offset=({3:0.##}, {4:0.##})",
        Scale,
        DisplayWidth,
        DisplayHeight,
        OffsetX,
        OffsetY);
}

/// <summary>One manually placed ball ready to be drawn, in whatever space the surface uses.</summary>
/// <remarks>
/// The same type serves the overlay (points in overlay DIPs) and the placement window (points in the
/// displayed image), because both are just "draw a marker here". The radius is a fixed marker size,
/// not a measured ball radius: a click says where a ball is, not how big it is.
/// </remarks>
public sealed class OverlayManualBall
{
    public OverlayManualBall(ManualBallPosition position, PhysicalPoint centre, double radius)
    {
        Position = position ?? throw new ArgumentNullException(nameof(position));

        if (double.IsNaN(radius) || double.IsInfinity(radius) || radius <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(radius), radius, "A drawable marker radius must be finite and positive.");
        }

        if (double.IsNaN(centre.X) || double.IsNaN(centre.Y) ||
            double.IsInfinity(centre.X) || double.IsInfinity(centre.Y))
        {
            throw new ArgumentOutOfRangeException(
                nameof(centre), centre, "A drawable marker centre must be finite.");
        }

        Centre = centre;
        Radius = radius;
    }

    /// <summary>The click this marker came from; role and provenance are read from it.</summary>
    public ManualBallPosition Position { get; }

    public BallRole Role => Position.Role;

    public PhysicalPoint Centre { get; }

    public double Radius { get; }

    /// <summary>Always manual: this type is only ever built from a click.</summary>
    public BallPositionSource Source => Position.Source;

    /// <summary>Chip drawn next to the marker: "cue (manual)" or "target (manual)".</summary>
    public string Label => string.Format(
        CultureInfo.InvariantCulture,
        "{0} ({1})",
        BallRoleText.ShortName(Role),
        BallRoleText.DescribeSource(Source));
}

/// <summary>
/// Turns a click on the displayed table image into a frame pixel, and a frame pixel into an overlay
/// position in DIPs.
/// </summary>
/// <remarks>
/// <para>
/// Three coordinate spaces are involved, and none of them may be assumed to match another:
/// </para>
/// <list type="number">
/// <item><description>
/// the panel, in DIPs - what a mouse or touch point reports, already scaled by WPF for the monitor
/// DPI and re-laid out whenever the window is resized;
/// </description></item>
/// <item><description>
/// the captured frame, in pixels - what the detector and the payloads use, and the space a manual
/// position is stored in;
/// </description></item>
/// <item><description>
/// the overlay window, in DIPs - where the marker has to be drawn, offset by the monitor origin and
/// divided by the overlay's own DPI scale.
/// </description></item>
/// </list>
/// <para>
/// The capture rectangle and the frame size are used to derive the scaling rather than assumed,
/// because the capture may be a scaled copy of the region. Every function is pure: no WPF types, no
/// P/Invoke, no screen, so the mapping across window sizes and DPI values is unit-testable.
/// </para>
/// </remarks>
public static class PlacementCoordinateMapper
{
    /// <summary>Marker radius in DIPs; the ring is a marker, not a measured ball radius.</summary>
    public const double MarkerRadiusDips = 12.0;

    /// <summary>
    /// Fits a frame into the panel that displays it, preserving the aspect ratio and centring the
    /// result. Returns false for a panel or frame that has no size yet, because a click cannot be
    /// mapped before the first layout pass.
    /// </summary>
    public static bool TryComputeFit(
        int framePixelWidth,
        int framePixelHeight,
        double panelWidth,
        double panelHeight,
        out ImageFit fit,
        out string error)
    {
        fit = default;
        error = string.Empty;

        if (framePixelWidth <= 0 || framePixelHeight <= 0)
        {
            error = "The captured frame has no pixel size, so it cannot be displayed.";
            return false;
        }

        if (!IsPositiveFinite(panelWidth) || !IsPositiveFinite(panelHeight))
        {
            error = "The table image area has no size yet, so the frame cannot be fitted into it.";
            return false;
        }

        var scale = Math.Min(
            panelWidth / framePixelWidth,
            panelHeight / framePixelHeight);

        if (!IsPositiveFinite(scale))
        {
            error = "The table image area is too small to display the frame.";
            return false;
        }

        var displayWidth = framePixelWidth * scale;
        var displayHeight = framePixelHeight * scale;

        fit = new ImageFit(
            scale,
            (panelWidth - displayWidth) / 2.0,
            (panelHeight - displayHeight) / 2.0,
            displayWidth,
            displayHeight);

        return true;
    }

    /// <summary>
    /// Maps a click measured in the panel (DIPs, from the panel's top-left corner) to a point in
    /// captured-frame pixels. Clicks in the empty band beside the image are refused: they are not on
    /// the table, and silently clamping them would place a ball against an edge the person never
    /// clicked.
    /// </summary>
    public static bool TryMapPanelPointToFrame(
        PhysicalPoint panelPoint,
        ImageFit fit,
        int framePixelWidth,
        int framePixelHeight,
        out PhysicalPoint framePoint,
        out string error)
    {
        framePoint = PhysicalPoint.Zero;
        error = string.Empty;

        if (!fit.IsUsable)
        {
            error = "The table image has not been laid out yet, so the click cannot be mapped.";
            return false;
        }

        if (framePixelWidth <= 0 || framePixelHeight <= 0)
        {
            error = "The captured frame has no pixel size, so the click cannot be mapped.";
            return false;
        }

        if (!IsFinite(panelPoint.X) || !IsFinite(panelPoint.Y))
        {
            error = "The click position is not a finite number.";
            return false;
        }

        var x = panelPoint.X - fit.OffsetX;
        var y = panelPoint.Y - fit.OffsetY;

        if (x < 0.0 || x > fit.DisplayWidth || y < 0.0 || y > fit.DisplayHeight)
        {
            error = "The click was outside the table image, so no ball was placed.";
            return false;
        }

        // The clamp only absorbs sub-pixel rounding on the very edge of the image; interior clicks
        // are unaffected.
        framePoint = new PhysicalPoint(
            Math.Clamp(x / fit.Scale, 0.0, framePixelWidth),
            Math.Clamp(y / fit.Scale, 0.0, framePixelHeight));

        return true;
    }

    /// <summary>
    /// Projects one clicked position onto the overlay, in DIPs. Returns false with a reason for an
    /// overlay that has not been placed (nothing may be drawn at an unknown origin).
    /// </summary>
    public static bool TryProject(
        ManualBallPosition position,
        PhysicalRect overlayBounds,
        double dpiScale,
        out OverlayManualBall? ball,
        out string error)
    {
        ball = null;

        if (position is null)
        {
            error = "There is no manual position to draw.";
            return false;
        }

        if (!TryMapFramePointToOverlay(
                position.FramePoint,
                position.FramePixelWidth,
                position.FramePixelHeight,
                position.CaptureBounds,
                overlayBounds,
                dpiScale,
                out var centre,
                out error))
        {
            return false;
        }

        ball = new OverlayManualBall(position, centre, MarkerRadiusDips);
        return true;
    }

    /// <summary>Projects every clicked position, cue first. An empty set is refused, not drawn.</summary>
    public static bool TryProjectAll(
        IReadOnlyList<ManualBallPosition> positions,
        PhysicalRect overlayBounds,
        double dpiScale,
        out IReadOnlyList<OverlayManualBall> balls,
        out string error)
    {
        balls = Array.Empty<OverlayManualBall>();
        error = string.Empty;

        if (positions is null)
        {
            throw new ArgumentNullException(nameof(positions));
        }

        if (positions.Count == 0)
        {
            error = "No manual position has been placed, so nothing is drawn.";
            return false;
        }

        var drawable = new List<OverlayManualBall>(positions.Count);

        foreach (var position in positions)
        {
            if (!TryProject(position, overlayBounds, dpiScale, out var ball, out error) || ball is null)
            {
                balls = Array.Empty<OverlayManualBall>();
                return false;
            }

            drawable.Add(ball);
        }

        balls = drawable.AsReadOnly();
        return true;
    }

    /// <summary>
    /// Frame pixel to overlay DIP. The frame is first mapped to the desktop through the capture
    /// rectangle (which may be a scaled copy), then the overlay origin is removed and the overlay
    /// DPI scale applied.
    /// </summary>
    public static bool TryMapFramePointToOverlay(
        PhysicalPoint framePoint,
        int framePixelWidth,
        int framePixelHeight,
        PhysicalRect captureBounds,
        PhysicalRect overlayBounds,
        double dpiScale,
        out PhysicalPoint overlayPoint,
        out string error)
    {
        overlayPoint = PhysicalPoint.Zero;
        error = string.Empty;

        if (captureBounds.IsEmpty)
        {
            error = "The captured rectangle is unknown, so the position cannot be placed.";
            return false;
        }

        if (framePixelWidth <= 0 || framePixelHeight <= 0)
        {
            error = "The captured frame has no pixel size, so the position cannot be placed.";
            return false;
        }

        if (overlayBounds.IsEmpty)
        {
            error = "The overlay has not been placed on a monitor yet, so nothing can be drawn.";
            return false;
        }

        var scale = CoordinateMapper.NormalizeDpiScale(dpiScale);
        var scaleX = captureBounds.Width / framePixelWidth;
        var scaleY = captureBounds.Height / framePixelHeight;

        var desktopX = captureBounds.X + (framePoint.X * scaleX);
        var desktopY = captureBounds.Y + (framePoint.Y * scaleY);

        var overlayX = (desktopX - overlayBounds.X) / scale;
        var overlayY = (desktopY - overlayBounds.Y) / scale;

        if (!IsFinite(overlayX) || !IsFinite(overlayY))
        {
            error = "A projected manual position is not a finite number.";
            return false;
        }

        overlayPoint = new PhysicalPoint(overlayX, overlayY);
        return true;
    }

    /// <summary>Caption for the overlay and the control panel; never claims a detection.</summary>
    public static string DescribeCaption(IReadOnlyList<ManualBallPosition> positions)
    {
        if (positions is null)
        {
            throw new ArgumentNullException(nameof(positions));
        }

        if (positions.Count == 0)
        {
            return "No manual position has been placed";
        }

        var roles = new List<string>(positions.Count);

        foreach (var position in positions)
        {
            roles.Add(BallRoleText.Describe(position.Role));
        }

        return string.Format(
            CultureInfo.InvariantCulture,
            "{0} manual position{1}: {2} - placed by click, not detected",
            positions.Count,
            positions.Count == 1 ? string.Empty : "s",
            string.Join(", ", roles));
    }

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    private static bool IsPositiveFinite(double value) =>
        IsFinite(value) && value > 0.0;
}
