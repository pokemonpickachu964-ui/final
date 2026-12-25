using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace OverlayAssistant.Core.Events;

/// <summary>
/// How the shell calls the Python shot-event detector (<c>tools/shot_events.py</c>).
/// </summary>
/// <remarks>
/// As with every detector in this project, the thresholds live in Python and only the CLI flags
/// exist here: duplicating <c>min_shot_confidence</c> or the smoothing constants in C# would give
/// two definitions of a shot. The one exception is <see cref="MinShotConfidence"/>, which the CLI
/// genuinely exposes as <c>--min-confidence</c>.
/// </remarks>
public sealed class ShotEventOptions
{
    public const double MinAllowedConfidence = 0.0;

    public const double MaxAllowedConfidence = 1.0;

    public static readonly TimeSpan MinTimeout = TimeSpan.FromSeconds(2);

    public static readonly TimeSpan MaxTimeout = TimeSpan.FromMinutes(5);

    /// <summary>Interpreter used to run the detector ("python" or an absolute path).</summary>
    public string PythonExecutable { get; init; } = "python";

    /// <summary>Absolute path to <c>tools/shot_events.py</c>.</summary>
    public string ScriptPath { get; init; } = string.Empty;

    /// <summary>Optional JSON config override passed as <c>--config</c>.</summary>
    public string? ConfigPath { get; init; }

    /// <summary>Optional shot confidence floor; null keeps the detector's own default (0.55).</summary>
    public double? MinShotConfidence { get; init; }

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>Problems that would prevent a run; empty when the options are usable.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();

        if (string.IsNullOrWhiteSpace(PythonExecutable))
        {
            problems.Add("No Python interpreter is configured for the shot-event detector.");
        }

        if (string.IsNullOrWhiteSpace(ScriptPath))
        {
            problems.Add("The shot-event detector script path is not configured.");
        }
        else if (!File.Exists(ScriptPath))
        {
            problems.Add($"The shot-event detector script was not found: {ScriptPath}");
        }

        if (MinShotConfidence is { } confidence &&
            (double.IsNaN(confidence) || confidence < MinAllowedConfidence ||
             confidence > MaxAllowedConfidence))
        {
            problems.Add(string.Format(
                CultureInfo.InvariantCulture,
                "The minimum shot confidence {0:0.###} is outside [0, 1].",
                confidence));
        }

        if (ConfigPath is { Length: > 0 } && !File.Exists(ConfigPath))
        {
            problems.Add($"The shot-event config file was not found: {ConfigPath}");
        }

        if (Timeout < MinTimeout || Timeout > MaxTimeout)
        {
            problems.Add(string.Format(
                CultureInfo.InvariantCulture,
                "The shot-event timeout must be between {0:0}s and {1:0}s.",
                MinTimeout.TotalSeconds,
                MaxTimeout.TotalSeconds));
        }

        return problems;
    }

    /// <summary>
    /// Builds the detector arguments. Exposed so the command line can be asserted in tests without
    /// starting a process.
    /// </summary>
    public IReadOnlyList<string> BuildArguments(string framesPath, string jsonPath)
    {
        if (string.IsNullOrWhiteSpace(framesPath))
        {
            throw new ArgumentException("A frames path is required.", nameof(framesPath));
        }

        if (string.IsNullOrWhiteSpace(jsonPath))
        {
            throw new ArgumentException("A result path is required.", nameof(jsonPath));
        }

        var arguments = new List<string>
        {
            ScriptPath,
            "--input",
            framesPath,
            "--json",
            jsonPath,
            "--quiet",
        };

        if (MinShotConfidence is { } confidence)
        {
            arguments.Add("--min-confidence");
            arguments.Add(confidence.ToString("0.###", CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(ConfigPath))
        {
            arguments.Add("--config");
            arguments.Add(ConfigPath!);
        }

        return arguments;
    }
}
