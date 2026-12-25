using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace OverlayAssistant.Core.Detection;

/// <summary>
/// How the desktop shell calls the Python table detector. The detector itself lives in
/// <c>tools/table_detection.py</c> and is the single implementation - the shell never
/// re-implements the vision logic, it only builds the command line and reads the JSON.
/// </summary>
public sealed class TableDetectorOptions
{
    public const double MinAllowedConfidence = 0.0;

    public const double MaxAllowedConfidence = 1.0;

    public static readonly TimeSpan MinTimeout = TimeSpan.FromSeconds(2);

    public static readonly TimeSpan MaxTimeout = TimeSpan.FromMinutes(5);

    /// <summary>Interpreter used to run the detector ("python" or an absolute path).</summary>
    public string PythonExecutable { get; init; } = "python";

    /// <summary>Absolute path to <c>tools/table_detection.py</c>.</summary>
    public string ScriptPath { get; init; } = string.Empty;

    /// <summary>Optional confidence override; null keeps the detector's own default.</summary>
    public double? MinConfidence { get; init; }

    /// <summary>Optional JSON config override passed as <c>--config</c>.</summary>
    public string? ConfigPath { get; init; }

    /// <summary>Keep a debug image next to the captured frame.</summary>
    public bool WriteDebugImage { get; init; } = true;

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Problems that would prevent a run; empty when the options are usable.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();

        if (string.IsNullOrWhiteSpace(PythonExecutable))
        {
            problems.Add("No Python interpreter is configured for the table detector.");
        }

        if (string.IsNullOrWhiteSpace(ScriptPath))
        {
            problems.Add("The table detector script path is not configured.");
        }
        else if (!File.Exists(ScriptPath))
        {
            problems.Add($"The table detector script was not found: {ScriptPath}");
        }

        if (MinConfidence is { } confidence &&
            (double.IsNaN(confidence) || confidence < MinAllowedConfidence || confidence > MaxAllowedConfidence))
        {
            problems.Add(string.Format(
                CultureInfo.InvariantCulture,
                "The minimum confidence {0} is outside [0, 1].",
                confidence));
        }

        if (ConfigPath is { Length: > 0 } && !File.Exists(ConfigPath))
        {
            problems.Add($"The detector config file was not found: {ConfigPath}");
        }

        if (Timeout < MinTimeout || Timeout > MaxTimeout)
        {
            problems.Add(string.Format(
                CultureInfo.InvariantCulture,
                "The detector timeout must be between {0:0}s and {1:0}s.",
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

        if (!string.IsNullOrWhiteSpace(ConfigPath))
        {
            arguments.Add("--config");
            arguments.Add(ConfigPath!);
        }

        return arguments;
    }
}
