"""Tests for tools/replay_events.py: the stage that turns frames into payloads and payloads into
detections.

Until Phase 12 this module was only exercised by hand (the Phase 10 and 11 runs), which is exactly
the sort of gap that lets a reproducibility claim rot. These tests pin the pieces the evaluation
depends on: deterministic payload files, stable detections, the recorded configuration, the
`--only`/`--limit` selection and the failure paths.

The vision stage is exercised on tiny generated images (a flat colour, no table): the point is that
the plumbing runs and records what it saw, not that ball detection finds anything in a blank frame.
"""
from __future__ import annotations

import json
import sys
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory

sys.path.insert(0, str(Path(__file__).resolve().parent))
import corpus_fixture as fixture  # noqa: E402

from capture_corpus import Corpus, build_from_capture  # noqa: E402
from replay_events import (  # noqa: E402
    STAGE_DETECTION,
    STAGE_VISION,
    VOLATILE_DETECTION_KEYS,
    _detector_config,
    _frame_timestamp,
    frames_to_payloads,
    payloads_to_detections,
    read_payloads,
    redetect,
    replay,
    stable_detection,
    write_payloads,
)

import shot_events  # noqa: E402


def _payloads(count: int = 6) -> list[dict]:
    """Two balls tracked in a straight line, quiet for two frames then moving."""
    frames = []
    for index in range(count):
        offset = 0.0 if index < 2 else 6.0 * (index - 1)
        frames.append({
            "frame_index": index,
            "timestamp": f"t={index * 0.1:.3f}s",
            "tracking": {
                "status": "tracked",
                "tracks": [
                    {"track_id": 1, "colour_family": "white", "x": 40.0 + offset, "y": 30.0,
                     "radius": 9.0, "confidence": 0.9},
                    {"track_id": 2, "colour_family": "red", "x": 80.0 + offset, "y": 60.0,
                     "radius": 9.0, "confidence": 0.9},
                ],
            },
            "cue": {"status": "cue_detected", "stick_status": "detected"},
        })
    return frames


def _payload_corpus(tmp: str, count: int = 6) -> Corpus:
    """A payload-only corpus on disk, so the replay's payload intake is what is tested."""
    folder = Path(tmp) / "corpus"
    (folder / "payloads").mkdir(parents=True, exist_ok=True)
    write_payloads(folder / "payloads" / "s1.jsonl", _payloads(count))
    document = {
        "format": "capture-corpus", "version": 1, "name": "payload-fixture",
        "provenance": "synthetic", "root": ".", "source": {}, "raw_policy": {},
        "sequences": [{"id": "s1", "split": "dev", "scenario": ["synthetic"], "frames": [],
                       "payloads": "payloads/s1.jsonl"}],
    }
    (folder / "corpus.json").write_text(json.dumps(document), encoding="utf-8")
    return Corpus.from_dict(document)


class PayloadIOTests(unittest.TestCase):
    def test_round_trip(self):
        with TemporaryDirectory() as tmp:
            path = Path(tmp) / "nested" / "payloads.jsonl"
            write_payloads(path, _payloads(3))
            loaded = read_payloads(path)
        self.assertEqual([frame["frame_index"] for frame in loaded], [0, 1, 2])
        self.assertEqual(loaded[0]["cue"]["status"], "cue_detected")

    def test_blank_lines_are_ignored(self):
        with TemporaryDirectory() as tmp:
            path = Path(tmp) / "payloads.jsonl"
            path.write_text(json.dumps({"frame_index": 0}) + "\n\n\n", encoding="utf-8")
            self.assertEqual(len(read_payloads(path)), 1)

    def test_files_are_byte_stable(self):
        with TemporaryDirectory() as tmp:
            first, second = Path(tmp) / "a.jsonl", Path(tmp) / "b.jsonl"
            write_payloads(first, _payloads())
            write_payloads(second, _payloads())
            self.assertEqual(first.read_bytes(), second.read_bytes())


class TimestampTests(unittest.TestCase):
    def test_a_recorded_timestamp_wins(self):
        self.assertEqual(_frame_timestamp(3, "2026-12-25T10:00:00+00:00", 30.0),
                         "2026-12-25T10:00:00+00:00")

    def test_a_stated_rate_is_derived(self):
        self.assertEqual(_frame_timestamp(3, None, 10.0), "t=0.300s")
        self.assertEqual(_frame_timestamp(0, None, 25.0), "t=0.000s")

    def test_no_rate_means_no_timestamp(self):
        self.assertIsNone(_frame_timestamp(3, None, None))
        self.assertIsNone(_frame_timestamp(3, None, 0.0))


class DetectorConfigTests(unittest.TestCase):
    def test_defaults_come_with_a_source_label(self):
        config, source = _detector_config(None)
        self.assertEqual(source, "replay:defaults")
        self.assertEqual(config.min_frames, shot_events.ShotEventConfig().min_frames)

    def test_a_file_override_is_read_and_labelled(self):
        with TemporaryDirectory() as tmp:
            path = Path(tmp) / "shot.json"
            path.write_text(json.dumps({"min_shot_confidence": 0.8}), encoding="utf-8")
            config, source = _detector_config(str(path))
        self.assertEqual(config.min_shot_confidence, 0.8)
        self.assertEqual(source, f"file:{path}")

    def test_a_non_object_config_is_refused(self):
        with TemporaryDirectory() as tmp:
            path = Path(tmp) / "shot.json"
            path.write_text(json.dumps([1, 2]), encoding="utf-8")
            with self.assertRaises(ValueError):
                _detector_config(str(path))


class StableDetectionTests(unittest.TestCase):
    def test_volatile_keys_are_dropped(self):
        payload = {"status": "no_event", "processed_at": "whenever", "events": []}
        cleaned = stable_detection(payload)
        self.assertNotIn("processed_at", cleaned)
        self.assertIn("processed_at", VOLATILE_DETECTION_KEYS)
        self.assertEqual(cleaned["status"], "no_event")

    def test_detections_are_reproducible(self):
        config = shot_events.ShotEventConfig()
        first = payloads_to_detections(_payloads(), config)
        second = payloads_to_detections(_payloads(), config)
        first.pop("replay")
        second.pop("replay")
        self.assertEqual(json.dumps(first, sort_keys=True), json.dumps(second, sort_keys=True))

    def test_the_replay_block_records_the_source(self):
        detection = payloads_to_detections(_payloads(), shot_events.ShotEventConfig(), "unit-test")
        self.assertEqual(detection["replay"]["config_source"], "unit-test")
        self.assertEqual(detection["replay"]["frames"], 6)
        self.assertIn("elapsed_ms", detection["replay"])


class ReplayTests(unittest.TestCase):
    def test_a_payload_only_replay_writes_payloads_detections_and_a_run(self):
        with TemporaryDirectory() as tmp:
            corpus = _payload_corpus(tmp)
            report = replay(corpus, Path(tmp) / "run", root=Path(tmp) / "corpus", progress=False)
            run = json.loads((Path(tmp) / "run" / "run.json").read_text())
            detection = json.loads((Path(tmp) / "run" / "detections" / "s1.json").read_text())
            payloads = read_payloads(Path(tmp) / "run" / "payloads" / "s1.jsonl")

        self.assertEqual(report["stage"], STAGE_DETECTION)
        self.assertEqual(run["format"], "capture-replay")
        self.assertEqual(run["corpus"]["fingerprint"], corpus.fingerprint())
        self.assertEqual(run["detector_config_source"], "replay:defaults")
        self.assertEqual(run["sequences"][0]["sequence_id"], "s1")
        self.assertEqual(len(payloads), 6)
        self.assertIn(detection["status"], ("no_event", "motion_possible", "shot_likely"))
        self.assertNotIn("processed_at", detection)

    def test_two_replays_are_identical_apart_from_the_measured_time(self):
        with TemporaryDirectory() as tmp:
            corpus = _payload_corpus(tmp)
            root = Path(tmp) / "corpus"
            replay(corpus, Path(tmp) / "a", root=root, progress=False)
            replay(corpus, Path(tmp) / "b", root=root, progress=False)
            a_payloads = (Path(tmp) / "a" / "payloads" / "s1.jsonl").read_bytes()
            b_payloads = (Path(tmp) / "b" / "payloads" / "s1.jsonl").read_bytes()
            a = json.loads((Path(tmp) / "a" / "detections" / "s1.json").read_text())
            b = json.loads((Path(tmp) / "b" / "detections" / "s1.json").read_text())
        self.assertEqual(a_payloads, b_payloads)
        a.pop("replay")
        b.pop("replay")
        self.assertEqual(json.dumps(a, sort_keys=True), json.dumps(b, sort_keys=True))

    def test_a_config_override_is_recorded(self):
        with TemporaryDirectory() as tmp:
            corpus = _payload_corpus(tmp)
            path = Path(tmp) / "shot.json"
            path.write_text(json.dumps({"min_frames": 6}), encoding="utf-8")
            report = replay(corpus, Path(tmp) / "run", root=Path(tmp) / "corpus",
                            detector_config=str(path), progress=False)
        self.assertEqual(report["detector_config"]["min_frames"], 6)
        self.assertEqual(report["detector_config_source"], f"file:{path}")

    def test_only_and_limit_select_windows(self):
        with TemporaryDirectory() as tmp:
            corpus = _payload_corpus(tmp)
            root = Path(tmp) / "corpus"
            only = replay(corpus, Path(tmp) / "a", root=root, only=["s1"], progress=False)
            limited = replay(corpus, Path(tmp) / "b", root=root, limit=1, progress=False)
        self.assertEqual(only["totals"]["sequences"], 1)
        self.assertEqual(limited["totals"]["sequences"], 1)
        self.assertEqual([record["sequence_id"] for record in limited["sequences"]], ["s1"])

    def test_an_empty_selection_is_an_error(self):
        with TemporaryDirectory() as tmp:
            corpus = _payload_corpus(tmp)
            with self.assertRaises(ValueError):
                replay(corpus, Path(tmp) / "run", root=Path(tmp) / "corpus",
                       only=["missing"], progress=False)
            with self.assertRaises(ValueError):
                replay(corpus, Path(tmp) / "run", root=Path(tmp) / "corpus",
                       limit=0, progress=False)

    def test_a_missing_payload_file_is_an_error(self):
        with TemporaryDirectory() as tmp:
            corpus = _payload_corpus(tmp)
            (Path(tmp) / "corpus" / "payloads" / "s1.jsonl").unlink()
            with self.assertRaises(ValueError):
                replay(corpus, Path(tmp) / "run", root=Path(tmp) / "corpus", progress=False)

    def test_assume_fps_is_recorded_and_reaches_the_payloads(self):
        with TemporaryDirectory() as tmp:
            folder = Path(tmp) / "frames"
            fixture.write_frames(folder, count=3)
            corpus = build_from_capture(folder, recording="rec-1")
            report = replay(corpus, Path(tmp) / "run", root=folder, assume_fps=10.0,
                            use_cue=False, progress=False)
            name = f"{corpus.sequences[0].id}.jsonl"
            payloads = read_payloads(Path(tmp) / "run" / "payloads" / name)
        self.assertEqual(report["stage"], STAGE_VISION)
        self.assertEqual(report["detector_options"]["assume_fps"], 10.0)
        self.assertEqual([frame["timestamp"] for frame in payloads],
                         ["t=0.000s", "t=0.100s", "t=0.200s"])
        self.assertTrue(all(frame["cue"] is None for frame in payloads))
        self.assertEqual(payloads[0]["frame_index"], 0)
        self.assertEqual(payloads[0]["source_frame"], 0)
        self.assertIn("status", payloads[0]["tracking"])


class FrameStageTests(unittest.TestCase):
    def test_frames_become_payloads_with_the_pipeline(self):
        with TemporaryDirectory() as tmp:
            folder = Path(tmp) / "frames"
            fixture.write_frames(folder, count=2, size=(40, 30))
            corpus = build_from_capture(folder)
            payloads, timings = frames_to_payloads(
                corpus, corpus.sequences[0], folder, use_cue=False)
        self.assertEqual(len(payloads), 2)
        self.assertEqual(set(timings), {"detect", "track", "cue"})
        self.assertEqual(timings["cue"], 0.0)          # cue detection was switched off
        self.assertIsNone(payloads[0]["timestamp"])    # no rate stated, nothing invented
        self.assertIn("tracks", payloads[0]["tracking"])
        # the replay controls the payload index; the pipeline's own index follows the detector
        self.assertEqual([frame["frame_index"] for frame in payloads], [0, 1])
        self.assertEqual([frame["source_frame"] for frame in payloads], [0, 1])
        self.assertIn("status", payloads[0]["tracking"])

    def test_cue_evidence_is_recorded_when_switched_on(self):
        with TemporaryDirectory() as tmp:
            folder = Path(tmp) / "frames"
            fixture.write_frames(folder, count=2, size=(40, 30))
            corpus = build_from_capture(folder)
            payloads, _ = frames_to_payloads(corpus, corpus.sequences[0], folder, use_cue=True)
        self.assertIsInstance(payloads[0]["cue"], dict)
        self.assertIn("status", payloads[0]["cue"])


class RedetectTests(unittest.TestCase):
    def test_redetect_reproduces_the_detections(self):
        with TemporaryDirectory() as tmp:
            corpus = _payload_corpus(tmp)
            root = Path(tmp) / "corpus"
            replay(corpus, Path(tmp) / "run", root=root, progress=False)
            redetect(Path(tmp) / "run", Path(tmp) / "again")
            a = json.loads((Path(tmp) / "run" / "detections" / "s1.json").read_text())
            b = json.loads((Path(tmp) / "again" / "detections" / "s1.json").read_text())
            again_run = json.loads((Path(tmp) / "again" / "run.json").read_text())
        a.pop("replay")
        b.pop("replay")
        self.assertEqual(json.dumps(a, sort_keys=True), json.dumps(b, sort_keys=True))
        self.assertEqual(again_run["detector_config_source"], "replay:defaults")

    def test_an_override_config_is_used_and_recorded(self):
        with TemporaryDirectory() as tmp:
            corpus = _payload_corpus(tmp)
            replay(corpus, Path(tmp) / "run", root=Path(tmp) / "corpus", progress=False)
            path = Path(tmp) / "shot.json"
            path.write_text(json.dumps({"min_frames": 40}), encoding="utf-8")
            report = redetect(Path(tmp) / "run", Path(tmp) / "again", str(path))
            detection = json.loads((Path(tmp) / "again" / "detections" / "s1.json").read_text())
        self.assertEqual(report["detector_config_source"], f"file:{path}")
        self.assertEqual(report["stage"], STAGE_DETECTION)
        # six frames cannot satisfy min_frames=40, so the detector must abstain, not guess
        self.assertEqual(detection["status"], "insufficient_data")

    def test_a_directory_that_is_not_a_replay_is_refused(self):
        with TemporaryDirectory() as tmp:
            (Path(tmp) / "run.json").write_text(json.dumps({"format": "something-else"}),
                                                encoding="utf-8")
            with self.assertRaises(ValueError):
                redetect(Path(tmp), Path(tmp) / "out")


class CommandLineTests(unittest.TestCase):
    def test_replay_and_redetect_through_the_cli(self):
        import contextlib
        import io

        import replay_events

        with TemporaryDirectory() as tmp:
            folder = Path(tmp) / "corpus"
            (folder / "payloads").mkdir(parents=True)
            write_payloads(folder / "payloads" / "s1.jsonl", _payloads())
            (folder / "corpus.json").write_text(json.dumps({
                "format": "capture-corpus", "version": 1, "name": "cli", "provenance": "synthetic",
                "root": ".", "source": {}, "raw_policy": {},
                "sequences": [{"id": "s1", "split": "dev", "scenario": [], "frames": [],
                               "payloads": "payloads/s1.jsonl"}],
            }), encoding="utf-8")

            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                code = replay_events.main(["replay", "--corpus", str(folder / "corpus.json"),
                                           "--out", str(Path(tmp) / "run"), "--quiet"])
            self.assertEqual(code, 0)
            self.assertIn("detection-only", out.getvalue())

            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                code = replay_events.main(["redetect", "--run", str(Path(tmp) / "run"),
                                           "--out", str(Path(tmp) / "again")])
            self.assertEqual(code, 0)
            self.assertIn("re-detected 1 sequence", out.getvalue())

    def test_a_bad_corpus_is_a_clean_error(self):
        import contextlib
        import io

        import replay_events

        with TemporaryDirectory() as tmp:
            path = Path(tmp) / "corpus.json"
            path.write_text(json.dumps({"format": "nope"}), encoding="utf-8")
            stderr = io.StringIO()
            with contextlib.redirect_stderr(stderr):
                code = replay_events.main(["replay", "--corpus", str(path),
                                           "--out", str(Path(tmp) / "run")])
        self.assertEqual(code, 2)
        self.assertIn("replay error", stderr.getvalue())


if __name__ == "__main__":
    unittest.main()
