using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace OverlayAssistant.Core.Tracking;

/// <summary>
/// How the shell calls the Python tracker (<c>tools/ball_tracking.py</c>). The tracker remains the
/// single implementation of association and track lifecycles.
/// </summary>
public sealed class BallTrackerOptions
{
    public const int MinAllowedHits = 1;

    public const int MaxAllowedHits = 50;

    public static readonly TimeSpan MinTimeout = TimeSpan.FromSeconds(2);

    public static readonly TimeSpan MaxTimeout = TimeSpan.FromMinutes(5);

    /// <summary>Interpreter used to run the tracker ("python" or an absolute path).</summary>
    public string PythonExecutable { get; init; } = "python";

    /// <summary>Absolute path to <c>tools/ball_tracking.py</c>.</summary>
    public string ScriptPath { get; init; } = string.Empty;

    /// <summary>Optional JSON config override passed as <c>--config</c>.</summary>
    public string? ConfigPath { get; init; }

    /// <summary>Optional override of how many hits confirm a track; null keeps the default (3).</summary>
    public int? MinHitsActive { get; init; }

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Problems that would prevent a run; empty when the options are usable.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();

        if (string.IsNullOrWhiteSpace(PythonExecutable))
        {
            problems.Add("No Python interpreter is configured for the ball tracker.");
        }

        if (string.IsNullOrWhiteSpace(ScriptPath))
        {
            problems.Add("The ball tracker script path is not configured.");
        }
        else if (!File.Exists(ScriptPath))
        {
            problems.Add($"The ball tracker script was not found: {ScriptPath}");
        }

        if (MinHitsActive is { } hits && (hits < MinAllowedHits || hits > MaxAllowedHits))
        {
            problems.Add(string.Format(
                CultureInfo.InvariantCulture,
                "The confirmation threshold {0} is outside [{1}, {2}].",
                hits,
                MinAllowedHits,
                MaxAllowedHits));
        }

        if (ConfigPath is { Length: > 0 } && !File.Exists(ConfigPath))
        {
            problems.Add($"The ball tracker config file was not found: {ConfigPath}");
        }

        if (Timeout < MinTimeout || Timeout > MaxTimeout)
        {
            problems.Add(string.Format(
                CultureInfo.InvariantCulture,
                "The ball tracker timeout must be between {0:0}s and {1:0}s.",
                MinTimeout.TotalSeconds,
                MaxTimeout.TotalSeconds));
        }

        return problems;
    }

    /// <summary>
    /// Builds the tracker arguments. Exposed so the command line can be asserted in tests without
    /// starting a process.
    /// </summary>
    public IReadOnlyList<string> BuildArguments(
        IReadOnlyList<string> payloadPaths,
        string jsonPath)
    {
        if (payloadPaths is null)
        {
            throw new ArgumentNullException(nameof(payloadPaths));
        }

        if (payloadPaths.Count == 0)
        {
            throw new ArgumentException(
                "The tracker needs at least one detection payload.", nameof(payloadPaths));
        }

        foreach (var path in payloadPaths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException(
                    "A detection payload path is empty.", nameof(payloadPaths));
            }
        }

        if (string.IsNullOrWhiteSpace(jsonPath))
        {
            throw new ArgumentException("A result path is required.", nameof(jsonPath));
        }

        var arguments = new List<string> { ScriptPath, "--detections" };
        arguments.AddRange(payloadPaths);
        arguments.Add("--json");
        arguments.Add(jsonPath);
        arguments.Add("--quiet");

        if (MinHitsActive is { } hits)
        {
            arguments.Add("--min-hits");
            arguments.Add(hits.ToString(CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(ConfigPath))
        {
            arguments.Add("--config");
            arguments.Add(ConfigPath!);
        }

        return arguments;
    }
}
