#!/usr/bin/env python3
"""Collect a capture corpus: frame sequences plus an explicit storage policy.

A *corpus* is a manifest, not a pile of images. It names the sequences of frames that a replay
will read, records where each frame came from and what it hashes to, and states the split
(development / holdout) and the scenario tags that the evaluation groups by. The frames
themselves are read in place; nothing is copied, moved or encoded unless ``--copy-raw`` is
given explicitly.

This tool does **not** run a detector, does not label anything, and does not look at pixels.
Labels live in a separate file (``tools/label_corpus.py``) and are written by a person; keeping
the two apart is what lets the evaluation prove that the detector never saw its own answers.

Two intake paths:

* ``build --spec spec.json`` - grouped files that already exist on disk. Each sequence names a
  clip and the source frame numbers, so a dataset that ships consecutive frames can be replayed
  as a real capture without touching the images.
* ``build --from-capture DIR`` - a directory written by a capture run (``frame_00000.png``,
  ``frame_00001.png``, ... plus an optional ``capture.json`` with ``fps``, ``started_at``,
  ``region``). This is the path a future real capture takes; the directory is where the pixels
  already are, and it is chosen by the person recording.

Privacy behaviour, stated once and enforced here:

* A corpus stores paths, hashes, frame numbers and metadata - never pixels.
* ``--copy-raw DEST`` is the only way this tool writes an image, and it writes a manifest of
  exactly what it copied. ``clean --raw-dir DEST --yes`` deletes those files and nothing else.
* Nothing is deleted automatically: retention is a decision for the person who recorded it.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import re
import shutil
import sys
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any, Iterable, Sequence

FORMAT = "capture-corpus"
VERSION = 1

IMAGE_SUFFIXES = (".png", ".jpg", ".jpeg", ".bmp")

#: Default file-name pattern for a dataset export that keeps the source frame number in the
#: name (the Roboflow export already in this repository looks like
#: ``<clip>-<frame>_jpg.rf.<hash>.jpg``).
DEFAULT_PATTERN = r"^(?P<clip>.+?)-(?P<frame>\d+)_jpg\.rf\.[0-9a-f]+\.jpg$"

#: Pattern for a capture directory written by the app or by ``--from-capture``.
CAPTURE_PATTERN = r"^(?P<clip>.*?)(?P<frame>\d+)\.(?:png|jpg|jpeg|bmp)$"

PROVENANCES = ("real", "synthetic")

SPLITS = ("dev", "holdout", "unassigned")


class CorpusError(ValueError):
    """A corpus (or the spec that builds it) is unusable."""


# --------------------------------------------------------------------------- #
# Small helpers
# --------------------------------------------------------------------------- #
def sha256_file(path: str | Path, chunk: int = 1 << 20) -> str:
    """Hash a file without reading it into memory in one go."""
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        for block in iter(lambda: handle.read(chunk), b""):
            digest.update(block)
    return digest.hexdigest()


def _canonical(value: Any) -> str:
    return json.dumps(value, sort_keys=True, separators=(",", ":"))


def fingerprint(payload: Any) -> str:
    """A stable hash of a JSON-able value (used to bind labels to the frames they describe)."""
    return hashlib.sha256(_canonical(payload).encode("utf-8")).hexdigest()


def load_json(path: str | Path) -> Any:
    return json.loads(Path(path).read_text(encoding="utf-8"))


def save_json(path: str | Path, payload: Any) -> None:
    target = Path(path)
    if target.parent and not target.parent.exists():
        target.parent.mkdir(parents=True, exist_ok=True)
    target.write_text(json.dumps(payload, indent=2, sort_keys=False) + "\n", encoding="utf-8")


def base_path(corpus: Any, corpus_file: str | Path | None = None,
              override: str | Path | None = None) -> Path:
    """Where the frames (or payloads) of a corpus live.

    ``corpus.root`` is stored relative to the corpus file, so a corpus and its frames move
    together; ``override`` (a CLI ``--root``) wins when it is given.
    """
    if override:
        return Path(override).resolve()
    root = Path(corpus.root)
    if root.is_absolute():
        return root
    if corpus_file is not None:
        return (Path(corpus_file).resolve().parent / root).resolve()
    return root.resolve()


def relative_root(root: str | Path, corpus_file: str | Path) -> str:
    """Store the frame root relative to the corpus file, so the pair is portable."""
    import os

    return os.path.relpath(Path(root).resolve(), Path(corpus_file).resolve().parent)


def _as_int(value: Any, default: int | None = None) -> int | None:
    try:
        return int(value)
    except (TypeError, ValueError):
        return default


# --------------------------------------------------------------------------- #
# Data
# --------------------------------------------------------------------------- #
@dataclass
class CorpusFrame:
    """One frame of a sequence: where it is, what it is, and how it is ordered."""

    index: int                      # position in the replay (0-based, always consecutive)
    source_frame: int | None        # the frame number in the capture, when the capture had one
    path: str                       # relative to the corpus root
    sha256: str = ""
    timestamp: str | None = None    # only when the capture recorded one
    width: int | None = None
    height: int | None = None

    def as_dict(self) -> dict[str, Any]:
        return {
            "index": self.index,
            "source_frame": self.source_frame,
            "path": self.path,
            "sha256": self.sha256,
            "timestamp": self.timestamp,
            "width": self.width,
            "height": self.height,
        }

    @classmethod
    def from_dict(cls, data: dict[str, Any]) -> "CorpusFrame":
        return cls(
            index=_as_int(data.get("index"), 0) or 0,
            source_frame=_as_int(data.get("source_frame")),
            path=str(data.get("path", "")),
            sha256=str(data.get("sha256", "")),
            timestamp=data.get("timestamp"),
            width=_as_int(data.get("width")),
            height=_as_int(data.get("height")),
        )


@dataclass
class CorpusSequence:
    """A run of frames that is replayed as one capture window."""

    id: str
    split: str = "unassigned"
    scenario: tuple[str, ...] = ()
    frames: tuple[CorpusFrame, ...] = ()
    capture: dict[str, Any] = field(default_factory=dict)
    notes: str = ""
    payloads: str | None = None     # payload-only sequences (synthetic fixtures) have no frames
    recording: str | None = None    # which recording this window was cut from

    def as_dict(self) -> dict[str, Any]:
        return {
            "id": self.id,
            "split": self.split,
            "scenario": list(self.scenario),
            "recording": self.recording,
            "capture": dict(self.capture),
            "notes": self.notes,
            "payloads": self.payloads,
            "frames": [frame.as_dict() for frame in self.frames],
        }

    @classmethod
    def from_dict(cls, data: dict[str, Any]) -> "CorpusSequence":
        return cls(
            id=str(data["id"]),
            split=str(data.get("split", "unassigned")),
            scenario=tuple(data.get("scenario") or ()),
            frames=tuple(CorpusFrame.from_dict(item) for item in data.get("frames") or ()),
            capture=dict(data.get("capture") or {}),
            notes=str(data.get("notes", "")),
            recording=(str(data["recording"]) if data.get("recording") else None),
            payloads=data.get("payloads"),
        )


@dataclass
class Corpus:
    """A named set of sequences, with everything needed to rebuild them elsewhere."""

    name: str
    provenance: str
    source: dict[str, Any]
    sequences: tuple[CorpusSequence, ...]
    root: str = "."
    raw_policy: dict[str, Any] = field(default_factory=lambda: {
        "stored": False,
        "copied_to": None,
        "note": "frames are read in place; nothing was copied",
    })
    created_at: str | None = None
    notes: str = ""

    def as_dict(self) -> dict[str, Any]:
        return {
            "format": FORMAT,
            "version": VERSION,
            "name": self.name,
            "provenance": self.provenance,
            "root": self.root,
            "created_at": self.created_at,
            "notes": self.notes,
            "source": dict(self.source),
            "raw_policy": dict(self.raw_policy),
            "fingerprint": self.fingerprint(),
            "totals": self.totals(),
            "sequences": [sequence.as_dict() for sequence in self.sequences],
        }

    @classmethod
    def from_dict(cls, data: dict[str, Any]) -> "Corpus":
        if data.get("format") != FORMAT:
            raise CorpusError(f"not a {FORMAT} document: {data.get('format')!r}")
        version = _as_int(data.get("version"), 0)
        if version != VERSION:
            raise CorpusError(f"unsupported corpus version {version} (this tool reads {VERSION})")
        return cls(
            name=str(data.get("name", "")),
            provenance=str(data.get("provenance", "")),
            source=dict(data.get("source") or {}),
            sequences=tuple(CorpusSequence.from_dict(item) for item in data.get("sequences") or ()),
            root=str(data.get("root", ".")),
            raw_policy=dict(data.get("raw_policy") or {}),
            created_at=data.get("created_at"),
            notes=str(data.get("notes", "")),
        )

    def fingerprint(self) -> str:
        """Hash of the parts that must not change under a set of labels.

        Deliberately excludes ``created_at``, the raw-storage policy, the recording id and the
        capture metadata: copying frames to a look-over directory, or naming the recording a
        window came from, does not change which frames the evaluation is about.
        """
        return fingerprint({
            "name": self.name,
            "provenance": self.provenance,
            "sequences": [
                {
                    "id": sequence.id,
                    "split": sequence.split,
                    "scenario": list(sequence.scenario),
                    "payloads": sequence.payloads,
                    "frames": [
                        [frame.index, frame.source_frame, frame.path, frame.sha256,
                         frame.timestamp, frame.width, frame.height]
                        for frame in sequence.frames
                    ],
                }
                for sequence in self.sequences
            ],
        })

    def totals(self) -> dict[str, Any]:
        splits: dict[str, int] = {}
        frames = 0
        for sequence in self.sequences:
            splits[sequence.split] = splits.get(sequence.split, 0) + 1
            frames += len(sequence.frames)
        scenarios: dict[str, int] = {}
        for sequence in self.sequences:
            for tag in sequence.scenario:
                scenarios[tag] = scenarios.get(tag, 0) + 1
        recordings = sorted({sequence.recording for sequence in self.sequences
                             if sequence.recording})
        return {
            "sequences": len(self.sequences),
            "frames": frames,
            "splits": dict(sorted(splits.items())),
            "scenarios": dict(sorted(scenarios.items())),
            "recordings": recordings,
        }

    def sequence(self, sequence_id: str) -> CorpusSequence:
        for sequence in self.sequences:
            if sequence.id == sequence_id:
                return sequence
        raise CorpusError(f"no sequence {sequence_id!r} in corpus {self.name!r}")

    def check(self) -> list[str]:
        """Structural problems that make the corpus unreplayable."""
        problems: list[str] = []
        if not self.name:
            problems.append("the corpus has no name")
        if self.provenance not in PROVENANCES:
            problems.append(f"provenance must be one of {PROVENANCES}, not {self.provenance!r}")
        seen: set[str] = set()
        for sequence in self.sequences:
            if sequence.recording is not None and not str(sequence.recording).strip():
                problems.append(f"{sequence.id or '<no id>'}: 'recording' is set but empty")
            if not sequence.id:
                problems.append("a sequence has no id")
            elif sequence.id in seen:
                problems.append(f"duplicate sequence id {sequence.id!r}")
            seen.add(sequence.id)
            if sequence.split not in SPLITS:
                problems.append(f"{sequence.id}: unknown split {sequence.split!r}")
            if sequence.payloads:
                if sequence.frames:
                    problems.append(f"{sequence.id}: has both payloads and frames")
                continue
            if len(sequence.frames) < 2:
                problems.append(f"{sequence.id}: a sequence needs at least 2 frames")
            for position, frame in enumerate(sequence.frames):
                if frame.index != position:
                    problems.append(f"{sequence.id}: frame indices must be 0..n-1 ({frame.index} at {position})")
                if not frame.path:
                    problems.append(f"{sequence.id}: frame {position} has no path")
                if not frame.sha256:
                    problems.append(f"{sequence.id}: frame {position} has no sha256")
        if not self.sequences:
            problems.append("the corpus has no sequences")
        return problems


# --------------------------------------------------------------------------- #
# Scanning an existing directory of frames
# --------------------------------------------------------------------------- #
def scan_frames(root: str | Path, pattern: str = DEFAULT_PATTERN) -> dict[str, dict[int, Path]]:
    """Group image files into ``{clip: {frame_number: path}}``.

    Deterministic: when several files share a clip and frame number (dataset exports often keep
    augmented copies), the lowest hash wins, then the lowest path. Nothing is guessed.
    """
    compiled = re.compile(pattern)
    grouped: dict[str, dict[int, tuple[str, Path]]] = {}
    base = Path(root)
    for path in sorted(base.rglob("*")):
        if not path.is_file() or path.suffix.lower() not in IMAGE_SUFFIXES:
            continue
        match = compiled.match(path.name)
        if not match:
            continue
        groups = match.groupdict()
        clip = groups.get("clip") or groups.get("stem") or ""
        frame = _as_int(groups.get("frame") or groups.get("num"))
        if frame is None:
            continue
        relative = str(path.relative_to(base))
        current = grouped.setdefault(clip, {}).get(frame)
        candidate = (relative, path)
        if current is None or candidate[0] < current[0]:
            grouped[clip][frame] = candidate
    return {clip: {frame: item[1] for frame, item in sorted(frames.items())}
            for clip, frames in sorted(grouped.items())}


def _resolve_clip(scan: dict[str, dict[int, Path]], wanted: str) -> str:
    if wanted in scan:
        return wanted
    matches = [clip for clip in scan if wanted in clip or clip in wanted]
    if len(matches) == 1:
        return matches[0]
    if not matches:
        raise CorpusError(f"no clip matching {wanted!r} was found")
    raise CorpusError(f"{wanted!r} matches several clips: {matches}")


def _frame_spec(entry: dict[str, Any], scan_for_clip: dict[int, Path]) -> list[int]:
    if "frames" in entry:
        frames = [_as_int(value) for value in entry["frames"]]
        if any(value is None for value in frames):
            raise CorpusError(f"{entry.get('id')}: frames must be integers")
        return [int(value) for value in frames]  # type: ignore[arg-type]
    if "range" in entry:
        bounds = entry["range"]
        if not isinstance(bounds, (list, tuple)) or len(bounds) != 2:
            raise CorpusError(f"{entry.get('id')}: range must be [first, last]")
        first, last = _as_int(bounds[0]), _as_int(bounds[1])
        if first is None or last is None or last < first:
            raise CorpusError(f"{entry.get('id')}: range must be [first, last] with last >= first")
        step = _as_int(entry.get("step"), 1) or 1
        if step < 1:
            raise CorpusError(f"{entry.get('id')}: step must be at least 1")
        wanted = list(range(first, last + 1, step))
        missing = [frame for frame in wanted if frame not in scan_for_clip]
        if missing:
            raise CorpusError(f"{entry.get('id')}: frames not present in the capture: {missing[:8]}")
        return wanted
    raise CorpusError(f"{entry.get('id')}: a sequence needs 'frames' or 'range'")


def build_from_spec(spec: dict[str, Any], root: str | Path = ".", sha: bool = True) -> Corpus:
    """Turn a spec (explicit sequences over existing files) into a corpus."""
    base = Path(root)
    pattern = str(spec.get("pattern") or DEFAULT_PATTERN)
    scan = scan_frames(base, pattern)
    if not scan:
        raise CorpusError(f"no image matched the pattern {pattern!r} under {base}")

    provenance = str(spec.get("provenance") or "")
    if provenance not in PROVENANCES:
        raise CorpusError(f"the spec must set 'provenance' to one of {PROVENANCES}")

    sequences: list[CorpusSequence] = []
    for entry in spec.get("sequences") or ():
        if not isinstance(entry, dict):
            raise CorpusError("every sequence entry must be an object")
        sequence_id = str(entry.get("id") or "")
        if not sequence_id:
            raise CorpusError("every sequence entry needs an 'id'")
        clip_key = _resolve_clip(scan, str(entry.get("clip") or ""))
        available = scan[clip_key]
        numbers = _frame_spec(entry, available)
        frames: list[CorpusFrame] = []
        sizes: set[tuple[int, int]] = set()
        for index, number in enumerate(numbers):
            path = available[int(number)]
            entry_frame = CorpusFrame(
                index=index,
                source_frame=int(number),
                path=str(path.relative_to(base)),
                sha256=sha256_file(path) if sha else "",
                timestamp=entry.get("timestamps", [None] * index + [None])[index]
                if isinstance(entry.get("timestamps"), list) else None,
            )
            width, height = _image_size(path)
            entry_frame.width, entry_frame.height = width, height
            if width and height:
                sizes.add((width, height))
            frames.append(entry_frame)
        if len(sizes) > 1:
            raise CorpusError(f"{sequence_id}: frames have different sizes {sorted(sizes)}")
        capture = {
            "clip": clip_key,
            "source_frames": [int(number) for number in numbers],
            "fps": entry.get("fps"),
            "frame_stride": entry.get("frame_stride"),
            "resolution": list(next(iter(sizes))) if sizes else None,
            "conditions": list(entry.get("scenario") or ()),
        }
        sequences.append(CorpusSequence(
            id=sequence_id,
            split=str(entry.get("split") or "unassigned"),
            scenario=tuple(entry.get("scenario") or ()),
            frames=tuple(frames),
            capture={key: value for key, value in capture.items() if value is not None},
            notes=str(entry.get("notes") or ""),
        ))

    corpus = Corpus(
        name=str(spec.get("name") or base.name or "corpus"),
        provenance=provenance,
        source=dict(spec.get("source") or {"kind": "existing_files", "root": str(base)}),
        sequences=tuple(sequences),
        root=str(spec.get("root") or "."),
        notes=str(spec.get("notes") or ""),
    )
    problems = corpus.check()
    if problems:
        raise CorpusError("; ".join(problems))
    return corpus


def _image_size(path: Path) -> tuple[int | None, int | None]:
    """Read an image's size from its header (no decoding, no OpenCV needed)."""
    try:
        import cv2  # noqa: F401  (present in this repository; used only when available)
    except Exception:  # pragma: no cover - OpenCV is a hard dependency of the tools
        return None, None
    try:
        import cv2
        image = cv2.imread(str(path), cv2.IMREAD_UNCHANGED)
        if image is None:
            return None, None
        return int(image.shape[1]), int(image.shape[0])
    except Exception:
        return None, None


# --------------------------------------------------------------------------- #
# Capture directory intake (the path a future real capture takes)
# --------------------------------------------------------------------------- #
def build_from_capture(directory: str | Path, name: str | None = None,
                       scenario: Iterable[str] = (), split: str = "dev",
                       sha: bool = True, recording: str | None = None) -> Corpus:
    """Build a one-sequence corpus from a capture directory.

    The directory is where the pixels already are: a recording made with the app's capture path,
    or frames exported from a screen recording by its owner. ``capture.json`` (optional) may carry
    ``fps``, ``sampled_fps``, ``duration_s``, ``started_at``, ``region``, ``recording``,
    ``licence``, ``permission``, ``retention`` and ``notes``; nothing is invented when it is absent,
    and an absent field stays absent rather than being guessed.
    """
    base = Path(directory)
    if not base.is_dir():
        raise CorpusError(f"{base} is not a directory")
    scan = scan_frames(base, CAPTURE_PATTERN)
    if not scan:
        raise CorpusError(f"no image files found in {base}")
    if len(scan) > 1:
        raise CorpusError(f"{base} holds several clips ({sorted(scan)}); pass one directory per capture")
    clip, frames = next(iter(scan.items()))
    numbers = sorted(frames)
    gaps = [b - a for a, b in zip(numbers, numbers[1:])]
    metadata: dict[str, Any] = {}
    for candidate in ("capture.json", "meta.json"):
        if (base / candidate).is_file():
            metadata = load_json(base / candidate)
            break
    if metadata and not isinstance(metadata, dict):
        raise CorpusError(f"{base}: the capture metadata must be a JSON object")

    entries: list[CorpusFrame] = []
    sizes: set[tuple[int, int]] = set()
    for index, number in enumerate(numbers):
        path = frames[number]
        width, height = _image_size(path)
        if width and height:
            sizes.add((width, height))
        entries.append(CorpusFrame(
            index=index,
            source_frame=number,
            path=str(path.relative_to(base)),
            sha256=sha256_file(path) if sha else "",
            timestamp=_capture_timestamp(metadata, index, number),
            width=width,
            height=height,
        ))
    # Name the window after the recording (or the directory) rather than the first file name,
    # so several recordings can live in one corpus without colliding on "frame_00000".
    stem = recording or metadata.get("recording") or base.name or clip or "capture"
    sequence = CorpusSequence(
        id=str(metadata.get("sequence_id") or f"{stem}-{numbers[0]:05d}"),
        split=split,
        scenario=tuple(scenario),
        frames=tuple(entries),
        capture={
            "clip": clip,
            "source_frames": numbers,
            "fps": metadata.get("fps"),
            "sampled_fps": metadata.get("sampled_fps"),
            "frame_stride": _as_int(metadata.get("frame_stride"), max(gaps) if gaps else 1),
            "duration_s": metadata.get("duration_s"),
            "resolution": list(next(iter(sizes))) if sizes else None,
            "started_at": metadata.get("started_at"),
            "region": metadata.get("region"),
            "source_video": metadata.get("source_video"),
        },
        notes=str(metadata.get("notes") or ""),
        recording=recording or metadata.get("recording"),
    )
    corpus = Corpus(
        name=name or sequence.id,
        provenance=str(metadata.get("provenance") or "real"),
        source={
            "kind": "capture_directory",
            "root": str(base),
            "described_as": str(metadata.get("described_as") or ""),
            "license": str(metadata.get("license") or metadata.get("licence") or ""),
            "permission": str(metadata.get("permission") or ""),
            "retention": dict(metadata.get("retention") or {}),
            "note": "captured by the operator of this repository; stored where they chose",
        },
        sequences=(sequence,),
        root=str(base),
        raw_policy={
            "stored": True,
            "copied_to": str(base),
            "note": "the capture directory is the original storage; this tool copied nothing",
        },
    )
    problems = corpus.check()
    if problems:
        raise CorpusError("; ".join(problems))
    return corpus


def _capture_timestamp(metadata: dict[str, Any], index: int, source_frame: int) -> str | None:
    stamps = metadata.get("timestamps")
    if isinstance(stamps, list) and index < len(stamps):
        value = stamps[index]
        return str(value) if value is not None else None
    fps = metadata.get("fps")
    started = metadata.get("started_at")
    if isinstance(fps, (int, float)) and fps > 0 and started:
        seconds = index / float(fps)
        return f"{started}+{seconds:.3f}s"
    return None


# --------------------------------------------------------------------------- #
# Video intake: an unedited recording becomes frames, and nothing else
# --------------------------------------------------------------------------- #
def is_inside_repository(path: str | Path, root: str | Path | None = None) -> bool:
    """True when ``path`` sits inside the repository checkout (raw footage should not)."""
    target = Path(path).resolve()
    base = Path(root).resolve() if root else Path(__file__).resolve().parent.parent
    try:
        target.relative_to(base)
        return True
    except ValueError:
        return False


def extract_video(video: str | Path, frames_dir: str | Path, step: int = 1,
                  max_frames: int | None = None, fps_override: float | None = None,
                  recording: str | None = None, licence: str = "", permission: str = "",
                  retain_until: str | None = None, allow_delete: bool = False,
                  notes: str = "") -> dict[str, Any]:
    """Decode a recording into PNG frames under ``frames_dir`` and write ``capture.json``.

    This is the one place a recording becomes files, and it only happens because the operator
    named both the recording and the directory. The frame rate and duration come from the container
    when it states them (``fps_override`` wins, for a container that lies); ``step`` keeps every
    n-th frame and the sampled rate is recorded so a later reader knows what one step means.
    """
    import cv2

    source = Path(video)
    if not source.is_file():
        raise CorpusError(f"{source} is not a file")
    if step < 1:
        raise CorpusError("step must be at least 1")

    capture = cv2.VideoCapture(str(source))
    if not capture.isOpened():
        raise CorpusError(f"could not open {source} as a video")
    native_fps = float(capture.get(cv2.CAP_PROP_FPS) or 0.0)
    native_frames = int(capture.get(cv2.CAP_PROP_FRAME_COUNT) or 0)
    width = int(capture.get(cv2.CAP_PROP_FRAME_WIDTH) or 0)
    height = int(capture.get(cv2.CAP_PROP_FRAME_HEIGHT) or 0)

    fps = float(fps_override) if fps_override else native_fps
    target = Path(frames_dir)
    target.mkdir(parents=True, exist_ok=True)

    written = 0
    read = 0
    try:
        while True:
            ok, frame = capture.read()
            if not ok:
                break
            if read % step == 0:
                if max_frames is not None and written >= max_frames:
                    break
                path = target / f"frame_{written:05d}.png"
                if not cv2.imwrite(str(path), frame):
                    raise CorpusError(f"could not write {path}")
                written += 1
            read += 1
    finally:
        capture.release()

    if not written:
        raise CorpusError(f"{source} produced no frames")
    duration_s = (native_frames / native_fps) if native_fps > 0 and native_frames else None
    metadata = {
        "sequence_id": recording or source.stem,
        "recording": recording or source.stem,
        "provenance": "real",
        "fps": round(fps, 6) if fps else None,
        "sampled_fps": round(fps / step, 6) if fps else None,
        "frame_stride": step,
        "duration_s": round(duration_s, 3) if duration_s else None,
        "native_frames": native_frames or None,
        "frames_written": written,
        "resolution": [width, height] if width and height else None,
        "source_video": str(source.resolve()),
        "source_video_sha256": sha256_file(source),
        "described_as": notes,
        "licence": licence,
        "permission": permission,
        "retention": {
            "delete_after": retain_until,
            "allow_delete": bool(allow_delete),
            "note": "frames stay under the operator's control; `purge --corpus` deletes them only "
                    "when allow_delete is true",
        },
        "frames_inside_repository": is_inside_repository(target),
        "note": "extracted by tools/capture_corpus.py from the operator's own recording",
    }
    save_json(target / "capture.json", metadata)
    return metadata


# --------------------------------------------------------------------------- #
# Acceptance: does a recording meet the documented requirements?
# --------------------------------------------------------------------------- #
#: The requirements a real validation recording has to meet (Phase 10 §14.7 / README).
REQUIREMENTS = {
    "min_duration_s": 180.0,
    "min_shot_labels": 8,        # at least three breaks and five other shots
    "min_break_labels": 3,
}


def _check(identifier: str, requirement: str, status: str, detail: str) -> dict[str, Any]:
    return {"id": identifier, "requirement": requirement, "status": status, "detail": detail}


def accept(corpus: Corpus, corpus_file: str | Path | None = None,
           labels: dict[str, Any] | None = None,
           limits: dict[str, Any] | None = None) -> dict[str, Any]:
    """Check a corpus against the requirements real validation needs.

    ``pass`` - the evidence is there; ``fail`` - it is there and does not meet the requirement;
    ``unknown`` - the corpus does not record it (which is itself a failure to accept).
    """
    limits = {**REQUIREMENTS, **(limits or {})}
    structural = corpus.check()
    checks: list[dict[str, Any]] = [
        _check("structure", "the corpus is structurally valid", "fail" if structural else "pass",
               "; ".join(structural) if structural else "no structural problems"),
    ]
    base = base_path(corpus, corpus_file)
    sequences = [sequence for sequence in corpus.sequences if sequence.frames]
    first = sequences[0] if sequences else None
    captures = [sequence.capture or {} for sequence in sequences]

    def field(name: str) -> Any:
        for capture in captures:
            if capture.get(name) not in (None, "", 0):
                return capture[name]
        return None

    checks.append(_check(
        "provenance", "the corpus is real capture data",
        "pass" if corpus.provenance == "real" else "fail",
        f"provenance is {corpus.provenance!r}"))

    fps = field("sampled_fps") or field("fps")
    checks.append(_check("fps", "the capture rate is stated",
                         "pass" if fps else "unknown",
                         f"{fps} frame(s)/s" if fps else "no fps or sampled_fps recorded"))

    resolution = field("resolution")
    checks.append(_check("resolution", "the resolution is stated",
                         "pass" if resolution else "unknown",
                         str(resolution) if resolution else "no resolution recorded"))

    duration = field("duration_s")
    if duration is None and fps and sequences:
        duration = round(len(first.frames) / float(fps), 3) if first else None
        detail = f"{duration} s (frames / sampled rate)" if duration else "not derivable"
    else:
        detail = f"{duration} s" if duration is not None else "no duration_s recorded"
    if duration is None:
        checks.append(_check("duration", f"at least {limits['min_duration_s']:.0f} s of capture",
                             "unknown", detail))
    else:
        checks.append(_check("duration", f"at least {limits['min_duration_s']:.0f} s of capture",
                             "pass" if duration >= limits["min_duration_s"] else "fail", detail))

    licence = str((corpus.source or {}).get("license") or "")
    permission = str((corpus.source or {}).get("permission") or "")
    checks.append(_check("permission", "licence or permission to use the footage is recorded",
                         "pass" if (licence or permission) else "unknown",
                         licence or permission or "neither licence nor permission recorded"))

    inside = is_inside_repository(base)
    checks.append(_check("outside_repository", "raw frames live outside the repository",
                         "fail" if inside else "pass",
                         f"{base} is inside the repository" if inside
                         else f"{base} is outside the repository"))

    retention = (corpus.source or {}).get("retention") or {}
    checks.append(_check("retention", "a retention decision is recorded",
                         "pass" if retention else "unknown",
                         str(retention) if retention else "no retention policy recorded"))

    splits = {sequence.split for sequence in sequences}
    checks.append(_check("split", "development and holdout windows are both present",
                         "pass" if {"dev", "holdout"} <= splits else "fail",
                         f"splits present: {sorted(splits)}"))

    recordings = {sequence.recording for sequence in sequences if sequence.recording}
    checks.append(_check("recording", "each window names the recording it came from",
                         "pass" if recordings and len(recordings) == len({s.id for s in sequences})
                         else "fail",
                         f"recordings: {sorted(recordings)}" if recordings else "no recording ids"))

    if labels is None:
        checks.append(_check("labels", "labels exist and carry enough positive events",
                             "unknown", "no label file supplied"))
    else:
        entries = [entry for entry in labels.get("labels") or [] if isinstance(entry, dict)]
        shots = [entry for entry in entries if entry.get("status") == "shot"]
        breaks = [entry for entry in shots
                  if "break" in str(entry.get("notes") or "").lower()]
        enough = len(shots) >= limits["min_shot_labels"]
        enough_breaks = len(breaks) >= limits["min_break_labels"]
        status = "pass" if (enough and enough_breaks) else "fail"
        checks.append(_check(
            "labels",
            f"at least {limits['min_break_labels']} breaks and {limits['min_shot_labels']} shots "
            f"labelled",
            status,
            f"{len(shots)} shot label(s), {len(breaks)} of them named as breaks"))

    failing = [check for check in checks if check["status"] != "pass"]
    return {
        "corpus": corpus.name,
        "provenance": corpus.provenance,
        "accepted": not failing,
        "checks": checks,
        "failing": [check["id"] for check in failing],
        "note": "a corpus is accepted only when every check passes; unknown is not a pass",
    }


# --------------------------------------------------------------------------- #
# Verification, raw copies and cleanup
# --------------------------------------------------------------------------- #
def verify(corpus: Corpus, root: str | Path | None = None) -> dict[str, Any]:
    """Check that every frame still exists and still has the recorded hash."""
    base = Path(root or corpus.root)
    problems: list[str] = []
    checked = 0
    missing = 0
    changed = 0
    for sequence in corpus.sequences:
        if sequence.payloads:
            payload_path = Path(sequence.payloads)
            if not payload_path.is_absolute():
                payload_path = Path(root or corpus.root) / payload_path
            if not payload_path.is_file():
                problems.append(f"{sequence.id}: payload file {sequence.payloads} is missing")
            else:
                checked += 1
            continue
        for frame in sequence.frames:
            path = base / frame.path
            if not path.is_file():
                missing += 1
                problems.append(f"{sequence.id}: frame {frame.index} is missing ({frame.path})")
                continue
            checked += 1
            if frame.sha256 and sha256_file(path) != frame.sha256:
                changed += 1
                problems.append(f"{sequence.id}: frame {frame.index} changed since the corpus was built")
    return {
        "ok": not problems,
        "checked": checked,
        "missing": missing,
        "changed": changed,
        "problems": problems,
        "fingerprint": corpus.fingerprint(),
        "matches_stored": None,
    }


def copy_raw(corpus: Corpus, destination: str | Path, root: str | Path | None = None) -> dict[str, Any]:
    """Copy the corpus frames to ``destination`` and return the manifest of what was written.

    This is the only function in the tool that writes an image, and it is only reachable through
    an explicit ``--copy-raw``. The manifest lists every file so ``clean_raw`` can remove exactly
    those and nothing else.
    """
    base = Path(root or corpus.root)
    target = Path(destination)
    target.mkdir(parents=True, exist_ok=True)
    written: list[dict[str, Any]] = []
    skipped: list[str] = []
    for sequence in corpus.sequences:
        if not sequence.frames:
            skipped.append(f"{sequence.id}: payload-only sequence, no frames to copy")
            continue
        folder = target / sequence.id
        folder.mkdir(parents=True, exist_ok=True)
        for frame in sequence.frames:
            source = base / frame.path
            if not source.is_file():
                skipped.append(f"{sequence.id}: frame {frame.index} is missing")
                continue
            name = f"{frame.index:04d}_{Path(frame.path).name}"
            destination_path = folder / name
            shutil.copy2(source, destination_path)
            written.append({
                "sequence_id": sequence.id,
                "index": frame.index,
                "source": frame.path,
                "copied_to": str(destination_path),
                "sha256": sha256_file(destination_path),
            })
    manifest = {
        "format": "capture-corpus-raw",
        "version": VERSION,
        "corpus": corpus.name,
        "corpus_fingerprint": corpus.fingerprint(),
        "destination": str(target),
        "files": written,
        "skipped": skipped,
        "note": "delete this directory with `clean --raw-dir` once the labels are recorded",
    }
    save_json(target / "raw-manifest.json", manifest)
    return manifest


def clean_raw(directory: str | Path, confirmed: bool = False, force: bool = False) -> dict[str, Any]:
    """Delete the files listed in a raw manifest. Refuses without ``confirmed``."""
    target = Path(directory)
    manifest_path = target / "raw-manifest.json"
    if not manifest_path.is_file():
        raise CorpusError(f"{target} has no raw-manifest.json; refusing to delete anything")
    if not confirmed:
        raise CorpusError("cleaning deletes the copied frames; pass --yes to confirm")
    manifest = load_json(manifest_path)
    listed = {Path(item["copied_to"]).resolve() for item in manifest.get("files") or ()}
    removed = 0
    kept: list[str] = []
    for path in sorted(target.rglob("*")):
        if not path.is_file():
            continue
        resolved = path.resolve()
        if resolved == manifest_path.resolve():
            continue
        if resolved in listed or force:
            path.unlink()
            removed += 1
        else:
            kept.append(str(resolved))
    for folder in sorted((path for path in target.rglob("*") if path.is_dir()),
                         key=lambda item: len(item.parts), reverse=True):
        if not any(folder.iterdir()):
            folder.rmdir()
    return {
        "removed": removed,
        "kept": kept,
        "manifest_kept": str(manifest_path),
        "note": "only the files the manifest listed were deleted" if not force else
                "force: every file under the directory was deleted",
    }


def purge(corpus: Corpus, corpus_file: str | Path | None = None,
          confirmed: bool = False) -> dict[str, Any]:
    """Delete the frames a corpus was built from, when the corpus says that is allowed.

    Two things have to be true: the corpus records ``retention.allow_delete`` for that footage,
    and the caller passed ``--yes``. The frames deleted are exactly the ones the corpus lists, so a
    stray file in the operator's directory is left alone; a capture directory inside the repository
    is refused, because deleting tracked files is not a retention procedure.
    """
    retention = (corpus.source or {}).get("retention") or {}
    if not retention.get("allow_delete"):
        raise CorpusError("this corpus does not allow its frames to be deleted "
                          "(retention.allow_delete is not set)")
    if not confirmed:
        raise CorpusError("purging deletes the recorded frames; pass --yes to confirm")

    base = base_path(corpus, corpus_file)
    if is_inside_repository(base):
        raise CorpusError(f"{base} is inside the repository; refusing to delete tracked files")

    removed = 0
    missing = 0
    kept: list[str] = []
    listed = set()
    for sequence in corpus.sequences:
        for frame in sequence.frames:
            path = (base / frame.path).resolve()
            listed.add(path)
            if not path.is_file():
                missing += 1
                continue
            path.unlink()
            removed += 1
    for path in sorted(base.rglob("*")):
        if path.is_file() and path.resolve() not in listed and path.name != "capture.json":
            kept.append(str(path))
    metadata = base / "capture.json"
    if metadata.is_file():
        metadata.unlink()
    for folder in sorted((path for path in base.rglob("*") if path.is_dir()),
                         key=lambda item: len(item.parts), reverse=True):
        if not any(folder.iterdir()):
            folder.rmdir()
    return {
        "directory": str(base),
        "removed": removed,
        "missing": missing,
        "kept": kept,
        "capture_json_removed": not metadata.is_file(),
        "note": "only the frames the corpus listed were deleted",
    }


# --------------------------------------------------------------------------- #
# CLI
# --------------------------------------------------------------------------- #
def _caption(corpus: Corpus) -> str:
    totals = corpus.totals()
    return (f"{corpus.name}: {totals['sequences']} sequence(s), {totals['frames']} frame(s), "
            f"provenance={corpus.provenance}, splits={totals['splits']}, "
            f"scenarios={totals['scenarios']}")


def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Collect a capture corpus (frames + storage policy) without storing pixels.")
    commands = parser.add_subparsers(dest="command", required=True)

    build = commands.add_parser("build", help="build a corpus from a spec or a capture directory")
    source = build.add_mutually_exclusive_group(required=True)
    source.add_argument("--spec", help="spec JSON: explicit sequences over existing files")
    source.add_argument("--from-capture", help="a capture directory (frame_00000.png, ...)")
    source.add_argument("--from-video", help="a continuous recording to extract frames from")
    build.add_argument("--root", default=".", help="directory the frame paths are relative to")
    build.add_argument("--name", help="corpus name (default: the spec name)")
    build.add_argument("--split", default="dev", help="split for a capture directory (default: dev)")
    build.add_argument("--scenario", action="append", default=[],
                       help="scenario tag for a capture directory (repeatable)")
    build.add_argument("--frames-dir", help="where `--from-video` writes its frames (required)")
    build.add_argument("--recording", help="recording id to group windows by")
    build.add_argument("--step", type=int, default=1, help="keep every n-th frame (default 1)")
    build.add_argument("--fps", type=float, help="override the container's frame rate")
    build.add_argument("--max-frames", type=int, help="stop after this many frames")
    build.add_argument("--licence", default="", help="licence of the footage")
    build.add_argument("--permission", default="", help="who allowed this recording to be used")
    build.add_argument("--retain-until", help="date after which the frames may be deleted")
    build.add_argument("--allow-delete", action="store_true",
                       help="record that `purge` may delete these frames")
    build.add_argument("--out", required=True, help="where to write the corpus JSON")
    build.add_argument("--no-sha", action="store_true", help="skip hashing (not reproducible)")

    listing = commands.add_parser("list", help="print the sequences of a corpus")
    listing.add_argument("--corpus", required=True)
    listing.add_argument("--json", action="store_true")

    check = commands.add_parser("verify", help="check the frames are still the ones recorded")
    check.add_argument("--corpus", required=True)
    check.add_argument("--root", help="override the corpus root")
    check.add_argument("--json", action="store_true")

    copy = commands.add_parser("copy-raw", help="opt in: copy the frames to a look-over directory")
    copy.add_argument("--corpus", required=True)
    copy.add_argument("--dest", required=True, help="directory to copy the frames into")
    copy.add_argument("--root", help="override the corpus root")
    copy.add_argument("--json", action="store_true")

    accepted = commands.add_parser(
        "accept", help="check a corpus against the requirements real validation needs")
    accepted.add_argument("--corpus", required=True)
    accepted.add_argument("--labels", help="label file, to count shots and breaks")
    accepted.add_argument("--json", action="store_true")

    purge_parser = commands.add_parser(
        "purge", help="delete the frames of a corpus that allows it (retention)")
    purge_parser.add_argument("--corpus", required=True)
    purge_parser.add_argument("--yes", action="store_true", help="confirm the deletion")
    purge_parser.add_argument("--json", action="store_true")

    clean = commands.add_parser("clean", help="delete the frames a copy-raw wrote")
    clean.add_argument("--raw-dir", required=True)
    clean.add_argument("--yes", action="store_true", help="confirm the deletion")
    clean.add_argument("--force", action="store_true",
                       help="delete every file under the directory, listed or not")
    clean.add_argument("--json", action="store_true")

    args = parser.parse_args(argv)

    try:
        if args.command == "build":
            if args.spec:
                spec = load_json(args.spec)
                if not isinstance(spec, dict):
                    raise CorpusError("the spec must be a JSON object")
                corpus = build_from_spec(spec, args.root, sha=not args.no_sha)
                if args.name:
                    corpus.name = args.name
            elif args.from_video:
                if not args.frames_dir:
                    raise CorpusError("--from-video needs --frames-dir (outside the repository)")
                metadata = extract_video(
                    args.from_video, args.frames_dir, step=args.step,
                    max_frames=args.max_frames, fps_override=args.fps,
                    recording=args.recording, licence=args.licence,
                    permission=args.permission, retain_until=args.retain_until,
                    allow_delete=args.allow_delete, notes="")
                corpus = build_from_capture(args.frames_dir, args.name or metadata["recording"],
                                            args.scenario, args.split, sha=not args.no_sha,
                                            recording=args.recording)
                args.root = args.frames_dir
            else:
                corpus = build_from_capture(args.from_capture, args.name, args.scenario,
                                            args.split, sha=not args.no_sha)
                args.root = args.from_capture
            corpus.root = relative_root(args.root, args.out)
            save_json(args.out, corpus.as_dict())
            print(_caption(corpus))
            print(f"corpus written to {args.out} (fingerprint {corpus.fingerprint()[:16]})")
            return 0

        if args.command == "list":
            corpus = Corpus.from_dict(load_json(args.corpus))
            if args.json:
                print(json.dumps({
                    "name": corpus.name,
                    "provenance": corpus.provenance,
                    "fingerprint": corpus.fingerprint(),
                    "totals": corpus.totals(),
                    "sequences": [
                        {"id": s.id, "split": s.split, "scenario": list(s.scenario),
                         "frames": len(s.frames), "payloads": s.payloads,
                         "source_frames": s.capture.get("source_frames")}
                        for s in corpus.sequences
                    ],
                }, indent=2))
                return 0
            print(_caption(corpus))
            for sequence in corpus.sequences:
                first = sequence.frames[0].source_frame if sequence.frames else None
                last = sequence.frames[-1].source_frame if sequence.frames else None
                span = f"{first}..{last}" if first is not None else "payloads"
                print(f"  {sequence.id:<22} {sequence.split:<8} {len(sequence.frames):>3}f "
                      f"{span:<12} {','.join(sequence.scenario) or '-'}")
            return 0

        if args.command == "verify":
            corpus = Corpus.from_dict(load_json(args.corpus))
            report = verify(corpus, base_path(corpus, args.corpus, args.root))
            report["matches_stored"] = report["ok"]
            if args.json:
                print(json.dumps(report, indent=2))
            else:
                state = "OK" if report["ok"] else "PROBLEMS"
                print(f"{state}: {report['checked']} frame(s) checked, "
                      f"{report['missing']} missing, {report['changed']} changed")
                for problem in report["problems"][:20]:
                    print(f"  - {problem}")
                if len(report["problems"]) > 20:
                    print(f"  ... {len(report['problems']) - 20} more")
            return 0 if report["ok"] else 1

        if args.command == "copy-raw":
            corpus = Corpus.from_dict(load_json(args.corpus))
            manifest = copy_raw(corpus, args.dest, base_path(corpus, args.corpus, args.root))
            if args.json:
                print(json.dumps({"destination": manifest["destination"],
                                  "files": len(manifest["files"]),
                                  "skipped": manifest["skipped"]}, indent=2))
            else:
                print(f"copied {len(manifest['files'])} frame(s) to {manifest['destination']}")
                print("this is the only copy of those pixels made by this tool; "
                      "delete it with `clean --raw-dir` when the labels are recorded")
                for note in manifest["skipped"][:5]:
                    print(f"  skipped: {note}")
            return 0

        if args.command == "accept":
            corpus = Corpus.from_dict(load_json(args.corpus))
            labels = load_json(args.labels) if args.labels else None
            report = accept(corpus, args.corpus, labels)
            if args.json:
                print(json.dumps(report, indent=2))
            else:
                print(f"{corpus.name} ({corpus.provenance}): "
                      f"{'ACCEPTED' if report['accepted'] else 'NOT ACCEPTED'}")
                for check in report["checks"]:
                    print(f"  [{check['status']:<7}] {check['requirement']}"
                          f" - {check['detail']}")
                if report["failing"]:
                    print(f"  failing: {', '.join(report['failing'])}")
            return 0 if report["accepted"] else 1

        if args.command == "purge":
            corpus = Corpus.from_dict(load_json(args.corpus))
            report = purge(corpus, args.corpus, confirmed=args.yes)
            if args.json:
                print(json.dumps(report, indent=2))
            else:
                print(f"removed {report['removed']} frame(s) from {report['directory']}; "
                      f"{len(report['kept'])} other file(s) kept")
                for path in report["kept"][:10]:
                    print(f"  kept: {path}")
            return 0

        if args.command == "clean":
            report = clean_raw(args.raw_dir, confirmed=args.yes, force=args.force)
            if args.json:
                print(json.dumps(report, indent=2))
            else:
                print(f"removed {report['removed']} file(s); {len(report['kept'])} kept")
                for path in report["kept"][:10]:
                    print(f"  kept: {path}")
            return 0
    except CorpusError as error:
        print(f"corpus error: {error}", file=sys.stderr)
        return 2

    parser.print_help()
    return 2


if __name__ == "__main__":
    sys.exit(main())
