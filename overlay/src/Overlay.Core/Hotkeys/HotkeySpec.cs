using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OverlayAssistant.Core.Hotkeys;

public enum HotkeyAction
{
    ToggleShowHide = 0,
    ToggleStartStop = 1,
}

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
    Win = 8,
}

/// <summary>
/// A parsed global hotkey such as <c>Ctrl+Alt+O</c>. Parsing, validation and the Win32
/// modifier/virtual-key numbers all live here so they can be tested without registering
/// anything with the operating system.
/// </summary>
public sealed class HotkeySpec : IEquatable<HotkeySpec>
{
    // Win32 RegisterHotKey modifier flags.
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint ModNoRepeat = 0x4000;

    private static readonly Dictionary<string, int> NamedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20,
        ["Enter"] = 0x0D,
        ["Return"] = 0x0D,
        ["Esc"] = 0x1B,
        ["Escape"] = 0x1B,
        ["Tab"] = 0x09,
        ["Backspace"] = 0x08,
        ["Insert"] = 0x2D,
        ["Delete"] = 0x2E,
        ["Home"] = 0x24,
        ["End"] = 0x23,
        ["PageUp"] = 0x21,
        ["PageDown"] = 0x22,
        ["Up"] = 0x26,
        ["Down"] = 0x28,
        ["Left"] = 0x25,
        ["Right"] = 0x27,
        ["Pause"] = 0x13,
        ["PrintScreen"] = 0x2C,
        ["CapsLock"] = 0x14,
        ["NumLock"] = 0x90,
        ["ScrollLock"] = 0x91,
        ["Minus"] = 0xBD,
        ["Plus"] = 0xBB,
        ["Comma"] = 0xBC,
        ["Period"] = 0xBE,
        ["Slash"] = 0xBF,
        ["Backslash"] = 0xDC,
        ["Semicolon"] = 0xBA,
        ["Quote"] = 0xDE,
        ["LeftBracket"] = 0xDB,
        ["RightBracket"] = 0xDD,
        ["Tilde"] = 0xC0,
    };

    private HotkeySpec(HotkeyModifiers modifiers, string keyName, int virtualKey)
    {
        Modifiers = modifiers;
        KeyName = keyName;
        VirtualKey = virtualKey;
    }

    public HotkeyModifiers Modifiers { get; }

    /// <summary>Canonical key name, e.g. <c>O</c>, <c>F9</c>, <c>PageUp</c>.</summary>
    public string KeyName { get; }

    public int VirtualKey { get; }

    /// <summary>Value to pass as <c>fsModifiers</c> to RegisterHotKey.</summary>
    public uint Win32Modifiers => ToWin32Modifiers(Modifiers);

    public static uint ToWin32Modifiers(HotkeyModifiers modifiers)
    {
        uint value = ModNoRepeat;
        if (modifiers.HasFlag(HotkeyModifiers.Alt))
        {
            value |= ModAlt;
        }

        if (modifiers.HasFlag(HotkeyModifiers.Control))
        {
            value |= ModControl;
        }

        if (modifiers.HasFlag(HotkeyModifiers.Shift))
        {
            value |= ModShift;
        }

        if (modifiers.HasFlag(HotkeyModifiers.Win))
        {
            value |= ModWin;
        }

        return value;
    }

    public static bool TryParse(string? text, out HotkeySpec? spec, out string error)
    {
        spec = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Hotkey is empty.";
            return false;
        }

        var parts = text.Split(new[] { '+' }, StringSplitOptions.None);
        if (parts.Length == 0)
        {
            error = "Hotkey is empty.";
            return false;
        }

        var modifiers = HotkeyModifiers.None;
        string? keyToken = null;

        foreach (var rawPart in parts)
        {
            var part = rawPart.Trim();
            if (part.Length == 0)
            {
                error = $"'{text}' contains an empty token. Use a form such as Ctrl+Alt+O.";
                return false;
            }

            switch (part.ToUpperInvariant())
            {
                case "CTRL":
                case "CONTROL":
                    if (modifiers.HasFlag(HotkeyModifiers.Control))
                    {
                        error = $"'{text}' repeats the Ctrl modifier.";
                        return false;
                    }

                    modifiers |= HotkeyModifiers.Control;
                    continue;
                case "ALT":
                    if (modifiers.HasFlag(HotkeyModifiers.Alt))
                    {
                        error = $"'{text}' repeats the Alt modifier.";
                        return false;
                    }

                    modifiers |= HotkeyModifiers.Alt;
                    continue;
                case "SHIFT":
                    if (modifiers.HasFlag(HotkeyModifiers.Shift))
                    {
                        error = $"'{text}' repeats the Shift modifier.";
                        return false;
                    }

                    modifiers |= HotkeyModifiers.Shift;
                    continue;
                case "WIN":
                case "WINDOWS":
                case "META":
                    if (modifiers.HasFlag(HotkeyModifiers.Win))
                    {
                        error = $"'{text}' repeats the Win modifier.";
                        return false;
                    }

                    modifiers |= HotkeyModifiers.Win;
                    continue;
            }

            if (keyToken is not null)
            {
                error = $"'{text}' names more than one key ('{keyToken}' and '{part}').";
                return false;
            }

            keyToken = part;
        }

        if (keyToken is null)
        {
            error = $"'{text}' has modifiers but no key. Add a key such as O or F9.";
            return false;
        }

        if (!TryResolveKey(keyToken, out var keyName, out var virtualKey))
        {
            error = $"'{keyToken}' is not a supported key name.";
            return false;
        }

        if (modifiers == HotkeyModifiers.None)
        {
            // A single unmodified key would swallow normal typing; require a modifier.
            error = $"'{text}' needs at least one modifier (Ctrl, Alt, Shift or Win).";
            return false;
        }

        spec = new HotkeySpec(modifiers, keyName, virtualKey);
        error = string.Empty;
        return true;
    }

    public static HotkeySpec Parse(string text)
    {
        if (!TryParse(text, out var spec, out var error))
        {
            throw new FormatException(error);
        }

        return spec!;
    }

    public static bool TryResolveKey(string token, out string keyName, out int virtualKey)
    {
        keyName = string.Empty;
        virtualKey = 0;

        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        var trimmed = token.Trim();

        if (trimmed.Length == 1)
        {
            var character = char.ToUpperInvariant(trimmed[0]);
            if (character is >= 'A' and <= 'Z')
            {
                keyName = character.ToString();
                virtualKey = character;
                return true;
            }

            if (character is >= '0' and <= '9')
            {
                keyName = character.ToString();
                virtualKey = character;
                return true;
            }
        }

        if (trimmed.Length is 2 or 3 &&
            (trimmed[0] is 'F' or 'f') &&
            int.TryParse(trimmed.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var functionNumber) &&
            functionNumber is >= 1 and <= 24)
        {
            keyName = "F" + functionNumber.ToString(CultureInfo.InvariantCulture);
            virtualKey = 0x70 + (functionNumber - 1);
            return true;
        }

        if (NamedKeys.TryGetValue(trimmed, out var namedVirtualKey))
        {
            foreach (var pair in NamedKeys)
            {
                if (pair.Value == namedVirtualKey &&
                    string.Equals(pair.Key, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    keyName = pair.Key;
                    virtualKey = namedVirtualKey;
                    return true;
                }
            }
        }

        return false;
    }

    public string ToDisplayString()
    {
        var builder = new StringBuilder();
        if (Modifiers.HasFlag(HotkeyModifiers.Control))
        {
            builder.Append("Ctrl+");
        }

        if (Modifiers.HasFlag(HotkeyModifiers.Alt))
        {
            builder.Append("Alt+");
        }

        if (Modifiers.HasFlag(HotkeyModifiers.Shift))
        {
            builder.Append("Shift+");
        }

        if (Modifiers.HasFlag(HotkeyModifiers.Win))
        {
            builder.Append("Win+");
        }

        builder.Append(KeyName);
        return builder.ToString();
    }

    public override string ToString() => ToDisplayString();

    public bool Equals(HotkeySpec? other) =>
        other is not null && Modifiers == other.Modifiers && VirtualKey == other.VirtualKey;

    public override bool Equals(object? obj) => obj is HotkeySpec other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Modifiers, VirtualKey);
}
