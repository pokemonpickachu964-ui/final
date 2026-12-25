using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Events;

/// <summary>What the detector decided about a sequence of frames.</summary>
public enum ShotEventStatus
{
    /// <summary>The frames were analysed and no shot is claimed (and nothing moved).</summary>
    NoEvent = 0,

    /// <summary>Sudden, lasting relative motion of several balls: a shot most likely started.</summary>
    ShotLikely = 1,

    /// <summary>Motion was seen, but the evidence does not support "shot".</summary>
    MotionPossible = 2,

    /// <summary>Too few usable frames to decide anything.</summary>
    InsufficientData = 3,

    /// <summary>The observations could not be read.</summary>
    InvalidInput = 4,

    /// <summary>The tracking stage failed, or the tool could not be run or parsed.</summary>
    ProcessingError = 5,
}

/// <summary>One ball's movement inside an event.</summary>
/// <remarks>
/// Positions are the tracker's own pixel coordinates; they are absent when the log was configured
/// without positions, which is why <see cref="HasPositions"/> exists rather than a sentinel point.
/// </remarks>
public sealed class ShotEventTrack
{
    public ShotEventTrack(
        int trackId,
        string? colourFamily,
        double displacementRadii,
        double relativeRadii,
        PhysicalPoint? start = null,
        PhysicalPoint? end = null)
    {
        if (trackId < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(trackId), trackId, "Track ids start at 1.");
        }

        if (double.IsNaN(displacementRadii) || displacementRadii < 0.0 ||
            double.IsNaN(relativeRadii) || relativeRadii < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(displacementRadii), displacementRadii, "Distances cannot be negative.");
        }

        TrackId = trackId;
        ColourFamily = string.IsNullOrWhiteSpace(colourFamily) ? "unknown" : colourFamily!;
        DisplacementRadii = displacementRadii;
        RelativeRadii = relativeRadii;
        Start = start;
        End = end;
    }

    public int TrackId { get; }

    public string ColourFamily { get; }

    /// <summary>Total distance moved, in ball radii (per-step values summed over the event).</summary>
    public double DisplacementRadii { get; }

    /// <summary>Distance moved relative to the table, in ball radii.</summary>
    public double RelativeRadii { get; }

    public PhysicalPoint? Start { get; }

    public PhysicalPoint? End { get; }

    public bool HasPositions => Start is not null && End is not null;

    public string Describe() => string.Format(
        CultureInfo.InvariantCulture,
        "track {0} ({1}): {2:0.0}r",
        TrackId,
        ColourFamily,
        RelativeRadii);
}

/// <summary>One episode of motion, with the numbers that decided its status.</summary>
public sealed class ShotEvent
{
    private static readonly IReadOnlyDictionary<string, string> NoEvidence =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public ShotEvent(
        int eventId,
        ShotEventStatus status,
        string? kind,
        double confidence,
        int startFrame,
        int endFrame,
        int steps,
        IReadOnlyList<ShotEventTrack>? tracks = null,
        IReadOnlyDictionary<string, string>? evidence = null,
        IReadOnlyList<string>? reasons = null,
        DateTimeOffset? startedAt = null,
        DateTimeOffset? endedAt = null,
        bool endedByFailure = false,
        bool complete = true,
        double? cueScore = null,
        bool? stickBefore = null,
        bool? stickAfter = null)
    {
        if (eventId < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(eventId), eventId, "Event ids start at 1.");
        }

        if (status is not (ShotEventStatus.ShotLikely or ShotEventStatus.MotionPossible))
        {
            throw new ArgumentException(
                "An event is either a likely shot or possible motion; failures are result statuses.",
                nameof(status));
        }

        if (double.IsNaN(confidence) || confidence < 0.0 || confidence > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(confidence), confidence, "Confidence must be in [0, 1].");
        }

        if (endFrame < startFrame)
        {
            throw new ArgumentException(
                "An event cannot end before it started.", nameof(endFrame));
        }

        if (steps < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(steps), steps, "An event spans a step.");
        }

        EventId = eventId;
        Status = status;
        Kind = string.IsNullOrWhiteSpace(kind) ? "motion" : kind!;
        Confidence = confidence;
        StartFrame = startFrame;
        EndFrame = endFrame;
        Steps = steps;
        Tracks = tracks ?? Array.Empty<ShotEventTrack>();
        Evidence = evidence ?? NoEvidence;
        Reasons = reasons ?? Array.Empty<string>();
        StartedAt = startedAt;
        EndedAt = endedAt;
        EndedByFailure = endedByFailure;
        Complete = complete && !endedByFailure;
        CueScore = cueScore;
        StickBefore = stickBefore;
        StickAfter = stickAfter;
    }

    public int EventId { get; }

    public ShotEventStatus Status { get; }

    /// <summary>Why it was called this: <c>sudden_motion</c>, <c>gradual</c>, <c>global_motion</c>, ...</summary>
    public string Kind { get; }

    public double Confidence { get; }

    public int StartFrame { get; }

    public int EndFrame { get; }

    public int Steps { get; }

    public IReadOnlyList<ShotEventTrack> Tracks { get; }

    public IReadOnlyDictionary<string, string> Evidence { get; }

    public IReadOnlyList<string> Reasons { get; }

    public DateTimeOffset? StartedAt { get; }

    public DateTimeOffset? EndedAt { get; }

    /// <summary>True when a tracking failure stopped the episode instead of the balls stopping.</summary>
    public bool EndedByFailure { get; }

    /// <summary>False when the episode has no clean end (a failure, or the sequence ran out).</summary>
    public bool Complete { get; }

    public double? CueScore { get; }

    public bool? StickBefore { get; }

    public bool? StickAfter { get; }

    public bool IsShot => Status == ShotEventStatus.ShotLikely;

    public bool HasCueEvidence => CueScore is not null;

    public string Describe()
    {
        var evidence = Evidence.Count == 0
            ? string.Empty
            : " | " + string.Join(", ", Evidence.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => $"{pair.Key}={pair.Value}"));

        return string.Format(
            CultureInfo.InvariantCulture,
            "#{0} {1} ({2}): {3} ball(s), confidence {4:0.00}{5}{6}",
            EventId,
            Status == ShotEventStatus.ShotLikely ? "shot" : "motion",
            Kind,
            Tracks.Count,
            Confidence,
            EndedByFailure ? ", ended by a tracking failure" : string.Empty,
            evidence);
    }
}

/// <summary>How much input the answer is based on.</summary>
public sealed class ShotEventCounts
{
    public int FramesReceived { get; init; }

    public int FramesUsed { get; init; }

    public int FramesFailed { get; init; }

    public int StepsMeasured { get; init; }

    public int StepsSkipped { get; init; }

    public int DroppedFrames { get; init; }

    public int EventCount { get; init; }

    public int ShotCount { get; init; }

    public string Describe() => string.Format(
        CultureInfo.InvariantCulture,
        "{0}/{1} frame(s), {2} failed, {3} step(s) measured, {4} skipped, {5} dropped",
        FramesUsed,
        FramesReceived,
        FramesFailed,
        StepsMeasured,
        StepsSkipped,
        DroppedFrames);
}

/// <summary>The whole answer for one analysed window of frames.</summary>
/// <remarks>
/// The invariants are enforced in <see cref="Create"/> rather than left to the caller: a result that
/// says <see cref="ShotEventStatus.ShotLikely"/> without a shot event, or that carries an event
/// while reporting a failure, cannot be constructed. That is what keeps "no event" from being
/// confused with "not analysed".
/// </remarks>
public sealed class ShotEventResult
{
    private static readonly IReadOnlyDictionary<string, string> NoDiagnostics =
        new Dictionary<string, string>(StringComparer.Ordinal);

    private ShotEventResult(
        ShotEventStatus status,
        IReadOnlyList<ShotEvent> events,
        ShotEventCounts counts,
        DateTimeOffset? startedAt,
        DateTimeOffset? processedAt,
        IReadOnlyDictionary<string, string> diagnostics,
        string? error,
        string? payload)
    {
        Status = status;
        Events = events;
        Counts = counts;
        StartedAt = startedAt;
        ProcessedAt = processedAt;
        Diagnostics = diagnostics;
        Error = error;
        Payload = payload;
    }

    public ShotEventStatus Status { get; }

    public IReadOnlyList<ShotEvent> Events { get; }

    public ShotEventCounts Counts { get; }

    public DateTimeOffset? StartedAt { get; }

    public DateTimeOffset? ProcessedAt { get; }

    public IReadOnlyDictionary<string, string> Diagnostics { get; }

    public string? Error { get; }

    /// <summary>The raw payload, kept for the log only; never shown as a status.</summary>
    public string? Payload { get; }

    public bool HasEvents => Events.Count > 0;

    /// <summary>True only when a shot is claimed. Nothing else may set this.</summary>
    public bool Found => Status == ShotEventStatus.ShotLikely;

    public bool IsUncertain => Status is ShotEventStatus.MotionPossible
        or ShotEventStatus.InsufficientData;

    public bool IsFailure => Status is ShotEventStatus.InvalidInput
        or ShotEventStatus.ProcessingError;

    /// <summary>True when the detector ran and the answer is "nothing happened".</summary>
    public bool IsEmptyFrame => Status == ShotEventStatus.NoEvent && Events.Count == 0;

    public int ShotCount => Events.Count(shot => shot.IsShot);

    public static ShotEventResult Create(
        ShotEventStatus status,
        IReadOnlyList<ShotEvent>? events,
        ShotEventCounts? counts = null,
        DateTimeOffset? startedAt = null,
        DateTimeOffset? processedAt = null,
        IReadOnlyDictionary<string, string>? diagnostics = null,
        string? error = null,
        string? payload = null)
    {
        var list = events is null ? Array.Empty<ShotEvent>() : events.ToArray();
        var shots = list.Count(shot => shot.IsShot);

        switch (status)
        {
            case ShotEventStatus.ShotLikely when shots == 0:
                throw new ArgumentException(
                    "'shot_likely' needs at least one shot event.", nameof(events));
            case ShotEventStatus.MotionPossible when list.Length == 0:
                throw new ArgumentException(
                    "'motion_possible' needs the motion it is about.", nameof(events));
            case ShotEventStatus.NoEvent or ShotEventStatus.InsufficientData
                or ShotEventStatus.InvalidInput or ShotEventStatus.ProcessingError
                when list.Length > 0:
                throw new ArgumentException(
                    $"'{StatusToPayloadString(status)}' cannot carry events.", nameof(events));
        }

        if (shots > 0 && status != ShotEventStatus.ShotLikely)
        {
            throw new ArgumentException(
                "A shot event is only valid under 'shot_likely'.", nameof(events));
        }

        if (status == ShotEventStatus.InvalidInput && string.IsNullOrWhiteSpace(error))
        {
            throw new ArgumentException(
                "An invalid input has to say why.", nameof(error));
        }

        return new ShotEventResult(
            status,
            list,
            counts ?? new ShotEventCounts { EventCount = list.Length, ShotCount = shots },
            startedAt,
            processedAt,
            diagnostics ?? NoDiagnostics,
            string.IsNullOrWhiteSpace(error) ? null : error,
            payload);
    }

    /// <summary>The detector or the process failed; no event is claimed.</summary>
    public static ShotEventResult CreateFailure(string error, string? payload = null) => new(
        ShotEventStatus.ProcessingError,
        Array.Empty<ShotEvent>(),
        new ShotEventCounts(),
        null,
        null,
        NoDiagnostics,
        string.IsNullOrWhiteSpace(error) ? "Shot-event detection failed without a message." : error,
        payload);

    public string PayloadStatusString() => StatusToPayloadString(Status);

    public static string StatusToPayloadString(ShotEventStatus status) => status switch
    {
        ShotEventStatus.ShotLikely => "shot_likely",
        ShotEventStatus.MotionPossible => "motion_possible",
        ShotEventStatus.NoEvent => "no_event",
        ShotEventStatus.InsufficientData => "insufficient_data",
        ShotEventStatus.ProcessingError => "processing_error",
        _ => "invalid_input",
    };

    public string Describe()
    {
        var summary = string.Format(
            CultureInfo.InvariantCulture,
            "{0} | {1} event(s), {2} shot(s) | {3}",
            StatusToPayloadString(Status),
            Events.Count,
            ShotCount,
            Counts.Describe());

        if (IsFailure && Error is { Length: > 0 })
        {
            summary += $" | {Error}";
        }

        return summary;
    }
}
