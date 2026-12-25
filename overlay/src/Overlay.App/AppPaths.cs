using System;
using System.IO;

namespace OverlayAssistant.App;

/// <summary>Per-user locations for settings and logs (never inside the repository).</summary>
public static class AppPaths
{
    public static string BaseDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OverlayAssistant");

    public static string SettingsPath => Path.Combine(BaseDirectory, "overlay-settings.json");

    public static string LogPath => Path.Combine(BaseDirectory, "logs", "overlay.log");

    /// <summary>Captured frames handed to the table detector (never inside the repository).</summary>
    public static string CaptureDirectory => Path.Combine(BaseDirectory, "captures");

    /// <summary>Captured frames and replayed payloads for ball tracking (never inside the repository).</summary>
    public static string TrackingDirectory => Path.Combine(BaseDirectory, "tracking");

    /// <summary>Where the tracker's replayed detection payloads are written.</summary>
    public static string TrackingPayloadDirectory => Path.Combine(TrackingDirectory, "payloads");

    /// <summary>Captured frames handed to the cue detector (never inside the repository).</summary>
    public static string CueDirectory => Path.Combine(BaseDirectory, "cue");

    /// <summary>
    /// The single frame shown in the manual placement window (never inside the repository). It is
    /// deleted when that window closes.
    /// </summary>
    public static string PlacementDirectory => Path.Combine(BaseDirectory, "placement");

    /// <summary>Buffered tracking windows handed to the shot-event detector.</summary>
    public static string EventDirectory => Path.Combine(BaseDirectory, "events");

    /// <summary>
    /// Locates <c>tools/table_detection.py</c> by walking up from the app directory.
    /// </summary>
    public static string? FindDetectorScript(int maxLevels = 8) =>
        FindToolScript("table_detection.py", maxLevels);

    /// <summary>Locates <c>tools/ball_detection.py</c> (the per-frame ball detector).</summary>
    public static string? FindBallDetectorScript(int maxLevels = 8) =>
        FindToolScript("ball_detection.py", maxLevels);

    /// <summary>Locates <c>tools/ball_tracking.py</c> (the multi-frame tracker).</summary>
    public static string? FindBallTrackerScript(int maxLevels = 8) =>
        FindToolScript("ball_tracking.py", maxLevels);

    /// <summary>Locates <c>tools/cue_detection.py</c> (cue ball and cue stick).</summary>
    public static string? FindCueDetectorScript(int maxLevels = 8) =>
        FindToolScript("cue_detection.py", maxLevels);

    /// <summary>Locates <c>tools/shot_events.py</c> (shot events from tracked motion).</summary>
    public static string? FindShotEventScript(int maxLevels = 8) =>
        FindToolScript("shot_events.py", maxLevels);

    /// <summary>
    /// Locates a Python tool by walking up from the app directory. Returns null when the app runs
    /// outside a repository checkout, which the options then report as a configuration problem
    /// instead of failing at capture time.
    /// </summary>
    public static string? FindToolScript(string fileName, int maxLevels = 8)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        try
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);

            for (var level = 0; level < maxLevels && directory is not null; level++)
            {
                var candidate = Path.Combine(directory.FullName, "tools", fileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }
}
