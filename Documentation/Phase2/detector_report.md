# Phase 2 — Detector Report

Results of the classical-CV baseline described in `baseline_detector.md`. Every
number below was produced by an actual run in this environment and is stored in
`Documentation/Phase2/detector_metrics_{valid,test}.json`. Nothing here is
estimated or projected.

## 1. Environment

| Item | Value |
|---|---|
| OS | Linux sandbox (no GPU, no CUDA) |
| Python | 3.11.2 |
| numpy | 2.4.6 |
| OpenCV | 5.1.0 (`opencv-python-headless`) |
| Model / weights | **none** — classical CV only |
| Training | **none was performed or needed** |

## 2. Commands run

```bash
python3 tools/validate_dataset.py                      # validation gate: PASSED
python3 tools/baseline_detector.py --eval --split valid \
    --out Documentation/Phase2/detector_metrics_valid.json
python3 tools/baseline_detector.py --eval --split test \
    --out Documentation/Phase2/detector_metrics_test.json
python3 tools/baseline_detector.py --overlay 3 --split test \
    --out-dir Documentation/Phase2/overlays
```

Timings: `valid` (122 images) 17.2 s; `test` (60 images) 8.2 s — ~7 images/s single-threaded.

## 3. Ball detection — scored

Matching: IoU ≥ 0.50, greedy one-to-one.

| Split | Images | GT balls | Detected | TP | FP | FN | Precision | Recall | F1 | mean IoU |
|---|---|---|---|---|---|---|---|---|---|---|
| `valid` (tuned on) | 122 | 2244 | 1713 | 1257 | 456 | 987 | **0.734** | **0.560** | **0.635** | 0.753 |
| `test` (held out) | 60 | 1077 | 852 | 637 | 215 | 440 | **0.748** | **0.592** | **0.660** | 0.760 |

The `test` result is slightly better than `valid`, which is consistent with the
per-family mix (the `test` split is 25 % Screen-Recording frames, where the
detector does best — see §5).

> **Leakage caveat (from the dataset audit).** Frames from the same three source
> videos appear in every split, so these figures are optimistic for truly unseen
> footage. They are not comparable to numbers from a video-disjoint split.

Interpretation: precision ~0.75 means about one in four detections is spurious
(mostly the aim-line "ghost ball", pocket rims and felt markings); recall ~0.59
means ~40 % of real balls are missed (mostly in the tight rack, where balls
touch and edges are occluded).

## 4. Collision marker — scored separately

This class is **not comparable to ball detection** and is reported on its own.

| Split | GT collision boxes | Images with a collision label | Candidates that hit | Recall (images with GT) | Centre error where hit | Candidates fired on unlabelled images |
|---|---|---|---|---|---|---|
| `valid` | 72 | 72 | 2 | **0.028** | 12 px | 4 |
| `test` | 38 | 38 | 0 | **0.000** | — | 5 |

**Honest read: the collision heuristic does not work.** It is a near-total
failure on the held-out split, and the two `valid` hits are chance-level for a
marker spread over ~38–72 frames. No metric was massaged, and no "collision
accuracy" is claimed.

Why it fails:

1. The aim/guideline is drawn as two thin, anti-aliased parallel strokes over the
   felt. `Canny(60,160)` does not return it as a single long segment; at
   `Canny(40,120)` a diagonal guideline is still not recovered, while a faint
   vertical decoration line *is*.
2. The strongest qualifying segment in most frames is that vertical line, so the
   predicted contact point lands on the top cushion instead of at the ghost ball.
3. The marker itself is a translucent circle, i.e. a rendering artefact, not an
   object with stable appearance across frames and table skins.
4. The class is sparse (785 boxes over 1451 images, ≤ 1 per frame), so a
   heuristic cannot borrow statistics from neighbouring frames.

Recommended replacement for a later phase (not attempted here): detect the ghost
ball directly as a low-contrast circle adjacent to the contacted ball cluster, or
drop the class from the baseline scope and treat the contact point as an input
from the physics stage instead of a detection target.

## 5. Per-source-family breakdown (`test` split)

| Source family | Images | Precision | Recall | F1 | Frames with no table | GT collision | Hits |
|---|---|---|---|---|---|---|---|
| `Screen-Recording…` | 15 | 0.925 | 0.971 | **0.947** | 0 | 14 | 0 |
| `miniclip…` | 42 | 0.673 | 0.526 | 0.591 | 0 | 21 | 0 |
| `THE-WORST…` | 3 | 0.000 | 0.000 | 0.000 | **3** | 3 | 0 |

This is the most informative table in the report: the detector is excellent on
one recording setup (F1 0.947) and poor on another (0.591), for reasons given in
§7. Aggregate F1 alone would hide that.

## 6. Table surface, cushion lines, pockets — visual-only

There is **no ground truth** for these elements (confirmed in Phase 1 and
re-confirmed by the validator), so no precision/recall is computed and none is
invented. Only coverage counts are reported, which describe the detector's own
output rather than correctness:

| Element | `test` coverage | `valid` coverage |
|---|---|---|
| Table bounds found | 57 / 60 frames | 108 / 122 frames |
| Six pocket centres produced | 57 / 60 frames | 108 / 122 frames |
| Six pockets confirmed by a dark blob (`test`) | 5/6 on the sampled frames; 5–6/6 typical | — |

Note that "6 pockets produced" is not a success metric: the six priors come from
the table quadrilateral, so any frame with a table yields six positions by
construction. The meaningful part is the `pockets: N/6 confirmed by a dark blob`
note in the per-frame JSON.

### Visual inspection notes

Three overlays were rendered (yellow = table bounds, magenta = cushion lines,
orange = pockets, green = balls, red cross = collision candidate):

| Overlay | Frame | Balls | Pockets | Table | Collision |
|---|---|---|---|---|---|
| `overlays/overlay_01_miniclip_…jpg` | miniclip, cue ball + rack | 17 | 6 | yes | no |
| `overlays/overlay_02_screen-recording_…jpg` | Screen-Recording, rack of 15 + cue | 18 | 6 | yes | no |
| `overlays/overlay_03_the-worst_…jpg` | THE-WORST | 0 | 0 | **no** | no |

What the overlays show:

- **Table bounds and cushion lines** track the felt edge accurately on the
  blue/teal cloth; the quadrilateral is slightly inside the physical rail, which
  is correct for "playing surface" but means the drawn cushion lines sit a few
  pixels inside the rubber.
- **Pockets** land on the six real pocket mouths in both successful frames,
  including the two long-side middle pockets.
- **Balls** are circled tightly (radius within ~1–2 px) and the rack is fully
  covered; the cue ball is found and labelled `white`. A phantom circle also
  appears on the translucent "ghost ball" at the aim-line tip — that is the main
  reproducible false positive and, notably, it sits exactly where the `collision`
  label is, which is why it costs both precision (unlabelled as a ball) and
  collision recall (it is not recognised as a marker).
- Colour labels are visibly unreliable for striped balls (a striped ball's white
  band dominates the median), which is why colour is descriptive only.

## 7. Known failure cases

1. **Non-green table skins (complete failure).** All 14 `valid` and all 3 `test`
   failures are `THE-WORST-8-BALL-POOL-BREAK…` frames whose playing surface is
   brown/orange (`H ≈ 10, S ≈ 185, V ≈ 192`). The felt hue band (70–100) rejects
   them, so no table, no pockets and no balls are produced. Widening the hue band
   to cover them would collide with the orange/red ball palette, so this was left
   as a documented limitation rather than patched with a hack.
2. **The rack (main recall loss).** Touching balls fuse their edges; Hough finds
   the outer balls and misses the interior ones. Raising `param2` downwards
   recovers some interior balls but adds more felt-texture false positives — the
   current value is the balance point measured on `valid`.
3. **Ghost ball / aim-line artefacts.** The translucent ghost ball is detected as
   a ball (false positive) and the guideline itself occasionally produces
   duplicate circles.
4. **Felt markings and watermarks.** The large "8" and hourglass watermarks are
   usually filtered by the circularity/size limits, but they do occasionally
   produce a low-confidence candidate on low-contrast frames.
5. **UI chrome.** HUD elements outside the table are excluded by the table mask,
   but a HUD element overlapping the felt would be reported as a ball. None was
   observed in the sampled frames.
6. **Scale prior.** Balls are assumed to be `0.0148 ×` the table long side. A
   frame with a very different camera zoom would break the radius window; the
   `valid` range was 0.0128–0.0155, so there is roughly ±20 % headroom.
7. **Collision markers.** See §4 — effectively unsupported.

## 8. Limitations of the evaluation itself

- Frames from the same videos span splits (§3 caveat): metrics are optimistic.
- The `collision` "recall" is computed over 72 and 38 images respectively, so a
  single extra hit moves it by ~1.4 and ~2.6 points; treat it as a smoke signal,
  not a measurement.
- Visual-only elements were judged on 3 rendered frames, not exhaustively.
- Nothing here was validated on live gameplay capture — only on the shipped
  dataset screenshots.

## 9. Next steps (not done in this phase)

1. Replace the ghost-ball false positive with either a positive "ghost ball"
   output or an explicit rejection rule; it is the single largest precision cost.
2. Add a second felt colour model (hue ~5–20 with a value floor) behind a
   per-frame selection step, to cover the `THE-WORST` skin without corrupting the
   ball palette.
3. Improve rack recall with a contour-splitting or distance-transform watershed
   pass on the fused rack blob.
4. Only if a labelled table/cushion/pocket dataset ever appears, revisit scoring
   those elements — the current labels cannot support it.
