"""Tests for tools/evaluate_events.py: the metrics, the definitions and the refusals.

Every case here is a hand-made detection against a hand-made label, so the expected numbers are
known before the test runs. The Phase 9 detector is deliberately not involved: these tests check
the scoring, not the thing being scored.
"""
from __future__ import annotations

import json
import sys
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory

sys.path.insert(0, str(Path(__file__).resolve().parent))
import corpus_fixture as fixture  # noqa: E402

from evaluate_events import (  # noqa: E402
    STATUS_TO_CLASS,
    EvaluationError,
    evaluate,
    load_run,
    render_markdown,
    render_text,
    run_suite,
)

FRAMES = 6


def _setup(tmp: str, statuses: dict, detections: dict, assume_fps: float | None = None,
           provenance: str = "synthetic"):
    """Corpus, labels and a run directory for the given labels and detections."""
    sequences = [
        {"id": sequence_id, "range": [0, FRAMES - 1], "split": fields.get("split", "dev"),
         "scenario": fields.get("scenario", ["aiming"])}
        for sequence_id, fields in statuses.items()
    ]
    corpus = fixture.build_corpus(Path(tmp) / "frames", name="unit", provenance=provenance,
                                  sequences=sequences, frames_per_sequence=FRAMES)
    labels = fixture.labels_for(corpus, {
        sequence_id: {key: value for key, value in fields.items()
                      if key not in ("split", "scenario")}
        for sequence_id, fields in statuses.items()
    })
    fixture.write_run(Path(tmp) / "run", corpus, detections, assume_fps=assume_fps)
    return corpus, labels


def _report(tmp: str, statuses: dict, detections: dict, tolerance: int = 2, **kwargs):
    corpus, labels = _setup(tmp, statuses, detections, **kwargs)
    run = load_run(Path(tmp) / "run")
    return evaluate(corpus, labels, run, tolerance)


class PerfectDetectionTests(unittest.TestCase):
    def test_everything_correct_gives_accuracy_one(self):
        with TemporaryDirectory() as tmp:
            report = _report(tmp, {
                "s1": {"status": "shot", "onset_frame": 3, "onset_tolerance": 0},
                "s2": {"status": "no_event"},
                "s3": {"status": "motion", "onset_frame": 2, "onset_tolerance": 0},
            }, {
                "s1": fixture.detection("shot_likely", [fixture.event(3)]),
                "s2": fixture.detection("no_event"),
                "s3": fixture.detection("motion_possible", [fixture.event(2, status="motion_possible")]),
            })
        overall = report["overall"]
        self.assertEqual(overall["sequence_accuracy"], 1.0)
        self.assertEqual(overall["macro_f1"], 1.0)
        self.assertEqual(overall["matrix"]["shot"]["shot"], 1)
        self.assertEqual(overall["matrix"]["motion"]["motion"], 1)
        self.assertEqual(overall["matrix"]["no_event"]["no_event"], 1)
        self.assertEqual(overall["shot_claim"]["precision"], 1.0)
        self.assertEqual(overall["shot_claim"]["recall"], 1.0)
        self.assertEqual(overall["shot_claim"]["false_positive_rate"], 0.0)
        # two positives, both matched exactly (a shot and a motion label)
        self.assertEqual(overall["timing"]["matches"], 2)
        self.assertEqual(overall["timing"]["signed_mean"], 0.0)
        self.assertEqual(overall["event_level"]["matched_sequences"], 2)


class ShotClaimTests(unittest.TestCase):
    def test_a_shot_claimed_on_a_quiet_sequence_is_a_false_positive(self):
        with TemporaryDirectory() as tmp:
            report = _report(tmp, {
                "s1": {"status": "shot", "onset_frame": 3, "onset_tolerance": 0},
                "s2": {"status": "no_event"},
            }, {
                "s1": fixture.detection("shot_likely", [fixture.event(3)]),
                "s2": fixture.detection("shot_likely", [fixture.event(1)]),
            })
        claim = report["overall"]["shot_claim"]
        self.assertEqual((claim["tp"], claim["fp"], claim["fn"]), (1, 1, 0))
        self.assertEqual(claim["precision"], 0.5)
        self.assertEqual(claim["recall"], 1.0)
        self.assertEqual(claim["false_positive_rate"], 1.0)

    def test_a_missed_shot_is_a_false_negative(self):
        with TemporaryDirectory() as tmp:
            report = _report(tmp, {
                "s1": {"status": "shot", "onset_frame": 3, "onset_tolerance": 0},
                "s2": {"status": "no_event"},
            }, {
                "s1": fixture.detection("no_event"),
                "s2": fixture.detection("no_event"),
            })
        claim = report["overall"]["shot_claim"]
        self.assertEqual((claim["tp"], claim["fp"], claim["fn"]), (0, 0, 1))
        self.assertEqual(claim["recall"], 0.0)
        self.assertIsNone(claim["precision"])          # nothing was claimed, so precision is undefined
        self.assertEqual(report["overall"]["event_level"]["false_negative_sequences"], 1)

    def test_possible_motion_is_not_a_shot_claim(self):
        with TemporaryDirectory() as tmp:
            report = _report(tmp, {
                "s1": {"status": "shot", "onset_frame": 3, "onset_tolerance": 0},
                "s2": {"status": "no_event"},
            }, {
                "s1": fixture.detection("motion_possible", [fixture.event(3, status="motion_possible")]),
                "s2": fixture.detection("motion_possible", [fixture.event(2, status="motion_possible")]),
            })
        claim = report["overall"]["shot_claim"]
        self.assertEqual(claim["fp"], 0)
        self.assertEqual(claim["fn"], 1)
        self.assertEqual(claim["recall"], 0.0)
        self.assertEqual(claim["false_positive_rate"], 0.0)
        # at the sequence level the quiet sequence is still wrong (motion where there was none)
        self.assertEqual(report["overall"]["matrix"]["no_event"]["motion"], 1)
        self.assertEqual(report["overall"]["sequence_accuracy"], 0.0)


class AbstentionTests(unittest.TestCase):
    def test_an_abstention_is_not_a_correct_negative(self):
        with TemporaryDirectory() as tmp:
            report = _report(tmp, {
                "s1": {"status": "no_event"},
                "s2": {"status": "no_event"},
            }, {
                "s1": fixture.detection("no_event"),
                "s2": fixture.detection("insufficient_data"),
            })
        overall = report["overall"]
        self.assertEqual(overall["abstentions"], 1)
        self.assertEqual(overall["matrix"]["no_event"]["no_event"], 1)
        self.assertEqual(overall["matrix"]["no_event"]["unusable"], 0)   # abstentions leave the matrix
        self.assertEqual(overall["sequence_accuracy"], 1.0)
        self.assertEqual(overall["sequences"], 2)

    def test_an_abstention_on_a_positive_is_not_a_false_negative(self):
        with TemporaryDirectory() as tmp:
            report = _report(tmp, {
                "s1": {"status": "shot", "onset_frame": 2, "onset_tolerance": 0},
            }, {
                "s1": fixture.detection("processing_error"),
            })
        overall = report["overall"]
        self.assertEqual(overall["abstentions"], 1)
        self.assertEqual(overall["shot_claim"]["fn"], 0)
        self.assertEqual(overall["event_level"]["false_negative_sequences"], 0)
        self.assertIsNone(overall["sequence_accuracy"])    # nothing was decided

    def test_status_mapping_is_total(self):
        self.assertEqual(STATUS_TO_CLASS["shot_likely"], "shot")
        self.assertEqual(STATUS_TO_CLASS["motion_possible"], "motion")
        self.assertEqual(STATUS_TO_CLASS["no_event"], "no_event")
        for status in ("insufficient_data", "invalid_input", "processing_error"):
            self.assertEqual(STATUS_TO_CLASS[status], "unusable")


class AmbiguousTests(unittest.TestCase):
    def test_ambiguous_labels_leave_the_denominators_but_are_listed(self):
        with TemporaryDirectory() as tmp:
            report = _report(tmp, {
                "s1": {"status": "shot", "onset_frame": 3, "onset_tolerance": 0},
                "s2": {"status": "ambiguous", "notes": "zoom, cannot tell"},
            }, {
                "s1": fixture.detection("shot_likely", [fixture.event(3)]),
                "s2": fixture.detection("motion_possible", [fixture.event(1, status="motion_possible")]),
            })
        overall = report["overall"]
        self.assertEqual(overall["sequences"], 1)
        self.assertEqual(overall["ambiguous_excluded"], 1)
        self.assertEqual(overall["shot_claim"]["fp"], 0)
        self.assertEqual(overall["sequence_accuracy"], 1.0)
        self.assertEqual(len(overall["ambiguous"]), 1)
        self.assertEqual(overall["ambiguous"][0]["sequence_id"], "s2")
        self.assertEqual(overall["ambiguous"][0]["predicted"], "motion")


class TimingTests(unittest.TestCase):
    def test_onset_within_the_tolerance_matches_and_records_the_error(self):
        with TemporaryDirectory() as tmp:
            report = _report(tmp, {
                "s1": {"status": "shot", "onset_frame": 4, "onset_tolerance": 0},
            }, {
                "s1": fixture.detection("shot_likely", [fixture.event(2)]),
            }, tolerance=2)
        matched = report["sequences"][0]["matched"]
        self.assertEqual(len(matched), 1)
        self.assertEqual(matched[0]["error_frames"], -2)
        self.assertEqual(report["overall"]["timing"]["signed_mean"], -2.0)
        self.assertEqual(report["overall"]["timing"]["abs_max"], 2)

    def test_onset_outside_the_tolerance_is_a_false_negative_plus_an_extra_event(self):
        with TemporaryDirectory() as tmp:
            report = _report(tmp, {
                "s1": {"status": "shot", "onset_frame": 4, "onset_tolerance": 0},
            }, {
                "s1": fixture.detection("shot_likely", [fixture.event(0)]),
            }, tolerance=2)
        row = report["sequences"][0]
        self.assertEqual(row["matched"], [])
        self.assertEqual(row["extra_events"], 1)
        self.assertEqual(report["overall"]["timing"]["matches"], 0)
        self.assertIsNone(report["overall"]["timing"]["signed_mean"])

    def test_the_label_uncertainty_extends_the_window(self):
        with TemporaryDirectory() as tmp:
            report = _report(tmp, {
                "s1": {"status": "shot", "onset_frame": 5, "onset_tolerance": 3},
            }, {
                "s1": fixture.detection("shot_likely", [fixture.event(0)]),
            }, tolerance=2)
        row = report["sequences"][0]
        self.assertEqual(row["onset_window"], 5)
        self.assertEqual(len(row["matched"]), 1)
        self.assertEqual(row["matched"][0]["error_frames"], -5)

    def test_two_events_for_one_strike_are_one_true_positive_and_one_extra(self):
        with TemporaryDirectory() as tmp:
            report = _report(tmp, {
                "s1": {"status": "shot", "onset_frame": 3, "onset_tolerance": 0},
            }, {
                "s1": fixture.detection("shot_likely", [fixture.event(3), fixture.event(0)]),
            })
        row = report["sequences"][0]
        self.assertEqual(len(row["matched"]), 1)
        self.assertEqual(row["extra_events"], 1)
        self.assertEqual(report["overall"]["event_level"]["extra_events"], 1)

    def test_milliseconds_need_a_stated_frame_rate(self):
        with TemporaryDirectory() as tmp:
            without = _report(tmp, {
                "s1": {"status": "shot", "onset_frame": 4, "onset_tolerance": 0},
            }, {
                "s1": fixture.detection("shot_likely", [fixture.event(3)]),
            })
        self.assertEqual(without["overall"]["timing"]["unit"], "frames")
        self.assertNotIn("abs_mean_ms", without["overall"]["timing"])

        with TemporaryDirectory() as tmp:
            with_fps = _report(tmp, {
                "s1": {"status": "shot", "onset_frame": 4, "onset_tolerance": 0},
            }, {
                "s1": fixture.detection("shot_likely", [fixture.event(3)]),
            }, assume_fps=30.0)
        timing = with_fps["overall"]["timing"]
        self.assertEqual(timing["unit"], "frames and ms")
        self.assertEqual(timing["abs_mean_ms"], round(1 * (1000.0 / 30.0), 1))


class DamageTests(unittest.TestCase):
    def test_damaged_sequences_are_flagged_and_also_scored_alone(self):
        with TemporaryDirectory() as tmp:
            report = _report(tmp, {
                "s1": {"status": "shot", "onset_frame": 3, "onset_tolerance": 0},
                "s2": {"status": "shot", "onset_frame": 3, "onset_tolerance": 0},
            }, {
                "s1": fixture.detection("shot_likely", [fixture.event(3)]),
                "s2": fixture.detection("no_event", failed=4),
            })
        self.assertEqual(report["overall"]["damaged"], 1)
        self.assertTrue(report["sequences"][1]["damaged"])
        self.assertEqual(report["clean_only"]["sequences"], 1)
        self.assertEqual(report["clean_only"]["shot_claim"]["recall"], 1.0)
        self.assertEqual(report["overall"]["shot_claim"]["recall"], 0.5)


class GroupingTests(unittest.TestCase):
    def test_split_and_scenario_groups(self):
        with TemporaryDirectory() as tmp:
            report = _report(tmp, {
                "s1": {"status": "shot", "onset_frame": 3, "onset_tolerance": 0,
                       "split": "dev", "scenario": ["break"]},
                "s2": {"status": "no_event", "split": "holdout", "scenario": ["transition", "menu"]},
            }, {
                "s1": fixture.detection("shot_likely", [fixture.event(3)]),
                "s2": fixture.detection("shot_likely", [fixture.event(1)]),
            })
        self.assertEqual(report["per_split"]["dev"]["shot_claim"]["recall"], 1.0)
        self.assertEqual(report["per_split"]["holdout"]["shot_claim"]["false_positive_rate"], 1.0)
        self.assertEqual(report["per_scenario"]["break"]["sequences"], 1)
        self.assertEqual(report["per_scenario"]["menu"]["sequences"], 1)
        self.assertEqual(report["per_scenario"]["transition"]["shot_claim"]["fp"], 1)


class RefusalTests(unittest.TestCase):
    def test_labels_for_another_corpus_are_refused(self):
        with TemporaryDirectory() as tmp:
            corpus, labels = _setup(tmp, {"s1": {"status": "no_event"}},
                                    {"s1": fixture.detection("no_event")})
            labels["corpus"]["fingerprint"] = "f" * 64
            with self.assertRaises(EvaluationError) as caught:
                evaluate(corpus, labels, load_run(Path(tmp) / "run"))
        self.assertIn("labels are bound", str(caught.exception))

    def test_a_run_from_another_corpus_is_refused(self):
        with TemporaryDirectory() as tmp:
            corpus, labels = _setup(tmp, {"s1": {"status": "no_event"}},
                                    {"s1": fixture.detection("no_event")})
            run = load_run(Path(tmp) / "run")
            run["run"]["corpus"]["fingerprint"] = "f" * 64
            with self.assertRaises(EvaluationError):
                evaluate(corpus, labels, run)

    def test_unlabelled_sequences_are_refused(self):
        with TemporaryDirectory() as tmp:
            corpus, labels = _setup(tmp, {"s1": {"status": "no_event"}},
                                    {"s1": fixture.detection("no_event")})
            labels["labels"][0]["status"] = "unlabelled"
            with self.assertRaises(EvaluationError) as caught:
                evaluate(corpus, labels, load_run(Path(tmp) / "run"))
        self.assertIn("unlabelled", str(caught.exception))

    def test_a_missing_detection_is_refused(self):
        with TemporaryDirectory() as tmp:
            corpus, labels = _setup(tmp, {"s1": {"status": "no_event"}},
                                    {"s1": fixture.detection("no_event")})
            (Path(tmp) / "run" / "detections" / "s1.json").unlink()
            with self.assertRaises(EvaluationError):
                evaluate(corpus, labels, load_run(Path(tmp) / "run"))


class DeterminismTests(unittest.TestCase):
    def test_the_same_inputs_give_the_same_report(self):
        statuses = {
            "s1": {"status": "shot", "onset_frame": 3, "onset_tolerance": 0},
            "s2": {"status": "no_event"},
        }
        detections = {
            "s1": fixture.detection("shot_likely", [fixture.event(3)]),
            "s2": fixture.detection("motion_possible", [fixture.event(1, status="motion_possible")]),
        }
        with TemporaryDirectory() as tmp:
            corpus, labels = _setup(tmp, statuses, detections)
            run = load_run(Path(tmp) / "run")
            first = evaluate(corpus, labels, run)
            second = evaluate(corpus, labels, run)
        self.assertEqual(json.dumps(first, sort_keys=True), json.dumps(second, sort_keys=True))
        # the same report from a reloaded copy of the same files
        with TemporaryDirectory() as tmp:
            corpus_again, labels_again = _setup(tmp, statuses, detections)
            third = evaluate(corpus_again, labels_again, load_run(Path(tmp) / "run"))
        for document in (first, third):
            document["corpus"].pop("source", None)
            document["corpus"].pop("notes", None)
            document["corpus"].pop("raw_policy", None)
            document["run"].pop("created_at", None)
        self.assertEqual(json.dumps(first, sort_keys=True), json.dumps(third, sort_keys=True))


class RenderTests(unittest.TestCase):
    def test_text_and_markdown_carry_the_numbers(self):
        with TemporaryDirectory() as tmp:
            report = _report(tmp, {
                "s1": {"status": "shot", "onset_frame": 3, "onset_tolerance": 0,
                       "scenario": ["break"]},
                "s2": {"status": "no_event", "scenario": ["transition"]},
            }, {
                "s1": fixture.detection("shot_likely", [fixture.event(3)]),
                "s2": fixture.detection("motion_possible", [fixture.event(1, status="motion_possible")]),
            })
        text = render_text(report)
        self.assertIn("expected\\predicted", text)
        self.assertIn("shot claim: tp=1 fp=0 fn=0", text)

        markdown = render_markdown("Unit report", [report])
        self.assertIn("# Unit report", markdown)
        self.assertIn("### Sequence-level confusion matrix", markdown)
        self.assertIn("| expected \\ predicted | shot | motion | no_event | unusable |", markdown)
        self.assertIn("| `s1` | dev | shot |", markdown)
        self.assertIn("not** pooled", markdown)


class SuiteTests(unittest.TestCase):
    def _suite(self, tmp: str) -> dict:
        entries = []
        for name, provenance in (("real", "real"), ("synthetic", "synthetic")):
            folder = Path(tmp) / name
            corpus, _ = _setup(str(folder), {"s1": {"status": "no_event"}},
                               {"s1": fixture.detection("no_event")}, provenance=provenance)
            entries.append({
                "name": name,
                "corpus": str(folder / "frames" / "corpus.json"),
                "labels": str(folder / "labels.json"),
                "run": str(folder / "run"),
            })
        return {"entries": entries}

    def _write_suite(self, tmp: str) -> Path:
        # _setup does not write corpus/labels files; the suite needs them on disk
        for name, provenance in (("real", "real"), ("synthetic", "synthetic")):
            folder = Path(tmp) / name
            corpus, labels = _setup(str(folder), {"s1": {"status": "no_event"}},
                                    {"s1": fixture.detection("no_event")}, provenance=provenance)
            (folder / "frames" / "corpus.json").write_text(json.dumps(corpus.as_dict()),
                                                           encoding="utf-8")
            (folder / "labels.json").write_text(json.dumps(labels), encoding="utf-8")
        path = Path(tmp) / "suite.json"
        path.write_text(json.dumps(self._suite(tmp)), encoding="utf-8")
        return path

    def test_a_suite_keeps_the_two_provenances_apart(self):
        with TemporaryDirectory() as tmp:
            suite = json.loads(self._write_suite(tmp).read_text())
            reports = run_suite(suite)
        self.assertEqual([report["corpus"]["provenance"] for report in reports],
                         ["real", "synthetic"])
        markdown = render_markdown("Suite", reports)
        self.assertIn("## unit - real", markdown)
        self.assertIn("## unit - synthetic", markdown)

    def test_a_suite_entry_with_the_wrong_provenance_is_refused(self):
        with TemporaryDirectory() as tmp:
            suite = json.loads(self._write_suite(tmp).read_text())
            suite["entries"][0]["provenance"] = "synthetic"
            with self.assertRaises(EvaluationError):
                run_suite(suite)

    def test_an_empty_suite_is_refused(self):
        with self.assertRaises(EvaluationError):
            run_suite({"entries": []})


class CommittedMetricsTests(unittest.TestCase):
    """The Phase 10 numbers must not drift when the tooling grows."""

    ROOT = Path(__file__).resolve().parent.parent / "Documentation" / "Phase10"

    def _strip(self, document):
        document = json.loads(json.dumps(document))
        if "entries" in document:
            entries = document["entries"]
        else:
            entries = [document]
        for entry in entries:
            entry.pop("per_recording", None)
            for row in entry.get("sequences", []):
                row.pop("recording", None)
            entry["corpus"].pop("totals", None)
        return document

    def test_committed_metrics_reproduce(self):
        if not (self.ROOT / "metrics.json").is_file():
            self.skipTest("no committed metrics")
        committed = json.loads((self.ROOT / "metrics.json").read_text())
        fresh = {
            "format": committed["format"],
            "version": committed["version"],
            "tolerance_frames": committed["tolerance_frames"],
            "entries": run_suite(json.loads((self.ROOT / "suite.json").read_text())),
        }
        self.assertEqual(json.dumps(self._strip(committed), sort_keys=True),
                         json.dumps(self._strip(fresh), sort_keys=True))


class CommittedReportTests(unittest.TestCase):
    """The committed reports must still match the committed corpora and labels."""

    ROOT = Path(__file__).resolve().parent.parent / "Documentation" / "Phase10"

    def test_committed_synthetic_and_real_reports_regenerate(self):
        from capture_corpus import Corpus

        if not (self.ROOT / "synthetic" / "run").is_dir():
            self.skipTest("no committed synthetic run")
        suite_path = self.ROOT / "suite.json"
        if not suite_path.is_file():
            self.skipTest("no committed suite")
        reports = run_suite(json.loads(suite_path.read_text()))
        for report in reports:
            self.assertIn(report["corpus"]["provenance"], ("real", "synthetic"))
            self.assertGreater(report["corpus"]["totals"]["sequences"], 0)
            self.assertEqual(report["overall"]["sequences"] + report["overall"]["ambiguous_excluded"],
                             report["corpus"]["totals"]["sequences"])
        corpus = Corpus.from_dict(json.loads((self.ROOT / "real" / "corpus.json").read_text()))
        self.assertEqual(corpus.provenance, "real")


if __name__ == "__main__":
    unittest.main()
