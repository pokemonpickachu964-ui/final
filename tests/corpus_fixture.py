"""Builders shared by the Phase 10 tests: tiny corpora, label files and replay directories.

Nothing here runs a detector. The "replay" directories these helpers write are hand-made
detections, which is exactly what the evaluator must be tested against: known inputs, known
answers, no dependence on the Phase 9 detector's behaviour.
"""
from __future__ import annotations

import json
import sys
from pathlib import Path
from typing import Any, Iterable, Sequence

REPO_ROOT = Path(__file__).resolve().parent.parent
for _path in (REPO_ROOT / "tools", REPO_ROOT / "tests"):
    if str(_path) not in sys.path:
        sys.path.insert(0, str(_path))

import numpy as np


def write_frames(directory: str | Path, count: int = 6, name: str = "frame_{:05d}.png",
                 size: tuple[int, int] = (32, 44), value: int = 90) -> list[Path]:
    """Write ``count`` small PNGs; the content only needs to exist and be readable."""
    import cv2

    target = Path(directory)
    target.mkdir(parents=True, exist_ok=True)
    paths: list[Path] = []
    for index in range(count):
        path = target / name.format(index)
        image = np.full((size[1], size[0], 3), value + index, np.uint8)
        cv2.imwrite(str(path), image)
        paths.append(path)
    return paths


def spec_for(name: str, clip: str, sequences: Sequence[dict[str, Any]],
             provenance: str = "synthetic", pattern: str | None = None,
             root: str = ".") -> dict[str, Any]:
    """A corpus spec with explicit sequences over files named ``<clip>-<frame>_jpg.rf.<hash>.jpg``."""
    return {
        "name": name,
        "provenance": provenance,
        "root": root,
        "source": {"kind": "existing_files", "root": root},
        "pattern": pattern or r"^(?P<clip>.+?)-(?P<frame>\d+)_jpg\.rf\.[0-9a-f]+\.jpg$",
        "sequences": [
            {"id": entry["id"], "clip": clip, "range": entry["range"],
             "split": entry.get("split", "dev"),
             "scenario": entry.get("scenario", []),
             "notes": entry.get("notes", "")}
            for entry in sequences
        ],
    }


def write_dataset(directory: str | Path, clip: str = "clip", frames: Iterable[int] = range(0, 6),
                  size: tuple[int, int] = (32, 44)) -> list[Path]:
    """Write dataset-style frames: ``<clip>-<frame>_jpg.rf.<hash>.jpg``."""
    import cv2

    target = Path(directory)
    target.mkdir(parents=True, exist_ok=True)
    paths = []
    for frame in frames:
        path = target / f"{clip}-{frame:04d}_jpg.rf.{frame:040x}.jpg"
        cv2.imwrite(str(path), np.full((size[1], size[0], 3), 60 + frame, np.uint8))
        paths.append(path)
    return paths


def build_corpus(directory: str | Path, name: str = "fixture", provenance: str = "synthetic",
                 sequences: Sequence[dict[str, Any]] | None = None,
                 frames_per_sequence: int = 6) -> Any:
    """Build a real corpus object from generated dataset-style frames."""
    from capture_corpus import Corpus, build_from_spec

    directory = Path(directory)
    directory.mkdir(parents=True, exist_ok=True)
    write_dataset(directory, clip="clip", frames=range(0, frames_per_sequence * 2))
    entries = list(sequences or [
        {"id": "seq-a", "range": [0, frames_per_sequence - 1], "split": "dev",
         "scenario": ["aiming"]},
        {"id": "seq-b", "range": [frames_per_sequence, frames_per_sequence * 2 - 1],
         "split": "holdout", "scenario": ["transition"]},
    ])
    spec = spec_for(name, "clip", entries, provenance=provenance, root=str(directory))
    return build_from_spec(spec, directory)


def labels_for(corpus: Any, statuses: dict[str, dict[str, Any]],
               labeller: str = "test-labeller") -> dict[str, Any]:
    """A label document; ``statuses`` maps sequence id -> label fields."""
    from label_corpus import init_labels

    document = init_labels(corpus, labeller, "unit test")
    for entry in document["labels"]:
        fields = statuses.get(entry["sequence_id"])
        if not fields:
            continue
        entry.update({
            "status": fields["status"],
            "onset_frame": fields.get("onset_frame"),
            "onset_tolerance": fields.get("onset_tolerance"),
            "end_frame": None,
            "certainty": fields.get("certainty", "certain"),
            "notes": fields.get("notes", "test label"),
            "labelled_at": fields.get("labelled_at", "2026-12-25T00:00:00+00:00"),
        })
    document["counts"] = {
        "labelled": sum(1 for entry in document["labels"] if entry["status"] != "unlabelled"),
        "unlabelled": sum(1 for entry in document["labels"] if entry["status"] == "unlabelled"),
    }
    return document


def detection(status: str, events: Sequence[dict[str, Any]] = (), frames: int = 6,
              failed: int = 0, dropped: int = 0) -> dict[str, Any]:
    """A minimal detection document shaped like ``shot_events`` output."""
    return {
        "status": status,
        "found": bool(events),
        "uncertain": status not in ("shot_likely", "no_event"),
        "counts": {
            "events": len(events),
            "shots": sum(1 for event in events if event.get("status") == "shot_likely"),
            "frames_received": frames,
            "frames_used": frames - failed,
            "frames_failed": failed,
            "steps_measured": max(0, frames - 1 - failed),
            "steps_skipped": 0,
            "dropped_frames": dropped,
        },
        "events": list(events),
        "diagnostics": {},
        "error": None,
        "config": {},
        "replay": {"frames": frames, "elapsed_ms": 1.0, "config_source": "test"},
    }


def event(start_frame: int, status: str = "shot_likely", confidence: float = 0.7,
          end_frame: int | None = None, kind: str = "sudden_motion",
          event_id: int = 1) -> dict[str, Any]:
    return {
        "event_id": event_id,
        "status": status,
        "kind": kind,
        "confidence": confidence,
        "start_frame": start_frame,
        "end_frame": end_frame if end_frame is not None else start_frame + 2,
        "started_at": "",
        "ended_at": "",
        "steps": 2,
        "tracks": [],
        "evidence": {},
    }


def write_run(run_dir: str | Path, corpus: Any, detections: dict[str, dict[str, Any]],
              stage: str = "detection-only", config: dict[str, Any] | None = None,
              assume_fps: float | None = None) -> Path:
    """Write a replay directory the evaluator can read."""
    target = Path(run_dir)
    (target / "detections").mkdir(parents=True, exist_ok=True)
    (target / "payloads").mkdir(parents=True, exist_ok=True)
    records = []
    for sequence in corpus.sequences:
        payload = detections.get(sequence.id)
        if payload is None:
            continue
        (target / "detections" / f"{sequence.id}.json").write_text(
            json.dumps(payload, indent=2) + "\n", encoding="utf-8")
        (target / "payloads" / f"{sequence.id}.jsonl").write_text(
            json.dumps({"frame_index": 0, "tracking": {"status": "tracked", "tracks": []}}) + "\n",
            encoding="utf-8")
        records.append({
            "sequence_id": sequence.id,
            "split": sequence.split,
            "scenario": list(sequence.scenario),
            "frames": payload["counts"]["frames_received"],
            "status": payload["status"],
            "events": len(payload["events"]),
            "frames_failed": payload["counts"]["frames_failed"],
            "seconds": 0.0,
        })
    run = {
        "format": "capture-replay",
        "version": 1,
        "stage": stage,
        "corpus": {"name": corpus.name, "provenance": corpus.provenance,
                   "fingerprint": corpus.fingerprint()},
        "created_at": "2026-12-25T00:00:00+00:00",
        "versions": {"python": "test"},
        "detector_config": config or {"min_frames": 4},
        "detector_config_source": "test",
        "detector_options": {"assume_fps": assume_fps, "use_cue": False},
        "totals": {"sequences": len(records), "frames": sum(r["frames"] for r in records)},
        "sequences": records,
    }
    (target / "run.json").write_text(json.dumps(run, indent=2) + "\n", encoding="utf-8")
    return target
