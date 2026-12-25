using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace OverlayAssistant.Core.Tracking;

/// <summary>
/// How the shell calls the Python ball detector (<c>tools/ball_detection.py</c>). The detector
/// remains the single implementation; the shell only builds the command line and reads the JSON.
/// </summary>
public sealed class BallDetectorOptions
{
    public const double MinAllowedConfidence = 0.0;

    public const double MaxAllowedConfidence = 1.0;

    public const int MinAllowedBalls = 1;

    public const int MaxAllowedBalls = 64;

    public static readonly TimeSpan MinTimeout = TimeSpan.FromSeconds(2);

    public static readonly TimeSpan MaxTimeout = TimeSpan.FromMinutes(5);

    /// <summary>Interpreter used to run the detector ("python" or an absolute path).</summary>
    public string PythonExecutable { get; init; } = "python";

    /// <summary>Absolute path to <c>tools/ball_detection.py</c>.</summary>
    public string ScriptPath { get; init; } = string.Empty;

    /// <summary>Optional per-ball confidence floor; null keeps the detector's own default.</summary>
    public double? MinConfidence { get; init; }

    /// <summary>Optional cap on reported balls; null keeps the detector's own default (16).</summary>
    public int? MaxBalls { get; init; }

    /// <summary>Optional JSON config override passed as <c>--config</c>.</summary>
    public string? ConfigPath { get; init; }

    /// <summary>Keep a debug image next to the captured frame.</summary>
    public bool WriteDebugImage { get; init; }

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Problems that would prevent a run; empty when the options are usable.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();

        if (string.IsNullOrWhiteSpace(PythonExecutable))
        {
            problems.Add("No Python interpreter is configured for the ball detector.");
        }

        if (string.IsNullOrWhiteSpace(ScriptPath))
        {
            problems.Add("The ball detector script path is not configured.");
        }
        else if (!File.Exists(ScriptPath))
        {
            problems.Add($"The ball detector script was not found: {ScriptPath}");
        }

        if (MinConfidence is { } confidence &&
            (double.IsNaN(confidence) || confidence < MinAllowedConfidence ||
             confidence > MaxAllowedConfidence))
        {
            problems.Add(string.Format(
                CultureInfo.InvariantCulture,
                "The minimum confidence {0} is outside [0, 1].",
                confidence));
        }

        if (MaxBalls is { } maxBalls && (maxBalls < MinAllowedBalls || maxBalls > MaxAllowedBalls))
        {
            problems.Add(string.Format(
                CultureInfo.InvariantCulture,
                "The ball cap {0} is outside [{1}, {2}].",
                maxBalls,
                MinAllowedBalls,
                MaxAllowedBalls));
        }

        if (ConfigPath is { Length: > 0 } && !File.Exists(ConfigPath))
        {
            problems.Add($"The ball detector config file was not found: {ConfigPath}");
        }

        if (Timeout < MinTimeout || Timeout > MaxTimeout)
        {
            problems.Add(string.Format(
                CultureInfo.InvariantCulture,
                "The ball detector timeout must be between {0:0}s and {1:0}s.",
                MinTimeout.TotalSeconds,
                MaxTimeout.TotalSeconds));
        }

        return problems;
    }

    /// <summary>
    /// Builds the detector arguments. Exposed so the command line can be asserted in tests
    /// without starting a process.
    /// </summary>
    public IReadOnlyList<string> BuildArguments(
        string framePath,
        string jsonPath,
        string? debugPngPath,
        DateTimeOffset capturedAt)
    {
        if (string.IsNullOrWhiteSpace(framePath))
        {
            throw new ArgumentException("A frame path is required.", nameof(framePath));
        }

        if (string.IsNullOrWhiteSpace(jsonPath))
        {
            throw new ArgumentException("A result path is required.", nameof(jsonPath));
        }

        var arguments = new List<string>
        {
            ScriptPath,
            "--input",
            framePath,
            "--json",
            jsonPath,
            "--quiet",
            "--captured-at",
            capturedAt.ToString("o", CultureInfo.InvariantCulture),
        };

        if (!string.IsNullOrWhiteSpace(debugPngPath))
        {
            arguments.Add("--debug-png");
            arguments.Add(debugPngPath!);
        }

        if (MinConfidence is { } confidence)
        {
            arguments.Add("--min-confidence");
            arguments.Add(confidence.ToString("0.###", CultureInfo.InvariantCulture));
        }

        if (MaxBalls is { } maxBalls)
        {
            arguments.Add("--max-balls");
            arguments.Add(maxBalls.ToString(CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(ConfigPath))
        {
            arguments.Add("--config");
            arguments.Add(ConfigPath!);
        }

        return arguments;
    }
}
