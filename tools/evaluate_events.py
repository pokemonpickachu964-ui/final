#!/usr/bin/env python3
"""Score recorded detections against human labels: confusion matrix, precision, recall, FPR, timing.

Inputs are three files that are produced independently, so nothing here can leak an answer into
the detector: a corpus (what frames), a label file written by a person, and a run directory
(written by ``replay_events.py`` before the labels were read).

Definitions, stated once and implemented once:

* **Expected class** from the label: ``shot`` (a strike happened), ``motion`` (balls or scene
  moved, no strike), ``no_event`` (nothing moved). ``ambiguous`` labels are *excluded* from every
  precision/recall denominator and reported separately with what the detector said about them.
* **Predicted class** from the detector status: ``shot_likely`` -> ``shot``, ``motion_possible``
  -> ``motion``, ``no_event`` -> ``no_event``. ``insufficient_data``, ``invalid_input`` and
  ``processing_error`` are **abstentions** (``unusable``): they are never counted as a correct
  negative or as a false negative, because a detector that says "I cannot tell" has not claimed
  an event and has not denied one either.
* **Sequence-level** scoring uses the expected class against the predicted class (3x3 matrix).
* **Shot claim** scoring is the binary question the application actually answers ("is this a
  shot?"): ``shot_likely`` against a ``shot`` label is a true positive, ``shot_likely`` against
  ``motion`` or ``no_event`` is a false positive, anything else against a ``shot`` label is a
  false negative. FPR is false positives divided by all labelled negatives (``motion`` +
  ``no_event``).
* **Event-level** scoring matches predicted events to the labelled onset: an event matches when
  ``|event.start_frame - label.onset_frame| <= tolerance + label.onset_tolerance``. The matcher
  tolerance is the evaluation's allowance for an onset that a person can only place between two
  frames; the label's own ``onset_tolerance`` is how uncertain the labeller said they were. Extra
  events in a sequence that has one labelled onset are false positives; an unmatched positive
  sequence is a false negative.
* **Timing error** is reported only for matched events, in frames (``event.start_frame -
  onset_frame``, negative = early) and in milliseconds when the corpus records an fps. It is
  reported as signed mean/median, absolute mean/median/max, because "late" and "unreliable" are
  different failures.
* **Damaged sequences**: a sequence whose frames were mostly unreadable or whose tracking failed
  for more than ``damaged_fraction`` of its frames is flagged and the metrics are also reported
  for the clean subset only, so a low score cannot be hidden behind damaged input - or blamed on
  it.
* **Real and synthetic are never pooled.** One report covers one corpus; a suite report keeps
  them in separate sections and says so.

Everything is deterministic: sequences are sorted by id, no wall-clock value enters the report,
and the same corpus, labels and run produce byte-identical JSON.
"""
from __future__ import annotations

import argparse
import json
import statistics
import sys
from pathlib import Path
from typing import Any, Iterable, Sequence

sys.path.insert(0, str(Path(__file__).resolve().parent))

FORMAT = "shot-event-evaluation"
VERSION = 1

EXPECTED_CLASSES = ("shot", "motion", "no_event")
PREDICTED_CLASSES = ("shot", "motion", "no_event", "unusable")

STATUS_TO_CLASS = {
    "shot_likely": "shot",
    "motion_possible": "motion",
    "no_event": "no_event",
    "insufficient_data": "unusable",
    "invalid_input": "unusable",
    "processing_error": "unusable",
}

LABEL_TO_CLASS = {"shot": "shot", "motion": "motion", "no_event": "no_event"}

ABSTENTION_STATUSES = ("insufficient_data", "invalid_input", "processing_error")

DEFAULT_TOLERANCE = 2          # frames
DEFAULT_DAMAGED_FRACTION = 0.2


class EvaluationError(ValueError):
    """The three inputs do not describe the same thing."""


def load_json(path: str | Path) -> Any:
    return json.loads(Path(path).read_text(encoding="utf-8"))


# --------------------------------------------------------------------------- #
# Loading and checks
# --------------------------------------------------------------------------- #
def load_run(run_dir: str | Path) -> dict[str, Any]:
    """Read a replay directory: ``run.json`` plus ``detections/<id>.json``."""
    base = Path(run_dir)
    run = load_json(base / "run.json")
    if run.get("format") != "capture-replay":
        raise EvaluationError(f"{base}/run.json is not a capture-replay document")
    detections: dict[str, dict[str, Any]] = {}
    for record in run.get("sequences") or ():
        sequence_id = record["sequence_id"]
        path = base / "detections" / f"{sequence_id}.json"
        if not path.is_file():
            raise EvaluationError(f"{base} has no detection for {sequence_id}")
        detections[sequence_id] = load_json(path)
    return {"run": run, "detections": detections, "directory": str(base)}


def check_inputs(corpus: Any, labels: dict[str, Any], run: dict[str, Any]) -> list[str]:
    """Problems that make the three inputs incomparable (these are all fatal)."""
    problems: list[str] = []
    fingerprint = corpus.fingerprint()

    bound = labels.get("corpus") or {}
    if bound.get("fingerprint") != fingerprint:
        problems.append("the labels are bound to a different corpus fingerprint")

    recorded = (run.get("run") or {}).get("corpus") or {}
    if recorded.get("fingerprint") != fingerprint:
        problems.append("the run was made from a different corpus fingerprint")

    sequence_ids = {sequence.id for sequence in corpus.sequences}
    detections = run.get("detections") or {}
    missing = sorted(sequence_ids - set(detections))
    if missing:
        problems.append(f"the run has no detection for {missing}")
    extra = sorted(set(detections) - sequence_ids)
    if extra:
        problems.append(f"the run has detections for sequences that are not in the corpus: {extra}")

    by_id = {entry.get("sequence_id"): entry for entry in labels.get("labels") or []
             if isinstance(entry, dict)}
    for sequence in corpus.sequences:
        entry = by_id.get(sequence.id)
        if entry is None:
            problems.append(f"{sequence.id} has no label entry")
        elif entry.get("status") == "unlabelled":
            problems.append(f"{sequence.id} is still unlabelled")
        elif entry.get("status") not in (*EXPECTED_CLASSES, "ambiguous"):
            problems.append(f"{sequence.id} has an unknown label status {entry.get('status')!r}")
    return problems


# --------------------------------------------------------------------------- #
# Scoring
# --------------------------------------------------------------------------- #
def _events(detection: dict[str, Any]) -> list[dict[str, Any]]:
    events = detection.get("events") or ()
    return [event for event in events if isinstance(event, dict)]


def _fps(corpus: Any, run: dict[str, Any]) -> float | None:
    stated = ((run.get("run") or {}).get("detector_options") or {}).get("assume_fps")
    if isinstance(stated, (int, float)) and stated > 0:
        return float(stated)
    for sequence in corpus.sequences:
        fps = (sequence.capture or {}).get("fps")
        if isinstance(fps, (int, float)) and fps > 0:
            return float(fps)
    return None


def score_sequence(sequence: Any, label: dict[str, Any], detection: dict[str, Any],
                   tolerance: int) -> dict[str, Any]:
    """Score one sequence; returns the row that every table is built from."""
    status = str(detection.get("status") or "")
    predicted = STATUS_TO_CLASS.get(status, "unusable")
    expected_label = str(label.get("status") or "unlabelled")
    expected = LABEL_TO_CLASS.get(expected_label)
    events = _events(detection)
    counts = detection.get("counts") or {}
    frames = int(counts.get("frames_received") or 0)
    failed = int(counts.get("frames_failed") or 0)
    dropped = int(counts.get("dropped_frames") or 0)

    onset = label.get("onset_frame")
    label_tolerance = label.get("onset_tolerance")
    window = tolerance + (int(label_tolerance) if isinstance(label_tolerance, int) else 0)

    matched: list[dict[str, Any]] = []
    unmatched: list[dict[str, Any]] = []
    if expected in ("shot", "motion") and isinstance(onset, int):
        for event in events:
            start = event.get("start_frame")
            if not isinstance(start, int):
                continue
            wanted_status = "shot_likely" if expected == "shot" else None
            if wanted_status and event.get("status") != wanted_status:
                continue
            if abs(start - onset) <= window:
                matched.append({"event": event, "error_frames": start - onset})
            else:
                unmatched.append(event)
    else:
        unmatched = list(events)

    abstained = predicted == "unusable"
    tp = 1 if matched else 0
    # A detector that abstained has not missed the event: it has not answered.
    fn = 1 if (expected in ("shot", "motion") and not matched and not abstained) else 0

    return {
        "sequence_id": sequence.id,
        "split": sequence.split,
        "recording": getattr(sequence, "recording", None),
        "scenario": list(sequence.scenario),
        "expected_label": expected_label,
        "expected": expected,
        "predicted": predicted,
        "detector_status": status,
        "events": len(events),
        "event_statuses": [event.get("status") for event in events],
        "frames": frames,
        "frames_failed": failed,
        "dropped_frames": dropped,
        "damaged": bool(frames) and failed / frames > DEFAULT_DAMAGED_FRACTION,
        "onset_frame": onset if isinstance(onset, int) else None,
        "onset_window": window,
        "matched": [{"event_id": item["event"].get("event_id"),
                     "status": item["event"].get("status"),
                     "start_frame": item["event"].get("start_frame"),
                     "error_frames": item["error_frames"],
                     "confidence": item["event"].get("confidence")} for item in matched],
        # Every predicted event that is not the matched true positive is an extra event: two
        # events for one strike, or any event at all in a sequence that has none.
        "extra_events": len(unmatched) + max(0, len(matched) - 1),
        "tp": tp,
        "fn": fn,
        "shot_claim": predicted == "shot",
        "abstained": abstained,
        "timing_errors": [item["error_frames"] for item in matched],
        "confidence": (matched[0]["event"].get("confidence") if matched
                       else (events[0].get("confidence") if events else None)),
        "notes": label.get("notes") or "",
    }


def _matrix(rows: Iterable[dict[str, Any]]) -> dict[str, Any]:
    matrix = {expected: {predicted: 0 for predicted in PREDICTED_CLASSES}
              for expected in EXPECTED_CLASSES}
    for row in rows:
        if row["expected"] in matrix:
            matrix[row["expected"]][row["predicted"]] += 1
    return matrix


def _rate(numerator: int, denominator: int) -> float | None:
    return None if denominator == 0 else round(numerator / denominator, 4)


def _prf(matrix: dict[str, Any], cls: str) -> dict[str, Any]:
    tp = matrix[cls][cls]
    predicted = sum(matrix[expected][cls] for expected in EXPECTED_CLASSES)
    actual = sum(matrix[cls][predicted] for predicted in PREDICTED_CLASSES)
    precision = _rate(tp, predicted)
    recall = _rate(tp, actual)
    if precision is None or recall is None or (precision + recall) == 0:
        f1 = None if precision is None or recall is None else 0.0
    else:
        f1 = round(2 * precision * recall / (precision + recall), 4)
    return {"tp": tp, "predicted": predicted, "actual": actual,
            "precision": precision, "recall": recall, "f1": f1}


def summarise(rows: list[dict[str, Any]], tolerance_used: int) -> dict[str, Any]:
    """All metrics for a set of scored sequences."""
    scored = [row for row in rows if row["expected"] in EXPECTED_CLASSES]
    ambiguous = [row for row in rows if row["expected_label"] == "ambiguous"]

    decided = [row for row in scored if not row["abstained"]]
    matrix = _matrix(decided)
    per_class = {cls: _prf(matrix, cls) for cls in EXPECTED_CLASSES}

    cases = sum(sum(matrix[expected].values()) for expected in EXPECTED_CLASSES)
    correct = sum(matrix[cls][cls] for cls in EXPECTED_CLASSES)
    f1s = [per_class[cls]["f1"] for cls in EXPECTED_CLASSES if per_class[cls]["f1"] is not None]

    positives = [row for row in scored if row["expected"] == "shot"]
    motion = [row for row in scored if row["expected"] == "motion"]
    negatives = [row for row in scored if row["expected"] in ("motion", "no_event")]
    shot_tp = sum(1 for row in positives if row["shot_claim"])
    shot_fp = sum(1 for row in negatives if row["shot_claim"])
    # An abstention is neither a claim nor a denial: it leaves the false-negative count alone.
    shot_fn = sum(1 for row in positives if not row["shot_claim"] and not row["abstained"])
    shot_precision = _rate(shot_tp, shot_tp + shot_fp)
    shot_recall = _rate(shot_tp, shot_tp + shot_fn)
    shot_f1 = (None if shot_precision is None or shot_recall is None
               else (0.0 if shot_precision + shot_recall == 0 else
                     round(2 * shot_precision * shot_recall / (shot_precision + shot_recall), 4)))

    timing = [error for row in scored for error in row["timing_errors"]]

    return {
        "sequences": len(scored),
        "ambiguous_excluded": len(ambiguous),
        "abstentions": sum(1 for row in scored if row["abstained"]),
        "damaged": sum(1 for row in scored if row["damaged"]),
        "matrix": matrix,
        "sequence_accuracy": _rate(correct, cases),
        "per_class": per_class,
        "macro_f1": (round(statistics.fmean(f1s), 4) if f1s else None),
        "shot_claim": {
            "positives": len(positives),
            "motion": len(motion),
            "negatives": len(negatives),
            "tp": shot_tp,
            "fp": shot_fp,
            "fn": shot_fn,
            "precision": shot_precision,
            "recall": shot_recall,
            "f1": shot_f1,
            "false_positive_rate": _rate(shot_fp, len(negatives)),
        },
        "event_level": {
            "matched_sequences": sum(1 for row in scored if row["tp"]),
            "false_negative_sequences": sum(1 for row in scored if row["fn"]),
            "extra_events": sum(row["extra_events"] for row in scored),
            "positive_sequences": len(positives) + len(motion),
            "precision": _rate(sum(1 for row in scored if row["tp"]),
                               sum(1 for row in scored if row["tp"]) +
                               sum(row["extra_events"] for row in scored)),
            "recall": _rate(sum(1 for row in scored if row["tp"]),
                            len(positives) + len(motion)),
        },
        "timing": {
            "matches": len(timing),
            "unit": "frames",
            "signed_mean": round(statistics.fmean(timing), 2) if timing else None,
            "signed_median": round(statistics.median(timing), 2) if timing else None,
            "abs_mean": round(statistics.fmean(abs(error) for error in timing), 2) if timing else None,
            "abs_max": max((abs(error) for error in timing), default=None),
            "tolerance_frames": tolerance_used,
        },
        "ambiguous": [
            {"sequence_id": row["sequence_id"], "predicted": row["predicted"],
             "events": row["events"], "notes": row["notes"]}
            for row in ambiguous
        ],
    }


def _group(rows: list[dict[str, Any]], key: str, tolerance: int) -> dict[str, Any]:
    groups: dict[str, list[dict[str, Any]]] = {}
    for row in rows:
        values = row["scenario"] if key == "scenario" else [row.get(key) or "unassigned"]
        for value in values:
            groups.setdefault(str(value), []).append(row)
    return {name: summarise(members, tolerance) for name, members in sorted(groups.items())}


def evaluate(corpus: Any, labels: dict[str, Any], run: dict[str, Any],
             tolerance: int = DEFAULT_TOLERANCE) -> dict[str, Any]:
    """Score one corpus/run/label triple. Raises when the three do not belong together."""
    problems = check_inputs(corpus, labels, run)
    if problems:
        raise EvaluationError("; ".join(problems))

    by_id = {entry["sequence_id"]: entry for entry in labels["labels"]}
    fps = _fps(corpus, run)
    rows = [score_sequence(sequence, by_id[sequence.id], run["detections"][sequence.id], tolerance)
            for sequence in sorted(corpus.sequences, key=lambda item: item.id)]

    overall = summarise(rows, tolerance)
    clean = [row for row in rows if not row["damaged"]]
    report = {
        "format": FORMAT,
        "version": VERSION,
        "corpus": {
            "name": corpus.name,
            "provenance": corpus.provenance,
            "fingerprint": corpus.fingerprint(),
            "totals": corpus.totals(),
            "notes": corpus.notes,
            "source": dict(corpus.source),
            "raw_policy": dict(corpus.raw_policy),
        },
        "labels": {
            "labeller": (labels.get("labelling") or {}).get("labeller"),
            "method": (labels.get("labelling") or {}).get("method"),
            "counts": _label_counts(rows),
        },
        "run": {
            "stage": (run.get("run") or {}).get("stage"),
            "detector_config_source": (run.get("run") or {}).get("detector_config_source"),
            "detector_config": (run.get("run") or {}).get("detector_config"),
            "created_at": (run.get("run") or {}).get("created_at"),
            "assume_fps": fps,
        },
        "tolerance_frames": tolerance,
        "overall": overall,
        "clean_only": summarise(clean, tolerance),
        "per_split": _group(rows, "split", tolerance),
        "per_recording": _group(rows, "recording", tolerance),
        "per_scenario": _group(rows, "scenario", tolerance),
        "sequences": rows,
        "privacy": {
            "frames_read_for_evaluation": 0,
            "note": "evaluation reads payloads and detections only; no image is opened",
        },
    }
    _add_milliseconds(report, fps)
    return report


def _label_counts(rows: list[dict[str, Any]]) -> dict[str, int]:
    counts: dict[str, int] = {}
    for row in rows:
        counts[row["expected_label"]] = counts.get(row["expected_label"], 0) + 1
    return dict(sorted(counts.items()))


def _add_milliseconds(report: dict[str, Any], fps: float | None) -> None:
    """Timing in milliseconds when - and only when - the capture rate is stated."""
    if not fps:
        return
    scale = 1000.0 / fps
    for bucket in [report["overall"], report["clean_only"],
                   *report["per_split"].values(), *report["per_recording"].values(),
                   *report["per_scenario"].values()]:
        timing = bucket.get("timing")
        if not timing:
            continue
        timing["unit"] = "frames and ms"
        timing["fps"] = fps
        timing["ms_per_frame"] = round(scale, 3)
        if timing.get("signed_mean") is not None:
            timing["signed_mean_ms"] = round(timing["signed_mean"] * scale, 1)
        if timing.get("abs_mean") is not None:
            timing["abs_mean_ms"] = round(timing["abs_mean"] * scale, 1)


# --------------------------------------------------------------------------- #
# Rendering
# --------------------------------------------------------------------------- #
def _fmt(value: Any) -> str:
    if value is None:
        return "n/a"
    if isinstance(value, float):
        return f"{value:.3f}"
    return str(value)


def render_text(report: dict[str, Any]) -> str:
    lines: list[str] = []
    corpus = report["corpus"]
    lines.append(f"{corpus['name']} ({corpus['provenance']}): "
                 f"{corpus['totals']['sequences']} sequence(s), {corpus['totals']['frames']} frame(s)")
    overall = report["overall"]
    lines.append(f"labelled: {report['labels']['counts']} | "
                 f"ambiguous excluded: {overall['ambiguous_excluded']} | "
                 f"abstentions: {overall['abstentions']} | damaged: {overall['damaged']}")

    classes = EXPECTED_CLASSES
    header = "expected\\predicted".ljust(20) + "".join(c.rjust(9) for c in PREDICTED_CLASSES)
    lines.append(header)
    for expected in classes:
        row = overall["matrix"][expected]
        lines.append(expected.ljust(20) + "".join(str(row[c]).rjust(9) for c in PREDICTED_CLASSES))
    lines.append(f"sequence accuracy {_fmt(overall['sequence_accuracy'])}, "
                 f"macro F1 {_fmt(overall['macro_f1'])}")

    claim = overall["shot_claim"]
    lines.append(f"shot claim: tp={claim['tp']} fp={claim['fp']} fn={claim['fn']} | "
                 f"precision {_fmt(claim['precision'])} recall {_fmt(claim['recall'])} "
                 f"FPR {_fmt(claim['false_positive_rate'])}")
    events = overall["event_level"]
    lines.append(f"event level: matched {events['matched_sequences']}/"
                 f"{events['positive_sequences']} positive sequence(s), "
                 f"extra events {events['extra_events']}, "
                 f"precision {_fmt(events['precision'])} recall {_fmt(events['recall'])}")
    timing = overall["timing"]
    lines.append(f"timing ({timing['unit']}): matches {timing['matches']}, "
                 f"signed mean {_fmt(timing['signed_mean'])}, "
                 f"abs mean {_fmt(timing['abs_mean'])}, abs max {_fmt(timing['abs_max'])}")
    if overall["ambiguous"]:
        for item in overall["ambiguous"]:
            lines.append(f"  ambiguous {item['sequence_id']}: detector said {item['predicted']} "
                         f"({item['events']} event(s))")
    for recording, bucket in report["per_recording"].items():
        lines.append(f"recording {recording}: accuracy {_fmt(bucket['sequence_accuracy'])}, "
                     f"shot precision {_fmt(bucket['shot_claim']['precision'])}, "
                     f"recall {_fmt(bucket['shot_claim']['recall'])}, "
                     f"FPR {_fmt(bucket['shot_claim']['false_positive_rate'])}")
    for split, bucket in report["per_split"].items():
        lines.append(f"split {split}: accuracy {_fmt(bucket['sequence_accuracy'])}, "
                     f"shot precision {_fmt(bucket['shot_claim']['precision'])}, "
                     f"recall {_fmt(bucket['shot_claim']['recall'])}, "
                     f"FPR {_fmt(bucket['shot_claim']['false_positive_rate'])}")
    return "\n".join(lines)


def render_markdown(title: str, reports: Sequence[dict[str, Any]]) -> str:
    lines = [f"# {title}", ""]
    lines.append("Generated by `tools/evaluate_events.py` from committed corpora, committed "
                 "labels and a recorded replay. Every number below comes from that run; nothing "
                 "is estimated. Real captures and synthetic fixtures are reported in separate "
                 "sections and are **not** pooled: they are different populations and only the "
                 "synthetic scenes have construction-derived positives.")
    lines.append("")
    for report in reports:
        corpus = report["corpus"]
        overall = report["overall"]
        lines.append(f"## {corpus['name']} - {corpus['provenance']}")
        lines.append("")
        lines.append(f"- sequences: {corpus['totals']['sequences']} "
                     f"({corpus['totals']['frames']} frames), splits {corpus['totals']['splits']}")
        source = corpus.get("source") or {}
        if source.get("described_as"):
            lines.append(f"- capture source: {source['described_as']}"
                         + (f" (licence: {source['license']})" if source.get("license") else ""))
        if corpus.get("notes"):
            lines.append(f"- corpus notes: {corpus['notes']}")
        raw = corpus.get("raw_policy") or {}
        lines.append(f"- raw frames stored by this phase: "
                     f"{'yes, at ' + str(raw.get('copied_to')) if raw.get('stored') else 'no'}"
                     f" ({raw.get('note', '')})")
        lines.append(f"- labelled: {report['labels']['counts']}")
        lines.append(f"- labeller: {report['labels']['labeller']}")
        lines.append(f"- method: {report['labels']['method']}")
        lines.append(f"- detector configuration: {report['run']['detector_config_source']}")
        lines.append(f"- abstentions: {overall['abstentions']}, "
                     f"damaged sequences: {overall['damaged']}, "
                     f"ambiguous excluded: {overall['ambiguous_excluded']}")
        lines.append("")
        lines.append("### Sequence-level confusion matrix")
        lines.append("")
        lines.append("| expected \\ predicted | " + " | ".join(PREDICTED_CLASSES) + " |")
        lines.append("|---|" + "---|" * len(PREDICTED_CLASSES))
        for expected in EXPECTED_CLASSES:
            row = overall["matrix"][expected]
            lines.append(f"| {expected} | " + " | ".join(str(row[c]) for c in PREDICTED_CLASSES) + " |")
        lines.append("")
        lines.append(f"Sequence accuracy {_fmt(overall['sequence_accuracy'])}, "
                     f"macro F1 {_fmt(overall['macro_f1'])}.")
        lines.append("")
        lines.append("### Shot claim (does the detector say `shot_likely`?)")
        lines.append("")
        claim = overall["shot_claim"]
        lines.append("| metric | value |")
        lines.append("|---|---|")
        lines.append(f"| labelled positives | {claim['positives']} |")
        lines.append(f"| labelled negatives (`motion` + `no_event`) | {claim['negatives']} |")
        lines.append(f"| true positives | {claim['tp']} |")
        lines.append(f"| false positives | {claim['fp']} |")
        lines.append(f"| false negatives | {claim['fn']} |")
        lines.append(f"| precision | {_fmt(claim['precision'])} |")
        lines.append(f"| recall | {_fmt(claim['recall'])} |")
        lines.append(f"| F1 | {_fmt(claim['f1'])} |")
        lines.append(f"| false-positive rate | {_fmt(claim['false_positive_rate'])} |")
        lines.append("")
        lines.append("### Event level and timing")
        lines.append("")
        events = overall["event_level"]
        timing = overall["timing"]
        lines.append("| metric | value |")
        lines.append("|---|---|")
        lines.append(f"| positive sequences (labelled `shot` + `motion`) | {events['positive_sequences']} |")
        lines.append(f"| matched | {events['matched_sequences']} |")
        lines.append(f"| unmatched positives (false negatives) | {events['false_negative_sequences']} |")
        lines.append(f"| extra events (false positives) | {events['extra_events']} |")
        lines.append(f"| event precision | {_fmt(events['precision'])} |")
        lines.append(f"| event recall | {_fmt(events['recall'])} |")
        lines.append(f"| matching tolerance | +/- {timing['tolerance_frames']} frames plus the "
                     f"label's own `onset_tolerance` |")
        lines.append(f"| onset error, signed mean ({timing['unit']}) | {_fmt(timing['signed_mean'])} |")
        lines.append(f"| onset error, absolute mean ({timing['unit']}) | {_fmt(timing['abs_mean'])} |")
        lines.append(f"| onset error, absolute max ({timing['unit']}) | {_fmt(timing['abs_max'])} |")
        lines.append("")
        if overall["ambiguous"]:
            lines.append("Ambiguous labels (excluded from precision and recall):")
            lines.append("")
            for item in overall["ambiguous"]:
                lines.append(f"- `{item['sequence_id']}`: detector said `{item['predicted']}` "
                             f"with {item['events']} event(s) - {item['notes']}")
            lines.append("")
        lines.append("### Per split")
        lines.append("")
        lines.append("| split | sequences | accuracy | shot precision | shot recall | FPR | abstentions |")
        lines.append("|---|---|---|---|---|---|---|")
        for split, bucket in report["per_split"].items():
            lines.append(f"| {split} | {bucket['sequences']} | {_fmt(bucket['sequence_accuracy'])} | "
                         f"{_fmt(bucket['shot_claim']['precision'])} | "
                         f"{_fmt(bucket['shot_claim']['recall'])} | "
                         f"{_fmt(bucket['shot_claim']['false_positive_rate'])} | "
                         f"{bucket['abstentions']} |")
        lines.append("")
        lines.append("### Per recording")
        lines.append("")
        lines.append("| recording | sequences | accuracy | shot precision | shot recall | FPR | abstentions |")
        lines.append("|---|---|---|---|---|---|---|")
        for recording, bucket in report["per_recording"].items():
            lines.append(f"| {recording} | {bucket['sequences']} | "
                         f"{_fmt(bucket['sequence_accuracy'])} | "
                         f"{_fmt(bucket['shot_claim']['precision'])} | "
                         f"{_fmt(bucket['shot_claim']['recall'])} | "
                         f"{_fmt(bucket['shot_claim']['false_positive_rate'])} | "
                         f"{bucket['abstentions']} |")
        lines.append("")
        lines.append("### Per scenario")
        lines.append("")
        lines.append("| scenario | sequences | accuracy | shot claims | events |")
        lines.append("|---|---|---|---|---|")
        for name, bucket in report["per_scenario"].items():
            claimed = bucket["shot_claim"]["tp"] + bucket["shot_claim"]["fp"]
            events = sum(row["events"] for row in report["sequences"] if name in row["scenario"])
            lines.append(f"| {name} | {bucket['sequences']} | "
                         f"{_fmt(bucket['sequence_accuracy'])} | {claimed} | {events} |")
        lines.append("")
        lines.append("### Per sequence")
        lines.append("")
        lines.append("| sequence | split | expected | detector | events | onset | matched | timing error | notes |")
        lines.append("|---|---|---|---|---|---|---|---|---|")
        for row in report["sequences"]:
            error = (", ".join(str(e) for e in row["timing_errors"]) or "-")
            lines.append(f"| `{row['sequence_id']}` | {row['split']} | {row['expected_label']} | "
                         f"{row['detector_status']} | {row['events']} | "
                         f"{row['onset_frame'] if row['onset_frame'] is not None else '-'} | "
                         f"{len(row['matched'])} | {error} | {row['notes'][:90]} |")
        lines.append("")
    return "\n".join(lines) + "\n"


# --------------------------------------------------------------------------- #
# Suites
# --------------------------------------------------------------------------- #
def run_suite(suite: dict[str, Any], tolerance: int = DEFAULT_TOLERANCE) -> list[dict[str, Any]]:
    """Evaluate every entry of a suite; each entry is one corpus."""
    from capture_corpus import Corpus  # noqa: PLC0415

    entries = suite.get("entries")
    if not isinstance(entries, list) or not entries:
        raise EvaluationError("the suite needs a non-empty 'entries' list")
    reports: list[dict[str, Any]] = []
    for entry in entries:
        corpus = Corpus.from_dict(load_json(entry["corpus"]))
        provenance = entry.get("provenance")
        if provenance and provenance != corpus.provenance:
            raise EvaluationError(f"{entry.get('name')}: suite says {provenance!r} but the corpus "
                                  f"says {corpus.provenance!r}")
        labels = load_json(entry["labels"])
        run = load_run(entry["run"])
        report = evaluate(corpus, labels, run, tolerance)
        report["entry_name"] = entry.get("name") or corpus.name
        reports.append(report)
    return reports


# --------------------------------------------------------------------------- #
# CLI
# --------------------------------------------------------------------------- #
def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Score shot-event detections against human labels.")
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--suite", help="suite JSON naming corpus/labels/run entries")
    source.add_argument("--corpus", help="a single corpus JSON")
    parser.add_argument("--labels", help="labels JSON (required with --corpus)")
    parser.add_argument("--run", help="a replay directory (required with --corpus)")
    parser.add_argument("--tolerance", type=int, default=DEFAULT_TOLERANCE,
                        help=f"onset matching tolerance in frames (default {DEFAULT_TOLERANCE})")
    parser.add_argument("--json", help="write the report as JSON here")
    parser.add_argument("--markdown", help="write a markdown report here")
    parser.add_argument("--text", help="write the text report here (default: stdout)")
    parser.add_argument("--title", default="Shot-event evaluation", help="markdown title")
    args = parser.parse_args(argv)

    from capture_corpus import Corpus  # noqa: PLC0415

    try:
        if args.suite:
            reports = run_suite(load_json(args.suite), args.tolerance)
        else:
            if not args.labels or not args.run:
                parser.error("--corpus needs --labels and --run")
            corpus = Corpus.from_dict(load_json(args.corpus))
            report = evaluate(corpus, load_json(args.labels), load_run(args.run), args.tolerance)
            report["entry_name"] = corpus.name
            reports = [report]
    except EvaluationError as error:
        print(f"evaluation error: {error}", file=sys.stderr)
        return 2

    payload = {
        "format": FORMAT,
        "version": VERSION,
        "tolerance_frames": args.tolerance,
        "entries": reports,
    }
    if args.json:
        Path(args.json).parent.mkdir(parents=True, exist_ok=True)
        Path(args.json).write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")
    if args.markdown:
        Path(args.markdown).parent.mkdir(parents=True, exist_ok=True)
        Path(args.markdown).write_text(render_markdown(args.title, reports), encoding="utf-8")

    text = "\n\n".join(render_text(report) for report in reports)
    if args.text:
        Path(args.text).write_text(text + "\n", encoding="utf-8")
        print(f"wrote {args.text}")
    else:
        print(text)

    failures = []
    for report in reports:
        if report["overall"]["abstentions"]:
            failures.append(f"{report['entry_name']}: {report['overall']['abstentions']} abstention(s)")
    for failure in failures:
        print(f"note: {failure}", file=sys.stderr)
    return 0


if __name__ == "__main__":
    sys.exit(main())
