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
    build_from_capture,
    build_from_spec,
    clean_raw,
    copy_raw,
    base_path,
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
