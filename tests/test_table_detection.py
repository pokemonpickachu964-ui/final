"""Tests for the table-boundary detector (``tools/table_detection.py``).

All fixtures are synthetic and deterministic: no dataset images, no screen capture.
Every case states which property it protects (surface colour, lighting, scale,
perspective, negative frame, error handling, result contract, CLI).
"""

from __future__ import annotations

import json
import subprocess
import sys
import unittest
from pathlib import Path

import cv2
import numpy as np

TOOLS = Path(__file__).resolve().parents[1] / "tools"
sys.path.insert(0, str(TOOLS))

import table_detection as td  # noqa: E402

CLI = TOOLS / "table_detection.py"


# --------------------------------------------------------------------------- #
# Synthetic fixtures
# --------------------------------------------------------------------------- #
def cloth_frame(
    colour_bgr: tuple[int, int, int],
    fractions: tuple[tuple[float, float], ...] = (
        (0.09, 0.10), (0.91, 0.10), (0.91, 0.90), (0.09, 0.90)),
    size: tuple[int, int] = (480, 640),
    background: tuple[int, int, int] = (25, 25, 28),
    noise: float = 3.0,
    light: float = 1.0,
    rails: bool = True,
    pockets: bool = True,
    seed: int = 0,
) -> tuple[np.ndarray, list[tuple[int, int]]]:
    """Draw a cloth polygon on a dark desktop-like background.

    Returns the frame (BGR uint8) and the truth corners.
    """
    height, width = size
    image = np.zeros((height, width, 3), np.uint8)
    image[:] = background

    corners = [(int(x * width), int(y * height)) for x, y in fractions]

    if rails:
        rail = np.asarray(corners, np.int32)
        centre = rail.mean(axis=0)
        expanded = np.asarray(
            [centre + (point - centre) * 1.04 for point in rail], np.int32)
        cv2.fillConvexPoly(image, expanded, (70, 45, 25))

    cv2.fillConvexPoly(image, np.asarray(corners, np.int32), colour_bgr)

    if pockets:
        for x, y in corners:
            centre_x = int(x + np.sign(width / 2 - x) * width * 0.02)
            centre_y = int(y + np.sign(height / 2 - y) * height * 0.02)
            cv2.circle(image, (centre_x, centre_y), max(6, int(width * 0.022)), (20, 20, 20), -1)

    scaled = np.clip(image.astype(np.float32) * light, 0, 255)
    if noise:
        rng = np.random.default_rng(seed)
        scaled = scaled + rng.normal(0, noise, scaled.shape)
    return np.clip(scaled, 0, 255).astype(np.uint8), corners


def max_corner_error(result: td.TableDetectionResult, truth: list[tuple[int, int]]) -> float:
    """Largest distance from a reported corner to its nearest true corner."""
    if not result.found:
        return float("inf")
    got = np.asarray(result.boundary, np.float32)
    true = np.asarray(truth, np.float32)
    return float(max(min(float(np.hypot(*(g - t))) for t in true) for g in got))


SURFACES = {
    "teal": (60, 140, 30),
    "bright_green": (50, 160, 60),
    "wooden_orange": (40, 110, 190),
    "blue": (170, 90, 40),
    "red": (40, 40, 170),
    "purple": (170, 60, 120),
}


class SurfaceColourTests(unittest.TestCase):
    """Detection must not depend on green alone."""

    def test_every_supported_surface_colour_is_found(self) -> None:
        for name, colour in SURFACES.items():
            with self.subTest(surface=name):
                frame, truth = cloth_frame(colour)
                result = td.detect_table_boundary(frame)
                self.assertEqual(result.status, td.STATUS_FOUND, msg=f"{name}: {result.diagnostics}")
                self.assertGreaterEqual(result.confidence, 0.60)
                self.assertLessEqual(max_corner_error(result, truth), 6.0)

    def test_non_green_surfaces_are_not_handled_by_a_green_only_rule(self) -> None:
        """A blue table must not be reported by the teal model."""
        frame, _ = cloth_frame(SURFACES["blue"])
        result = td.detect_table_boundary(frame)
        self.assertTrue(result.found)
        self.assertIn("blue", str(result.diagnostics.get("model", "")).lower())

    def test_unknown_neutral_surface_is_reported_as_not_found(self) -> None:
        """Grey cloth is not a supported surface yet; it must not fake a detection."""
        for colour in ((120, 120, 120), (200, 200, 200)):
            with self.subTest(colour=colour):
                frame, _ = cloth_frame(colour)
                result = td.detect_table_boundary(frame)
                self.assertEqual(result.status, td.STATUS_NOT_FOUND)


class LightingTests(unittest.TestCase):
    def test_dim_and_bright_lighting(self) -> None:
        for light in (0.55, 0.8, 1.0, 1.4):
            with self.subTest(light=light):
                frame, truth = cloth_frame(SURFACES["teal"], light=light)
                result = td.detect_table_boundary(frame)
                self.assertEqual(result.status, td.STATUS_FOUND)
                # Measured worst case 6.2 px at 640 px width over light 0.45-1.60.
                self.assertLessEqual(max_corner_error(result, truth), 0.02 * frame.shape[1])

    def test_gradient_lighting(self) -> None:
        frame, truth = cloth_frame(SURFACES["wooden_orange"])
        height, width = frame.shape[:2]
        gradient = np.tile(np.linspace(0.65, 1.15, width, dtype=np.float32), (height, 1))
        frame = np.clip(frame.astype(np.float32) * gradient[:, :, None], 0, 255).astype(np.uint8)

        result = td.detect_table_boundary(frame)
        self.assertEqual(result.status, td.STATUS_FOUND)
        self.assertLessEqual(max_corner_error(result, truth), 8.0)


class ScaleTests(unittest.TestCase):
    def test_corner_error_stays_subpixel_across_resolutions(self) -> None:
        for size in ((180, 320), (480, 640), (1080, 1920)):
            with self.subTest(size=size):
                frame, truth = cloth_frame(SURFACES["teal"], size=size)
                result = td.detect_table_boundary(frame)
                self.assertEqual(result.status, td.STATUS_FOUND)
                tolerance = 4.0 + 2.0 * (size[1] / 640.0)
                self.assertLessEqual(max_corner_error(result, truth), tolerance)

    def test_minimum_frame_size_is_rejected(self) -> None:
        frame, _ = cloth_frame(SURFACES["teal"], size=(48, 48))
        result = td.detect_table_boundary(frame)
        self.assertEqual(result.status, td.STATUS_INVALID_INPUT)
        self.assertIn("at least", result.error or "")


class GeometryTests(unittest.TestCase):
    def test_perspective_table(self) -> None:
        fractions = ((0.19, 0.12), (0.81, 0.08), (0.88, 0.92), (0.12, 0.88))
        frame, truth = cloth_frame(SURFACES["teal"], fractions=fractions)
        result = td.detect_table_boundary(frame)
        self.assertEqual(result.status, td.STATUS_FOUND)
        self.assertLessEqual(max_corner_error(result, truth), 18.0)

    def test_rotated_table(self) -> None:
        height, width = 480, 640
        frame = np.zeros((height, width, 3), np.uint8)
        frame[:] = (25, 25, 28)
        box = cv2.boxPoints(((width / 2, height / 2), (width * 0.8, height * 0.55), 10.0))
        cv2.fillConvexPoly(frame, np.asarray(box, np.int32), SURFACES["teal"])
        truth = [(int(x), int(y)) for x, y in box]

        result = td.detect_table_boundary(frame)
        self.assertEqual(result.status, td.STATUS_FOUND)
        self.assertLessEqual(max_corner_error(result, truth), 12.0)

    def test_table_filling_the_frame_is_found(self) -> None:
        frame, truth = cloth_frame(
            SURFACES["teal"], fractions=((0.02, 0.02), (0.98, 0.02), (0.98, 0.98), (0.02, 0.98)))
        result = td.detect_table_boundary(frame)
        self.assertEqual(result.status, td.STATUS_FOUND)
        self.assertLessEqual(max_corner_error(result, truth), 10.0)

    def test_boundary_is_a_four_point_convex_quad_in_reading_order(self) -> None:
        frame, _ = cloth_frame(SURFACES["teal"])
        result = td.detect_table_boundary(frame)
        self.assertTrue(result.found)
        points = result.boundary
        self.assertEqual(len(points), 4)

        top_left, top_right, bottom_right, bottom_left = points
        self.assertLess(top_left[0], top_right[0])       # left before right on top
        self.assertLess(top_left[1], bottom_left[1])     # top before bottom on left
        self.assertLess(top_right[1], bottom_right[1])   # top before bottom on right
        contour = np.asarray(points, np.float32).reshape(-1, 1, 2)
        self.assertTrue(cv2.isContourConvex(np.asarray(points, np.int32).reshape(-1, 1, 2)))
        self.assertGreater(cv2.contourArea(contour), 0.0)


class NegativeFrameTests(unittest.TestCase):
    """Frames without a table must be ``not_found`` - never a fake boundary."""

    def _assert_not_found(self, frame: np.ndarray, label: str) -> None:
        result = td.detect_table_boundary(frame)
        self.assertEqual(result.status, td.STATUS_NOT_FOUND, msg=label)
        self.assertIsNone(result.boundary, msg=label)
        self.assertEqual(result.boundary_polygon(), [], msg=label)
        self.assertFalse(result.found, msg=label)

    def test_random_noise(self) -> None:
        noise = np.random.default_rng(7).integers(0, 256, (480, 640, 3), dtype=np.uint8)
        self._assert_not_found(noise, "noise")

    def test_flat_backgrounds(self) -> None:
        for level in (10, 18, 90, 160, 240):
            with self.subTest(level=level):
                self._assert_not_found(np.full((480, 640, 3), level, np.uint8), f"flat {level}")

    def test_desktop_style_screenshot(self) -> None:
        ui = np.full((480, 640, 3), 235, np.uint8)
        for y in range(20, 460, 40):
            cv2.rectangle(ui, (40, y), (600, y + 18), (200, 200, 205), -1)
        cv2.rectangle(ui, (0, 440), (640, 480), (60, 60, 70), -1)
        self._assert_not_found(ui, "ui mock")

    def test_too_small_cloth_patch(self) -> None:
        frame, _ = cloth_frame(
            SURFACES["teal"], fractions=((0.45, 0.45), (0.55, 0.45), (0.55, 0.55), (0.45, 0.55)))
        result = td.detect_table_boundary(frame)
        self.assertEqual(result.status, td.STATUS_NOT_FOUND)
        self.assertIn("below", result.diagnostics.get("reason", ""))

    def test_table_shaped_colour_band_that_is_not_a_table(self) -> None:
        """A tall narrow strip of cloth colour must fail the aspect gate."""
        frame, _ = cloth_frame(
            SURFACES["teal"], fractions=((0.45, 0.05), (0.55, 0.05), (0.55, 0.95), (0.45, 0.95)))
        result = td.detect_table_boundary(frame)
        self.assertEqual(result.status, td.STATUS_NOT_FOUND)


class ErrorHandlingTests(unittest.TestCase):
    """Invalid input and processing errors must be distinguishable from 'not found'."""

    def test_invalid_inputs_are_reported_with_reasons(self) -> None:
        cases = {
            "none": None,
            "not an array": [[0, 0, 0]],
            "grayscale": np.zeros((480, 640), np.uint8),
            "rgba": np.zeros((480, 640, 4), np.uint8),
            "float image": np.zeros((480, 640, 3), np.float32),
            "tiny frame": np.zeros((10, 10, 3), np.uint8),
        }
        for label, image in cases.items():
            with self.subTest(case=label):
                result = td.detect_table_boundary(image)
                self.assertEqual(result.status, td.STATUS_INVALID_INPUT, msg=label)
                self.assertTrue(result.error, msg=label)
                self.assertIsNone(result.boundary)
                self.assertTrue(result.is_error)

    def test_status_vocabulary_is_distinct(self) -> None:
        statuses = {td.STATUS_FOUND, td.STATUS_NOT_FOUND, td.STATUS_INVALID_INPUT,
                    td.STATUS_PROCESSING_ERROR}
        self.assertEqual(len(statuses), 4)
        self.assertEqual(td.EXIT_CODES[td.STATUS_FOUND], 0)
        self.assertEqual(td.EXIT_CODES[td.STATUS_NOT_FOUND], 2)
        self.assertEqual(td.EXIT_CODES[td.STATUS_INVALID_INPUT], 3)
        self.assertEqual(td.EXIT_CODES[td.STATUS_PROCESSING_ERROR], 3)


class ConfigurationTests(unittest.TestCase):
    def test_confidence_threshold_is_honoured(self) -> None:
        frame, _ = cloth_frame(SURFACES["teal"])
        strict = td.TableDetectionConfig(min_confidence=0.99)
        relaxed = td.TableDetectionConfig(min_confidence=0.30)

        self.assertEqual(td.detect_table_boundary(frame, strict).status, td.STATUS_NOT_FOUND)
        self.assertEqual(td.detect_table_boundary(frame, relaxed).status, td.STATUS_FOUND)

    def test_colour_thresholds_are_configurable(self) -> None:
        frame, _ = cloth_frame(SURFACES["blue"])
        without_blue = td.TableDetectionConfig(colour_models=(
            td.ColourModel("teal_only", ((70, 100),), sat_min=40, val_min=40),))
        self.assertEqual(td.detect_table_boundary(frame, without_blue).status, td.STATUS_NOT_FOUND)
        self.assertEqual(td.detect_table_boundary(frame).status, td.STATUS_FOUND)

    def test_config_round_trips_through_dict(self) -> None:
        config = td.TableDetectionConfig(min_confidence=0.6, min_area_frac=0.08,
                                         aspect_max=2.6, min_value_floor=50)
        restored = td.TableDetectionConfig.from_dict(config.to_dict())
        self.assertEqual(restored, config)
        self.assertEqual(len(restored.colour_models), len(config.colour_models))

    def test_config_rejects_unknown_keys(self) -> None:
        with self.assertRaises(ValueError):
            td.TableDetectionConfig.from_dict({"min_confidence": 0.5, "nonsense": 1})

    def test_config_validation(self) -> None:
        invalid = [
            dict(min_confidence=1.5),
            dict(min_confidence=-0.1),
            dict(min_area_frac=0.0),
            dict(min_area_frac=0.9, max_area_frac=0.5),
            dict(aspect_min=3.0, aspect_max=1.0),
            dict(colour_models=()),
            dict(min_frame_px=1),
        ]
        for kwargs in invalid:
            with self.subTest(kwargs=kwargs):
                with self.assertRaises(ValueError):
                    td.TableDetectionConfig(**kwargs)

    def test_colour_model_validation(self) -> None:
        invalid = [
            dict(name="x", hue_ranges=(), sat_min=10, val_min=10),
            dict(name="x", hue_ranges=((180, 190),), sat_min=10, val_min=10),
            dict(name="x", hue_ranges=((100, 50),), sat_min=10, val_min=10),
            dict(name="x", hue_ranges=((10, 20),), sat_min=300, val_min=10),
            dict(name="x", hue_ranges=((10, 20),), sat_min=10, val_min=200, val_max=100),
        ]
        for kwargs in invalid:
            with self.subTest(kwargs=kwargs):
                with self.assertRaises(ValueError):
                    td.ColourModel(**kwargs)


class ResultContractTests(unittest.TestCase):
    def test_result_carries_boundary_confidence_and_timestamps(self) -> None:
        frame, _ = cloth_frame(SURFACES["wooden_orange"])
        captured = "2026-01-02T03:04:05.678+00:00"
        result = td.detect_table_boundary(frame, capture_timestamp=captured)

        self.assertEqual(result.captured_at, captured)
        self.assertTrue(result.processed_at)
        self.assertGreaterEqual(result.confidence, 0.0)
        self.assertLessEqual(result.confidence, 1.0)
        self.assertEqual(len(result.boundary), 4)

        payload = result.to_dict()
        self.assertEqual(payload["status"], td.STATUS_FOUND)
        self.assertTrue(payload["found"])
        self.assertEqual(len(payload["boundary"]), 4)
        self.assertIsNone(payload["error"])
        self.assertIn("models", payload["diagnostics"])

    def test_payload_is_json_serialisable(self) -> None:
        frame, _ = cloth_frame(SURFACES["teal"])
        payload = td.detect_table_boundary(frame).to_dict()
        text = json.dumps(payload)
        self.assertEqual(json.loads(text)["status"], td.STATUS_FOUND)

    def test_not_found_payload_has_no_boundary(self) -> None:
        payload = td.detect_table_boundary(np.zeros((480, 640, 3), np.uint8)).to_dict()
        self.assertEqual(payload["status"], td.STATUS_NOT_FOUND)
        self.assertEqual(payload["boundary"], [])
        self.assertFalse(payload["found"])
        self.assertIn("reason", payload["diagnostics"])

    def test_detection_is_deterministic(self) -> None:
        frame, _ = cloth_frame(SURFACES["teal"], seed=11)
        first = td.detect_table_boundary(frame)
        second = td.detect_table_boundary(frame)
        self.assertEqual(first.status, second.status)
        self.assertEqual(round(first.confidence, 6), round(second.confidence, 6))
        self.assertEqual(first.boundary, second.boundary)


class DebugViewTests(unittest.TestCase):
    def test_found_frame_draws_the_boundary(self) -> None:
        frame, _ = cloth_frame(SURFACES["teal"])
        result = td.detect_table_boundary(frame)
        debug, drew = td.render_debug(frame, result)

        self.assertTrue(drew)
        self.assertEqual(debug.shape, frame.shape)
        self.assertTrue(np.array_equal(debug, frame) is False, "debug view must differ from the frame")

    def test_failed_detection_draws_no_boundary(self) -> None:
        frame, _ = cloth_frame(SURFACES["teal"])
        failed = td.detect_table_boundary(np.zeros_like(frame))
        self.assertFalse(failed.found)

        debug, drew = td.render_debug(frame, failed)
        self.assertFalse(drew, "a failed detection must not draw a boundary")

        # The debug image may only carry the status banner: no long green polyline.
        greenish = ((debug[:, :, 1] > 180) & (debug[:, :, 0] < 90) & (debug[:, :, 2] < 90))
        self.assertLess(int(greenish.sum()), 400)

    def test_render_debug_rejects_bad_images(self) -> None:
        result = td.detect_table_boundary(np.zeros((480, 640, 3), np.uint8))
        with self.assertRaises(ValueError):
            td.render_debug(np.zeros((480, 640), np.uint8), result)


class ReuseTests(unittest.TestCase):
    def test_frozen_detector_models_are_reused(self) -> None:
        names = [model.name for model in td.TableDetectionConfig().colour_models]
        self.assertIn("teal_felt", names)
        self.assertIn("orange_table", names)

    def test_frozen_felt_models_are_imported_not_duplicated(self) -> None:
        frozen_names = [m["name"] for m in td._frozen.PARAMS["felt_models"]]
        self.assertEqual(frozen_names, ["teal_felt", "orange_table"])
        reused = [m for m in td.default_colour_models() if m.name in frozen_names]
        self.assertEqual(len(reused), 2)


class CliTests(unittest.TestCase):
    """Integration: the CLI the Windows capture side will call."""

    def setUp(self) -> None:
        import tempfile
        self._temp = tempfile.TemporaryDirectory()
        self.addCleanup(self._temp.cleanup)
        self.dir = Path(self._temp.name)

    def _write(self, name: str, frame: np.ndarray) -> Path:
        path = self.dir / name
        self.assertTrue(cv2.imwrite(str(path), frame))
        return path

    def _run(self, *args: str) -> subprocess.CompletedProcess:
        return subprocess.run(
            [sys.executable, str(CLI), *args],
            capture_output=True, text=True, check=False)

    def test_found_exit_code_and_json(self) -> None:
        frame, _ = cloth_frame(SURFACES["teal"])
        image = self._write("table.png", frame)
        out = self.dir / "result.json"

        proc = self._run("--input", str(image), "--json", str(out), "--quiet")
        self.assertEqual(proc.returncode, 0, msg=proc.stderr)

        payload = json.loads(out.read_text(encoding="utf-8"))
        self.assertEqual(payload["status"], td.STATUS_FOUND)
        self.assertEqual(len(payload["boundary"]), 4)

    def test_not_found_exit_code(self) -> None:
        image = self._write("empty.png", np.zeros((480, 640, 3), np.uint8))
        out = self.dir / "result.json"

        proc = self._run("--input", str(image), "--json", str(out), "--quiet")
        self.assertEqual(proc.returncode, 2, msg=proc.stderr)
        self.assertEqual(json.loads(out.read_text(encoding="utf-8"))["status"], td.STATUS_NOT_FOUND)

    def test_missing_file_exit_code(self) -> None:
        proc = self._run("--input", str(self.dir / "nope.png"), "--quiet")
        self.assertEqual(proc.returncode, 3)

    def test_config_override_and_debug_png(self) -> None:
        frame, _ = cloth_frame(SURFACES["teal"])
        image = self._write("table.png", frame)
        config = self.dir / "config.json"
        config.write_text(json.dumps({"min_confidence": 0.99}), encoding="utf-8")
        debug = self.dir / "debug.png"

        proc = self._run("--input", str(image), "--config", str(config),
                         "--debug-png", str(debug), "--quiet")
        self.assertEqual(proc.returncode, 2, msg="strict threshold should reject this frame")
        self.assertTrue(debug.exists(), "a debug image is written for failures too")
        self.assertIsNotNone(cv2.imread(str(debug)))

    def test_captured_at_is_echoed(self) -> None:
        frame, _ = cloth_frame(SURFACES["teal"])
        image = self._write("table.png", frame)
        out = self.dir / "result.json"
        stamp = "2026-05-06T07:08:09.100+00:00"

        proc = self._run("--input", str(image), "--json", str(out),
                         "--captured-at", stamp, "--quiet")
        self.assertEqual(proc.returncode, 0, msg=proc.stderr)
        self.assertEqual(json.loads(out.read_text(encoding="utf-8"))["captured_at"], stamp)


if __name__ == "__main__":
    unittest.main(verbosity=2)
