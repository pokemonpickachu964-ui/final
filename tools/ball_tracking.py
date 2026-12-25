"""Multi-object tracking for pool-ball detections.

Detection and tracking are separate components. :mod:`ball_detection` turns a frame
into ball observations; this module turns a *sequence* of observations into tracks with
stable ids. It never looks at a frame, so it is testable with hand-written sequences.

Association is a greedy nearest-neighbour match on a constant-velocity prediction, with a
radius-scaled gate. Optional region-shift compensation re-runs the association under the
translation that explains the most matches, which keeps identities when the capture region
or the camera moves slightly between frames.

Explicit states (never silent):

===========  =============================================================
state        meaning
===========  =============================================================
``tentative``  seen fewer than ``min_hits_active`` times; may still vanish
``active``     confirmed track, currently detected
``lost``       confirmed track, missed a few frames, still predicted
===========  =============================================================

``TrackingResult.status``:

===================  ======  ================================================
status               exit    meaning
===================  ======  ================================================
``tracked``          0       at least one track is alive
``no_tracks``        2       frame processed, nothing to track
``detection_failed`` 3       detection failed; existing ids are kept, not aged
``invalid_input``    3       unreadable payload or bad config
===================  ======  ================================================

A *detector* status of ``invalid_input``/``processing_error``/``no_table`` is a capture or
processing failure, so it maps to ``detection_failed``: the tracks are kept and not aged.
Only an unreadable tracking payload or a bad config produces ``invalid_input``.
"""

from __future__ import annotations

import argparse
import datetime as _dt
import json
import math
import sys
from dataclasses import dataclass, field, replace
from pathlib import Path
from typing import Any, Iterable, Sequence

sys.path.insert(0, str(Path(__file__).resolve().parent))

STATE_TENTATIVE = "tentative"
STATE_ACTIVE = "active"
STATE_LOST = "lost"

STATUS_TRACKED = "tracked"
STATUS_NO_TRACKS = "no_tracks"
STATUS_DETECTION_FAILED = "detection_failed"
STATUS_INVALID_INPUT = "invalid_input"
# Internal marker: the payload itself could not be read (never a detection status).
STATUS_INVALID_PAYLOAD = "invalid_payload"

EXIT_CODES = {
    STATUS_TRACKED: 0,
    STATUS_NO_TRACKS: 2,
    STATUS_DETECTION_FAILED: 3,
    STATUS_INVALID_INPUT: 3,
}

# Detection statuses that mean "the frame was processed and there were no balls".
_DETECTION_CLEAN_STATUSES = ("balls_found", "no_balls")


# --------------------------------------------------------------------------- #
# Configuration
# --------------------------------------------------------------------------- #
@dataclass(frozen=True)
class TrackerConfig:
    """Association and lifecycle thresholds."""

    gate_radius_mult: float = 2.5
    min_gate_px: float = 12.0
    max_gate_px: float = 200.0
    radius_ratio_max: float = 2.2

    min_hits_active: int = 3
    max_misses_tentative: int = 1
    max_misses_before_lost: int = 2
    max_misses_lost: int = 8

    velocity_smoothing: float = 0.4
    confidence_smoothing: float = 0.6

    enable_region_shift: bool = True
    region_shift_search_px: float = 80.0
    region_shift_min_px: float = 2.0

    min_confidence: float = 0.0

    def to_dict(self) -> dict[str, Any]:
        return {
            "gate_radius_mult": self.gate_radius_mult,
            "min_gate_px": self.min_gate_px,
            "max_gate_px": self.max_gate_px,
            "radius_ratio_max": self.radius_ratio_max,
            "min_hits_active": self.min_hits_active,
            "max_misses_tentative": self.max_misses_tentative,
            "max_misses_before_lost": self.max_misses_before_lost,
            "max_misses_lost": self.max_misses_lost,
            "velocity_smoothing": self.velocity_smoothing,
            "confidence_smoothing": self.confidence_smoothing,
            "enable_region_shift": self.enable_region_shift,
            "region_shift_search_px": self.region_shift_search_px,
            "region_shift_min_px": self.region_shift_min_px,
            "min_confidence": self.min_confidence,
        }

    @classmethod
    def from_dict(cls, data: dict[str, Any] | None) -> "TrackerConfig":
        if not data:
            return cls()
        known = set(cls.__dataclass_fields__)
        unknown = set(data) - known
        if unknown:
            raise ValueError(f"unknown tracker config keys: {sorted(unknown)}")
        return replace(cls(), **data)

    def __post_init__(self) -> None:
        if self.gate_radius_mult <= 0.0:
            raise ValueError("gate_radius_mult must be positive")
        if self.min_gate_px <= 0.0 or self.max_gate_px < self.min_gate_px:
            raise ValueError("gate bounds must be positive and ordered")
        if self.radius_ratio_max < 1.0:
            raise ValueError("radius_ratio_max must be at least 1")
        if self.min_hits_active < 1:
            raise ValueError("min_hits_active must be at least 1")
        if self.max_misses_tentative < 0 or self.max_misses_lost < 1:
            raise ValueError("miss budgets must be non-negative (lost budget >= 1)")
        if not (0.0 <= self.velocity_smoothing <= 1.0):
            raise ValueError("velocity_smoothing must be in [0, 1]")
        if not (0.0 <= self.confidence_smoothing <= 1.0):
            raise ValueError("confidence_smoothing must be in [0, 1]")
        if not (0.0 <= self.min_confidence <= 1.0):
            raise ValueError("min_confidence must be in [0, 1]")


# --------------------------------------------------------------------------- #
# Result types
# --------------------------------------------------------------------------- #
@dataclass(frozen=True)
class BallTrack:
    """One tracked ball.

    ``cx``/``cy`` are the last observed centre when ``observed`` is true, otherwise the
    constant-velocity prediction. ``state`` is tentative/active/lost.
    """

    track_id: int
    cx: float
    cy: float
    r: float
    state: str
    confidence: float
    colour_family: str
    hits: int
    misses: int
    age: int
    observed: bool
    vx: float = 0.0
    vy: float = 0.0

    def as_dict(self) -> dict[str, Any]:
        return {
            "track_id": self.track_id,
            "cx": round(float(self.cx), 2),
            "cy": round(float(self.cy), 2),
            "r": round(float(self.r), 2),
            "state": self.state,
            "confidence": round(float(self.confidence), 4),
            "colour_family": self.colour_family,
            "hits": self.hits,
            "misses": self.misses,
            "age": self.age,
            "observed": self.observed,
            "velocity": [round(float(self.vx), 3), round(float(self.vy), 3)],
        }


@dataclass
class TrackingResult:
    """Result of one tracker update."""

    status: str
    tracks: tuple[BallTrack, ...] = ()
    frame_index: int = 0
    timestamp: str = ""
    matched: int = 0
    new_tracks: int = 0
    removed: int = 0
    region_shift: tuple[float, float] = (0.0, 0.0)
    diagnostics: dict[str, Any] = field(default_factory=dict)

    @property
    def active(self) -> tuple[BallTrack, ...]:
        return tuple(track for track in self.tracks if track.state == STATE_ACTIVE)

    @property
    def tentative(self) -> tuple[BallTrack, ...]:
        return tuple(track for track in self.tracks if track.state == STATE_TENTATIVE)

    @property
    def lost(self) -> tuple[BallTrack, ...]:
        return tuple(track for track in self.tracks if track.state == STATE_LOST)

    def to_dict(self) -> dict[str, Any]:
        return {
            "status": self.status,
            "frame_index": self.frame_index,
            "timestamp": self.timestamp,
            "tracks": [track.as_dict() for track in self.tracks],
            "counts": {
                "tracks": len(self.tracks),
                "active": len(self.active),
                "tentative": len(self.tentative),
                "lost": len(self.lost),
                "matched": self.matched,
                "new": self.new_tracks,
                "removed": self.removed,
            },
            "region_shift": [round(self.region_shift[0], 2), round(self.region_shift[1], 2)],
            "diagnostics": self.diagnostics,
        }


@dataclass
class _TrackState:
    track_id: int
    cx: float
    cy: float
    r: float
    confidence: float
    colour_family: str
    state: str
    hits: int
    misses: int
    first_frame: int
    last_frame: int
    vx: float = 0.0
    vy: float = 0.0
    observed: bool = False

    def predict(self, steps: float) -> tuple[float, float]:
        return (self.cx + self.vx * steps, self.cy + self.vy * steps)


# --------------------------------------------------------------------------- #
# Observed detections
# --------------------------------------------------------------------------- #
@dataclass(frozen=True)
class Observation:
    cx: float
    cy: float
    r: float
    confidence: float
    colour_family: str = "unknown"


def observations_from_detection(payload: Any) -> tuple[str, list[Observation], str]:
    """Read a ball-detection payload (dict or JSON text) into observations.

    Returns ``(status, observations, reason)``. A recognised detector status is passed
    through untouched so a failed detection is *not* mistaken for "no balls"; an unreadable
    payload returns :data:`STATUS_INVALID_PAYLOAD` and never a detector status.
    """
    if isinstance(payload, str):
        try:
            payload = json.loads(payload)
        except json.JSONDecodeError as exc:
            return STATUS_INVALID_PAYLOAD, [], f"the detection payload is not valid JSON: {exc}"

    if not isinstance(payload, dict):
        return STATUS_INVALID_PAYLOAD, [], "the detection payload is not an object"

    status = payload.get("status")
    if not isinstance(status, str):
        return STATUS_INVALID_PAYLOAD, [], "the detection payload has no status"

    balls = payload.get("balls", [])
    if not isinstance(balls, list):
        return STATUS_INVALID_PAYLOAD, [], "the balls field is not a list"

    observations: list[Observation] = []
    for index, ball in enumerate(balls):
        try:
            cx = float(ball["cx"])
            cy = float(ball["cy"])
            r = float(ball["r"])
            confidence = float(ball.get("confidence", 0.0))
        except (KeyError, TypeError, ValueError):
            return STATUS_INVALID_PAYLOAD, [], f"ball {index} has no usable cx/cy/r"
        if not all(math.isfinite(value) for value in (cx, cy, r)):
            return STATUS_INVALID_PAYLOAD, [], f"ball {index} has a non-finite coordinate"
        if r <= 0:
            return STATUS_INVALID_PAYLOAD, [], f"ball {index} has a non-positive radius"

        observations.append(Observation(
            cx=cx, cy=cy, r=r,
            confidence=max(0.0, min(1.0, confidence)),
            colour_family=str(ball.get("colour_family", "unknown")),
        ))

    if status == "balls_found" and not observations:
        return STATUS_INVALID_PAYLOAD, [], "the payload says balls_found but carries no balls"
    if status == "no_balls" and observations:
        return STATUS_INVALID_PAYLOAD, [], "the payload says no_balls but carries balls"

    return status, observations, ""


# --------------------------------------------------------------------------- #
# Tracker
# --------------------------------------------------------------------------- #
class BallTracker:
    """Incremental multi-object tracker.

    One instance tracks one table. ``update`` is called once per processed frame, in
    order; it is deterministic, so replaying the same detection sequence yields the same
    ids.
    """

    def __init__(self, config: TrackerConfig | None = None, next_track_id: int = 1):
        if next_track_id < 1:
            raise ValueError("next_track_id must be at least 1")
        self.config = config or TrackerConfig()
        self._next_id = next_track_id
        self._tracks: list[_TrackState] = []
        self._frame = -1
        self._timestamp = ""

    # -- introspection ---------------------------------------------------- #
    @property
    def tracks(self) -> tuple[BallTrack, ...]:
        return tuple(self._snapshot(track, observed=False) for track in self._tracks)

    def reset(self) -> None:
        self._tracks.clear()
        self._frame = -1
        self._timestamp = ""
        self._next_id = 1

    # -- update ----------------------------------------------------------- #
    def update(
        self,
        detection: Any,
        frame_index: int | None = None,
        timestamp: str | None = None,
        region_shift: tuple[float, float] | None = None,
    ) -> TrackingResult:
        """Fold one detection payload into the track set."""
        status, observations, reason = observations_from_detection(detection)

        if status == STATUS_INVALID_PAYLOAD:
            return TrackingResult(
                status=STATUS_INVALID_INPUT,
                tracks=self.tracks,
                frame_index=self._frame,
                timestamp=self._timestamp,
                diagnostics={"reason": reason},
            )

        if status not in _DETECTION_CLEAN_STATUSES:
            # A capture/table/processing failure says nothing about the balls, so the
            # existing tracks keep their age and state; ids are not recycled.
            return TrackingResult(
                status=STATUS_DETECTION_FAILED,
                tracks=self.tracks,
                frame_index=self._frame,
                timestamp=self._timestamp,
                diagnostics={
                    "reason": f"detection reported '{status}'; tracks are kept unverified",
                    "detection_status": status,
                },
            )

        self._frame = self._frame + 1 if frame_index is None else int(frame_index)
        self._timestamp = timestamp or _now_iso()

        observations = [obs for obs in observations if obs.confidence >= self.config.min_confidence]

        steps = {
            track.track_id: max(1.0, float(self._frame - track.last_frame))
            for track in self._tracks
        }

        shifted, shift_used = self._estimate_shift(observations, steps, region_shift)
        assignments, unmatched_tracks, unmatched_obs = self._assign(observations, steps, shifted)

        matched = 0
        for track_id, obs_index in assignments.items():
            track = self._find(track_id)
            if track is None:
                continue
            observation = observations[obs_index]
            self._apply_observation(track, observation, steps[track_id])
            matched += 1

        removed = 0
        for track in list(self._tracks):
            if track.track_id in assignments:
                continue
            if self._age_missed(track):
                removed += 1

        new_tracks = 0
        for obs_index in unmatched_obs:
            self._spawn(observations[obs_index])
            new_tracks += 1

        result_tracks = tuple(
            self._snapshot(track, observed=track.observed)
            for track in sorted(self._tracks, key=lambda item: item.track_id)
        )

        status_out = STATUS_TRACKED if result_tracks else STATUS_NO_TRACKS
        return TrackingResult(
            status=status_out,
            tracks=result_tracks,
            frame_index=self._frame,
            timestamp=self._timestamp,
            matched=matched,
            new_tracks=new_tracks,
            removed=removed,
            region_shift=shift_used,
            diagnostics={
                "observations": len(observations),
                "unmatched_tracks": len(unmatched_tracks),
                "unmatched_observations": len(unmatched_obs),
                "gate_px": round(self._gate_for_tracks(), 2),
            },
        )

    # -- internals -------------------------------------------------------- #
    def _find(self, track_id: int) -> _TrackState | None:
        for track in self._tracks:
            if track.track_id == track_id:
                return track
        return None

    def _gate_for_tracks(self) -> float:
        if not self._tracks:
            return self.config.min_gate_px
        radii = sorted(track.r for track in self._tracks)
        return self._gate(radii[len(radii) // 2])

    def _gate(self, radius: float) -> float:
        return float(min(self.config.max_gate_px,
                         max(self.config.min_gate_px,
                             self.config.gate_radius_mult * radius)))

    def _pairs(
        self,
        observations: Sequence[Observation],
        steps: dict[int, float],
        shift: tuple[float, float],
    ) -> list[tuple[float, int, int]]:
        """All admissible (cost, track_id, observation_index) triples."""
        pairs: list[tuple[float, int, int]] = []
        for track in self._tracks:
            predicted_x, predicted_y = track.predict(steps.get(track.track_id, 1.0))
            predicted_x += shift[0]
            predicted_y += shift[1]
            gate = self._gate(track.r)

            for obs_index, observation in enumerate(observations):
                ratio = observation.r / track.r if track.r > 0 else 1.0
                if ratio > self.config.radius_ratio_max or ratio < 1.0 / self.config.radius_ratio_max:
                    continue
                distance = math.hypot(observation.cx - predicted_x, observation.cy - predicted_y)
                if distance > gate:
                    continue
                pairs.append((distance, track.track_id, obs_index))

        pairs.sort()
        return pairs

    def _assign(
        self,
        observations: Sequence[Observation],
        steps: dict[int, float],
        shift: tuple[float, float],
    ) -> tuple[dict[int, int], list[int], list[int]]:
        pairs = self._pairs(observations, steps, shift)
        assignments: dict[int, int] = {}
        used_observations: set[int] = set()

        for _, track_id, obs_index in pairs:
            if track_id in assignments or obs_index in used_observations:
                continue
            assignments[track_id] = obs_index
            used_observations.add(obs_index)

        unmatched_tracks = [track.track_id for track in self._tracks if track.track_id not in assignments]
        unmatched_obs = [index for index in range(len(observations)) if index not in used_observations]
        return assignments, unmatched_tracks, unmatched_obs

    def _estimate_shift(
        self,
        observations: Sequence[Observation],
        steps: dict[int, float],
        region_shift: tuple[float, float] | None,
    ) -> tuple[tuple[float, float], tuple[float, float]]:
        """Pick the translation that explains the most matches.

        A supplied ``region_shift`` (the caller knows the capture region moved) is used
        as-is. Otherwise the shift is estimated from the observation/prediction pairs, so
        a small camera or region change does not break identities.
        """
        if region_shift is not None:
            shift = (float(region_shift[0]), float(region_shift[1]))
            return shift, shift

        if not self.config.enable_region_shift or not self._tracks or not observations:
            return (0.0, 0.0), (0.0, 0.0)

        baseline, _, _ = self._assign(observations, steps, (0.0, 0.0))
        baseline_matches = len(baseline)
        best_shift = (0.0, 0.0)
        best_matches = baseline_matches

        candidates: set[tuple[float, float]] = set()
        for track in self._tracks:
            predicted_x, predicted_y = track.predict(steps.get(track.track_id, 1.0))
            for observation in observations:
                dx = observation.cx - predicted_x
                dy = observation.cy - predicted_y
                if math.hypot(dx, dy) <= self.config.region_shift_search_px:
                    candidates.add((round(dx, 1), round(dy, 1)))

        for candidate in candidates:
            if math.hypot(*candidate) < self.config.region_shift_min_px:
                continue
            assignments, _, _ = self._assign(observations, steps, candidate)
            matches = len(assignments)
            if matches > best_matches or (
                    matches == best_matches
                    and math.hypot(*candidate) < math.hypot(*best_shift)):
                best_matches = matches
                best_shift = candidate

        if best_matches <= baseline_matches:
            return (0.0, 0.0), (0.0, 0.0)
        return best_shift, best_shift

    def _apply_observation(self, track: _TrackState, observation: Observation, steps: float) -> None:
        config = self.config
        measured_vx = (observation.cx - track.cx) / max(steps, 1.0)
        measured_vy = (observation.cy - track.cy) / max(steps, 1.0)

        track.vx = (1.0 - config.velocity_smoothing) * track.vx + config.velocity_smoothing * measured_vx
        track.vy = (1.0 - config.velocity_smoothing) * track.vy + config.velocity_smoothing * measured_vy

        track.cx = observation.cx
        track.cy = observation.cy
        track.r = 0.5 * track.r + 0.5 * observation.r
        track.confidence = (
            (1.0 - config.confidence_smoothing) * track.confidence
            + config.confidence_smoothing * observation.confidence)
        if observation.colour_family != "unknown":
            track.colour_family = observation.colour_family

        track.hits += 1
        track.misses = 0
        track.last_frame = self._frame
        track.observed = True

        if track.state == STATE_TENTATIVE and track.hits >= config.min_hits_active:
            track.state = STATE_ACTIVE
        elif track.state == STATE_LOST:
            track.state = STATE_ACTIVE

    def _age_missed(self, track: _TrackState) -> bool:
        """Handle a track with no observation this frame. Returns True when removed."""
        config = self.config
        track.misses += 1
        track.observed = False

        if track.state == STATE_TENTATIVE:
            if track.misses > config.max_misses_tentative:
                # A one-frame blip must not linger as a phantom id.
                self._tracks.remove(track)
                return True
            return False

        if track.state == STATE_ACTIVE and track.misses > config.max_misses_before_lost:
            track.state = STATE_LOST

        if track.state == STATE_LOST and track.misses > config.max_misses_lost:
            self._tracks.remove(track)
            return True

        return False

    def _spawn(self, observation: Observation) -> None:
        track = _TrackState(
            track_id=self._next_id,
            cx=observation.cx,
            cy=observation.cy,
            r=observation.r,
            confidence=observation.confidence,
            colour_family=observation.colour_family,
            state=STATE_TENTATIVE,
            hits=1,
            misses=0,
            first_frame=self._frame,
            last_frame=self._frame,
            observed=True,
        )
        self._next_id += 1
        self._tracks.append(track)

    def _snapshot(self, track: _TrackState, observed: bool) -> BallTrack:
        if observed:
            cx, cy = track.cx, track.cy
        else:
            steps = max(1.0, float(self._frame - track.last_frame)) if self._frame >= 0 else 1.0
            cx, cy = track.predict(steps)

        return BallTrack(
            track_id=track.track_id,
            cx=cx,
            cy=cy,
            r=track.r,
            state=track.state,
            confidence=track.confidence,
            colour_family=track.colour_family,
            hits=track.hits,
            misses=track.misses,
            age=max(1, self._frame - track.first_frame + 1),
            observed=observed,
            vx=track.vx,
            vy=track.vy,
        )


def _now_iso() -> str:
    return _dt.datetime.now(_dt.timezone.utc).isoformat(timespec="milliseconds")


# --------------------------------------------------------------------------- #
# Batch helpers (used by the CLI and by the tests)
# --------------------------------------------------------------------------- #
def track_detections(
    detections: Sequence[Any],
    config: TrackerConfig | None = None,
) -> list[TrackingResult]:
    """Track a whole sequence of detection payloads, one result per frame."""
    tracker = BallTracker(config)
    return [tracker.update(payload, frame_index=index) for index, payload in enumerate(detections)]


def track_frames(
    frame_paths: Sequence[str | Path],
    detection_config: Any = None,
    tracker_config: TrackerConfig | None = None,
) -> tuple[list[TrackingResult], list[dict[str, Any]]]:
    """Detect and track a directory of frames; returns (tracking results, detections)."""
    import ball_detection as _detect  # local import keeps tracking usable on its own

    tracker = BallTracker(tracker_config)
    results: list[TrackingResult] = []
    detections: list[dict[str, Any]] = []

    for index, path in enumerate(frame_paths):
        image = _detect.cv2.imread(str(path), _detect.cv2.IMREAD_COLOR)
        if image is None:
            payload = _detect.BallDetectionResult(
                status=_detect.STATUS_INVALID_INPUT,
                error=f"could not read image: {path}",
                diagnostics={"reason": f"could not read image: {path}"},
            ).to_dict()
        else:
            payload = _detect.detect_balls(image, detection_config).to_dict()

        detections.append(payload)
        results.append(tracker.update(payload, frame_index=index))

    return results, detections


# --------------------------------------------------------------------------- #
# CLI
# --------------------------------------------------------------------------- #
def _load_config(path: str | None) -> TrackerConfig:
    if not path:
        return TrackerConfig()
    data = json.loads(Path(path).read_text(encoding="utf-8"))
    if not isinstance(data, dict):
        raise ValueError("the config file must contain a JSON object")
    return TrackerConfig.from_dict(data)


def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Track pool balls across a sequence of ball detections.")
    source = parser.add_mutually_exclusive_group(required=True)
    source.add_argument("--detections", nargs="+",
                        help="ball-detection JSON payloads, oldest first")
    source.add_argument("--frames", nargs="+", help="frames to detect and track, oldest first")
    parser.add_argument("--json", help="write the tracking results here (default: stdout)")
    parser.add_argument("--config", help="JSON tracker config override")
    parser.add_argument("--min-hits", type=int, help="override min_hits_active")
    parser.add_argument("--quiet", action="store_true", help="do not print a summary")
    args = parser.parse_args(argv)

    try:
        config = _load_config(args.config)
        if args.min_hits is not None:
            config = replace(config, min_hits_active=args.min_hits)
    except (OSError, ValueError) as exc:
        print(f"config error: {exc}", file=sys.stderr)
        return EXIT_CODES[STATUS_INVALID_INPUT]

    payloads: list[Any] = []
    if args.detections:
        try:
            payloads = [Path(path).read_text(encoding="utf-8") for path in args.detections]
        except OSError as exc:
            print(f"could not read a detection payload: {exc}", file=sys.stderr)
            return EXIT_CODES[STATUS_INVALID_INPUT]

    if args.frames:
        results, detections = track_frames(args.frames, tracker_config=config)
    else:
        tracker = BallTracker(config)
        results = [tracker.update(payload, frame_index=index) for index, payload in enumerate(payloads)]
        detections = []

    output = {
        "frames": [result.to_dict() for result in results],
        "final": results[-1].to_dict() if results else None,
        "detections": detections,
    }

    text = json.dumps(output, indent=2)
    if args.json:
        Path(args.json).write_text(text, encoding="utf-8")
    elif not args.quiet:
        print(text)

    if not results:
        print("no frames were processed", file=sys.stderr)
        return EXIT_CODES[STATUS_INVALID_INPUT]

    final = results[-1]
    if not args.quiet:
        counts = final.to_dict()["counts"]
        print(f"{final.status}: {counts['active']} active, {counts['tentative']} tentative, "
              f"{counts['lost']} lost")

    return EXIT_CODES[final.status]


if __name__ == "__main__":
    raise SystemExit(main())
