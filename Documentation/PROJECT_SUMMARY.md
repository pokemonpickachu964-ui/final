# Project Summary — 8 Ball Pool Vision Assistant

Single source of truth for phase status. Detailed evidence lives in the
per-phase reports referenced at the bottom; this file does not restate their
numbers beyond the headline figures.

- **Repository:** `pokemonpickachu964-ui/final`
- **Branch:** `arena/4bbe6c7c-final`
- **Scope of the work added in these phases:** offline, image-based only. The
  new code (`tools/`, `src/menu/`) and its tests and docs contain no game
  connection, no process access, no memory reading, no overlay and no input
  automation.
- **Classical computer vision only:** no training, no downloaded weights.

This boundary applies to the **new code and to the menu scope**, not to the
repository as a whole: `src/` already contains memory-reading and
offset-driven code (`src/Memory.cpp`, `src/Offsets.h`, `src/GameManager.cpp`)
that predates this work. That application is **reference material only** — it
is never built, run, extended, or connected to a game, and none of the new code
includes or calls it.

---

## Phase status

| Phase | Title | Status |
|---|---|---|
| 1 | Repository & dataset audit | ✅ Complete |
| 2 | Dataset validation + baseline detector + main menu | ✅ Complete |
| 3 | Ghost-ball fix, precision work, second-skin generalisation | ✅ Complete |
| 4 | Wooden-skin HUD rejection | ✅ Complete — **final detector phase** |

### Detector work is closed

**Phase 4 is the final detector phase.** The detector under
`tools/baseline_detector.py` was last changed in commit `d3d254f` (Phase 4) and
is frozen there; `e8f8c68` is the Phase 4 docs/metrics commit and carries no
code change (`git diff e8f8c68..HEAD -- tools/` is empty).

No further detector changes are to be made *unless* one of these two conditions
is met:

1. **A larger wooden-skin evaluation set exists.** The current wooden-skin `test`
   evidence is 3 frames (69 balls), which cannot distinguish a real effect from
   variance. A usable set (order tens of frames) would justify reopening.
2. **A specific, measurable failure is demonstrated** — a named failure mode, on
   named frames, with a before/after measurement under the existing harness.

Neither condition is currently met. Reopening on intuition, or re-tuning
thresholds that already work on the teal skin, is out of bounds.

---

## Where the detector stands (frozen)

Ball detection, IoU ≥ 0.50, same harness across all phases:

| Model | Split | Precision | Recall | F1 |
|---|---|---|---|---|
| M0 Phase 2 baseline | valid | 0.734 | 0.560 | 0.635 |
| M1 Phase 3 ghost fix | valid | 0.844 | 0.527 | 0.649 |
| M2 Phase 3 final | valid | 0.767 | 0.600 | 0.673 |
| **M3 Phase 4 final** | valid | **0.846** | 0.588 | **0.694** |
| M0 Phase 2 baseline | test | 0.748 | 0.592 | 0.660 |
| M1 Phase 3 ghost fix | test | 0.831 | 0.571 | 0.677 |
| M2 Phase 3 final | test | 0.807 | 0.602 | 0.689 |
| **M3 Phase 4 final** | test | **0.826** | 0.592 | **0.689** |

Collision detection is **measured only and remains non-functional**. Hits on
`valid` progressed 2/72 (M0) → 2/72 (M1) → 3/72 (M2) → **4/72 (M3)**, and stayed
**0/38 on `test`** in every configuration — those `valid` changes are side
effects of the table-region work, not collision improvements. The collision code
itself was never tuned, and this should not be quoted as a working capability.

Table surface, cushion lines and pocket centres are **visual-only** — the
dataset has no labels for them, so no accuracy figure exists or is claimed.

---

## Wooden-skin HUD rejection — status: improved, not solved

The Phase 4 change (width-trimmed HUD band, applied only to the `orange_table`
felt model) is reported as follows, and must be described this way anywhere it
appears:

| Statement | Evidence |
|---|---|
| **Improved on validation** | wooden-family F1 0.544 → 0.672; precision 0.462 → 0.855 (14 frames) |
| **Regressed on test** | wooden-family F1 0.500 → 0.440; recall 0.478 → 0.319 (precision 0.524 → 0.710) |
| **Under-evidenced** | the test wooden family is **3 frames / 69 balls**; a single detection shifts precision ~2.2 points and recall ~1.4 points |
| **Not solved** | caption glyphs, rail ornamentation and one dead wooden frame still fail; edge-adjacent balls are lost |

Aggregate `test` F1 was unchanged (0.689 → 0.689) at higher precision
(0.807 → 0.826). Teal metrics are **identical** to Phase 3 — the change is
model-gated and cannot touch teal.

### Documented losses and reverted experiments (preserved deliberately)

- **Cushion-adjacent recall loss.** With the corrected (tighter) wooden quad, the
  ball search region's blanket `1.2 ×` ball-radius erosion now clips balls
  resting on a cushion. Measured on test wooden frame #3: detections 26 → 10,
  TP 15 → 10, FP 11 → 0 — i.e. 11 false positives removed for 5 true positives.
  This is an accepted, documented consequence of the fix, not an oversight.
- **M4 reverted (pocket-aware search region).** Replacing the erosion with the
  table polygon minus pocket discs was implemented, measured and reverted:

  | Run | valid P | valid R | valid F1 | test P | test R | test F1 | wooden F1 (valid) |
  |---|---|---|---|---|---|---|---|
  | M3 (adopted) | 0.846 | 0.588 | 0.694 | 0.826 | 0.592 | 0.689 | 0.672 |
  | M4 (reverted) | 0.682 | 0.620 | 0.650 | 0.714 | 0.642 | 0.676 | 0.463 |

  It bought recall but lost far more precision on both skins and perturbed teal.
  **Do not retry it without new evidence.**
  *Not reproducible from committed artifacts:* the M4 run was reverted before
  any metrics file was added, so no M4 JSON is tracked (`git ls-files` has none).
  Its figures come from untracked `/tmp/m4_{valid,test}.json`, which are
  ephemeral; they were verified once but cannot be re-derived from the repository
  without re-applying the reverted patch.
- **`felt_min_fill` gate (reverted in Phase 3).** Also reverted on measurement
  and **not retried** in Phase 4 — no new evidence justified it.
  *Not reproducible from committed artifacts:* the figures (test F1 0.689 →
  0.654, table coverage 59/60 → 53/60) survive only as prose in
  `Phase3/ghost_ball_report.md`, which is a prose-only record; no metrics
  JSON from that experiment is tracked.

---

## Known limitations (standing)

1. **Dataset leakage.** All three splits are cut at frame granularity from the
   same three source videos, so metrics are optimistic for unseen footage. This
   is inherent to the shipped split and was never "fixed".
2. **Only two classes are labelled** (`ball`, `collision`). No table, cushion,
   boundary, pocket or cue labels exist.
3. **Collision detection does not work** (0/38 test) and is out of scope to
   improve in the current phase plan.
4. **Wooden-skin evidence is thin** (14 valid / 3 test frames).
5. **Teal weakness unchanged:** the miniclip family sits at F1 ≈ 0.60, dominated
   by a dense rack with small, touching balls.
6. **Menu rendering is unverified.** The ImGui/DX9 target was never built or run
   here (no MSVC, no Windows SDK). Only the ImGui-free logic is tested.

---

## Validation commands and their last known results

```bash
python3 tools/validate_dataset.py                    # exit 0 — 0 errors, 12 warnings
python3 -m unittest discover -s tests -p 'test_*.py' # 35 tests, OK
g++ -std=c++17 -Wall -Wextra -Isrc/menu -o /tmp/menu_state_test \
    tests/menu_state_test.cpp src/menu/StubGameState.cpp \
    src/menu/Settings.cpp src/menu/MenuLogic.cpp && /tmp/menu_state_test
                                                     # 56 checks, 0 failures
g++ -std=c++17 -Wall -Wextra -fsyntax-only -Isrc/menu -Isrc/ImGui \
    src/menu/MainMenu.cpp                            # compiles against imgui.h 1.88

python3 tools/baseline_detector.py --eval --split valid \
    --out Documentation/Phase4/metrics_valid.json
python3 tools/baseline_detector.py --eval --split test \
    --out Documentation/Phase4/metrics_test.json
```

---

## Reports

| Phase | Report | Machine-readable |
|---|---|---|
| 1 | `Phase1/repository_inventory.md`, `dataset_audit.md`, `physics_source_audit.md`, `risks_and_recommendations.md` | — |
| 2 | `Phase2/dataset_validation.md`, `baseline_detector.md`, `detector_report.md`, `menu_report.md` | `Phase2/dataset_validation.json`, `Phase2/detector_metrics_{valid,test}.json` |
| 3 | `Phase3/ghost_ball_report.md` | `Phase3/metrics_{valid,test}.json`, `metrics_{valid,test}_ghostonly.json` |
| 4 | `Phase4/hud_rejection_report.md` | `Phase4/metrics_{valid,test}.json` |

Overlays for the same sample frames are kept per phase under
`Phase2/overlays`, `Phase3/overlays`, `Phase4/overlays`.
