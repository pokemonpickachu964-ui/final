#!/usr/bin/env python3
"""Baseline image-only detector for an 8 Ball Pool screenshot (classical CV).

No training, no downloaded weights. Detects, from a single image:

  * table bounds    -- largest felt-coloured region, reduced to a quadrilater
  * cushion lines   -- the four inner edges of the table bounds (derived)
  * pocket centres  -- up to six dark blobs on the table perimeter
  * balls           -- Hough circles + colour segmentation, with centre, radius
                       and a best-effort colour class
  * collision point -- the far end of the cue/aim guideline (a candidate only)

Ground truth in this repository exists for `ball` and `collision` only, so only
those two can be scored. Table/cushion/pocket results are visual-only.

Usage
-----
    python3 tools/baseline_detector.py --image test/<file>.jpg
    python3 tools/baseline_detector.py --eval --split test \
        --out Documentation/Phase2/detector_metrics_test.json
    python3 tools/baseline_detector.py --overlay 3 \
        --out-dir Documentation/Phase2/overlays

Dependencies: numpy, opencv-python-headless (see Documentation/Phase2/
baseline_detector.md). Standard-library JSON does the reporting.
"""

from __future__ import annotations

import argparse
import csv
import json
import sys
from dataclasses import dataclass, asdict, field
from pathlib import Path

import cv2
import numpy as np

# --------------------------------------------------------------------------- #
# Parameters (all explicit; tuned on `valid`, reported on `test`)
# --------------------------------------------------------------------------- #
PARAMS = {
    # felt / table-surface segmentation (HSV, OpenCV ranges: H 0-179, S/V 0-255)
    # Two table skins are present in the dataset, so two colour models are tried
    # and the one covering the largest plausible region wins.
    "felt_models": (
        {"name": "teal_felt",    "hue_min": 70, "hue_max": 100, "sat_min": 40,  "val_min": 40,
         "hud_trim": False},
        # The orange HUD panels share the cloth's hue, so this model's mask runs
        # from the top of the frame down through the table (measured: one
        # component spanning y=26..635). Only this model gets the HUD trim.
        {"name": "orange_table", "hue_min": 5,  "hue_max": 25,  "sat_min": 120, "val_min": 100,
         "hud_trim": True},
    ),
    "felt_aspect_min": 1.15,       # a pool table outline is roughly 1.2-2:1
    "felt_aspect_max": 2.40,
    "felt_min_area_frac": 0.05,    # felt must cover >=5% of the frame
    # HUD trim (orange model only): keep the longest run of rows whose felt
    # coverage is at least this fraction of the widest row, i.e. the table band
    # rather than the sparse HUD strip above it.
    "hud_trim_frac": 0.60,
    "hud_trim_min_cover": 0.25,    # if no such band covers this much height, do not trim
    # pockets: geometry prior from the table outline + dark-blob refinement
    "pocket_max_offset_frac": 0.13,   # max refinement offset, of the short side
    "pocket_max_mean_grey": 80,
    # balls: radius window as a multiple of the estimated ball radius
    # measured on `valid`: ball radius / table long side = 0.0148 (range 0.0128-0.0155)
    "ball_radius_scale": 0.0148,
    "ball_radius_tol_lo": 0.80,
    "ball_radius_tol_hi": 1.25,
    "hough_param1": 110,
    "hough_param2": 24,
    "hough_min_dist_frac": 0.45,   # of estimated diameter
    "seg_sat_min": 70,             # colour segmentation fallback
    "seg_circularity_min": 0.62,
    "merge_dist_frac": 0.55,       # merge detections closer than this * radius
    "nms_iou": 0.35,
    # ghost-ball / low-contrast overlay rejection (Phase 3)
    # The ghost ball is the aim line's translucent contact circle: a blend of
    # white over the felt, so it has almost no edge contrast and a mid grey
    # value, unlike every real ball.
    "ghost_contrast_max": 14.0,    # |mean(inner) - mean(ring)| below this = flat
    "ghost_val_max": 130.0,        # and the interior must not be bright
    # tuned on `valid` only (grid search over both thresholds)
    # collision candidate: long straight guideline segments
    "line_min_len_frac": 0.14,     # of table width
    "line_max_gap": 12,
    "cue_match_radius_mult": 2.2,
}

# Colour classes used only as a descriptive label; the dataset has no colour GT.
BALL_COLOURS = (
    ("white", 0, 179, 0, 75, 190, 255),       # hue-agnostic: bright + low saturation
    ("black", 0, 179, 0, 255, 0, 60),
    ("yellow", 22, 35, 110, 255, 120, 255),
    ("orange", 10, 21, 110, 255, 120, 255),
    ("red", 0, 9, 130, 255, 110, 255),
    ("green", 40, 70, 90, 255, 70, 255),
    ("blue", 100, 125, 90, 255, 80, 255),
    ("purple", 126, 155, 70, 255, 70, 255),
    ("brown", 4, 20, 90, 255, 40, 120),
)


# --------------------------------------------------------------------------- #
# Result types
# --------------------------------------------------------------------------- #
@dataclass
class Ball:
    cx: float
    cy: float
    r: float
    colour_class: str = "unknown"
    source: str = "hough"   # "hough" | "colour"
    confidence: float = 0.0

    def box(self) -> tuple[float, float, float, float]:
        return (self.cx - self.r, self.cy - self.r, self.cx + self.r, self.cy + self.r)


@dataclass
class Detections:
    image: str
    width: int
    height: int
    table_bounds: list[list[float]] = field(default_factory=list)
    table_model: str = ""
    cushion_lines: list[list[list[float]]] = field(default_factory=list)
    pockets: list[list[float]] = field(default_factory=list)
    balls: list[Ball] = field(default_factory=list)
    ghost_balls: list[Ball] = field(default_factory=list)
    collision_candidate: list[float] | None = None
    notes: list[str] = field(default_factory=list)

    def as_dict(self) -> dict:
        out = asdict(self)
        out["balls"] = [asdict(b) for b in self.balls]
        return out


# --------------------------------------------------------------------------- #
# Geometry helpers
# --------------------------------------------------------------------------- #
def order_quad(pts: np.ndarray) -> np.ndarray:
    """Order 4 points as top-left, top-right, bottom-right, bottom-left."""
    pts = np.asarray(pts, dtype=np.float32).reshape(4, 2)
    s = pts.sum(axis=1)
    d = np.diff(pts, axis=1).ravel()
    return np.array(
        [pts[np.argmin(s)], pts[np.argmin(d)], pts[np.argmax(s)], pts[np.argmax(d)]],
        dtype=np.float32,
    )


def quad_edges(quad: np.ndarray) -> list[list[list[float]]]:
    out = []
    for i in range(4):
        a, b = quad[i], quad[(i + 1) % 4]
        out.append([[float(a[0]), float(a[1])], [float(b[0]), float(b[1])]])
    return out


def iou(a: tuple[float, ...], b: tuple[float, ...]) -> float:
    ax1, ay1, ax2, ay2 = a
    bx1, by1, bx2, by2 = b
    ix1, iy1 = max(ax1, bx1), max(ay1, by1)
    ix2, iy2 = min(ax2, bx2), min(ay2, by2)
    iw, ih = max(0.0, ix2 - ix1), max(0.0, iy2 - iy1)
    inter = iw * ih
    if inter <= 0:
        return 0.0
    area_a = max(0.0, ax2 - ax1) * max(0.0, ay2 - ay1)
    area_b = max(0.0, bx2 - bx1) * max(0.0, by2 - by1)
    union = area_a + area_b - inter
    return inter / union if union > 0 else 0.0


# --------------------------------------------------------------------------- #
# Stage 1 — table surface / bounds
# --------------------------------------------------------------------------- #
def felt_mask(img: np.ndarray, model: dict) -> np.ndarray:
    hsv = cv2.cvtColor(img, cv2.COLOR_BGR2HSV)
    mask = cv2.inRange(
        hsv,
        (model["hue_min"], model["sat_min"], model["val_min"]),
        (model["hue_max"], 255, 255),
    )
    kernel = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (9, 9))
    mask = cv2.morphologyEx(mask, cv2.MORPH_CLOSE, kernel, iterations=3)
    return cv2.morphologyEx(mask, cv2.MORPH_OPEN, kernel, iterations=1)


def longest_true_run(flags: np.ndarray) -> tuple[int, int, int]:
    """(length, start, end) of the longest run of True values."""
    best_len, best_start, best_end = 0, 0, 0
    start = None
    for i, value in enumerate(flags):
        if value and start is None:
            start = i
        elif not value and start is not None:
            if i - start > best_len:
                best_len, best_start, best_end = i - start, start, i
            start = None
    if start is not None and len(flags) - start > best_len:
        best_len, best_start, best_end = len(flags) - start, start, len(flags)
    return best_len, best_start, best_end


def trim_hud_band(mask: np.ndarray, p: dict) -> tuple[np.ndarray, bool]:
    """Remove the HUD strip that shares the cloth's colour.

    Rows of a table are wide and consistent; rows crossing the HUD are narrow
    (measured on the wooden skin: 30-172 px in the HUD versus 517-955 px on the
    table). Keeping only the longest run of sufficiently wide rows drops the HUD
    without touching the table's horizontal extent.
    """
    height = mask.shape[0]
    widths = (mask > 0).sum(axis=1)
    if widths.max() == 0:
        return mask, False
    run_len, y0, y1 = longest_true_run(widths >= p["hud_trim_frac"] * widths.max())
    if run_len < height * p["hud_trim_min_cover"]:
        return mask, False
    trimmed = np.zeros_like(mask)
    trimmed[y0:y1] = mask[y0:y1]
    return trimmed, True


def detect_table(img: np.ndarray, p: dict) -> tuple[np.ndarray | None, np.ndarray | None, dict | None, list[str]]:
    """Return (quad, felt_mask, model, notes).

    Every felt model is tried; a candidate is accepted only if the region is
    large enough and the outline is table-shaped (aspect ratio gate). The
    largest accepted region wins, so a skin that is barely present cannot beat
    the skin the table is actually rendered in.
    """
    notes: list[str] = []
    frame_area = float(img.shape[0] * img.shape[1])
    best = None  # (area_frac, quad, mask, model)

    for model in p["felt_models"]:
        mask = felt_mask(img, model)
        if model.get("hud_trim"):
            mask, trimmed = trim_hud_band(mask, p)
            if trimmed:
                notes.append(f"{model['name']}: HUD band trimmed "
                             f"(rows below {p['hud_trim_frac']:.0%} of widest row removed)")
        contours, _ = cv2.findContours(mask, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
        if not contours:
            continue
        largest = max(contours, key=cv2.contourArea)
        area_frac = cv2.contourArea(largest) / frame_area
        if area_frac < p["felt_min_area_frac"]:
            continue

        hull = cv2.convexHull(largest)
        rect = cv2.minAreaRect(hull)
        w, h = rect[1]
        if min(w, h) < 1.0:
            continue
        aspect = max(w, h) / min(w, h)
        if not (p["felt_aspect_min"] <= aspect <= p["felt_aspect_max"]):
            notes.append(f"{model['name']}: area {area_frac:.2f} but aspect {aspect:.2f} rejected")
            continue

        quad = order_quad(cv2.boxPoints(rect))
        if best is None or area_frac > best[0]:
            best = (area_frac, quad, mask, model)

    if best is None:
        notes.append("no felt model produced a table-shaped region")
        return None, None, None, notes

    area_frac, quad, mask, model = best
    notes.append(f"table skin: {model['name']} (area {area_frac:.2f})")
    return quad, mask, model, notes


# --------------------------------------------------------------------------- #
# Stage 2 — pockets
# --------------------------------------------------------------------------- #
def point_polyline_distance(pts: np.ndarray, poly: np.ndarray) -> np.ndarray:
    """Distance from each point to the nearest edge of a closed polygon."""
    n = len(poly)
    d = np.full(len(pts), np.inf)
    for i in range(n):
        a, b = poly[i], poly[(i + 1) % n]
        ab = b - a
        l2 = float(ab @ ab) or 1.0
        for j, pt in enumerate(pts):
            t = float(np.clip(((pt - a) @ ab) / l2, 0.0, 1.0))
            d[j] = min(d[j], float(np.linalg.norm(pt - (a + t * ab))))
    return d


def expected_pocket_points(quad: np.ndarray) -> list[np.ndarray]:
    """Six pocket positions implied by the table outline.

    An 8-ball table has four corner pockets plus one middle pocket on each of
    the two long cushions. The quad is ordered TL, TR, BR, BL, so the long
    sides are the ones with the greater length.
    """
    edges = [(quad[i], quad[(i + 1) % 4]) for i in range(4)]
    lengths = [float(np.linalg.norm(b - a)) for a, b in edges]
    long_idx = [i for i in np.argsort(lengths)[-2:]]
    pts = [quad[i] for i in range(4)]
    for i in long_idx:
        pts.append((edges[i][0] + edges[i][1]) / 2.0)
    return [np.asarray(pt, dtype=np.float32) for pt in pts]


def detect_pockets(img: np.ndarray, quad: np.ndarray, est_ball_r: float, p: dict,
                   notes: list[str]) -> list[list[float]]:
    """Six pocket centres: expected geometry, refined onto the nearest dark blob.

    The dataset has no pocket labels, so this is a visual-only element. The
    positional prior comes from the table outline; the local search only nudges
    each prior onto a dark, round blob of plausible pocket size.
    """
    short_side = float(min(np.linalg.norm(quad[0] - quad[1]), np.linalg.norm(quad[1] - quad[2])))
    grey = cv2.medianBlur(cv2.cvtColor(img, cv2.COLOR_BGR2GRAY), 5)

    circles = cv2.HoughCircles(
        grey, cv2.HOUGH_GRADIENT, dp=1.2,
        minDist=max(8.0, short_side * 0.22),
        param1=120, param2=32,
        minRadius=int(max(6, est_ball_r * 1.15)),
        maxRadius=int(max(9, est_ball_r * 3.0)),
    )
    cands: list[tuple[float, float, float, float]] = []  # x, y, r, mean_grey
    if circles is not None:
        pts = circles[0][:, :2]
        dists = point_polyline_distance(pts, quad)
        yy, xx = np.ogrid[: img.shape[0], : img.shape[1]]
        for (x, y, r), dist in zip(circles[0], dists):
            if dist > short_side * 0.13:
                continue
            mask = (xx - x) ** 2 + (yy - y) ** 2 <= r * r
            if not mask.any():
                continue
            mean_grey = float(grey[mask].mean())
            if mean_grey > 80:      # pockets are holes: must be dark
                continue
            cands.append((float(x), float(y), float(r), mean_grey))

    used: set[int] = set()
    pockets: list[list[float]] = []
    refined = 0
    for prior in expected_pocket_points(quad):
        best, best_d = -1, short_side * 0.13
        for i, (x, y, _r, _g) in enumerate(cands):
            if i in used:
                continue
            d = float(np.hypot(x - prior[0], y - prior[1]))
            if d < best_d:
                best, best_d = i, d
        if best >= 0:
            used.add(best)
            x, y, r, _g = cands[best]
            pockets.append([float(x), float(y), float(r)])
            refined += 1
        else:
            pockets.append([float(prior[0]), float(prior[1]), float(est_ball_r * 1.7)])

    notes.append(f"pockets: {refined}/6 confirmed by a dark blob, "
                 f"{6 - refined} from table geometry only")
    return pockets


# --------------------------------------------------------------------------- #
# Stage 3 — balls
# --------------------------------------------------------------------------- #
def estimate_ball_radius(quad: np.ndarray, p: dict) -> float:
    """Ball radius from the table's long side (measured ratio on `valid`)."""
    long_side = float(max(np.linalg.norm(quad[0] - quad[1]), np.linalg.norm(quad[1] - quad[2])))
    return max(4.0, long_side * p["ball_radius_scale"])


def classify_colour(img_hsv: np.ndarray, cx: float, cy: float, r: float) -> str:
    yy, xx = np.ogrid[: img_hsv.shape[0], : img_hsv.shape[1]]
    inner = (xx - cx) ** 2 + (yy - cy) ** 2 <= (max(1.0, r * 0.55)) ** 2
    if not inner.any():
        return "unknown"
    h = img_hsv[..., 0][inner]
    s = img_hsv[..., 1][inner]
    v = img_hsv[..., 2][inner]
    mh, ms, mv = float(np.median(h)), float(np.median(s)), float(np.median(v))
    for name, h0, h1, s0, s1, v0, v1 in BALL_COLOURS:
        if h0 <= mh <= h1 and s0 <= ms <= s1 and v0 <= mv <= v1:
            return name
    return "unknown"


def circle_features(img_grey: np.ndarray, img_hsv: np.ndarray,
                    cx: float, cy: float, r: float) -> dict:
    """Contrast and brightness of a candidate circle versus its surrounding ring."""
    yy, xx = np.ogrid[: img_grey.shape[0], : img_grey.shape[1]]
    d2 = (xx - cx) ** 2 + (yy - cy) ** 2
    r = max(1.0, r)
    inner = d2 <= (r * 0.7) ** 2
    ring = (d2 > (r * 1.4) ** 2) & (d2 <= (r * 1.9) ** 2)
    if not inner.any() or not ring.any():
        return {"contrast": 0.0, "value": 0.0}
    contrast = abs(float(img_grey[inner].mean()) - float(img_grey[ring].mean()))
    return {"contrast": contrast, "value": float(np.median(img_hsv[..., 2][inner]))}


def is_low_contrast_overlay(features: dict, p: dict) -> bool:
    """True for a pale, flat overlay disc such as the ghost ball.

    Real balls always differ strongly from the felt ring around them (a coloured
    surface, a number, a highlight), so they clear both thresholds; the ghost
    ball is a low-opacity white disc whose interior is nearly the felt's own
    brightness after blending.
    """
    return (features["contrast"] <= p["ghost_contrast_max"]
            and features["value"] <= p["ghost_val_max"])


def detect_balls(
    img: np.ndarray, quad: np.ndarray, felt: np.ndarray, p: dict, notes: list[str]
) -> list[Ball]:
    hsv = cv2.cvtColor(img, cv2.COLOR_BGR2HSV)
    est = estimate_ball_radius(quad, p)
    r_min = max(3, int(est * p["ball_radius_tol_lo"]))
    r_max = max(r_min + 2, int(est * p["ball_radius_tol_hi"]))

    inside = np.zeros(felt.shape, np.uint8)
    cv2.fillPoly(inside, [quad.astype(np.int32)], 255)
    # trim the pocket band so pocket blacks do not become balls
    trim = int(max(3, est * 1.2))
    inside_trimmed = cv2.erode(inside, cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (trim * 2 + 1,) * 2))

    grey = cv2.cvtColor(img, cv2.COLOR_BGR2GRAY)
    grey = cv2.GaussianBlur(grey, (5, 5), 1.2)

    cands: list[Ball] = []

    # (a) Hough circles
    circles = cv2.HoughCircles(
        grey,
        cv2.HOUGH_GRADIENT,
        dp=1.2,
        minDist=max(4.0, est * 2 * p["hough_min_dist_frac"]),
        param1=p["hough_param1"],
        param2=p["hough_param2"],
        minRadius=r_min,
        maxRadius=r_max,
    )
    if circles is not None:
        for x, y, r in np.round(circles[0], 2):
            if inside_trimmed[int(np.clip(y, 0, img.shape[0] - 1)), int(np.clip(x, 0, img.shape[1] - 1))]:
                cands.append(Ball(float(x), float(y), float(r), source="hough", confidence=0.6))

    # (b) colour segmentation for saturated / very bright objects on the felt
    sat = cv2.inRange(hsv, (0, p["seg_sat_min"], 40), (179, 255, 255))
    bright = cv2.inRange(hsv, (0, 0, 200), (179, 60, 255))
    obj = cv2.bitwise_or(sat, bright)
    felt_hue = cv2.inRange(
        hsv, (p["felt_hue_min"], p["felt_sat_min"], p["felt_val_min"]), (p["felt_hue_max"], 255, 255)
    )
    obj = cv2.bitwise_and(obj, cv2.bitwise_not(felt_hue))
    obj = cv2.bitwise_and(obj, inside_trimmed)
    obj = cv2.morphologyEx(obj, cv2.MORPH_CLOSE, cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (3, 3)))
    contours, _ = cv2.findContours(obj, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
    area_lo = np.pi * (est * p["ball_radius_tol_lo"]) ** 2 * 0.55
    area_hi = np.pi * (est * p["ball_radius_tol_hi"]) ** 2 * 1.3
    for c in contours:
        area = cv2.contourArea(c)
        if not (area_lo <= area <= area_hi):
            continue
        (x, y), r = cv2.minEnclosingCircle(c)
        if r <= 0:
            continue
        if area / (np.pi * r * r) < p["seg_circularity_min"]:
            continue
        cands.append(Ball(float(x), float(y), float(r), source="colour", confidence=0.4))

    # merge duplicates (greedy, highest confidence first)
    cands.sort(key=lambda b: -b.confidence)
    merged: list[Ball] = []
    for cand in cands:
        keep = True
        for m in merged:
            dist = float(np.hypot(cand.cx - m.cx, cand.cy - m.cy))
            if dist < max(cand.r, m.r) * p["merge_dist_frac"] or iou(cand.box(), m.box()) > p["nms_iou"]:
                keep = False
                break
        if keep:
            merged.append(cand)

    for b in merged:
        b.colour_class = classify_colour(hsv, b.cx, b.cy, b.r)

    # Reject pale, low-contrast overlay discs (the ghost ball is one).
    grey_raw = cv2.cvtColor(img, cv2.COLOR_BGR2GRAY)
    kept: list[Ball] = []
    ghosts: list[Ball] = []
    for b in merged:
        features = circle_features(grey_raw, hsv, b.cx, b.cy, b.r)
        if is_low_contrast_overlay(features, p):
            b.source = "ghost"
            b.confidence = 0.0
            ghosts.append(b)
        else:
            kept.append(b)
    if ghosts:
        notes.append(f"rejected {len(ghosts)} low-contrast overlay disc(s) as ghost ball")

    if not kept:
        notes.append("no balls detected")
    return kept, ghosts


# --------------------------------------------------------------------------- #
# Stage 4 — collision candidate (aim-line endpoint)
# --------------------------------------------------------------------------- #
def detect_collision_candidate(
    img: np.ndarray, quad: np.ndarray, balls: list[Ball], p: dict, notes: list[str]
) -> list[float] | None:
    """Guess the first-contact point from the cue/aim guideline.

    The guideline is drawn from the cue ball to the ghost-ball contact point.
    We find long, thin, near-straight bright segments that start at the cue
    ball and take the far endpoint as the candidate contact point.
    """
    cue = None
    for b in balls:
        if b.colour_class == "white":
            cue = b
            break
    if cue is None:
        notes.append("collision candidate skipped: no cue ball found")
        return None

    grey = cv2.cvtColor(img, cv2.COLOR_BGR2GRAY)
    edges = cv2.Canny(grey, 60, 160)
    inside = np.zeros(grey.shape, np.uint8)
    cv2.fillPoly(inside, [quad.astype(np.int32)], 255)
    edges = cv2.bitwise_and(edges, inside)

    table_width = float(np.linalg.norm(quad[0] - quad[1]))
    min_len = table_width * p["line_min_len_frac"]
    lines = cv2.HoughLinesP(edges, 1, np.pi / 180, threshold=45,
                            minLineLength=int(min_len), maxLineGap=p["line_max_gap"])
    if lines is None:
        notes.append("collision candidate skipped: no long guideline segment")
        return None

    best = None
    best_score = -1.0
    for x1, y1, x2, y2 in lines.reshape(-1, 4):
        d1 = float(np.hypot(x1 - cue.cx, y1 - cue.cy))
        d2 = float(np.hypot(x2 - cue.cx, y2 - cue.cy))
        near, far = ((x1, y1), (x2, y2)) if d1 <= d2 else ((x2, y2), (x1, y1))
        near_d = min(d1, d2)
        length = float(np.hypot(x2 - x1, y2 - y1))
        if near_d > cue.r * p["cue_match_radius_mult"]:
            continue
        score = length - near_d
        if score > best_score:
            best_score = score
            best = far
    if best is None:
        notes.append("collision candidate skipped: no guideline starts at the cue ball")
        return None
    return [float(best[0]), float(best[1])]


# --------------------------------------------------------------------------- #
# Full pipeline
# --------------------------------------------------------------------------- #
def detect(image_path: Path, p: dict | None = None) -> Detections:
    p = {**PARAMS, **(p or {})}
    img = cv2.imread(str(image_path))
    if img is None:
        raise SystemExit(f"cannot read image: {image_path}")
    h, w = img.shape[:2]
    det = Detections(image=str(image_path), width=w, height=h)

    quad, felt, model, notes = detect_table(img, p)
    det.notes.extend(notes)
    if quad is None:
        return det

    det.table_model = model["name"]
    frame_p = {**p,
               "felt_hue_min": model["hue_min"],
               "felt_hue_max": model["hue_max"],
               "felt_sat_min": model["sat_min"],
               "felt_val_min": model["val_min"]}

    det.table_bounds = [[float(x), float(y)] for x, y in quad]
    det.cushion_lines = quad_edges(quad)
    est_r = estimate_ball_radius(quad, frame_p)
    det.pockets = detect_pockets(img, quad, est_r, p, det.notes)
    det.balls, det.ghost_balls = detect_balls(img, quad, felt, frame_p, det.notes)
    det.collision_candidate = detect_collision_candidate(img, quad, det.balls, p, det.notes)
    return det


# --------------------------------------------------------------------------- #
# Evaluation against the Roboflow CSV labels
# --------------------------------------------------------------------------- #
def load_gt(csv_path: Path) -> dict[str, list[dict]]:
    out: dict[str, list[dict]] = {}
    with csv_path.open(newline="", encoding="utf-8-sig") as fh:
        for row in csv.DictReader(fh):
            out.setdefault(row["filename"], []).append(
                {
                    "class": row["class"],
                    "box": (int(row["xmin"]), int(row["ymin"]), int(row["xmax"]), int(row["ymax"])),
                }
            )
    return out


def match(detections: list[tuple[float, ...]], truths: list[tuple[float, ...]], thr: float):
    """Greedy IoU matching; returns (tp, fp, fn, ious)."""
    used = set()
    tp = 0
    ious: list[float] = []
    for d in sorted(detections, key=lambda b: -((b[2] - b[0]) * (b[3] - b[1]))):
        best_j, best_iou = -1, 0.0
        for j, t in enumerate(truths):
            if j in used:
                continue
            v = iou(d, t)
            if v > best_iou:
                best_iou, best_j = v, j
        if best_j >= 0 and best_iou >= thr:
            used.add(best_j)
            tp += 1
            ious.append(best_iou)
    fp = len(detections) - tp
    fn = len(truths) - tp
    return tp, fp, fn, ious


def prf(tp: int, fp: int, fn: int) -> dict:
    precision = tp / (tp + fp) if tp + fp else 0.0
    recall = tp / (tp + fn) if tp + fn else 0.0
    f1 = 2 * precision * recall / (precision + recall) if precision + recall else 0.0
    return {
        "tp": tp, "fp": fp, "fn": fn,
        "precision": round(precision, 4),
        "recall": round(recall, 4),
        "f1": round(f1, 4),
    }


def evaluate(root: Path, split: str, p: dict | None = None, iou_thr: float = 0.5) -> dict:
    p = {**PARAMS, **(p or {})}
    csv_path = root / split / "_annotations.csv"
    gt = load_gt(csv_path)
    images = sorted(gt)

    ball_tp = ball_fp = ball_fn = 0
    ball_ious: list[float] = []
    per_image = []
    collision_total = 0
    collision_hit = 0
    collision_images_with_gt = 0
    collision_fp_images = 0
    collision_distances: list[float] = []
    pocket_counts: list[int] = []
    table_found = 0

    for name in images:
        det = detect(root / split / name, p)
        entries = gt[name]
        gt_balls = [e["box"] for e in entries if e["class"] == "ball"]
        gt_coll = [e["box"] for e in entries if e["class"] == "collision"]
        collision_total += len(gt_coll)

        if det.table_bounds:
            table_found += 1
        pocket_counts.append(len(det.pockets))

        det_boxes = [b.box() for b in det.balls]
        tp, fp, fn, ious = match(det_boxes, gt_balls, iou_thr)
        ball_tp += tp
        ball_fp += fp
        ball_fn += fn
        ball_ious.extend(ious)

        # collision: a candidate counts as a hit if its centre is inside (or
        # within one ball radius of) a ground-truth collision box.
        hit = False
        if det.collision_candidate:
            ccx, ccy = det.collision_candidate
            for box in gt_coll:
                x1, y1, x2, y2 = box
                side = max(x2 - x1, y2 - y1)
                if x1 - side * 0.5 <= ccx <= x2 + side * 0.5 and y1 - side * 0.5 <= ccy <= y2 + side * 0.5:
                    hit = True
                    collision_distances.append(
                        float(np.hypot(ccx - (x1 + x2) / 2, ccy - (y1 + y2) / 2))
                    )
                    break
        if gt_coll:
            collision_images_with_gt += 1
            collision_hit += int(hit)
        elif det.collision_candidate:
            collision_fp_images += 1

        per_image.append(
            {
                "image": name,
                "gt_balls": len(gt_balls),
                "detected_balls": len(det_boxes),
                "ball_tp": tp,
                "ball_fp": fp,
                "ball_fn": fn,
                "gt_collision": len(gt_coll),
                "collision_candidate": det.collision_candidate is not None,
                "collision_hit": hit,
                "pockets": len(det.pockets),
                "notes": det.notes,
            }
        )

    metrics = {
        "split": split,
        "images": len(images),
        "iou_threshold": iou_thr,
        "ball": {
            **prf(ball_tp, ball_fp, ball_fn),
            "mean_iou_of_matches": round(float(np.mean(ball_ious)), 4) if ball_ious else 0.0,
            "gt_total": ball_tp + ball_fn,
            "detected_total": ball_tp + ball_fp,
        },
        "collision": {
            "evaluated_as": "aim-line endpoint candidate vs ground-truth collision box "
                            "(centre within 0.5 box size)",
            "gt_total": collision_total,
            "images_with_gt": collision_images_with_gt,
            "hits": collision_hit,
            "recall_on_images_with_gt": round(
                collision_hit / collision_images_with_gt, 4) if collision_images_with_gt else 0.0,
            "candidate_on_unlabelled_images": collision_fp_images,
            "mean_centre_error_px": round(float(np.mean(collision_distances)), 2)
            if collision_distances else None,
            "note": "collision markers are aim-line contact points, not objects; "
                    "these numbers are a heuristic and are not comparable to ball mAP",
        },
        "table": {
            "images_with_table": table_found,
            "note": "visual-only: the dataset has no table/cushion labels, so no accuracy is computed",
        },
        "pockets": {
            "images_with_six_pockets": sum(1 for c in pocket_counts if c == 6),
            "mean_pockets_per_image": round(float(np.mean(pocket_counts)), 2) if pocket_counts else 0.0,
            "note": "visual-only: no pocket labels exist, so no accuracy is computed",
        },
        "params": p,
    }
    return {"metrics": metrics, "per_image": per_image}


# --------------------------------------------------------------------------- #
# Overlay rendering (visual-only elements + detections)
# --------------------------------------------------------------------------- #
def render_overlay(image_path: Path, det: Detections, out_path: Path) -> None:
    img = cv2.imread(str(image_path))
    if img is None:
        return
    if det.table_bounds:
        quad = np.array(det.table_bounds, dtype=np.int32)
        cv2.polylines(img, [quad], True, (0, 255, 255), 2)          # table bounds
        for line in det.cushion_lines:
            cv2.line(img, tuple(int(v) for v in line[0]), tuple(int(v) for v in line[1]),
                     (255, 0, 255), 1)                              # cushion lines
    for cx, cy, r in det.pockets:
        cv2.circle(img, (int(cx), int(cy)), int(r), (0, 165, 255), 2)  # pockets
        cv2.circle(img, (int(cx), int(cy)), 2, (0, 165, 255), -1)
    for b in det.balls:
        cv2.circle(img, (int(b.cx), int(b.cy)), int(b.r), (0, 255, 0), 2)  # balls
        cv2.circle(img, (int(b.cx), int(b.cy)), 1, (0, 255, 0), -1)
        cv2.putText(img, b.colour_class[:5], (int(b.cx - b.r), int(b.cy - b.r) - 3),
                    cv2.FONT_HERSHEY_SIMPLEX, 0.35, (0, 255, 0), 1, cv2.LINE_AA)
    for b in det.ghost_balls:
        cv2.circle(img, (int(b.cx), int(b.cy)), int(b.r), (128, 128, 128), 1)  # rejected
        cv2.putText(img, "ghost", (int(b.cx - b.r), int(b.cy + b.r) + 12),
                    cv2.FONT_HERSHEY_SIMPLEX, 0.35, (200, 200, 200), 1, cv2.LINE_AA)
    if det.collision_candidate:
        ccx, ccy = det.collision_candidate
        cv2.drawMarker(img, (int(ccx), int(ccy)), (0, 0, 255),
                       cv2.MARKER_CROSS, 18, 2)                      # collision candidate
    legend = [
        "yellow: table bounds   magenta: cushion lines",
        "orange: pockets   green: balls   grey: rejected ghost   red cross: collision candidate",
    ]
    for i, text in enumerate(legend):
        cv2.putText(img, text, (12, 22 + i * 18), cv2.FONT_HERSHEY_SIMPLEX, 0.5,
                    (0, 0, 0), 3, cv2.LINE_AA)
        cv2.putText(img, text, (12, 22 + i * 18), cv2.FONT_HERSHEY_SIMPLEX, 0.5,
                    (255, 255, 255), 1, cv2.LINE_AA)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    cv2.imwrite(str(out_path), img)


# --------------------------------------------------------------------------- #
# CLI
# --------------------------------------------------------------------------- #
def source_family(name: str) -> str:
    stem = name.lower()
    for key in ("miniclip", "screen-recording", "the-worst"):
        if key in stem:
            return key
    return "other"


def pick_sample_frames(gt: dict[str, list[dict]], count: int) -> list[str]:
    """Deterministically pick frames, one per source family, preferring scenes
    that have a collision label (so the visual-only elements are exercised)."""
    def score(name: str) -> tuple:
        entries = gt[name]
        has_coll = any(e["class"] == "collision" for e in entries)
        return (0 if has_coll else 1, -len([e for e in entries if e["class"] == "ball"]), name)

    by_family: dict[str, list[str]] = {}
    for name in gt:
        by_family.setdefault(source_family(name), []).append(name)

    picks: list[str] = []
    for family in ("miniclip", "screen-recording", "the-worst", "other"):
        names = by_family.get(family)
        if names:
            picks.append(sorted(names, key=score)[0])
        if len(picks) >= count:
            break
    for name in sorted(gt, key=score):
        if len(picks) >= count:
            break
        if name not in picks:
            picks.append(name)
    return picks[:count]


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser(description="Classical-CV baseline detector for 8 Ball Pool frames")
    ap.add_argument("--root", default=".", help="dataset root")
    ap.add_argument("--image", help="run on a single image and print JSON")
    ap.add_argument("--eval", action="store_true", help="evaluate on a split")
    ap.add_argument("--split", default="test", choices=("train", "valid", "test"))
    ap.add_argument("--iou", type=float, default=0.5, help="IoU threshold for ball matching")
    ap.add_argument("--overlay", type=int, default=0, metavar="N",
                    help="render overlays for N sample frames of --split")
    ap.add_argument("--out-dir", default="Documentation/Phase2/overlays")
    ap.add_argument("--skins", default="all", choices=("all", "teal"),
                    help="restrict the felt models for ablation runs (teal = Phase 2 behaviour)")
    ap.add_argument("--extra-images", default="",
                    help="comma-separated filenames (within --split) to render in addition")
    ap.add_argument("--out", help="path for the JSON report")
    ap.add_argument("--quiet", action="store_true")
    args = ap.parse_args(argv)

    root = Path(args.root).resolve()

    if args.image:
        det = detect(Path(args.image))
        payload = det.as_dict()
        text = json.dumps(payload, indent=2)
        if args.out:
            Path(args.out).write_text(text + "\n", encoding="utf-8")
        print(text)
        return 0

    if args.eval:
        override = None
        if args.skins == "teal":
            override = {"felt_models": (PARAMS["felt_models"][0],)}
        result = evaluate(root, args.split, p=override, iou_thr=args.iou)
        out = Path(args.out) if args.out else Path(f"Documentation/Phase2/detector_metrics_{args.split}.json")
        if not out.is_absolute():
            out = root / out
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
        if not args.quiet:
            m = result["metrics"]
            b, c = m["ball"], m["collision"]
            print(f"split {m['split']}  images {m['images']}  IoU {m['iou_threshold']}")
            print(f"  ball      P={b['precision']:.4f} R={b['recall']:.4f} F1={b['f1']:.4f}  "
                  f"tp={b['tp']} fp={b['fp']} fn={b['fn']} meanIoU={b['mean_iou_of_matches']:.4f}")
            print(f"  collision gt={c['gt_total']} hits={c['hits']} "
                  f"recall(images with GT)={c['recall_on_images_with_gt']:.4f} "
                  f"candidates on unlabelled={c['candidate_on_unlabelled_images']}")
            print(f"  table     images with detected table: {m['table']['images_with_table']} (visual only)")
            print(f"  pockets   images with 6 pockets: {m['pockets']['images_with_six_pockets']} (visual only)")
            print(f"  report: {out}")
        return 0

    if args.overlay:
        gt = load_gt(root / args.split / "_annotations.csv")
        picks = pick_sample_frames(gt, args.overlay)
        for extra in (x.strip() for x in args.extra_images.split(",") if x.strip()):
            if extra in gt and extra not in picks:
                picks.append(extra)
        out_dir = Path(args.out_dir)
        if not out_dir.is_absolute():
            out_dir = root / out_dir
        for index, name in enumerate(picks, start=1):
            det = detect(root / args.split / name)
            target = out_dir / f"overlay_{index:02d}_{source_family(name)}_{Path(name).stem[:32]}.jpg"
            render_overlay(root / args.split / name, det, target)
            print(f"overlay: {target}  balls={len(det.balls)} pockets={len(det.pockets)} "
                  f"table={'yes' if det.table_bounds else 'no'} "
                  f"collision={'yes' if det.collision_candidate else 'no'}")
        return 0

    ap.print_help()
    return 0


if __name__ == "__main__":
    sys.exit(main())
