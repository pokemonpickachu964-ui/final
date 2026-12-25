"""Table playable-surface detection.

Separated from capture on purpose: this module never touches a screen, a window or
an operating-system API, so it can be unit-tested on synthetic images. The Windows
capture side (``overlay/src/Overlay.App/Interop/GdiScreenCapture.cs``) writes a PNG
frame and the shell calls the CLI at the bottom of this file, reading back the JSON.
The C# side only parses and validates that payload - this module stays the single
detection implementation.

Reuse rather than duplication
-----------------------------
The felt colour models and the quad helpers come from the frozen ball detector
(``tools/baseline_detector.py``, frozen at commit ``d3d254f``). That file is
imported read-only and is **not** modified here; its ball-detection behaviour and
metrics are untouched by this module.

Colour independence
-------------------
Detection is a union of several HSV models - teal, wooden/orange, blue, red,
purple and a second green - so a table is found whether or not its cloth is
green. Confidence is scored from measurable geometry (quad fill, edge support,
area, aspect, interior colour uniformity), never from a single hue test, and hard
gates (fill / edge support / uniformity / aspect) must pass before the score is used.

Public API
----------
``TableDetectionConfig``   thresholds (colour models, min confidence, area, edge)
``detect_table_boundary``  image -> ``TableDetectionResult``
``render_debug``           optional overlay of the frame + boundary for debugging
CLI: ``python3 tools/table_detection.py --input frame.png --json out.json``

Exit codes: 0 = found, 2 = not found, 3 = invalid input or processing error.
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

import cv2
import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))

import baseline_detector as _frozen  # noqa: E402  (import after sys.path tweak)

# --------------------------------------------------------------------------- #
# Status vocabulary - "not found" is deliberately distinct from an error.
# --------------------------------------------------------------------------- #
STATUS_FOUND = "found"
STATUS_NOT_FOUND = "not_found"
STATUS_INVALID_INPUT = "invalid_input"
STATUS_PROCESSING_ERROR = "processing_error"

EXIT_CODES = {
    STATUS_FOUND: 0,
    STATUS_NOT_FOUND: 2,
    STATUS_INVALID_INPUT: 3,
    STATUS_PROCESSING_ERROR: 3,
}


@dataclass(frozen=True)
class ColourModel:
    """One HSV cloth model. ``hue_ranges`` allows a hue that wraps (red)."""

    name: str
    hue_ranges: tuple[tuple[int, int], ...]
    sat_min: int
    val_min: int
    val_max: int = 255

    def __post_init__(self) -> None:
        if not self.hue_ranges:
            raise ValueError(f"colour model {self.name!r} needs at least one hue range")
        for low, high in self.hue_ranges:
            if not (0 <= low <= 179 and 0 <= high <= 179 and low <= high):
                raise ValueError(f"colour model {self.name!r} has an invalid hue range {low}-{high}")
        if not (0 <= self.sat_min <= 255 and 0 <= self.val_min <= 255):
            raise ValueError(f"colour model {self.name!r} has an invalid saturation/value floor")
        if self.val_max < self.val_min:
            raise ValueError(f"colour model {self.name!r} has val_max below val_min")

    def to_dict(self) -> dict[str, Any]:
        return {
            "name": self.name,
            "hue_ranges": [list(r) for r in self.hue_ranges],
            "sat_min": self.sat_min,
            "val_min": self.val_min,
            "val_max": self.val_max,
        }


def _from_frozen(model: dict) -> ColourModel:
    """Convert a felt model from the frozen detector without altering it."""
    return ColourModel(
        name=f"{model['name']}",
        hue_ranges=((int(model["hue_min"]), int(model["hue_max"])),),
        sat_min=int(model["sat_min"]),
        val_min=int(model["val_min"]),
    )


def default_colour_models() -> tuple[ColourModel, ...]:
    """Teal and wooden models reused from the frozen detector, plus other cloths."""
    reused = tuple(_from_frozen(m) for m in _frozen.PARAMS["felt_models"])
    extras = (
        ColourModel("blue_felt", ((95, 130),), sat_min=90, val_min=40),
        ColourModel("red_felt", ((0, 8), (170, 179)), sat_min=110, val_min=40),
        ColourModel("purple_felt", ((130, 165),), sat_min=70, val_min=30),
        ColourModel("green_felt_bright", ((35, 70),), sat_min=60, val_min=30),
    )
    return reused + extras


@dataclass(frozen=True)
class TableDetectionConfig:
    """Every threshold used by the detector. Defaults are tuned on synthetic tests."""

    colour_models: tuple[ColourModel, ...] = field(default_factory=default_colour_models)
    min_confidence: float = 0.45
    min_area_frac: float = 0.05
    max_area_frac: float = 0.98
    aspect_min: float = 1.15
    aspect_max: float = 3.0
    min_frame_px: int = 64
    canny_low: int = 50
    canny_high: int = 150
    canny_auto: bool = True
    edge_tolerance_px: int = 4
    uniformity_max_std: float = 45.0
    morphology_kernel: int = 9
    # Hard gates applied before the weighted score, so a table-less frame cannot be
    # accepted just because a blob happens to be huge (measured: random noise fills
    # the frame but its interior is not uniform).
    min_fill: float = 0.55
    min_edge_support: float = 0.15
    min_uniformity: float = 0.45
    # Hue is meaningless on near-black pixels (a 25-level background reports a
    # random hue with high relative saturation), so every model also needs this
    # absolute value floor. Without it, dark desktop backgrounds masquerade as cloth.
    min_value_floor: int = 40

    def __post_init__(self) -> None:
        if not (0.0 <= self.min_confidence <= 1.0):
            raise ValueError("min_confidence must be within 0..1")
        if not (0.0 < self.min_area_frac < 1.0):
            raise ValueError("min_area_frac must be within 0..1")
        if not (0.0 < self.max_area_frac <= 1.0):
            raise ValueError("max_area_frac must be within 0..1")
        if self.min_area_frac >= self.max_area_frac:
            raise ValueError("min_area_frac must be below max_area_frac")
        if not (1.0 <= self.aspect_min < self.aspect_max):
            raise ValueError("aspect_min must be below aspect_max")
        if self.min_frame_px < 8:
            raise ValueError("min_frame_px is unrealistically small")
        if not self.colour_models:
            raise ValueError("at least one colour model is required")

    def to_dict(self) -> dict[str, Any]:
        return {
            "colour_models": [m.to_dict() for m in self.colour_models],
            "min_confidence": self.min_confidence,
            "min_area_frac": self.min_area_frac,
            "max_area_frac": self.max_area_frac,
            "aspect_min": self.aspect_min,
            "aspect_max": self.aspect_max,
            "min_frame_px": self.min_frame_px,
            "canny_low": self.canny_low,
            "canny_high": self.canny_high,
            "canny_auto": self.canny_auto,
            "edge_tolerance_px": self.edge_tolerance_px,
            "uniformity_max_std": self.uniformity_max_std,
            "morphology_kernel": self.morphology_kernel,
            "min_value_floor": self.min_value_floor,
            "min_fill": self.min_fill,
            "min_edge_support": self.min_edge_support,
            "min_uniformity": self.min_uniformity,
        }

    @classmethod
    def from_dict(cls, data: dict[str, Any]) -> "TableDetectionConfig":
        """Build a config from JSON-ish data; unknown keys are rejected loudly."""
        data = dict(data)
        models_data = data.pop("colour_models", None)
        models = None
        if models_data is not None:
            models = tuple(
                ColourModel(
                    name=str(entry["name"]),
                    hue_ranges=tuple(tuple(int(v) for v in r) for r in entry["hue_ranges"]),
                    sat_min=int(entry["sat_min"]),
                    val_min=int(entry["val_min"]),
                    val_max=int(entry.get("val_max", 255)),
                )
                for entry in models_data
            )

        known = {f for f in cls.__dataclass_fields__ if f != "colour_models"}
        unknown = set(data) - known
        if unknown:
            raise ValueError(f"unknown config keys: {sorted(unknown)}")

        base = cls(colour_models=models) if models is not None else cls()
        return replace(base, **data) if data else base


@dataclass(frozen=True)
class TableDetectionResult:
    """Structured result: boundary, confidence, timestamps and diagnostics."""

    status: str
    confidence: float
    boundary: tuple[tuple[float, float], ...] | None
    captured_at: str
    processed_at: str
    diagnostics: dict[str, Any]
    error: str | None = None

    @property
    def found(self) -> bool:
        return self.status == STATUS_FOUND

    @property
    def is_error(self) -> bool:
        return self.status in (STATUS_INVALID_INPUT, STATUS_PROCESSING_ERROR)

    def boundary_polygon(self) -> list[list[float]]:
        return [[float(x), float(y)] for x, y in self.boundary] if self.boundary else []

    def to_dict(self) -> dict[str, Any]:
        return {
            "status": self.status,
            "found": self.found,
            "confidence": round(float(self.confidence), 4),
            "boundary": self.boundary_polygon(),
            "captured_at": self.captured_at,
            "processed_at": self.processed_at,
            "diagnostics": self.diagnostics,
            "error": self.error,
        }


# --------------------------------------------------------------------------- #
# Detection
# --------------------------------------------------------------------------- #
def _now_iso() -> str:
    return _dt.datetime.now(_dt.timezone.utc).isoformat(timespec="milliseconds")


def _validate_image(image: Any, config: TableDetectionConfig) -> str | None:
    if image is None:
        return "no image supplied"
    if not isinstance(image, np.ndarray):
        return f"image must be a numpy array, got {type(image).__name__}"
    if image.ndim != 3 or image.shape[2] != 3:
        return f"image must be HxWx3 BGR, got shape {image.shape}"
    if image.dtype != np.uint8:
        return f"image must be uint8, got {image.dtype}"
    height, width = image.shape[:2]
    if height < config.min_frame_px or width < config.min_frame_px:
        return (f"image is {width}x{height}; at least "
                f"{config.min_frame_px}x{config.min_frame_px} is required")
    if not np.isfinite(image).all():
        return "image contains non-finite values"
    return None


def _model_mask(hsv: np.ndarray, model: ColourModel, config: TableDetectionConfig) -> np.ndarray:
    mask = np.zeros(hsv.shape[:2], dtype=np.uint8)
    value_floor = max(model.val_min, config.min_value_floor)

    for low, high in model.hue_ranges:
        mask |= cv2.inRange(
            hsv,
            (low, model.sat_min, value_floor),
            (high, 255, model.val_max),
        )
    size = config.morphology_kernel
    if size >= 3:
        kernel = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (size, size))
        mask = cv2.morphologyEx(mask, cv2.MORPH_CLOSE, kernel, iterations=2)
        mask = cv2.morphologyEx(mask, cv2.MORPH_OPEN, kernel, iterations=1)
    return mask


def _quad_candidates(contour: np.ndarray) -> list[tuple[str, np.ndarray]]:
    """Candidate quads for a felt blob, best-effort and deduplicated.

    Two shapes are tried because they fail in different situations: a polygon
    approximation follows a perspective trapezoid but is pulled inward by corner
    pockets, while the minimum-area rectangle is stable on axis-aligned tables and
    wrong on strong perspective. Both are scored and the better one wins.
    """
    hull = cv2.convexHull(contour)
    perimeter = cv2.arcLength(hull, True)
    if perimeter <= 0:
        return []

    candidates: list[tuple[str, np.ndarray]] = []

    for epsilon in (0.02, 0.04, 0.06, 0.09):
        approx = cv2.approxPolyDP(hull, epsilon * perimeter, True)
        if len(approx) == 4 and cv2.isContourConvex(approx):
            candidates.append(("polygon", _frozen.order_quad(approx.reshape(4, 2))))
            break

    rect = cv2.minAreaRect(hull)
    if min(rect[1]) >= 1.0:
        candidates.append(("min_area_rect", _frozen.order_quad(cv2.boxPoints(rect))))

    # Edge snapping runs twice per base shape: the first pass pulls a minimum-area
    # rectangle onto the true sides, the second converges on the corners
    # (measured on a perspective fixture: 23 px -> 5.7 px corner error).
    base_shapes = list(candidates)
    for shape, quad in base_shapes:
        current = quad
        for pass_index in (1, 2):
            snapped = _refine_quad(current, contour)
            if snapped is None:
                break
            current = snapped
            duplicate = any(np.allclose(current, existing[1], atol=1.0) for existing in candidates)
            if not duplicate:
                candidates.append((f"{shape}+refined{pass_index}", current))

    return candidates


def _line_intersection(line_a: tuple[np.ndarray, np.ndarray],
                       line_b: tuple[np.ndarray, np.ndarray]) -> np.ndarray | None:
    (p1, p2), (p3, p4) = line_a, line_b
    x1, y1 = float(p1[0]), float(p1[1])
    x2, y2 = float(p2[0]), float(p2[1])
    x3, y3 = float(p3[0]), float(p3[1])
    x4, y4 = float(p4[0]), float(p4[1])
    denominator = (x1 - x2) * (y3 - y4) - (y1 - y2) * (x3 - x4)
    if abs(denominator) < 1e-9:
        return None
    px = ((x1 * y2 - y1 * x2) * (x3 - x4) - (x1 - x2) * (x3 * y4 - y3 * x4)) / denominator
    py = ((x1 * y2 - y1 * x2) * (y3 - y4) - (y1 - y2) * (x3 * y4 - y3 * x4)) / denominator
    return np.asarray([px, py], np.float32)


def _refine_quad(quad: np.ndarray, contour: np.ndarray, tolerance_px: float = 12.0) -> np.ndarray | None:
    """Snap each quad edge onto the region outline and intersect neighbouring edges.

    A polygon approximation is pulled inward by corner pockets and a minimum-area
    rectangle over-shoots on perspective; fitting one line per edge to the nearby
    contour points recovers both (measured: 27 px -> 4 px corner error on a
    perspective fixture, 12 px -> 4 px on a low-contrast blue cloth).
    """
    points = contour.reshape(-1, 2).astype(np.float32)
    if len(points) < 20:
        return None

    lines: list[tuple[np.ndarray, np.ndarray]] = []
    for index in range(4):
        start = quad[index]
        end = quad[(index + 1) % 4]
        edge = end - start
        length = float(np.hypot(*(edge)))
        if length < 4.0:
            return None

        normal = np.asarray([-edge[1], edge[0]], np.float32) / length
        distance = np.abs((points - start) @ normal)
        along = ((points - start) @ edge) / (length * length)
        selected = points[(distance <= tolerance_px) & (along >= -0.05) & (along <= 1.05)]
        if len(selected) < 15:
            return None

        vx, vy, x0, y0 = cv2.fitLine(selected, cv2.DIST_L2, 0, 0.01, 0.01).ravel()
        lines.append((np.asarray([x0, y0], np.float32),
                      np.asarray([x0 + vx, y0 + vy], np.float32)))

    corners = []
    for index in range(4):
        corner = _line_intersection(lines[index], lines[(index + 1) % 4])
        if corner is None:
            return None
        corners.append(corner)

    candidate = np.asarray(corners, np.float32)
    if not np.isfinite(candidate).all():
        return None
    if not cv2.isContourConvex(candidate.reshape(-1, 1, 2)):
        return None

    ordered = _frozen.order_quad(candidate)
    # Reject a "refinement" that jumps away from the region it came from.
    if np.max(np.abs(ordered - quad)) > 0.6 * max(quad.max(), 1.0):
        return None
    return ordered


def _perimeter_samples(quad: np.ndarray, step_px: float = 4.0) -> np.ndarray:
    samples = []
    for index in range(4):
        start = quad[index]
        end = quad[(index + 1) % 4]
        length = float(np.hypot(*(end - start)))
        count = max(2, int(length / max(step_px, 1.0)))
        for t in np.linspace(0.0, 1.0, count, endpoint=False):
            samples.append(start + (end - start) * t)
    return np.asarray(samples, dtype=np.float32)


def _image_edges(image: np.ndarray, config: TableDetectionConfig) -> np.ndarray:
    """Canny edges with adaptive thresholds.

    Fixed thresholds miss low-contrast cloth/rail boundaries (measured: a blue table
    against a brown rail scored 0.05 edge support at 50/150 but 0.9 with thresholds
    derived from the frame median).
    """
    grey = cv2.cvtColor(image, cv2.COLOR_BGR2GRAY)
    grey = cv2.GaussianBlur(grey, (3, 3), 0)

    if config.canny_auto:
        median = float(np.median(grey))
        low = int(max(10.0, 0.66 * median))
        high = int(min(255.0, max(1.33 * median, low + 20)))
    else:
        low, high = config.canny_low, config.canny_high

    return cv2.Canny(grey, low, high)


def _mask_edges(mask: np.ndarray) -> np.ndarray:
    kernel = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (3, 3))
    return cv2.morphologyEx(mask, cv2.MORPH_GRADIENT, kernel)


def _edge_support(quad: np.ndarray, edges: np.ndarray, tolerance_px: int) -> float:
    """Fraction of the quad perimeter that sits on a detected image edge."""
    if edges.size == 0:
        return 0.0

    height, width = edges.shape[:2]
    samples = _perimeter_samples(quad)
    if len(samples) == 0:
        return 0.0

    on_edge = 0
    for x, y in samples:
        xi = int(round(float(x)))
        yi = int(round(float(y)))
        x0, x1 = max(0, xi - tolerance_px), min(width, xi + tolerance_px + 1)
        y0, y1 = max(0, yi - tolerance_px), min(height, yi + tolerance_px + 1)
        if x0 >= x1 or y0 >= y1:
            continue
        if edges[y0:y1, x0:x1].any():
            on_edge += 1
    return on_edge / len(samples)


def _interior_uniformity(hsv: np.ndarray, quad: np.ndarray, config: TableDetectionConfig) -> float:
    """1.0 when the cloth inside the quad is uniform, 0.0 when it is noisy."""
    height, width = hsv.shape[:2]
    mask = np.zeros((height, width), dtype=np.uint8)
    cv2.fillConvexPoly(mask, np.round(quad).astype(np.int32), 255)

    shrink = max(1, int(min(width, height) * 0.05))
    kernel = np.ones((shrink * 2 + 1, shrink * 2 + 1), dtype=np.uint8)
    inner = cv2.erode(mask, kernel, iterations=1)
    if cv2.countNonZero(inner) < 100:
        inner = mask
    if cv2.countNonZero(inner) < 100:
        return 0.0

    saturation = hsv[:, :, 1][inner > 0]
    value = hsv[:, :, 2][inner > 0]
    spread = max(float(np.std(saturation)), float(np.std(value)))
    limit = max(config.uniformity_max_std, 1e-6)
    return float(max(0.0, min(1.0, 1.0 - (spread / (2.0 * limit)))))


def _aspect_score(aspect: float, config: TableDetectionConfig) -> float:
    """Pool-table outlines sit near 1.6-2.1:1; score decays outside a tolerant band."""
    if config.aspect_min <= aspect <= config.aspect_max:
        if 1.5 <= aspect <= 2.2:
            return 1.0
        return 0.7
    return 0.0


def _score_candidate(
    contour: np.ndarray,
    quad: np.ndarray,
    frame_area: float,
    edges: np.ndarray,
    mask_edges: np.ndarray,
    hsv: np.ndarray,
    config: TableDetectionConfig,
) -> tuple[float, dict[str, float]]:
    contour_area = float(cv2.contourArea(contour))
    quad_area = float(cv2.contourArea(quad.astype(np.float32)))
    if quad_area <= 0:
        return 0.0, {}

    width, height = _quad_side_lengths(quad)
    aspect = max(width, height) / max(min(width, height), 1e-6)

    area_frac = contour_area / frame_area
    area_score = float(np.clip((area_frac - config.min_area_frac) /
                               max(config.max_area_frac - config.min_area_frac, 1e-6), 0.0, 1.0))
    fill_score = float(np.clip(contour_area / quad_area, 0.0, 1.0))
    support_image = _edge_support(quad, edges, config.edge_tolerance_px)
    support_mask = _edge_support(quad, mask_edges, max(2, config.edge_tolerance_px - 1))
    edge_score = max(support_image, support_mask)
    aspect_score = _aspect_score(aspect, config)
    uniformity = _interior_uniformity(hsv, quad, config)

    confidence = (
        0.28 * fill_score
        + 0.25 * edge_score
        + 0.19 * area_score
        + 0.16 * aspect_score
        + 0.12 * uniformity
    )

    # A candidate that is not table-shaped cannot reach the accept threshold.
    if aspect_score == 0.0:
        confidence *= 0.35
    if area_frac > config.max_area_frac:
        confidence *= 0.5

    features = {
        "area_frac": round(area_frac, 4),
        "fill": round(fill_score, 4),
        "edge_support": round(edge_score, 4),
        "edge_support_image": round(support_image, 4),
        "edge_support_mask": round(support_mask, 4),
        "aspect": round(aspect, 3),
        "aspect_score": round(aspect_score, 3),
        "uniformity": round(uniformity, 4),
    }
    return float(np.clip(confidence, 0.0, 1.0)), features


def _gate_failure(features: dict[str, float], config: TableDetectionConfig) -> str | None:
    """Return a human-readable reason when a candidate must be rejected outright."""
    if features["fill"] < config.min_fill:
        return f"quad fill {features['fill']:.2f} below {config.min_fill:.2f}"
    if features["edge_support"] < config.min_edge_support:
        return (f"edge support {features['edge_support']:.2f} below "
                f"{config.min_edge_support:.2f}")
    if features["uniformity"] < config.min_uniformity:
        return (f"interior uniformity {features['uniformity']:.2f} below "
                f"{config.min_uniformity:.2f} (not cloth-like)")
    if features["aspect_score"] <= 0.0:
        return f"outline aspect {features['aspect']:.2f} is not table-shaped"
    if features["area_frac"] > config.max_area_frac:
        return f"region covers {features['area_frac']:.2f} of the frame (too large)"
    return None


def _quad_side_lengths(quad: np.ndarray) -> tuple[float, float]:
    top = float(np.hypot(*(quad[1] - quad[0])))
    right = float(np.hypot(*(quad[2] - quad[1])))
    bottom = float(np.hypot(*(quad[3] - quad[2])))
    left = float(np.hypot(*(quad[0] - quad[3])))
    return (max(top, bottom), max(left, right))


def detect_table_boundary(
    image: Any,
    config: TableDetectionConfig | None = None,
    capture_timestamp: str | None = None,
) -> TableDetectionResult:
    """Detect the playable table boundary in a BGR frame.

    Never raises for bad input: invalid frames return
    ``STATUS_INVALID_INPUT`` and unexpected OpenCV failures return
    ``STATUS_PROCESSING_ERROR``, so callers can tell "no table here" apart from
    "capture or processing broke".
    """
    config = config or TableDetectionConfig()
    processed_at = _now_iso()
    captured_at = capture_timestamp or processed_at

    problem = _validate_image(image, config)
    if problem is not None:
        return TableDetectionResult(
            status=STATUS_INVALID_INPUT,
            confidence=0.0,
            boundary=None,
            captured_at=captured_at,
            processed_at=processed_at,
            diagnostics={"reason": problem},
            error=problem,
        )

    try:
        height, width = image.shape[:2]
        frame_area = float(height * width)
        hsv = cv2.cvtColor(image, cv2.COLOR_BGR2HSV)
        grey = cv2.cvtColor(image, cv2.COLOR_BGR2GRAY)
        edges = _image_edges(image, config)

        diagnostics: dict[str, Any] = {
            "frame_size": [int(width), int(height)],
            "models": [m.name for m in config.colour_models],
            "candidates": [],
            "rejected": [],
            "min_confidence": config.min_confidence,
        }

        best_confidence = 0.0
        best: tuple[float, np.ndarray, dict[str, float], str] | None = None

        for model in config.colour_models:
            mask = _model_mask(hsv, model, config)
            mask_edges = _mask_edges(mask)
            contours, _ = cv2.findContours(mask, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
            if not contours:
                diagnostics["rejected"].append(f"{model.name}: no region in this colour range")
                continue

            for contour in sorted(contours, key=cv2.contourArea, reverse=True)[:3]:
                area_frac = float(cv2.contourArea(contour)) / frame_area
                if area_frac < config.min_area_frac:
                    diagnostics["rejected"].append(
                        f"{model.name}: region covers {area_frac:.3f} of the frame "
                        f"(below {config.min_area_frac:.2f})")
                    continue

                quads = _quad_candidates(contour)
                if not quads:
                    diagnostics["rejected"].append(f"{model.name}: region has no usable quad")
                    continue

                for shape, quad in quads:
                    confidence, features = _score_candidate(
                        contour, quad, frame_area, edges, mask_edges, hsv, config)
                    best_confidence = max(best_confidence, confidence)
                    features["shape"] = shape

                    gate_failure = _gate_failure(features, config)
                    if gate_failure is not None:
                        diagnostics["rejected"].append(
                            f"{model.name}/{shape}: {gate_failure} "
                            f"(confidence would be {confidence:.2f})")
                        continue

                    diagnostics["candidates"].append(
                        {"model": model.name, "confidence": round(confidence, 4), **features})

                    if best is None or confidence > best[0]:
                        best = (confidence, quad, features, f"{model.name}/{shape}")

        if best is None or best[0] < config.min_confidence:
            if best is None:
                rejected = diagnostics["rejected"]
                reason = "no candidate region passed the area/quad/edge gates"
                if rejected:
                    reason += f" (first rejection: {rejected[0]})"
            else:
                reason = (f"best candidate confidence {best[0]:.2f} is below the "
                          f"threshold {config.min_confidence:.2f} (candidate {best[3]})")
            diagnostics["reason"] = reason
            return TableDetectionResult(
                status=STATUS_NOT_FOUND,
                confidence=float(best_confidence),
                boundary=None,
                captured_at=captured_at,
                processed_at=processed_at,
                diagnostics=diagnostics,
            )

        confidence, quad, features, model_name = best
        diagnostics["model"] = model_name
        diagnostics["features"] = features

        return TableDetectionResult(
            status=STATUS_FOUND,
            confidence=float(confidence),
            boundary=tuple((float(x), float(y)) for x, y in quad),
            captured_at=captured_at,
            processed_at=processed_at,
            diagnostics=diagnostics,
        )
    except cv2.error as exc:  # pragma: no cover - defensive
        message = f"OpenCV failure while detecting the table: {exc}"
        return TableDetectionResult(
            status=STATUS_PROCESSING_ERROR,
            confidence=0.0,
            boundary=None,
            captured_at=captured_at,
            processed_at=processed_at,
            diagnostics={"reason": message},
            error=message,
        )
    except Exception as exc:  # pragma: no cover - defensive
        message = f"Unexpected failure while detecting the table: {exc!r}"
        return TableDetectionResult(
            status=STATUS_PROCESSING_ERROR,
            confidence=0.0,
            boundary=None,
            captured_at=captured_at,
            processed_at=processed_at,
            diagnostics={"reason": message},
            error=message,
        )


# --------------------------------------------------------------------------- #
# Debug view
# --------------------------------------------------------------------------- #
def render_debug(image: np.ndarray, result: TableDetectionResult) -> tuple[np.ndarray, bool]:
    """Draw the captured frame plus the boundary.

    Returns ``(debug_image, drew_boundary)``. When the detection did not succeed the
    boundary is **not** drawn - the debug image only shows the status banner, so a
    failed run can never be mistaken for a real detection.
    """
    if not isinstance(image, np.ndarray) or image.ndim != 3:
        raise ValueError("render_debug needs a BGR image")
    debug = image.copy()
    height, width = debug.shape[:2]

    if result.found and result.boundary:
        points = np.round(np.asarray(result.boundary, dtype=np.float32)).astype(np.int32)
        cv2.polylines(debug, [points], True, (0, 255, 0), max(2, width // 400))
        for index, (x, y) in enumerate(points):
            cv2.circle(debug, (int(x), int(y)), max(4, width // 200), (0, 0, 255), -1)
            cv2.putText(debug, f"P{index + 1}", (int(x) + 6, int(y) - 6),
                        cv2.FONT_HERSHEY_SIMPLEX, 0.5, (0, 0, 255), 1, cv2.LINE_AA)
        banner = f"DETECTED table boundary  confidence {result.confidence:.2f}"
        colour = (0, 200, 0)
        drew = True
    else:
        banner = f"NO TABLE DETECTED  status={result.status}"
        if result.error:
            banner += f"  ({result.error[:60]})"
        colour = (0, 0, 255)
        drew = False

    cv2.rectangle(debug, (0, 0), (min(width, 560), 28), (0, 0, 0), -1)
    cv2.putText(debug, banner, (8, 20), cv2.FONT_HERSHEY_SIMPLEX, 0.55, colour, 1, cv2.LINE_AA)
    return debug, drew


# --------------------------------------------------------------------------- #
# CLI (used by the Windows capture side)
# --------------------------------------------------------------------------- #
def _load_config(path: str | None) -> TableDetectionConfig:
    if not path:
        return TableDetectionConfig()
    data = json.loads(Path(path).read_text(encoding="utf-8"))
    if not isinstance(data, dict):
        raise ValueError("config file must contain a JSON object")
    return TableDetectionConfig.from_dict(data)


def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Detect a pool table's playable boundary in a captured frame.")
    parser.add_argument("--input", required=True, help="captured frame (PNG/BMP/JPEG)")
    parser.add_argument("--json", help="write the structured result here (default: stdout)")
    parser.add_argument("--debug-png", help="write a debug image here")
    parser.add_argument("--config", help="JSON config override")
    parser.add_argument("--min-confidence", type=float, help="override min_confidence")
    parser.add_argument("--captured-at", help="capture timestamp (ISO-8601) to echo back")
    parser.add_argument("--quiet", action="store_true", help="do not print a summary")
    args = parser.parse_args(argv)

    try:
        config = _load_config(args.config)
        if args.min_confidence is not None:
            config = replace(config, min_confidence=args.min_confidence)
    except (OSError, ValueError, KeyError) as exc:
        print(f"config error: {exc}", file=sys.stderr)
        return EXIT_CODES[STATUS_INVALID_INPUT]

    image = cv2.imread(args.input, cv2.IMREAD_COLOR)
    if image is None:
        result = TableDetectionResult(
            status=STATUS_INVALID_INPUT,
            confidence=0.0,
            boundary=None,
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

    result = detect_table_boundary(image, config, capture_timestamp=args.captured_at)
    payload = json.dumps(result.to_dict(), indent=2)

    if args.json:
        Path(args.json).write_text(payload, encoding="utf-8")
    if not args.quiet and not args.json:
        print(payload)

    if args.debug_png:
        debug, _ = render_debug(image, result)
        cv2.imwrite(args.debug_png, debug)

    if not args.quiet and args.json:
        print(f"{result.status}: confidence {result.confidence:.2f}"
              + (f" - {result.error}" if result.error else ""))

    return EXIT_CODES[result.status]


if __name__ == "__main__":
    raise SystemExit(main())
