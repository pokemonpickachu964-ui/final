using System;
using System.Collections.Generic;
using OverlayAssistant.Core.Hotkeys;

namespace OverlayAssistant.Core.Settings;

/// <summary>
/// Everything the control panel can change. Values are normalised on load and before every
/// save, so a hand-edited or corrupt settings file cannot put the overlay into an unusable
/// state (for example opacity 0 or an unparseable hotkey).
/// </summary>
public sealed class OverlaySettings
{
    public const double MinOpacity = 0.1;

    public const double MaxOpacity = 1.0;

    public const double DefaultOpacity = 0.85;

    public const double MaxOffsetPixels = 10000.0;

    public const string DefaultShowHideHotkey = "Ctrl+Alt+O";

    public const string DefaultStartStopHotkey = "Ctrl+Alt+S";

    /// <summary>Drawing surface opacity, clamped to <see cref="MinOpacity"/>..<see cref="MaxOpacity"/>.</summary>
    public double Opacity { get; set; } = DefaultOpacity;

    public bool AlwaysOnTop { get; set; } = true;

    /// <summary>When true the overlay cannot be dragged.</summary>
    public bool PositionLocked { get; set; }

    /// <summary>When true mouse input passes through the overlay to whatever is underneath.</summary>
    public bool ClickThrough { get; set; } = true;

    /// <summary>Start the overlay automatically when the application launches.</summary>
    public bool ShowOnStartup { get; set; } = true;

    public string ShowHideHotkey { get; set; } = DefaultShowHideHotkey;

    public string StartStopHotkey { get; set; } = DefaultStartStopHotkey;

    /// <summary>Horizontal nudge from the monitor origin, in physical pixels.</summary>
    public double OffsetX { get; set; }

    /// <summary>Vertical nudge from the monitor origin, in physical pixels.</summary>
    public double OffsetY { get; set; }

    public static OverlaySettings CreateDefault() => new();

    /// <summary>Returns a normalised copy; the original is not modified.</summary>
    public OverlaySettings Normalize()
    {
        var copy = Clone();
        copy.Opacity = NormalizeOpacity(copy.Opacity);
        copy.OffsetX = NormalizeOffset(copy.OffsetX);
        copy.OffsetY = NormalizeOffset(copy.OffsetY);
        copy.ShowHideHotkey = NormalizeHotkey(copy.ShowHideHotkey, DefaultShowHideHotkey);
        copy.StartStopHotkey = NormalizeHotkey(copy.StartStopHotkey, DefaultStartStopHotkey);
        return copy;
    }

    public OverlaySettings Clone() => new()
    {
        Opacity = Opacity,
        AlwaysOnTop = AlwaysOnTop,
        PositionLocked = PositionLocked,
        ClickThrough = ClickThrough,
        ShowOnStartup = ShowOnStartup,
        ShowHideHotkey = ShowHideHotkey,
        StartStopHotkey = StartStopHotkey,
        OffsetX = OffsetX,
        OffsetY = OffsetY,
    };

    /// <summary>Bindings in the shape <see cref="HotkeyService.Apply"/> expects.</summary>
    public IReadOnlyDictionary<HotkeyAction, string?> ToHotkeyBindings() =>
        new Dictionary<HotkeyAction, string?>
        {
            [HotkeyAction.ToggleShowHide] = ShowHideHotkey,
            [HotkeyAction.ToggleStartStop] = StartStopHotkey,
        };

    public static double NormalizeOpacity(double value)
    {
        if (double.IsNaN(value))
        {
            return DefaultOpacity;
        }

        return Math.Clamp(value, MinOpacity, MaxOpacity);
    }

    public static double NormalizeOffset(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return 0.0;
        }

        return Math.Clamp(value, -MaxOffsetPixels, MaxOffsetPixels);
    }

    /// <summary>Falls back to <paramref name="fallback"/> when the stored hotkey cannot be parsed.</summary>
    public static string NormalizeHotkey(string? value, string fallback)
    {
        if (HotkeySpec.TryParse(value, out _, out _))
        {
            return value!.Trim();
        }

        return fallback;
    }
}
