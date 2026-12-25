using System;
using System.IO;
using OverlayAssistant.Core.Diagnostics;
using OverlayAssistant.Core.Hotkeys;
using OverlayAssistant.Core.Settings;

namespace OverlayAssistant.Core.Tests;

public static class SettingsTests
{
    public static void Run()
    {
        Defaults();
        OpacityClamping();
        OffsetClamping();
        HotkeyNormalisation();
        CloneIndependence();
        Bindings();
    }

    private static void Defaults()
    {
        var settings = OverlaySettings.CreateDefault();
        Check.Close(0.85, settings.Opacity, 1e-9, "default opacity is 0.85");
        Check.True(settings.AlwaysOnTop, "default AlwaysOnTop is true");
        Check.False(settings.PositionLocked, "default PositionLocked is false");
        Check.True(settings.ClickThrough, "default ClickThrough is true");
        Check.True(settings.ShowOnStartup, "default ShowOnStartup is true");
        Check.Equal("Ctrl+Alt+O", settings.ShowHideHotkey, "default show/hide hotkey");
        Check.Equal("Ctrl+Alt+S", settings.StartStopHotkey, "default start/stop hotkey");
        Check.Close(0, settings.OffsetX, 1e-9, "default X offset is zero");
        Check.Close(0, settings.OffsetY, 1e-9, "default Y offset is zero");
    }

    private static void OpacityClamping()
    {
        Check.Close(0.1, OverlaySettings.NormalizeOpacity(0.05), 1e-9, "opacity below 10% clamps to 10%");
        Check.Close(1.0, OverlaySettings.NormalizeOpacity(1.5), 1e-9, "opacity above 100% clamps to 100%");
        Check.Close(0.1, OverlaySettings.NormalizeOpacity(-3), 1e-9, "negative opacity clamps to 10%");
        Check.Close(0.5, OverlaySettings.NormalizeOpacity(0.5), 1e-9, "in-range opacity is unchanged");
        Check.Close(0.85, OverlaySettings.NormalizeOpacity(double.NaN), 1e-9, "NaN opacity uses the default");
    }

    private static void OffsetClamping()
    {
        Check.Close(0, OverlaySettings.NormalizeOffset(double.NaN), 1e-9, "NaN offset becomes zero");
        Check.Close(0, OverlaySettings.NormalizeOffset(double.PositiveInfinity), 1e-9, "infinite offset becomes zero");
        Check.Close(10000, OverlaySettings.NormalizeOffset(25000), 1e-9, "large offset clamps to the limit");
        Check.Close(-10000, OverlaySettings.NormalizeOffset(-25000), 1e-9, "large negative offset clamps to the limit");
        Check.Close(120, OverlaySettings.NormalizeOffset(120), 1e-9, "in-range offset is unchanged");
    }

    private static void HotkeyNormalisation()
    {
        Check.Equal("Ctrl+Alt+O", OverlaySettings.NormalizeHotkey(null, "Ctrl+Alt+O"), "null hotkey falls back");
        Check.Equal("Ctrl+Alt+O", OverlaySettings.NormalizeHotkey("   ", "Ctrl+Alt+O"), "blank hotkey falls back");
        Check.Equal("Ctrl+Alt+O", OverlaySettings.NormalizeHotkey("Ctrl+", "Ctrl+Alt+O"), "unparseable hotkey falls back");
        Check.Equal("Ctrl+Alt+O", OverlaySettings.NormalizeHotkey("O", "Ctrl+Alt+O"), "modifier-less hotkey falls back");
        Check.Equal("Shift+F9", OverlaySettings.NormalizeHotkey("Shift+F9", "Ctrl+Alt+O"), "valid hotkey is kept");
        Check.Equal("Ctrl+Alt+P", OverlaySettings.NormalizeHotkey("  Ctrl+Alt+P  ", "Ctrl+Alt+O"), "surrounding whitespace is trimmed");

        var settings = new OverlaySettings
        {
            Opacity = 4.0,
            ShowHideHotkey = "not a hotkey",
            StartStopHotkey = "Win+F10",
            OffsetX = -50000,
        }.Normalize();

        Check.Close(1.0, settings.Opacity, 1e-9, "Normalize clamps opacity");
        Check.Equal(OverlaySettings.DefaultShowHideHotkey, settings.ShowHideHotkey, "Normalize repairs a broken hotkey");
        Check.Equal("Win+F10", settings.StartStopHotkey, "Normalize keeps a valid hotkey");
        Check.Close(-10000, settings.OffsetX, 1e-9, "Normalize clamps the X offset");
    }

    private static void CloneIndependence()
    {
        var original = OverlaySettings.CreateDefault();
        var clone = original.Clone();
        clone.Opacity = 0.4;
        clone.ClickThrough = false;
        clone.ShowHideHotkey = "Shift+F7";

        Check.Close(0.85, original.Opacity, 1e-9, "editing a clone does not touch the original opacity");
        Check.True(original.ClickThrough, "editing a clone does not touch the original ClickThrough");
        Check.Equal("Ctrl+Alt+O", original.ShowHideHotkey, "editing a clone does not touch the original hotkey");
    }

    private static void Bindings()
    {
        var settings = new OverlaySettings
        {
            ShowHideHotkey = "Ctrl+Alt+O",
            StartStopHotkey = "Shift+F9",
        };

        var bindings = settings.ToHotkeyBindings();
        Check.Equal(2, bindings.Count, "two bindings are produced");
        Check.Equal("Ctrl+Alt+O", bindings[HotkeyAction.ToggleShowHide], "show/hide binding is mapped");
        Check.Equal("Shift+F9", bindings[HotkeyAction.ToggleStartStop], "start/stop binding is mapped");
    }
}

public static class SettingsStoreTests
{
    public static void Run()
    {
        RoundTrip();
        MissingFile();
        CorruptFile();
        SaveClampsValues();
        NestedDirectoryIsCreated();
    }

    private static string TempPath(string name)
    {
        var directory = Path.Combine(Path.GetTempPath(), "overlay-tests-" + Guid.NewGuid().ToString("N"));
        return Path.Combine(directory, name);
    }

    private static void RoundTrip()
    {
        var path = TempPath("settings.json");
        var log = new InMemoryLogSink();
        var store = new OverlaySettingsStore(path, log);

        var settings = new OverlaySettings
        {
            Opacity = 0.5,
            ClickThrough = false,
            AlwaysOnTop = false,
            PositionLocked = true,
            ShowOnStartup = false,
            ShowHideHotkey = "Ctrl+Shift+O",
            StartStopHotkey = "Alt+F11",
            OffsetX = 40,
            OffsetY = -25,
        };

        var saved = store.Save(settings);
        Check.True(saved, "settings save reports success");
        Check.True(File.Exists(path), "settings file is written");
        Check.False(File.Exists(path + ".tmp"), "temporary file is cleaned up");

        var loaded = store.Load();
        Check.Close(0.5, loaded.Opacity, 1e-9, "opacity round-trips");
        Check.False(loaded.ClickThrough, "ClickThrough round-trips");
        Check.False(loaded.AlwaysOnTop, "AlwaysOnTop round-trips");
        Check.True(loaded.PositionLocked, "PositionLocked round-trips");
        Check.False(loaded.ShowOnStartup, "ShowOnStartup round-trips");
        Check.Equal("Ctrl+Shift+O", loaded.ShowHideHotkey, "show/hide hotkey round-trips");
        Check.Equal("Alt+F11", loaded.StartStopHotkey, "start/stop hotkey round-trips");
        Check.Close(40, loaded.OffsetX, 1e-9, "X offset round-trips");
        Check.Close(-25, loaded.OffsetY, 1e-9, "Y offset round-trips");
    }

    private static void MissingFile()
    {
        var path = TempPath("absent.json");
        var log = new InMemoryLogSink();
        var store = new OverlaySettingsStore(path, log);

        var settings = store.Load();
        Check.Close(0.85, settings.Opacity, 1e-9, "missing file yields default opacity");
        Check.True(log.Contains(LogLevel.Info, "No settings file"), "missing file is logged at info level");
        Check.False(File.Exists(path), "loading does not create a file");
    }

    private static void CorruptFile()
    {
        var path = TempPath("broken.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ this is not json ");

        var log = new InMemoryLogSink();
        var store = new OverlaySettingsStore(path, log);

        var settings = store.Load();
        Check.Close(0.85, settings.Opacity, 1e-9, "corrupt file yields defaults");
        Check.True(log.Contains(LogLevel.Warning, "Could not read settings"), "corrupt file is logged as a warning");
    }

    private static void SaveClampsValues()
    {
        var path = TempPath("clamped.json");
        var log = new InMemoryLogSink();
        var store = new OverlaySettingsStore(path, log);

        store.Save(new OverlaySettings { Opacity = 5.0, ShowHideHotkey = "nonsense" });
        var loaded = store.Load();

        Check.Close(1.0, loaded.Opacity, 1e-9, "saved opacity is clamped");
        Check.Equal(OverlaySettings.DefaultShowHideHotkey, loaded.ShowHideHotkey, "saved hotkey is repaired before writing");
    }

    private static void NestedDirectoryIsCreated()
    {
        var directory = Path.Combine(Path.GetTempPath(), "overlay-tests-" + Guid.NewGuid().ToString("N"), "nested");
        var path = Path.Combine(directory, "settings.json");
        var log = new InMemoryLogSink();
        var store = new OverlaySettingsStore(path, log);

        var saved = store.Save(OverlaySettings.CreateDefault());
        Check.True(saved, "save into a missing directory succeeds");
        Check.True(File.Exists(path), "nested settings file exists");
    }
}
