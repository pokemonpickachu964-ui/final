# Phase 3 — Ghost-Ball Fix, Precision Work and Second-Skin Generalisation

Every number below comes from an actual run in this environment and is stored in
`Documentation/Phase3/` (and, for the Phase 2 baseline, in
`Documentation/Phase2/`). Nothing is estimated.

- **Branch:** `arena/4bbe6c7c-final`
- **Phase 2 prerequisite:** initially failed — the Phase 2 work was still
  uncommitted, so it was committed in four logical units and pushed **before**
  any Phase 3 change (see §10).
- **Harness:** unchanged from Phase 2. Same `evaluate()`/`match()` functions in
  `tools/baseline_detector.py`, same greedy IoU ≥ 0.50 matching, same one-to-one
  assignment, same per-image reporting. Only the *detector* changed, so all
  numbers are directly comparable.

## 1. Root cause of the ghost-ball false positive

The ghost ball is the aim line's contact marker: a circle drawn in the game's
HUD at the point where the cue ball will first strike another ball. It is
**not** annotated as a `ball` in the dataset — that position carries a
`collision` label instead. Phase 2's detector proposed a Hough circle on it and
kept it, costing one false positive in almost every frame where it is drawn.

Measured cause (valid split, 1713 candidate circles):

| Candidate class | n | edge contrast¹ p10/50/90 | median value² p10/50/90 |
|---|---|---|---|
| real ball | 1257 | 10.9 / **43.0** / 97.1 | 113 / **230** / 249 |
| ghost ball | 44 | 0.9 / **12.7** / 28.8 | 78 / **99** / 165 |
| other false positive | 412 | 4.1 / 13.6 / 95.7 | 40 / 120 / 247 |

¹ `|mean(grey) inside 0.7r − mean(grey) in ring 1.4r–1.9r|`
² median HSV *V* inside `0.7r`

The ghost is a **low-opacity white disc composited over the felt**: after
blending it barely differs from the felt around it, whereas every real ball has
either a saturated surface, a number patch or a specular highlight. That is a
physically-motivated discriminator, not a fit to the ghost's position.

### Correction to a Phase 2 claim

The Phase 2 report said the ghost ball was "the single largest precision cost".
**That was wrong, and this phase measures it:** the ghost accounts for 44 of 456
false positives on `valid` (9.6 %). If it were removed perfectly with zero recall
loss, precision would rise only from 0.734 to 0.753 (+0.019). The remaining 412
false positives — HUD ball icons, felt texture, rail ornaments, watermark
fragments — are the real precision cost. This is recorded here rather than
quietly dropped.

## 2. The fix

New stage at the end of `detect_balls()`, in `tools/baseline_detector.py`:

1. For each surviving candidate compute `circle_features()`: edge contrast and
   median brightness inside the disc.
2. Reject the candidate when `is_low_contrast_overlay()` is true:
   `contrast <= ghost_contrast_max` **and** `value <= ghost_val_max`.
3. Rejected circles are **not** discarded silently: they are returned in a new
   `ghost_balls` field of `Detections`, written to the per-frame JSON, counted in
   the frame `notes`, and drawn in grey in the overlays.

Thresholds were chosen by a **grid search on `valid` only** (contrast
2…30 × value 110…255, scored offline against the cached candidate set), then
frozen and applied once to `test`:

| Parameter | Value |
|---|---|
| `ghost_contrast_max` | 14.0 |
| `ghost_val_max` | 130.0 |

This rule removes low-contrast overlay discs in general, of which the ghost ball
is the most common instance; that is why precision improves by more than the
ghost's own share.

## 3. Before/after metrics (IoU ≥ 0.50, unchanged harness)

### 3.1 Overall, all three models

| Run | Split | Precision | Recall | F1 | TP | FP | FN | mean IoU | Collision hits |
|---|---|---|---|---|---|---|---|---|---|
| **M0** Phase 2 baseline | valid | 0.734 | 0.560 | 0.635 | 1257 | 456 | 987 | 0.753 | 2 / 72 |
| **M1** ghost fix only | valid | **0.844** | 0.527 | 0.649 | 1183 | 218 | 1061 | 0.752 | 2 / 72 |
| **M2** + second skin (**final**) | valid | 0.767 | **0.600** | **0.673** | 1346 | 408 | 898 | 0.743 | 3 / 72 |
| **M0** Phase 2 baseline | test | 0.748 | 0.592 | 0.660 | 637 | 215 | 440 | 0.760 | 0 / 38 |
| **M1** ghost fix only | test | **0.831** | 0.571 | 0.677 | 615 | 125 | 462 | 0.758 | 0 / 38 |
| **M2** + second skin (**final**) | test | 0.807 | **0.602** | **0.689** | 648 | 155 | 429 | 0.754 | 0 / 38 |

Files: `metrics_valid.json`, `metrics_test.json` (M2);
`metrics_valid_ghostonly.json`, `metrics_test_ghostonly.json` (M1, reproducible
with `--skins teal`).

Reading it:

- **M1** is the pure ghost/low-contrast fix. Precision **+0.110 (valid)** and
  **+0.083 (test)**; recall −0.033 / −0.021; F1 +0.014 / +0.017. Confirms the
  precision ceiling computed in §1 — the fix is real but bounded.
- **M2** adds the second table skin (§5). It recovers 89 additional true
  positives on `valid` and 33 on `test` (frames that previously produced nothing
  at all), which buys back the recall M1 lost and then some: **F1 0.673 / 0.689,
  above both M0 and M1 on both splits**, with precision still well above M0.
- mean IoU of matched pairs stays ~0.75 throughout, so the fix removes *wrong*
  circles rather than eroding box quality.

### 3.2 Per source family (F1, with P/R in brackets)

| Split | Family | M0 | M1 | M2 |
|---|---|---|---|---|
| valid | miniclip | 0.582 (0.65/0.53) | 0.595 (0.79/0.48) | 0.595 (0.79/0.48) |
| valid | screen-recording | 0.937 (0.93/0.94) | 0.944 (0.95/0.94) | 0.944 (0.95/0.94) |
| valid | the-worst (wooden) | 0.000 (0.00/0.00) | 0.000 (0.00/0.00) | **0.544 (0.46/0.66)** |
| test | miniclip | 0.591 (0.67/0.53) | 0.605 (0.77/0.50) | 0.605 (0.77/0.50) |
| test | screen-recording | 0.947 (0.92/0.97) | 0.961 (0.95/0.97) | 0.961 (0.95/0.97) |
| test | the-worst (wooden) | 0.000 (0.00/0.00) | 0.000 (0.00/0.00) | **0.500 (0.52/0.48)** |

The ghost fix is skin-independent and lifts every teal family; the second skin
turns a total failure into a working-but-mediocre detector.

## 4. Collision — measured as-is, not tuned

The collision code path was **not touched** in this phase: same cue-ball lookup,
same `Canny(60,160)` + `HoughLinesP` guideline search, same scoring rule. The
only thing that changed is the ball list the cue-ball lookup reads from.

| Run | valid hits | test hits |
|---|---|---|
| M0 Phase 2 | 2 / 72 | 0 / 38 |
| M1 ghost fix only | 2 / 72 | 0 / 38 |
| M2 + second skin | 3 / 72 | 0 / 38 |

**Conclusion: the ghost-ball fix did not meaningfully change collision
detection.** On `test` it is 0/38 in every configuration. The single extra `valid`
hit in M2 comes from wooden frames that now yield a cue-ball candidate at all —
it is a by-product of the skin work, not a collision improvement, and at 3/72 it
remains chance-level. As instructed, collision was not tuned.

Diagnostic only (not used to drive any output): the rejected ghost circles
coincide with the ground-truth `collision` box in most frames where both exist,
which is consistent with §1's root cause but does **not** make the collision
detector work.

## 5. Second-skin generalisation

### 5.1 Skins present in the dataset

Two genuinely different table appearances exist, and both appear in all three
splits:

| Skin | Description | frames train/valid/test |
|---|---|---|
| `teal_felt` | plain blue/teal or green felt (`H ≈ 92, S ≈ 133, V ≈ 124`) | miniclip + Screen-Recording: 837+318 / 77+31 / 42+15 |
| `orange_table` | orange/brown ornamented cloth with wooden rails (`H ≈ 10, S ≈ 185, V ≈ 192`), plus a translucent spotlight glow | THE-WORST: 114 / 14 / 3 |

Generalisation is therefore **testable** — a real second skin exists, none was
fabricated. Caveat: only **3 `test` frames** carry the second skin, so its test
numbers are high-variance; the 14 `valid` frames are the more stable estimate.

### 5.2 Implementation

`detect_table()` now tries a list of colour models and keeps the best:

| Model | Hue | S min | V min |
|---|---|---|---|
| `teal_felt` | 70–100 | 40 | 40 |
| `orange_table` | 5–25 | 120 | 100 |

A candidate is accepted only if its region covers ≥ 5 % of the frame **and** its
outline aspect ratio is 1.15–2.40 (a pool table outline is roughly 2:1). The
largest accepted region wins, so an incidental splash of the other skin cannot
outrank the table the frame was actually rendered in. The selected model's hue
band is then also used by the ball colour-segmentation pass, and the chosen skin
is written to the per-frame JSON as `table_model` and to the frame notes.

Measured separation on the two skins (area fraction / aspect):

| Frame family | `teal_felt` model | `orange_table` model |
|---|---|---|
| miniclip | 0.44 / 1.78 | 0.01 / 1.32 |
| Screen-Recording | 0.52 / 1.92 | 0.00 / 1.15 |
| THE-WORST | 0.00–0.01 / — | 0.42–0.56 / 1.49–1.58 |

No per-skin ball-size prior was needed: wooden frames measure `r/long = 0.0162`
versus 0.0148 for teal, i.e. 1.10× the existing prior, inside the current
0.80–1.25× search window.

### 5.3 Result

| | Before (M0/M1) | After (M2) |
|---|---|---|
| Frames with a detected table, valid | 108 / 122 | **121 / 122** |
| Frames with a detected table, test | 57 / 60 | **59 / 60** |
| Wooden-family F1, valid | 0.000 | **0.544** |
| Wooden-family F1, test | 0.000 | **0.500** |

### 5.4 Rejected experiment

A `felt_min_fill` gate (reject a region whose contour fills < 0.78 of its own
min-area rectangle) was added to suppress the wooden frames' inflated outlines,
measured, and **reverted**: it lowered test F1 from 0.689 to 0.654 and table
coverage from 59/60 to 53/60, because partially occluded teal frames (HUD text
overlays, spotlight) legitimately fill less than 0.78. Recorded so the idea is
not retried blindly.

## 6. Overlays

`Documentation/Phase3/overlays/` — the same three sample frames as Phase 2 (the
selection function is deterministic and depends only on ground truth, which did
not change), plus an additional wooden-table frame:

| File | Frame | Balls | Ghosts rejected | Pockets | Table |
|---|---|---|---|---|---|
| `overlay_01_miniclip_…jpg` | miniclip sample | 11 | 5 | 6 | teal_felt |
| `overlay_02_screen-recording_…jpg` | Screen-Recording sample | 16 | — | 6 | teal_felt |
| `overlay_03_the-worst_…jpg` | THE-WORST sample | 37 | — | 6 | orange_table |
| `overlay_04_the-worst_…jpg` | additional wooden frame | 0 | — | 0 | **none** |

Legend: yellow = table bounds, magenta = cushion lines, orange = pockets,
green = balls, **grey = rejected ghost/overlay disc**, red cross = collision
candidate.

Visual notes:

- The teal frames show the intended effect: the phantom circle at the aim-line
  tip is now grey and excluded, while every rack ball stays green.
- The wooden frames now get correct table bounds and all six pockets on the
  orange cloth, which they never did in Phase 2.
- `overlay_04` is a wooden frame that still produces nothing: its orange mask
  covers only 0.1 % of the image (a dark/occluded variant of the same skin).
- The wooden overlays also show the phase's remaining precision problem:
  circles on the HUD ball icons, on rail ornaments and on the "You are Solids!"
  text, because on skin B the orange HUD panels above the table merge into the
  table mask, so UI is treated as felt.

## 7. Remaining failure cases

1. **HUD contamination on the wooden skin (largest precision cost, P ≈ 0.46–0.52
   there).** The orange HUD panels are the same colour as the cloth, so the table
   region extends upward into the HUD, and HUD ball icons/ornaments are then
   detected as balls. The obvious fix (a fill-ratio gate) was measured and made
   things worse overall (§5.4); the proper fix is a UI-aware crop or a table
   prior, which is out of scope here.
2. **Frames where the second skin fails entirely** — `overlay_04` (0.1 % mask
   coverage). One of 3 test wooden frames, 1 of 14 valid.
3. **Miniclip recall (0.48–0.50)** is the weakest teal family: dense rack,
   touching balls, small radius. The ghost fix traded some of its recall for
   precision (0.65→0.79).
4. **Generic false positives dominate** (412 of 456 on `valid`): felt texture,
   watermark glyphs, rail ornamentation, HUD icons. The ghost fix only addresses
   the low-contrast subset.
5. **The spotlight glow on the wooden skin** is a large pale overlay and is
   correctly rejected as an overlay — but real balls passing through it are
   rejected too.
6. **Collision detection remains non-functional** (0/38 test) and was not in
   scope to fix.
7. **Colour classification is still unreliable** (striped balls read as
   `white`); it stays descriptive only and is not scored.

## 8. Reproduction

```bash
pip install -r tools/requirements.txt

# M2 (final) — the numbers in metrics_valid.json / metrics_test.json
python3 tools/baseline_detector.py --eval --split valid \
    --out Documentation/Phase3/metrics_valid.json
python3 tools/baseline_detector.py --eval --split test \
    --out Documentation/Phase3/metrics_test.json

# M1 (ghost fix only) — the ablation in metrics_*_ghostonly.json
python3 tools/baseline_detector.py --eval --split test --skins teal \
    --out Documentation/Phase3/metrics_test_ghostonly.json

# overlays
python3 tools/baseline_detector.py --overlay 3 --split test \
    --out-dir Documentation/Phase3/overlays \
    --extra-images "THE-WORST-8-BALL-POOL-BREAK-OF-ALL-TIME-i-bet-you-will-laugh-_mp4-0002_jpg.rf.f7ac076b22b32df42e975f1ce344a710.jpg"
```

Regression status after the changes: validator exit 0, 35/35 Python tests pass,
56/56 C++ menu checks pass, `MainMenu.cpp` still compiles.

## 9. Answer to the phase goal

- Ghost-ball FP **fixed** and measured, with the Phase 2 claim about its
  importance corrected by data.
- Ball **precision**: 0.748 → 0.807 (test), 0.734 → 0.767 (valid).
- Ball **F1**: 0.660 → 0.689 (test), 0.635 → 0.673 (valid).
- Collision **measured, unchanged** (0/38 test; 2→3 of 72 valid), not tuned.
- Second skin **evaluated and supported**: wooden family 0.000 → 0.544 (valid)
  / 0.500 (test), generalisation demonstrably testable and partly achieved.

## 10. Commit hygiene

Phase 2 was uncommitted when this phase started (prerequisite failure), so it was
committed first, in four logical units, and pushed:

1. `docs(phase1)` — the four Phase 1 audit reports
2. `feat(tools)` — dataset validator + its 35 tests
3. `feat(tools)` — classical-CV baseline detector, evaluation and overlays
4. `feat(menu)` — standalone menu module + its 56 checks

Phase 3 changes follow as separate commits — detector code (ghost filter and
second-skin models, both in `tools/baseline_detector.py`) and then the report,
metrics and overlays — so the ablation stays readable in history.
