using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace OverlayAssistant.Core.Tracking;

/// <summary>
/// Flattens the <c>diagnostics</c> object of a detector or tracker payload into readable notes
/// for the control panel and the log.
/// </summary>
/// <remarks>
/// Diagnostics are never rendered on the overlay and never change a status: they exist so a
/// failure can be explained without reading the JSON by hand.
/// </remarks>
internal static class PayloadNotes
{
    internal static IReadOnlyDictionary<string, string> ReadDiagnostics(JsonElement root)
    {
        var notes = new Dictionary<string, string>(StringComparer.Ordinal);

        if (!root.TryGetProperty("diagnostics", out var element) ||
            element.ValueKind != JsonValueKind.Object)
        {
            return notes;
        }

        foreach (var property in element.EnumerateObject())
        {
            notes[property.Name] = Describe(property.Value);
        }

        return notes;
    }

    internal static string? ReadString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var value = element.GetString();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    internal static DateTimeOffset? ReadTimestamp(JsonElement root, string name)
    {
        var raw = ReadString(root, name);
        if (raw is null)
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            raw,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var parsed)
            ? parsed
            : null;
    }

    internal static bool TryReadNumber(JsonElement owner, string name, out double value)
    {
        value = 0.0;
        return owner.ValueKind == JsonValueKind.Object &&
               owner.TryGetProperty(name, out var element) &&
               TryReadNumber(element, out value);
    }

    internal static bool TryReadNumber(JsonElement element, out double value)
    {
        value = 0.0;
        return element.ValueKind == JsonValueKind.Number &&
               element.TryGetDouble(out value) &&
               double.IsFinite(value);
    }

    internal static bool TryReadInteger(JsonElement owner, string name, out int value)
    {
        value = 0;
        return owner.ValueKind == JsonValueKind.Object &&
               owner.TryGetProperty(name, out var element) &&
               element.ValueKind == JsonValueKind.Number &&
               element.TryGetInt32(out value);
    }

    internal static bool TryReadBool(JsonElement owner, string name, out bool value)
    {
        value = false;
        if (owner.ValueKind != JsonValueKind.Object ||
            !owner.TryGetProperty(name, out var element))
        {
            return false;
        }

        if (element.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            value = element.GetBoolean();
            return true;
        }

        return false;
    }

    private static string Describe(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Number => element.GetDouble().ToString("0.###", CultureInfo.InvariantCulture),
        JsonValueKind.String => element.GetString() ?? string.Empty,
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Array => string.Join("; ", DescribeArray(element)),
        _ => element.GetRawText(),
    };

    private static IEnumerable<string> DescribeArray(JsonElement array)
    {
        foreach (var entry in array.EnumerateArray())
        {
            yield return entry.ValueKind switch
            {
                JsonValueKind.String => entry.GetString() ?? string.Empty,
                JsonValueKind.Number => entry.GetDouble().ToString("0.###", CultureInfo.InvariantCulture),
                _ => entry.GetRawText(),
            };
        }
    }
}
