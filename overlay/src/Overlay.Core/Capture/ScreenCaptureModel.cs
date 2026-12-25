using System;
using System.Collections.Generic;
using System.Globalization;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Capture;

/// <summary>What the user asked to capture.</summary>
public enum CaptureTargetKind
{
    /// <summary>The primary monitor, whatever its resolution is now.</summary>
    PrimaryMonitor = 0,

    /// <summary>One monitor from the current layout, by index.</summary>
    Monitor = 1,

    /// <summary>An explicit rectangle in physical pixels relative to the virtual screen.</summary>
    Region = 2,
}

/// <summary>A capture request: a monitor selection or a defined region of the desktop.</summary>
public sealed class ScreenCaptureRequest
{
    private ScreenCaptureRequest(CaptureTargetKind kind, int monitorIndex, PhysicalRect region)
    {
        Kind = kind;
        MonitorIndex = monitorIndex;
        Region = region;
    }

    public CaptureTargetKind Kind { get; }

    /// <summary>Index into the monitor list (primary first). Only used for <see cref="CaptureTargetKind.Monitor"/>.</summary>
    public int MonitorIndex { get; }

    /// <summary>Requested rectangle in physical pixels. Only used for <see cref="CaptureTargetKind.Region"/>.</summary>
    public PhysicalRect Region { get; }

    public static ScreenCaptureRequest PrimaryMonitor() =>
        new(CaptureTargetKind.PrimaryMonitor, 0, PhysicalRect.Empty);

    public static ScreenCaptureRequest ForMonitor(int monitorIndex)
    {
        if (monitorIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(monitorIndex), monitorIndex, "A monitor index cannot be negative.");
        }

        return new ScreenCaptureRequest(CaptureTargetKind.Monitor, monitorIndex, PhysicalRect.Empty);
    }

    public static ScreenCaptureRequest ForRegion(PhysicalRect region) =>
        new(CaptureTargetKind.Region, 0, region);

    public string Describe() => Kind switch
    {
        CaptureTargetKind.PrimaryMonitor => "primary monitor",
        CaptureTargetKind.Monitor => string.Format(CultureInfo.InvariantCulture, "monitor {0}", MonitorIndex),
        _ => string.Format(CultureInfo.InvariantCulture, "region {0}", Region),
    };
}

/// <summary>Outcome of one screen capture. A failure never carries a frame.</summary>
public enum ScreenCaptureStatus
{
    Captured = 0,

    Cancelled = 1,

    /// <summary>The request was malformed, e.g. an empty or off-screen region.</summary>
    InvalidRequest = 2,

    /// <summary>The display layout changed between resolving the request and capturing.</summary>
    DisplayChanged = 3,

    /// <summary>BitBlt / DIB section / PNG encoding failed.</summary>
    CaptureFailed = 4,
}

public sealed class ScreenCaptureOutcome
{
    private ScreenCaptureOutcome(
        ScreenCaptureStatus status,
        string? framePath,
        PhysicalRect capturedBounds,
        int pixelWidth,
        int pixelHeight,
        DateTimeOffset capturedAt,
        string? error)
    {
        Status = status;
        FramePath = framePath;
        CapturedBounds = capturedBounds;
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
        CapturedAt = capturedAt;
        Error = error;
    }

    public ScreenCaptureStatus Status { get; }

    /// <summary>PNG written to disk. Null for every non-captured status.</summary>
    public string? FramePath { get; }

    /// <summary>The screen rectangle that was captured, in physical pixels.</summary>
    public PhysicalRect CapturedBounds { get; }

    public int PixelWidth { get; }

    public int PixelHeight { get; }

    public DateTimeOffset CapturedAt { get; }

    public string? Error { get; }

    /// <summary>Only a captured status with a real file may be handed to the detector.</summary>
    public bool HasFrame => Status == ScreenCaptureStatus.Captured && !string.IsNullOrWhiteSpace(FramePath);

    public static ScreenCaptureOutcome Captured(
        string framePath,
        PhysicalRect bounds,
        int pixelWidth,
        int pixelHeight,
        DateTimeOffset capturedAt)
    {
        if (string.IsNullOrWhiteSpace(framePath))
        {
            throw new ArgumentException("A captured frame needs a path.", nameof(framePath));
        }

        if (pixelWidth <= 0 || pixelHeight <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pixelWidth), "A captured frame needs a positive pixel size.");
        }

        return new ScreenCaptureOutcome(
            ScreenCaptureStatus.Captured,
            framePath,
            bounds,
            pixelWidth,
            pixelHeight,
            capturedAt,
            null);
    }

    public static ScreenCaptureOutcome Failure(ScreenCaptureStatus status, string error, DateTimeOffset? at = null)
    {
        if (status == ScreenCaptureStatus.Captured)
        {
            throw new ArgumentOutOfRangeException(
                nameof(status), "A failure outcome cannot carry the captured status.");
        }

        return new ScreenCaptureOutcome(
            status, null, PhysicalRect.Empty, 0, 0, at ?? DateTimeOffset.UtcNow, error);
    }

    public static ScreenCaptureOutcome Cancelled(DateTimeOffset? at = null) =>
        Failure(ScreenCaptureStatus.Cancelled, "The capture was cancelled.", at);

    public string Describe() => Status switch
    {
        ScreenCaptureStatus.Captured => string.Format(
            CultureInfo.InvariantCulture,
            "captured {0}x{1} px from {2} -> {3}",
            PixelWidth,
            PixelHeight,
            CapturedBounds,
            FramePath),
        ScreenCaptureStatus.Cancelled => "cancelled",
        _ => string.Format(
            CultureInfo.InvariantCulture,
            "{0} | {1}",
            Status switch
            {
                ScreenCaptureStatus.InvalidRequest => "invalid request",
                ScreenCaptureStatus.DisplayChanged => "display changed",
                _ => "capture failed",
            },
            Error ?? "no detail"),
    };
}

/// <summary>
/// Captures a monitor or region of the desktop to a PNG. Implemented with Win32 GDI in the
/// desktop app; kept as an interface so the orchestration is testable without a screen.
/// </summary>
public interface IScreenCaptureService
{
    /// <summary>Current monitors, primary first, in physical pixels.</summary>
    IReadOnlyList<PhysicalRect> GetMonitors();

    System.Threading.Tasks.Task<ScreenCaptureOutcome> CaptureAsync(
        ScreenCaptureRequest request,
        string outputPngPath,
        System.Threading.CancellationToken cancellationToken);
}
