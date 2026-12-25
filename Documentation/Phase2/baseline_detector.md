# Phase 2 — Baseline Detector: Configuration and Approach

Classical computer vision only: thresholding, colour segmentation and Hough
transforms. **No training, no downloaded weights, no neural network, no model
file.** Results are in `detector_report.md`.

## 1. What it detects

| Element | Method | Ground truth | Reported as |
|---|---|---|---|
| Table bounds | felt colour segmentation → largest contour → `minAreaRect` quadrilateral | none | visual-only |
| Cushion lines | the four inner edges of the table quadrilateral (derived) | none | visual-only |
| Pocket centres | 6 geometric priors (4 corners + 2 long-side midpoints) snapped onto the nearest dark round blob | none | visual-only |
| Balls | Hough circles + colour segmentation, merged by NMS | 25 301 `ball` boxes | **scored** |
| Collision marker | far endpoint of the cue→ghost-ball guideline | 785 `collision` boxes | **scored separately** |

## 2. Files

| File | Purpose |
|---|---|
| `tools/baseline_detector.py` | detector, evaluator, overlay renderer (single module) |
| `tools/requirements.txt` | `numpy`, `opencv-python-headless` |
| `Documentation/Phase2/detector_metrics_test.json` | machine-readable results, `test` split |
| `Documentation/Phase2/detector_metrics_valid.json` | machine-readable results, `valid` split |
| `Documentation/Phase2/overlays/` | visual overlays on 3 sample frames |

It does not import, read, or depend on anything in `src/` — in particular not
`Offsets.h`, `Memory.*`, `GameManager.*` or `Prediction.*`.

## 3. Pipeline

### 3.1 Table surface (visual-only)

1. `BGR→HSV`, keep the felt hue band (`H 70–100`, `S ≥ 40`, `V ≥ 40`).
2. Morphological close (3×) then open (1×) with a 9×9 ellipse to remove ball
   holes and speckle.
3. Largest external contour → convex hull → `cv2.minAreaRect` → ordered
   quadrilateral (TL, TR, BR, BL).
4. Rejected if the region is smaller than 5 % of the frame.

The four quad edges are published as the "cushion lines". This is a
simplification: the real table has a rail band with pocket cut-outs, which this
does not model.

### 3.2 Pocket centres (visual-only)

1. Six priors from the table outline: four corners + the midpoint of each of the
   two **long** edges (an 8-ball table has corner pockets plus one middle pocket
   per long cushion).
2. Candidate circles from `HoughCircles` with radius `1.15–3.0 ×` the estimated
   ball radius, restricted to within `0.13 ×` short side of the table outline.
3. A candidate is accepted for a prior only if its mean grey level is `< 80`
   (pockets are holes) and it is the nearest one to that prior.
4. Prior kept unchanged when no dark blob confirms it — the note
   `pockets: N/6 confirmed by a dark blob` records this per frame.

### 3.3 Balls (scored)

1. **Scale prior.** Ball radius is estimated as `0.0148 ×` the table's long side.
   That ratio was measured on the `valid` split (observed range 0.0128–0.0155),
   not guessed; the search window is `0.80–1.25 ×` the estimate.
2. **Hough pass.** `HOUGH_GRADIENT`, `dp=1.2`, `param1=110`, `param2=24`,
   `minDist = 0.45 ×` estimated diameter, on a 5×5 Gaussian-blurred grey image,
   restricted to the felt region further eroded by `1.2 ×` the ball radius to
   avoid pocket blacks.
3. **Colour pass.** Saturated (`S ≥ 70`) plus very bright (`V ≥ 200, S ≤ 60`)
   pixels, minus the felt hue band, contours filtered by expected ball area
   (`0.55–1.3 ×`) and circularity (`≥ 0.62`).
4. **Merge.** Greedy NMS by confidence: duplicates when centres are closer than
   `0.55 ×` the larger radius or IoU > 0.35.
5. **Colour class (descriptive).** Median HSV inside the inner 55 % of the disc
   mapped to a small palette (`white, black, yellow, orange, red, green, blue,
   purple, brown`). The dataset has **no colour labels**, so this field is
   descriptive only and is never scored.

### 3.4 Collision marker (scored separately)

1. Find the cue ball (the detection whose colour class is `white`).
2. `Canny(60,160)` inside the table, then `HoughLinesP` for segments longer than
   `14 %` of the table width.
3. Keep segments with one endpoint within `2.2 ×` the cue radius of the cue ball
   centre; take the far endpoint of the highest-scoring segment
   (`length − distance to cue`).
4. That endpoint is the collision *candidate*.

This is a heuristic for a marker that is not an object; see the failure analysis
in `detector_report.md`.

## 4. Parameters

All tuned values live in the `PARAMS` dict at the top of
`tools/baseline_detector.py`, so a run is reproducible from the file alone.

| Key | Value | Meaning |
|---|---|---|
| `felt_hue_min/max` | 70 / 100 | felt hue band (OpenCV H, 0–179) |
| `felt_sat_min` | 40 | minimum saturation for felt |
| `felt_val_min` | 40 | minimum value for felt |
| `felt_min_area_frac` | 0.05 | felt must cover ≥ 5 % of the frame |
| `pocket_max_offset_frac` | 0.13 | max snap distance, as a fraction of the short side |
| `pocket_max_mean_grey` | 80 | a pocket must be darker than this |
| `ball_radius_scale` | 0.0148 | ball radius / table long side (measured on `valid`) |
| `ball_radius_tol_lo/hi` | 0.80 / 1.25 | radius search window |
| `hough_param1` | 110 | Canny high threshold inside Hough |
| `hough_param2` | 24 | accumulator threshold (higher = fewer circles) |
| `hough_min_dist_frac` | 0.45 | min centre distance, × diameter |
| `seg_sat_min` | 70 | saturation floor for the colour pass |
| `seg_circularity_min` | 0.62 | contour circularity floor |
| `merge_dist_frac` | 0.55 | NMS centre distance, × radius |
| `nms_iou` | 0.35 | NMS IoU |
| `line_min_len_frac` | 0.14 | min guideline length, × table width |
| `cue_match_radius_mult` | 2.2 | how close a segment must start to the cue ball |

**Tuning protocol:** every parameter was adjusted on `valid/` only. `test/` was
evaluated once, after the parameters were frozen, and is reported as-is.

## 5. Evaluation protocol

- Matching: greedy by descending detection area, IoU ≥ 0.50, one ground-truth
  box per detection.
- Metrics: precision, recall, F1, mean IoU of matched pairs, TP/FP/FN counts.
- Collision: a candidate is a hit when its centre falls inside the GT collision
  box expanded by half the box size; recall is reported over the images that
  actually contain a collision label, and candidates fired on unlabelled images
  are counted separately (they cannot be scored as true or false).
- Table and pockets: counts only, **no accuracy numbers** — there is no ground
  truth.

## 6. How to run

```bash
pip install -r tools/requirements.txt      # numpy, opencv-python-headless

# single frame -> structured JSON on stdout
python3 tools/baseline_detector.py --image test/<file>.jpg

# evaluate a split, writing the machine-readable report
python3 tools/baseline_detector.py --eval --split test \
    --out Documentation/Phase2/detector_metrics_test.json

# visual-only elements on 3 sample frames
python3 tools/baseline_detector.py --overlay 3 --split test \
    --out-dir Documentation/Phase2/overlays
```

Output per frame:

```json
{ "image": "...", "width": 1216, "height": 684,
  "table_bounds": [[x,y], ...4],
  "cushion_lines": [[[x1,y1],[x2,y2]], ...4],
  "pockets": [[x,y,r], ...6],
  "balls": [{"cx":418,"cy":549,"r":11,"colour_class":"white","source":"hough","confidence":0.6}, ...],
  "collision_candidate": [x, y] | null,
  "notes": ["pockets: 5/6 confirmed by a dark blob, 1 from table geometry only"] }
```

## 7. Deliberate non-goals

- No model training and no pretrained weights of any kind.
- No table / cushion / pocket accuracy numbers (no labels exist).
- No colour-class scoring (no labels exist).
- No connection to the game, no process access, no overlay, no trajectory
  prediction — those belong to later phases and to code that this module does
  not touch.
