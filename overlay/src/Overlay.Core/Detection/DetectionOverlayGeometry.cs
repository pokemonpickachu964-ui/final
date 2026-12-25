using System;
using System.Collections.Generic;
using System.Globalization;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Detection;

/// <summary>
/// Projects a detection boundary from captured-frame pixels onto the overlay, in DIPs.
/// </summary>
/// <remarks>
/// Three coordinate spaces meet here, which is exactly where an off-by-a-monitor bug would
/// live: the frame (pixels of the PNG), the desktop (physical pixels, origin of the virtual
/// screen) and the overlay window (DIPs, origin of the overlay). The frame may be a scaled
/// copy of the capture rectangle, so the scale factors are derived, not assumed.
/// </remarks>
public static class DetectionOverlayGeometry
{
    /// <summary>
    /// Projects a found boundary onto an overlay covering <paramref name="overlayBounds"/>.
    /// Returns false (and an empty list) for anything that must not be drawn.
    /// </summary>
    public static bool TryProject(
        TableDetectionResult? result,
        PhysicalRect captureBounds,
        int framePixelWidth,
        int framePixelHeight,
        PhysicalRect overlayBounds,
        double dpiScale,
        out IReadOnlyList<PhysicalPoint> overlayPoints,
        out string error)
    {
        overlayPoints = Array.Empty<PhysicalPoint>();
        error = string.Empty;

        if (result is null)
        {
            error = "There is no detection result to draw.";
            return false;
        }

        if (!result.Found)
        {
            error = string.Format(
                CultureInfo.InvariantCulture,
                "The detection status is {0}; it is not drawn as a boundary.",
                result.Status);
            return false;
        }

        if (captureBounds.IsEmpty)
        {
            error = "The captured rectangle is unknown, so the boundary cannot be placed.";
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

        var projected = new List<PhysicalPoint>(result.Boundary.Count);

        foreach (var corner in result.Boundary)
        {
            var desktopX = captureBounds.X + (corner.X * scaleX);
            var desktopY = captureBounds.Y + (corner.Y * scaleY);
            var overlayX = (desktopX - overlayBounds.X) / scale;
            var overlayY = (desktopY - overlayBounds.Y) / scale;

            if (double.IsNaN(overlayX) || double.IsNaN(overlayY) ||
                double.IsInfinity(overlayX) || double.IsInfinity(overlayY))
            {
                error = "A projected corner is not a finite number.";
                return false;
            }

            projected.Add(new PhysicalPoint(overlayX, overlayY));
        }

        overlayPoints = projected.AsReadOnly();
        return true;
    }

    /// <summary>Caption shown next to the drawn boundary (never on a failed detection).</summary>
    public static string DescribeCaption(TableDetectionResult result)
    {
        if (result is null)
        {
            throw new ArgumentNullException(nameof(result));
        }

        return result.Found
            ? string.Format(
                CultureInfo.InvariantCulture,
                "Detected table boundary - confidence {0:0.00}",
                result.Confidence)
            : "No table detected";
    }
}
