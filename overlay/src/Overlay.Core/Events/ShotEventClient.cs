using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OverlayAssistant.Core.Detection;
using OverlayAssistant.Core.Diagnostics;

namespace OverlayAssistant.Core.Events;

/// <summary>Runs the Python shot-event detector over a window of buffered frames.</summary>
public interface IShotEventClient
{
    /// <returns>
    /// Always a result: a crash, a timeout or an unusable payload becomes
    /// <see cref="ShotEventStatus.ProcessingError"/> (or <see cref="ShotEventStatus.InvalidInput"/>)
    /// rather than a confident "no event".
    /// </returns>
    Task<ShotEventResult> AnalyzeAsync(
        string framesPath,
        DateTimeOffset requestedAt,
        CancellationToken cancellationToken);
}

/// <summary>
/// Runs <c>tools/shot_events.py</c> over a JSON file of buffered frames and parses the answer.
/// </summary>
/// <remarks>
/// Exit codes come from the detector CLI and every one of them is cross-checked against the payload:
/// 0 shot_likely, 5 motion_possible, 2 no_event, 4 insufficient_data, 3 invalid input or failure.
/// A negative answer is only believed when the payload agrees with the exit code, so a truncated or
/// half-written file cannot turn into "no event".
/// </remarks>
public sealed class ShotEventClient : IShotEventClient
{
    public const int ExitCodeShotLikely = 0;

    public const int ExitCodeNoEvent = 2;

    public const int ExitCodeInvalidInput = 3;

    public const int ExitCodeInsufficientData = 4;

    public const int ExitCodeMotionPossible = 5;

    private readonly ITableDetectorRunner _runner;
    private readonly ShotEventOptions _options;
    private readonly ILogSink _log;
    private readonly string _workingDirectory;

    public ShotEventClient(
        ITableDetectorRunner runner,
        ShotEventOptions options,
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

    public async Task<ShotEventResult> AnalyzeAsync(
        string framesPath,
        DateTimeOffset requestedAt,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(framesPath))
        {
            return ShotEventResult.Create(
                ShotEventStatus.InvalidInput,
                Array.Empty<ShotEvent>(),
                error: "No frame window was provided to the shot-event detector.");
        }

        if (!File.Exists(framesPath))
        {
            return ShotEventResult.Create(
                ShotEventStatus.InvalidInput,
                Array.Empty<ShotEvent>(),
                error: $"The buffered frames file does not exist: {framesPath}");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return ShotEventResult.CreateFailure("Shot-event detection was cancelled before it started.");
        }

        var problems = _options.Validate();
        if (problems.Count > 0)
        {
            var detail = string.Join(" ", problems);
            _log.Error("Shot-event detection is not configured correctly.", detail);
            return ShotEventResult.Create(
                ShotEventStatus.InvalidInput,
                Array.Empty<ShotEvent>(),
                error: detail);
        }

        var sessionId = Guid.NewGuid().ToString("N");
        var jsonPath = Path.Combine(_workingDirectory, $"shot-events-{sessionId}.json");

        try
        {
            var arguments = _options.BuildArguments(framesPath, jsonPath);
            _log.Info(
                "Running the shot-event detector.",
                string.Format(
                    CultureInfo.InvariantCulture,
                    "{0} {1} (requested at {2:o})",
                    _options.PythonExecutable,
                    string.Join(" ", arguments),
                    requestedAt));

            var process = await _runner
                .RunAsync(_options.PythonExecutable, arguments, _options.Timeout, cancellationToken)
                .ConfigureAwait(false);

            if (!process.Started)
            {
                return ShotEventResult.CreateFailure(
                    $"The shot-event detector could not be started ({process.StartError}). " +
                    $"Check that '{_options.PythonExecutable}' runs and that the script exists.");
            }

            if (process.TimedOut)
            {
                return ShotEventResult.CreateFailure(string.Format(
                    CultureInfo.InvariantCulture,
                    "The shot-event detector did not finish within {0:0}s and was stopped.",
                    _options.Timeout.TotalSeconds));
            }

            var payload = ReadPayload(jsonPath, process.StandardOutput);
            var parsed = ShotEventParser.TryParse(payload, out var parsedResult, out var parseError);

            if (!parsed || parsedResult is null)
            {
                return ShotEventResult.CreateFailure(
                    process.ExitCode == ExitCodeInvalidInput && parseError.Length > 0
                        ? $"The shot-event detector rejected the input: {parseError}"
                        : $"The shot-event payload was rejected: {parseError}",
                    payload);
            }

            if (!ShotEventParser.ExitCodeMatches(process.ExitCode, parsedResult.Status))
            {
                return ShotEventResult.CreateFailure(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "The shot-event detector exited with code {0} but reported '{1}'.",
                        process.ExitCode,
                        parsedResult.PayloadStatusString()),
                    payload);
            }

            if (parsedResult.IsFailure)
            {
                _log.Warn(
                    "Shot-event detection failed.",
                    parsedResult.Error ?? process.StandardError);
                return parsedResult;
            }

            _log.Info("Shot-event result.", parsedResult.Describe());
            return parsedResult;
        }
        finally
        {
            TryDelete(jsonPath);
        }
    }

    private static string ReadPayload(string jsonPath, string standardOutput)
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
            // Fall through to stdout: the tool writes the payload to the file, but a caller may
            // have run it without --json.
        }

        return standardOutput ?? string.Empty;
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
            // A leftover temp file is harmless; deleting it must never fail a detection.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
