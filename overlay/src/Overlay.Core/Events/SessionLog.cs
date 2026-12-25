using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OverlayAssistant.Core.Events;

/// <summary>What one entry records.</summary>
public enum SessionEntryKind
{
    /// <summary>One detected event (a shot or possible motion).</summary>
    Event = 0,

    /// <summary>The analysed session itself: its status and how much input it used.</summary>
    Session = 1,

    /// <summary>A note the shell added (a configuration change, a failure to run).</summary>
    Note = 2,
}

/// <summary>One entry of the bounded session history.</summary>
/// <remarks>
/// An entry holds numbers and track ids only — never an image, a frame path or a screenshot. The
/// positions are the tracker's pixel coordinates and can be left out entirely at construction time,
/// which is why <see cref="ShotEventTrack.HasPositions"/> exists.
/// </remarks>
public sealed class SessionEntry
{
    private static readonly IReadOnlyDictionary<string, string> NoEvidence =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public SessionEntry(
        long sequence,
        DateTimeOffset recordedAt,
        SessionEntryKind kind,
        string status,
        string summary,
        double confidence = 0.0,
        int? eventId = null,
        DateTimeOffset? startedAt = null,
        DateTimeOffset? endedAt = null,
        int? startFrame = null,
        int? endFrame = null,
        IReadOnlyList<ShotEventTrack>? tracks = null,
        IReadOnlyDictionary<string, string>? evidence = null,
        double? cueScore = null)
    {
        if (sequence < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sequence), sequence, "A sequence is non-negative.");
        }

        if (string.IsNullOrWhiteSpace(status))
        {
            throw new ArgumentException("An entry needs a status.", nameof(status));
        }

        if (string.IsNullOrWhiteSpace(summary))
        {
            throw new ArgumentException("An entry needs a summary.", nameof(summary));
        }

        if (double.IsNaN(confidence) || confidence < 0.0 || confidence > 1.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(confidence), confidence, "Confidence must be in [0, 1].");
        }

        Sequence = sequence;
        RecordedAt = recordedAt;
        Kind = kind;
        Status = status;
        Summary = summary.Length > 160 ? summary.Substring(0, 159) + "\u2026" : summary;
        Confidence = confidence;
        EventId = eventId;
        StartedAt = startedAt;
        EndedAt = endedAt;
        StartFrame = startFrame;
        EndFrame = endFrame;
        Tracks = tracks ?? Array.Empty<ShotEventTrack>();
        Evidence = evidence ?? NoEvidence;
        CueScore = cueScore;
    }

    public long Sequence { get; }

    public DateTimeOffset RecordedAt { get; }

    public SessionEntryKind Kind { get; }

    public string Status { get; }

    public string Summary { get; }

    public double Confidence { get; }

    public int? EventId { get; }

    public DateTimeOffset? StartedAt { get; }

    public DateTimeOffset? EndedAt { get; }

    public int? StartFrame { get; }

    public int? EndFrame { get; }

    public IReadOnlyList<ShotEventTrack> Tracks { get; }

    public IReadOnlyDictionary<string, string> Evidence { get; }

    public double? CueScore { get; }

    /// <summary>The same entry with a different sequence number (the log assigns them).</summary>
    public SessionEntry WithSequence(long sequence) => new(
        sequence,
        RecordedAt,
        Kind,
        Status,
        Summary,
        Confidence,
        EventId,
        StartedAt,
        EndedAt,
        StartFrame,
        EndFrame,
        Tracks,
        Evidence,
        CueScore);

    /// <summary>An entry for one detected event.</summary>
    public static SessionEntry FromEvent(
        ShotEvent shot,
        long sequence,
        DateTimeOffset recordedAt,
        bool includePositions = true)
    {
        if (shot is null)
        {
            throw new ArgumentNullException(nameof(shot));
        }

        var tracks = includePositions
            ? shot.Tracks
            : shot.Tracks.Select(track => new ShotEventTrack(
                track.TrackId,
                track.ColourFamily,
                track.DisplacementRadii,
                track.RelativeRadii)).ToArray();

        var summary = string.Format(
            CultureInfo.InvariantCulture,
            "{0} ({1}): {2} ball(s), confidence {3:0.00}",
            shot.Status == ShotEventStatus.ShotLikely ? "shot" : "motion",
            shot.Kind,
            tracks.Count,
            shot.Confidence);

        return new SessionEntry(
            sequence,
            recordedAt,
            SessionEntryKind.Event,
            ShotEventResult.StatusToPayloadString(shot.Status),
            summary,
            shot.Confidence,
            shot.EventId,
            shot.StartedAt,
            shot.EndedAt,
            shot.StartFrame,
            shot.EndFrame,
            tracks,
            shot.Evidence,
            shot.CueScore);
    }

    /// <summary>The one-line entry describing the analysed session.</summary>
    public static SessionEntry FromResult(
        ShotEventResult result,
        long sequence,
        DateTimeOffset recordedAt)
    {
        if (result is null)
        {
            throw new ArgumentNullException(nameof(result));
        }

        var summary = string.Format(
            CultureInfo.InvariantCulture,
            "session {0}: {1} event(s), {2} shot(s), {3}",
            result.PayloadStatusString(),
            result.Events.Count,
            result.ShotCount,
            result.Counts.Describe());

        return new SessionEntry(
            sequence,
            recordedAt,
            SessionEntryKind.Session,
            result.PayloadStatusString(),
            summary,
            startedAt: result.StartedAt,
            endedAt: result.ProcessedAt);
    }

    public static SessionEntry Note(
        long sequence,
        DateTimeOffset recordedAt,
        string status,
        string summary) => new(sequence, recordedAt, SessionEntryKind.Note, status, summary);

    public string Describe() => string.Format(
        CultureInfo.InvariantCulture,
        "#{0} {1} {2}",
        Sequence,
        Kind.ToString().ToLowerInvariant(),
        Summary);
}

/// <summary>Retention and content settings of the session log.</summary>
public sealed class SessionLogOptions
{
    /// <summary>Entries kept; the oldest is evicted (and counted) beyond this.</summary>
    public int MaxEntries { get; init; } = 200;

    /// <summary>How many entries the summary repeats back for the panel.</summary>
    public int SummaryLimit { get; init; } = 8;

    /// <summary>Keeps the ball positions in the entries, or only the ids and distances.</summary>
    public bool IncludePositions { get; init; } = true;

    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (MaxEntries < 1)
        {
            problems.Add("The session log keeps at least one entry.");
        }

        if (SummaryLimit < 0)
        {
            problems.Add("The summary limit must not be negative.");
        }

        return problems;
    }
}

/// <summary>Counts and the newest entries, as the panel shows them.</summary>
public sealed class SessionLogSummary
{
    public SessionLogSummary(
        int total,
        IReadOnlyDictionary<string, int> statusCounts,
        IReadOnlyList<SessionEntry> recent,
        long dropped,
        int maxEntries)
    {
        Total = total;
        StatusCounts = statusCounts;
        Recent = recent;
        Dropped = dropped;
        MaxEntries = maxEntries;
    }

    public int Total { get; }

    public IReadOnlyDictionary<string, int> StatusCounts { get; }

    public IReadOnlyList<SessionEntry> Recent { get; }

    public long Dropped { get; }

    public int MaxEntries { get; }

    public bool Full => Total >= MaxEntries;

    public string Describe() => string.Format(
        CultureInfo.InvariantCulture,
        "{0}/{1} entr{2}{3}",
        Total,
        MaxEntries,
        Total == 1 ? "y" : "ies",
        Dropped > 0 ? $", {Dropped} evicted" : string.Empty);
}

/// <summary>
/// The bounded, thread-safe session history the overlay displays.
/// </summary>
/// <remarks>
/// <para>
/// Appending is a list operation under a lock and touches no disk, no image and no file: the panel
/// reads <see cref="Summary"/> on the UI thread while detection runs on a worker, which is why every
/// member is guarded. Retention is a hard cap; every eviction is counted in
/// <see cref="DroppedEntries"/> so a shortened history is never presented as a complete one.
/// </para>
/// <para>
/// Nothing here stores pixels. The durable, file-backed log is the Python
/// <c>tools/session_log.py</c>; this is the in-memory window the overlay can render, and it is
/// rebuilt on every launch by design.
/// </para>
/// </remarks>
public sealed class SessionLog
{
    private readonly object _gate = new();
    private readonly List<SessionEntry> _entries = new();
    private readonly SessionLogOptions _options;
    private long _nextSequence = 1;
    private long _dropped;

    public SessionLog(SessionLogOptions? options = null)
    {
        _options = options ?? new SessionLogOptions();
        var problems = _options.Validate();
        if (problems.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", problems), nameof(options));
        }
    }

    /// <summary>Raised after an entry is stored, so a view can refresh itself.</summary>
    public event Action? Changed;

    public SessionLogOptions Options => _options;

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    public long DroppedEntries
    {
        get
        {
            lock (_gate)
            {
                return _dropped;
            }
        }
    }

    /// <summary>Stores one entry, assigning it the next sequence number.</summary>
    /// <returns>The stored entry (with its final sequence number).</returns>
    public SessionEntry Append(SessionEntry entry)
    {
        if (entry is null)
        {
            throw new ArgumentNullException(nameof(entry));
        }

        SessionEntry stored;
        lock (_gate)
        {
            stored = entry.WithSequence(_nextSequence++);
            if (_entries.Count >= _options.MaxEntries)
            {
                _entries.RemoveAt(0);
                _dropped++;
            }

            _entries.Add(stored);
        }

        Changed?.Invoke();
        return stored;
    }

    /// <summary>Records every event of a result plus the session line; returns how many were stored.</summary>
    public int Record(ShotEventResult result)
    {
        if (result is null)
        {
            throw new ArgumentNullException(nameof(result));
        }

        var now = DateTimeOffset.UtcNow;
        var stored = 0;
        foreach (var shot in result.Events)
        {
            Append(SessionEntry.FromEvent(shot, 0, now, _options.IncludePositions));
            stored++;
        }

        Append(SessionEntry.FromResult(result, 0, now));
        return stored + 1;
    }

    /// <summary>Adds a note (a failure to run, a configuration change).</summary>
    public SessionEntry Note(string status, string summary) =>
        Append(SessionEntry.Note(0, DateTimeOffset.UtcNow, status, summary));

    /// <summary>The newest entries, oldest first.</summary>
    public IReadOnlyList<SessionEntry> Recent(int? limit = null)
    {
        lock (_gate)
        {
            var take = limit ?? _entries.Count;
            if (take <= 0)
            {
                return Array.Empty<SessionEntry>();
            }

            var start = Math.Max(0, _entries.Count - take);
            return _entries.Skip(start).ToArray();
        }
    }

    public SessionLogSummary Summary()
    {
        lock (_gate)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var entry in _entries)
            {
                counts[entry.Status] = counts.TryGetValue(entry.Status, out var seen) ? seen + 1 : 1;
            }

            var recent = _options.SummaryLimit <= 0
                ? Array.Empty<SessionEntry>()
                : _entries.Skip(Math.Max(0, _entries.Count - _options.SummaryLimit)).ToArray();

            return new SessionLogSummary(
                _entries.Count,
                counts,
                recent,
                _dropped,
                _options.MaxEntries);
        }
    }

    /// <summary>Forgets every entry; the sequence numbers keep counting up.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
        }

        Changed?.Invoke();
    }

    /// <summary>One panel-ready line: the total and the newest few summaries.</summary>
    public string Describe()
    {
        var summary = Summary();
        var lines = new List<string> { summary.Describe() };
        foreach (var entry in summary.Recent)
        {
            lines.Add(entry.Describe());
        }

        return string.Join(Environment.NewLine, lines);
    }
}
