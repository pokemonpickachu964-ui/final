#!/usr/bin/env python3
"""Write, check and read the human labels that an evaluation compares against.

Labels are the ground truth of this phase, so they are kept strict and separate:

* they live in their own file, bound to a corpus by name **and** fingerprint, so a changed frame
  set cannot silently keep old labels;
* every label records who labelled it, when, and by what method;
* the vocabulary is the label vocabulary (``shot`` / ``motion`` / ``no_event`` / ``ambiguous`` /
  ``unlabelled``) and nothing else - a label file that carries detector words (``kind``,
  ``event_id``, ``prediction``, a detector confidence) is rejected, because a label that quotes
  the detector is not a label;
* a ``shot`` or ``motion`` label must name the frame the event starts on, and may state its own
  uncertainty (``onset_tolerance``) so the evaluation can tell "the detector was 4 frames late"
  from "the labeller could only place the onset within 4 frames".

This tool never runs a detector and never writes a label. ``contact-sheet`` renders the frames of
one sequence into a single image so a person can label from it; that image is a labelling aid
written wherever the caller asks, not a corpus artefact.
"""
from __future__ import annotations

import argparse
import datetime as _dt
import json
import sys
from pathlib import Path
from typing import Any, Sequence

FORMAT = "shot-event-labels"
VERSION = 1

STATUSES = ("shot", "motion", "no_event", "ambiguous", "unlabelled")
EVENT_STATUSES = ("shot", "motion")
QUIET_STATUSES = ("no_event", "ambiguous")
CERTAINTIES = ("certain", "probable")

#: Words that belong to the detector's output. A label carrying one of them is quoting the
#: thing it is supposed to be independent of.
FORBIDDEN_KEYS = (
    "predicted", "prediction", "predictions", "detection", "detections", "detector",
    "event_id", "kind", "confidence", "shot_likely", "motion_possible", "events",
)

#: What a labeller is asked to decide, in the tool's own words. Kept here so the guideline that
#: ships with the labels and the guideline in the documentation cannot drift apart.
GUIDELINE = (
    "Label the sequence, not the detector: "
    "(1) 'shot' - a ball was struck and the table changed because of it; name the first frame "
    "whose balls differ from the settled state. "
    "(2) 'motion' - balls moved (or the scene moved) without evidence of a strike. "
    "(3) 'no_event' - nothing moved between the frames that were captured. "
    "(4) 'ambiguous' - the frames do not settle it (a cut, a blur, a missing frame, a ball "
    "hidden by the HUD); say why in the notes. "
    "Record 'certainty' as 'certain' or 'probable', and 'onset_tolerance' as how many frames "
    "the onset could be off by (0 when it is exact)."
)


class LabelError(ValueError):
    """A label file cannot be used."""


def _now_iso() -> str:
    return _dt.datetime.now(_dt.timezone.utc).isoformat(timespec="seconds")


def load_json(path: str | Path) -> Any:
    return json.loads(Path(path).read_text(encoding="utf-8"))


def save_json(path: str | Path, payload: Any) -> None:
    target = Path(path)
    if target.parent and not target.parent.exists():
        target.parent.mkdir(parents=True, exist_ok=True)
    target.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")


# --------------------------------------------------------------------------- #
# Building a labels file
# --------------------------------------------------------------------------- #
def init_labels(corpus: Any, labeller: str, method: str | None = None) -> dict[str, Any]:
    """Write an empty skeleton: every sequence present, every status ``unlabelled``."""
    if not labeller.strip():
        raise LabelError("a label file needs a labeller name")
    return {
        "format": FORMAT,
        "version": VERSION,
        "corpus": {"name": corpus.name, "fingerprint": corpus.fingerprint(),
                   "provenance": corpus.provenance},
        "labelling": {
            "labeller": labeller.strip(),
            "method": (method or "visual inspection of the sequence contact sheet").strip(),
            "guideline": GUIDELINE,
            "started_at": _now_iso(),
        },
        "counts": {"labelled": 0, "unlabelled": len(corpus.sequences)},
        "labels": [
            {
                "sequence_id": sequence.id,
                "split": sequence.split,
                "status": "unlabelled",
                "onset_frame": None,
                "onset_tolerance": None,
                "end_frame": None,
                "certainty": None,
                "notes": "",
                "labeller": labeller.strip(),
                "labelled_at": None,
            }
            for sequence in corpus.sequences
        ],
    }


# --------------------------------------------------------------------------- #
# Validation
# --------------------------------------------------------------------------- #
def _walk_keys(value: Any) -> list[str]:
    keys: list[str] = []
    if isinstance(value, dict):
        for key, item in value.items():
            keys.append(str(key))
            keys.extend(_walk_keys(item))
    elif isinstance(value, list):
        for item in value:
            keys.extend(_walk_keys(item))
    return keys


def validate(corpus: Any, labels: dict[str, Any]) -> tuple[list[str], list[str]]:
    """Return ``(problems, warnings)``; a non-empty problem list means unusable labels."""
    problems: list[str] = []
    warnings: list[str] = []

    if not isinstance(labels, dict):
        return ["the label file must be a JSON object"], warnings
    if labels.get("format") != FORMAT:
        problems.append(f"not a {FORMAT} document: {labels.get('format')!r}")
    version = labels.get("version")
    if version != VERSION:
        problems.append(f"unsupported label version {version!r} (this tool reads {VERSION})")

    bound = labels.get("corpus") or {}
    if not isinstance(bound, dict):
        problems.append("'corpus' must be an object naming the corpus and its fingerprint")
    else:
        if bound.get("name") != corpus.name:
            problems.append(f"labels are for corpus {bound.get('name')!r}, not {corpus.name!r}")
        if bound.get("fingerprint") != corpus.fingerprint():
            problems.append("labels are bound to a different corpus fingerprint "
                            "(the frames changed since they were labelled)")

    forbidden = sorted({key for key in _walk_keys(labels.get("labels") or [])
                        if key in FORBIDDEN_KEYS})
    if forbidden:
        problems.append(f"labels must not carry detector output: {forbidden}")

    entries = labels.get("labels")
    if not isinstance(entries, list) or not entries:
        problems.append("'labels' must be a non-empty list")
        return problems, warnings

    by_id: dict[str, dict[str, Any]] = {}
    sequence_ids = {sequence.id for sequence in corpus.sequences}
    for entry in entries:
        if not isinstance(entry, dict):
            problems.append("every label must be an object")
            continue
        sequence_id = str(entry.get("sequence_id") or "")
        if not sequence_id:
            problems.append("every label needs a sequence_id")
            continue
        if sequence_id in by_id:
            problems.append(f"duplicate label for {sequence_id}")
            continue
        by_id[sequence_id] = entry
        if sequence_id not in sequence_ids:
            problems.append(f"label for unknown sequence {sequence_id!r}")

    missing = sorted(sequence_ids - set(by_id))
    if missing:
        problems.append(f"sequences without a label entry: {missing}")

    for sequence_id, entry in sorted(by_id.items()):
        if sequence_id not in sequence_ids:
            continue
        sequence = corpus.sequence(sequence_id)
        count = len(sequence.frames) if sequence.frames else None
        status = entry.get("status")
        if status not in STATUSES:
            problems.append(f"{sequence_id}: status must be one of {STATUSES}, not {status!r}")
            continue
        if entry.get("split") and entry.get("split") != sequence.split:
            problems.append(f"{sequence_id}: label split {entry.get('split')!r} disagrees with "
                            f"the corpus split {sequence.split!r}")
        if status == "unlabelled":
            warnings.append(f"{sequence_id}: still unlabelled")
            for key in ("onset_frame", "end_frame"):
                if entry.get(key) is not None:
                    problems.append(f"{sequence_id}: an unlabelled sequence cannot set {key}")
            continue

        if not str(entry.get("labeller") or "").strip():
            problems.append(f"{sequence_id}: a finished label needs a labeller")
        if not str(entry.get("labelled_at") or "").strip():
            problems.append(f"{sequence_id}: a finished label needs a labelled_at timestamp")
        certainty = entry.get("certainty")
        if certainty not in CERTAINTIES:
            problems.append(f"{sequence_id}: certainty must be one of {CERTAINTIES}")
        if status in ("shot", "ambiguous") and not str(entry.get("notes") or "").strip():
            problems.append(f"{sequence_id}: a {status} label needs a note saying what was seen")

        onset = entry.get("onset_frame")
        end = entry.get("end_frame")
        tolerance = entry.get("onset_tolerance")
        if status in EVENT_STATUSES:
            if not isinstance(onset, int) or isinstance(onset, bool):
                problems.append(f"{sequence_id}: a {status} label needs an integer onset_frame")
            else:
                if onset < 0 or (count is not None and onset >= count):
                    problems.append(f"{sequence_id}: onset_frame {onset} is outside 0..{(count or 1) - 1}")
                if isinstance(end, int) and end < onset:
                    problems.append(f"{sequence_id}: end_frame {end} is before onset_frame {onset}")
                if isinstance(end, int) and count is not None and end >= count:
                    problems.append(f"{sequence_id}: end_frame {end} is outside the sequence")
            if tolerance is None:
                warnings.append(f"{sequence_id}: no onset_tolerance; the evaluation assumes 0")
            elif not isinstance(tolerance, int) or isinstance(tolerance, bool) or not 0 <= tolerance <= 5:
                problems.append(f"{sequence_id}: onset_tolerance must be an integer in 0..5")
        else:
            for key in ("onset_frame", "end_frame"):
                if entry.get(key) is not None:
                    problems.append(f"{sequence_id}: a {status} label cannot set {key}")

    for split in sorted({sequence.split for sequence in corpus.sequences}):
        ids = [sequence.id for sequence in corpus.sequences if sequence.split == split]
        labelled = [i for i in ids if (by_id.get(i) or {}).get("status") not in (None, "unlabelled")]
        if not labelled:
            warnings.append(f"split {split!r} has no labelled sequence")
        elif len(labelled) < len(ids):
            warnings.append(f"split {split!r} is partly labelled "
                            f"({len(labelled)}/{len(ids)})")

    return problems, warnings


def summary(corpus: Any, labels: dict[str, Any]) -> dict[str, Any]:
    """Counts per split and status, plus the event statuses that scoring will use."""
    by_id = {entry["sequence_id"]: entry for entry in labels.get("labels") or []
             if isinstance(entry, dict) and entry.get("sequence_id")}
    per_status: dict[str, int] = {status: 0 for status in STATUSES}
    per_split: dict[str, dict[str, int]] = {}
    per_scenario: dict[str, dict[str, int]] = {}
    for sequence in corpus.sequences:
        entry = by_id.get(sequence.id) or {}
        status = str(entry.get("status") or "unlabelled")
        per_status[status] = per_status.get(status, 0) + 1
        split_counts = per_split.setdefault(sequence.split, {s: 0 for s in STATUSES})
        split_counts[status] = split_counts.get(status, 0) + 1
        for tag in sequence.scenario:
            scenario_counts = per_scenario.setdefault(tag, {s: 0 for s in STATUSES})
            scenario_counts[status] = scenario_counts.get(status, 0) + 1
    labelled = sum(count for status, count in per_status.items() if status != "unlabelled")
    return {
        "sequences": len(corpus.sequences),
        "labelled": labelled,
        "unlabelled": per_status.get("unlabelled", 0),
        "per_status": per_status,
        "per_split": per_split,
        "per_scenario": per_scenario,
        "fingerprint": corpus.fingerprint(),
        "provenance": corpus.provenance,
    }


# --------------------------------------------------------------------------- #
# Labelling aid: one contact sheet per sequence
# --------------------------------------------------------------------------- #
def contact_sheet(corpus: Any, sequence_id: str, out: str | Path, root: str | Path | None = None,
                  scale: float = 0.35, columns: int = 4) -> dict[str, Any]:
    """Render a sequence's frames into one numbered grid so a person can label it.

    Deterministic and metadata-only in the corpus: the sheet is written to ``out`` and nowhere
    else, and the caller is expected to delete it after labelling (see the documentation).
    """
    import cv2
    import numpy as np

    sequence = corpus.sequence(sequence_id)
    if not sequence.frames:
        raise LabelError(f"{sequence_id} has no frames to render")
    if not 0.05 <= scale <= 1.0:
        raise LabelError("scale must be between 0.05 and 1.0")
    if columns < 1:
        raise LabelError("columns must be at least 1")

    base = Path(root or corpus.root)
    tiles = []
    for frame in sequence.frames:
        path = base / frame.path
        image = cv2.imread(str(path), cv2.IMREAD_COLOR)
        if image is None:
            raise LabelError(f"could not read {path}")
        height, width = image.shape[:2]
        tile = cv2.resize(image, (max(1, int(width * scale)), max(1, int(height * scale))))
        caption = f"{frame.index}"
        if frame.source_frame is not None and frame.source_frame != frame.index:
            caption += f" (src {frame.source_frame})"
        cv2.rectangle(tile, (0, 0), (tile.shape[1], 18), (0, 0, 0), -1)
        cv2.putText(tile, caption, (3, 13), cv2.FONT_HERSHEY_SIMPLEX, 0.42, (0, 255, 255), 1,
                    cv2.LINE_AA)
        tiles.append(tile)

    tile_height, tile_width = tiles[0].shape[:2]
    rows = (len(tiles) + columns - 1) // columns
    grid = np.full((rows * tile_height, columns * tile_width, 3), 24, np.uint8)
    for position, tile in enumerate(tiles):
        row, column = divmod(position, columns)
        grid[row * tile_height:(row + 1) * tile_height,
             column * tile_width:(column + 1) * tile_width] = tile
    target = Path(out)
    if target.parent and not target.parent.exists():
        target.parent.mkdir(parents=True, exist_ok=True)
    if not cv2.imwrite(str(target), grid):
        raise LabelError(f"could not write {target}")
    return {
        "sequence_id": sequence_id,
        "path": str(target),
        "frames": len(tiles),
        "size": [int(grid.shape[1]), int(grid.shape[0])],
        "note": "labelling aid only: delete it once the label is recorded",
    }


# --------------------------------------------------------------------------- #
# CLI
# --------------------------------------------------------------------------- #
def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Create, check and summarise shot-event labels for a capture corpus.")
    commands = parser.add_subparsers(dest="command", required=True)

    init = commands.add_parser("init", help="write an empty label file for a corpus")
    init.add_argument("--corpus", required=True)
    init.add_argument("--out", required=True)
    init.add_argument("--labeller", required=True)
    init.add_argument("--method", help="how the labels will be made")

    check = commands.add_parser("validate", help="check a label file against its corpus")
    check.add_argument("--corpus", required=True)
    check.add_argument("--labels", required=True)
    check.add_argument("--json", action="store_true")
    check.add_argument("--allow-unlabelled", action="store_true",
                       help="treat warnings as acceptable (exit 0)")

    show = commands.add_parser("summary", help="counts per split, status and scenario")
    show.add_argument("--corpus", required=True)
    show.add_argument("--labels", required=True)
    show.add_argument("--json", action="store_true")

    sheet = commands.add_parser("contact-sheet", help="render one sequence for labelling")
    sheet.add_argument("--corpus", required=True)
    sheet.add_argument("--sequence", required=True)
    sheet.add_argument("--out", required=True)
    sheet.add_argument("--root", help="override the corpus root")
    sheet.add_argument("--scale", type=float, default=0.35)
    sheet.add_argument("--columns", type=int, default=4)
    sheet.add_argument("--json", action="store_true")

    args = parser.parse_args(argv)

    # Imported lazily so `--help` works without the sibling tool being importable.
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    from capture_corpus import Corpus  # noqa: PLC0415

    try:
        if args.command == "init":
            corpus = Corpus.from_dict(load_json(args.corpus))
            labels = init_labels(corpus, args.labeller, args.method)
            save_json(args.out, labels)
            print(f"wrote {len(labels['labels'])} placeholder label(s) to {args.out}; "
                  f"corpus {corpus.name} ({corpus.fingerprint()[:16]})")
            return 0

        if args.command == "validate":
            corpus = Corpus.from_dict(load_json(args.corpus))
            labels = load_json(args.labels)
            problems, warnings = validate(corpus, labels)
            if args.json:
                print(json.dumps({"ok": not problems, "problems": problems,
                                  "warnings": warnings}, indent=2))
            else:
                print(f"{'OK' if not problems else 'PROBLEMS'}: {len(problems)} problem(s), "
                      f"{len(warnings)} warning(s)")
                for problem in problems:
                    print(f"  problem: {problem}")
                for warning in warnings[:10]:
                    print(f"  warning: {warning}")
                if len(warnings) > 10:
                    print(f"  ... {len(warnings) - 10} more warning(s)")
            if problems:
                return 1
            if warnings and not args.allow_unlabelled:
                return 1
            return 0

        if args.command == "summary":
            corpus = Corpus.from_dict(load_json(args.corpus))
            labels = load_json(args.labels)
            report = summary(corpus, labels)
            if args.json:
                print(json.dumps(report, indent=2))
                return 0
            print(f"{corpus.name} ({report['provenance']}): {report['labelled']}/"
                  f"{report['sequences']} sequence(s) labelled")
            for status, count in report["per_status"].items():
                if count:
                    print(f"  {status:<12} {count}")
            for split, counts in sorted(report["per_split"].items()):
                parts = ", ".join(f"{k}={v}" for k, v in counts.items() if v)
                print(f"  split {split:<9} {parts}")
            return 0

        if args.command == "contact-sheet":
            corpus = Corpus.from_dict(load_json(args.corpus))
            from capture_corpus import base_path  # noqa: PLC0415
            report = contact_sheet(corpus, args.sequence, args.out,
                                   base_path(corpus, args.corpus, args.root),
                                   args.scale, args.columns)
            if args.json:
                print(json.dumps(report, indent=2))
            else:
                print(f"contact sheet for {report['sequence_id']}: {report['frames']} frame(s), "
                      f"{report['size'][0]}x{report['size'][1]} -> {report['path']}")
                print(report["note"])
            return 0
    except LabelError as error:
        print(f"label error: {error}", file=sys.stderr)
        return 2
    except Exception as error:  # corpus errors surface from the imported module
        print(f"error: {error}", file=sys.stderr)
        return 2

    parser.print_help()
    return 2


if __name__ == "__main__":
    sys.exit(main())
