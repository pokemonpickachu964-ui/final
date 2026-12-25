using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OverlayAssistant.Core.Detection;
using OverlayAssistant.Core.Diagnostics;

namespace OverlayAssistant.Core.Tracking;

/// <summary>Runs the tracker over a sequence of detection payloads.</summary>
public interface IBallTrackerClient
{
    /// <returns>
    /// Always a result: a crash, a timeout or an unusable payload becomes a failure
    /// (<see cref="BallTrackingStatus.ProcessingError"/> / <see cref="BallTrackingStatus.InvalidInput"/>)
    /// rather than an empty track set.
    /// </returns>
    Task<BallTrackingResult> TrackAsync(
        IReadOnlyList<string> payloads,
        CancellationToken cancellationToken);
}

/// <summary>
/// Writes the accumulated detection payloads to temporary files, runs
/// <c>tools/ball_tracking.py</c> over them and parses the resulting tracking state.
/// </summary>
/// <remarks>
/// The tracker CLI is stateless per invocation, so the whole prefix is replayed every update: that
/// is what keeps track ids stable between polls (see <see cref="TrackingSession"/>). Exit codes
/// come from the tracker CLI: 0 tracked, 2 no tracks, 3 failure. A negative answer is only
/// believed when the payload agrees with the exit code.
/// </remarks>
public sealed class BallTrackerClient : IBallTrackerClient
{
    public const int ExitCodeTracked = 0;

    public const int ExitCodeNoTracks = 2;

    public const int ExitCodeFailure = 3;

    private readonly ITableDetectorRunner _runner;
    private readonly BallTrackerOptions _options;
    private readonly ILogSink _log;
    private readonly string _workingDirectory;

    public BallTrackerClient(
        ITableDetectorRunner runner,
        BallTrackerOptions options,
        ILogSink log,
        string? workingDirectory = null)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _workingDirectory = string.IsNullOrWhiteSpace(workingDirectory)
            ? Path.GetTempPath()
            : workingDirectory!;
    }

    public async Task<BallTrackingResult> TrackAsync(
        IReadOnlyList<string> payloads,
        CancellationToken cancellationToken)
    {
        if (payloads is null || payloads.Count == 0)
        {
            return BallTrackingResult.Create(
                BallTrackingStatus.InvalidInput,
                Array.Empty<TrackedBall>(),
                -1,
                null,
                error: "No detection payloads were provided to the tracker.");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return BallTrackingResult.CreateFailure("Tracking was cancelled before it started.");
        }

        var problems = _options.Validate();
        if (problems.Count > 0)
        {
            var detail = string.Join(" ", problems);
            _log.Error("Ball tracking is not configured correctly.", detail);
            return BallTrackingResult.Create(
                BallTrackingStatus.InvalidInput,
                Array.Empty<TrackedBall>(),
                -1,
                null,
                error: detail);
        }

        var sessionId = Guid.NewGuid().ToString("N");
        var jsonPath = Path.Combine(_workingDirectory, $"ball-tracking-{sessionId}.json");
        var written = new List<string>(payloads.Count);

        try
        {
            for (var index = 0; index < payloads.Count; index++)
            {
                var path = Path.Combine(
                    _workingDirectory,
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "ball-payload-{0}-{1:0000}.json",
                        sessionId,
                        index));
                File.WriteAllText(path, payloads[index] ?? string.Empty);
                written.Add(path);
            }

            var arguments = _options.BuildArguments(written, jsonPath);
            _log.Info(
                "Running ball tracker.",
                string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} {1}",
                    _options.PythonExecutable,
                    string.Join(" ", arguments)));

            var process = await _runner
                .RunAsync(_options.PythonExecutable, arguments, _options.Timeout, cancellationToken)
                .ConfigureAwait(false);

            if (!process.Started)
            {
                return BallTrackingResult.CreateFailure(
                    $"The ball tracker could not be started ({process.StartError}). " +
                    $"Check that '{_options.PythonExecutable}' runs and that the tracker script exists.");
            }

            if (process.TimedOut)
            {
                return BallTrackingResult.CreateFailure(string.Format(
                    CultureInfo.InvariantCulture,
                    "The ball tracker did not finish within {0:0}s and was stopped.",
                    _options.Timeout.TotalSeconds));
            }

            var payload = ReadPayload(jsonPath, process.StandardOutput);
            var parsed = BallTrackingParser.TryParse(payload, out var parsedResult, out var parseError);

            switch (process.ExitCode)
            {
                case ExitCodeTracked:
                {
                    if (!parsed || parsedResult is null)
                    {
                        return BallTrackingResult.CreateFailure(
                            $"The tracker reported success but its payload was rejected: {parseError}",
                            payload);
                    }

                    if (parsedResult.Status != BallTrackingStatus.Tracked)
                    {
                        return BallTrackingResult.CreateFailure(
                            $"The tracker exited with success but reported '{parsedResult.Status}'.",
                            payload);
                    }

                    _log.Info("Ball tracker result.", parsedResult.Describe());
                    return parsedResult;
                }

                case ExitCodeNoTracks:
                {
                    if (parsed && parsedResult is { Status: BallTrackingStatus.NoTracks })
                    {
                        _log.Info("Ball tracker has no tracks.", parsedResult.Describe());
                        return parsedResult;
                    }

                    return BallTrackingResult.CreateFailure(
                        parseError.Length > 0
                            ? $"The tracker reported no tracks but its payload was rejected: {parseError}"
                            : "The tracker exited with 'no tracks' but its payload did not agree.",
                        payload);
                }

                case ExitCodeFailure:
                {
                    if (parsed && parsedResult is not null && parsedResult.IsFailure)
                    {
                        _log.Warn("Ball tracker reported a failure.", parsedResult.Describe());
                        return parsedResult;
                    }

                    var detail = parseError.Length > 0
                        ? parseError
                        : FirstLine(process.StandardError, "The tracker rejected the input.");
                    return BallTrackingResult.CreateFailure(detail, payload);
                }

                default:
                {
                    var detail = FirstLine(process.StandardError, process.Describe());
                    return BallTrackingResult.CreateFailure(
                        $"The ball tracker {process.Describe()} ({detail}).",
                        payload);
                }
            }
        }
        catch (OperationCanceledException)
        {
            return BallTrackingResult.CreateFailure("Tracking was cancelled.");
        }
        catch (Exception ex)
        {
            _log.Error("Ball tracking failed unexpectedly.", ex);
            return BallTrackingResult.CreateFailure(ex.Message);
        }
        finally
        {
            foreach (var path in written)
            {
                TryDelete(path);
            }

            TryDelete(jsonPath);
        }
    }

    private static string? ReadPayload(string jsonPath, string standardOutput)
    {
        try
        {
            if (File.Exists(jsonPath))
            {
                var text = File.ReadAllText(jsonPath);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text;
                }
            }
        }
        catch (IOException)
        {
            // Fall back to stdout below.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }

        return string.IsNullOrWhiteSpace(standardOutput) ? null : standardOutput;
    }

    private static string FirstLine(string text, string fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return fallback;
        }

        var trimmed = text.Trim();
        var newline = trimmed.IndexOfAny(new[] { '\r', '\n' });
        return newline < 0 ? trimmed : trimmed[..newline];
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // A leftover temp file is harmless.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }
    }
}
