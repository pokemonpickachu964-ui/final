using System;
using System.Globalization;

namespace OverlayAssistant.Core.Geometry;

/// <summary>
/// The result of placing the overlay on a monitor: physical window bounds plus the
/// corresponding WPF device-independent (DIP) size for that monitor's DPI scale.
/// </summary>
public readonly struct WindowPlacement
{
    public WindowPlacement(PhysicalRect physicalBounds, double dipWidth, double dipHeight, double dpiScale)
    {
        PhysicalBounds = physicalBounds;
        DipWidth = dipWidth;
        DipHeight = dipHeight;
        DpiScale = dpiScale;
    }

    public PhysicalRect PhysicalBounds { get; }

    public double DipWidth { get; }

    public double DipHeight { get; }

    public double DpiScale { get; }

    public override string ToString() => string.Format(
        CultureInfo.InvariantCulture,
        "{0} dip={1:0.#}x{2:0.#} scale={3:0.##}",
        PhysicalBounds,
        DipWidth,
        DipHeight,
        DpiScale);
}

/// <summary>
/// Converts between physical pixels and WPF device-independent pixels, and computes
/// overlay placement. Pure functions only - no P/Invoke, no WPF types - so the DPI
/// behaviour can be unit-tested without a desktop session.
/// </summary>
public static class CoordinateMapper
{
    public const double DefaultMinDipWidth = 320.0;

    public const double DefaultMinDipHeight = 200.0;

    public const double DefaultMinVisibleDips = 48.0;

    public const double MinSupportedDpiScale = 0.5;

    public const double MaxSupportedDpiScale = 5.0;

    /// <summary>
    /// Guards against a zero, negative, NaN or absurd DPI scale (a monitor can report 0
    /// briefly while it is being switched). Unknown values fall back to 100%.
    /// </summary>
    public static double NormalizeDpiScale(double dpiScale)
    {
        if (double.IsNaN(dpiScale) || double.IsInfinity(dpiScale))
        {
            return 1.0;
        }

        if (dpiScale < MinSupportedDpiScale || dpiScale > MaxSupportedDpiScale)
        {
            return 1.0;
        }

        return dpiScale;
    }

    public static double PixelsToDips(double pixels, double dpiScale) => pixels / NormalizeDpiScale(dpiScale);

    public static double DipsToPixels(double dips, double dpiScale) => dips * NormalizeDpiScale(dpiScale);

    public static PhysicalPoint PixelsToDips(PhysicalPoint pixels, double dpiScale) => new(
        PixelsToDips(pixels.X, dpiScale),
        PixelsToDips(pixels.Y, dpiScale));

    public static PhysicalPoint DipsToPixels(PhysicalPoint dips, double dpiScale) => new(
        DipsToPixels(dips.X, dpiScale),
        DipsToPixels(dips.Y, dpiScale));

    /// <summary>Rounds a physical length to whole pixels, as Win32 requires.</summary>
    public static int ToPixelLength(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);

    public static PhysicalRect RoundedToPixels(PhysicalRect rect) => new(
        ToPixelLength(rect.X),
        ToPixelLength(rect.Y),
        Math.Max(1, ToPixelLength(rect.Width)),
        Math.Max(1, ToPixelLength(rect.Height)));

    /// <summary>
    /// Places the overlay exactly over the given monitor bounds, expanding to a minimum
    /// DIP size if the monitor is unusually small. The physical bounds are what Win32
    /// receives via SetWindowPos; the DIP size is what WPF uses for layout.
    /// </summary>
    public static WindowPlacement ComputePlacement(
        PhysicalRect monitorBounds,
        double dpiScale,
        double minDipWidth = DefaultMinDipWidth,
        double minDipHeight = DefaultMinDipHeight)
    {
        if (monitorBounds.IsEmpty)
        {
            throw new ArgumentOutOfRangeException(
                nameof(monitorBounds),
                "Monitor bounds must have a positive width and height.");
        }

        var scale = NormalizeDpiScale(dpiScale);
        var minWidthPixels = DipsToPixels(Math.Max(minDipWidth, 1.0), scale);
        var minHeightPixels = DipsToPixels(Math.Max(minDipHeight, 1.0), scale);

        var width = Math.Max(monitorBounds.Width, minWidthPixels);
        var height = Math.Max(monitorBounds.Height, minHeightPixels);

        var bounds = new PhysicalRect(monitorBounds.X, monitorBounds.Y, width, height);

        return new WindowPlacement(
            bounds,
            PixelsToDips(width, scale),
            PixelsToDips(height, scale),
            scale);
    }

    /// <summary>
    /// Maps a physical-pixel point (for example a cursor position) into the overlay
    /// window's DIP coordinate space, which is what a WPF drawing layer expects.
    /// </summary>
    public static PhysicalPoint PointToWindowDips(
        PhysicalPoint physicalPoint,
        PhysicalRect windowPhysicalBounds,
        double dpiScale) => new(
        PixelsToDips(physicalPoint.X - windowPhysicalBounds.X, dpiScale),
        PixelsToDips(physicalPoint.Y - windowPhysicalBounds.Y, dpiScale));

    /// <summary>
    /// Keeps a moved overlay at least <paramref name="minVisibleDips"/> visible inside the
    /// monitor, so it can never be nudged completely off-screen and lost.
    /// </summary>
    public static PhysicalRect ClampInside(
        PhysicalRect candidate,
        PhysicalRect boundary,
        double minVisibleDips = DefaultMinVisibleDips,
        double dpiScale = 1.0)
    {
        if (boundary.IsEmpty)
        {
            return candidate;
        }

        var scale = NormalizeDpiScale(dpiScale);
        var minVisiblePixels = Math.Max(1.0, DipsToPixels(minVisibleDips, scale));

        var width = Math.Max(candidate.Width, 1.0);
        var height = Math.Max(candidate.Height, 1.0);

        var minX = boundary.X - width + Math.Min(minVisiblePixels, width);
        var maxX = boundary.Right - Math.Min(minVisiblePixels, width);
        var minY = boundary.Y - height + Math.Min(minVisiblePixels, height);
        var maxY = boundary.Bottom - Math.Min(minVisiblePixels, height);

        var x = Math.Clamp(candidate.X, Math.Min(minX, maxX), Math.Max(minX, maxX));
        var y = Math.Clamp(candidate.Y, Math.Min(minY, maxY), Math.Max(minY, maxY));

        return new PhysicalRect(x, y, width, height);
    }
}
