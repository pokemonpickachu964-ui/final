using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using OverlayAssistant.Core.Diagnostics;

namespace OverlayAssistant.Core.Settings;

/// <summary>
/// JSON persistence for <see cref="OverlaySettings"/>. Missing or corrupt files fall back to
/// defaults and log a warning rather than refusing to start; a failed save logs an error and
/// leaves the current session running.
/// </summary>
public sealed class OverlaySettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        PropertyNameCaseInsensitive = true,
    };

    private readonly ILogSink _log;

    public OverlaySettingsStore(string filePath, ILogSink log)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("A settings path is required.", nameof(filePath));
        }

        FilePath = filePath;
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public string FilePath { get; }

    public OverlaySettings Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                _log.Info($"No settings file at {FilePath}; using defaults.");
                return OverlaySettings.CreateDefault();
            }

            var json = File.ReadAllText(FilePath);
            var settings = JsonSerializer.Deserialize<OverlaySettings>(json, SerializerOptions);
            if (settings is null)
            {
                _log.Warn($"Settings file {FilePath} was empty; using defaults.");
                return OverlaySettings.CreateDefault();
            }

            return settings.Normalize();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            _log.Warn($"Could not read settings from {FilePath}; using defaults.", ex.Message);
            return OverlaySettings.CreateDefault();
        }
    }

    public bool Save(OverlaySettings settings)
    {
        if (settings is null)
        {
            throw new ArgumentNullException(nameof(settings));
        }

        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(FilePath));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var normalised = settings.Normalize();
            var json = JsonSerializer.Serialize(normalised, SerializerOptions);

            // Write-then-replace so a crash cannot leave a half-written settings file.
            var temporaryPath = FilePath + ".tmp";
            File.WriteAllText(temporaryPath, json);
            File.Move(temporaryPath, FilePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            _log.Warn($"Could not save settings to {FilePath}.", ex.Message);
            return false;
        }
    }
}
