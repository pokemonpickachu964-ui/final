using System;
using OverlayAssistant.Core.Cue;

namespace OverlayAssistant.Core.Tests;

/// <summary>
/// The cue parser: field names from the real tool, and the consistency rules that stop a broken or
/// contradictory payload from becoming a confident answer.
/// </summary>
public static class CueParsingTests
{
    public static void Run()
    {
        Detected();
        Partial();
        DetectedWithoutStick();
        Ambiguous();
        Negatives();
        Failures();
        Rejections();
        StatusStrings();
    }

    private static CueDetectionResult Parse(string payload)
    {
        var parsed = CueDetectionParser.TryParse(payload, out var result, out var error);
        Check.True(parsed, "payload parses (" + error + ")");
        Check.NotNull(result, "parsed result is present");
        return result!;
    }

    private static void Detected()
    {
        var result = Parse(CuePayloads.Detected);

        Check.Equal(CueDetectionStatus.CueDetected, result.Status, "detected status");
        Check.Equal(CueBallStatus.Detected, result.CueBallStatus, "cue-ball status");
        Check.Equal(CueStickStatus.Detected, result.StickStatus, "stick status");
        Check.Equal(CueStickAssociation.TipAtBall, result.Association, "association");
        Check.True(result.HasCueBall, "a detected cue ball is drawable");
        Check.True(result.HasStick, "a detected stick is drawable");
        Check.False(result.IsUncertain, "a clean detection is not uncertain");
        Check.False(result.IsFailure, "a detection is not a failure");
        Check.Null(result.Error, "a clean detection has no error text");

        Check.Close(201.0, result.CueBall!.Centre.X, 0.001, "cue-ball x");
        Check.Close(240.6, result.CueBall.Centre.Y, 0.001, "cue-ball y");
        Check.Close(7.56, result.CueBall.Radius, 0.001, "cue-ball radius");
        Check.Close(0.9845, result.CueBall.Confidence, 0.0001, "cue-ball confidence");
        Check.Equal("white", result.CueBall.ColourFamily, "colour family is carried through");
        Check.Close(1.0, result.CueBall.Whiteness, 0.0001, "whiteness evidence");
        Check.Close(0.9158, result.CueBall.Size, 0.0001, "size evidence");
        Check.Null(result.RunnerUp, "an unambiguous frame has no runner-up");

        Check.Close(44.81, result.Stick!.OrientationDeg, 0.001, "stick orientation");
        Check.Close(133.25, result.Stick.LengthPx, 0.001, "stick length");
        Check.Close(0.9297, result.Stick.VisibleFraction, 0.0001, "visible fraction");
        Check.False(result.Stick.Truncated, "a full stick is not truncated");
        Check.NotNull(result.Stick.Tip, "the tip is known for tip_at_ball");
        Check.Close(0.79, result.Stick.OffsetFromCuePx!.Value, 0.001, "stick offset");

        Check.Equal(4, result.Boundary.Count, "the playable region is kept");
        Check.Equal(4, result.BallCount, "the ball count is kept");
        Check.Equal("balls_found", result.BallStatus, "the ball stage status is kept");
        Check.True(result.Diagnostics.ContainsKey("cue_reason"), "diagnostics are kept");
        Check.True(result.Payload is { Length: > 0 }, "the raw payload is kept for diagnostics");
        Check.True(result.CapturedAt is not null, "the capture timestamp is parsed");
    }

    private static void Partial()
    {
        var result = Parse(CuePayloads.Partial);

        Check.Equal(CueStickStatus.Partial, result.StickStatus, "a clipped stick is partial");
        Check.True(result.Stick!.Truncated, "the stick is flagged as truncated");
        Check.True(result.IsUncertain, "a partial stick makes the answer uncertain");
        Check.True(result.HasCueBall, "the cue ball is still confirmed");
        Check.True(result.Describe().Contains("partial", StringComparison.Ordinal),
            "the summary says the stick is partial");
    }

    private static void DetectedWithoutStick()
    {
        var result = Parse(CuePayloads.DetectedWithoutStick);

        Check.True(result.HasCueBall, "the cue ball is drawn without a stick");
        Check.False(result.HasStick, "no stick is drawable");
        Check.Equal(CueStickStatus.NotFound, result.StickStatus, "the stick is not found");
        Check.Equal(CueStickAssociation.None, result.Association, "nothing is associated");
        Check.False(result.IsUncertain, "a missing stick is not uncertainty about the cue ball");
        Check.False(result.IsEmptyFrame, "a confirmed cue ball is not an empty frame");
    }

    private static void Ambiguous()
    {
        var result = Parse(CuePayloads.Ambiguous);

        Check.Equal(CueDetectionStatus.Ambiguous, result.Status, "ambiguous status");
        Check.Equal(CueBallStatus.Ambiguous, result.CueBallStatus, "ambiguous cue-ball status");
        Check.False(result.HasCueBall, "an ambiguous ball is not drawn as confirmed");
        Check.NotNull(result.CueBall, "the leading candidate is still reported");
        Check.NotNull(result.RunnerUp, "the runner-up explains the ambiguity");
        Check.True(result.IsUncertain, "an ambiguous frame is uncertain");
        Check.True(result.Error is { Length: > 0 }, "the frame says why it is ambiguous");
        Check.True(result.HasStick, "the stick is still reported on an ambiguous frame");
        Check.True(result.Describe().Contains("ambiguous", StringComparison.Ordinal),
            "the summary says ambiguous");
    }

    private static void Negatives()
    {
        var result = Parse(CuePayloads.NoCue);

        Check.Equal(CueDetectionStatus.NoCue, result.Status, "no_cue status");
        Check.False(result.HasCueBall, "no cue ball is drawn");
        Check.False(result.HasStick, "no stick is drawn");
        Check.True(result.IsEmptyFrame, "a analysed empty frame is recognisable");
        Check.False(result.IsFailure, "an empty frame is not a failure");
        Check.Equal(CueBallStatus.NotFound, result.CueBallStatus, "the search did find nothing");
    }

    private static void Failures()
    {
        var noTable = Parse(CuePayloads.NoTable);
        Check.Equal(CueDetectionStatus.NoTable, noTable.Status, "no_table status");
        Check.True(noTable.IsFailure, "no table is a failure");
        Check.False(noTable.IsEmptyFrame, "no table is never an empty frame");
        Check.Equal(CueBallStatus.NotAttempted, noTable.CueBallStatus,
            "the cue-ball search never ran");
        Check.Equal(CueStickStatus.NotAttempted, noTable.StickStatus, "the stick search never ran");

        var processing = Parse(CuePayloads.ProcessingError);
        Check.Equal(CueDetectionStatus.ProcessingError, processing.Status,
            "a detector-reported processing error keeps its status");
        Check.True(processing.IsFailure, "a processing error is a failure");
        Check.False(processing.IsEmptyFrame, "a processing error is never an empty frame");
        Check.True(processing.Describe().Contains("boom", StringComparison.Ordinal),
            "the processing error keeps its reason");
        Check.True(processing.Diagnostics.ContainsKey("ball_error"),
            "the processing error keeps its diagnostics");

        var invalid = Parse(CuePayloads.InvalidInput);
        Check.Equal(CueDetectionStatus.InvalidInput, invalid.Status, "invalid_input status");
        Check.True(invalid.IsFailure, "invalid input is a failure");
        Check.False(invalid.HasCueBall, "a failed frame claims no cue ball");
        Check.True(invalid.Describe().Contains("invalid", StringComparison.Ordinal),
            "the summary names the failure");
    }

    private static void Rejections()
    {
        Reject(null, "an empty payload is refused");
        Reject(string.Empty, "a blank payload is refused");
        Reject("   ", "a whitespace payload is refused");
        Reject("{not json", "invalid JSON is refused");
        Reject("[1, 2, 3]", "a non-object payload is refused");
        Reject(@"{""status"": ""cue_found""}", "an unknown status is refused");
        Reject(
            @"{""status"": ""cue_detected"", ""cue_ball_status"": ""detected""}",
            "cue_detected without a cue_ball block is refused");
        Reject(
            @"{""status"": ""no_cue"", ""cue_ball_status"": ""detected"",
               ""diagnostics"": {""cue_reason"": ""x""}}",
            "a detected ball under no_cue is refused");
        Reject(
            @"{""status"": ""cue_detected"", ""cue_ball_status"": ""ambiguous"",
               ""cue_ball"": {""cx"": 1, ""cy"": 2, ""r"": 3, ""confidence"": 0.9}}",
            "cue_detected with an ambiguous ball status is refused");
        Reject(
            @"{""status"": ""cue_detected"", ""cue_ball_status"": ""detected"",
               ""cue_ball"": {""cx"": 1, ""cy"": 2, ""r"": 3, ""confidence"": 1.5}}",
            "an impossible confidence is refused");
        Reject(
            @"{""status"": ""cue_detected"", ""cue_ball_status"": ""detected"",
               ""cue_ball"": {""cx"": 1, ""cy"": 2, ""r"": 0, ""confidence"": 0.9}}",
            "a non-positive radius is refused");
        Reject(
            @"{""status"": ""cue_detected"", ""cue_ball_status"": ""detected"",
               ""cue_ball"": {""cx"": 1, ""cy"": 2, ""r"": 3, ""confidence"": 0.9},
               ""stick_status"": ""detected""}",
            "a reported stick without geometry is refused");
        Reject(
            @"{""status"": ""cue_detected"", ""cue_ball_status"": ""detected"",
               ""cue_ball"": {""cx"": 1, ""cy"": 2, ""r"": 3, ""confidence"": 0.9},
               ""stick_status"": ""not_found"",
               ""stick"": {""endpoints"": [[0, 0], [10, 10]], ""length_px"": 14,
                          ""width_px"": 3, ""confidence"": 0.8}}",
            "stick geometry under not_found is refused");
        Reject(
            @"{""status"": ""cue_detected"", ""cue_ball_status"": ""detected"",
               ""cue_ball"": {""cx"": 1, ""cy"": 2, ""r"": 3, ""confidence"": 0.9},
               ""stick_status"": ""detected"", ""association"": ""tip_at_ball"",
               ""stick"": {""endpoints"": [[0, 0], [10, 10]], ""length_px"": 14,
                          ""width_px"": 3, ""confidence"": 0.8}}",
            "tip_at_ball without a tip is refused");
        Reject(
            @"{""status"": ""cue_detected"", ""cue_ball_status"": ""detected"",
               ""cue_ball"": {""cx"": 1, ""cy"": 2, ""r"": 3, ""confidence"": 0.9},
               ""stick_status"": ""detected"",
               ""stick"": {""endpoints"": [[0, 0]], ""length_px"": 14,
                          ""width_px"": 3, ""confidence"": 0.8}}",
            "a stick with one endpoint is refused");
        Reject(
            @"{""status"": ""ambiguous"", ""cue_ball_status"": ""ambiguous""}",
            "ambiguous without a reason is refused");
        Reject(
            @"{""status"": ""no_table"", ""cue_ball_status"": ""not_attempted""}",
            "no_table without a reason is refused");
        Reject(
            @"{""status"": ""no_cue"", ""cue_ball_status"": ""not_attempted""}",
            "an un-attempted search under no_cue is refused");
        Reject(
            @"{""status"": ""processing_error""}",
            "a processing error without a reason is refused");
        Reject(
            @"{""status"": ""cue_detected"", ""cue_ball_status"": ""detected"",
               ""cue_ball"": {""cx"": 1, ""cy"": 2, ""r"": 3, ""confidence"": 0.9},
               ""stick_status"": ""wat""}",
            "an unknown stick status is refused");
    }

    private static void Reject(string? payload, string name)
    {
        var parsed = CueDetectionParser.TryParse(payload, out var result, out var error);
        Check.False(parsed, name);
        Check.Null(result, name + " (no result is produced)");
        Check.True(error.Length > 0, name + " (a reason is reported)");
    }

    private static void StatusStrings()
    {
        Check.Equal("cue_detected",
            CueDetectionParser.ToPayloadString(CueDetectionStatus.CueDetected), "status string");
        Check.Equal("no_cue",
            CueDetectionParser.ToPayloadString(CueDetectionStatus.NoCue), "no_cue string");
        Check.Equal("partial",
            CueDetectionParser.ToPayloadString(CueStickStatus.Partial), "partial string");
        Check.Equal("not_attempted",
            CueDetectionParser.ToPayloadString(CueStickStatus.NotAttempted), "not_attempted string");
        Check.Equal("not_attempted",
            CueDetectionParser.ToPayloadString(CueBallStatus.NotAttempted), "ball not_attempted");
        Check.Equal("tip_at_ball",
            CueDetectionParser.ToPayloadString(CueStickAssociation.TipAtBall), "association string");
        Check.Equal(CueDetectionStatus.Ambiguous,
            CueDetectionParser.ParseStatus(" Ambiguous ")!.Value, "status parsing is case/space safe");
        Check.Null(CueDetectionParser.ParseStatus("nope"), "an unknown status maps to null");
        Check.Null(CueDetectionParser.ParseAssociation("sideways"), "an unknown association is null");

        var failure = CueDetectionResult.CreateFailure("boom");
        Check.Equal(CueDetectionStatus.ProcessingError, failure.Status, "failure status");
        Check.True(failure.IsFailure, "a created failure is a failure");
        Check.False(failure.HasCueBall, "a failure never carries a cue ball");
        Check.True(failure.Describe().Contains("boom", StringComparison.Ordinal),
            "a failure keeps its reason");
    }
}
