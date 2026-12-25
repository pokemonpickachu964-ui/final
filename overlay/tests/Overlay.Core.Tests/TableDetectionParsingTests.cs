using System;
using OverlayAssistant.Core.Detection;

namespace OverlayAssistant.Core.Tests;

public static class TableDetectionParsingTests
{
    internal const string FoundPayload = @"{
  ""status"": ""found"",
  ""found"": true,
  ""confidence"": 0.8721,
  ""boundary"": [[60.0, 50.0], [580.0, 50.0], [580.0, 430.0], [60.0, 430.0]],
  ""captured_at"": ""2026-05-06T07:08:09.100+00:00"",
  ""processed_at"": ""2026-05-06T07:08:09.400+00:00"",
  ""diagnostics"": { ""frame_size"": [640, 480], ""model"": ""green_felt_bright/min_area_rect"" },
  ""error"": null
}";

    internal const string NotFoundPayload = @"{
  ""status"": ""not_found"",
  ""found"": false,
  ""confidence"": 0.31,
  ""boundary"": [],
  ""captured_at"": ""2026-05-06T07:08:09.100+00:00"",
  ""processed_at"": ""2026-05-06T07:08:09.400+00:00"",
  ""diagnostics"": { ""reason"": ""no candidate region passed the gates"" },
  ""error"": null
}";

    public static void Run()
    {
        Found();
        NotFound();
        Failures();
        ContractViolations();
        StatusVocabulary();
        Timestamps();
    }

    private static void Found()
    {
        var parsed = TableDetectionParser.TryParse(FoundPayload, out var result, out var error);

        Check.True(parsed, $"a found payload parses (error: {error})");
        Check.NotNull(result, "a parsed found payload is returned");
        Check.Equal(TableDetectionStatus.Found, result!.Status, "found status is mapped");
        Check.True(result.Found, "a found result is drawable");
        Check.False(result.IsError, "a found result is not an error");
        Check.Equal(4, result.Boundary.Count, "four corners are read");
        Check.Close(60.0, result.Boundary[0].X, 1e-9, "first corner X");
        Check.Close(50.0, result.Boundary[0].Y, 1e-9, "first corner Y");
        Check.Close(430.0, result.Boundary[3].Y, 1e-9, "last corner Y");
        Check.Close(0.8721, result.Confidence, 1e-9, "confidence is read");
        Check.Null(result.Error, "a found payload has no error");
        Check.True(result.Diagnostics is { Length: > 0 }, "the raw payload is kept for diagnostics");
        Check.True(result.Describe().Contains("found", StringComparison.Ordinal), "describe mentions the outcome");
    }

    private static void NotFound()
    {
        var parsed = TableDetectionParser.TryParse(NotFoundPayload, out var result, out var error);

        Check.True(parsed, $"a not-found payload parses (error: {error})");
        Check.Equal(TableDetectionStatus.NotFound, result!.Status, "not-found status is mapped");
        Check.False(result.Found, "a not-found result is not drawable");
        Check.False(result.IsError, "not-found is a valid outcome, not an error");
        Check.Equal(0, result.Boundary.Count, "a not-found result has no boundary");
        Check.Close(0.31, result.Confidence, 1e-9, "the confidence is reported for negatives too");
        Check.True(result.Describe().Contains("not found", StringComparison.Ordinal), "describe says not found");
    }

    private static void Failures()
    {
        var invalid = @"{
  ""status"": ""invalid_input"", ""confidence"": 0.0, ""boundary"": [],
  ""captured_at"": ""2026-05-06T07:08:09.100+00:00"", ""processed_at"": ""2026-05-06T07:08:09.400+00:00"",
  ""error"": ""could not read image"" }";

        var parsedInvalid = TableDetectionParser.TryParse(invalid, out var invalidResult, out var invalidError);
        Check.True(parsedInvalid, $"an invalid-input payload parses (error: {invalidError})");
        Check.Equal(TableDetectionStatus.InvalidInput, invalidResult!.Status, "invalid input is mapped");
        Check.True(invalidResult.IsError, "invalid input is an error");
        Check.False(invalidResult.Found, "invalid input is not drawable");
        Check.True(
            invalidResult.Error is { Length: > 0 } && invalidResult.Error!.Contains("could not read", StringComparison.Ordinal),
            "the detector's error message is preserved");

        var processing = @"{
  ""status"": ""processing_error"", ""confidence"": 0.0, ""boundary"": [],
  ""processed_at"": ""2026-05-06T07:08:09.400+00:00"" }";

        var parsedProcessing = TableDetectionParser.TryParse(processing, out var processingResult, out _);
        Check.True(parsedProcessing, "a processing-error payload parses");
        Check.Equal(TableDetectionStatus.ProcessingError, processingResult!.Status, "processing error is mapped");
        Check.True(processingResult.IsError, "processing error is an error");
    }

    private static void ContractViolations()
    {
        // A negative payload that also carries a boundary must be rejected: it is exactly the
        // shape of a bug that would paint a boundary on the desktop without a detection.
        var lying = @"{
  ""status"": ""not_found"", ""confidence"": 0.2,
  ""boundary"": [[1, 2], [3, 4], [5, 6], [7, 8]],
  ""processed_at"": ""2026-05-06T07:08:09.400+00:00"" }";

        Check.False(TableDetectionParser.TryParse(lying, out _, out var lyingError), "a not-found payload with corners is rejected");
        Check.True(lyingError.Length > 0, "rejection explains why");

        var foundWithoutBoundary = @"{
  ""status"": ""found"", ""confidence"": 0.9, ""boundary"": [],
  ""processed_at"": ""2026-05-06T07:08:09.400+00:00"" }";
        Check.False(TableDetectionParser.TryParse(foundWithoutBoundary, out _, out _), "found without a boundary is rejected");

        var threeCorners = @"{
  ""status"": ""found"", ""confidence"": 0.9, ""boundary"": [[1, 2], [3, 4], [5, 6]],
  ""processed_at"": ""2026-05-06T07:08:09.400+00:00"" }";
        Check.False(TableDetectionParser.TryParse(threeCorners, out _, out _), "three corners are rejected");

        var fiveCorners = @"{
  ""status"": ""found"", ""confidence"": 0.9,
  ""boundary"": [[1, 2], [3, 4], [5, 6], [7, 8], [9, 10]],
  ""processed_at"": ""2026-05-06T07:08:09.400+00:00"" }";
        Check.False(TableDetectionParser.TryParse(fiveCorners, out _, out _), "five corners are rejected");

        var badCorner = @"{
  ""status"": ""found"", ""confidence"": 0.9,
  ""boundary"": [[1, 2], [3, ""x""], [5, 6], [7, 8]],
  ""processed_at"": ""2026-05-06T07:08:09.400+00:00"" }";
        Check.False(TableDetectionParser.TryParse(badCorner, out _, out _), "a non-numeric corner is rejected");

        var shortCorner = @"{
  ""status"": ""found"", ""confidence"": 0.9,
  ""boundary"": [[1, 2], [3], [5, 6], [7, 8]],
  ""processed_at"": ""2026-05-06T07:08:09.400+00:00"" }";
        Check.False(TableDetectionParser.TryParse(shortCorner, out _, out _), "a corner without both coordinates is rejected");

        var outOfRange = @"{
  ""status"": ""found"", ""confidence"": 1.5, ""boundary"": [[1, 2], [3, 4], [5, 6], [7, 8]],
  ""processed_at"": ""2026-05-06T07:08:09.400+00:00"" }";
        Check.False(TableDetectionParser.TryParse(outOfRange, out _, out _), "confidence above 1 is rejected");

        var noConfidence = @"{
  ""status"": ""found"", ""boundary"": [[1, 2], [3, 4], [5, 6], [7, 8]],
  ""processed_at"": ""2026-05-06T07:08:09.400+00:00"" }";
        Check.False(TableDetectionParser.TryParse(noConfidence, out _, out _), "a missing confidence is rejected");
    }

    private static void StatusVocabulary()
    {
        Check.Null(TableDetectionParser.TryParse(null, out _, out var nullError), "a null payload is rejected");
        Check.True(nullError.Length > 0, "a null payload has a reason");
        Check.False(TableDetectionParser.TryParse("   ", out _, out _), "a blank payload is rejected");
        Check.False(TableDetectionParser.TryParse("{not json", out _, out _), "malformed JSON is rejected");
        Check.False(TableDetectionParser.TryParse("[]", out _, out _), "a JSON array is rejected");
        Check.False(TableDetectionParser.TryParse("{}", out _, out _), "a payload without a status is rejected");
        Check.False(
            TableDetectionParser.TryParse("{\"status\":\"maybe\"}", out _, out var unknownError),
            "an unknown status is rejected");
        Check.True(unknownError.Contains("maybe", StringComparison.Ordinal), "the unknown status is quoted back");

        Check.Equal<TableDetectionStatus?>(
            TableDetectionStatus.Found,
            TableDetectionParser.ParseStatus("FOUND"),
            "status parsing is case-insensitive");
        Check.Equal<TableDetectionStatus?>(
            TableDetectionStatus.NotFound,
            TableDetectionParser.ParseStatus(" not_found "),
            "status parsing trims");
        Check.Null(TableDetectionParser.ParseStatus("table"), "an unknown status maps to null");
        Check.Equal("processing_error", TableDetectionParser.ToPayloadString(TableDetectionStatus.ProcessingError), "status round-trips to the payload value");
        Check.Equal("invalid_input", TableDetectionParser.ToPayloadString(TableDetectionStatus.InvalidInput), "invalid input round-trips");
    }

    private static void Timestamps()
    {
        TableDetectionParser.TryParse(FoundPayload, out var result, out _);
        Check.NotNull(result!.CapturedAt, "the capture timestamp is parsed");
        Check.Equal(
            new DateTimeOffset(2026, 5, 6, 7, 8, 9, 100, TimeSpan.Zero),
            result.CapturedAt!.Value,
            "the capture timestamp keeps its offset and milliseconds");
        Check.Equal(
            new DateTimeOffset(2026, 5, 6, 7, 8, 9, 400, TimeSpan.Zero),
            result.ProcessedAt,
            "the processed timestamp is parsed");

        var withoutProcessed = @"{
  ""status"": ""not_found"", ""confidence"": 0.1, ""boundary"": [],
  ""captured_at"": ""2026-05-06T07:08:09.100+00:00"" }";
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        Check.True(TableDetectionParser.TryParse(withoutProcessed, out var noProcessed, out _), "a payload without processed_at still parses");
        Check.True(noProcessed!.ProcessedAt >= before, "a missing processed_at falls back to now");

        var badTimestamp = @"{
  ""status"": ""not_found"", ""confidence"": 0.1, ""boundary"": [],
  ""captured_at"": ""yesterday"", ""processed_at"": ""2026-05-06T07:08:09.400+00:00"" }";
        Check.True(TableDetectionParser.TryParse(badTimestamp, out var badTime, out _), "an unparsable captured_at is tolerated");
        Check.Null(badTime!.CapturedAt, "an unparsable captured_at becomes null instead of throwing");
    }
}
