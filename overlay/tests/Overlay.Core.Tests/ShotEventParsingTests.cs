using System;
using System.Collections.Generic;
using System.Text.Json;
using OverlayAssistant.Core.Events;

namespace OverlayAssistant.Core.Tests;

/// <summary>
/// The shot-event payload and its invariants: what the client believes, and what it refuses.
/// </summary>
public static class ShotEventParsingTests
{
    public static void Run()
    {
        ShotPayload();
        MotionPayload();
        QuietPayloads();
        FailurePayloads();
        Rejections();
        Invariants();
        StatusVocabulary();
        ExitCodes();
    }

    private static ShotEventResult Parse(string payload)
    {
        var parsed = ShotEventParser.TryParse(payload, out var result, out var error);
        Check.True(parsed, "the payload parses: " + error);
        Check.NotNull(result, "a parsed payload returns a result");
        return result!;
    }

    private static void ShotPayload()
    {
        var result = Parse(EventPayloads.ShotLikely);

        Check.Equal(ShotEventStatus.ShotLikely, result.Status, "a shot payload keeps its status");
        Check.True(result.Found, "a shot payload sets Found");
        Check.False(result.IsFailure, "a shot payload is not a failure");
        Check.False(result.IsUncertain, "a shot payload is not uncertain");
        Check.Equal(1, result.Events.Count, "one event is read");
        Check.Equal(1, result.ShotCount, "one shot is counted");

        var shot = result.Events[0];
        Check.Equal(1, shot.EventId, "the event id is read");
        Check.Equal(ShotEventStatus.ShotLikely, shot.Status, "the event status is read");
        Check.Equal("sudden_motion", shot.Kind, "the event kind is read");
        Check.Close(0.7477, shot.Confidence, 0.0001, "the confidence is read");
        Check.Equal(3, shot.StartFrame, "the start frame is read");
        Check.Equal(11, shot.EndFrame, "the end frame is read");
        Check.Equal(8, shot.Steps, "the step count is read");
        Check.True(shot.Complete, "the event is complete");
        Check.False(shot.EndedByFailure, "the event did not end by failure");
        Check.True(shot.StartedAt is not null, "the start timestamp is read");
        Check.True(shot.EndedAt is not null, "the end timestamp is read");
        Check.Equal(2, shot.Tracks.Count, "both tracks are read");

        var track = shot.Tracks[0];
        Check.Equal(4, track.TrackId, "the track id is read");
        Check.Equal("red", track.ColourFamily, "the colour family is read");
        Check.True(track.HasPositions, "a track with from/to has positions");
        Check.Close(21.7051, track.RelativeRadii, 0.0001, "the relative distance is read");
        Check.Close(145.0, track.Start!.Value.X, 0.001, "the start x is read");

        Check.True(shot.Evidence.ContainsKey("peak_speed_radii"), "the evidence is kept");
        Check.True(shot.Reasons.Contains("sudden_motion"), "the reasons are kept");
        Check.False(shot.HasCueEvidence, "no cue payload means no cue evidence");

        Check.Equal(12, result.Counts.FramesReceived, "the frame count is read");
        Check.Equal(12, result.Counts.FramesUsed, "the used frame count is read");
        Check.Equal(0, result.Counts.FramesFailed, "the failed frame count is read");
        Check.Equal(11, result.Counts.StepsMeasured, "the measured step count is read");

        Check.False(result.Payload is null, "the raw payload is kept for the log");
        Check.True(result.Describe().Contains("shot_likely", StringComparison.Ordinal),
            "the description names the status");
    }

    private static void MotionPayload()
    {
        var result = Parse(EventPayloads.MotionPossible);

        Check.Equal(ShotEventStatus.MotionPossible, result.Status, "possible motion keeps its status");
        Check.False(result.Found, "possible motion is not a shot");
        Check.True(result.IsUncertain, "possible motion is uncertain");
        Check.Equal(0, result.ShotCount, "possible motion counts no shot");
        Check.Equal(1, result.Events.Count, "the motion event is kept");

        var motion = result.Events[0];
        Check.Equal("gradual", motion.Kind, "the gradual kind is read");
        Check.False(motion.IsShot, "a motion event is not a shot");
        Check.True(motion.Tracks[0].HasPositions, "motion tracks keep their positions");
    }

    private static void QuietPayloads()
    {
        var quiet = Parse(EventPayloads.NoEvent);
        Check.Equal(ShotEventStatus.NoEvent, quiet.Status, "no_event is read");
        Check.True(quiet.IsEmptyFrame, "no_event with no events is an empty frame");
        Check.False(quiet.IsUncertain, "no_event is not uncertain");
        Check.Equal(0, quiet.Events.Count, "no_event carries no events");
        Check.Equal(8, quiet.Counts.FramesUsed, "no_event still reports its input");

        var thin = Parse(EventPayloads.InsufficientData);
        Check.Equal(ShotEventStatus.InsufficientData, thin.Status, "insufficient_data is read");
        Check.True(thin.IsUncertain, "insufficient_data is uncertain");
        Check.False(thin.IsEmptyFrame, "insufficient_data is not an empty frame");
        Check.Equal(0, thin.Events.Count, "insufficient_data carries no events");
    }

    private static void FailurePayloads()
    {
        var failed = Parse(EventPayloads.ProcessingError);
        Check.Equal(ShotEventStatus.ProcessingError, failed.Status, "processing_error is read");
        Check.True(failed.IsFailure, "processing_error is a failure");
        Check.False(failed.IsEmptyFrame, "a failure is never an empty frame");
        Check.Equal(0, failed.Events.Count, "a failure carries no events");
        Check.True(failed.Error is { Length: > 0 }, "a failure keeps its reason");
        Check.Equal("12", failed.Diagnostics["failure_frames"], "the diagnostics are kept");

        var invalid = Parse(EventPayloads.InvalidInput);
        Check.Equal(ShotEventStatus.InvalidInput, invalid.Status, "invalid_input is read");
        Check.True(invalid.IsFailure, "invalid_input is a failure");
        Check.True(invalid.Error is { Length: > 0 }, "invalid_input keeps its reason");
    }

    private static void Rejections()
    {
        var rejected = new (string Name, string Payload)[]
        {
            ("an empty payload", string.Empty),
            ("a whitespace payload", "   "),
            ("an invalid JSON payload", "{oops"),
            ("a JSON array", "[]"),
            ("a payload without a status", "{\"events\":[]}"),
            ("an unknown status", "{\"status\":\"maybe_a_shot\"}"),
            ("a shot without a shot event", "{\"status\":\"shot_likely\",\"events\":[]}"),
            ("motion without an event", "{\"status\":\"motion_possible\",\"events\":[]}"),
            ("no_event with an event", "{\"status\":\"no_event\",\"events\":[{\"status\":\"shot_likely\","
             + "\"confidence\":0.9,\"start_frame\":1,\"end_frame\":2,\"steps\":1}]}"),
            ("an event the result cannot carry", "{\"status\":\"shot_likely\",\"events\":["
             + "{\"status\":\"no_event\",\"confidence\":0.9,\"start_frame\":1,\"end_frame\":2,"
             + "\"steps\":1}]}"),
            ("an event without a confidence", "{\"status\":\"motion_possible\",\"events\":["
             + "{\"status\":\"motion_possible\",\"kind\":\"gradual\",\"start_frame\":1,"
             + "\"end_frame\":2,\"steps\":1}]}"),
            ("an event that ends before it starts", "{\"status\":\"motion_possible\",\"events\":["
             + "{\"status\":\"motion_possible\",\"confidence\":0.4,\"start_frame\":9,"
             + "\"end_frame\":2,\"steps\":1}]}"),
            ("a track without an id", "{\"status\":\"motion_possible\",\"events\":["
             + "{\"status\":\"motion_possible\",\"confidence\":0.4,\"start_frame\":1,"
             + "\"end_frame\":2,\"steps\":1,\"tracks\":[{\"relative_radii\":1.0}]}]}"),
            ("invalid_input without a reason", "{\"status\":\"invalid_input\"}"),
        };

        foreach (var (name, payload) in rejected)
        {
            var parsed = ShotEventParser.TryParse(payload, out var result, out var error);
            Check.False(parsed, "refused: " + name);
            Check.Null(result, "no result for: " + name);
            Check.True(error.Length > 0, "an error explains: " + name);
        }
    }

    private static void Invariants()
    {
        var motion = new ShotEvent(1, ShotEventStatus.MotionPossible, "gradual", 0.5, 1, 3, 2);
        var shot = new ShotEvent(2, ShotEventStatus.ShotLikely, "sudden_motion", 0.8, 1, 3, 2);
        var events = new List<ShotEvent> { motion };

        Check.Throws<ArgumentException>(
            () => ShotEventResult.Create(ShotEventStatus.ShotLikely, events),
            "shot_likely without a shot event cannot be built");
        Check.Throws<ArgumentException>(
            () => ShotEventResult.Create(ShotEventStatus.MotionPossible, Array.Empty<ShotEvent>()),
            "motion_possible without its motion cannot be built");
        Check.Throws<ArgumentException>(
            () => ShotEventResult.Create(ShotEventStatus.NoEvent, events),
            "no_event cannot carry events");
        Check.Throws<ArgumentException>(
            () => ShotEventResult.Create(ShotEventStatus.InsufficientData, events),
            "insufficient_data cannot carry events");
        Check.Throws<ArgumentException>(
            () => ShotEventResult.Create(ShotEventStatus.ProcessingError, new[] { shot }),
            "a failure cannot carry a shot");
        Check.Throws<ArgumentException>(
            () => ShotEventResult.Create(ShotEventStatus.InvalidInput, Array.Empty<ShotEvent>()),
            "invalid_input without a reason cannot be built");

        var built = ShotEventResult.Create(ShotEventStatus.ShotLikely, new[] { motion, shot });
        Check.True(built.Found, "a shot result with a shot event is Found");
        Check.Equal(1, built.ShotCount, "only the shot event is counted as a shot");

        Check.Throws<ArgumentException>(
            () => new ShotEvent(0, ShotEventStatus.MotionPossible, "gradual", 0.5, 1, 2, 1),
            "an event id starts at 1");
        Check.Throws<ArgumentOutOfRangeException>(
            () => new ShotEvent(1, ShotEventStatus.MotionPossible, "gradual", 1.5, 1, 2, 1),
            "confidence above 1 is refused");
        Check.Throws<ArgumentException>(
            () => new ShotEvent(1, ShotEventStatus.NoEvent, "quiet", 0.5, 1, 2, 1),
            "an event cannot be a failure status");
        Check.Throws<ArgumentOutOfRangeException>(
            () => new ShotEventTrack(0, "white", 1.0, 1.0),
            "a track id starts at 1");
        Check.Throws<ArgumentOutOfRangeException>(
            () => new ShotEventTrack(1, "white", -1.0, 1.0),
            "a negative distance is refused");

        var failure = ShotEventResult.CreateFailure("boom");
        Check.Equal(ShotEventStatus.ProcessingError, failure.Status, "CreateFailure is a failure");
        Check.Equal("boom", failure.Error, "CreateFailure keeps the message");
        Check.False(failure.HasEvents, "CreateFailure carries no events");
    }

    private static void StatusVocabulary()
    {
        Check.Equal<ShotEventStatus?>(ShotEventStatus.ShotLikely, ShotEventParser.ParseStatus("shot_likely"),
            "shot_likely is recognised");
        Check.Equal(ShotEventStatus.MotionPossible,
            ShotEventParser.ParseStatus("motion_possible"), "motion_possible is recognised");
        Check.Equal<ShotEventStatus?>(ShotEventStatus.NoEvent, ShotEventParser.ParseStatus("no_event"),
            "no_event is recognised");
        Check.Equal(ShotEventStatus.InsufficientData,
            ShotEventParser.ParseStatus("insufficient_data"), "insufficient_data is recognised");
        Check.Equal<ShotEventStatus?>(ShotEventStatus.InvalidInput, ShotEventParser.ParseStatus("invalid_input"),
            "invalid_input is recognised");
        Check.Equal(ShotEventStatus.ProcessingError,
            ShotEventParser.ParseStatus("processing_error"), "processing_error is recognised");
        Check.Null(ShotEventParser.ParseStatus("ambiguous"), "an unrelated vocabulary is refused");
        Check.Null(ShotEventParser.ParseStatus(null), "a missing status is refused");

        Check.Equal("shot_likely",
            ShotEventResult.StatusToPayloadString(ShotEventStatus.ShotLikely),
            "the payload string round-trips (shot)");
        Check.Equal("motion_possible",
            ShotEventResult.StatusToPayloadString(ShotEventStatus.MotionPossible),
            "the payload string round-trips (motion)");
        Check.Equal("no_event",
            ShotEventResult.StatusToPayloadString(ShotEventStatus.NoEvent),
            "the payload string round-trips (no event)");
        Check.Equal("insufficient_data",
            ShotEventResult.StatusToPayloadString(ShotEventStatus.InsufficientData),
            "the payload string round-trips (insufficient)");
        Check.Equal("processing_error",
            ShotEventResult.StatusToPayloadString(ShotEventStatus.ProcessingError),
            "the payload string round-trips (failure)");
    }

    private static void ExitCodes()
    {
        Check.True(ShotEventParser.ExitCodeMatches(0, ShotEventStatus.ShotLikely),
            "exit 0 agrees with a shot");
        Check.True(ShotEventParser.ExitCodeMatches(5, ShotEventStatus.MotionPossible),
            "exit 5 agrees with possible motion");
        Check.True(ShotEventParser.ExitCodeMatches(2, ShotEventStatus.NoEvent),
            "exit 2 agrees with no event");
        Check.True(ShotEventParser.ExitCodeMatches(4, ShotEventStatus.InsufficientData),
            "exit 4 agrees with insufficient data");
        Check.True(ShotEventParser.ExitCodeMatches(3, ShotEventStatus.InvalidInput),
            "exit 3 agrees with invalid input");
        Check.True(ShotEventParser.ExitCodeMatches(3, ShotEventStatus.ProcessingError),
            "exit 3 agrees with a processing failure");

        Check.False(ShotEventParser.ExitCodeMatches(0, ShotEventStatus.NoEvent),
            "exit 0 does not agree with no event");
        Check.False(ShotEventParser.ExitCodeMatches(2, ShotEventStatus.ShotLikely),
            "exit 2 does not agree with a shot");
        Check.False(ShotEventParser.ExitCodeMatches(5, ShotEventStatus.InsufficientData),
            "exit 5 does not agree with insufficient data");
    }
}
