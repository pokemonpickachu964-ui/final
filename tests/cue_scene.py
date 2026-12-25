"""Synthetic cue-stick and cue-ball fixtures for the cue-detection tests.

Built on :mod:`tests.ball_scene` (same cloth, rail, pockets, noise and lighting model) with a
tapered cue stick drawn over the table. Nothing here is real footage: the point is that the
detector is measured against known geometry, not against the availability of screenshots.

Stick convention (image coordinates, y grows down):

* ``angle`` is the direction of the stick's axis in degrees, ``0`` = pointing right (east),
  increasing clockwise on screen.
* the stick's **tip** sits at ``cue_centre - u * (radius + gap_radii * radius)``, so the cue ball
  lies in front of the tip along ``+u`` and the stick extends backwards along ``-u``.
* ``length_radii`` is the full stick length, ``width_radii`` its thickness, both in ball radii.
"""

from __future__ import annotations

import math

import cv2
import numpy as np

from ball_scene import DEFAULT_CLOTH, DEFAULT_RAIL, ball_radius, cloth_bounds, render_pool_frame

#: Cue-ball appearances used by the tests: the cue ball is not assumed to be pure white.
CUE_BALL_COLOURS = {
    "white": (250, 250, 250),
    "dim_white": (208, 206, 200),
    "warm_white": (228, 238, 252),
    "chalky": (214, 236, 240),
    "ivory": (206, 232, 246),
}

#: Stick finishes. All are plain linen-like colours; none is pure black or pure white.
STICK_COLOURS = {
    "maple": (96, 158, 208),
    "dark_maple": (60, 96, 132),
    "pale": (150, 196, 228),
    "black": (34, 34, 36),
    "carbon": (58, 56, 54),
}

DEFAULT_STICK = {
    "angle": 25.0,
    "length_radii": 16.0,
    "gap_radii": 0.7,
    "width_radii": 0.45,
    "colour": STICK_COLOURS["maple"],
    "tip_radii": 0.9,
    "tip_colour": (22, 22, 24),
}


def stick_geometry(
    cue_centre: tuple[float, float],
    radius: float,
    *,
    angle: float = 25.0,
    length_radii: float = 16.0,
    gap_radii: float = 0.7,
    width_radii: float = 0.45,
    tip_radii: float = 0.9,
    **_ignored,
) -> dict:
    """Endpoints and thickness of a stick aimed at ``cue_centre``."""
    direction = (math.cos(math.radians(angle)), math.sin(math.radians(angle)))
    gap = max(0.0, float(gap_radii)) * radius
    tip_distance = radius + gap
    tip = (cue_centre[0] - direction[0] * tip_distance, cue_centre[1] - direction[1] * tip_distance)
    length = float(length_radii) * radius
    butt = (tip[0] - direction[0] * length, tip[1] - direction[1] * length)

    return {
        "angle": float(angle) % 180.0,
        "tip": tip,
        "butt": butt,
        "length_px": length,
        "width_px": max(1.0, float(width_radii) * radius),
        "tip_px": max(0.0, float(tip_radii) * radius),
        "gap_px": gap,
    }


def draw_stick(image: np.ndarray, geometry: dict, *, colour, tip_radii: float = 0.9,
               tip_colour=(22, 22, 24), radius: float = 8.0) -> None:
    """Draws one stick (shaft + darker tip band) in place."""
    tip = (int(round(geometry["tip"][0])), int(round(geometry["tip"][1])))
    butt = (int(round(geometry["butt"][0])), int(round(geometry["butt"][1])))
    thickness = max(1, int(round(geometry["width_px"])))

    cv2.line(image, tip, butt, colour, thickness, cv2.LINE_AA)

    tip_length = max(1.0, float(tip_radii) * radius)
    total = max(1.0, geometry["length_px"])
    ratio = min(1.0, tip_length / total)
    tip_end = (
        int(round(tip[0] + (butt[0] - tip[0]) * ratio)),
        int(round(tip[1] + (butt[1] - tip[1]) * ratio)),
    )
    cv2.line(image, tip, tip_end, tip_colour, thickness, cv2.LINE_AA)


def render_cue_frame(
    colours,
    *,
    size: tuple[int, int] = (480, 640),
    cue_index: int = 0,
    centres=None,
    spacing: float = 6.0,
    stick: dict | None = None,
    extra_sticks=None,
    occluders=(),
    occluder_radii: float = 1.0,
    cloth=DEFAULT_CLOTH,
    rail=DEFAULT_RAIL,
    light: float = 1.0,
    noise: float = 2.0,
    seed: int = 0,
    highlight: bool = True,
    draw_rail: bool = True,
):
    """Draws a table, balls and (optionally) one or more cue sticks.

    ``stick`` is a dict of the :data:`DEFAULT_STICK` keys, or ``None`` for "no stick visible".
    ``extra_sticks`` is a list of further sticks (used for ambiguous scenes).
    ``occluders`` is a list of ``(x, y)`` points covered by cloth-coloured discs after drawing,
    i.e. something in front of the stick.

    Returns ``(image, truth)`` where ``truth`` is
    ``{"balls": [(cx, cy, r, colour), ...], "cue": {...} | None, "sticks": [...]}``.
    """
    base, balls = render_pool_frame(
        colours,
        size=size,
        cloth=cloth,
        rail=rail,
        noise=0.0,
        seed=seed,
        spacing=spacing,
        centres=centres,
        highlight=highlight,
        draw_rail=draw_rail,
    )

    radius = float(ball_radius(size))
    height, width = base.shape[:2]
    cue_truth = None
    stick_truth: list[dict] = []

    if stick is not None and 0 <= cue_index < len(balls):
        cue_centre = (float(balls[cue_index][0]), float(balls[cue_index][1]))
        settings = dict(DEFAULT_STICK)
        settings.update(stick)
        geometry = stick_geometry(cue_centre, radius, **settings)
        draw_stick(
            base,
            geometry,
            colour=settings["colour"],
            tip_radii=settings.get("tip_radii", 0.9),
            tip_colour=settings.get("tip_colour", (22, 22, 24)),
            radius=radius,
        )
        cue_truth = dict(geometry)
        cue_truth["cue_centre"] = cue_centre
        cue_truth["cue_index"] = cue_index
        stick_truth.append(geometry)

    for index, extra in enumerate(extra_sticks or ()):
        anchor = extra.get("anchor", (width * 0.3, height * 0.7))
        settings = dict(DEFAULT_STICK)
        settings.update(extra)
        geometry = stick_geometry(tuple(anchor), radius, **settings)
        draw_stick(
            base,
            geometry,
            colour=settings["colour"],
            tip_radii=settings.get("tip_radii", 0.9),
            tip_colour=settings.get("tip_colour", (22, 22, 24)),
            radius=radius,
        )
        stick_truth.append(geometry)

    occluder_px = max(2, int(round(occluder_radii * radius)))
    for point in occluders or ():
        cv2.circle(base, (int(round(point[0])), int(round(point[1]))), occluder_px, cloth, -1,
                   cv2.LINE_AA)

    scaled = np.clip(base.astype(np.float32) * light, 0, 255)
    if noise:
        rng = np.random.default_rng(seed + 977)
        scaled = scaled + rng.normal(0.0, float(noise), scaled.shape)

    image = np.clip(scaled, 0, 255).astype(np.uint8)
    truth = {"balls": balls, "cue": cue_truth, "sticks": stick_truth}
    return image, truth


def _point_segment_distance(point, first, second) -> float:
    px, py = point
    ax, ay = first
    bx, by = second
    dx, dy = bx - ax, by - ay
    length_sq = dx * dx + dy * dy
    if length_sq <= 0.0:
        return math.hypot(px - ax, py - ay)
    t = max(0.0, min(1.0, ((px - ax) * dx + (py - ay) * dy) / length_sq))
    return math.hypot(px - (ax + t * dx), py - (ay + t * dy))


def place_balls_clear_of_stick(
    angle_deg: float,
    *,
    size: tuple[int, int] = (480, 640),
    count: int = 3,
    cue_centre=None,
    clear_radii: float = 2.0,
    stick: dict | None = None,
) -> list[tuple[float, float]]:
    """Deterministic ball layout where no object ball touches the stick at ``angle_deg``.

    Angle sweeps need a table where the stick does not cross another ball, otherwise the ball
    detector sees one merged blob (stick + balls) and neither stage can be measured honestly.
    Positions come from a fixed lattice, ordered by distance from the cue ball, and every ball is
    at least ``clear_radii`` radii away from the stick's axis. The first position is the cue ball.
    """
    height, width = size
    radius = float(ball_radius(size))
    left, top, right, bottom = cloth_bounds(size)
    margin = 3.0 * radius

    cue = (float(cue_centre[0]), float(cue_centre[1])) if cue_centre else (
        (left + right) / 2.0 - 0.22 * (right - left), (top + bottom) / 2.0)

    settings = dict(DEFAULT_STICK)
    settings.update(stick or {})
    settings["angle"] = float(angle_deg)
    geometry = stick_geometry(cue, radius, **settings)
    tip = geometry["tip"]
    butt = geometry["butt"]

    step = 2.6 * radius
    lattice: list[tuple[float, float]] = []
    y = top + margin
    while y <= bottom - margin:
        x = left + margin
        while x <= right - margin:
            lattice.append((float(x), float(y)))
            x += step
        y += step

    lattice.sort(key=lambda item: (-math.hypot(item[0] - cue[0], item[1] - cue[1]), item[1], item[0]))

    chosen: list[tuple[float, float]] = [cue]
    for point in lattice:
        if len(chosen) > count:
            break
        if any(math.hypot(point[0] - other[0], point[1] - other[1]) < 2.4 * radius
               for other in chosen):
            continue
        if _point_segment_distance(point, tip, butt) < (1.0 + clear_radii) * radius:
            continue
        chosen.append(point)

    if len(chosen) <= count:
        raise ValueError(f"could not place {count} objects clear of the stick at {angle_deg}")

    return chosen


def along_stick(geometry: dict, fraction: float) -> tuple[float, float]:
    """A point ``fraction`` of the way from the tip to the butt (0 = tip, 1 = butt)."""
    tip = geometry["tip"]
    butt = geometry["butt"]
    return (tip[0] + (butt[0] - tip[0]) * fraction, tip[1] + (butt[1] - tip[1]) * fraction)


def angle_error(expected_deg: float, measured_deg: float) -> float:
    """Smallest absolute difference between two undirected orientations, in degrees."""
    delta = abs((expected_deg % 180.0) - (measured_deg % 180.0))
    return min(delta, 180.0 - delta)


def endpoint_error(measured, expected) -> float:
    """Largest distance between two endpoint pairs after matching the closest pairings."""
    (ax, ay), (bx, by) = measured
    (cx, cy), (dx, dy) = expected
    straight = max(math.hypot(ax - cx, ay - cy), math.hypot(bx - dx, by - dy))
    swapped = max(math.hypot(ax - dx, ay - dy), math.hypot(bx - cx, by - cy))
    return min(straight, swapped)


def cloth_rect(size: tuple[int, int]) -> tuple[int, int, int, int]:
    """Re-exported for readability in the tests."""
    return cloth_bounds(size)
