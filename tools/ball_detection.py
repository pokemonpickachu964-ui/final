"""Ball detection inside a detected table boundary.

This module is the second, independent component of the vision pipeline: capture
produces a frame, :mod:`table_detection` finds the playable surface, and this module
finds the balls **inside that surface**. It never touches a screen or an operating
system API, so it runs on synthetic frames in the unit tests.

Reuse, not duplication
----------------------
* The playable region comes from :func:`table_detection.detect_table_boundary`.
* Ball radius prior, colour-family classification and the low-contrast "ghost ball"
  rule come from the frozen detector (``tools/baseline_detector.py``, commit
  ``d3d254f``) which is imported read-only and never modified.

Detection is a union of independent cues - Hough circles (shape/edges), saturated
segmentation (colour), bright-object segmentation (white ball, stripes) and a dark
blob cue (black ball on dark felt) - so no assumption is made that a ball is solid,
white or evenly lit. Each candidate is scored, duplicates are merged, and every
surviving ball reports its centre, radius, confidence and colour *family*.

Classification status is deliberately limited: ``colour_family_only``. Ball numbers
are **not** recognised, and nothing here claims otherwise.

Failure vocabulary (a capture/processing failure is never "no balls"):

===================  ======  ============================================
status               exit    meaning
===================  ======  ============================================
``balls_found``      0       at least one ball survived scoring
``no_balls``         2       frame processed, no ball visible
``no_table``         4       playable region unknown, so nothing was searched
``invalid_input``    3       unreadable frame / bad config / frame too small
``processing_error`` 3       unexpected failure during processing
===================  ======  ============================================
"""

from __future__ import annotations

import argparse
import datetime as _dt
import json
import math
import sys
from dataclasses import dataclass, field, replace
from pathlib import Path
from typing import Any, Sequence

import cv2
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))

import baseline_detector as _frozen  # noqa: E402  (frozen, read-only)
import table_detection as _table  # noqa: E402

# --------------------------------------------------------------------------- #
# Status vocabulary - "no balls" is distinct from "no table" and from errors.
# --------------------------------------------------------------------------- #
STATUS_BALLS_FOUND = "balls_found"
STATUS_NO_BALLS = "no_balls"
STATUS_NO_TABLE = "no_table"
STATUS_INVALID_INPUT = "invalid_input"
STATUS_PROCESSING_ERROR = "processing_error"

EXIT_CODES = {
    STATUS_BALLS_FOUND: 0,
    STATUS_NO_BALLS: 2,
    STATUS_NO_TABLE: 4,
    STATUS_INVALID_INPUT: 3,
    STATUS_PROCESSING_ERROR: 3,
}

CLASSIFICATION_COLOUR_ONLY = "colour_family_only"

# Confidence weights: shape, size plausibility, edge/contrast, colour separation,
# and multi-cue agreement. They sum to 1.0.
CONFIDENCE_WEIGHTS = {
    "shape": 0.28,
    "size": 0.22,
    "contrast": 0.24,
    "colour": 0.14,
    "agreement": 0.12,
}


# --------------------------------------------------------------------------- #
# Configuration
# --------------------------------------------------------------------------- #
@dataclass(frozen=True)
class BallDetectionConfig:
    """All detection thresholds. Every value can be overridden from JSON."""

    table_config: _table.TableDetectionConfig | None = None

    # Size prior: frozen measured ratio of ball radius to the table's long side.
    radius_scale: float = 0.0148
    radius_tol_lo: float = 0.70
    radius_tol_hi: float = 1.35
    min_radius_px: float = 3.0
    max_radius_px: float = 90.0

    # Keep the search a little inside the cushion line so pocket jaws and rail
    # highlights cannot become balls. Fraction of the expected radius.
    cushion_margin_frac: float = 0.35

    # Hough circles: shape and edge cue.
    hough_dp: float = 1.2
    hough_param1: float = 110.0
    hough_param2: float = 22.0
    hough_min_dist_frac: float = 0.9
    hough_confidence: float = 0.55

    # Saturated-object cue (coloured solids and stripes).
    segmentation_sat_min: int = 70
    segmentation_val_min: int = 40

    # Bright low-saturation cue (white cue ball, stripe bands).
    bright_val_min: int = 195
    bright_sat_max: int = 70

    # Cloth suppression for the colour cues: a pixel is treated as "just cloth" only
    # when it is close to the cloth in hue, saturation *and* brightness. Without the
    # brightness band a ball that shares the cloth's hue (a green ball on teal felt)
    # would be suppressed along with the cloth.
    felt_val_tolerance: int = 28

    # Distance from the frame's own cloth colour below which a pixel counts as "cloth"
    # for the colour cues. Measured in the same HSV units as colour_distance_min.
    cloth_like_distance: float = 26.0

    # Dark cue (black eight-ball on dark cloth).
    dark_val_delta: int = 55

    # Shape gate for the segmentation cues.
    circularity_min: float = 0.60
    area_fill_lo: float = 0.45
    area_fill_hi: float = 1.60

    # Candidate validation.
    min_contrast: float = 12.0
    ghost_contrast_max: float = 14.0
    ghost_value_max: float = 130.0
    colour_distance_min: float = 22.0

    # Touching balls: when one blob covers several balls, peel it into circles.
    peel_enabled: bool = True
    peel_min_area_factor: float = 1.4
    peel_dedupe_frac: float = 1.1
    # A cue stick (or a table edge) is a long *thin* blob: peeling it would chop it into
    # ball-sized circles. Such blobs are skipped instead of peeled.
    thin_structure_aspect_min: float = 3.0
    thin_structure_width_frac: float = 2.0

    merge_distance_frac: float = 0.60
    merge_iou: float = 0.35
    min_confidence: float = 0.35
    max_balls: int = 16

    def to_dict(self) -> dict[str, Any]:
        table = self.table_config.to_dict() if self.table_config else None
        return {
            "table_config": table,
            "radius_scale": self.radius_scale,
            "radius_tol_lo": self.radius_tol_lo,
            "radius_tol_hi": self.radius_tol_hi,
            "min_radius_px": self.min_radius_px,
            "max_radius_px": self.max_radius_px,
            "cushion_margin_frac": self.cushion_margin_frac,
            "hough_dp": self.hough_dp,
            "hough_param1": self.hough_param1,
            "hough_param2": self.hough_param2,
            "hough_min_dist_frac": self.hough_min_dist_frac,
            "hough_confidence": self.hough_confidence,
            "segmentation_sat_min": self.segmentation_sat_min,
            "segmentation_val_min": self.segmentation_val_min,
            "bright_val_min": self.bright_val_min,
            "bright_sat_max": self.bright_sat_max,
            "felt_val_tolerance": self.felt_val_tolerance,
            "cloth_like_distance": self.cloth_like_distance,
            "dark_val_delta": self.dark_val_delta,
            "circularity_min": self.circularity_min,
            "area_fill_lo": self.area_fill_lo,
            "area_fill_hi": self.area_fill_hi,
            "min_contrast": self.min_contrast,
            "ghost_contrast_max": self.ghost_contrast_max,
            "ghost_value_max": self.ghost_value_max,
            "colour_distance_min": self.colour_distance_min,
            "peel_enabled": self.peel_enabled,
            "peel_min_area_factor": self.peel_min_area_factor,
            "peel_dedupe_frac": self.peel_dedupe_frac,
            "thin_structure_aspect_min": self.thin_structure_aspect_min,
            "thin_structure_width_frac": self.thin_structure_width_frac,
            "merge_distance_frac": self.merge_distance_frac,
            "merge_iou": self.merge_iou,
            "min_confidence": self.min_confidence,
            "max_balls": self.max_balls,
        }

    @classmethod
    def from_dict(cls, data: dict[str, Any] | None) -> "BallDetectionConfig":
        if not data:
            return cls()

        data = dict(data)
        table_data = data.pop("table_config", None)
        known = set(cls.__dataclass_fields__) - {"table_config"}
        unknown = set(data) - known
        if unknown:
            raise ValueError(f"unknown ball detection config keys: {sorted(unknown)}")

        table_config = None
        if table_data:
            table_config = (
                table_data
                if isinstance(table_data, _table.TableDetectionConfig)
                else _table.TableDetectionConfig.from_dict(table_data)
            )

        config = replace(cls(), **data) if data else cls()
        return replace(config, table_config=table_config) if table_config else config

    def __post_init__(self) -> None:
        if not (0.0 < self.min_confidence <= 1.0):
            raise ValueError("min_confidence must be in (0, 1]")
        if self.radius_scale <= 0.0:
            raise ValueError("radius_scale must be positive")
        if not (0.0 < self.radius_tol_lo < self.radius_tol_hi):
            raise ValueError("radius_tol_lo must be positive and below radius_tol_hi")
        if self.min_radius_px < 1.0:
            raise ValueError("min_radius_px must be at least 1")
        if self.max_radius_px <= self.min_radius_px:
            raise ValueError("max_radius_px must exceed min_radius_px")
        if self.thin_structure_aspect_min < 1.0:
            raise ValueError("thin_structure_aspect_min must be at least 1")
        if not (0.0 < self.thin_structure_width_frac <= 4.0):
            raise ValueError("thin_structure_width_frac must be in (0, 4]")
        if not (0.0 <= self.cushion_margin_frac <= 3.0):
            raise ValueError("cushion_margin_frac must be in [0, 3]")
        if not (0.0 < self.circularity_min <= 1.0):
            raise ValueError("circularity_min must be in (0, 1]")
        if self.max_balls < 1 or self.max_balls > 64:
            raise ValueError("max_balls must be in [1, 64]")


# --------------------------------------------------------------------------- #
# Result types
# --------------------------------------------------------------------------- #
@dataclass(frozen=True)
class BallObservation:
    """One detected ball.

    ``cx``/``cy``/``r`` are pixels in the captured frame. ``colour_family`` is an
    HSV family name (white, black, yellow, orange, red, green, blue, purple, brown)
    or ``unknown``; the ball *number* is never inferred.
    """

    cx: float
    cy: float
    r: float
    confidence: float
    colour_family: str = "unknown"
    classification: str = CLASSIFICATION_COLOUR_ONLY
    sources: tuple[str, ...] = ()
    metrics: dict[str, float] = field(default_factory=dict)

    def as_dict(self) -> dict[str, Any]:
        return {
            "cx": round(float(self.cx), 2),
            "cy": round(float(self.cy), 2),
            "r": round(float(self.r), 2),
            "confidence": round(float(self.confidence), 4),
            "colour_family": self.colour_family,
            "classification": self.classification,
            "sources": list(self.sources),
            "metrics": {key: round(float(value), 4) for key, value in self.metrics.items()},
        }


@dataclass
class BallDetectionResult:
    """Structured result of one frame's ball detection."""

    status: str
    balls: tuple[BallObservation, ...] = ()
    boundary: tuple[tuple[float, float], ...] | None = None
    table_status: str = ""
    table_confidence: float = 0.0
    expected_radius: float = 0.0
    captured_at: str = ""
    processed_at: str = ""
    diagnostics: dict[str, Any] = field(default_factory=dict)
    error: str | None = None

    @property
    def found(self) -> bool:
        return self.status == STATUS_BALLS_FOUND

    @property
    def is_error(self) -> bool:
        return self.status in (STATUS_INVALID_INPUT, STATUS_PROCESSING_ERROR)

    @property
    def count(self) -> int:
        return len(self.balls)

    def to_dict(self) -> dict[str, Any]:
        return {
            "status": self.status,
            "found": self.found,
            "count": self.count,
            "balls": [ball.as_dict() for ball in self.balls],
            "boundary": [[float(x), float(y)] for x, y in self.boundary] if self.boundary else [],
            "table_status": self.table_status,
            "table_confidence": round(float(self.table_confidence), 4),
            "expected_radius": round(float(self.expected_radius), 2),
            "captured_at": self.captured_at,
            "processed_at": self.processed_at,
            "diagnostics": self.diagnostics,
            "error": self.error,
        }


def _now_iso() -> str:
    return _dt.datetime.now(_dt.timezone.utc).isoformat(timespec="milliseconds")


# --------------------------------------------------------------------------- #
# Helpers
# --------------------------------------------------------------------------- #
def _validate_image(image: Any, config: BallDetectionConfig) -> str | None:
    if image is None:
        return "no image was provided"
    if not isinstance(image, np.ndarray):
        return f"expected a numpy array, got {type(image).__name__}"
    if image.dtype != np.uint8:
        return f"expected a uint8 image, got {image.dtype}"
    if image.ndim != 3 or image.shape[2] != 3:
        return f"expected a 3-channel BGR image, got shape {image.shape}"

    frame_min = (config.table_config or _table.TableDetectionConfig()).min_frame_px
    if image.shape[0] < frame_min or image.shape[1] < frame_min:
        return (f"frame is {image.shape[1]}x{image.shape[0]}; at least "
                f"{frame_min} px per side is required")
    return None


def _expected_radius(boundary: np.ndarray, config: BallDetectionConfig) -> float:
    """Ball radius prior from the table's long side (frozen ratio, configurable)."""
    radius = _frozen.estimate_ball_radius(boundary, {"ball_radius_scale": config.radius_scale})
    return float(np.clip(radius, config.min_radius_px, config.max_radius_px))


def _region_mask(shape: tuple[int, int], boundary: np.ndarray, margin_px: float) -> np.ndarray:
    """Playable region: the boundary polygon shrunk by a small cushion margin."""
    mask = np.zeros(shape, np.uint8)
    cv2.fillPoly(mask, [boundary.astype(np.int32)], 255)
    margin = int(round(max(0.0, margin_px)))
    if margin > 0:
        kernel = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (margin * 2 + 1, margin * 2 + 1))
        mask = cv2.erode(mask, kernel)
    return mask


def _felt_reference(hsv: np.ndarray, region: np.ndarray) -> tuple[float, float, float]:
    """Median HSV of the playable region: the local cloth colour of this frame."""
    if cv2.countNonZero(region) == 0:
        return (0.0, 0.0, 0.0)
    values = hsv[region > 0]
    return (
        float(np.median(values[:, 0])),
        float(np.median(values[:, 1])),
        float(np.median(values[:, 2])),
    )


def _colour_distance(hsv: np.ndarray, cx: float, cy: float, r: float,
                     felt: tuple[float, float, float]) -> float:
    """Hue-weighted HSV distance between a candidate's interior and the cloth."""
    patch = _inner_pixels(hsv, cx, cy, r, 0.6)
    if patch is None:
        return 0.0
    hue = float(np.median(patch[:, 0]))
    sat = float(np.median(patch[:, 1]))
    val = float(np.median(patch[:, 2]))

    hue_delta = abs(hue - felt[0])
    hue_delta = min(hue_delta, 180.0 - hue_delta) * 2.0
    return float(math.hypot(math.hypot(hue_delta, sat - felt[1]), val - felt[2]))


def _inner_pixels(hsv: np.ndarray, cx: float, cy: float, r: float, scale: float) -> np.ndarray | None:
    height, width = hsv.shape[:2]
    x0 = max(0, int(cx - r * scale))
    x1 = min(width, int(cx + r * scale) + 1)
    y0 = max(0, int(cy - r * scale))
    y1 = min(height, int(cy + r * scale) + 1)
    if x1 - x0 < 2 or y1 - y0 < 2:
        return None

    patch = hsv[y0:y1, x0:x1].reshape(-1, 3)
    yy, xx = np.ogrid[y0:y1, x0:x1]
    disc = (xx - cx) ** 2 + (yy - cy) ** 2 <= (max(1.0, r * scale)) ** 2
    if not disc.any():
        return None
    return hsv[y0:y1, x0:x1][disc]


def _channel_contrast(image: np.ndarray, cx: float, cy: float, r: float) -> float:
    """Largest per-channel difference between a disc and the ring around it.

    Greyscale contrast is blind to a ball that differs from the cloth in hue only
    (measured: a red ball on teal felt scores 11.5 grey levels but 180 in the red
    channel), so "is something there" is decided on the best channel.
    """
    height, width = image.shape[:2]
    reach = int(max(3.0, r * 1.9)) + 1
    x0 = max(0, int(cx) - reach)
    x1 = min(width, int(cx) + reach + 1)
    y0 = max(0, int(cy) - reach)
    y1 = min(height, int(cy) + reach + 1)
    if x1 - x0 < 3 or y1 - y0 < 3:
        return 0.0

    yy, xx = np.ogrid[y0:y1, x0:x1]
    distance = (xx - cx) ** 2 + (yy - cy) ** 2
    inner = distance <= (max(1.0, r * 0.7)) ** 2
    ring = (distance > (r * 1.4) ** 2) & (distance <= (r * 1.9) ** 2)
    if not inner.any() or not ring.any():
        return 0.0

    patch = image[y0:y1, x0:x1].astype(np.float32)
    inner_mean = patch[inner].mean(axis=0)
    ring_mean = patch[ring].mean(axis=0)
    return float(np.max(np.abs(inner_mean - ring_mean)))


def _size_score(radius: float, expected: float, config: BallDetectionConfig) -> float:
    if expected <= 0:
        return 0.0
    ratio = radius / expected
    if ratio < config.radius_tol_lo or ratio > config.radius_tol_hi:
        return 0.0
    spread = max((config.radius_tol_hi - config.radius_tol_lo) / 2.0, 1e-6)
    return float(max(0.0, 1.0 - abs(ratio - 1.0) / spread))


def _cloth_like_mask(hsv: np.ndarray, felt: tuple[float, float, float],
                     distance: float) -> np.ndarray:
    """Pixels close to this frame's cloth colour, in hue-weighted HSV distance.

    Fixed HSV boxes leave a rim of "not cloth" pixels wherever the cloth sits at a box
    edge (measured: a blue table left a ring of 10k false cue pixels that swallowed the
    whole playable region). Comparing each pixel with the measured cloth colour is
    scale-free and removes the plain cloth completely.
    """
    hue = hsv[..., 0].astype(np.float32)
    sat = hsv[..., 1].astype(np.float32)
    val = hsv[..., 2].astype(np.float32)

    hue_delta = np.abs(hue - felt[0])
    hue_delta = np.minimum(hue_delta, 180.0 - hue_delta) * 2.0
    spread = np.sqrt(hue_delta ** 2 + (sat - felt[1]) ** 2 + (val - felt[2]) ** 2)
    return (spread <= max(1.0, distance)).astype(np.uint8) * 255


def _peel_blob(
    blob: np.ndarray,
    expected_radius: float,
    radius_bounds: tuple[float, float],
    config: BallDetectionConfig,
    max_balls: int = 16,
) -> list[tuple[float, float, float]]:
    """Split one merged blob into circles by repeatedly peeling the thickest point.

    Touching balls share a single contour, so its enclosing circle is too large and its
    fill ratio too low to be one ball. Peeling a ball-sized disc off the distance
    transform's maximum, repeatedly, recovers the individual centres (measured: two
    touching balls -> 2 detections; a 15-ball rack -> 13 after de-duplication).
    """
    work = blob.copy()
    ball_area = math.pi * max(expected_radius, 1.0) ** 2
    r_min, r_max = radius_bounds
    centres: list[tuple[float, float, float]] = []

    while len(centres) < max_balls:
        distance = cv2.distanceTransform(work, cv2.DIST_L2, 5)
        _, peak, _, location = cv2.minMaxLoc(distance)
        if peak < max(1.5, r_min * 0.45):
            break

        # The distance peak over-estimates the radius inside a merged blob, so the
        # size prior is reported and the peak only drives the peel.
        radius = float(np.clip(expected_radius, r_min, r_max))
        candidate = (float(location[0]), float(location[1]), radius)
        if all(math.hypot(candidate[0] - cx, candidate[1] - cy)
               > config.peel_dedupe_frac * expected_radius for cx, cy, _ in centres):
            centres.append(candidate)

        # Remove a full ball, not the peak radius: a smaller disc leaves a ridge between
        # touching balls and the next peak lands between them (measured: 7 detections
        # for 5 touching balls before this change).
        cv2.circle(work, location, int(max(2.0, expected_radius * 0.95)), 0, -1)
        if cv2.countNonZero(work) < 0.45 * ball_area:
            break

    return centres


def _is_line_like(contour: np.ndarray, r_min: float, config: BallDetectionConfig) -> tuple[bool, float]:
    """True when a blob is a long thin structure (a cue stick, an edge) rather than balls.

    Peeling exists to split *round* merged blobs. Applied to a stick it manufactures a row of
    phantom balls (measured: a maple cue stick 150 px long produced 11 fake "orange" balls).
    """
    if len(contour) < 3:
        return False, 0.0
    (_, _), (width, height), _ = cv2.minAreaRect(contour)
    short, long_ = min(width, height), max(width, height)
    if short <= 0.0 or long_ <= 0.0:
        return False, 0.0
    aspect = long_ / short
    # Measured: a maple cue stick is 6.3 px thick while r_min is 5.6 px, and a row of touching
    # balls is at least 2 radii thick - so the gate compares against ball *diameter*, not radius.
    thin = short < config.thin_structure_width_frac * max(1.0, r_min)
    return (thin and aspect >= config.thin_structure_aspect_min), float(aspect)


def _source_candidates(
    image: np.ndarray,
    hsv: np.ndarray,
    grey: np.ndarray,
    region: np.ndarray,
    radius_bounds: tuple[float, float],
    expected_radius: float,
    felt: tuple[float, float, float],
    config: BallDetectionConfig,
) -> tuple[list[dict[str, Any]], list[str]]:
    """Collect raw candidates from the four independent cues."""
    candidates: list[dict[str, Any]] = []
    notes: list[str] = []
    r_min, r_max = radius_bounds

    # (a) Hough circles - shape and edges.
    circles = cv2.HoughCircles(
        grey,
        cv2.HOUGH_GRADIENT,
        dp=config.hough_dp,
        minDist=max(4.0, r_min * 2.0 * config.hough_min_dist_frac),
        param1=config.hough_param1,
        param2=config.hough_param2,
        minRadius=int(max(2, round(r_min))),
        maxRadius=int(max(3, round(r_max))),
    )
    if circles is not None:
        for x, y, r in np.round(circles[0], 2):
            candidates.append({
                "cx": float(x), "cy": float(y), "r": float(r),
                "source": "hough", "shape": 0.8, "base": config.hough_confidence,
            })
        notes.append(f"hough produced {len(circles[0])} circle(s)")
    else:
        notes.append("hough produced no circles")

    # (b)+(c)+(d) segmentation cues on the cloth-coloured frame.
    saturated = cv2.inRange(
        hsv, (0, config.segmentation_sat_min, config.segmentation_val_min), (179, 255, 255))
    bright = cv2.inRange(hsv, (0, 0, config.bright_val_min), (179, config.bright_sat_max, 255))

    felt_median_val = felt[2]
    dark_threshold = int(max(0.0, felt_median_val - config.dark_val_delta))
    dark = cv2.inRange(hsv, (0, 0, 0), (179, 255, dark_threshold))

    felt_like = _cloth_like_mask(hsv, felt, config.cloth_like_distance)

    for name, mask in (("saturated", saturated), ("bright", bright), ("dark", dark)):
        cue = cv2.bitwise_and(mask, region)
        if name != "dark":
            cue = cv2.bitwise_and(cue, cv2.bitwise_not(felt_like))
        cue = cv2.morphologyEx(
            cue, cv2.MORPH_CLOSE, cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (3, 3)))

        # RETR_LIST, not RETR_EXTERNAL: a cue ring around the playable area (rail-adjacent
        # pixels) would otherwise hide every ball inside it (measured: a blue table with a
        # rail ring reported 0 candidates for 5 visible balls).
        contours, _ = cv2.findContours(cue, cv2.RETR_LIST, cv2.CHAIN_APPROX_SIMPLE)
        added = 0
        split = 0
        skipped_lines = 0
        ball_area = math.pi * max(expected_radius, 1.0) ** 2

        for contour in contours:
            area = float(cv2.contourArea(contour))
            if area <= 1.0:
                continue
            (x, y), r = cv2.minEnclosingCircle(contour)
            if r <= 0.5:
                continue
            fill = area / (math.pi * r * r)

            if (r_min <= r <= r_max and config.area_fill_lo <= fill <= config.area_fill_hi
                    and fill >= config.circularity_min):
                candidates.append({
                    "cx": float(x), "cy": float(y), "r": float(r),
                    "source": name, "shape": float(np.clip(fill, 0.0, 1.0)),
                    "base": 0.45,
                })
                added += 1
                continue

            line_like, aspect = _is_line_like(contour, r_min, config)
            if line_like:
                # A stick or an edge, not touching balls: peeling would invent a row of balls.
                skipped_lines += 1
                continue

            # One blob that is several balls touching: peel it into circles.
            if (config.peel_enabled and area >= config.peel_min_area_factor * ball_area
                    and fill < config.circularity_min):
                blob = np.zeros(cue.shape, np.uint8)
                cv2.drawContours(blob, [contour], -1, 255, -1)
                for px, py, pr in _peel_blob(blob, expected_radius, (r_min, r_max), config):
                    candidates.append({
                        "cx": px, "cy": py, "r": pr,
                        "source": f"{name}-split", "shape": 0.7, "base": 0.40,
                    })
                    split += 1

        notes.append(f"{name} cue produced {added} candidate(s)"
                     + (f" plus {split} peeled from merged blobs" if split else "")
                     + (f" (skipped {skipped_lines} line-like blob(s))" if skipped_lines else ""))

    return candidates, notes


def _score_candidate(
    candidate: dict[str, Any],
    image: np.ndarray,
    grey: np.ndarray,
    hsv: np.ndarray,
    felt: tuple[float, float, float],
    expected_radius: float,
    sources_seen: set[str],
    config: BallDetectionConfig,
) -> tuple[float | None, dict[str, float], str]:
    """Score one candidate; returns ``(confidence or None, metrics, reason)``."""
    cx, cy, r = candidate["cx"], candidate["cy"], candidate["r"]

    features = _frozen.circle_features(grey, hsv, cx, cy, r)
    channel = _channel_contrast(image, cx, cy, r)
    separation = max(float(features["contrast"]), channel * 0.8)

    # The frozen "ghost ball" rule is a greyscale test; a dark red ball on dark cloth
    # fails it while being plainly visible in the red channel. Require both the pale
    # greyscale signature *and* no channel separation before calling something an overlay.
    if (_frozen.is_low_contrast_overlay(
            features, {"ghost_contrast_max": config.ghost_contrast_max,
                       "ghost_val_max": config.ghost_value_max})
            and separation < config.min_contrast * 1.5):
        return None, {}, (f"pale low-contrast disc (contrast {features['contrast']:.1f}, "
                          f"channel {channel:.1f}, value {features['value']:.0f}) looks like "
                          f"an overlay, not a ball")

    if separation < config.min_contrast:
        return None, {}, (f"separation {separation:.1f} below the {config.min_contrast:.1f} "
                          f"minimum")

    contrast_score = float(np.clip(separation / max(config.min_contrast * 2.5, 1e-6), 0.0, 1.0))

    distance = _colour_distance(hsv, cx, cy, r, felt)
    if distance < config.colour_distance_min:
        return None, {}, (f"colour distance {distance:.1f} below the "
                          f"{config.colour_distance_min:.1f} minimum")
    colour_score = float(np.clip(distance / (config.colour_distance_min * 3.0), 0.0, 1.0))

    size_score = _size_score(r, expected_radius, config)
    if size_score <= 0.0:
        return None, {}, (f"radius {r:.1f} px outside the {config.radius_tol_lo:.2f}-"
                          f"{config.radius_tol_hi:.2f}x window around {expected_radius:.1f} px")

    shape_score = float(np.clip(candidate["shape"], 0.0, 1.0))
    agreement = 1.0 if len(sources_seen) > 1 else 0.0

    confidence = (
        CONFIDENCE_WEIGHTS["shape"] * shape_score
        + CONFIDENCE_WEIGHTS["size"] * size_score
        + CONFIDENCE_WEIGHTS["contrast"] * contrast_score
        + CONFIDENCE_WEIGHTS["colour"] * colour_score
        + CONFIDENCE_WEIGHTS["agreement"] * agreement
    )

    metrics = {
        "shape": shape_score,
        "size": size_score,
        "contrast_score": contrast_score,
        "colour_score": colour_score,
        "contrast": float(features["contrast"]),
        "channel_contrast": channel,
        "colour_distance": distance,
    }
    return float(np.clip(confidence, 0.0, 1.0)), metrics, ""


def _iou(a: dict[str, Any], b: dict[str, Any]) -> float:
    ax0, ay0, ax1, ay1 = a["cx"] - a["r"], a["cy"] - a["r"], a["cx"] + a["r"], a["cy"] + a["r"]
    bx0, by0, bx1, by1 = b["cx"] - b["r"], b["cy"] - b["r"], b["cx"] + b["r"], b["cy"] + b["r"]
    ix = max(0.0, min(ax1, bx1) - max(ax0, bx0))
    iy = max(0.0, min(ay1, by1) - max(ay0, by0))
    inter = ix * iy
    if inter <= 0.0:
        return 0.0
    union = (ax1 - ax0) * (ay1 - ay0) + (bx1 - bx0) * (by1 - by0) - inter
    return float(inter / union) if union > 0 else 0.0


# --------------------------------------------------------------------------- #
# Detection
# --------------------------------------------------------------------------- #
def detect_balls(
    image: np.ndarray,
    config: BallDetectionConfig | None = None,
    capture_timestamp: str | None = None,
    table_result: _table.TableDetectionResult | None = None,
) -> BallDetectionResult:
    """Detect balls inside the playable surface of ``image``.

    ``table_result`` lets a caller reuse an already computed table detection
    instead of running it again. A missing/absent table is reported as
    ``no_table`` - never as "no balls".
    """
    config = config or BallDetectionConfig()
    captured_at = capture_timestamp or _now_iso()

    validation_error = _validate_image(image, config)
    if validation_error:
        return BallDetectionResult(
            status=STATUS_INVALID_INPUT,
            captured_at=captured_at,
            processed_at=_now_iso(),
            diagnostics={"reason": validation_error},
            error=validation_error,
        )

    try:
        table = table_result or _table.detect_table_boundary(
            image, config.table_config, capture_timestamp=captured_at)

        if table.status != _table.STATUS_FOUND or not table.boundary:
            return BallDetectionResult(
                status=STATUS_NO_TABLE,
                table_status=table.status,
                table_confidence=float(table.confidence),
                captured_at=captured_at,
                processed_at=_now_iso(),
                diagnostics={
                    "reason": ("the playable surface was not found, so no ball search "
                               "region exists"),
                    "table_diagnostics": table.diagnostics,
                },
                error=table.error,
            )

        boundary = np.asarray(table.boundary, np.float32)
        expected_radius = _expected_radius(boundary, config)
        r_min = max(config.min_radius_px, expected_radius * config.radius_tol_lo)
        r_max = min(config.max_radius_px, expected_radius * config.radius_tol_hi)

        region = _region_mask(image.shape[:2], boundary,
                              expected_radius * config.cushion_margin_frac)
        if cv2.countNonZero(region) == 0:
            return BallDetectionResult(
                status=STATUS_PROCESSING_ERROR,
                table_status=table.status,
                table_confidence=float(table.confidence),
                boundary=tuple((float(x), float(y)) for x, y in boundary),
                expected_radius=expected_radius,
                captured_at=captured_at,
                processed_at=_now_iso(),
                diagnostics={"reason": "the playable region is empty after the cushion margin"},
                error="the playable region is empty after applying the cushion margin",
            )

        hsv = cv2.cvtColor(image, cv2.COLOR_BGR2HSV)
        grey = cv2.GaussianBlur(cv2.cvtColor(image, cv2.COLOR_BGR2GRAY), (5, 5), 1.2)
        felt = _felt_reference(hsv, region)

        candidates, notes = _source_candidates(
            image, hsv, grey, region, (r_min, r_max), expected_radius, felt, config)

        rejected: list[str] = []
        accepted: list[dict[str, Any]] = []

        # Group candidates that describe the same physical ball so agreement between
        # different cues can be rewarded before scoring.
        grouped: list[list[dict[str, Any]]] = []
        for candidate in candidates:
            placed = False
            for group in grouped:
                reference = group[0]
                distance = math.hypot(candidate["cx"] - reference["cx"], candidate["cy"] - reference["cy"])
                if (distance <= max(candidate["r"], reference["r"]) * config.merge_distance_frac
                        or _iou(candidate, reference) > config.merge_iou):
                    group.append(candidate)
                    placed = True
                    break
            if not placed:
                grouped.append([candidate])

        for group in grouped:
            sources = {item["source"] for item in group}
            best = max(group, key=lambda item: item["base"])
            confidence, metrics, reason = _score_candidate(
                best, image, grey, hsv, felt, expected_radius, sources, config)
            if confidence is None:
                rejected.append(
                    f"candidate at ({best['cx']:.0f}, {best['cy']:.0f}) r={best['r']:.1f} "
                    f"from {','.join(sorted(sources))}: {reason}")
                continue
            if confidence < config.min_confidence:
                rejected.append(
                    f"candidate at ({best['cx']:.0f}, {best['cy']:.0f}) r={best['r']:.1f} "
                    f"scored {confidence:.2f} below {config.min_confidence:.2f}")
                continue

            # A ball must sit inside the playable region, not on the rail.
            if region[int(np.clip(best["cy"], 0, region.shape[0] - 1)),
                      int(np.clip(best["cx"], 0, region.shape[1] - 1))] == 0:
                rejected.append(
                    f"candidate at ({best['cx']:.0f}, {best['cy']:.0f}) is outside the playable region")
                continue

            accepted.append({
                "cx": best["cx"], "cy": best["cy"], "r": best["r"],
                "confidence": confidence, "sources": tuple(sorted(sources)), "metrics": metrics,
            })

        # Merge duplicates that survived as separate groups, keep the best first.
        accepted.sort(key=lambda item: -item["confidence"])
        merged: list[dict[str, Any]] = []
        for candidate in accepted:
            duplicate = False
            for kept in merged:
                distance = math.hypot(candidate["cx"] - kept["cx"], candidate["cy"] - kept["cy"])
                if (distance <= max(candidate["r"], kept["r"]) * config.merge_distance_frac
                        or _iou(candidate, kept) > config.merge_iou):
                    duplicate = True
                    break
            if duplicate:
                rejected.append(
                    f"duplicate candidate at ({candidate['cx']:.0f}, {candidate['cy']:.0f}) merged")
                continue
            merged.append(candidate)

        dropped_for_cap = max(0, len(merged) - config.max_balls)
        merged = merged[: config.max_balls]

        balls = tuple(
            BallObservation(
                cx=item["cx"],
                cy=item["cy"],
                r=item["r"],
                confidence=item["confidence"],
                colour_family=_frozen.classify_colour(hsv, item["cx"], item["cy"], item["r"]),
                sources=item["sources"],
                metrics=item["metrics"],
            )
            for item in merged
        )

        diagnostics = {
            "region_area_frac": round(cv2.countNonZero(region) / float(region.size), 4),
            "felt_hsv": [round(value, 1) for value in felt],
            "radius_bounds": [round(r_min, 2), round(r_max, 2)],
            "raw_candidates": len(candidates),
            "grouped_candidates": len(grouped),
            "rejected": rejected,
            "dropped_over_cap": dropped_for_cap,
            "notes": notes,
            "table_model": table.diagnostics.get("model"),
            "thresholds": {
                "min_confidence": config.min_confidence,
                "min_contrast": config.min_contrast,
                "colour_distance_min": config.colour_distance_min,
            },
        }

        status = STATUS_BALLS_FOUND if balls else STATUS_NO_BALLS
        return BallDetectionResult(
            status=status,
            balls=balls,
            boundary=tuple((float(x), float(y)) for x, y in boundary),
            table_status=table.status,
            table_confidence=float(table.confidence),
            expected_radius=expected_radius,
            captured_at=captured_at,
            processed_at=_now_iso(),
            diagnostics=diagnostics,
            error=None if balls else "no ball passed the shape, size, contrast and colour checks",
        )

    except Exception as exc:  # pragma: no cover - defensive, exercised via monkeypatch test
        return BallDetectionResult(
            status=STATUS_PROCESSING_ERROR,
            captured_at=captured_at,
            processed_at=_now_iso(),
            diagnostics={"reason": f"{type(exc).__name__}: {exc}"},
            error=f"{type(exc).__name__}: {exc}",
        )


# --------------------------------------------------------------------------- #
# Debug rendering
# --------------------------------------------------------------------------- #
def render_debug(image: np.ndarray, result: BallDetectionResult) -> tuple[np.ndarray, bool]:
    """Draw the frame with the playable region and any detected balls.

    Returns ``(debug, drew_balls)``. Balls are drawn only when the status is
    ``balls_found``; every other status gets a banner instead, so a failed run can
    never be mistaken for a detection.
    """
    if image is None or not isinstance(image, np.ndarray) or image.ndim != 3:
        raise ValueError("render_debug needs a 3-channel BGR image")

    debug = image.copy()
    drew = False

    if result.boundary:
        polygon = np.asarray(result.boundary, np.int32).reshape(-1, 1, 2)
        cv2.polylines(debug, [polygon], True, (255, 255, 255), 1, cv2.LINE_AA)

    if result.found:
        for index, ball in enumerate(result.balls):
            centre = (int(round(ball.cx)), int(round(ball.cy)))
            cv2.circle(debug, centre, int(round(ball.r)), (0, 255, 0), 2, cv2.LINE_AA)
            label = f"#{index + 1} {ball.colour_family} {ball.confidence:.2f}"
            cv2.putText(debug, label, (centre[0] - int(ball.r), centre[1] - int(ball.r) - 4),
                        cv2.FONT_HERSHEY_SIMPLEX, 0.4, (0, 0, 0), 2, cv2.LINE_AA)
            cv2.putText(debug, label, (centre[0] - int(ball.r), centre[1] - int(ball.r) - 4),
                        cv2.FONT_HERSHEY_SIMPLEX, 0.4, (0, 255, 0), 1, cv2.LINE_AA)
        drew = True
        caption = f"BALLS DETECTED: {result.count} (colour family only, no numbers)"
        colour = (0, 200, 0)
    else:
        caption = f"DEBUG VIEW - NO BALLS: status={result.status}"
        colour = (0, 0, 255)

    cv2.rectangle(debug, (0, 0), (debug.shape[1], 22), (20, 20, 20), -1)
    cv2.putText(debug, caption, (6, 15), cv2.FONT_HERSHEY_SIMPLEX, 0.45, colour, 1, cv2.LINE_AA)
    return debug, drew


# --------------------------------------------------------------------------- #
# CLI
# --------------------------------------------------------------------------- #
def _load_config(path: str | None) -> BallDetectionConfig:
    if not path:
        return BallDetectionConfig()
    data = json.loads(Path(path).read_text(encoding="utf-8"))
    if not isinstance(data, dict):
        raise ValueError("the config file must contain a JSON object")
    return BallDetectionConfig.from_dict(data)


def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Detect pool balls inside a captured table boundary.")
    parser.add_argument("--input", required=True, help="captured frame (PNG/BMP/JPEG)")
    parser.add_argument("--json", help="write the structured result here (default: stdout)")
    parser.add_argument("--debug-png", help="write a debug image here")
    parser.add_argument("--config", help="JSON config override")
    parser.add_argument("--min-confidence", type=float, help="override min_confidence")
    parser.add_argument("--max-balls", type=int, help="override max_balls")
    parser.add_argument("--captured-at", help="capture timestamp (ISO-8601) to echo back")
    parser.add_argument("--quiet", action="store_true", help="do not print a summary")
    args = parser.parse_args(argv)

    try:
        config = _load_config(args.config)
        if args.min_confidence is not None:
            config = replace(config, min_confidence=args.min_confidence)
        if args.max_balls is not None:
            config = replace(config, max_balls=args.max_balls)
    except (OSError, ValueError, KeyError) as exc:
        print(f"config error: {exc}", file=sys.stderr)
        return EXIT_CODES[STATUS_INVALID_INPUT]

    image = cv2.imread(args.input, cv2.IMREAD_COLOR)
    if image is None:
        result = BallDetectionResult(
            status=STATUS_INVALID_INPUT,
            captured_at=args.captured_at or _now_iso(),
            processed_at=_now_iso(),
            diagnostics={"reason": f"could not read image: {args.input}"},
            error=f"could not read image: {args.input}",
        )
        payload = json.dumps(result.to_dict(), indent=2)
        if args.json:
            Path(args.json).write_text(payload, encoding="utf-8")
        else:
            print(payload)
        return EXIT_CODES[STATUS_INVALID_INPUT]

    result = detect_balls(image, config, capture_timestamp=args.captured_at)
    payload = json.dumps(result.to_dict(), indent=2)

    if args.json:
        Path(args.json).write_text(payload, encoding="utf-8")
    if not args.quiet and not args.json:
        print(payload)

    if args.debug_png:
        debug, _ = render_debug(image, result)
        cv2.imwrite(args.debug_png, debug)

    if not args.quiet and args.json:
        print(f"{result.status}: {result.count} ball(s)"
              + (f" - {result.error}" if result.error else ""))

    return EXIT_CODES[result.status]


if __name__ == "__main__":
    raise SystemExit(main())
