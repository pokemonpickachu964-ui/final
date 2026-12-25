using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OverlayAssistant.Core.Detection;
using OverlayAssistant.Core.Diagnostics;

namespace OverlayAssistant.Core.Cue;

/// <summary>Runs the Python cue detector on one captured frame.</summary>
public interface ICueDetectorClient
{
    /// <returns>
    /// Always a result: a crash, a timeout or an unusable payload becomes
    /// <see cref="CueDetectionStatus.ProcessingError"/> (or <see cref="CueDetectionStatus.InvalidInput"/>)
    /// rather than a confident "no cue".
    /// </returns>
    Task<CueDetectionResult> DetectAsync(
        string framePath,
        DateTimeOffset capturedAt,
        CancellationToken cancellationToken);
}

/// <summary>
/// Runs <c>tools/cue_detection.py</c> over one captured frame and parses the JSON it writes.
/// </summary>
/// <remarks>
/// Exit codes come from the detector CLI and every one of them is cross-checked against the
/// payload: 0 cue_detected, 5 ambiguous, 2 no_cue, 4 no_table, 3 invalid input or failure. A
/// negative or ambiguous answer is only believed when the payload agrees with the exit code, so a
/// truncated or half-written payload cannot turn into a confident answer.
/// </remarks>
public sealed class CueDetectorClient : ICueDetectorClient
{
    public const int ExitCodeCueDetected = 0;

    public const int ExitCodeNoCue = 2;

    public const int ExitCodeInvalidInput = 3;

    public const int ExitCodeNoTable = 4;

    public const int ExitCodeAmbiguous = 5;

    private readonly ITableDetectorRunner _runner;
    private readonly CueDetectorOptions _options;
    private readonly ILogSink _log;
    private readonly string _workingDirectory;

    public CueDetectorClient(
        ITableDetectorRunner runner,
        CueDetectorOptions options,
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

    public async Task<CueDetectionResult> DetectAsync(
        string framePath,
        DateTimeOffset capturedAt,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(framePath))
        {
            return CueDetectionResult.Create(
                CueDetectionStatus.InvalidInput,
                CueBallStatus.NotFound,
                CueStickStatus.NotAttempted,
                CueStickAssociation.None,
                null,
                null,
                null,
                error: "No frame path was provided to the cue detector.");
        }

        if (!File.Exists(framePath))
        {
            return CueDetectionResult.Create(
                CueDetectionStatus.InvalidInput,
                CueBallStatus.NotFound,
                CueStickStatus.NotAttempted,
                CueStickAssociation.None,
                null,
                null,
                null,
                error: $"The captured frame does not exist: {framePath}");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return CueDetectionResult.CreateFailure("Cue detection was cancelled before it started.");
        }

        var problems = _options.Validate();
        if (problems.Count > 0)
        {
            var detail = string.Join(" ", problems);
            _log.Error("Cue detection is not configured correctly.", detail);
            return CueDetectionResult.Create(
                CueDetectionStatus.InvalidInput,
                CueBallStatus.NotFound,
                CueStickStatus.NotAttempted,
                CueStickAssociation.None,
                null,
                null,
                null,
                error: detail);
        }

        var sessionId = Guid.NewGuid().ToString("N");
        var jsonPath = Path.Combine(_workingDirectory, $"cue-detection-{sessionId}.json");
        var debugPath = _options.WriteDebugImage
            ? Path.Combine(_workingDirectory, $"cue-detection-{sessionId}.debug.png")
            : null;

        try
        {
            var arguments = _options.BuildArguments(framePath, jsonPath, debugPath, capturedAt);
            _log.Info(
                "Running cue detector.",
                $"{_options.PythonExecutable} {string.Join(" ", arguments)}");

            var process = await _runner
                .RunAsync(_options.PythonExecutable, arguments, _options.Timeout, cancellationToken)
                .ConfigureAwait(false);

            if (!process.Started)
            {
                return CueDetectionResult.CreateFailure(
                    $"The cue detector could not be started ({process.StartError}). " +
                    $"Check that '{_options.PythonExecutable}' runs and that the script exists.");
            }

            if (process.TimedOut)
            {
                return CueDetectionResult.CreateFailure(string.Format(
                    System.Globalization.CultureInfo.InvariantCulture,
                    "The cue detector did not finish within {0:0}s and was stopped.",
                    _options.Timeout.TotalSeconds));
            }

            var payload = ReadPayload(jsonPath, process.StandardOutput);
            var parsed = CueDetectionParser.TryParse(payload, out var parsedResult, out var parseError);

            switch (process.ExitCode)
            {
                case ExitCodeCueDetected:
                {
                    if (!parsed || parsedResult is null)
                    {
                        return CueDetectionResult.CreateFailure(
                            $"The cue detector reported success but its payload was rejected: {parseError}",
                            payload);
                    }

                    if (parsedResult.Status != CueDetectionStatus.CueDetected)
                    {
                        return CueDetectionResult.CreateFailure(
                            $"The cue detector exited with success but reported '{parsedResult.PayloadStatusString()}'.",
                            payload);
                    }

                    _log.Info("Cue detection result.", parsedResult.Describe());
                    return parsedResult;
                }

                case ExitCodeAmbiguous:
                {
                    if (parsed && parsedResult is { Status: CueDetectionStatus.Ambiguous })
                    {
                        _log.Info("Cue detection is ambiguous.", parsedResult.Describe());
                        return parsedResult;
                    }

                    return CueDetectionResult.CreateFailure(
                        parseError.Length > 0
                            ? $"The cue detector reported an ambiguous frame but its payload was rejected: {parseError}"
                            : "The cue detector exited 'ambiguous' but its payload did not agree.",
                        payload);
                }

                case ExitCodeNoCue:
                {
                    if (parsed && parsedResult is { Status: CueDetectionStatus.NoCue })
                    {
                        _log.Info("No cue ball in this frame.", parsedResult.Describe());
                        return parsedResult;
                    }

                    return CueDetectionResult.CreateFailure(
                        parseError.Length > 0
                            ? $"The cue detector reported no cue but its payload was rejected: {parseError}"
                            : "The cue detector exited 'no cue' but its payload did not agree.",
                        payload);
                }

                case ExitCodeNoTable:
                {
                    if (parsed && parsedResult is { Status: CueDetectionStatus.NoTable })
                    {
                        _log.Warn("No table in this frame.", parsedResult.Describe());
                        return parsedResult;
                    }

                    return CueDetectionResult.CreateFailure(
                        parseError.Length > 0
                            ? $"The cue detector reported no table but its payload was rejected: {parseError}"
                            : "The cue detector exited 'no table' but its payload did not agree.",
                        payload);
                }

                case ExitCodeInvalidInput:
                {
                    if (parsed && parsedResult is not null && parsedResult.IsFailure)
                    {
                        _log.Warn("The cue detector rejected the frame.", parsedResult.Describe());
                        return parsedResult;
                    }

                    var detail = parseError.Length > 0
                        ? parseError
                        : FirstLine(process.StandardError, "The cue detector rejected the input.");
                    return CueDetectionResult.CreateFailure(detail, payload);
                }

                default:
                {
                    var detail = FirstLine(process.StandardError, process.Describe());
                    return CueDetectionResult.CreateFailure(
                        $"The cue detector {process.Describe()} ({detail}).",
                        payload);
                }
            }
        }
        catch (OperationCanceledException)
        {
            return CueDetectionResult.CreateFailure("Cue detection was cancelled.");
        }
        catch (Exception ex)
        {
            _log.Error("Cue detection failed unexpectedly.", ex);
            return CueDetectionResult.CreateFailure(ex.Message);
        }
        finally
        {
            TryDelete(jsonPath);
            if (debugPath is not null)
            {
                TryDelete(debugPath);
            }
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
