using System;
using System.Collections.Generic;
using System.Globalization;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Tracking;

/// <summary>
/// Outcome of one ball-detection attempt. The vocabulary matches the detector payload exactly
/// (<c>tools/ball_detection.py</c>), and no failure status can be reported as "no balls".
/// </summary>
public enum BallDetectionStatus
{
    /// <summary>At least one ball was reported.</summary>
    BallsFound = 0,

    /// <summary>The frame was processed and the table region held no balls.</summary>
    NoBalls = 1,

    /// <summary>No playable table region was found, so the balls were never examined.</summary>
    NoTable = 2,

    /// <summary>The frame could not be read (wrong size, corrupt PNG, unreadable pixels).</summary>
    InvalidInput = 3,

    /// <summary>The detector failed while processing an otherwise valid frame.</summary>
    ProcessingError = 4,
}

/// <summary>
/// One detected ball in captured-frame pixels: centre, estimated radius, confidence and a
/// coarse colour family.
/// </summary>
/// <remarks>
/// <see cref="Classification"/> is always <c>colour_family_only</c>: the detector reports a
/// colour family, never a ball number. Numbered-ball recognition is not implemented, so the UI
/// must not present this as a ball identity.
/// </remarks>
public sealed class DetectedBall
{
    public DetectedBall(
        PhysicalPoint centre,
        double radius,
        double confidence,
        string? colourFamily = null,
        string? classification = null)
    {
        if (double.IsNaN(centre.X) || double.IsNaN(centre.Y) ||
            double.IsInfinity(centre.X) || double.IsInfinity(centre.Y))
        {
            throw new ArgumentException("A detected ball centre must be finite.", nameof(centre));
        }

        if (double.IsNaN(radius) || double.IsInfinity(radius) || radius <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(radius), radius, "A detected ball radius must be a finite positive value.");
        }

        Centre = centre;
        Radius = radius;
        Confidence = ValidateConfidence(confidence);
        ColourFamily = string.IsNullOrWhiteSpace(colourFamily) ? "unknown" : colourFamily!.Trim();
        Classification = string.IsNullOrWhiteSpace(classification)
            ? ColourOnlyClassification
            : classification!.Trim();
    }

    /// <summary>The only classification the detector implements today.</summary>
    public const string ColourOnlyClassification = "colour_family_only";

    public PhysicalPoint Centre { get; }

    /// <summary>Estimated radius in captured-frame pixels.</summary>
    public double Radius { get; }

    /// <summary>Detector confidence in [0, 1].</summary>
    public double Confidence { get; }

    /// <summary>Coarse colour family ("white", "red", ...) or "unknown". Never a ball number.</summary>
    public string ColourFamily { get; }

    /// <summary>What the detector actually recognised; colour-family level today.</summary>
    public string Classification { get; }

    internal static double ValidateConfidence(double confidence)
    {
        if (double.IsNaN(confidence) || double.IsInfinity(confidence) ||
            confidence < 0.0 || confidence > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(confidence), confidence, "Confidence must be a finite value in [0, 1].");
        }

        return confidence;
    }

    internal static double ClampConfidence(double confidence) =>
        double.IsNaN(confidence) || double.IsInfinity(confidence)
            ? 0.0
            : Math.Clamp(confidence, 0.0, 1.0);
}

/// <summary>
/// A validated ball-detection result for one frame, plus the raw payload it came from and the
/// playable table region the search was limited to.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Payload"/> is kept because the tracker is a separate process that replays the
/// detection payloads: the shell never re-implements the detector or the tracker.
/// </para>
/// <para>
/// The detector payload has no single frame-level confidence, so <see cref="Confidence"/> is
/// derived and documented: the mean ball confidence when balls were found, otherwise the
/// table-model confidence. <see cref="TableConfidence"/> is always the table-model value.
/// </para>
/// </remarks>
public sealed class BallDetectionResult
{
    private static readonly IReadOnlyList<DetectedBall> NoBalls = Array.Empty<DetectedBall>();

    private static readonly IReadOnlyList<PhysicalPoint> NoBoundary = Array.Empty<PhysicalPoint>();

    private BallDetectionResult(
        BallDetectionStatus status,
        double confidence,
        double tableConfidence,
        IReadOnlyList<DetectedBall> balls,
        IReadOnlyList<PhysicalPoint> boundary,
        DateTimeOffset? capturedAt,
        DateTimeOffset processedAt,
        string? error,
        string? payload,
        IReadOnlyDictionary<string, string> diagnostics)
    {
        Status = status;
        Confidence = confidence;
        TableConfidence = tableConfidence;
        Balls = balls;
        Boundary = boundary;
        CapturedAt = capturedAt;
        ProcessedAt = processedAt;
        Error = error;
        Payload = payload;
        Diagnostics = diagnostics;
    }

    public BallDetectionStatus Status { get; }

    /// <summary>
    /// Mean ball confidence for a found result, otherwise the table confidence; always in [0, 1].
    /// </summary>
    public double Confidence { get; }

    /// <summary>Confidence of the table-region detection that gated this frame, in [0, 1].</summary>
    public double TableConfidence { get; }

    /// <summary>Detected balls; empty for every status other than <see cref="BallDetectionStatus.BallsFound"/>.</summary>
    public IReadOnlyList<DetectedBall> Balls { get; }

    /// <summary>The playable region the search was limited to, or empty when no table was found.</summary>
    public IReadOnlyList<PhysicalPoint> Boundary { get; }

    public DateTimeOffset? CapturedAt { get; }

    public DateTimeOffset ProcessedAt { get; }

    /// <summary>Reason for a negative or failed result; null when balls were found.</summary>
    public string? Error { get; }

    /// <summary>The raw detector JSON, replayed into the tracker. Never rendered directly.</summary>
    public string? Payload { get; }

    /// <summary>Flat diagnostic notes from the detector (thresholds, rejected candidates).</summary>
    public IReadOnlyDictionary<string, string> Diagnostics { get; }

    /// <summary>True only for a found status carrying at least one ball: the single drawable state.</summary>
    public bool HasBalls => Status == BallDetectionStatus.BallsFound && Balls.Count > 0;

    /// <summary>True when the frame or the processing failed, which is not "no balls here".</summary>
    public bool IsError =>
        Status is BallDetectionStatus.InvalidInput or BallDetectionStatus.ProcessingError;

    /// <summary>True when the table region was missing, so the balls were never examined.</summary>
    public bool IsTableMissing => Status == BallDetectionStatus.NoTable;

    /// <summary>True when the tracker may read this payload as "this frame said something about balls".</summary>
    public bool IsUsableByTracker => Payload is { Length: > 0 };

    public static BallDetectionResult CreateBallsFound(
        IReadOnlyList<DetectedBall> balls,
        double tableConfidence,
        IReadOnlyList<PhysicalPoint>? boundary,
        DateTimeOffset? capturedAt,
        DateTimeOffset processedAt,
        string? payload = null,
        IReadOnlyDictionary<string, string>? diagnostics = null)
    {
        if (balls is null)
        {
            throw new ArgumentNullException(nameof(balls));
        }

        if (balls.Count == 0)
        {
            throw new ArgumentException(
                "A balls-found result needs at least one ball; an empty region is no_balls.",
                nameof(balls));
        }

        var copy = new DetectedBall[balls.Count];
        var total = 0.0;

        for (var index = 0; index < balls.Count; index++)
        {
            var ball = balls[index] ??
                throw new ArgumentException("A detected ball entry is null.", nameof(balls));
            copy[index] = ball;
            total += ball.Confidence;
        }

        return new BallDetectionResult(
            BallDetectionStatus.BallsFound,
            DetectedBall.ValidateConfidence(total / copy.Length),
            DetectedBall.ClampConfidence(tableConfidence),
            Array.AsReadOnly(copy),
            ValidateBoundary(boundary),
            capturedAt,
            processedAt,
            null,
            payload,
            diagnostics ?? EmptyDiagnostics());
    }

    public static BallDetectionResult CreateNoBalls(
        double tableConfidence,
        IReadOnlyList<PhysicalPoint>? boundary,
        DateTimeOffset? capturedAt,
        DateTimeOffset processedAt,
        string? reason = null,
        string? payload = null,
        IReadOnlyDictionary<string, string>? diagnostics = null) => new(
        BallDetectionStatus.NoBalls,
        DetectedBall.ClampConfidence(tableConfidence),
        DetectedBall.ClampConfidence(tableConfidence),
        NoBalls,
        ValidateBoundary(boundary),
        capturedAt,
        processedAt,
        reason,
        payload,
        diagnostics ?? EmptyDiagnostics());

    public static BallDetectionResult CreateNoTable(
        double tableConfidence,
        DateTimeOffset? capturedAt,
        DateTimeOffset processedAt,
        string? reason = null,
        string? payload = null,
        IReadOnlyDictionary<string, string>? diagnostics = null) => new(
        BallDetectionStatus.NoTable,
        DetectedBall.ClampConfidence(tableConfidence),
        DetectedBall.ClampConfidence(tableConfidence),
        NoBalls,
        NoBoundary,
        capturedAt,
        processedAt,
        reason,
        payload,
        diagnostics ?? EmptyDiagnostics());

    /// <summary>Creates a failure result. Only the two error statuses are accepted.</summary>
    public static BallDetectionResult CreateFailure(
        BallDetectionStatus status,
        string error,
        string? payload = null,
        IReadOnlyDictionary<string, string>? diagnostics = null)
    {
        if (status is not (BallDetectionStatus.InvalidInput or BallDetectionStatus.ProcessingError))
        {
            throw new ArgumentOutOfRangeException(
                nameof(status),
                "Only invalid-input or processing-error results can be created without detection.");
        }

        return new BallDetectionResult(
            status,
            0.0,
            0.0,
            NoBalls,
            NoBoundary,
            null,
            DateTimeOffset.UtcNow,
            string.IsNullOrWhiteSpace(error) ? status.ToString() : error,
            payload,
            diagnostics ?? EmptyDiagnostics());
    }

    /// <summary>One-line summary for the control panel and the log.</summary>
    public string Describe() => Status switch
    {
        BallDetectionStatus.BallsFound => string.Format(
            CultureInfo.InvariantCulture,
            "balls found | {0} ball(s) | mean confidence {1:0.00} | captured {2}",
            Balls.Count,
            Confidence,
            CapturedAt?.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? "unknown"),
        BallDetectionStatus.NoBalls => string.Format(
            CultureInfo.InvariantCulture,
            "no balls | table confidence {0:0.00} | {1}",
            TableConfidence,
            Error ?? "the table region was empty"),
        BallDetectionStatus.NoTable => string.Format(
            CultureInfo.InvariantCulture,
            "no table region | {0}",
            Error ?? "the playable area was not found, so no ball was examined"),
        _ => string.Format(
            CultureInfo.InvariantCulture,
            "{0} | {1}",
            Status == BallDetectionStatus.InvalidInput ? "invalid input" : "processing error",
            Error ?? "no detail"),
    };

    private static IReadOnlyDictionary<string, string> EmptyDiagnostics() =>
        new Dictionary<string, string>();

    private static IReadOnlyList<PhysicalPoint> ValidateBoundary(IReadOnlyList<PhysicalPoint>? boundary)
    {
        if (boundary is null || boundary.Count == 0)
        {
            return NoBoundary;
        }

        if (boundary.Count != 4)
        {
            throw new ArgumentException(
                "A table region has exactly four corners when it is reported at all.",
                nameof(boundary));
        }

        var corners = new PhysicalPoint[4];
        for (var index = 0; index < 4; index++)
        {
            var corner = boundary[index];
            if (double.IsNaN(corner.X) || double.IsNaN(corner.Y) ||
                double.IsInfinity(corner.X) || double.IsInfinity(corner.Y))
            {
                throw new ArgumentException("Table region corners must be finite.", nameof(boundary));
            }

            corners[index] = corner;
        }

        return Array.AsReadOnly(corners);
    }
}
