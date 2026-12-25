using System;
using System.Collections.Generic;
using System.Globalization;
using OverlayAssistant.Core.Geometry;
using OverlayAssistant.Core.Tracking;

namespace OverlayAssistant.Core.Cue;

/// <summary>How sure the detector is that a particular ball is the cue ball.</summary>
public enum CueBallStatus
{
    /// <summary>Exactly one ball stood out; the frame supports this answer.</summary>
    Detected = 0,

    /// <summary>One or more balls are plausible and the evidence does not separate them.</summary>
    Ambiguous = 1,

    /// <summary>No ball scored as a cue-ball candidate. Never used for a failed frame.</summary>
    NotFound = 2,

    /// <summary>
    /// The cue-ball search never ran because the frame could not be analysed (no table, unusable
    /// input). This is what separates "we looked and found no cue" from "we never looked".
    /// </summary>
    NotAttempted = 3,
}

/// <summary>What was seen of the cue stick. Geometry only: never a shot direction.</summary>
public enum CueStickStatus
{
    /// <summary>A stick is visible and its visible length is believable.</summary>
    Detected = 0,

    /// <summary>A stick is visible but cut off or short: only part of it was measured.</summary>
    Partial = 1,

    /// <summary>Two stick-like structures disagree, so neither is drawn as the stick.</summary>
    Ambiguous = 2,

    /// <summary>The frame was analysed and no stick was found.</summary>
    NotFound = 3,

    /// <summary>The stick search did not run (no table, unusable input or a failure).</summary>
    NotAttempted = 4,
}

/// <summary>How the stick relates to the cue ball, using image evidence only.</summary>
public enum CueStickAssociation
{
    /// <summary>The visible end of the stick points at the cue ball.</summary>
    TipAtBall = 0,

    /// <summary>The stick's line passes through the cue ball but the tip is elsewhere.</summary>
    LineThroughBall = 1,

    /// <summary>The image does not support any association.</summary>
    None = 2,
}

/// <summary>The overall answer of one cue-detection frame.</summary>
public enum CueDetectionStatus
{
    /// <summary>A cue ball was identified. The stick may or may not have been seen.</summary>
    CueDetected = 0,

    /// <summary>The frame was analysed but the answer is not decisive (cue ball or stick).</summary>
    Ambiguous = 1,

    /// <summary>The frame was analysed and no cue ball was found.</summary>
    NoCue = 2,

    /// <summary>No table was found, so the frame was never about a cue.</summary>
    NoTable = 3,

    /// <summary>The frame or the request was unusable (unreadable file, grey image, bad config).</summary>
    InvalidInput = 4,

    /// <summary>
    /// The detector ran but produced no usable answer (crash, timeout, unparsable payload). This
    /// status exists only in the shell; the Python tool reports its own failures as
    /// <see cref="NoTable"/>/<see cref="InvalidInput"/>.
    /// </summary>
    ProcessingError = 5,
}

/// <summary>
/// One scored cue-ball candidate: the position, how strongly it looks like a cue ball, and every
/// piece of evidence that went into that number.
/// </summary>
/// <remarks>
/// The cue ball is not assumed to be white; the evidence is kept so a caller can see *why* a ball
/// won, and the colour family is a coarse label from the ball detector, never a ball number.
/// </remarks>
public sealed class CueBallCandidate
{
    public CueBallCandidate(
        PhysicalPoint centre,
        double radius,
        double confidence,
        string? colourFamily,
        double whiteness,
        double brightness,
        double uniformity,
        double size,
        double isolation,
        double saturation,
        double value)
    {
        if (double.IsNaN(centre.X) || double.IsNaN(centre.Y) ||
            double.IsInfinity(centre.X) || double.IsInfinity(centre.Y))
        {
            throw new ArgumentException("A cue-ball centre must be finite.", nameof(centre));
        }

        if (double.IsNaN(radius) || double.IsInfinity(radius) || radius <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(radius), radius, "A cue-ball radius must be finite and positive.");
        }

        Centre = centre;
        Radius = radius;
        Confidence = DetectedBall.ValidateConfidence(confidence);
        ColourFamily = string.IsNullOrWhiteSpace(colourFamily) ? "unknown" : colourFamily!.Trim();
        Whiteness = ValidateScore(whiteness, nameof(whiteness));
        Brightness = ValidateScore(brightness, nameof(brightness));
        Uniformity = ValidateScore(uniformity, nameof(uniformity));
        Size = ValidateScore(size, nameof(size));
        Isolation = ValidateScore(isolation, nameof(isolation));
        Saturation = Math.Max(0.0, saturation);
        Value = Math.Max(0.0, value);
    }

    public PhysicalPoint Centre { get; }

    /// <summary>Radius in captured-frame pixels.</summary>
    public double Radius { get; }

    /// <summary>Score in [0, 1]; the detector's own threshold decides what counts as a detection.</summary>
    public double Confidence { get; }

    /// <summary>Coarse colour family from the ball detector ("white", "yellow", ...).</summary>
    public string ColourFamily { get; }

    public double Whiteness { get; }

    public double Brightness { get; }

    public double Uniformity { get; }

    public double Size { get; }

    public double Isolation { get; }

    public double Saturation { get; }

    public double Value { get; }

    public string Describe() => string.Format(
        CultureInfo.InvariantCulture,
        "cue candidate {0:0.00} {1} at ({2:0.#}, {3:0.#})",
        Confidence,
        ColourFamily,
        Centre.X,
        Centre.Y);

    private static double ValidateScore(double score, string name)
    {
        if (double.IsNaN(score) || double.IsInfinity(score) || score < 0.0 || score > 1.0)
        {
            throw new ArgumentOutOfRangeException(name, score, "An evidence score must be in [0, 1].");
        }

        return score;
    }
}

/// <summary>
/// The fitted stick: a segment in captured-frame pixels plus how much of it was visible.
/// </summary>
/// <remarks>
/// The two ends are named <see cref="Tip"/> and <see cref="Butt"/> only when the association step
/// could say which is which; otherwise both are null and only the segment is known. No direction
/// of travel, no target ball and no shot line is derived from this geometry.
/// </remarks>
public sealed class CueStickEstimate
{
    public CueStickEstimate(
        IReadOnlyList<PhysicalPoint> endpoints,
        double orientationDeg,
        double lengthPx,
        double widthPx,
        double confidence,
        double visibleFraction,
        PhysicalPoint? tip,
        PhysicalPoint? butt,
        double? offsetFromCuePx,
        bool truncated)
    {
        if (endpoints is null)
        {
            throw new ArgumentNullException(nameof(endpoints));
        }

        if (endpoints.Count != 2)
        {
            throw new ArgumentException(
                "A stick segment needs exactly two endpoints.", nameof(endpoints));
        }

        if (double.IsNaN(lengthPx) || double.IsInfinity(lengthPx) || lengthPx <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(lengthPx), lengthPx, "A stick length must be finite and positive.");
        }

        if (double.IsNaN(widthPx) || double.IsInfinity(widthPx) || widthPx <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(widthPx), widthPx, "A stick width must be finite and positive.");
        }

        if (double.IsNaN(orientationDeg) || double.IsInfinity(orientationDeg))
        {
            throw new ArgumentOutOfRangeException(
                nameof(orientationDeg), orientationDeg, "An orientation must be finite.");
        }

        Endpoints = endpoints;
        OrientationDeg = orientationDeg;
        LengthPx = lengthPx;
        WidthPx = widthPx;
        Confidence = DetectedBall.ValidateConfidence(confidence);
        VisibleFraction = Math.Clamp(visibleFraction, 0.0, 1.0);
        Tip = tip;
        Butt = butt;
        OffsetFromCuePx = offsetFromCuePx;
        Truncated = truncated;
    }

    /// <summary>The two ends of the visible segment, in captured-frame pixels.</summary>
    public IReadOnlyList<PhysicalPoint> Endpoints { get; }

    /// <summary>Orientation in degrees in [0, 180): a line, not an arrow.</summary>
    public double OrientationDeg { get; }

    public double LengthPx { get; }

    public double WidthPx { get; }

    public double Confidence { get; }

    /// <summary>Visible length divided by the expected full length; 1 means "as long as expected".</summary>
    public double VisibleFraction { get; }

    /// <summary>The end nearer the cue ball; null when the association was not established.</summary>
    public PhysicalPoint? Tip { get; }

    /// <summary>The far end; null when the association was not established.</summary>
    public PhysicalPoint? Butt { get; }

    /// <summary>Distance from the cue ball to the stick's line, in frame pixels.</summary>
    public double? OffsetFromCuePx { get; }

    /// <summary>True when the stick runs out of the frame or off the cloth, so part of it is unseen.</summary>
    public bool Truncated { get; }

    public string Describe() => string.Format(
        CultureInfo.InvariantCulture,
        "stick {0:0.00} {1:0.#} deg, {2:0.#} px long, {3:0}% visible{4}",
        Confidence,
        OrientationDeg,
        LengthPx,
        Math.Round(VisibleFraction * 100.0),
        Truncated ? ", truncated" : string.Empty);
}

/// <summary>A validated cue result for one frame, plus the raw payload it came from.</summary>
public sealed class CueDetectionResult
{
    private CueDetectionResult(
        CueDetectionStatus status,
        CueBallStatus cueBallStatus,
        CueStickStatus stickStatus,
        CueStickAssociation association,
        CueBallCandidate? cueBall,
        CueBallCandidate? runnerUp,
        CueStickEstimate? stick,
        string? ballStatus,
        int ballCount,
        IReadOnlyList<PhysicalPoint> boundary,
        string? tableStatus,
        double tableConfidence,
        double expectedRadius,
        DateTimeOffset? capturedAt,
        string? processedAt,
        string? error,
        string? payload,
        IReadOnlyDictionary<string, string> diagnostics)
    {
        Status = status;
        CueBallStatus = cueBallStatus;
        StickStatus = stickStatus;
        Association = association;
        CueBall = cueBall;
        RunnerUp = runnerUp;
        Stick = stick;
        BallStatus = ballStatus;
        BallCount = ballCount;
        Boundary = boundary;
        TableStatus = tableStatus;
        TableConfidence = tableConfidence;
        ExpectedRadius = expectedRadius;
        CapturedAt = capturedAt;
        ProcessedAt = processedAt;
        Error = error;
        Payload = payload;
        Diagnostics = diagnostics;
    }

    public CueDetectionStatus Status { get; }

    public CueBallStatus CueBallStatus { get; }

    public CueStickStatus StickStatus { get; }

    public CueStickAssociation Association { get; }

    /// <summary>
    /// The best cue-ball candidate. Present for a detection *and* for an ambiguous frame (where it
    /// is the leader, not a conclusion), null when no ball scored at all.
    /// </summary>
    public CueBallCandidate? CueBall { get; }

    /// <summary>The ball that came second; the reason an ambiguous frame is ambiguous.</summary>
    public CueBallCandidate? RunnerUp { get; }

    /// <summary>The fitted stick, or null when none was reported.</summary>
    public CueStickEstimate? Stick { get; }

    /// <summary>Status of the ball-detection stage this frame reused.</summary>
    public string? BallStatus { get; }

    public int BallCount { get; }

    /// <summary>Playable region reported by the ball detector, in frame pixels (empty when unknown).</summary>
    public IReadOnlyList<PhysicalPoint> Boundary { get; }

    public string? TableStatus { get; }

    public double TableConfidence { get; }

    /// <summary>Ball radius the detector worked with, in frame pixels (0 when unknown).</summary>
    public double ExpectedRadius { get; }

    public DateTimeOffset? CapturedAt { get; }

    /// <summary>Timestamp the tool reported for its own run, kept as text (it is not a contract).</summary>
    public string? ProcessedAt { get; }

    /// <summary>Reason for a negative, ambiguous or failed answer; null for a clean detection.</summary>
    public string? Error { get; }

    /// <summary>The raw detector JSON, kept for diagnostics. Never rendered directly.</summary>
    public string? Payload { get; }

    /// <summary>Flat diagnostic notes from the detector.</summary>
    public IReadOnlyDictionary<string, string> Diagnostics { get; }

    /// <summary>The single drawable "the cue ball is here" state.</summary>
    public bool HasCueBall => Status == CueDetectionStatus.CueDetected && CueBall is not null;

    /// <summary>True when a stick segment may be drawn (confirmed, partial or disputed).</summary>
    public bool HasStick => Stick is not null &&
        (StickStatus is CueStickStatus.Detected or CueStickStatus.Partial
            or CueStickStatus.Ambiguous);

    /// <summary>
    /// True when part of the answer is uncertain, so the overlay must not draw it as confirmed:
    /// an ambiguous frame, a partial stick or a disputed stick.
    /// </summary>
    public bool IsUncertain =>
        Status == CueDetectionStatus.Ambiguous ||
        (StickStatus is CueStickStatus.Partial or CueStickStatus.Ambiguous);

    /// <summary>
    /// True when the frame was analysed and nothing cue-like was found. Deliberately excludes
    /// every failure status, so "no cue" can never be produced by a broken run.
    /// </summary>
    public bool IsEmptyFrame =>
        Status == CueDetectionStatus.NoCue &&
        (StickStatus is CueStickStatus.NotFound or CueStickStatus.NotAttempted);

    /// <summary>True for a frame that could not be analysed (no table, bad input, tool failure).</summary>
    public bool IsFailure =>
        Status is CueDetectionStatus.NoTable
            or CueDetectionStatus.InvalidInput
            or CueDetectionStatus.ProcessingError;

    /// <summary>Creates a result parsed from the detector's own payload vocabulary.</summary>
    public static CueDetectionResult Create(
        CueDetectionStatus status,
        CueBallStatus cueBallStatus,
        CueStickStatus stickStatus,
        CueStickAssociation association,
        CueBallCandidate? cueBall,
        CueBallCandidate? runnerUp,
        CueStickEstimate? stick,
        string? ballStatus = null,
        int ballCount = 0,
        IReadOnlyList<PhysicalPoint>? boundary = null,
        string? tableStatus = null,
        double tableConfidence = 0.0,
        double expectedRadius = 0.0,
        DateTimeOffset? capturedAt = null,
        string? processedAt = null,
        string? error = null,
        string? payload = null,
        IReadOnlyDictionary<string, string>? diagnostics = null)
    {
        if (status == CueDetectionStatus.ProcessingError)
        {
            throw new ArgumentOutOfRangeException(
                nameof(status), "A processing error only comes from the shell; use CreateFailure.");
        }

        if (status == CueDetectionStatus.CueDetected)
        {
            if (cueBall is null)
            {
                throw new ArgumentException(
                    "A cue_detected result must carry the cue ball.", nameof(cueBall));
            }

            if (cueBallStatus != CueBallStatus.Detected)
            {
                throw new ArgumentException(
                    "A cue_detected result must report cue_ball_status = detected.",
                    nameof(cueBallStatus));
            }
        }

        if (cueBallStatus == CueBallStatus.Detected && status != CueDetectionStatus.CueDetected)
        {
            throw new ArgumentException(
                "A detected cue ball cannot be reported under a non-detected status.",
                nameof(cueBallStatus));
        }

        if (cueBallStatus == CueBallStatus.NotAttempted &&
            status != CueDetectionStatus.NoTable &&
            status != CueDetectionStatus.InvalidInput)
        {
            throw new ArgumentException(
                "An un-attempted cue-ball search only belongs to a frame that was not analysed.",
                nameof(cueBallStatus));
        }

        if ((status is CueDetectionStatus.NoCue or CueDetectionStatus.NoTable
                 or CueDetectionStatus.InvalidInput) &&
            cueBallStatus == CueBallStatus.Detected)
        {
            throw new ArgumentException(
                $"A {status} status cannot carry a detected cue ball.", nameof(cueBallStatus));
        }

        if ((stickStatus is CueStickStatus.Detected or CueStickStatus.Partial
                 or CueStickStatus.Ambiguous) &&
            stick is null)
        {
            throw new ArgumentException(
                "A reported stick needs its geometry.", nameof(stick));
        }

        if (association == CueStickAssociation.TipAtBall &&
            (stick is null || stick.Tip is null || stick.Butt is null))
        {
            throw new ArgumentException(
                "A tip_at_ball association needs a stick with a known tip.", nameof(association));
        }

        if (ballCount < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(ballCount), ballCount, "Negative ball count.");
        }

        if (double.IsNaN(tableConfidence) || double.IsInfinity(tableConfidence) ||
            tableConfidence < 0.0 || tableConfidence > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tableConfidence), tableConfidence, "Confidence must be in [0, 1].");
        }

        if (double.IsNaN(expectedRadius) || double.IsInfinity(expectedRadius) || expectedRadius < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(expectedRadius), expectedRadius, "A radius must be finite and non-negative.");
        }

        var corners = Array.Empty<PhysicalPoint>();
        if (boundary is { Count: > 0 } region)
        {
            corners = new PhysicalPoint[region.Count];
            for (var index = 0; index < region.Count; index++)
            {
                corners[index] = region[index];
            }
        }

        return new CueDetectionResult(
            status,
            cueBallStatus,
            stickStatus,
            association,
            cueBall,
            runnerUp,
            stick,
            ballStatus,
            ballCount,
            Array.AsReadOnly(corners),
            tableStatus,
            tableConfidence,
            expectedRadius,
            capturedAt,
            processedAt,
            error,
            payload,
            diagnostics ?? new Dictionary<string, string>());
    }

    /// <summary>Creates a shell-side failure: the detector did not produce a usable answer.</summary>
    public static CueDetectionResult CreateFailure(string error, string? payload = null) =>
        FromDetectorFailure(error, payload);

    /// <summary>
    /// Creates a processing-error result from a payload the detector itself reported
    /// (<c>status: processing_error</c>), keeping its diagnostics.
    /// </summary>
    /// <remarks>
    /// A processing error is the one status that exists in both worlds: the tool reports it when the
    /// ball stage failed, and the shell reports it when the tool could not be run or parsed. Neither
    /// may be turned into <see cref="CueDetectionStatus.NoCue"/>.
    /// </remarks>
    public static CueDetectionResult FromDetectorFailure(
        string error,
        string? payload = null,
        IReadOnlyDictionary<string, string>? diagnostics = null) => new(
        CueDetectionStatus.ProcessingError,
        CueBallStatus.NotAttempted,
        CueStickStatus.NotAttempted,
        CueStickAssociation.None,
        null,
        null,
        null,
        error: string.IsNullOrWhiteSpace(error)
            ? "The cue detector failed without a message."
            : error,
        payload: payload,
        diagnostics: diagnostics ?? new Dictionary<string, string>());

    /// <summary>One-line summary for the control panel and the log.</summary>
    public string Describe()
    {
        if (Status == CueDetectionStatus.CueDetected)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "cue {0} | ball {1:0.00} {2} | stick {3}{4} | {5}",
                PayloadStatusString(),
                CueBall!.Confidence,
                CueBall.ColourFamily,
                PayloadStickString(StickStatus),
                Stick is null ? string.Empty : string.Format(CultureInfo.InvariantCulture,
                    " {0:0.00}", Stick.Confidence),
                PayloadAssociationString(Association));
        }

        return Status switch
        {
            CueDetectionStatus.NoCue => "no cue | the frame was analysed and no ball scored as a cue ball",
            CueDetectionStatus.Ambiguous => string.Format(
                CultureInfo.InvariantCulture,
                "ambiguous | {0}",
                Error ?? "the frame does not separate the candidates"),
            CueDetectionStatus.NoTable => string.Format(
                CultureInfo.InvariantCulture,
                "no table | {0} (the frame was not analysed for a cue)",
                Error ?? "no reason reported"),
            CueDetectionStatus.InvalidInput => string.Format(
                CultureInfo.InvariantCulture,
                "invalid input | {0}",
                Error ?? "the frame or the request was unusable"),
            _ => string.Format(
                CultureInfo.InvariantCulture,
                "detector failure | {0}",
                Error ?? "no detail"),
        };
    }

    /// <summary>The payload status string, for logs and captions.</summary>
    public string PayloadStatusString() => CueDetectionParser.ToPayloadString(Status);

    private static string PayloadStickString(CueStickStatus status) =>
        CueDetectionParser.ToPayloadString(status);

    private static string PayloadAssociationString(CueStickAssociation association) =>
        CueDetectionParser.ToPayloadString(association);
}
