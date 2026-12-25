namespace OverlayAssistant.Core.Tests;

/// <summary>
/// Payloads captured verbatim from <c>tools/shot_events.py</c> (2026-12-25), with two ball tracks
/// each so they stay readable. They are the parser's contract: the shapes here are the shapes the
/// client has to accept, and the numbers are the ones the detector actually produced for the
/// synthetic scenarios in <c>tests/shot_scene.py</c>.
/// </summary>
internal static class EventPayloads
{
    internal const string ShotLikely = @"{
 ""status"": ""shot_likely"",
 ""found"": true,
 ""uncertain"": false,
 ""events"": [
  {
   ""event_id"": 1,
   ""status"": ""shot_likely"",
   ""kind"": ""sudden_motion"",
   ""confidence"": 0.7477,
   ""started_at"": ""2026-12-25T12:00:00.400+00:00"",
   ""ended_at"": ""2026-12-25T12:00:01.100+00:00"",
   ""start_frame"": 3,
   ""end_frame"": 11,
   ""steps"": 8,
   ""tracks"": [
    {
     ""track_id"": 4,
     ""colour_family"": ""red"",
     ""from"": [
      145.0,
      150.0
     ],
     ""to"": [
      9.0,
      94.0
     ],
     ""displacement_px"": 18.38,
     ""displacement_radii"": 16.342,
     ""relative_radii"": 21.7051
    },
    {
     ""track_id"": 2,
     ""colour_family"": ""yellow"",
     ""from"": [
      170.0,
      110.0
     ],
     ""to"": [
      66.0,
      158.0
     ],
     ""displacement_px"": 14.32,
     ""displacement_radii"": 12.727,
     ""relative_radii"": 19.3167
    }
   ],
   ""cue"": null,
   ""evidence"": {
    ""kind"": ""sudden_motion"",
    ""peak_speed_radii"": 1.7467,
    ""peak_suddenness"": 37.5763,
    ""peak_global_radii"": 0.8259,
    ""moving_balls_max"": 8,
    ""moved_tracks"": 8,
    ""max_displacement_radii"": 21.7051,
    ""dropped_frames"": 0
   },
   ""reasons"": [
    ""already_moving"",
    ""short_burst"",
    ""sudden_motion""
   ],
   ""ended_by_failure"": false,
   ""complete"": true
  }
 ],
 ""counts"": {
  ""events"": 1,
  ""shots"": 1,
  ""frames_received"": 12,
  ""frames_used"": 12,
  ""frames_failed"": 0,
  ""steps_measured"": 11,
  ""steps_skipped"": 0,
  ""dropped_frames"": 0
 },
 ""started_at"": ""2026-12-25T12:00:00.000+00:00"",
 ""config"": {
  ""min_frames"": 4
 },
 ""diagnostics"": {
  ""cue_used"": false,
  ""reasons"": [
   ""already_moving"",
   ""short_burst"",
   ""sudden_motion""
  ],
  ""last_frame_index"": 11
 },
 ""error"": null
}";

    internal const string MotionPossible = @"{
 ""status"": ""motion_possible"",
 ""found"": false,
 ""uncertain"": true,
 ""events"": [
  {
   ""event_id"": 1,
   ""status"": ""motion_possible"",
   ""kind"": ""gradual"",
   ""confidence"": 0.6429,
   ""started_at"": ""2026-12-25T12:00:00.600+00:00"",
   ""ended_at"": ""2026-12-25T12:00:01.500+00:00"",
   ""start_frame"": 5,
   ""end_frame"": 15,
   ""steps"": 10,
   ""tracks"": [
    {
     ""track_id"": 1,
     ""colour_family"": ""white"",
     ""from"": [
      131.23,
      114.77
     ],
     ""to"": [
      322.54,
      195.97
     ],
     ""displacement_px"": 6.25,
     ""displacement_radii"": 23.0921,
     ""relative_radii"": 27.449
    },
    {
     ""track_id"": 8,
     ""colour_family"": ""maroon"",
     ""from"": [
      207.83,
      189.15
     ],
     ""to"": [
      0.51,
      174.65
     ],
     ""displacement_px"": 6.26,
     ""displacement_radii"": 23.0918,
     ""relative_radii"": 25.029
    }
   ],
   ""cue"": null,
   ""evidence"": {
    ""kind"": ""gradual"",
    ""peak_speed_radii"": 3.1376,
    ""peak_suddenness"": 2.2117,
    ""peak_global_radii"": 3.7823,
    ""moving_balls_max"": 8,
    ""moved_tracks"": 8,
    ""max_displacement_radii"": 27.449,
    ""dropped_frames"": 0
   },
   ""reasons"": [
    ""gradual"",
    ""weak_onset""
   ],
   ""ended_by_failure"": false,
   ""complete"": true
  }
 ],
 ""counts"": {
  ""events"": 1,
  ""shots"": 0,
  ""frames_received"": 16,
  ""frames_used"": 16,
  ""frames_failed"": 0,
  ""steps_measured"": 15,
  ""steps_skipped"": 0,
  ""dropped_frames"": 0
 },
 ""started_at"": ""2026-12-25T12:00:00.000+00:00"",
 ""config"": {
  ""min_frames"": 4
 },
 ""diagnostics"": {
  ""cue_used"": false,
  ""reasons"": [
   ""gradual"",
   ""weak_onset""
  ],
  ""last_frame_index"": 15
 },
 ""error"": null
}";

    internal const string NoEvent = @"{
 ""status"": ""no_event"",
 ""found"": false,
 ""uncertain"": false,
 ""events"": [],
 ""counts"": {
  ""events"": 0,
  ""shots"": 0,
  ""frames_received"": 8,
  ""frames_used"": 8,
  ""frames_failed"": 0,
  ""steps_measured"": 7,
  ""steps_skipped"": 0,
  ""dropped_frames"": 0
 },
 ""started_at"": ""2026-12-25T12:00:00.000+00:00"",
 ""config"": {
  ""min_frames"": 4
 },
 ""diagnostics"": {
  ""cue_used"": false,
  ""reasons"": [],
  ""last_frame_index"": 7
 },
 ""error"": null
}";

    internal const string InsufficientData = @"{
 ""status"": ""insufficient_data"",
 ""found"": false,
 ""uncertain"": true,
 ""events"": [],
 ""counts"": {
  ""events"": 0,
  ""shots"": 0,
  ""frames_received"": 3,
  ""frames_used"": 3,
  ""frames_failed"": 0,
  ""steps_measured"": 2,
  ""steps_skipped"": 0,
  ""dropped_frames"": 0
 },
 ""started_at"": ""2026-12-25T12:00:00.000+00:00"",
 ""config"": {
  ""min_frames"": 4
 },
 ""diagnostics"": {
  ""cue_used"": false,
  ""reasons"": [],
  ""last_frame_index"": 2
 },
 ""error"": null
}";

    internal const string ProcessingError = @"{
 ""status"": ""processing_error"",
 ""found"": false,
 ""uncertain"": false,
 ""events"": [],
 ""counts"": {
  ""events"": 0,
  ""shots"": 0,
  ""frames_received"": 12,
  ""frames_used"": 0,
  ""frames_failed"": 12,
  ""steps_measured"": 0,
  ""steps_skipped"": 0,
  ""dropped_frames"": 0
 },
 ""started_at"": ""2026-12-25T12:00:00.000+00:00"",
 ""config"": {
  ""min_frames"": 4
 },
 ""diagnostics"": {
  ""failure_frames"": 12,
  ""last_failure_status"": ""processing_error"",
  ""consecutive_failures"": 12,
  ""cue_used"": false,
  ""reasons"": [],
  ""last_frame_index"": null
 },
 ""error"": ""the tracking stage failed, so no event could be decided""
}";

    internal const string InvalidInput = @"{
 ""status"": ""invalid_input"",
 ""found"": false,
 ""uncertain"": false,
 ""events"": [],
 ""counts"": {
  ""events"": 0,
  ""shots"": 0,
  ""frames_received"": 1,
  ""frames_used"": 0,
  ""frames_failed"": 0,
  ""steps_measured"": 0,
  ""steps_skipped"": 0,
  ""dropped_frames"": 0
 },
 ""started_at"": """",
 ""config"": {
  ""min_frames"": 4
 },
 ""diagnostics"": {
  ""reasons"": [
   ""frame 0: the frame is not a JSON object""
  ]
 },
 ""error"": ""frame 0: the frame is not a JSON object""
}";
}
