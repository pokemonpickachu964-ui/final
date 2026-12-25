#!/usr/bin/env python3
"""Replay a capture corpus through the existing capture path and record what the detector saw.

The replay is the only place where this phase touches pixels, and it touches them the same way
the application does: ``ball_detection.detect_balls`` on the frame, ``ball_tracking.BallTracker``
across the frames, ``cue_detection.detect_cue`` for the cue evidence, and then
``shot_events.detect_from_payloads`` over the resulting payloads. No new detector, no new
threshold and no patch to the Phase 9 code: this tool only drives it.

Two stages, so a result can be reproduced without the images:

* ``replay`` - frames -> payloads (``payloads/<sequence>.jsonl``) -> detections
  (``detections/<sequence>.json``) -> ``run.json`` with every configuration that was used.
* ``redetect`` - recorded payloads -> detections again, with the recorded configuration (or an
  explicit override). Same payloads and same configuration give identical statuses, events and
  counts; only the measured detector time in the ``replay`` block differs, because it is a
  measurement, not a result.

Determinism: payloads carry no wall-clock time. A ``timestamp`` is written only when the corpus
records one (or when ``--assume-fps`` states the capture rate), and it is derived from the frame
index, so two replays of the same corpus produce identical payload bytes. ``run.json`` records
the run's wall-clock time and the library versions, which are metadata, not results.

Labels are never read here. The replay cannot see the answers, by construction.
"""
from __future__ import annotations

import argparse
import datetime as _dt
import json
import platform
import sys
import time
from pathlib import Path
from typing import Any, Iterable, Sequence

sys.path.insert(0, str(Path(__file__).resolve().parent))

FORMAT = "capture-replay"
VERSION = 1

STAGE_VISION = "vision+detection"
STAGE_DETECTION = "detection-only"

#: Fields of a detector result that change between identical runs. Dropped when a detection is
#: written, so that "same input, same configuration" is a byte comparison rather than a promise.
VOLATILE_DETECTION_KEYS = ("processed_at",)


def _now_iso() -> str:
    return _dt.datetime.now(_dt.timezone.utc).isoformat(timespec="seconds")


def load_json(path: str | Path) -> Any:
    return json.loads(Path(path).read_text(encoding="utf-8"))


def save_json(path: str | Path, payload: Any) -> None:
    target = Path(path)
    if target.parent and not target.parent.exists():
        target.parent.mkdir(parents=True, exist_ok=True)
    target.write_text(json.dumps(payload, indent=2) + "\n", encoding="utf-8")


def _versions() -> dict[str, str]:
    versions = {"python": platform.python_version(), "platform": platform.system()}
    for name in ("numpy", "cv2"):
        try:
            module = __import__(name)
            versions[name] = str(getattr(module, "__version__", "unknown"))
        except Exception:  # pragma: no cover - only if the environment is broken
            versions[name] = "missing"
    return versions


def _frame_timestamp(index: int, source_timestamp: str | None, fps: float | None) -> str | None:
    """A deterministic timestamp: recorded, or derived from the stated rate, or absent."""
    if source_timestamp:
        return str(source_timestamp)
    if fps and fps > 0:
        return f"t={index / float(fps):.3f}s"
    return None


def stable_detection(payload: dict[str, Any]) -> dict[str, Any]:
    """Drop the fields that change between two runs of the same input."""
    return {key: value for key, value in payload.items() if key not in VOLATILE_DETECTION_KEYS}


# --------------------------------------------------------------------------- #
# Stage 1: frames -> payloads
# --------------------------------------------------------------------------- #
def frames_to_payloads(corpus: Any, sequence: Any, root: str | Path,
                       fps: float | None = None, use_cue: bool = True,
                       ball_config: Any = None, tracker_config: Any = None,
                       cue_config: Any = None) -> tuple[list[dict[str, Any]], dict[str, float]]:
    """Run the capture path over one sequence and return the payloads the detector reads."""
    import ball_detection as balls
    import cue_detection as cue
    from ball_tracking import BallTracker

    base = Path(root)
    tracker = BallTracker(tracker_config)
    payloads: list[dict[str, Any]] = []
    timings = {"detect": 0.0, "track": 0.0, "cue": 0.0}

    for frame in sequence.frames:
        path = base / frame.path
        started = time.perf_counter()
        image = balls.cv2.imread(str(path), balls.cv2.IMREAD_COLOR)
        if image is None:
            ball_result = balls.BallDetectionResult(
                status=balls.STATUS_INVALID_INPUT,
                error=f"could not read image: {frame.path}",
                diagnostics={"reason": f"could not read image: {frame.path}"},
            )
        else:
            ball_result = balls.detect_balls(image, ball_config)
        payload = ball_result.to_dict()
        timings["detect"] += time.perf_counter() - started

        started = time.perf_counter()
        tracking = tracker.update(payload, frame_index=frame.index)
        timings["track"] += time.perf_counter() - started

        cue_payload: dict[str, Any] | None = None
        if use_cue and image is not None:
            started = time.perf_counter()
            try:
                cue_payload = cue.detect_cue(
                    image, cue_config, capture_timestamp=None, ball_result=ball_result,
                ).as_dict()
            except Exception as error:  # a cue-detector crash must not lose the frame
                cue_payload = {"status": "processing_error", "error": str(error)}
            timings["cue"] += time.perf_counter() - started

        payloads.append({
            "frame_index": frame.index,
            "source_frame": frame.source_frame,
            "timestamp": _frame_timestamp(frame.index, frame.timestamp, fps),
            "tracking": tracking.to_dict(),
            "cue": cue_payload,
        })
    return payloads, {key: round(value, 3) for key, value in timings.items()}


# --------------------------------------------------------------------------- #
# Stage 2: payloads -> detections
# --------------------------------------------------------------------------- #
def payloads_to_detections(payloads: Iterable[dict[str, Any]], config: Any,
                           source: str | None = None) -> dict[str, Any]:
    import shot_events

    frames = [payload for payload in payloads]
    started = time.perf_counter()
    result = shot_events.detect_from_payloads(frames, config)
    elapsed = (time.perf_counter() - started) * 1000.0
    detection = stable_detection(result.as_dict())
    detection["replay"] = {
        "frames": len(frames),
        "elapsed_ms": round(elapsed, 2),
        "config_source": source,
    }
    return detection


def read_payloads(path: str | Path) -> list[dict[str, Any]]:
    payloads: list[dict[str, Any]] = []
    with open(path, "r", encoding="utf-8") as handle:
        for line in handle:
            line = line.strip()
            if line:
                payloads.append(json.loads(line))
    return payloads


def write_payloads(path: str | Path, payloads: Iterable[dict[str, Any]]) -> None:
    target = Path(path)
    if target.parent and not target.parent.exists():
        target.parent.mkdir(parents=True, exist_ok=True)
    with open(target, "w", encoding="utf-8") as handle:
        for payload in payloads:
            handle.write(json.dumps(payload, sort_keys=True) + "\n")


def _detector_config(path: str | None) -> tuple[Any, str]:
    """Return ``(config, source)``; the source is metadata, never a field of the frozen config."""
    import shot_events

    if not path:
        return shot_events.ShotEventConfig(), "replay:defaults"
    data = load_json(path)
    if not isinstance(data, dict):
        raise ValueError("the detector config must be a JSON object")
    return shot_events.ShotEventConfig.from_dict(data), f"file:{path}"


# --------------------------------------------------------------------------- #
# Runs
# --------------------------------------------------------------------------- #
def replay(corpus: Any, out_dir: str | Path, root: str | Path | None = None,
           detector_config: str | None = None, assume_fps: float | None = None,
           use_cue: bool = True, only: Iterable[str] | None = None,
           limit: int | None = None, progress: bool = True) -> dict[str, Any]:
    """Run the whole capture path over a corpus and write payloads, detections and metadata."""
    base = Path(root or corpus.root)
    target = Path(out_dir)
    (target / "payloads").mkdir(parents=True, exist_ok=True)
    (target / "detections").mkdir(parents=True, exist_ok=True)

    config, config_source = _detector_config(detector_config)
    wanted = set(only or ())
    sequences = [sequence for sequence in corpus.sequences
                 if not wanted or sequence.id in wanted]
    if limit is not None:
        sequences = sequences[:max(0, limit)]
    if not sequences:
        raise ValueError("no sequence matched the selection")

    started_at = _now_iso()
    records: list[dict[str, Any]] = []
    totals = {"frames": 0, "detect_s": 0.0, "track_s": 0.0, "cue_s": 0.0, "detect_ms": 0.0}
    for sequence in sequences:
        sequence_started = time.perf_counter()
        if sequence.frames:
            payloads, timings = frames_to_payloads(corpus, sequence, base, assume_fps, use_cue)
            write_payloads(target / "payloads" / f"{sequence.id}.jsonl", payloads)
            source_payloads = target / "payloads" / f"{sequence.id}.jsonl"
            totals["detect_s"] += timings["detect"]
            totals["track_s"] += timings["track"]
            totals["cue_s"] += timings["cue"]
        elif sequence.payloads:
            stored = Path(sequence.payloads)
            if not stored.is_absolute() and not stored.is_file():
                stored = base / stored
            if not stored.is_file():
                raise ValueError(f"{sequence.id}: payload file {sequence.payloads} is missing")
            payloads = read_payloads(stored)
            write_payloads(target / "payloads" / f"{sequence.id}.jsonl", payloads)
        else:
            raise ValueError(f"{sequence.id} has neither frames nor payloads")

        detection = payloads_to_detections(payloads, config, config_source)
        save_json(target / "detections" / f"{sequence.id}.json", detection)
        totals["frames"] += len(payloads)
        totals["detect_ms"] += detection["replay"]["elapsed_ms"]
        record = {
            "sequence_id": sequence.id,
            "split": sequence.split,
            "scenario": list(sequence.scenario),
            "frames": len(payloads),
            "status": detection.get("status"),
            "events": len(detection.get("events") or ()),
            "frames_failed": (detection.get("counts") or {}).get("frames_failed"),
            "seconds": round(time.perf_counter() - sequence_started, 2),
        }
        records.append(record)
        if progress:
            print(f"  {sequence.id:<18} {len(payloads):>3}f status={record['status']:<18} "
                  f"events={record['events']} failed={record['frames_failed']}")

    run = {
        "format": FORMAT,
        "version": VERSION,
        "stage": STAGE_VISION if any(sequence.frames for sequence in sequences) else STAGE_DETECTION,
        "corpus": {"name": corpus.name, "provenance": corpus.provenance,
                   "fingerprint": corpus.fingerprint()},
        "created_at": started_at,
        "versions": _versions(),
        "detector_config": config.to_dict(),
        "detector_config_source": config_source,
        "detector_options": {"assume_fps": assume_fps, "use_cue": use_cue},
        "totals": {
            "sequences": len(sequences),
            "frames": totals["frames"],
            "detect_s": round(totals["detect_s"], 2),
            "track_s": round(totals["track_s"], 2),
            "cue_s": round(totals["cue_s"], 2),
            "detector_ms": round(totals["detect_ms"], 2),
        },
        "sequences": records,
    }
    save_json(target / "run.json", run)
    return run


def redetect(run_dir: str | Path, out_dir: str | Path,
             detector_config: str | None = None) -> dict[str, Any]:
    """Re-run only the detection stage from the recorded payloads."""
    source = Path(run_dir)
    run = load_json(source / "run.json")
    if run.get("format") != FORMAT:
        raise ValueError(f"{source}/run.json is not a {FORMAT} document")

    if detector_config:
        config, source_name = _detector_config(detector_config)
    else:
        config = _config_from_dict(run.get("detector_config") or {})
        source_name = "run.json"

    target = Path(out_dir)
    (target / "detections").mkdir(parents=True, exist_ok=True)
    records: list[dict[str, Any]] = []
    for record in run.get("sequences") or ():
        sequence_id = record["sequence_id"]
        payloads = read_payloads(source / "payloads" / f"{sequence_id}.jsonl")
        detection = payloads_to_detections(payloads, config, source_name)
        save_json(target / "detections" / f"{sequence_id}.json", detection)
        records.append({
            "sequence_id": sequence_id,
            "split": record.get("split"),
            "scenario": record.get("scenario") or [],
            "frames": len(payloads),
            "status": detection.get("status"),
            "events": len(detection.get("events") or ()),
            "frames_failed": (detection.get("counts") or {}).get("frames_failed"),
            "seconds": 0.0,
        })

    if detector_config:
        payloads_run = dict(run)
        payloads_run["created_at"] = _now_iso()
        payloads_run["detector_config"] = config.to_dict()
        payloads_run["detector_config_source"] = source_name
        payloads_run["stage"] = STAGE_DETECTION
        payloads_run["sequences"] = records
        payloads_run["totals"] = {**run.get("totals", {}), "detector_ms": 0.0}
    else:
        payloads_run = dict(run)
    save_json(target / "run.json", payloads_run)
    return payloads_run


def _config_from_dict(data: dict[str, Any]) -> Any:
    import shot_events

    return shot_events.ShotEventConfig.from_dict(dict(data or {}))


# --------------------------------------------------------------------------- #
# CLI
# --------------------------------------------------------------------------- #
def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Replay a capture corpus through the existing pipeline and the shot-event "
                    "detector, writing payloads and detections.")
    commands = parser.add_subparsers(dest="command", required=True)

    run = commands.add_parser("replay", help="frames -> payloads -> detections")
    run.add_argument("--corpus", required=True)
    run.add_argument("--out", required=True, help="directory for payloads/, detections/, run.json")
    run.add_argument("--root", help="override the corpus root")
    run.add_argument("--detector-config", help="shot-event config override (JSON)")
    run.add_argument("--assume-fps", type=float,
                     help="capture rate to derive timestamps from (omit when unknown)")
    run.add_argument("--no-cue", action="store_true", help="skip cue detection (faster)")
    run.add_argument("--only", action="append", default=[], help="replay only these sequence ids")
    run.add_argument("--limit", type=int, help="replay only the first N sequences")
    run.add_argument("--quiet", action="store_true")

    again = commands.add_parser("redetect", help="payloads -> detections again (no images)")
    again.add_argument("--run", required=True, help="a directory written by `replay`")
    again.add_argument("--out", required=True)
    again.add_argument("--detector-config", help="override the recorded configuration")

    args = parser.parse_args(argv)

    from capture_corpus import Corpus, CorpusError, base_path  # noqa: PLC0415

    try:
        if args.command == "replay":
            corpus = Corpus.from_dict(load_json(args.corpus))
            base = base_path(corpus, args.corpus, args.root)
            report = replay(corpus, args.out, base, args.detector_config, args.assume_fps,
                            use_cue=not args.no_cue, only=args.only, limit=args.limit,
                            progress=not args.quiet)
            totals = report["totals"]
            print(f"{report['stage']}: {totals['sequences']} sequence(s), {totals['frames']} frame(s)")
            print(f"  ball detection {totals['detect_s']:.1f}s, tracking {totals['track_s']:.1f}s, "
                  f"cue {totals['cue_s']:.1f}s, detector {totals['detector_ms']:.1f}ms")
            print(f"  wrote {args.out}/payloads, {args.out}/detections and {args.out}/run.json")
            return 0

        if args.command == "redetect":
            report = redetect(args.run, args.out, args.detector_config)
            print(f"re-detected {report['totals']['sequences']} sequence(s) from {args.run}/payloads")
            print(f"  configuration: {report.get('detector_config_source')}")
            return 0
    except (ValueError, CorpusError) as error:
        print(f"replay error: {error}", file=sys.stderr)
        return 2

    parser.print_help()
    return 2


if __name__ == "__main__":
    sys.exit(main())
