# Project Status — Verified Baseline

Audit of the existing repository, with only executed results recorded.

- **Audited commit:** `e9630e6` — branch `arena/4bbe6c7c-final`, forked from `4640e7b` (`main`)
- **Audit date:** 2026-12-25
- **Working tree:** clean before the audit; the only change made by the audit is this file
- **Detector status:** frozen at `d3d254f` — this audit did not touch it
- **Detailed detector/dataset evidence:** `Documentation/PROJECT_SUMMARY.md` (single source of truth)

Environment used for every command below:

| Item | Value |
|---|---|
| OS | Linux 6.1.158 x86_64 (sandbox) |
| C++ | `g++ (Debian 12.2.0-14+deb12u1) 12.2.0` |
| Python | 3.11.2, numpy 2.4.6, opencv 5.1.0 |
| MSVC / MSBuild / dotnet / Wine / CMake / clang | **not available** |

---

## 1. Verified implemented features

| Area | Evidence (executed) | Result |
|---|---|---|
| Dataset validator (`tools/validate_dataset.py`) | `python3 tools/validate_dataset.py --json /tmp/audit_validation.json` | exit 0 — `PASS_WITH_WARNINGS`, **0 errors / 12 warnings** |
| Dataset inventory | same run | 1 451 images, 26 086 annotation rows (`ball` 25 301, `collision` 785); train 1 269 / valid 122 / test 60 |
| Validator warnings | same run | 6 × `blank_line`, 6 × `image_without_annotation` (the six unannotated train images, risk R7) |
| Python test suite (`tests/test_validate_dataset.py`) | `python3 -m unittest discover -s tests -p 'test_*.py'` | **35 tests, OK** |
| Frozen ball detector (`tools/baseline_detector.py`) | `--eval --split valid` / `--eval --split test`, output to `/tmp` | exit 0; reproduces the committed Phase 4 JSON **bit-for-bit** (`metrics` *and* `per_image`) |
| Detector headline (valid) | same run | P 0.8455 / R 0.5878 / F1 0.6935 (tp 1319, fp 241, fn 925) |
| Detector headline (test) | same run | P 0.8262 / R 0.5915 / F1 0.6894 (tp 637, fp 134, fn 440) |
| Menu module logic (`src/menu/`) | `g++ -std=c++17 -Wall -Wextra -Isrc/menu … tests/menu_state_test.cpp src/menu/{StubGameState,Settings,MenuLogic}.cpp` | compiles with **0 warnings**; **56 checks, 0 failures** |
| Menu UI translation unit (`src/menu/MainMenu.cpp`) | `g++ -std=c++17 -Wall -Wextra -fsyntax-only -Isrc/menu -Isrc/ImGui src/menu/MainMenu.cpp` | exit 0, no diagnostics — compiles against the repo's `imgui.h` |
| Python tooling | `python3 -m py_compile tools/*.py tests/*.py` | exit 0 |
| Documentation set | `git ls-tree` check of 38 referenced paths | all Phase 1–4 reports, metrics JSONs and 11 overlays present |

No code defects were found that block a reliable baseline, so **no source, build-file or test changes were made by this audit.**

## 2. Verified missing / not verified

- **Windows application build — never executed here.** The repository contains **no .NET project**; the only build unit is the MSVC C++ project `src/8 Ball Pool.vcxproj` (toolset v142/v143, Windows SDK 10.0) inside `8 Ball Pool.sln`. `msbuild`, `dotnet`, `cl` and Wine are absent, and a Linux compile of any Windows source stops immediately (e.g. `src/Memory.cpp` → `fatal error: Windows.h: No such file or directory`).
- **Menu runtime — unverified.** No ImGui/DX9/Win32 window has ever been created here. `src/menu/*.cpp` has **0 references** in the vcxproj, so the module is not part of the application build at all, only of the standalone test build.
- **Collision detection — non-functional.** 4/72 hits on `valid`, **0/38 on `test`**, measured only, never tuned.
- **Table surface / cushion / pocket geometry — visual-only.** No ground truth exists for them, so no accuracy figure is claimed.
- **Wooden (orange) skin — improved but not solved.** F1 0.544 → 0.672 on validation, 0.500 → 0.440 on test, on only 3 test frames / 69 balls.
- **Deliberately out of scope, not implemented:** screen capture, ball detection rendering, trajectory prediction, game integration, process access, memory reading, injection, hooks, input automation. (A transparent *desktop* overlay window now exists as a UI shell - see §8 - but it draws test visuals only.)
- **Reference application in `src/`** (memory/offsets/overlay/GUI) is untouched and remains reference-only.

## 3. Build and test matrix

| # | Command | Environment | Exit | Result |
|---|---|---|---|---|
| 1 | `msbuild "8 Ball Pool.sln" /p:Configuration=Release /p:Platform=x64` | sandbox | 127 | **command not found** — cannot build the app |
| 2 | `dotnet --info` | sandbox | 127 | **command not found**; no .NET project exists to build |
| 3 | `g++ … tests/menu_state_test.cpp src/menu/{StubGameState,Settings,MenuLogic}.cpp` | g++ 12.2 | 0 | 0 warnings; binary runs → `56 checks, 0 failures` |
| 4 | `g++ -fsyntax-only … src/menu/MainMenu.cpp` | g++ 12.2 | 0 | clean |
| 5 | `g++ -fsyntax-only -Isrc src/Memory.cpp` | g++ 12.2 | 1 | `Windows.h: No such file or directory` (recorded as the platform blocker, not a code defect) |
| 6 | `python3 -m py_compile tools/*.py tests/*.py` | Python 3.11 | 0 | clean |
| 7 | `python3 tools/validate_dataset.py --json /tmp/audit_validation.json` | Python 3.11 | 0 | `PASS_WITH_WARNINGS`, 0 errors / 12 warnings |
| 8 | `python3 -m unittest discover -s tests -p 'test_*.py'` | Python 3.11 | 0 | 35 tests, OK |
| 9 | `python3 tools/baseline_detector.py --eval --split valid --out /tmp/audit_valid.json` | Python 3.11 | 0 | 25.2 s; matches committed Phase 4 metrics exactly |
| 10 | `python3 tools/baseline_detector.py --eval --split test --out /tmp/audit_test.json` | Python 3.11 | 0 | 13.0 s; matches committed Phase 4 metrics exactly |

Notes:

- OpenCV **5.1.0** is installed while `tools/requirements.txt` asks for `>=4.8`; the frozen detector nevertheless reproduced the committed numbers exactly, so 5.x is verified in this environment.
- All audit runs wrote outside the repository (`/tmp`) or were read-only; `git status` was empty after the audit apart from this file.

## 4. Environment limitations and the exact Windows commands

The full application cannot be built or run in this sandbox: it needs Windows, MSVC, the Windows 10 SDK, DirectX 9 headers/libs and the prebuilt `src/D2DOverlay/D2DOverlay.lib`. **No claim is made that the Windows application builds or runs.**

To verify on Windows (Visual Studio 2022 with the **Desktop development with C++** workload and a Windows 10 SDK):

```bat
:: x64 Native Tools Command Prompt for VS 2022 (or Developer Command Prompt)
cd <repo>
msbuild "8 Ball Pool.sln" /t:Build /p:Configuration=Release /p:Platform=x64
```

- The solution exposes `Debug|Release` × `x64|x86`; `x86` maps to the project's `Win32` platform.
- Toolsets, verified per configuration in the project file: **v143** for `Debug|Win32` and `Debug|x64`; **v142** for `Release|x64` and `Release|Win32`. Install or retarget v142 if it is missing.
- Expected first-run risks (unverified, from repo inspection): stale offsets (the project's own notes say they need updating), prebuilt `D2DOverlay.lib` ABI/DX9 linkage, and any ImGui API drift.
- `src/menu/*.cpp` is **not** in the project file, so building the solution will not exercise the new menu; wiring it in is future work (§6).

### 4.1 Project-file findings (reported, not changed)

Read-only inspection of `src/8 Ball Pool.vcxproj` found the following. All are pre-existing, none could be verified on Linux, and **none were modified** — this file is outside the audit's change scope.

1. **Contradictory configuration metadata.** Two `ProjectConfiguration` entries declare the wrong platform element: `Release|x64` contains `<Platform>Win32</Platform>` and `Release|Win32` contains `<Platform>x64</Platform>`. `Debug|Win32` and `Debug|x64` are consistent. This may confuse Visual Studio/MSBuild project loading or the configuration manager on Windows and is the first thing to check if `Release|x64` misbehaves.
2. **Source lists are complete.** All 21 `ClCompile` entries and every referenced header/resource exist on disk; nothing is missing. `src/menu/` appears **0** times.
3. **Prebuilt overlay library.** `src/GUI.cpp` links it with `#pragma comment(lib, "D2DOverlay/D2DOverlay.lib")`; that file is a COFF archive whose single object reports machine type `0x8664` (**x64**), so it matches the `x64` configurations. `src/D2DOverlay.lib` is an identical-size duplicate. The separate root-level `D2DOVERLAY X86/D2DOverlay.lib` is a different, larger archive whose single member reports machine type `0`, so its architecture could not be confirmed here — relevant only if an `x86` build is attempted.
4. **Subsystem differs by configuration** (`Console` for `Debug|Win32`, `Release|Win32`, `Debug|x64`; `Windows` for `Release|x64`), so console output may only appear in some builds.

## 5. Known limitations carried forward

Unchanged from `Documentation/PROJECT_SUMMARY.md` §Known limitations: split leakage (all splits cut from the same three videos), only `ball` and `collision` labelled, collision detection non-functional, thin wooden-skin evidence (14 valid / 3 test frames), miniclip teal family at F1 ≈ 0.60, menu rendering unverified, no CI.

Reproducibility caveats that remain: the reverted **M4** numbers and the **`felt_min_fill`** numbers are not reproducible from committed artifacts (M4 existed only as untracked `/tmp` JSON; `felt_min_fill` survives only as prose). Do not quote them as measured artifacts.

## 6. Recommended next implementation phase

**Phase 5 — Windows build and menu runtime verification.** This is the largest unverified area and it needs no detector changes.

> Status note: the phase that actually ran (the WPF overlay shell, §8) did not cover this. The
> Windows build of `8 Ball Pool.sln` and the C++ menu runtime verification below are **still
> outstanding**; the WPF shell is a separate, additive deliverable.


1. Build `8 Ball Pool.sln` (`Release|x64`) on Windows and record warnings/errors verbatim.
2. Add `src/menu/*.cpp` to the project (or a second target) and stand up the menu behind the existing `GameState` interface with `StubGameState`, verifying: window renders, Resume/Restart toggle, sound/music toggles persist via `Settings`, version string from `Version.h`, clean quit.
3. Record what was actually executed, with screenshots/logs; keep the memory/offset/overlay modules read-only.

**Exit criteria:** solution builds on Windows; menu window observed and interacted with; results documented here and in `Phase2/menu_report.md`.

**Not started, and gated:** any detector change. `tools/baseline_detector.py` stays frozen at `d3d254f`; it may only be reopened if (a) a wooden-skin evaluation set of order tens of frames exists, or (b) a named failure mode is demonstrated on named frames with before/after numbers. Collecting that larger wooden set is the highest-value *data* task and the only legitimate route to reopening the wooden-skin question.

## 7. Reproducing this audit

```bash
python3 tools/validate_dataset.py --json /tmp/audit_validation.json
python3 -m unittest discover -s tests -p 'test_*.py'
g++ -std=c++17 -Wall -Wextra -Isrc/menu -o /tmp/menu_state_test \
    tests/menu_state_test.cpp src/menu/StubGameState.cpp src/menu/Settings.cpp \
    src/menu/MenuLogic.cpp && /tmp/menu_state_test
g++ -std=c++17 -Wall -Wextra -fsyntax-only -Isrc/menu -Isrc/ImGui src/menu/MainMenu.cpp
python3 tools/baseline_detector.py --eval --split valid --out /tmp/audit_valid.json
python3 tools/baseline_detector.py --eval --split test  --out /tmp/audit_test.json
git ls-remote --heads origin arena/4bbe6c7c-final   # head should equal local HEAD
```

---

## 8. Windows overlay shell (WPF) — implemented, not yet run

Added in this phase under `overlay/`, independent of the C++ project (which is untouched):

| Project | Purpose |
|---|---|
| `overlay/src/Overlay.Core` (`net10.0`) | DPI/coordinate maths, settings + JSON store, hotkey parsing, logging. No WPF, no Win32, no packages. |
| `overlay/src/Overlay.App` (`net10.0-windows`, WPF) | Borderless transparent always-on-top overlay window, movable control panel, Win32 interop (click-through, topmost, placement, RegisterHotKey), test drawing layer. |
| `overlay/tests/Overlay.Core.Tests` (`net10.0`) | Dependency-free console runner covering the coordinate/DPI, settings, hotkey and geometry logic. |
| `overlay/OverlayAssistant.sln` | Optional Visual Studio solution for the three projects. |

Implemented behaviour: start/stop and show/hide overlay; always-on-top toggle; position lock;
opacity slider (10-100%, clamped in settings); click-through toggle that leaves the control panel
interactive; configurable global hotkeys with per-action conflict/failure reporting; nudge buttons
that work while the overlay is click-through; PerMonitorV2 DPI manifest plus DPI/display-change
re-placement; window creation, hotkey and display-change errors written to
`%LOCALAPPDATA%\OverlayAssistant\logs\overlay.log` and surfaced in the panel.

### What was verified in this environment

Windows is unavailable here (no MSVC, no `dotnet`, no `mono`), so **the WPF project was not
compiled or launched**. Nothing about window behaviour is claimed. What *was* executed:

| Check | Result |
|---|---|
| XML well-formedness of every `.xaml`, `.csproj`, `.props`, `.manifest` (8 files) | pass |
| `.sln` project entries resolve; each project has Debug/Release configuration entries | pass |
| XAML `x:Class` ↔ code-behind class/namespace match; every `Click`/`Checked`/`ValueChanged`/`Unchecked` handler exists | pass |
| `ProjectReference` targets exist | pass |
| C# brace/paren/bracket balance, no tabs, no trailing whitespace (22 files) | pass |
| Python detector/validator suite (unchanged by this phase) | still green, 35 tests |

No C# compiler exists in this environment, so brace balance and structural checks are **not** a
substitute for a real build.

### Windows verification checklist (run on Windows; not done yet)

1. `dotnet build .\overlay\OverlayAssistant.sln -c Release` — expected to succeed; record warnings.
2. `dotnet run --project .\overlay\tests\Overlay.Core.Tests\Overlay.Core.Tests.csproj -c Release`
   — expect `RESULT: PASS`, exit code 0.
3. Launch the app; confirm the overlay covers the monitor, is transparent, and clicks pass through
   to the desktop while the control panel still responds.
4. Toggle: start/stop, show/hide, always-on-top (verify it stays above other windows and drops
   below when off), position lock (drag is refused), opacity slider, click-through off
   (overlay then accepts drags).
5. Hotkeys: `Ctrl+Alt+O` / `Ctrl+Alt+S`; then bind a shortcut already owned by another app and
   confirm the panel reports a conflict (Win32 1409) instead of failing silently.
6. DPI: change display scaling to 125%/150% and move the window between monitors with different
   scaling; confirm no clipping or offset drift, and that the log records the DPI change.
7. Resolution change / monitor hot-plug: confirm the overlay re-places itself.
8. Confirm `%LOCALAPPDATA%\OverlayAssistant\` contains settings + log, and that settings survive
   a restart.

### Recommended next phase

**Phase 6 — capture and render pipeline, behind the existing seams.** Add screen capture to
`Overlay.Core`/a new capture project, drive the existing `CalibrationSurface` element from real
frames, and keep detection out of scope. The overlay window, hotkeys, DPI handling and control
panel are already in place and should not need rework; the first task is still to complete the
Windows verification checklist above so the shell is proven before layering capture on it.

---

## 9. Phase 6 — screen capture and playable-boundary detection

Scope for this phase: **capture and table detection only**. No ball tracking, no physics, no shot
prediction, no gameplay input.

### Architecture (capture and detection are separate components)

```
GDI BitBlt + DIB section  ->  PNG frame            (App, Windows-only, UNVERIFIED)
        |                                            overlay/src/Overlay.App/Interop/GdiScreenCapture.cs
        v
tools/table_detection.py  ->  JSON payload         (single detection implementation, Python)
        |                    status / confidence / boundary / timestamps / diagnostics
        v
TableDetectorClient       ->  TableDetectionResult  (Overlay.Core, parses + validates the payload)
        |
        v
DetectionOverlayGeometry  ->  overlay DIP corners  (Overlay.Core, pure maths)
        |
        v
OverlayHost / DetectionSurface -> amber quad + caption (App; calibration layer hidden meanwhile)
```

The detector is **not** re-implemented in C#: the desktop shell builds a command line, reads the
JSON and validates it. `TableDetectionCoordinator` refuses to run detection at all when the capture
did not produce a frame, and the payload parser rejects a `not_found` payload that still carries
corners — so a broken detector cannot paint a boundary.

### Files added in this phase

| File | Role |
|---|---|
| `tools/table_detection.py` | Capture-free detector: colour models, gates, scoring, debug renderer, CLI (`--input/--json/--debug-png/--config/--min-confidence/--captured-at`), exit codes 0/2/3. Reuses the frozen detector's `teal_felt` / `orange_table` models and `order_quad` (read-only import; `tools/baseline_detector.py` untouched). |
| `tests/test_table_detection.py` | 38 tests: surface colours, lighting, scaling, perspective/rotation, negatives, invalid input, configuration, result contract, debug rendering, CLI integration. |
| `overlay/src/Overlay.Core/Detection/*` | `TableDetectionResult` + status vocabulary, `TableDetectionParser`, `TableDetectorOptions` (argument builder + validation), `ITableDetectorRunner` + `ProcessTableDetectorRunner`, `TableDetectorClient`, `TableDetectionCoordinator`, `DetectionOverlayGeometry`. |
| `overlay/src/Overlay.Core/Capture/*` | `ScreenCaptureRequest`/`ScreenCaptureOutcome`/`IScreenCaptureService`, `CaptureRegionResolver` (monitor/region validation, clipping, display-change detection). |
| `overlay/src/Overlay.App/Interop/GdiScreenCapture.cs` | GDI capture to PNG (BitBlt + 32-bit DIB + `PngBitmapEncoder`). **Unverified on Windows.** |
| `overlay/src/Overlay.App/Interop/MonitorInterop.cs` | `EnumDisplayMonitors` → monitor bounds, primary first. **Unverified on Windows.** |
| `overlay/src/Overlay.App/Services/TableDetectionService.cs` | Working directory, capture-frame housekeeping, default options, coordinator wiring. |
| `overlay/src/Overlay.App/Rendering/DetectionSurface.cs` | Draws the detected quad; renders nothing when there is no boundary. |
| `overlay/tests/Overlay.Core.Tests/{TableDetectionParsing,TableDetectorClient,CaptureRegionResolver,TableDetectionCoordinator,DetectionOverlayGeometry}Tests.cs`, `DetectionFakes.cs` | 5 new suites (never executed here — no .NET SDK). |
| `Overlay.App` / `Overlay.Core` edits | `NativeMethods` GDI/monitor P/Invokes, `AppPaths.FindDetectorScript`, `OverlayHost.ShowDetection/ClearDetection/OverlayBounds/OverlayDpiScale`, `OverlayWindow.ShowDetection/ClearDetection`, control-panel "Table detection" group (detect / clear / cancel + status text). |

### Detector behaviour, measured in this environment

Synthetic fixtures only: flat cloth polygon, 4 % darker rail, four corner pockets, Gaussian noise
σ = 3. Confidence = 0.28·fill + 0.25·edge support + 0.19·area + 0.16·aspect + 0.12·uniformity,
with hard gates (fill ≥ 0.55, edge support ≥ 0.15, interior uniformity ≥ 0.45, aspect 1.15–3.0,
area 5–98 % of the frame) applied before the score. Default `min_confidence` = 0.45.

| Case (640×480) | Status | Confidence | Max corner error |
|---|---|---|---|
| Teal cloth | found | 0.872 | 3.2 px |
| Bright green cloth | found | 0.867 | 0.0 px |
| Wooden / orange table | found | 0.868 | 0.0 px |
| Blue cloth | found | 0.889 | 3.4 px |
| Red cloth | found | 0.876 | 0.0 px |
| Purple cloth | found | 0.873 | 0.0 px |
| Lighting ×0.45 / ×0.8 / ×1.6 (teal) | found | 0.864 / 0.871 / 0.836 | 0.0 / 6.2 / 1.0 px |
| 320×180 / 1920×1080 (teal) | found | 0.921 / 0.907 | 3.1 / 0.0 px |
| Perspective trapezoid | found | 0.848 | 5.7 px |
| Rotated 10° | found | 0.890 | 2.0 px |
| Random noise | **not_found** | 0.436 (informational) | — |
| Flat mid-grey / flat dark / grey cloth | **not_found** | 0.000 | — |
| Cloth patch below the area floor | **not_found** | 0.000 | — |
| Desktop-style UI mock | **not_found** | 0.000 | — |

Executed commands and results:

| Check | Command | Result |
|---|---|---|
| New detector tests | `python3 -m unittest tests.test_table_detection -v` | **38 tests, OK** |
| Whole Python suite | `python3 -m unittest discover -s tests -p 'test_*.py'` | **73 tests, OK** (35 pre-existing + 38 new) |
| CLI, found frame (purple, 640×480) | `python3 tools/table_detection.py --input frame.png --json out.json --debug-png debug.png --captured-at 2026-12-25T10:00:00.000+00:00` | exit **0**, `found`, confidence 0.908, 4 corners, `captured_at` echoed, debug PNG written |
| CLI, no table | same, white UI-style frame | exit **2**, `not_found` |
| CLI, unreadable input | `--input missing.png` | exit **3**, `invalid_input` |
| C++ menu regression | `g++ … tests/menu_state_test.cpp …  && /tmp/menu_state_test` | **56 checks, 0 failures** |
| C# static review (no SDK here) | custom checker over `overlay/` | 42 `.cs`, 3 `.xaml`, 3 `.csproj`, 1 `.sln`, 77 types, 11 test suites wired; XML parses, XAML handlers exist, namespaces/usings resolve, brace/paren balance, own-type members resolve — **OK** |

### Supported conditions (what the tests actually show)

- Surface colours: teal, bright green, wooden/orange, blue, red, purple (saturated cloth).
- Frame sizes 320×180 … 1920×1080 at 100 % scale; frame must be ≥ 64 px per side.
- Brightness 0.45× … 1.6× of the fixture colour, plus a horizontal 0.65–1.15 gradient.
- Axis-aligned, rotated (10°) and perspective (trapezoid) tables.
- Cloth filling 5–98 % of the frame.

### Known limitations

- **No real screenshots or in-game frames were tested.** Every number above is synthetic; nothing
  is claimed about 8 Ball Pool's actual table, HUD, cue-ball overlay or background.
- Only saturated cloth colours are supported. Grey, white, beige, black and desaturated cloth is
  reported as `not_found` by design (no colour model matches it).
- A rail whose hue falls inside a cloth model's range widens the mask slightly (blue cloth over a
  brown rail: 3.4 px corner error instead of 0 px).
- Strong perspective is the weakest case: 5.7 px corner error at 640 px width, ~0.9 % of width.
- Occlusion (balls racked on the cushion, cue overlay, HUD banners over the cloth) is not handled.
- The overlay currently captures the **primary monitor only**; monitor selection and an explicit
  region exist in the API (`ScreenCaptureRequest.ForMonitor/ForRegion`) but have no UI yet.
- Detection needs Python + numpy + opencv at runtime; the shell reports a configuration error
  instead of a detection when the interpreter or script is missing.

### Windows behaviour that remains unverified

Everything in `overlay/src/Overlay.App` added here is **unverified**: GDI capture, the DIB section
and PNG encoding, monitor enumeration/ordering, physical-pixel coordinates on mixed-DPI setups,
process creation/killing of the detector, cancellation timing, and the amber detection overlay.
No `dotnet`/MSVC exists in this environment, so the C# was only statically reviewed.

### Windows verification checklist for this phase

1. `dotnet build .\overlay\OverlayAssistant.sln -c Release` — expect success; record warnings.
2. `dotnet run --project .\overlay\tests\Overlay.Core.Tests\Overlay.Core.Tests.csproj -c Release`
   — expect `RESULT: PASS` (11 suites) and exit code 0.
3. `python -m pip install numpy opencv-python`, then
   `python tools\table_detection.py --input <any png> --json out.json` — expect exit 0/2 (never a
   traceback) and a JSON file.
4. Launch the app, click **Capture & detect** with a pool table (or the painted fixture) visible.
   Expect: amber quad on the table, caption with confidence, calibration visuals hidden, a frame and
   a `*.debug.png` under `%LOCALAPPDATA%\OverlayAssistant\captures\`.
5. Repeat with a desktop with no table: expect **not found** text, no quad, and the calibration layer
   back after **Clear detection**.
6. Kill/rename `python` or the script and repeat: expect a *processing/configuration error* message,
   never "not found" and never a drawn boundary.
7. Press **Cancel** during a capture and during a detection; confirm the overlay ends up with no quad.
8. 125 % / 150 % DPI and a secondary monitor: confirm the drawn quad still lands on the table
   (this exercises `DetectionOverlayGeometry` against real coordinates).
9. Change the resolution while a detection is displayed; confirm no crash and a fresh capture uses
   the new bounds.

### Recommended next phase

First run the Windows checklist above — capture, monitor enumeration and the overlay projection are
the parts that cannot be proven here. Then extend detection (HUD-aware region selection, cushion
occlusion, real-frame tuning) before any ball tracking, physics or shot prediction.
