using System;
using System.IO;
using System.Linq;
using System.Threading;
using OverlayAssistant.Core.Cue;
using OverlayAssistant.Core.Detection;
using OverlayAssistant.Core.Diagnostics;

namespace OverlayAssistant.Core.Tests;

/// <summary>
/// The cue-detector client: command line, exit-code mapping, and the rule that anything the client
/// cannot verify becomes a reported failure instead of a confident answer.
/// </summary>
public static class CueDetectorClientTests
{
    public static void Run()
    {
        var workspace = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "overlay-cue-detector-" + Guid.NewGuid().ToString("N")));

        try
        {
            Arguments(workspace.FullName);
            Detected(workspace.FullName);
            Ambiguous(workspace.FullName);
            NoCue(workspace.FullName);
            NoTable(workspace.FullName);
            Failures(workspace.FullName);
            Guards(workspace.FullName);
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
        var path = Path.Combine(workspace, "cue_detection.py");
        File.WriteAllText(path, "# test double for tools/cue_detection.py\r\n");
        return path;
    }

    private static string Frame(string workspace)
    {
        var path = Path.Combine(workspace, "frame.png");
        File.WriteAllBytes(path, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        return path;
    }

    private static CueDetectorOptions OptionsFor(string workspace) => new()
    {
        PythonExecutable = "python",
        ScriptPath = Path.Combine(workspace, "cue_detection.py"),
        MinConfidence = 0.65,
        Timeout = TimeSpan.FromSeconds(20),
    };

    private static CueDetectionResult Run(
        string workspace,
        string payload,
        int exitCode,
        string standardError = "")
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

            return TableDetectorProcessResult.Completed(exitCode, string.Empty, standardError);
        });

        return new CueDetectorClient(runner, OptionsFor(workspace), log, workspace)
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
            StubDetectorRunner.WritePayload(arguments, CuePayloads.Detected);
            return TableDetectorProcessResult.Completed(0, string.Empty, string.Empty);
        });

        var options = OptionsFor(workspace);
        var client = new CueDetectorClient(runner, options, log, workspace);
        var result = client.DetectAsync(frame, capturedAt, CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        Check.Equal(1, runner.Calls, "the detector is started once");
        Check.Equal("python", runner.LastExecutable, "the configured interpreter is used");
        Check.Equal(options.ScriptPath, runner.LastArguments[0], "the script is the first argument");
        Check.Equal(frame, StubDetectorRunner.FindArgument(runner.LastArguments, "--input"),
            "the frame is passed as --input");
        Check.Equal("0.65",
            StubDetectorRunner.FindArgument(runner.LastArguments, "--min-confidence"),
            "the confidence override is passed");
        Check.Equal(capturedAt.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
            StubDetectorRunner.FindArgument(runner.LastArguments, "--captured-at"),
            "the capture timestamp is echoed to the detector");
        Check.True(runner.LastArguments.Contains("--quiet"), "the detector runs quietly");
        Check.True(result.HasCueBall, "a detected payload becomes a drawable result");
        Check.Equal("white", result.CueBall!.ColourFamily, "the evidence survives the round trip");

        var jsonPath = StubDetectorRunner.FindArgument(runner.LastArguments, "--json");
        Check.False(File.Exists(jsonPath!), "the temporary JSON file is cleaned up");
        Check.True(result.Payload is { Length: > 0 }, "the payload survives the file cleanup");
    }

    private static void Detected(string workspace)
    {
        var result = Run(workspace, CuePayloads.Detected, 0);
        Check.Equal(CueDetectionStatus.CueDetected, result.Status, "exit code 0 becomes cue_detected");

        var contradictory = Run(workspace, CuePayloads.Ambiguous, 0);
        Check.Equal(CueDetectionStatus.ProcessingError, contradictory.Status,
            "exit code 0 with an ambiguous payload is refused");

        var unparsable = Run(workspace, "{not json", 0);
        Check.Equal(CueDetectionStatus.ProcessingError, unparsable.Status,
            "exit code 0 with an unparsable payload is refused");
        Check.False(unparsable.HasCueBall, "a refused success draws nothing");
    }

    private static void Ambiguous(string workspace)
    {
        var result = Run(workspace, CuePayloads.Ambiguous, CueDetectorClient.ExitCodeAmbiguous);
        Check.Equal(CueDetectionStatus.Ambiguous, result.Status, "exit code 5 becomes ambiguous");
        Check.False(result.HasCueBall, "an ambiguous answer draws no confirmed cue ball");

        var wrongPayload = Run(workspace, CuePayloads.Detected, CueDetectorClient.ExitCodeAmbiguous);
        Check.Equal(CueDetectionStatus.ProcessingError, wrongPayload.Status,
            "exit code 5 with a detected payload is refused");
    }

    private static void NoCue(string workspace)
    {
        var result = Run(workspace, CuePayloads.NoCue, CueDetectorClient.ExitCodeNoCue);
        Check.Equal(CueDetectionStatus.NoCue, result.Status, "exit code 2 becomes no_cue");
        Check.True(result.IsEmptyFrame, "no_cue is an empty frame, not a failure");

        var wrongPayload = Run(workspace, CuePayloads.NoTable, CueDetectorClient.ExitCodeNoCue);
        Check.Equal(CueDetectionStatus.ProcessingError, wrongPayload.Status,
            "exit code 2 with a no_table payload is refused");
    }

    private static void NoTable(string workspace)
    {
        var result = Run(workspace, CuePayloads.NoTable, CueDetectorClient.ExitCodeNoTable);
        Check.Equal(CueDetectionStatus.NoTable, result.Status, "exit code 4 becomes no_table");
        Check.True(result.IsFailure, "no table is a failure, never an empty frame");

        var wrongPayload = Run(workspace, CuePayloads.NoCue, CueDetectorClient.ExitCodeNoTable);
        Check.Equal(CueDetectionStatus.ProcessingError, wrongPayload.Status,
            "exit code 4 with a no_cue payload is refused");
    }

    private static void Failures(string workspace)
    {
        var invalid = Run(
            workspace, CuePayloads.InvalidInput, CueDetectorClient.ExitCodeInvalidInput);
        Check.Equal(CueDetectionStatus.InvalidInput, invalid.Status,
            "exit code 3 with an invalid_input payload is returned as reported");

        var processing = Run(
            workspace, CuePayloads.ProcessingError, CueDetectorClient.ExitCodeInvalidInput);
        Check.Equal(CueDetectionStatus.ProcessingError, processing.Status,
            "exit code 3 with a processing_error payload is returned as reported");
        Check.False(processing.HasCueBall, "a processing error draws nothing");

        var rejected = Run(
            workspace, string.Empty, CueDetectorClient.ExitCodeInvalidInput, "boom: no frame");
        Check.Equal(CueDetectionStatus.ProcessingError, rejected.Status,
            "exit code 3 without a payload is a processing error");
        Check.True(rejected.Describe().Contains("boom", StringComparison.Ordinal),
            "the stderr line is kept as the reason");

        var unknown = Run(workspace, string.Empty, 42, "what happened");
        Check.Equal(CueDetectionStatus.ProcessingError, unknown.Status,
            "an unexpected exit code is a processing error");
        Check.False(unknown.HasCueBall, "an unexpected exit code draws nothing");

        Script(workspace);
        var frame = Frame(workspace);
        var log = new InMemoryLogSink();
        var notStarted = new StubDetectorRunner(_ => TableDetectorProcessResult.NotStarted("no python"));
        var failed = new CueDetectorClient(notStarted, OptionsFor(workspace), log, workspace)
            .DetectAsync(frame, DateTimeOffset.UtcNow, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        Check.Equal(CueDetectionStatus.ProcessingError, failed.Status,
            "a detector that cannot start is a failure");
        Check.True(failed.Describe().Contains("no python", StringComparison.Ordinal),
            "the start error is reported");

        var timedOut = new StubDetectorRunner(_ => TableDetectorProcessResult.CreateTimedOut("", ""));
        var slow = new CueDetectorClient(timedOut, OptionsFor(workspace), log, workspace)
            .DetectAsync(frame, DateTimeOffset.UtcNow, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        Check.Equal(CueDetectionStatus.ProcessingError, slow.Status, "a timeout is a failure");
        Check.True(slow.Describe().Contains("did not finish", StringComparison.Ordinal),
            "the timeout is explained");
    }

    private static void Guards(string workspace)
    {
        Script(workspace);
        var frame = Frame(workspace);
        var log = new InMemoryLogSink();
        var runner = new StubDetectorRunner(_ =>
        {
            throw new InvalidOperationException("the detector must not be started for this case");
        });

        var client = new CueDetectorClient(runner, OptionsFor(workspace), log, workspace);

        var noPath = client.DetectAsync("  ", DateTimeOffset.UtcNow, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        Check.Equal(CueDetectionStatus.InvalidInput, noPath.Status, "a blank frame path is invalid");

        var missing = client
            .DetectAsync(Path.Combine(workspace, "nope.png"), DateTimeOffset.UtcNow,
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        Check.Equal(CueDetectionStatus.InvalidInput, missing.Status, "a missing frame is invalid");

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var cancelled = client.DetectAsync(frame, DateTimeOffset.UtcNow, cancellation.Token)
            .GetAwaiter()
            .GetResult();
        Check.Equal(CueDetectionStatus.ProcessingError, cancelled.Status, "a cancelled run is a failure");

        var unconfigured = new CueDetectorClient(
                runner,
                new CueDetectorOptions { ScriptPath = string.Empty },
                log,
                workspace)
            .DetectAsync(frame, DateTimeOffset.UtcNow, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        Check.Equal(CueDetectionStatus.InvalidInput, unconfigured.Status,
            "an unconfigured detector is invalid input, not an empty table");
        Check.Equal(0, runner.Calls, "the process is never started for an unusable request");

        var options = OptionsFor(workspace);
        Check.Equal(0, options.Validate().Count, "valid options report no problems");

        var badConfidence = new CueDetectorOptions
        {
            ScriptPath = options.ScriptPath,
            MinConfidence = 1.5,
        };
        Check.True(badConfidence.Validate().Count > 0, "an impossible confidence is a problem");

        var badTimeout = new CueDetectorOptions
        {
            ScriptPath = options.ScriptPath,
            Timeout = TimeSpan.FromMilliseconds(50),
        };
        Check.True(badTimeout.Validate().Count > 0, "an impossible timeout is a problem");

        var missingConfig = new CueDetectorOptions
        {
            ScriptPath = options.ScriptPath,
            ConfigPath = Path.Combine(workspace, "missing.json"),
        };
        Check.True(missingConfig.Validate().Count > 0, "a missing config file is a problem");

        var noPython = new CueDetectorOptions
        {
            PythonExecutable = " ",
            ScriptPath = options.ScriptPath,
        };
        Check.True(noPython.Validate().Count > 0, "a blank interpreter is a problem");

        Check.Throws<ArgumentException>(
            () => options.BuildArguments("  ", "out.json", null, DateTimeOffset.UtcNow),
            "an empty frame path cannot be built into a command line");
        Check.Throws<ArgumentException>(
            () => options.BuildArguments(frame, "  ", null, DateTimeOffset.UtcNow),
            "an empty result path cannot be built into a command line");

        var withConfig = new CueDetectorOptions
        {
            ScriptPath = options.ScriptPath,
            ConfigPath = Path.Combine(workspace, "config.json"),
            WriteDebugImage = true,
        };
        File.WriteAllText(Path.Combine(workspace, "config.json"), "{}");
        var arguments = withConfig.BuildArguments(
            frame, "out.json", "debug.png", DateTimeOffset.UtcNow);
        Check.Equal(Path.Combine(workspace, "config.json"),
            StubDetectorRunner.FindArgument(arguments, "--config"), "the config file is passed");
        Check.Equal("debug.png", StubDetectorRunner.FindArgument(arguments, "--debug-png"),
            "the debug image is passed as a separate file");
    }
}
