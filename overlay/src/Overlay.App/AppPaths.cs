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

    /// <summary>
    /// Locates <c>tools/table_detection.py</c> by walking up from the app directory. Returns
    /// null when the app runs outside a repository checkout, which the detection options then
    /// report as a configuration problem instead of failing at capture time.
    /// </summary>
    public static string? FindDetectorScript(int maxLevels = 8)
    {
        try
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);

            for (var level = 0; level < maxLevels && directory is not null; level++)
            {
                var candidate = Path.Combine(directory.FullName, "tools", "table_detection.py");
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
