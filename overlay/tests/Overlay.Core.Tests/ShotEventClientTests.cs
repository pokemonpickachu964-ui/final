using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using OverlayAssistant.Core.Detection;
using OverlayAssistant.Core.Diagnostics;
using OverlayAssistant.Core.Events;

namespace OverlayAssistant.Core.Tests;

/// <summary>
/// The shot-event client and the frame window: the command line, the exit-code/payload agreement,
/// and the rule that anything the client cannot verify becomes a reported failure.
/// </summary>
public static class ShotEventClientTests
{
    public static void Run()
    {
        var workspace = Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "overlay-shot-events-" + Guid.NewGuid().ToString("N")));

        try
        {
            Arguments(workspace.FullName);
            Accepted(workspace.FullName);
            Mismatches(workspace.FullName);
            Failures(workspace.FullName);
            Guards(workspace.FullName);
            Window(workspace.FullName);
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
        var path = Path.Combine(workspace, "shot_events.py");
        File.WriteAllText(path, "# test double for tools/shot_events.py\r\n");
        return path;
    }

    private static string Frames(string workspace)
    {
        var path = Path.Combine(workspace, "frames.json");
        File.WriteAllText(path, "{\"frames\":[]}");
        return path;
    }

    private static ShotEventOptions OptionsFor(string workspace) => new()
    {
        PythonExecutable = "python",
        ScriptPath = Path.Combine(workspace, "shot_events.py"),
        MinShotConfidence = 0.6,
        Timeout = TimeSpan.FromSeconds(10),
    };

    private static ShotEventResult Run(
        string workspace,
        string payload,
        int exitCode,
        string standardError = "")
    {
        Script(workspace);
        var frames = Frames(workspace);
        var log = new InMemoryLogSink();
        var runner = new StubDetectorRunner(arguments =>
        {
            if (payload.Length > 0)
            {
                StubDetectorRunner.WritePayload(arguments, payload);
            }

            return TableDetectorProcessResult.Completed(exitCode, string.Empty, standardError);
        });

        return new ShotEventClient(runner, OptionsFor(workspace), log, workspace)
            .AnalyzeAsync(frames, DateTimeOffset.UtcNow, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
    }

    private static void Arguments(string workspace)
    {
        Script(workspace);
        var frames = Frames(workspace);
        var log = new InMemoryLogSink();

        var runner = new StubDetectorRunner(arguments =>
        {
            StubDetectorRunner.WritePayload(arguments, EventPayloads.ShotLikely);
            return TableDetectorProcessResult.Completed(0, string.Empty, string.Empty);
        });

        var options = OptionsFor(workspace);
        var result = new ShotEventClient(runner, options, log, workspace)
            .AnalyzeAsync(frames, DateTimeOffset.UtcNow, CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        Check.Equal(1, runner.Calls, "the detector is started once");
        Check.Equal("python", runner.LastExecutable, "the configured interpreter is used");
        Check.Equal(options.ScriptPath, runner.LastArguments[0],
            "the script is the first argument");
        Check.Equal(frames, StubDetectorRunner.FindArgument(runner.LastArguments, "--input"),
            "the frame window is passed as --input");
        Check.Equal("0.6", StubDetectorRunner.FindArgument(runner.LastArguments, "--min-confidence"),
            "the confidence override is passed");
        Check.True(StubDetectorRunner.FindArgument(runner.LastArguments, "--json") is not null,
            "the result path is passed as --json");
        Check.True(runner.LastArguments.Contains("--quiet"),
            "the human-readable summary is suppressed");
        Check.Equal(ShotEventStatus.ShotLikely, result.Status, "the shot payload is returned");
        Check.True(result.Found, "a shot is found");

        var jsonPath = StubDetectorRunner.FindArgument(runner.LastArguments, "--json");
        Check.False(jsonPath is not null && File.Exists(jsonPath),
            "the temporary result file is deleted");
    }

    private static void Accepted(string workspace)
    {
        var cases = new (string Payload, int Exit, ShotEventStatus Status)[]
        {
            (EventPayloads.ShotLikely, 0, ShotEventStatus.ShotLikely),
            (EventPayloads.MotionPossible, 5, ShotEventStatus.MotionPossible),
            (EventPayloads.NoEvent, 2, ShotEventStatus.NoEvent),
            (EventPayloads.InsufficientData, 4, ShotEventStatus.InsufficientData),
            (EventPayloads.ProcessingError, 3, ShotEventStatus.ProcessingError),
            (EventPayloads.InvalidInput, 3, ShotEventStatus.InvalidInput),
        };

        foreach (var (payload, exit, status) in cases)
        {
            var result = Run(workspace, payload, exit);
            Check.Equal(status, result.Status, $"exit {exit} agrees with {status}");
        }
    }

    private static void Mismatches(string workspace)
    {
        var lied = Run(workspace, EventPayloads.NoEvent, 0);
        Check.Equal(ShotEventStatus.ProcessingError, lied.Status,
            "exit 0 with a no_event payload is a failure");
        Check.True(lied.Error is { Length: > 0 } &&
                   lied.Error!.Contains("exited with code 0", StringComparison.Ordinal),
            "the mismatch is reported");

        var missed = Run(workspace, EventPayloads.ShotLikely, 2);
        Check.Equal(ShotEventStatus.ProcessingError, missed.Status,
            "exit 2 with a shot payload is a failure");

        var unreadable = Run(workspace, "{truncated", 3);
        Check.Equal(ShotEventStatus.ProcessingError, unreadable.Status,
            "an unparsable payload is a failure, not 'no event'");
        Check.True(unreadable.Error is { Length: > 0 }, "the parse error is reported");
    }

    private static void Failures(string workspace)
    {
        Script(workspace);
        var log = new InMemoryLogSink();

        var notStarted = new StubDetectorRunner(_ =>
            TableDetectorProcessResult.NotStarted("no python"));

        var result = new ShotEventClient(notStarted, OptionsFor(workspace), log, workspace)
            .AnalyzeAsync(Frames(workspace), DateTimeOffset.UtcNow, CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        Check.Equal(ShotEventStatus.ProcessingError, result.Status,
            "a process that cannot start is a processing failure");
        Check.True(result.Error is { Length: > 0 } &&
                   result.Error!.Contains("could not be started", StringComparison.Ordinal),
            "the start failure is explained");

        var timedOut = new StubDetectorRunner(_ =>
            TableDetectorProcessResult.CreateTimedOut(string.Empty, string.Empty));

        var timeout = new ShotEventClient(timedOut, OptionsFor(workspace), log, workspace)
            .AnalyzeAsync(Frames(workspace), DateTimeOffset.UtcNow, CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        Check.Equal(ShotEventStatus.ProcessingError, timeout.Status, "a timeout is a failure");
        Check.True(timeout.Error is { Length: > 0 } &&
                   timeout.Error!.Contains("did not finish", StringComparison.Ordinal),
            "the timeout is explained");
    }

    private static void Guards(string workspace)
    {
        Script(workspace);
        var log = new InMemoryLogSink();
        var runner = new StubDetectorRunner(_ => TableDetectorProcessResult.Completed(0, "", ""));

        var missing = new ShotEventClient(runner, OptionsFor(workspace), log, workspace)
            .AnalyzeAsync(
                Path.Combine(workspace, "nope.json"), DateTimeOffset.UtcNow, CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        Check.Equal(ShotEventStatus.InvalidInput, missing.Status,
            "a missing frame window is invalid input");
        Check.False(missing.IsEmptyFrame, "a missing frame window is not 'no event'");
        Check.True(missing.Error is { Length: > 0 }, "the missing file is explained");

        var blank = new ShotEventClient(runner, OptionsFor(workspace), log, workspace)
            .AnalyzeAsync(string.Empty, DateTimeOffset.UtcNow, CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        Check.Equal(ShotEventStatus.InvalidInput, blank.Status, "a blank path is invalid input");
        Check.Equal(0, runner.Calls, "no process is started without a path");

        var unconfigured = new ShotEventClient(
                runner,
                new ShotEventOptions { PythonExecutable = "python", ScriptPath = string.Empty },
                log,
                workspace)
            .AnalyzeAsync(Frames(workspace), DateTimeOffset.UtcNow, CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        Check.Equal(ShotEventStatus.InvalidInput, unconfigured.Status,
            "an unconfigured script is invalid input");
        Check.True(unconfigured.Error is { Length: > 0 }, "the configuration problem is listed");

        var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        var stopped = new ShotEventClient(runner, OptionsFor(workspace), log, workspace)
            .AnalyzeAsync(Frames(workspace), DateTimeOffset.UtcNow, cancelled.Token)
            .GetAwaiter()
            .GetResult();

        Check.Equal(ShotEventStatus.ProcessingError, stopped.Status, "a cancelled run is a failure");

        Check.True(OptionsFor(workspace).BuildArguments("in.json", "out.json").SequenceEqual(
                new[]
                {
                    Path.Combine(workspace, "shot_events.py"),
                    "--input", "in.json", "--json", "out.json", "--quiet",
                    "--min-confidence", "0.6",
                }),
            "the argument order is the documented one");
    }

    private static void Window(string workspace)
    {
        var window = new ShotEventFrameWindow(maxFrames: 3);
        var now = DateTimeOffset.UtcNow;

        Check.True(window.IsEmpty, "a new window is empty");
        Check.False(window.Append(0, now, "{\"status\":\"tracked\",\"tracks\":[]}"),
            "an empty payload is refused");
        Check.False(window.Append(0, now, "not json"), "a non-JSON payload is refused");
        Check.False(window.Append(0, now, "[]"), "an array is refused");
        Check.Equal(0, window.Count, "nothing was buffered by the refusals");

        Check.True(window.Append(0, now, "{\"status\":\"tracked\",\"tracks\":[]}"),
            "a tracking payload is accepted");
        Check.True(window.Append(1, now, "{\"status\":\"tracked\",\"tracks\":[]}",
                "{\"status\":\"cue_detected\",\"stick\":null}"),
            "a cue payload is accepted alongside");
        Check.True(window.Append(2, now, "{\"status\":\"tracked\",\"tracks\":[]}"),
            "a third frame is accepted");
        Check.True(window.IsFull, "the window is full");

        Check.True(window.Append(3, now, "{\"status\":\"tracked\",\"tracks\":[]}"),
            "a fourth frame is accepted");
        Check.Equal(1, window.Evicted, "the oldest frame is evicted");
        Check.Equal(3, window.Count, "the window stays bounded");
        Check.Equal(1, window.Frames[0].FrameIndex, "the oldest frame is gone");
        Check.True(window.Frames[0].HasCue, "the cue payload survived the eviction");

        var json = window.ToJson();
        Check.True(json.Contains("\"frames\":", StringComparison.Ordinal),
            "the window is emitted as a frames object");
        Check.True(json.Contains("\"cue\":", StringComparison.Ordinal),
            "the cue payload is embedded");
        Check.True(json.Contains("\"timestamp\":", StringComparison.Ordinal),
            "every frame carries a timestamp");

        window.Clear();
        Check.True(window.IsEmpty, "clearing empties the window");
        Check.Equal(0, window.Evicted, "clearing resets the eviction count");
        Check.True(window.Describe().Contains("0/3", StringComparison.Ordinal),
            "the description reports the fill level");

        Check.Throws<ArgumentOutOfRangeException>(
            () => new ShotEventFrameWindow(maxFrames: 1),
            "a window needs at least two frames");
        Check.Throws<ArgumentOutOfRangeException>(
            () => window.Append(-1, now, "{}"),
            "a negative frame index is refused");
    }
}
