using System;
using System.Collections.Generic;
using System.Globalization;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Tracking;

/// <summary>Lifecycle state of a track, mirroring the tracker payload.</summary>
public enum TrackedBallState
{
    /// <summary>Seen too few times to be confirmed; may still disappear.</summary>
    Tentative = 0,

    /// <summary>Confirmed and currently detected.</summary>
    Active = 1,

    /// <summary>Confirmed but missing for a few frames; still predicted.</summary>
    Lost = 2,
}

/// <summary>Outcome of one tracker update.</summary>
public enum BallTrackingStatus
{
    /// <summary>At least one track is alive.</summary>
    Tracked = 0,

    /// <summary>The frame was processed and there was nothing to track.</summary>
    NoTracks = 1,

    /// <summary>Detection failed, so the tracks were kept unverified rather than aged out.</summary>
    DetectionFailed = 2,

    /// <summary>The tracker payload or the request itself was not usable.</summary>
    InvalidInput = 3,

    /// <summary>
    /// The tracker could not run (crash, timeout, unparsable payload). The payload vocabulary has
    /// no such status: it is created by the shell, never by the Python tracker.
    /// </summary>
    ProcessingError = 4,
}

/// <summary>
/// One tracked ball: a stable id, the position the tracker reports for it, and how much evidence
/// stands behind it.
/// </summary>
/// <remarks>
/// When <see cref="Observed"/> is false the centre is the tracker's constant-velocity prediction,
/// not a measurement; the overlay draws those differently.
/// </remarks>
public sealed class TrackedBall
{
    public TrackedBall(
        int trackId,
        PhysicalPoint centre,
        double radius,
        TrackedBallState state,
        double confidence,
        string? colourFamily,
        int hits,
        int misses,
        int age,
        bool observed)
    {
        if (trackId < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(trackId), trackId, "Track ids start at 1.");
        }

        if (double.IsNaN(centre.X) || double.IsNaN(centre.Y) ||
            double.IsInfinity(centre.X) || double.IsInfinity(centre.Y))
        {
            throw new ArgumentException("A track centre must be finite.", nameof(centre));
        }

        if (double.IsNaN(radius) || double.IsInfinity(radius) || radius <= 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(radius), radius, "A track radius must be a finite positive value.");
        }

        if (hits < 0 || misses < 0 || age < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(hits), "Track counters must not be negative.");
        }

        TrackId = trackId;
        Centre = centre;
        Radius = radius;
        State = state;
        Confidence = DetectedBall.ValidateConfidence(confidence);
        ColourFamily = string.IsNullOrWhiteSpace(colourFamily) ? "unknown" : colourFamily!.Trim();
        Hits = hits;
        Misses = misses;
        Age = age;
        Observed = observed;
    }

    public int TrackId { get; }

    public PhysicalPoint Centre { get; }

    /// <summary>Smoothed radius in captured-frame pixels.</summary>
    public double Radius { get; }

    public TrackedBallState State { get; }

    /// <summary>Smoothed detection confidence in [0, 1].</summary>
    public double Confidence { get; }

    /// <summary>Coarse colour family from the last observation; never a ball number.</summary>
    public string ColourFamily { get; }

    /// <summary>Number of frames in which this ball was matched.</summary>
    public int Hits { get; }

    /// <summary>Consecutive frames without a match.</summary>
    public int Misses { get; }

    /// <summary>Number of frames since the track was created.</summary>
    public int Age { get; }

    /// <summary>True when this frame produced a detection for the track; false means predicted.</summary>
    public bool Observed { get; }

    /// <summary>Short label for the overlay, e.g. "#3 active 0.82 white".</summary>
    public string Describe() => string.Format(
        CultureInfo.InvariantCulture,
        "#{0} {1} {2:0.00} {3}",
        TrackId,
        StateToPayloadString(State),
        Confidence,
        ColourFamily);

    internal static string StateToPayloadString(TrackedBallState state) => state switch
    {
        TrackedBallState.Tentative => "tentative",
        TrackedBallState.Active => "active",
        _ => "lost",
    };
}

/// <summary>A validated tracker result for one frame, plus the raw payload it came from.</summary>
public sealed class BallTrackingResult
{
    private BallTrackingResult(
        BallTrackingStatus status,
        IReadOnlyList<TrackedBall> tracks,
        int frameIndex,
        DateTimeOffset? timestamp,
        double regionShiftX,
        double regionShiftY,
        string? error,
        string? payload,
        IReadOnlyDictionary<string, string> diagnostics)
    {
        Status = status;
        Tracks = tracks;
        FrameIndex = frameIndex;
        Timestamp = timestamp;
        RegionShiftX = regionShiftX;
        RegionShiftY = regionShiftY;
        Error = error;
        Payload = payload;
        Diagnostics = diagnostics;
    }

    public BallTrackingStatus Status { get; }

    public IReadOnlyList<TrackedBall> Tracks { get; }

    /// <summary>Frame index the tracker reported, or -1 when nothing was processed.</summary>
    public int FrameIndex { get; }

    public DateTimeOffset? Timestamp { get; }

    /// <summary>Capture-region shift the tracker compensated for, in frame pixels.</summary>
    public double RegionShiftX { get; }

    /// <summary>Capture-region shift the tracker compensated for, in frame pixels.</summary>
    public double RegionShiftY { get; }

    /// <summary>Reason for a negative or failed result; null when at least one track is alive.</summary>
    public string? Error { get; }

    /// <summary>The raw tracker JSON, kept for diagnostics. Never rendered directly.</summary>
    public string? Payload { get; }

    /// <summary>Flat diagnostic notes from the tracker.</summary>
    public IReadOnlyDictionary<string, string> Diagnostics { get; }

    /// <summary>True only for a tracked status carrying at least one track: the single drawable state.</summary>
    public bool HasTracks => Status == BallTrackingStatus.Tracked && Tracks.Count > 0;

    /// <summary>
    /// True when there is nothing to draw but the frame *was* analysed. A failure status is
    /// deliberately excluded so "nothing to draw" is never confused with "the balls are gone".
    /// </summary>
    public bool IsEmptyFrame => Status == BallTrackingStatus.NoTracks;

    /// <summary>True for a failed detection, a bad request or a tracker crash.</summary>
    public bool IsFailure =>
        Status is BallTrackingStatus.DetectionFailed
            or BallTrackingStatus.InvalidInput
            or BallTrackingStatus.ProcessingError;

    public int ActiveCount => Count(TrackedBallState.Active);

    public int TentativeCount => Count(TrackedBallState.Tentative);

    public int LostCount => Count(TrackedBallState.Lost);

    public IReadOnlyList<TrackedBall> Active => Filter(TrackedBallState.Active);

    /// <summary>Creates a result parsed from the tracker's own payload vocabulary.</summary>
    public static BallTrackingResult Create(
        BallTrackingStatus status,
        IReadOnlyList<TrackedBall> tracks,
        int frameIndex,
        DateTimeOffset? timestamp,
        double regionShiftX = 0.0,
        double regionShiftY = 0.0,
        string? error = null,
        string? payload = null,
        IReadOnlyDictionary<string, string>? diagnostics = null)
    {
        if (status == BallTrackingStatus.ProcessingError)
        {
            throw new ArgumentOutOfRangeException(
                nameof(status),
                "A processing error only comes from the shell; use CreateFailure.");
        }

        if (tracks is null)
        {
            throw new ArgumentNullException(nameof(tracks));
        }

        if (status == BallTrackingStatus.Tracked && tracks.Count == 0)
        {
            throw new ArgumentException(
                "A tracked result needs at least one track; an empty track set is no_tracks.",
                nameof(tracks));
        }

        if (status == BallTrackingStatus.NoTracks && tracks.Count > 0)
        {
            throw new ArgumentException(
                "A no_tracks result cannot carry tracks.", nameof(tracks));
        }

        if (!double.IsFinite(regionShiftX) || !double.IsFinite(regionShiftY))
        {
            throw new ArgumentOutOfRangeException(
                nameof(regionShiftX), "The region shift must be finite.");
        }

        var copy = new TrackedBall[tracks.Count];
        for (var index = 0; index < tracks.Count; index++)
        {
            copy[index] = tracks[index] ??
                throw new ArgumentException("A track entry is null.", nameof(tracks));
        }

        return new BallTrackingResult(
            status,
            Array.AsReadOnly(copy),
            frameIndex,
            timestamp,
            regionShiftX,
            regionShiftY,
            error,
            payload,
            diagnostics ?? new Dictionary<string, string>());
    }

    /// <summary>Creates a shell-side failure: the tracker did not produce a usable answer.</summary>
    public static BallTrackingResult CreateFailure(string error, string? payload = null) => new(
        BallTrackingStatus.ProcessingError,
        Array.Empty<TrackedBall>(),
        -1,
        null,
        0.0,
        0.0,
        string.IsNullOrWhiteSpace(error) ? "The tracker failed without a message." : error,
        payload,
        new Dictionary<string, string>());

    /// <summary>One-line summary for the control panel and the log.</summary>
    public string Describe() => Status switch
    {
        BallTrackingStatus.Tracked => string.Format(
            CultureInfo.InvariantCulture,
            "tracked | {0} ball(s) | {1} active, {2} tentative, {3} lost | shift {4:0.#},{5:0.#}",
            Tracks.Count,
            ActiveCount,
            TentativeCount,
            LostCount,
            RegionShiftX,
            RegionShiftY),
        BallTrackingStatus.NoTracks => "no tracks | the frame was analysed and nothing was tracked",
        BallTrackingStatus.DetectionFailed => string.Format(
            CultureInfo.InvariantCulture,
            "detection failed | {0} | ids kept, not aged",
            Error ?? "no reason reported"),
        _ => string.Format(
            CultureInfo.InvariantCulture,
            "{0} | {1}",
            Status == BallTrackingStatus.InvalidInput ? "invalid input" : "tracker failure",
            Error ?? "no detail"),
    };

    private int Count(TrackedBallState state)
    {
        var total = 0;
        foreach (var track in Tracks)
        {
            if (track.State == state)
            {
                total++;
            }
        }

        return total;
    }

    private IReadOnlyList<TrackedBall> Filter(TrackedBallState state)
    {
        var matches = new List<TrackedBall>();
        foreach (var track in Tracks)
        {
            if (track.State == state)
            {
                matches.Add(track);
            }
        }

        return matches.AsReadOnly();
    }
}
