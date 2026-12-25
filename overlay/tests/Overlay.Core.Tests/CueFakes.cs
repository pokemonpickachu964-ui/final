using System;
using System.Threading;
using System.Threading.Tasks;
using OverlayAssistant.Core.Cue;

namespace OverlayAssistant.Core.Tests;

/// <summary>
/// Sample cue-detector payloads.
/// </summary>
/// <remarks>
/// These are copies of what <c>tools/cue_detection.py</c> printed for rendered frames (a detected
/// cue with a stick, a clipped stick, two identical white balls, an empty table and the two failure
/// shapes), so the parser is tested against the real field names rather than an invented schema.
/// </remarks>
internal static class CuePayloads
{
    internal const string Detected = @"{
  ""status"": ""cue_detected"",
  ""found"": true,
  ""cue_ball_status"": ""detected"",
  ""stick_status"": ""detected"",
  ""association"": ""tip_at_ball"",
  ""cue_ball"": {
    ""cx"": 201.0, ""cy"": 240.6, ""r"": 7.56, ""confidence"": 0.9845,
    ""colour_family"": ""white"", ""classification"": ""cue_ball_candidate"",
    ""evidence"": {
      ""whiteness"": 1.0, ""brightness"": 1.0, ""uniformity"": 0.9374,
      ""size"": 0.9158, ""isolation"": 1.0, ""saturation"": 3.0, ""value"": 251.0
    }
  },
  ""runner_up"": null,
  ""stick"": {
    ""endpoints"": [[193.22, 231.76], [98.69, 137.84]],
    ""orientation_deg"": 44.81, ""length_px"": 133.25, ""width_px"": 3.0,
    ""confidence"": 0.8197, ""visible_fraction"": 0.9297,
    ""tip"": [193.22, 231.76], ""butt"": [98.69, 137.84],
    ""offset_from_cue_px"": 0.79, ""truncated"": false,
    ""classification"": ""stick_geometry_estimate""
  },
  ""ball_status"": ""balls_found"",
  ""ball_count"": 4,
  ""boundary"": [[51.0, 48.0], [589.0, 48.0], [589.0, 432.0], [51.0, 432.0]],
  ""table_status"": ""found"",
  ""table_confidence"": 0.8684,
  ""expected_radius"": 7.96,
  ""captured_at"": ""2026-12-25T10:00:00.000Z"",
  ""processed_at"": ""2026-12-25T12:07:03.774+00:00"",
  ""diagnostics"": {
    ""cue_reason"": ""one ball stands out as the cue ball"",
    ""stick_reason"": ""one stick-like structure dominates the frame"",
    ""overall_reason"": ""cue ball and stick agree""
  },
  ""error"": null
}";

    internal const string Partial = @"{
  ""status"": ""cue_detected"",
  ""found"": true,
  ""cue_ball_status"": ""detected"",
  ""stick_status"": ""partial"",
  ""association"": ""tip_at_ball"",
  ""cue_ball"": {
    ""cx"": 201.0, ""cy"": 240.6, ""r"": 7.56, ""confidence"": 0.9845,
    ""colour_family"": ""white"", ""classification"": ""cue_ball_candidate"",
    ""evidence"": {
      ""whiteness"": 1.0, ""brightness"": 1.0, ""uniformity"": 0.9374,
      ""size"": 0.9158, ""isolation"": 1.0, ""saturation"": 3.0, ""value"": 251.0
    }
  },
  ""runner_up"": null,
  ""stick"": {
    ""endpoints"": [[193.49, 232.23], [61.71, 100.97]],
    ""orientation_deg"": 44.89, ""length_px"": 186.0, ""width_px"": 3.0,
    ""confidence"": 0.8298, ""visible_fraction"": 1.0,
    ""tip"": [193.49, 232.23], ""butt"": [61.71, 100.97],
    ""offset_from_cue_px"": 0.63, ""truncated"": true,
    ""classification"": ""stick_geometry_estimate""
  },
  ""ball_status"": ""balls_found"",
  ""ball_count"": 4,
  ""table_status"": ""found"",
  ""table_confidence"": 0.8681,
  ""expected_radius"": 7.96,
  ""captured_at"": ""2026-12-25T10:00:00.000Z"",
  ""diagnostics"": {
    ""cue_reason"": ""one ball stands out as the cue ball"",
    ""stick_reason"": ""partial stick: the stick reaches the edge of the playable cloth"",
    ""overall_reason"": ""cue ball and stick agree""
  },
  ""error"": null
}";

    internal const string DetectedWithoutStick = @"{
  ""status"": ""cue_detected"",
  ""found"": true,
  ""cue_ball_status"": ""detected"",
  ""stick_status"": ""not_found"",
  ""association"": ""none"",
  ""cue_ball"": {
    ""cx"": 201.0, ""cy"": 240.6, ""r"": 7.56, ""confidence"": 0.9845,
    ""colour_family"": ""white"", ""classification"": ""cue_ball_candidate"",
    ""evidence"": { ""whiteness"": 1.0, ""brightness"": 1.0, ""uniformity"": 0.9, ""size"": 0.9, ""isolation"": 1.0, ""saturation"": 3.0, ""value"": 251.0 }
  },
  ""runner_up"": null,
  ""stick"": null,
  ""table_status"": ""found"",
  ""expected_radius"": 7.96,
  ""diagnostics"": {
    ""cue_reason"": ""one ball stands out as the cue ball"",
    ""stick_reason"": ""no straight, thin, stick-like structure was found"",
    ""overall_reason"": ""cue ball identified; no stick was visible in this frame""
  },
  ""error"": null
}";

    internal const string Ambiguous = @"{
  ""status"": ""ambiguous"",
  ""found"": false,
  ""cue_ball_status"": ""ambiguous"",
  ""stick_status"": ""detected"",
  ""association"": ""tip_at_ball"",
  ""cue_ball"": {
    ""cx"": 201.0, ""cy"": 240.6, ""r"": 7.56, ""confidence"": 0.9845,
    ""colour_family"": ""white"", ""classification"": ""cue_ball_candidate"",
    ""evidence"": { ""whiteness"": 1.0, ""brightness"": 1.0, ""uniformity"": 0.9374, ""size"": 0.9158, ""isolation"": 1.0, ""saturation"": 3.0, ""value"": 251.0 }
  },
  ""runner_up"": {
    ""cx"": 552.6, ""cy"": 71.4, ""r"": 7.8, ""confidence"": 0.9591,
    ""colour_family"": ""white"", ""classification"": ""cue_ball_candidate"",
    ""evidence"": { ""whiteness"": 1.0, ""brightness"": 1.0, ""uniformity"": 0.9341, ""size"": 0.966, ""isolation"": 0.6386, ""saturation"": 3.0, ""value"": 251.0 }
  },
  ""stick"": {
    ""endpoints"": [[193.22, 231.76], [98.69, 137.84]],
    ""orientation_deg"": 44.81, ""length_px"": 133.25, ""width_px"": 3.0,
    ""confidence"": 0.8197, ""visible_fraction"": 0.9297,
    ""tip"": [193.22, 231.76], ""butt"": [98.69, 137.84],
    ""offset_from_cue_px"": 0.79, ""truncated"": false
  },
  ""ball_status"": ""balls_found"",
  ""ball_count"": 4,
  ""table_status"": ""found"",
  ""expected_radius"": 7.96,
  ""diagnostics"": {
    ""cue_reason"": ""two balls score within 0.03 of each other (0.98 vs 0.96)"",
    ""stick_reason"": ""one stick-like structure dominates the frame"",
    ""overall_reason"": ""two balls score within 0.03 of each other (0.98 vs 0.96)""
  },
  ""error"": ""two balls score within 0.03 of each other (0.98 vs 0.96)""
}";

    internal const string NoCue = @"{
  ""status"": ""no_cue"",
  ""found"": false,
  ""cue_ball_status"": ""not_found"",
  ""stick_status"": ""not_found"",
  ""association"": ""none"",
  ""cue_ball"": null,
  ""runner_up"": null,
  ""stick"": null,
  ""ball_status"": ""no_balls"",
  ""ball_count"": 0,
  ""boundary"": [[51.0, 48.0], [589.0, 48.0], [589.0, 432.0], [51.0, 432.0]],
  ""table_status"": ""found"",
  ""table_confidence"": 0.87,
  ""expected_radius"": 7.96,
  ""diagnostics"": {
    ""cue_reason"": ""no ball was detected, so no cue ball can be ranked"",
    ""stick_reason"": ""no straight, thin, stick-like structure was found"",
    ""overall_reason"": ""no ball was detected, so no cue ball can be ranked""
  },
  ""error"": ""no ball was detected, so no cue ball can be ranked""
}";

    internal const string NoTable = @"{
  ""status"": ""no_table"",
  ""found"": false,
  ""cue_ball_status"": ""not_attempted"",
  ""stick_status"": ""not_attempted"",
  ""association"": ""none"",
  ""cue_ball"": null,
  ""runner_up"": null,
  ""stick"": null,
  ""ball_status"": ""no_table"",
  ""ball_count"": 0,
  ""boundary"": [],
  ""table_status"": ""not_found"",
  ""table_confidence"": 0.0,
  ""expected_radius"": 0.0,
  ""diagnostics"": {
    ""reason"": ""the playable surface was not found, so no cue evidence exists""
  },
  ""error"": null
}";

    internal const string ProcessingError = @"{
  ""status"": ""processing_error"",
  ""found"": false,
  ""cue_ball_status"": ""not_attempted"",
  ""stick_status"": ""not_attempted"",
  ""association"": ""none"",
  ""cue_ball"": null,
  ""runner_up"": null,
  ""stick"": null,
  ""ball_status"": ""invalid_input"",
  ""ball_count"": 0,
  ""boundary"": [],
  ""table_status"": """",
  ""table_confidence"": 0.0,
  ""expected_radius"": 0.0,
  ""diagnostics"": {
    ""reason"": ""the ball detector failed, so the cue was never examined"",
    ""ball_error"": ""boom""
  },
  ""error"": ""boom""
}";

    internal const string InvalidInput = @"{
  ""status"": ""invalid_input"",
  ""found"": false,
  ""cue_ball_status"": ""not_attempted"",
  ""stick_status"": ""not_attempted"",
  ""association"": ""none"",
  ""cue_ball"": null,
  ""runner_up"": null,
  ""stick"": null,
  ""ball_status"": """",
  ""ball_count"": 0,
  ""boundary"": [],
  ""table_status"": """",
  ""table_confidence"": 0.0,
  ""expected_radius"": 0.0,
  ""diagnostics"": {
    ""reason"": ""the image is too small (20x20); at least 32x32 is required""
  },
  ""error"": ""the image is too small (20x20); at least 32x32 is required""
}";
}

/// <summary>Cue-detector stub: returns a canned result and records calls.</summary>
internal sealed class FakeCueDetector : ICueDetectorClient
{
    private readonly Func<string, CueDetectionResult> _handler;

    internal FakeCueDetector(Func<string, CueDetectionResult> handler)
    {
        _handler = handler;
    }

    internal int DetectCalls { get; private set; }

    internal string? LastFramePath { get; private set; }

    internal DateTimeOffset LastCapturedAt { get; private set; }

    public Task<CueDetectionResult> DetectAsync(
        string framePath,
        DateTimeOffset capturedAt,
        CancellationToken cancellationToken)
    {
        DetectCalls++;
        LastFramePath = framePath;
        LastCapturedAt = capturedAt;
        return Task.FromResult(_handler(framePath));
    }
}
