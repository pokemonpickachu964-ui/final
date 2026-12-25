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

The overlay draws a **UI test layer only**: labelled calibration points and a sample outline.
It does not capture the screen, detect balls, predict shots, read game memory, inject code,
hook the game or send input.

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
