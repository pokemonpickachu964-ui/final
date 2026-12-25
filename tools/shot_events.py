"""Shot-event detection from tracked ball motion and cue-stick evidence.

This module turns a *sequence of observations* into probable shot events. It never looks at a
frame, never predicts where a ball will go, never models physics, never reads game memory and
never sends input: it reads the tracked ball positions produced by :mod:`ball_tracking` (and,
when available, the cue-stick geometry from :mod:`cue_detection`) and reports what the motion is
consistent with.

Detection and logging are separate components. This module produces events; :mod:`session_log`
records them. Nothing here writes a file unless the CLI is asked to.

Why motion alone is not enough
------------------------------

A camera pan, a dropped-frame jump, a tracker id swap and a shaky capture all move "balls" on
screen. Three rules keep those out of the event list:

1. **Global motion is subtracted.** Each ball's displacement is measured against the median
   displacement of every commonly-tracked ball. A camera or capture-region shift moves all balls
   by the same vector, so the *relative* motion is about zero and the step is reported as
   ``global_motion`` - possible scene motion, never a shot.
2. **The onset must be sudden.** The smoothed relative speed is compared with the smoothed speed a
   few steps earlier. Motion that builds up over more than ``max_onset_steps`` steps is
   ``gradual`` (a rolling ball, a drifting camera, a scene already in play) and is never reported
   as a shot.
3. **A burst must last.** ``onset_steps`` consecutive steps above the motion threshold are
   required; a one-frame spike is ``short_burst`` uncertainty. A single moving ball is
   ``single_ball`` uncertainty, because one track jumping is far more often a tracking artefact
   than a shot.

Failures and uncertainty are explicit
-------------------------------------

A frame whose tracking failed is never turned into "nothing moved". It is counted in
``frames_failed``, it breaks the step chain (so no displacement is measured across it), it closes
any open event with ``ended_by_failure``, and if failures dominate the input
(``max_failure_fraction``) a ``shot_likely`` answer is downgraded to ``motion_possible`` with
``reason="unreliable_input"``. When there is nothing to decide on, the status says so:
``insufficient_data`` or ``processing_error``, never ``no_event``.

Statuses
--------

======================  ======  ==========================================================
status                  exit    meaning
======================  ======  ==========================================================
``shot_likely``         0       sudden, lasting relative motion of several balls
``motion_possible``     5       motion was seen, but it does not support "shot"
``no_event``            2       analysed, nothing moved (or everything moved together)
``insufficient_data``   4       too few usable frames to decide anything
``invalid_input``       3       the observations could not be read
``processing_error``    3       the tracking stage failed; nothing was decided
======================  ======  ==========================================================

Confidence is a weighted score in [0, 1] over four normalised pieces of evidence - smoothed
relative speed, suddenness ratio, number of moving balls and cue-stick evidence - and every
verdict carries the raw numbers it was computed from, so a caller can audit it instead of
trusting the label. When no cue payload is available the cue weight is removed and the remaining
weights are renormalised; that is recorded as ``cue_used: false``.

Configuration
-------------

Every threshold is a field of :class:`ShotEventConfig`, validated on construction, serialisable
to JSON and overridable from the CLI with ``--config``. An unknown key is an error, not a silent
default: a typo must not look like a tuned threshold.
"""

from __future__ import annotations

import argparse
import datetime as _dt
import json
import math
import statistics
import sys
from collections import deque
from dataclasses import dataclass, field, replace
from pathlib import Path
from typing import Any, Iterable, Sequence

STATUS_SHOT_LIKELY = "shot_likely"
STATUS_MOTION_POSSIBLE = "motion_possible"
STATUS_NO_EVENT = "no_event"
STATUS_INSUFFICIENT_DATA = "insufficient_data"
STATUS_INVALID_INPUT = "invalid_input"
STATUS_PROCESSING_ERROR = "processing_error"

EXIT_CODES = {
    STATUS_SHOT_LIKELY: 0,
    STATUS_MOTION_POSSIBLE: 5,
    STATUS_NO_EVENT: 2,
    STATUS_INSUFFICIENT_DATA: 4,
    STATUS_INVALID_INPUT: 3,
    STATUS_PROCESSING_ERROR: 3,
}

#: Tracking statuses that carry usable ball positions.
USABLE_TRACKING_STATUSES = ("tracked", "no_tracks")

#: Tracking statuses that mean "this frame was not measured", and the status they map to.
FAILED_TRACKING_STATUSES = {
    "detection_failed": STATUS_PROCESSING_ERROR,
    "processing_error": STATUS_PROCESSING_ERROR,
    "invalid_input": STATUS_INVALID_INPUT,
}

#: Reasons a motion episode can carry. ``shot`` reasons can never be produced by the others.
REASON_SHOT = "sudden_motion"
REASON_GLOBAL = "global_motion"
REASON_GRADUAL = "gradual"
REASON_SINGLE = "single_ball"
REASON_SHORT = "short_burst"
REASON_WEAK = "weak_onset"
REASON_LOW = "low_confidence"
REASON_ALREADY = "already_moving"
REASON_QUIET = "quiet"
REASON_GAP = "gap_too_large"
REASON_NO_COMMON = "too_few_common_tracks"
REASON_UNRELIABLE = "unreliable_input"

#: Reasons that describe an episode of motion rather than a quiet step.
MOTION_REASONS = (
    REASON_SHOT, REASON_GLOBAL, REASON_GRADUAL, REASON_SINGLE,
    REASON_SHORT, REASON_WEAK, REASON_LOW, REASON_ALREADY,
)

#: Which reason describes an episode best. An episode starts with the reason of its first moving
#: step; a later step with a more specific reason (a single ball jumping is more informative than
#: "something moved slowly") renames it, so the log says what was actually seen.
KIND_PRIORITY = {
    REASON_GLOBAL: 1,
    REASON_ALREADY: 2,
    REASON_WEAK: 3,
    REASON_SHORT: 4,
    REASON_LOW: 5,
    REASON_GRADUAL: 6,
    REASON_SINGLE: 7,
    REASON_SHOT: 8,
}


# --------------------------------------------------------------------------- #
# Helpers
# --------------------------------------------------------------------------- #
def _now_iso() -> str:
    return _dt.datetime.now(_dt.timezone.utc).isoformat(timespec="milliseconds")


def _median(values: Sequence[float]) -> float:
    return float(statistics.median(values)) if values else 0.0


def _normalise(value: float, low: float, high: float) -> float:
    """Clamp ``value`` to [0, 1] over the interval [low, high]."""
    if high <= low:
        return 1.0 if value >= high else 0.0
    return max(0.0, min(1.0, (value - low) / (high - low)))


def _as_float(value: Any, fallback: float = 0.0) -> float:
    try:
        number = float(value)
    except (TypeError, ValueError):
        return fallback
    return number if math.isfinite(number) else fallback


def _as_int(value: Any, fallback: int = 0) -> int:
    try:
        return int(value)
    except (TypeError, ValueError):
        return fallback


# --------------------------------------------------------------------------- #
# Configuration
# --------------------------------------------------------------------------- #
@dataclass(frozen=True)
class ShotEventConfig:
    """Thresholds, smoothing and weights for shot-event detection.

    Distances are in ball radii, not pixels, so the detector does not change behaviour when the
    captured table is a different size on screen. The radius comes from the median radius of the
    tracks common to both frames of a step.
    """

    # --- how much input is needed before any verdict is made ---
    min_frames: int = 4
    min_common_tracks: int = 2
    history_steps: int = 16

    # --- temporal smoothing and onset shape ---
    smoothing_alpha: float = 0.5      # EMA weight of the newest step
    baseline_frames: int = 3          # steps of history the onset is compared against
    onset_steps: int = 2              # steps above threshold needed for a shot
    max_onset_steps: int = 3          # steps allowed to climb from idle to moving
    hold_frames: int = 3              # quiet steps before an episode is closed

    # --- motion thresholds (ball radii per step) ---
    min_ball_motion_radii: float = 0.75
    min_moving_balls: int = 2
    idle_motion_radii: float = 0.35
    suddenness_ratio: float = 2.5

    # --- global (camera / capture-region) motion ---
    jitter_global_radii: float = 0.75
    jitter_relative_radii: float = 0.35

    # --- dropped frames and failures ---
    max_step: int = 3                 # a larger gap is not measured across
    max_consecutive_failures: int = 2
    max_failure_fraction: float = 0.5
    gap_confidence_penalty: float = 0.85  # per dropped frame inside a measured step

    # --- decision thresholds ---
    min_shot_confidence: float = 0.55
    ambiguous_confidence_floor: float = 0.30
    #: Confidence is a designed score, not a calibrated probability, so it saturates below 1.
    max_confidence: float = 0.95

    # --- evidence weights (normalised by their sum) ---
    weight_motion: float = 0.34
    weight_suddenness: float = 0.30
    weight_count: float = 0.20
    weight_cue: float = 0.16

    # --- payload bounds ---
    max_tracks_in_event: int = 16

    def to_dict(self) -> dict[str, Any]:
        return {name: getattr(self, name) for name in self.__dataclass_fields__}

    @classmethod
    def from_dict(cls, data: dict[str, Any] | None) -> "ShotEventConfig":
        if not data:
            return cls()
        data = dict(data)
        unknown = set(data) - set(cls.__dataclass_fields__)
        if unknown:
            raise ValueError(f"unknown shot-event config keys: {sorted(unknown)}")
        return replace(cls(), **data)

    def __post_init__(self) -> None:
        if self.min_frames < 2:
            raise ValueError("min_frames must be at least 2")
        if self.min_common_tracks < 2:
            raise ValueError("min_common_tracks must be at least 2")
        if self.history_steps < self.baseline_frames + 2:
            raise ValueError("history_steps must exceed baseline_frames by at least 2")
        if not (0.0 <= self.smoothing_alpha <= 1.0):
            raise ValueError("smoothing_alpha must be in [0, 1]")
        if self.baseline_frames < 1:
            raise ValueError("baseline_frames must be at least 1")
        if self.onset_steps < 1:
            raise ValueError("onset_steps must be at least 1")
        if self.max_onset_steps < self.onset_steps:
            raise ValueError("max_onset_steps must be at least onset_steps")
        if self.hold_frames < 0:
            raise ValueError("hold_frames must not be negative")
        for name in ("min_ball_motion_radii", "idle_motion_radii", "jitter_global_radii",
                     "jitter_relative_radii", "suddenness_ratio"):
            if getattr(self, name) <= 0.0:
                raise ValueError(f"{name} must be positive")
        if self.idle_motion_radii >= self.min_ball_motion_radii:
            raise ValueError("idle_motion_radii must be below min_ball_motion_radii")
        if self.min_moving_balls < 1:
            raise ValueError("min_moving_balls must be at least 1")
        if self.max_step < 1:
            raise ValueError("max_step must be at least 1")
        if not (0.0 <= self.max_failure_fraction <= 1.0):
            raise ValueError("max_failure_fraction must be in [0, 1]")
        if not (0.0 < self.gap_confidence_penalty <= 1.0):
            raise ValueError("gap_confidence_penalty must be in (0, 1]")
        if self.max_consecutive_failures < 1:
            raise ValueError("max_consecutive_failures must be at least 1")
        if not (0.0 <= self.ambiguous_confidence_floor <= self.min_shot_confidence <= 1.0):
            raise ValueError(
                "confidence thresholds must be in [0, 1] and ordered "
                "(ambiguous_confidence_floor <= min_shot_confidence)")
        if not (self.ambiguous_confidence_floor <= self.max_confidence <= 1.0):
            raise ValueError(
                "max_confidence must be in [ambiguous_confidence_floor, 1] "
                "(a cap below min_shot_confidence is allowed: it makes a shot impossible)")
        weights = {
            "weight_motion": self.weight_motion,
            "weight_suddenness": self.weight_suddenness,
            "weight_count": self.weight_count,
            "weight_cue": self.weight_cue,
        }
        for name, value in weights.items():
            if value < 0.0:
                raise ValueError(f"{name} must not be negative")
        if self.weight_motion + self.weight_suddenness + self.weight_count <= 0.0:
            raise ValueError("the motion, suddenness and count weights cannot all be zero")
        if self.max_tracks_in_event < 1:
            raise ValueError("max_tracks_in_event must be at least 1")


# --------------------------------------------------------------------------- #
# Observations
# --------------------------------------------------------------------------- #
@dataclass(frozen=True)
class TrackSample:
    """One tracked ball in one frame, as reported by the tracker."""

    track_id: int
    cx: float
    cy: float
    r: float
    observed: bool = True
    state: str = "active"
    confidence: float = 0.0
    colour_family: str = "unknown"

    @property
    def usable(self) -> bool:
        """Only a *measured* position may carry motion evidence.

        A ``lost`` track is a constant-velocity prediction; treating it as a measurement would let
        the tracker's own model create motion.
        """
        return bool(self.observed) and self.state != "lost" and self.r > 0.0


@dataclass(frozen=True)
class CueSample:
    """Cue-stick and cue-ball evidence for one frame (all optional)."""

    status: str = ""
    stick_present: bool = False
    stick_confidence: float = 0.0
    orientation_deg: float | None = None
    tip: tuple[float, float] | None = None
    butt: tuple[float, float] | None = None
    cue_ball: tuple[float, float, float] | None = None
    association: str = "none"
    cue_ball_status: str = ""

    def as_dict(self) -> dict[str, Any]:
        return {
            "status": self.status,
            "cue_ball_status": self.cue_ball_status,
            "stick_present": bool(self.stick_present),
            "stick_confidence": round(float(self.stick_confidence), 4),
            "orientation_deg": (None if self.orientation_deg is None
                                else round(float(self.orientation_deg), 2)),
            "tip": None if self.tip is None else [round(float(self.tip[0]), 2),
                                                  round(float(self.tip[1]), 2)],
            "butt": None if self.butt is None else [round(float(self.butt[0]), 2),
                                                    round(float(self.butt[1]), 2)],
            "cue_ball": (None if self.cue_ball is None
                         else [round(float(value), 2) for value in self.cue_ball]),
            "association": self.association,
        }


@dataclass(frozen=True)
class FrameObservation:
    """Everything the detector knows about one frame."""

    frame_index: int
    timestamp: str = ""
    tracks: tuple[TrackSample, ...] = ()
    tracking_status: str = "tracked"
    cue: CueSample | None = None
    notes: dict[str, Any] = field(default_factory=dict)

    @property
    def usable(self) -> bool:
        """True when this frame holds measured ball positions."""
        return self.tracking_status in USABLE_TRACKING_STATUSES

    def failure_status(self) -> str | None:
        """The status this frame should be reported as, or None when it is usable."""
        if self.usable:
            return None
        return FAILED_TRACKING_STATUSES.get(self.tracking_status, STATUS_PROCESSING_ERROR)


def _track_from_payload(entry: Any) -> TrackSample | None:
    if not isinstance(entry, dict):
        return None
    track_id = entry.get("track_id", entry.get("id"))
    if track_id is None:
        return None
    cx = entry.get("cx", entry.get("x"))
    cy = entry.get("cy", entry.get("y"))
    radius = entry.get("r", entry.get("radius"))
    if cx is None or cy is None or radius is None:
        return None
    state = str(entry.get("state", "active") or "active")
    observed = entry.get("observed")
    if observed is None:
        observed = state != "lost"
    return TrackSample(
        track_id=_as_int(track_id, -1),
        cx=_as_float(cx),
        cy=_as_float(cy),
        r=_as_float(radius),
        observed=bool(observed),
        state=state,
        confidence=_as_float(entry.get("confidence")),
        colour_family=str(entry.get("colour_family", "unknown") or "unknown"),
    )


def _point(value: Any) -> tuple[float, float] | None:
    if isinstance(value, (list, tuple)) and len(value) >= 2:
        return (_as_float(value[0]), _as_float(value[1]))
    return None


def _cue_from_payload(payload: Any) -> CueSample | None:
    if not isinstance(payload, dict):
        return None
    stick = payload.get("stick")
    stick_status = str(payload.get("stick_status", "") or "")
    stick_present = isinstance(stick, dict) and stick_status in ("detected", "partial")
    cue_ball = payload.get("cue_ball")
    ball: tuple[float, float, float] | None = None
    if isinstance(cue_ball, dict):
        cx, cy, radius = cue_ball.get("cx"), cue_ball.get("cy"), cue_ball.get("r")
        if cx is not None and cy is not None and radius is not None:
            ball = (_as_float(cx), _as_float(cy), _as_float(radius))
    return CueSample(
        status=str(payload.get("status", "") or ""),
        stick_present=stick_present,
        stick_confidence=_as_float(stick.get("confidence")) if isinstance(stick, dict) else 0.0,
        orientation_deg=(None if not isinstance(stick, dict) or stick.get("orientation_deg") is None
                         else _as_float(stick.get("orientation_deg"))),
        tip=_point(stick.get("tip")) if isinstance(stick, dict) else None,
        butt=_point(stick.get("butt")) if isinstance(stick, dict) else None,
        cue_ball=ball,
        association=str(payload.get("association", "none") or "none"),
        cue_ball_status=str(payload.get("cue_ball_status", "") or ""),
    )


def observation_from_payload(
    payload: Any,
    frame_index: int | None = None,
) -> tuple[FrameObservation | None, str]:
    """Read one frame observation from a payload.

    Accepts three shapes, because three callers exist:

    * ``{"frame_index": 0, "tracking": {...}, "cue": {...}, "timestamp": "..."}`` (the combined
      CLI input, and what the shell writes),
    * a bare tracking payload (``TrackingResult.to_dict()``) with optional sibling ``cue`` and
      ``timestamp`` keys,
    * a bare cue payload plus sibling ``tracks``/``status`` keys (the minimal form the tests use).

    Returns ``(observation, reason)``; ``reason`` is empty on success. An unreadable payload is
    never turned into an empty frame: the caller gets ``None`` and a reason.
    """
    if not isinstance(payload, dict):
        return None, "the frame is not a JSON object"

    # The payload's own frame index wins: a dropped frame leaves a gap in it, and overwriting it
    # with the position in the list would silently erase that gap.
    index_value = payload.get("frame_index", payload.get("index"))

    tracking_payload = payload.get("tracking")
    cue_payload = payload.get("cue")
    if tracking_payload is None:
        # Bare tracking payload, or the minimal tracks/status form.
        tracking_payload = payload
        if "cue" in payload and cue_payload is None:
            cue_payload = payload.get("cue")

    if not isinstance(tracking_payload, dict):
        return None, "the tracking payload is not a JSON object"

    if index_value is None:
        index_value = tracking_payload.get("frame_index", tracking_payload.get("index"))
    index = _as_int(index_value, frame_index if frame_index is not None else 0)

    status = str(tracking_payload.get("status", payload.get("status", "")) or "")
    if not status:
        status = "tracked" if "tracks" in tracking_payload else ""
    if not status:
        return None, "the tracking payload has no status"

    tracks_raw = tracking_payload.get("tracks", payload.get("tracks"))
    if tracks_raw is None:
        if status in USABLE_TRACKING_STATUSES:
            return None, "the tracking payload has no track list"
        tracks_raw = []
    if not isinstance(tracks_raw, (list, tuple)):
        return None, "the track list is not an array"

    tracks: list[TrackSample] = []
    for entry in tracks_raw:
        sample = _track_from_payload(entry)
        if sample is None:
            return None, "a track entry is missing its id, centre or radius"
        tracks.append(sample)

    timestamp = payload.get("timestamp", tracking_payload.get("timestamp", ""))
    cue = _cue_from_payload(cue_payload)

    return FrameObservation(
        frame_index=index,
        timestamp=str(timestamp or ""),
        tracks=tuple(tracks),
        tracking_status=status,
        cue=cue,
        notes={"diagnostics": tracking_payload.get("diagnostics", {})},
    ), ""


def observations_from_payloads(payloads: Iterable[Any]) -> tuple[list[FrameObservation], list[str]]:
    """Read a whole sequence; returns ``(observations, reasons)`` for the unreadable frames."""
    observations: list[FrameObservation] = []
    reasons: list[str] = []
    for index, payload in enumerate(payloads):
        observation, reason = observation_from_payload(payload, frame_index=index)
        if observation is None:
            reasons.append(f"frame {index}: {reason}")
        else:
            observations.append(observation)
    return observations, reasons


# --------------------------------------------------------------------------- #
# Step analysis
# --------------------------------------------------------------------------- #
@dataclass(frozen=True)
class TrackMove:
    """One ball's movement across a step, in pixels and in ball radii.

    ``displacement_radii`` and ``relative_radii`` are **per step**: a step that spans two frames
    (one dropped frame) is divided by its gap, so a dropped frame cannot look like twice the
    motion. ``displacement_px`` stays the raw pixel distance.
    """

    track_id: int
    colour_family: str
    start: tuple[float, float]
    end: tuple[float, float]
    displacement_px: float
    displacement_radii: float
    relative_radii: float

    def as_dict(self) -> dict[str, Any]:
        return {
            "track_id": self.track_id,
            "colour_family": self.colour_family,
            "from": [round(float(self.start[0]), 2), round(float(self.start[1]), 2)],
            "to": [round(float(self.end[0]), 2), round(float(self.end[1]), 2)],
            "displacement_px": round(float(self.displacement_px), 2),
            "displacement_radii": round(float(self.displacement_radii), 4),
            "relative_radii": round(float(self.relative_radii), 4),
        }


@dataclass(frozen=True)
class StepAnalysis:
    """What one pair of frames says about motion."""

    from_index: int
    to_index: int
    gap: int
    timestamp: str
    radius: float
    global_shift: tuple[float, float]
    global_radii: float
    moves: tuple[TrackMove, ...]
    moving: tuple[TrackMove, ...]
    speed_radii: float
    median_radii: float
    max_radii: float
    usable: bool = True
    reason: str = ""

    @property
    def moving_count(self) -> int:
        return len(self.moving)


def _analyse_step(
    previous: FrameObservation,
    current: FrameObservation,
    config: ShotEventConfig,
) -> StepAnalysis:
    """Measure the motion between two frames, or say why it cannot be measured."""
    gap = max(1, current.frame_index - previous.frame_index)
    base = {
        "from_index": previous.frame_index,
        "to_index": current.frame_index,
        "gap": gap,
        "timestamp": current.timestamp,
        "radius": 0.0,
        "global_shift": (0.0, 0.0),
        "global_radii": 0.0,
        "moves": (),
        "moving": (),
        "speed_radii": 0.0,
        "median_radii": 0.0,
        "max_radii": 0.0,
    }

    if gap > config.max_step:
        return StepAnalysis(**base, usable=False, reason=REASON_GAP)

    before = {track.track_id: track for track in previous.tracks if track.usable}
    after = {track.track_id: track for track in current.tracks if track.usable}
    common_ids = sorted(set(before) & set(after))
    if len(common_ids) < config.min_common_tracks:
        return StepAnalysis(**base, usable=False, reason=REASON_NO_COMMON)

    radius = _median([after[track_id].r for track_id in common_ids])
    if radius <= 0.0:
        return StepAnalysis(**base, usable=False, reason=REASON_NO_COMMON)

    steps = float(max(1, gap))
    shifts = [(after[track_id].cx - before[track_id].cx,
               after[track_id].cy - before[track_id].cy) for track_id in common_ids]
    median_x = _median([shift[0] for shift in shifts])
    median_y = _median([shift[1] for shift in shifts])

    moves: list[TrackMove] = []
    for track_id, (dx, dy) in zip(common_ids, shifts):
        distance = math.hypot(dx, dy)
        relative = math.hypot(dx - median_x, dy - median_y)
        moves.append(TrackMove(
            track_id=track_id,
            colour_family=after[track_id].colour_family,
            start=(before[track_id].cx, before[track_id].cy),
            end=(after[track_id].cx, after[track_id].cy),
            displacement_px=distance,
            displacement_radii=distance / steps / radius,
            relative_radii=relative / steps / radius,
        ))

    moving = tuple(move for move in moves
                   if move.relative_radii >= config.min_ball_motion_radii)
    speed = (sum(move.relative_radii for move in moving) / len(moving)) if moving else 0.0

    return StepAnalysis(
        from_index=previous.frame_index,
        to_index=current.frame_index,
        gap=gap,
        timestamp=current.timestamp,
        radius=radius,
        global_shift=(median_x, median_y),
        global_radii=math.hypot(median_x, median_y) / steps / radius,
        moves=tuple(moves),
        moving=moving,
        speed_radii=speed,
        median_radii=_median([move.relative_radii for move in moves]),
        max_radii=max((move.relative_radii for move in moves), default=0.0),
    )


# --------------------------------------------------------------------------- #
# Verdicts and events
# --------------------------------------------------------------------------- #
@dataclass(frozen=True)
class FrameVerdict:
    """The per-frame answer: what this step contributed."""

    frame_index: int
    timestamp: str
    status: str
    confidence: float
    reason: str
    event_id: int | None = None
    moving_balls: int = 0
    speed_radii: float = 0.0
    baseline_radii: float = 0.0
    suddenness: float = 0.0
    step_gap: int = 1
    dropped_frames: int = 0

    def as_dict(self) -> dict[str, Any]:
        return {
            "frame_index": self.frame_index,
            "timestamp": self.timestamp,
            "status": self.status,
            "confidence": round(float(self.confidence), 4),
            "reason": self.reason,
            "event_id": self.event_id,
            "moving_balls": self.moving_balls,
            "speed_radii": round(float(self.speed_radii), 4),
            "baseline_radii": round(float(self.baseline_radii), 4),
            "suddenness": round(float(self.suddenness), 4),
            "step_gap": self.step_gap,
            "dropped_frames": self.dropped_frames,
        }


@dataclass
class ShotEvent:
    """One episode of motion, with the numbers that decided its status."""

    event_id: int
    status: str
    kind: str
    confidence: float
    started_at: str
    ended_at: str
    start_frame: int
    end_frame: int
    steps: int
    tracks: tuple[TrackMove, ...] = ()
    cue: dict[str, Any] | None = None
    evidence: dict[str, Any] = field(default_factory=dict)
    reasons: tuple[str, ...] = ()
    ended_by_failure: bool = False
    complete: bool = True

    def as_dict(self) -> dict[str, Any]:
        return {
            "event_id": self.event_id,
            "status": self.status,
            "kind": self.kind,
            "confidence": round(float(self.confidence), 4),
            "started_at": self.started_at,
            "ended_at": self.ended_at,
            "start_frame": self.start_frame,
            "end_frame": self.end_frame,
            "steps": self.steps,
            "tracks": [move.as_dict() for move in self.tracks],
            "cue": self.cue,
            "evidence": self.evidence,
            "reasons": list(self.reasons),
            "ended_by_failure": bool(self.ended_by_failure),
            "complete": bool(self.complete),
        }

    def describe(self) -> str:
        """One short line for a log or a panel."""
        return (f"{self.status} #{self.event_id}: {self.kind}, "
                f"{len(self.tracks)} ball(s), confidence {self.confidence:.2f}")


@dataclass
class ShotEventResult:
    """The answer for a whole sequence."""

    status: str
    events: tuple[ShotEvent, ...] = ()
    frames_received: int = 0
    frames_used: int = 0
    frames_failed: int = 0
    steps_measured: int = 0
    steps_skipped: int = 0
    dropped_frames: int = 0
    started_at: str = ""
    processed_at: str = ""
    config: dict[str, Any] = field(default_factory=dict)
    diagnostics: dict[str, Any] = field(default_factory=dict)
    error: str | None = None

    @property
    def found(self) -> bool:
        return any(event.status == STATUS_SHOT_LIKELY for event in self.events)

    @property
    def uncertain(self) -> bool:
        return self.status in (STATUS_MOTION_POSSIBLE, STATUS_INSUFFICIENT_DATA)

    @property
    def is_error(self) -> bool:
        return self.status in (STATUS_INVALID_INPUT, STATUS_PROCESSING_ERROR)

    def shots(self) -> tuple[ShotEvent, ...]:
        return tuple(event for event in self.events if event.status == STATUS_SHOT_LIKELY)

    def as_dict(self) -> dict[str, Any]:
        return {
            "status": self.status,
            "found": self.found,
            "uncertain": self.uncertain,
            "events": [event.as_dict() for event in self.events],
            "counts": {
                "events": len(self.events),
                "shots": len(self.shots()),
                "frames_received": self.frames_received,
                "frames_used": self.frames_used,
                "frames_failed": self.frames_failed,
                "steps_measured": self.steps_measured,
                "steps_skipped": self.steps_skipped,
                "dropped_frames": self.dropped_frames,
            },
            "started_at": self.started_at,
            "processed_at": self.processed_at,
            "config": self.config,
            "diagnostics": self.diagnostics,
            "error": self.error,
        }


@dataclass
class _OpenEpisode:
    """Mutable state of the motion episode currently being observed."""

    event_id: int
    start_frame: int
    start_at: str
    end_frame: int
    end_at: str
    status: str = STATUS_MOTION_POSSIBLE
    kind: str = REASON_WEAK
    confidence: float = 0.0
    steps: int = 0
    peak_speed: float = 0.0
    peak_ratio: float = 0.0
    peak_global: float = 0.0
    moving_max: int = 0
    displacement_max: float = 0.0
    dropped: int = 0
    tracks: dict[int, TrackMove] = field(default_factory=dict)
    reasons: set[str] = field(default_factory=set)
    cue: dict[str, Any] | None = None

    def absorb(self, analysis: StepAnalysis, verdict: FrameVerdict,
               limit: int, cue_evidence: dict[str, Any] | None = None) -> None:
        self.end_frame = analysis.to_index
        self.end_at = analysis.timestamp or self.end_at
        self.steps += 1
        self.confidence = max(self.confidence, verdict.confidence)
        self.peak_speed = max(self.peak_speed, verdict.speed_radii)
        self.peak_ratio = max(self.peak_ratio, verdict.suddenness)
        self.peak_global = max(self.peak_global, analysis.global_radii)
        self.moving_max = max(self.moving_max, analysis.moving_count)
        self.dropped += max(0, analysis.gap - 1)
        self.reasons.add(verdict.reason)

        if verdict.status == STATUS_SHOT_LIKELY and self.status != STATUS_SHOT_LIKELY:
            # An episode is upgraded, never downgraded: one confident step is enough to call it a
            # shot, and a later quiet step inside the hold window does not un-call it.
            self.status = STATUS_SHOT_LIKELY
            self.kind = verdict.reason
        elif KIND_PRIORITY.get(verdict.reason, 0) > KIND_PRIORITY.get(self.kind, 0):
            self.kind = verdict.reason

        if cue_evidence is not None:
            if self.cue is None:
                self.cue = dict(cue_evidence)
            else:
                merged = dict(self.cue)
                # ``stick_before``/``cue_status`` describe the onset step; ``stick_after`` and
                # ``cue_status_after`` follow the episode, so the pair always reads in order.
                merged["stick_after"] = cue_evidence.get("stick_after")
                merged["cue_status_after"] = cue_evidence.get("cue_status")
                # The strongest cue evidence seen during the episode is what it is worth.
                merged["score"] = max(float(self.cue.get("score") or 0.0),
                                      float(cue_evidence.get("score") or 0.0))
                self.cue = merged

        for move in analysis.moving:
            record = self.tracks.get(move.track_id)
            if record is None:
                self.tracks[move.track_id] = move
                self.displacement_max = max(self.displacement_max, move.relative_radii)
            else:
                combined = replace(
                    record,
                    end=move.end,
                    displacement_radii=record.displacement_radii + move.displacement_radii,
                    relative_radii=record.relative_radii + move.relative_radii,
                )
                self.tracks[move.track_id] = combined
                self.displacement_max = max(self.displacement_max, combined.relative_radii)
            if len(self.tracks) > limit:
                keep = sorted(self.tracks.values(),
                              key=lambda item: item.relative_radii, reverse=True)[:limit]
                self.tracks = {item.track_id: item for item in keep}

    def close(self, ended_by_failure: bool) -> ShotEvent:
        ordered = tuple(sorted(self.tracks.values(),
                               key=lambda item: item.relative_radii, reverse=True))
        evidence = {
            "kind": self.kind,
            "peak_speed_radii": round(float(self.peak_speed), 4),
            "peak_suddenness": round(float(self.peak_ratio), 4),
            "peak_global_radii": round(float(self.peak_global), 4),
            "moving_balls_max": int(self.moving_max),
            "moved_tracks": len(ordered),
            "max_displacement_radii": round(float(self.displacement_max), 4),
            "dropped_frames": int(self.dropped),
        }
        return ShotEvent(
            event_id=self.event_id,
            status=self.status,
            kind=self.kind,
            confidence=float(self.confidence),
            started_at=self.start_at,
            ended_at=self.end_at,
            start_frame=self.start_frame,
            end_frame=self.end_frame,
            steps=self.steps,
            tracks=ordered,
            cue=self.cue,
            evidence=evidence,
            reasons=tuple(sorted(self.reasons)),
            ended_by_failure=bool(ended_by_failure),
            complete=not ended_by_failure,
        )


# --------------------------------------------------------------------------- #
# Detector
# --------------------------------------------------------------------------- #
class ShotEventDetector:
    """Streaming shot-event detector.

    Push observations in capture order; each push returns the verdict for that frame, and
    :meth:`finish` returns the whole result. The detector keeps a bounded history, so it can run
    for hours without growing.
    """

    def __init__(self, config: ShotEventConfig | None = None):
        self._config = config or ShotEventConfig()
        self._previous: FrameObservation | None = None
        self._speed_history: deque[float] = deque(maxlen=self._config.history_steps)
        self._events: list[ShotEvent] = []
        self._open: _OpenEpisode | None = None
        self._next_event_id = 1
        self._ema_speed = 0.0
        self._ema_moving = 0.0
        self._rise_steps = 0
        self._onset_run = 0
        self._quiet_steps = 0
        self._consecutive_failures = 0
        self._frames_received = 0
        self._frames_used = 0
        self._frames_failed = 0
        self._steps_measured = 0
        self._steps_skipped = 0
        self._dropped = 0
        self._started_at = ""
        self._last_timestamp = ""
        self._notes: dict[str, Any] = {}
        self._finished = False

    # -- introspection ---------------------------------------------------- #
    @property
    def config(self) -> ShotEventConfig:
        return self._config

    @property
    def events(self) -> tuple[ShotEvent, ...]:
        return tuple(self._events)

    @property
    def open_event_id(self) -> int | None:
        return self._open.event_id if self._open else None

    def _note(self, key: str, value: Any = True) -> None:
        self._notes[key] = value

    def _count_note(self, key: str) -> None:
        self._notes[key] = _as_int(self._notes.get(key)) + 1

    # -- per-frame -------------------------------------------------------- #
    def push(self, observation: FrameObservation) -> FrameVerdict:
        """Add one frame and return the verdict for it."""
        if not isinstance(observation, FrameObservation):
            raise TypeError("push() expects a FrameObservation; use observation_from_payload()")

        self._frames_received += 1
        index = observation.frame_index
        timestamp = observation.timestamp or self._last_timestamp
        if timestamp:
            self._last_timestamp = timestamp
            if not self._started_at:
                self._started_at = timestamp

        failure = observation.failure_status()
        if failure is not None:
            return self._fail(observation, failure, index, timestamp)

        self._frames_used += 1
        self._consecutive_failures = 0

        previous, self._previous = self._previous, observation
        if previous is None:
            return FrameVerdict(
                frame_index=index, timestamp=timestamp, status=STATUS_INSUFFICIENT_DATA,
                confidence=0.0, reason="first_frame")

        gap = max(1, index - previous.frame_index)
        self._dropped += max(0, gap - 1)

        if gap > self._config.max_step:
            # Never measure across a long gap: the displacement is not per-step motion.
            self._steps_skipped += 1
            self._count_note("steps_skipped_gap")
            self._reset_onset()
            self._close_open(ended_by_failure=False, reason=REASON_GAP)
            return FrameVerdict(
                frame_index=index, timestamp=timestamp, status=STATUS_INSUFFICIENT_DATA,
                confidence=0.0, reason=REASON_GAP, step_gap=gap, dropped_frames=gap - 1)

        analysis = _analyse_step(previous, observation, self._config)
        if not analysis.usable:
            self._steps_skipped += 1
            self._count_note(f"steps_skipped_{analysis.reason}")
            self._reset_onset()
            return FrameVerdict(
                frame_index=index, timestamp=timestamp, status=STATUS_INSUFFICIENT_DATA,
                confidence=0.0, reason=analysis.reason, step_gap=gap, dropped_frames=gap - 1)

        self._steps_measured += 1
        return self._decide(analysis, previous, observation, timestamp)

    def _fail(self, observation: FrameObservation, status: str,
              index: int, timestamp: str) -> FrameVerdict:
        """A frame that was not measured. Nothing is inferred from it."""
        self._frames_failed += 1
        self._consecutive_failures += 1
        self._count_note("failure_frames")
        self._note("last_failure_status", status)
        if self._consecutive_failures >= self._config.max_consecutive_failures:
            self._note("consecutive_failures", self._consecutive_failures)

        # A failure breaks the motion chain: the next usable frame is compared with nothing, so
        # no displacement is measured across the failure.
        self._previous = None
        self._reset_onset()
        event_id = None
        if self._open is not None:
            event_id = self._close_open(ended_by_failure=True, reason=status)

        return FrameVerdict(
            frame_index=index, timestamp=timestamp, status=status, confidence=0.0,
            reason=f"tracking_{observation.tracking_status or 'failed'}", event_id=event_id)

    def _reset_onset(self) -> None:
        self._onset_run = 0
        self._rise_steps = 0
        self._quiet_steps = 0

    def _decide(self, analysis: StepAnalysis, previous: FrameObservation,
                current: FrameObservation, timestamp: str) -> FrameVerdict:
        config = self._config

        baseline = _median(list(self._speed_history)[-config.baseline_frames:]) \
            if self._speed_history else 0.0

        self._ema_speed = (config.smoothing_alpha * analysis.speed_radii
                           + (1.0 - config.smoothing_alpha) * self._ema_speed)
        self._ema_moving = (config.smoothing_alpha * analysis.moving_count
                            + (1.0 - config.smoothing_alpha) * self._ema_moving)
        self._speed_history.append(self._ema_speed)

        cue_score = _cue_score(previous.cue, current.cue)
        cue_evidence = _cue_evidence(previous.cue, current.cue)

        # Global motion: everything moved together, so nothing moved *relative to the table*.
        global_motion = (analysis.global_radii >= config.jitter_global_radii
                         and analysis.max_radii <= config.jitter_relative_radii)

        # ``fast`` needs one ball moving at speed; ``many`` needs the smoothed count to back it up.
        fast = (self._ema_speed >= config.min_ball_motion_radii
                and analysis.moving_count >= 1)
        many = self._ema_moving >= config.min_moving_balls
        # Below a tenth of the idle band a previous step is "nothing", and dividing by it would
        # produce a meaningless four-digit ratio; the floor and the clamp keep the log readable.
        ratio = (min(99.0, self._ema_speed / max(baseline, config.idle_motion_radii * 0.1))
                 if fast else 0.0)

        # Onset shape: how many steps the scene spent between "idle" and "moving". A shot crosses
        # that band in one step; anything that lingers in it is building up, not breaking.
        if analysis.median_radii < config.idle_motion_radii:
            self._rise_steps = 0
        elif not fast:
            self._rise_steps += 1

        self._onset_run = self._onset_run + 1 if fast else 0

        status = STATUS_NO_EVENT
        reason = REASON_QUIET
        confidence = 0.0

        if global_motion:
            reason = REASON_GLOBAL
            status = STATUS_MOTION_POSSIBLE
            confidence = min(1.0, 0.35 + _normalise(analysis.global_radii,
                                                    config.jitter_global_radii,
                                                    config.jitter_global_radii * 3.0) * 0.35)
        elif fast:
            confidence = self._score(analysis, ratio, cue_score)
            if analysis.moving_count < config.min_moving_balls:
                # One track jumping is far more often an artefact than a shot.
                status = STATUS_MOTION_POSSIBLE
                reason = REASON_SINGLE
            elif self._rise_steps >= config.max_onset_steps:
                status = STATUS_MOTION_POSSIBLE
                reason = REASON_GRADUAL
            elif self._onset_run < config.onset_steps or not many:
                status = STATUS_MOTION_POSSIBLE
                reason = REASON_SHORT
            elif baseline >= config.idle_motion_radii:
                status = STATUS_MOTION_POSSIBLE
                reason = REASON_ALREADY
            elif ratio < config.suddenness_ratio:
                # Motion that was already climbing before it got fast is gradual; motion that
                # appeared at once but weakly is a weak onset.
                status = STATUS_MOTION_POSSIBLE
                reason = REASON_GRADUAL if self._rise_steps >= 1 else REASON_WEAK
            elif confidence >= config.min_shot_confidence:
                status = STATUS_SHOT_LIKELY
                reason = REASON_SHOT
            elif confidence >= config.ambiguous_confidence_floor:
                status = STATUS_MOTION_POSSIBLE
                reason = REASON_LOW
            else:
                status = STATUS_NO_EVENT
                reason = REASON_LOW
        elif self._ema_speed >= config.idle_motion_radii or self._ema_moving >= 1.0:
            # Something moved, slowly or briefly: reported as motion, never as a shot.
            status = STATUS_MOTION_POSSIBLE
            reason = REASON_WEAK

        if analysis.gap > 1:
            confidence *= config.gap_confidence_penalty ** (analysis.gap - 1)

        verdict = FrameVerdict(
            frame_index=current.frame_index,
            timestamp=timestamp,
            status=status,
            confidence=confidence,
            reason=reason,
            moving_balls=analysis.moving_count,
            speed_radii=self._ema_speed,
            baseline_radii=baseline,
            suddenness=ratio,
            step_gap=analysis.gap,
            dropped_frames=max(0, analysis.gap - 1),
        )

        event_id = self._track_episode(verdict, analysis, cue_evidence)
        return replace(verdict, event_id=event_id)

    def _score(self, analysis: StepAnalysis, ratio: float,
               cue_score: float | None) -> float:
        config = self._config
        motion = _normalise(self._ema_speed, config.min_ball_motion_radii,
                            config.min_ball_motion_radii * 3.0)
        sudden = _normalise(ratio, config.suddenness_ratio, config.suddenness_ratio * 2.0)
        count = _normalise(self._ema_moving, config.min_moving_balls,
                           config.min_moving_balls * 2.5)

        total = (config.weight_motion * motion
                 + config.weight_suddenness * sudden
                 + config.weight_count * count)
        weight = config.weight_motion + config.weight_suddenness + config.weight_count

        if cue_score is not None and config.weight_cue > 0.0:
            total += config.weight_cue * cue_score
            weight += config.weight_cue

        if weight <= 0.0:
            return 0.0
        return max(0.0, min(config.max_confidence, total / weight))

    def _track_episode(self, verdict: FrameVerdict, analysis: StepAnalysis,
                       cue_evidence: dict[str, Any] | None) -> int | None:
        """Open, extend or close the motion episode for this step."""
        config = self._config
        active = verdict.status in (STATUS_SHOT_LIKELY, STATUS_MOTION_POSSIBLE) \
            and verdict.reason in MOTION_REASONS

        if not active:
            self._quiet_steps += 1
            if self._open is None:
                return None
            if self._quiet_steps >= config.hold_frames:
                return self._close_open(ended_by_failure=False, reason=REASON_QUIET)
            return self._open.event_id

        self._quiet_steps = 0

        if self._open is None:
            self._open = _OpenEpisode(
                event_id=self._next_event_id,
                start_frame=analysis.from_index,
                start_at=analysis.timestamp or verdict.timestamp,
                end_frame=analysis.to_index,
                end_at=analysis.timestamp or verdict.timestamp,
                status=verdict.status,
                kind=verdict.reason,
                cue=cue_evidence,
            )
            self._next_event_id += 1

        self._open.absorb(analysis, verdict, config.max_tracks_in_event, cue_evidence)
        return self._open.event_id

    def _close_open(self, ended_by_failure: bool, reason: str) -> int:
        """Close the open episode (if any) and return its id."""
        if self._open is None:
            return 0

        event = self._open.close(ended_by_failure)
        if ended_by_failure:
            event.reasons = tuple(sorted(set(event.reasons) | {reason}))
        self._events.append(event)
        event_id = event.event_id
        self._open = None
        self._quiet_steps = 0
        return event_id

    # -- end of sequence -------------------------------------------------- #
    def finish(self) -> ShotEventResult:
        """Close any open episode and return the result for the whole sequence."""
        if self._open is not None:
            self._close_open(ended_by_failure=False, reason="end_of_sequence")

        status = self._overall_status()
        events = tuple(self._events)
        if status in (STATUS_INSUFFICIENT_DATA, STATUS_INVALID_INPUT, STATUS_PROCESSING_ERROR):
            # Too little evidence (or none at all) to stand behind a single event: the status says
            # so, and the event list stays empty instead of contradicting it.
            events = ()

        diagnostics: dict[str, Any] = dict(self._notes)
        diagnostics["cue_used"] = any(event.cue for event in events)
        diagnostics["reasons"] = sorted({reason for event in events for reason in event.reasons})
        diagnostics["last_frame_index"] = self._previous.frame_index if self._previous else None

        error = None
        if status in (STATUS_INVALID_INPUT, STATUS_PROCESSING_ERROR):
            error = diagnostics.get("error") or (
                "the tracking stage failed, so no event could be decided")

        self._finished = True
        return ShotEventResult(
            status=status,
            events=events,
            frames_received=self._frames_received,
            frames_used=self._frames_used,
            frames_failed=self._frames_failed,
            steps_measured=self._steps_measured,
            steps_skipped=self._steps_skipped,
            dropped_frames=self._dropped,
            started_at=self._started_at,
            processed_at=_now_iso(),
            config=self._config.to_dict(),
            diagnostics=diagnostics,
            error=error,
        )

    def _overall_status(self) -> str:
        config = self._config
        if self._frames_received == 0:
            return STATUS_INSUFFICIENT_DATA
        if self._frames_used == 0:
            return STATUS_PROCESSING_ERROR
        if self._frames_used < config.min_frames:
            return STATUS_INSUFFICIENT_DATA

        failure_fraction = self._frames_failed / max(1, self._frames_received)
        unreliable = failure_fraction > config.max_failure_fraction
        if unreliable:
            self._note("unreliable_input", round(failure_fraction, 4))

        if any(event.status == STATUS_SHOT_LIKELY for event in self._events):
            if unreliable:
                self._note("downgraded_shot", "too many failed frames")
                return STATUS_MOTION_POSSIBLE
            return STATUS_SHOT_LIKELY
        if any(event.status == STATUS_MOTION_POSSIBLE for event in self._events):
            return STATUS_MOTION_POSSIBLE
        return STATUS_NO_EVENT


def _cue_score(before: CueSample | None, after: CueSample | None) -> float | None:
    """How much the cue evidence supports "a shot started", or None when it is unavailable."""
    if before is None and after is None:
        return None
    if before is not None and before.stick_present:
        if after is not None and not after.stick_present:
            return 1.0   # the stick withdrew exactly as the balls started moving
        return 0.85
    if after is not None and after.stick_present:
        return 0.70
    if before is not None and after is not None:
        return 0.25   # the cue stage ran and saw no stick: weak, not zero
    return 0.25


def _cue_evidence(before: CueSample | None, after: CueSample | None) -> dict[str, Any] | None:
    if before is None and after is None:
        return None
    source = before if before is not None else after
    assert source is not None
    return {
        "stick_before": bool(before.stick_present) if before is not None else None,
        "stick_after": bool(after.stick_present) if after is not None else None,
        "stick_confidence": round(float(source.stick_confidence), 4),
        "orientation_deg": source.as_dict()["orientation_deg"],
        "tip": source.as_dict()["tip"],
        "cue_ball": source.as_dict()["cue_ball"],
        "association": source.association,
        "cue_status": source.status,
        "score": _cue_score(before, after),
    }


def detect_events(
    observations: Sequence[FrameObservation],
    config: ShotEventConfig | None = None,
) -> ShotEventResult:
    """Detect events in a batch of observations (one per frame, oldest first)."""
    detector = ShotEventDetector(config)
    for observation in observations:
        detector.push(observation)
    return detector.finish()


def detect_from_payloads(
    payloads: Sequence[Any],
    config: ShotEventConfig | None = None,
) -> ShotEventResult:
    """Read raw frame payloads and detect events in them."""
    observations, reasons = observations_from_payloads(payloads)
    if payloads and not observations:
        return ShotEventResult(
            status=STATUS_INVALID_INPUT,
            frames_received=len(payloads),
            processed_at=_now_iso(),
            config=(config or ShotEventConfig()).to_dict(),
            diagnostics={"reasons": reasons},
            error=reasons[0] if reasons else "no frame could be read",
        )

    result = detect_events(observations, config)
    if reasons:
        result.diagnostics["unreadable_frames"] = reasons
        result.frames_received = max(result.frames_received, len(payloads))
        if not observations:
            result.status = STATUS_INVALID_INPUT
            result.error = reasons[0]
    return result


# --------------------------------------------------------------------------- #
# CLI plumbing
# --------------------------------------------------------------------------- #
def load_json(path: str | Path) -> Any:
    return json.loads(Path(path).read_text(encoding="utf-8"))


def frames_from_payload(payload: Any) -> list[Any]:
    """Accept ``{"frames": [...]}``, a bare list, or a single frame object."""
    if isinstance(payload, dict):
        frames = payload.get("frames")
        if isinstance(frames, list):
            return frames
        return [payload]
    if isinstance(payload, list):
        return payload
    raise ValueError("the input must be a JSON object or array")


def merge_cue_payloads(frames: Sequence[Any], cues: Sequence[Any]) -> list[Any]:
    """Attach cue payloads to frames that do not already carry one (aligned by index)."""
    merged: list[Any] = []
    for index, frame in enumerate(frames):
        if not isinstance(frame, dict):
            merged.append(frame)
            continue
        frame = dict(frame)
        if frame.get("cue") is None and index < len(cues):
            frame["cue"] = cues[index]
        merged.append(frame)
    return merged


def _load_config(path: str | None) -> ShotEventConfig:
    if not path:
        return ShotEventConfig()
    data = load_json(path)
    if not isinstance(data, dict):
        raise ValueError("the config file must contain a JSON object")
    return ShotEventConfig.from_dict(data)


def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Detect probable shot events in a sequence of tracking/cue observations.")
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--input", help="combined frames: {\"frames\": [{tracking, cue, timestamp}]}")
    source.add_argument("--tracking", help="tracking payloads: a list or {\"frames\": [...]}")
    parser.add_argument("--cue", help="cue payloads to pair with the tracking frames (optional)")
    parser.add_argument("--json", help="write the result here (default: stdout)")
    parser.add_argument("--config", help="JSON shot-event config override")
    parser.add_argument("--min-confidence", type=float,
                        help="override min_shot_confidence")
    parser.add_argument("--quiet", action="store_true", help="do not print a summary")
    args = parser.parse_args(argv)

    try:
        config = _load_config(args.config)
        if args.min_confidence is not None:
            # Raising the shot threshold above the confidence cap would make a shot impossible;
            # lift the cap with it so the override means what it says.
            config = replace(
                config,
                min_shot_confidence=args.min_confidence,
                max_confidence=max(config.max_confidence, args.min_confidence))
            ShotEventConfig.from_dict(config.to_dict())  # re-validate
    except (OSError, ValueError, TypeError) as exc:
        print(f"config error: {exc}", file=sys.stderr)
        return EXIT_CODES[STATUS_INVALID_INPUT]

    try:
        if args.input:
            frames = frames_from_payload(load_json(args.input))
        else:
            frames = frames_from_payload(load_json(args.tracking))
        if args.cue:
            cues = frames_from_payload(load_json(args.cue))
            frames = merge_cue_payloads(frames, cues)
    except (OSError, ValueError) as exc:
        print(f"could not read the observations: {exc}", file=sys.stderr)
        return EXIT_CODES[STATUS_INVALID_INPUT]

    result = detect_from_payloads(frames, config)

    text = json.dumps(result.as_dict(), indent=2)
    if args.json:
        Path(args.json).write_text(text, encoding="utf-8")
    elif not args.quiet:
        print(text)

    if not args.quiet:
        counts = result.as_dict()["counts"]
        print(f"{result.status}: {counts['shots']} shot(s), {counts['events']} event(s) "
              f"from {counts['frames_used']} frame(s) ({counts['frames_failed']} failed)")

    return EXIT_CODES.get(result.status, EXIT_CODES[STATUS_INVALID_INPUT])


if __name__ == "__main__":  # pragma: no cover - exercised through main() in tests
    raise SystemExit(main())
