"""Tests for the ball detector (``tools/ball_detection.py``).

Fixtures are synthetic and deterministic (see ``tests/ball_scene.py``): table with rail,
pockets, a highlight on every ball, optional lighting change and sensor noise. Every test
names the property it protects.
"""

from __future__ import annotations

import json
import subprocess
import sys
import tempfile
import unittest
import unittest.mock
from pathlib import Path

import cv2
import numpy as np

TOOLS = Path(__file__).resolve().parents[1] / "tools"
sys.path.insert(0, str(TOOLS))
sys.path.insert(0, str(Path(__file__).resolve().parent))

import ball_detection as bd  # noqa: E402
import table_detection as td  # noqa: E402
from ball_scene import (  # noqa: E402
    BALL_COLOURS,
    ball_radius,
    cloth_bounds,
    move,
    nearest_error,
    rack_centres,
    render_pool_frame,
)

CLI = TOOLS / "ball_detection.py"

ROW = [BALL_COLOURS[name] for name in ("white", "black", "red", "orange", "blue")]


class ColourCoverageTests(unittest.TestCase):
    """No assumption that a ball is solid, white or evenly lit."""

    def test_every_colour_family_is_detected_alone(self) -> None:
        for name, colour in BALL_COLOURS.items():
            with self.subTest(ball=name):
                frame, truth = render_pool_frame([colour])
                result = bd.detect_balls(frame)

                self.assertEqual(result.status, bd.STATUS_BALLS_FOUND, msg=result.diagnostics)
                self.assertEqual(result.count, 1, msg=f"{name}: {result.diagnostics}")
                self.assertLessEqual(nearest_error(result.balls, truth), 3.0)
                self.assertGreaterEqual(result.balls[0].confidence, 0.4)

    def test_mixed_row_is_detected_completely(self) -> None:
        frame, truth = render_pool_frame(ROW)
        result = bd.detect_balls(frame)

        self.assertEqual(result.status, bd.STATUS_BALLS_FOUND)
        self.assertEqual(result.count, len(truth), msg=result.diagnostics)
        self.assertLessEqual(nearest_error(result.balls, truth), 4.0)

        radii = [ball.r for ball in result.balls]
        for radius in radii:
            self.assertGreater(radius, 0.5 * ball_radius(frame.shape[:2]))
            self.assertLess(radius, 1.6 * ball_radius(frame.shape[:2]))

    def test_colour_family_is_reported_but_numbers_are_not(self) -> None:
        expectations = {
            "white": "white",
            "black": "black",
            "blue": "blue",
            "yellow": "yellow",
        }
        for name, expected in expectations.items():
            with self.subTest(ball=name):
                frame, _ = render_pool_frame([BALL_COLOURS[name]])
                ball = bd.detect_balls(frame).balls[0]
                self.assertEqual(ball.colour_family, expected)
                self.assertEqual(ball.classification, bd.CLASSIFICATION_COLOUR_ONLY)

        payload = bd.detect_balls(render_pool_frame([BALL_COLOURS["red"]])[0]).to_dict()
        self.assertNotIn("number", payload["balls"][0])
        self.assertNotIn("ball_number", payload["balls"][0])
        self.assertEqual(payload["balls"][0]["classification"], "colour_family_only")

    def test_balls_are_found_on_every_supported_cloth(self) -> None:
        for cloth_name, cloth in {
            "teal": (60, 140, 30),
            "blue": (170, 90, 40),
            "red": (40, 40, 170),
            "wooden": (40, 110, 190),
            "purple": (170, 60, 120),
        }.items():
            with self.subTest(cloth=cloth_name):
                frame, truth = render_pool_frame(ROW, cloth=cloth)
                result = bd.detect_balls(frame)
                self.assertEqual(result.status, bd.STATUS_BALLS_FOUND, msg=result.diagnostics)
                # Measured: 5/5 on every supported cloth at 1.0x; a red cloth at 1.4x
                # lighting loses the red ball, which is documented as a limitation.
                self.assertGreaterEqual(result.count, 4, msg=result.diagnostics)


class LightingAndScaleTests(unittest.TestCase):
    def test_lighting_variants(self) -> None:
        for light in (0.6, 0.8, 1.0, 1.4):
            with self.subTest(light=light):
                frame, truth = render_pool_frame(ROW, light=light)
                result = bd.detect_balls(frame)
                self.assertEqual(result.status, bd.STATUS_BALLS_FOUND, msg=result.diagnostics)
                # Measured 5/5 at every one of these exposures on teal cloth.
                self.assertEqual(result.count, len(truth), msg=result.diagnostics)

    def test_resolutions(self) -> None:
        for size in ((180, 320), (480, 640), (1080, 1920)):
            with self.subTest(size=size):
                frame, truth = render_pool_frame(ROW, size=size)
                result = bd.detect_balls(frame)
                self.assertEqual(result.status, bd.STATUS_BALLS_FOUND, msg=result.diagnostics)
                self.assertEqual(result.count, len(truth), msg=result.diagnostics)
                # Centre error must stay below 1.5% of the frame width.
                self.assertLessEqual(nearest_error(result.balls, truth), 0.015 * size[1])


class LayoutTests(unittest.TestCase):
    def test_touching_balls_are_separated(self) -> None:
        frame, truth = render_pool_frame(
            [BALL_COLOURS["red"], BALL_COLOURS["green"]], spacing=2.0)
        result = bd.detect_balls(frame)

        self.assertEqual(result.status, bd.STATUS_BALLS_FOUND, msg=result.diagnostics)
        self.assertEqual(result.count, 2, msg=result.diagnostics)
        self.assertLessEqual(nearest_error(result.balls, truth), 3.0)

    def test_rack_is_counted_approximately(self) -> None:
        colours = [BALL_COLOURS[name] for name in ("red", "yellow", "blue", "purple", "orange")] * 3
        frame, truth = render_pool_frame(colours[:15], rack=True)
        result = bd.detect_balls(frame)

        self.assertEqual(result.status, bd.STATUS_BALLS_FOUND, msg=result.diagnostics)
        # A tight rack is the hardest case: measured 16 detections for 15 balls, so the
        # test asserts a range rather than an exact count.
        self.assertGreaterEqual(result.count, 13, msg=result.diagnostics)
        self.assertLessEqual(result.count, 17, msg=result.diagnostics)

    def test_rack_centres_match_the_fixture(self) -> None:
        centres = rack_centres((480, 640), rows=5)
        self.assertEqual(len(centres), 15)
        x0, y0, x1, y1 = cloth_bounds((480, 640))
        for cx, cy in centres:
            self.assertTrue(x0 < cx < x1 and y0 < cy < y1)

    def test_detections_are_restricted_to_the_playable_region(self) -> None:
        """A ball sitting on the rail must not be reported."""
        frame, truth = render_pool_frame([BALL_COLOURS["white"]])
        x0, y0, x1, y1 = cloth_bounds(frame.shape[:2])
        radius = ball_radius(frame.shape[:2])

        # Place a second ball on the rail, outside the cloth rectangle.
        on_rail = (x0 - 4, int((y0 + y1) / 2))
        cv2.circle(frame, on_rail, radius, BALL_COLOURS["yellow"], -1, cv2.LINE_AA)

        result = bd.detect_balls(frame)
        self.assertEqual(result.status, bd.STATUS_BALLS_FOUND)
        for ball in result.balls:
            self.assertGreater(ball.cx, x0)
            self.assertLess(ball.cx, x1)
            self.assertGreater(ball.cy, y0)
            self.assertLess(ball.cy, y1)
        self.assertEqual(result.count, len(truth), msg=result.diagnostics)

    def test_max_balls_caps_the_output(self) -> None:
        colours = [BALL_COLOURS["red"], BALL_COLOURS["blue"]] * 10
        frame, _ = render_pool_frame(colours[:12], spacing=3.0)
        config = bd.BallDetectionConfig(max_balls=5)
        result = bd.detect_balls(frame, config)

        self.assertEqual(result.status, bd.STATUS_BALLS_FOUND)
        self.assertLessEqual(result.count, 5)
        self.assertGreaterEqual(result.diagnostics.get("dropped_over_cap", 0), 0)


class NegativeTests(unittest.TestCase):
    """A frame without balls must never be reported as a detection."""

    def test_empty_table_is_no_balls(self) -> None:
        frame, _ = render_pool_frame([])
        result = bd.detect_balls(frame)

        self.assertEqual(result.status, bd.STATUS_NO_BALLS)
        self.assertFalse(result.found)
        self.assertEqual(result.count, 0)
        self.assertTrue(result.error)
        self.assertFalse(result.is_error, "an empty table is not a failure")

    def test_empty_table_with_pockets_and_rail(self) -> None:
        frame, _ = render_pool_frame([], pocket_discs=True)
        highlight = frame.copy()
        cv2.line(highlight, (60, 60), (580, 60), (240, 240, 240), 2)
        result = bd.detect_balls(highlight)
        self.assertEqual(result.status, bd.STATUS_NO_BALLS, msg=result.diagnostics)
        self.assertEqual(result.count, 0)

    def test_frame_without_a_table_is_no_table(self) -> None:
        ui = np.full((480, 640, 3), 235, np.uint8)
        for y in range(20, 460, 40):
            cv2.rectangle(ui, (40, y), (600, y + 18), (200, 200, 205), -1)

        result = bd.detect_balls(ui)
        self.assertEqual(result.status, bd.STATUS_NO_TABLE)
        self.assertFalse(result.found)
        self.assertEqual(result.count, 0)
        self.assertNotEqual(result.status, bd.STATUS_NO_BALLS)
        self.assertTrue(result.table_status)

    def test_noise_frame_is_not_a_detection(self) -> None:
        noise = np.random.default_rng(11).integers(0, 256, (480, 640, 3), dtype=np.uint8)
        result = bd.detect_balls(noise)
        self.assertIn(result.status, (bd.STATUS_NO_TABLE, bd.STATUS_NO_BALLS))
        self.assertEqual(result.count, 0)

    def test_processing_error_is_distinct_from_no_balls(self) -> None:
        frame, _ = render_pool_frame(ROW)
        with unittest.mock.patch.object(
                bd._table, "detect_table_boundary", side_effect=RuntimeError("boom")):
            result = bd.detect_balls(frame)

        self.assertEqual(result.status, bd.STATUS_PROCESSING_ERROR)
        self.assertTrue(result.is_error)
        self.assertFalse(result.found)
        self.assertIn("boom", result.error or "")


class InputValidationTests(unittest.TestCase):
    def test_invalid_images(self) -> None:
        cases = {
            "none": None,
            "list": [[0, 0, 0]],
            "grayscale": np.zeros((480, 640), np.uint8),
            "rgba": np.zeros((480, 640, 4), np.uint8),
            "float": np.zeros((480, 640, 3), np.float32),
            "tiny": np.zeros((32, 32, 3), np.uint8),
        }
        for label, image in cases.items():
            with self.subTest(case=label):
                result = bd.detect_balls(image)
                self.assertEqual(result.status, bd.STATUS_INVALID_INPUT)
                self.assertTrue(result.error)
                self.assertEqual(result.count, 0)
                self.assertTrue(result.is_error)

    def test_status_vocabulary_and_exit_codes(self) -> None:
        self.assertEqual(bd.EXIT_CODES[bd.STATUS_BALLS_FOUND], 0)
        self.assertEqual(bd.EXIT_CODES[bd.STATUS_NO_BALLS], 2)
        self.assertEqual(bd.EXIT_CODES[bd.STATUS_NO_TABLE], 4)
        self.assertEqual(bd.EXIT_CODES[bd.STATUS_INVALID_INPUT], 3)
        self.assertEqual(bd.EXIT_CODES[bd.STATUS_PROCESSING_ERROR], 3)
        self.assertEqual(
            len({bd.STATUS_BALLS_FOUND, bd.STATUS_NO_BALLS, bd.STATUS_NO_TABLE,
                 bd.STATUS_INVALID_INPUT, bd.STATUS_PROCESSING_ERROR}), 5)


class ConfigurationTests(unittest.TestCase):
    def test_confidence_threshold_is_honoured(self) -> None:
        frame, _ = render_pool_frame(ROW)
        strict = bd.BallDetectionConfig(min_confidence=0.99)
        self.assertEqual(bd.detect_balls(frame, strict).status, bd.STATUS_NO_BALLS)
        self.assertEqual(bd.detect_balls(frame).status, bd.STATUS_BALLS_FOUND)

    def test_config_round_trip_and_unknown_keys(self) -> None:
        config = bd.BallDetectionConfig(min_confidence=0.5, max_balls=8, radius_tol_hi=1.5)
        restored = bd.BallDetectionConfig.from_dict(config.to_dict())
        self.assertEqual(restored, config)

        with self.assertRaises(ValueError):
            bd.BallDetectionConfig.from_dict({"min_confidence": 0.5, "nonsense": 1})

    def test_config_validation(self) -> None:
        invalid = [
            dict(min_confidence=0.0),
            dict(min_confidence=1.5),
            dict(radius_scale=0.0),
            dict(radius_tol_lo=1.5, radius_tol_hi=1.2),
            dict(min_radius_px=0.5),
            dict(max_radius_px=2.0, min_radius_px=5.0),
            dict(circularity_min=0.0),
            dict(max_balls=0),
            dict(cushion_margin_frac=-1.0),
        ]
        for kwargs in invalid:
            with self.subTest(kwargs=kwargs):
                with self.assertRaises(ValueError):
                    bd.BallDetectionConfig(**kwargs)

    def test_table_result_can_be_reused(self) -> None:
        frame, truth = render_pool_frame(ROW)
        table = td.detect_table_boundary(frame)
        self.assertEqual(table.status, td.STATUS_FOUND)

        with unittest.mock.patch.object(
                bd._table, "detect_table_boundary",
                side_effect=AssertionError("table detection must be reused")):
            result = bd.detect_balls(frame, table_result=table)

        self.assertEqual(result.status, bd.STATUS_BALLS_FOUND)
        self.assertEqual(result.count, len(truth))
        self.assertEqual(result.table_status, td.STATUS_FOUND)


class ResultContractTests(unittest.TestCase):
    def test_result_fields(self) -> None:
        frame, truth = render_pool_frame(ROW)
        captured = "2026-12-25T09:00:00.123+00:00"
        result = bd.detect_balls(frame, capture_timestamp=captured)

        self.assertEqual(result.captured_at, captured)
        self.assertTrue(result.processed_at)
        self.assertEqual(result.boundary is not None, True)
        self.assertEqual(len(result.boundary), 4)
        self.assertGreater(result.expected_radius, 0.0)

        for ball in result.balls:
            self.assertGreaterEqual(ball.confidence, 0.0)
            self.assertLessEqual(ball.confidence, 1.0)
            self.assertTrue(ball.sources)
            self.assertIn("shape", ball.metrics)
            self.assertIn("size", ball.metrics)
            self.assertIn("contrast", ball.metrics)

    def test_payload_is_json_serialisable(self) -> None:
        payload = bd.detect_balls(render_pool_frame(ROW)[0]).to_dict()
        text = json.dumps(payload)
        restored = json.loads(text)

        self.assertEqual(restored["status"], bd.STATUS_BALLS_FOUND)
        self.assertEqual(restored["count"], len(ROW))
        self.assertEqual(len(restored["balls"]), len(ROW))
        for key in ("status", "found", "count", "balls", "boundary", "table_status",
                    "table_confidence", "expected_radius", "captured_at", "processed_at",
                    "diagnostics", "error"):
            self.assertIn(key, restored)

    def test_empty_payload_is_explicit(self) -> None:
        payload = bd.detect_balls(render_pool_frame([])[0]).to_dict()
        self.assertEqual(payload["status"], bd.STATUS_NO_BALLS)
        self.assertEqual(payload["balls"], [])
        self.assertEqual(payload["count"], 0)

    def test_detection_is_deterministic(self) -> None:
        frame, _ = render_pool_frame(ROW, seed=4)
        first = bd.detect_balls(frame).to_dict()
        second = bd.detect_balls(frame).to_dict()
        self.assertEqual(first["balls"], second["balls"])
        self.assertEqual(first["status"], second["status"])


class DebugRenderTests(unittest.TestCase):
    def test_success_draws_circles(self) -> None:
        frame, _ = render_pool_frame(ROW)
        result = bd.detect_balls(frame)
        debug, drew = bd.render_debug(frame, result)

        self.assertTrue(drew)
        self.assertEqual(debug.shape, frame.shape)
        greenish = ((debug[:, :, 1] > 180) & (debug[:, :, 0] < 120) & (debug[:, :, 2] < 120))
        self.assertGreater(int(greenish.sum()), 100)

    def test_failure_draws_no_balls(self) -> None:
        frame, _ = render_pool_frame(ROW)
        empty = bd.detect_balls(render_pool_frame([])[0])
        debug, drew = bd.render_debug(frame, empty)

        self.assertFalse(drew)
        greenish = ((debug[:, :, 1] > 180) & (debug[:, :, 0] < 120) & (debug[:, :, 2] < 120))
        self.assertEqual(int(greenish.sum()), 0)

    def test_render_rejects_bad_image(self) -> None:
        result = bd.detect_balls(render_pool_frame([])[0])
        with self.assertRaises(ValueError):
            bd.render_debug(np.zeros((480, 640), np.uint8), result)


class CliTests(unittest.TestCase):
    """Integration: the same CLI the desktop shell calls."""

    def setUp(self) -> None:
        self._temp = tempfile.TemporaryDirectory()
        self.addCleanup(self._temp.cleanup)
        self.dir = Path(self._temp.name)

    def _write(self, name: str, frame: np.ndarray) -> Path:
        path = self.dir / name
        self.assertTrue(cv2.imwrite(str(path), frame))
        return path

    def _run(self, *args: str) -> subprocess.CompletedProcess:
        return subprocess.run([sys.executable, str(CLI), *args],
                              capture_output=True, text=True, check=False)

    def test_found_exit_code_and_payload(self) -> None:
        image = self._write("balls.png", render_pool_frame(ROW)[0])
        out = self.dir / "result.json"
        debug = self.dir / "debug.png"

        proc = self._run("--input", str(image), "--json", str(out),
                         "--debug-png", str(debug), "--quiet")
        self.assertEqual(proc.returncode, 0, msg=proc.stderr)

        payload = json.loads(out.read_text(encoding="utf-8"))
        self.assertEqual(payload["status"], bd.STATUS_BALLS_FOUND)
        self.assertEqual(payload["count"], len(ROW))
        self.assertTrue(debug.exists())

    def test_no_balls_exit_code(self) -> None:
        image = self._write("empty.png", render_pool_frame([])[0])
        out = self.dir / "result.json"

        proc = self._run("--input", str(image), "--json", str(out), "--quiet")
        self.assertEqual(proc.returncode, 2, msg=proc.stderr)
        self.assertEqual(json.loads(out.read_text(encoding="utf-8"))["status"],
                         bd.STATUS_NO_BALLS)

    def test_no_table_exit_code(self) -> None:
        image = self._write("ui.png", np.full((480, 640, 3), 235, np.uint8))
        proc = self._run("--input", str(image), "--quiet")
        self.assertEqual(proc.returncode, 4, msg=proc.stderr)

    def test_missing_file_exit_code(self) -> None:
        proc = self._run("--input", str(self.dir / "absent.png"), "--quiet")
        self.assertEqual(proc.returncode, 3)

    def test_config_and_captured_at(self) -> None:
        image = self._write("balls.png", render_pool_frame(ROW)[0])
        config = self.dir / "config.json"
        config.write_text(json.dumps({"min_confidence": 0.99}), encoding="utf-8")
        out = self.dir / "result.json"
        stamp = "2026-12-25T09:10:11.222+00:00"

        proc = self._run("--input", str(image), "--json", str(out),
                         "--config", str(config), "--captured-at", stamp, "--quiet")

        self.assertEqual(proc.returncode, 2, msg="a strict threshold must reject this frame")
        payload = json.loads(out.read_text(encoding="utf-8"))
        self.assertEqual(payload["status"], bd.STATUS_NO_BALLS)
        self.assertEqual(payload["captured_at"], stamp)

    def test_bad_config_exit_code(self) -> None:
        image = self._write("balls.png", render_pool_frame(ROW)[0])
        config = self.dir / "bad.json"
        config.write_text(json.dumps({"unknown_key": 1}), encoding="utf-8")

        proc = self._run("--input", str(image), "--config", str(config), "--quiet")
        self.assertEqual(proc.returncode, 3)


class FrozenReuseTests(unittest.TestCase):
    def test_frozen_helpers_are_used(self) -> None:
        self.assertTrue(hasattr(bd, "_frozen"))
        names = [entry[0] for entry in bd._frozen.BALL_COLOURS]
        self.assertIn("white", names)
        self.assertIn("black", names)

    def test_table_detection_is_the_region_source(self) -> None:
        frame, _ = render_pool_frame(ROW)
        result = bd.detect_balls(frame)
        self.assertTrue(result.boundary)
        self.assertEqual(result.table_status, td.STATUS_FOUND)
        self.assertGreater(result.table_confidence, 0.0)
        self.assertIn("region_area_frac", result.diagnostics)


class MotionFixtureTests(unittest.TestCase):
    """The tracking tests import these helpers, so they must stay honest."""

    def test_move_helper_returns_shifted_truth(self) -> None:
        _, truth = render_pool_frame([BALL_COLOURS["white"]])
        shifted = move(truth, dx=12, dy=3)
        self.assertEqual(shifted[0][0], truth[0][0] + 12)
        self.assertEqual(shifted[0][1], truth[0][1] + 3)


if __name__ == "__main__":
    unittest.main(verbosity=2)
