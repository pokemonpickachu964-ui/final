# Phase 4 — Wooden-Skin HUD Rejection

Every number below comes from an actual run in this environment and is stored in
`Documentation/Phase4/` (Phase 3 numbers in `Documentation/Phase3/`, Phase 2 in
`Documentation/Phase2/`). Nothing is estimated.

- **Branch:** `arena/4bbe6c7c-final`
- **Prerequisites:** verified before any change — `Documentation/Phase3/ghost_ball_report.md`
  and all Phase 3 metrics JSONs exist and are committed (`da9bfd6`), and
  `git diff --name-only 77fac40..da9bfd6` listed only
  `tools/baseline_detector.py` and `Documentation/Phase3/`.
- **Harness:** unchanged from Phase 2/3 — same `evaluate()`/`match()`, same
  greedy IoU ≥ 0.50 matching, same per-image reporting. Only the detector's
  table-region handling changed, so M2 and M3 are directly comparable.

## 1. Root cause

On the wooden/orange skin the HUD panels above the table are the **same orange
hue** as the cloth (`H ≈ 10, S ≈ 185`). The `orange_table` colour model therefore
selects cloth *and* HUD as one region.

Measured on the wooden frames (`valid`):

| Observation | Value |
|---|---|
| Connected components in the orange mask | 6–9 |
| Largest component bounding box | **y = 26 … 635** (frame height 684) |
| Mask row width in the HUD strip | 30–172 px |
| Mask row width across the table | 517–955 px |
| `minAreaRect` of that component | 904–955 × 605–608, aspect **1.49–1.58** |
| True playing surface | ~880 × 430, aspect ≈ 2.0 |

So the table quad was inflated upward by ~90 px, from y ≈ 116 to y ≈ 26. The
ball detector then searched a region that included the HUD row, and the HUD
contains **literal pictures of balls** (the players' ball-group icons), plus rail
ornamentation and the spotlight edge. Those became detections. That is the whole
of Phase 3's wooden-skin precision problem: P = 0.462 (valid) / 0.524 (test),
with 190 of the family's 353 detections on `valid` being false positives.

Teal frames never had this failure: their felt mask has **zero** coverage in the
HUD rows (measured row width 0 above y ≈ 116), so no HUD could merge.

## 2. Approach

`detect_table()` now applies a **HUD band trim** as an optional per-model step
(`hud_trim: true` only on `orange_table`):

1. Compute the mask's row-coverage profile (number of mask pixels per row).
2. Keep the longest run of rows whose coverage is ≥ `hud_trim_frac` (0.60) of the
   widest row — i.e. the table band, not the sparse HUD strip.
3. Zero the mask outside that band; if no band covers ≥ `hud_trim_min_cover`
   (0.25) of the frame height, leave the mask untouched.
4. Continue with the existing contour → `minAreaRect` → aspect-gate pipeline.

Only the **vertical** extent is trimmed: the HUD is a horizontal strip, and a
column trim was measured to cut 69 px off teal tables (877→808 px), which would
have regressed the skin that already works.

Resulting quads on the wooden frames: 905–955 × 508–510, aspect **1.77–1.88**,
top edge y ≈ 116 — i.e. the true table, HUD excluded.

### Scope discipline

- **Teal is untouched, by construction.** `teal_felt` keeps `hud_trim: false`, and
  its segmentation, thresholds, erosion and ghost filter are unchanged. The
  measured teal metrics are *identical* to Phase 3 across all counts (§3.2) —
  not "within noise", bit-identical.
- **`felt_min_fill` was not retried.** No new evidence justified the reverted
  gate; the band trim solves the same problem without a rejection rule, and the
  earlier revert stands.
- No table/cushion/pocket detector was added, no memory/offset/overlay/menu file
  was touched, no training or weights.

## 3. Metrics (IoU ≥ 0.50, unchanged harness)

### 3.1 Overall

| Run | Split | Precision | Recall | F1 | TP | FP | FN | mean IoU | Collision |
|---|---|---|---|---|---|---|---|---|---|
| **M2** Phase 3 final | valid | 0.767 | 0.600 | 0.673 | 1346 | 408 | 898 | 0.743 | 3 / 72 |
| **M3** Phase 4 (HUD trim) | valid | **0.846** | 0.588 | **0.694** | 1319 | 241 | 925 | 0.744 | 4 / 72 |
| **M2** Phase 3 final | test | 0.807 | 0.602 | 0.689 | 648 | 155 | 429 | 0.754 | 0 / 38 |
| **M3** Phase 4 (HUD trim) | test | **0.826** | 0.592 | 0.689 | 637 | 134 | 440 | 0.755 | 0 / 38 |

Files: `Documentation/Phase4/metrics_valid.json`, `metrics_test.json`.

`valid`: precision **+0.079**, F1 **+0.021**, recall −0.012 — 167 false positives
removed for 27 true positives lost.
`test`: precision **+0.019**, F1 **±0.000**, recall −0.010. The test gain is
smaller because only 3 of the 60 test frames are wooden (§3.2).

### 3.2 By skin family

Teal = miniclip + Screen-Recording; wooden = THE-WORST.

| Split | Skin | Frames | M2 P | M2 R | M2 F1 | M3 P | M3 R | M3 F1 |
|---|---|---|---|---|---|---|---|---|
| valid | teal | 108 | 0.844 | 0.592 | 0.696 | 0.844 | 0.592 | **0.696** (identical) |
| valid | wooden | 14 | 0.462 | 0.663 | 0.544 | **0.855** | 0.553 | **0.672** |
| test | teal | 57 | 0.831 | 0.610 | 0.704 | 0.831 | 0.610 | **0.704** (identical) |
| test | wooden | **3** | 0.524 | 0.478 | 0.500 | **0.710** | 0.319 | **0.440** |

> ⚠️ **Variance caveat: the test wooden family contains only 3 frames** (69 balls
> total). A single detection moves its precision by ~1.4 points and its recall by
> ~1.4 points; the 14-frame `valid` estimate (0.855 / 0.553 / 0.672) is the more
> reliable one. Do not read the 3-frame test numbers as a trend.

Per source family (F1, for continuity with Phase 2/3):

| Split | Family | M2 | M3 |
|---|---|---|---|
| valid | miniclip | 0.595 | 0.595 |
| valid | screen-recording | 0.944 | 0.944 |
| valid | the-worst | 0.544 | **0.672** |
| test | miniclip | 0.605 | 0.605 |
| test | screen-recording | 0.961 | 0.961 |
| test | the-worst | 0.500 | 0.440 |

### 3.3 The wooden test regression, stated plainly

Wooden `test` F1 **fell** from 0.500 to 0.440 and recall from 0.478 to 0.319,
even though precision rose from 0.524 to 0.710. Frame-level detail:

| Test wooden frame | M2 det / TP / FP | M3 det / TP / FP |
|---|---|---|
| #1 (mask coverage 0.1 %, no table) | 0 / 0 / 0 | 0 / 0 / 0 |
| #2 | 37 / 18 / 19 | 21 / 12 / 9 |
| #3 | 26 / 15 / 11 | 10 / 10 / 0 |

On frame #3 the trim removed 11 false positives **and 5 true positives**. Those
5 were real balls near the cushion: with the corrected (tighter) quad, the ball
search region is eroded by `1.2 ×` the ball radius, which is more than a ball's
radius, so balls resting against a cushion fall outside it. The inflated Phase 3
quad had pushed that eroded boundary ~90 px into the HUD, which hid the problem.

This is a **known, measured interaction**, not a mystery; see §5 and §6.

## 4. Collision — measured, not tuned

The collision code path was not touched (same cue-ball lookup, same
`Canny(60,160)` + `HoughLinesP` guideline search, same scoring rule).

| Run | valid hits | test hits |
|---|---|---|
| M2 Phase 3 | 3 / 72 | 0 / 38 |
| **M3 Phase 4** | **4 / 72** | **0 / 38** |

On `test` it remains **0/38** — unchanged and still non-functional. The single
extra `valid` hit is a by-product of the table region change (a different cue-ball
candidate on a wooden frame), not a collision improvement; at 4/72 it is still
chance-level. Not tuned, as instructed.

## 5. Rejected experiment (measured, reverted)

**Pocket-aware search region (M4).** To address the edge-adjacent ball loss of
§3.3, the blanket `1.2 × r` erosion was replaced by the un-eroded table polygon
minus small discs around the six pocket centres. Measured:

| Run | valid P | valid R | valid F1 | test P | test R | test F1 | wooden F1 (valid) |
|---|---|---|---|---|---|---|---|
| M3 (adopted) | **0.846** | 0.588 | **0.694** | **0.826** | 0.592 | **0.689** | **0.672** |
| M4 (reverted) | 0.682 | 0.620 | 0.650 | 0.714 | 0.642 | 0.676 | 0.463 |

M4 buys recall but loses much more precision (rail and ornament circles flood
back in) on both skins, and it changes teal numbers — so it was reverted. Recorded
so the idea is not retried blindly; the edge-adjacent ball loss is documented as a
remaining failure instead.

## 6. Remaining failure cases

1. **Text overlays inside the table.** The wooden frames carry large white
   outlined captions ("You are Solids!"). Individual glyphs are circular enough
   and high-contrast enough to pass the ball filters — clearly visible in
   `overlay_03`. This is now the dominant wooden-skin precision cost (9 FPs on
   test wooden frames after the trim).
2. **Edge-adjacent balls.** With the corrected quad, the blanket erosion of
   `1.2 × r` clips balls resting on a cushion (§3.3); the pocket-aware alternative
   was measured and is worse overall (§5).
3. **One wooden frame still yields nothing** — its orange mask covers only 0.1 %
   of the image (dark/occluded variant of the same skin). Both `test` frame #1 and
   `overlay_04` show this. 1 of 3 test and 1 of 14 valid wooden frames.
4. **HUD ball icons are still detected when they fall inside a quad** — only the
   inflated wooden quad used to include them; on teal they are outside the table.
   The trim removes the mechanism, not the icons themselves.
5. **Rail ornamentation** still produces occasional circles inside the trimmed
   region.
6. **Teal weakness unchanged:** miniclip F1 0.595 (recall 0.48) — dense rack,
   small balls. Deliberately untouched this phase.
7. **Collision detection remains non-functional** (0/38 test).

Fixes worth considering next (not attempted here): a text/glyph rejection cue
(stroke-like, low circularity fill), or a learned ball detector — the latter is
outside this project's classical-CV constraint.

## 7. Overlays

`Documentation/Phase4/overlays/` — the same three sample frames as Phase 2/3
(selection is ground-truth driven and unchanged), plus the additional
wooden-table frame:

| File | Frame | Balls | Pockets | Table model |
|---|---|---|---|---|
| `overlay_01_miniclip_…jpg` | miniclip sample | 11 | 6 | `teal_felt` |
| `overlay_02_screen-recording_…jpg` | Screen-Recording sample | 16 | 6 | `teal_felt` |
| `overlay_03_the-worst_…jpg` | THE-WORST sample | **21** (was 37) | 6 | `orange_table` + HUD trim |
| `overlay_04_the-worst_…jpg` | additional wooden frame | 0 | 0 | none (mask 0.1 %) |

Legend: yellow = table bounds, magenta = cushion lines, orange = pockets,
green = balls, grey = rejected ghost/overlay disc, red cross = collision
candidate.

Visual comparison against Phase 3's wooden overlay: the yellow bound now hugs the
table's rail (y ≈ 110–625) instead of running along the top of the frame, all six
pockets sit on their pockets, and the HUD's ball-group icons at the top are no
longer circled. The caption glyphs and rail ornaments remain — matching §6.1/§6.5.

## 8. Reproduction

```bash
pip install -r tools/requirements.txt

# M3 (this phase) — the numbers above
python3 tools/baseline_detector.py --eval --split valid \
    --out Documentation/Phase4/metrics_valid.json
python3 tools/baseline_detector.py --eval --split test \
    --out Documentation/Phase4/metrics_test.json

# overlays
python3 tools/baseline_detector.py --overlay 3 --split test \
    --out-dir Documentation/Phase4/overlays \
    --extra-images "THE-WORST-8-BALL-POOL-BREAK-OF-ALL-TIME-i-bet-you-will-laugh-_mp4-0002_jpg.rf.f7ac076b22b32df42e975f1ce344a710.jpg"
```

Regression status after the change: dataset validator exit 0, 35/35 Python tests
pass, 56/56 C++ menu checks pass, `MainMenu.cpp` still compiles.

## 9. Summary against the phase goal

| Goal | Outcome |
|---|---|
| Address wooden-skin HUD contamination | **done** — row-band trim on the orange model only; wooden precision 0.462 → **0.855** (valid) |
| Do not regress teal | **teal identical to Phase 3** on both splits (0.696 valid / 0.704 test F1) |
| Re-measure on valid + test | done, M2 and M3 side by side (§3.1) |
| Wooden vs teal separated, 3-frame caveat visible | done (§3.2, §3.3) |
| Collision measured only | done — 4/72 valid, **0/38 test**, not tuned |
