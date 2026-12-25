using System;
using OverlayAssistant.Core.Geometry;
using OverlayAssistant.Core.Tracking;

namespace OverlayAssistant.Core.Tests;

/// <summary>
/// Parser and model contract for ball detection. The rules tested here are the ones that keep a
/// failed frame from being shown as "no balls".
/// </summary>
public static class BallDetectionParsingTests
{
    public static void Run()
    {
        Found();
        NegativeResults();
        Failures();
        Rejections();
        StatusVocabulary();
        BallModel();
    }

    private static void Found()
    {
        var parsed = BallDetectionParser.TryParse(
            BallPayloads.TwoBalls, out var result, out var error);

        Check.True(parsed, $"a two-ball payload parses ({error})");
        Check.NotNull(result, "a result is produced");
        Check.Equal(BallDetectionStatus.BallsFound, result!.Status, "the status is balls_found");
        Check.True(result.HasBalls, "the result is drawable");
        Check.False(result.IsError, "a found result is not an error");
        Check.Equal(2, result.Balls.Count, "both balls are carried through");

        var first = result.Balls[0];
        Check.Close(293.4, first.Centre.X, 0.001, "the first centre x");
        Check.Close(240.6, first.Centre.Y, 0.001, "the first centre y");
        Check.Close(7.8, first.Radius, 0.001, "the first radius");
        Check.Close(0.9302, first.Confidence, 0.0001, "the first confidence");
        Check.Equal("white", first.ColourFamily, "the colour family is kept");
        Check.Equal("colour_family_only", first.Classification, "only a colour family is claimed");

        Check.Close(0.8464, result.Confidence, 0.001, "frame confidence is the mean ball confidence");
        Check.Close(0.8704, result.TableConfidence, 0.001, "table confidence is reported separately");
        Check.Equal(4, result.Boundary.Count, "the playable region is carried through");
        Check.NotNull(result.CapturedAt, "the capture timestamp is read");
        Check.Null(result.Error, "a found result has no error");
        Check.True(result.Payload is { Length: > 0 }, "the raw payload is kept for replay");
        Check.True(result.IsUsableByTracker, "the payload can be replayed into the tracker");
        Check.Equal("3", result.Diagnostics["raw_candidates"], "scalar diagnostics are flattened");
        Check.True(
            result.Diagnostics["notes"].Contains("hough", StringComparison.Ordinal),
            "diagnostic arrays are flattened");
        Check.True(
            result.Describe().Contains("balls found", StringComparison.Ordinal),
            "the description names the status");
    }

    private static void NegativeResults()
    {
        var noBallsParsed = BallDetectionParser.TryParse(
            BallPayloads.NoBalls, out var noBalls, out var noBallsError);

        Check.True(noBallsParsed, $"a no_balls payload parses ({noBallsError})");
        Check.Equal(BallDetectionStatus.NoBalls, noBalls!.Status, "the status is no_balls");
        Check.False(noBalls.HasBalls, "no_balls is not drawable");
        Check.False(noBalls.IsError, "no_balls is a clean negative, not a failure");
        Check.False(noBalls.IsTableMissing, "the table was found for this frame");
        Check.Equal(0, noBalls.Balls.Count, "no_balls carries no balls");
        Check.Equal(4, noBalls.Boundary.Count, "the region is still reported for a negative frame");
        Check.True(
            noBalls.Error is { Length: > 0 },
            "a negative result explains itself");

        var noTableParsed = BallDetectionParser.TryParse(
            BallPayloads.NoTable, out var noTable, out var noTableError);

        Check.True(noTableParsed, $"a no_table payload parses ({noTableError})");
        Check.Equal(BallDetectionStatus.NoTable, noTable!.Status, "the status is no_table");
        Check.True(noTable.IsTableMissing, "no_table is flagged as a missing region");
        Check.False(noTable.IsError, "no_table is not a processing error");
        Check.False(noTable.HasBalls, "no_table is not drawable");
        Check.Equal(0, noTable.Boundary.Count, "no_table carries no region");
        Check.True(
            noTable.Describe().Contains("no table", StringComparison.Ordinal),
            "the description says the table was missing");
    }

    private static void Failures()
    {
        var invalidParsed = BallDetectionParser.TryParse(
            BallPayloads.InvalidInput, out var invalid, out var invalidError);

        Check.True(invalidParsed, $"an invalid_input payload parses ({invalidError})");
        Check.Equal(BallDetectionStatus.InvalidInput, invalid!.Status, "the status is invalid_input");
        Check.True(invalid.IsError, "invalid input is an error");
        Check.False(invalid.HasBalls, "an error is never drawable");
        Check.True(
            invalid.Describe().Contains("invalid input", StringComparison.Ordinal),
            "the description names the failure");

        var processingParsed = BallDetectionParser.TryParse(
            BallPayloads.ProcessingError, out var processing, out var processingError);

        Check.True(processingParsed, $"a processing_error payload parses ({processingError})");
        Check.Equal(
            BallDetectionStatus.ProcessingError,
            processing!.Status,
            "the status is processing_error");
        Check.True(processing.IsError, "a processing error is an error");
        Check.True(
            processing.Error is { Length: > 0 },
            "the failure keeps its message");

        var created = BallDetectionResult.CreateFailure(
            BallDetectionStatus.ProcessingError, "crashed on start");
        Check.Equal(BallDetectionStatus.ProcessingError, created.Status, "a failure can be created");
        Check.False(created.IsUsableByTracker, "a shell-side failure has no replayable payload");
        Check.Throws<ArgumentOutOfRangeException>(
            () => BallDetectionResult.CreateFailure(BallDetectionStatus.NoBalls, "not allowed"),
            "only error statuses can be created without detection");
    }

    private static void Rejections()
    {
        var noCount = @"{
  ""status"": ""balls_found"", ""count"": 3,
  ""balls"": [ { ""cx"": 1.0, ""cy"": 2.0, ""r"": 3.0, ""confidence"": 0.5 } ]
}";
        var negativeRadius = @"{
  ""status"": ""balls_found"", ""count"": 1,
  ""balls"": [ { ""cx"": 1.0, ""cy"": 2.0, ""r"": -3.0, ""confidence"": 0.5 } ]
}";
        var badConfidence = @"{
  ""status"": ""balls_found"", ""count"": 1,
  ""balls"": [ { ""cx"": 1.0, ""cy"": 2.0, ""r"": 3.0, ""confidence"": 1.4 } ]
}";
        var missingFields = @"{
  ""status"": ""balls_found"", ""count"": 1,
  ""balls"": [ { ""cx"": 1.0, ""r"": 3.0, ""confidence"": 0.5 } ]
}";
        var emptyBalls = @"{ ""status"": ""balls_found"", ""count"": 0, ""balls"": [] }";
        var noBallsWithBalls = @"{
  ""status"": ""no_balls"", ""count"": 1, ""balls"": [
    { ""cx"": 1.0, ""cy"": 2.0, ""r"": 3.0, ""confidence"": 0.5 } ]
}";
        var noTableWithRegion = @"{
  ""status"": ""no_table"", ""balls"": [],
  ""boundary"": [[1.0, 2.0], [3.0, 4.0], [5.0, 6.0], [7.0, 8.0]]
}";
        var threeCorners = @"{
  ""status"": ""no_balls"", ""balls"": [],
  ""boundary"": [[1.0, 2.0], [3.0, 4.0], [5.0, 6.0]]
}";
        var unknownStatus = @"{ ""status"": ""table_found"", ""balls"": [] }";
        var notAnObject = @"[ { ""status"": ""balls_found"" } ]";
        var noStatus = @"{ ""balls"": [] }";

        var cases = new (string Name, string Payload)[]
        {
            ("a count that disagrees with the balls", noCount),
            ("a non-positive radius", negativeRadius),
            ("an out-of-range confidence", badConfidence),
            ("a ball without a centre", missingFields),
            ("balls_found with an empty array", emptyBalls),
            ("no_balls carrying balls", noBallsWithBalls),
            ("no_table carrying a region", noTableWithRegion),
            ("a region with three corners", threeCorners),
            ("an unknown status", unknownStatus),
            ("a payload that is not an object", notAnObject),
            ("a payload without a status", noStatus),
            ("an unparsable payload", "{not json"),
            ("an empty payload", "   "),
            ("a null payload", null!),
        };

        foreach (var (name, payload) in cases)
        {
            var parsed = BallDetectionParser.TryParse(payload, out var result, out var error);
            Check.False(parsed, $"refused: {name}");
            Check.Null(result, $"no result for: {name}");
            Check.True(error.Length > 0, $"a reason is given for: {name}");
        }
    }

    private static void StatusVocabulary()
    {
        Check.Equal(
            BallDetectionStatus.BallsFound,
            BallDetectionParser.ParseStatus("BALLS_FOUND")!.Value,
            "status parsing is case-insensitive");
        Check.Null(BallDetectionParser.ParseStatus("found"), "table statuses are not ball statuses");
        Check.Null(BallDetectionParser.ParseStatus(null), "a missing status maps to null");

        foreach (var status in new[]
                 {
                     BallDetectionStatus.BallsFound,
                     BallDetectionStatus.NoBalls,
                     BallDetectionStatus.NoTable,
                     BallDetectionStatus.InvalidInput,
                     BallDetectionStatus.ProcessingError,
                 })
        {
            Check.Equal(
                status,
                BallDetectionParser.ParseStatus(BallDetectionParser.ToPayloadString(status))!.Value,
                $"round trip for {status}");
        }
    }

    private static void BallModel()
    {
        var ball = new DetectedBall(new PhysicalPoint(10, 20), 5, 0.5, "red");
        Check.Equal("colour_family_only", ball.Classification, "classification defaults to colour-only");
        Check.Equal("red", ball.ColourFamily, "the colour family is kept");
        Check.Equal("unknown", new DetectedBall(new PhysicalPoint(1, 1), 2, 0.1).ColourFamily,
            "a missing colour family becomes unknown");

        Check.Throws<ArgumentOutOfRangeException>(
            () => new DetectedBall(new PhysicalPoint(1, 1), 0, 0.5),
            "a zero radius is refused");
        Check.Throws<ArgumentOutOfRangeException>(
            () => new DetectedBall(new PhysicalPoint(1, 1), 3, 1.5),
            "a confidence above one is refused");
        Check.Throws<ArgumentException>(
            () => new DetectedBall(new PhysicalPoint(double.NaN, 1), 3, 0.5),
            "a non-finite centre is refused");

        var found = BallDetectionResult.CreateBallsFound(
            new[] { ball },
            0.8,
            new[] { new PhysicalPoint(0, 0), new PhysicalPoint(9, 0), new PhysicalPoint(9, 9), new PhysicalPoint(0, 9) },
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            BallPayloads.TwoBalls);
        Check.True(found.HasBalls, "a created found result is drawable");
        Check.Close(0.5, found.Confidence, 0.0001, "frame confidence is the single ball confidence");

        Check.Throws<ArgumentException>(
            () => BallDetectionResult.CreateBallsFound(
                Array.Empty<DetectedBall>(), 0.5, null, null, DateTimeOffset.UtcNow),
            "a found result needs at least one ball");
        Check.Throws<ArgumentException>(
            () => BallDetectionResult.CreateBallsFound(
                new[] { ball },
                0.5,
                new[] { new PhysicalPoint(0, 0) },
                null,
                DateTimeOffset.UtcNow),
            "a region needs four corners when it is reported");
    }
}
