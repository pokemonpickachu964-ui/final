using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using OverlayAssistant.Core.Geometry;
using OverlayAssistant.Core.Tracking;

namespace OverlayAssistant.Core.Cue;

/// <summary>
/// Reads the cue detector's JSON payload (<c>tools/cue_detection.py</c>) into a validated
/// <see cref="CueDetectionResult"/>.
/// </summary>
/// <remarks>
/// <para>
/// The tool prints one flat object: <c>status</c>, <c>cue_ball_status</c>, <c>stick_status</c>,
/// <c>association</c>, an optional <c>cue_ball</c>/<c>runner_up</c>, an optional <c>stick</c> block
/// and <c>diagnostics</c>. Everything that must be consistent is checked here rather than trusted:
/// </para>
/// <list type="bullet">
/// <item><c>cue_detected</c> must carry a cue ball and <c>cue_ball_status = detected</c>.</item>
/// <item><c>detected</c> cannot appear under a status that is not <c>cue_detected</c>, so a
/// negative or ambiguous frame can never smuggle in a confirmed ball.</item>
/// <item>A reported stick must carry two endpoints, and <c>tip_at_ball</c> needs both ends.</item>
/// <item><c>ambiguous</c> and every failure status must explain itself, which is what stops a
/// broken run from looking like "no cue on the table".</item>
/// </list>
/// </remarks>
public static class CueDetectionParser
{
    public const string StatusCueDetected = "cue_detected";

    public const string StatusAmbiguous = "ambiguous";

    public const string StatusNoCue = "no_cue";

    public const string StatusNoTable = "no_table";

    public const string StatusInvalidInput = "invalid_input";

    /// <summary>Reported by the tool when the ball stage failed under it.</summary>
    public const string StatusProcessingError = "processing_error";

    public const string BallDetected = "detected";

    public const string BallAmbiguous = "ambiguous";

    public const string BallNotFound = "not_found";

    public const string BallNotAttempted = "not_attempted";

    public const string StickDetected = "detected";

    public const string StickPartial = "partial";

    public const string StickAmbiguous = "ambiguous";

    public const string StickNotFound = "not_found";

    public const string StickNotAttempted = "not_attempted";

    public const string AssociationTipAtBall = "tip_at_ball";

    public const string AssociationLineThroughBall = "line_through_ball";

    public const string AssociationNone = "none";

    /// <summary>Maps the payload status string onto the enum; null when it is not recognised.</summary>
    public static CueDetectionStatus? ParseStatus(string? status) =>
        status?.Trim().ToLowerInvariant() switch
        {
            StatusCueDetected => CueDetectionStatus.CueDetected,
            StatusAmbiguous => CueDetectionStatus.Ambiguous,
            StatusNoCue => CueDetectionStatus.NoCue,
            StatusNoTable => CueDetectionStatus.NoTable,
            StatusInvalidInput => CueDetectionStatus.InvalidInput,
            StatusProcessingError => CueDetectionStatus.ProcessingError,
            _ => null,
        };

    /// <summary>Maps the cue-ball status string; null when it is not recognised.</summary>
    public static CueBallStatus? ParseCueBallStatus(string? status) =>
        status?.Trim().ToLowerInvariant() switch
        {
            BallDetected => CueBallStatus.Detected,
            BallAmbiguous => CueBallStatus.Ambiguous,
            BallNotFound => CueBallStatus.NotFound,
            BallNotAttempted => CueBallStatus.NotAttempted,
            _ => null,
        };

    /// <summary>Maps the stick status string; null when it is not recognised.</summary>
    public static CueStickStatus? ParseStickStatus(string? status) =>
        status?.Trim().ToLowerInvariant() switch
        {
            StickDetected => CueStickStatus.Detected,
            StickPartial => CueStickStatus.Partial,
            StickAmbiguous => CueStickStatus.Ambiguous,
            StickNotFound => CueStickStatus.NotFound,
            StickNotAttempted => CueStickStatus.NotAttempted,
            _ => null,
        };

    /// <summary>Maps the association string; null when it is not recognised.</summary>
    public static CueStickAssociation? ParseAssociation(string? association) =>
        association?.Trim().ToLowerInvariant() switch
        {
            AssociationTipAtBall => CueStickAssociation.TipAtBall,
            AssociationLineThroughBall => CueStickAssociation.LineThroughBall,
            AssociationNone => CueStickAssociation.None,
            _ => null,
        };

    public static string ToPayloadString(CueDetectionStatus status) => status switch
    {
        CueDetectionStatus.CueDetected => StatusCueDetected,
        CueDetectionStatus.Ambiguous => StatusAmbiguous,
        CueDetectionStatus.NoCue => StatusNoCue,
        CueDetectionStatus.NoTable => StatusNoTable,
        CueDetectionStatus.ProcessingError => StatusProcessingError,
        _ => StatusInvalidInput,
    };

    public static string ToPayloadString(CueBallStatus status) => status switch
    {
        CueBallStatus.Detected => BallDetected,
        CueBallStatus.Ambiguous => BallAmbiguous,
        CueBallStatus.NotFound => BallNotFound,
        _ => BallNotAttempted,
    };

    public static string ToPayloadString(CueStickStatus status) => status switch
    {
        CueStickStatus.Detected => StickDetected,
        CueStickStatus.Partial => StickPartial,
        CueStickStatus.Ambiguous => StickAmbiguous,
        CueStickStatus.NotFound => StickNotFound,
        _ => StickNotAttempted,
    };

    public static string ToPayloadString(CueStickAssociation association) => association switch
    {
        CueStickAssociation.TipAtBall => AssociationTipAtBall,
        CueStickAssociation.LineThroughBall => AssociationLineThroughBall,
        _ => AssociationNone,
    };

    /// <summary>
    /// Parses a detector payload. Returns false with a reason when the payload cannot be trusted.
    /// </summary>
    public static bool TryParse(string? payload, out CueDetectionResult? result, out string error)
    {
        result = null;
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(payload))
        {
            error = "The cue detector produced no payload.";
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payload);
        }
        catch (JsonException ex)
        {
            error = $"The cue detector payload is not valid JSON: {ex.Message}";
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "The cue detector payload is not a JSON object.";
                return false;
            }

            var rawStatus = PayloadNotes.ReadString(root, "status");
            if (rawStatus is null)
            {
                error = "The cue detector payload has no status field.";
                return false;
            }

            var status = ParseStatus(rawStatus);
            if (status is null)
            {
                error = $"The cue detector reported an unknown status '{rawStatus}'.";
                return false;
            }

            if (status == CueDetectionStatus.ProcessingError)
            {
                // The tool reports this when the ball stage failed; it carries no geometry, only a
                // reason, which must be present so the failure is never silently empty.
                var failureDiagnostics = PayloadNotes.ReadDiagnostics(root);
                var failureReason = PayloadNotes.ReadString(root, "error");
                if (string.IsNullOrWhiteSpace(failureReason))
                {
                    failureReason = failureDiagnostics.TryGetValue("reason", out var note)
                        ? note
                        : null;
                }

                if (string.IsNullOrWhiteSpace(failureReason))
                {
                    error = "The cue detector reported 'processing_error' without a reason.";
                    return false;
                }

                result = CueDetectionResult.FromDetectorFailure(
                    failureReason!, payload!.Trim(), failureDiagnostics);
                return true;
            }

            if (!TryReadBallStatus(root, out var ballStatus, out error) ||
                !TryReadStickStatus(root, out var stickStatus, out error) ||
                !TryReadAssociation(root, out var association, out error))
            {
                return false;
            }

            if (!TryReadCandidate(root, "cue_ball", out var cueBall, out error) ||
                !TryReadCandidate(root, "runner_up", out var runnerUp, out error))
            {
                return false;
            }

            if (!TryReadStick(root, out var stick, out error))
            {
                return false;
            }

            if (!TryReadBoundary(root, out var boundary, out error))
            {
                return false;
            }

            var diagnostics = PayloadNotes.ReadDiagnostics(root);
            var reason = PayloadNotes.ReadString(root, "error");

            if (!CheckConsistency(
                    status.Value, ballStatus, stickStatus, association, cueBall, stick,
                    reason, diagnostics, rawStatus, out error))
            {
                return false;
            }

            try
            {
                result = CueDetectionResult.Create(
                    status.Value,
                    ballStatus,
                    stickStatus,
                    association,
                    cueBall,
                    runnerUp,
                    stick,
                    PayloadNotes.ReadString(root, "ball_status"),
                    PayloadNotes.TryReadInteger(root, "ball_count", out var ballCount)
                        ? ballCount
                        : 0,
                    boundary,
                    PayloadNotes.ReadString(root, "table_status"),
                    PayloadNotes.TryReadNumber(root, "table_confidence", out var tableConfidence)
                        ? tableConfidence
                        : 0.0,
                    PayloadNotes.TryReadNumber(root, "expected_radius", out var expectedRadius)
                        ? expectedRadius
                        : 0.0,
                    PayloadNotes.ReadTimestamp(root, "captured_at"),
                    PayloadNotes.ReadString(root, "processed_at"),
                    reason,
                    payload!.Trim(),
                    diagnostics);
            }
            catch (ArgumentException ex)
            {
                result = null;
                error = $"The cue detector payload is not self-consistent: {ex.Message}";
                return false;
            }

            return true;
        }
    }

    private static bool TryReadBallStatus(
        JsonElement root,
        out CueBallStatus status,
        out string error)
    {
        status = CueBallStatus.NotFound;
        error = string.Empty;

        var raw = PayloadNotes.ReadString(root, "cue_ball_status");
        if (raw is null)
        {
            return true;
        }

        var parsed = ParseCueBallStatus(raw);
        if (parsed is null)
        {
            error = $"The cue detector reported an unknown cue_ball_status '{raw}'.";
            return false;
        }

        status = parsed.Value;
        return true;
    }

    private static bool TryReadStickStatus(
        JsonElement root,
        out CueStickStatus status,
        out string error)
    {
        status = CueStickStatus.NotAttempted;
        error = string.Empty;

        var raw = PayloadNotes.ReadString(root, "stick_status");
        if (raw is null)
        {
            return true;
        }

        var parsed = ParseStickStatus(raw);
        if (parsed is null)
        {
            error = $"The cue detector reported an unknown stick_status '{raw}'.";
            return false;
        }

        status = parsed.Value;
        return true;
    }

    private static bool TryReadAssociation(
        JsonElement root,
        out CueStickAssociation association,
        out string error)
    {
        association = CueStickAssociation.None;
        error = string.Empty;

        var raw = PayloadNotes.ReadString(root, "association");
        if (raw is null)
        {
            return true;
        }

        var parsed = ParseAssociation(raw);
        if (parsed is null)
        {
            error = $"The cue detector reported an unknown association '{raw}'.";
            return false;
        }

        association = parsed.Value;
        return true;
    }

    private static bool TryReadCandidate(
        JsonElement root,
        string name,
        out CueBallCandidate? candidate,
        out string error)
    {
        candidate = null;
        error = string.Empty;

        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            error = $"The cue detector's {name} field is not an object.";
            return false;
        }

        if (!PayloadNotes.TryReadNumber(element, "cx", out var cx) ||
            !PayloadNotes.TryReadNumber(element, "cy", out var cy) ||
            !PayloadNotes.TryReadNumber(element, "r", out var radius))
        {
            error = $"The cue detector's {name} has no numeric cx/cy/r.";
            return false;
        }

        if (radius <= 0.0)
        {
            error = string.Format(
                CultureInfo.InvariantCulture,
                "The cue detector's {0} has a non-positive radius ({1}).",
                name,
                radius);
            return false;
        }

        if (!PayloadNotes.TryReadNumber(element, "confidence", out var confidence) ||
            confidence < 0.0 || confidence > 1.0)
        {
            error = $"The cue detector's {name} has an unusable confidence.";
            return false;
        }

        var evidence = element.TryGetProperty("evidence", out var block) &&
                       block.ValueKind == JsonValueKind.Object
            ? block
            : default;

        try
        {
            candidate = new CueBallCandidate(
                new PhysicalPoint(cx, cy),
                radius,
                confidence,
                PayloadNotes.ReadString(element, "colour_family"),
                ReadScore(evidence, "whiteness"),
                ReadScore(evidence, "brightness"),
                ReadScore(evidence, "uniformity"),
                ReadScore(evidence, "size"),
                ReadScore(evidence, "isolation"),
                ReadNumber(evidence, "saturation"),
                ReadNumber(evidence, "value"));
        }
        catch (ArgumentException ex)
        {
            error = $"The cue detector's {name} is not usable: {ex.Message}";
            return false;
        }

        return true;
    }

    private static bool TryReadStick(
        JsonElement root,
        out CueStickEstimate? stick,
        out string error)
    {
        stick = null;
        error = string.Empty;

        if (!root.TryGetProperty("stick", out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            error = "The cue detector's stick field is not an object.";
            return false;
        }

        if (!element.TryGetProperty("endpoints", out var endpoints) ||
            endpoints.ValueKind != JsonValueKind.Array || endpoints.GetArrayLength() != 2)
        {
            error = "The cue detector's stick has no two-point endpoints array.";
            return false;
        }

        var points = new PhysicalPoint[2];
        for (var index = 0; index < 2; index++)
        {
            if (!TryReadPoint(endpoints[index], out points[index]))
            {
                error = "A stick endpoint is not a two-number array.";
                return false;
            }
        }

        if (!PayloadNotes.TryReadNumber(element, "length_px", out var length) || length <= 0.0)
        {
            error = "The cue detector's stick has no positive length_px.";
            return false;
        }

        if (!PayloadNotes.TryReadNumber(element, "width_px", out var width) || width <= 0.0)
        {
            error = "The cue detector's stick has no positive width_px.";
            return false;
        }

        if (!PayloadNotes.TryReadNumber(element, "confidence", out var confidence) ||
            confidence < 0.0 || confidence > 1.0)
        {
            error = "The cue detector's stick has an unusable confidence.";
            return false;
        }

        var orientation = PayloadNotes.TryReadNumber(element, "orientation_deg", out var degrees)
            ? degrees
            : 0.0;
        var visible = PayloadNotes.TryReadNumber(element, "visible_fraction", out var fraction)
            ? fraction
            : 0.0;

        if (!TryReadOptionalPoint(element, "tip", out var tip, out error) ||
            !TryReadOptionalPoint(element, "butt", out var butt, out error))
        {
            return false;
        }

        double? offset = null;
        if (element.TryGetProperty("offset_from_cue_px", out var offsetElement) &&
            offsetElement.ValueKind != JsonValueKind.Null)
        {
            if (!PayloadNotes.TryReadNumber(offsetElement, out var parsedOffset))
            {
                error = "The cue detector's stick offset_from_cue_px is not a number.";
                return false;
            }

            offset = parsedOffset;
        }

        var truncated = PayloadNotes.TryReadBool(element, "truncated", out var isTruncated) &&
                        isTruncated;

        try
        {
            stick = new CueStickEstimate(
                Array.AsReadOnly(points),
                orientation,
                length,
                width,
                confidence,
                visible,
                tip,
                butt,
                offset,
                truncated);
        }
        catch (ArgumentException ex)
        {
            error = $"The cue detector's stick is not usable: {ex.Message}";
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

        if (!root.TryGetProperty("boundary", out var element) ||
            element.ValueKind != JsonValueKind.Array)
        {
            return true;
        }

        var points = new List<PhysicalPoint>(element.GetArrayLength());
        foreach (var entry in element.EnumerateArray())
        {
            if (!TryReadPoint(entry, out var point))
            {
                error = "A playable-region corner is not a two-number array.";
                return false;
            }

            points.Add(point);
        }

        boundary = points.AsReadOnly();
        return true;
    }

    private static bool TryReadOptionalPoint(
        JsonElement owner,
        string name,
        out PhysicalPoint? point,
        out string error)
    {
        point = null;
        error = string.Empty;

        if (!owner.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (!TryReadPoint(element, out var parsed))
        {
            error = string.Format(
                CultureInfo.InvariantCulture,
                "The cue detector's stick {0} is not a two-number array.",
                name);
            return false;
        }

        point = parsed;
        return true;
    }

    private static bool TryReadPoint(JsonElement element, out PhysicalPoint point)
    {
        point = PhysicalPoint.Zero;

        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() != 2 ||
            !PayloadNotes.TryReadNumber(element[0], out var x) ||
            !PayloadNotes.TryReadNumber(element[1], out var y))
        {
            return false;
        }

        point = new PhysicalPoint(x, y);
        return true;
    }

    private static double ReadScore(JsonElement owner, string name) =>
        owner.ValueKind == JsonValueKind.Object ? ReadNumber(owner, name) : 0.0;

    private static double ReadNumber(JsonElement owner, string name) =>
        owner.ValueKind == JsonValueKind.Object &&
        PayloadNotes.TryReadNumber(owner, name, out var value)
            ? value
            : 0.0;

    private static bool CheckConsistency(
        CueDetectionStatus status,
        CueBallStatus ballStatus,
        CueStickStatus stickStatus,
        CueStickAssociation association,
        CueBallCandidate? cueBall,
        CueStickEstimate? stick,
        string? reason,
        IReadOnlyDictionary<string, string> diagnostics,
        string rawStatus,
        out string error)
    {
        error = string.Empty;

        if (status == CueDetectionStatus.CueDetected)
        {
            if (cueBall is null)
            {
                error = "The cue detector reported 'cue_detected' without a cue_ball block.";
                return false;
            }

            if (ballStatus != CueBallStatus.Detected)
            {
                error = "The cue detector reported 'cue_detected' but cue_ball_status is not 'detected'.";
                return false;
            }
        }

        if (ballStatus == CueBallStatus.Detected && status != CueDetectionStatus.CueDetected)
        {
            error = string.Format(
                CultureInfo.InvariantCulture,
                "The cue detector reported cue_ball_status 'detected' under status '{0}'.",
                rawStatus);
            return false;
        }

        var stickReported = stickStatus is CueStickStatus.Detected or CueStickStatus.Partial
            or CueStickStatus.Ambiguous;

        if (stickReported && stick is null)
        {
            error = "The cue detector reported a stick without its geometry.";
            return false;
        }

        if (!stickReported && stick is not null)
        {
            error = string.Format(
                CultureInfo.InvariantCulture,
                "The cue detector carried stick geometry while stick_status is '{0}'.",
                ToPayloadString(stickStatus));
            return false;
        }

        if (association == CueStickAssociation.TipAtBall &&
            (stick is null || stick.Tip is null || stick.Butt is null))
        {
            error = "The cue detector claimed tip_at_ball without a stick tip and butt.";
            return false;
        }

        if (association != CueStickAssociation.None && stick is null)
        {
            error = "The cue detector claimed an association without a stick.";
            return false;
        }

        var explainsItself = !string.IsNullOrWhiteSpace(reason) ||
                             diagnostics.ContainsKey("overall_reason") ||
                             diagnostics.ContainsKey("cue_reason");

        if (status == CueDetectionStatus.Ambiguous && !explainsItself)
        {
            error = "The cue detector reported 'ambiguous' without a reason.";
            return false;
        }

        if ((status is CueDetectionStatus.NoTable or CueDetectionStatus.InvalidInput) &&
            !explainsItself)
        {
            error = string.Format(
                CultureInfo.InvariantCulture,
                "The cue detector reported '{0}' without a reason.",
                rawStatus);
            return false;
        }

        return true;
    }
}
