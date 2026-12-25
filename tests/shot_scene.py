"""Synthetic observation sequences for shot-event tests.

The detector in :mod:`shot_events` never looks at an image, so its fixtures are observation
sequences rather than rendered frames: a list of *tracking payloads* in exactly the shape
:meth:`ball_tracking.TrackingResult.to_dict` produces, optionally paired with cue payloads in the
shape :meth:`cue_detection.CueDetectionResult.as_dict` produces.

Everything here is deterministic: the same seed and the same arguments give the same sequence, so
a test that fails can be reproduced by hand.

Scenarios provided:

========================  ============================================================
``stationary``            no ball moves at all
``small_jitter``          capture noise below the motion threshold, per ball
``camera_jitter``         every ball displaced by one shared offset (capture shaking)
``camera_pan``            a slow shared drift of the whole scene
``sudden_break``          nothing, then every struck ball moves at once
``gradual``               velocities ramp up slowly over many frames
``single_ball``           exactly one ball starts moving
``id_swap``               two track ids exchange their balls
``with_dropped_frames``   frames removed, leaving gaps in ``frame_index``
``with_track_loss``       a track reported as lost (predicted) instead of measured
``with_failures``         frames whose tracking failed
========================  ============================================================

Distances are in pixels with a ball radius of :data:`RADIUS`; the detector works in ball radii, so
``speed / RADIUS`` is the number that matters when reading a threshold.
"""

from __future__ import annotations

import datetime as _dt
import math
import random
from typing import Any, Callable, Iterable, Sequence

RADIUS = 9.0

#: A small rack: eight balls, comfortably apart (the closest pair is 20 px = 2.2 radii).
RACK: dict[int, tuple[float, float]] = {
    1: (120.0, 110.0),
    2: (170.0, 110.0),
    3: (220.0, 110.0),
    4: (145.0, 150.0),
    5: (195.0, 150.0),
    6: (245.0, 150.0),
    7: (170.0, 190.0),
    8: (220.0, 190.0),
}

#: The cue ball, tracked like every other ball.
CUE_BALL_ID = 1

COLOUR_FAMILIES: dict[int, str] = {
    1: "white",
    2: "yellow",
    3: "blue",
    4: "red",
    5: "purple",
    6: "orange",
    7: "green",
    8: "maroon",
}

#: Per-step velocities (px) of a break. Every ball moves well above one radius per frame.
BREAK_VELOCITIES: dict[int, tuple[float, float]] = {
    1: (16.0, -3.0),
    2: (-13.0, 6.0),
    3: (11.0, 12.0),
    4: (-17.0, -7.0),
    5: (9.0, -14.0),
    6: (15.0, -2.0),
    7: (-8.0, -12.0),
    8: (5.0, 16.0),
}

_START = _dt.datetime(2026, 12, 25, 12, 0, 0, tzinfo=_dt.timezone.utc)
_TIME_STEP = 0.1  # 10 frames per second


def timestamp(index: int, *, start: _dt.datetime = _START, step: float = _TIME_STEP) -> str:
    """The ISO timestamp of frame ``index``."""
    moment = start + _dt.timedelta(seconds=step * index)
    return moment.isoformat(timespec="milliseconds")


def track_entry(
    track_id: int,
    centre: tuple[float, float],
    *,
    radius: float = RADIUS,
    state: str = "active",
    observed: bool = True,
    confidence: float = 0.9,
    colour_family: str | None = None,
    velocity: tuple[float, float] = (0.0, 0.0),
) -> dict[str, Any]:
    """One track in the tracker's payload shape."""
    return {
        "track_id": track_id,
        "cx": round(float(centre[0]), 2),
        "cy": round(float(centre[1]), 2),
        "r": round(float(radius), 2),
        "state": state,
        "confidence": confidence,
        "colour_family": colour_family or COLOUR_FAMILIES.get(track_id, "unknown"),
        "hits": 6 if observed else 4,
        "misses": 0 if observed else 1,
        "age": 8,
        "observed": bool(observed),
        "velocity": [float(velocity[0]), float(velocity[1])],
    }


def frame_payload(
    index: int,
    positions: dict[int, tuple[float, float]],
    *,
    radius: float = RADIUS,
    status: str = "tracked",
    cue: dict[str, Any] | None = None,
    lost: Iterable[int] = (),
    timestamp_text: str | None = None,
    velocity: dict[int, tuple[float, float]] | None = None,
    tracked_cue_ball: bool = True,
) -> dict[str, Any]:
    """One frame payload: a tracking result, plus an optional cue result."""
    lost_set = set(lost)
    velocities = velocity or {}
    tracks = [
        track_entry(
            track_id,
            centre,
            radius=radius,
            state="lost" if track_id in lost_set else "active",
            observed=track_id not in lost_set,
            velocity=velocities.get(track_id, (0.0, 0.0)),
        )
        for track_id, centre in sorted(positions.items())
    ]
    payload: dict[str, Any] = {
        "status": status,
        "frame_index": index,
        "timestamp": timestamp_text or timestamp(index),
        "tracks": tracks,
        "counts": {
            "tracks": len(tracks),
            "active": sum(1 for entry in tracks if entry["state"] == "active"),
            "tentative": 0,
            "lost": sum(1 for entry in tracks if entry["state"] == "lost"),
            "matched": len(tracks),
            "new": 0,
            "removed": 0,
        },
        "region_shift": [0.0, 0.0],
        "diagnostics": {"cue_ball_tracked": bool(tracked_cue_ball)},
    }
    if cue is not None:
        payload["cue"] = cue
    return payload


def cue_payload(
    *,
    status: str = "cue_detected",
    stick_present: bool = True,
    stick_confidence: float = 0.78,
    orientation_deg: float = 15.0,
    cue_ball: tuple[float, float, float] | None = None,
    association: str = "tip_at_ball",
) -> dict[str, Any]:
    """A cue-detection payload in the detector's shape."""
    ball = cue_ball or (RACK[CUE_BALL_ID][0], RACK[CUE_BALL_ID][1], RADIUS)
    stick = None
    if stick_present:
        stick = {
            "endpoints": [[ball[0] + RADIUS + 2.0, ball[1] + 1.0], [ball[0] + 120.0, ball[1] + 30.0]],
            "orientation_deg": orientation_deg,
            "length_px": 130.0,
            "width_px": 4.0,
            "confidence": stick_confidence,
            "visible_fraction": 0.9,
            "tip": [ball[0] + RADIUS + 2.0, ball[1] + 1.0],
            "butt": [ball[0] + 120.0, ball[1] + 30.0],
            "offset_from_cue_px": 2.0,
            "truncated": False,
            "classification": "stick_geometry",
        }
    return {
        "status": status,
        "found": bool(stick_present),
        "cue_ball_status": "detected",
        "stick_status": "detected" if stick_present else "not_found",
        "association": association if stick_present else "none",
        "cue_ball": {
            "cx": ball[0],
            "cy": ball[1],
            "r": ball[2],
            "confidence": 0.81,
            "colour_family": "white",
            "classification": "cue_ball_candidate",
        },
        "runner_up": None,
        "stick": stick,
        "ball_status": "balls_found",
        "ball_count": len(RACK),
        "boundary": [[0.0, 0.0], [320.0, 0.0], [320.0, 240.0], [0.0, 240.0]],
        "table_status": "table_found",
        "table_confidence": 0.9,
        "expected_radius": RADIUS,
        "captured_at": timestamp(0),
        "processed_at": timestamp(0),
        "diagnostics": {"cue_reason": "clear winner", "stick_reason": "fitted"},
        "error": None,
    }


# --------------------------------------------------------------------------- #
# Trajectories
# --------------------------------------------------------------------------- #
PositionsFn = Callable[[int], dict[int, tuple[float, float]]]
FlagsFn = Callable[[int], set[int]]


def _advance(positions: dict[int, tuple[float, float]],
             velocities: dict[int, tuple[float, float]]) -> dict[int, tuple[float, float]]:
    moved = dict(positions)
    for track_id, (vx, vy) in velocities.items():
        if track_id in moved:
            x, y = moved[track_id]
            moved[track_id] = (x + vx, y + vy)
    return moved


def build(
    count: int,
    positions_fn: PositionsFn,
    *,
    flags_fn: FlagsFn | None = None,
    status_fn: Callable[[int], str] | None = None,
    cue_fn: Callable[[int], dict[str, Any] | None] | None = None,
    radius: float = RADIUS,
    index_offset: int = 0,
) -> list[dict[str, Any]]:
    """Build ``count`` frames from a per-frame trajectory."""
    frames: list[dict[str, Any]] = []
    for step in range(count):
        index = index_offset + step
        status = status_fn(index) if status_fn else "tracked"
        cue = cue_fn(index) if cue_fn else None
        frames.append(frame_payload(
            index,
            positions_fn(index),
            radius=radius,
            status=status,
            cue=cue,
            lost=flags_fn(index) if flags_fn else (),
        ))
    return frames


def stationary(count: int = 8) -> list[dict[str, Any]]:
    """Nothing moves."""
    return build(count, lambda _index: dict(RACK))


def small_jitter(count: int = 8, *, amplitude: float = 2.0,
                 seed: int = 7) -> list[dict[str, Any]]:
    """Independent per-ball noise well below the motion threshold."""
    rng = random.Random(seed)

    def positions(index: int) -> dict[int, tuple[float, float]]:
        return {track_id: (x + rng.uniform(-amplitude, amplitude),
                           y + rng.uniform(-amplitude, amplitude))
                for track_id, (x, y) in RACK.items()}

    return build(count, positions)


def camera_jitter(count: int = 8, *, amplitude: float = 10.0,
                  seed: int = 11) -> list[dict[str, Any]]:
    """One shared offset per frame: the capture shakes, the balls do not move."""
    rng = random.Random(seed)
    offsets = [(rng.uniform(-amplitude, amplitude), rng.uniform(-amplitude, amplitude))
               for _ in range(count)]

    def positions(index: int) -> dict[int, tuple[float, float]]:
        dx, dy = offsets[min(index, len(offsets) - 1)]
        return {track_id: (x + dx, y + dy) for track_id, (x, y) in RACK.items()}

    return build(count, positions)


def camera_pan(count: int = 10, *, per_step: float = 8.0) -> list[dict[str, Any]]:
    """A slow shared drift of the whole scene."""

    def positions(index: int) -> dict[int, tuple[float, float]]:
        dx = per_step * index
        return {track_id: (x + dx, y) for track_id, (x, y) in RACK.items()}

    return build(count, positions)


def sudden_break(count: int = 12, *, onset: int = 4,
                 velocities: dict[int, tuple[float, float]] | None = None
                 ) -> list[dict[str, Any]]:
    """Quiet, then every struck ball starts moving in one step."""
    speeds = velocities or BREAK_VELOCITIES
    state = {"positions": dict(RACK), "index": -1}

    def positions(index: int) -> dict[int, tuple[float, float]]:
        if index < onset:
            state["positions"] = dict(RACK)
        else:
            if index - 1 < onset:
                state["positions"] = dict(RACK)
            state["positions"] = _advance(state["positions"], speeds)
        state["index"] = index
        return state["positions"]

    return build(count, positions)


def gradual(count: int = 16, *, start: int = 3, initial: float = 3.2,
            growth: float = 1.25) -> list[dict[str, Any]]:
    """Velocities ramp up from below the threshold, one step at a time.

    Each ball moves in its *own* direction, so this is not global motion: the balls really do move
    relative to each other, they just build up speed instead of starting at once.
    """
    state = {"positions": dict(RACK), "speed": 0.0}
    directions = {
        track_id: (math.cos(math.radians(23.0 * track_id)),
                   math.sin(math.radians(23.0 * track_id)))
        for track_id in RACK
    }

    def positions(index: int) -> dict[int, tuple[float, float]]:
        if index < start:
            state["positions"] = dict(RACK)
            state["speed"] = 0.0
        else:
            state["speed"] = initial if state["speed"] == 0.0 else state["speed"] * growth
            speeds = {track_id: (state["speed"] * dx, state["speed"] * dy)
                      for track_id, (dx, dy) in directions.items()}
            state["positions"] = _advance(state["positions"], speeds)
        return state["positions"]

    return build(count, positions)


def single_ball(count: int = 10, *, onset: int = 3, track_id: int = 5,
                speed: float = 12.0) -> list[dict[str, Any]]:
    """Exactly one ball starts moving quickly."""
    state = {"positions": dict(RACK)}

    def positions(index: int) -> dict[int, tuple[float, float]]:
        if index < onset:
            state["positions"] = dict(RACK)
        else:
            state["positions"] = _advance(state["positions"], {track_id: (speed, 0.0)})
        return state["positions"]

    return build(count, positions)


def single_step(count: int = 8, *, onset: int = 4, speed: float = 24.0
                ) -> list[dict[str, Any]]:
    """Every ball jumps once and then stays put: one frame of motion, not an episode."""
    state = {"positions": dict(RACK)}

    def positions(index: int) -> dict[int, tuple[float, float]]:
        if index < onset:
            state["positions"] = dict(RACK)
        elif index == onset:
            directions = {track_id: (math.cos(math.radians(31.0 * track_id)),
                                     math.sin(math.radians(31.0 * track_id)))
                          for track_id in RACK}
            state["positions"] = _advance(
                state["positions"],
                {track_id: (speed * dx, speed * dy) for track_id, (dx, dy) in directions.items()})
        return state["positions"]

    return build(count, positions)


def id_swap(count: int = 8, *, at: int = 3, first: int = 2, second: int = 3
            ) -> list[dict[str, Any]]:
    """Two track ids exchange their balls once, then stay still (a swap, not motion)."""

    def positions(index: int) -> dict[int, tuple[float, float]]:
        moved = dict(RACK)
        if index >= at:
            moved[first], moved[second] = RACK[second], RACK[first]
        return moved

    return build(count, positions)


def with_dropped_frames(frames: Sequence[dict[str, Any]],
                        indices: Iterable[int]) -> list[dict[str, Any]]:
    """Remove frames by their ``frame_index``; the surviving indices keep their gaps."""
    drop = set(indices)
    return [frame for frame in frames if frame["frame_index"] not in drop]


def with_track_loss(frames: Sequence[dict[str, Any]], track_ids: Iterable[int],
                    *, after: int) -> list[dict[str, Any]]:
    """Report the given tracks as lost (predicted) from ``after`` on."""
    lost = set(track_ids)
    result: list[dict[str, Any]] = []
    for frame in frames:
        frame = dict(frame)
        if frame["frame_index"] >= after:
            tracks = []
            for entry in frame["tracks"]:
                entry = dict(entry)
                if entry["track_id"] in lost:
                    entry["observed"] = False
                    entry["state"] = "lost"
                    entry["misses"] = 1
                    entry["hits"] = 5
                tracks.append(entry)
            frame["tracks"] = tracks
            counts = dict(frame["counts"])
            counts["active"] = sum(1 for entry in tracks if entry["state"] == "active")
            counts["lost"] = sum(1 for entry in tracks if entry["state"] == "lost")
            frame["counts"] = counts
        result.append(frame)
    return result


def with_failures(frames: Sequence[dict[str, Any]], indices: Iterable[int],
                  *, status: str = "detection_failed") -> list[dict[str, Any]]:
    """Replace the given frames with a tracking failure (no tracks are reported)."""
    broken = set(indices)
    result: list[dict[str, Any]] = []
    for frame in frames:
        if frame["frame_index"] in broken:
            result.append({
                "status": status,
                "frame_index": frame["frame_index"],
                "timestamp": frame["timestamp"],
                "tracks": [],
                "counts": {"tracks": 0, "active": 0, "tentative": 0, "lost": 0,
                           "matched": 0, "new": 0, "removed": 0},
                "region_shift": [0.0, 0.0],
                "diagnostics": {"reason": "the detector failed on this frame"},
            })
        else:
            result.append(frame)
    return result


def with_large_gap(frames: Sequence[dict[str, Any]], *, keep_before: int = 2,
                   skip: int = 6) -> list[dict[str, Any]]:
    """Remove a block of frames, leaving one gap larger than ``max_step``."""
    drop = set(range(keep_before, keep_before + skip))
    return [frame for frame in frames if frame["frame_index"] not in drop]


def with_cue(frames: Sequence[dict[str, Any]], cue_fn: Callable[[int], dict[str, Any] | None]
             ) -> list[dict[str, Any]]:
    """Attach cue payloads to frames by index."""
    result: list[dict[str, Any]] = []
    for frame in frames:
        frame = dict(frame)
        cue = cue_fn(frame["frame_index"])
        if cue is None:
            frame.pop("cue", None)
        else:
            frame["cue"] = cue
        result.append(frame)
    return result
