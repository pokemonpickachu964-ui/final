# Project Status — Verified Baseline

Audit of the existing repository, with only executed results recorded.

- **Audited commit:** `e9630e6` — branch `arena/4bbe6c7c-final`, forked from `4640e7b` (`main`)
- **Audit date:** 2026-12-25
- **Working tree:** clean before the audit; the only change made by the audit is this file
- **Detector status:** frozen at `d3d254f` — this audit did not touch it
- **Latest phase:** §15 (Phase 11 — closed as blocked on external data; intake tooling and baseline verified, replay stage now under test); §11 lists the next steps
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

---

## 10. Phase 7 — ball detection and multi-frame tracking

Scope for this phase: **ball detection and tracking only**. No physics, no trajectory prediction,
no shot advice, no gameplay controls, no game memory access, no injection, no input automation.

### Architecture (detection, tracking and rendering are separate components)

```
GDI capture -> PNG frame                      (App, Windows-only, UNVERIFIED)
        |
        v
tools/ball_detection.py  ->  per-frame JSON    (reuses tools/table_detection.py for the region)
        |                     status / balls[] / boundary / table_confidence / diagnostics
        v
BallDetectorClient       ->  BallDetectionResult        (Overlay.Core/Tracking, validated payload)
        |
        v
TrackingSession          ->  append-only payload list   (Overlay.Core/Tracking, pure logic)
        |
        v
tools/ball_tracking.py   ->  tracker JSON (final block)(single association implementation, Python)
        |
        v
BallTrackingResult       ->  tracks + ids + states      (Overlay.Core/Tracking, validated payload)
        |
        v
TrackingOverlayGeometry  ->  overlay DIP circles        (Overlay.Core, pure maths)
        |
        v
OverlayHost / TrackingSurface -> mint circles + "#id" chips + region outline (App)
```

Detection and tracking are two Python modules with no import edge between them
(`ball_tracking.py` reads payloads, never pixels), and the C# side has one client and one parser for
each. Nothing is re-implemented in C#: the shell builds command lines, validates payloads, sequences
the steps and draws.

The playable-region restriction lives in the detector: `tools/ball_detection.py` calls
`tools/table_detection.py` and rejects any candidate outside the detected cloth quad plus a
`cushion_margin_frac` margin. When the table is not found it returns `no_table` (exit 4) instead of
guessing, and the tracker turns that into `detection_failed` — never "no balls".

### Files added in this phase

| File | Role |
|---|---|
| `tools/ball_detection.py` | Per-frame detector: 4-cue candidate union (Hough / saturated / bright / dark), distance-transform peeling for touching balls, cloth-like suppression, weighted scoring (shape .28, size .22, contrast .24, colour .14, agreement .12), merge + NMS, `max_balls` cap, debug renderer, CLI (`--input/--json/--debug-png/--config/--min-confidence/--max-balls/--captured-at`), exit codes 0/2/4/3. Statuses `balls_found/no_balls/no_table/invalid_input/processing_error`. Reuses `tools/table_detection.py` (read-only) for the region. |
| `tools/ball_tracking.py` | Tracker: `TrackerConfig`, `Observation`, `BallTrack`, `TrackingResult`, greedy nearest-neighbour association on a constant-velocity prediction with a radius-scaled gate, optional capture-region-shift search, tentative/active/lost lifecycle, `track_detections`/`track_frames`, CLI (`--detections/--frames/--json/--config/--min-hits/--quiet`), exit codes 0/2/3. Statuses `tracked/no_tracks/detection_failed/invalid_input`. |
| `tests/ball_scene.py` | Shared deterministic synthetic fixtures: `render_pool_frame(...)` → `(image, truth)` (cloth, rail, pockets, highlight, noise, seed), `rack_centres`, `nearest_error`, `BALL_COLOURS`. |
| `tests/test_ball_detection.py` | 38 tests: every colour family alone, lighting 0.6–1.4×, sizes 320/640/1920, touching balls / rack / rail-region exclusion / `max_balls`, negatives (empty table, desktop-style UI, noise, injected processing error), input validation + exit codes, config round-trip, table-result reuse, payload contract, debug renderer, CLI subprocess cases. |
| `tests/test_ball_tracking.py` | 35 tests: lifecycle (tentative→active, occlusion, lost, removal, id reuse ban), association (crossing balls, gate, radius mismatch), region shift (auto, supplied, disabled, not invented), failure handling (detector failures keep ids unaged; unreadable payloads refused), result contract, batch replay, real detector+tracker integration over moving/missing frames, CLI exit codes. |
| `overlay/src/Overlay.Core/Tracking/*` | `BallDetectionResult` + status vocabulary, `BallDetectionParser`, `BallDetectorOptions`, `IBallDetectorClient`/`BallDetectorClient`, `BallTrackingResult` + `TrackedBall` + states, `BallTrackingParser`, `BallTrackerOptions`, `IBallTrackerClient`/`BallTrackerClient`, `TrackingSession`, `BallTrackingCoordinator` + `BallTrackingUpdate`, `TrackingOverlayGeometry` + `OverlayBall`, `PayloadNotes`. |
| `overlay/src/Overlay.App/Rendering/TrackingSurface.cs` | Draws tracked balls (mint solid = active, dim dashed = tentative, grey dashed = lost), `#id` chips, and the playable-region outline; renders nothing when the tracker did not produce tracks. |
| `overlay/src/Overlay.App/Services/BallTrackingService.cs` | Working directories (`%LOCALAPPDATA%\OverlayAssistant\tracking\{frames,payloads}`), frame pruning, default options, coordinator wiring. |
| `overlay/tests/Overlay.Core.Tests/{BallDetectionParsing,BallDetectorClient,BallTrackerClient,BallTrackingCoordinator,TrackingOverlayGeometry}Tests.cs`, `TrackingFakes.cs` | 5 new suites (never executed here — no .NET SDK). |
| `overlay/tools/check_static.py` | The static checker used in this sandbox (brace/paren balance, namespaces, member usage, XAML handlers, harness wiring). Not a compiler. |
| `Overlay.App` / `Overlay.Core` edits | `AppPaths.FindToolScript/FindBallDetectorScript/FindBallTrackerScript/Tracking*Directory`, `OverlayHost.ShowTracking/ClearTracking/HasTracking/TrackingChanged/SetTrackLabelsVisible`, `OverlayWindow.ShowTracking/ClearTracking/HasTrackedBalls` + tracking layer + calibration-visibility rule, control-panel "Ball detection & tracking" group (track one frame / continuous tracking / clear balls / show track IDs / status + id list), `App.xaml.cs` wiring. |

### Detector behaviour, measured in this environment

640×480 synthetic fixtures, balls r ≈ 8 px, `min_confidence` 0.35, `max_balls` 16.

| Case | Result |
|---|---|
| 5 separated balls, cloth teal / blue / wooden / purple / green, light 0.6–1.4× | **5/5 found** in every combination |
| 5 separated balls on red cloth | 5/5 at 0.6–1.2×, **4/5 at 1.4×** |
| 5 touching balls (pair contact) | 5/5 (peeling splits the contact) |
| Two touching balls | 2/2 |
| Single ball | 1/1 |
| 15-ball rack | **16 found** (one over-count; documented, tests accept 13–17) |
| Empty table (cloth, no balls) | `no_balls`, exit 2 |
| Desktop-style UI mock | `no_table`, exit 4 |
| Random noise | `no_table`, exit 4 |
| `None` / 1-channel grey / 32×32 image | `invalid_input`, exit 3 |
| Injected detector exception | `processing_error`, exit 3 |

Detector defaults (all configurable via `--config`): `radius_scale 0.0148`,
`radius_tol_lo/hi 0.70/1.35`, `min/max_radius_px 3/90`, `cushion_margin_frac 0.35`, `hough_dp 1.2`,
`hough_param1 110`, `hough_param2 22`, `hough_min_dist_frac 0.9`, `hough_confidence 0.55`,
`segmentation_sat_min 70`, `segmentation_val_min 40`, `bright_val_min 195`, `bright_sat_max 70`,
`dark_val_delta 55`, `circularity_min 0.60`, `area_fill_lo/hi 0.45/1.60`, `min_contrast 12`,
`ghost_contrast_max 14`, `ghost_value_max 130`, `colour_distance_min 22`, `felt_val_tolerance 28`,
`cloth_like_distance 26.0`, `peel_enabled`, `peel_min_area_factor 1.4`, `peel_dedupe_frac 1.1`,
`merge_distance_frac 0.60`, `merge_iou 0.35`, `min_confidence 0.35`, `max_balls 16`.

### Tracker behaviour, measured in this environment

Defaults: `gate_radius_mult 2.5`, `min/max_gate_px 12/200`, `radius_ratio_max 2.2`,
`min_hits_active 3`, `max_misses_tentative 1`, `max_misses_before_lost 2`, `max_misses_lost 8`,
`velocity_smoothing 0.4`, `confidence_smoothing 0.6`, `enable_region_shift`,
`region_shift_search_px 80.0`, `region_shift_min_px 2.0`, `min_confidence 0.0`.

| Case | Observed |
|---|---|
| One ball, 8 frames | one id, tentative → active at the third hit |
| Missing in frames 4–5, back in 6 | same id, state stays `active` with `misses` 1 → 2, recovered with `misses` 0 |
| `processing_error` payload mid-sequence | `detection_failed`, tracks not aged (`hits`/`misses` unchanged), resumes on the next good frame |
| Balls crossing | ids never swap |
| One-frame 40 × 18 px capture-region jump | re-associated automatically (2 matched, 0 new) with `region_shift (40, 18)` |
| Two-frame occlusion after confirmation | same id, `observed = false`, predicted centre |
| Lost budget exceeded | `lost` after 3 misses, removed after 9, then `no_tracks` |
| Ball replaced far away | new tentative id; no bogus global shift invented |

### Executed commands and results

| Check | Command | Result |
|---|---|---|
| Detector tests | `python3 -m unittest tests.test_ball_detection` | **38 tests, OK** |
| Tracker tests | `python3 -m unittest tests.test_ball_tracking` | **35 tests, OK** |
| Whole Python suite | `python3 -m unittest discover -s tests -p 'test_*.py'` | **146 tests, OK** (73 Phase 6 + 73 new) |
| End-to-end CLI chain | 4 synthetic frames → `ball_detection.py --input f --json d --quiet --captured-at … --debug-png …` ×4, then `ball_tracking.py --detections d0…d3 --json tracks.json --quiet` | detection exit 0 ×4; tracker exit **0**, `tracked`, ids **1, 2** both `active` |
| Prefix replay (used by the shell) | tracker re-run with 1, 2, 3 and 4 payloads | ids `[1,2]` in every run — replaying a prefix is deterministic, so ids stay stable across polls |
| Failure payload replay | tracker given 3 good payloads + one `processing_error` payload | exit **3**, `detection_failed`, ids kept with `misses 0`, reason `detection reported 'processing_error'; tracks are kept unverified` |
| Detector CLI negatives | empty table / noise frame | exit **2** `no_balls` / exit **4** `no_table` |
| C++ menu regression | `g++ … tests/menu_state_test.cpp … && /tmp/menu_state_test` | **56 checks, 0 failures** |
| C# static review (no SDK here) | `python3 tools/check_static.py` from `overlay/` | 62 `.cs`, 3 `.xaml`, 109 types, 16 test suites wired; XML parses, XAML handlers exist, namespaces/usings resolve, brace/paren balance, own-type members resolve — **OK** |

The static check is **not** a build: no `dotnet`/MSBuild compiler exists in this sandbox, so the
C# has never been compiled, let alone run.

### Supported conditions (what the tests actually show)

- Colour families: white, black, yellow, orange, red, green, blue, purple, brown (each tested as the
  only ball colour on the table, and mixed).
- Brightness 0.6×–1.4× of the fixture colours, on six cloth colours.
- Frame sizes 320×180, 640×480 and 1920×1080 with the radius scaled by the frame.
- Touching balls via distance-transform peeling; rack layouts of 13–17 detected objects.
- 1–12 tracked balls over sequences with 0–2 missing frames and up to 40 px capture-region jumps.

### Known limitations

- **No real 8 Ball Pool frames were ever tested.** Every number above comes from synthetic fixtures;
  nothing is claimed about the real game's balls, cloth, HUD, cue overlay or lighting.
- **No ball-number recognition.** The detector reports a colour family only
  (`classification = "colour_family_only"`); the app must not be read as identifying "the 8 ball".
  Solid/stripe is not distinguished either.
- Overlapping balls are separated by peeling only while their centres are resolvable; a full cue-ball
  occluded by another ball is reported as one blob or not at all. Occlusion by the cue stick, HUD or
  a hand is out of scope.
- The rack case over-counts by one (16 for 15 balls); the tests assert 13–17 rather than an exact
  count, so this is a known, bounded failure rather than a passing claim of 15/15.
- Red balls on strongly lit red cloth drop to 4/5 detections at 1.4× brightness.
- Shadowed or split-lit balls may fail the shape/contrast gates; glossy highlights are handled only
  by the size prior.
- Tracking uses greedy association with a constant-velocity prediction: it is not a Kalman filter, so
  a ball that changes direction abruptly can be re-acquired as a new id after the miss budget.
- Region-shift compensation is a global translation search (≤ 80 px); rotation, perspective change
  or a zoom of the capture region is not modelled.
- The tracker is stateless per invocation, so the shell replays the whole payload prefix each frame
  (linear cost, capped at 120 payloads). Reaching the cap restarts the session and **ids restart
  at 1**, which the panel and the log report explicitly.
- The app captures the **primary monitor only** and tracks at most ~3 frames/s (300 ms
  `DispatcherTimer` — the two Python processes dominate the cost).
- Detection and tracking need Python + numpy + opencv at runtime; the shell reports a configuration
  error instead of a detection when the interpreter or a script is missing.
- `no_table`, `invalid_input` and `processing_error` are never shown as "no balls": they keep the
  previous ids on screen and are labelled as failures.

### Windows behaviour that remains unverified

Everything Windows-only added here is unverified: GDI capture driving a capture→detect→track loop,
the 300 ms `DispatcherTimer` cadence under a real desktop, two child-process spawns per frame,
process kill/cancellation timing, the mint tracking layer's rendering and its Z-order against the
amber detection layer, mixed-DPI projection of circles, and the control-panel timer/handler wiring.
No `dotnet`, MSBuild or C# compiler exists in this environment, so the .NET code was only statically
reviewed.

### Windows verification checklist for this phase

1. `dotnet build .\overlay\OverlayAssistant.sln -c Release` — expect success; record warnings.
2. `dotnet run --project .\overlay\tests\Overlay.Core.Tests\Overlay.Core.Tests.csproj -c Release`
   — expect `RESULT: PASS` (16 suites) and exit code 0.
3. `python -m pip install numpy opencv-python`; then
   `python -m unittest tests.test_ball_detection tests.test_ball_tracking -v` — expect 73 tests OK.
4. `python tools\ball_detection.py --input <png> --json out.json --debug-png debug.png` — expect exit
   0/2/4 and a JSON file; inspect the debug PNG for false positives/negatives.
5. Launch the app with a pool table on the primary monitor and click **Track one frame**: expect mint
   circles with `#id` chips inside the region outline, a status line naming the counts, and an
   unconfirmed track labelled `tentative`.
6. Click **Start continuous tracking** for ~20 frames: confirm ids stay stable, then cover one ball
   with a finger for a moment — the id should switch to `lost` and come back with the same number.
7. Click **Clear balls**: expect every circle and the region outline to disappear and the calibration
   layer to return; confirm the log records the session reset (ids restart at 1).
8. Uncheck **Show track IDs**: chips disappear, circles stay.
9. Break the pipeline (`OVERLAY_DETECTOR_PYTHON=missing-python`) and track a frame: expect a
   configuration/processing failure message, **no** "no balls" text and no new circles.
10. With a desktop and no table visible: expect `no table region`, the previous ids still shown (or
    nothing, if nothing was tracked yet) and no invented circles.
11. Repeat at 125 % / 150 % DPI and on a secondary monitor: circles must sit on the real balls.

### Recommended next phase

Run the Windows checklist above first — the capture→detect→track loop, the timer cadence and the
projection are exactly what cannot be proven here. Then, before any physics: collect a set of real
frames (tens of frames, several tables and skins) and re-tune the detector against them; only after
that would motion/physics modelling (positions + velocities across frames, which the tracker already
exposes) be meaningful. Ordered next steps and their prerequisites are listed in §11.

---

## 11. Ordered next steps (open, unchanged by Phases 8–11)

| # | Step | Why | Prerequisite |
|---|---|---|---|
| 1 | Execute the Windows checklists in §9 and §10 | Capture, the child-process pipeline, the timer cadence and the overlay projection are the only parts that have never run | A Windows machine with the .NET 10 SDK and Python + numpy + opencv |
| 2 | Collect real frames and re-tune the detector on them | Every detection number in this document is synthetic; false-positive/false-negative behaviour on the real HUD, cloth and cue overlay is unknown | Step 1 (to capture frames from the app) or any screen recorder |
| 3 | Ball-number/identity recognition, if it is ever wanted | Colour family only today; the app deliberately does not claim numbers | A labelled real-frame dataset |
| 4 | Motion/physics modelling (velocity, collisions, trajectory preview) | The tracker already exposes per-track velocity and a stable id per ball, which is the input such a model needs | Steps 1–2; real-frame detection precision |

Not in scope for any of the above: game memory reading, code injection, hooks and gameplay inputs.
Those stay excluded by design (see §2 and the README).

---

## 12. Phase 8 — cue ball and cue stick detection

Scope of this phase, as requested: **cue-ball identification and cue-stick geometry only.** No shot
prediction, no physics, no target suggestion, no gameplay control, and — as in every phase — no game
memory reading, no injection and no gameplay input.

### What was built

| Piece | File | Notes |
|---|---|---|
| Cue detector | `tools/cue_detection.py` (new, ~1 500 lines) | Reuses `ball_detection.detect_balls` for the region and the ball list; no ball is detected twice |
| Configuration | `CueDetectionConfig` in the same file | Frozen dataclass, validated, JSON round trip through `--config` |
| CLI | same file | `--input --json --debug-png --config --min-confidence --captured-at --quiet` |
| Synthetic fixtures | `tests/cue_scene.py` (new) | Table + balls + a stick with known tip/butt/angle/length, occluders, extra sticks, lighting factor |
| Tests | `tests/test_cue_detection.py` (new, 57 tests) | Positive, ambiguous, negative, invalid, processing-failure, config, payload, CLI and integration cases |
| C# core | `overlay/src/Overlay.Core/Cue/*.cs` (new) | `CueDetectionResult`, `CueDetectionParser`, `CueDetectorOptions`, `CueDetectorClient`, `CueDetectionCoordinator`, `CueOverlayGeometry` |
| C# app | `CueSurface.cs`, `CueDetectionService.cs` (new), plus `AppPaths`, `App`, `OverlayHost`, `OverlayWindow`, `ControlPanelWindow` | Panel group **Cue ball & cue stick**, layer between the tracking layer and the calibration fixture |
| C# tests | 4 new suites (`CueParsingTests`, `CueDetectorClientTests`, `CueDetectionCoordinatorTests`, `CueOverlayGeometryTests`) | Registered in `Harness.cs`; 20 suites total |

**One pre-existing bug had to be fixed:** the Phase 7 ball detector peeled a long merged blob into a
row of ~11 phantom balls, and the cue stick is exactly such a blob, so the stick both polluted the
ball list and could be ranked as a cue-ball candidate. `tools/ball_detection.py` gained
`thin_structure_aspect_min` (3.0), `thin_structure_width_frac` (2.0, compared against the ball
*diameter*), an `_is_line_like` gate in the peel branch and a `skipped_lines` note. The Phase 7
suite (38 tests) still passes unchanged; on cue frames the ball count is now the true 4 instead of
13-16.

### Status vocabulary (implemented and tested)

| Status | Exit | Meaning |
|---|---|---|
| `cue_detected` | 0 | A cue ball was identified |
| `ambiguous` | 5 | Conflicting evidence (two white balls, two sticks, a stick nowhere near the ball) |
| `no_cue` | 2 | The frame was analysed and held no cue ball and no stick |
| `no_table` | 4 | No playable region, so nothing was examined |
| `invalid_input` | 3 | Unreadable frame or bad configuration |
| `processing_error` | 3 | The detector failed on a valid frame |

Separate `cue_ball_status` (`detected`/`ambiguous`/`not_found`/`not_attempted`), `stick_status`
(`detected`/`partial`/`ambiguous`/`not_found`/`not_attempted`) and `association`
(`tip_at_ball`/`line_through_ball`/`none`). A failed frame is never a confident negative: failures
report `not_attempted` and the C# side refuses any payload where `cue_detected` and
`cue_ball_status = detected` disagree, or where a negative status carries a confirmed ball.

### Configuration that matters

Cue-ball evidence is six weighted scores (whiteness 0.30, brightness 0.22, uniformity 0.14, colour
family 0.18, size 0.08, isolation 0.08) normalised by their sum, with
`min_cue_ball_confidence` 0.60, `cue_ball_margin_min` 0.10 and `cue_ball_ambiguous_floor` 0.45. The
cue ball is **not** assumed to be white: `cue_ball_families` (default `("white",)`) selects the
colour families the ball detector may report for it, so a yellow cue ball is configured with
`{"cue_ball_families": ["yellow"], "weight_whiteness": 0.0, "weight_colour_family": 0.34}` — which
is exactly what the yellow-cue-ball test does.

Stick gates: `min_length_radii` 4, `expected_length_radii` 18, `max_length_radii` 45,
`max_width_radii` 1.7, `min_stick_confidence` 0.55, `stick_margin` 0.10,
`ambiguous_angle_separation_deg` 25, `partial_fraction` 0.45, `frame_border_px` 2.5,
`stick_colour_distance_min` 12, `stick_value_delta_min` 16, `search_radii` 12,
`association_max_offset_radii` 0.9.

The stick pipeline is: cloth-only non-cloth mask with the balls removed → length/width hard gates →
collinear fusing of components and Hough segments → trimming back to real mask pixels → scoring on
length, thinness, straightness, contrast and proximity → fusion of candidates that agree on angle
*and* offset → `partial` when an end reaches the image border or the cloth edge. The fusing and
trimming are what keep the tip and butt on the true stick when an occluder splits the shaft.

### Commands run here (with results)

| Command | Result |
|---|---|
| `python3 -m unittest tests.test_cue_detection` | **57 tests, OK** (14.2 s) |
| `python3 -m unittest discover -s tests -p 'test_*.py'` | **203 tests, OK** (32.6 s) — includes the unmodified Phase 2-7 suites |
| `python3 tools/cue_detection.py --input … --json … --debug-png … --quiet` on four rendered frames | exit **0** (`cue_detected`), **5** (`ambiguous`), **2** (`no_cue`), **4** (`no_table`); JSON and debug PNG written for each |
| `--min-confidence 0.99` on a detected frame | cue-ball answer downgraded to `ambiguous`/`not_found` (exit 5) |
| `--config` with `{"min_stick_confidence": 0.99}` | `stick_status = not_found`, cue ball unaffected |
| `--config` with an unknown key | `config error: unknown cue config keys: ['nope']`, exit **3** |
| `cd overlay && python3 tools/check_static.py` | OK — `cs=75 xaml=3 csproj=3 sln=1 namespaces=15 types=132 suites=20` |

Measured error on the rendered matrix (63 frames spanning 18 angles, 5 stick colours, 5 cue-ball
appearances, lighting 0.6-1.4×, 8 stick lengths and 8 noise seeds):

| Measurement | Median | Max |
|---|---|---|
| Cue-ball centre error | 0.60 px | 0.60 px (identical in every frame) |
| Stick angle error | 0.09° | 0.75° |
| Stick endpoint error (fully visible sticks) | 3.34 px | 3.99 px |

Four frames of that matrix had a stick cut off by the cloth edge; those are reported `partial` with
`truncated: true` and are excluded from the endpoint number, because only the visible part exists.

### Windows-only work in this phase (unverified)

`CueDetectionService`, `CueSurface`, the new panel group, the `OverlayHost`/`OverlayWindow` cue
plumbing and the four C# test suites have **never been compiled or run**: there is no .NET SDK, C#
compiler or MSBuild in this environment. They were written to the existing patterns and checked by
`check_static.py` (namespaces, XAML names, harness registration), nothing more. The C# suite count
(20) is what the static checker sees, not a test result.

### Windows verification checklist for this phase

1. `dotnet build .\overlay\OverlayAssistant.sln -c Release` — expect success; record warnings.
2. `dotnet run --project .\overlay\tests\Overlay.Core.Tests\Overlay.Core.Tests.csproj -c Release`
   — expect `RESULT: PASS` with **20 suites** and exit code 0.
3. `python -m unittest tests.test_cue_detection -v` — expect 57 tests OK.
4. `python tools\cue_detection.py --input <png> --json out.json --debug-png debug.png` — expect exit
   0/5/2/4 and a JSON file; inspect the debug PNG (cue ring, stick line, labels) for false positives.
5. In the app, open **Cue ball & cue stick** and click **Detect cue** with a table and a visible cue
   on the primary monitor: expect a solid warm ring on the cue ball, a solid shaft line, chips
   reading `cue confirmed`/`stick confirmed`, and the calibration fixture hidden.
6. Angle the cue away so its butt leaves the frame: expect `stick partial` (dashed) with a `(cut
   off)` chip and the cue ball still confirmed.
7. Put two white balls on the table: expect `cue uncertain` (dashed), a status line naming the tie
   and **no** confirmed ring.
8. Click **Clear cue**: cue markings disappear, calibration visuals return.
9. Point the app at a frame with no table (desktop only): expect a `no_table` message, nothing drawn
   and no "no cue" wording.
10. Break the pipeline (`OVERLAY_DETECTOR_PYTHON=missing-python`) and detect: expect a configuration
    failure message with nothing drawn.
11. Repeat step 5 at 125 % / 150 % DPI and on a secondary monitor: the ring must sit on the real cue
    ball and the line on the real shaft.

### Known limitations (from executed evidence only)

- All numbers above are synthetic. **No real 8 Ball Pool frame exists in this repository**, so the
  detector's behaviour on the real HUD, cloth gradients, cue skins and overlay effects is unknown.
- A stick lying across a row of balls merges with them and is reported `not_found`; it is never
  reported with fabricated endpoints.
- A stick that is fainter than roughly a 12-level colour difference from the cloth is not found at
  all (tested only as "not found", not as a fade-out curve).
- The cue ball is a *relative* choice: with two near-identical balls the answer is `ambiguous`.
- `cue_ball_families` defaults to white; a non-white cue ball needs the documented config change.
- The occluder tests cover discs of 1.0 and 1.8 ball radii at four positions along the shaft; a
  hand-sized occluder over most of the stick is not covered.
- Everything Windows-only (capture, WPF layer, DPI projection, panel) is unverified, as above.

### Recommended next phase

1. Run the Windows checklists in §9, §10 and this section, in that order.
2. Collect real frames (a few hundred, several tables/skins) and re-measure both the ball and the
   cue detector on them; every accuracy statement in this document is synthetic until then.
3. Only after that: stick/cue motion across frames (the tracker already yields stable ids and
   velocities), which is the first place a physics model could become meaningful.
4. Still excluded: game memory reading, injection, hooks, and any gameplay input.

## 13. Phase 9 — shot events and session log (new; uncommitted at the time of writing)

Goal: turn the tracked ball positions of Phases 6–7 and the cue-stick evidence of Phase 8 into
**events** ("a shot probably started"), with confidence and the evidence that produced it, and keep a
**bounded, non-blocking** history of them. Explicitly not in scope: shot prediction, physics, target
suggestion, gameplay input, memory reading, injection, hooks.

### 13.1 What was built

| File | Lines | Role |
|---|---|---|
| `tools/shot_events.py` | 1442 | Event detector: observations → verdict + events; config; CLI |
| `tools/session_log.py` | 630 | Bounded in-memory/JSONL session log with a writer thread; CLI |
| `tests/shot_scene.py` | 475 | Deterministic synthetic observation sequences + damage helpers |
| `tests/test_shot_events.py` | 709 | 65 tests |
| `tests/test_session_log.py` | 479 | 37 tests |
| `overlay/src/Overlay.Core/Events/ShotEventResult.cs` | 410 | Status enum, result, payload status strings |
| `overlay/src/Overlay.Core/Events/ShotEventParser.cs` | 409 | Parse/validate a detector payload, exit-code mapping |
| `overlay/src/Overlay.Core/Events/ShotEventOptions.cs` | 127 | Configurable thresholds → CLI arguments |
| `overlay/src/Overlay.Core/Events/ShotEventFrameWindow.cs` | 186 | Bounded ring of tracked frames (JSON for `--input`) |
| `overlay/src/Overlay.Core/Events/ShotEventClient.cs` | 216 | Runs the detector script, temp `--json` file, failure mapping |
| `overlay/src/Overlay.Core/Events/SessionLog.cs` | 458 | C# session log (bounded, thread-safe, no I/O on callers) |
| `overlay/src/Overlay.App/Services/ShotEventService.cs` | 212 | Wires capture → frame window → client → log → panel |
| `overlay/src/Overlay.App/Rendering/EventSurface.cs` | 176 | Overlay text panel, visually distinct from all geometry layers |
| `overlay/tests/Overlay.Core.Tests/EventPayloads.cs` | 305 | 6 captured payloads, verbatim |
| `overlay/tests/Overlay.Core.Tests/ShotEventParsingTests.cs` | 272 | 8 sections, 15 rejected payloads |
| `overlay/tests/Overlay.Core.Tests/ShotEventClientTests.cs` | 308 | Stub runner: accepted / mismatch / timeout / guards / window |
| `overlay/tests/Overlay.Core.Tests/SessionLogTests.cs` | 225 | Retention, concurrency (`Parallel.For`), summary, guards |

Patched: `overlay/src/Overlay.App/AppPaths.cs` (event directory), `App.xaml.cs` (service + panel
wiring), `Services/OverlayHost.cs` (panel expose), `Views/OverlayWindow.xaml(.cs)` (event surface
element + toggle, hides the calibration fixture while shown), `Views/ControlPanelWindow.xaml(.cs)`
(**Shot events & session log** group), `overlay/tests/Overlay.Core.Tests/Harness.cs` (3 suites → 23).

Nothing in Phases 1–8 changed behaviour: the Python suite went 203 → 305 by adding tests only, and
every earlier suite still passes.

### 13.2 Decision rules (why a pan is not a shot)

All distances are in ball radii per step (`px / global_radii`), so thresholds do not depend on the
captured table size.

1. **Relative motion only.** Per step, each ball tracked in both frames contributes
   `|Δp_i − median(Δp)|`. A shared shift (camera pan, capture jitter, scene scroll) therefore
   cancels; if the median shift is at least `jitter_global_radii` (0.75 R) and everything else stays
   within `jitter_relative_radii` (0.35 R) the step is `global_motion` — the scene moved, not a ball,
   and the verdict is capped at `motion_possible`.
2. **Sudden onset.** The EMA (`smoothing_alpha` 0.5) of the relative speed is compared with its value
   `baseline_frames` (3) steps earlier. More than `max_onset_steps` (3) steps of climbing from idle
   to moving is `gradual`, never a shot.
3. **A burst must last and involve several balls.** `onset_steps` (2) consecutive moving steps and
   `min_moving_balls` (2) balls above `min_ball_motion_radii` (0.75 R); otherwise `short_burst` or
   `single_ball`. `shot_likely` additionally requires a ratio ≥ `suddenness_ratio` (2.5),
   confidence ≥ `min_shot_confidence` (0.55), and that the scene was not already moving at the start
   of the window.
4. **Damage is never positive evidence.** A failed frame increments `frames_failed`, closes the step
   chain (no displacement across it), ends an open episode with `ended_by_failure`, and applies the
   `gap_confidence_penalty` (0.85 per extra frame) to a measured step. Above
   `max_failure_fraction` (0.5) failed frames a `shot_likely` verdict is downgraded to
   `motion_possible` with `reason="unreliable_input"`. Below `min_frames` usable frames the status is
   `insufficient_data`; a tracking-level failure is `processing_error`. Both return **no events**.

### 13.3 Statuses and exit codes

| Status | Exit | Meaning |
|---|---|---|
| `shot_likely` | 0 | Sudden, lasting, multi-ball relative motion |
| `motion_possible` | 5 | Motion seen, evidence insufficient for "shot" |
| `no_event` | 2 | Analysed, nothing moved (or all moved together) |
| `insufficient_data` | 4 | Too few usable frames; nothing claimed |
| `invalid_input` | 3 | Observations unreadable / config rejected |
| `processing_error` | 3 | The tracking stage failed |

`event.kind` ∈ `sudden_motion`, `single_ball`, `gradual`, `short_burst`, `weak_onset`,
`low_confidence`, `already_moving`, `global_motion`. Confidence is weighted over smoothed speed
(0.34), suddenness (0.30), moving balls (0.20) and cue evidence (0.16, removed and renormalised when
there is no cue payload), saturating at `max_confidence` 0.95.

### 13.4 Commands executed here (all green)

```bash
python3 -m unittest discover -s tests -p 'test_*.py'      # 305 tests, OK, 33.8 s
python3 -m unittest tests.test_shot_events                # 65 tests, 3.0 s
python3 -m unittest tests.test_session_log                # 37 tests, 0.3 s
python3 -m py_compile tools/*.py tests/*.py               # OK
cd overlay && python3 tools/check_static.py               # cs=87 xaml=3 csproj=3 sln=1 namespaces=16 types=154 suites=23, OK
python3 tools/shot_events.py --input ... --cue ... --json out.json   # documented matrix below
python3 tools/session_log.py --input events.json --append-to session.jsonl --json summary.json
```

CLI matrix actually run (fixtures written to `/tmp/phase9` from `tests/shot_scene.py`):

| Invocation | Exit | Result |
|---|---|---|
| sudden break, 12 frames | 0 | `shot_likely`, 1 event, confidence 0.75 |
| stationary, 12 frames | 2 | `no_event`, 0 events |
| gradual ramp | 5 | `motion_possible`, kind `gradual` |
| 3-frame window | 4 | `insufficient_data`, empty `events` |
| `--input` tracking + `--cue` | 0 | `shot_likely`, cue block present |
| `min_shot_confidence = 0.99` | 5 | `motion_possible` |
| unknown config key | 3 | `config error: unknown shot-event config keys` |
| missing input file | 3 | `invalid_input` |
| `session_log.py` on 2 results | 0 | 2 JSONL lines, `dropped 0`, file within the byte cap |

### 13.5 Measurements (synthetic only)

Detector on the 15-scenario matrix: `no_event` for stationary and 2 px per-ball jitter; `global_motion`
for a 10 px camera jitter and an 8 px/frame pan; `shot_likely` (0.75) for the sudden break, still
`shot_likely` with one dropped frame, two lost tracks (0.69) and two failed frames; `motion_possible`
for the gradual ramp, a single ball, an id swap, a one-step burst, a 6-frame gap and an 11-of-20
failures input (downgraded). Graded 40 %-speed breaks are not shots.

Cost: `detect_events` on a 12-frame window median **0.70 ms** (max 1.12 ms). `SessionLog` absorbs
2 000 results (4 000 entries against a 500-entry cap, so 3 500 were evicted and counted as designed)
in **46 ms** — ≈43 000 results/s — with the file writer on the background thread; a 4 KB
file cap keeps the file at 4 044 bytes / 12 lines. A JSONL entry for the synthetic break is
**1 961 bytes** cue-free and **2 218 bytes** with cue evidence, and contains no pixels, no
screenshot, no video and no frame path.

### 13.6 Not verified

- **Windows / .NET**: no SDK in this environment. `dotnet build .\overlay\OverlayAssistant.sln -c
  Release` and `dotnet run --project .\overlay\tests\Overlay.Core.Tests\Overlay.Core.Tests.csproj -c
  Release` (expect 23 suites) were **not executed**. The C# is reviewed and statically checked only.
- **Overlay panel**: legibility, colour separation from the other layers, and the fixture-hiding
  rule are reasoned, not observed.
- **Real footage**: none. Real HUDs, motion blur, JPEG artefacts and a real break are unknown; no
  accuracy claim is made beyond the table in §13.5 and the README.

### 13.7 Known limitations

- A per-ball tracking error above 0.75 R per step is indistinguishable from motion (one tracker, one
  scene assumption).
- A shot whose entire onset falls inside a gap longer than `max_step` (3) frames is
  `motion_possible`, not `shot_likely`.
- Global drift under 0.75 R per step is reported as `no_event`: it is below the scene-motion floor.
- Confidence is a designed score, not a calibrated probability; it saturates at 0.95.
- `hold_frames` (3) is a fixed quiet window: a very slow roll can split one shot into two episodes.
- The C# `SessionLog` mirrors the Python retention rules but shares no code with them; only the
  Python side is executed here.

### 13.8 Recommended next phase

Phase 10: **validate the event detector against real captures** — record a few hundred frames with
the existing capture path, label the breaks (and the non-breaks), and re-measure the matrix in §13.5
on that footage before any threshold is tuned further. Only after that does a prediction or physics
layer have anything honest to stand on. Still excluded: memory reading, injection, hooks, gameplay
input.

## 14. Phase 10 — shot-event validation on real captures (measurement only)

Goal: measure the Phase 9 detector against real captures before touching it. **No detector
threshold, rule, weight or default was changed.** The phase delivers the tooling to collect,
label, replay and evaluate captures, runs it on the real frames already in this repository, and
states what is still missing.

Excluded, as in every phase: shot prediction, physics, target suggestion, gameplay input, memory
reading, injection, hooks.

### 14.1 What was built

| File | Lines | Role |
|---|---|---|
| `tools/capture_corpus.py` | 855 | Corpus builder: sequence grouping, hashes, splits, portable root, opt-in raw copy + clean, verify |
| `tools/label_corpus.py` | 450 | Label format, validator (refuses detector vocabulary), summary, contact-sheet aid |
| `tools/replay_events.py` | 397 | Frames → payloads → detections through the existing pipeline; `redetect` from payloads |
| `tools/evaluate_events.py` | 689 | Confusion matrix, precision/recall/FPR, event matching, timing error, grouping, suite + markdown |
| `tools/eval_fixtures.py` | 249 | Synthetic payload-only corpus with construction-derived labels |
| `tests/corpus_fixture.py` | 203 | Shared builders: tiny corpora, label files, hand-made replay directories |
| `tests/test_capture_corpus.py` | 383 | 30 tests |
| `tests/test_label_corpus.py` | 279 | 25 tests |
| `tests/test_evaluate_events.py` | 460 | 25 tests |
| `Documentation/Phase10/spec_real.json` | — | The ten real windows: clip, frame range, split, scenario tags |
| `Documentation/Phase10/real/` | 1.0 MB | `corpus.json`, `labels.json`, `run/` (payloads + detections), JSON only |
| `Documentation/Phase10/synthetic/` | 636 KB | Same shape, payload-only fixtures |
| `Documentation/Phase10/suite.json` | — | The two entries, kept apart on purpose |
| `Documentation/Phase10/evaluation_report.md` | 12 KB | Generated report (every number in §14.5 comes from it) |
| `Documentation/Phase10/metrics.json` | 84 KB | The same numbers, machine-readable |

Nothing in `tools/shot_events.py`, `tools/session_log.py`, the C# or the overlay changed.

### 14.2 Data and splits

Real (`provenance: real`): ten ten-frame windows (100 frames) cut from the CC BY 4.0 Roboflow
"8-ball detector" export already in the repository, across three source videos (gameplay highlight
reel, table-skin carousel screen recording, edited break video). Consecutive file numbers are
consecutive captured frames. Split: **dev** = `A-aim-0466`, `A-aim-0600`, `A-cut-0505`,
`B-carousel-0004`, `C-aim-0018`; **holdout** = `A-play-0520`, `A-cut-0496`, `B-carousel-0120`,
`C-cut-0030`, `C-aim-0040`. Scenario tags: `gameplay`, `menu`, `aiming`, `transition`, `skin`,
`hud_overlap`. The export records no fps and no sampling stride, so the replay derives no
timestamps and reports timing in frames.

Synthetic (`provenance: synthetic`): 13 payload-only scenes from `tests/shot_scene.py`, dev 9 /
holdout 4.

### 14.3 Labels

Bound to the corpus by name and fingerprint; one entry per sequence; status, `onset_frame`
(first frame that shows the change), `onset_tolerance`, certainty, labeller, timestamp, method and
note. The validator rejects `kind`, `event_id`, `confidence`, `prediction`, `events` and other
detector words, rejects a `shot`/`motion` label without an onset, an onset outside the sequence, a
quiet label carrying an onset, an unknown certainty, a missing note on a `shot`/`ambiguous` label,
a split disagreement and a stale fingerprint.

Real labels: 9 `no_event`, 1 `ambiguous` (`C-aim-0040`, a zoom cannot be separated from ball motion).
Method: contact sheet per window at 0.28 scale, cross-checked against the dataset's per-frame ball
annotations where the scene did not cut; the detector was not consulted. One labeller, so no
inter-labeller agreement.

### 14.4 Commands executed here (all green)

```bash
python3 tools/capture_corpus.py build --spec Documentation/Phase10/spec_real.json \
    --out Documentation/Phase10/real/corpus.json          # 10 sequences, 100 frames, root ../../..
python3 tools/capture_corpus.py verify --corpus Documentation/Phase10/real/corpus.json
                                                          # OK: 100 frames, 0 missing, 0 changed
python3 tools/label_corpus.py validate … --labels …/labels.json    # OK: 0 problems, 0 warnings
python3 tools/replay_events.py replay --corpus …/real/corpus.json --out …/real/run
                                                          # 100 frames, 2m39s (132.4 s balls, 26.2 s cue)
python3 tools/eval_fixtures.py --out Documentation/Phase10/synthetic   # 13 sequences, 137 frames
python3 tools/replay_events.py replay --corpus …/synthetic/corpus.json --out …/synthetic/run
                                                          # detection-only, 10.3 ms detector time
python3 tools/evaluate_events.py --suite Documentation/Phase10/suite.json --json … --markdown …
python3 -m unittest tests.test_capture_corpus             # 30 tests OK
python3 -m unittest tests.test_label_corpus               # 25 tests OK
python3 -m unittest tests.test_evaluate_events            # 25 tests OK
python3 -m unittest discover -s tests -p 'test_*.py'      # 385 tests OK, 34.8 s
cd overlay && python3 tools/check_static.py               # cs=87 … suites=23, OK
```

### 14.5 Results (from `Documentation/Phase10/evaluation_report.md`)

Real captures, 10 sequences / 100 frames, 9 `no_event` + 1 `ambiguous` excluded:

| Metric | Value |
|---|---|
| detector verdicts | 10 × `motion_possible`, 11 events (7 `single_ball`, 4 `short_burst`), confidence 0.233–0.588 |
| `shot_likely` claims | **0** (FPR 0.000) |
| shot precision / recall | n/a / **not measurable** (no labelled positive) |
| sequence accuracy | **0.000** (9/9 quiet windows reported as `motion`) |
| event precision | 0.000 (9 extra events, none matched) |
| tracking failures | 8 of 100 frames |

Synthetic fixtures, 13 sequences / 137 frames, dev 9 / holdout 4:

| Metric | Value |
|---|---|
| sequence matrix | shot 3→shot, 2→motion; motion 3→motion; no_event 2→no_event, 3→motion |
| accuracy / macro F1 | 0.615 / 0.622 |
| shot claim | tp 3, fp 0, fn 2 → precision 1.000, recall 0.600, FPR 0.000 |
| event level | 7/8 positives matched, 3 extra events, precision 0.700, recall 0.875 |
| timing (frames) | 7 matches, signed mean −0.57, abs mean 1.14, abs max 2 |
| per split | dev accuracy 0.667 recall 1.000; holdout accuracy 0.500 recall 0.500 |

Both synthetic misses are the deliberately damaged windows (11 failed frames; a gap wider than
`max_step`). The −1 frame bias is the documented convention difference (label = first changed frame,
detector = the step in which the change was seen), not a hidden offset.

What the real half means: on this footage the detector never claims a shot — the safety-critical
behaviour holds across skins, HUD overlays, JPEG compression and hard cuts — but it reports possible
motion on every window, because the exported sampling moves the balls by tens of pixels per step
(`peak_global_radii` up to 7.3 ball radii) so the relative motion never falls back to idle.
Sequence accuracy is 0 % and is reported as such; it is not a hidden threshold change away from
being hidden.

### 14.6 Privacy and storage

* No pixel was added to the repository: the real frames were already there, recorded as paths and
  SHA-256; `verify` proves they are unchanged. The evaluation opens no image.
* `copy-raw --dest` is the only image-writing path, opt-in, with a manifest;
  `clean --raw-dir --yes` deletes exactly the manifest's files and refuses a directory without one.
* Committed artefacts are JSON (corpora, labels, payloads, detections, metrics, report): ids,
  paths, hashes, positions, evidence — no screenshots, no video, no frame copies.
* A future capture is ingested with `build --from-capture DIR` (optionally with `capture.json`
  holding `fps`, `started_at`, `region`, licence, description); the operator's directory stays the
  only storage.

### 14.7 Coverage, gaps and what unblocks the next step

Represented: gameplay HUD, three skins, hard cuts, skin-rotation transitions, JPEG compression,
cue stick visible while aiming, an intact rack and a spread rack.

Not represented, therefore not tested: stroke motion blur, white-ball clusters, streaming/console
compression, a real 1080p capture grid, any unedited continuous recording.

Needed to unblock real validation (blocked on data, not code):

1. a continuous, unedited screen recording, ≥ 3 minutes, constant table skin;
2. capture rate and resolution stated (or `capture.json` written by the capture path);
3. ≥ 3 breaks and ≥ 5 ordinary shots, cue stick visible while aiming;
4. ideally a second recording (different resolution/skin) reserved as holdout;
5. permission to keep it, or delete the frames after the replay — labels plus payloads are enough
   to re-run the evaluation.

Only after such a run does tuning on the dev split become meaningful; this phase deliberately did
none.

### 14.8 Not verified

* No .NET SDK in this environment: the C# is untouched by this phase and remains statically checked
  only. `dotnet build .\overlay\OverlayAssistant.sln -c Release` and
  `dotnet run --project .\overlay\tests\Overlay.Core.Tests\Overlay.Core.Tests.csproj -c Release`
  (23 suites) are still **not executed**.
* Real-capture behaviour of the *application* (live capture at 30 fps, DPI projection, overlay)
  remains unobserved; the replay reproduces the pipeline, not the window.

### 14.9 Recommended next phase

Phase 11: **record the missing capture and re-measure.** Use `--from-capture` on an unedited
recording as described in §14.7, label it with `label_corpus.py`, evaluate with the same suite, and
only then tune — on the dev split, with the holdout untouched until the end. Any rule change must
come with a before/after table from that split. Still excluded: prediction, physics, gameplay
input, memory reading, injection, hooks.

## 15. Phase 11 — validating on continuous real captures (closed: blocked on data)

**Status: closed as blocked on external data** (operator's direction). No licensed gameplay
recording is available to this project, so the phase cannot finish, **no Phase 12 detector tuning
will be attempted**, and no real-world accuracy is claimed. §15.9 records what was completed
afterwards without footage; the intake tooling in §15.2 stays for the day a recording exists.

Goal: measure the detector on continuous, permitted gameplay recordings containing real strikes.
**Outcome: blocked on data.** No recording that meets §14.7 exists in this environment, none was
invented or substituted, no detector default was touched, and no real-strike accuracy number is
claimed. What the phase delivered instead is the intake and acceptance tooling such a recording
needs, the evidence that the existing corpus fails the requirements, and a re-verified baseline.

### 15.1 The footage search (documented, not assumed)

| Source | Finding |
|---|---|
| Repository | No video file of any kind. The only real footage is the Roboflow JPEG export. |
| That export | Edited (highlight reel, skin-preview recording, edited break video), no fps/stride, no strike inside a stable scene, stored inside the checkout. |
| Network | Reachable hosts are package/git registries only; no third-party gameplay footage is licensed to this project, and unverifiable permission would be fabrication. |
| Live capture | No display and no game in this environment. |

### 15.2 What was built

| Change | File | Detail |
|---|---|---|
| Video intake | `tools/capture_corpus.py` | `build --from-video FILE --frames-dir DIR [--step n] [--fps f] [--max-frames n] [--recording id] [--licence …] [--permission …] [--retain-until …] [--allow-delete]`; writes frames only where the operator says, and `capture.json` with fps, `sampled_fps`, `frame_stride`, `duration_s`, resolution, source-video SHA-256, licence, permission and retention. |
| Acceptance gate | `tools/capture_corpus.py` | `accept --corpus … [--labels …]`: eleven checks (`structure`, `provenance`, `fps`, `resolution`, `duration`, `permission`, `outside_repository`, `retention`, `split`, `recording`, `labels`), each `pass`/`fail`/`unknown`; exit 1 unless all pass. |
| Retention | `tools/capture_corpus.py` | `purge --corpus … --yes` deletes exactly the frames a corpus lists, only when the corpus records `retention.allow_delete`, and refuses a directory inside the repository. |
| Per-recording reporting | `tools/evaluate_events.py` | sequences carry a `recording` id (excluded from the fingerprint, like capture metadata); the report gains `per_recording` and a markdown table. |
| Verification fix | `tools/capture_corpus.py` | `verify` resolves payload-only paths against the corpus root; the synthetic corpus no longer reports its payloads as missing (Phase 10 defect, no metric affected). |
| Evidence | `Documentation/Phase11/` | `acceptance_phase10_real.json`, `acceptance_phase10_synthetic.json`, `baseline_reproduction.json`. |

Tests grew 385 → 410 (24 new in `test_capture_corpus.py`, 1 in `test_evaluate_events.py`), covering
extraction (stride, fps override, frame cap, bad input), provenance/retention metadata, every
acceptance check passing and failing, purge confirmation and refusals, per-recording grouping,
payload-only verification, and a guard that the committed Phase 10 metrics still reproduce.

### 15.3 The gate applied to the existing corpora

`accept` on `real_captures_v1` (full JSON committed): pass on structure, provenance, resolution,
licence (CC BY 4.0), split; **unknown** on capture rate, duration and retention; **fail** on frames
outside the repository, recording ids and the labelled-positive count (0 shots). `accept` on
`synthetic_scenes_v1` fails as expected (synthetic provenance, payload-only, no permission, no
retention). Neither corpus can stand in for a validation recording, and the gate says so
mechanically instead of by prose.

### 15.4 Commands executed here (all green)

```bash
python3 tools/capture_corpus.py verify --corpus Documentation/Phase10/real/corpus.json
                                              # OK: 100 frames, 0 missing, 0 changed
python3 tools/capture_corpus.py verify --corpus Documentation/Phase10/synthetic/corpus.json
                                              # OK: 13 payloads, 0 missing, 0 changed
python3 tools/replay_events.py redetect --run Documentation/Phase10/real/run --out /tmp/p11/real
python3 tools/replay_events.py redetect --run Documentation/Phase10/synthetic/run --out /tmp/p11/syn
                                              # 10/10 and 13/13 detections identical
python3 tools/evaluate_events.py --suite Documentation/Phase10/suite.json --json … --markdown …
                                              # Phase 10 metrics reproduced (only per_recording added)
python3 tools/capture_corpus.py accept --corpus Documentation/Phase10/real/corpus.json \
    --labels Documentation/Phase10/real/labels.json       # NOT ACCEPTED (6 requirements unmet)
python3 tools/capture_corpus.py build --from-video <generated test clip> --frames-dir /tmp/… \
    --recording rec-001 --step 2 --licence … --permission … --retain-until … --allow-delete
                                              # 30 frames, sampled_fps 5.0, duration_s 6.0
python3 tools/capture_corpus.py accept --corpus /tmp/…/corpus.json      # NOT ACCEPTED (3 unmet)
python3 tools/capture_corpus.py purge --corpus /tmp/…/corpus.json --yes # removed 30 frames
python3 -m unittest tests.test_capture_corpus  # 54 tests OK
python3 -m unittest tests.test_evaluate_events # 26 tests OK
python3 -m unittest tests.test_replay_events   # 26 tests OK (added in §15.9)
python3 -m unittest tests.test_eval_fixtures   # 8 tests OK (added in §15.9)
python3 -m unittest discover -s tests -p 'test_*.py'   # 444 tests OK, 34.5 s
cd overlay && python3 tools/check_static.py    # cs=87 xaml=3 csproj=3 sln=1 namespaces=16 types=154 suites=23, OK
```

### 15.5 Baseline preserved (no drift)

| Check | Result |
|---|---|
| `real_captures_v1` frame hashes | 100 checked, 0 missing, 0 changed |
| `synthetic_scenes_v1` payloads | 13 checked, 0 missing, 0 changed |
| detections re-derived from payloads | 10/10 real, 13/13 synthetic identical |
| Phase 10 metrics | reproduce exactly; only `per_recording` fields added |
| detector source, rules, defaults | unchanged (`git diff` shows no change to `tools/shot_events.py`) |

### 15.6 Privacy and retention

* Raw footage never enters the repository by default; the gate fails a corpus whose frames resolve
  inside the checkout, and `purge` refuses to delete there.
* `capture.json` records `retention.delete_after` and `retention.allow_delete`; deletion only with
  `purge --yes`, and only for the frames the corpus lists.
* This phase added no pixel to the repository: the artefacts are JSON.

### 15.7 Not verified / still blocked

* **Real-strike validation**: no precision, recall, FPR or timing figure exists for real breaks or
  ordinary shots. The Phase 10 real-corpus statements (zero shot claims, sequence accuracy 0.000 on
  ten edited windows) remain the only real-data numbers, and they are not a validation of the
  positive path.
* Not tested at all: stroke motion blur, white-ball clusters, streaming/console compression, a live
  30 fps capture, DPI-projected overlay behaviour.
* Windows/.NET unverified: no SDK here. Execute later:
  `dotnet build .\overlay\OverlayAssistant.sln -c Release`;
  `dotnet run --project .\overlay\tests\Overlay.Core.Tests\Overlay.Core.Tests.csproj -c Release`
  (expect 23 suites).
* The acceptance gate proves the *evidence is present*; only labelling and review can prove the
  frames contain the events the requirements ask for.

### 15.8 Recommended next phase

Phase 12: **the recording itself.** One unedited dev session and one holdout session recorded by the
operator (`build --from-video`, `--split dev` / `holdout`, different skin or resolution), run through
`accept` until it prints ACCEPTED, labelled with `label_corpus.py`, replayed and evaluated per
recording. Only then does a narrowly scoped detector change make sense — on dev alone, with the
holdout run once at the end and the before/after table reported in full.

### 15.9 Closure: work completed after the phase was closed

Phase 11 is closed as blocked on external data. With no recording available, the only work worth
doing was to make the existing behaviour harder to regress, so a line-tracer run over the whole test
suite (a throwaway script, not committed) was used to rank `tools/` by executed lines. It found the
real gap: **`tools/replay_events.py` and `tools/eval_fixtures.py` had 0 % test coverage** - the two
modules that carry the reproducibility claim of Phases 10 and 11, which had only ever been exercised
by hand during the replay runs.

| Module | Before | After |
|---|---|---|
| `tools/replay_events.py` | 0.0 % | **95.0 %** |
| `tools/eval_fixtures.py` | 0.0 % | **97.6 %** |
| `tools/capture_corpus.py` | 89.3 % | 89.4 % |
| `tools/evaluate_events.py` | 88.3 % | 88.3 % |
| `tools/label_corpus.py` | 86.4 % | 86.4 % |
| `tools/shot_events.py` | 96.5 % | 96.6 % |
| all of `tools/` | 78.6 % | **84.5 %** (7 052 / 8 344 executable lines) |

Added:

| File | Tests | What it pins |
|---|---|---|
| `tests/test_replay_events.py` | 26 | payload round-trip and byte stability; timestamp derivation (recorded / rate-derived / absent); detector-config source labels and refusals; `stable_detection` dropping `processed_at`; two replays producing identical payload and detection bytes; `--only` / `--limit`; missing payloads; the vision stage on generated frames with and without cue evidence; `redetect` reproduction, override, wrong-directory refusal and CLI |
| `tests/test_eval_fixtures.py` | 8 | the synthetic baseline the Phase 10 report quotes (13 scenes, tp 3 / fp 0 / fn 2, precision 1.000, recall 0.600, FPR 0.000, 7 of 8 matched, accuracy 0.6154, dev 1.000 / holdout 0.500, one damaged window); that the fixtures never import the detector; that the split is the documented one; that the -1 frame timing bias is the documented convention |

**No defect was found in `replay_events.py` or `eval_fixtures.py` while writing these tests, and no
tool changed behaviour in this round**: the gap was the absence of tests, not wrong behaviour. (The
one real defect of this class, `verify` failing to resolve payload-only paths, was found and fixed
during Phase 11 proper, §15.2.)

One behaviour is now explicitly tested rather than left implicit: `syn-break-failed-frames` keeps a
`shot_likely` *event* (so it matches at event level) while its *sequence* verdict is downgraded to
`motion_possible`, so it counts as a missed shot claim. The sequence-level and event-level tables
disagree there by design, and §15.4's numbers depend on that distinction.

Verification after the additions: `python3 -m unittest discover -s tests -p 'test_*.py'` ->
**444 tests OK (34.5 s)**; `cd overlay && python3 tools/check_static.py` -> OK (`cs=87 xaml=3
csproj=3 sln=1 namespaces=16 types=154 suites=23`). No tool changed behaviour apart from the two
defects above; no detector default changed; no new number is claimed.

What remains that needs no footage is low value and is deliberately not done: consolidating nine
phase sections of prose, or raising `baseline_detector.py` from 21 % (a Phase 4 training/evaluation
script documented as a command, not a library). Neither changes any answer this repository gives.
**The next useful step is the recording described in §15.7.**

## 16. Manual ball positions (cue and target) - UI feature, no detector change

**This is not Phase 12 and it is not detector work.** No detector, threshold, default or corpus was
touched, `tools/shot_events.py` is unchanged, no measurement was re-run and no accuracy is claimed.
The detectors keep doing exactly what Phases 6-11 measured. What is new is a *second input path* for
the two ball positions the app works with: the person clicks them on a captured table image.

Phase 11 stays closed as blocked on data (§15); §11's next steps are unchanged by this section,
because none of them can be started without a recording.

### 16.1 What was asked, and where it is implemented

| Requirement | Implementation |
|---|---|
| Click or tap a point on the table image | `Overlay.App/Views/BallPlacementWindow.xaml(.cs)`: one captured frame, `MouseLeftButtonDown` on the image canvas (a single touch tap promotes to it) |
| Assign the point as the cue ball or the target ball | the window's role radio buttons; the role is part of `ManualBallPosition` |
| Show the selected point clearly | `Overlay.App/Rendering/ManualPositionSurface.cs`: ring + dashed halo + crosshair + `cue (manual)` / `target (manual)` chip, drawn both on the image and on the overlay |
| Move, replace, clear | placing the same role again replaces it (one position per role); right-click clears the selected role; Clear cue / Clear target / Clear both |
| Use the manual coordinates for the rest of the app | `Core/Selection/PlacementCoordinateMapper.cs` projects the stored frame pixel to overlay DIPs; the control panel pushes it to `OverlayHost.ShowManualPositions`, starting the overlay first if it is not running |
| Do not run automatic detection for those balls | `BallPositionSet.BlocksAutomatic`: the button is disabled, `DetectCueAsync` refuses to start, and a cue claim already drawn is cleared |
| Automatic detection stays a separate option | the "Automatic detection" radio restores the detectors unchanged; stored clicks become inactive, are not drawn and are listed as "stored but not in use" |
| Make the active mode and the provenance obvious | mode line in the panel, per-role status text, `manual`/`automatic` wording from one place (`BallRoleText`), and a provenance chip on every marker |
| Clicks map correctly across screen sizes | pure fit + click mapping in `PlacementCoordinateMapper`, unit-tested at four panel sizes and two DPI scales |

The **target ball is designated by the person**. The app never chooses it, never proposes one and
computes no direction, contact point, physics or prediction from it - the same exclusion that has
applied since Phase 1.

### 16.2 Files added and changed

| File | Change |
|---|---|
| `overlay/src/Overlay.Core/Selection/BallPosition.cs` | **new**: `BallRole`, `BallPositionSource`, `BallPositionMode`, `BallRoleText`, `ManualBallPosition`, `BallPositionSet` |
| `overlay/src/Overlay.Core/Selection/PlacementCoordinateMapper.cs` | **new**: `ImageFit`, `OverlayManualBall`, and the pure fit / click / projection functions |
| `overlay/src/Overlay.App/Views/BallPlacementWindow.xaml`, `.xaml.cs` | **new**: the placement window (image host, role radios, status, clear buttons) |
| `overlay/src/Overlay.App/Rendering/ManualPositionSurface.cs` | **new**: the marker layer, used by both the window and the overlay |
| `overlay/src/Overlay.App/Services/BallPlacementService.cs` | **new**: captures the one frame, prunes to 8, deletes them on close |
| `overlay/src/Overlay.App/AppPaths.cs` | `PlacementDirectory` (`%LOCALAPPDATA%`, never in the repository) |
| `overlay/src/Overlay.App/Views/ControlPanelWindow.xaml(.cs)` | new "Ball positions (manual vs automatic)" group, mode handling, projection, cue-detection gating |
| `overlay/src/Overlay.App/Views/OverlayWindow.xaml(.cs)` | `ManualPositionSurface` layer, `ShowManualPositions` / `ClearManualPositions` / `SetManualLabelsVisible`, calibration layer hidden while markers are shown |
| `overlay/src/Overlay.App/Services/OverlayHost.cs` | `ShowManualPositions` / `ClearManualPositions` / `HasManualPositions` / `ManualPositionsChanged` |
| `overlay/src/Overlay.App/App.xaml.cs` | wires `BallPlacementService` into the control panel |
| `overlay/tests/Overlay.Core.Tests/BallPositionTests.cs` | **new** suite `BallPositionSelection`, registered in `Harness.cs` (23 -> 24 suites) |
| `overlay/tools/check_static.py` | two new check classes (handler signature, control-name), wider event-attribute coverage |

No file under `tools/` (Python) changed. No detector option, default or payload format changed.

### 16.3 The coordinate rule (why the click lands on the ball)

The frame is letterboxed into the panel with one scale and centred: `scale = min(panel/frame)`,
`offset = (panel - frame*scale)/2`. A click is measured from the panel corner, so

```
frame pixel = (panel point - offset) / scale
```

A click in the band beside the image is **refused with a message**, not clamped - clamping would
place a ball on an edge nobody clicked. From the frame pixel, the projection to the overlay is

```
desktop = captureOrigin + framePixel * (captureSize / frameSize)
overlay = (desktop - overlayOrigin) / dpiScale
```

Both scalings are derived, never assumed, because a capture may be a scaled copy of the region and
the overlay may sit at another origin or DPI. Tested property: the same table point maps to
`(960, 540)` of a 1920x1080 frame from a 800x600 panel, a 1600x1200 panel, a 600x800 panel and a
500x500 frame through a 1000x400 panel - i.e. the mapping is invariant to window size, which is the
"across screen sizes" requirement made checkable.

### 16.4 Exactly one source per ball

`BallPositionSet.BlocksAutomatic(role)` is true only when the mode is manual *and* a click exists for
that role. While it is true, automatic detection cannot supply that ball:

1. the `Detect cue` button is disabled and the cue status text explains why;
2. `DetectCueAsync` re-checks and returns before touching the detector (defence in depth);
3. a cue claim already drawn is cleared when the click arrives, so two sources are never on screen
   for the same ball.

Switching to automatic does not delete the clicks: they are kept, become inactive, are not drawn, and
are reported as "stored but not in use", so the two sources can be compared without losing work.

Two details keep the visible state and the stored state from disagreeing, both found while
re-reading the code after the first commit:

- **A click switches the shared set to manual, so the radio buttons follow it.** They are the visible
  statement of the active mode; leaving them on "Automatic detection" after a click would have made
  the panel contradict the markers on screen.
- **A marker starts the overlay if it is not running.** Projection needs a placed overlay origin, so
  refusing every position until the user happened to start the overlay by hand was a dead end.
Tracking is *not* suppressed, because track ids are anonymous measurements of every ball and never
claim a role; the panel says so in one line instead of silently merging.

### 16.5 Privacy and retention

The placement frame is a desktop screenshot and is treated like the other capture frames: written to
`%LOCALAPPDATA%\OverlayAssistant\placement\frames` (never inside the repository), pruned to the 8
newest, and deleted when the placement window closes. Positions are **not** persisted to settings: a
coordinate means nothing without the frame it was clicked on, and that frame is gone.

### 16.6 Verification done here

| Check | Command | Result |
|---|---|---|
| Python suite | `python3 -m unittest discover -s tests -p 'test_*.py'` | **458 tests, OK** (33.1 s) - 444 before the verification script, 14 of them new |
| Windows verification script, own tests | `python3 -m unittest tests.test_verify_windows` | **14 tests, OK** |
| Argument-count check (new) | injected faults in a copy of the tree | 3 real faults reported, 2 non-faults correctly silent, 1 511 call sites compared |
| Static C# review | `cd overlay && python3 tools/check_static.py` | **OK** - `cs=93 xaml=4 csproj=3 sln=1 namespaces=17 types=167 suites=24` |
| New check: handler signatures | injected fault in a copy of the tree (`RoutedEventArgs` -> `MouseButtonEventArgs`) | reported: `handler ClearCueButton_Click does not take (object sender, RoutedEventArgs e)` |
| New check: missing handler | injected fault (`SizeChanged="Host_SizeChanged"` -> `"Host_Resized"`) | reported: `handler Host_Resized missing in BallPlacementWindow.xaml.cs` |
| New check: control names | injected fault (`PinLayer` -> `PinnLayer`) | reported: `PinnLayer is used but no x:Name in BallPlacementWindow.xaml declares it` |
| Checker false positives | run over the untouched tree | none; the pre-existing `Nudge*Button` notes are unchanged |

`check_static.py` is not a compiler and the two new checks have stated blind spots: a typo that also
breaks the control suffix (`PinLayr`) or a `TextBlock` name is invisible to it. That is why the
Windows checklist in 16.7 exists.

### 16.7 Not verified (no SDK, no desktop here)

- **The C# has not been compiled or executed in this environment.** `dotnet`, `csc` and `msbuild` are
  absent, as in every earlier phase. The new suite's expectations were computed twice - by hand and
  with an independent Python calculation - so the *arithmetic* is cross-checked; the *code* is not.
- `dotnet build .\overlay\OverlayAssistant.sln -c Release` - expect 0 warnings, 0 errors.
- `dotnet run --project .\overlay\tests\Overlay.Core.Tests\Overlay.Core.Tests.csproj -c Release` -
  expect **24 suites**, `RESULT: PASS`, exit code 0.
- Windows checklist for the feature itself:
  1. Open the placement window: the captured frame appears letterboxed, not stretched.
  2. Resize the window and click the same ball again: the marker stays on that ball.
  3. Click in the grey band: the status line refuses the click and nothing is placed.
  4. Place the cue ball: a violet crosshair chip `cue (manual)` lands on the ball, **Detect cue** is
     disabled and the cue status text gives the reason; a cue drawn earlier is cleared.
  5. Place the target ball: a coral chip `target (manual)`; the overlay caption names both.
  6. Switch to **Automatic detection**: markers disappear, the cue button re-enables, the clicks are
     still listed as stored but not in use.
  7. Reopen the window (fresh capture): the previous clicks are dropped with a message, because they
     belonged to the previous frame.
  8. Close the window: the placement frame directory is empty.

### 16.8 Known limitations

- **Markers are projected on placement, clear and mode change only.** Moving the overlay afterwards
  leaves them at the old origin until the next of those actions; nothing re-locates them on a window
  move (the same limitation tracked balls have had since Phase 7).
- **A new capture drops the previous positions.** A click belongs to the frame it was made on, so
  re-capturing does not try to carry coordinates over - it clears and says so.
- **No keyboard or numeric entry**, and no snapping to a detected ball: the click is the coordinate.
- **The marker radius is a fixed marker size** (12 DIP), not a measured ball radius; a manual position
  says where a ball is, not how big it is.
- **Two balls only.** This is the cue/target pair the request describes; it is not a general
  annotation tool and it is not a replacement for tracking the rest of the table.

### 16.9 Windows verification: attempted here, blocked, and the exact run

The instruction was to build the solution on Windows with the .NET SDK, fix what breaks, and work
through the UI checklist. **None of that was possible in this environment, and none of it is claimed.**
The probes, so the blocker is checkable rather than asserted:

| Probe | Output |
|---|---|
| `uname -a` / `/etc/os-release` | `Linux e2b.local 6.1.158 ... x86_64` / `Debian GNU/Linux 12 (bookworm)` |
| `dotnet`, `msbuild`, `csc`, `mcs`, `mono`, `wine` | all `NOT FOUND` |
| `ls /usr/share/dotnet /usr/lib/dotnet /opt/dotnet` | no such file or directory |
| `apt-get download dotnet-sdk-8.0` | `E: Couldn't find any package ...` (no Microsoft feed reachable) |
| `api.github.com/repos/dotnet/sdk/releases/latest` | `tag v10.0.405 | assets: 0` - the SDK is not a release asset |
| PowerShell 7.4.6 linux tarball (would have bundled Roslyn, enough to compile the core in memory) | `curl` exit 35 at the redirect to `objects.githubusercontent.com` - blocked by the sandbox allowlist |
| npm `dotnet-sdk-2.0.0-linux` | .NET Core 2.0 SDK: C# 7.3, cannot compile file-scoped namespaces or nullable reference types |
| pypi `dotnetcore2` 3.1.23 | ".Net Core 3.1 runtime" - a runtime, no compiler |

Even with an SDK, `Overlay.App` cannot build off Windows: `net10.0-windows` plus `UseWPF` is refused
with NETSDK1100. So the WPF layer - windows, surfaces, host wiring - is **unbuilt and unrun**, and the
C# suites are **unexecuted**. Every claim in 16.6 about the C# remains a static claim.

Added so the Windows run is one command and its result is auditable:

- **`overlay/tools/verify_windows.py`** - runs `dotnet --list-sdks`, `dotnet build ... -c Release`,
  `dotnet run --project .../Overlay.Core.Tests.csproj -c Release`, the Python suite and
  `check_static.py`; fails fast at the first failing step, writes a timestamped log to `%TEMP%` (or
  `--log PATH`), then prints the eight-step UI checklist with the expected result of each. `--dry-run`
  prints the plan and touches nothing. Exit codes: 0 pass, 1 a step failed, 2 toolchain missing or not
  Windows - it refuses to run off Windows rather than pretending.
- **`tests/test_verify_windows.py`** - 14 tests over the plan, the checklist coverage, the exit codes,
  the log file and the fail-fast behaviour, using a fake runner so no process is started. Executed
  here: 14 tests OK.
- **`check_static.py`: argument-count check** for calls qualified by one of our own static classes.
  Overloads and default parameters are skipped, because a positional arity test is wrong there. 1 511
  call sites are compared; verified by injecting faults into a copy of the tree - three real faults
  were reported (`TryProjectAll` with 4 of 5 arguments, `PixelsToDips` with 1 of 2, `Check.Equal` with
  2 of 3) and two non-faults stayed silent (an optional-parameter call, a call inside a comment).

The run, from the repository root on Windows:

```
python overlay/tools/verify_windows.py
```

Expected: `AUTOMATED RESULT: PASS`, the log path, then the checklist. That log - with a tick or a
defect beside each of the eight steps - is the missing evidence. This section is not.
