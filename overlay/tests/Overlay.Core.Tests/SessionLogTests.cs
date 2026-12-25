using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using OverlayAssistant.Core.Events;
using OverlayAssistant.Core.Geometry;

namespace OverlayAssistant.Core.Tests;

/// <summary>
/// The bounded session log: what an entry keeps, the retention cap, and thread-safe appending.
/// </summary>
public static class SessionLogTests
{
    public static void Run()
    {
        Entries();
        Retention();
        Recording();
        ThreadSafety();
        Summary();
        Guards();
    }

    private static ShotEvent SampleEvent(
        int eventId = 1,
        ShotEventStatus status = ShotEventStatus.ShotLikely,
        string kind = "sudden_motion",
        double confidence = 0.78) => new(
        eventId,
        status,
        kind,
        confidence,
        startFrame: 3,
        endFrame: 9,
        steps: 6,
        tracks: new[]
        {
            new ShotEventTrack(1, "white", 6.7, 6.5, new PhysicalPoint(120, 110), new PhysicalPoint(180, 100)),
            new ShotEventTrack(2, "yellow", 6.0, 5.9, new PhysicalPoint(170, 110), new PhysicalPoint(120, 130)),
        },
        evidence: new Dictionary<string, string> { ["peak_speed_radii"] = "3.1" },
        reasons: new[] { "sudden_motion" },
        startedAt: new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero),
        endedAt: new DateTimeOffset(2026, 12, 25, 12, 0, 1, TimeSpan.Zero),
        cueScore: 1.0,
        stickBefore: true,
        stickAfter: false);

    private static ShotEventResult SampleResult() => ShotEventResult.Create(
        ShotEventStatus.ShotLikely,
        new[] { SampleEvent() },
        new ShotEventCounts
        {
            FramesReceived = 12,
            FramesUsed = 12,
            FramesFailed = 0,
            StepsMeasured = 11,
            EventCount = 1,
            ShotCount = 1,
        },
        new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 12, 25, 12, 0, 12, TimeSpan.Zero));

    private static void Entries()
    {
        var entry = SessionEntry.FromEvent(
            SampleEvent(), 0, new DateTimeOffset(2026, 12, 25, 12, 0, 13, TimeSpan.Zero));

        Check.Equal(SessionEntryKind.Event, entry.Kind, "an event entry is an event");
        Check.Equal("shot_likely", entry.Status, "the entry keeps the payload status");
        Check.Close(0.78, entry.Confidence, 0.0001, "the entry keeps the confidence");
        Check.Equal(1, entry.EventId, "the entry keeps the event id");
        Check.Equal(3, entry.StartFrame, "the entry keeps the start frame");
        Check.Equal(9, entry.EndFrame, "the entry keeps the end frame");
        Check.Equal(2, entry.Tracks.Count, "the entry keeps the tracks");
        Check.True(entry.Tracks[0].HasPositions, "positions are kept by default");
        Check.True(entry.CueScore is not null, "the cue score is kept");
        Check.True(entry.Summary.Contains("sudden_motion", StringComparison.Ordinal),
            "the summary names the kind");
        Check.True(entry.Summary.Contains("2 ball(s)", StringComparison.Ordinal),
            "the summary counts the balls");

        var stripped = SessionEntry.FromEvent(
            SampleEvent(), 0, DateTimeOffset.UtcNow, includePositions: false);
        Check.False(stripped.Tracks[0].HasPositions, "positions can be left out");
        Check.Equal(1, stripped.Tracks[0].TrackId, "the id survives without positions");

        var session = SessionEntry.FromResult(SampleResult(), 0, DateTimeOffset.UtcNow);
        Check.Equal(SessionEntryKind.Session, session.Kind, "the session entry is a session");
        Check.True(session.Summary.Contains("12", StringComparison.Ordinal),
            "the session summary reports the frames");

        var note = SessionEntry.Note(0, DateTimeOffset.UtcNow, "invalid_input", "bad config");
        Check.Equal(SessionEntryKind.Note, note.Kind, "a note is a note");
        Check.Equal("invalid_input", note.Status, "a note keeps its status");
    }

    private static void Retention()
    {
        var log = new SessionLog(new SessionLogOptions { MaxEntries = 3 });
        for (var index = 1; index <= 3; index++)
        {
            log.Append(SessionEntry.FromEvent(SampleEvent(eventId: index), 0, DateTimeOffset.UtcNow));
        }

        Check.Equal(3, log.Count, "the log fills up to the cap");
        Check.Equal(0L, log.DroppedEntries, "nothing is dropped below the cap");

        log.Append(SessionEntry.FromEvent(SampleEvent(eventId: 4), 0, DateTimeOffset.UtcNow));
        Check.Equal(3, log.Count, "the log stays at the cap");
        Check.Equal(1L, log.DroppedEntries, "the eviction is counted");
        Check.Equal(4, log.Recent().Last().EventId, "the newest entry is kept");
        Check.Equal(2, log.Recent().First().EventId, "the oldest entry is gone");
        Check.Equal(4L, log.Recent().Last().Sequence, "sequence numbers keep counting up");

        Check.Equal(2, log.Recent(2).Count, "the recent list can be limited");
        Check.Equal(0, log.Recent(0).Count, "a zero limit returns nothing");
        Check.Equal(3, log.Summary().Total, "the summary reports the retained entries");
        Check.True(log.Summary().Full, "the summary reports the cap");
    }

    private static void Recording()
    {
        var log = new SessionLog();
        var stored = log.Record(SampleResult());

        Check.Equal(2, stored, "the event and the session line are stored");
        var entries = log.Recent();
        Check.Equal(SessionEntryKind.Event, entries[0].Kind, "the event comes first");
        Check.Equal(SessionEntryKind.Session, entries[1].Kind, "the session line comes second");
        Check.Equal("1,2", string.Join(",", entries.Select(entry => entry.Sequence)),
            "sequences are assigned in order");

        var quiet = new SessionLog();
        quiet.Record(ShotEventResult.Create(ShotEventStatus.NoEvent, Array.Empty<ShotEvent>()));
        Check.Equal(1, quiet.Count, "a quiet session still records its own line");
        Check.Equal("no_event", quiet.Recent()[0].Status, "the quiet status is recorded");

        quiet.Clear();
        Check.Equal(0, quiet.Count, "clearing empties the history");
        Check.Equal(2L, quiet.Append(
            SessionEntry.Note(0, DateTimeOffset.UtcNow, "no_event", "after clear")).Sequence,
            "clearing does not renumber the log");
    }

    private static void ThreadSafety()
    {
        var log = new SessionLog(new SessionLogOptions { MaxEntries = 500 });

        Parallel.For(0, 4, worker =>
        {
            for (var index = 0; index < 25; index++)
            {
                log.Append(SessionEntry.FromEvent(
                    SampleEvent(eventId: (worker * 25) + index + 1), 0, DateTimeOffset.UtcNow));
            }
        });

        var sequences = log.Recent().Select(entry => entry.Sequence).ToArray();
        Check.Equal(100, log.Count, "every concurrent append is stored");
        Check.Equal(100, sequences.Distinct().Count(), "every sequence is unique");
        Check.Equal(100L, sequences.Max(), "the sequence counter was not lost");
        Check.Equal(0L, log.DroppedEntries, "nothing is dropped below the cap");
    }

    private static void Summary()
    {
        var log = new SessionLog(new SessionLogOptions { MaxEntries = 10, SummaryLimit = 2 });
        log.Append(SessionEntry.FromEvent(SampleEvent(), 0, DateTimeOffset.UtcNow));
        log.Append(SessionEntry.FromEvent(
            SampleEvent(eventId: 2, status: ShotEventStatus.MotionPossible, kind: "gradual"),
            0,
            DateTimeOffset.UtcNow));
        log.Note("invalid_input", "the detector could not run");

        var summary = log.Summary();
        Check.Equal(3, summary.Total, "the summary counts every entry");
        Check.Equal(1, summary.StatusCounts["shot_likely"], "shots are counted");
        Check.Equal(1, summary.StatusCounts["motion_possible"], "possible motion is counted");
        Check.Equal(2, summary.Recent.Count, "the recent list is bounded by the summary limit");
        Check.Equal("invalid_input", summary.Recent.Last().Status, "the newest entry is last");

        var described = log.Describe().Split(Environment.NewLine);
        Check.True(described.Length >= 2, "the description has a header and entries");
        Check.True(described[0].Contains("3/10", StringComparison.Ordinal),
            "the header reports the fill level");
    }

    private static void Guards()
    {
        Check.Throws<ArgumentException>(
            () => new SessionLog(new SessionLogOptions { MaxEntries = 0 }),
            "a log keeps at least one entry");
        Check.Throws<ArgumentException>(
            () => new SessionLog(new SessionLogOptions { SummaryLimit = -1 }),
            "a negative summary limit is refused");
        Check.Throws<ArgumentNullException>(
            () => new SessionLog().Append(null!),
            "a null entry is refused");
        Check.Throws<ArgumentException>(
            () => new SessionEntry(0, DateTimeOffset.UtcNow, SessionEntryKind.Event, string.Empty, "x"),
            "an entry needs a status");
        Check.Throws<ArgumentException>(
            () => new SessionEntry(0, DateTimeOffset.UtcNow, SessionEntryKind.Event, "shot_likely", " "),
            "an entry needs a summary");
        Check.Throws<ArgumentOutOfRangeException>(
            () => new SessionEntry(0, DateTimeOffset.UtcNow, SessionEntryKind.Event, "shot_likely", "x",
                confidence: 1.4),
            "confidence above 1 is refused");
        Check.Throws<ArgumentNullException>(
            () => new SessionLog().Record(null!),
            "a null result is refused");

        var log = new SessionLog();
        var fired = 0;
        log.Changed += () => fired++;
        log.Note("no_event", "a note");
        Check.Equal(1, fired, "appending raises Changed");

        var longText = new string('x', 400);
        var clipped = new SessionEntry(0, DateTimeOffset.UtcNow, SessionEntryKind.Note, "note", longText);
        Check.Equal(160, clipped.Summary.Length, "a long summary is clipped");
    }
}
