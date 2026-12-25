#!/usr/bin/env python3
"""Build the synthetic fixture corpus used to test and demonstrate the evaluation.

The fixtures are the deterministic scenes from ``tests/shot_scene.py`` - the same ones the Phase 9
tests build in memory - written to disk as a payload-only corpus with labels that come from **how
each scene is constructed**, never from the detector. "This scene was built by moving every
struck ball in one step from a settled rack" is ground truth; what the detector answers is not.

The corpus is payload-only: the replay stage reads the recorded payloads instead of images, so the
evaluation of synthetic fixtures is fast, exact and independent of OpenCV. Synthetic results are
reported in their own section and are never pooled with real captures.

``onset_frame`` follows the label convention: the first frame whose state differs from the settled
state. The detector reports the *step* in which the change was seen, which is one frame earlier,
so a perfectly detected synthetic break shows a -1 frame timing error at the default tolerance.
"""
from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path
from typing import Any, Callable, Sequence

REPO_ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(REPO_ROOT / "tools"))
sys.path.insert(0, str(REPO_ROOT / "tests"))

FORMAT = "capture-corpus"

LABELLER = "construction (tests/shot_scene.py)"
METHOD = ("labels are read off the generator: the scene builders state which frame motion starts "
          "on and whether the scene contains a strike; the detector is not consulted")


def _scenes() -> list[dict[str, Any]]:
    import shot_scene as scene

    return [
        {
            "id": "syn-stationary",
            "build": lambda: scene.stationary(),
            "status": "no_event",
            "scenario": ["stationary"],
            "notes": "nothing moves in the generated frames",
        },
        {
            "id": "syn-jitter-2px",
            "build": lambda: scene.small_jitter(amplitude=2.0),
            "status": "no_event",
            "scenario": ["jitter"],
            "notes": "every ball is nudged by up to 2 px, below one ball radius",
        },
        {
            "id": "syn-camera-jitter",
            "build": lambda: scene.camera_jitter(amplitude=10.0),
            "status": "no_event",
            "scenario": ["jitter", "global_motion"],
            "notes": "the whole scene shifts together by 10 px; no ball moves relative to it",
        },
        {
            "id": "syn-camera-pan",
            "build": lambda: scene.camera_pan(per_step=8.0),
            "status": "no_event",
            "scenario": ["global_motion"],
            "notes": "a steady 8 px/frame pan of the whole scene",
        },
        {
            "id": "syn-id-swap",
            "build": lambda: scene.id_swap(at=3),
            "status": "no_event",
            "scenario": ["tracking_artefact"],
            "notes": "two track ids are exchanged at frame 3; the balls themselves do not move",
        },
        {
            "id": "syn-gradual",
            "build": lambda: scene.gradual(),
            "status": "motion",
            "onset_frame": 3,
            "onset_tolerance": 1,
            "scenario": ["gradual"],
            "notes": "a ball accelerates slowly from frame 3; motion without a strike",
        },
        {
            "id": "syn-single-ball",
            "build": lambda: scene.single_ball(onset=3),
            "status": "motion",
            "onset_frame": 3,
            "onset_tolerance": 1,
            "scenario": ["single_ball"],
            "notes": "one ball starts rolling at frame 3",
        },
        {
            "id": "syn-one-step-burst",
            "build": lambda: scene.single_step(onset=4),
            "status": "motion",
            "onset_frame": 4,
            "onset_tolerance": 1,
            "scenario": ["short_burst"],
            "notes": "one ball jumps once at frame 4 and then stops",
        },
        {
            "id": "syn-break",
            "build": lambda: scene.sudden_break(onset=4),
            "status": "shot",
            "onset_frame": 4,
            "onset_tolerance": 1,
            "scenario": ["break"],
            "notes": "a settled rack, then every struck ball starts in one step at frame 4",
        },
        {
            "id": "syn-break-dropped-frame",
            "build": lambda: scene.with_dropped_frames(scene.sudden_break(onset=4), [6]),
            "status": "shot",
            "onset_frame": 4,
            "onset_tolerance": 1,
            "scenario": ["break", "dropped_frame"],
            "notes": "the same break with one frame missing in the middle",
        },
        {
            "id": "syn-break-cue-withdrawn",
            "build": lambda: scene.with_cue(
                scene.sudden_break(onset=4),
                lambda index: scene.cue_payload() if index < 5
                else scene.cue_payload(stick_present=False, status="no_cue")),
            "status": "shot",
            "onset_frame": 4,
            "onset_tolerance": 1,
            "scenario": ["break", "cue"],
            "notes": "the break with the cue stick visible before the strike and gone after it",
        },
        {
            "id": "syn-break-failed-frames",
            "build": lambda: scene.with_failures(scene.sudden_break(onset=4, count=20), [9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19]),
            "status": "shot",
            "onset_frame": 4,
            "onset_tolerance": 1,
            "scenario": ["break", "damaged"],
            "notes": "the break followed by 11 frames whose tracking failed; the scene still contains a strike",
        },
        {
            "id": "syn-break-large-gap",
            "build": lambda: scene.with_large_gap(scene.sudden_break(onset=4), keep_before=2, skip=6),
            "status": "shot",
            "onset_frame": 4,
            "onset_tolerance": 1,
            "scenario": ["break", "damaged"],
            "notes": "the break with a gap larger than the detector's max_step; a damaged window",
        },
    ]


def build(out: str | Path) -> dict[str, Any]:
    """Write the payload-only synthetic corpus and its labels; returns the label document."""
    target = Path(out)
    (target / "payloads").mkdir(parents=True, exist_ok=True)

    sequences: list[dict[str, Any]] = []
    labels: list[dict[str, Any]] = []
    for spec in _scenes():
        frames = spec["build"]()
        payload_path = target / "payloads" / f"{spec['id']}.jsonl"
        with open(payload_path, "w", encoding="utf-8") as handle:
            for payload in frames:
                handle.write(json.dumps(payload, sort_keys=True) + "\n")
        split = "holdout" if spec["id"].endswith(
            ("dropped-frame", "cue-withdrawn", "failed-frames", "large-gap")) else "dev"
        sequences.append({
            "id": spec["id"],
            "split": split,
            "scenario": list(spec["scenario"]),
            "capture": {"kind": "synthetic", "frames": len(frames)},
            "notes": spec["notes"],
            "payloads": f"payloads/{spec['id']}.jsonl",
            "frames": [],
        })
        labels.append({
            "sequence_id": spec["id"],
            "split": split,
            "status": spec["status"],
            "onset_frame": spec.get("onset_frame"),
            "onset_tolerance": spec.get("onset_tolerance"),
            "end_frame": None,
            "certainty": "certain",
            "notes": spec["notes"],
            "labeller": LABELLER,
            "labelled_at": "2026-12-25T00:00:00+00:00",
        })

    corpus = {
        "format": FORMAT,
        "version": 1,
        "name": "synthetic_scenes_v1",
        "provenance": "synthetic",
        "root": ".",
        "created_at": None,
        "notes": ("payload-only fixtures generated by tests/shot_scene.py; no image is involved "
                  "and no real capture is included"),
        "source": {"kind": "generated", "generator": "tests/shot_scene.py"},
        "raw_policy": {"stored": False, "copied_to": None,
                       "note": "synthetic scenes have no pixels at all"},
        "sequences": sequences,
    }

    sys.path.insert(0, str(Path(__file__).resolve().parent))
    from capture_corpus import Corpus  # noqa: PLC0415

    parsed = Corpus.from_dict(corpus)
    problems = parsed.check()
    if problems:
        raise ValueError("; ".join(problems))
    corpus["fingerprint"] = parsed.fingerprint()
    corpus["totals"] = parsed.totals()

    labels_document = {
        "format": "shot-event-labels",
        "version": 1,
        "corpus": {"name": parsed.name, "fingerprint": parsed.fingerprint(),
                   "provenance": parsed.provenance},
        "labelling": {"labeller": LABELLER, "method": METHOD,
                      "guideline": "see tools/label_corpus.py", "started_at": None},
        "counts": {"labelled": len(labels), "unlabelled": 0},
        "labels": labels,
    }

    (target / "corpus.json").write_text(json.dumps(corpus, indent=2) + "\n", encoding="utf-8")
    (target / "labels.json").write_text(json.dumps(labels_document, indent=2) + "\n",
                                        encoding="utf-8")
    return {"corpus": corpus, "labels": labels_document}


def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Build the synthetic evaluation fixtures.")
    parser.add_argument("--out", required=True, help="directory for payloads/, corpus.json, labels.json")
    args = parser.parse_args(argv)
    try:
        report = build(args.out)
    except ValueError as error:
        print(f"fixture error: {error}", file=sys.stderr)
        return 2
    corpus = report["corpus"]
    print(f"{corpus['name']}: {corpus['totals']['sequences']} sequence(s), "
          f"{corpus['totals']['frames']} frame(s), splits {corpus['totals']['splits']}")
    print(f"wrote {args.out}/corpus.json, {args.out}/labels.json and {args.out}/payloads/")
    return 0


if __name__ == "__main__":
    sys.exit(main())
