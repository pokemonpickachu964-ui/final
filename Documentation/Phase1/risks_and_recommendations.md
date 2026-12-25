# Phase 1 — Risks & Recommendations

## 1. Summary judgement

The repository is a **Windows-only, memory-reading game assistant** with a well-developed physics/prediction engine, plus an **unrelated Roboflow ball-detection dataset**. There is no vision code and no connection between the two halves.

- **Dataset:** usable for ball detection. Not usable for table/cushion/pocket work.
- **Physics:** complete but memory-driven; not reusable for an image-based pipeline without an image→table coordinate mapping that does not exist.
- **Build:** not buildable in this environment (MSVC/DX9/Windows SDK only).
- **Safety/legality:** the existing application is an online-multiplayer cheat. This is the dominant risk for the whole project.

## 2. Risk register

### R1 — Legal / terms-of-service / anti-cheat risk (severity: critical)
`src/Memory.cpp` opens `aow_exe.exe` with `PROCESS_ALL_ACCESS`; `src/Offsets.h` hardcodes absolute addresses of live game structures; `main.cpp` runs an auto-play thread; `src/D2DOverlay/DirectOverlay.h` exposes **kernel-driver IOCTL codes** (`ctl_read`, `ctl_write`, `ctl_base`) for drawing. In combination this is a functional cheat for a live multiplayer game, which violates the game's terms of service and may attract anti-cheat and legal action.
- **Mitigation:** never build, run, ship, or connect any of this to the game. Later phases must stay strictly offline/image-based. Do not extend, port, or "modernise" the memory or overlay paths.

### R2 — Scope contamination from the existing overlay/menu (severity: high)
The repo already has `GUI.cpp` (DirectOverlay drawing) and `Menu.cpp` (ImGui window) — both wired to memory-driven data. Reusing either would re-import the cheat architecture.
- **Mitigation:** treat both as read-only reference. Any menu/detector built later must be a new module with no dependency on `Offsets.h`, `Memory.*`, `GlobalVars`, `Prediction.*`, `Ball(s)`, `GameManager`, `TableInfo`.

### R3 — Dataset/application disconnect (severity: medium)
The dataset has never been touched by the code. There is no data loader, no training config, no evaluation harness, no inference path, and no model file.
- **Mitigation:** build dataset tooling from scratch; do not assume any existing pipeline exists.

### R4 — Missing ground truth for table geometry (severity: high, for scope)
Confirmed absent: `table`, `cushion`, `rail`, `boundary`, `pocket`, `cue` labels. Ball and collision markers only.
- **Mitigation:** any table/cushion/pocket work is qualitatively-only. Do not report precision/recall for it, do not fabricate numbers, and do not expand scope into it without a new labelled dataset.

### R5 — Temporal near-duplicate leakage across splits (severity: medium)
All three splits draw from the same three source videos at frame granularity, so adjacent frames of the same shot appear in different splits. Augmentation grouping is clean, but temporal leakage is not.
- **Mitigation:** report metrics with this caveat, preferably per source video. Treat absolute numbers as optimistic ceilings, and do not tune on `test/`.

### R6 — `collision` class is sparse and semantically different (severity: medium)
785 rows (3.0%), ≤1 per frame, boxing a contact *point*. It is not an object and will not behave like one.
- **Mitigation:** evaluate and report separately from balls; never fold it into a single aggregate "mAP".

### R7 — 6 unannotated train images (severity: low)
All `THE-WORST…_mp4-0010/0011` variants. Likely skipped annotation, not genuinely empty frames.
- **Mitigation:** report as-is; do not delete or "fix". If used in training later, exclude or treat as negatives deliberately and document the choice.

### R8 — No build system usable off-Windows (severity: high, for verification)
`v143`/`v142`, `WindowsTargetPlatformVersion 10.0`, CppWinRT NuGet import, `d3d9.lib`, prebuilt `D2DOverlay.lib`, `WinMain`. Sandbox has `g++` only; no MSBuild/MSVC/Windows SDK.
- **Mitigation:** keep new logic in portable translation units that can be compiled with `g++` for syntax/logic verification, and clearly label anything DX9/ImGui-dependent as **unverified** — never claim a Windows build succeeded.

### R9 — Undocumented magic numbers in the physics (severity: medium, if ever reused)
`196.0`, `10.878`, `0.00145772594752187`, `0.804`, `2.5`, `3.800475`. No units, no derivation, no tests.
- **Mitigation:** record as-is (done in `physics_source_audit.md`); do not present them as calibrated constants; do not invent units for them.

### R10 — No tests, no CI, no licence for source (severity: medium)
Nothing verifies the physics or the app; the only licence notice (CC BY 4.0) applies to the dataset, not the code. Provenance/licensing of `D2DOverlay.lib` and the bundled ImGui copy is unstated.
- **Mitigation:** add tests only for new code; note the licensing gap before any redistribution.

### R11 — Offsets are self-declared stale (severity: low here, critical if reused)
`README.md` warns the offsets may be outdated. Any behaviour documented from them describes a specific past game build.
- **Mitigation:** out of scope; do not rely on them for anything.

## 3. Recommendations

1. **Hard boundary.** Treat `Offsets.h`, `Memory.*`, `Ball(s)`, `GameManager`, `TableInfo`, `GlobalVars`, `Prediction.*`, `GUI.*`, `Menu.*`, and `main.cpp` as read-only reference. Later phases add new modules only.
2. **Dataset first.** Add a reproducible, read-only validator with machine-readable output before any modelling, so label quality is a fixed, documented baseline.
3. **Ball detection is the only scorable task.** Build the smallest classical-CV or fine-tuned baseline that scores against `ball` boxes, and evaluate `collision` separately.
4. **Table/cushion/pockets are qualitative-only.** Allowed as visual overlay, never as metrics, absent new labels.
5. **Be explicit about the environment.** State which commands were actually run and which targets (DX9/ImGui/Windows) remain unverified.
6. **New menu needs a new interface.** No game object with `resume`/`restart`/`set_sound`/`set_music`/`in_progress` exists, and there is no config mechanism. Define the interface plus a stub, keep it out of the game/physics code, and document persistence decisions.
7. **Keep it offline.** No process access, no injection, no hooks, no input automation, no game connection in any future phase.

## 4. Go / no-go for Phase 2 (dataset validation + baseline detector)

**GO**, with these conditions:

- Ball detection may be scored against the 25 301 `ball` boxes; results carry the R5 leakage caveat.
- `collision` must be reported separately.
- Table/cushion/pocket detections must be presented as **visual-only** with **no metrics** (R4).
- All new code must be independent of the memory/overlay modules (R1, R2).
- Any Windows/DX9/ImGui target must be labelled **unverified**; only `g++`-compilable logic may be claimed to build (R8).
