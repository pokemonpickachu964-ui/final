using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OverlayAssistant.Core.Tracking;

namespace OverlayAssistant.Core.Tests;

/// <summary>Ball-detector stub: returns a canned result and records calls.</summary>
internal sealed class FakeBallDetector : IBallDetectorClient
{
    private readonly Func<string, BallDetectionResult> _handler;

    internal FakeBallDetector(Func<string, BallDetectionResult> handler)
    {
        _handler = handler;
    }

    internal int DetectCalls { get; private set; }

    internal string? LastFramePath { get; private set; }

    public Task<BallDetectionResult> DetectAsync(
        string framePath,
        DateTimeOffset capturedAt,
        CancellationToken cancellationToken)
    {
        DetectCalls++;
        LastFramePath = framePath;
        return Task.FromResult(_handler(framePath));
    }
}

/// <summary>Tracker stub: returns a canned result and records the payloads it was given.</summary>
internal sealed class FakeBallTracker : IBallTrackerClient
{
    private readonly Func<IReadOnlyList<string>, BallTrackingResult> _handler;

    internal FakeBallTracker(Func<IReadOnlyList<string>, BallTrackingResult> handler)
    {
        _handler = handler;
    }

    internal int Calls { get; private set; }

    internal IReadOnlyList<string> LastPayloads { get; private set; } = Array.Empty<string>();

    public Task<BallTrackingResult> TrackAsync(
        IReadOnlyList<string> payloads,
        CancellationToken cancellationToken)
    {
        Calls++;
        LastPayloads = payloads;
        return Task.FromResult(_handler(payloads));
    }
}

/// <summary>
/// Sample payloads copied from the real tools' JSON shapes, so the parsers are tested against
/// what <c>tools/ball_detection.py</c> and <c>tools/ball_tracking.py</c> actually print.
/// </summary>
internal static class BallPayloads
{
    internal const string TwoBalls = @"{
  ""status"": ""balls_found"", ""found"": true, ""count"": 2,
  ""balls"": [
    { ""cx"": 293.4, ""cy"": 240.6, ""r"": 7.8, ""confidence"": 0.9302,
      ""colour_family"": ""white"", ""classification"": ""colour_family_only"",
      ""sources"": [""bright"", ""hough""], ""metrics"": { ""shape"": 0.8 } },
    { ""cx"": 325.0, ""cy"": 240.0, ""r"": 9.06, ""confidence"": 0.7625,
      ""colour_family"": ""red"", ""classification"": ""colour_family_only"",
      ""sources"": [""saturated""], ""metrics"": { ""shape"": 0.9122 } }
  ],
  ""boundary"": [[51.0, 48.0], [589.0, 48.0], [589.0, 432.0], [51.0, 432.0]],
  ""table_status"": ""found"", ""table_confidence"": 0.8704,
  ""expected_radius"": 7.96,
  ""captured_at"": ""2026-12-25T11:50:43.104+00:00"",
  ""processed_at"": ""2026-12-25T11:50:43.229+00:00"",
  ""diagnostics"": {
    ""raw_candidates"": 3,
    ""region_area_frac"": 0.6576,
    ""notes"": [""hough produced 1 circle(s)"", ""saturated cue produced 1 candidate(s)""]
  },
  ""error"": null
}";

    internal const string NoBalls = @"{
  ""status"": ""no_balls"", ""found"": false, ""count"": 0, ""balls"": [],
  ""boundary"": [[51.0, 48.0], [589.0, 48.0], [589.0, 432.0], [51.0, 432.0]],
  ""table_status"": ""found"", ""table_confidence"": 0.8766,
  ""captured_at"": ""2026-12-25T11:51:00.000+00:00"",
  ""processed_at"": ""2026-12-25T11:51:00.120+00:00"",
  ""diagnostics"": { ""raw_candidates"": 0 },
  ""error"": ""no ball passed the shape, size, contrast and colour checks""
}";

    internal const string NoTable = @"{
  ""status"": ""no_table"", ""found"": false, ""count"": 0, ""balls"": [],
  ""boundary"": [], ""table_status"": ""not_found"", ""table_confidence"": 0.0,
  ""captured_at"": ""2026-12-25T11:51:10.000+00:00"",
  ""processed_at"": ""2026-12-25T11:51:10.090+00:00"",
  ""diagnostics"": { ""reason"": ""the playable region was not found"" },
  ""error"": null
}";

    internal const string InvalidInput = @"{
  ""status"": ""invalid_input"", ""found"": false, ""count"": 0, ""balls"": [],
  ""boundary"": [], ""table_status"": """", ""table_confidence"": 0.0,
  ""processed_at"": ""2026-12-25T11:51:20.000+00:00"",
  ""diagnostics"": { ""reason"": ""the image is too small"" },
  ""error"": ""the image is too small to detect balls""
}";

    internal const string ProcessingError = @"{
  ""status"": ""processing_error"", ""found"": false, ""count"": 0, ""balls"": [],
  ""boundary"": [], ""table_confidence"": 0.0,
  ""processed_at"": ""2026-12-25T11:51:30.000+00:00"",
  ""diagnostics"": {},
  ""error"": ""the ball detector raised an unexpected error""
}";

    internal const string Tracked = @"{
  ""frames"": [ { ""status"": ""tracked"" } ],
  ""final"": {
    ""status"": ""tracked"", ""frame_index"": 3,
    ""timestamp"": ""2026-12-25T11:52:00.500+00:00"",
    ""tracks"": [
      { ""track_id"": 1, ""cx"": 100.0, ""cy"": 120.0, ""r"": 8.0, ""state"": ""active"",
        ""confidence"": 0.81, ""colour_family"": ""white"", ""hits"": 5, ""misses"": 0,
        ""age"": 5, ""observed"": true, ""velocity"": [2.5, 0.0] },
      { ""track_id"": 2, ""cx"": 220.0, ""cy"": 130.0, ""r"": 8.5, ""state"": ""tentative"",
        ""confidence"": 0.6, ""colour_family"": ""red"", ""hits"": 1, ""misses"": 0,
        ""age"": 1, ""observed"": true, ""velocity"": [0.0, 0.0] }
    ],
    ""counts"": { ""tracks"": 2, ""active"": 1, ""tentative"": 1, ""lost"": 0,
                  ""matched"": 2, ""new"": 1, ""removed"": 0 },
    ""region_shift"": [4.5, -2.0],
    ""diagnostics"": { ""observations"": 2, ""gate_px"": 20.0 }
  },
  ""detections"": []
}";

    internal const string NoTracks = @"{
  ""frames"": [ { ""status"": ""no_tracks"" } ],
  ""final"": {
    ""status"": ""no_tracks"", ""frame_index"": 4,
    ""timestamp"": ""2026-12-25T11:52:01.000+00:00"",
    ""tracks"": [],
    ""counts"": { ""tracks"": 0, ""active"": 0, ""tentative"": 0, ""lost"": 0,
                  ""matched"": 0, ""new"": 0, ""removed"": 0 },
    ""region_shift"": [0.0, 0.0],
    ""diagnostics"": { ""observations"": 0 }
  },
  ""detections"": []
}";

    internal const string DetectionFailed = @"{
  ""frames"": [ { ""status"": ""detection_failed"" } ],
  ""final"": {
    ""status"": ""detection_failed"", ""frame_index"": 2,
    ""timestamp"": ""2026-12-25T11:52:02.000+00:00"",
    ""tracks"": [
      { ""track_id"": 7, ""cx"": 300.0, ""cy"": 200.0, ""r"": 9.0, ""state"": ""active"",
        ""confidence"": 0.7, ""colour_family"": ""white"", ""hits"": 4, ""misses"": 0,
        ""age"": 6, ""observed"": false, ""velocity"": [0.0, 0.0] }
    ],
    ""region_shift"": [0.0, 0.0],
    ""diagnostics"": { ""reason"": ""detection reported 'processing_error'; tracks are kept unverified"",
                       ""detection_status"": ""processing_error"" }
  },
  ""detections"": []
}";

    internal const string InvalidInputFinal = @"{
  ""final"": {
    ""status"": ""invalid_input"", ""tracks"": [],
    ""diagnostics"": { ""reason"": ""the detection payload is not valid JSON"" }
  }
}";

    internal const string TrackedWithoutTracks = @"{
  ""final"": { ""status"": ""tracked"", ""tracks"": [], ""counts"": { ""tracks"": 0 } }
}";

    internal const string NoTracksWithTracks = @"{
  ""final"": {
    ""status"": ""no_tracks"",
    ""tracks"": [ { ""track_id"": 1, ""cx"": 1.0, ""cy"": 2.0, ""r"": 3.0, ""state"": ""active"" } ]
  }
}";

    internal const string FailureWithoutReason = @"{
  ""final"": { ""status"": ""detection_failed"", ""tracks"": [], ""diagnostics"": {} }
}";

    internal const string DuplicateTrackIds = @"{
  ""final"": {
    ""status"": ""tracked"",
    ""tracks"": [
      { ""track_id"": 4, ""cx"": 1.0, ""cy"": 2.0, ""r"": 3.0, ""state"": ""active"" },
      { ""track_id"": 4, ""cx"": 5.0, ""cy"": 6.0, ""r"": 3.0, ""state"": ""active"" }
    ]
  }
}";

    internal const string UnknownState = @"{
  ""final"": {
    ""status"": ""tracked"",
    ""tracks"": [ { ""track_id"": 1, ""cx"": 1.0, ""cy"": 2.0, ""r"": 3.0, ""state"": ""zombie"" } ]
  }
}";

    internal const string NegativeRadius = @"{
  ""final"": {
    ""status"": ""tracked"",
    ""tracks"": [ { ""track_id"": 1, ""cx"": 1.0, ""cy"": 2.0, ""r"": -3.0, ""state"": ""active"" } ]
  }
}";

    internal const string CountMismatch = @"{
  ""final"": {
    ""status"": ""tracked"", ""counts"": { ""tracks"": 5 },
    ""tracks"": [ { ""track_id"": 1, ""cx"": 1.0, ""cy"": 2.0, ""r"": 3.0, ""state"": ""active"" } ]
  }
}";

    internal const string BadRegionShift = @"{
  ""final"": {
    ""status"": ""no_tracks"", ""tracks"": [], ""region_shift"": [1.0]
  }
}";
}
