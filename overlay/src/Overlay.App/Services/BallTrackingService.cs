using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OverlayAssistant.App.Interop;
using OverlayAssistant.Core.Capture;
using OverlayAssistant.Core.Detection;
using OverlayAssistant.Core.Diagnostics;
using OverlayAssistant.Core.Tracking;

namespace OverlayAssistant.App.Services;

/// <summary>
/// Glue between the control panel and the tracking components: GDI capture, the Python ball
/// detector, the payload session and the Python tracker.
/// </summary>
/// <remarks>
/// Sequencing lives in <see cref="BallTrackingCoordinator"/> (Overlay.Core) and every vision
/// decision stays in Python. This class only owns the working directories, the default options and
/// the housekeeping of captured frames.
/// </remarks>
public sealed class BallTrackingService
{
    /// <summary>Captured frames kept for inspection; older ones are removed.</summary>
    public const int RetainedFrameCount = 24;

    private readonly ILogSink _log;
    private readonly BallDetectorOptions _detectorOptions;
    private readonly BallTrackerOptions _trackerOptions;
    private readonly BallTrackingCoordinator _coordinator;

    public BallTrackingService(
        ILogSink log,
        BallDetectorOptions? detectorOptions = null,
        BallTrackerOptions? trackerOptions = null,
        int maxSessionPayloads = TrackingSession.DefaultMaxPayloads)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _detectorOptions = detectorOptions ?? CreateDefaultDetectorOptions();
        _trackerOptions = trackerOptions ?? CreateDefaultTrackerOptions();

        var capture = new GdiScreenCapture(log);
        var detector = new BallDetectorClient(
            new ProcessTableDetectorRunner(), _detectorOptions, log, FrameDirectory);
        var tracker = new BallTrackerClient(
            new ProcessTableDetectorRunner(), _trackerOptions, log, PayloadDirectory);

        _coordinator = new BallTrackingCoordinator(
            capture,
            detector,
            tracker,
            new TrackingSession(maxSessionPayloads),
            log);

        foreach (var problem in Validate())
        {
            _log.Warn("Ball tracking is not ready.", problem);
        }
    }

    public static string FrameDirectory => Path.Combine(AppPaths.TrackingDirectory, "frames");

    public static string PayloadDirectory => AppPaths.TrackingPayloadDirectory;

    public BallDetectorOptions DetectorOptions => _detectorOptions;

    public BallTrackerOptions TrackerOptions => _trackerOptions;

    public int SessionPayloadCount => _coordinator.Session.Count;

    public string DescribeSession => _coordinator.Session.Describe();

    /// <summary>Every configuration problem of both tools; empty when the pipeline can run.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        problems.AddRange(_detectorOptions.Validate());
        problems.AddRange(_trackerOptions.Validate());
        return problems;
    }

    public bool IsConfigured => Validate().Count == 0;

    /// <summary>Captures one frame, detects the balls in it and folds it into the track set.</summary>
    public async Task<BallTrackingUpdate> CaptureAndTrackAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(FrameDirectory);
        Directory.CreateDirectory(PayloadDirectory);
        PruneOldFrames();

        var stamp = DateTime.UtcNow.ToString(
            "yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var framePath = Path.Combine(FrameDirectory, $"ball-frame-{stamp}.png");

        var update = await _coordinator
            .RunAsync(ScreenCaptureRequest.PrimaryMonitor(), framePath, cancellationToken)
            .ConfigureAwait(true);

        if (!update.Capture.HasFrame && File.Exists(framePath))
        {
            TryDelete(framePath);
        }

        return update;
    }

    /// <summary>Forgets the tracked history, so the next update numbers the tracks from 1.</summary>
    public void ResetTracking() => _coordinator.Reset();

    /// <summary>Default detector options: repo-relative script and the configured interpreter.</summary>
    public static BallDetectorOptions CreateDefaultDetectorOptions()
    {
        var python = Environment.GetEnvironmentVariable("OVERLAY_DETECTOR_PYTHON");

        return new BallDetectorOptions
        {
            PythonExecutable = string.IsNullOrWhiteSpace(python) ? "python" : python!,
            ScriptPath = AppPaths.FindBallDetectorScript() ?? string.Empty,
            MinConfidence = ReadConfidenceOverride("OVERLAY_BALL_MIN_CONFIDENCE"),
            MaxBalls = ReadIntOverride("OVERLAY_BALL_MAX_BALLS"),
            WriteDebugImage = true,
            Timeout = TimeSpan.FromSeconds(30),
        };
    }

    /// <summary>Default tracker options: repo-relative script and the configured interpreter.</summary>
    public static BallTrackerOptions CreateDefaultTrackerOptions()
    {
        var python = Environment.GetEnvironmentVariable("OVERLAY_DETECTOR_PYTHON");

        return new BallTrackerOptions
        {
            PythonExecutable = string.IsNullOrWhiteSpace(python) ? "python" : python!,
            ScriptPath = AppPaths.FindBallTrackerScript() ?? string.Empty,
            MinHitsActive = ReadIntOverride("OVERLAY_BALL_MIN_HITS"),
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

    private static int? ReadIntOverride(string variable)
    {
        var raw = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private void PruneOldFrames()
    {
        try
        {
            var frames = new List<FileInfo>(
                new DirectoryInfo(FrameDirectory).GetFiles("ball-frame-*.png"));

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
            _log.Warn("Old ball-tracking frames could not be pruned.", ex.Message);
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
