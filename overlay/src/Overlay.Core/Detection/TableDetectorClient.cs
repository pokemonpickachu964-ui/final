using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OverlayAssistant.Core.Diagnostics;

namespace OverlayAssistant.Core.Detection;

/// <summary>Runs a detection for one captured frame.</summary>
public interface ITableDetectorClient
{
    /// <returns>
    /// Always a result: detection problems become <see cref="TableDetectionStatus.ProcessingError"/>
    /// or <see cref="TableDetectionStatus.InvalidInput"/> results instead of exceptions.
    /// </returns>
    Task<TableDetectionResult> DetectAsync(
        string framePath,
        DateTimeOffset capturedAt,
        CancellationToken cancellationToken);
}

/// <summary>
/// Calls the Python detector and translates its exit code plus JSON payload into one
/// <see cref="TableDetectionResult"/>.
/// </summary>
/// <remarks>
/// Exit codes come from the detector CLI: 0 found, 2 not found, 3 invalid input or
/// processing error. Anything else (crash, timeout, missing interpreter) is a processing
/// error - it is never reported as "no table found".
/// </remarks>
public sealed class TableDetectorClient : ITableDetectorClient
{
    public const int ExitCodeFound = 0;

    public const int ExitCodeNotFound = 2;

    public const int ExitCodeFailure = 3;

    private readonly ITableDetectorRunner _runner;
    private readonly TableDetectorOptions _options;
    private readonly ILogSink _log;
    private readonly string _workingDirectory;

    public TableDetectorClient(
        ITableDetectorRunner runner,
        TableDetectorOptions options,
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

    public async Task<TableDetectionResult> DetectAsync(
        string framePath,
        DateTimeOffset capturedAt,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(framePath))
        {
            return TableDetectionResult.CreateFailure(
                TableDetectionStatus.InvalidInput, "No captured frame was provided.");
        }

        if (!File.Exists(framePath))
        {
            return TableDetectionResult.CreateFailure(
                TableDetectionStatus.InvalidInput, $"The captured frame does not exist: {framePath}");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return TableDetectionResult.CreateFailure(
                TableDetectionStatus.ProcessingError, "Detection was cancelled before it started.");
        }

        var problems = _options.Validate();
        if (problems.Count > 0)
        {
            var detail = string.Join(" ", problems);
            _log.Error("Table detection is not configured correctly.", detail);
            return TableDetectionResult.CreateFailure(TableDetectionStatus.InvalidInput, detail);
        }

        var jsonPath = Path.Combine(
            _workingDirectory,
            $"table-detection-{Guid.NewGuid():N}.json");
        var debugPath = _options.WriteDebugImage
            ? Path.Combine(
                _workingDirectory,
                $"table-detection-{Path.GetFileNameWithoutExtension(framePath)}.debug.png")
            : null;

        try
        {
            var arguments = _options.BuildArguments(framePath, jsonPath, debugPath, capturedAt);
            _log.Info(
                "Running table detector.",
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
                return TableDetectionResult.CreateFailure(
                    TableDetectionStatus.ProcessingError,
                    $"The detector could not be started ({process.StartError}). " +
                    $"Check that '{_options.PythonExecutable}' runs and that the detector script exists.");
            }

            if (process.TimedOut)
            {
                return TableDetectionResult.CreateFailure(
                    TableDetectionStatus.ProcessingError,
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "The detector did not finish within {0:0}s and was stopped.",
                        _options.Timeout.TotalSeconds));
            }

            var payload = ReadPayload(jsonPath, process.StandardOutput);
            var parsed = TableDetectionParser.TryParse(payload, out var parsedResult, out var parseError);

            switch (process.ExitCode)
            {
                case ExitCodeFound:
                {
                    if (!parsed || parsedResult is null)
                    {
                        return TableDetectionResult.CreateFailure(
                            TableDetectionStatus.ProcessingError,
                            $"The detector reported success but its payload was rejected: {parseError}");
                    }

                    if (parsedResult.Status != TableDetectionStatus.Found)
                    {
                        return TableDetectionResult.CreateFailure(
                            TableDetectionStatus.ProcessingError,
                            $"The detector exited with success but reported '{parsedResult.Status}'.");
                    }

                    _log.Info("Table detector result.", parsedResult.Describe());
                    return parsedResult;
                }

                case ExitCodeNotFound:
                {
                    if (parsed && parsedResult is { Status: TableDetectionStatus.NotFound })
                    {
                        _log.Info("Table detector found no table.", parsedResult.Describe());
                        return parsedResult;
                    }

                    return TableDetectionResult.CreateNotFound(
                        0.0,
                        capturedAt,
                        DateTimeOffset.UtcNow,
                        parseError.Length > 0 ? parseError : "No table was detected in the frame.");
                }

                case ExitCodeFailure:
                {
                    if (parsed && parsedResult is not null && parsedResult.IsError)
                    {
                        _log.Warn("Table detector reported a failure.", parsedResult.Describe());
                        return parsedResult;
                    }

                    var detail = parseError.Length > 0
                        ? parseError
                        : FirstLine(process.StandardError, "The detector rejected the input.");
                    return TableDetectionResult.CreateFailure(
                        TableDetectionStatus.ProcessingError, detail);
                }

                default:
                {
                    var detail = FirstLine(
                        process.StandardError,
                        process.Describe());
                    return TableDetectionResult.CreateFailure(
                        TableDetectionStatus.ProcessingError,
                        $"The detector {process.Describe()} ({detail}).");
                }
            }
        }
        catch (OperationCanceledException)
        {
            return TableDetectionResult.CreateFailure(
                TableDetectionStatus.ProcessingError, "Detection was cancelled.");
        }
        catch (Exception ex)
        {
            _log.Error("Table detection failed unexpectedly.", ex);
            return TableDetectionResult.CreateFailure(
                TableDetectionStatus.ProcessingError, ex.Message);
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
            // Fall through to stdout: the payload may still be there.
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
