using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OverlayAssistant.App.Interop;
using OverlayAssistant.Core.Capture;
using OverlayAssistant.Core.Diagnostics;

namespace OverlayAssistant.App.Services;

/// <summary>
/// Captures the one frame the manual placement window shows and nothing else.
/// </summary>
/// <remarks>
/// No detector runs here on purpose: a manual position must come from a click, so this service only
/// produces the picture the person clicks on. Frames are desktop screenshots, so they are kept
/// outside the repository, pruned to a small number and deleted when the placement window closes.
/// </remarks>
public sealed class BallPlacementService
{
    /// <summary>Captured frames kept while the placement window is open; older ones are removed.</summary>
    public const int RetainedFrameCount = 8;

    private readonly ILogSink _log;
    private readonly IScreenCaptureService _capture;

    public BallPlacementService(ILogSink log, IScreenCaptureService? capture = null)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _capture = capture ?? new GdiScreenCapture(log);
    }

    public static string FrameDirectory => Path.Combine(AppPaths.PlacementDirectory, "frames");

    /// <summary>Captures the primary monitor and returns the PNG the window should display.</summary>
    public async Task<ScreenCaptureOutcome> CaptureAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(FrameDirectory);
        PruneOldFrames();

        var stamp = DateTime.UtcNow.ToString(
            "yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var framePath = Path.Combine(FrameDirectory, $"placement-frame-{stamp}.png");

        var outcome = await _capture
            .CaptureAsync(ScreenCaptureRequest.PrimaryMonitor(), framePath, cancellationToken)
            .ConfigureAwait(true);

        if (!outcome.HasFrame && File.Exists(framePath))
        {
            TryDelete(framePath);
        }

        return outcome;
    }

    /// <summary>
    /// Deletes every captured placement frame and reports how many were removed. Called when the
    /// placement window closes, because the picture is only needed while it is on screen.
    /// </summary>
    public int ClearFrames()
    {
        var removed = 0;

        try
        {
            if (!Directory.Exists(FrameDirectory))
            {
                return 0;
            }

            foreach (var file in new DirectoryInfo(FrameDirectory).GetFiles("placement-frame-*.png"))
            {
                if (TryDelete(file.FullName))
                {
                    removed++;
                }
            }
        }
        catch (IOException ex)
        {
            _log.Warn("Placement frames could not be cleared.", ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            _log.Warn("Placement frames could not be cleared.", ex.Message);
        }

        return removed;
    }

    private void PruneOldFrames()
    {
        try
        {
            var frames = new List<FileInfo>(
                new DirectoryInfo(FrameDirectory).GetFiles("placement-frame-*.png"));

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
            _log.Warn("Old placement frames could not be pruned.", ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            _log.Warn("Old placement frames could not be pruned.", ex.Message);
        }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (IOException)
        {
            // A leftover frame is harmless; it is cleared or pruned next time.
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
