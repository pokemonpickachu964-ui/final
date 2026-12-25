using System;
using System.Collections.Generic;
using System.Globalization;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Capture;

/// <summary>
/// Turns a <see cref="ScreenCaptureRequest"/> into the physical rectangle to capture.
/// </summary>
/// <remarks>
/// Pure geometry, so the monitor-selection, region-validation and display-change rules can be
/// tested without a desktop. Monitor bounds come from the caller (Win32 in the app), primary
/// first.
/// </remarks>
public static class CaptureRegionResolver
{
    /// <summary>Below this, a capture has too few pixels for the detector (its own floor is 64).</summary>
    public const int MinCapturePixels = 64;

    /// <summary>Largest frame side accepted, as a guard against an absurd request.</summary>
    public const int MaxCapturePixels = 16384;

    public static bool TryResolve(
        ScreenCaptureRequest request,
        IReadOnlyList<PhysicalRect> monitors,
        out PhysicalRect region,
        out string error)
    {
        region = PhysicalRect.Empty;
        error = string.Empty;

        if (request is null)
        {
            error = "No capture request was provided.";
            return false;
        }

        if (monitors is null || monitors.Count == 0)
        {
            error = "No displays are available to capture.";
            return false;
        }

        switch (request.Kind)
        {
            case CaptureTargetKind.PrimaryMonitor:
                return Validate(monitors[0], "the primary monitor", out region, out error);

            case CaptureTargetKind.Monitor:
            {
                if (request.MonitorIndex >= monitors.Count)
                {
                    error = string.Format(
                        CultureInfo.InvariantCulture,
                        "Monitor {0} does not exist; {1} display(s) are attached.",
                        request.MonitorIndex,
                        monitors.Count);
                    return false;
                }

                return Validate(
                    monitors[request.MonitorIndex],
                    string.Format(CultureInfo.InvariantCulture, "monitor {0}", request.MonitorIndex),
                    out region,
                    out error);
            }

            case CaptureTargetKind.Region:
            {
                if (!Validate(request.Region, "the requested region", out var rounded, out error))
                {
                    return false;
                }

                if (!IntersectsAnyMonitor(rounded, monitors))
                {
                    error = string.Format(
                        CultureInfo.InvariantCulture,
                        "The requested region {0} does not overlap any display.",
                        rounded);
                    return false;
                }

                region = rounded;
                return true;
            }

            default:
                error = $"Unsupported capture target '{request.Kind}'.";
                return false;
        }
    }

    /// <summary>True when the descriptor rectangle no longer matches the resolved one.</summary>
    public static bool IsDisplayLayoutChanged(PhysicalRect resolved, PhysicalRect captured) =>
        !resolved.IsEmpty && !captured.IsEmpty &&
        (Math.Abs(resolved.X - captured.X) > 0.5 ||
         Math.Abs(resolved.Y - captured.Y) > 0.5 ||
         Math.Abs(resolved.Width - captured.Width) > 0.5 ||
         Math.Abs(resolved.Height - captured.Height) > 0.5);

    /// <summary>Clips a region to the union of the monitors, so a GDI blit stays on-screen.</summary>
    public static bool TryClipToDisplays(
        PhysicalRect region,
        IReadOnlyList<PhysicalRect> monitors,
        out PhysicalRect clipped)
    {
        clipped = PhysicalRect.Empty;

        if (region.IsEmpty || monitors is null || monitors.Count == 0)
        {
            return false;
        }

        double left = double.MaxValue, top = double.MaxValue;
        double right = double.MinValue, bottom = double.MinValue;
        var overlap = false;

        foreach (var monitor in monitors)
        {
            if (monitor.IsEmpty)
            {
                continue;
            }

            left = Math.Min(left, monitor.X);
            top = Math.Min(top, monitor.Y);
            right = Math.Max(right, monitor.Right);
            bottom = Math.Max(bottom, monitor.Bottom);
            overlap |= Intersects(region, monitor);
        }

        if (!overlap)
        {
            return false;
        }

        var x0 = Math.Max(region.X, left);
        var y0 = Math.Max(region.Y, top);
        var x1 = Math.Min(region.Right, right);
        var y1 = Math.Min(region.Bottom, bottom);

        if (x1 - x0 < MinCapturePixels || y1 - y0 < MinCapturePixels)
        {
            return false;
        }

        clipped = new PhysicalRect(x0, y0, x1 - x0, y1 - y0);
        return true;
    }

    private static bool Validate(
        PhysicalRect candidate,
        string label,
        out PhysicalRect rounded,
        out string error)
    {
        rounded = PhysicalRect.Empty;
        error = string.Empty;

        if (candidate.IsEmpty)
        {
            error = $"The bounds of {label} are empty.";
            return false;
        }

        var normalised = CoordinateMapper.RoundedToPixels(candidate);

        if (normalised.Width < MinCapturePixels || normalised.Height < MinCapturePixels)
        {
            error = string.Format(
                CultureInfo.InvariantCulture,
                "The capture area of {0} is {1:0}x{2:0} px; at least {3} px per side is required.",
                label,
                normalised.Width,
                normalised.Height,
                MinCapturePixels);
            return false;
        }

        if (normalised.Width > MaxCapturePixels || normalised.Height > MaxCapturePixels)
        {
            error = string.Format(
                CultureInfo.InvariantCulture,
                "The capture area of {0} is {1:0}x{2:0} px, which exceeds the {3} px limit.",
                label,
                normalised.Width,
                normalised.Height,
                MaxCapturePixels);
            return false;
        }

        rounded = normalised;
        return true;
    }

    private static bool IntersectsAnyMonitor(PhysicalRect region, IReadOnlyList<PhysicalRect> monitors)
    {
        foreach (var monitor in monitors)
        {
            if (!monitor.IsEmpty && Intersects(region, monitor))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Intersects(PhysicalRect a, PhysicalRect b) =>
        a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;
}
