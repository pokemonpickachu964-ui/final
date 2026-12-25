#!/usr/bin/env python3
"""Tests for tools/validate_dataset.py — parsing, validation and edge cases.

Standard library `unittest` only, so it runs anywhere:

    python3 -m unittest discover -s tests -v
    python3 tests/test_validate_dataset.py -v

Each test builds a throwaway dataset in a temporary directory, so no repository
file is ever read-modify-written.
"""

from __future__ import annotations

import base64
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from tools.validate_dataset import (  # noqa: E402
    EXPECTED_HEADER,
    build_report,
    content_digest,
    jpeg_dimensions,
    load_split,
    source_stem,
    validate_geometry,
    validate_pairing,
)

HEADER = ",".join(EXPECTED_HEADER)

# A real 8x8 baseline JPEG (base64, embedded so the tests need no image library).
MINIMAL_JPEG = base64.b64decode(
    "/9j/4AAQSkZJRgABAQAAAQABAAD/2wBDABALDA4MChAODQ4SERATGCgaGBYWGDEjJR0oOjM9PDkzODdASFxOQERXRTc4UG1RV19iZ2hnPk1xeXBkeFxlZ2P/2wBDARESEhgVGC8aGi9jQjhCY2NjY2NjY2NjY2NjY2NjY2NjY2NjY2NjY2NjY2NjY2NjY2NjY2NjY2NjY2NjY2NjY2P/wAARCAAIAAgDASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwAooooA/9k="
)


def write_dataset(root: Path, splits: dict[str, tuple[list[str], list[str]]]) -> Path:
    """Materialise a dataset. splits = {name: (csv_lines_without_header, image_names)}."""
    for split, (csv_rows, images) in splits.items():
        split_dir = root / split
        split_dir.mkdir(parents=True, exist_ok=True)
        for name in images:
            (split_dir / name).write_bytes(MINIMAL_JPEG + f"|{split}/{name}".encode())
        body = "\n".join([HEADER, *csv_rows])
        (split_dir / "_annotations.csv").write_text(body + "\n", encoding="utf-8")
    return root


def codes(report: dict) -> list[str]:
    return [issue["code"] for issue in report["issues"]]


class TestHelpers(unittest.TestCase):
    def test_source_stem_strips_roboflow_suffix(self):
        self.assertEqual(
            source_stem("shot-0010_jpg.rf.4500abe15bd346869d19e08d76f461b3.jpg"), "shot-0010_jpg"
        )

    def test_source_stem_keeps_plain_name(self):
        self.assertEqual(source_stem("frame_001.jpg"), "frame_001")

    def test_source_stem_handles_uppercase_extension(self):
        self.assertEqual(source_stem("Frame.JPG"), "Frame")

    def test_jpeg_dimensions_reads_header(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "a.jpg"
            path.write_bytes(MINIMAL_JPEG)
            self.assertEqual(jpeg_dimensions(path), (8, 8))

    def test_jpeg_dimensions_returns_none_for_garbage(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "a.jpg"
            path.write_bytes(b"not an image at all")
            self.assertIsNone(jpeg_dimensions(path))

    def test_jpeg_dimensions_returns_none_for_missing_file(self):
        self.assertIsNone(jpeg_dimensions(Path("/nonexistent/x.jpg")))

    def test_content_digest_detects_identical_files(self):
        with tempfile.TemporaryDirectory() as tmp:
            a, b = Path(tmp) / "a.jpg", Path(tmp) / "b.jpg"
            a.write_bytes(b"same")
            b.write_bytes(b"same")
            self.assertEqual(content_digest(a), content_digest(b))


class TestParsing(unittest.TestCase):
    def test_clean_dataset_passes(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            write_dataset(
                root,
                {
                    "train": (["a.jpg,10,10,ball,1,1,5,5", "a.jpg,10,10,ball,6,6,9,9"], ["a.jpg"]),
                    "valid": (["b.jpg,10,10,ball,1,1,5,5"], ["b.jpg"]),
                    "test": (["c.jpg,10,10,ball,1,1,5,5"], ["c.jpg"]),
                },
            )
            report = build_report(root, check_dims=False, check_hashes=True)
            self.assertEqual(report["summary"]["status"], "pass", report["issues"])
            self.assertEqual(report["splits"]["train"]["annotation_rows"], 2)
            self.assertEqual(report["totals"]["classes"]["ball"], 4)

    def test_one_row_per_box_counts_rows_not_images(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            rows = [f"a.jpg,10,10,ball,{i},1,{i + 1},5" for i in range(3)]
            write_dataset(root, {"train": (rows, ["a.jpg"]), "valid": ([], []), "test": ([], [])})
            split = load_split(root, "train")
            self.assertEqual(len(split.rows), 3)
            self.assertEqual(len({r.filename for r in split.rows}), 1)

    def test_bad_header_is_reported(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp) / "train"
            root.mkdir(parents=True)
            (root / "_annotations.csv").write_text("a,b,c\n1,2,3\n")
            split = load_split(Path(tmp), "train")
            self.assertFalse(split.header_ok)
            self.assertIn("bad_header", [i.code for i in split.issues])

    def test_empty_csv_is_reported(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp) / "train"
            root.mkdir(parents=True)
            (root / "_annotations.csv").write_text("")
            split = load_split(Path(tmp), "train")
            self.assertIn("empty_csv", [i.code for i in split.issues])

    def test_missing_split_dir_is_empty_label_not_crash(self):
        with tempfile.TemporaryDirectory() as tmp:
            report = build_report(Path(tmp), check_dims=False, check_hashes=False)
            self.assertEqual(report["summary"]["status"], "fail")
            self.assertIn("missing_split_dir", codes(report))
            self.assertEqual(report["splits"]["train"]["images"], 0)

    def test_blank_lines_are_warnings_not_errors(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            write_dataset(
                root,
                {"train": (["a.jpg,10,10,ball,1,1,5,5", "", "   "], ["a.jpg"]),
                 "valid": ([], ["v.jpg"]), "test": ([], ["t.jpg"])},
            )
            report = build_report(root, check_dims=False, check_hashes=False)
            self.assertEqual(codes(report).count("blank_line"), 2)
            self.assertEqual(report["summary"]["errors"], 0)

    def test_crlf_and_bom_are_tolerated(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            split_dir = root / "train"
            split_dir.mkdir(parents=True)
            (split_dir / "a.jpg").write_bytes(MINIMAL_JPEG)
            (split_dir / "_annotations.csv").write_bytes(
                ("\ufeff" + HEADER + "\r\na.jpg,10,10,ball,1,1,5,5\r\n").encode("utf-8")
            )
            split = load_split(root, "train")
            self.assertTrue(split.header_ok)
            self.assertEqual(len(split.rows), 1)


class TestMalformedInput(unittest.TestCase):
    def _report(self, rows: list[str], images: list[str] | None = None) -> dict:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            write_dataset(
                root,
                {"train": (rows, images if images is not None else ["a.jpg"]),
                 "valid": (["v.jpg,10,10,ball,1,1,5,5"], ["v.jpg"]),
                 "test": (["t.jpg,10,10,ball,1,1,5,5"], ["t.jpg"])},
            )
            return build_report(root, check_dims=False, check_hashes=False)

    def test_wrong_column_count(self):
        self.assertIn("bad_column_count", codes(self._report(["a.jpg,10,10,ball,1,1,5"])))

    def test_non_numeric_coordinate(self):
        self.assertIn("non_numeric_coord", codes(self._report(["a.jpg,10,10,ball,x,1,5,5"])))

    def test_non_numeric_image_size(self):
        self.assertIn("bad_image_size", codes(self._report(["a.jpg,ten,10,ball,1,1,5,5"])))

    def test_unknown_class(self):
        self.assertIn("unknown_class", codes(self._report(["a.jpg,10,10,table,1,1,5,5"])))

    def test_degenerate_box(self):
        self.assertIn("degenerate_box", codes(self._report(["a.jpg,10,10,ball,5,5,5,9"])))

    def test_inverted_box(self):
        self.assertIn("degenerate_box", codes(self._report(["a.jpg,10,10,ball,6,1,2,5"])))

    def test_negative_coordinate(self):
        self.assertIn("negative_coord", codes(self._report(["a.jpg,10,10,ball,-1,1,5,5"])))

    def test_out_of_bounds(self):
        self.assertIn("out_of_bounds", codes(self._report(["a.jpg,10,10,ball,1,1,11,5"])))

    def test_empty_filename(self):
        self.assertIn("empty_filename", codes(self._report([",10,10,ball,1,1,5,5"])))

    def test_annotation_without_image(self):
        report = self._report(["ghost.jpg,10,10,ball,1,1,5,5"])
        self.assertIn("annotation_without_image", codes(report))
        self.assertEqual(report["summary"]["status"], "fail")

    def test_image_without_annotation_is_warning(self):
        report = self._report(["a.jpg,10,10,ball,1,1,5,5"], images=["a.jpg", "extra.jpg"])
        self.assertIn("image_without_annotation", codes(report))
        self.assertEqual(report["summary"]["errors"], 0)

    def test_duplicate_box_is_warning(self):
        row = "a.jpg,10,10,ball,1,1,5,5"
        report = self._report([row, row])
        self.assertIn("duplicate_box", codes(report))
        self.assertEqual(report["summary"]["errors"], 0)

    def test_inconsistent_declared_size_within_file(self):
        report = self._report(["a.jpg,10,10,ball,1,1,5,5", "a.jpg,20,20,ball,1,1,5,5"])
        self.assertIn("inconsistent_size", codes(report))

    def test_malformed_rows_do_not_abort_the_sweep(self):
        """A malformed row must not stop later rows from being validated."""
        rows = ["bad row", "a.jpg,10,10,ball,1,1,5,5", "a.jpg,10,10,ball,x,1,5,5"]
        report = self._report(rows)
        self.assertIn("bad_column_count", codes(report))
        self.assertIn("non_numeric_coord", codes(report))
        self.assertEqual(report["splits"]["train"]["annotation_rows"], 1)


class TestLeakage(unittest.TestCase):
    def test_cross_split_identical_content_is_error(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            write_dataset(
                root,
                {"train": (["a.jpg,10,10,ball,1,1,5,5"], ["a.jpg"]),
                 "valid": (["b.jpg,10,10,ball,1,1,5,5"], ["b.jpg"]),
                 "test": ([], ["t.jpg"])},
            )
            # force identical bytes in two splits -> duplicate content
            (root / "valid" / "b.jpg").write_bytes((root / "train" / "a.jpg").read_bytes())
            report = build_report(root, check_dims=False, check_hashes=True)
            self.assertIn("cross_split_duplicate", codes(report))
            self.assertEqual(report["summary"]["status"], "fail")

    def test_shared_source_frame_across_splits_is_error(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            write_dataset(
                root,
                {"train": (["s-1_jpg.rf.aaaa.jpg,10,10,ball,1,1,5,5"], ["s-1_jpg.rf.aaaa.jpg"]),
                 "valid": (["s-1_jpg.rf.bbbb.jpg,10,10,ball,1,1,5,5"], ["s-1_jpg.rf.bbbb.jpg"]),
                 "test": ([], ["t.jpg"])},
            )
            (root / "valid" / "s-1_jpg.rf.bbbb.jpg").write_bytes(b"different bytes")
            report = build_report(root, check_dims=False, check_hashes=True)
            self.assertIn("cross_split_source_frame", codes(report))

    def test_clean_disjoint_splits_have_no_leakage(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            write_dataset(
                root,
                {"train": (["s-1_jpg.rf.aaaa.jpg,10,10,ball,1,1,5,5"], ["s-1_jpg.rf.aaaa.jpg"]),
                 "valid": (["s-2_jpg.rf.bbbb.jpg,10,10,ball,1,1,5,5"], ["s-2_jpg.rf.bbbb.jpg"]),
                 "test": (["s-3_jpg.rf.cccc.jpg,10,10,ball,1,1,5,5"], ["s-3_jpg.rf.cccc.jpg"])},
            )
            report = build_report(root, check_dims=False, check_hashes=True)
            self.assertNotIn("cross_split_source_frame", codes(report))
            self.assertNotIn("cross_split_duplicate", codes(report))

    def test_augmentations_of_one_frame_inside_a_split_are_fine(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            rows = [f"s-1_jpg.rf.000{i}.jpg,10,10,ball,1,1,5,5" for i in range(3)]
            images = [f"s-1_jpg.rf.000{i}.jpg" for i in range(3)]
            write_dataset(root, {
                "train": (rows, images),
                "valid": (["v.jpg,10,10,ball,1,1,5,5"], ["v.jpg"]),
                "test": (["t.jpg,10,10,ball,1,1,5,5"], ["t.jpg"]),
            })
            report = build_report(root, check_dims=False, check_hashes=False)
            self.assertEqual(report["summary"]["status"], "pass", report["issues"])


class TestGeometryUnit(unittest.TestCase):
    def test_validate_geometry_flags_each_case(self):
        from tools.validate_dataset import Row, SplitReport

        report = SplitReport(
            name="train",
            rows=[
                Row("train", 2, "a.jpg", 10, 10, "ball", 1, 1, 5, 5),      # ok
                Row("train", 3, "a.jpg", 10, 10, "ball", 5, 5, 5, 9),      # degenerate
                Row("train", 4, "a.jpg", 10, 10, "ball", -2, 1, 5, 5),     # negative
                Row("train", 5, "a.jpg", 10, 10, "ball", 1, 1, 99, 5),     # out of bounds
            ],
        )
        validate_geometry(report)
        found = {i.code for i in report.issues}
        self.assertEqual(found, {"degenerate_box", "negative_coord", "out_of_bounds"})

    def test_validate_pairing_reports_missing_annotation(self):
        from tools.validate_dataset import Row, SplitReport

        report = SplitReport(name="train", image_files=["a.jpg", "b.jpg"])
        report.rows = [Row("train", 2, "a.jpg", 10, 10, "ball", 1, 1, 5, 5)]
        with tempfile.TemporaryDirectory() as tmp:
            validate_pairing(report, Path(tmp), check_dims=False)
        codes_found = {i.code for i in report.issues}
        self.assertIn("image_without_annotation", codes_found)
        self.assertNotIn("annotation_without_image", codes_found)


class TestNoMutatingBehaviour(unittest.TestCase):
    def test_validator_writes_only_the_json_report(self):
        """Building a report must not touch the dataset directory contents."""
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            write_dataset(root, {
                "train": (["a.jpg,10,10,ball,1,1,5,5"], ["a.jpg"]),
                "valid": ([], ["v.jpg"]),
                "test": ([], ["t.jpg"]),
            })
            before = sorted(str(p.relative_to(root)) for p in root.rglob("*"))
            build_report(root, check_dims=False, check_hashes=True)
            after = sorted(str(p.relative_to(root)) for p in root.rglob("*"))
            self.assertEqual(before, after)


if __name__ == "__main__":
    unittest.main(verbosity=2)
