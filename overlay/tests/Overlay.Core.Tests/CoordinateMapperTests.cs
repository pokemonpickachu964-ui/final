using System;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Tests;

public static class CoordinateMapperTests
{
    public static void Run()
    {
        NormalizeDpiScale();
        Conversions();
        Placement();
        PointMapping();
        Clamping();
        Rounding();
    }

    private static void NormalizeDpiScale()
    {
        Check.Close(1.0, CoordinateMapper.NormalizeDpiScale(1.0), 1e-9, "100% DPI is preserved");
        Check.Close(1.25, CoordinateMapper.NormalizeDpiScale(1.25), 1e-9, "125% DPI is preserved");
        Check.Close(1.5, CoordinateMapper.NormalizeDpiScale(1.5), 1e-9, "150% DPI is preserved");
        Check.Close(2.0, CoordinateMapper.NormalizeDpiScale(2.0), 1e-9, "200% DPI is preserved");
        Check.Close(0.5, CoordinateMapper.NormalizeDpiScale(0.5), 1e-9, "lower bound 0.5 is accepted");
        Check.Close(5.0, CoordinateMapper.NormalizeDpiScale(5.0), 1e-9, "upper bound 5.0 is accepted");
        Check.Close(1.0, CoordinateMapper.NormalizeDpiScale(0.0), 1e-9, "zero DPI falls back to 1.0");
        Check.Close(1.0, CoordinateMapper.NormalizeDpiScale(-1.5), 1e-9, "negative DPI falls back to 1.0");
        Check.Close(1.0, CoordinateMapper.NormalizeDpiScale(double.NaN), 1e-9, "NaN DPI falls back to 1.0");
        Check.Close(1.0, CoordinateMapper.NormalizeDpiScale(double.PositiveInfinity), 1e-9, "infinite DPI falls back to 1.0");
        Check.Close(1.0, CoordinateMapper.NormalizeDpiScale(9.0), 1e-9, "absurd DPI falls back to 1.0");
    }

    private static void Conversions()
    {
        Check.Close(1920, CoordinateMapper.PixelsToDips(1920, 1.0), 1e-9, "1920 px at 100% is 1920 DIP");
        Check.Close(1536, CoordinateMapper.PixelsToDips(1920, 1.25), 1e-9, "1920 px at 125% is 1536 DIP");
        Check.Close(1280, CoordinateMapper.PixelsToDips(1920, 1.5), 1e-9, "1920 px at 150% is 1280 DIP");
        Check.Close(960, CoordinateMapper.PixelsToDips(1920, 2.0), 1e-9, "1920 px at 200% is 960 DIP");
        Check.Close(1920, CoordinateMapper.DipsToPixels(1536, 1.25), 1e-9, "1536 DIP at 125% is 1920 px");
        Check.Close(2400, CoordinateMapper.DipsToPixels(1600, 1.5), 1e-9, "1600 DIP at 150% is 2400 px");

        var dips = CoordinateMapper.PixelsToDips(new PhysicalPoint(1920, 1080), 1.5);
        Check.Close(1280, dips.X, 1e-9, "point X converts px -> DIP");
        Check.Close(720, dips.Y, 1e-9, "point Y converts px -> DIP");

        var pixels = CoordinateMapper.DipsToPixels(new PhysicalPoint(1280, 720), 1.5);
        Check.Close(1920, pixels.X, 1e-9, "point X converts DIP -> px");
        Check.Close(1080, pixels.Y, 1e-9, "point Y converts DIP -> px");

        // A zero/invalid scale must not divide by zero.
        Check.Close(1920, CoordinateMapper.PixelsToDips(1920, 0.0), 1e-9, "invalid scale never divides by zero");
    }

    private static void Placement()
    {
        var hd = new PhysicalRect(0, 0, 1920, 1080);

        var at100 = CoordinateMapper.ComputePlacement(hd, 1.0);
        Check.Close(0, at100.PhysicalBounds.X, 1e-9, "100% placement keeps origin X");
        Check.Close(1920, at100.PhysicalBounds.Width, 1e-9, "100% placement keeps full width in px");
        Check.Close(1920, at100.DipWidth, 1e-9, "100% placement DIP width equals px width");
        Check.Close(1080, at100.DipHeight, 1e-9, "100% placement DIP height equals px height");

        var at150 = CoordinateMapper.ComputePlacement(hd, 1.5);
        Check.Close(1920, at150.PhysicalBounds.Width, 1e-9, "150% placement keeps physical width");
        Check.Close(1280, at150.DipWidth, 1e-9, "150% placement DIP width is scaled");
        Check.Close(720, at150.DipHeight, 1e-9, "150% placement DIP height is scaled");
        Check.Close(1.5, at150.DpiScale, 1e-9, "150% placement reports the scale");

        // Secondary monitor to the left of the primary has a negative origin.
        var left = CoordinateMapper.ComputePlacement(new PhysicalRect(-1920, 0, 1920, 1080), 1.25);
        Check.Close(-1920, left.PhysicalBounds.X, 1e-9, "negative-origin monitor keeps its X");
        Check.Close(1536, left.DipWidth, 1e-9, "negative-origin monitor DIP width is scaled");

        // A monitor smaller than the minimum DIP size is expanded.
        var tiny = CoordinateMapper.ComputePlacement(new PhysicalRect(0, 0, 200, 150), 1.0);
        Check.Close(320, tiny.PhysicalBounds.Width, 1e-9, "tiny monitor is widened to the minimum DIP width");
        Check.Close(200, tiny.PhysicalBounds.Height, 1e-9, "tiny monitor is heightened to the minimum DIP height");

        // The minimum also scales with DPI.
        var tinyHiDpi = CoordinateMapper.ComputePlacement(new PhysicalRect(0, 0, 200, 150), 2.0);
        Check.Close(640, tinyHiDpi.PhysicalBounds.Width, 1e-9, "minimum width scales with DPI");

        Check.Throws<ArgumentOutOfRangeException>(
            () => CoordinateMapper.ComputePlacement(PhysicalRect.Empty, 1.0),
            "empty monitor bounds are rejected");

        var invalidScale = CoordinateMapper.ComputePlacement(hd, double.NaN);
        Check.Close(1920, invalidScale.DipWidth, 1e-9, "invalid scale falls back to 100% in placement");
    }

    private static void PointMapping()
    {
        var window = new PhysicalRect(100, 50, 1920, 1080);

        var local = CoordinateMapper.PointToWindowDips(new PhysicalPoint(228, 114), window, 1.25);
        Check.Close(102.4, local.X, 1e-9, "cursor X maps to window DIP");
        Check.Close(51.2, local.Y, 1e-9, "cursor Y maps to window DIP");

        var fallback = CoordinateMapper.PointToWindowDips(new PhysicalPoint(228, 114), window, 0.0);
        Check.Close(128, fallback.X, 1e-9, "invalid scale falls back to 100% for point mapping");
    }

    private static void Clamping()
    {
        var monitor = new PhysicalRect(0, 0, 1920, 1080);
        var overlay = new PhysicalRect(0, 0, 1920, 1080);

        var inside = CoordinateMapper.ClampInside(overlay, monitor);
        Check.Close(0, inside.X, 1e-9, "an overlay covering the monitor is unchanged");
        Check.Close(0, inside.Y, 1e-9, "an overlay covering the monitor keeps Y");

        // A nudge that still leaves the whole minimum-visible area on screen is kept as-is.
        var gentle = CoordinateMapper.ClampInside(overlay.Offset(500, 0), monitor);
        Check.Close(500, gentle.X, 1e-9, "a nudge inside the visible margin is preserved");

        // Only nudges that would push the overlay almost entirely off-screen are clamped.
        var clampedRight = CoordinateMapper.ClampInside(overlay.Offset(1900, 0), monitor);
        Check.Close(1872, clampedRight.X, 1e-9, "a far right-nudge keeps 48 DIP visible");

        var clampedLeft = CoordinateMapper.ClampInside(overlay.Offset(-1900, 0), monitor);
        Check.Close(-1872, clampedLeft.X, 1e-9, "a far left-nudge keeps 48 DIP visible");

        var clampedUp = CoordinateMapper.ClampInside(overlay.Offset(0, -2000), monitor);
        Check.Close(-1032, clampedUp.Y, 1e-9, "a far top-nudge keeps 48 DIP visible");

        // 150% scaling: the visible margin in pixels grows with the scale (48 * 1.5 = 72).
        var scaled = CoordinateMapper.ClampInside(overlay.Offset(1900, 0), monitor, 48, 1.5);
        Check.Close(1848, scaled.X, 1e-9, "visible margin scales with DPI");

        // Degenerate boundary is returned unchanged rather than throwing.
        var unchanged = CoordinateMapper.ClampInside(overlay.Offset(1900, 0), PhysicalRect.Empty);
        Check.Close(1900, unchanged.X, 1e-9, "empty boundary returns the candidate unchanged");
    }

    private static void Rounding()
    {
        Check.Equal(1536, CoordinateMapper.ToPixelLength(1535.5), "half pixels round away from zero");
        Check.Equal(1535, CoordinateMapper.ToPixelLength(1535.4), "sub-half pixels round down");
        Check.Equal(-1536, CoordinateMapper.ToPixelLength(-1535.5), "negative half pixels round away from zero");

        var rounded = CoordinateMapper.RoundedToPixels(new PhysicalRect(0.4, 0.6, 1920.0, 1080.4));
        Check.Equal(0, (int)rounded.X, "rect X rounds to whole pixels");
        Check.Equal(1, (int)rounded.Y, "rect Y rounds to whole pixels");
        Check.Equal(1920, (int)rounded.Width, "rect width rounds to whole pixels");
        Check.Equal(1080, (int)rounded.Height, "rect height rounds to whole pixels");

        var collapsed = CoordinateMapper.RoundedToPixels(new PhysicalRect(0, 0, 0.1, 0.1));
        Check.Equal(1, (int)collapsed.Width, "zero-width rect keeps a 1 px minimum");
        Check.Equal(1, (int)collapsed.Height, "zero-height rect keeps a 1 px minimum");
    }
}
