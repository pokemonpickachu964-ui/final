using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OverlayAssistant.Core.Detection;
using OverlayAssistant.Core.Diagnostics;

namespace OverlayAssistant.Core.Tracking;

/// <summary>Runs ball detection for one captured frame.</summary>
public interface IBallDetectorClient
{
    /// <returns>
    /// Always a result: detection problems become
    /// <see cref="BallDetectionStatus.InvalidInput"/> or
    /// <see cref="BallDetectionStatus.ProcessingError"/> results instead of exceptions.
    /// </returns>
    Task<BallDetectionResult> DetectAsync(
        string framePath,
        DateTimeOffset capturedAt,
        CancellationToken cancellationToken);
}

/// <summary>
/// Calls the Python ball detector and translates its exit code plus JSON payload into one
/// <see cref="BallDetectionResult"/>.
/// </summary>
/// <remarks>
/// <para>
/// Exit codes come from the ball-detector CLI: 0 balls found, 2 no balls, 4 no table, 3 invalid
/// input or processing error. Anything else (crash, timeout, missing interpreter) is a processing
/// error and is never reported as "no balls".
/// </para>
/// <para>
/// A negative status is only believed when the detector's own payload says so: an exit code of 2
/// or 4 with an unreadable or contradictory payload becomes a processing error, because a broken
/// detector must not be presented as an empty table.
/// </para>
/// <para>
/// The process is started through <see cref="ITableDetectorRunner"/>, which is a generic
/// "run this script and capture stdout" seam shared with the table detector; no vision logic is
/// duplicated in C#.
/// </para>
/// </remarks>
public sealed class BallDetectorClient : IBallDetectorClient
{
    public const int ExitCodeBallsFound = 0;

    public const int ExitCodeNoBalls = 2;

    public const int ExitCodeFailure = 3;

    public const int ExitCodeNoTable = 4;

    private readonly ITableDetectorRunner _runner;
    private readonly BallDetectorOptions _options;
    private readonly ILogSink _log;
    private readonly string _workingDirectory;

    public BallDetectorClient(
        ITableDetectorRunner runner,
        BallDetectorOptions options,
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

    public async Task<BallDetectionResult> DetectAsync(
        string framePath,
        DateTimeOffset capturedAt,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(framePath))
        {
            return BallDetectionResult.CreateFailure(
                BallDetectionStatus.InvalidInput, "No captured frame was provided.");
        }

        if (!File.Exists(framePath))
        {
            return BallDetectionResult.CreateFailure(
                BallDetectionStatus.InvalidInput, $"The captured frame does not exist: {framePath}");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return BallDetectionResult.CreateFailure(
                BallDetectionStatus.ProcessingError, "Ball detection was cancelled before it started.");
        }

        var problems = _options.Validate();
        if (problems.Count > 0)
        {
            var detail = string.Join(" ", problems);
            _log.Error("Ball detection is not configured correctly.", detail);
            return BallDetectionResult.CreateFailure(BallDetectionStatus.InvalidInput, detail);
        }

        var jsonPath = Path.Combine(
            _workingDirectory,
            $"ball-detection-{Guid.NewGuid():N}.json");
        var debugPath = _options.WriteDebugImage
            ? Path.Combine(
                _workingDirectory,
                $"ball-detection-{Path.GetFileNameWithoutExtension(framePath)}.debug.png")
            : null;

        try
        {
            var arguments = _options.BuildArguments(framePath, jsonPath, debugPath, capturedAt);
            _log.Info(
                "Running ball detector.",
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
                return BallDetectionResult.CreateFailure(
                    BallDetectionStatus.ProcessingError,
                    $"The ball detector could not be started ({process.StartError}). " +
                    $"Check that '{_options.PythonExecutable}' runs and that the detector script exists.");
            }

            if (process.TimedOut)
            {
                return BallDetectionResult.CreateFailure(
                    BallDetectionStatus.ProcessingError,
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "The ball detector did not finish within {0:0}s and was stopped.",
                        _options.Timeout.TotalSeconds));
            }

            var payload = ReadPayload(jsonPath, process.StandardOutput);
            var parsed = BallDetectionParser.TryParse(payload, out var parsedResult, out var parseError);

            switch (process.ExitCode)
            {
                case ExitCodeBallsFound:
                {
                    if (!parsed || parsedResult is null)
                    {
                        return BallDetectionResult.CreateFailure(
                            BallDetectionStatus.ProcessingError,
                            $"The ball detector reported success but its payload was rejected: {parseError}",
                            payload);
                    }

                    if (parsedResult.Status != BallDetectionStatus.BallsFound)
                    {
                        return BallDetectionResult.CreateFailure(
                            BallDetectionStatus.ProcessingError,
                            $"The ball detector exited with success but reported '{parsedResult.Status}'.",
                            payload);
                    }

                    _log.Info("Ball detector result.", parsedResult.Describe());
                    return parsedResult;
                }

                case ExitCodeNoBalls:
                {
                    if (parsed && parsedResult is { Status: BallDetectionStatus.NoBalls })
                    {
                        _log.Info("Ball detector found no balls.", parsedResult.Describe());
                        return parsedResult;
                    }

                    return BallDetectionResult.CreateFailure(
                        BallDetectionStatus.ProcessingError,
                        parseError.Length > 0
                            ? $"The detector reported no balls but its payload was rejected: {parseError}"
                            : "The detector exited with 'no balls' but its payload did not agree.",
                        payload);
                }

                case ExitCodeNoTable:
                {
                    if (parsed && parsedResult is { Status: BallDetectionStatus.NoTable })
                    {
                        _log.Info("Ball detector found no table region.", parsedResult.Describe());
                        return parsedResult;
                    }

                    return BallDetectionResult.CreateFailure(
                        BallDetectionStatus.ProcessingError,
                        parseError.Length > 0
                            ? $"The detector reported no table but its payload was rejected: {parseError}"
                            : "The detector exited with 'no table' but its payload did not agree.",
                        payload);
                }

                case ExitCodeFailure:
                {
                    if (parsed && parsedResult is not null && parsedResult.IsError)
                    {
                        _log.Warn("Ball detector reported a failure.", parsedResult.Describe());
                        return parsedResult;
                    }

                    var detail = parseError.Length > 0
                        ? parseError
                        : FirstLine(process.StandardError, "The ball detector rejected the input.");
                    return BallDetectionResult.CreateFailure(
                        BallDetectionStatus.ProcessingError, detail, payload);
                }

                default:
                {
                    var detail = FirstLine(process.StandardError, process.Describe());
                    return BallDetectionResult.CreateFailure(
                        BallDetectionStatus.ProcessingError,
                        $"The ball detector {process.Describe()} ({detail}).",
                        payload);
                }
            }
        }
        catch (OperationCanceledException)
        {
            return BallDetectionResult.CreateFailure(
                BallDetectionStatus.ProcessingError, "Ball detection was cancelled.");
        }
        catch (Exception ex)
        {
            _log.Error("Ball detection failed unexpectedly.", ex);
            return BallDetectionResult.CreateFailure(BallDetectionStatus.ProcessingError, ex.Message);
        }
        finally
        {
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
