"""Tests for :mod:`tools.cue_detection` -- cue ball and cue stick detection.

Everything here is synthetic: frames are rendered by :mod:`tests.cue_scene`, which draws a table,
balls and a parameterised stick and returns the exact geometry it drew. No real 8 Ball Pool
screenshot is used anywhere, so the numbers below describe *these* renders only -- they are not a
claim about accuracy on a phone capture.

The tests are grouped by what is being claimed:

* cue-ball evidence and its configuration (including a cue ball that is not white),
* stick geometry: angle, endpoints, partial visibility, occlusion,
* association between the two, and the statuses/exits a caller can rely on,
* the structured payload and the CLI,
* integration with ``ball_detection``/``ball_tracking`` and reuse of an existing ball result.
"""

from __future__ import annotations

import json
import math
import tempfile
import unittest
from dataclasses import FrozenInstanceError
from pathlib import Path
from unittest import mock

import sys

import cv2
import numpy as np

TOOLS = Path(__file__).resolve().parents[1] / "tools"
sys.path.insert(0, str(TOOLS))
sys.path.insert(0, str(Path(__file__).resolve().parent))

import ball_detection  # noqa: E402
import ball_tracking  # noqa: E402
import cue_detection  # noqa: E402
from ball_scene import BALL_COLOURS, render_pool_frame  # noqa: E402
from cue_scene import (  # noqa: E402
    CUE_BALL_COLOURS,
    STICK_COLOURS,
    along_stick,
    angle_error,
    endpoint_error,
    place_balls_clear_of_stick,
    render_cue_frame,
)

DEFAULT_OBJECTS = [BALL_COLOURS["red"], BALL_COLOURS["blue"], BALL_COLOURS["yellow"]]
DEFAULT_STICK = object()


def cue_frame(
    angle: float = 45.0,
    *,
    cue_colour=None,
    objects=None,
    stick=DEFAULT_STICK,
    seed: int = 3,
    **kwargs,
):
    """Renders a cue frame whose object balls never touch the stick (unless asked to)."""
    cue = CUE_BALL_COLOURS["white"] if cue_colour is None else cue_colour
    colours = [cue] + list(DEFAULT_OBJECTS if objects is None else objects)
    centres = kwargs.pop("centres", None)
    if centres is None:
        centres = place_balls_clear_of_stick(angle)
    stick_settings = {"angle": angle} if stick is DEFAULT_STICK else stick
    return render_cue_frame(colours, centres=centres, stick=stick_settings, seed=seed, **kwargs)


def detect(image, config=None, **kwargs):
    """Detects with an explicit ball pass, i.e. the same pipeline the app uses."""
    balls = ball_detection.detect_balls(image)
    return cue_detection.detect_cue(image, config=config, ball_result=balls, **kwargs)


def cue_centre_error(result, truth) -> float:
    ball = result.cue_ball
    if ball is None:
        return float("inf")
    cx, cy = truth["balls"][0][0], truth["balls"][0][1]
    return math.hypot(ball.cx - cx, ball.cy - cy)


class CueConfigTests(unittest.TestCase):
    """The configuration is the documented surface: it must round-trip and reject nonsense."""

    def test_defaults_are_valid_and_frozen(self):
        config = cue_detection.CueDetectionConfig()
        self.assertEqual(config.cue_ball_families, ("white",))
        with self.assertRaises(FrozenInstanceError):
            config.min_stick_confidence = 0.1  # type: ignore[misc]

    def test_dict_round_trip_is_lossless_and_json_safe(self):
        config = cue_detection.CueDetectionConfig(
            weight_whiteness=0.31,
            min_stick_confidence=0.57,
            cue_ball_families=("white", "yellow"),
        )
        encoded = json.dumps(config.to_dict())
        restored = cue_detection.CueDetectionConfig.from_dict(json.loads(encoded))
        self.assertEqual(restored, config)
        self.assertEqual(restored.cue_ball_families, ("white", "yellow"))

    def test_from_dict_without_data_returns_defaults(self):
        self.assertEqual(cue_detection.CueDetectionConfig.from_dict(None),
                         cue_detection.CueDetectionConfig())

    def test_unknown_keys_are_rejected(self):
        with self.assertRaises(ValueError):
            cue_detection.CueDetectionConfig.from_dict({"min_stick_confidance": 0.5})

    def test_negative_weight_is_rejected(self):
        with self.assertRaises(ValueError):
            cue_detection.CueDetectionConfig(weight_whiteness=-0.1)

    def test_all_weights_zero_is_rejected(self):
        with self.assertRaises(ValueError):
            cue_detection.CueDetectionConfig(
                weight_whiteness=0.0, weight_brightness=0.0, weight_uniformity=0.0,
                weight_colour_family=0.0, weight_size=0.0, weight_isolation=0.0)

    def test_cue_ball_thresholds_must_be_ordered(self):
        with self.assertRaises(ValueError):
            cue_detection.CueDetectionConfig(cue_ball_ambiguous_floor=0.9,
                                             min_cue_ball_confidence=0.5)

    def test_stick_length_limits_must_be_ordered(self):
        with self.assertRaises(ValueError):
            cue_detection.CueDetectionConfig(min_length_radii=20.0, expected_length_radii=10.0)
        with self.assertRaises(ValueError):
            cue_detection.CueDetectionConfig(expected_length_radii=45.0, max_length_radii=20.0)

    def test_partial_fraction_bounds(self):
        with self.assertRaises(ValueError):
            cue_detection.CueDetectionConfig(partial_fraction=1.5)

    def test_empty_palette_is_rejected(self):
        with self.assertRaises(ValueError):
            cue_detection.CueDetectionConfig(cue_ball_families=())

    def test_palette_is_normalised(self):
        config = cue_detection.CueDetectionConfig(cue_ball_families=(" White ", "YELLOW"))
        self.assertEqual(config.cue_ball_families, ("white", "yellow"))


class CueBallTests(unittest.TestCase):
    """The cue ball is *ranked*, never assumed: every element of the evidence is reported."""

    def test_every_rendered_cue_ball_variant_is_found(self):
        for name, colour in CUE_BALL_COLOURS.items():
            with self.subTest(cue_ball=name):
                image, truth = cue_frame(45, cue_colour=colour)
                result = detect(image)
                self.assertEqual(result.status, cue_detection.STATUS_CUE_DETECTED)
                self.assertEqual(result.cue_ball_status, cue_detection.CUE_BALL_DETECTED)
                self.assertLess(cue_centre_error(result, truth), 2.0)
                self.assertGreaterEqual(result.cue_ball.confidence,
                                        cue_detection.CueDetectionConfig().min_cue_ball_confidence)

    def test_evidence_payload_has_every_component(self):
        image, _ = cue_frame(45)
        result = detect(image)
        evidence = result.as_dict()["cue_ball"]["evidence"]
        for key in ("whiteness", "brightness", "uniformity", "size", "isolation",
                    "saturation", "value"):
            self.assertIn(key, evidence)
            self.assertIsInstance(evidence[key], (int, float))

    def test_cue_ball_is_not_assumed_to_be_white(self):
        """A yellow cue ball is found when the palette says so, even with whiteness switched off."""
        config = cue_detection.CueDetectionConfig(
            cue_ball_families=("yellow",), weight_whiteness=0.0, weight_colour_family=0.34)
        image, truth = cue_frame(45, cue_colour=BALL_COLOURS["yellow"],
                                 objects=[CUE_BALL_COLOURS["white"], BALL_COLOURS["blue"],
                                          BALL_COLOURS["red"]])
        result = detect(image, config=config)
        self.assertEqual(result.cue_ball_status, cue_detection.CUE_BALL_DETECTED)
        self.assertEqual(result.cue_ball.colour_family, "yellow")
        self.assertLess(cue_centre_error(result, truth), 2.0)

    def test_default_palette_prefers_the_white_ball(self):
        """The default palette is white: with a yellow cue ball and a white ball, white wins.

        This is a documented assumption of the *default* configuration, not of the detector: the
        previous test switches it off with two config values.
        """
        image, truth = cue_frame(45, cue_colour=BALL_COLOURS["yellow"],
                                 objects=[CUE_BALL_COLOURS["white"], BALL_COLOURS["blue"],
                                          BALL_COLOURS["red"]])
        result = detect(image)
        self.assertEqual(result.cue_ball.colour_family, "white")
        self.assertNotEqual((round(result.cue_ball.cx), round(result.cue_ball.cy)),
                            (round(truth["balls"][0][0]), round(truth["balls"][0][1])))

    def test_two_identical_white_balls_are_ambiguous(self):
        image, _ = cue_frame(45, objects=[CUE_BALL_COLOURS["white"], BALL_COLOURS["red"],
                                          BALL_COLOURS["blue"]])
        result = detect(image)
        self.assertEqual(result.status, cue_detection.STATUS_AMBIGUOUS)
        self.assertEqual(result.cue_ball_status, cue_detection.CUE_BALL_AMBIGUOUS)
        self.assertIsNotNone(result.runner_up)
        self.assertLess(result.cue_ball.confidence - result.runner_up.confidence,
                        cue_detection.CueDetectionConfig().cue_ball_margin_min)

    def test_table_of_coloured_balls_is_never_a_confident_cue_ball(self):
        image, _ = cue_frame(45, cue_colour=BALL_COLOURS["red"],
                             objects=[BALL_COLOURS["blue"], BALL_COLOURS["yellow"],
                                      BALL_COLOURS["purple"]])
        result = detect(image)
        self.assertNotEqual(result.status, cue_detection.STATUS_CUE_DETECTED)
        self.assertIn(result.cue_ball_status,
                      (cue_detection.CUE_BALL_NOT_FOUND, cue_detection.CUE_BALL_AMBIGUOUS))

    def test_no_balls_at_all_is_no_cue(self):
        image, _ = render_pool_frame([], size=(480, 640), seed=3)
        result = cue_detection.detect_cue(image)
        self.assertEqual(result.status, cue_detection.STATUS_NO_CUE)
        self.assertEqual(result.cue_ball_status, cue_detection.CUE_BALL_NOT_FOUND)
        self.assertIsNone(result.cue_ball)

    def test_dim_lighting_still_yields_a_cue_ball(self):
        image, truth = cue_frame(45, light=0.6)
        result = detect(image)
        self.assertEqual(result.cue_ball_status, cue_detection.CUE_BALL_DETECTED)
        self.assertLess(cue_centre_error(result, truth), 2.0)


class StickGeometryTests(unittest.TestCase):
    """Stick answers are geometry only: endpoints, orientation, confidence, visibility."""

    def test_angle_sweep(self):
        for angle in range(0, 180, 15):
            with self.subTest(angle=angle):
                image, truth = cue_frame(angle)
                result = detect(image)
                self.assertIn(result.stick_status,
                              (cue_detection.STICK_DETECTED, cue_detection.STICK_PARTIAL))
                self.assertIsNotNone(result.stick)
                self.assertLessEqual(
                    angle_error(truth["cue"]["angle"], result.stick.orientation_deg), 2.0)
                self.assertLessEqual(
                    endpoint_error(result.stick.endpoints,
                                   (truth["cue"]["tip"], truth["cue"]["butt"])), 6.0)
                self.assertGreater(result.stick.length_px, 0.0)
                self.assertGreater(result.stick.width_px, 0.0)

    def test_orientation_is_reported_within_half_a_turn(self):
        image, _ = cue_frame(120)
        result = detect(image)
        self.assertGreaterEqual(result.stick.orientation_deg, 0.0)
        self.assertLess(result.stick.orientation_deg, 180.0)

    def test_every_stick_colour_is_found(self):
        for name, colour in STICK_COLOURS.items():
            for angle in (45, 120):
                with self.subTest(stick=name, angle=angle):
                    image, truth = cue_frame(angle, stick={"angle": angle, "colour": colour})
                    result = detect(image)
                    self.assertEqual(result.stick_status, cue_detection.STICK_DETECTED)
                    self.assertLessEqual(
                        angle_error(truth["cue"]["angle"], result.stick.orientation_deg), 2.0)
                    self.assertLessEqual(
                        endpoint_error(result.stick.endpoints,
                                       (truth["cue"]["tip"], truth["cue"]["butt"])), 6.0)

    def test_stick_lengths(self):
        for radii in (5.0, 8.0, 10.0, 12.0, 16.0):
            with self.subTest(length_radii=radii):
                image, truth = cue_frame(40, stick={"angle": 40, "length_radii": radii})
                result = detect(image)
                expected = (cue_detection.STICK_PARTIAL if radii <= 5.0
                            else cue_detection.STICK_DETECTED)
                self.assertEqual(result.stick_status, expected)
                self.assertLessEqual(
                    endpoint_error(result.stick.endpoints,
                                   (truth["cue"]["tip"], truth["cue"]["butt"])), 6.0)
                self.assertLess(result.stick.visible_fraction, 1.0)

    def test_stick_running_out_of_the_cloth_is_partial_not_wrong(self):
        """A long stick leaves the playable cloth: only the visible part may be reported."""
        for radii in (22.0, 35.0):
            with self.subTest(length_radii=radii):
                image, truth = cue_frame(40, stick={"angle": 40, "length_radii": radii})
                result = detect(image)
                self.assertEqual(result.stick_status, cue_detection.STICK_PARTIAL)
                self.assertTrue(result.stick.truncated)
                self.assertLessEqual(
                    angle_error(truth["cue"]["angle"], result.stick.orientation_deg), 3.0)
                tip = np.array(result.stick.tip, float)
                self.assertLess(
                    float(np.linalg.norm(tip - np.array(truth["cue"]["tip"], float))), 6.0)

    def test_lighting_range(self):
        for light in (0.6, 0.75, 0.9, 1.1, 1.25, 1.4):
            with self.subTest(light=light):
                image, truth = cue_frame(50, light=light)
                result = detect(image)
                self.assertEqual(result.stick_status, cue_detection.STICK_DETECTED)
                self.assertLessEqual(
                    angle_error(truth["cue"]["angle"], result.stick.orientation_deg), 2.0)
                self.assertLessEqual(
                    endpoint_error(result.stick.endpoints,
                                   (truth["cue"]["tip"], truth["cue"]["butt"])), 6.0)

    def test_occluded_stick_keeps_its_geometry(self):
        """A cloth-coloured disc in front of the shaft must not shorten or bend it."""
        for fraction in (0.35, 0.6):
            for radii in (1.0, 1.8):
                with self.subTest(fraction=fraction, occluder_radii=radii):
                    _, probe = cue_frame(30)
                    px, py = along_stick(probe["cue"], fraction)
                    image, truth = cue_frame(30, occluders=[(px, py)], occluder_radii=radii)
                    result = detect(image)
                    self.assertEqual(result.stick_status, cue_detection.STICK_DETECTED)
                    self.assertLessEqual(
                        angle_error(truth["cue"]["angle"], result.stick.orientation_deg), 2.0)
                    self.assertLessEqual(
                        endpoint_error(result.stick.endpoints,
                                       (truth["cue"]["tip"], truth["cue"]["butt"])), 7.0)

    def test_no_stick_reports_not_found(self):
        image, _ = cue_frame(45, stick=None)
        result = detect(image)
        self.assertEqual(result.status, cue_detection.STATUS_CUE_DETECTED)
        self.assertEqual(result.stick_status, cue_detection.STICK_NOT_FOUND)
        self.assertIsNone(result.stick)
        self.assertEqual(result.association, cue_detection.ASSOCIATION_NONE)

    def test_two_disagreeing_sticks_are_ambiguous(self):
        centres = place_balls_clear_of_stick(40)
        anchor = (centres[0][0] + 34.0, centres[0][1] - 52.0)
        image, _ = cue_frame(40, centres=centres,
                             extra_sticks=[{"angle": 95, "anchor": anchor}])
        result = detect(image)
        self.assertEqual(result.stick_status, cue_detection.STICK_AMBIGUOUS)
        self.assertEqual(result.status, cue_detection.STATUS_AMBIGUOUS)


class AssociationTests(unittest.TestCase):
    """The stick is only tied to the cue ball when the image supports it."""

    def test_tip_sits_just_outside_the_cue_ball(self):
        image, truth = cue_frame(45)
        result = detect(image)
        self.assertEqual(result.association, cue_detection.ASSOCIATION_TIP_AT_BALL)
        ball = np.array([truth["balls"][0][0], truth["balls"][0][1]], float)
        tip = np.array(result.stick.tip, float)
        distance = float(np.linalg.norm(tip - ball))
        self.assertGreater(distance, 0.0)
        self.assertLess(distance, 2.5 * truth["balls"][0][2])

    def test_stick_far_from_the_cue_ball_is_not_associated(self):
        centres = place_balls_clear_of_stick(45)
        far = (centres[0][0] + 0.0, centres[0][1] + 12.0 * 7.96)
        image, _ = cue_frame(45, centres=centres, stick=None,
                             extra_sticks=[{"angle": 20, "anchor": far}])
        result = detect(image)
        self.assertNotEqual(result.association, cue_detection.ASSOCIATION_TIP_AT_BALL)
        if result.stick is not None:
            self.assertEqual(result.association, cue_detection.ASSOCIATION_NONE)
            self.assertEqual(result.status, cue_detection.STATUS_AMBIGUOUS)

    def test_association_values_are_from_the_documented_set(self):
        _, probe = cue_frame(30)
        px, py = along_stick(probe["cue"], 0.5)
        frames = [cue_frame(45)[0], cue_frame(75, stick=None)[0],
                  cue_frame(30, occluders=[(px, py)])[0]]
        for image in frames:
            result = detect(image)
            self.assertIn(result.association, (cue_detection.ASSOCIATION_TIP_AT_BALL,
                                               cue_detection.ASSOCIATION_LINE_THROUGH_BALL,
                                               cue_detection.ASSOCIATION_NONE))

    def test_stick_offset_is_reported(self):
        image, _ = cue_frame(45)
        result = detect(image)
        self.assertIsNotNone(result.stick.offset_from_cue_px)
        self.assertLess(result.stick.offset_from_cue_px,
                        cue_detection.CueDetectionConfig().association_max_offset_radii
                        * result.expected_radius)


class StatusTests(unittest.TestCase):
    """A failure is its own status: it may never be reported as a confident negative."""

    def test_exit_codes_are_distinct_and_complete(self):
        codes = cue_detection.EXIT_CODES
        for status in (cue_detection.STATUS_CUE_DETECTED, cue_detection.STATUS_AMBIGUOUS,
                       cue_detection.STATUS_NO_CUE, cue_detection.STATUS_NO_TABLE,
                       cue_detection.STATUS_INVALID_INPUT, cue_detection.STATUS_PROCESSING_ERROR):
            self.assertIn(status, codes)
        self.assertEqual(codes[cue_detection.STATUS_CUE_DETECTED], 0)
        self.assertNotEqual(codes[cue_detection.STATUS_NO_CUE],
                            codes[cue_detection.STATUS_PROCESSING_ERROR])
        self.assertNotEqual(codes[cue_detection.STATUS_NO_TABLE],
                            codes[cue_detection.STATUS_NO_CUE])

    def test_blank_frame_is_no_table(self):
        result = cue_detection.detect_cue(np.full((480, 640, 3), 120, np.uint8))
        self.assertEqual(result.status, cue_detection.STATUS_NO_TABLE)
        self.assertFalse(result.found)
        self.assertIsNotNone(result.diagnostics.get("reason") or result.error)

    def test_grey_image_is_invalid_input(self):
        result = cue_detection.detect_cue(np.full((480, 640), 120, np.uint8))
        self.assertEqual(result.status, cue_detection.STATUS_INVALID_INPUT)
        self.assertFalse(result.found)

    def test_unanalysable_frame_never_claims_a_search(self):
        """`not_attempted` is what separates "we looked and found nothing" from "we never looked"."""
        for image, expected in ((np.full((480, 640, 3), 120, np.uint8),
                                 cue_detection.STATUS_NO_TABLE),
                                (np.full((480, 640), 120, np.uint8),
                                 cue_detection.STATUS_INVALID_INPUT)):
            with self.subTest(expected=expected):
                result = cue_detection.detect_cue(image)
                self.assertEqual(result.status, expected)
                self.assertEqual(result.cue_ball_status, cue_detection.CUE_BALL_NOT_ATTEMPTED)
                self.assertEqual(result.stick_status, cue_detection.STICK_NOT_ATTEMPTED)
                self.assertIsNone(result.cue_ball)
                self.assertIsNone(result.stick)

    def test_none_image_is_invalid_input(self):
        self.assertEqual(cue_detection.detect_cue(None).status,
                         cue_detection.STATUS_INVALID_INPUT)

    def test_tiny_image_is_invalid_input(self):
        self.assertEqual(cue_detection.detect_cue(np.zeros((20, 20, 3), np.uint8)).status,
                         cue_detection.STATUS_INVALID_INPUT)

    def test_noise_only_frame_is_not_a_detection(self):
        rng = np.random.default_rng(4)
        noise = rng.integers(0, 256, (480, 640, 3), dtype=np.uint8)
        result = cue_detection.detect_cue(noise)
        self.assertNotEqual(result.status, cue_detection.STATUS_CUE_DETECTED)
        self.assertFalse(result.found)

    def test_failed_ball_stage_is_a_processing_error(self):
        image, _ = cue_frame(45)
        with mock.patch.object(cue_detection._balls, "detect_balls",
                               side_effect=RuntimeError("boom")):
            result = cue_detection.detect_cue(image)
        self.assertEqual(result.status, cue_detection.STATUS_PROCESSING_ERROR)
        self.assertFalse(result.found)
        self.assertIn("boom", result.error or "")

    def test_ball_stage_failure_status_is_propagated(self):
        image, _ = cue_frame(45)
        empty = ball_detection.BallDetectionResult(
            status=ball_detection.STATUS_NO_TABLE, error="no table in this frame")
        result = cue_detection.detect_cue(image, ball_result=empty)
        self.assertEqual(result.status, cue_detection.STATUS_NO_TABLE)
        self.assertFalse(result.found)
        self.assertIsNotNone(result.stick_status)

    def test_found_flag_only_for_a_confirmed_cue(self):
        for image, expected in ((cue_frame(45)[0], True),
                                (cue_frame(45, stick=None)[0], True),
                                (np.full((480, 640, 3), 120, np.uint8), False)):
            result = cue_detection.detect_cue(image)
            self.assertEqual(result.found, expected)
            self.assertEqual(result.found,
                             result.status == cue_detection.STATUS_CUE_DETECTED)


class PayloadTests(unittest.TestCase):
    """The payload is the contract with the overlay; it must stay JSON and stay honest."""

    def test_payload_is_json_serialisable(self):
        image, _ = cue_frame(45)
        payload = detect(image, capture_timestamp="2026-12-25T10:00:00Z").as_dict()
        text = json.dumps(payload)
        self.assertGreater(len(text), 200)
        self.assertEqual(payload["captured_at"], "2026-12-25T10:00:00Z")

    def test_payload_keys(self):
        image, _ = cue_frame(45)
        payload = detect(image).as_dict()
        for key in ("status", "found", "cue_ball_status", "stick_status", "association",
                    "cue_ball", "stick", "runner_up", "ball_status", "ball_count", "boundary",
                    "table_status", "expected_radius", "processed_at", "diagnostics", "error"):
            self.assertIn(key, payload)
        self.assertEqual(sorted(payload["cue_ball"]["evidence"]),
                         sorted(["whiteness", "brightness", "uniformity", "size", "isolation",
                                 "saturation", "value"]))
        for key in ("endpoints", "orientation_deg", "length_px", "width_px", "confidence",
                    "visible_fraction", "tip", "butt", "offset_from_cue_px", "truncated"):
            self.assertIn(key, payload["stick"])

    def test_diagnostics_carry_reasons(self):
        image, _ = cue_frame(45)
        diagnostics = detect(image).diagnostics
        self.assertIn("cue_reason", diagnostics)
        self.assertIn("stick_reason", diagnostics)
        self.assertIn("stick", diagnostics)
        self.assertIn("top_stick_candidates", diagnostics)

    def test_classification_never_claims_a_ball_number(self):
        image, _ = cue_frame(45)
        payload = detect(image).as_dict()
        self.assertEqual(payload["cue_ball"]["classification"],
                         cue_detection.CLASSIFICATION_CUE_BALL_CANDIDATE)
        self.assertEqual(payload["stick"]["classification"],
                         cue_detection.CLASSIFICATION_STICK_GEOMETRY)

    def test_debug_render_is_separate_from_detection(self):
        image, _ = cue_frame(45)
        original = image.copy()
        result = detect(image)
        debug, drew = cue_detection.render_debug(image, result)
        self.assertTrue(drew)
        self.assertEqual(debug.shape, image.shape)
        self.assertTrue(np.array_equal(original, image))
        self.assertFalse(np.array_equal(debug, image))
        self.assertNotIn("debug", json.dumps(result.as_dict()).lower())


class CliTests(unittest.TestCase):
    """The CLI is the calibration entry point; its exit codes are part of the contract."""

    def setUp(self):
        self._dir = tempfile.TemporaryDirectory()
        self.dir = Path(self._dir.name)

    def tearDown(self):
        self._dir.cleanup()

    def _frame_path(self, angle=45.0):
        image, _ = cue_frame(angle)
        path = self.dir / f"frame_{int(angle)}.png"
        self.assertTrue(cv2.imwrite(str(path), image))
        return path

    def test_cli_writes_json_and_debug_png(self):
        frame = self._frame_path()
        out = self.dir / "cue.json"
        debug = self.dir / "cue_debug.png"
        code = cue_detection.main(["--input", str(frame), "--json", str(out),
                                   "--debug-png", str(debug), "--quiet"])
        self.assertEqual(code, 0)
        payload = json.loads(out.read_text(encoding="utf-8"))
        self.assertEqual(payload["status"], cue_detection.STATUS_CUE_DETECTED)
        self.assertTrue(debug.exists())

    def test_cli_ambiguous_scene_exit_code(self):
        image, _ = cue_frame(45, objects=[CUE_BALL_COLOURS["white"], BALL_COLOURS["red"],
                                          BALL_COLOURS["blue"]])
        frame = self.dir / "ambiguous.png"
        cv2.imwrite(str(frame), image)
        out = self.dir / "ambiguous.json"
        code = cue_detection.main(["--input", str(frame), "--json", str(out), "--quiet"])
        self.assertEqual(code, cue_detection.EXIT_CODES[cue_detection.STATUS_AMBIGUOUS])

    def test_cli_missing_input_is_invalid(self):
        code = cue_detection.main(["--input", str(self.dir / "missing.png"), "--quiet"])
        self.assertEqual(code, cue_detection.EXIT_CODES[cue_detection.STATUS_INVALID_INPUT])

    def test_cli_min_confidence_override_changes_the_answer(self):
        frame = self._frame_path()
        out = self.dir / "strict.json"
        code = cue_detection.main(["--input", str(frame), "--json", str(out),
                                   "--min-confidence", "0.99", "--quiet"])
        payload = json.loads(out.read_text(encoding="utf-8"))
        self.assertIn(payload["cue_ball_status"],
                      (cue_detection.CUE_BALL_AMBIGUOUS, cue_detection.CUE_BALL_NOT_FOUND))
        self.assertNotEqual(code, 0)

    def test_cli_rejects_a_bad_config(self):
        frame = self._frame_path()
        config = self.dir / "bad.json"
        config.write_text(json.dumps({"not_a_field": 1}), encoding="utf-8")
        code = cue_detection.main(["--input", str(frame), "--config", str(config), "--quiet"])
        self.assertEqual(code, cue_detection.EXIT_CODES[cue_detection.STATUS_INVALID_INPUT])

    def test_cli_config_file_is_applied(self):
        frame = self._frame_path()
        config = self.dir / "config.json"
        config.write_text(json.dumps({"min_stick_confidence": 0.99}), encoding="utf-8")
        out = self.dir / "strict_stick.json"
        cue_detection.main(["--input", str(frame), "--config", str(config),
                            "--json", str(out), "--quiet"])
        payload = json.loads(out.read_text(encoding="utf-8"))
        self.assertEqual(payload["stick_status"], cue_detection.STICK_NOT_FOUND)


class IntegrationTests(unittest.TestCase):
    """Reuse of the existing stages, and the fact that a stick is not a ball."""

    def test_existing_ball_result_gives_the_same_answer(self):
        image, _ = cue_frame(45)
        reused = detect(image)
        internal = cue_detection.detect_cue(image)
        self.assertEqual(reused.cue_ball_status, internal.cue_ball_status)
        self.assertAlmostEqual(reused.cue_ball.cx, internal.cue_ball.cx, places=1)
        self.assertAlmostEqual(reused.cue_ball.cy, internal.cue_ball.cy, places=1)
        self.assertAlmostEqual(reused.stick.confidence, internal.stick.confidence, places=3)

    def test_stick_is_not_peeled_into_phantom_balls(self):
        """The Phase 7 line-like gate keeps the shaft out of the ball list (it used to add ~9)."""
        image, truth = cue_frame(45)
        balls = ball_detection.detect_balls(image)
        self.assertEqual(balls.status, ball_detection.STATUS_BALLS_FOUND)
        self.assertLessEqual(len(balls.balls), len(truth["balls"]) + 1)
        self.assertIn("line-like blob", json.dumps(balls.diagnostics))

    def test_cue_ball_survives_tracking(self):
        angles = (40.0, 55.0, 70.0)
        frames, payloads, truths = [], [], []
        for angle in angles:
            image, truth = cue_frame(angle, seed=int(angle))
            frames.append(image)
            truths.append(truth)
            payloads.append(ball_detection.detect_balls(image).to_dict())

        tracking = ball_tracking.track_detections(payloads)
        self.assertEqual(len(tracking), len(frames))
        stable_ids = {track.track_id for track in tracking[-1].tracks}
        self.assertEqual(len(stable_ids), len(truths[-1]["balls"]))
        for image, truth, frame_tracks, payload in zip(frames, truths, tracking, payloads):
            result = cue_detection.detect_cue(image,
                                              ball_result=ball_detection.detect_balls(image))
            self.assertEqual(result.cue_ball_status, cue_detection.CUE_BALL_DETECTED)
            nearest = min(
                track for track in frame_tracks.tracks
                if math.hypot(track.cx - result.cue_ball.cx,
                              track.cy - result.cue_ball.cy) < 2.0)
            self.assertIn(nearest.track_id, stable_ids)

    def test_table_failure_is_reported_as_no_table(self):
        image, _ = cue_frame(45)
        cropped = image[:40, :40]
        result = cue_detection.detect_cue(cropped)
        self.assertIn(result.status, (cue_detection.STATUS_NO_TABLE,
                                      cue_detection.STATUS_INVALID_INPUT,
                                      cue_detection.STATUS_PROCESSING_ERROR))
        self.assertNotIn(result.status, (cue_detection.STATUS_CUE_DETECTED,
                                         cue_detection.STATUS_NO_CUE))


if __name__ == "__main__":  # pragma: no cover
    unittest.main()
