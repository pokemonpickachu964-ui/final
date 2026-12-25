"""Tests for :mod:`tools.session_log` -- the bounded session history.

The log is tested on its own (hand-written entries) and on real detector output, because the two
components are meant to be independent: the logger must work for any entry with a status and a
timestamp, not only for ``shot_events`` payloads.
"""

from __future__ import annotations

import contextlib
import io
import json
import sys
import tempfile
import threading
import time
import unittest
from pathlib import Path
from unittest import mock

TOOLS = Path(__file__).resolve().parents[1] / "tools"
sys.path.insert(0, str(TOOLS))
sys.path.insert(0, str(Path(__file__).resolve().parent))

import session_log  # noqa: E402
import shot_events  # noqa: E402
import shot_scene  # noqa: E402


def make_event(**overrides):
    event = {
        "event_id": 1,
        "status": shot_events.STATUS_SHOT_LIKELY,
        "kind": shot_events.REASON_SHOT,
        "confidence": 0.78,
        "started_at": shot_scene.timestamp(3),
        "ended_at": shot_scene.timestamp(9),
        "start_frame": 3,
        "end_frame": 9,
        "steps": 6,
        "tracks": [
            {"track_id": 1, "colour_family": "white", "from": [120.0, 110.0],
             "to": [180.0, 100.0], "displacement_px": 60.8, "displacement_radii": 6.76,
             "relative_radii": 6.7},
            {"track_id": 2, "colour_family": "yellow", "from": [170.0, 110.0],
             "to": [120.0, 130.0], "displacement_px": 54.0, "displacement_radii": 6.0,
             "relative_radii": 5.9},
        ],
        "cue": {"stick_before": True, "stick_after": False, "score": 1.0,
                "cue_ball": [120.0, 110.0, 9.0]},
        "evidence": {"peak_speed_radii": 3.1, "moving_balls_max": 2},
        "reasons": [shot_events.REASON_SHOT],
        "ended_by_failure": False,
        "complete": True,
    }
    event.update(overrides)
    return event


def make_result(events=None):
    return {
        "status": shot_events.STATUS_SHOT_LIKELY,
        "found": True,
        "events": events if events is not None else [make_event()],
        "counts": {"events": 1, "shots": 1, "frames_received": 12, "frames_used": 12,
                   "frames_failed": 0, "steps_measured": 11, "steps_skipped": 0,
                   "dropped_frames": 0},
        "started_at": shot_scene.timestamp(0),
        "processed_at": shot_scene.timestamp(12),
    }


class EntryTests(unittest.TestCase):
    """What one entry contains."""

    def test_entry_from_event_keeps_the_numbers(self):
        entry = session_log.entry_from_event(make_event(), sequence=4)

        self.assertEqual(4, entry.sequence)
        self.assertEqual(session_log.KIND_EVENT, entry.kind)
        self.assertEqual(shot_events.STATUS_SHOT_LIKELY, entry.status)
        self.assertAlmostEqual(0.78, entry.confidence, places=4)
        self.assertEqual(1, entry.event_id)
        self.assertEqual(3, entry.start_frame)
        self.assertEqual(9, entry.end_frame)
        self.assertEqual(2, len(entry.tracks))
        self.assertTrue(entry.started_at.startswith("2026-12-25T"))
        self.assertTrue(entry.recorded_at)

    def test_summary_line_describes_the_event(self):
        entry = session_log.entry_from_event(make_event())
        self.assertIn("shot_likely", entry.summary)
        self.assertIn("sudden_motion", entry.summary)
        self.assertIn("2 ball(s)", entry.summary)

    def test_positions_can_be_dropped(self):
        config = session_log.LogConfig(include_positions=False)
        entry = session_log.entry_from_event(make_event(), config=config)

        for track in entry.tracks:
            self.assertNotIn("from", track)
            self.assertNotIn("to", track)
            self.assertIn("track_id", track)
            self.assertIn("displacement_radii", track)
        self.assertIsNotNone(entry.cue)
        self.assertNotIn("cue_ball", entry.cue)

    def test_evidence_can_be_dropped(self):
        config = session_log.LogConfig(include_evidence=False)
        entry = session_log.entry_from_event(make_event(), config=config)

        self.assertEqual({}, entry.evidence)

    def test_a_long_summary_is_clipped(self):
        config = session_log.LogConfig(summary_chars=24)
        long_event = make_event(kind="x" * 200)
        entry = session_log.entry_from_event(long_event, config=config)

        self.assertLessEqual(len(entry.summary), 24)
        self.assertTrue(entry.summary.endswith("\u2026"))

    def test_missing_fields_are_tolerated(self):
        entry = session_log.entry_from_event({"status": "no_event"})

        self.assertEqual("no_event", entry.status)
        self.assertEqual(0.0, entry.confidence)
        self.assertIsNone(entry.event_id)
        self.assertEqual((), entry.tracks)

    def test_line_is_one_json_object(self):
        line = session_log.entry_from_event(make_event(), sequence=2).as_line()

        self.assertNotIn("\n", line)
        payload = json.loads(line)
        self.assertEqual(2, payload["sequence"])
        self.assertEqual(shot_events.STATUS_SHOT_LIKELY, payload["status"])

    def test_result_becomes_entries_in_order(self):
        entries = session_log.entries_from_result(make_result())

        self.assertEqual([session_log.KIND_EVENT, session_log.KIND_SESSION],
                         [entry.kind for entry in entries])
        self.assertEqual([1, 2], [entry.sequence for entry in entries])
        self.assertIn("12 frame(s)", entries[1].summary)


class LogTests(unittest.TestCase):
    """Retention, ordering, thread safety and non-blocking behaviour."""

    def test_append_and_recent_order(self):
        log = session_log.SessionLog(session_log.LogConfig(max_entries=10))
        for index in range(3):
            self.assertTrue(log.append(
                session_log.entry_from_event(make_event(event_id=index + 1), sequence=index)))

        recent = log.recent()
        self.assertEqual([0, 1, 2], [entry["sequence"] for entry in recent])
        self.assertEqual([1, 2, 3], [entry["event_id"] for entry in recent])
        self.assertEqual(2, len(log.recent(2)))
        self.assertEqual([], log.recent(0))

    def test_retention_bounds_memory_and_counts_evictions(self):
        log = session_log.SessionLog(session_log.LogConfig(max_entries=3))
        for index in range(5):
            log.append(session_log.entry_from_event(make_event(), sequence=index))

        self.assertEqual(3, len(log))
        self.assertEqual(2, log.dropped_entries)
        self.assertEqual([2, 3, 4], log.sequences)
        self.assertTrue(log.summary()["retention"]["full"])

    def test_sequences_advance_when_events_are_appended(self):
        log = session_log.SessionLog()
        self.assertTrue(log.append_event(make_event()))
        self.assertTrue(log.append_event(make_event(event_id=2)))

        self.assertEqual([1, 2], log.sequences)

    def test_record_result_stores_every_entry(self):
        log = session_log.SessionLog()
        stored = log.record_result(make_result(events=[make_event(), make_event(event_id=2)]))

        self.assertEqual(3, stored)
        self.assertEqual([session_log.KIND_EVENT, session_log.KIND_EVENT,
                          session_log.KIND_SESSION],
                         [entry["kind"] for entry in log.recent()])

    def test_append_after_close_is_refused(self):
        log = session_log.SessionLog()
        log.close()

        self.assertFalse(log.append_event(make_event()))
        log.close()   # idempotent

    def test_append_refuses_a_dict(self):
        log = session_log.SessionLog()
        with self.assertRaises(TypeError):
            log.append({"status": "shot_likely"})

    def test_concurrent_appends_are_all_kept(self):
        log = session_log.SessionLog(session_log.LogConfig(max_entries=500))

        def worker(offset: int) -> None:
            for index in range(25):
                log.append(session_log.entry_from_event(
                    make_event(), sequence=offset * 25 + index))

        threads = [threading.Thread(target=worker, args=(index,)) for index in range(4)]
        for thread in threads:
            thread.start()
        for thread in threads:
            thread.join()

        self.assertEqual(100, len(log))
        self.assertEqual(100, len(set(log.sequences)))
        self.assertEqual(0, log.dropped_entries)

    def test_slow_writer_drops_instead_of_blocking(self):
        config = session_log.LogConfig(max_entries=500, queue_size=2)
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory) / "log.jsonl"
            with mock.patch.object(session_log.SessionLog, "_write_loop", lambda self: None):
                log = session_log.SessionLog(config, path=path)
                started = time.monotonic()
                for index in range(200):
                    log.append(session_log.entry_from_event(make_event(), sequence=index))
                elapsed = time.monotonic() - started

                self.assertLess(elapsed, 0.5, "appending must not wait for the disk")
                self.assertGreater(log.dropped_file_entries, 0)
                self.assertEqual(200, len(log), "memory keeps everything regardless of the disk")
                log.close()

    def test_note_is_a_session_entry(self):
        log = session_log.SessionLog()
        self.assertTrue(log.note("no_event", "nothing moved for 40 frames"))

        entry = log.recent()[0]
        self.assertEqual(session_log.KIND_SESSION, entry["kind"])
        self.assertEqual("no_event", entry["status"])

    def test_summary_counts_statuses_and_kinds(self):
        log = session_log.SessionLog(session_log.LogConfig(max_entries=10))
        log.append_event(make_event())
        log.append_event(make_event(status=shot_events.STATUS_MOTION_POSSIBLE))
        log.note(shot_events.STATUS_NO_EVENT, "quiet")

        summary = log.summary()
        self.assertEqual(3, summary["total"])
        self.assertEqual(1, summary["counts"]["status"][shot_events.STATUS_SHOT_LIKELY])
        self.assertEqual(1, summary["counts"]["status"][shot_events.STATUS_MOTION_POSSIBLE])
        self.assertEqual(1, summary["counts"]["kind"][session_log.KIND_SESSION])
        self.assertEqual(3, len(summary["recent"]))

    def test_summary_bounds_the_recent_list(self):
        log = session_log.SessionLog(session_log.LogConfig(max_entries=50, summary_limit=2))
        for index in range(6):
            log.append(session_log.entry_from_event(make_event(), sequence=index))

        summary = log.summary()
        self.assertEqual(6, summary["total"])
        self.assertEqual([4, 5], [entry["sequence"] for entry in summary["recent"]])

    def test_privacy_block_is_explicit(self):
        log = session_log.SessionLog()
        privacy = log.summary()["privacy"]

        self.assertFalse(privacy["stores_images"])
        self.assertFalse(privacy["stores_screenshots"])
        self.assertFalse(privacy["stores_video"])
        self.assertIn("no pixels", privacy["note"])

    def test_entries_never_carry_pixels_or_frame_paths(self):
        log = session_log.SessionLog()
        log.record_result(make_result())
        line = json.dumps(log.recent())

        for forbidden in ("png", "jpg", "screenshot", "frame_path", "video", "base64"):
            self.assertNotIn(forbidden, line.lower())


class FileTests(unittest.TestCase):
    """The JSONL file: content, flushing, closing and the size cap."""

    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.path = Path(self.directory.name) / "events.jsonl"

    def tearDown(self):
        self.directory.cleanup()

    def test_entries_are_written_and_flushed(self):
        log = session_log.SessionLog(session_log.LogConfig(max_entries=10), path=self.path)
        log.append_event(make_event())
        log.append_event(make_event(event_id=2))
        self.assertTrue(log.flush(2.0))
        log.close()

        lines = self.path.read_text(encoding="utf-8").splitlines()
        self.assertEqual(2, len(lines))
        payloads = [json.loads(line) for line in lines]
        self.assertEqual([1, 2], [entry["event_id"] for entry in payloads])
        self.assertEqual(2, log.summary()["retention"]["written_lines"])

    def test_close_is_idempotent_and_the_file_survives(self):
        log = session_log.SessionLog(path=self.path)
        log.append_event(make_event())
        log.close()
        log.close()

        self.assertEqual(1, len(self.path.read_text(encoding="utf-8").splitlines()))

    def test_the_file_is_bounded(self):
        config = session_log.LogConfig(max_entries=5, max_file_bytes=1024)
        log = session_log.SessionLog(config, path=self.path)
        for index in range(20):
            log.note("no_event", f"entry {index:02d} " + "x" * 200)
        log.flush(2.0)
        log.close()

        lines = self.path.read_text(encoding="utf-8").splitlines()
        self.assertLessEqual(len(lines), config.max_entries)
        self.assertLessEqual(self.path.stat().st_size, config.max_file_bytes + 400)
        newest = json.loads(lines[-1])
        self.assertIn("entry 19", newest["summary"])

    def test_file_contains_only_numbers_and_ids(self):
        log = session_log.SessionLog(path=self.path)
        log.record_result(make_result())
        log.flush(2.0)
        log.close()

        text = self.path.read_text(encoding="utf-8")
        payload = json.loads(text.splitlines()[0])
        self.assertEqual(["colour_family", "displacement_px", "displacement_radii", "from",
                          "relative_radii", "to", "track_id"],
                         sorted(payload["tracks"][0]))
        self.assertNotIn("data:image", text)

    def test_flush_without_a_file_is_a_no_op(self):
        log = session_log.SessionLog()
        self.assertTrue(log.flush(0.1))


class ConfigTests(unittest.TestCase):

    def test_defaults(self):
        config = session_log.LogConfig()

        self.assertEqual(200, config.max_entries)
        self.assertEqual(1_000_000, config.max_file_bytes)
        self.assertTrue(config.include_positions)

    def test_round_trip_and_unknown_key(self):
        config = session_log.LogConfig(max_entries=25, include_positions=False)
        self.assertEqual(config, session_log.LogConfig.from_dict(json.loads(
            json.dumps(config.to_dict()))))

        with self.assertRaises(ValueError):
            session_log.LogConfig.from_dict({"nope": 1})

    def test_invalid_values_are_refused(self):
        for case in ({"max_entries": 0}, {"max_file_bytes": 10}, {"queue_size": 0},
                     {"summary_limit": -1}, {"summary_chars": 2}):
            with self.assertRaises(ValueError, msg=str(case)):
                session_log.LogConfig(**case)


class DetectorIntegrationTests(unittest.TestCase):
    """Real detector output in, log out."""

    def test_a_break_is_logged_with_its_tracks(self):
        result = shot_events.detect_from_payloads(shot_scene.sudden_break()).as_dict()
        log = session_log.SessionLog(session_log.LogConfig(max_entries=10))

        stored = log.record_result(result)
        self.assertEqual(2, stored)

        event = log.recent()[0]
        self.assertEqual(shot_events.STATUS_SHOT_LIKELY, event["status"])
        self.assertGreaterEqual(len(event["tracks"]), 2)
        self.assertIn("from", event["tracks"][0])
        self.assertTrue(event["started_at"])

    def test_a_quiet_session_is_logged_as_a_note(self):
        result = shot_events.detect_from_payloads(shot_scene.stationary()).as_dict()
        log = session_log.SessionLog()

        log.record_result(result)

        entries = log.recent()
        self.assertEqual(1, len(entries))
        self.assertEqual(session_log.KIND_SESSION, entries[0]["kind"])
        self.assertEqual(shot_events.STATUS_NO_EVENT, entries[0]["status"])

    def test_a_failure_result_is_logged_without_events(self):
        result = shot_events.detect_from_payloads(
            shot_scene.with_failures(shot_scene.sudden_break(), range(12))).as_dict()
        log = session_log.SessionLog()

        log.record_result(result)

        entry = log.recent()[0]
        self.assertEqual(shot_events.STATUS_PROCESSING_ERROR, entry["status"])
        self.assertEqual([], entry["tracks"])


class CliTests(unittest.TestCase):

    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.root = Path(self.directory.name)

    def tearDown(self):
        self.directory.cleanup()

    def test_summary_is_written_and_the_log_appended(self):
        result = shot_events.detect_from_payloads(shot_scene.sudden_break()).as_dict()
        source = self.root / "events.json"
        source.write_text(json.dumps(result), encoding="utf-8")
        summary = self.root / "summary.json"
        log_path = self.root / "log.jsonl"

        code = session_log.main(["--input", str(source), "--json", str(summary),
                                 "--append-to", str(log_path), "--quiet"])

        self.assertEqual(0, code)
        payload = json.loads(summary.read_text(encoding="utf-8"))
        self.assertEqual(2, payload["total"])
        self.assertEqual(2, len(log_path.read_text(encoding="utf-8").splitlines()))

    def test_no_positions_reaches_the_file(self):
        result = shot_events.detect_from_payloads(shot_scene.sudden_break()).as_dict()
        source = self.root / "events.json"
        source.write_text(json.dumps(result), encoding="utf-8")
        log_path = self.root / "log.jsonl"

        code = session_log.main(["--input", str(source), "--append-to", str(log_path),
                                 "--no-positions", "--quiet"])

        self.assertEqual(0, code)
        first = json.loads(log_path.read_text(encoding="utf-8").splitlines()[0])
        self.assertNotIn("from", first["tracks"][0])

    def test_keep_bounds_the_log(self):
        events = [make_event(event_id=index + 1) for index in range(6)]
        source = self.root / "events.json"
        source.write_text(json.dumps(make_result(events=events)), encoding="utf-8")
        summary = self.root / "summary.json"

        code = session_log.main(["--input", str(source), "--json", str(summary),
                                 "--keep", "3", "--quiet"])

        self.assertEqual(0, code)
        payload = json.loads(summary.read_text(encoding="utf-8"))
        self.assertEqual(3, payload["total"])
        # six events plus the session line, kept three: four evictions, all counted.
        self.assertEqual(4, payload["dropped_entries"])

    def test_missing_input_exits_3(self):
        errors = io.StringIO()
        with contextlib.redirect_stderr(errors):
            code = session_log.main(["--input", str(self.root / "nope.json")])

        self.assertEqual(3, code)
        self.assertIn("could not read", errors.getvalue())

    def test_non_object_input_exits_3(self):
        source = self.root / "list.json"
        source.write_text("[]", encoding="utf-8")
        errors = io.StringIO()
        with contextlib.redirect_stderr(errors):
            code = session_log.main(["--input", str(source)])

        self.assertEqual(3, code)
        self.assertIn("must be a JSON object", errors.getvalue())


if __name__ == "__main__":
    unittest.main()
