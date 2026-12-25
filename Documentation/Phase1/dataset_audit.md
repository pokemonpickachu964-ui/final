# Phase 1 — Dataset Audit

- **Splits audited:** `train/`, `valid/`, `test/` at commit `4640e7b`
- **Method:** read-only parsing of the three `_annotations.csv` files, JPEG header inspection, checksum and filename analysis. No image or CSV was modified.

## 1. Provenance

`README.dataset.txt` / `README.roboflow.txt` declare a Roboflow dataset **"8 ball detector", version 2**, exported under **CC BY 4.0**, with **1451 images**. Declared augmentation pipeline: horizontal flip (50%), vertical flip (50%), 90° rotation (clockwise/counter-clockwise, 50% each), random rotation ±9°, random brightness ±15%, random exposure ±13%, salt-and-pepper noise up to 0.26% of pixels.

The source material appears to be screen recordings of *8 Ball Pool* gameplay. Three source video families are present in every split (see §5).

## 2. Per-split counts (verified)

| Split | Images | Annotation rows | `ball` rows | `collision` rows | Images with ≥1 annotation |
|---|---|---|---|---|---|
| train | 1269 | 22 655 | 21 980 | 675 | 1263 |
| valid | 122 | 2 316 | 2 244 | 72 | 122 |
| test | 60 | 1 115 | 1 077 | 38 | 60 |
| **total** | **1451** | **26 086** | **25 301** | **785** | **1445** |

Image count matches the Roboflow README exactly (1451).

## 3. Annotation format and class mapping

**Actual format** — a single CSV per split (`train/_annotations.csv`, `valid/_annotations.csv`, `test/_annotations.csv`) with the header:

```
filename,width,height,class,xmin,ymin,xmax,ymax
```

- One row **per box**, not per image; an image with *n* boxes appears *n* times.
- Coordinates are **absolute pixels**, format `xmin,ymin,xmax,ymax`, with `xmax > xmin` and `ymax > ymin` (max-exclusive-style, verified not inverted).
- `width`/`height` repeat the image dimensions on every row of that image.

**Discrepancy:** `README.roboflow.txt` claims the export is "Tensorflow Object Detection format". It is **not** — there is no TFRecord/`label_map.pbtxt`/`pascal_voc` file anywhere in the repo. The only labels are the three CSVs. This is a documentation error, not a data error.

**Class mapping:** exactly two classes, no numeric ids, case-sensitive strings:

| class | semantics | total rows |
|---|---|---|
| `ball` | one pool ball (cue or object) | 25 301 |
| `collision` | a *contact point* / collision marker between the cue ball and its first target — associated with the aim line, not a physical object | 785 |

**Labels that do NOT exist:** there are no `table`, `table_surface`, `cushion`, `rail`, `boundary`, `pocket`, `cue`, or ball-colour/ball-number classes. Any table-surface, cushion, boundary, or pocket detection is therefore **unevaluable** against this dataset — confirmed, not assumed.

## 4. Integrity checks

| Check | Result |
|---|---|
| Images with no annotation rows | **6** (all `train/`), all variants of `THE-WORST…_mp4-0010` / `…-0011` |
| Annotation rows referencing a missing image | 0 |
| Malformed boxes (`xmax<=xmin`, `ymax<=ymin`, non-numeric) | 0 |
| Boxes outside image bounds | 0 |
| Degenerate zero-area boxes | 0 |
| `width`/`height` column vs. actual JPEG header dimensions | consistent for all 1445 unique annotated images checked |
| Exact-duplicate image content (MD5) within a split | 0 |
| Exact-duplicate image content (MD5) across splits | 0 |
| Identical source-frame filename appearing in more than one split | 0 |
| Duplicate boxes for the same image (same class + identical coords) | 0 |

Nothing was "fixed"; the 6 unannotated images are reported as-is.

## 5. Split composition and leakage

Roboflow's `<source>_mp4-<frame>.rf.<hash>.jpg` naming allows the source video and frame index to be recovered.

Per-split source-video distribution (total frames):

| Source family | train | valid | test |
|---|---|---|---|
| `miniclip…` | 837 | 77 | 42 |
| `Screen-Recording…` | 318 | 31 | 15 |
| `THE-WORST…` | 114 | 14 | 3 |

- **Exact leakage: none.** No identical filename stem, no identical file content, and no identical annotation set is shared between splits.
- **Augmentation grouping is clean.** The ~3 augmentations derived from one source frame (distinguished by the `.rf.<hash>` suffix) always land in the *same* split, so no augmented sibling crosses a split boundary.
- **Temporal near-duplicate leakage: present and unavoidable.** All three splits draw from the same three source videos, and splits are divided at frame granularity, not by video. Consecutive frames of the same physical shot (visually near-identical, same table, same lighting) therefore appear in different splits. Consequence: split metrics will be optimistic relative to genuinely unseen footage. This is a property of the export, not a defect that can be corrected without re-splitting, which is out of scope.
- **Class imbalance:** `collision` is 3.0% of rows (785/26 086) and appears in a minority of images; per-image collision counts are ≤ 1 in practice. Any collision metric will be high-variance regardless of split size.
- **6 unannotated train images** act as pure background/negative examples (labelled here as "no objects", though they are most likely frames where annotation was skipped rather than genuinely object-free).

## 6. Suitability for a detector

- **Ball detection:** well supported — 25 301 boxes over 1451 images, dense (typically 10–16 balls per frame), consistent class, clean geometry.
- **Collision detection:** usable but weak — few examples, one per frame at most, and the class denotes a 2-D marker point boxed as a small rectangle. It is a different visual concept from a ball and should be evaluated separately.
- **Table / cushion / boundary / pocket:** **no ground truth → not evaluable.** Classical CV may still *produce* such detections, but they can only be reported qualitatively (visual overlay), never scored.

## 7. Access limitations

- No original Roboflow project access, so the export configuration, exact augmentation parameters per image, and the source videos are unavailable; provenance rests on the two README files.
- Some images may contain UI chrome (aim lines, power meters, HUD) captured in the screenshot; these are not labelled and are not separable from the target classes.
