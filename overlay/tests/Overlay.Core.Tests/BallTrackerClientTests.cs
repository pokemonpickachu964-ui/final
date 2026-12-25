using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using OverlayAssistant.Core.Detection;
using OverlayAssistant.Core.Diagnostics;
using OverlayAssistant.Core.Tracking;

namespace OverlayAssistant.Core.Tests;

/// <summary>
/// The tracker client and payload parser: exit-code mapping, temporary payload files, and the
/// consistency rules that keep a contradictory payload from erasing live ids.
/// </summary>
public static class BallTrackerClientTests
{
    public static void Run()
    {
        var workspace = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "overlay-ball-tracker-" + Guid.NewGuid().ToString("N")));

        try
        {
            Parsing(workspace.FullName);
            Rejections();
            ExitCodes(workspace.FullName);
            Guards(workspace.FullName);
            Options(workspace.FullName);
        }
        finally
        {
            try
            {
                workspace.Delete(recursive: true);
            }
            catch (IOException)
            {
                // Best effort.
            }
        }
    }

    private static string Script(string workspace)
    {
        var path = Path.Combine(workspace, "ball_tracking.py");
        File.WriteAllText(path, "# test double for tools/ball_tracking.py\r\n");
        return path;
    }

    private static BallTrackerOptions OptionsFor(string workspace) => new()
    {
        PythonExecutable = "python",
        ScriptPath = Path.Combine(workspace, "ball_tracking.py"),
        MinHitsActive = 2,
        Timeout = TimeSpan.FromSeconds(20),
    };

    private static BallTrackingResult Run(string workspace, string payload, int exitCode, string stderr = "")
    {
        Script(workspace);
        var runner = new StubDetectorRunner(arguments =>
        {
            if (payload.Length > 0)
            {
                StubDetectorRunner.WritePayload(arguments, payload);
            }

            return TableDetectorProcessResult.Completed(exitCode, string.Empty, stderr);
        });

        return new BallTrackerClient(runner, OptionsFor(workspace), new InMemoryLogSink(), workspace)
            .TrackAsync(new[] { BallPayloads.TwoBalls }, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
    }

    private static void Parsing(string workspace)
    {
        var parsed = BallTrackingParser.TryParse(BallPayloads.Tracked, out var result, out var error);

        Check.True(parsed, $"a tracked payload parses ({error})");
        Check.Equal(BallTrackingStatus.Tracked, result!.Status, "the status is tracked");
        Check.True(result.HasTracks, "the result is drawable");
        Check.Equal(2, result.Tracks.Count, "both tracks are read");
        Check.Equal(1, result.ActiveCount, "one track is active");
        Check.Equal(1, result.TentativeCount, "one track is tentative");
        Check.Equal(0, result.LostCount, "no track is lost");
        Check.Equal(3, result.FrameIndex, "the frame index is read");
        Check.Close(4.5, result.RegionShiftX, 0.001, "the region shift x is read");
        Check.Close(-2.0, result.RegionShiftY, 0.001, "the region shift y is read");

        var first = result.Tracks[0];
        Check.Equal(1, first.TrackId, "the first id is read");
        Check.Close(100.0, first.Centre.X, 0.001, "the first centre x");
        Check.Close(8.0, first.Radius, 0.001, "the first radius");
        Check.Equal(TrackedBallState.Active, first.State, "the first state is active");
        Check.Equal(5, first.Hits, "the hit count is read");
        Check.True(first.Observed, "the first track was observed");
        Check.Equal("white", first.ColourFamily, "the colour family is read");
        Check.True(
            first.Describe().Contains("#1", StringComparison.Ordinal),
            "the label carries the id");
        Check.True(
            !first.Describe().Contains("ball 1", StringComparison.OrdinalIgnoreCase),
            "the label never claims a ball number");

        var noTracks = BallTrackingParser.TryParse(BallPayloads.NoTracks, out var empty, out var emptyError);
        Check.True(noTracks, $"a no_tracks payload parses ({emptyError})");
        Check.Equal(BallTrackingStatus.NoTracks, empty!.Status, "the status is no_tracks");
        Check.True(empty.IsEmptyFrame, "no_tracks is an analysed empty frame");
        Check.False(empty.IsFailure, "no_tracks is not a failure");
        Check.False(empty.HasTracks, "no_tracks is not drawable");

        var failed = BallTrackingParser.TryParse(
            BallPayloads.DetectionFailed, out var detectionFailed, out var failedError);
        Check.True(failed, $"a detection_failed payload parses ({failedError})");
        Check.Equal(
            BallTrackingStatus.DetectionFailed,
            detectionFailed!.Status,
            "the status is detection_failed");
        Check.True(detectionFailed.IsFailure, "detection_failed is a failure");
        Check.False(detectionFailed.HasTracks, "a failure is not drawable even with tracks");
        Check.Equal(1, detectionFailed.Tracks.Count, "the kept ids are still reported");
        Check.False(detectionFailed.Tracks[0].Observed, "a kept id is marked unobserved");
        Check.True(
            detectionFailed.Describe().Contains("ids kept", StringComparison.Ordinal),
            "the description explains that ids were kept");

        var invalid = BallTrackingParser.TryParse(
            BallPayloads.InvalidInputFinal, out var invalidFinal, out var invalidError);
        Check.True(invalid, $"an invalid_input payload parses ({invalidError})");
        Check.Equal(
            BallTrackingStatus.InvalidInput,
            invalidFinal!.Status,
            "the status is invalid_input");
        Check.True(invalidFinal.IsFailure, "invalid input is a failure");
    }

    private static void Rejections()
    {
        var cases = new (string Name, string Payload)[]
        {
            ("tracked without tracks", BallPayloads.TrackedWithoutTracks),
            ("no_tracks with tracks", BallPayloads.NoTracksWithTracks),
            ("a failure without a reason", BallPayloads.FailureWithoutReason),
            ("duplicate track ids", BallPayloads.DuplicateTrackIds),
            ("an unknown track state", BallPayloads.UnknownState),
            ("a negative radius", BallPayloads.NegativeRadius),
            ("counts that disagree", BallPayloads.CountMismatch),
            ("a one-element region shift", BallPayloads.BadRegionShift),
            ("no final block", @"{ ""frames"": [] }"),
            ("a null final block", @"{ ""final"": null }"),
            ("an unknown status", @"{ ""final"": { ""status"": ""settled"" } }"),
            ("not an object", "[1, 2, 3]"),
            ("not JSON", "{final:}"),
            ("an empty payload", ""),
            ("a null payload", null!),
        };

        foreach (var (name, payload) in cases)
        {
            var parsed = BallTrackingParser.TryParse(payload, out var result, out var error);
            Check.False(parsed, $"refused: {name}");
            Check.Null(result, $"no result for: {name}");
            Check.True(error.Length > 0, $"a reason is given for: {name}");
        }
    }

    private static void ExitCodes(string workspace)
    {
        var tracked = Run(workspace, BallPayloads.Tracked, BallTrackerClient.ExitCodeTracked);
        Check.Equal(BallTrackingStatus.Tracked, tracked.Status, "exit code 0 becomes tracked");
        Check.Equal(2, tracked.Tracks.Count, "the tracks survive the CLI round trip");

        var noTracks = Run(workspace, BallPayloads.NoTracks, BallTrackerClient.ExitCodeNoTracks);
        Check.Equal(BallTrackingStatus.NoTracks, noTracks.Status, "exit code 2 becomes no_tracks");

        var contradiction = Run(workspace, BallPayloads.Tracked, BallTrackerClient.ExitCodeNoTracks);
        Check.Equal(
            BallTrackingStatus.ProcessingError,
            contradiction.Status,
            "exit code 2 with a tracked payload is refused");

        var silent = Run(workspace, string.Empty, BallTrackerClient.ExitCodeNoTracks);
        Check.Equal(
            BallTrackingStatus.ProcessingError,
            silent.Status,
            "a silent exit code 2 is a failure, never an empty table");

        var failed = Run(workspace, BallPayloads.DetectionFailed, BallTrackerClient.ExitCodeFailure);
        Check.Equal(
            BallTrackingStatus.DetectionFailed,
            failed.Status,
            "exit code 3 with a detection_failed payload stays detection_failed");

        var invalid = Run(workspace, BallPayloads.InvalidInputFinal, BallTrackerClient.ExitCodeFailure);
        Check.Equal(BallTrackingStatus.InvalidInput, invalid.Status, "exit code 3 with invalid_input");

        var crash = Run(workspace, string.Empty, 9, "Traceback (most recent call last):");
        Check.Equal(BallTrackingStatus.ProcessingError, crash.Status, "an unexpected exit code is a failure");
        Check.True(
            crash.Error is { Length: > 0 } && crash.Error!.Contains("Traceback", StringComparison.Ordinal),
            "the stderr detail is kept");

        var notStarted = new BallTrackerClient(
                new StubDetectorRunner(_ => TableDetectorProcessResult.NotStarted("python missing")),
                OptionsFor(workspace),
                new InMemoryLogSink(),
                workspace)
            .TrackAsync(new[] { BallPayloads.TwoBalls }, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        Check.Equal(
            BallTrackingStatus.ProcessingError,
            notStarted.Status,
            "a tracker that cannot start is a failure");

        var timedOut = new BallTrackerClient(
                new StubDetectorRunner(_ => TableDetectorProcessResult.CreateTimedOut(string.Empty, string.Empty)),
                OptionsFor(workspace),
                new InMemoryLogSink(),
                workspace)
            .TrackAsync(new[] { BallPayloads.TwoBalls }, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        Check.Equal(BallTrackingStatus.ProcessingError, timedOut.Status, "a timeout is a failure");
    }

    private static void Guards(string workspace)
    {
        Script(workspace);
        var runner = new StubDetectorRunner(arguments =>
        {
            StubDetectorRunner.WritePayload(arguments, BallPayloads.Tracked);
            return TableDetectorProcessResult.Completed(0, string.Empty, string.Empty);
        });
        var log = new InMemoryLogSink();
        var client = new BallTrackerClient(runner, OptionsFor(workspace), log, workspace);

        var payloads = new[] { BallPayloads.TwoBalls, BallPayloads.NoBalls, BallPayloads.TwoBalls };
        var result = client.TrackAsync(payloads, CancellationToken.None).GetAwaiter().GetResult();
        Check.True(result.HasTracks, "the replaying client returns the tracked state");

        var written = runner.LastArguments
            .SkipWhile(argument => argument != "--detections")
            .Skip(1)
            .TakeWhile(argument => argument != "--json")
            .ToList();

        Check.Equal(payloads.Length, written.Count, "every payload is written as its own file");
        Check.True(
            written.All(path => !File.Exists(path)),
            "the temporary payload files are removed afterwards");

        var jsonPath = StubDetectorRunner.FindArgument(runner.LastArguments, "--json");
        Check.False(File.Exists(jsonPath!), "the temporary tracking result is removed");
        Check.True(
            runner.LastArguments.Contains("--min-hits"),
            "the confirmation override is passed to the tracker");
        Check.True(result.Payload is { Length: > 0 }, "the tracker payload is kept for diagnostics");

        var empty = client.TrackAsync(Array.Empty<string>(), CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        Check.Equal(
            BallTrackingStatus.InvalidInput,
            empty.Status,
            "no payloads is invalid input, not an empty table");

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelled = client.TrackAsync(payloads, cancellation.Token).GetAwaiter().GetResult();
        Check.Equal(
            BallTrackingStatus.ProcessingError,
            cancelled.Status,
            "a cancelled run is a failure");
    }

    private static void Options(string workspace)
    {
        var script = Script(workspace);
        var valid = new BallTrackerOptions { ScriptPath = script, Timeout = TimeSpan.FromSeconds(10) };
        Check.Equal(0, valid.Validate().Count, "the default options are valid once the script exists");

        Check.Equal(1, new BallTrackerOptions { ScriptPath = string.Empty }.Validate().Count,
            "an empty script path is reported");
        Check.Equal(
            1,
            new BallTrackerOptions { ScriptPath = script, MinHitsActive = 0 }.Validate().Count,
            "a zero confirmation threshold is reported");
        Check.Equal(
            1,
            new BallTrackerOptions { ScriptPath = script, Timeout = TimeSpan.FromSeconds(120) }.Validate().Count,
            "a too-long timeout is reported");
        Check.Equal(
            1,
            new BallTrackerOptions { ScriptPath = script, ConfigPath = Path.Combine(workspace, "nope.json") }.Validate().Count,
            "a missing config file is reported");

        var payloadPaths = new List<string>
        {
            Path.Combine(workspace, "p1.json"),
            Path.Combine(workspace, "p2.json"),
        };
        var arguments = valid.BuildArguments(payloadPaths, Path.Combine(workspace, "out.json"));

        Check.Equal(script, arguments[0], "the script is the first argument");
        Check.Equal("--detections", arguments[1], "payloads are passed as --detections");
        Check.Equal(payloadPaths[0], arguments[2], "the first payload path is passed");
        Check.Equal(payloadPaths[1], arguments[3], "the second payload path is passed");
        Check.True(arguments.Contains("--quiet"), "the tracker runs quietly");
        Check.False(arguments.Contains("--min-hits"), "no threshold override is passed by default");

        Check.Throws<ArgumentException>(
            () => valid.BuildArguments(Array.Empty<string>(), "out.json"),
            "an empty payload list is refused when building arguments");
        Check.Throws<ArgumentException>(
            () => valid.BuildArguments(new[] { " " }, "out.json"),
            "a blank payload path is refused when building arguments");
        Check.Throws<ArgumentException>(
            () => valid.BuildArguments(payloadPaths, "  "),
            "a blank result path is refused when building arguments");
    }
}
