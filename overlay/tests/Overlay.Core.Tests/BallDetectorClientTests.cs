using System;
using System.IO;
using System.Linq;
using System.Threading;
using OverlayAssistant.Core.Detection;
using OverlayAssistant.Core.Diagnostics;
using OverlayAssistant.Core.Tracking;

namespace OverlayAssistant.Core.Tests;

/// <summary>
/// The ball-detector client: command line, exit-code mapping and the rule that a broken detector
/// is never reported as "no balls".
/// </summary>
public static class BallDetectorClientTests
{
    public static void Run()
    {
        var workspace = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "overlay-ball-detector-" + Guid.NewGuid().ToString("N")));

        try
        {
            Arguments(workspace.FullName);
            Found(workspace.FullName);
            Negative(workspace.FullName);
            Failures(workspace.FullName);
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
        var path = Path.Combine(workspace, "ball_detection.py");
        File.WriteAllText(path, "# test double for tools/ball_detection.py\r\n");
        return path;
    }

    private static string Frame(string workspace)
    {
        var path = Path.Combine(workspace, "frame.png");
        File.WriteAllBytes(path, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        return path;
    }

    private static BallDetectorOptions OptionsFor(string workspace) => new()
    {
        PythonExecutable = "python",
        ScriptPath = Path.Combine(workspace, "ball_detection.py"),
        MinConfidence = 0.4,
        MaxBalls = 12,
        Timeout = TimeSpan.FromSeconds(20),
    };

    private static BallDetectionResult Run(
        string workspace,
        string payload,
        int exitCode,
        string script = "")
    {
        Script(workspace);
        var frame = Frame(workspace);
        var log = new InMemoryLogSink();
        var runner = new StubDetectorRunner(arguments =>
        {
            if (payload.Length > 0)
            {
                StubDetectorRunner.WritePayload(arguments, payload);
            }

            return TableDetectorProcessResult.Completed(exitCode, string.Empty, script);
        });

        return new BallDetectorClient(runner, OptionsFor(workspace), log, workspace)
            .DetectAsync(frame, DateTimeOffset.UtcNow, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
    }

    private static void Arguments(string workspace)
    {
        Script(workspace);
        var frame = Frame(workspace);
        var log = new InMemoryLogSink();
        var capturedAt = new DateTimeOffset(2026, 12, 25, 11, 50, 43, 100, TimeSpan.Zero);

        var runner = new StubDetectorRunner(arguments =>
        {
            StubDetectorRunner.WritePayload(arguments, BallPayloads.TwoBalls);
            return TableDetectorProcessResult.Completed(0, string.Empty, string.Empty);
        });

        var options = OptionsFor(workspace);
        var client = new BallDetectorClient(runner, options, log, workspace);
        var result = client.DetectAsync(frame, capturedAt, CancellationToken.None).GetAwaiter().GetResult();

        Check.Equal(1, runner.Calls, "the detector is started once");
        Check.Equal("python", runner.LastExecutable, "the configured interpreter is used");
        Check.Equal(options.ScriptPath, runner.LastArguments[0], "the script is the first argument");
        Check.Equal(
            frame,
            StubDetectorRunner.FindArgument(runner.LastArguments, "--input"),
            "the frame is passed as --input");
        Check.Equal(
            "0.4",
            StubDetectorRunner.FindArgument(runner.LastArguments, "--min-confidence"),
            "the confidence override is passed");
        Check.Equal(
            "12",
            StubDetectorRunner.FindArgument(runner.LastArguments, "--max-balls"),
            "the ball cap is passed");
        Check.Equal(
            capturedAt.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
            StubDetectorRunner.FindArgument(runner.LastArguments, "--captured-at"),
            "the capture timestamp is echoed to the detector");
        Check.True(runner.LastArguments.Contains("--quiet"), "the detector runs quietly");
        Check.True(result.HasBalls, "a found payload becomes a drawable result");
        Check.Equal(2, result.Balls.Count, "both balls survive the round trip");

        var jsonPath = StubDetectorRunner.FindArgument(runner.LastArguments, "--json");
        Check.False(File.Exists(jsonPath!), "the temporary JSON file is cleaned up");
        Check.True(result.Payload is { Length: > 0 }, "the payload survives the file cleanup");
    }

    private static void Found(string workspace)
    {
        var result = Run(workspace, BallPayloads.TwoBalls, 0);
        Check.Equal(BallDetectionStatus.BallsFound, result.Status, "exit code 0 becomes balls_found");
        Check.True(result.HasBalls, "exit code 0 is drawable");

        // Exit code 0 with a negative payload is a contract breach.
        var contradictory = Run(workspace, BallPayloads.NoBalls, 0);
        Check.Equal(
            BallDetectionStatus.ProcessingError,
            contradictory.Status,
            "exit code 0 with a no_balls payload is refused");

        var unparsable = Run(workspace, "{not json", 0);
        Check.Equal(
            BallDetectionStatus.ProcessingError,
            unparsable.Status,
            "exit code 0 with an unparsable payload is refused");
    }

    private static void Negative(string workspace)
    {
        var noBalls = Run(workspace, BallPayloads.NoBalls, BallDetectorClient.ExitCodeNoBalls);
        Check.Equal(BallDetectionStatus.NoBalls, noBalls.Status, "exit code 2 becomes no_balls");
        Check.False(noBalls.IsError, "a clean no_balls is not an error");
        Check.False(noBalls.HasBalls, "no_balls is not drawable");

        var noTable = Run(workspace, BallPayloads.NoTable, BallDetectorClient.ExitCodeNoTable);
        Check.Equal(BallDetectionStatus.NoTable, noTable.Status, "exit code 4 becomes no_table");
        Check.True(noTable.IsTableMissing, "no_table is flagged");
        Check.False(noTable.IsError, "no_table is not a processing error");

        // A negative exit code without a trustworthy payload must *not* become a negative result.
        var silentNoBalls = Run(workspace, string.Empty, BallDetectorClient.ExitCodeNoBalls);
        Check.Equal(
            BallDetectionStatus.ProcessingError,
            silentNoBalls.Status,
            "a silent exit code 2 is a processing error, never 'no balls'");
        Check.True(silentNoBalls.IsError, "the silent negative is an error status");
        Check.False(silentNoBalls.HasBalls, "the silent negative is not drawable");

        var wrongPayload = Run(workspace, BallPayloads.TwoBalls, BallDetectorClient.ExitCodeNoBalls);
        Check.Equal(
            BallDetectionStatus.ProcessingError,
            wrongPayload.Status,
            "exit code 2 with a balls payload is refused");

        var silentNoTable = Run(workspace, string.Empty, BallDetectorClient.ExitCodeNoTable);
        Check.Equal(
            BallDetectionStatus.ProcessingError,
            silentNoTable.Status,
            "a silent exit code 4 is a processing error");
    }

    private static void Failures(string workspace)
    {
        var invalid = Run(workspace, BallPayloads.InvalidInput, BallDetectorClient.ExitCodeFailure);
        Check.Equal(
            BallDetectionStatus.InvalidInput,
            invalid.Status,
            "exit code 3 with an invalid_input payload stays invalid-input");
        Check.True(invalid.IsError, "invalid input is an error status");

        var processing = Run(workspace, BallPayloads.ProcessingError, BallDetectorClient.ExitCodeFailure);
        Check.Equal(
            BallDetectionStatus.ProcessingError,
            processing.Status,
            "exit code 3 with a processing_error payload stays a processing error");

        var crash = Run(workspace, string.Empty, 1, "Traceback (most recent call last):");
        Check.Equal(BallDetectionStatus.ProcessingError, crash.Status, "a crash is a processing error");
        Check.True(
            crash.Error is { Length: > 0 } && crash.Error!.Contains("Traceback", StringComparison.Ordinal),
            "the stderr detail is kept");
        Check.False(crash.HasBalls, "a crash is never drawable");

        var notStarted = new BallDetectorClient(
                new StubDetectorRunner(_ => TableDetectorProcessResult.NotStarted("python missing")),
                OptionsFor(workspace),
                new InMemoryLogSink(),
                workspace)
            .DetectAsync(Frame(workspace), DateTimeOffset.UtcNow, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        Check.Equal(
            BallDetectionStatus.ProcessingError,
            notStarted.Status,
            "a detector that cannot start is a processing error");
        Check.True(
            notStarted.Error is { Length: > 0 } && notStarted.Error!.Contains("could not be started", StringComparison.Ordinal),
            "the start failure is explained");

        var timedOut = new BallDetectorClient(
                new StubDetectorRunner(_ => TableDetectorProcessResult.CreateTimedOut(string.Empty, string.Empty)),
                OptionsFor(workspace),
                new InMemoryLogSink(),
                workspace)
            .DetectAsync(Frame(workspace), DateTimeOffset.UtcNow, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        Check.Equal(
            BallDetectionStatus.ProcessingError,
            timedOut.Status,
            "a timeout is a processing error, never 'no balls'");
    }

    private static void Guards(string workspace)
    {
        Script(workspace);
        var log = new InMemoryLogSink();
        var runner = new StubDetectorRunner(_ =>
            TableDetectorProcessResult.Completed(0, BallPayloads.TwoBalls, string.Empty));
        var client = new BallDetectorClient(runner, OptionsFor(workspace), log, workspace);

        var missingFrame = client
            .DetectAsync(Path.Combine(workspace, "absent.png"), DateTimeOffset.UtcNow, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        Check.Equal(
            BallDetectionStatus.InvalidInput,
            missingFrame.Status,
            "a missing frame is invalid input");
        Check.Equal(0, runner.Calls, "no process is started for a missing frame");

        var blankPath = client
            .DetectAsync("   ", DateTimeOffset.UtcNow, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        Check.Equal(BallDetectionStatus.InvalidInput, blankPath.Status, "a blank frame path is refused");

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelled = client
            .DetectAsync(Frame(workspace), DateTimeOffset.UtcNow, cancellation.Token)
            .GetAwaiter()
            .GetResult();
        Check.Equal(
            BallDetectionStatus.ProcessingError,
            cancelled.Status,
            "a cancelled run is an error, not an empty table");
        Check.Equal(0, runner.Calls, "a cancelled run starts no process");

        var misconfigured = new BallDetectorClient(
                runner,
                new BallDetectorOptions { PythonExecutable = "python", ScriptPath = string.Empty },
                log,
                workspace)
            .DetectAsync(Frame(workspace), DateTimeOffset.UtcNow, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        Check.Equal(
            BallDetectionStatus.InvalidInput,
            misconfigured.Status,
            "a missing script path is a configuration failure");
        Check.Equal(0, runner.Calls, "no process is started when the options are invalid");
    }

    private static void Options(string workspace)
    {
        var script = Script(workspace);
        var valid = new BallDetectorOptions
        {
            ScriptPath = script,
            Timeout = TimeSpan.FromSeconds(10),
        };
        Check.Equal(0, valid.Validate().Count, "the default options are valid once the script exists");

        Check.Equal(1, new BallDetectorOptions { ScriptPath = string.Empty }.Validate().Count,
            "an empty script path is reported");
        Check.Equal(
            1,
            new BallDetectorOptions { PythonExecutable = " " , ScriptPath = script }.Validate().Count,
            "an empty interpreter is reported");
        Check.Equal(
            1,
            new BallDetectorOptions { ScriptPath = Path.Combine(workspace, "nope.py") }.Validate().Count,
            "a missing script file is reported");
        Check.Equal(
            1,
            new BallDetectorOptions { ScriptPath = script, MinConfidence = 1.5 }.Validate().Count,
            "an out-of-range confidence is reported");
        Check.Equal(
            1,
            new BallDetectorOptions { ScriptPath = script, MaxBalls = 0 }.Validate().Count,
            "a zero ball cap is reported");
        Check.Equal(
            1,
            new BallDetectorOptions { ScriptPath = script, MaxBalls = 500 }.Validate().Count,
            "an oversized ball cap is reported");
        Check.Equal(
            1,
            new BallDetectorOptions { ScriptPath = script, Timeout = TimeSpan.FromMilliseconds(100) }.Validate().Count,
            "a too-short timeout is reported");
        Check.Equal(
            1,
            new BallDetectorOptions { ScriptPath = script, ConfigPath = Path.Combine(workspace, "absent.json") }.Validate().Count,
            "a missing config file is reported");

        var arguments = valid.BuildArguments(
            Path.Combine(workspace, "frame.png"),
            Path.Combine(workspace, "result.json"),
            null,
            DateTimeOffset.UnixEpoch);
        Check.False(arguments.Contains("--debug-png"), "no debug image is requested when disabled");
        Check.False(arguments.Contains("--min-confidence"), "no confidence override is passed by default");
        Check.False(arguments.Contains("--max-balls"), "no ball cap is passed by default");

        Check.Throws<ArgumentException>(
            () => valid.BuildArguments("  ", "result.json", null, DateTimeOffset.UnixEpoch),
            "a blank frame path is refused when building arguments");
        Check.Throws<ArgumentException>(
            () => valid.BuildArguments("frame.png", "  ", null, DateTimeOffset.UnixEpoch),
            "a blank result path is refused when building arguments");
    }
}
