using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OverlayAssistant.App.Interop;
using OverlayAssistant.Core.Capture;
using OverlayAssistant.Core.Cue;
using OverlayAssistant.Core.Detection;
using OverlayAssistant.Core.Diagnostics;

namespace OverlayAssistant.App.Services;

/// <summary>
/// Glue between the control panel and the cue detector: GDI capture plus
/// <c>tools/cue_detection.py</c>.
/// </summary>
/// <remarks>
/// Sequencing lives in <see cref="CueDetectionCoordinator"/> (Overlay.Core) and every vision
/// decision stays in Python. This class only owns the working directory, the default options and
/// the housekeeping of captured frames.
/// </remarks>
public sealed class CueDetectionService
{
    /// <summary>Captured frames kept for inspection; older ones are removed.</summary>
    public const int RetainedFrameCount = 24;

    private readonly ILogSink _log;
    private readonly CueDetectorOptions _options;
    private readonly CueDetectionCoordinator _coordinator;

    public CueDetectionService(ILogSink log, CueDetectorOptions? options = null)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _options = options ?? CreateDefaultOptions();

        var capture = new GdiScreenCapture(log);
        var detector = new CueDetectorClient(
            new ProcessTableDetectorRunner(), _options, log, FrameDirectory);

        _coordinator = new CueDetectionCoordinator(capture, detector, log);

        foreach (var problem in Validate())
        {
            _log.Warn("Cue detection is not ready.", problem);
        }
    }

    public static string FrameDirectory => Path.Combine(AppPaths.CueDirectory, "frames");

    public CueDetectorOptions DetectorOptions => _options;

    /// <summary>Every configuration problem; empty when the detector can run.</summary>
    public IReadOnlyList<string> Validate() => _options.Validate();

    public bool IsConfigured => Validate().Count == 0;

    /// <summary>Captures one frame and reports the cue ball and stick found in it.</summary>
    public async Task<CueDetectionUpdate> CaptureAndDetectAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(FrameDirectory);
        PruneOldFrames();

        var stamp = DateTime.UtcNow.ToString(
            "yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var framePath = Path.Combine(FrameDirectory, $"cue-frame-{stamp}.png");

        var update = await _coordinator
            .RunAsync(ScreenCaptureRequest.PrimaryMonitor(), framePath, cancellationToken)
            .ConfigureAwait(true);

        if (!update.Capture.HasFrame && File.Exists(framePath))
        {
            TryDelete(framePath);
        }

        return update;
    }

    /// <summary>Default options: repo-relative script and the configured interpreter.</summary>
    public static CueDetectorOptions CreateDefaultOptions()
    {
        var python = Environment.GetEnvironmentVariable("OVERLAY_DETECTOR_PYTHON");

        return new CueDetectorOptions
        {
            PythonExecutable = string.IsNullOrWhiteSpace(python) ? "python" : python!,
            ScriptPath = AppPaths.FindCueDetectorScript() ?? string.Empty,
            MinConfidence = ReadConfidenceOverride("OVERLAY_CUE_MIN_CONFIDENCE"),
            WriteDebugImage = false,
            Timeout = TimeSpan.FromSeconds(30),
        };
    }

    private static double? ReadConfidenceOverride(string variable)
    {
        var raw = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return double.TryParse(
            raw,
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out var parsed)
            ? parsed
            : null;
    }

    private void PruneOldFrames()
    {
        try
        {
            var frames = new List<FileInfo>(
                new DirectoryInfo(FrameDirectory).GetFiles("cue-frame-*.png"));

            if (frames.Count <= RetainedFrameCount)
            {
                return;
            }

            frames.Sort((left, right) => right.LastWriteTimeUtc.CompareTo(left.LastWriteTimeUtc));

            for (var index = RetainedFrameCount; index < frames.Count; index++)
            {
                TryDelete(frames[index].FullName);
            }
        }
        catch (IOException ex)
        {
            _log.Warn("Old cue frames could not be pruned.", ex.Message);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // A leftover frame is harmless.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }
    }
}
