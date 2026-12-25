"""Bounded, non-blocking session history for shot events.

This is the *logging* half of Phase 9; :mod:`shot_events` is the *detection* half. The two are
independent on purpose: the detector can be used without a log, and the log does not care where
its entries came from (any dict with a status, a confidence and a timestamp works).

What is stored
--------------

One JSON object per entry: a sequence number, the timestamp the entry was recorded, the timestamp
the event started and ended, the status, the confidence, the evidence numbers and the ball track
ids with their positions. **No image is ever stored.** No frame path, no screenshot, no video and
no pixels: the log is deliberately useless for reconstructing the screen and useful for
reconstructing the reasoning. Positions can be dropped entirely with
``include_positions=False``, which leaves ids and displacement numbers only.

Bounded retention
-----------------

Two independent bounds, both configurable:

* **in memory** - ``max_entries`` (default 200). The oldest entry is evicted when the next one
  arrives, and ``dropped_entries`` counts every eviction, so a truncated history is never mistaken
  for a complete one;
* **on disk** - ``max_file_bytes`` (default 1 MB). When the file grows past the cap the writer
  rewrites it with the newest lines that still fit in ``max_file_bytes`` (never more than
  ``max_entries``), so the file cannot grow without bound. A single line larger than the cap is
  kept on its own rather than dropped: losing the newest event would be worse than a big file.

Non-blocking
------------

``append()`` never touches the disk. It appends to the in-memory deque under a short lock and hands
the serialised line to a bounded queue that a background thread drains. When the queue is full the
line is dropped — and *counted* in ``dropped_file_entries`` — instead of waiting, so a slow disk can
never stall capture or rendering. ``flush()`` and ``close()`` are the only calls that wait, and no
capture path calls them.

Thread safety
-------------

Every public method is safe to call from any thread: the deque, the counters and the queue are
guarded by a lock and the queue itself.
"""

from __future__ import annotations

import argparse
import datetime as _dt
import json
import sys
import threading
import time
from collections import deque
from dataclasses import dataclass, field, replace
from pathlib import Path
from typing import Any, Iterable, Sequence

#: Entry kinds. A ``session`` entry records the run itself, an ``event`` entry one detection.
KIND_EVENT = "event"
KIND_SESSION = "session"


def _now_iso() -> str:
    return _dt.datetime.now(_dt.timezone.utc).isoformat(timespec="milliseconds")


# --------------------------------------------------------------------------- #
# Configuration
# --------------------------------------------------------------------------- #
@dataclass(frozen=True)
class LogConfig:
    """Retention, storage and privacy settings for the session log."""

    #: Entries kept in memory; the oldest is evicted (and counted) beyond this.
    max_entries: int = 200

    #: Approximate size cap of the JSONL file, in bytes.
    max_file_bytes: int = 1_000_000

    #: Bounded hand-off queue between the caller and the writer thread.
    queue_size: int = 64

    #: Records the ball positions (``from``/``to``) or only the ids and distances.
    include_positions: bool = True

    #: Records the raw evidence dictionary of each event.
    include_evidence: bool = True

    #: How many entries the summary repeats back.
    summary_limit: int = 20

    #: Longest text kept in a per-entry ``summary`` line.
    summary_chars: int = 160

    def to_dict(self) -> dict[str, Any]:
        return {name: getattr(self, name) for name in self.__dataclass_fields__}

    @classmethod
    def from_dict(cls, data: dict[str, Any] | None) -> "LogConfig":
        if not data:
            return cls()
        data = dict(data)
        unknown = set(data) - set(cls.__dataclass_fields__)
        if unknown:
            raise ValueError(f"unknown session-log config keys: {sorted(unknown)}")
        return replace(cls(), **data)

    def __post_init__(self) -> None:
        if self.max_entries < 1:
            raise ValueError("max_entries must be at least 1")
        if self.max_file_bytes < 1024:
            raise ValueError("max_file_bytes must be at least 1024")
        if self.queue_size < 1:
            raise ValueError("queue_size must be at least 1")
        if self.summary_limit < 0:
            raise ValueError("summary_limit must not be negative")
        if self.summary_chars < 8:
            raise ValueError("summary_chars must be at least 8")


# --------------------------------------------------------------------------- #
# Entries
# --------------------------------------------------------------------------- #
@dataclass(frozen=True)
class SessionEntry:
    """One recorded entry (an event, or the session notes around it)."""

    sequence: int
    recorded_at: str
    kind: str
    status: str
    confidence: float = 0.0
    event_id: int | None = None
    started_at: str = ""
    ended_at: str = ""
    start_frame: int | None = None
    end_frame: int | None = None
    summary: str = ""
    tracks: tuple[dict[str, Any], ...] = ()
    cue: dict[str, Any] | None = None
    evidence: dict[str, Any] = field(default_factory=dict)

    def as_dict(self) -> dict[str, Any]:
        return {
            "sequence": self.sequence,
            "recorded_at": self.recorded_at,
            "kind": self.kind,
            "status": self.status,
            "confidence": round(float(self.confidence), 4),
            "event_id": self.event_id,
            "started_at": self.started_at,
            "ended_at": self.ended_at,
            "start_frame": self.start_frame,
            "end_frame": self.end_frame,
            "summary": self.summary,
            "tracks": [dict(track) for track in self.tracks],
            "cue": self.cue,
            "evidence": dict(self.evidence),
        }

    def as_line(self) -> str:
        """The JSONL line written to disk."""
        return json.dumps(self.as_dict(), separators=(",", ":"), ensure_ascii=False)


def _clip(text: str, limit: int) -> str:
    text = " ".join(str(text).split())
    return text if len(text) <= limit else text[: limit - 1].rstrip() + "\u2026"


def _strip_positions(track: dict[str, Any]) -> dict[str, Any]:
    stripped = {key: value for key, value in track.items() if key not in ("from", "to")}
    return stripped


def describe_event(event: dict[str, Any]) -> str:
    """A short, human-readable line for one event."""
    status = str(event.get("status", "unknown"))
    kind = str(event.get("kind", "unknown"))
    confidence = float(event.get("confidence", 0.0) or 0.0)
    tracks = event.get("tracks") or []
    parts = [f"{status} ({kind})", f"{len(tracks)} ball(s)", f"confidence {confidence:.2f}"]
    if event.get("ended_by_failure"):
        parts.append("ended by a tracking failure")
    if not event.get("complete", True):
        parts.append("incomplete")
    return " - ".join(parts)


def entry_from_event(
    event: dict[str, Any],
    *,
    sequence: int = 0,
    recorded_at: str | None = None,
    config: LogConfig | None = None,
) -> SessionEntry:
    """Build a log entry from one event of a :class:`shot_events.ShotEventResult` payload."""
    cfg = config or LogConfig()
    tracks = event.get("tracks") or []
    if not isinstance(tracks, (list, tuple)):
        tracks = []
    trimmed: list[dict[str, Any]] = []
    for track in tracks[: cfg.max_entries]:
        if not isinstance(track, dict):
            continue
        trimmed.append(_strip_positions(dict(track)) if not cfg.include_positions else dict(track))

    cue = event.get("cue")
    if not isinstance(cue, dict):
        cue = None
    elif not cfg.include_positions:
        cue = {key: value for key, value in cue.items() if key != "cue_ball"}

    evidence = event.get("evidence")
    if not cfg.include_evidence or not isinstance(evidence, dict):
        evidence = {}

    return SessionEntry(
        sequence=sequence,
        recorded_at=recorded_at or _now_iso(),
        kind=KIND_EVENT,
        status=str(event.get("status", "unknown")),
        confidence=float(event.get("confidence", 0.0) or 0.0),
        event_id=event.get("event_id") if isinstance(event.get("event_id"), int) else None,
        started_at=str(event.get("started_at", "") or ""),
        ended_at=str(event.get("ended_at", "") or ""),
        start_frame=event.get("start_frame") if isinstance(event.get("start_frame"), int) else None,
        end_frame=event.get("end_frame") if isinstance(event.get("end_frame"), int) else None,
        summary=_clip(describe_event(event), cfg.summary_chars),
        tracks=tuple(trimmed),
        cue=cue,
        evidence=evidence,
    )


def session_entry(
    result: dict[str, Any],
    *,
    sequence: int = 0,
    recorded_at: str | None = None,
    config: LogConfig | None = None,
) -> SessionEntry:
    """A one-line entry describing the whole analysed session."""
    cfg = config or LogConfig()
    counts = result.get("counts") or {}
    summary = (
        f"session {result.get('status', 'unknown')}: "
        f"{counts.get('shots', 0)} shot(s), {counts.get('events', 0)} event(s), "
        f"{counts.get('frames_used', 0)} frame(s) used, {counts.get('frames_failed', 0)} failed"
    )
    return SessionEntry(
        sequence=sequence,
        recorded_at=recorded_at or _now_iso(),
        kind=KIND_SESSION,
        status=str(result.get("status", "unknown")),
        confidence=0.0,
        started_at=str(result.get("started_at", "") or ""),
        ended_at=str(result.get("processed_at", "") or ""),
        summary=_clip(summary, cfg.summary_chars),
        evidence={"counts": dict(counts)} if cfg.include_evidence else {},
    )


def entries_from_result(
    result: dict[str, Any],
    *,
    config: LogConfig | None = None,
    recorded_at: str | None = None,
    first_sequence: int = 1,
    include_session_entry: bool = True,
) -> list[SessionEntry]:
    """Every event of a result as an entry, plus (by default) the session line."""
    cfg = config or LogConfig()
    moment = recorded_at or _now_iso()
    entries: list[SessionEntry] = []
    sequence = first_sequence
    for event in result.get("events") or []:
        if not isinstance(event, dict):
            continue
        entries.append(entry_from_event(
            event, sequence=sequence, recorded_at=moment, config=cfg))
        sequence += 1
    if include_session_entry:
        entries.append(session_entry(
            result, sequence=sequence, recorded_at=moment, config=cfg))
    return entries


# --------------------------------------------------------------------------- #
# The log
# --------------------------------------------------------------------------- #
class SessionLog:
    """A bounded in-memory event history with an optional JSONL file behind it.

    ``path=None`` keeps everything in memory, which is what the tests use and what the shell
    uses when file logging is switched off.
    """

    def __init__(self, config: LogConfig | None = None, path: str | Path | None = None):
        self._config = config or LogConfig()
        self._entries: deque[SessionEntry] = deque(maxlen=self._config.max_entries)
        self._lock = threading.Lock()
        self._next_sequence = 1
        self._dropped_entries = 0
        self._dropped_file_entries = 0
        self._written = 0
        self._bytes_written = 0
        self._closed = False
        self._path = Path(path) if path else None
        self._queue: Any = None
        self._worker: threading.Thread | None = None
        self._stop = threading.Event()
        self._handle: Any = None

        if self._path is not None:
            import queue  # local import: an in-memory log must not need the queue machinery

            self._queue = queue.Queue(maxsize=self._config.queue_size)
            self._path.parent.mkdir(parents=True, exist_ok=True)
            self._handle = self._path.open("a", encoding="utf-8")
            self._worker = threading.Thread(
                target=self._write_loop, name="session-log-writer", daemon=True)
            self._worker.start()

    # -- properties ------------------------------------------------------- #
    @property
    def config(self) -> LogConfig:
        return self._config

    @property
    def path(self) -> Path | None:
        return self._path

    @property
    def dropped_entries(self) -> int:
        with self._lock:
            return self._dropped_entries

    @property
    def dropped_file_entries(self) -> int:
        with self._lock:
            return self._dropped_file_entries

    @property
    def sequences(self) -> list[int]:
        with self._lock:
            return [entry.sequence for entry in self._entries]

    def __len__(self) -> int:
        with self._lock:
            return len(self._entries)

    # -- writing ---------------------------------------------------------- #
    def append(self, entry: SessionEntry) -> bool:
        """Record one entry. Never blocks on I/O; returns False when it was not stored."""
        if not isinstance(entry, SessionEntry):
            raise TypeError("append() expects a SessionEntry; use entry_from_event()")

        with self._lock:
            if self._closed:
                return False
            if len(self._entries) == self._config.max_entries:
                self._dropped_entries += 1
            self._entries.append(entry)

        if self._queue is not None:
            try:
                self._queue.put_nowait(entry.as_line())
            except Exception:  # queue.Full, without importing queue on the memory-only path
                with self._lock:
                    self._dropped_file_entries += 1
        return True

    def append_event(self, event: dict[str, Any]) -> bool:
        """Build an entry from one event payload and record it."""
        with self._lock:
            sequence = self._next_sequence
        entry = entry_from_event(event, sequence=sequence, config=self._config)
        if not self.append(entry):
            return False
        with self._lock:
            self._next_sequence += 1
        return True

    def record_result(self, result: dict[str, Any]) -> int:
        """Record every event of a result plus its session line; returns how many were stored."""
        entries = entries_from_result(result, config=self._config)
        stored = 0
        for entry in entries:
            with self._lock:
                sequence = self._next_sequence
                self._next_sequence += 1
            if self.append(replace(entry, sequence=sequence)):
                stored += 1
        return stored

    def note(self, status: str, summary: str, *, evidence: dict[str, Any] | None = None) -> bool:
        """Record a plain note (a configuration change, a failure) under a status."""
        with self._lock:
            sequence = self._next_sequence
            self._next_sequence += 1
        entry = SessionEntry(
            sequence=sequence,
            recorded_at=_now_iso(),
            kind=KIND_SESSION,
            status=status,
            summary=_clip(summary, self._config.summary_chars),
            evidence=dict(evidence or {}) if self._config.include_evidence else {},
        )
        return self.append(entry)

    # -- reading ---------------------------------------------------------- #
    def recent(self, limit: int | None = None) -> list[dict[str, Any]]:
        """The newest entries, oldest first (the order they are displayed in)."""
        with self._lock:
            entries = list(self._entries)
        if limit is not None:
            if limit <= 0:
                return []
            entries = entries[-limit:]
        return [entry.as_dict() for entry in entries]

    def summary(self) -> dict[str, Any]:
        """Counts, retention state and a bounded list of recent entries."""
        with self._lock:
            entries = list(self._entries)
            dropped_entries = self._dropped_entries
            dropped_file_entries = self._dropped_file_entries
            bytes_written = self._bytes_written
            written = self._written
            closed = self._closed

        counts: dict[str, dict[str, int]] = {"status": {}, "kind": {}}
        for entry in entries:
            counts["status"][entry.status] = counts["status"].get(entry.status, 0) + 1
            counts["kind"][entry.kind] = counts["kind"].get(entry.kind, 0) + 1

        recent = [entry.as_dict() for entry in entries[-self._config.summary_limit:]] \
            if self._config.summary_limit else []

        return {
            "total": len(entries),
            "counts": counts,
            "first_at": entries[0].started_at or entries[0].recorded_at if entries else "",
            "last_at": entries[-1].ended_at or entries[-1].recorded_at if entries else "",
            "recent": recent,
            "dropped_entries": dropped_entries,
            "dropped_file_entries": dropped_file_entries,
            "retention": {
                "max_entries": self._config.max_entries,
                "max_file_bytes": self._config.max_file_bytes,
                "full": len(entries) >= self._config.max_entries,
                "written_lines": written,
                "bytes_written": bytes_written,
                "closed": closed,
            },
            "path": str(self._path) if self._path else None,
            "privacy": {
                "include_positions": self._config.include_positions,
                "include_evidence": self._config.include_evidence,
                "stores_images": False,
                "stores_screenshots": False,
                "stores_video": False,
                "note": "numeric observations and track ids only; no pixels and no frame paths",
            },
        }

    def as_dict(self) -> dict[str, Any]:
        return self.summary()

    # -- lifecycle -------------------------------------------------------- #
    def flush(self, timeout: float = 2.0) -> bool:
        """Wait until the writer queue is empty. Returns False on timeout or a closed log."""
        if self._queue is None:
            return True
        if self._worker is None or not self._worker.is_alive():
            return self._queue.unfinished_tasks == 0
        deadline = time.monotonic() + max(0.0, timeout)
        while time.monotonic() < deadline:
            if self._queue.unfinished_tasks == 0:
                return True
            time.sleep(0.005)
        return self._queue.unfinished_tasks == 0

    def close(self, timeout: float = 2.0) -> None:
        """Flush, stop the writer and close the file. Safe to call more than once."""
        with self._lock:
            if self._closed:
                return
            self._closed = True

        if self._queue is not None:
            self.flush(timeout)
            self._stop.set()
            if self._worker is not None:
                self._worker.join(timeout=timeout)
            if self._handle is not None:
                self._handle.close()
                self._handle = None

    def __enter__(self) -> "SessionLog":
        return self

    def __exit__(self, *_exc: object) -> None:
        self.close()

    # -- writer thread ---------------------------------------------------- #
    def _write_loop(self) -> None:
        import queue

        assert self._queue is not None
        while True:
            try:
                line = self._queue.get(timeout=0.05)
            except queue.Empty:
                if self._stop.is_set():
                    return
                continue

            try:
                if self._handle is not None:
                    self._handle.write(line + "\n")
                    self._handle.flush()
                    with self._lock:
                        self._written += 1
                        self._bytes_written += len(line) + 1
                    self._trim_if_needed()
            except (OSError, ValueError):
                # A failing disk must not take the capture path down with it; the entry stays in
                # memory and the loss is counted by the caller-visible summary.
                with self._lock:
                    self._dropped_file_entries += 1
            finally:
                self._queue.task_done()

            if self._stop.is_set() and self._queue.empty():
                return

    def _trim_if_needed(self) -> None:
        """Keep the file bounded by rewriting it with the newest lines that fit the byte cap."""
        if self._path is None:
            return
        with self._lock:
            over = self._bytes_written > self._config.max_file_bytes
        if not over:
            return

        try:
            lines = self._path.read_text(encoding="utf-8").splitlines()
        except OSError:
            return

        keep: list[str] = []
        total = 0
        for line in reversed(lines):
            size = len(line.encode("utf-8")) + 1
            if keep and total + size > self._config.max_file_bytes:
                break
            keep.append(line)
            total += size
            if len(keep) >= self._config.max_entries:
                break
        keep.reverse()

        try:
            self._path.write_text(
                "\n".join(keep) + ("\n" if keep else ""), encoding="utf-8")
        except OSError:
            return

        with self._lock:
            self._bytes_written = sum(len(line.encode("utf-8")) + 1 for line in keep)
            self._written = len(keep)


# --------------------------------------------------------------------------- #
# CLI
# --------------------------------------------------------------------------- #
def _load_json(path: str) -> Any:
    return json.loads(Path(path).read_text(encoding="utf-8"))


def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Summarise shot events into a bounded session log.")
    parser.add_argument("--input", required=True,
                        help="a shot-events result payload ({\"events\": [...]})")
    parser.add_argument("--json", help="write the summary here (default: stdout)")
    parser.add_argument("--append-to", help="append the entries to this JSONL file")
    parser.add_argument("--keep", type=int, help="override max_entries (memory and file)")
    parser.add_argument("--no-positions", action="store_true",
                        help="drop ball positions from the entries")
    parser.add_argument("--no-evidence", action="store_true",
                        help="drop the evidence dictionaries")
    parser.add_argument("--quiet", action="store_true", help="do not print a summary line")
    args = parser.parse_args(argv)

    try:
        config = LogConfig()
        if args.keep is not None:
            config = replace(config, max_entries=args.keep)
        if args.no_positions:
            config = replace(config, include_positions=False)
        if args.no_evidence:
            config = replace(config, include_evidence=False)
        LogConfig.from_dict(config.to_dict())  # re-validate
    except (ValueError, TypeError) as exc:
        print(f"config error: {exc}", file=sys.stderr)
        return 3

    try:
        payload = _load_json(args.input)
    except (OSError, ValueError) as exc:
        print(f"could not read the event payload: {exc}", file=sys.stderr)
        return 3

    if not isinstance(payload, dict):
        print("the event payload must be a JSON object", file=sys.stderr)
        return 3

    log = SessionLog(config, path=args.append_to)
    try:
        stored = log.record_result(payload)
        log.flush()
        summary = log.summary()
    finally:
        log.close()

    text = json.dumps(summary, indent=2)
    if args.json:
        Path(args.json).write_text(text, encoding="utf-8")
    elif not args.quiet:
        print(text)

    if not args.quiet:
        print(f"logged {stored} entr(y/ies) for status {payload.get('status', 'unknown')}; "
              f"{len(log)} kept, {summary['dropped_entries']} evicted")

    return 0


if __name__ == "__main__":  # pragma: no cover - exercised through main() in tests
    raise SystemExit(main())
