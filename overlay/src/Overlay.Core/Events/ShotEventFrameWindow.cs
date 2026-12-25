using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace OverlayAssistant.Core.Events;

/// <summary>One buffered frame: the tracker's payload and, when available, the cue payload.</summary>
public sealed class ShotEventFrame
{
    internal ShotEventFrame(
        int frameIndex,
        DateTimeOffset capturedAt,
        string trackingPayload,
        string? cuePayload)
    {
        FrameIndex = frameIndex;
        CapturedAt = capturedAt;
        TrackingPayload = trackingPayload;
        CuePayload = cuePayload;
    }

    public int FrameIndex { get; }

    public DateTimeOffset CapturedAt { get; }

    public string TrackingPayload { get; }

    public string? CuePayload { get; }

    public bool HasCue => !string.IsNullOrWhiteSpace(CuePayload);
}

/// <summary>
/// The bounded window of tracking (and cue) payloads handed to the detector.
/// </summary>
/// <remarks>
/// <para>
/// Shot detection needs a *sequence*, so the shell keeps the last few frames. The window is capped
/// and reports which frame left when it wraps, exactly like <c>TrackingSession</c> does for the
/// tracker: a silent renumbering would make an event's frame numbers meaningless.
/// </para>
/// <para>
/// A payload that is not a JSON object is refused here instead of being written to disk and
/// rejected later, and <see cref="ToJson"/> emits the <c>{"frames": [...]}</c> input the detector
/// documents. Nothing is written to a file by this class.
/// </para>
/// </remarks>
public sealed class ShotEventFrameWindow
{
    public const int DefaultMaxFrames = 24;

    private readonly List<ShotEventFrame> _frames = new();

    public ShotEventFrameWindow(int maxFrames = DefaultMaxFrames)
    {
        if (maxFrames < 2)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxFrames), maxFrames, "A window needs at least two frames to compare.");
        }

        MaxFrames = maxFrames;
    }

    public int MaxFrames { get; }

    public int Count => _frames.Count;

    public bool IsEmpty => _frames.Count == 0;

    public bool IsFull => _frames.Count >= MaxFrames;

    /// <summary>The buffered frames, oldest first.</summary>
    public IReadOnlyList<ShotEventFrame> Frames => _frames.AsReadOnly();

    /// <summary>How many frames were dropped from the front because the window was full.</summary>
    public int Evicted { get; private set; }

    /// <summary>
    /// Adds one frame. Returns false (and adds nothing) when the tracking payload is not a JSON
    /// object, so a broken frame is reported instead of poisoning the next analysis.
    /// </summary>
    public bool Append(
        int frameIndex,
        DateTimeOffset capturedAt,
        string? trackingPayload,
        string? cuePayload = null)
    {
        if (frameIndex < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(frameIndex), frameIndex, "Frame indices are non-negative.");
        }

        var tracking = Normalise(trackingPayload);
        if (tracking is null)
        {
            return false;
        }

        var cue = Normalise(cuePayload);

        if (IsFull)
        {
            _frames.RemoveAt(0);
            Evicted++;
        }

        _frames.Add(new ShotEventFrame(frameIndex, capturedAt, tracking, cue));
        return true;
    }

    public void Clear()
    {
        _frames.Clear();
        Evicted = 0;
    }

    /// <summary>The detector input: <c>{"frames": [{frame_index, timestamp, tracking, cue}]}</c>.</summary>
    public string ToJson()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("max_frames", MaxFrames);
            writer.WriteStartArray("frames");

            foreach (var frame in _frames)
            {
                writer.WriteStartObject();
                writer.WriteNumber("frame_index", frame.FrameIndex);
                writer.WriteString(
                    "timestamp",
                    frame.CapturedAt.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture));
                writer.WritePropertyName("tracking");
                writer.WriteRawValue(frame.TrackingPayload);
                if (frame.HasCue)
                {
                    writer.WritePropertyName("cue");
                    writer.WriteRawValue(frame.CuePayload!);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public string Describe() => string.Format(
        CultureInfo.InvariantCulture,
        "window: {0}/{1} frame(s){2}",
        Count,
        MaxFrames,
        Evicted > 0 ? $", {Evicted} evicted" : string.Empty);

    private static string? Normalise(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return payload!.Trim();
    }
}
