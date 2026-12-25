using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Tracking;

/// <summary>
/// Reads the tracker's JSON payload (<c>tools/ball_tracking.py</c>) into a validated
/// <see cref="BallTrackingResult"/>.
/// </summary>
/// <remarks>
/// <para>
/// The tracker prints <c>{"frames": [...], "final": {...}, "detections": [...]}</c>; only the
/// <c>final</c> block is read here, because that is the state of the table now.
/// </para>
/// <para>
/// Two consistency rules are enforced rather than trusted. A <c>tracked</c> status must carry at
/// least one track, and a <c>no_tracks</c> status must carry none - so an empty render can never
/// be produced by a contradictory payload. A failure status must explain itself in
/// <c>diagnostics.reason</c>, which is what stops "detection failed" from looking like
/// "no balls on the table".
/// </para>
/// </remarks>
public static class BallTrackingParser
{
    public const string StatusTracked = "tracked";

    public const string StatusNoTracks = "no_tracks";

    public const string StatusDetectionFailed = "detection_failed";

    public const string StatusInvalidInput = "invalid_input";

    /// <summary>Maps the payload status string onto the enum; null when it is not recognised.</summary>
    public static BallTrackingStatus? ParseStatus(string? status)
    {
        if (status is null)
        {
            return null;
        }

        return status.Trim().ToLowerInvariant() switch
        {
            StatusTracked => BallTrackingStatus.Tracked,
            StatusNoTracks => BallTrackingStatus.NoTracks,
            StatusDetectionFailed => BallTrackingStatus.DetectionFailed,
            StatusInvalidInput => BallTrackingStatus.InvalidInput,
            _ => null,
        };
    }

    public static string ToPayloadString(BallTrackingStatus status) => status switch
    {
        BallTrackingStatus.Tracked => StatusTracked,
        BallTrackingStatus.NoTracks => StatusNoTracks,
        BallTrackingStatus.DetectionFailed => StatusDetectionFailed,
        BallTrackingStatus.InvalidInput => StatusInvalidInput,
        _ => StatusNoTracks,
    };

    /// <summary>
    /// Parses a tracker payload. Returns false with a reason when the payload cannot be trusted.
    /// </summary>
    public static bool TryParse(
        string? payload,
        out BallTrackingResult? result,
        out string error)
    {
        result = null;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(payload))
        {
            error = "The tracker produced no payload.";
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payload);
        }
        catch (JsonException ex)
        {
            error = $"The tracker payload is not valid JSON: {ex.Message}";
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "The tracker payload is not a JSON object.";
                return false;
            }

            if (!root.TryGetProperty("final", out var final) ||
                final.ValueKind != JsonValueKind.Object)
            {
                error = "The tracker payload has no final frame block.";
                return false;
            }

            if (!final.TryGetProperty("status", out var statusElement) ||
                statusElement.ValueKind != JsonValueKind.String)
            {
                error = "The tracker payload has no status field.";
                return false;
            }

            var rawStatus = statusElement.GetString();
            var status = ParseStatus(rawStatus);
            if (status is null)
            {
                error = $"The tracker reported an unknown status '{rawStatus}'.";
                return false;
            }

            var diagnostics = PayloadNotes.ReadDiagnostics(final);
            var reason = PayloadNotes.ReadString(final, "reason");

            if (!TryReadTracks(final, out var tracks, out error))
            {
                return false;
            }

            if (!TryCheckCounts(final, tracks.Count, out error))
            {
                return false;
            }

            if (!TryReadRegionShift(final, out var shiftX, out var shiftY, out error))
            {
                return false;
            }

            if (status == BallTrackingStatus.Tracked && tracks.Count == 0)
            {
                error = "The tracker reported 'tracked' but carries no tracks.";
                return false;
            }

            if (status == BallTrackingStatus.NoTracks && tracks.Count > 0)
            {
                error = "The tracker reported 'no_tracks' but carries tracks.";
                return false;
            }

            if ((status is BallTrackingStatus.DetectionFailed or BallTrackingStatus.InvalidInput) &&
                string.IsNullOrWhiteSpace(reason))
            {
                error = string.Format(
                    CultureInfo.InvariantCulture,
                    "The tracker reported '{0}' without a reason.",
                    rawStatus);
                return false;
            }

            var frameIndex = PayloadNotes.TryReadInteger(final, "frame_index", out var index)
                ? index
                : -1;

            result = BallTrackingResult.Create(
                status.Value,
                tracks,
                frameIndex,
                PayloadNotes.ReadTimestamp(final, "timestamp"),
                shiftX,
                shiftY,
                reason,
                payload.Trim(),
                diagnostics);
            return true;
        }
    }

    private static bool TryReadTracks(
        JsonElement final,
        out IReadOnlyList<TrackedBall> tracks,
        out string error)
    {
        tracks = Array.Empty<TrackedBall>();
        error = string.Empty;

        if (!final.TryGetProperty("tracks", out var element) ||
            element.ValueKind != JsonValueKind.Array)
        {
            if (final.TryGetProperty("tracks", out var wrongKind))
            {
                error = $"The tracker payload's tracks field is {wrongKind.ValueKind}, not an array.";
                return false;
            }

            return true;
        }

        var parsed = new List<TrackedBall>();
        var identifiers = new HashSet<int>();

        foreach (var entry in element.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                error = "A track entry is not a JSON object.";
                return false;
            }

            if (!PayloadNotes.TryReadInteger(entry, "track_id", out var trackId) || trackId < 1)
            {
                error = "A track entry has no usable track_id.";
                return false;
            }

            if (!identifiers.Add(trackId))
            {
                error = string.Format(
                    CultureInfo.InvariantCulture,
                    "Two track entries share the id {0}.",
                    trackId);
                return false;
            }

            if (!PayloadNotes.TryReadNumber(entry, "cx", out var cx) ||
                !PayloadNotes.TryReadNumber(entry, "cy", out var cy) ||
                !PayloadNotes.TryReadNumber(entry, "r", out var radius))
            {
                error = $"Track {trackId} has no numeric cx/cy/r.";
                return false;
            }

            if (radius <= 0.0)
            {
                error = string.Format(
                    CultureInfo.InvariantCulture,
                    "Track {0} has a non-positive radius ({1}).",
                    trackId,
                    radius);
                return false;
            }

            if (!TryReadState(entry, out var state, out error))
            {
                return false;
            }

            var confidence = 0.0;
            if (entry.TryGetProperty("confidence", out var confidenceElement) &&
                (!PayloadNotes.TryReadNumber(confidenceElement, out confidence) ||
                 confidence < 0.0 || confidence > 1.0))
            {
                error = $"Track {trackId} has an unusable confidence.";
                return false;
            }

            parsed.Add(new TrackedBall(
                trackId,
                new PhysicalPoint(cx, cy),
                radius,
                state,
                confidence,
                PayloadNotes.ReadString(entry, "colour_family"),
                ReadCounter(entry, "hits", 1),
                ReadCounter(entry, "misses", 0),
                ReadCounter(entry, "age", 1),
                !PayloadNotes.TryReadBool(entry, "observed", out var observed) || observed));
        }

        tracks = parsed.AsReadOnly();
        return true;
    }

    private static bool TryReadState(
        JsonElement entry,
        out TrackedBallState state,
        out string error)
    {
        state = TrackedBallState.Tentative;
        error = string.Empty;

        if (!entry.TryGetProperty("state", out var element) ||
            element.ValueKind != JsonValueKind.String)
        {
            error = "A track entry has no state.";
            return false;
        }

        switch (element.GetString()?.Trim().ToLowerInvariant())
        {
            case "tentative":
                state = TrackedBallState.Tentative;
                return true;
            case "active":
                state = TrackedBallState.Active;
                return true;
            case "lost":
                state = TrackedBallState.Lost;
                return true;
            default:
                error = "A track entry has an unknown state.";
                return false;
        }
    }

    private static int ReadCounter(JsonElement entry, string name, int fallback) =>
        PayloadNotes.TryReadInteger(entry, name, out var value) && value >= 0 ? value : fallback;

    private static bool TryCheckCounts(JsonElement final, int actual, out string error)
    {
        error = string.Empty;

        if (!final.TryGetProperty("counts", out var counts) ||
            counts.ValueKind != JsonValueKind.Object)
        {
            return true;
        }

        if (!PayloadNotes.TryReadInteger(counts, "tracks", out var reported))
        {
            return true;
        }

        if (reported != actual)
        {
            error = string.Format(
                CultureInfo.InvariantCulture,
                "The tracker payload claims {0} track(s) but carries {1}.",
                reported,
                actual);
            return false;
        }

        return true;
    }

    private static bool TryReadRegionShift(
        JsonElement final,
        out double shiftX,
        out double shiftY,
        out string error)
    {
        shiftX = 0.0;
        shiftY = 0.0;
        error = string.Empty;

        if (!final.TryGetProperty("region_shift", out var element))
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() != 2 ||
            !PayloadNotes.TryReadNumber(element[0], out shiftX) ||
            !PayloadNotes.TryReadNumber(element[1], out shiftY))
        {
            error = "The tracker payload's region_shift is not a two-number array.";
            return false;
        }

        return true;
    }
}
