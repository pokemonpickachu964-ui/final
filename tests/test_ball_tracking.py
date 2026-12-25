"""Tests for the ball tracker (``tools/ball_tracking.py``).

The tracker is fed hand-written detection payloads, so "missed frame", "brief occlusion"
and "region shift" are exact, reproducible conditions rather than guesses. One integration
test runs the real detector over a synthetic motion sequence.
"""

from __future__ import annotations

import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

import cv2

TOOLS = Path(__file__).resolve().parents[1] / "tools"
sys.path.insert(0, str(TOOLS))
sys.path.insert(0, str(Path(__file__).resolve().parent))

import ball_tracking as bt  # noqa: E402
from ball_scene import BALL_COLOURS, render_pool_frame  # noqa: E402

CLI = TOOLS / "ball_tracking.py"


def detections(balls, status: str | None = None) -> dict:
    """Build a detection payload in the shape the detector emits."""
    return {
        "status": status or ("balls_found" if balls else "no_balls"),
        "balls": [
            {"cx": cx, "cy": cy, "r": r, "confidence": confidence, "colour_family": family}
            for cx, cy, r, confidence, family in balls
        ],
    }


def ball(cx: float, cy: float, r: float = 8.0, confidence: float = 0.9,
         family: str = "white") -> tuple[float, float, float, float, str]:
    return (cx, cy, r, confidence, family)


def ids(result: bt.TrackingResult) -> list[int]:
    return [track.track_id for track in result.tracks]


class LifecycleTests(unittest.TestCase):
    def test_tentative_becomes_active_after_min_hits(self) -> None:
        tracker = bt.BallTracker(bt.TrackerConfig(min_hits_active=3))
        states = []
        for frame in range(5):
            result = tracker.update(detections([ball(100, 100)]), frame_index=frame)
            states.append(result.tracks[0].state)

        self.assertEqual(states, ["tentative", "tentative", "active", "active", "active"])
        self.assertEqual(len(result.active), 1)

    def test_single_id_across_a_moving_sequence(self) -> None:
        tracker = bt.BallTracker()
        seen = set()
        for frame in range(12):
            result = tracker.update(
                detections([ball(100 + 10 * frame, 120)]), frame_index=frame)
            seen.update(ids(result))
            self.assertEqual(len(result.tracks), 1)
            self.assertAlmostEqual(result.tracks[0].cx, 100 + 10 * frame, places=6)

        self.assertEqual(seen, {1})

    def test_missed_frames_keep_the_track_active_then_lost(self) -> None:
        tracker = bt.BallTracker(bt.TrackerConfig(min_hits_active=2, max_misses_before_lost=2))
        for frame in range(4):
            tracker.update(detections([ball(100, 100)]), frame_index=frame)

        first_miss = tracker.update(detections([]), frame_index=4)
        second_miss = tracker.update(detections([]), frame_index=5)
        third_miss = tracker.update(detections([]), frame_index=6)

        self.assertEqual(first_miss.tracks[0].state, bt.STATE_ACTIVE)
        self.assertEqual(second_miss.tracks[0].state, bt.STATE_ACTIVE)
        self.assertEqual(third_miss.tracks[0].state, bt.STATE_LOST)
        self.assertEqual(third_miss.tracks[0].misses, 3)

    def test_brief_occlusion_recovers_the_same_id(self) -> None:
        tracker = bt.BallTracker()
        for frame in range(4):
            tracker.update(detections([ball(120, 140)]), frame_index=frame)

        for frame in range(4, 7):
            tracker.update(detections([]), frame_index=frame)

        result = tracker.update(detections([ball(120, 140)]), frame_index=7)
        self.assertEqual(result.tracks[0].track_id, 1)
        self.assertEqual(result.tracks[0].state, bt.STATE_ACTIVE)
        self.assertEqual(result.tracks[0].misses, 0)

    def test_track_is_removed_after_the_lost_budget(self) -> None:
        tracker = bt.BallTracker(
            bt.TrackerConfig(min_hits_active=2, max_misses_before_lost=1, max_misses_lost=3))
        for frame in range(3):
            tracker.update(detections([ball(100, 100)]), frame_index=frame)

        statuses = []
        for frame in range(3, 9):
            result = tracker.update(detections([]), frame_index=frame)
            statuses.append((result.status, len(result.tracks)))

        self.assertIn((bt.STATUS_NO_TRACKS, 0), statuses)
        self.assertEqual(tracker.update(detections([]), frame_index=9).status, bt.STATUS_NO_TRACKS)

    def test_new_ball_gets_a_new_id(self) -> None:
        tracker = bt.BallTracker()
        tracker.update(detections([ball(100, 100)]), frame_index=0)
        result = tracker.update(
            detections([ball(100, 100), ball(300, 300, family="red")]), frame_index=1)

        self.assertEqual(len(result.tracks), 2)
        self.assertEqual(sorted(ids(result)), [1, 2])
        self.assertEqual(result.new_tracks, 1)

    def test_tentative_track_is_dropped_quickly(self) -> None:
        tracker = bt.BallTracker(bt.TrackerConfig(min_hits_active=3, max_misses_tentative=1))
        tracker.update(detections([ball(100, 100)]), frame_index=0)
        kept = tracker.update(detections([]), frame_index=1)
        self.assertEqual(len(kept.tracks), 1, "one tolerated miss for a tentative track")
        self.assertEqual(kept.removed, 0)

        result = tracker.update(detections([]), frame_index=2)
        self.assertEqual(len(result.tracks), 0, "a one-frame blip must not linger")
        self.assertEqual(result.removed, 1)
        self.assertEqual(result.status, bt.STATUS_NO_TRACKS)
        self.assertEqual(len(tracker.tracks), 0, "the removal is permanent, not just presentational")

    def test_removed_tentative_track_does_not_leak_a_new_id(self) -> None:
        tracker = bt.BallTracker(bt.TrackerConfig(min_hits_active=2, max_misses_tentative=0))
        tracker.update(detections([ball(100, 100)]), frame_index=0)
        gone = tracker.update(detections([]), frame_index=1)
        self.assertEqual(len(gone.tracks), 0)

        back = tracker.update(detections([ball(500, 400)]), frame_index=2)
        self.assertEqual(back.tracks[0].track_id, 2, "ids are never reused for a different ball")


class AssociationTests(unittest.TestCase):
    def test_crossing_balls_keep_their_identities(self) -> None:
        tracker = bt.BallTracker()
        history = []
        for frame in range(9):
            white = ball(100 + 20 * frame, 150, family="white")
            black = ball(260 - 20 * frame, 150, family="black")
            result = tracker.update(detections([white, black]), frame_index=frame)
            history.append({track.track_id: round(track.cx) for track in result.tracks})

        self.assertEqual(history[-1][1], 260, "id 1 followed the ball moving right")
        self.assertEqual(history[-1][2], 100, "id 2 followed the ball moving left")
        for mapping in history:
            self.assertEqual(len(mapping), 2)

    def test_two_separate_balls_keep_distinct_ids(self) -> None:
        tracker = bt.BallTracker()
        for frame in range(6):
            result = tracker.update(
                detections([ball(100, 100), ball(400, 300, family="blue")]), frame_index=frame)

        self.assertEqual(sorted(ids(result)), [1, 2])
        positions = {track.track_id: (round(track.cx), round(track.cy)) for track in result.tracks}
        self.assertEqual(positions[1], (100, 100))
        self.assertEqual(positions[2], (400, 300))

    def test_jump_beyond_the_gate_creates_a_new_track(self) -> None:
        tracker = bt.BallTracker(bt.TrackerConfig(
            gate_radius_mult=1.0, min_gate_px=10.0, max_misses_before_lost=0))
        for frame in range(3):
            tracker.update(detections([ball(100, 100)]), frame_index=frame)

        result = tracker.update(detections([ball(400, 400)]), frame_index=3)
        self.assertEqual(result.new_tracks, 1)
        self.assertTrue(any(track.track_id == 2 for track in result.tracks))
        self.assertTrue(any(track.state == bt.STATE_LOST for track in result.tracks))

    def test_radius_mismatch_is_not_matched(self) -> None:
        tracker = bt.BallTracker(bt.TrackerConfig(gate_radius_mult=10.0, radius_ratio_max=1.2))
        for frame in range(3):
            tracker.update(detections([ball(100, 100, r=8)]), frame_index=frame)

        result = tracker.update(detections([ball(102, 100, r=30)]), frame_index=3)
        self.assertEqual(result.matched, 0)
        self.assertEqual(result.new_tracks, 1)


class RegionShiftTests(unittest.TestCase):
    def test_global_shift_is_compensated_automatically(self) -> None:
        tracker = bt.BallTracker(bt.TrackerConfig(gate_radius_mult=1.0, min_gate_px=10.0))
        base = [ball(100, 100), ball(200, 150, family="red")]
        for frame in range(4):
            tracker.update(detections(base), frame_index=frame)

        shifted = [ball(cx + 30, cy + 12, family=family)
                   for cx, cy, _, _, family in base]
        result = tracker.update(detections(shifted), frame_index=4)

        self.assertEqual(result.matched, 2)
        self.assertEqual(result.new_tracks, 0)
        self.assertEqual(sorted(ids(result)), [1, 2])
        self.assertGreater(abs(result.region_shift[0]), 0.0)

    def test_supplied_region_shift_is_used(self) -> None:
        tracker = bt.BallTracker(bt.TrackerConfig(gate_radius_mult=1.0, min_gate_px=10.0))
        for frame in range(3):
            tracker.update(detections([ball(100, 100)]), frame_index=frame)

        result = tracker.update(
            detections([ball(150, 100)]), frame_index=3, region_shift=(50.0, 0.0))

        self.assertEqual(result.region_shift, (50.0, 0.0))
        self.assertEqual(result.matched, 1)
        self.assertEqual(result.tracks[0].track_id, 1)

    def test_shift_is_not_invented_for_unrelated_positions(self) -> None:
        tracker = bt.BallTracker(bt.TrackerConfig(gate_radius_mult=1.0, min_gate_px=10.0))
        for frame in range(3):
            tracker.update(detections([ball(100, 100)]), frame_index=frame)

        result = tracker.update(detections([ball(420, 360)]), frame_index=3)
        self.assertEqual(result.region_shift, (0.0, 0.0))
        self.assertEqual(result.matched, 0)

    def test_region_shift_can_be_disabled(self) -> None:
        tracker = bt.BallTracker(bt.TrackerConfig(
            gate_radius_mult=1.0, min_gate_px=10.0, enable_region_shift=False))
        for frame in range(3):
            tracker.update(detections([ball(100, 100)]), frame_index=frame)

        result = tracker.update(detections([ball(140, 100)]), frame_index=3)
        self.assertEqual(result.region_shift, (0.0, 0.0))
        self.assertEqual(result.matched, 0)


class FailureHandlingTests(unittest.TestCase):
    """A failed detection must not age, delete or fabricate tracks."""

    def test_detection_failure_keeps_tracks_unverified(self) -> None:
        tracker = bt.BallTracker()
        for frame in range(5):
            tracker.update(detections([ball(100, 100)]), frame_index=frame)

        for status in ("processing_error", "invalid_input", "no_table"):
            with self.subTest(status=status):
                result = tracker.update(
                    detections([], status=status), frame_index=6)

                self.assertEqual(result.status, bt.STATUS_DETECTION_FAILED)
                self.assertEqual(len(result.tracks), 1)
                self.assertEqual(result.tracks[0].track_id, 1)
                self.assertEqual(result.tracks[0].misses, 0)
                self.assertEqual(result.tracks[0].state, bt.STATE_ACTIVE)

        recovered = tracker.update(detections([ball(100, 100)]), frame_index=7)
        self.assertEqual(recovered.status, bt.STATUS_TRACKED)
        self.assertEqual(recovered.tracks[0].hits, 6)

    def test_detector_invalid_input_is_not_a_payload_error(self) -> None:
        """An unreadable frame is a capture problem, so ids are kept (requirement 5)."""
        tracker = bt.BallTracker()
        for frame in range(3):
            tracker.update(detections([ball(100, 100)]), frame_index=frame)

        result = tracker.update(detections([], status="invalid_input"), frame_index=3)
        self.assertEqual(result.status, bt.STATUS_DETECTION_FAILED)
        self.assertEqual(result.diagnostics["detection_status"], "invalid_input")
        self.assertEqual(tracker.tracks[0].misses, 0)
        # The tracker's own invalid_input still means an unreadable payload.
        self.assertEqual(tracker.update("{oops", frame_index=4).status, bt.STATUS_INVALID_INPUT)

    def test_unreadable_frame_in_frames_mode_is_a_detection_failure(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            missing = Path(directory) / "absent.png"
            results, payloads = bt.track_frames([str(missing)])
        self.assertEqual(payloads[0]["status"], "invalid_input")
        self.assertEqual(results[0].status, bt.STATUS_DETECTION_FAILED)
        self.assertIn("could not read image", payloads[0]["error"])

    def test_failed_detection_never_reports_no_tracks(self) -> None:
        tracker = bt.BallTracker()
        result = tracker.update(detections([], status="processing_error"), frame_index=0)
        self.assertEqual(result.status, bt.STATUS_DETECTION_FAILED)
        self.assertNotEqual(result.status, bt.STATUS_NO_TRACKS)
        self.assertTrue(result.diagnostics.get("reason"))

    def test_malformed_payload_is_invalid_input(self) -> None:
        tracker = bt.BallTracker()
        tracker.update(detections([ball(100, 100)]), frame_index=0)

        cases = {
            "not json": "{not json",
            "no status": json.dumps({"balls": []}),
            "missing fields": json.dumps({"status": "balls_found", "balls": [{"cx": 1}]}),
            "non finite": json.dumps({"status": "balls_found", "balls": [
                {"cx": float("nan"), "cy": 1, "r": 2}]}, allow_nan=True),
            "non positive radius": json.dumps({"status": "balls_found", "balls": [
                {"cx": 1, "cy": 1, "r": 0}]}),
            "found without balls": json.dumps({"status": "balls_found", "balls": []}),
            "no_balls with balls": json.dumps({"status": "no_balls", "balls": [
                {"cx": 1, "cy": 1, "r": 2}]}),
            "not an object": json.dumps([1, 2, 3]),
        }
        for label, payload in cases.items():
            with self.subTest(case=label):
                result = tracker.update(payload, frame_index=1)
                self.assertEqual(result.status, bt.STATUS_INVALID_INPUT)
                self.assertEqual(len(result.tracks), 1, "existing tracks survive a bad payload")
                self.assertEqual(result.tracks[0].misses, 0)

    def test_empty_sequence_is_no_tracks(self) -> None:
        result = bt.BallTracker().update(detections([]), frame_index=0)
        self.assertEqual(result.status, bt.STATUS_NO_TRACKS)
        self.assertEqual(len(result.tracks), 0)


class ResultContractTests(unittest.TestCase):
    def test_payload_fields_and_counts(self) -> None:
        tracker = bt.BallTracker()
        for frame in range(4):
            result = tracker.update(
                detections([ball(100, 100), ball(300, 200, family="red")]), frame_index=frame)

        payload = result.to_dict()
        self.assertEqual(payload["status"], bt.STATUS_TRACKED)
        self.assertEqual(payload["counts"]["tracks"], 2)
        self.assertEqual(payload["counts"]["active"], 2)
        self.assertEqual(payload["counts"]["matched"], 2)
        self.assertIn("region_shift", payload)

        for track in payload["tracks"]:
            for key in ("track_id", "cx", "cy", "r", "state", "confidence",
                        "colour_family", "hits", "misses", "age", "observed", "velocity"):
                self.assertIn(key, track)
            self.assertIn(track["state"], (bt.STATE_TENTATIVE, bt.STATE_ACTIVE, bt.STATE_LOST))

    def test_unobserved_track_is_predicted_and_flagged(self) -> None:
        tracker = bt.BallTracker()
        for frame in range(5):
            tracker.update(detections([ball(100 + 10 * frame, 100)]), frame_index=frame)

        result = tracker.update(detections([]), frame_index=5)
        track = result.tracks[0]
        self.assertFalse(track.observed)
        self.assertGreater(track.cx, 140, "an unobserved track is extrapolated, not frozen")

    def test_helpers_and_batch_replay(self) -> None:
        payloads = [detections([ball(100 + 5 * frame, 90)]) for frame in range(6)]
        batch = bt.track_detections(payloads)
        self.assertEqual(len(batch), 6)
        self.assertEqual(batch[-1].tracks[0].track_id, 1)
        self.assertEqual(batch[-1].status, bt.STATUS_TRACKED)

        tracker = bt.BallTracker()
        incremental = [tracker.update(payload, frame_index=index)
                       for index, payload in enumerate(payloads)]
        self.assertEqual(
            [track.as_dict() for track in batch[-1].tracks],
            [track.as_dict() for track in incremental[-1].tracks])

    def test_min_confidence_filters_observations(self) -> None:
        tracker = bt.BallTracker(bt.TrackerConfig(min_confidence=0.8))
        result = tracker.update(
            detections([ball(100, 100, confidence=0.4)]), frame_index=0)
        self.assertEqual(result.status, bt.STATUS_NO_TRACKS)
        self.assertEqual(len(result.tracks), 0)

    def test_config_validation_and_round_trip(self) -> None:
        config = bt.TrackerConfig(min_hits_active=2, gate_radius_mult=3.0)
        self.assertEqual(bt.TrackerConfig.from_dict(config.to_dict()), config)

        with self.assertRaises(ValueError):
            bt.TrackerConfig.from_dict({"gate_radius_mult": 1.0, "mystery": True})
        for kwargs in (dict(gate_radius_mult=0.0), dict(min_gate_px=0.0),
                       dict(radius_ratio_max=0.5), dict(min_hits_active=0),
                       dict(velocity_smoothing=2.0), dict(max_misses_lost=0)):
            with self.subTest(kwargs=kwargs):
                with self.assertRaises(ValueError):
                    bt.TrackerConfig(**kwargs)


class IntegrationTests(unittest.TestCase):
    """Real detector over synthetic frames, then the real tracker."""

    def test_moving_ball_keeps_one_id_across_frames(self) -> None:
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        directory = Path(temp.name)

        centres = [(200 + 25 * index, 240) for index in range(6)]
        paths = []
        for index, centre in enumerate(centres):
            frame, _ = render_pool_frame(
                [BALL_COLOURS["white"]], centres=[centre], seed=index)
            path = directory / f"frame-{index}.png"
            self.assertTrue(cv2.imwrite(str(path), frame))
            paths.append(path)

        results, payloads = bt.track_frames(paths)

        self.assertEqual(len(results), len(paths))
        self.assertTrue(all(payload["status"] == "balls_found" for payload in payloads))
        final = results[-1]
        self.assertEqual(len(final.tracks), 1, msg=payloads[-1]["diagnostics"])
        self.assertEqual(final.tracks[0].track_id, 1)
        self.assertGreaterEqual(final.tracks[0].hits, 4)

    def test_missing_ball_mid_sequence_is_tolerated(self) -> None:
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        directory = Path(temp.name)

        paths = []
        for index in range(7):
            # Confirmed first (frames 0-2), then genuinely absent for two frames (3-4).
            colours = [] if index in (3, 4) else [BALL_COLOURS["red"]]
            frame, _ = render_pool_frame(colours, centres=[(260, 200)], seed=index)
            path = directory / f"seq-{index}.png"
            self.assertTrue(cv2.imwrite(str(path), frame))
            paths.append(path)

        results, payloads = bt.track_frames(paths)
        states = [result.tracks[0].state if result.tracks else None for result in results]
        self.assertEqual(states[:3], [bt.STATE_TENTATIVE, bt.STATE_TENTATIVE, bt.STATE_ACTIVE])
        self.assertEqual(states[4], bt.STATE_ACTIVE, "a two-frame occlusion keeps the track")
        self.assertTrue(results[4].tracks[0].misses >= 1)
        self.assertEqual(results[4].tracks[0].observed, False)

        identifiers = {track.track_id for result in results for track in result.tracks}
        self.assertEqual(identifiers, {1}, "the same ball must not get a second id")
        self.assertEqual([payload["status"] for payload in payloads[3:5]], ["no_balls", "no_balls"])
        self.assertGreaterEqual(results[-1].tracks[0].hits, 4)
        self.assertEqual(results[-1].tracks[0].misses, 0)


class CliTests(unittest.TestCase):
    def setUp(self) -> None:
        self._temp = tempfile.TemporaryDirectory()
        self.addCleanup(self._temp.cleanup)
        self.dir = Path(self._temp.name)

    def _payload(self, name: str, balls) -> Path:
        path = self.dir / name
        path.write_text(json.dumps(detections(balls)), encoding="utf-8")
        return path

    def _run(self, *args: str) -> subprocess.CompletedProcess:
        return subprocess.run([sys.executable, str(CLI), *args],
                              capture_output=True, text=True, check=False)

    def test_detections_mode(self) -> None:
        payloads = [self._payload(f"d{index}.json", [ball(100 + 10 * index, 100)])
                    for index in range(5)]
        out = self.dir / "tracks.json"

        proc = self._run("--detections", *[str(path) for path in payloads],
                         "--json", str(out), "--quiet")
        self.assertEqual(proc.returncode, 0, msg=proc.stderr)

        payload = json.loads(out.read_text(encoding="utf-8"))
        self.assertEqual(len(payload["frames"]), 5)
        self.assertEqual(payload["final"]["status"], bt.STATUS_TRACKED)
        self.assertEqual(payload["final"]["tracks"][0]["track_id"], 1)

    def test_empty_sequence_exit_code(self) -> None:
        payload = self._payload("empty.json", [])
        proc = self._run("--detections", str(payload), "--quiet")
        self.assertEqual(proc.returncode, 2, msg=proc.stderr)

    def test_failed_detection_exit_code(self) -> None:
        path = self.dir / "failed.json"
        path.write_text(json.dumps({"status": "processing_error", "error": "boom"}),
                        encoding="utf-8")
        out = self.dir / "tracks.json"

        proc = self._run("--detections", str(path), "--json", str(out), "--quiet")
        self.assertEqual(proc.returncode, 3)

        payload = json.loads(out.read_text(encoding="utf-8"))
        self.assertEqual(payload["final"]["status"], bt.STATUS_DETECTION_FAILED)

    def test_missing_payload_exit_code(self) -> None:
        proc = self._run("--detections", str(self.dir / "absent.json"), "--quiet")
        self.assertEqual(proc.returncode, 3)

    def test_frames_mode_integration(self) -> None:
        paths = []
        for index in range(4):
            frame, _ = render_pool_frame(
                [BALL_COLOURS["white"]], centres=[(200 + 20 * index, 220)], seed=index)
            path = self.dir / f"frame-{index}.png"
            self.assertTrue(cv2.imwrite(str(path), frame))
            paths.append(path)

        out = self.dir / "tracks.json"
        proc = self._run("--frames", *[str(path) for path in paths], "--json", str(out), "--quiet")

        self.assertEqual(proc.returncode, 0, msg=proc.stderr)
        payload = json.loads(out.read_text(encoding="utf-8"))
        self.assertEqual(payload["final"]["counts"]["tracks"], 1)
        self.assertEqual(len(payload["detections"]), 4)

    def test_config_override(self) -> None:
        payloads = [self._payload(f"d{index}.json", [ball(100, 100)])
                    for index in range(3)]
        config = self.dir / "config.json"
        config.write_text(json.dumps({"min_hits_active": 2}), encoding="utf-8")
        out = self.dir / "tracks.json"

        proc = self._run("--detections", *[str(path) for path in payloads],
                         "--config", str(config), "--json", str(out), "--quiet")
        self.assertEqual(proc.returncode, 0, msg=proc.stderr)

        payload = json.loads(out.read_text(encoding="utf-8"))
        self.assertEqual(payload["final"]["tracks"][0]["state"], bt.STATE_ACTIVE)
        self.assertEqual(payload["final"]["tracks"][0]["hits"], 3)


if __name__ == "__main__":
    unittest.main(verbosity=2)
