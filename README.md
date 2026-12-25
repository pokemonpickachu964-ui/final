# Alaa-8ball-pool-source-exposed

Project summary (audits, phase status, detector status): [Documentation/PROJECT_SUMMARY.md](Documentation/PROJECT_SUMMARY.md)

I apologise for the name

Hello, this is just a fixed source i have nothing to do with him, atm. Have a nice day.

Photos:
https://cdn.discordapp.com/attachments/976573206360113162/983119408618692618/unknown.png
https://cdn.discordapp.com/attachments/979095925542776923/983115157246992394/unknown.png

How to use:
1. Open the sln file
2. Put Relase x64
3. do CTRL+B

I dont know if you need to update offsets anyway.

UPDATES:
V1.0 -> Posted This

---

## Windows overlay shell (.NET 10 / WPF)

An independent desktop overlay, added alongside the original C++ project (which is unchanged
and still builds only in Visual Studio / MSVC — see `Documentation/PROJECT_STATUS.md`).

| Path | What it is |
|---|---|
| `overlay/src/Overlay.App` | WPF shell: borderless, transparent, always-on-top overlay window plus a small movable control panel |
| `overlay/src/Overlay.Core` | Dependency-free logic: DPI/coordinate maths, settings, hotkey parsing, logging |
| `overlay/tests/Overlay.Core.Tests` | Console test runner (no NuGet packages, exit code is the result) |
| `overlay/OverlayAssistant.sln` | Solution for Visual Studio (optional — the CLI commands below are enough) |

The overlay draws a calibration test layer, a detected table boundary (Phase 6) and tracked balls
with ids (Phase 7). It captures the screen with GDI and calls the Python tools in `tools/`; it does
**not** read game memory, inject code, hook the game, send input, model physics or predict shots.

### Prerequisites

1. Windows 10 (build 17763 / 1809) or newer, or Windows 11.
2. The **.NET 10 SDK (x64)**: `winget install Microsoft.DotNet.SDK.10`, then confirm with
   `dotnet --list-sdks`.
   *Using an older SDK?* Change `net10.0-windows` to `net8.0-windows` in
   `overlay/src/Overlay.App/Overlay.App.csproj`, and `net10.0` to `net8.0` in
   `overlay/src/Overlay.Core/Overlay.Core.csproj` and
   `overlay/tests/Overlay.Core.Tests/Overlay.Core.Tests.csproj`.
3. No Visual Studio and no NuGet restore are required.

### Build

```powershell
cd C:\path\to\repo
dotnet build .\overlay\OverlayAssistant.sln -c Release
```

### Test

```powershell
cd C:\path\to\repo
dotnet run --project .\overlay\tests\Overlay.Core.Tests\Overlay.Core.Tests.csproj -c Release
```

The runner prints `RESULT: PASS` and exits `0`, or lists failures and exits `1`.

Without a .NET SDK (e.g. in a Linux container) the C# can only be reviewed statically:

```bash
cd overlay && python3 tools/check_static.py
```

### Run

```powershell
cd C:\path\to\repo
dotnet run --project .\overlay\src\Overlay.App\Overlay.App.csproj -c Release
```

or start the built executable directly:

```powershell
.\overlay\src\Overlay.App\bin\Release\net10.0-windows\OverlayAssistant.exe
```

### Defaults

- Overlay covers the primary monitor, transparent, click-through, always on top.
- Hotkeys: `Ctrl+Alt+O` show/hide overlay, `Ctrl+Alt+S` start/stop overlay (editable in the panel;
  registration failures and conflicts are reported in the panel and the log).
- Settings: `%LOCALAPPDATA%\OverlayAssistant\overlay-settings.json`.
- Log: `%LOCALAPPDATA%\OverlayAssistant\logs\overlay.log`.

### Not yet verified

Window behaviour (visibility, click-through, always-on-top, hotkey registration, DPI/resize
handling) can only be verified interactively on Windows. The checklist is in
`Documentation/PROJECT_STATUS.md` (§ Windows verification checklist).

---

## Table detection (Phase 6)

Scope of this phase: **screen capture and playable-boundary detection only** — no ball tracking,
no physics, no shot prediction, and still no game memory access, injection or gameplay input.

### How it fits together

| Component | Location | Runs where |
|---|---|---|
| Detector (colour models, gates, scoring, debug image, CLI) | `tools/table_detection.py` | Python 3 + numpy + opencv |
| Detector tests | `tests/test_table_detection.py` | Python (38 tests) |
| Capture → PNG (GDI `BitBlt` + DIB section) | `overlay/src/Overlay.App/Interop/GdiScreenCapture.cs` | Windows only, **unverified** |
| Detector client + payload validation + orchestration | `overlay/src/Overlay.Core/Detection/` | anywhere a .NET SDK exists |
| Capture request/region rules | `overlay/src/Overlay.Core/Capture/` | same |
| Boundary projection + amber overlay layer | `Overlay.Core/Detection/DetectionOverlayGeometry.cs`, `Overlay.App/Rendering/DetectionSurface.cs` | same / Windows |

Detection is implemented once, in Python. The desktop shell builds the command line, validates the
JSON and draws the result; it never invents a boundary. A capture failure stops the pipeline before
the detector runs, and a payload that claims `not_found` while carrying corners is rejected.

### Detector CLI

```bash
python3 tools/table_detection.py --input frame.png --json result.json --debug-png debug.png
python3 tools/table_detection.py --input frame.png --min-confidence 0.6 --captured-at 2026-12-25T10:00:00.000+00:00
python3 tools/table_detection.py --input frame.png --config config.json
```

| Exit code | `status` | Meaning |
|---|---|---|
| 0 | `found` | Boundary + confidence + timestamps returned |
| 2 | `not_found` | No table in this frame (never an error) |
| 3 | `invalid_input` | Unreadable frame, bad config, frame too small |
| 3 | `processing_error` | Unexpected failure while processing |

JSON fields: `status`, `found`, `confidence` (0–1), `boundary` (4 `[x, y]` corners, TL→TR→BR→BL,
frame pixels), `captured_at`, `processed_at`, `diagnostics`, `error`.

### Configuration

`--config config.json` (or `--min-confidence`) overrides these keys of `TableDetectionConfig`:

| Key | Default | Meaning |
|---|---|---|
| `colour_models` | teal, orange/wooden, blue, red, purple, bright green | HSV ranges (`hue_ranges`, `sat_min`, `val_min`, `val_max`) |
| `min_confidence` | 0.45 | Acceptance threshold |
| `min_area_frac` / `max_area_frac` | 0.05 / 0.98 | Cloth area limits (fraction of the frame) |
| `aspect_min` / `aspect_max` | 1.15 / 3.0 | Outline aspect limits |
| `min_frame_px` | 64 | Smallest accepted frame side |
| `min_fill`, `min_edge_support`, `min_uniformity` | 0.55 / 0.15 / 0.45 | Hard gates before scoring |
| `min_value_floor` | 40 | Absolute brightness floor (near-black pixels have meaningless hue) |
| `canny_auto`, `canny_low`, `canny_high` | true, 50, 150 | Edge detection for the edge-support term |
| `morphology_kernel`, `edge_tolerance_px`, `uniformity_max_std` | 9 / 4 / 45 | Mask cleanup and scoring detail |

The desktop shell reads two environment variables when it builds its default options:
`OVERLAY_DETECTOR_PYTHON` (interpreter, default `python`) and `OVERLAY_DETECTOR_MIN_CONFIDENCE`.

### Tests

```bash
# detector only
python3 -m unittest tests.test_table_detection -v      # 38 tests
# whole Python suite (unchanged modules stay green)
python3 -m unittest discover -s tests -p 'test_*.py'   # 73 tests
# C++ menu regression
g++ -std=c++17 -Wall -Wextra -Isrc/menu -o /tmp/menu_state_test \
    tests/menu_state_test.cpp src/menu/StubGameState.cpp src/menu/Settings.cpp src/menu/MenuLogic.cpp
/tmp/menu_state_test                                    # 56 checks, 0 failures
```

The .NET side cannot be built in the container this phase was developed in; the Windows commands
are in the overlay section above and in `Documentation/PROJECT_STATUS.md` §9.

### Using it in the app

1. Make sure `python` with numpy + opencv is on `PATH` (or set `OVERLAY_DETECTOR_PYTHON`).
2. Start the overlay app, put the table on the **primary monitor**.
3. Click **Capture & detect** in the *Table detection* group: the captured frame and a debug image
   are written to `%LOCALAPPDATA%\OverlayAssistant\captures\`, a found boundary is drawn as an
   amber quad with its confidence, and the calibration test layer is hidden while it is shown.
4. **Cancel** stops a capture or detection; **Clear detection** removes the quad and restores the
   calibration layer. "Not found" and capture/processing errors are reported in the status text and
   the log — neither ever draws a boundary.

### Supported conditions and limitations (from executed tests)

Verified on synthetic fixtures only: saturated teal, green, wooden/orange, blue, red and purple
cloth; 320×180–1920×1080 frames; brightness 0.45×–1.6×; rotated and perspective outlines; cloth
covering 5–98 % of the frame. Worst measured error is 6.2 px at 640 px width (perspective: 5.7 px).

Not verified / not supported: any real 8 Ball Pool frame (no real screenshots were available), grey
or white cloth, occluded cushions or HUD overlay regions, monitor selection UI (the API supports it,
the panel captures the primary monitor), and every Windows-only code path — GDI capture, monitor
enumeration, mixed-DPI coordinates, child-process control and the amber overlay are **unverified**
until the checklist in `Documentation/PROJECT_STATUS.md` §9 is executed on Windows.

## Ball detection and tracking (Phase 7)

Ball detection and multi-frame tracking only: no physics, no trajectory prediction, no shot advice,
no gameplay controls, and still no game memory access, injection or gameplay input.

### How it fits together

| Component | Location | Runs where |
|---|---|---|
| Per-frame ball detector (4 cue types, peeling, scoring, debug image, CLI) | `tools/ball_detection.py` | Python 3 + numpy + opencv |
| Multi-frame tracker (association, ids, tentative/active/lost, region shift) | `tools/ball_tracking.py` | Python 3 (pure stdlib) |
| Detector tests / tracker tests / shared fixtures | `tests/test_ball_detection.py`, `tests/test_ball_tracking.py`, `tests/ball_scene.py` | Python (73 tests) |
| Payload parsers, options, clients, session, coordinator, projection | `overlay/src/Overlay.Core/Tracking/` | anywhere a .NET SDK exists |
| Mint ball layer (`#id` chips + region outline) | `overlay/src/Overlay.App/Rendering/TrackingSurface.cs` | Windows only, **unverified** |
| Wiring, working directories, defaults | `overlay/src/Overlay.App/Services/BallTrackingService.cs` | Windows only, **unverified** |
| Static checker (this sandbox has no .NET SDK) | `overlay/tools/check_static.py` | Python 3 |

Detection and tracking are two independent modules: `ball_tracking.py` never reads a pixel and
`ball_detection.py` never keeps state between frames. Detection runs inside the playable region
found by `tools/table_detection.py` (Phase 6); no candidate outside that region plus a
`cushion_margin_frac` margin is ever reported. The shell builds command lines, validates JSON,
sequences the steps and draws — it never re-implements vision or association.

Ball identity is **colour family only** (`classification = "colour_family_only"`). Ball *numbers*
are not recognised and the UI never claims them.

### CLIs

```bash
# per-frame detection
python3 tools/ball_detection.py --input frame.png --json balls.json --debug-png debug.png
python3 tools/ball_detection.py --input frame.png --min-confidence 0.5 --max-balls 12
python3 tools/ball_detection.py --input frame.png --config config.json

# tracking a sequence (either payloads you already have, or frames it should detect itself)
python3 tools/ball_tracking.py --detections d0.json d1.json d2.json --json tracks.json
python3 tools/ball_tracking.py --frames f0.png f1.png --min-hits 2
```

| Exit | Detector `status` | Tracker `status` |
|---|---|---|
| 0 | `balls_found` | `tracked` |
| 2 | `no_balls` | `no_tracks` |
| 4 | `no_table` | — |
| 3 | `invalid_input`, `processing_error` | `detection_failed`, `invalid_input` |

Detector JSON: `status`, `found`, `count`, `balls[]` (`cx`, `cy`, `r`, `confidence`,
`colour_family`, `classification`, `sources`, `metrics`), `boundary` (4 corners or `[]`),
`table_status`, `table_confidence`, `expected_radius`, `captured_at`, `processed_at`,
`diagnostics`, `error`.

Tracker JSON: `frames[]`, `final` (`status`, `frame_index`, `timestamp`, `tracks[]` with `track_id`,
`cx`, `cy`, `r`, `state`, `confidence`, `colour_family`, `hits`, `misses`, `age`, `observed`,
`velocity`, plus `counts`, `region_shift`, `diagnostics`), `detections[]`.

### Configuration

`tools/ball_detection.py --config config.json` overrides `BallDetectionConfig` keys — the ones you
are most likely to touch:

| Key | Default | Meaning |
|---|---|---|
| `radius_scale` | 0.0148 | Expected ball radius as a fraction of the table's short side |
| `radius_tol_lo` / `radius_tol_hi` | 0.70 / 1.35 | Accepted radius band (a *prior*, not a hard size) |
| `min_radius_px` / `max_radius_px` | 3 / 90 | Absolute radius limits |
| `cushion_margin_frac` | 0.35 | Extra margin around the cloth quad that still counts as playable |
| `min_confidence` / `max_balls` | 0.35 / 16 | Acceptance threshold and hard cap |
| `segmentation_sat_min`, `bright_val_min`, `dark_val_delta` | 70, 195, 55 | The colour/brightness/dark cue thresholds |
| `circularity_min`, `area_fill_lo/hi` | 0.60, 0.45/1.60 | Shape and size gates |
| `cloth_like_distance`, `felt_val_tolerance` | 26.0, 28 | How aggressively cloth-coloured blobs are suppressed |
| `peel_enabled`, `peel_min_area_factor`, `peel_dedupe_frac` | true, 1.4, 1.1 | Splitting of touching balls |

`tools/ball_tracking.py --config config.json` (or `--min-hits N`) overrides `TrackerConfig`:
`gate_radius_mult` 2.5, `min_gate_px`/`max_gate_px` 12/200, `radius_ratio_max` 2.2,
`min_hits_active` 3, `max_misses_tentative` 1, `max_misses_before_lost` 2, `max_misses_lost` 8,
`velocity_smoothing` 0.4, `confidence_smoothing` 0.6, `enable_region_shift`, `region_shift_search_px`
80.0, `region_shift_min_px` 2.0, `min_confidence` 0.0.

The desktop shell reads `OVERLAY_DETECTOR_PYTHON`, `OVERLAY_BALL_MIN_CONFIDENCE`,
`OVERLAY_BALL_MAX_BALLS` and `OVERLAY_BALL_MIN_HITS` when it builds its default options.

### Tests

```bash
python3 -m unittest tests.test_ball_detection -v      # 38 tests
python3 -m unittest tests.test_ball_tracking -v       # 35 tests
python3 -m unittest discover -s tests -p 'test_*.py'  # 146 tests (Phase 6 + Phase 7)
g++ -std=c++17 -Wall -Wextra -Isrc/menu -o /tmp/menu_state_test \
    tests/menu_state_test.cpp src/menu/StubGameState.cpp src/menu/Settings.cpp src/menu/MenuLogic.cpp
/tmp/menu_state_test                                   # 56 checks, 0 failures
cd overlay && python3 tools/check_static.py           # C# static review (not a build)
```

### Using it in the app

1. Make sure `python` with numpy + opencv is on `PATH` (or set `OVERLAY_DETECTOR_PYTHON`).
2. Put the table on the **primary monitor**, start the overlay, and open the *Ball detection &
   tracking* group.
3. **Track one frame** captures a frame, detects balls inside the detected table region and tracks
   it. Mint circles with `#id` chips appear (solid = active, dim dashed = tentative, grey dashed =
   lost) inside a mint outline of the playable region, and the calibration test layer hides itself.
4. **Start continuous tracking** repeats this every 300 ms; ids stay stable because the shell
   replays the whole payload prefix into the stateless tracker.
5. **Clear balls** removes the circles and resets the session (ids restart at 1 — the log says so).
   **Show track IDs** toggles the chips without changing what is tracked.
6. A capture, detection or tracker failure keeps the previously drawn ids and says so in the status
   text: it is never shown as "no balls".

### Supported conditions and limitations (from executed tests)

Verified on synthetic fixtures only: every colour family alone and mixed, brightness 0.6–1.4×, six
cloth colours, frames 320×180–1920×1080, touching balls, a 15-ball rack (16 over-counted, tests
accept 13–17), 2-frame occlusion, 40 px capture-region jumps and a one-frame 40 px region shift.

Not verified / not supported: any real 8 Ball Pool frame (no real screenshots were available), ball
numbers or solid/stripe, heavy occlusion (cue stick, HUD, a hand over the balls), a rack counted
exactly, red balls on strongly lit red cloth (4/5), abrupt direction changes (a new id may be
issued), rotation/zoom of the capture region, monitor-selection UI, and every Windows-only path —
GDI capture in the loop, the 300 ms timer, two child processes per frame, the mint overlay layer and
mixed-DPI circle projection. All of these are **unverified** until the checklist in
`Documentation/PROJECT_STATUS.md` §10 is executed on Windows.

---

## Phase 8 — cue ball and cue stick (detection only)

`tools/cue_detection.py` answers exactly two questions about a captured frame: **which detected
ball is the cue ball**, and **where is the visible cue stick**. It reuses
`ball_detection.detect_balls` for the table region and the ball list, so no ball is detected twice.

It deliberately does **not** predict a shot, compute physics, suggest a target or send any input:
there is no memory read, no injection and no gameplay control in this phase either. The stick is
reported as a segment (endpoints, orientation, confidence, visibility), never as a direction of
travel.

### Statuses

| Status | Exit | Meaning |
|---|---|---|
| `cue_detected` | 0 | A cue ball was identified; `stick_status` says whether a stick was seen |
| `ambiguous` | 5 | Evidence exists but conflicts: two white balls, two sticks, a stick far from the ball |
| `no_cue` | 2 | The frame **was analysed** and held no cue ball and no stick |
| `no_table` | 4 | No playable region, so nothing was examined |
| `invalid_input` | 3 | Unreadable frame or bad configuration |
| `processing_error` | 3 | The detector failed on a valid frame |

`cue_ball_status` (`detected` / `ambiguous` / `not_found` / `not_attempted`) and `stick_status`
(`detected` / `partial` / `ambiguous` / `not_found` / `not_attempted`) are reported separately,
because they fail separately: a clear cue ball with no stick is a normal frame. `not_attempted`
marks a frame that was never analysed, so "we looked and found nothing" can never be confused with
"we never looked", and a failed frame is never a confident negative. `association` is
`tip_at_ball`, `line_through_ball` or `none` — image evidence only.

### How the cue ball is chosen

Every detected ball is scored from six weighted, configurable pieces of evidence: whiteness (low
saturation), brightness, internal uniformity (numbered balls have bands), the ball detector's colour
family, size agreement with the expected radius, and isolation from its neighbours. Ties within
`cue_ball_margin_min` make the answer `ambiguous`; nothing is assumed about position on the table.

**The cue ball is not assumed to be white.** `cue_ball_families` defaults to `("white",)`; a table
with a yellow cue ball uses `{"cue_ball_families": ["yellow"], "weight_whiteness": 0.0,
"weight_colour_family": 0.34}` — that configuration finds the yellow ball and is covered by a test.

### How the stick is fitted

1. A non-cloth mask is built over the playable cloth (rail and background excluded) with the balls
   removed, using configurable colour-distance and brightness-delta thresholds.
2. Long thin connected components are gated on length and width, and merged Hough segments from the
   same mask are grouped with them. Collinear pieces are fused (an occluder, a shadow or a ball in
   front of the shaft splits the mask) and the fused line is trimmed back to real mask pixels, so
   the reported endpoints sit on the stick instead of on the longest fragment.
3. The surviving candidates are scored on length, thinness, straightness, contrast and proximity to
   the cue ball; two candidates that agree on angle *and* offset are treated as one stick.
4. A stick whose end reaches the image border or the edge of the cloth is reported as `partial`
   with `truncated: true` and a `visible_fraction` below 1 — the endpoints are then the visible ones
   only. Disagreeing sticks make the frame `ambiguous`.

Configuration is a frozen `CueDetectionConfig` with a JSON round trip. The keys you are most likely
to touch:

| Key | Default | Meaning |
|---|---|---|
| `weight_whiteness` / `brightness` / `uniformity` / `colour_family` / `size` / `isolation` | 0.30 / 0.22 / 0.14 / 0.18 / 0.08 / 0.08 | Cue-ball evidence weights (normalised by their sum) |
| `cue_ball_families` | `["white"]` | Colour families accepted for the cue ball |
| `min_cue_ball_confidence` / `cue_ball_margin_min` / `cue_ball_ambiguous_floor` | 0.60 / 0.10 / 0.45 | Acceptance, tie margin and "we could not tell" floor |
| `stick_colour_distance_min` / `stick_value_delta_min` | 12 / 16 | How different from the cloth a stick pixel must be (lower = fainter sticks) |
| `min_length_radii` / `expected_length_radii` / `max_length_radii` | 4 / 18 / 45 | Stick length gates and the "full stick" reference, in ball radii |
| `max_width_radii` / `min_width_px` | 1.7 / 1.0 | Stick thickness limits |
| `min_stick_confidence` / `stick_margin` / `ambiguous_angle_separation_deg` | 0.55 / 0.10 / 25 | Stick acceptance and the disagreement rule |
| `partial_fraction` / `frame_border_px` | 0.45 / 2.5 | When a stick counts as partial / the border tolerance |
| `search_radii` / `association_max_offset_radii` / `tip_gap_max_radii` | 12 / 0.9 / 2.0 | How far from the cue ball a stick may sit and still be associated |

```bash
python3 tools/cue_detection.py --input frame.png --json cue.json --debug-png cue_debug.png
python3 tools/cue_detection.py --input frame.png --config cue_config.json --min-confidence 0.7 --quiet
```

`--debug-png` is a calibration aid only: the detection payload never contains debug output, and the
overlay keeps the two apart.

### Tests

```bash
python3 -m unittest tests.test_cue_detection -v        # 57 tests
python3 -m unittest discover -s tests -p 'test_*.py'   # 203 tests (Phases 2-8)
```

Fixtures live in `tests/cue_scene.py`: a table plus balls plus a stick with a known tip, butt, angle
and length, optional occluders, extra sticks and a lighting factor. The tests cover 12 stick angles
(0–165°), five stick colours, five cue-ball appearances plus a configured yellow cue ball, lighting
0.6–1.4×, stick lengths 5–35 radii, occluders at four positions, sticks running off the cloth,
two-white-ball and two-stick ambiguity, tables without a cue ball, and every failure status.

Measured on those renders (63 frames, no real screenshot involved): cue-ball centre error 0.60 px
(every frame), stick angle error median 0.09° / max 0.75°, endpoint error median 3.3 px / max
4.0 px on fully visible sticks (clipped sticks are reported as `partial` and excluded from that
number). These are numbers for *synthetic* frames only.

### Using it in the app

The control panel's **Cue ball & cue stick** group has **Detect cue** (capture one frame, detect,
draw), **Clear cue** and **Show cue labels**. Confirmed parts are drawn solid warm white (cue ball)
and solid maple (shaft); an uncertain cue ball and a partial, disputed or truncated stick are drawn
dashed and dimmer, with a `cue uncertain` / `stick partial` chip. A failure or a frame with no cue
draws nothing and says why in the status text — it is never shown as "no cue on the table".

### Known limitations

- Every measurement above comes from synthetic renders. **No real 8 Ball Pool screenshot was
  available**, so nothing here is a claim about accuracy on a phone capture or a video stream.
- A stick lying across a row of balls is not segmented: the ball discs and the stick merge and the
  frame is reported with the stick `not_found` (it is not reported as a wrong stick either).
- The cue-ball answer is relative: with two near-identical white balls the status is `ambiguous`,
  not a guess.
- Weak, low-contrast shafts are found through the mask thresholds; below roughly a 12-level colour
  difference from the cloth they are not found at all (tested only as "not found").
- Windows-only paths (GDI capture, the WPF cue layer, mixed-DPI projection, the control-panel
  buttons) are **unverified**: there is no .NET SDK in this environment, so the C# is reviewed
  statically (`overlay/tools/check_static.py`) and not compiled.
