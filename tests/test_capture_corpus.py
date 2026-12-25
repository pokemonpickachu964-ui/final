"""Tests for tools/capture_corpus.py: grouping, hashing, storage policy and cleanup."""
from __future__ import annotations

import json
import sys
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory

sys.path.insert(0, str(Path(__file__).resolve().parent))
import corpus_fixture as fixture  # noqa: E402

from capture_corpus import (  # noqa: E402
    Corpus,
    CorpusError,
    accept,
    build_from_capture,
    build_from_spec,
    clean_raw,
    copy_raw,
    base_path,
    extract_video,
    is_inside_repository,
    purge,
    relative_root,
    scan_frames,
    sha256_file,
    verify,
)


class ScanningTests(unittest.TestCase):
    def test_groups_by_clip_and_frame(self):
        with TemporaryDirectory() as tmp:
            fixture.write_dataset(tmp, clip="table", frames=[0, 1, 5])
            scan = scan_frames(tmp)
        self.assertEqual(list(scan), ["table"])
        self.assertEqual(sorted(scan["table"]), [0, 1, 5])

    def test_duplicate_copies_resolve_to_one_deterministic_file(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / "a-0001_jpg.rf.ff.jpg").write_bytes(b"second")
            (root / "a-0001_jpg.rf.00.jpg").write_bytes(b"first")
            scan = scan_frames(root)
        self.assertEqual(scan["a"][1].name, "a-0001_jpg.rf.00.jpg")

    def test_ignores_files_that_do_not_match(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            (root / "notes.txt").write_text("x")
            (root / "no-frame-number.jpg").write_bytes(b"x")
            self.assertEqual(scan_frames(root), {})


class BuildTests(unittest.TestCase):
    def test_build_records_hashes_sizes_and_order(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            fixture.write_dataset(root, clip="clip", frames=range(0, 4))
            spec = fixture.spec_for("t", "clip", [{"id": "s1", "range": [1, 3], "split": "dev"}])
            corpus = build_from_spec(spec, root)
            document = corpus.as_dict()

        sequence = document["sequences"][0]
        self.assertEqual([frame["index"] for frame in sequence["frames"]], [0, 1, 2])
        self.assertEqual([frame["source_frame"] for frame in sequence["frames"]], [1, 2, 3])
        self.assertTrue(all(frame["sha256"] for frame in sequence["frames"]))
        self.assertEqual(sequence["capture"]["resolution"], [32, 44])
        self.assertEqual(document["totals"]["sequences"], 1)

    def test_missing_frame_is_an_error(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            fixture.write_dataset(root, clip="clip", frames=range(0, 3))
            spec = fixture.spec_for("t", "clip", [{"id": "s1", "range": [0, 5]}])
            with self.assertRaises(CorpusError) as caught:
                build_from_spec(spec, root)
        self.assertIn("not present", str(caught.exception))

    def test_unknown_provenance_is_rejected(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            fixture.write_dataset(root, clip="clip", frames=range(0, 3))
            spec = fixture.spec_for("t", "clip", [{"id": "s1", "range": [0, 2]}],
                                    provenance="maybe")
            with self.assertRaises(CorpusError):
                build_from_spec(spec, root)

    def test_ambiguous_clip_name_is_rejected(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            fixture.write_dataset(root, clip="table-one", frames=range(0, 3))
            fixture.write_dataset(root, clip="table-two", frames=range(0, 3))
            spec = fixture.spec_for("t", "table", [{"id": "s1", "range": [0, 2]}])
            with self.assertRaises(CorpusError) as caught:
                build_from_spec(spec, root)
        self.assertIn("several clips", str(caught.exception))

    def test_fingerprint_ignores_creation_time_and_raw_policy(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            fixture.write_dataset(root, clip="clip", frames=range(0, 3))
            spec = fixture.spec_for("t", "clip", [{"id": "s1", "range": [0, 2]}])
            first = build_from_spec(spec, root)
            second = build_from_spec(spec, root)
            before = first.fingerprint()
            first.created_at = "2030-01-01T00:00:00+00:00"
            first.raw_policy = {"stored": True, "copied_to": "/tmp/x"}
            self.assertEqual(before, second.fingerprint())
            self.assertEqual(before, first.fingerprint())

    def test_fingerprint_changes_when_a_frame_changes(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            fixture.write_dataset(root, clip="clip", frames=range(0, 3))
            spec = fixture.spec_for("t", "clip", [{"id": "s1", "range": [0, 2]}])
            corpus = build_from_spec(spec, root)
            before = corpus.fingerprint()
            changed = fixture.spec_for("t", "clip", [{"id": "s1", "range": [0, 1]}])
            after = build_from_spec(changed, root).fingerprint()
        self.assertNotEqual(before, after)

    def test_check_rejects_both_frames_and_payloads(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            fixture.write_dataset(root, clip="clip", frames=range(0, 3))
            spec = fixture.spec_for("t", "clip", [{"id": "s1", "range": [0, 2]}])
            document = build_from_spec(spec, root).as_dict()
            document["sequences"][0]["payloads"] = "payloads/s1.jsonl"
            problems = Corpus.from_dict(document).check()
        self.assertTrue(any("both payloads and frames" in problem for problem in problems))

    def test_round_trip_through_json_keeps_the_fingerprint(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            fixture.write_dataset(root, clip="clip", frames=range(0, 4))
            spec = fixture.spec_for("t", "clip", [{"id": "s1", "range": [0, 3]}])
            corpus = build_from_spec(spec, root)
            restored = Corpus.from_dict(json.loads(json.dumps(corpus.as_dict())))
        self.assertEqual(corpus.fingerprint(), restored.fingerprint())
        self.assertEqual(restored.totals(), corpus.totals())

    def test_unsupported_version_is_rejected(self):
        with self.assertRaises(CorpusError):
            Corpus.from_dict({"format": "capture-corpus", "version": 99, "sequences": []})


class CaptureDirectoryTests(unittest.TestCase):
    def test_capture_directory_becomes_one_sequence(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            fixture.write_frames(root, count=5)
            corpus = build_from_capture(root, scenario=["aiming"], split="dev")
        self.assertEqual(len(corpus.sequences), 1)
        sequence = corpus.sequences[0]
        self.assertEqual(len(sequence.frames), 5)
        self.assertEqual(sequence.split, "dev")
        self.assertEqual(sequence.scenario, ("aiming",))
        self.assertEqual(corpus.provenance, "real")

    def test_capture_metadata_supplies_fps_and_timestamps(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            fixture.write_frames(root, count=3)
            (root / "capture.json").write_text(json.dumps({
                "fps": 30, "started_at": "2026-12-25T10:00:00+00:00",
                "region": [0, 0, 640, 480], "described_as": "phone mirror, 1080p",
            }), encoding="utf-8")
            corpus = build_from_capture(root)
        sequence = corpus.sequences[0]
        self.assertEqual(sequence.capture["fps"], 30)
        self.assertTrue(sequence.frames[1].timestamp.startswith("2026-12-25T10:00:00+00:00+"))
        self.assertEqual(corpus.source["described_as"], "phone mirror, 1080p")

    def test_capture_directory_without_metadata_records_no_fps(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            fixture.write_frames(root, count=3)
            corpus = build_from_capture(root)
        self.assertIsNone(corpus.sequences[0].capture.get("fps"))
        self.assertIsNone(corpus.sequences[0].frames[0].timestamp)

    def test_two_clips_in_one_directory_is_an_error(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            fixture.write_frames(root, count=2, name="a_{:05d}.png")
            fixture.write_frames(root, count=2, name="b_{:05d}.png")
            with self.assertRaises(CorpusError):
                build_from_capture(root)


class StoragePolicyTests(unittest.TestCase):
    def test_building_never_writes_an_image(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp) / "frames"
            fixture.write_dataset(root, clip="clip", frames=range(0, 3))
            before = sorted(path.name for path in root.iterdir())
            spec = fixture.spec_for("t", "clip", [{"id": "s1", "range": [0, 2]}])
            build_from_spec(spec, root)
            after = sorted(path.name for path in root.iterdir())
        self.assertEqual(before, after)

    def test_copy_raw_writes_a_manifest_and_clean_removes_exactly_that(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp) / "frames"
            fixture.write_dataset(root, clip="clip", frames=range(0, 3))
            spec = fixture.spec_for("t", "clip", [{"id": "s1", "range": [0, 2]}])
            corpus = build_from_spec(spec, root)
            look = Path(tmp) / "look"
            manifest = copy_raw(corpus, look, root)
            self.assertEqual(len(manifest["files"]), 3)
            self.assertTrue((look / "raw-manifest.json").is_file())
            self.assertEqual(len(list((look / "s1").iterdir())), 3)

            keep = look / "keep-me.txt"
            keep.write_text("not listed in the manifest")

            with self.assertRaises(CorpusError):
                clean_raw(look)
            report = clean_raw(look, confirmed=True)
            self.assertEqual(report["removed"], 3)
            self.assertEqual(len(report["kept"]), 1)
            self.assertFalse((look / "s1").exists())
            self.assertTrue(keep.is_file())

    def test_clean_refuses_a_directory_without_a_manifest(self):
        with TemporaryDirectory() as tmp:
            with self.assertRaises(CorpusError):
                clean_raw(tmp, confirmed=True)

    def test_copy_raw_reports_missing_frames_instead_of_failing(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp) / "frames"
            fixture.write_dataset(root, clip="clip", frames=range(0, 3))
            spec = fixture.spec_for("t", "clip", [{"id": "s1", "range": [0, 2]}])
            corpus = build_from_spec(spec, root)
            next(root.glob("*-0001_*.jpg")).unlink()
            manifest = copy_raw(corpus, Path(tmp) / "look", root)
        self.assertEqual(len(manifest["files"]), 2)
        self.assertTrue(any("missing" in note for note in manifest["skipped"]))


class VerifyTests(unittest.TestCase):
    def test_verify_accepts_an_untouched_corpus(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            fixture.write_dataset(root, clip="clip", frames=range(0, 3))
            spec = fixture.spec_for("t", "clip", [{"id": "s1", "range": [0, 2]}])
            corpus = build_from_spec(spec, root)
            report = verify(corpus, root)
        self.assertTrue(report["ok"])
        self.assertEqual(report["checked"], 3)

    def test_verify_detects_a_changed_frame(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            fixture.write_dataset(root, clip="clip", frames=range(0, 3))
            spec = fixture.spec_for("t", "clip", [{"id": "s1", "range": [0, 2]}])
            corpus = build_from_spec(spec, root)
            target = next(root.glob("*-0002_*.jpg"))
            target.write_bytes(b"different bytes")
            report = verify(corpus, root)
        self.assertFalse(report["ok"])
        self.assertEqual(report["changed"], 1)

    def test_verify_detects_a_missing_frame(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            fixture.write_dataset(root, clip="clip", frames=range(0, 3))
            spec = fixture.spec_for("t", "clip", [{"id": "s1", "range": [0, 2]}])
            corpus = build_from_spec(spec, root)
            next(root.glob("*-0000_*.jpg")).unlink()
            report = verify(corpus, root)
        self.assertEqual(report["missing"], 1)

    def test_sha256_matches_hashlib(self):
        import hashlib

        with TemporaryDirectory() as tmp:
            path = Path(tmp) / "x.bin"
            path.write_bytes(b"abc" * 1000)
            self.assertEqual(sha256_file(path), hashlib.sha256(b"abc" * 1000).hexdigest())


class _PayloadCorpusTests(unittest.TestCase):
    pass


class PayloadOnlyVerifyTests(unittest.TestCase):
    def test_payload_paths_resolve_against_the_corpus_root(self):
        with TemporaryDirectory() as tmp:
            folder = Path(tmp) / "synthetic"
            (folder / "payloads").mkdir(parents=True)
            (folder / "payloads" / "s1.jsonl").write_text(
                json.dumps({"frame_index": 0, "tracking": {"status": "tracked", "tracks": []}}) + "\n",
                encoding="utf-8")
            document = {
                "format": "capture-corpus", "version": 1, "name": "payloads",
                "provenance": "synthetic", "root": ".", "source": {}, "raw_policy": {},
                "sequences": [{"id": "s1", "split": "dev", "scenario": [], "frames": [],
                               "payloads": "payloads/s1.jsonl"}],
            }
            corpus = Corpus.from_dict(document)
            corpus_file = folder / "corpus.json"
            corpus_file.write_text(json.dumps(document), encoding="utf-8")
            report = verify(corpus, base_path(corpus, corpus_file))
            (folder / "payloads" / "s1.jsonl").unlink()
            missing = verify(corpus, base_path(corpus, corpus_file))
        self.assertTrue(report["ok"], report["problems"])
        self.assertEqual(report["checked"], 1)
        self.assertEqual(missing["missing"], 0)
        self.assertFalse(missing["ok"])


class RootTests(unittest.TestCase):
    def test_relative_root_is_portable(self):
        with TemporaryDirectory() as tmp:
            corpus_file = Path(tmp) / "a" / "b" / "corpus.json"
            corpus_file.parent.mkdir(parents=True)
            stored = relative_root(Path(tmp), corpus_file)

            class Stub:
                root = stored

            self.assertEqual(base_path(Stub(), corpus_file), Path(tmp).resolve())

    def test_override_wins(self):
        class Stub:
            root = "somewhere"

        self.assertEqual(base_path(Stub(), "corpus.json", override="/tmp"), Path("/tmp").resolve())


class CommandLineTests(unittest.TestCase):
    def test_build_list_and_verify_through_the_cli(self):
        import contextlib
        import io

        from capture_corpus import main

        with TemporaryDirectory() as tmp:
            root = Path(tmp) / "frames"
            fixture.write_dataset(root, clip="clip", frames=range(0, 4))
            spec_path = Path(tmp) / "spec.json"
            spec_path.write_text(json.dumps(fixture.spec_for(
                "cli", "clip", [{"id": "s1", "range": [0, 3]}], root=str(root))),
                encoding="utf-8")
            corpus_path = Path(tmp) / "docs" / "corpus.json"

            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                code = main(["build", "--spec", str(spec_path), "--root", str(root),
                             "--out", str(corpus_path)])
            self.assertEqual(code, 0)
            self.assertIn("1 sequence(s)", out.getvalue())

            document = json.loads(corpus_path.read_text())
            self.assertEqual(document["root"], Path(relative_root(root, corpus_path)).as_posix())

            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                code = main(["verify", "--corpus", str(corpus_path)])
            self.assertEqual(code, 0)
            self.assertIn("OK", out.getvalue())

            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                main(["list", "--corpus", str(corpus_path), "--json"])
            listed = json.loads(out.getvalue())
            self.assertEqual(listed["sequences"][0]["frames"], 4)

    def test_missing_input_is_a_clean_error(self):
        import contextlib
        import io

        from capture_corpus import main

        with TemporaryDirectory() as tmp:
            spec_path = Path(tmp) / "spec.json"
            spec_path.write_text(json.dumps(fixture.spec_for(
                "cli", "clip", [{"id": "s1", "range": [0, 1]}])), encoding="utf-8")
            stderr = io.StringIO()
            with contextlib.redirect_stderr(stderr):
                code = main(["build", "--spec", str(spec_path), "--root", tmp,
                             "--out", str(Path(tmp) / "c.json")])
        self.assertEqual(code, 2)
        self.assertIn("corpus error", stderr.getvalue())


class RealCorpusTests(unittest.TestCase):
    """The committed real corpus must stay reproducible: frames present and unchanged."""

    CORPUS = Path(__file__).resolve().parent.parent / "Documentation/Phase10/real/corpus.json"

    def test_committed_real_corpus_verifies(self):
        if not self.CORPUS.is_file():
            self.skipTest("no committed real corpus")
        corpus = Corpus.from_dict(json.loads(self.CORPUS.read_text()))
        report = verify(corpus, base_path(corpus, self.CORPUS))
        self.assertTrue(report["ok"], report["problems"][:3])
        self.assertGreater(report["checked"], 0)

    def test_committed_labels_are_bound_to_the_committed_corpus(self):
        from label_corpus import validate

        if not self.CORPUS.is_file():
            self.skipTest("no committed real corpus")
        labels_path = self.CORPUS.parent / "labels.json"
        corpus = Corpus.from_dict(json.loads(self.CORPUS.read_text()))
        problems, warnings = validate(corpus, json.loads(labels_path.read_text()))
        self.assertEqual(problems, [])
        self.assertEqual(warnings, [])


if __name__ == "__main__":
    unittest.main()


def _write_video(path: Path, frames: int = 30, fps: float = 10.0,
                 size: tuple[int, int] = (64, 48)) -> Path:
    """A container to decode, not footage: a colour ramp with a moving square."""
    import cv2
    import numpy as np

    path.parent.mkdir(parents=True, exist_ok=True)
    writer = cv2.VideoWriter(str(path), cv2.VideoWriter_fourcc(*"mp4v"), fps, size)
    for index in range(frames):
        frame = np.full((size[1], size[0], 3), (index * 8) % 255, np.uint8)
        x = 2 + index % max(1, size[0] - 12)
        cv2.rectangle(frame, (x, 10), (x + 8, 18), (255, 255, 255), -1)
        writer.write(frame)
    writer.release()
    return path


class VideoIntakeTests(unittest.TestCase):
    def test_extraction_writes_frames_and_metadata(self):
        with TemporaryDirectory() as tmp:
            video = _write_video(Path(tmp) / "rec.mp4", frames=20, fps=10.0)
            frames_dir = Path(tmp) / "frames"
            metadata = extract_video(video, frames_dir, step=2, recording="rec-1",
                                     licence="self-recorded", permission="operator",
                                     retain_until="2026-12-31", allow_delete=True)
            self.assertEqual(metadata["frame_stride"], 2)
            self.assertEqual(metadata["fps"], 10.0)
            self.assertEqual(metadata["sampled_fps"], 5.0)
            self.assertEqual(metadata["duration_s"], 2.0)
            self.assertEqual(metadata["resolution"], [64, 48])
            self.assertEqual(metadata["frames_written"], 10)
            self.assertEqual(len(list(frames_dir.glob("frame_*.png"))), 10)
            self.assertTrue((frames_dir / "capture.json").is_file())
            self.assertFalse(metadata["frames_inside_repository"])
            self.assertTrue(metadata["retention"]["allow_delete"])
            self.assertEqual(metadata["source_video_sha256"], sha256_file(video))

    def test_fps_override_wins_over_the_container(self):
        with TemporaryDirectory() as tmp:
            video = _write_video(Path(tmp) / "rec.mp4", frames=10, fps=10.0)
            metadata = extract_video(video, Path(tmp) / "f", fps_override=30.0)
        self.assertEqual(metadata["fps"], 30.0)
        self.assertEqual(metadata["sampled_fps"], 30.0)

    def test_max_frames_stops_the_extraction(self):
        with TemporaryDirectory() as tmp:
            video = _write_video(Path(tmp) / "rec.mp4", frames=30)
            metadata = extract_video(video, Path(tmp) / "f", max_frames=4)
        self.assertEqual(metadata["frames_written"], 4)

    def test_step_must_be_positive(self):
        with TemporaryDirectory() as tmp:
            video = _write_video(Path(tmp) / "rec.mp4", frames=5)
            with self.assertRaises(CorpusError):
                extract_video(video, Path(tmp) / "f", step=0)

    def test_a_non_video_file_is_rejected(self):
        with TemporaryDirectory() as tmp:
            path = Path(tmp) / "notes.mp4"
            path.write_text("not a video")
            with self.assertRaises(CorpusError):
                extract_video(path, Path(tmp) / "f")

    def test_frames_inside_the_repository_are_flagged(self):
        self.assertTrue(is_inside_repository(Path(__file__).resolve().parent))
        self.assertFalse(is_inside_repository("/tmp"))

    def test_the_cli_builds_a_corpus_from_a_video(self):
        import contextlib
        import io

        from capture_corpus import main

        with TemporaryDirectory() as tmp:
            video = _write_video(Path(tmp) / "rec.mp4", frames=20)
            frames_dir = Path(tmp) / "frames"
            corpus_path = Path(tmp) / "docs" / "corpus.json"
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                code = main(["build", "--from-video", str(video), "--frames-dir", str(frames_dir),
                             "--recording", "rec-7", "--split", "dev", "--step", "2",
                             "--licence", "self", "--permission", "operator",
                             "--allow-delete", "--out", str(corpus_path)])
            self.assertEqual(code, 0)
            corpus = Corpus.from_dict(json.loads(corpus_path.read_text()))
        self.assertEqual(corpus.sequences[0].recording, "rec-7")
        self.assertEqual(corpus.source["permission"], "operator")
        self.assertEqual(corpus.sequences[0].capture["sampled_fps"], 5.0)


def _acceptable_corpus(tmp: str, **overrides) -> tuple:
    """A corpus that passes every acceptance check, with hooks to break one thing.

    Eight windows (four dev, four holdout) from eight named recordings, so the label requirement
    (>= 3 breaks and >= 8 shots) can be met; each window is four tiny PNGs.
    """
    sequences = []
    root = None
    for index in range(8):
        folder = Path(tmp) / f"frames-{index}"
        fixture.write_frames(folder, count=4)
        split = overrides.get("split", "dev" if index < 4 else "holdout")
        built = build_from_capture(folder, split=split, recording=f"rec-{index + 1}")
        sequences.extend(built.sequences)
        root = root or folder
    corpus = build_from_capture(Path(tmp) / "frames-0", split="dev", recording="rec-1")
    corpus.sequences = tuple(sequences)
    corpus.source.update({
        "license": overrides.get("license", "self-recorded by the operator"),
        "permission": overrides.get("permission", "operator"),
        "retention": overrides.get("retention", {"delete_after": "2026-12-31",
                                                "allow_delete": True}),
    })
    for sequence in corpus.sequences:
        sequence.capture["fps"] = 30.0
        sequence.capture["sampled_fps"] = 30.0
        sequence.capture["duration_s"] = overrides.get("duration_s", 240.0)
        sequence.capture["resolution"] = [640, 480]
        if overrides.get("drop_recordings"):
            sequence.recording = None
    return corpus, root


def _enough_labels(corpus, shots: int = 8, breaks: int = 3) -> dict:
    import corpus_fixture

    statuses = {}
    for index, sequence in enumerate(corpus.sequences):
        if index < shots:
            statuses[sequence.id] = {
                "status": "shot", "onset_frame": 1, "onset_tolerance": 0,
                "notes": "a break" if index < breaks else "an ordinary shot"}
        else:
            statuses[sequence.id] = {"status": "no_event", "notes": "quiet"}
    return corpus_fixture.labels_for(corpus, statuses)


class AcceptanceTests(unittest.TestCase):
    def test_a_complete_recording_is_accepted(self):
        with TemporaryDirectory() as tmp:
            corpus, _ = _acceptable_corpus(tmp)
            report = accept(corpus, None, _enough_labels(corpus))
        self.assertTrue(report["accepted"], report["failing"])
        self.assertEqual({check["status"] for check in report["checks"]}, {"pass"})

    def test_short_capture_fails_the_duration_requirement(self):
        with TemporaryDirectory() as tmp:
            corpus, _ = _acceptable_corpus(tmp, duration_s=12.0)
            report = accept(corpus, None, _enough_labels(corpus))
        self.assertFalse(report["accepted"])
        self.assertIn("duration", report["failing"])

    def test_missing_permission_fails(self):
        with TemporaryDirectory() as tmp:
            corpus, _ = _acceptable_corpus(tmp, permission="", license="")
            report = accept(corpus, None, _enough_labels(corpus))
        self.assertIn("permission", report["failing"])

    def test_missing_retention_fails(self):
        with TemporaryDirectory() as tmp:
            corpus, _ = _acceptable_corpus(tmp, retention={})
            report = accept(corpus, None, _enough_labels(corpus))
        self.assertIn("retention", report["failing"])

    def test_a_single_split_fails(self):
        with TemporaryDirectory() as tmp:
            corpus, _ = _acceptable_corpus(tmp)
            corpus.sequences = tuple(sequence for sequence in corpus.sequences
                                     if sequence.split == "dev")
            report = accept(corpus, None, _enough_labels(corpus))
        self.assertIn("split", report["failing"])

    def test_frames_inside_the_repository_fail(self):
        repo = Path(__file__).resolve().parent.parent
        with TemporaryDirectory() as tmp:
            corpus, _ = _acceptable_corpus(tmp)
            labels = _enough_labels(corpus)
            outside = accept(corpus, None, labels)
            self.assertNotIn("outside_repository", outside["failing"])
            # A corpus whose root resolves into the checkout is refused, without writing there.
            corpus.root = ".."
            inside = accept(corpus, repo / "Documentation" / "not-a-real-corpus.json", labels)
        self.assertIn("outside_repository", inside["failing"])

    def test_too_few_shots_fails(self):
        with TemporaryDirectory() as tmp:
            corpus, _ = _acceptable_corpus(tmp)
            report = accept(corpus, None, _enough_labels(corpus, shots=2, breaks=1))
        self.assertIn("labels", report["failing"])

    def test_unknown_labels_are_not_a_pass(self):
        with TemporaryDirectory() as tmp:
            corpus, _ = _acceptable_corpus(tmp)
            report = accept(corpus, None, None)
        self.assertIn("labels", report["failing"])
        self.assertEqual(
            next(check["status"] for check in report["checks"] if check["id"] == "labels"),
            "unknown")

    def test_missing_recordings_fail(self):
        with TemporaryDirectory() as tmp:
            corpus, _ = _acceptable_corpus(tmp, drop_recordings=True)
            report = accept(corpus, None, _enough_labels(corpus))
        self.assertIn("recording", report["failing"])

    def test_synthetic_corpora_are_never_accepted(self):
        with TemporaryDirectory() as tmp:
            corpus, _ = _acceptable_corpus(tmp)
            corpus.provenance = "synthetic"
            report = accept(corpus, None, _enough_labels(corpus))
        self.assertIn("provenance", report["failing"])

    def test_the_cli_exits_non_zero_when_not_accepted(self):
        import contextlib
        import io

        from capture_corpus import main

        with TemporaryDirectory() as tmp:
            corpus, _ = _acceptable_corpus(tmp, duration_s=5.0)
            path = Path(tmp) / "corpus.json"
            path.write_text(json.dumps(corpus.as_dict()), encoding="utf-8")
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                code = main(["accept", "--corpus", str(path)])
        self.assertEqual(code, 1)
        self.assertIn("NOT ACCEPTED", out.getvalue())


class PurgeTests(unittest.TestCase):
    def _corpus(self, tmp: str, allow_delete: bool = True):
        root = Path(tmp) / "frames"
        fixture.write_frames(root, count=4)
        (root / "keep-me.txt").write_text("stray file")
        corpus = build_from_capture(root)
        corpus.source["retention"] = {"delete_after": "2026-12-31", "allow_delete": allow_delete}
        return corpus, root

    def test_purge_needs_confirmation(self):
        with TemporaryDirectory() as tmp:
            corpus, root = self._corpus(tmp)
            with self.assertRaises(CorpusError):
                purge(corpus, None, confirmed=False)
            self.assertTrue(any(root.iterdir()))

    def test_purge_refuses_when_retention_forbids_it(self):
        with TemporaryDirectory() as tmp:
            corpus, root = self._corpus(tmp, allow_delete=False)
            with self.assertRaises(CorpusError):
                purge(corpus, None, confirmed=True)
            self.assertEqual(len(list(root.glob("frame_*.png"))), 4)

    def test_purge_removes_only_the_listed_frames(self):
        with TemporaryDirectory() as tmp:
            corpus, root = self._corpus(tmp)
            report = purge(corpus, None, confirmed=True)
            self.assertEqual(report["removed"], 4)
            self.assertEqual(report["kept"], [str((root / "keep-me.txt").resolve())])
            self.assertFalse((root / "capture.json").exists())
            self.assertEqual(len(list(root.glob("frame_*.png"))), 0)

    def test_purge_refuses_a_directory_inside_the_repository(self):
        repo = Path(__file__).resolve().parent.parent
        with TemporaryDirectory() as tmp:
            corpus, root = self._corpus(tmp)
            # Point the corpus at a path inside the checkout without writing anything there.
            corpus.root = ".."
            corpus_file = repo / "Documentation" / "not-a-real-corpus.json"
            self.assertTrue(any(root.iterdir()))
            with self.assertRaises(CorpusError) as caught:
                purge(corpus, corpus_file, confirmed=True)
            self.assertIn("inside the repository", str(caught.exception))
            self.assertEqual(len(list(root.glob("frame_*.png"))), 4)


class RecordingIdTests(unittest.TestCase):
    def test_rows_are_grouped_by_recording(self):
        from evaluate_events import evaluate
        import corpus_fixture

        with TemporaryDirectory() as tmp:
            corpus = fixture.build_corpus(Path(tmp) / "frames", sequences=[
                {"id": "a1", "range": [0, 5], "split": "dev", "scenario": ["aiming"]},
                {"id": "a2", "range": [6, 11], "split": "dev", "scenario": ["aiming"]},
            ])
            corpus.sequences[0].recording = "rec-A"
            corpus.sequences[1].recording = "rec-B"
            labels = corpus_fixture.labels_for(corpus, {
                "a1": {"status": "no_event"},
                "a2": {"status": "no_event"},
            })
            corpus_fixture.write_run(Path(tmp) / "run", corpus, {
                "a1": corpus_fixture.detection("no_event"),
                "a2": corpus_fixture.detection("shot_likely",
                                               [corpus_fixture.event(1)]),
            })
            report = evaluate(corpus, labels,
                              __import__("evaluate_events").load_run(Path(tmp) / "run"))
        self.assertEqual(sorted(report["per_recording"]), ["rec-A", "rec-B"])
        self.assertEqual(report["per_recording"]["rec-A"]["shot_claim"]["fp"], 0)
        self.assertEqual(report["per_recording"]["rec-B"]["shot_claim"]["false_positive_rate"], 1.0)
        self.assertEqual(corpus.totals()["recordings"], ["rec-A", "rec-B"])
