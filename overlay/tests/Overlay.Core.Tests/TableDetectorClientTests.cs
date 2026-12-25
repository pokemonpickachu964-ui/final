using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using OverlayAssistant.Core.Detection;
using OverlayAssistant.Core.Diagnostics;

namespace OverlayAssistant.Core.Tests;

public static class TableDetectorClientTests
{
    public static void Run()
    {
        var workspace = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "overlay-detector-tests-" + Guid.NewGuid().ToString("N")));

        try
        {
            ArgumentsAndSuccess(workspace.FullName);
            NotFound(workspace.FullName);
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

    private static TableDetectorOptions OptionsFor(string workspace) => new()
    {
        PythonExecutable = "python",
        ScriptPath = Path.Combine(workspace, "table_detection.py"),
        MinConfidence = 0.6,
        Timeout = TimeSpan.FromSeconds(20),
    };

    private static string WriteFrame(string workspace)
    {
        var frame = Path.Combine(workspace, "frame.png");
        File.WriteAllBytes(frame, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        return frame;
    }

    private static string WriteScript(string workspace)
    {
        var script = Path.Combine(workspace, "table_detection.py");
        File.WriteAllText(script, "# test double for tools/table_detection.py\r\n");
        return script;
    }

    private static void ArgumentsAndSuccess(string workspace)
    {
        var script = WriteScript(workspace);
        var frame = WriteFrame(workspace);
        var log = new InMemoryLogSink();
        var capturedAt = new DateTimeOffset(2026, 5, 6, 7, 8, 9, 100, TimeSpan.Zero);

        var runner = new StubDetectorRunner(arguments =>
        {
            StubDetectorRunner.WritePayload(arguments, TableDetectionParsingTests.FoundPayload);
            return TableDetectorProcessResult.Completed(0, string.Empty, string.Empty);
        });

        var client = new TableDetectorClient(runner, OptionsFor(workspace), log, workspace);
        var result = client.DetectAsync(frame, capturedAt, CancellationToken.None).GetAwaiter().GetResult();

        Check.Equal(1, runner.Calls, "the detector is started once");
        Check.Equal("python", runner.LastExecutable, "the configured interpreter is used");
        Check.True(runner.LastArguments.Count > 0, "arguments were passed");
        Check.Equal(script, runner.LastArguments[0], "the script is the first argument");
        Check.Equal(frame, StubDetectorRunner.FindArgument(runner.LastArguments, "--input"), "the frame is passed as --input");
        Check.NotNull(StubDetectorRunner.FindArgument(runner.LastArguments, "--json"), "a JSON result path is passed");
        Check.Equal("0.6", StubDetectorRunner.FindArgument(runner.LastArguments, "--min-confidence"), "the confidence override is passed");
        Check.Equal(
            capturedAt.ToString("o", System.Globalization.CultureInfo.InvariantCulture),
            StubDetectorRunner.FindArgument(runner.LastArguments, "--captured-at"),
            "the capture timestamp is echoed to the detector");
        Check.True(runner.LastArguments.Contains("--quiet"), "the detector runs quietly");
        Check.True(
            runner.LastArguments.Contains("--debug-png"),
            "a debug image is requested when enabled");

        Check.Equal(TableDetectionStatus.Found, result.Status, "a found payload becomes a found result");
        Check.True(result.Found, "the result is drawable");
        Check.Equal(4, result.Boundary.Count, "the boundary is carried through");

        var jsonPath = StubDetectorRunner.FindArgument(runner.LastArguments, "--json");
        Check.False(File.Exists(jsonPath!), "the temporary JSON file is cleaned up");
    }

    private static void NotFound(string workspace)
    {
        WriteScript(workspace);
        var frame = WriteFrame(workspace);
        var log = new InMemoryLogSink();

        var runner = new StubDetectorRunner(arguments =>
        {
            StubDetectorRunner.WritePayload(arguments, TableDetectionParsingTests.NotFoundPayload);
            return TableDetectorProcessResult.Completed(2, string.Empty, string.Empty);
        });

        var client = new TableDetectorClient(runner, OptionsFor(workspace), log, workspace);
        var result = client.DetectAsync(frame, DateTimeOffset.UtcNow, CancellationToken.None).GetAwaiter().GetResult();

        Check.Equal(TableDetectionStatus.NotFound, result.Status, "exit code 2 becomes not-found");
        Check.False(result.IsError, "not-found is not a processing error");
        Check.False(result.Found, "not-found is not drawable");
        Check.Equal(0, result.Boundary.Count, "not-found carries no boundary");

        // Exit code 2 without a payload must still produce a valid not-found result.
        var silentRunner = new StubDetectorRunner(_ => TableDetectorProcessResult.Completed(2, string.Empty, string.Empty));
        var silentClient = new TableDetectorClient(silentRunner, OptionsFor(workspace), log, workspace);
        var silent = silentClient.DetectAsync(frame, DateTimeOffset.UtcNow, CancellationToken.None).GetAwaiter().GetResult();

        Check.Equal(TableDetectionStatus.NotFound, silent.Status, "a silent exit code 2 is still not-found");
        Check.True(silent.Error is { Length: > 0 }, "a silent not-found result explains itself");
    }

    private static void Failures(string workspace)
    {
        WriteScript(workspace);
        var frame = WriteFrame(workspace);
        var log = new InMemoryLogSink();

        // Exit code 3 with an invalid-input payload.
        var invalidRunner = new StubDetectorRunner(arguments =>
        {
            StubDetectorRunner.WritePayload(
                arguments,
                "{ \"status\": \"invalid_input\", \"confidence\": 0.0, \"boundary\": [], " +
                "\"processed_at\": \"2026-05-06T07:08:09.400+00:00\", \"error\": \"could not read image\" }");
            return TableDetectorProcessResult.Completed(3, string.Empty, string.Empty);
        });
        var invalid = new TableDetectorClient(invalidRunner, OptionsFor(workspace), log, workspace)
            .DetectAsync(frame, DateTimeOffset.UtcNow, CancellationToken.None).GetAwaiter().GetResult();

        Check.Equal(TableDetectionStatus.InvalidInput, invalid.Status, "exit code 3 with invalid_input stays invalid-input");
        Check.True(invalid.IsError, "invalid input is an error status");
        Check.False(invalid.Found, "invalid input is never drawable");

        // Exit code 3 with a processing-error payload.
        var processingRunner = new StubDetectorRunner(arguments =>
        {
            StubDetectorRunner.WritePayload(
                arguments,
                "{ \"status\": \"processing_error\", \"confidence\": 0.0, \"boundary\": [], " +
                "\"processed_at\": \"2026-05-06T07:08:09.400+00:00\", \"error\": \"config error\" }");
            return TableDetectorProcessResult.Completed(3, string.Empty, string.Empty);
        });
        var processing = new TableDetectorClient(processingRunner, OptionsFor(workspace), log, workspace)
            .DetectAsync(frame, DateTimeOffset.UtcNow, CancellationToken.None).GetAwaiter().GetResult();

        Check.Equal(TableDetectionStatus.ProcessingError, processing.Status, "exit code 3 with processing_error stays a processing error");

        // A crash (exit code 1) is a processing error, never "not found".
        var crashRunner = new StubDetectorRunner(_ =>
            TableDetectorProcessResult.Completed(1, string.Empty, "Traceback (most recent call last):"));
        var crash = new TableDetectorClient(crashRunner, OptionsFor(workspace), log, workspace)
            .DetectAsync(frame, DateTimeOffset.UtcNow, CancellationToken.None).GetAwaiter().GetResult();

        Check.Equal(TableDetectionStatus.ProcessingError, crash.Status, "a crashing detector is a processing error");
        Check.True(
            crash.Error is { Length: > 0 } && crash.Error!.Contains("Traceback", StringComparison.Ordinal),
            "the stderr detail is kept");

        // Success exit code with a not-found payload is a contract breach.
        var contradictoryRunner = new StubDetectorRunner(arguments =>
        {
            StubDetectorRunner.WritePayload(arguments, TableDetectionParsingTests.NotFoundPayload);
            return TableDetectorProcessResult.Completed(0, string.Empty, string.Empty);
        });
        var contradictory = new TableDetectorClient(contradictoryRunner, OptionsFor(workspace), log, workspace)
            .DetectAsync(frame, DateTimeOffset.UtcNow, CancellationToken.None).GetAwaiter().GetResult();

        Check.Equal(
            TableDetectionStatus.ProcessingError,
            contradictory.Status,
            "exit code 0 with a not-found payload is refused instead of trusted");

        // A found payload with three corners must not become a drawable result.
        var truncatedRunner = new StubDetectorRunner(arguments =>
        {
            StubDetectorRunner.WritePayload(
                arguments,
                "{ \"status\": \"found\", \"confidence\": 0.9, \"boundary\": [[1,2],[3,4],[5,6]], " +
                "\"processed_at\": \"2026-05-06T07:08:09.400+00:00\" }");
            return TableDetectorProcessResult.Completed(0, string.Empty, string.Empty);
        });
        var truncated = new TableDetectorClient(truncatedRunner, OptionsFor(workspace), log, workspace)
            .DetectAsync(frame, DateTimeOffset.UtcNow, CancellationToken.None).GetAwaiter().GetResult();

        Check.Equal(TableDetectionStatus.ProcessingError, truncated.Status, "a truncated boundary is a processing error");
        Check.False(truncated.Found, "a truncated boundary is never drawn");

        // Timeout.
        var timeoutRunner = new StubDetectorRunner(_ =>
            TableDetectorProcessResult.CreateTimedOut(string.Empty, string.Empty));
        var timeout = new TableDetectorClient(timeoutRunner, OptionsFor(workspace), log, workspace)
            .DetectAsync(frame, DateTimeOffset.UtcNow, CancellationToken.None).GetAwaiter().GetResult();

        Check.Equal(TableDetectionStatus.ProcessingError, timeout.Status, "a timeout is a processing error");
        Check.True(
            timeout.Error is { Length: > 0 } && timeout.Error!.Contains("within", StringComparison.Ordinal),
            "the timeout message states the limit");

        // Interpreter missing.
        var missingRunner = new StubDetectorRunner(_ =>
            TableDetectorProcessResult.NotStarted("The system cannot find the file specified."));
        var missing = new TableDetectorClient(missingRunner, OptionsFor(workspace), log, workspace)
            .DetectAsync(frame, DateTimeOffset.UtcNow, CancellationToken.None).GetAwaiter().GetResult();

        Check.Equal(TableDetectionStatus.ProcessingError, missing.Status, "a missing interpreter is a processing error");
        Check.True(
            missing.Error is { Length: > 0 } && missing.Error!.Contains("could not be started", StringComparison.Ordinal),
            "the start failure is explained");
    }

    private static void Guards(string workspace)
    {
        WriteScript(workspace);
        var log = new InMemoryLogSink();

        var runner = new StubDetectorRunner(_ =>
            throw new InvalidOperationException("the runner must not be called"));

        var client = new TableDetectorClient(runner, OptionsFor(workspace), log, workspace);

        var missingFrame = client
            .DetectAsync(Path.Combine(workspace, "absent.png"), DateTimeOffset.UtcNow, CancellationToken.None)
            .GetAwaiter().GetResult();

        Check.Equal(TableDetectionStatus.InvalidInput, missingFrame.Status, "a missing frame is invalid input");
        Check.Equal(0, runner.Calls, "the detector is not started for a missing frame");

        var emptyPath = client.DetectAsync(string.Empty, DateTimeOffset.UtcNow, CancellationToken.None)
            .GetAwaiter().GetResult();
        Check.Equal(TableDetectionStatus.InvalidInput, emptyPath.Status, "an empty frame path is invalid input");

        var frame = WriteFrame(workspace);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        var cancelledResult = client.DetectAsync(frame, DateTimeOffset.UtcNow, cancelled.Token)
            .GetAwaiter().GetResult();

        Check.Equal(TableDetectionStatus.ProcessingError, cancelledResult.Status, "a pre-cancelled token is a processing error");
        Check.Equal(0, runner.Calls, "the detector is not started when already cancelled");

        var misconfigured = new TableDetectorClient(
            runner,
            new TableDetectorOptions { ScriptPath = Path.Combine(workspace, "missing.py") },
            log,
            workspace);

        var misconfiguredResult = misconfigured.DetectAsync(frame, DateTimeOffset.UtcNow, CancellationToken.None)
            .GetAwaiter().GetResult();

        Check.Equal(TableDetectionStatus.InvalidInput, misconfiguredResult.Status, "a missing script is a configuration (invalid input) error");
        Check.Equal(0, runner.Calls, "the detector is not started with a missing script");
    }

    private static void Options(string workspace)
    {
        var options = OptionsFor(workspace);
        Check.Equal(0, options.Validate().Count, "valid options have no problems");

        Check.True(
            new TableDetectorOptions { ScriptPath = string.Empty }.Validate().Count > 0,
            "an empty script path is a problem");
        Check.True(
            new TableDetectorOptions { ScriptPath = options.ScriptPath, PythonExecutable = " " }.Validate().Count > 0,
            "an empty interpreter is a problem");
        Check.True(
            new TableDetectorOptions { ScriptPath = options.ScriptPath, MinConfidence = 1.4 }.Validate().Count > 0,
            "a confidence above 1 is a problem");
        Check.True(
            new TableDetectorOptions { ScriptPath = options.ScriptPath, MinConfidence = -0.2 }.Validate().Count > 0,
            "a negative confidence is a problem");
        Check.True(
            new TableDetectorOptions { ScriptPath = options.ScriptPath, Timeout = TimeSpan.Zero }.Validate().Count > 0,
            "a zero timeout is a problem");
        Check.True(
            new TableDetectorOptions { ScriptPath = options.ScriptPath, ConfigPath = Path.Combine(workspace, "nope.json") }
                .Validate().Count > 0,
            "a missing config file is a problem");

        var arguments = options.BuildArguments(
            "frame.png", "result.json", null, new DateTimeOffset(2026, 5, 6, 7, 8, 9, TimeSpan.Zero));

        Check.False(arguments.Contains("--debug-png"), "no debug image is requested when the path is empty");
        Check.False(arguments.Contains("--config"), "no config override is passed when unset");
        Check.Equal(0, options.Validate().Count, "building arguments does not affect validation");
    }
}
