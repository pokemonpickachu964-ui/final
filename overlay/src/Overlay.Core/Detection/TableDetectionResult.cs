using System;
using System.Collections.Generic;
using System.Globalization;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Detection;

/// <summary>
/// Outcome of one table-detection attempt. The vocabulary matches the detector payload
/// exactly, and an error status is never reported as "not found": a capture or processing
/// failure must be distinguishable from a frame in which no table was visible.
/// </summary>
public enum TableDetectionStatus
{
    Found = 0,
    NotFound = 1,
    InvalidInput = 2,
    ProcessingError = 3,
}

/// <summary>
/// A validated table-detection result: boundary quad, confidence and timestamps.
/// </summary>
/// <remarks>
/// Boundary corners are physical pixels inside the captured frame, ordered
/// top-left, top-right, bottom-right, bottom-left. The frame is not the desktop, so
/// <see cref="DetectionOverlayGeometry"/> is what maps them onto the overlay.
/// </remarks>
public sealed class TableDetectionResult
{
    public const int BoundaryCornerCount = 4;

    private static readonly IReadOnlyList<PhysicalPoint> NoBoundary = Array.Empty<PhysicalPoint>();

    private TableDetectionResult(
        TableDetectionStatus status,
        double confidence,
        IReadOnlyList<PhysicalPoint> boundary,
        DateTimeOffset? capturedAt,
        DateTimeOffset processedAt,
        string? error,
        string? diagnostics)
    {
        Status = status;
        Confidence = confidence;
        Boundary = boundary;
        CapturedAt = capturedAt;
        ProcessedAt = processedAt;
        Error = error;
        Diagnostics = diagnostics;
    }

    public TableDetectionStatus Status { get; }

    /// <summary>Weighted confidence in [0, 1]; reported even when the status is not found.</summary>
    public double Confidence { get; }

    /// <summary>Four corners in captured-frame pixels, or empty when nothing was found.</summary>
    public IReadOnlyList<PhysicalPoint> Boundary { get; }

    public DateTimeOffset? CapturedAt { get; }

    public DateTimeOffset ProcessedAt { get; }

    public string? Error { get; }

    /// <summary>The raw detector payload, kept for diagnostics. Never rendered as a boundary.</summary>
    public string? Diagnostics { get; }

    /// <summary>True only for a found status with a complete quad - the single "drawable" state.</summary>
    public bool Found => Status == TableDetectionStatus.Found && Boundary.Count == BoundaryCornerCount;

    /// <summary>True for input/processing failures, which must not be shown as "no table here".</summary>
    public bool IsError =>
        Status is TableDetectionStatus.InvalidInput or TableDetectionStatus.ProcessingError;

    public static TableDetectionResult CreateFound(
        double confidence,
        IReadOnlyList<PhysicalPoint> boundary,
        DateTimeOffset? capturedAt,
        DateTimeOffset processedAt,
        string? diagnostics = null)
    {
        if (boundary is null)
        {
            throw new ArgumentNullException(nameof(boundary));
        }

        if (boundary.Count != BoundaryCornerCount)
        {
            throw new ArgumentException(
                $"A found result needs exactly {BoundaryCornerCount} corners, got {boundary.Count}.",
                nameof(boundary));
        }

        var corners = new PhysicalPoint[BoundaryCornerCount];
        for (var index = 0; index < BoundaryCornerCount; index++)
        {
            var corner = boundary[index];
            if (double.IsNaN(corner.X) || double.IsNaN(corner.Y) ||
                double.IsInfinity(corner.X) || double.IsInfinity(corner.Y))
            {
                throw new ArgumentException("Boundary corners must be finite.", nameof(boundary));
            }

            corners[index] = corner;
        }

        return new TableDetectionResult(
            TableDetectionStatus.Found,
            ValidateConfidence(confidence),
            Array.AsReadOnly(corners),
            capturedAt,
            processedAt,
            null,
            diagnostics);
    }

    public static TableDetectionResult CreateNotFound(
        double confidence,
        DateTimeOffset? capturedAt,
        DateTimeOffset processedAt,
        string? reason,
        string? diagnostics = null) => new(
        TableDetectionStatus.NotFound,
        ValidateConfidence(confidence),
        NoBoundary,
        capturedAt,
        processedAt,
        reason,
        diagnostics);

    public static TableDetectionResult CreateFailure(
        TableDetectionStatus status,
        string error,
        string? diagnostics = null)
    {
        if (status is not (TableDetectionStatus.InvalidInput or TableDetectionStatus.ProcessingError))
        {
            throw new ArgumentOutOfRangeException(
                nameof(status),
                "Only invalid-input or processing-error results can be created without detection.");
        }

        return new TableDetectionResult(
            status,
            0.0,
            NoBoundary,
            null,
            DateTimeOffset.UtcNow,
            string.IsNullOrWhiteSpace(error) ? status.ToString() : error,
            diagnostics);
    }

    /// <summary>One-line summary for the control panel and the log.</summary>
    public string Describe() => Status switch
    {
        TableDetectionStatus.Found => string.Format(
            CultureInfo.InvariantCulture,
            "found | confidence {0:0.00} | {1} corners | captured {2}",
            Confidence,
            Boundary.Count,
            CapturedAt?.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? "unknown"),
        TableDetectionStatus.NotFound => string.Format(
            CultureInfo.InvariantCulture,
            "not found | confidence {0:0.00} | {1}",
            Confidence,
            Error ?? "no reason reported"),
        _ => string.Format(
            CultureInfo.InvariantCulture,
            "{0} | {1}",
            Status == TableDetectionStatus.InvalidInput ? "invalid input" : "processing error",
            Error ?? "no detail"),
    };

    private static double ValidateConfidence(double confidence)
    {
        if (double.IsNaN(confidence) || double.IsInfinity(confidence) ||
            confidence < 0.0 || confidence > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(confidence),
                confidence,
                "Confidence must be a finite value in [0, 1].");
        }

        return confidence;
    }
}
