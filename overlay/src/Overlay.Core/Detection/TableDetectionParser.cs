using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Detection;

/// <summary>
/// Reads the detector's JSON payload into a validated <see cref="TableDetectionResult"/>.
/// </summary>
/// <remarks>
/// The parser is deliberately strict about the one rule that protects the UI: a payload can
/// only be drawn when the status is "found" *and* it carries four corners. A "not_found"
/// payload that also contains a boundary is rejected rather than trusted, so a broken detector
/// or a truncated file can never paint a boundary on the desktop.
/// </remarks>
public static class TableDetectionParser
{
    public const string StatusFound = "found";

    public const string StatusNotFound = "not_found";

    public const string StatusInvalidInput = "invalid_input";

    public const string StatusProcessingError = "processing_error";

    /// <summary>Maps the payload status string onto the enum; null when it is not recognised.</summary>
    public static TableDetectionStatus? ParseStatus(string? status)
    {
        if (status is null)
        {
            return null;
        }

        return status.Trim().ToLowerInvariant() switch
        {
            StatusFound => TableDetectionStatus.Found,
            StatusNotFound => TableDetectionStatus.NotFound,
            StatusInvalidInput => TableDetectionStatus.InvalidInput,
            StatusProcessingError => TableDetectionStatus.ProcessingError,
            _ => null,
        };
    }

    public static string ToPayloadString(TableDetectionStatus status) => status switch
    {
        TableDetectionStatus.Found => StatusFound,
        TableDetectionStatus.NotFound => StatusNotFound,
        TableDetectionStatus.InvalidInput => StatusInvalidInput,
        TableDetectionStatus.ProcessingError => StatusProcessingError,
        _ => StatusProcessingError,
    };

    /// <summary>
    /// Parses a detector payload. Returns false with a reason when the payload cannot be
    /// trusted; the caller turns that into a processing-error result.
    /// </summary>
    public static bool TryParse(
        string? payload,
        out TableDetectionResult? result,
        out string error)
    {
        result = null;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(payload))
        {
            error = "The detector produced no payload.";
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payload);
        }
        catch (JsonException ex)
        {
            error = $"The detector payload is not valid JSON: {ex.Message}";
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "The detector payload is not a JSON object.";
                return false;
            }

            if (!root.TryGetProperty("status", out var statusElement) ||
                statusElement.ValueKind != JsonValueKind.String)
            {
                error = "The detector payload has no status field.";
                return false;
            }

            var rawStatus = statusElement.GetString();
            var status = ParseStatus(rawStatus);
            if (status is null)
            {
                error = $"The detector reported an unknown status '{rawStatus}'.";
                return false;
            }

            if (!TryReadConfidence(root, out var confidence, out error))
            {
                return false;
            }

            var capturedAt = ReadTimestamp(root, "captured_at");
            var processedAt = ReadTimestamp(root, "processed_at") ?? DateTimeOffset.UtcNow;
            var reason = ReadString(root, "error");
            var diagnostics = payload.Trim();

            if (status == TableDetectionStatus.Found)
            {
                if (!TryReadBoundary(root, out var boundary, out error))
                {
                    return false;
                }

                result = TableDetectionResult.CreateFound(
                    confidence, boundary, capturedAt, processedAt, diagnostics);
                return true;
            }

            if (HasBoundary(root))
            {
                error = "The detector payload contains a boundary but does not report a found table.";
                return false;
            }

            if (status == TableDetectionStatus.NotFound)
            {
                result = TableDetectionResult.CreateNotFound(
                    confidence, capturedAt, processedAt, reason, diagnostics);
                return true;
            }

            result = TableDetectionResult.CreateFailure(
                status.Value, reason ?? "The detector reported a failure.", diagnostics);
            return true;
        }
    }

    private static bool TryReadConfidence(JsonElement root, out double confidence, out string error)
    {
        confidence = 0.0;
        error = string.Empty;

        if (!root.TryGetProperty("confidence", out var element) ||
            element.ValueKind != JsonValueKind.Number ||
            !element.TryGetDouble(out confidence))
        {
            error = "The detector payload has no numeric confidence field.";
            return false;
        }

        if (double.IsNaN(confidence) || double.IsInfinity(confidence) ||
            confidence < 0.0 || confidence > 1.0)
        {
            error = string.Format(
                CultureInfo.InvariantCulture,
                "The detector reported an out-of-range confidence ({0}).",
                confidence);
            return false;
        }

        return true;
    }

    private static bool TryReadBoundary(
        JsonElement root,
        out IReadOnlyList<PhysicalPoint> boundary,
        out string error)
    {
        boundary = Array.Empty<PhysicalPoint>();
        error = string.Empty;

        if (!root.TryGetProperty("boundary", out var element) || element.ValueKind != JsonValueKind.Array)
        {
            error = "The detector reported a found table without a boundary array.";
            return false;
        }

        var corners = new List<PhysicalPoint>(TableDetectionResult.BoundaryCornerCount);

        foreach (var corner in element.EnumerateArray())
        {
            if (corner.ValueKind != JsonValueKind.Array || corner.GetArrayLength() != 2)
            {
                error = "A boundary corner is not a two-element [x, y] array.";
                return false;
            }

            var x = corner[0];
            var y = corner[1];
            if (x.ValueKind != JsonValueKind.Number || y.ValueKind != JsonValueKind.Number ||
                !x.TryGetDouble(out var px) || !y.TryGetDouble(out var py))
            {
                error = "A boundary corner contains a non-numeric coordinate.";
                return false;
            }

            if (double.IsNaN(px) || double.IsNaN(py) || double.IsInfinity(px) || double.IsInfinity(py))
            {
                error = "A boundary corner contains a non-finite coordinate.";
                return false;
            }

            corners.Add(new PhysicalPoint(px, py));
        }

        if (corners.Count != TableDetectionResult.BoundaryCornerCount)
        {
            error = string.Format(
                CultureInfo.InvariantCulture,
                "The boundary has {0} corners; exactly {1} are required.",
                corners.Count,
                TableDetectionResult.BoundaryCornerCount);
            return false;
        }

        boundary = corners.AsReadOnly();
        return true;
    }

    private static bool HasBoundary(JsonElement root) =>
        root.TryGetProperty("boundary", out var element) &&
        element.ValueKind == JsonValueKind.Array &&
        element.GetArrayLength() > 0;

    private static string? ReadString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var value = element.GetString();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static DateTimeOffset? ReadTimestamp(JsonElement root, string name)
    {
        var raw = ReadString(root, name);
        if (raw is null)
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var parsed)
            ? parsed
            : null;
    }
}
