"""Cue-ball identification and cue-stick estimation for captured pool frames.

This module is the third detector in the pipeline and it deliberately **reads** the other two
instead of repeating them:

* the playable region comes from :mod:`table_detection` (through :func:`ball_detection.detect_balls`,
  which already gates on the table boundary);
* the ball list comes from :func:`ball_detection.detect_balls`. Passing an existing
  ``BallDetectionResult`` reuses it, so the cue logic never re-detects balls;
* nothing here tracks, predicts, plans a shot or answers "where should I aim". It answers two
  narrow questions: *which detected ball is most likely the cue ball*, and *where is the visible
  cue stick, if one is visible at all*.

Both answers are reported separately, because they fail separately. A frame can have a clear cue
ball and no stick (the stick is out of frame), a clear stick and an ambiguous ball (two white
balls), or neither. ``cue_ball_status`` and ``stick_status`` each carry their own vocabulary:

* ``cue_ball_status``: ``detected`` / ``ambiguous`` / ``not_found`` / ``not_attempted``.
  ``not_attempted`` is used when the frame was never analysed (no table, unusable input), so a
  reader can never confuse "we looked and found nothing" with "we never looked".
* ``stick_status``: ``detected`` / ``partial`` / ``ambiguous`` / ``not_found`` / ``not_attempted``.
* ``association``: ``tip_at_ball`` / ``line_through_ball`` / ``none`` — image evidence only, never
  a shot direction and never a target ball.

The status vocabulary reflects exactly that:

=============  ======  ==============================================================
status         exit    meaning
=============  ======  ==============================================================
``cue_detected`` 0     a cue ball was identified; ``stick_status`` says whether a stick was seen
``ambiguous``    5     cue evidence exists but is conflicting (two white balls, two sticks,
                       a stick that is nowhere near the cue ball, ...)
``no_cue``       2     the frame was analysed and held no cue ball or stick evidence
``no_table``     4     no playable region, so nothing was examined
``invalid_input`` 3    unreadable frame or bad configuration
``processing_error`` 3 the detector failed while processing a valid frame
=============  ======  ==============================================================

A processing failure is never reported as ``no_cue``: the callers (and the tests) rely on that.

Conventions
-----------
* ``cue_ball`` is a *ranking* result with per-feature evidence, never a certainty. If two balls
  score within ``cue_ball_margin_min`` of each other the answer is ``ambiguous``.
* ``stick.orientation_deg`` is the axis direction in degrees in ``[0, 180)`` (image coordinates,
  y grows down). The endpoints are ordered as ``endpoints[0]`` = the end nearer the cue ball when
  a cue ball is known, otherwise the end with the smaller ``x`` (then smaller ``y``).
* ``stick.tip``/``butt`` exist only when a cue ball is known: without it nothing tells the tip
  from the butt, and inventing one would be a guess.
* ``visible_fraction`` compares the visible length with ``expected_length_radii`` ball radii; it is
  how "partial visibility" is expressed (``stick_status == "partial"``). ``stick.truncated`` is
  set when an end reaches the image border or the edge of the playable cloth, which makes the
  reported endpoints the *visible* ones only.
* an occluder (a hand, a shadow, a ball in front of the shaft) splits the mask, so collinear pieces
  are fused before scoring and the fused line is trimmed back to the mask. That keeps the endpoints
  on the real stick instead of on the longest fragment.
* the cue ball is *not* assumed to be white: ``cue_ball_families`` names the colour families the
  ball detector may report for it (default ``("white",)``), and the whiteness weight can be
  lowered or zeroed when a table uses a yellow cue ball.

Configuration is a frozen dataclass (:class:`CueDetectionConfig`) with a JSON round trip, and every
threshold mentioned above is a field on it.
"""

from __future__ import annotations

import argparse
import datetime as _dt
import json
import math
import sys
from dataclasses import asdict, dataclass, field, replace
from pathlib import Path
from typing import Any, Sequence

import cv2
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))

import ball_detection as _balls  # noqa: E402  (reused: table region + ball list)

STATUS_CUE_DETECTED = "cue_detected"
STATUS_AMBIGUOUS = "ambiguous"
STATUS_NO_CUE = "no_cue"
STATUS_NO_TABLE = "no_table"
STATUS_INVALID_INPUT = "invalid_input"
STATUS_PROCESSING_ERROR = "processing_error"

EXIT_CODES = {
    STATUS_CUE_DETECTED: 0,
    STATUS_NO_CUE: 2,
    STATUS_AMBIGUOUS: 5,
    STATUS_NO_TABLE: 4,
    STATUS_INVALID_INPUT: 3,
    STATUS_PROCESSING_ERROR: 3,
}

#: Per-answer states. Kept separate from the overall status so a partial frame stays legible.
CUE_BALL_DETECTED = "detected"
CUE_BALL_AMBIGUOUS = "ambiguous"
CUE_BALL_NOT_FOUND = "not_found"
CUE_BALL_NOT_ATTEMPTED = "not_attempted"

STICK_DETECTED = "detected"
STICK_PARTIAL = "partial"
STICK_AMBIGUOUS = "ambiguous"
STICK_NOT_FOUND = "not_found"
STICK_NOT_ATTEMPTED = "not_attempted"

#: How the stick is related to the cue ball. Only image evidence, never a shot direction.
ASSOCIATION_TIP_AT_BALL = "tip_at_ball"
ASSOCIATION_LINE_THROUGH_BALL = "line_through_ball"
ASSOCIATION_NONE = "none"

#: What the cue ball "colour" answer actually claims (never a ball number, never solid/stripe).
CLASSIFICATION_CUE_BALL_CANDIDATE = "cue_ball_candidate"
CLASSIFICATION_STICK_GEOMETRY = "stick_geometry_estimate"


def _now_iso() -> str:
    return _dt.datetime.now(_dt.timezone.utc).isoformat(timespec="milliseconds")


# --------------------------------------------------------------------------- #
# Configuration
# --------------------------------------------------------------------------- #
@dataclass(frozen=True)
class CueDetectionConfig:
    """Thresholds and weights for cue-ball scoring and cue-stick fitting."""

    # --- reuse of the ball detector (only the parts that change *our* inputs) ---
    max_balls: int = 16

    # --- cue-ball evidence: every weight is normalized by their sum ---
    weight_whiteness: float = 0.30
    weight_brightness: float = 0.22
    weight_uniformity: float = 0.14
    weight_colour_family: float = 0.18
    weight_size: float = 0.08
    weight_isolation: float = 0.08

    #: Colour families (as reported by the ball detector) accepted for the cue ball. The cue ball
    #: is *not* assumed to be white: a table with a yellow cue ball only needs this set to
    #: ``("yellow",)`` and ``weight_whiteness`` lowered or zeroed.
    cue_ball_families: tuple[str, ...] = ("white",)

    low_sat_max: float = 70.0       # S at or below this counts as fully "white"
    sat_full_scale: float = 150.0   # S at or above this counts as fully saturated
    bright_ref: float = 185.0       # V at or above this counts as fully bright
    uniformity_scale: float = 24.0  # V standard deviation that halves the uniformity score
    isolation_scale: float = 4.0    # nearest-neighbour distance, in ball radii
    cue_ball_sample_scale: float = 0.55

    min_cue_ball_confidence: float = 0.60
    cue_ball_margin_min: float = 0.10
    cue_ball_ambiguous_floor: float = 0.45

    # --- region and masking for the stick search ---
    stick_margin_radii: float = 1.5
    stick_colour_distance_min: float = 12.0
    stick_value_delta_min: float = 16.0
    ball_exclusion_scale: float = 1.18
    min_component_area_px: int = 24

    # --- stick geometry gates ---
    min_length_radii: float = 4.0
    expected_length_radii: float = 18.0
    max_length_radii: float = 45.0
    min_width_px: float = 1.0
    max_width_radii: float = 1.7
    frame_border_px: float = 2.5
    angle_tolerance_deg: float = 8.0
    collinear_offset_radii: float = 1.0

    # --- edge cue (secondary source) ---
    canny_low: float = 40.0
    canny_high: float = 120.0
    hough_threshold_radii: float = 0.7
    hough_min_gap_radii: float = 1.5

    # --- stick scoring and decision ---
    weight_stick_length: float = 0.34
    weight_stick_thinness: float = 0.20
    weight_stick_straightness: float = 0.18
    weight_stick_contrast: float = 0.16
    weight_stick_proximity: float = 0.12
    min_stick_confidence: float = 0.55
    stick_margin: float = 0.10
    ambiguous_angle_separation_deg: float = 25.0
    partial_fraction: float = 0.45

    # --- association (image evidence only) ---
    search_radii: float = 12.0
    association_max_offset_radii: float = 0.9
    tip_gap_max_radii: float = 2.0

    def to_dict(self) -> dict[str, Any]:
        return asdict(self)

    @classmethod
    def from_dict(cls, data: dict[str, Any] | None) -> "CueDetectionConfig":
        if not data:
            return cls()
        data = dict(data)
        known = set(cls.__dataclass_fields__)
        unknown = set(data) - known
        if unknown:
            raise ValueError(f"unknown cue config keys: {sorted(unknown)}")
        return replace(cls(), **data)

    def __post_init__(self) -> None:
        families = tuple(str(item).strip().lower() for item in self.cue_ball_families)
        if not families or any(not item for item in families):
            raise ValueError("cue_ball_families must name at least one colour family")
        object.__setattr__(self, "cue_ball_families", families)

        if self.max_balls < 1:
            raise ValueError("max_balls must be at least 1")
        weights = {
            "weight_whiteness": self.weight_whiteness,
            "weight_brightness": self.weight_brightness,
            "weight_uniformity": self.weight_uniformity,
            "weight_colour_family": self.weight_colour_family,
            "weight_size": self.weight_size,
            "weight_isolation": self.weight_isolation,
        }
        for name, value in weights.items():
            if value < 0.0:
                raise ValueError(f"{name} must not be negative")
        if sum(weights.values()) <= 0.0:
            raise ValueError("at least one cue-ball weight must be positive")
        for name in ("weight_stick_length", "weight_stick_thinness", "weight_stick_straightness",
                     "weight_stick_contrast", "weight_stick_proximity"):
            if getattr(self, name) < 0.0:
                raise ValueError(f"{name} must not be negative")
        if (self.min_cue_ball_confidence < 0.0 or self.min_cue_ball_confidence > 1.0
                or self.cue_ball_ambiguous_floor > self.min_cue_ball_confidence):
            raise ValueError("cue-ball thresholds must be in [0, 1] and ordered")
        if self.cue_ball_margin_min < 0.0:
            raise ValueError("cue_ball_margin_min must not be negative")
        if self.min_length_radii <= 0.0 or self.expected_length_radii <= self.min_length_radii:
            raise ValueError("expected_length_radii must exceed min_length_radii > 0")
        if self.max_length_radii <= self.expected_length_radii:
            raise ValueError("max_length_radii must exceed expected_length_radii")
        if self.max_width_radii <= 0.0 or self.min_width_px <= 0.0:
            raise ValueError("stick width limits must be positive")
        if not (0.0 < self.min_stick_confidence <= 1.0):
            raise ValueError("min_stick_confidence must be in (0, 1]")
        if self.partial_fraction < 0.0 or self.partial_fraction > 1.0:
            raise ValueError("partial_fraction must be in [0, 1]")
        if self.search_radii <= 0.0:
            raise ValueError("search_radii must be positive")
        if self.association_max_offset_radii <= 0.0 or self.tip_gap_max_radii < 0.0:
            raise ValueError("association limits must be positive")


# --------------------------------------------------------------------------- #
# Results
# --------------------------------------------------------------------------- #
@dataclass
class CueBallEvidence:
    """One scored cue-ball candidate: the number the decision was based on, plus its parts."""

    cx: float
    cy: float
    r: float
    confidence: float
    colour_family: str = "unknown"
    whiteness: float = 0.0
    brightness: float = 0.0
    uniformity: float = 0.0
    size_score: float = 0.0
    isolation: float = 0.0
    saturation: float = 0.0
    value: float = 0.0
    classification: str = CLASSIFICATION_CUE_BALL_CANDIDATE

    def as_dict(self) -> dict[str, Any]:
        return {
            "cx": round(float(self.cx), 2),
            "cy": round(float(self.cy), 2),
            "r": round(float(self.r), 2),
            "confidence": round(float(self.confidence), 4),
            "colour_family": self.colour_family,
            "classification": self.classification,
            "evidence": {
                "whiteness": round(float(self.whiteness), 4),
                "brightness": round(float(self.brightness), 4),
                "uniformity": round(float(self.uniformity), 4),
                "size": round(float(self.size_score), 4),
                "isolation": round(float(self.isolation), 4),
                "saturation": round(float(self.saturation), 2),
                "value": round(float(self.value), 2),
            },
        }


@dataclass
class CueStick:
    """A fitted stick segment. Geometry only: no direction of travel, no target."""

    endpoints: tuple[tuple[float, float], tuple[float, float]]
    orientation_deg: float
    length_px: float
    width_px: float
    confidence: float
    visible_fraction: float
    tip: tuple[float, float] | None = None
    butt: tuple[float, float] | None = None
    offset_from_cue_px: float | None = None
    truncated: bool = False
    classification: str = CLASSIFICATION_STICK_GEOMETRY

    def as_dict(self) -> dict[str, Any]:
        first, second = self.endpoints
        return {
            "endpoints": [[round(float(first[0]), 2), round(float(first[1]), 2)],
                          [round(float(second[0]), 2), round(float(second[1]), 2)]],
            "orientation_deg": round(float(self.orientation_deg), 2),
            "length_px": round(float(self.length_px), 2),
            "width_px": round(float(self.width_px), 2),
            "confidence": round(float(self.confidence), 4),
            "visible_fraction": round(float(self.visible_fraction), 4),
            "tip": None if self.tip is None else [round(float(self.tip[0]), 2),
                                                  round(float(self.tip[1]), 2)],
            "butt": None if self.butt is None else [round(float(self.butt[0]), 2),
                                                    round(float(self.butt[1]), 2)],
            "offset_from_cue_px": (None if self.offset_from_cue_px is None
                                   else round(float(self.offset_from_cue_px), 2)),
            "truncated": bool(self.truncated),
            "classification": self.classification,
        }


@dataclass
class CueDetectionResult:
    """Structured result of one frame's cue detection."""

    status: str
    cue_ball_status: str = CUE_BALL_NOT_ATTEMPTED
    stick_status: str = STICK_NOT_ATTEMPTED
    association: str = ASSOCIATION_NONE
    cue_ball: CueBallEvidence | None = None
    runner_up: CueBallEvidence | None = None
    stick: CueStick | None = None
    ball_status: str = ""
    ball_count: int = 0
    boundary: tuple[tuple[float, float], ...] = ()
    table_status: str = ""
    table_confidence: float = 0.0
    expected_radius: float = 0.0
    captured_at: str = ""
    processed_at: str = ""
    diagnostics: dict[str, Any] = field(default_factory=dict)
    error: str | None = None

    @property
    def found(self) -> bool:
        return self.status == STATUS_CUE_DETECTED

    @property
    def is_error(self) -> bool:
        return self.status in (STATUS_INVALID_INPUT, STATUS_PROCESSING_ERROR)

    @property
    def has_stick(self) -> bool:
        return self.stick is not None and self.stick_status in (STICK_DETECTED, STICK_PARTIAL)

    def as_dict(self) -> dict[str, Any]:
        return {
            "status": self.status,
            "found": self.found,
            "cue_ball_status": self.cue_ball_status,
            "stick_status": self.stick_status,
            "association": self.association,
            "cue_ball": None if self.cue_ball is None else self.cue_ball.as_dict(),
            "runner_up": None if self.runner_up is None else self.runner_up.as_dict(),
            "stick": None if self.stick is None else self.stick.as_dict(),
            "ball_status": self.ball_status,
            "ball_count": self.ball_count,
            "boundary": [[float(x), float(y)] for x, y in self.boundary],
            "table_status": self.table_status,
            "table_confidence": round(float(self.table_confidence), 4),
            "expected_radius": round(float(self.expected_radius), 2),
            "captured_at": self.captured_at,
            "processed_at": self.processed_at,
            "diagnostics": self.diagnostics,
            "error": self.error,
        }


# --------------------------------------------------------------------------- #
# Helpers
# --------------------------------------------------------------------------- #
def _validate_image(image: Any, config: CueDetectionConfig) -> str | None:
    if image is None:
        return "the image is None"
    if not isinstance(image, np.ndarray):
        return "the image is not a numpy array"
    if image.ndim == 2:
        return "a grey image cannot be used: the cue evidence needs colour channels"
    if image.ndim != 3 or image.shape[2] != 3:
        return f"the image must have 3 colour channels, got shape {image.shape}"
    height, width = image.shape[:2]
    if height < 32 or width < 32:
        return f"the image is too small ({width}x{height}); at least 32x32 is required"
    if not np.isfinite(image.astype(np.float32)).all():
        return "the image contains non-finite pixels"
    if config is None:
        return "no configuration was provided"
    return None


def _playable_region(shape: tuple[int, int], boundary: np.ndarray, margin_px: float) -> np.ndarray:
    """The table polygon shrunk by ``margin_px`` (same rule the ball detector uses)."""
    mask = np.zeros(shape, np.uint8)
    cv2.fillPoly(mask, [boundary.astype(np.int32)], 255)
    margin = int(round(max(0.0, margin_px)))
    if margin > 0:
        kernel = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (margin * 2 + 1, margin * 2 + 1))
        mask = cv2.erode(mask, kernel)
    return mask


def _expand_region(shape: tuple[int, int], boundary: np.ndarray, margin_px: float) -> np.ndarray:
    """The table polygon grown by ``margin_px`` so a stick just outside the cloth still counts."""
    mask = np.zeros(shape, np.uint8)
    cv2.fillPoly(mask, [boundary.astype(np.int32)], 255)
    margin = int(round(max(0.0, margin_px)))
    if margin > 0:
        kernel = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (margin * 2 + 1, margin * 2 + 1))
        mask = cv2.dilate(mask, kernel)
    return mask


def _median_hsv(hsv: np.ndarray, region: np.ndarray) -> tuple[float, float, float]:
    if cv2.countNonZero(region) == 0:
        return (0.0, 0.0, 0.0)
    values = hsv[region > 0]
    return (float(np.median(values[:, 0])),
            float(np.median(values[:, 1])),
            float(np.median(values[:, 2])))


def _disc_pixels(hsv: np.ndarray, cx: float, cy: float, r: float) -> np.ndarray | None:
    height, width = hsv.shape[:2]
    x0 = max(0, int(cx - r))
    x1 = min(width, int(cx + r) + 1)
    y0 = max(0, int(cy - r))
    y1 = min(height, int(cy + r) + 1)
    if x1 - x0 < 2 or y1 - y0 < 2:
        return None

    yy, xx = np.ogrid[y0:y1, x0:x1]
    disc = (xx - cx) ** 2 + (yy - cy) ** 2 <= max(1.0, r) ** 2
    if not disc.any():
        return None
    return hsv[y0:y1, x0:x1][disc]


def _normalise(value: float, low: float, high: float) -> float:
    if high <= low:
        return 1.0 if value >= high else 0.0
    return float(np.clip((value - low) / (high - low), 0.0, 1.0))


def _weights_total(config: CueDetectionConfig, include_proximity: bool) -> float:
    total = (config.weight_whiteness + config.weight_brightness + config.weight_uniformity
             + config.weight_colour_family + config.weight_size + config.weight_isolation)
    if include_proximity:
        total += config.weight_stick_proximity
    return total if total > 0.0 else 1.0


# --------------------------------------------------------------------------- #
# Cue-ball evidence
# --------------------------------------------------------------------------- #
def cue_ball_candidates(
    balls: Sequence[Any],
    hsv: np.ndarray,
    expected_radius: float,
    config: CueDetectionConfig | None = None,
) -> list[CueBallEvidence]:
    """Scores every detected ball as a cue-ball candidate, best first.

    No assumption is made that the cue ball is pure white: whiteness (low saturation), brightness,
    internal uniformity (numbered balls have bands and print), the colour family the ball detector
    reported (matched against ``config.cue_ball_families``), size agreement and isolation from other
    balls all contribute, with configurable weights. Every part is kept in the evidence payload.
    """
    config = config or CueDetectionConfig()
    total_weight = _weights_total(config, include_proximity=False)
    scored: list[CueBallEvidence] = []

    for ball in balls:
        patch = _disc_pixels(hsv, ball.cx, ball.cy, max(1.0, ball.r * config.cue_ball_sample_scale))
        if patch is None or patch.size == 0:
            continue

        saturation = float(np.median(patch[:, 1]))
        value = float(np.median(patch[:, 2]))
        spread = float(np.std(patch[:, 2].astype(np.float32)))

        whiteness = 1.0 - _normalise(saturation, config.low_sat_max, config.sat_full_scale)
        brightness = _normalise(value, config.bright_ref * 0.55, config.bright_ref)
        uniformity = max(0.0, 1.0 - spread / max(1.0, config.uniformity_scale))

        size_score = 1.0
        if expected_radius > 0.0:
            size_score = float(np.clip(
                1.0 - abs(ball.r - expected_radius) / (expected_radius * 0.6), 0.0, 1.0))

        nearest = float("inf")
        for other in balls:
            if other is ball:
                continue
            nearest = min(nearest, math.hypot(other.cx - ball.cx, other.cy - ball.cy))
        isolation = 1.0
        if math.isfinite(nearest) and expected_radius > 0.0:
            isolation = float(np.clip(
                nearest / (config.isolation_scale * expected_radius), 0.0, 1.0))

        ball_family = str(getattr(ball, "colour_family", "unknown")).strip().lower()
        family = 1.0 if ball_family in config.cue_ball_families else 0.0

        confidence = (
            config.weight_whiteness * whiteness
            + config.weight_brightness * brightness
            + config.weight_uniformity * uniformity
            + config.weight_colour_family * family
            + config.weight_size * size_score
            + config.weight_isolation * isolation
        ) / total_weight

        scored.append(CueBallEvidence(
            cx=float(ball.cx),
            cy=float(ball.cy),
            r=float(ball.r),
            confidence=float(np.clip(confidence, 0.0, 1.0)),
            colour_family=str(getattr(ball, "colour_family", "unknown")),
            whiteness=whiteness,
            brightness=brightness,
            uniformity=uniformity,
            size_score=size_score,
            isolation=isolation,
            saturation=saturation,
            value=value,
        ))

    scored.sort(key=lambda item: item.confidence, reverse=True)
    return scored


def _decide_cue_ball(
    candidates: Sequence[CueBallEvidence],
    config: CueDetectionConfig,
) -> tuple[str, CueBallEvidence | None, CueBallEvidence | None, str]:
    """Turns the ranking into (status, best, runner_up, reason)."""
    if not candidates:
        return CUE_BALL_NOT_FOUND, None, None, "no ball was detected, so no cue ball can be ranked"

    best = candidates[0]
    runner_up = candidates[1] if len(candidates) > 1 else None

    if best.confidence < config.cue_ball_ambiguous_floor:
        return (CUE_BALL_NOT_FOUND, None, best,
                f"the best ball scores only {best.confidence:.2f} as a cue ball")

    if best.confidence < config.min_cue_ball_confidence:
        return (CUE_BALL_AMBIGUOUS, best, runner_up,
                f"the best cue-ball score {best.confidence:.2f} is below "
                f"{config.min_cue_ball_confidence:.2f}")

    if runner_up is not None:
        margin = best.confidence - runner_up.confidence
        if margin < config.cue_ball_margin_min:
            return (CUE_BALL_AMBIGUOUS, best, runner_up,
                    f"two balls score within {margin:.2f} of each other "
                    f"({best.confidence:.2f} vs {runner_up.confidence:.2f})")

    return CUE_BALL_DETECTED, best, runner_up, "one ball stands out as the cue ball"


# --------------------------------------------------------------------------- #
# Stick evidence
# --------------------------------------------------------------------------- #
def _stick_mask(
    hsv: np.ndarray,
    felt: tuple[float, float, float],
    region: np.ndarray,
    balls: Sequence[Any],
    expected_radius: float,
    config: CueDetectionConfig,
) -> np.ndarray:
    """Pixels that are neither cloth nor part of a detected ball."""
    hue = hsv[:, :, 0].astype(np.float32)
    sat = hsv[:, :, 1].astype(np.float32)
    val = hsv[:, :, 2].astype(np.float32)

    hue_delta = np.abs(hue - felt[0])
    hue_delta = np.minimum(hue_delta, 180.0 - hue_delta) * 2.0
    distance = np.sqrt(hue_delta ** 2 + (sat - felt[1]) ** 2 + (val - felt[2]) ** 2)
    value_delta = np.abs(val - felt[2])

    mask = ((distance >= config.stick_colour_distance_min)
            | (value_delta >= config.stick_value_delta_min)).astype(np.uint8) * 255
    mask = cv2.bitwise_and(mask, region)

    for ball in balls:
        radius = max(1, int(round(ball.r * config.ball_exclusion_scale)))
        cv2.circle(mask, (int(round(ball.cx)), int(round(ball.cy))), radius, 0, -1)

    kernel = np.ones((3, 3), np.uint8)
    mask = cv2.morphologyEx(mask, cv2.MORPH_OPEN, kernel)
    return mask


def _line_from_points(points: np.ndarray) -> tuple[np.ndarray, np.ndarray, float, float, float]:
    """Fits a line to ``(y, x)`` points: returns (centre, direction, t_min, t_max, residual)."""
    xy = np.column_stack((points[:, 1], points[:, 0])).astype(np.float32)
    vx, vy, x0, y0 = cv2.fitLine(xy, cv2.DIST_L2, 0, 0.01, 0.01).ravel()
    direction = np.array([float(vx), float(vy)], np.float32)
    norm = float(np.hypot(direction[0], direction[1]))
    if norm <= 1e-6:
        direction = np.array([1.0, 0.0], np.float32)
    else:
        direction = direction / norm
    normal = np.array([-direction[1], direction[0]], np.float32)
    centre = np.array([float(x0), float(y0)], np.float32)

    offsets = xy - centre
    along = offsets @ direction
    across = offsets @ normal
    residual = float(np.sqrt(np.mean(across ** 2))) if across.size else 0.0
    return centre, direction, float(along.min()), float(along.max()), residual


def _component_candidates(
    mask: np.ndarray,
    radius: float,
    config: CueDetectionConfig,
    min_length_scale: float = 1.0,
) -> tuple[list[dict[str, Any]], dict[str, Any]]:
    """Long, thin, straight components of the non-cloth mask.

    A stick over the cloth is one solid bar, so this is the primary source. Components are gated
    on hard limits first (too short, too thick, longer than any stick can be) and only then
    fitted, so a whole-table edge can never be reported as a stick.
    """
    count, labels, stats, _ = cv2.connectedComponentsWithStats(mask, connectivity=8)
    candidates: list[dict[str, Any]] = []
    rejected_too_small = 0
    rejected_too_thick = 0
    rejected_length = 0

    for index in range(1, count):
        area = int(stats[index, cv2.CC_STAT_AREA])
        if area < config.min_component_area_px:
            rejected_too_small += 1
            continue

        points = np.argwhere(labels == index)
        if points.shape[0] < config.min_component_area_px:
            rejected_too_small += 1
            continue

        centre, direction, t_min, t_max, residual = _line_from_points(points)
        length = float(t_max - t_min)
        width = max(0.0, 2.0 * residual)

        if width > config.max_width_radii * radius:
            rejected_too_thick += 1
            continue
        if length < config.min_length_radii * radius * max(0.05, min_length_scale):
            rejected_length += 1
            continue
        if length > config.max_length_radii * radius:
            rejected_length += 1
            continue

        elongation = length / max(1.0, width)
        fill = float(area) / max(1.0, length * width)

        half = length / 2.0
        candidates.append({
            "centre": centre,
            "direction": direction,
            "p1": (float(centre[0] - direction[0] * half), float(centre[1] - direction[1] * half)),
            "p2": (float(centre[0] + direction[0] * half), float(centre[1] + direction[1] * half)),
            "length": length,
            "width": width,
            "residual": residual,
            "elongation": elongation,
            "fill": fill,
            "area": area,
            "source": "component",
            "support": 1,
        })

    notes = {
        "components": int(count) - 1,
        "rejected_small_components": rejected_too_small,
        "rejected_thick_components": rejected_too_thick,
        "rejected_length_components": rejected_length,
    }
    return candidates, notes


def _edge_candidates(
    grey: np.ndarray,
    mask: np.ndarray,
    radius: float,
    config: CueDetectionConfig,
) -> tuple[list[dict[str, Any]], dict[str, Any]]:
    """Straight edge segments (Hough) restricted to the non-cloth mask."""
    edges = cv2.Canny(grey, config.canny_low, config.canny_high)
    dilated = cv2.dilate(mask, np.ones((5, 5), np.uint8))
    edges = cv2.bitwise_and(edges, dilated)

    min_length = max(4, int(round(config.min_length_radii * radius * 0.6)))
    max_gap = max(2, int(round(config.hough_min_gap_radii * radius)))
    threshold = max(6, int(round(config.hough_threshold_radii * radius * 4.0)))

    lines = cv2.HoughLinesP(edges, 1, np.pi / 180.0, threshold,
                            minLineLength=min_length, maxLineGap=max_gap)
    segments: list[dict[str, Any]] = []
    if lines is not None:
        for line in lines:
            x1, y1, x2, y2 = (float(value) for value in line.ravel()[:4])
            length = math.hypot(x2 - x1, y2 - y1)
            if length < min_length:
                continue
            direction = np.array([(x2 - x1) / length, (y2 - y1) / length], np.float32)
            segments.append({
                "p1": (x1, y1),
                "p2": (x2, y2),
                "length": length,
                "direction": direction,
                "centre": np.array([(x1 + x2) / 2.0, (y1 + y2) / 2.0], np.float32),
            })

    return segments, {"edge_segments": len(segments)}


def _merge_segments(
    segments: Sequence[dict[str, Any]],
    radius: float,
    config: CueDetectionConfig,
) -> list[dict[str, Any]]:
    """Groups nearly collinear Hough segments into one candidate line."""
    used = [False] * len(segments)
    merged: list[dict[str, Any]] = []
    tolerance = math.radians(config.angle_tolerance_deg)
    offset_limit = config.collinear_offset_radii * radius

    for index in range(len(segments)):
        if used[index]:
            continue
        used[index] = True
        base = segments[index]
        group = [base]
        direction = base["direction"]

        for other_index in range(index + 1, len(segments)):
            if used[other_index]:
                continue
            other = segments[other_index]
            dot = abs(float(np.dot(direction, other["direction"])))
            angle = math.acos(max(-1.0, min(1.0, dot)))
            if angle > tolerance:
                continue
            normal = np.array([-direction[1], direction[0]], np.float32)
            offset = abs(float((other["centre"] - base["centre"]) @ normal))
            if offset > offset_limit:
                continue
            used[other_index] = True
            group.append(other)

        points = []
        for segment in group:
            points.append([segment["p1"][0], segment["p1"][1]])
            points.append([segment["p2"][0], segment["p2"][1]])
        xy = np.asarray(points, np.float32)
        centre, fitted, t_min, t_max, residual = _line_from_points(
            np.column_stack((xy[:, 1], xy[:, 0])))
        merged.append({
            "centre": centre,
            "direction": fitted,
            "length": float(t_max - t_min),
            "width": 0.0,
            "residual": residual,
            "elongation": float("inf"),
            "fill": 1.0,
            "area": 0,
            "source": "edges",
            "support": len(group),
        })

    return merged


def _trim_to_mask(
    candidate: dict[str, Any],
    mask: np.ndarray,
    radius: float,
) -> dict[str, Any]:
    """Cuts a fitted line back to the extent where the stick mask actually has pixels.

    A fitted line is often a little too long: merged Hough segments overshoot, and a group fit is
    only as good as its end points. Walking the line and keeping the first and last step that hits
    the mask removes that slack, and because the walk tolerates holes it also spans an occluder that
    split the shaft in two, which is what makes the reported tips and butts accurate.
    """
    direction = np.asarray(candidate["direction"], np.float32)
    centre = np.asarray(candidate["centre"], np.float32)
    half = 0.5 * float(candidate["length"])
    limit = half + 1.5 * radius
    height, width = mask.shape[:2]
    first: float | None = None
    last: float | None = None

    steps = int(math.ceil(2.0 * limit)) + 1
    for index in range(steps):
        offset = -limit + index
        point = centre + direction * offset
        x = int(round(float(point[0])))
        y = int(round(float(point[1])))
        if x < 1 or y < 1 or x >= width - 1 or y >= height - 1:
            continue
        hit = bool(mask[y, x] or mask[y - 1, x] or mask[y + 1, x]
                   or mask[y, x - 1] or mask[y, x + 1])
        if hit:
            if first is None:
                first = offset
            last = offset

    if first is None or last is None or (last - first) < 0.5 * radius:
        return candidate

    length = float(last - first)
    shift = 0.5 * (first + last)
    trimmed = dict(candidate)
    trimmed["centre"] = centre + direction * shift
    trimmed["length"] = length
    half_new = length / 2.0
    trimmed["p1"] = (float(trimmed["centre"][0] - direction[0] * half_new),
                     float(trimmed["centre"][1] - direction[1] * half_new))
    trimmed["p2"] = (float(trimmed["centre"][0] + direction[0] * half_new),
                     float(trimmed["centre"][1] + direction[1] * half_new))
    return trimmed


def _band_statistics(
    image: np.ndarray,
    grey: np.ndarray,
    centre: np.ndarray,
    direction: np.ndarray,
    length: float,
    radius: float,
    config: CueDetectionConfig,
) -> tuple[float, float]:
    """Mean band thickness and cross-band contrast, measured along the fitted line."""
    normal = np.array([-direction[1], direction[0]], np.float32)
    half = int(round(config.max_width_radii * radius))
    samples = max(3, int(min(48, max(3, length / max(1.0, radius * 0.75)))))

    widths: list[float] = []
    contrasts: list[float] = []

    for step in range(samples):
        fraction = (step + 0.5) / samples
        point = centre + direction * ((fraction - 0.5) * length)
        inside = 0
        values: list[float] = []
        for offset in range(-half, half + 1):
            location = point + normal * offset
            x = int(round(float(location[0])))
            y = int(round(float(location[1])))
            if x < 0 or y < 0 or y >= grey.shape[0] or x >= grey.shape[1]:
                continue
            values.append(float(grey[y, x]))
            if abs(offset) <= 1:
                inside += 1

        if len(values) < 3:
            continue

        ordered = np.asarray(values, np.float32)
        peak = float(ordered.max())
        trough = float(ordered.min())
        contrasts.append(abs(peak - trough))
        # Count how many samples along the normal stay within 20 % of the band's peak value.
        width = float(np.count_nonzero(ordered >= peak - max(6.0, 0.2 * (peak - trough))))
        widths.append(width)

    width = float(np.median(widths)) if widths else 0.0
    contrast = float(np.median(contrasts)) if contrasts else 0.0
    return width, contrast


def stick_candidates(
    image: np.ndarray,
    grey: np.ndarray,
    hsv: np.ndarray,
    mask: np.ndarray,
    radius: float,
    config: CueDetectionConfig | None = None,
    cue_ball: CueBallEvidence | None = None,
) -> tuple[list[dict[str, Any]], dict[str, Any]]:
    """Fits and scores straight stick candidates; best first.

    Two sources are combined: long thin connected components of the non-cloth mask (robust for a
    plain shaft over cloth) and merged Hough segments on the edges of that mask (robust for a stick
    broken into pieces by an occluder). Hard gates come first - shorter than ``min_length_radii``,
    thicker than ``max_width_radii`` or longer than ``max_length_radii`` - so a cloth edge can never
    be scored as a stick. Every surviving candidate carries the length, width, straightness,
    contrast, proximity and confidence it was scored with.
    """
    config = config or CueDetectionConfig()
    components, component_notes = _component_candidates(
        mask, radius, config, min_length_scale=0.35)
    segments, edge_notes = _edge_candidates(grey, mask, radius, config)

    # Components and edges go into the same grouping pass: when an occluder cuts the shaft in two,
    # the halves are still collinear and merge back into one line, so the gap does not shorten the
    # reported stick. Short pieces are only allowed in as bridge material - the length gate below
    # still applies to every candidate that gets scored.
    merged = _merge_segments(list(components) + segments, radius, config)

    candidates: list[dict[str, Any]] = []
    rejected_too_long = 0
    rejected_too_thick = 0
    rejected_too_short = 0

    for candidate in components + merged:
        candidate = _trim_to_mask(candidate, mask, radius)
        length = candidate["length"]
        if length > config.max_length_radii * radius:
            rejected_too_long += 1
            continue
        if length < config.min_length_radii * radius:
            rejected_too_short += 1
            continue

        measured_width, contrast = _band_statistics(
            image, grey, candidate["centre"], candidate["direction"],
            length, radius, config)

        # A connected component carries its own area, so its principal-axis width is the honest
        # thickness; the dark/light band test only adds information for merged edge segments,
        # where a faint low-contrast stick would otherwise be measured as arbitrarily wide.
        if candidate["source"] == "component":
            width = candidate["width"]
        else:
            width = max(measured_width, candidate["width"])

        if width > config.max_width_radii * radius:
            rejected_too_thick += 1
            continue

        # A 4-radius stub can only count as a stick if it is long *for its evidence*: the
        # normalizer stops at 60 % of the expected length, so short-but-clean stubs score high
        # enough to be reported (as `partial`), while a thin sliver of cloth texture does not.
        length_score = _normalise(length, 0.75 * config.min_length_radii * radius,
                                  config.expected_length_radii * 0.6 * radius)
        thinness = 1.0 - _normalise(width, max(config.min_width_px, 0.15 * radius),
                                    config.max_width_radii * radius)
        straightness = max(0.0, 1.0 - candidate["residual"] /
                           max(1.0, 0.35 * radius + 0.05 * length))
        contrast_score = _normalise(contrast, 8.0, 70.0)

        proximity = 0.0
        offset = None
        if cue_ball is not None:
            normal = np.array([-candidate["direction"][1], candidate["direction"][0]], np.float32)
            delta = np.array([cue_ball.cx, cue_ball.cy], np.float32) - candidate["centre"]
            offset = float(delta @ normal)
            proximity = 1.0 - _normalise(abs(offset), 0.0, config.search_radii * radius)

        total_weight = _weights_total(config, include_proximity=cue_ball is not None)
        score = (
            config.weight_stick_length * length_score
            + config.weight_stick_thinness * thinness
            + config.weight_stick_straightness * straightness
            + config.weight_stick_contrast * contrast_score
            + (config.weight_stick_proximity * proximity if cue_ball is not None else 0.0)
        ) / total_weight

        half = length / 2.0
        first = candidate["centre"] - candidate["direction"] * half
        second = candidate["centre"] + candidate["direction"] * half

        candidates.append({
            "endpoints": ((float(first[0]), float(first[1])),
                          (float(second[0]), float(second[1]))),
            "orientation_deg": float(math.degrees(math.atan2(
                candidate["direction"][1], candidate["direction"][0])) % 180.0),
            "length": float(length),
            "width": float(width),
            "confidence": float(np.clip(score, 0.0, 1.0)),
            "source": candidate["source"],
            "support": candidate["support"],
            "offset": offset,
            "components": {
                "length": round(length_score, 4),
                "thinness": round(thinness, 4),
                "straightness": round(straightness, 4),
                "contrast": round(contrast_score, 4),
                "proximity": round(proximity, 4),
            },
        })

    candidates, fused = _consolidate(candidates, radius, config)
    candidates.sort(key=lambda item: item["confidence"], reverse=True)
    notes = {
        **component_notes,
        **edge_notes,
        "merged_segments": len(merged),
        "stick_candidates": len(candidates),
        "fused_candidates": fused,
        "rejected_too_long": rejected_too_long,
        "rejected_too_thick": rejected_too_thick,
        "rejected_too_short": rejected_too_short,
    }
    return candidates, notes


def _consolidate(
    candidates: list[dict[str, Any]],
    radius: float,
    config: CueDetectionConfig,
) -> tuple[list[dict[str, Any]], int]:
    """Fuses candidates that describe the same physical line, keeping the union of their extents.

    A split shaft (occluder, shadow, a ball in front of it) yields one candidate per piece, and a
    piece that alone looks as convincing as the whole should not win. Candidates agreeing on angle
    and offset are therefore treated as one stick, and the reported endpoints span all of them.
    """
    tolerance = math.radians(config.angle_tolerance_deg)
    offset_limit = config.collinear_offset_radii * radius
    consolidated: list[dict[str, Any]] = []
    fused = 0

    for candidate in sorted(candidates, key=lambda item: item["confidence"], reverse=True):
        direction = np.array([math.cos(math.radians(candidate["orientation_deg"])),
                              math.sin(math.radians(candidate["orientation_deg"]))], np.float32)
        centre = np.array([
            (candidate["endpoints"][0][0] + candidate["endpoints"][1][0]) / 2.0,
            (candidate["endpoints"][0][1] + candidate["endpoints"][1][1]) / 2.0], np.float32)
        normal = np.array([-direction[1], direction[0]], np.float32)

        match = None
        for entry in consolidated:
            other_direction = np.array([
                math.cos(math.radians(entry["orientation_deg"])),
                math.sin(math.radians(entry["orientation_deg"]))], np.float32)
            angle = math.acos(max(-1.0, min(1.0, abs(float(direction @ other_direction)))))
            if angle > tolerance:
                continue
            other_centre = np.array([
                (entry["endpoints"][0][0] + entry["endpoints"][1][0]) / 2.0,
                (entry["endpoints"][0][1] + entry["endpoints"][1][1]) / 2.0], np.float32)
            if abs(float((centre - other_centre) @ normal)) > offset_limit:
                continue
            match = entry
            break

        if match is None:
            consolidated.append(dict(candidate))
            continue

        fused += 1
        axis = np.array([math.cos(math.radians(match["orientation_deg"])),
                         math.sin(math.radians(match["orientation_deg"]))], np.float32)
        anchor = np.array([
            (match["endpoints"][0][0] + match["endpoints"][1][0]) / 2.0,
            (match["endpoints"][0][1] + match["endpoints"][1][1]) / 2.0], np.float32)
        projections = [float((np.array(point, np.float32) - anchor) @ axis)
                       for point in (match["endpoints"] + candidate["endpoints"])]
        low, high = min(projections), max(projections)
        first = anchor + axis * low
        second = anchor + axis * high
        match["endpoints"] = ((float(first[0]), float(first[1])),
                              (float(second[0]), float(second[1])))
        match["length"] = float(high - low)
        match["confidence"] = max(match["confidence"], candidate["confidence"])
        match["support"] = int(match["support"]) + int(candidate["support"])
        match["width"] = min(float(match["width"]), float(candidate["width"]))
        if match["offset"] is None:
            match["offset"] = candidate["offset"]
        match["components"] = {
            key: max(match["components"][key], candidate["components"][key])
            for key in match["components"]
        }

    return consolidated, fused


def _endpoint_order(cue_ball: CueBallEvidence | None,
                    endpoints: tuple[tuple[float, float], tuple[float, float]]
                    ) -> tuple[tuple[float, float], tuple[float, float]]:
    """Orders endpoints so the first one is the end nearer the cue ball (or the left/top end)."""
    first, second = endpoints
    if cue_ball is not None:
        d_first = math.hypot(first[0] - cue_ball.cx, first[1] - cue_ball.cy)
        d_second = math.hypot(second[0] - cue_ball.cx, second[1] - cue_ball.cy)
        return (first, second) if d_first <= d_second else (second, first)

    return (first, second) if (first[0], first[1]) <= (second[0], second[1]) else (second, first)


def _truncation(
    endpoints: tuple[tuple[float, float], tuple[float, float]],
    frame_shape: tuple[int, int],
    boundary: np.ndarray | None,
    region_margin_px: float,
    config: CueDetectionConfig,
) -> tuple[bool, str]:
    """Reports whether the visible stick is cut off, and by what.

    Two ways a stick is cut off: an endpoint reaches the captured image border, or it reaches the
    edge of the playable cloth (the mask stops at the cushion, so a stick continuing over the rail
    ends there). Either way the reported endpoints are only the visible part.
    """
    height, width = frame_shape[:2]
    border = max(1.0, float(config.frame_border_px))
    polygon = None if boundary is None else np.asarray(boundary, np.float32)
    limit = max(1.0, float(region_margin_px)) + 1.5

    for x, y in endpoints:
        if x <= border or y <= border or x >= width - 1 - border or y >= height - 1 - border:
            return True, "the stick reaches the edge of the captured frame"
        if polygon is not None and polygon.shape[0] >= 3:
            outside = float(cv2.pointPolygonTest(polygon, (float(x), float(y)), True))
            if outside < limit:
                return True, "the stick reaches the edge of the playable cloth"

    return False, ""


def _build_stick(
    candidate: dict[str, Any],
    cue_ball: CueBallEvidence | None,
    radius: float,
    config: CueDetectionConfig,
    truncated: bool = False,
) -> CueStick:
    endpoints = _endpoint_order(cue_ball, candidate["endpoints"])
    visible = float(np.clip(
        candidate["length"] / max(1.0, config.expected_length_radii * radius), 0.0, 1.0))

    tip = None
    butt = None
    offset = candidate["offset"]
    if cue_ball is not None:
        tip = endpoints[0]
        butt = endpoints[1]

    return CueStick(
        endpoints=endpoints,
        orientation_deg=candidate["orientation_deg"],
        length_px=candidate["length"],
        width_px=candidate["width"],
        confidence=candidate["confidence"],
        visible_fraction=visible,
        tip=tip,
        butt=butt,
        offset_from_cue_px=abs(offset) if offset is not None else None,
        truncated=bool(truncated),
    )


def _decide_stick(
    candidates: Sequence[dict[str, Any]],
    cue_ball: CueBallEvidence | None,
    radius: float,
    config: CueDetectionConfig,
    frame_shape: tuple[int, int],
    boundary: np.ndarray | None = None,
) -> tuple[str, dict[str, Any] | None, str, list[str], bool]:
    """Turns the stick ranking into (status, best candidate, reason, notes, truncated)."""
    notes: list[str] = []
    region_margin = radius * config.stick_margin_radii

    if not candidates:
        return STICK_NOT_FOUND, None, "no straight, thin, stick-like structure was found", notes, False

    eligible = list(candidates)
    if cue_ball is not None:
        limit = config.search_radii * radius
        near = [item for item in eligible if item["offset"] is not None and abs(item["offset"]) <= limit]
        rejected = len(eligible) - len(near)
        if rejected:
            notes.append(f"rejected {rejected} stick-like structure(s) far from the cue ball")
        eligible = near

    if not eligible:
        return (STICK_NOT_FOUND, None,
                "no stick-like structure was found near the cue ball", notes, False)

    best = eligible[0]
    if best["confidence"] < config.min_stick_confidence:
        return (STICK_NOT_FOUND, None,
                f"the best stick candidate scores only {best['confidence']:.2f}", notes, False)

    for other in eligible[1:]:
        if best["confidence"] - other["confidence"] >= config.stick_margin:
            break
        separation = abs((best["orientation_deg"] % 180.0) - (other["orientation_deg"] % 180.0))
        separation = min(separation, 180.0 - separation)
        if separation >= config.ambiguous_angle_separation_deg:
            notes.append(
                f"two stick candidates score within {config.stick_margin:.2f} at "
                f"{separation:.0f} degrees apart")
            return (STICK_AMBIGUOUS, best,
                    "two plausible sticks disagree on the angle", notes, False)

    truncated, truncation_reason = _truncation(
        _endpoint_order(cue_ball, best["endpoints"]), frame_shape, boundary,
        region_margin, config)
    visible = best["length"] / max(1.0, config.expected_length_radii * radius)

    if truncated:
        notes.append(truncation_reason)
        return (STICK_PARTIAL, best, f"partial stick: {truncation_reason}", notes, True)

    if visible < config.partial_fraction:
        return (STICK_PARTIAL, best,
                "the stick is visible but shorter than the expected full length", notes, False)

    return STICK_DETECTED, best, "one stick-like structure dominates the frame", notes, False


def _association(cue_ball: CueBallEvidence | None,
                 candidate: dict[str, Any] | None,
                 radius: float,
                 config: CueDetectionConfig) -> tuple[str, float | None]:
    """How the stick relates to the cue ball, using the image only."""
    if cue_ball is None or candidate is None:
        return ASSOCIATION_NONE, None

    endpoints = _endpoint_order(cue_ball, candidate["endpoints"])
    offset = candidate["offset"]
    if offset is None:
        return ASSOCIATION_NONE, None

    offset_abs = abs(offset)
    if offset_abs > config.association_max_offset_radii * radius:
        return ASSOCIATION_NONE, offset_abs

    nearest = endpoints[0]
    gap = math.hypot(nearest[0] - cue_ball.cx, nearest[1] - cue_ball.cy)
    if gap - cue_ball.r <= config.tip_gap_max_radii * radius:
        return ASSOCIATION_TIP_AT_BALL, offset_abs

    return ASSOCIATION_LINE_THROUGH_BALL, offset_abs


# --------------------------------------------------------------------------- #
# Detection
# --------------------------------------------------------------------------- #
def detect_cue(
    image: np.ndarray,
    config: CueDetectionConfig | None = None,
    capture_timestamp: str | None = None,
    ball_result: "_balls.BallDetectionResult" | None = None,
    ball_config: "_balls.BallDetectionConfig" | None = None,
) -> CueDetectionResult:
    """Finds the likely cue ball and the visible cue stick in ``image``.

    ``ball_result`` lets a caller reuse an existing ball detection (the normal case in the shell:
    the tracker already has one). Nothing is inferred beyond what the pixels support: there is no
    shot direction, no target and no physics in the result.
    """
    config = config or CueDetectionConfig()
    captured_at = capture_timestamp or _now_iso()

    validation_error = _validate_image(image, config)
    if validation_error:
        return CueDetectionResult(
            status=STATUS_INVALID_INPUT,
            captured_at=captured_at,
            processed_at=_now_iso(),
            diagnostics={"reason": validation_error},
            error=validation_error,
        )

    try:
        balls = ball_result
        if balls is None:
            ball_config = ball_config or _balls.BallDetectionConfig(max_balls=config.max_balls)
            balls = _balls.detect_balls(image, ball_config, capture_timestamp=captured_at)

        if balls.status == _balls.STATUS_NO_TABLE:
            return CueDetectionResult(
                status=STATUS_NO_TABLE,
                ball_status=balls.status,
                table_status=balls.table_status,
                table_confidence=float(balls.table_confidence),
                captured_at=captured_at,
                processed_at=_now_iso(),
                diagnostics={
                    "reason": ("the playable surface was not found, so no cue evidence exists"),
                },
                error=balls.error,
            )

        if balls.status in (_balls.STATUS_INVALID_INPUT, _balls.STATUS_PROCESSING_ERROR):
            return CueDetectionResult(
                status=STATUS_PROCESSING_ERROR,
                ball_status=balls.status,
                table_status=balls.table_status,
                table_confidence=float(balls.table_confidence),
                captured_at=captured_at,
                processed_at=_now_iso(),
                diagnostics={
                    "reason": "the ball detector failed, so the cue was never examined",
                    "ball_error": balls.error,
                },
                error=balls.error,
            )

        if not balls.boundary:
            return CueDetectionResult(
                status=STATUS_NO_TABLE,
                ball_status=balls.status,
                table_status=balls.table_status,
                table_confidence=float(balls.table_confidence),
                captured_at=captured_at,
                processed_at=_now_iso(),
                diagnostics={"reason": "the ball detector reported no playable region"},
                error=balls.error,
            )

        boundary = np.asarray(balls.boundary, np.float32)
        expected_radius = float(balls.expected_radius) or 8.0
        radius = expected_radius

        hsv = cv2.cvtColor(image, cv2.COLOR_BGR2HSV)
        grey = cv2.GaussianBlur(cv2.cvtColor(image, cv2.COLOR_BGR2GRAY), (5, 5), 1.2)

        region = _playable_region(image.shape[:2], boundary, radius * config.stick_margin_radii)
        if cv2.countNonZero(region) == 0:
            return CueDetectionResult(
                status=STATUS_PROCESSING_ERROR,
                ball_status=balls.status,
                ball_count=len(balls.balls),
                boundary=tuple((float(x), float(y)) for x, y in boundary),
                table_status=balls.table_status,
                table_confidence=float(balls.table_confidence),
                expected_radius=radius,
                captured_at=captured_at,
                processed_at=_now_iso(),
                diagnostics={"reason": "the playable region is empty"},
                error="the playable region is empty after applying the cushion margin",
            )

        felt = _median_hsv(hsv, region)

        candidates = cue_ball_candidates(balls.balls, hsv, radius, config)
        cue_status, cue_ball, runner_up, cue_reason = _decide_cue_ball(candidates, config)

        cue_reference = cue_ball if cue_status != CUE_BALL_NOT_FOUND else None

        # The mesh only needs to cover the cloth plus a small margin: a cue over the table lies on
        # the cloth, and keeping the rail/background out stops whole-frame edges from being fitted.
        mask = _stick_mask(hsv, felt, region, balls.balls, radius, config)

        stick_options, stick_notes = stick_candidates(
            image, grey, hsv, mask, radius, config, cue_reference)

        stick_status, best, stick_reason, decision_notes, stick_truncated = _decide_stick(
            stick_options, cue_reference, radius, config, image.shape[:2], boundary)
        stick_notes = {**stick_notes, "decision": decision_notes}

        stick = None
        association = ASSOCIATION_NONE
        if best is not None and stick_status in (STICK_DETECTED, STICK_PARTIAL, STICK_AMBIGUOUS):
            stick = _build_stick(best, cue_reference, radius, config, stick_truncated)
            association, offset = _association(cue_reference, best, radius, config)
            if offset is not None:
                stick.offset_from_cue_px = offset

        status, overall_reason = _overall_status(
            cue_status, stick_status, association, cue_reason, stick_reason, config)

        diagnostics: dict[str, Any] = {
            "cue_reason": cue_reason,
            "stick_reason": stick_reason,
            "overall_reason": overall_reason,
            "cue_candidates": [
                {"cx": round(item.cx, 1), "cy": round(item.cy, 1),
                 "confidence": round(item.confidence, 3)}
                for item in candidates[:4]
            ],
            "felt_hsv": [round(value, 2) for value in felt],
            "expected_radius": round(radius, 2),
            "stick_mask_px": int(cv2.countNonZero(mask)),
            "stick": stick_notes,
            "top_stick_candidates": [
                {"orientation_deg": round(item["orientation_deg"], 1),
                 "length_px": round(item["length"], 1),
                 "confidence": round(item["confidence"], 3),
                 "source": item["source"],
                 "components": item["components"]}
                for item in stick_options[:3]
            ],
            "ball_diagnostics": {"status": balls.status, "count": len(balls.balls)},
        }

        error = None
        if status == STATUS_AMBIGUOUS:
            error = overall_reason
        elif status == STATUS_NO_CUE:
            error = overall_reason
        elif stick_status == STICK_AMBIGUOUS:
            error = stick_reason

        return CueDetectionResult(
            status=status,
            cue_ball_status=cue_status,
            stick_status=stick_status,
            association=association,
            cue_ball=cue_ball,
            runner_up=runner_up,
            stick=stick,
            ball_status=balls.status,
            ball_count=len(balls.balls),
            boundary=tuple((float(x), float(y)) for x, y in boundary),
            table_status=balls.table_status,
            table_confidence=float(balls.table_confidence),
            expected_radius=radius,
            captured_at=captured_at,
            processed_at=_now_iso(),
            diagnostics=diagnostics,
            error=error,
        )

    except Exception as exc:  # noqa: BLE001 - a detector failure is a status, never a crash
        return CueDetectionResult(
            status=STATUS_PROCESSING_ERROR,
            captured_at=captured_at,
            processed_at=_now_iso(),
            diagnostics={"reason": f"unexpected error: {exc}"},
            error=f"the cue detector failed: {exc}",
        )


def _overall_status(
    cue_status: str,
    stick_status: str,
    association: str,
    cue_reason: str,
    stick_reason: str,
    config: CueDetectionConfig,
) -> tuple[str, str]:
    """Combines the two answers into one status without ever inventing certainty."""
    if cue_status == CUE_BALL_DETECTED:
        if stick_status == STICK_NOT_FOUND:
            return (STATUS_CUE_DETECTED,
                    "cue ball identified; no stick was visible in this frame")
        if stick_status == STICK_AMBIGUOUS:
            return STATUS_AMBIGUOUS, stick_reason
        if association == ASSOCIATION_NONE:
            return (STATUS_AMBIGUOUS,
                    "a stick-like structure was found but it is not aligned with the cue ball")
        return STATUS_CUE_DETECTED, "cue ball and stick agree"

    if cue_status == CUE_BALL_AMBIGUOUS:
        return STATUS_AMBIGUOUS, cue_reason

    # No confident cue ball. A visible stick keeps the frame out of "no cue".
    if stick_status in (STICK_DETECTED, STICK_PARTIAL, STICK_AMBIGUOUS):
        return (STATUS_AMBIGUOUS,
                "a stick is visible but no ball can be identified as the cue ball")

    return STATUS_NO_CUE, cue_reason


# --------------------------------------------------------------------------- #
# Debug rendering (never mixed with detection output in the app)
# --------------------------------------------------------------------------- #
def render_debug(image: np.ndarray, result: CueDetectionResult) -> tuple[np.ndarray, bool]:
    """Draws the cue evidence. Returns ``(image, drew_something)``."""
    canvas = image.copy()
    if canvas.ndim == 2:
        canvas = cv2.cvtColor(canvas, cv2.COLOR_GRAY2BGR)

    drew = False

    if result.runner_up is not None and result.cue_ball is not None:
        for candidate, colour in ((result.runner_up, (140, 140, 140)),):
            cv2.circle(canvas, (int(round(candidate.cx)), int(round(candidate.cy))),
                       int(round(candidate.r + 3)), colour, 1, cv2.LINE_AA)
            drew = True

    if result.cue_ball is not None:
        ball = result.cue_ball
        centre = (int(round(ball.cx)), int(round(ball.cy)))
        colour = (255, 120, 255) if result.cue_ball_status == CUE_BALL_DETECTED else (180, 160, 220)
        cv2.circle(canvas, centre, int(round(ball.r + 4)), colour, 2, cv2.LINE_AA)
        label = f"cue {ball.confidence:.2f} {result.cue_ball_status}"
        cv2.putText(canvas, label, (centre[0] - int(ball.r), centre[1] - int(ball.r + 8)),
                    cv2.FONT_HERSHEY_SIMPLEX, 0.4, colour, 1, cv2.LINE_AA)
        drew = True

    if result.stick is not None:
        stick = result.stick
        first = (int(round(stick.endpoints[0][0])), int(round(stick.endpoints[0][1])))
        second = (int(round(stick.endpoints[1][0])), int(round(stick.endpoints[1][1])))
        colour = (255, 120, 255) if result.stick_status == STICK_DETECTED else (150, 190, 220)
        cv2.line(canvas, first, second, colour, 2, cv2.LINE_AA)
        for point in (first, second):
            cv2.circle(canvas, point, 3, colour, -1, cv2.LINE_AA)
        label = (f"stick {stick.confidence:.2f} {stick.orientation_deg:.0f}deg "
                 f"{result.stick_status} {result.association}")
        cv2.putText(canvas, label, (first[0] + 6, first[1] + 14),
                    cv2.FONT_HERSHEY_SIMPLEX, 0.4, colour, 1, cv2.LINE_AA)
        drew = True

    cv2.putText(canvas, f"{result.status} | balls {result.ball_count}", (8, 18),
                cv2.FONT_HERSHEY_SIMPLEX, 0.5, (255, 255, 255), 1, cv2.LINE_AA)
    return canvas, drew


# --------------------------------------------------------------------------- #
# CLI
# --------------------------------------------------------------------------- #
def _load_config(path: str | None) -> CueDetectionConfig:
    if not path:
        return CueDetectionConfig()
    data = json.loads(Path(path).read_text(encoding="utf-8"))
    if not isinstance(data, dict):
        raise ValueError("the config file must contain a JSON object")
    return CueDetectionConfig.from_dict(data)


def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Identify the cue ball and estimate the visible cue stick.")
    parser.add_argument("--input", required=True, help="captured frame (PNG/BMP/JPEG)")
    parser.add_argument("--json", help="write the structured result here (default: stdout)")
    parser.add_argument("--debug-png", help="write a debug image here")
    parser.add_argument("--config", help="JSON config override")
    parser.add_argument("--min-confidence", type=float,
                        help="override min_cue_ball_confidence")
    parser.add_argument("--captured-at", help="ISO timestamp of the capture")
    parser.add_argument("--quiet", action="store_true", help="do not print a summary")
    args = parser.parse_args(argv)

    try:
        config = _load_config(args.config)
        if args.min_confidence is not None:
            if not 0.0 <= args.min_confidence <= 1.0:
                raise ValueError("--min-confidence must be within [0, 1]")
            config = replace(config, min_cue_ball_confidence=args.min_confidence,
                             cue_ball_ambiguous_floor=min(config.cue_ball_ambiguous_floor,
                                                          args.min_confidence))
    except (OSError, ValueError, json.JSONDecodeError) as exc:
        print(f"config error: {exc}", file=sys.stderr)
        return EXIT_CODES[STATUS_INVALID_INPUT]

    image = cv2.imread(args.input, cv2.IMREAD_COLOR) if args.input else None
    if image is None:
        result = CueDetectionResult(
            status=STATUS_INVALID_INPUT,
            error=f"could not read image: {args.input}",
            diagnostics={"reason": f"could not read image: {args.input}"},
        )
    else:
        result = detect_cue(image, config, capture_timestamp=args.captured_at)

    payload = json.dumps(result.as_dict(), indent=2)
    if args.json:
        Path(args.json).write_text(payload, encoding="utf-8")
    elif not args.quiet:
        print(payload)

    if args.debug_png and image is not None:
        debug, _ = render_debug(image, result)
        cv2.imwrite(args.debug_png, debug)

    if not args.quiet:
        print(result.status, file=sys.stderr)

    return EXIT_CODES.get(result.status, EXIT_CODES[STATUS_PROCESSING_ERROR])


if __name__ == "__main__":
    raise SystemExit(main())
