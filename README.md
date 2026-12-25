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

---

## Phase 9 — shot events and session log

Two new, independent components turn the tracked ball positions into an event history:

| Component | File | Job |
|---|---|---|
| Shot-event detection | `tools/shot_events.py` | Decides whether the observed motion supports "a shot started", and now |
| Session logging | `tools/session_log.py` | Stores the answer in a bounded, non-blocking history |

Neither component looks at an image. Detection reads the *observations* the tracker already
produces (`ball_tracking.TrackingResult.to_dict()`) and, when a caller has one, the cue result
(`cue_detection.CueDetectionResult.as_dict()`). Logging knows nothing about detection: it stores any
entry with a status, a confidence and a timestamp. That separation is what makes each testable on
its own — the detector is tested on hand-built observation sequences, and the log on hand-built
entries as well as on real detector output.

No shot prediction, no physics, no target, no input, no memory read: the same exclusions as every
earlier phase.

### Statuses

| Status | Exit | Meaning |
|---|---|---|
| `shot_likely` | 0 | Sudden, lasting relative motion of several balls |
| `motion_possible` | 5 | Motion was seen, but the evidence does not support "shot" |
| `no_event` | 2 | The frames were analysed and nothing moved (or everything moved together) |
| `insufficient_data` | 4 | Too few usable frames to decide anything — no event is claimed |
| `invalid_input` | 3 | The observations could not be read |
| `processing_error` | 3 | The tracking stage failed, so nothing was decided |

Three rules keep a camera pan, a dropped frame, a tracker id swap or a shaky capture out of the
event list:

1. **Global motion is subtracted.** Each ball's displacement is measured against the median
   displacement of every commonly-tracked ball. A capture or scene shift moves all balls by the same
   vector, so the *relative* motion is ~0 and the step is reported as `global_motion` — possible
   scene motion, never a shot.
2. **The onset must be sudden.** The smoothed (EMA) relative speed is compared with the smoothed
   speed a few steps earlier. Motion that spends more than `max_onset_steps` steps climbing from
   "idle" to "moving" is `gradual` — a rolling ball, a drifting camera, a scene already in play.
3. **A burst must last.** `onset_steps` consecutive steps above the motion threshold are required;
   a one-frame spike is `short_burst`, and a single moving ball is `single_ball`, because one track
   jumping is far more often an artefact than a shot.

**Failures and uncertainty are explicit.** A frame whose tracking failed is counted in
`frames_failed`, breaks the step chain (no displacement is measured across it), closes any open
episode with `ended_by_failure`, and is never turned into "nothing moved". If failures exceed
`max_failure_fraction` of the input, a `shot_likely` answer is downgraded to `motion_possible`
(`reason="unreliable_input"`). With too little input the status is `insufficient_data` (or
`processing_error`) and the event list is empty — the status and the list can never contradict each
other.

### Confidence and evidence

Confidence is a weighted score in [0, 1] over four normalised pieces of evidence — smoothed relative
speed (0.34), suddenness ratio (0.30), number of moving balls (0.20) and cue-stick evidence (0.16).
When no cue payload is available the cue weight is removed and the rest is renormalised
(`diagnostics.cue_used = false`). The score saturates at `max_confidence` (0.95) because it is a
designed score, not a calibrated probability.

Cue evidence is a bonus, never a requirement: a stick visible as the balls start and gone afterwards
scores 1.0, a stick visible throughout 0.85, no stick in a cue payload that ran 0.25, no cue payload
at all renormalises. It is recorded per event (`stick_before`, `stick_after`, `cue_status`,
`cue_status_after`, `score`) so the reasoning can be re-read.

Every event records `event_id`, `status`, `kind`, `confidence`, `started_at`/`ended_at`,
`start_frame`/`end_frame`, `steps`, the moved tracks (`track_id`, colour family, `from`, `to`,
displacement in pixels and in ball radii), the cue evidence and an `evidence` dictionary with the
peak numbers that decided the verdict. `kind` is the most specific thing seen in the episode:
`sudden_motion`, `single_ball`, `gradual`, `short_burst`, `weak_onset`, `low_confidence`,
`already_moving` or `global_motion`.

### Configuration that matters

Distances are in **ball radii per step**, not pixels, so the thresholds do not change with the
captured table size. The defaults:

| Key | Default | Meaning |
|---|---|---|
| `min_frames` | 4 | Usable frames needed before any verdict |
| `min_common_tracks` | 2 | Balls tracked in both frames of a step |
| `history_steps` | 16 | Smoothed-speed history kept for the onset comparison |
| `min_ball_motion_radii` | 0.75 | A ball below this per step is not "moving" |
| `min_moving_balls` | 2 | Balls that must move at once |
| `idle_motion_radii` | 0.35 | Below this the scene is idle |
| `suddenness_ratio` | 2.5 | Current smoothed speed / earlier speed |
| `onset_steps` | 2 | Consecutive moving steps needed |
| `max_onset_steps` | 3 | Steps allowed to climb from idle to moving |
| `smoothing_alpha` | 0.5 | EMA weight of the newest step |
| `baseline_frames` | 3 | History the onset is compared against |
| `hold_frames` | 3 | Quiet steps before an episode is closed |
| `jitter_global_radii` | 0.75 | Shared shift that counts as scene motion |
| `jitter_relative_radii` | 0.35 | Relative motion still explained by that shift |
| `max_step` | 3 | Larger frame gaps are not measured across |
| `max_failure_fraction` | 0.5 | Failed-frame share that forces a downgrade |
| `max_consecutive_failures` | 2 | Failed run recorded as `consecutive_failures` in diagnostics |
| `gap_confidence_penalty` | 0.85 | Confidence factor per dropped frame in a step |
| `min_shot_confidence` | 0.55 | Below this a shot is not claimed |
| `ambiguous_confidence_floor` | 0.30 | Below this it is not even possible motion |
| `max_confidence` | 0.95 | Score saturation |
| `max_tracks_in_event` | 16 | Payload bound |

### Session logging

`SessionLog` keeps a bounded in-memory history and, when a path is given, appends one JSON object per
entry to a JSONL file:

- **Bounded in memory** by `max_entries` (200). Every eviction is counted in `dropped_entries`, so a
  truncated history is never presented as complete.
- **Bounded on disk** by `max_file_bytes` (1 MB): when the file grows past the cap the writer rewrites
  it with the newest lines that still fit, never more than `max_entries`.
- **Non-blocking**: `append()` takes a short lock and hands the serialised line to a bounded queue
  that a background thread drains. If the queue is full the line is dropped *and counted*
  (`dropped_file_entries`) instead of waiting, so a slow disk cannot stall capture or rendering. Only
  `flush()`/`close()` wait, and no capture path calls them.
- **No pixels**: entries hold a sequence number, timestamps, status, confidence, event id, frames,
  a one-line summary, the moved tracks (ids, from/to, distances), the cue-stick evidence when the
  detector had any (stick before/after, confidence, orientation, tip, association) and the evidence
  numbers. No image, no screenshot, no video and no frame path is ever stored.
  `include_positions=False` (CLI `--no-positions`) keeps the ids and distances and drops the
  coordinates; `include_evidence=False` drops the evidence dictionaries.
- **Size**: a cue-free break event is 1 961 bytes as JSON, 2 218 bytes with cue evidence (8 moved
  tracks) — small because it is numbers, ids and timestamps only.

The panel shows the status and the newest summaries; the file (when enabled) is the durable record.
Nothing is retained between runs in the app: the in-memory log starts empty every launch.

### Command line

```bash
# detect events in a window of tracking payloads
python3 tools/shot_events.py --tracking frames.json --json events.json
python3 tools/shot_events.py --input frames.json --cue cue.json --json events.json
python3 tools/shot_events.py --tracking frames.json --min-confidence 0.7 --config shot.json
# record the answer in a bounded log
python3 tools/session_log.py --input events.json --append-to session.jsonl --json summary.json
python3 tools/session_log.py --input events.json --keep 50 --no-positions --append-to session.jsonl
```

`--tracking` / `--input` accept `{"frames": [...]}`, a bare list, or one frame object; each frame is
either a tracking payload (with optional sibling `cue` and `timestamp`) or
`{"frame_index", "timestamp", "tracking", "cue"}`. Exit codes are the status table above
(`--min-confidence` above the confidence cap lifts the cap with it, so the override means what it
says).

### Tests

```bash
python3 -m unittest tests.test_shot_events     # 65 tests
python3 -m unittest tests.test_session_log     # 37 tests
python3 -m unittest discover -s tests -p 'test_*.py'   # 305 tests, whole Python suite
```

`tests/shot_scene.py` builds deterministic observation sequences — stationary, small per-ball
jitter, camera jitter, camera pan, sudden break, gradual ramp, single ball, id swap, one-step burst —
and helpers that drop frames, leave a large gap, mark tracks lost and replace frames with failures.
The tests cover positive, negative, ambiguous, damaged-input, configuration, payload, CLI and
integration cases, including a real pipeline test that renders frames, runs `ball_detection` and
`ball_tracking`, and expects the break to be found.

Behaviour of the detector on that matrix (all synthetic):

| Scenario | Status | Kind | Confidence |
|---|---|---|---|
| stationary | `no_event` | — | — |
| per-ball jitter, 2 px | `no_event` | — | — |
| camera jitter, 10 px | `motion_possible` | `global_motion` | 0.68 |
| camera pan, 8 px/frame | `motion_possible` | `global_motion` | 0.38 |
| sudden break | `shot_likely` | `sudden_motion` | 0.75 |
| gradual ramp | `motion_possible` | `gradual` | 0.64 |
| a single ball | `motion_possible` | `single_ball` | 0.42 |
| id swap | `motion_possible` | `short_burst` | 0.76 |
| one-step burst | `motion_possible` | `short_burst` | 0.63 |
| break, 1 dropped frame | `shot_likely` | `sudden_motion` | 0.75 |
| break, 6-frame gap | `motion_possible` | `short_burst` | 0.55 |
| break, 2 tracks lost | `shot_likely` | `sudden_motion` | 0.69 |
| break, 2 failed frames | `shot_likely` | `sudden_motion` | 0.75 |
| break + cue stick withdrawn | `shot_likely` | `sudden_motion` | 0.79 |
| break, 11 of 20 frames failed | `motion_possible` | `sudden_motion` | 0.75 (downgraded) |

Detection on a 12-frame window takes a median of 0.70 ms (max 1.12 ms) on this machine; the log
absorbs 2 000 results (4 000 entries, against a 500-entry cap) in 46 ms — ≈43 000 results/s — with no
file I/O on the calling thread.

### Using it in the app

The control panel's **Shot events & session log** group buffers every tracked frame automatically
(cheap, in-memory), then:

- **Analyse window** runs `tools/shot_events.py` over the buffered frames and shows the verdict;
- **Analyse after each tracked frame** does the same automatically once a frame is tracked;
- **Show event panel** toggles the overlay's session-history panel — a small slate text panel in the
  top-right corner with a coloured status bar per entry. It is text, not geometry, so it cannot be
  mistaken for tracked balls (mint circles), the cue stick (warm shaft), the table boundary (amber
  polygon) or the calibration fixture (blue test rings), and the fixture hides itself while it is on
  screen;
- **Clear log** empties the history (sequence numbers keep counting up).

The verdict, the counts and the newest entries are also written to the panel's status text, so
nothing depends on the overlay being visible.

### Known limitations

- Every number above is synthetic. There is no real 8 Ball Pool capture in this repository, so the
  behaviour on real HUDs, motion blur, compression artefacts and a real break is unknown.
- A per-ball independent tracking error larger than `min_ball_motion_radii` (0.75 radii) is
  indistinguishable from a ball moving: the detector assumes one tracker, one scene.
- A gap larger than `max_step` frames is never measured across, so a shot whose whole onset falls
  inside a long gap is reported as `motion_possible`, not `shot_likely`.
- A global drift below `jitter_global_radii` (0.75 radii per step) is reported as `no_event`: the
  threshold bounds what counts as scene motion at all.
- Confidence is a designed score, not a probability: it saturates at 0.95 and was not calibrated
  against labelled footage.
- The event boundary (`hold_frames`) is a fixed quiet window, not a model of when a table comes to
  rest; a very slow roll can split one shot into two episodes.
- Everything Windows-only (the WPF panel, `SessionLog`, the client, the frame window, the overlay
  panel) is **unverified**: there is no .NET SDK in this environment, so the C# is reviewed
  statically and not compiled.

---

## Phase 10 — validating shot events on real captures

Phase 9 shipped a detector and measured it only on synthetic scenes. This phase builds the
machinery to measure it on **real captures**, runs it on the real frames that are already in this
repository, and reports what the numbers actually are. **No detector threshold, rule or default was
changed in this phase**: the point was to measure before tuning, and the measurement says a real
recording with strikes in it is still missing before any tuning would be justified.

### What was added (tooling only)

| Tool | Job |
|---|---|
| `tools/capture_corpus.py` | Turn captured frames into a corpus: sequences, splits, hashes, storage policy |
| `tools/label_corpus.py` | Write, check and summarise human labels; render a contact sheet to label from |
| `tools/replay_events.py` | Replay a corpus through the existing pipeline and the Phase 9 detector |
| `tools/evaluate_events.py` | Score detections against labels: matrix, precision, recall, FPR, timing |
| `tools/eval_fixtures.py` | Build the synthetic fixture corpus with construction-derived labels |

The Phase 9 components are untouched: the replay calls `ball_detection`, `ball_tracking`,
`cue_detection` and `shot_events` exactly as the application does.

### The data

**Real captures (10 sequences, 100 frames).** The frames are already in this repository: the CC BY
4.0 Roboflow "8-ball detector" export (`train/`, `valid/`, `test/`) recorded from three source
videos — a gameplay highlight reel with table-skin transitions, a screen recording of the game's
table-skin carousel, and an edited break video. Consecutive file numbers are consecutive captured
frames, so ten-frame windows are real capture windows. Splits: **dev** = five windows, **holdout** =
five windows, recorded in `Documentation/Phase10/spec_real.json` and in the corpus.

What this footage is *not*: it is edited, its sampling stride and frame rate are not recorded
anywhere, and every window falls between two strikes — the export simply does not contain a frame
pair straddling a cue ball being struck inside one stable scene. So the real half of this phase can
measure **false positives**, not recall.

**Synthetic fixtures (13 scenes, 137 payload frames).** Payload-only sequences from
`tests/shot_scene.py`, with labels taken from how each scene is constructed (never from the
detector): stationary, per-ball jitter, camera jitter, pan, id swap, gradual roll, single ball,
one-step burst, break, and four break variants (dropped frame, cue stick withdrawn, eleven failed
frames, a gap larger than `max_step`). Splits: **dev** 9, **holdout** 4. They exist to prove the
evaluator reports known numbers, and to keep the Phase 9 tests working on the same scenes.

### Labels

`tools/label_corpus.py` writes a separate file that is bound to the corpus by **name and
fingerprint**, so a changed frame set cannot silently keep old labels. Each label records the status
(`shot` / `motion` / `no_event` / `ambiguous`), the first frame that shows the event, how uncertain
the labeller is about that frame (`onset_tolerance`), the labeller's own certainty, who labelled it,
when, by what method, and a note. The validator rejects a label file that quotes the detector: keys
such as `kind`, `event_id`, `confidence`, `prediction` or `events` are refused outright.

Real labels were made from the ten-frame contact sheet of each window at 0.28 scale
(`contact-sheet`), cross-checked against the dataset's own per-frame ball annotations where the
scene did not cut, and the detector was not consulted. Nine windows are `no_event` (identical ball
layout within a skin; scene transitions but no strike) and one is `ambiguous` (frames 2–4 are a
zoomed view where a camera zoom cannot be told apart from ball motion).

### Metrics, and how the awkward cases are handled

* **Sequence level** – expected class from the label against predicted class from the detector
  status (`shot_likely` → `shot`, `motion_possible` → `motion`, `no_event` → `no_event`), as a 3×3
  matrix, per split and per scenario tag.
* **Shot claim** – the binary question the application answers: `shot_likely` on a `shot` label is a
  true positive, on `motion`/`no_event` a false positive; FPR is false positives over all labelled
  negatives.
* **Event level** – a predicted event matches the labelled onset when
  `|start_frame − onset_frame| ≤ 2 + onset_tolerance` frames; extra events are false positives, an
  unmatched positive is a false negative.
* **Timing error** – signed and absolute onset error in frames for matched events (milliseconds are
  added only when the capture states an fps, which this footage does not).
* **Abstentions** (`insufficient_data`, `invalid_input`, `processing_error`) are counted separately
  and never scored as a correct negative or a false negative.
* **Ambiguous labels** are excluded from every precision/recall denominator and reported with what
  the detector said about them.
* **Missed and dropped frames** are carried in `counts` (`frames_failed`, `dropped_frames`);
  a sequence with more than 20 % failed frames is flagged `damaged` and the metrics are also
  reported for the clean subset only.

### Results — real captures

| Metric | Value |
|---|---|
| sequences / frames | 10 / 100 (dev 5, holdout 5) |
| labels | 9 `no_event`, 1 `ambiguous` |
| detector verdicts | 10 × `motion_possible`, 11 events (7 `single_ball`, 4 `short_burst`) |
| **`shot_likely` claims** | **0** |
| shot precision / recall | n/a (nothing claimed) / **not measurable** (no labelled positive) |
| false-positive rate (shot claim) | **0.000** |
| sequence accuracy | **0.000** (all 9 labelled `no_event` windows were reported as `motion`) |
| event precision | 0.000 (9 extra events, none matched) |
| timing error | n/a (nothing matched) |
| tracking failures | 8 of 100 frames |

Read carefully, that is two results, not one. On this footage the detector **never claims a shot** —
the safety-critical answer holds on 100 real frames, including skin transitions, HUD overlays,
JPEG compression and hard cuts. But it reports *possible motion* on every window, including the
windows where nothing but the skin changed: with the exported sampling every step moves the balls by
tens of pixels, `peak_global_radii` reaches 7.3 ball radii in a single step, and the "relative
motion" that survives the median subtraction is still above the motion threshold. Sequence accuracy
is 0 % for that reason, and it is the honest number.

### Results — synthetic fixtures (reported separately, never pooled)

| Metric | Value |
|---|---|
| sequences / frames | 13 / 137 (dev 9, holdout 4) |
| labels | 5 `shot`, 3 `motion`, 5 `no_event` |
| sequence matrix | shot 3→shot, 2→motion; motion 3→motion; no_event 2→no_event, 3→motion |
| sequence accuracy / macro F1 | 0.615 / 0.622 |
| shot claim | tp 3, fp 0, fn 2 → precision **1.000**, recall **0.600**, FPR **0.000** |
| event level | 7 of 8 positive sequences matched, 3 extra events, precision 0.700, recall 0.875 |
| timing (frames) | 7 matches, signed mean −0.57, absolute mean 1.14, absolute max 2 |
| per split | dev accuracy 0.667, recall 1.000; holdout accuracy 0.500, recall 0.500 |

Both missing positives are the deliberately damaged windows (eleven failed frames; a gap larger than
`max_step`). The systematic −1 frame bias comes from two different conventions: a label names the
first frame that shows the change, the detector names the step in which it was seen. That is
documented rather than hidden by shifting a number.

### Reproducing it

```bash
# 1. the real corpus (hashes the 100 frames already in the repository; writes no image)
python3 tools/capture_corpus.py build --spec Documentation/Phase10/spec_real.json \
    --out Documentation/Phase10/real/corpus.json
python3 tools/capture_corpus.py verify --corpus Documentation/Phase10/real/corpus.json
python3 tools/capture_corpus.py list --corpus Documentation/Phase10/real/corpus.json

# 2. labels (checked, never written by a tool)
python3 tools/label_corpus.py validate --corpus Documentation/Phase10/real/corpus.json \
    --labels Documentation/Phase10/real/labels.json
python3 tools/label_corpus.py summary --corpus Documentation/Phase10/real/corpus.json \
    --labels Documentation/Phase10/real/labels.json

# 3. the replay: frames -> payloads -> detections (about 2.5 minutes for 100 frames)
python3 tools/replay_events.py replay --corpus Documentation/Phase10/real/corpus.json \
    --out Documentation/Phase10/real/run

# 4. the evaluation, and the committed report
python3 tools/evaluate_events.py --suite Documentation/Phase10/suite.json \
    --json Documentation/Phase10/metrics.json \
    --markdown Documentation/Phase10/evaluation_report.md

# 5. the synthetic half (payloads only, no images, seconds)
python3 tools/eval_fixtures.py --out Documentation/Phase10/synthetic
python3 tools/replay_events.py replay --corpus Documentation/Phase10/synthetic/corpus.json \
    --out Documentation/Phase10/synthetic/run

# 6. detection only, from the recorded payloads (no images, deterministic)
python3 tools/replay_events.py redetect --run Documentation/Phase10/real/run --out /tmp/redetect
```

The committed `Documentation/Phase10/` holds the corpora, the labels, the recorded payloads, the
detections and the generated report, so the evaluation can be re-run without the images and without
re-running the vision pipeline.

### Privacy and storage

* **No new pixels were stored in this phase.** The real frames were already in the repository; the
  corpus records their paths and SHA-256, and `verify` proves they are unchanged. The evaluation
  reads payloads and detections only and opens no image.
* A future capture is ingested with `build --from-capture DIR`, where `DIR` is the directory the
  operator chose to record into; `capture.json` may carry `fps`, `started_at`, `region`, licence and
  a description. That directory is the original storage — the tool copies nothing.
* `copy-raw --dest DIR` is the only way this tooling writes an image, it is opt-in, it writes a
  manifest of exactly what it copied, and `clean --raw-dir DIR --yes` deletes exactly those files
  and nothing else (a directory with no manifest is refused).
* What is committed is JSON only: `corpus.json`, `labels.json`, `payloads/*.jsonl`,
  `detections/*.json`, `metrics.json` and the report — sequence ids, frame paths, hashes, track ids,
  positions and evidence, with no pixels, no screenshots and no video.
* Contact sheets are a labelling aid written wherever the caller asks; they are not part of a corpus
  and the ones used here were written to `/tmp` and deleted.

### Coverage, and what is still blocked

Represented in the real corpus: gameplay HUD over the table, three table skins, hard cuts, skin
rotation transitions, JPEG compression of the export, cue stick visible while aiming, a rack intact
and a rack spread.

**Not represented, and therefore not tested:** stroke motion blur (no strike is in the footage),
white-ball clusters, streaming or console video compression, a real 1080p capture grid, and a
continuous unedited recording. No accuracy claim beyond the tables above is made for any of them.

The next step is blocked on data, not on code. The exact recording needed:

1. a continuous screen recording of 8 Ball Pool, **unedited**, ≥ 3 minutes, constant table skin;
2. the capture rate and resolution stated (or `capture.json` written by the capture path);
3. at least **3 breaks and 5 ordinary shots**, with the cue stick visible while aiming;
4. ideally a second recording at a different resolution and skin, for the holdout split;
5. permission/licence to keep the recording, or the frames deleted after the replay (the labels and
   the payloads are enough to re-run the evaluation).

With that, `build --from-capture` ingests it, the same labels and the same evaluator produce recall
and timing error for the first time, and only then is tuning on the dev split meaningful.

### Tests

```bash
python3 -m unittest tests.test_capture_corpus    # 30 tests
python3 -m unittest tests.test_label_corpus      # 25 tests
python3 -m unittest tests.test_evaluate_events   # 25 tests
python3 -m unittest discover -s tests -p 'test_*.py'   # 385 tests, whole Python suite
cd overlay && python3 tools/check_static.py      # unchanged: cs=87 ... suites=23, OK
```

The 305 Phase 9 tests are untouched and still pass; the 80 new tests cover the corpus builder
(grouping, hashing, splits, storage policy, cleanup, verification), the label format (its rules and
its refusal of detector vocabulary) and the evaluator (every cell of the matrix, abstentions,
ambiguous exclusion, timing tolerance, damaged sequences, grouping, refusals, determinism).

### Known limitations

- Ten real windows and 100 frames is a small sample, and **no labelled positive exists in it**:
  recall, timing error and precision on real footage are not measurable from this data.
- The real footage is edited and its capture rate is unknown, so "one step" there is not one frame
  of gameplay; the detector's per-step thresholds were designed for a live capture.
- Labels are one person's reading of a contact sheet, cross-checked against dataset annotations.
  There is no second labeller, so no inter-labeller agreement is reported.
- The evaluator's `+2 frames` matching tolerance is a choice, not a measurement; the timing error is
  reported separately so the choice is visible.
- Only the `shot_likely` path was exercised by synthetic positives; real positives remain untested.
- Windows/.NET code is unchanged in this phase and stays **unverified** (no SDK here).

---

## Phase 11 — validating on continuous real captures (closed: blocked on data)

> **Status: closed as blocked on external data**, at the operator's direction. No licensed gameplay
> recording is available to this project, so Phase 11 cannot finish, **no Phase 12 detector tuning
> will be attempted**, and no real-world accuracy is claimed. The detector, its defaults and every
> Phase 10 number are unchanged. The tooling below stays for the day a recording exists; what could
> still be done without footage was done instead (see "Closing the phase" at the end).

The phase was asked to measure shot-event detection on **continuous, permitted gameplay recordings**
with real strikes in them. **No such recording exists in this environment and none was invented.**
What the phase added is the intake and acceptance tooling a real recording needs, the evidence that
the existing corpus fails the capture requirements, and a re-verified baseline.

### The footage search, and why it came up empty

| Source | Result |
|---|---|
| This repository | No video file of any kind (`*.mp4`, `*.mov`, `*.avi`, `*.mkv`, `*.webm`, `*.gif`): none found. The only real footage is the Roboflow **JPEG export** already used in Phase 10. |
| That export | Edited highlight reel, a skin-preview screen recording and an edited break video; no fps, no sampling stride, no strike inside one stable scene (Phase 10 §14.5). Its frames are also *inside* the repository, which the capture requirements forbid for raw footage. |
| Network | This sandbox reaches package and git hosts only. Third-party gameplay clips are not licensed for reuse by me, and claiming permission I cannot verify would be fabrication. |
| Direct capture | The sandbox has no display and no game; it cannot record gameplay at all. |

So the six requirements from `PROJECT_STATUS.md` §14.7 (continuous, unedited, ≥ 3 min, stated fps and
resolution, ≥ 3 breaks + ≥ 5 shots, permission, second recording for holdout) are still unmet, and
**no precision, recall or timing number for real strikes is claimed anywhere in this repository.**

### What the phase did deliver

1. **A recording intake** — `capture_corpus.py build --from-video FILE --frames-dir DIR`. It decodes
   a recording to PNG frames under a directory the operator names, records the container's frame
   rate, the sampled rate, the stride, the duration, resolution, the source video's SHA-256, the
   licence, the permission, and a retention decision. It is the only path in this toolchain that
   turns footage into files, and it never writes into the repository by default.
2. **An acceptance gate** — `capture_corpus.py accept --corpus … [--labels …]`. Eleven checks, each
   `pass` / `fail` / `unknown`, exit code 1 unless every one passes: structural validity, real
   provenance, stated capture rate, stated resolution, ≥ 180 s of capture, recorded permission or
   licence, frames outside the repository, recorded retention, both dev and holdout windows, a
   recording id per window, and labels carrying ≥ 3 breaks and ≥ 8 shots. An `unknown` is not a pass.
3. **Retention that can actually delete** — `capture_corpus.py purge --corpus … --yes` removes
   exactly the frames the corpus lists, only when the corpus records `retention.allow_delete`, and
   refuses a directory inside the repository. Stray files in the operator's directory are kept.
4. **Per-recording reporting** — the evaluator now groups by `recording` as well as by split and
   scenario, so a multi-recording dev/holdout study reports per recording.
5. **A verification fix** — `verify` now resolves payload-only paths against the corpus root; the
   synthetic corpus previously reported its payloads as missing (a Phase 10 defect, no metric
   affected).

### The gate applied to what we already have

Running the Phase 10 corpora through `accept` shows exactly why they cannot stand in for a real
validation recording (full output in `Documentation/Phase11/acceptance_phase10_real.json`):

| Requirement | `real_captures_v1` |
|---|---|
| structural validity | pass |
| real capture data | pass |
| capture rate stated | **unknown** (the export records no fps) |
| resolution stated | pass (1216×684) |
| ≥ 180 s of capture | **unknown** (no duration) |
| permission or licence | pass (CC BY 4.0) |
| frames outside the repository | **fail** (the export lives in the checkout) |
| retention recorded | **unknown** |
| dev and holdout windows | pass |
| a recording id per window | **fail** |
| ≥ 3 breaks and ≥ 8 shots labelled | **fail** (0 shot labels) |

That is the blocker in one table: the corpus is real, but it is edited, small, of unknown frame
rate, stored in the repository, and contains no labelled strike.

### Baseline preserved and re-verified (`Documentation/Phase11/baseline_reproduction.json`)

| Check | Result |
|---|---|
| `real_captures_v1` frame hashes | 100 checked, 0 missing, 0 changed |
| `synthetic_scenes_v1` payloads | 13 checked, 0 missing, 0 changed |
| detections re-derived from committed payloads | 10/10 real and 13/13 synthetic identical |
| evaluation re-run | Phase 10 metrics reproduce exactly (only new `per_recording` fields added) |
| detector source and defaults | unchanged |

The Phase 10 report and metrics in `Documentation/Phase10/` were regenerated with the Phase 11
tooling; the numbers are byte-identical apart from the added grouping fields.

### What to do the moment a recording exists

```bash
# 1. extract frames OUTSIDE the repository, recording provenance and retention
python3 tools/capture_corpus.py build --from-video /media/dev-session.mp4 \
    --frames-dir ~/captures/dev-session --recording dev-001 --split dev --step 1 \
    --licence "recorded by the operator" --permission "self-recorded" \
    --retain-until 2027-01-31 --allow-delete --out Documentation/Phase11/dev-001/corpus.json

# 2. same for the holdout recording (a different session/skin), --split holdout
# 3. window it, label it, replay it, evaluate it
python3 tools/label_corpus.py init --corpus …/corpus.json --out …/labels.json --labeller "…"
python3 tools/label_corpus.py contact-sheet --corpus …/corpus.json --sequence … --out /tmp/sheet.jpg
python3 tools/label_corpus.py validate --corpus …/corpus.json --labels …/labels.json
python3 tools/replay_events.py replay --corpus …/corpus.json --out …/run
python3 tools/evaluate_events.py --suite <suite with a dev and a holdout entry>

# 4. the gate: it must print ACCEPTED before any number is reported as validation
python3 tools/capture_corpus.py accept --corpus …/corpus.json --labels …/labels.json

# 5. when the analysis is done and the retention date has passed
python3 tools/capture_corpus.py purge --corpus …/corpus.json --yes
```

The intake path itself was exercised end-to-end on a **generated colour-ramp video** (30 frames,
10 fps, 320×240) purely to prove the plumbing: extraction with `--step 2`, `capture.json` metadata,
a corpus with `sampled_fps` 5.0 and `duration_s` 6.0, a gate that correctly refused it (duration,
splits, labels) and a `purge` that removed exactly its 30 frames. That video is a test fixture, not
footage, and it is not committed; the unit tests build their own in a temporary directory.

### Privacy and retention

* Raw footage stays where the operator put it, outside the repository; the corpus stores paths,
  hashes and metadata only, and the gate fails a corpus whose frames resolve inside the checkout.
* `capture.json` records `retention.delete_after` and `retention.allow_delete`; nothing is deleted
  without `purge --yes`, and `purge` deletes only the listed frames.
* Nothing in this phase added a pixel to the repository: the artefacts are JSON (acceptance output
  and baseline reproduction).

### Tests

```bash
python3 -m unittest tests.test_capture_corpus    # 54 tests
python3 -m unittest tests.test_evaluate_events   # 26 tests
python3 -m unittest tests.test_replay_events     # 26 tests
python3 -m unittest tests.test_eval_fixtures     # 8 tests
python3 -m unittest discover -s tests -p 'test_*.py'   # 444 tests, whole Python suite
cd overlay && python3 tools/check_static.py      # unchanged: cs=87 … suites=23, OK
```

New coverage: video extraction (stride, fps override, frame cap, bad input), provenance and
retention metadata, every acceptance check passing and failing, `purge` confirmation and retention
refusal, purge refusal inside the repository, per-recording grouping, payload-only verification, and
a guard that the committed Phase 10 metrics still reproduce.

### Known limitations

- **Real-strike validation remains blocked.** No accuracy claim is made about breaks, ordinary shots,
  motion blur, white-ball clusters, streaming compression or a live 30 fps capture.
- The acceptance gate checks that the *evidence a recording needs* is present; it cannot check that
  the frames really contain three breaks — that is what the labels and the human review are for.
- The intake keeps every n-th frame as a PNG; it does not decode audio, and it trusts the container
  for fps unless `--fps` overrides it.
- Windows/.NET remains **unverified** (no SDK here); the exact commands are unchanged:
  `dotnet build .\overlay\OverlayAssistant.sln -c Release` and
  `dotnet run --project .\overlay\tests\Overlay.Core.Tests\Overlay.Core.Tests.csproj -c Release`.

### Closing the phase: what was done instead

With footage off the table, the only work worth doing was to make what already exists harder to
regress. A line-tracer run over the whole suite (a throwaway script, not committed) ranked the tools
by what the tests actually execute and found the real gap: **`tools/replay_events.py` had 0 % test
coverage and `tools/eval_fixtures.py` 0 %** — the two modules that carry the reproducibility claim
of Phases 10 and 11. They had only ever been exercised by hand.

| Module | Before | After |
|---|---|---|
| `tools/replay_events.py` | 0.0 % | **95.0 %** |
| `tools/eval_fixtures.py` | 0.0 % | **97.6 %** |
| `tools/capture_corpus.py` | 89.3 % | 89.4 % |
| `tools/evaluate_events.py` | 88.3 % | 88.3 % |
| all of `tools/` | 78.6 % | **84.5 %** (7 052 / 8 344 executable lines) |

`tests/test_replay_events.py` (26 tests) now pins the stage that turns frames into payloads and
payloads into detections: payload round-trip and byte stability, timestamp derivation (recorded,
rate-derived, absent), detector-config sources and refusals, `stable_detection` dropping
`processed_at`, two replays producing identical payload and detection bytes, `--only`/`--limit`
selection, missing payloads, the vision stage on generated frames with and without cue evidence, and
`redetect` (reproduction, override, wrong-directory refusal, CLI).

`tests/test_eval_fixtures.py` (8 tests) freezes the synthetic baseline the Phase 10 report quotes:
13 scenes, shot precision 1.000, recall 0.600, FPR 0.000, 7 of 8 positives matched, accuracy 0.6154,
dev recall 1.000 / holdout 0.500, and one damaged window. It also documents a subtlety the prose had
left implicit: the eleven-failed-frames scene keeps a `shot_likely` event (so it matches at event
level) but its sequence verdict is downgraded, so it counts as a missed shot *claim* — the two tables
disagree there on purpose.

No defect was found in `replay_events.py` while writing these tests — the gap was the total absence
of tests, not wrong behaviour. The one real defect of this class, `verify` failing to resolve payload
paths, was already found and fixed during Phase 11 proper. **No tool changed behaviour in this
round.**

What remains that needs no footage is low value and was deliberately not done: further prose
consolidation of nine phase sections, or a wider unit-test sweep of the Phase 2–4 detection tools
(`baseline_detector.py` sits at 21 % because it is a training/evaluation script documented as a
command, not a library). Neither changes any answer this repository gives. **The next useful step is
the recording.**

## Manual ball positions (cue and target)

A second way to supply the two ball positions the application works with. If the detector is wrong,
the table is not recognised, or you simply know where the balls are, you place them yourself: one
click on a captured table image per ball. Detection stays available as a separate option, and the two
sources are never mixed for the same ball.

| Requested behaviour | Where it lives | What happens |
|---|---|---|
| Click or tap a point on the table image | `Views/BallPlacementWindow.xaml(.cs)` | One captured frame is displayed; a click on it is mapped to a frame pixel |
| Assign the point to the cue ball or the target ball | the window's role radio buttons | The point is stored as the selected role |
| Show the selected point clearly | `Rendering/ManualPositionSurface.cs` | Violet ring, crosshair and a `cue (manual)` chip; coral for the target. Drawn on the image and on the overlay |
| Move, replace or clear a selection | click the same role again (moves), right-click (clears the selected role), or the Clear buttons | One position per role, never two |
| Use the manual coordinates for the rest of the app | `Core/Selection/ManualBallPosition.cs`, `Core/Selection/PlacementCoordinateMapper.cs` | The stored frame pixel is projected to the overlay through the capture rectangle and the overlay DPI |
| Do not run automatic detection for those balls | `BallPositionSet.BlocksAutomatic`, the control panel, `DetectCueAsync` | Cue detection is disabled *and* refuses to run, and a drawn cue claim is withdrawn |
| Keep automatic detection as a separate option | the "Automatic detection" radio button | The detectors behave exactly as before; stored clicks are kept but not used and not drawn |
| Say which mode is active and where a position came from | mode line, per-role text, overlay chips | "manual placement" / "automatic detection", plus `cue (manual)` / `target (manual)` on every marker |
| Clicks map correctly across screen sizes | `PlacementCoordinateMapper` (pure functions, unit-tested) | One scale with letterbox offsets, so the same table point maps to the same frame pixel at any window size |

### How a click becomes a position

Three coordinate spaces are involved and none is assumed to match another:

1. **the panel, in DIPs** — what a click reports, already scaled by WPF for the monitor DPI;
2. **the captured frame, in pixels** — what the detector uses and what a manual position stores;
3. **the overlay window, in DIPs** — where the marker is drawn, offset by the monitor origin and
   divided by the overlay's own DPI scale.

The frame is letterboxed into the panel with a single scale (`min(panel/frame)` on both axes) and
centred, so:

```
frame pixel = (panel point - letterbox offset) / scale
```

A click in the empty band beside the image is **refused**, not clamped: it is not on the table, and
clamping would place a ball against an edge nobody clicked. The frame-to-overlay step then derives
the scaling from the capture rectangle rather than assuming 1:1, because a capture may be a scaled
copy of the region. The tests pin the property that matters: the same table point maps to
`(960, 540)` of a 1920x1080 frame from a 800x600 panel, a 1600x1200 panel and a 600x800 panel alike.

### The rule: one source per ball

Placing a ball also starts the overlay if it is not running, because a marker needs a surface to sit
on; an overlay that was never placed has no origin to project onto.

While manual mode is active and a position exists for a ball, automatic detection does not supply it.
That is enforced in three places rather than one: the `Detect cue` button is disabled, `DetectCueAsync`
refuses to start and says why, and any cue claim already on screen is cleared when the click arrives.
The target ball has no automatic detector at all — it exists only because you placed it.

Nothing is inferred from the pair: no aim line, no contact point, no physics, no shot prediction and
no target suggestion. The app marks where you put the balls and reports the provenance; the target
ball is the one *you* designated.

### Privacy

The placement frame is a desktop screenshot. It is written to
`%LOCALAPPDATA%\OverlayAssistant\placement\frames`, pruned to the 8 newest, deleted when the window
closes and never written inside the repository. Positions themselves are not persisted — a coordinate
means nothing without the frame it was clicked on — so they live for the session only.

### Tests

```powershell
dotnet run --project .\overlay\tests\Overlay.Core.Tests\Overlay.Core.Tests.csproj -c Release
```

The new suite `BallPositionSelection` (`BallPositionTests.cs`, 141 assertion sites) covers the click
store (place, move, clear one, clear all, one position per role), the source rules (which role is
blocked for automatic detection and when), the mode switch keeping stored clicks, the validation
refusals (NaN, off-frame, no frame size, no capture rectangle, unknown role, missing overlay), the
letterbox fit and click mapping at four panel sizes, and the projection onto the overlay at two DPI
scales with an offset origin and a scaled capture. **It has not been executed: this environment has
no .NET SDK.** The expected numbers were computed twice, by hand and with an independent Python
calculation, so the arithmetic is cross-checked even though the C# is not compiled.

```bash
cd overlay && python3 tools/check_static.py
# cs=93 xaml=4 csproj=3 sln=1 namespaces=17 types=167 suites=24 -> static checks: OK
```

On Windows, one command does the automated half of the checklist below and prints the other half:

```powershell
python overlay\tools\verify_windows.py            # --dry-run prints the plan without running it
```

`check_static.py` gained three classes of check for this feature: every XAML event handler must exist
*and take the right event-argument type*, every control name used by a code-behind must be declared by
an `x:Name` in its own XAML, and every call to one of our own static classes must pass the declared
number of arguments (1 511 call sites; overloads and default parameters are skipped). All three were
verified by injecting faults into a copy of the tree — a renamed handler, a swapped
`RoutedEventArgs`, a misspelled `PinLayer`, `TryProjectAll` with 4 of 5 arguments — and each was
reported, while an optional-parameter call and a call inside a comment correctly stayed silent. The
Python suite is green (458 tests, 14 of them for `verify_windows.py`).

### Not verified, and known limitations

The WPF window has never been opened here. To verify on Windows:

1. `dotnet build .\overlay\OverlayAssistant.sln -c Release` — expect 0 warnings, 0 errors.
2. Run the app, press **Open placement window**, confirm the captured frame appears letterboxed.
3. Resize the window and click the same ball again: the marker must stay on the same ball.
4. Click in the grey band beside the image: the status line must refuse the click and place nothing.
5. Place the cue ball: the overlay must show a violet crosshair chip `cue (manual)` on the ball, and
   **Detect cue** must become disabled with the reason in the cue status text.
6. Switch to **Automatic detection**: the markers must disappear, the cue button must re-enable, and
   the stored clicks must still be listed as "stored but not in use".
7. Close the window: `%LOCALAPPDATA%\OverlayAssistant\placement\frames` must be empty.

Known limitation: markers are projected when they are placed, cleared or the mode changes. If the
overlay is moved or the monitor layout changes afterwards, the markers stay at the old origin until
the next of those actions; nothing re-projects them on a window move.
