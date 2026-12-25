#!/usr/bin/env python3
"""Read-only validator for the 8 Ball Pool ball-detection dataset.

Checks the Roboflow CSV annotations in train/, valid/ and test/ for format,
class mapping, image/label pairing, malformed geometry, out-of-bounds boxes,
duplicates, empty labels and split leakage.

Standard library only: no third-party packages required.
It never writes to, renames, or deletes any dataset file.

Usage:
    python3 tools/validate_dataset.py                     # summary + JSON report
    python3 tools/validate_dataset.py --json out.json     # custom JSON path
    python3 tools/validate_dataset.py --quiet             # JSON only, no stdout summary
    python3 tools/validate_dataset.py --strict            # exit 1 on warnings too

Exit codes:
    0  validation passed (no errors; warnings allowed unless --strict)
    1  validation errors found, or --strict and warnings found
    2  dataset layout problem (missing split directory / CSV)
"""

from __future__ import annotations

import argparse
import csv
import hashlib
import json
import os
import re
import struct
import sys
from collections import Counter, defaultdict
from dataclasses import dataclass, field
from pathlib import Path

EXPECTED_HEADER = ["filename", "width", "height", "class", "xmin", "ymin", "xmax", "ymax"]
KNOWN_CLASSES = ("ball", "collision")
SPLITS = ("train", "valid", "test")
ANNOTATION_FILE = "_annotations.csv"
IMAGE_SUFFIXES = (".jpg", ".jpeg", ".png")

# Roboflow augmentation suffix, e.g. "frame-0010_jpg.rf.4500abe1....jpg"
RF_SUFFIX_RE = re.compile(r"\.rf\.[0-9a-fA-F]+$")


# --------------------------------------------------------------------------- #
# Data model
# --------------------------------------------------------------------------- #
@dataclass
class Row:
    """One annotation row, already normalised."""

    split: str
    line: int
    filename: str
    width: int
    height: int
    klass: str
    xmin: int
    ymin: int
    xmax: int
    ymax: int

    def as_box(self) -> tuple[int, int, int, int]:
        return (self.xmin, self.ymin, self.xmax, self.ymax)


@dataclass
class Issue:
    severity: str  # "error" | "warning"
    code: str
    split: str
    detail: str
    filename: str | None = None
    line: int | None = None

    def as_dict(self) -> dict:
        return {
            "severity": self.severity,
            "code": self.code,
            "split": self.split,
            "detail": self.detail,
            "filename": self.filename,
            "line": self.line,
        }


@dataclass
class SplitReport:
    name: str
    image_files: list[str] = field(default_factory=list)
    rows: list[Row] = field(default_factory=list)
    issues: list[Issue] = field(default_factory=list)
    header_ok: bool = True
    csv_present: bool = True


# --------------------------------------------------------------------------- #
# Helpers
# --------------------------------------------------------------------------- #
def jpeg_dimensions(path: Path) -> tuple[int, int] | None:
    """Return (width, height) from a JPEG/PNG header, or None if unreadable."""
    try:
        with path.open("rb") as fh:
            head = fh.read(2)
            if head == b"\xff\xd8":  # JPEG
                while True:
                    marker = fh.read(2)
                    if len(marker) < 2 or marker[0] != 0xFF:
                        return None
                    code = marker[1]
                    if code in (0xD8, 0xD9) or 0xD0 <= code <= 0xD7:
                        continue
                    seg_len_bytes = fh.read(2)
                    if len(seg_len_bytes) < 2:
                        return None
                    (seg_len,) = struct.unpack(">H", seg_len_bytes)
                    # SOF0..SOF15 except DHT(C4), JPG(C8), DAC(CC)
                    if 0xC0 <= code <= 0xCF and code not in (0xC4, 0xC8, 0xCC):
                        data = fh.read(5)
                        if len(data) < 5:
                            return None
                        height, width = struct.unpack(">HH", data[1:5])
                        return width, height
                    fh.seek(seg_len - 2, os.SEEK_CUR)
            if head == b"\x89P":  # PNG
                fh.seek(16)
                data = fh.read(8)
                if len(data) < 8:
                    return None
                width, height = struct.unpack(">II", data)
                return width, height
    except OSError:
        return None
    return None


def content_digest(path: Path, chunk: int = 1 << 20) -> str:
    h = hashlib.md5()
    with path.open("rb") as fh:
        while True:
            block = fh.read(chunk)
            if not block:
                break
            h.update(block)
    return h.hexdigest()


def source_stem(filename: str) -> str:
    """Strip the extension and the Roboflow augmentation suffix.

    'shot-0010_jpg.rf.abc123.jpg' -> 'shot-0010'
    """
    stem = filename
    for suffix in IMAGE_SUFFIXES:
        if stem.lower().endswith(suffix):
            stem = stem[: -len(suffix)]
            break
    return RF_SUFFIX_RE.sub("", stem)


def parse_int(value: str) -> int | None:
    try:
        return int(str(value).strip())
    except (TypeError, ValueError):
        return None


# --------------------------------------------------------------------------- #
# Per-split parsing / validation
# --------------------------------------------------------------------------- #
def load_split(dataset_root: Path, split: str) -> SplitReport:
    report = SplitReport(name=split)
    split_dir = dataset_root / split
    csv_path = split_dir / ANNOTATION_FILE

    if not split_dir.is_dir():
        report.csv_present = False
        report.issues.append(Issue("error", "missing_split_dir", split, f"{split_dir} not found"))
        return report

    report.image_files = sorted(
        p.name for p in split_dir.iterdir() if p.is_file() and p.suffix.lower() in IMAGE_SUFFIXES
    )

    if not csv_path.is_file():
        report.csv_present = False
        report.issues.append(Issue("error", "missing_annotations", split, f"{csv_path} not found"))
        return report

    with csv_path.open(newline="", encoding="utf-8-sig") as fh:
        reader = csv.reader(fh)
        try:
            header = next(reader)
        except StopIteration:
            report.header_ok = False
            report.issues.append(Issue("error", "empty_csv", split, "annotation file has no header"))
            return report

        header = [h.strip() for h in header]
        if header != EXPECTED_HEADER:
            report.header_ok = False
            report.issues.append(
                Issue(
                    "error",
                    "bad_header",
                    split,
                    f"expected {EXPECTED_HEADER}, found {header}",
                )
            )
            return report

        for line_no, raw in enumerate(reader, start=2):
            if not raw or all(not c.strip() for c in raw):
                report.issues.append(
                    Issue("warning", "blank_line", split, "blank row ignored", line=line_no)
                )
                continue
            if len(raw) != len(EXPECTED_HEADER):
                report.issues.append(
                    Issue(
                        "error",
                        "bad_column_count",
                        split,
                        f"expected {len(EXPECTED_HEADER)} columns, found {len(raw)}",
                        line=line_no,
                    )
                )
                continue

            filename = raw[0].strip()
            width = parse_int(raw[1])
            height = parse_int(raw[2])
            klass = raw[3].strip()
            xmin, ymin, xmax, ymax = (parse_int(v) for v in raw[4:8])

            if not filename:
                report.issues.append(
                    Issue("error", "empty_filename", split, "row has no filename", line=line_no)
                )
                continue
            if None in (width, height):
                report.issues.append(
                    Issue("error", "bad_image_size", split, f"non-integer size {raw[1]!r}x{raw[2]!r}",
                          filename=filename, line=line_no)
                )
                continue
            if None in (xmin, ymin, xmax, ymax):
                report.issues.append(
                    Issue("error", "non_numeric_coord", split, f"non-integer coordinates {raw[4:8]!r}",
                          filename=filename, line=line_no)
                )
                continue
            if klass not in KNOWN_CLASSES:
                report.issues.append(
                    Issue("error", "unknown_class", split, f"class {klass!r} not in {KNOWN_CLASSES}",
                          filename=filename, line=line_no)
                )

            report.rows.append(
                Row(split, line_no, filename, width, height, klass, xmin, ymin, xmax, ymax)
            )

    return report


def validate_geometry(report: SplitReport) -> None:
    for row in report.rows:
        if row.xmin < 0 or row.ymin < 0:
            report.issues.append(
                Issue("error", "negative_coord", report.name,
                      f"negative coordinate {row.as_box()}",
                      filename=row.filename, line=row.line)
            )
        if row.xmax <= row.xmin or row.ymax <= row.ymin:
            report.issues.append(
                Issue("error", "degenerate_box", report.name,
                      f"xmax<=xmin or ymax<=ymin in {row.as_box()}",
                      filename=row.filename, line=row.line)
            )
        if row.xmax > row.width or row.ymax > row.height:
            report.issues.append(
                Issue("error", "out_of_bounds", report.name,
                      f"box {row.as_box()} exceeds declared image {row.width}x{row.height}",
                      filename=row.filename, line=row.line)
            )
        if row.width <= 0 or row.height <= 0:
            report.issues.append(
                Issue("error", "bad_image_size", report.name,
                      f"non-positive image size {row.width}x{row.height}",
                      filename=row.filename, line=row.line)
            )


def validate_pairing(report: SplitReport, dataset_root: Path, check_dims: bool) -> None:
    split_dir = dataset_root / report.name
    images = set(report.image_files)
    annotated = {row.filename for row in report.rows}

    for name in sorted(annotated - images):
        report.issues.append(
            Issue("error", "annotation_without_image", report.name,
                  "annotation references a file that does not exist", filename=name)
        )
    for name in sorted(images - annotated):
        report.issues.append(
            Issue("warning", "image_without_annotation", report.name,
                  "image has no annotation rows (empty label)", filename=name)
        )

    # declared width/height vs actual header, and internal consistency
    seen: dict[str, tuple[int, int]] = {}
    for row in report.rows:
        size = (row.width, row.height)
        previous = seen.get(row.filename)
        if previous is None:
            seen[row.filename] = size
        elif previous != size:
            report.issues.append(
                Issue("error", "inconsistent_size", report.name,
                      f"declared size changes within file: {previous} vs {size}",
                      filename=row.filename, line=row.line)
            )

    if check_dims:
        for name, (declared_w, declared_h) in sorted(seen.items()):
            actual = jpeg_dimensions(split_dir / name)
            if actual is None:
                report.issues.append(
                    Issue("warning", "unreadable_image", report.name,
                          "could not read image header", filename=name)
                )
            elif actual != (declared_w, declared_h):
                report.issues.append(
                    Issue("error", "size_mismatch", report.name,
                          f"declared {declared_w}x{declared_h}, actual {actual[0]}x{actual[1]}",
                          filename=name)
                )


def validate_duplicates(report: SplitReport) -> None:
    """Flag identical boxes repeated for the same file within a split."""
    seen_boxes: set[tuple[str, str, tuple[int, int, int, int]]] = set()
    for row in report.rows:
        key = (report.name, row.filename, row.klass, row.as_box())
        if key in seen_boxes:
            report.issues.append(
                Issue("warning", "duplicate_box", report.name,
                      f"identical {row.klass} box repeated", filename=row.filename, line=row.line)
            )
        seen_boxes.add(key)


def md5_map(dataset_root: Path, report: SplitReport) -> dict[str, str]:
    out: dict[str, str] = {}
    split_dir = dataset_root / report.name
    for name in report.image_files:
        try:
            out[name] = content_digest(split_dir / name)
        except OSError:
            continue
    return out


def check_cross_split_leakage(
    root: Path, splits: dict[str, SplitReport], digests: dict[str, dict[str, str]]
) -> list[Issue]:
    issues: list[Issue] = []

    # exact content duplicates across splits
    by_digest: dict[str, list[tuple[str, str]]] = defaultdict(list)
    for split, mapping in digests.items():
        for name, digest in mapping.items():
            by_digest[digest].append((split, name))
    for digest, locations in by_digest.items():
        if len({s for s, _ in locations}) > 1:
            issues.append(
                Issue("error", "cross_split_duplicate", "*",
                      f"identical file content in {sorted(locations)}")
            )

    # same source frame in more than one split
    by_stem: dict[str, set[str]] = defaultdict(set)
    for split, report in splits.items():
        for name in report.image_files:
            by_stem[source_stem(name)].add(split)
    leaked = {stem: sorted(s) for stem, s in by_stem.items() if len(s) > 1}
    if leaked:
        for stem, where in sorted(leaked.items())[:20]:
            issues.append(
                Issue("error", "cross_split_source_frame", "*",
                      f"source frame {stem!r} appears in {where}")
            )
        if len(leaked) > 20:
            issues.append(
                Issue("error", "cross_split_source_frame", "*",
                      f"... and {len(leaked) - 20} more leaked source frames")
            )

    return issues


# --------------------------------------------------------------------------- #
# Report assembly
# --------------------------------------------------------------------------- #
def class_census(report: SplitReport) -> dict[str, int]:
    return dict(Counter(row.klass for row in report.rows))


def box_stats(report: SplitReport, klass: str) -> dict:
    boxes = [(r.xmax - r.xmin, r.ymax - r.ymin) for r in report.rows if r.klass == klass]
    if not boxes:
        return {"count": 0}
    widths = sorted(w for w, _ in boxes)
    heights = sorted(h for _, h in boxes)
    mid = len(widths) // 2
    return {
        "count": len(boxes),
        "median_width": widths[mid],
        "median_height": heights[mid],
        "min_width": widths[0],
        "max_width": widths[-1],
    }


def source_video_census(report: SplitReport) -> dict[str, int]:
    def family(name: str) -> str:
        stem = source_stem(name).lower()
        for key, label in (
            ("miniclip", "miniclip"),
            ("screen-recording", "Screen-Recording"),
            ("the-worst", "THE-WORST"),
        ):
            if key in stem:
                return label
        return "other"

    return dict(Counter(family(n) for n in report.image_files))


def build_report(dataset_root: Path, check_dims: bool, check_hashes: bool) -> dict:
    splits: dict[str, SplitReport] = {}
    for split in SPLITS:
        report = load_split(dataset_root, split)
        splits[split] = report
        if report.csv_present and report.header_ok:
            validate_geometry(report)
            validate_pairing(report, dataset_root, check_dims)
            validate_duplicates(report)

    digests: dict[str, dict[str, str]] = {}
    if check_hashes:
        for split, report in splits.items():
            digests[split] = md5_map(dataset_root, report)

    leakage = check_cross_split_leakage(dataset_root, splits, digests) if check_hashes else []

    all_issues = [i for r in splits.values() for i in r.issues] + leakage
    errors = [i for i in all_issues if i.severity == "error"]
    warnings = [i for i in all_issues if i.severity == "warning"]

    per_split = {}
    for split, report in splits.items():
        per_split[split] = {
            "images": len(report.image_files),
            "annotation_rows": len(report.rows),
            "images_with_annotations": len({r.filename for r in report.rows}),
            "classes": class_census(report),
            "ball_box_stats": box_stats(report, "ball"),
            "collision_box_stats": box_stats(report, "collision"),
            "source_videos": source_video_census(report),
            "duplicate_content_count": (
                len(report.image_files) - len(set(digests.get(split, {}).values()))
                if digests
                else None
            ),
        }

    totals = {
        "images": sum(v["images"] for v in per_split.values()),
        "annotation_rows": sum(v["annotation_rows"] for v in per_split.values()),
        "classes": dict(
            Counter(
                klass
                for report in splits.values()
                for klass in [row.klass for row in report.rows]
            )
        ),
    }

    issue_counts = Counter(i.code for i in all_issues)

    return {
        "dataset_root": str(dataset_root),
        "annotation_format": {
            "kind": "roboflow_csv",
            "files": [f"{s}/{ANNOTATION_FILE}" for s in SPLITS],
            "header": EXPECTED_HEADER,
            "coordinate_space": "absolute pixels (xmin,ymin,xmax,ymax)",
            "one_row_per_box": True,
        },
        "class_mapping": {
            "ball": "one pool ball (cue or object ball)",
            "collision": "contact/collision marker box (aim line contact point)",
        },
        "unlabelled_elements": ["table_surface", "cushion", "boundary", "pocket", "cue"],
        "splits": per_split,
        "totals": totals,
        "checks": {
            "image_dimension_check": check_dims,
            "content_hash_check": check_hashes,
            "issue_counts_by_code": dict(sorted(issue_counts.items())),
        },
        "summary": {
            "status": "fail" if errors else ("pass_with_warnings" if warnings else "pass"),
            "errors": len(errors),
            "warnings": len(warnings),
        },
        "issues": [i.as_dict() for i in all_issues],
    }


def print_summary(report: dict) -> None:
    print("Dataset validation — 8 Ball Pool ball detector")
    print(f"root: {report['dataset_root']}")
    print(f"format: {report['annotation_format']['kind']}  "
          f"header={','.join(report['annotation_format']['header'])}")
    print()
    print(f"{'split':<7}{'images':>8}{'rows':>8}{'annot':>8}{'ball':>8}{'collision':>11}")
    for split, data in report["splits"].items():
        print(f"{split:<7}{data['images']:>8}{data['annotation_rows']:>8}"
              f"{data['images_with_annotations']:>8}"
              f"{data['classes'].get('ball', 0):>8}"
              f"{data['classes'].get('collision', 0):>11}")
    totals = report["totals"]
    print(f"{'TOTAL':<7}{totals['images']:>8}{totals['annotation_rows']:>8}"
          f"{'':>8}{totals['classes'].get('ball', 0):>8}{totals['classes'].get('collision', 0):>11}")
    print()
    print(f"labelled classes      : {sorted(totals['classes'])}")
    print(f"unlabelled elements   : {', '.join(report['unlabelled_elements'])}")
    counts = report["checks"]["issue_counts_by_code"]
    print(f"issue codes           : {counts if counts else 'none'}")
    summary = report["summary"]
    print(f"status                : {summary['status'].upper()} "
          f"({summary['errors']} errors, {summary['warnings']} warnings)")
    for issue in report["issues"][:10]:
        if issue["severity"] == "error":
            where = f" [{issue['filename']}]" if issue["filename"] else ""
            print(f"  ERROR {issue['code']} ({issue['split']}){where}: {issue['detail']}")


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--root", default=".", help="dataset root containing train/ valid/ test/")
    parser.add_argument("--json", default="Documentation/Phase2/dataset_validation.json",
                        help="machine-readable report path")
    parser.add_argument("--quiet", action="store_true", help="do not print the summary")
    parser.add_argument("--strict", action="store_true", help="treat warnings as failures")
    parser.add_argument("--no-hashes", action="store_true", help="skip MD5 duplicate checks (faster)")
    parser.add_argument("--no-dims", action="store_true", help="skip JPEG header dimension checks")
    args = parser.parse_args(argv)

    root = Path(args.root).resolve()
    report = build_report(root, check_dims=not args.no_dims, check_hashes=not args.no_hashes)

    if not args.quiet:
        print_summary(report)

    json_path = Path(args.json)
    if not json_path.is_absolute():
        json_path = root / json_path
    json_path.parent.mkdir(parents=True, exist_ok=True)
    json_path.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    if not args.quiet:
        print()
        print(f"machine-readable report: {json_path}")

    status = report["summary"]["status"]
    if status == "fail" or (args.strict and status != "pass"):
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
