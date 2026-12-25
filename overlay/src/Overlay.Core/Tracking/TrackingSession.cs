using System;
using System.Collections.Generic;
using System.Globalization;

namespace OverlayAssistant.Core.Tracking;

/// <summary>What happened when a detection payload was added to a session.</summary>
public enum TrackingSessionAppend
{
    /// <summary>The payload was appended; existing ids are unaffected.</summary>
    Appended = 0,

    /// <summary>
    /// The session was full, so it was restarted with this payload. Ids restart at 1, which the
    /// caller must report instead of pretending the ids are continuous.
    /// </summary>
    Restarted = 1,
}

/// <summary>
/// The append-only list of ball-detection payloads handed to the tracker.
/// </summary>
/// <remarks>
/// <para>
/// The Python tracker is stateless per invocation: given the same payload sequence it produces the
/// same ids. A session therefore replays its whole prefix on every update, which keeps ids stable
/// across polls without duplicating any association logic in C#.
/// </para>
/// <para>
/// The price is a linear replay per frame, so the session is capped. When the cap is reached the
/// session restarts from the newest payload and <see cref="Append"/> reports
/// <see cref="TrackingSessionAppend.Restarted"/>; silently renumbering tracks would be worse than
/// saying so.
/// </para>
/// </remarks>
public sealed class TrackingSession
{
    public const int DefaultMaxPayloads = 120;

    private readonly List<string> _payloads = new();

    public TrackingSession(int maxPayloads = DefaultMaxPayloads)
    {
        if (maxPayloads < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxPayloads), maxPayloads, "A session keeps at least one payload.");
        }

        MaxPayloads = maxPayloads;
    }

    public int MaxPayloads { get; }

    public int Count => _payloads.Count;

    public bool IsEmpty => _payloads.Count == 0;

    public bool IsFull => _payloads.Count >= MaxPayloads;

    /// <summary>The payloads in capture order, oldest first.</summary>
    public IReadOnlyList<string> Payloads => _payloads.AsReadOnly();

    /// <summary>Adds one detection payload, restarting the session when it is full.</summary>
    public TrackingSessionAppend Append(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            throw new ArgumentException(
                "An empty detection payload cannot be tracked; a failed frame is reported, not stored.",
                nameof(payload));
        }

        if (IsFull)
        {
            _payloads.Clear();
            _payloads.Add(payload);
            return TrackingSessionAppend.Restarted;
        }

        _payloads.Add(payload);
        return TrackingSessionAppend.Appended;
    }

    /// <summary>Forgets every payload, so the next update starts numbering at 1 again.</summary>
    public void Reset() => _payloads.Clear();

    public string Describe() => string.Format(
        CultureInfo.InvariantCulture,
        "session: {0}/{1} payload(s){2}",
        Count,
        MaxPayloads,
        IsFull ? " (full: the next frame restarts the ids)" : string.Empty);
}
