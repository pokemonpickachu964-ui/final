using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace OverlayAssistant.Core.Detection;

/// <summary>What a detector process produced. Failures to *start* are reported, never thrown.</summary>
public sealed class TableDetectorProcessResult
{
    private TableDetectorProcessResult(
        int exitCode,
        bool timedOut,
        string standardOutput,
        string standardError,
        string? startError)
    {
        ExitCode = exitCode;
        TimedOut = timedOut;
        StandardOutput = standardOutput ?? string.Empty;
        StandardError = standardError ?? string.Empty;
        StartError = startError;
    }

    public int ExitCode { get; }

    public bool TimedOut { get; }

    public string StandardOutput { get; }

    public string StandardError { get; }

    /// <summary>Set when the process could not be started at all (missing interpreter, etc.).</summary>
    public string? StartError { get; }

    public bool Started => StartError is null;

    public static TableDetectorProcessResult Completed(
        int exitCode,
        string standardOutput,
        string standardError) =>
        new(exitCode, false, standardOutput, standardError, null);

    public static TableDetectorProcessResult CreateTimedOut(string standardOutput, string standardError) =>
        new(-1, true, standardOutput, standardError, null);

    public static TableDetectorProcessResult NotStarted(string error) =>
        new(-1, false, string.Empty, string.Empty, error);

    public string Describe() => StartError is not null
        ? $"could not start: {StartError}"
        : TimedOut
            ? "timed out"
            : $"exit code {ExitCode}";
}

/// <summary>
/// Starts the detector script. Abstracted so <see cref="TableDetectorClient"/> can be tested
/// without Python or a desktop session.
/// </summary>
public interface ITableDetectorRunner
{
    Task<TableDetectorProcessResult> RunAsync(
        string executable,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken);
}
