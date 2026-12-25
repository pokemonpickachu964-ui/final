using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OverlayAssistant.App.Interop;
using OverlayAssistant.Core.Capture;
using OverlayAssistant.Core.Detection;
using OverlayAssistant.Core.Diagnostics;

namespace OverlayAssistant.App.Services;

/// <summary>
/// Glue between the control panel and the two independent components: the GDI capture service
/// and the Python table detector. Sequencing lives in
/// <see cref="TableDetectionCoordinator"/> (Overlay.Core); this class only owns the working
/// directory, the default options and the capture-file housekeeping.
/// </summary>
public sealed class TableDetectionService
{
    /// <summary>Captured frames kept for inspection; older ones are removed.</summary>
    public const int RetainedFrameCount = 10;

    private readonly ILogSink _log;
    private readonly TableDetectorOptions _options;
    private readonly TableDetectionCoordinator _coordinator;

    public TableDetectionService(ILogSink log, TableDetectorOptions? options = null)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _options = options ?? CreateDefaultOptions();

        var capture = new GdiScreenCapture(log);
        var client = new TableDetectorClient(
            new ProcessTableDetectorRunner(), _options, log, CaptureDirectory);

        _coordinator = new TableDetectionCoordinator(capture, client, log);

        foreach (var problem in _options.Validate())
        {
            _log.Warn("Table detection is not ready.", problem);
        }
    }

    public static string CaptureDirectory => Path.Combine(AppPaths.BaseDirectory, "captures");

    public TableDetectorOptions Options => _options;

    public bool IsConfigured => _options.Validate().Count == 0;

    public async Task<TableDetectionRun> CaptureAndDetectAsync(
        ScreenCaptureRequest request,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(CaptureDirectory);
        PruneOldFrames();

        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);
        var framePath = Path.Combine(CaptureDirectory, $"frame-{stamp}.png");

        var run = await _coordinator
            .RunAsync(request, framePath, cancellationToken)
            .ConfigureAwait(true);

        if (!run.Capture.HasFrame && File.Exists(framePath))
        {
            TryDelete(framePath);
        }

        return run;
    }

    /// <summary>Default options: repo-relative detector script and the configured interpreter.</summary>
    public static TableDetectorOptions CreateDefaultOptions()
    {
        var python = Environment.GetEnvironmentVariable("OVERLAY_DETECTOR_PYTHON");
        var script = AppPaths.FindDetectorScript();
        var confidenceOverride = ReadConfidenceOverride();

        return new TableDetectorOptions
        {
            PythonExecutable = string.IsNullOrWhiteSpace(python) ? "python" : python!,
            ScriptPath = script ?? string.Empty,
            MinConfidence = confidenceOverride,
            WriteDebugImage = true,
            Timeout = TimeSpan.FromSeconds(30),
        };
    }

    private static double? ReadConfidenceOverride()
    {
        var raw = Environment.GetEnvironmentVariable("OVERLAY_DETECTOR_MIN_CONFIDENCE");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return double.TryParse(
            raw,
            System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,
            out var parsed)
            ? parsed
            : null;
    }

    private void PruneOldFrames()
    {
        try
        {
            var frames = new List<FileInfo>(new DirectoryInfo(CaptureDirectory).GetFiles("frame-*.png"));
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
            _log.Warn("Old capture frames could not be pruned.", ex.Message);
        }
    }

    private void TryDelete(string path)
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
