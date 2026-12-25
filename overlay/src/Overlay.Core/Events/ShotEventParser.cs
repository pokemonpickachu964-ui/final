using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using OverlayAssistant.Core.Geometry;
using OverlayAssistant.Core.Tracking;

namespace OverlayAssistant.Core.Events;

/// <summary>
/// Reads the JSON written by <c>tools/shot_events.py</c>.
/// </summary>
/// <remarks>
/// <para>
/// Parsing is where a payload either becomes trustworthy or is refused. The rules are the ones the
/// detectors already use: an unknown status is an error, a number that is not a finite number is an
/// error, and the result invariants in <see cref="ShotEventResult.Create"/> are applied, so a
/// payload that claims <c>shot_likely</c> without a shot event is rejected rather than believed.
/// </para>
/// <para>
/// Nothing here decides what a shot is; it only says what the payload claims and whether that claim
/// is internally consistent.
/// </para>
/// </remarks>
public static class ShotEventParser
{
    public const string StatusShotLikely = "shot_likely";

    public const string StatusMotionPossible = "motion_possible";

    public const string StatusNoEvent = "no_event";

    public const string StatusInsufficientData = "insufficient_data";

    public const string StatusInvalidInput = "invalid_input";

    public const string StatusProcessingError = "processing_error";

    public static bool TryParse(string? payload, out ShotEventResult? result, out string error)
    {
        result = null;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(payload))
        {
            error = "The shot-event payload is empty.";
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payload);
        }
        catch (JsonException ex)
        {
            error = $"The shot-event payload is not valid JSON: {ex.Message}";
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "The shot-event payload is not a JSON object.";
                return false;
            }

            var rawStatus = PayloadNotes.ReadString(root, "status");
            var status = ParseStatus(rawStatus);
            if (status is null)
            {
                error = rawStatus is null
                    ? "The shot-event payload has no status."
                    : $"The shot-event detector reported an unknown status '{rawStatus}'.";
                return false;
            }

            var events = new List<ShotEvent>();
            if (root.TryGetProperty("events", out var eventsElement))
            {
                if (eventsElement.ValueKind != JsonValueKind.Array)
                {
                    error = "The event list is not an array.";
                    return false;
                }

                foreach (var element in eventsElement.EnumerateArray())
                {
                    if (!TryReadEvent(element, out var shot, out error))
                    {
                        return false;
                    }

                    events.Add(shot!);
                }
            }

            if (!TryReadCounts(root, events, out var counts, out error))
            {
                return false;
            }

            var diagnostics = PayloadNotes.ReadDiagnostics(root);
            var message = PayloadNotes.ReadString(root, "error");
            var startedAt = PayloadNotes.ReadTimestamp(root, "started_at");
            var processedAt = PayloadNotes.ReadTimestamp(root, "processed_at");
            var kept = string.IsNullOrWhiteSpace(payload) ? null : payload!.Trim();

            try
            {
                result = ShotEventResult.Create(
                    status.Value,
                    events,
                    counts,
                    startedAt,
                    processedAt,
                    diagnostics,
                    message,
                    kept);
            }
            catch (ArgumentException ex)
            {
                error = $"The shot-event payload contradicts itself: {ex.Message}";
                return false;
            }

            return true;
        }
    }

    public static ShotEventStatus? ParseStatus(string? status) => status switch
    {
        StatusShotLikely => ShotEventStatus.ShotLikely,
        StatusMotionPossible => ShotEventStatus.MotionPossible,
        StatusNoEvent => ShotEventStatus.NoEvent,
        StatusInsufficientData => ShotEventStatus.InsufficientData,
        StatusProcessingError => ShotEventStatus.ProcessingError,
        StatusInvalidInput => ShotEventStatus.InvalidInput,
        _ => null,
    };

    /// <summary>True when the exit code the CLI is documented to use matches the payload.</summary>
    public static bool ExitCodeMatches(int exitCode, ShotEventStatus status) => status switch
    {
        ShotEventStatus.ShotLikely => exitCode == 0,
        ShotEventStatus.NoEvent => exitCode == 2,
        ShotEventStatus.InsufficientData => exitCode == 4,
        ShotEventStatus.MotionPossible => exitCode == 5,
        _ => exitCode == 3,
    };

    private static bool TryReadEvent(JsonElement element, out ShotEvent? shot, out string error)
    {
        shot = null;
        error = string.Empty;

        if (element.ValueKind != JsonValueKind.Object)
        {
            error = "An event is not a JSON object.";
            return false;
        }

        var status = ParseStatus(PayloadNotes.ReadString(element, "status"));
        if (status is not (ShotEventStatus.ShotLikely or ShotEventStatus.MotionPossible))
        {
            error = "An event carries a status that only a result may carry.";
            return false;
        }

        if (!PayloadNotes.TryReadNumber(element, "confidence", out var confidence))
        {
            error = "An event has no confidence.";
            return false;
        }

        PayloadNotes.TryReadInteger(element, "event_id", out var eventId);
        PayloadNotes.TryReadInteger(element, "start_frame", out var startFrame);
        PayloadNotes.TryReadInteger(element, "end_frame", out var endFrame);
        PayloadNotes.TryReadInteger(element, "steps", out var steps);
        PayloadNotes.TryReadBool(element, "ended_by_failure", out var endedByFailure);
        var complete = !PayloadNotes.TryReadBool(element, "complete", out var declared) || declared;

        var tracks = new List<ShotEventTrack>();
        if (element.TryGetProperty("tracks", out var tracksElement) &&
            tracksElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var trackElement in tracksElement.EnumerateArray())
            {
                if (!TryReadTrack(trackElement, out var track, out error))
                {
                    return false;
                }

                tracks.Add(track!);
            }
        }

        double? cueScore = null;
        bool? stickBefore = null;
        bool? stickAfter = null;
        if (element.TryGetProperty("cue", out var cue) && cue.ValueKind == JsonValueKind.Object)
        {
            if (PayloadNotes.TryReadNumber(cue, "score", out var score))
            {
                cueScore = score;
            }

            if (PayloadNotes.TryReadBool(cue, "stick_before", out var before))
            {
                stickBefore = before;
            }

            if (PayloadNotes.TryReadBool(cue, "stick_after", out var after))
            {
                stickAfter = after;
            }
        }

        var evidence = element.TryGetProperty("evidence", out var evidenceElement)
            ? ReadNotes(evidenceElement)
            : null;

        var reasons = new List<string>();
        if (element.TryGetProperty("reasons", out var reasonsElement) &&
            reasonsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var reason in reasonsElement.EnumerateArray())
            {
                if (reason.ValueKind == JsonValueKind.String &&
                    reason.GetString() is { Length: > 0 } text)
                {
                    reasons.Add(text);
                }
            }
        }

        try
        {
            shot = new ShotEvent(
                eventId,
                status.Value,
                PayloadNotes.ReadString(element, "kind"),
                confidence,
                startFrame,
                endFrame,
                steps,
                tracks,
                evidence,
                reasons,
                PayloadNotes.ReadTimestamp(element, "started_at"),
                PayloadNotes.ReadTimestamp(element, "ended_at"),
                endedByFailure,
                complete,
                cueScore,
                stickBefore,
                stickAfter);
        }
        catch (ArgumentException ex)
        {
            error = $"An event is not usable: {ex.Message}";
            return false;
        }

        return true;
    }

    private static bool TryReadTrack(JsonElement element, out ShotEventTrack? track, out string error)
    {
        track = null;
        error = string.Empty;

        if (element.ValueKind != JsonValueKind.Object)
        {
            error = "A track entry is not a JSON object.";
            return false;
        }

        if (!PayloadNotes.TryReadInteger(element, "track_id", out var trackId))
        {
            error = "A track entry has no track_id.";
            return false;
        }

        PayloadNotes.TryReadNumber(element, "displacement_radii", out var displacement);
        PayloadNotes.TryReadNumber(element, "relative_radii", out var relative);

        var start = ReadPoint(element, "from");
        var end = ReadPoint(element, "to");

        try
        {
            track = new ShotEventTrack(
                trackId,
                PayloadNotes.ReadString(element, "colour_family"),
                displacement,
                relative,
                start,
                end);
        }
        catch (ArgumentException ex)
        {
            error = $"A track entry is not usable: {ex.Message}";
            return false;
        }

        return true;
    }

    private static PhysicalPoint? ReadPoint(JsonElement owner, string name)
    {
        if (!owner.TryGetProperty(name, out var element) ||
            element.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var values = new List<double>(2);
        foreach (var item in element.EnumerateArray())
        {
            if (!PayloadNotes.TryReadNumber(item, out var value))
            {
                return null;
            }

            values.Add(value);
        }

        return values.Count == 2 ? new PhysicalPoint(values[0], values[1]) : null;
    }

    private static bool TryReadCounts(
        JsonElement root,
        IReadOnlyList<ShotEvent> events,
        out ShotEventCounts counts,
        out string error)
    {
        counts = new ShotEventCounts();
        error = string.Empty;

        var element = default(JsonElement);
        var hasCounts = root.TryGetProperty("counts", out element) &&
                        element.ValueKind == JsonValueKind.Object;

        var shots = 0;
        foreach (var shot in events)
        {
            if (shot.IsShot)
            {
                shots++;
            }
        }

        counts = new ShotEventCounts
        {
            FramesReceived = ReadInt(element, hasCounts, "frames_received"),
            FramesUsed = ReadInt(element, hasCounts, "frames_used"),
            FramesFailed = ReadInt(element, hasCounts, "frames_failed"),
            StepsMeasured = ReadInt(element, hasCounts, "steps_measured"),
            StepsSkipped = ReadInt(element, hasCounts, "steps_skipped"),
            DroppedFrames = ReadInt(element, hasCounts, "dropped_frames"),
            EventCount = events.Count,
            ShotCount = shots,
        };

        if (counts.FramesUsed < 0 || counts.FramesFailed < 0 || counts.DroppedFrames < 0)
        {
            error = "The frame counts in the payload are negative.";
            return false;
        }

        return true;
    }

    private static int ReadInt(JsonElement owner, bool available, string name)
    {
        if (!available || !PayloadNotes.TryReadInteger(owner, name, out var value) || value < 0)
        {
            return 0;
        }

        return value;
    }

    private static IReadOnlyDictionary<string, string> ReadNotes(JsonElement element)
    {
        var notes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (element.ValueKind != JsonValueKind.Object)
        {
            return notes;
        }

        foreach (var property in element.EnumerateObject())
        {
            notes[property.Name] = property.Value.ValueKind switch
            {
                JsonValueKind.Number => property.Value.GetDouble().ToString(
                    "0.###", CultureInfo.InvariantCulture),
                JsonValueKind.String => property.Value.GetString() ?? string.Empty,
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => property.Value.GetRawText(),
            };
        }

        return notes;
    }
}
