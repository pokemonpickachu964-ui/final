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
}
