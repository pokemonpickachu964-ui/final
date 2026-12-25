using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Tracking;

/// <summary>
/// Reads the ball detector's JSON payload into a validated <see cref="BallDetectionResult"/>.
/// </summary>
/// <remarks>
/// The parser enforces the rules that keep the UI honest rather than trusting the detector:
/// a payload may only be drawn as balls when the status is <c>balls_found</c> and it carries at
/// least one usable ball; a negative status may not smuggle balls in; and a failure status can
/// never be read as "no balls". Anything inconsistent is rejected, and the caller turns that
/// rejection into a processing-error result.
/// </remarks>
public static class BallDetectionParser
{
    public const string StatusBallsFound = "balls_found";

    public const string StatusNoBalls = "no_balls";

    public const string StatusNoTable = "no_table";

    public const string StatusInvalidInput = "invalid_input";

    public const string StatusProcessingError = "processing_error";

    /// <summary>Maps the payload status string onto the enum; null when it is not recognised.</summary>
    public static BallDetectionStatus? ParseStatus(string? status)
    {
        if (status is null)
        {
            return null;
        }

        return status.Trim().ToLowerInvariant() switch
        {
            StatusBallsFound => BallDetectionStatus.BallsFound,
            StatusNoBalls => BallDetectionStatus.NoBalls,
            StatusNoTable => BallDetectionStatus.NoTable,
            StatusInvalidInput => BallDetectionStatus.InvalidInput,
            StatusProcessingError => BallDetectionStatus.ProcessingError,
            _ => null,
        };
    }

    public static string ToPayloadString(BallDetectionStatus status) => status switch
    {
        BallDetectionStatus.BallsFound => StatusBallsFound,
        BallDetectionStatus.NoBalls => StatusNoBalls,
        BallDetectionStatus.NoTable => StatusNoTable,
        BallDetectionStatus.InvalidInput => StatusInvalidInput,
        _ => StatusProcessingError,
    };

    /// <summary>
    /// Parses a detector payload. Returns false with a reason when the payload cannot be trusted.
    /// </summary>
    public static bool TryParse(
        string? payload,
        out BallDetectionResult? result,
        out string error)
    {
        result = null;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(payload))
        {
            error = "The ball detector produced no payload.";
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payload);
        }
        catch (JsonException ex)
        {
            error = $"The ball detector payload is not valid JSON: {ex.Message}";
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "The ball detector payload is not a JSON object.";
                return false;
            }

            if (!root.TryGetProperty("status", out var statusElement) ||
                statusElement.ValueKind != JsonValueKind.String)
            {
                error = "The ball detector payload has no status field.";
                return false;
            }

            var rawStatus = statusElement.GetString();
            var status = ParseStatus(rawStatus);
            if (status is null)
            {
                error = $"The ball detector reported an unknown status '{rawStatus}'.";
                return false;
            }

            if (!TryReadConfidence(root, "table_confidence", out var tableConfidence, out error))
            {
                return false;
            }

            var trimmed = payload.Trim();
            var capturedAt = PayloadNotes.ReadTimestamp(root, "captured_at");
            var processedAt = PayloadNotes.ReadTimestamp(root, "processed_at") ?? DateTimeOffset.UtcNow;
            var reason = PayloadNotes.ReadString(root, "error");
            var diagnostics = PayloadNotes.ReadDiagnostics(root);

            if (status == BallDetectionStatus.BallsFound)
            {
                if (!TryReadBalls(root, out var balls, out error))
                {
                    return false;
                }

                if (!TryCheckCount(root, balls.Count, out error))
                {
                    return false;
                }

                if (!TryReadBoundary(root, out var boundary, out error))
                {
                    return false;
                }

                result = BallDetectionResult.CreateBallsFound(
                    balls, tableConfidence, boundary, capturedAt, processedAt, trimmed, diagnostics);
                return true;
            }

            if (HasBalls(root))
            {
                error = "The ball detector payload carries balls but does not report balls_found.";
                return false;
            }

            if (!TryCheckCount(root, 0, out error))
            {
                return false;
            }

            if (status == BallDetectionStatus.NoBalls)
            {
                if (!TryReadBoundary(root, out var emptyBoundary, out error))
                {
                    return false;
                }

                result = BallDetectionResult.CreateNoBalls(
                    tableConfidence,
                    emptyBoundary,
                    capturedAt,
                    processedAt,
                    reason,
                    trimmed,
                    diagnostics);
                return true;
            }

            if (status == BallDetectionStatus.NoTable)
            {
                if (HasBoundary(root))
                {
                    error = "The ball detector reported no table but still carried a region.";
                    return false;
                }

                result = BallDetectionResult.CreateNoTable(
                    tableConfidence, capturedAt, processedAt, reason, trimmed, diagnostics);
                return true;
            }

            result = BallDetectionResult.CreateFailure(
                status.Value,
                reason ?? "The ball detector reported a failure.",
                trimmed,
                diagnostics);
            return true;
        }
    }

    private static bool TryReadBalls(
        JsonElement root,
        out IReadOnlyList<DetectedBall> balls,
        out string error)
    {
        balls = Array.Empty<DetectedBall>();
        error = string.Empty;

        if (!root.TryGetProperty("balls", out var element) || element.ValueKind != JsonValueKind.Array)
        {
            error = "The ball detector reported balls_found without a balls array.";
            return false;
        }

        var parsed = new List<DetectedBall>();

        foreach (var entry in element.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                error = "A ball entry is not a JSON object.";
                return false;
            }

            if (!PayloadNotes.TryReadNumber(entry, "cx", out var cx) ||
                !PayloadNotes.TryReadNumber(entry, "cy", out var cy) ||
                !PayloadNotes.TryReadNumber(entry, "r", out var radius))
            {
                error = "A ball entry has no numeric cx/cy/r.";
                return false;
            }

            if (!TryReadConfidence(entry, "confidence", out var confidence, out error))
            {
                return false;
            }

            if (double.IsNaN(radius) || double.IsInfinity(radius) || radius <= 0.0)
            {
                error = string.Format(
                    CultureInfo.InvariantCulture,
                    "A ball entry has a non-positive radius ({0}).",
                    radius);
                return false;
            }

            parsed.Add(new DetectedBall(
                new PhysicalPoint(cx, cy),
                radius,
                confidence,
                PayloadNotes.ReadString(entry, "colour_family"),
                PayloadNotes.ReadString(entry, "classification")));
        }

        if (parsed.Count == 0)
        {
            error = "The ball detector reported balls_found with an empty balls array.";
            return false;
        }

        balls = parsed.AsReadOnly();
        return true;
    }

    private static bool TryReadBoundary(
        JsonElement root,
        out IReadOnlyList<PhysicalPoint> boundary,
        out string error)
    {
        boundary = Array.Empty<PhysicalPoint>();
        error = string.Empty;

        if (!root.TryGetProperty("boundary", out var element) ||
            element.ValueKind != JsonValueKind.Array ||
            element.GetArrayLength() == 0)
        {
            // A missing or empty region is allowed for a negative result; nothing is drawn.
            return true;
        }

        if (element.GetArrayLength() != 4)
        {
            error = string.Format(
                CultureInfo.InvariantCulture,
                "The reported table region has {0} corners; exactly 4 are required.",
                element.GetArrayLength());
            return false;
        }

        var corners = new PhysicalPoint[4];
        var index = 0;

        foreach (var corner in element.EnumerateArray())
        {
            if (corner.ValueKind != JsonValueKind.Array || corner.GetArrayLength() != 2)
            {
                error = "A table region corner is not a two-element [x, y] array.";
                return false;
            }

            if (!PayloadNotes.TryReadNumber(corner[0], out var x) ||
                !PayloadNotes.TryReadNumber(corner[1], out var y))
            {
                error = "A table region corner contains a non-numeric coordinate.";
                return false;
            }

            corners[index] = new PhysicalPoint(x, y);
            index++;
        }

        boundary = Array.AsReadOnly(corners);
        return true;
    }

    private static bool TryCheckCount(JsonElement root, int actual, out string error)
    {
        error = string.Empty;

        if (!root.TryGetProperty("count", out var element))
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var count))
        {
            error = "The ball detector payload has a non-numeric count field.";
            return false;
        }

        if (count != actual)
        {
            error = string.Format(
                CultureInfo.InvariantCulture,
                "The ball detector payload claims {0} ball(s) but carries {1}.",
                count,
                actual);
            return false;
        }

        return true;
    }

    private static bool TryReadConfidence(
        JsonElement owner,
        string name,
        out double confidence,
        out string error)
    {
        confidence = 0.0;
        error = string.Empty;

        if (!owner.TryGetProperty(name, out var element))
        {
            // Absent confidence is tolerated and treated as zero; it is never assumed to be good.
            return true;
        }

        if (element.ValueKind != JsonValueKind.Number || !element.TryGetDouble(out confidence))
        {
            error = $"The ball detector payload has a non-numeric {name} field.";
            return false;
        }

        if (double.IsNaN(confidence) || double.IsInfinity(confidence) ||
            confidence < 0.0 || confidence > 1.0)
        {
            error = string.Format(
                CultureInfo.InvariantCulture,
                "The ball detector reported an out-of-range {0} ({1}).",
                name,
                confidence);
            return false;
        }

        return true;
    }

    private static bool HasBalls(JsonElement root) =>
        root.TryGetProperty("balls", out var element) &&
        element.ValueKind == JsonValueKind.Array &&
        element.GetArrayLength() > 0;

    private static bool HasBoundary(JsonElement root) =>
        root.TryGetProperty("boundary", out var element) &&
        element.ValueKind == JsonValueKind.Array &&
        element.GetArrayLength() > 0;
}
