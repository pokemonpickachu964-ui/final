# Phase 2 — Dataset Validation

Read-only validation of the existing ball-detection dataset. No image or
annotation file was created, modified, renamed, moved or deleted; the validator
only reads the dataset and writes a JSON report outside it.

- **Repository:** `pokemonpickachu964-ui/final`
- **Branch:** `arena/4bbe6c7c-final`
- **Base commit:** `4640e7b`
- **Datasets validated:** `train/`, `valid/`, `test/`
- **Phase 1 prerequisite:** satisfied — `Documentation/Phase1/` contains
  `repository_inventory.md`, `dataset_audit.md`, `physics_source_audit.md`,
  `risks_and_recommendations.md`.

## 1. Tool

| Item | Value |
|---|---|
| Validator | `tools/validate_dataset.py` (Python 3.11, standard library only) |
| Tests | `tests/test_validate_dataset.py` (35 tests, `unittest`) |
| Machine-readable output | `Documentation/Phase2/dataset_validation.json` |

### How to run

```bash
# summary on stdout + JSON report
python3 tools/validate_dataset.py

# explicit paths / strict mode (warnings fail the run)
python3 tools/validate_dataset.py --json Documentation/Phase2/dataset_validation.json --strict

# faster: skip MD5 duplicate scanning and JPEG header checks
python3 tools/validate_dataset.py --no-hashes --no-dims

# tests
python3 -m unittest discover -s tests -p 'test_*.py' -v
```

Exit codes: `0` pass (warnings allowed), `1` errors found (or warnings under
`--strict`), `2` unused/reserved for layout failures surfaced via the report.

### Exact result of the run performed in this phase

```
$ python3 tools/validate_dataset.py
Dataset validation — 8 Ball Pool ball detector
root: /home/user/final
format: roboflow_csv  header=filename,width,height,class,xmin,ymin,xmax,ymax

split    images    rows   annot    ball  collision
train      1269   22655    1263   21980        675
valid       122    2316     122    2244         72
test         60    1115      60    1077         38
TOTAL      1451   26086           25301        785

labelled classes      : ['ball', 'collision']
unlabelled elements   : table_surface, cushion, boundary, pocket, cue
issue codes           : {'blank_line': 6, 'image_without_annotation': 6}
status                : PASS_WITH_WARNINGS (0 errors, 12 warnings)
```

Runtime: **0.83 s** for the full sweep including MD5 hashing of all 1451 images
and JPEG header checks of all annotated images.

## 2. Confirmed annotation format

Confirmed from the files, not from the READMEs:

```
filename,width,height,class,xmin,ymin,xmax,ymax
```

- One row **per box**; an image with *n* boxes appears *n* times
  (`test/` has 60 images but 1115 rows).
- Absolute pixel coordinates, `xmax`/`ymax` exclusive-style, never inverted.
- `width`/`height` repeat the image size and match the real JPEG header for all
  1445 annotated images.
- Encoding handled: UTF-8 with BOM and CRLF both parse correctly (covered by
  tests).

**Documentation discrepancy carried forward from Phase 1:** `README.roboflow.txt`
claims a "Tensorflow Object Detection format" export. There is no TFRecord or
`label_map.pbtxt` anywhere in the repository; the CSV above is the only label
format present.

## 3. Class mapping

| Class | Rows | Meaning | Scorable? |
|---|---|---|---|
| `ball` | 25 301 | one pool ball (cue or object) | **yes** — dense, unambiguous boxes |
| `collision` | 785 | the aim line's first-contact marker (a small box around the contact point), not a physical object | yes, but separately and with care |

No other classes exist. Confirmed absent: `table`, `table_surface`, `cushion`,
`rail`, `boundary`, `pocket`, `cue`. Table surface, cushion lines and pockets
therefore **cannot be scored** against this dataset; see
`detector_report.md` for how they are reported instead.

## 4. Image/label pairing

| Check | Count | Severity |
|---|---|---|
| Annotations pointing at a missing image | 0 | — |
| Images with no annotation rows (empty labels) | 6 | warning |
| Declared size ≠ real JPEG/PNG header | 0 | — |
| Declared size inconsistent within one file | 0 | — |

The 6 unannotated images are all `train/`, all variants of
`THE-WORST…_mp4-0010` / `…-0011`. They are reported as empty labels and were
**not** modified, deleted, or "fixed".

## 5. Malformed / out-of-bounds / duplicate labels

| Check | Count |
|---|---|
| Rows with the wrong number of columns | 0 |
| Non-numeric coordinates or sizes | 0 |
| Unknown class names | 0 |
| Degenerate boxes (`xmax<=xmin` or `ymax<=ymin`) | 0 |
| Negative coordinates | 0 |
| Boxes outside image bounds | 0 |
| Identical duplicate boxes for one file | 0 |
| Blank trailing lines in the CSVs | 6 (warning) |

No annotation was silently repaired; there was nothing to repair.

## 6. Split integrity and leakage

| Check | Result |
|---|---|
| Exact-duplicate file content **within** a split | 0 |
| Exact-duplicate file content **across** splits | 0 |
| Same source frame (after stripping `.rf.<hash>`) in two splits | 0 |
| Augmentation siblings crossing a split boundary | 0 |
| Split sizes consistent with the Roboflow README (1451) | yes |

**Temporal near-duplicate leakage is present and unavoidable.** All three splits
are cut at frame granularity from the same three source videos:

| Source family | train | valid | test |
|---|---|---|---|
| `miniclip…` | 837 | 77 | 42 |
| `Screen-Recording…` | 318 | 31 | 15 |
| `THE-WORST…` | 114 | 14 | 3 |

Adjacent frames of the same shot (near-identical visually) therefore land in
different splits. Consequence: reported metrics are optimistic relative to
genuinely unseen footage. Per-source-family metrics are reported in
`detector_report.md` to keep this visible. Re-splitting by video was **not** done
— the split is part of the shipped dataset and silently restructuring it would
violate the "preserve existing data" constraint.

## 7. Test coverage of the validator

`python3 -m unittest discover -s tests -p 'test_*.py'` → **35 tests, all pass**
(0.03 s). Covered:

- helper units: Roboflow suffix stripping (incl. uppercase extensions), JPEG
  header parsing (real embedded 8×8 JPEG, garbage bytes, missing file), MD5
  digests;
- clean-dataset pass, one-row-per-box row counting, bad header, empty CSV,
  missing split directory, blank lines, BOM + CRLF;
- malformed input: wrong column count, non-numeric coordinate, non-numeric
  size, unknown class, degenerate box, inverted box, negative coordinate,
  out-of-bounds box, empty filename, annotation without image, image without
  annotation, duplicate box, inconsistent declared size, and a check that one
  malformed row does not abort the rest of the sweep;
- leakage: cross-split identical content (error), shared source frame across
  splits (error), clean disjoint splits (no error), augmentation siblings inside
  one split (no error);
- geometry and pairing unit tests;
- a non-mutation test asserting the dataset directory is byte-for-byte
  identical before and after building a report.

Both the test suite and the validator write only to temporary directories and to
`Documentation/Phase2/`.

## 8. Conclusion

The dataset is **valid and usable for ball detection**: 25 301 `ball` boxes over
1451 images, no malformed geometry, no out-of-bounds boxes, no duplicates, no
cross-split leakage. Its two limitations are structural, not defects: only two
classes are labelled, and frames from the same videos span all splits.

**Validation gate for training/evaluation: PASSED.**
