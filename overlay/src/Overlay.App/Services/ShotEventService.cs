using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OverlayAssistant.Core.Cue;
using OverlayAssistant.Core.Detection;
using OverlayAssistant.Core.Diagnostics;
using OverlayAssistant.Core.Events;
using OverlayAssistant.Core.Tracking;

namespace OverlayAssistant.App.Services;

/// <summary>
/// Glue between the control panel and shot-event detection: a bounded window of tracking payloads,
/// the Python detector, and the in-memory session log.
/// </summary>
/// <remarks>
/// <para>
/// Detection, logging and parsing all live in <c>Overlay.Core.Events</c> (and in Python); this
/// class owns only the buffer, the working directory and the default options. It never touches the
/// capture or the renderer, and <see cref="AddTrackingFrame"/> is a cheap in-memory append, so it
/// can be called from the tracking update path without slowing it down.
/// </para>
/// <para>
/// Analysis is a separate, explicit step: it writes the buffered frames to a temp file, runs the
/// detector, and records the answer in <see cref="Log"/>. It is always awaited off the UI thread
/// by the caller.
/// </para>
/// </remarks>
public sealed class ShotEventService
{
    private readonly ILogSink _log;
    private readonly ShotEventOptions _options;
    private readonly ShotEventClient _client;
    private readonly ShotEventFrameWindow _window;

    public ShotEventService(
        ILogSink log,
        ShotEventOptions? options = null,
        int maxFrames = ShotEventFrameWindow.DefaultMaxFrames,
        SessionLogOptions? logOptions = null)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _options = options ?? CreateDefaultOptions();
        _window = new ShotEventFrameWindow(maxFrames);
        _client = new ShotEventClient(
            new ProcessTableDetectorRunner(), _options, log, WindowDirectory);
        Log = new SessionLog(logOptions);

        foreach (var problem in Validate())
        {
            _log.Warn("Shot-event detection is not ready.", problem);
        }
    }

    /// <summary>Where the buffered frames are written before the detector runs.</summary>
    public static string WindowDirectory => Path.Combine(AppPaths.EventDirectory, "windows");

    public ShotEventOptions Options => _options;

    /// <summary>The bounded, in-memory history the overlay and the panel display.</summary>
    public SessionLog Log { get; }

    public int BufferedFrames => _window.Count;

    public int MaxBufferedFrames => _window.MaxFrames;

    public string DescribeWindow => _window.Describe();

    public IReadOnlyList<string> Validate() => _options.Validate();

    public bool IsConfigured => Validate().Count == 0;

    /// <summary>
    /// Buffers one tracked frame (and the cue payload, when one exists for it) for the next
    /// analysis. Returns false when the tracking payload was not usable.
    /// </summary>
    public bool AddTrackingFrame(BallTrackingResult tracking, CueDetectionResult? cue = null)
    {
        if (tracking is null)
        {
            throw new ArgumentNullException(nameof(tracking));
        }

        var payload = tracking.Payload;
        if (string.IsNullOrWhiteSpace(payload))
        {
            _log.Warn(
                "A tracked frame was not buffered for shot events: the tracker result carries no payload.",
                tracking.Describe());
            return false;
        }

        var capturedAt = tracking.Timestamp ?? DateTimeOffset.UtcNow;
        var accepted = _window.Append(
            tracking.FrameIndex,
            capturedAt,
            payload,
            cue is { IsFailure: false } ? cue.Payload : null);

        if (!accepted)
        {
            _log.Warn("A tracked frame was refused by the shot-event window: it is not a JSON object.");
        }

        return accepted;
    }

    /// <summary>Forgets the buffered frames, so the next window starts from the next capture.</summary>
    public void ResetWindow() => _window.Clear();

    /// <summary>Runs the detector over the buffered frames and records the answer in the log.</summary>
    public async Task<ShotEventResult> AnalyzeAsync(CancellationToken cancellationToken)
    {
        if (_window.IsEmpty)
        {
            var empty = ShotEventResult.Create(
                ShotEventStatus.InsufficientData,
                Array.Empty<ShotEvent>(),
                error: "No tracked frame has been buffered yet.");
            _log.Info("Shot-event analysis skipped.", empty.Describe());
            return empty;
        }

        if (!IsConfigured)
        {
            var detail = string.Join(" ", Validate());
            _log.Error("Shot-event detection is not configured correctly.", detail);
            Log.Note("invalid_input", detail);
            return ShotEventResult.Create(
                ShotEventStatus.InvalidInput,
                Array.Empty<ShotEvent>(),
                error: detail);
        }

        System.IO.Directory.CreateDirectory(WindowDirectory);
        var stamp = DateTimeOffset.UtcNow.ToString(
            "yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var path = Path.Combine(WindowDirectory, $"shot-frames-{stamp}.json");

        try
        {
            await File
                .WriteAllTextAsync(path, _window.ToJson(), cancellationToken)
                .ConfigureAwait(true);

            var result = await _client
                .AnalyzeAsync(path, DateTimeOffset.UtcNow, cancellationToken)
                .ConfigureAwait(true);

            Log.Record(result);
            if (result.IsFailure && result.Error is { Length: > 0 } error)
            {
                _log.Warn("Shot-event detection failed.", error);
            }

            return result;
        }
        finally
        {
            TryDelete(path);
        }
    }

    /// <summary>Default options: repo-relative script and the configured interpreter.</summary>
    public static ShotEventOptions CreateDefaultOptions()
    {
        var python = Environment.GetEnvironmentVariable("OVERLAY_DETECTOR_PYTHON");

        return new ShotEventOptions
        {
            PythonExecutable = string.IsNullOrWhiteSpace(python) ? "python" : python!,
            ScriptPath = AppPaths.FindShotEventScript() ?? string.Empty,
            MinShotConfidence = ReadConfidenceOverride("OVERLAY_SHOT_MIN_CONFIDENCE"),
            Timeout = TimeSpan.FromSeconds(20),
        };
    }

    private static double? ReadConfidenceOverride(string variable)
    {
        var raw = Environment.GetEnvironmentVariable(variable);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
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
            // A leftover window file is harmless.
        }
        catch (UnauthorizedAccessException)
        {
            // Same.
        }
    }
}
