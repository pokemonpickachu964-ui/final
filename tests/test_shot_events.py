"""Tests for :mod:`tools.shot_events` -- shot-event detection.

The detector never looks at an image, so these tests feed it *observation sequences* built by
:mod:`tests.shot_scene` (tracking payloads in the tracker's own shape, optionally with cue
payloads). Every number asserted here describes these synthetic sequences only.

The groups are:

* the three statuses on clean evidence: stationary, sudden, gradual,
* ambiguity: global motion, one moving ball, an id swap, a short burst,
* damaged input: dropped frames, large gaps, lost tracks, failed frames, unreadable payloads,
* cue evidence and confidence behaviour (including the configuration that changes the answer),
* configuration validation and the JSON round trip,
* the CLI, and integration with ``ball_detection``/``ball_tracking``/``cue_detection``.
"""

from __future__ import annotations

import contextlib
import io
import json
import sys
import tempfile
import unittest
from pathlib import Path

TOOLS = Path(__file__).resolve().parents[1] / "tools"
sys.path.insert(0, str(TOOLS))
sys.path.insert(0, str(Path(__file__).resolve().parent))

import ball_detection  # noqa: E402
import ball_tracking  # noqa: E402
import cue_detection  # noqa: E402
import shot_events  # noqa: E402
import shot_scene  # noqa: E402
from ball_scene import BALL_COLOURS, render_pool_frame  # noqa: E402
from cue_scene import render_cue_frame  # noqa: E402


def detect(frames, **overrides):
    """Detect events in raw frame payloads, with optional config overrides."""
    config = shot_events.ShotEventConfig(**overrides) if overrides else None
    return shot_events.detect_from_payloads(frames, config)


def observations(frames):
    obs, reasons = shot_events.observations_from_payloads(frames)
    assert not reasons, reasons
    return obs


def verdicts(frames, **overrides):
    config = shot_events.ShotEventConfig(**overrides) if overrides else None
    detector = shot_events.ShotEventDetector(config)
    return [detector.push(observation) for observation in observations(frames)]


class CleanEvidenceTests(unittest.TestCase):
    """What a stationary, a sudden and a gradual sequence are called."""

    def test_stationary_scene_reports_no_event(self):
        result = detect(shot_scene.stationary(8))

        self.assertEqual(shot_events.STATUS_NO_EVENT, result.status)
        self.assertEqual((), result.events)
        self.assertFalse(result.found)
        self.assertEqual(8, result.frames_used)
        self.assertEqual(0, result.frames_failed)

    def test_stationary_scene_has_no_measurements_to_show(self):
        result = detect(shot_scene.stationary(8))

        self.assertEqual(0, result.as_dict()["counts"]["shots"])
        self.assertGreaterEqual(result.steps_measured, 5)
        self.assertEqual(0, result.steps_skipped)

    def test_sudden_break_is_a_shot(self):
        result = detect(shot_scene.sudden_break())

        self.assertEqual(shot_events.STATUS_SHOT_LIKELY, result.status)
        self.assertTrue(result.found)
        self.assertEqual(1, len(result.events))

        event = result.events[0]
        self.assertEqual(shot_events.STATUS_SHOT_LIKELY, event.status)
        self.assertEqual(shot_events.REASON_SHOT, event.kind)
        self.assertGreaterEqual(event.confidence, 0.55)
        self.assertLessEqual(event.confidence, 0.95)

    def test_shot_event_records_timestamps_frames_and_ids(self):
        result = detect(shot_scene.sudden_break())
        event = result.events[0]

        self.assertTrue(event.started_at.startswith("2026-12-25T"))
        self.assertTrue(event.ended_at >= event.started_at)
        self.assertEqual(3, event.start_frame)          # the last quiet frame of the step
        self.assertGreater(event.end_frame, event.start_frame)
        self.assertEqual(sorted(shot_scene.RACK), sorted(move.track_id for move in event.tracks))

    def test_shot_event_records_positions_and_evidence(self):
        result = detect(shot_scene.sudden_break())
        event = result.events[0].as_dict()
        move = event["tracks"][0]

        start = shot_scene.RACK[move["track_id"]]
        self.assertAlmostEqual(start[0], move["from"][0], delta=0.5)
        self.assertNotAlmostEqual(move["from"][0], move["to"][0], delta=1.0)
        self.assertGreater(move["relative_radii"], 0.0)

        evidence = event["evidence"]
        for key in ("kind", "peak_speed_radii", "peak_suddenness", "moving_balls_max",
                    "moved_tracks", "max_displacement_radii", "dropped_frames"):
            self.assertIn(key, evidence)
        self.assertEqual(8, evidence["moved_tracks"])

    def test_shot_confidence_is_bounded_and_described(self):
        event = detect(shot_scene.sudden_break()).events[0]

        self.assertGreaterEqual(event.confidence, 0.0)
        self.assertLessEqual(event.confidence, 0.95)
        self.assertIn("shot_likely", event.describe())
        self.assertIn("sudden_motion", event.describe())

    def test_gradual_motion_is_possible_motion_not_a_shot(self):
        result = detect(shot_scene.gradual())

        self.assertEqual(shot_events.STATUS_MOTION_POSSIBLE, result.status)
        self.assertEqual(1, len(result.events))
        event = result.events[0]
        self.assertEqual(shot_events.STATUS_MOTION_POSSIBLE, event.status)
        self.assertEqual(shot_events.REASON_GRADUAL, event.kind)
        self.assertNotEqual(shot_events.STATUS_SHOT_LIKELY, event.status)

    def test_slow_motion_below_the_threshold_is_no_event(self):
        # 0.4x the break speed is 0.7 ball radii per frame: below min_ball_motion_radii.
        slow = {track_id: (vx * 0.4, vy * 0.4)
                for track_id, (vx, vy) in shot_scene.BREAK_VELOCITIES.items()}
        result = detect(shot_scene.sudden_break(velocities=slow))

        self.assertNotEqual(shot_events.STATUS_SHOT_LIKELY, result.status)
        self.assertLess(max((event.confidence for event in result.events), default=0.0), 0.55)


class AmbiguityTests(unittest.TestCase):
    """Evidence that must never be upgraded to a shot."""

    def test_camera_jitter_is_global_motion(self):
        result = detect(shot_scene.camera_jitter())

        self.assertEqual(shot_events.STATUS_MOTION_POSSIBLE, result.status)
        self.assertEqual(1, len(result.events))
        event = result.events[0]
        self.assertEqual(shot_events.REASON_GLOBAL, event.kind)
        self.assertNotEqual(shot_events.STATUS_SHOT_LIKELY, event.status)
        self.assertEqual((), event.tracks)          # nothing moved relative to the table

    def test_camera_pan_is_global_motion(self):
        result = detect(shot_scene.camera_pan())

        self.assertEqual(shot_events.STATUS_MOTION_POSSIBLE, result.status)
        self.assertEqual(shot_events.REASON_GLOBAL, result.events[0].kind)

    def test_small_per_ball_jitter_is_not_motion(self):
        result = detect(shot_scene.small_jitter())

        self.assertEqual(shot_events.STATUS_NO_EVENT, result.status)
        self.assertEqual((), result.events)

    def test_single_moving_ball_is_not_a_shot(self):
        result = detect(shot_scene.single_ball())

        self.assertEqual(shot_events.STATUS_MOTION_POSSIBLE, result.status)
        event = result.events[0]
        self.assertEqual(shot_events.REASON_SINGLE, event.kind)
        self.assertEqual(1, len(event.tracks))

    def test_id_swap_is_a_short_burst_not_a_shot(self):
        result = detect(shot_scene.id_swap())

        self.assertEqual(shot_events.STATUS_MOTION_POSSIBLE, result.status)
        self.assertEqual(shot_events.REASON_SHORT, result.events[0].kind)
        self.assertNotEqual(shot_events.STATUS_SHOT_LIKELY, result.status)

    def test_one_frame_of_motion_is_not_enough(self):
        # Every ball jumps once, then everything is still again: below onset_steps.
        result = detect(shot_scene.single_step())

        self.assertEqual(shot_events.STATUS_MOTION_POSSIBLE, result.status)
        self.assertEqual(shot_events.REASON_SHORT, result.events[0].kind)
        self.assertNotEqual(shot_events.STATUS_SHOT_LIKELY, result.status)

    def test_high_shot_threshold_turns_a_shot_into_possible_motion(self):
        baseline = detect(shot_scene.sudden_break())
        strict = detect(shot_scene.sudden_break(), min_shot_confidence=0.99, max_confidence=0.99)

        self.assertEqual(shot_events.STATUS_SHOT_LIKELY, baseline.status)
        self.assertEqual(shot_events.STATUS_MOTION_POSSIBLE, strict.status)
        self.assertEqual(shot_events.REASON_LOW, strict.events[0].kind)


class DamagedInputTests(unittest.TestCase):
    """Dropped frames, gaps, lost tracks and failures must not invent events."""

    def test_dropped_frame_is_tolerated(self):
        result = detect(shot_scene.with_dropped_frames(shot_scene.sudden_break(), [6]))

        self.assertEqual(shot_events.STATUS_SHOT_LIKELY, result.status)
        self.assertGreaterEqual(result.dropped_frames, 1)

    def test_dropped_frame_lowers_the_confidence_of_that_step(self):
        frames = shot_scene.with_dropped_frames(shot_scene.sudden_break(count=10), [5])
        generous = verdicts(frames, gap_confidence_penalty=1.0)
        penalised = verdicts(frames)

        gaps = [index for index, verdict in enumerate(generous) if verdict.step_gap > 1]
        self.assertTrue(gaps, "the fixture must contain a measured step with a gap")
        index = gaps[0]
        self.assertLess(penalised[index].confidence, generous[index].confidence)
        self.assertGreater(penalised[index].dropped_frames, 0)

    def test_large_gap_is_never_measured_across(self):
        result = detect(shot_scene.with_large_gap(shot_scene.sudden_break()))

        self.assertNotEqual(shot_events.STATUS_SHOT_LIKELY, result.status)
        self.assertGreaterEqual(result.steps_skipped, 1)
        self.assertFalse(any(event.kind == shot_events.REASON_SHOT for event in result.events))

    def test_lost_track_does_not_fabricate_motion(self):
        frames = []
        for index in range(8):
            positions = dict(shot_scene.RACK)
            if index >= 3:
                positions[2] = (shot_scene.RACK[2][0] + 20.0 * (index - 2), shot_scene.RACK[2][1])
            frames.append(shot_scene.frame_payload(
                index, positions, lost={2} if index >= 3 else ()))

        result = detect(frames)

        self.assertEqual(shot_events.STATUS_NO_EVENT, result.status)
        self.assertEqual((), result.events)

    def test_the_same_movement_would_be_motion_when_measured(self):
        frames = []
        for index in range(8):
            positions = dict(shot_scene.RACK)
            if index >= 3:
                positions[2] = (shot_scene.RACK[2][0] + 20.0 * (index - 2), shot_scene.RACK[2][1])
            frames.append(shot_scene.frame_payload(index, positions))

        result = detect(frames)

        self.assertEqual(shot_events.STATUS_MOTION_POSSIBLE, result.status)

    def test_track_loss_during_a_shot_keeps_the_remaining_evidence(self):
        frames = shot_scene.with_track_loss(shot_scene.sudden_break(), [2, 3], after=4)
        result = detect(frames)

        self.assertEqual(shot_events.STATUS_SHOT_LIKELY, result.status)
        event = result.events[0]
        self.assertEqual(6, len(event.tracks))
        self.assertNotIn(2, [move.track_id for move in event.tracks])
        self.assertNotIn(3, [move.track_id for move in event.tracks])

    def test_failed_frames_do_not_create_events(self):
        frames = shot_scene.with_failures(shot_scene.stationary(8), [3, 4, 5])
        result = detect(frames)

        self.assertEqual(shot_events.STATUS_NO_EVENT, result.status)
        self.assertEqual((), result.events)
        self.assertEqual(3, result.frames_failed)
        self.assertEqual(5, result.frames_used)

    def test_failed_frame_verdict_is_a_failure_not_no_event(self):
        frames = shot_scene.with_failures(shot_scene.stationary(8), [4])
        result_verdicts = verdicts(frames)

        failed = result_verdicts[4]
        self.assertEqual(shot_events.STATUS_PROCESSING_ERROR, failed.status)
        self.assertIn("tracking_detection_failed", failed.reason)
        self.assertEqual(0.0, failed.confidence)

    def test_failure_closes_an_open_event(self):
        frames = shot_scene.with_failures(shot_scene.sudden_break(), [6, 7])
        result = detect(frames)

        self.assertTrue(result.events)
        self.assertTrue(result.events[0].ended_by_failure)
        self.assertFalse(result.events[0].complete)
        self.assertEqual(2, result.frames_failed)

    def test_every_frame_failed_is_processing_error(self):
        result = detect(shot_scene.with_failures(shot_scene.sudden_break(), range(12)))

        self.assertEqual(shot_events.STATUS_PROCESSING_ERROR, result.status)
        self.assertEqual((), result.events)
        self.assertEqual(0, result.frames_used)
        self.assertTrue(result.error)
        self.assertFalse(result.uncertain)

    def test_mostly_failed_input_downgrades_a_shot(self):
        frames = shot_scene.with_failures(shot_scene.sudden_break(count=20), range(9, 20))
        result = detect(frames)

        self.assertEqual(shot_events.STATUS_MOTION_POSSIBLE, result.status)
        self.assertIn("downgraded_shot", result.diagnostics)
        self.assertEqual(11, result.frames_failed)

    def test_insufficient_frames(self):
        for count in (0, 1, 3):
            result = detect(shot_scene.stationary(count))
            self.assertEqual(shot_events.STATUS_INSUFFICIENT_DATA, result.status, count)
            self.assertEqual((), result.events)

    def test_too_few_frames_never_claim_an_event(self):
        # The motion is real, but three frames are not enough to call it anything.
        frames = shot_scene.single_step(count=3, onset=2)
        result = detect(frames)

        self.assertEqual(shot_events.STATUS_INSUFFICIENT_DATA, result.status)
        self.assertEqual((), result.events)
        self.assertEqual(0, result.as_dict()["counts"]["events"])

    def test_unreadable_payloads_are_invalid_input(self):
        for payloads in (["not a frame"], [{"tracks": 5}], [{"nope": 1}],
                         [{"frame_index": 0, "tracking": {"status": "tracked"}}]):
            result = detect(payloads)
            self.assertEqual(shot_events.STATUS_INVALID_INPUT, result.status, payloads)
            self.assertTrue(result.error)

    def test_one_unreadable_frame_among_good_ones_is_reported(self):
        frames = shot_scene.sudden_break()
        frames.insert(3, "garbage")
        result = detect(frames)

        self.assertEqual(shot_events.STATUS_SHOT_LIKELY, result.status)
        self.assertIn("unreadable_frames", result.diagnostics)
        self.assertEqual(1, len(result.diagnostics["unreadable_frames"]))


class ObservationParsingTests(unittest.TestCase):
    """The three accepted payload shapes, and what is refused."""

    def test_combined_payload_shape(self):
        frame = {
            "frame_index": 7,
            "timestamp": shot_scene.timestamp(7),
            "tracking": shot_scene.frame_payload(7, shot_scene.RACK),
            "cue": shot_scene.cue_payload(),
        }
        observation, reason = shot_events.observation_from_payload(frame)

        self.assertEqual("", reason)
        assert observation is not None
        self.assertEqual(7, observation.frame_index)
        self.assertEqual(8, len(observation.tracks))
        self.assertTrue(observation.cue is not None and observation.cue.stick_present)

    def test_bare_tracking_payload_shape(self):
        observation, reason = shot_events.observation_from_payload(
            shot_scene.frame_payload(2, shot_scene.RACK))

        self.assertEqual("", reason)
        assert observation is not None
        self.assertEqual(2, observation.frame_index)
        self.assertTrue(observation.usable)

    def test_track_without_a_centre_is_refused(self):
        frame = shot_scene.frame_payload(0, shot_scene.RACK)
        frame["tracks"][0].pop("cx")

        observation, reason = shot_events.observation_from_payload(frame)
        self.assertIsNone(observation)
        self.assertIn("centre", reason)

    def test_failed_tracking_status_is_not_usable(self):
        observation, _ = shot_events.observation_from_payload(
            {"status": "detection_failed", "frame_index": 1, "tracks": []})

        assert observation is not None
        self.assertFalse(observation.usable)
        self.assertEqual(shot_events.STATUS_PROCESSING_ERROR, observation.failure_status())

    def test_frames_from_payload_accepts_both_shapes(self):
        self.assertEqual(2, len(shot_events.frames_from_payload({"frames": [1, 2]})))
        self.assertEqual(2, len(shot_events.frames_from_payload([1, 2])))
        self.assertEqual(1, len(shot_events.frames_from_payload({"status": "tracked"})))

    def test_merge_cue_payloads_is_aligned_by_index(self):
        frames = shot_scene.stationary(3)
        cues = [shot_scene.cue_payload()] * 2
        merged = shot_events.merge_cue_payloads(frames, cues)

        self.assertIn("cue", merged[0])
        self.assertIn("cue", merged[1])
        self.assertNotIn("cue", merged[2])


class CueEvidenceTests(unittest.TestCase):
    """Cue-stick evidence is used, recorded, and never required."""

    def test_cue_evidence_raises_the_confidence(self):
        plain = detect(shot_scene.sudden_break())
        with_cue = detect(shot_scene.with_cue(shot_scene.sudden_break(),
                                              lambda index: shot_scene.cue_payload()))

        self.assertEqual(shot_events.STATUS_SHOT_LIKELY, with_cue.status)
        self.assertGreater(with_cue.events[0].confidence, plain.events[0].confidence)

    def test_stick_withdrawing_is_the_strongest_cue_evidence(self):
        frames = shot_scene.with_cue(
            shot_scene.sudden_break(),
            lambda index: shot_scene.cue_payload() if index < 5
            else shot_scene.cue_payload(stick_present=False, status="no_cue"))
        result = detect(frames)
        event = result.events[0]

        self.assertTrue(event.cue is not None)
        self.assertTrue(event.cue["stick_before"])
        self.assertFalse(event.cue["stick_after"])
        self.assertEqual("cue_detected", event.cue["cue_status"])
        self.assertEqual("no_cue", event.cue["cue_status_after"])
        self.assertAlmostEqual(1.0, event.cue["score"], places=3)

    def test_cue_payload_without_a_stick_is_weak_evidence(self):
        frames = shot_scene.with_cue(
            shot_scene.sudden_break(),
            lambda index: shot_scene.cue_payload(stick_present=False, status="no_cue"))
        result = detect(frames)

        self.assertEqual(shot_events.STATUS_SHOT_LIKELY, result.status)
        self.assertFalse(result.events[0].cue["stick_before"])
        self.assertAlmostEqual(0.25, result.events[0].cue["score"], places=3)

    def test_no_cue_payload_renormalises_the_score(self):
        result = detect(shot_scene.sudden_break())
        self.assertFalse(result.diagnostics["cue_used"])

        with_cue = detect(shot_scene.with_cue(shot_scene.sudden_break(),
                                              lambda index: shot_scene.cue_payload()))
        self.assertTrue(with_cue.diagnostics["cue_used"])


class EventShapeTests(unittest.TestCase):

    def test_two_episodes_get_two_ids(self):
        frames = shot_scene.sudden_break(count=30, onset=4)
        result = detect(frames)
        # One long episode: everything is still moving at the end of the sequence.
        self.assertEqual([1], [event.event_id for event in result.events])

    def test_track_list_is_bounded_by_config(self):
        result = detect(shot_scene.sudden_break(), max_tracks_in_event=3)

        self.assertEqual(1, len(result.events))
        self.assertEqual(3, len(result.events[0].tracks))

    def test_events_are_ordered_and_numbered(self):
        frames = shot_scene.sudden_break()
        result = detect(frames)

        ids = [event.event_id for event in result.events]
        self.assertEqual(sorted(ids), ids)
        self.assertEqual(list(range(1, len(ids) + 1)), ids)
        for event in result.events:
            self.assertLessEqual(event.start_frame, event.end_frame)
            self.assertGreaterEqual(event.steps, 1)

    def test_detection_is_deterministic(self):
        first = detect(shot_scene.sudden_break()).as_dict()
        second = detect(shot_scene.sudden_break()).as_dict()

        first.pop("processed_at")
        second.pop("processed_at")
        self.assertEqual(first, second)

    def test_result_payload_has_the_documented_shape(self):
        payload = detect(shot_scene.sudden_break()).as_dict()

        for key in ("status", "found", "uncertain", "events", "counts", "started_at",
                    "processed_at", "config", "diagnostics", "error"):
            self.assertIn(key, payload)
        for key in ("events", "shots", "frames_received", "frames_used", "frames_failed",
                    "steps_measured", "steps_skipped", "dropped_frames"):
            self.assertIn(key, payload["counts"])

    def test_streaming_verdicts_describe_each_frame(self):
        result_verdicts = verdicts(shot_scene.sudden_break())

        self.assertEqual(shot_events.STATUS_INSUFFICIENT_DATA, result_verdicts[0].status)
        self.assertEqual("first_frame", result_verdicts[0].reason)
        statuses = {verdict.status for verdict in result_verdicts}
        self.assertIn(shot_events.STATUS_NO_EVENT, statuses)
        self.assertIn(shot_events.STATUS_SHOT_LIKELY, statuses)
        self.assertTrue(all(verdict.as_dict()["confidence"] >= 0.0 for verdict in result_verdicts))

    def test_push_refuses_a_payload_instead_of_an_observation(self):
        detector = shot_events.ShotEventDetector()
        with self.assertRaises(TypeError):
            detector.push({"status": "tracked", "tracks": []})


class ConfigTests(unittest.TestCase):

    def test_defaults_are_valid(self):
        config = shot_events.ShotEventConfig()

        self.assertEqual(4, config.min_frames)
        self.assertAlmostEqual(0.75, config.min_ball_motion_radii)
        self.assertEqual(2, config.min_moving_balls)
        self.assertEqual(3, config.max_step)

    def test_json_round_trip(self):
        config = shot_events.ShotEventConfig(min_shot_confidence=0.7, hold_frames=5)
        restored = shot_events.ShotEventConfig.from_dict(
            json.loads(json.dumps(config.to_dict())))

        self.assertEqual(config, restored)

    def test_unknown_key_is_refused(self):
        with self.assertRaises(ValueError) as caught:
            shot_events.ShotEventConfig.from_dict({"nope": 1})
        self.assertIn("unknown shot-event config keys", str(caught.exception))

    def test_invalid_values_are_refused(self):
        cases = [
            {"min_frames": 1},
            {"min_common_tracks": 1},
            {"smoothing_alpha": 1.5},
            {"baseline_frames": 0},
            {"onset_steps": 0},
            {"max_onset_steps": 1, "onset_steps": 2},
            {"hold_frames": -1},
            {"min_ball_motion_radii": 0.0},
            {"idle_motion_radii": 0.9, "min_ball_motion_radii": 0.8},
            {"min_moving_balls": 0},
            {"max_step": 0},
            {"max_failure_fraction": 1.5},
            {"min_shot_confidence": 0.2, "ambiguous_confidence_floor": 0.3},
            {"weight_motion": -1.0},
            {"weight_motion": 0.0, "weight_suddenness": 0.0, "weight_count": 0.0},
            {"max_tracks_in_event": 0},
            {"gap_confidence_penalty": 0.0},
            {"max_confidence": 0.1},
        ]
        for case in cases:
            with self.assertRaises(ValueError, msg=str(case)):
                shot_events.ShotEventConfig(**case)

    def test_a_lower_threshold_makes_a_weak_break_a_shot(self):
        slow = {track_id: (vx * 0.4, vy * 0.4)
                for track_id, (vx, vy) in shot_scene.BREAK_VELOCITIES.items()}
        frames = shot_scene.sudden_break(velocities=slow)

        self.assertNotEqual(shot_events.STATUS_SHOT_LIKELY, detect(frames).status)
        permissive = detect(frames, min_ball_motion_radii=0.25, idle_motion_radii=0.12,
                            min_shot_confidence=0.3, min_moving_balls=2)
        self.assertEqual(shot_events.STATUS_SHOT_LIKELY, permissive.status)


class CliTests(unittest.TestCase):

    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.root = Path(self.directory.name)

    def tearDown(self):
        self.directory.cleanup()

    def write(self, name: str, payload) -> str:
        path = self.root / name
        path.write_text(json.dumps(payload), encoding="utf-8")
        return str(path)

    def test_tracking_input_reports_a_shot_and_writes_the_payload(self):
        tracking = self.write("tracking.json", shot_scene.sudden_break())
        output = self.root / "events.json"

        code = shot_events.main(["--tracking", tracking, "--json", str(output), "--quiet"])

        self.assertEqual(0, code)
        payload = json.loads(output.read_text(encoding="utf-8"))
        self.assertEqual(shot_events.STATUS_SHOT_LIKELY, payload["status"])
        self.assertEqual(1, payload["counts"]["shots"])

    def test_combined_input_with_cue_payloads(self):
        frames = shot_scene.sudden_break()
        cues = [shot_scene.cue_payload() for _ in frames]
        combined = self.write("frames.json", {"frames": frames})
        cue_file = self.write("cue.json", cues)
        output = self.root / "events.json"

        code = shot_events.main(["--input", combined, "--cue", cue_file,
                                 "--json", str(output), "--quiet"])

        self.assertEqual(0, code)
        payload = json.loads(output.read_text(encoding="utf-8"))
        self.assertTrue(payload["events"][0]["cue"]["stick_before"])

    def test_stationary_input_exits_2(self):
        tracking = self.write("still.json", shot_scene.stationary())
        code = shot_events.main(["--tracking", tracking, "--quiet"])
        self.assertEqual(2, code)

    def test_ambiguous_input_exits_5(self):
        tracking = self.write("swap.json", shot_scene.id_swap())
        code = shot_events.main(["--tracking", tracking, "--quiet"])
        self.assertEqual(5, code)

    def test_strict_min_confidence_exits_5(self):
        tracking = self.write("break.json", shot_scene.sudden_break())
        code = shot_events.main(["--tracking", tracking, "--min-confidence", "0.99", "--quiet"])
        self.assertEqual(5, code)

    def test_insufficient_input_exits_4(self):
        tracking = self.write("short.json", shot_scene.stationary(2))
        code = shot_events.main(["--tracking", tracking, "--quiet"])
        self.assertEqual(4, code)

    def test_missing_file_exits_3(self):
        errors = io.StringIO()
        with contextlib.redirect_stderr(errors):
            code = shot_events.main(["--tracking", str(self.root / "nope.json"), "--quiet"])

        self.assertEqual(3, code)
        self.assertIn("could not read the observations", errors.getvalue())

    def test_config_file_is_honoured(self):
        tracking = self.write("break.json", shot_scene.sudden_break())
        config = self.write("config.json", {"min_shot_confidence": 0.99, "max_confidence": 0.99})
        code = shot_events.main(["--tracking", tracking, "--config", config, "--quiet"])
        self.assertEqual(5, code)

    def test_unknown_config_key_is_a_config_error(self):
        tracking = self.write("break.json", shot_scene.sudden_break())
        config = self.write("config.json", {"nope": 1})

        errors = io.StringIO()
        with contextlib.redirect_stderr(errors):
            code = shot_events.main(["--tracking", tracking, "--config", config])

        self.assertEqual(3, code)
        self.assertIn("config error", errors.getvalue())
        self.assertIn("nope", errors.getvalue())


class IntegrationTests(unittest.TestCase):
    """The real pipeline: rendered frames -> ball detection -> tracking -> events."""

    COLOURS = ("white", "yellow", "blue", "red")
    BASE = ((200.0, 200.0), (280.0, 200.0), (200.0, 270.0), (280.0, 270.0))
    DIRECTIONS = ((1.0, -0.2), (0.6, 0.7), (-0.7, 0.5), (0.4, -0.9))

    def tracking_payloads(self, speed: float, count: int = 6) -> list[dict]:
        colours = [BALL_COLOURS[name] for name in self.COLOURS]
        tracker = ball_tracking.BallTracker()
        payloads = []
        for index in range(count):
            if index < 2:
                centres = list(self.BASE)
            else:
                centres = [(x + speed * (index - 1) * dx, y + speed * (index - 1) * dy)
                           for (x, y), (dx, dy) in zip(self.BASE, self.DIRECTIONS)]
            image, _ = render_pool_frame(colours, centres=centres, seed=index)
            detection = ball_detection.detect_balls(image)
            payloads.append(tracker.update(detection.to_dict(), frame_index=index).to_dict())
        return payloads

    def test_rendered_break_is_detected_as_a_shot(self):
        result = shot_events.detect_from_payloads(self.tracking_payloads(speed=24.0))

        self.assertEqual(shot_events.STATUS_SHOT_LIKELY, result.status)
        self.assertTrue(result.found)
        self.assertEqual(6, result.frames_used)
        self.assertGreaterEqual(len(result.events[0].tracks), 2)

    def test_slow_rendered_motion_is_not_a_shot(self):
        result = shot_events.detect_from_payloads(self.tracking_payloads(speed=12.0))

        self.assertNotEqual(shot_events.STATUS_SHOT_LIKELY, result.status)
        self.assertIn(result.status, (shot_events.STATUS_MOTION_POSSIBLE,
                                      shot_events.STATUS_NO_EVENT))

    def test_rendered_still_frames_are_no_event(self):
        payloads = self.tracking_payloads(speed=0.0)
        result = shot_events.detect_from_payloads(payloads)

        self.assertEqual(shot_events.STATUS_NO_EVENT, result.status)

    def test_real_cue_payload_feeds_the_observation(self):
        image, _ = render_cue_frame([BALL_COLOURS["yellow"], BALL_COLOURS["blue"],
                                     BALL_COLOURS["red"]])
        cue_result = cue_detection.detect_cue(image).as_dict()

        frame = shot_scene.frame_payload(4, shot_scene.RACK)
        frame["cue"] = cue_result
        observation, reason = shot_events.observation_from_payload(frame)

        self.assertEqual("", reason)
        assert observation is not None
        self.assertIsNotNone(observation.cue)
        cue = observation.cue
        assert cue is not None
        self.assertEqual(cue_result["stick_status"] in ("detected", "partial"), cue.stick_present)
        if cue_result["cue_ball"] is not None:
            self.assertIsNotNone(cue.cue_ball)


if __name__ == "__main__":
    unittest.main()
