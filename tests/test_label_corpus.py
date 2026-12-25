"""Tests for tools/label_corpus.py: the label format, its rules and its independence."""
from __future__ import annotations

import json
import sys
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory

sys.path.insert(0, str(Path(__file__).resolve().parent))
import corpus_fixture as fixture  # noqa: E402

from label_corpus import (  # noqa: E402
    FORBIDDEN_KEYS,
    LabelError,
    contact_sheet,
    init_labels,
    summary,
    validate,
)


def _corpus(tmp: str):
    return fixture.build_corpus(tmp)


def _labelled(corpus, **overrides):
    labels = fixture.labels_for(corpus, {
        "seq-a": {"status": "shot", "onset_frame": 2, "onset_tolerance": 1},
        "seq-b": {"status": "no_event"},
    })
    for entry in labels["labels"]:
        entry.update(overrides.get(entry["sequence_id"], {}))
    return labels


class InitTests(unittest.TestCase):
    def test_init_lists_every_sequence_as_unlabelled(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            labels = init_labels(corpus, "someone", "by eye")
        self.assertEqual(len(labels["labels"]), len(corpus.sequences))
        self.assertTrue(all(entry["status"] == "unlabelled" for entry in labels["labels"]))
        self.assertEqual(labels["corpus"]["fingerprint"], corpus.fingerprint())
        self.assertEqual(labels["labelling"]["method"], "by eye")

    def test_init_requires_a_labeller(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            with self.assertRaises(LabelError):
                init_labels(corpus, "   ")


class ValidateTests(unittest.TestCase):
    def test_a_complete_file_is_clean(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            problems, warnings = validate(corpus, _labelled(corpus))
        self.assertEqual(problems, [])
        self.assertEqual(warnings, [])

    def test_unlabelled_sequences_are_a_warning(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            problems, warnings = validate(corpus, init_labels(corpus, "someone"))
        self.assertEqual(problems, [])
        self.assertTrue(any("unlabelled" in warning for warning in warnings))

    def test_labels_bound_to_another_corpus_are_rejected(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            labels = _labelled(corpus)
            labels["corpus"]["fingerprint"] = "0" * 64
            problems, _ = validate(corpus, labels)
        self.assertTrue(any("fingerprint" in problem for problem in problems))

    def test_unknown_sequence_is_rejected(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            labels = _labelled(corpus)
            labels["labels"].append(dict(labels["labels"][0], sequence_id="ghost"))
            problems, _ = validate(corpus, labels)
        self.assertTrue(any("unknown sequence" in problem for problem in problems))

    def test_duplicate_label_is_rejected(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            labels = _labelled(corpus)
            labels["labels"].append(dict(labels["labels"][0]))
            problems, _ = validate(corpus, labels)
        self.assertTrue(any("duplicate label" in problem for problem in problems))

    def test_a_shot_needs_an_onset(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            labels = _labelled(corpus, **{"seq-a": {"onset_frame": None}})
            problems, _ = validate(corpus, labels)
        self.assertTrue(any("integer onset_frame" in problem for problem in problems))

    def test_onset_outside_the_sequence_is_rejected(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            labels = _labelled(corpus, **{"seq-a": {"onset_frame": 99}})
            problems, _ = validate(corpus, labels)
        self.assertTrue(any("outside" in problem for problem in problems))

    def test_end_before_onset_is_rejected(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            labels = _labelled(corpus, **{"seq-a": {"onset_frame": 3, "end_frame": 1}})
            problems, _ = validate(corpus, labels)
        self.assertTrue(any("before onset" in problem for problem in problems))

    def test_a_quiet_label_cannot_carry_an_onset(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            labels = _labelled(corpus, **{"seq-b": {"onset_frame": 1}})
            problems, _ = validate(corpus, labels)
        self.assertTrue(any("cannot set onset_frame" in problem for problem in problems))

    def test_onset_tolerance_is_bounded(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            labels = _labelled(corpus, **{"seq-a": {"onset_tolerance": 12}})
            problems, _ = validate(corpus, labels)
        self.assertTrue(any("onset_tolerance" in problem for problem in problems))

    def test_missing_onset_tolerance_is_a_warning(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            labels = _labelled(corpus, **{"seq-a": {"onset_tolerance": None}})
            problems, warnings = validate(corpus, labels)
        self.assertEqual(problems, [])
        self.assertTrue(any("onset_tolerance" in warning for warning in warnings))

    def test_certainty_must_be_known(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            labels = _labelled(corpus, **{"seq-a": {"certainty": "fairly sure"}})
            problems, _ = validate(corpus, labels)
        self.assertTrue(any("certainty" in problem for problem in problems))

    def test_a_shot_needs_a_note(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            labels = _labelled(corpus, **{"seq-a": {"notes": "  "}})
            problems, _ = validate(corpus, labels)
        self.assertTrue(any("note" in problem for problem in problems))

    def test_a_finished_label_needs_a_labeller_and_a_time(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            labels = _labelled(corpus, **{"seq-a": {"labeller": ""}})
            problems, _ = validate(corpus, labels)
            self.assertTrue(any("labeller" in problem for problem in problems))

            labels = _labelled(corpus, **{"seq-a": {"labelled_at": None}})
            problems, _ = validate(corpus, labels)
            self.assertTrue(any("labelled_at" in problem for problem in problems))

    def test_split_disagreement_is_rejected(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            labels = _labelled(corpus, **{"seq-a": {"split": "holdout"}})
            problems, _ = validate(corpus, labels)
        self.assertTrue(any("split" in problem for problem in problems))

    def test_detector_vocabulary_is_rejected(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            for key in ("kind", "event_id", "confidence", "prediction", "events"):
                labels = _labelled(corpus)
                labels["labels"][0][key] = "shot_likely"
                problems, _ = validate(corpus, labels)
                self.assertTrue(any("detector output" in problem for problem in problems),
                                f"{key} was not rejected")
                self.assertIn(key, FORBIDDEN_KEYS)

    def test_unknown_status_is_rejected(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            labels = _labelled(corpus, **{"seq-a": {"status": "shot_likely"}})
            problems, _ = validate(corpus, labels)
        self.assertTrue(any("status must be one of" in problem for problem in problems))

    def test_wrong_document_format_is_rejected(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            problems, _ = validate(corpus, {"format": "something-else", "labels": []})
        self.assertTrue(any("shot-event-labels" in problem for problem in problems))


class SummaryTests(unittest.TestCase):
    def test_counts_per_split_and_status(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            report = summary(corpus, _labelled(corpus))
        self.assertEqual(report["sequences"], 2)
        self.assertEqual(report["labelled"], 2)
        self.assertEqual(report["per_status"]["shot"], 1)
        self.assertEqual(report["per_split"]["dev"]["shot"], 1)
        self.assertEqual(report["per_split"]["holdout"]["no_event"], 1)
        self.assertEqual(report["provenance"], "synthetic")


class ContactSheetTests(unittest.TestCase):
    def test_writes_one_image_per_sequence(self):
        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            out = Path(tmp) / "sheet.jpg"
            report = contact_sheet(corpus, "seq-a", out, scale=0.5, columns=3)
            self.assertTrue(out.is_file())
            self.assertEqual(report["frames"], 6)
            # 6 frames, 3 columns: 3 x (32 px * 0.5) wide, 2 x (44 px * 0.5) high
            self.assertEqual(report["size"], [48, 44])

    def test_unknown_sequence_is_an_error(self):
        from capture_corpus import CorpusError

        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            with self.assertRaises(CorpusError):
                contact_sheet(corpus, "nope", Path(tmp) / "x.jpg")

    def test_payload_only_sequence_cannot_be_rendered(self):
        from capture_corpus import Corpus

        document = {
            "format": "capture-corpus", "version": 1, "name": "p", "provenance": "synthetic",
            "root": ".", "sequences": [
                {"id": "only-payloads", "split": "dev", "scenario": [], "frames": [],
                 "payloads": "payloads/x.jsonl"},
            ],
        }
        corpus = Corpus.from_dict(document)
        with TemporaryDirectory() as tmp:
            with self.assertRaises(LabelError):
                contact_sheet(corpus, "only-payloads", Path(tmp) / "x.jpg")


class CommandLineTests(unittest.TestCase):
    def test_init_validate_summary_and_sheet(self):
        import contextlib
        import io

        from label_corpus import main

        with TemporaryDirectory() as tmp:
            corpus = _corpus(tmp)
            corpus_path = Path(tmp) / "corpus.json"
            corpus_path.write_text(json.dumps(corpus.as_dict()), encoding="utf-8")
            labels_path = Path(tmp) / "labels.json"

            with contextlib.redirect_stdout(io.StringIO()):
                self.assertEqual(main(["init", "--corpus", str(corpus_path), "--out",
                                       str(labels_path), "--labeller", "cli-test"]), 0)

            stderr = io.StringIO()
            with contextlib.redirect_stderr(stderr):
                code = main(["validate", "--corpus", str(corpus_path), "--labels",
                             str(labels_path), "--json"])
            self.assertEqual(code, 1, stderr.getvalue())

            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                self.assertEqual(main(["summary", "--corpus", str(corpus_path), "--labels",
                                       str(labels_path), "--json"]), 0)
            self.assertEqual(json.loads(out.getvalue())["unlabelled"], 2)

            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                self.assertEqual(main(["contact-sheet", "--corpus", str(corpus_path),
                                       "--sequence", "seq-a", "--out",
                                       str(Path(tmp) / "sheet.jpg")]), 0)
            self.assertIn("contact sheet", out.getvalue())


if __name__ == "__main__":
    unittest.main()
