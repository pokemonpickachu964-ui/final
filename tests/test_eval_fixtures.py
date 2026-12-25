"""Tests for tools/eval_fixtures.py and the synthetic baseline it produces.

The fixtures are the only place in this repository where ground truth is known by construction,
which makes them the right place to freeze the numbers Phase 10 reported for synthetic scenes: if a
future change moves them, this test says so instead of leaving it to a reader comparing old prose.
"""
from __future__ import annotations

import json
import sys
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory

sys.path.insert(0, str(Path(__file__).resolve().parent))
import corpus_fixture  # noqa: E402  (imported for its sys.path side effect)

import eval_fixtures  # noqa: E402
import replay_events  # noqa: E402
from capture_corpus import Corpus  # noqa: E402
from evaluate_events import evaluate, load_run  # noqa: E402
from label_corpus import validate  # noqa: E402


class BuildTests(unittest.TestCase):
    def test_build_writes_a_corpus_a_label_file_and_payloads(self):
        with TemporaryDirectory() as tmp:
            report = eval_fixtures.build(tmp)
            corpus_path = Path(tmp) / "corpus.json"
            labels_path = Path(tmp) / "labels.json"
            payloads = sorted((Path(tmp) / "payloads").glob("*.jsonl"))
            document = json.loads(corpus_path.read_text())

            self.assertEqual(document["format"], "capture-corpus")
            self.assertEqual(report["corpus"]["totals"]["sequences"], 13)
            self.assertEqual(len(payloads), 13)
            self.assertTrue(labels_path.is_file())
            self.assertEqual(document["provenance"], "synthetic")
            self.assertTrue(all(sequence["payloads"] for sequence in document["sequences"]))
            self.assertFalse(any(sequence["frames"] for sequence in document["sequences"]))

    def test_the_generated_labels_pass_the_label_validator(self):
        with TemporaryDirectory() as tmp:
            eval_fixtures.build(tmp)
            corpus = Corpus.from_dict(json.loads((Path(tmp) / "corpus.json").read_text()))
            problems, warnings = validate(corpus, json.loads((Path(tmp) / "labels.json").read_text()))
        self.assertEqual(problems, [])
        self.assertEqual(warnings, [])

    def test_the_split_is_fixed_and_documented(self):
        with TemporaryDirectory() as tmp:
            document = eval_fixtures.build(tmp)["corpus"]
        splits = document["totals"]["splits"]
        self.assertEqual(splits, {"dev": 9, "holdout": 4})
        holdout = sorted(sequence["id"] for sequence in document["sequences"]
                         if sequence["split"] == "holdout")
        self.assertEqual(holdout, ["syn-break-cue-withdrawn", "syn-break-dropped-frame",
                                   "syn-break-failed-frames", "syn-break-large-gap"])

    def test_labels_come_from_the_construction_not_the_detector(self):
        labels = eval_fixtures.build  # the builders must not import the detector at all
        import inspect

        source = inspect.getsource(eval_fixtures)
        self.assertNotIn("shot_events", source)
        self.assertNotIn("detect_from_payloads", source)
        self.assertIsNotNone(labels)

    def test_the_cli_builds_the_fixtures(self):
        import contextlib
        import io

        with TemporaryDirectory() as tmp:
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                code = eval_fixtures.main(["--out", tmp])
        self.assertEqual(code, 0)
        self.assertIn("13 sequence(s)", out.getvalue())


class SyntheticBaselineTests(unittest.TestCase):
    """Freeze the Phase 10 synthetic numbers: 13 scenes, shot precision 1.0, recall 0.6, FPR 0."""

    def test_the_synthetic_baseline_is_unchanged(self):
        with TemporaryDirectory() as tmp:
            eval_fixtures.build(tmp)
            corpus = Corpus.from_dict(json.loads((Path(tmp) / "corpus.json").read_text()))
            labels = json.loads((Path(tmp) / "labels.json").read_text())
            replay_events.replay(corpus, Path(tmp) / "run", root=Path(tmp), progress=False)
            report = evaluate(corpus, labels, load_run(Path(tmp) / "run"))

        overall = report["overall"]
        claim = overall["shot_claim"]
        self.assertEqual(report["corpus"]["totals"]["sequences"], 13)
        self.assertEqual(overall["sequences"], 13)
        self.assertEqual(overall["abstentions"], 0)
        self.assertEqual(overall["damaged"], 1)                 # the eleven-failed-frames scene
        self.assertEqual((claim["tp"], claim["fp"], claim["fn"]), (3, 0, 2))
        self.assertEqual(claim["precision"], 1.0)
        self.assertEqual(claim["recall"], 0.6)
        self.assertEqual(claim["false_positive_rate"], 0.0)
        self.assertEqual(overall["matrix"]["motion"]["motion"], 3)
        self.assertEqual(overall["matrix"]["no_event"]["no_event"], 2)
        self.assertEqual(overall["event_level"]["extra_events"], 3)
        self.assertEqual(overall["sequence_accuracy"], 0.6154)
        self.assertEqual(report["per_split"]["dev"]["shot_claim"]["recall"], 1.0)
        self.assertEqual(report["per_split"]["holdout"]["shot_claim"]["recall"], 0.5)

    def test_the_two_misses_are_the_damaged_windows(self):
        """The two failed positives are damaged windows, and they fail at different levels.

        ``syn-break-failed-frames`` keeps a ``shot_likely`` event (so it matches at event level)
        but its sequence verdict is downgraded to ``motion_possible`` for unreliable input, so it
        is a missed *shot claim*. ``syn-break-large-gap`` has no shot-level event at all, so it
        misses at both levels. That distinction is exactly what the two tables are for.
        """
        with TemporaryDirectory() as tmp:
            eval_fixtures.build(tmp)
            corpus = Corpus.from_dict(json.loads((Path(tmp) / "corpus.json").read_text()))
            labels = json.loads((Path(tmp) / "labels.json").read_text())
            replay_events.replay(corpus, Path(tmp) / "run", root=Path(tmp), progress=False)
            report = evaluate(corpus, labels, load_run(Path(tmp) / "run"))

        unmatched_events = sorted(row["sequence_id"] for row in report["sequences"]
                                  if row["expected"] == "shot" and not row["matched"])
        missed_claims = sorted(row["sequence_id"] for row in report["sequences"]
                               if row["expected"] == "shot" and not row["shot_claim"])
        self.assertEqual(unmatched_events, ["syn-break-large-gap"])
        self.assertEqual(missed_claims, ["syn-break-failed-frames", "syn-break-large-gap"])
        flagged = [row["sequence_id"] for row in report["sequences"] if row["damaged"]]
        self.assertEqual(flagged, ["syn-break-failed-frames"])

    def test_the_timing_bias_is_the_documented_one(self):
        with TemporaryDirectory() as tmp:
            eval_fixtures.build(tmp)
            corpus = Corpus.from_dict(json.loads((Path(tmp) / "corpus.json").read_text()))
            labels = json.loads((Path(tmp) / "labels.json").read_text())
            replay_events.replay(corpus, Path(tmp) / "run", root=Path(tmp), progress=False)
            report = evaluate(corpus, labels, load_run(Path(tmp) / "run"))

        timing = report["overall"]["timing"]
        self.assertEqual(timing["matches"], 7)
        # a label names the first changed frame, the detector the step it was seen in: -1 by design
        self.assertIn(timing["signed_mean"], (-0.57, -0.5))
        self.assertEqual(timing["abs_max"], 2)


if __name__ == "__main__":
    unittest.main()
