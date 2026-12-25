"""Synthetic pool-table frames shared by the ball detection/tracking tests.

No real screenshots are used anywhere: every fixture is drawn deterministically so the
tests measure the detector rather than the availability of game footage.
"""

from __future__ import annotations

import cv2
import numpy as np

DEFAULT_CLOTH = (60, 140, 30)      # teal, BGR
DEFAULT_RAIL = (70, 45, 25)        # brown rail, a little darker than the cloth
DEFAULT_BACKGROUND = (25, 25, 28)

#: The frozen detector's measured ball-radius / table-long-side ratio.
BALL_RADIUS_RATIO = 0.0148

BALL_COLOURS = {
    "white": (250, 250, 250),
    "black": (20, 20, 20),
    "red": (30, 30, 210),
    "orange": (30, 110, 220),
    "yellow": (40, 210, 220),
    "green": (40, 170, 40),
    "blue": (200, 90, 40),
    "purple": (170, 40, 140),
}


def cloth_bounds(size: tuple[int, int]) -> tuple[int, int, int, int]:
    """Playable rectangle inside a frame of ``size`` (height, width)."""
    height, width = size
    x0 = int(round(width * 0.08))
    y0 = int(round(height * 0.10))
    x1 = int(round(width * 0.92))
    y1 = int(round(height * 0.90))
    return x0, y0, x1, y1


def ball_radius(size: tuple[int, int]) -> int:
    x0, _, x1, y1 = cloth_bounds(size)
    _, y0, _, _ = cloth_bounds(size)
    return max(3, int(round(BALL_RADIUS_RATIO * max(x1 - x0, y1 - y0))))


def rack_centres(size: tuple[int, int], rows: int = 5) -> list[tuple[int, int]]:
    """A triangular rack of ``rows`` rows (15 balls when rows == 5)."""
    x0, y0, x1, y1 = cloth_bounds(size)
    radius = ball_radius(size)
    origin_x = x0 + int(0.30 * (x1 - x0))
    origin_y = y0 + int(0.50 * (y1 - y0))
    step = 1.8 * radius
    centres: list[tuple[int, int]] = []
    for row in range(rows):
        for index in range(row + 1):
            centres.append((
                int(origin_x + row * step),
                int(origin_y + (index - row / 2.0) * step),
            ))
    return centres


def render_pool_frame(
    colours,
    *,
    size: tuple[int, int] = (480, 640),
    cloth=DEFAULT_CLOTH,
    rail=DEFAULT_RAIL,
    light: float = 1.0,
    noise: float = 2.0,
    seed: int = 0,
    spacing: float = 4.0,
    centres=None,
    rack: bool = False,
    draw_rail: bool = True,
    pocket_discs: bool = True,
    highlight: bool = True,
):
    """Draw a cloth rectangle with balls.

    ``colours`` is a sequence of BGR tuples; positions default to a centred row spaced
    ``spacing`` ball radii apart, or a rack when ``rack`` is set, or explicit ``centres``.

    Returns ``(image, truth)`` with ``truth`` a list of ``(cx, cy, r, colour)``.
    """
    height, width = size
    image = np.zeros((height, width, 3), np.uint8)
    image[:] = DEFAULT_BACKGROUND

    x0, y0, x1, y1 = cloth_bounds(size)
    radius = ball_radius(size)

    if draw_rail:
        cv2.rectangle(image, (x0 - 8, y0 - 8), (x1 + 8, y1 + 8), rail, -1)

    cv2.rectangle(image, (x0, y0), (x1, y1), cloth, -1)

    if pocket_discs:
        pocket_radius = max(5, int(radius * 1.6))
        for corner in ((x0, y0), (x1, y0), (x0, y1), (x1, y1)):
            cv2.circle(image, (int(corner[0]), int(corner[1])), pocket_radius, (18, 18, 18), -1)

    if centres is None:
        if rack:
            centres = rack_centres(size, rows=max(1, int(round((-1 + (1 + 8 * len(colours)) ** 0.5) / 2))))
        else:
            start_x = x0 + int(0.45 * (x1 - x0))
            middle_y = y0 + int(0.5 * (y1 - y0))
            centres = [(int(start_x + index * spacing * radius), middle_y)
                       for index in range(len(colours))]

    truth = []
    for (cx, cy), colour in zip(centres, colours):
        cv2.circle(image, (int(cx), int(cy)), radius, colour, -1, cv2.LINE_AA)
        if highlight:
            highlight_offset = max(1, int(radius * 0.3))
            highlight_radius = max(1, int(radius * 0.25))
            cv2.circle(
                image,
                (int(cx - highlight_offset), int(cy - highlight_offset * 1.15)),
                highlight_radius,
                (250, 250, 250),
                -1,
                cv2.LINE_AA,
            )
        truth.append((int(cx), int(cy), radius, colour))

    scaled = np.clip(image.astype(np.float32) * light, 0, 255)
    if noise:
        rng = np.random.default_rng(seed)
        scaled = scaled + rng.normal(0.0, noise, scaled.shape)
    return np.clip(scaled, 0, 255).astype(np.uint8), truth


def move(truth, dx: float = 0.0, dy: float = 0.0):
    """Shift a truth list (used to build simple motion sequences)."""
    return [(cx + dx, cy + dy, r, colour) for cx, cy, r, colour in truth]


def nearest_error(balls, truth) -> float:
    """Largest distance from a truth ball to the closest detected centre."""
    if not truth:
        return 0.0
    detections = [(ball.cx, ball.cy) for ball in balls]
    if not detections:
        return float("inf")
    return max(
        min(float(np.hypot(cx - dx, cy - dy)) for dx, dy in detections)
        for cx, cy, _, _ in truth
    )
