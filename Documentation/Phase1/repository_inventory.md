# Phase 1 — Repository Inventory

- **Repository:** `pokemonpickachu964-ui/final`
- **Branch audited:** `arena/4bbe6c7c-final`
- **Commit:** `4640e7b` ("Add all project files") — single commit, clean working tree
- **Audit date:** 2026-12-25
- **Method:** inspection only. No files created/modified/deleted, no packages installed, no builds run.

## 1. Top-level layout

| Path | Type | Notes |
|---|---|---|
| `8 Ball Pool.sln` | Visual Studio 2022 solution | one project, see §2 |
| `README.md` | doc | build instructions ("open sln, Release x64, CTRL+B"); states offsets may be stale |
| `README.dataset.txt`, `README.roboflow.txt` | doc | Roboflow "8 ball detector" dataset v2, CC BY 4.0 |
| `src/` | C++ sources | Windows/MSVC only, see §3 |
| `train/` | data | 1269 `.jpg` + `_annotations.csv` |
| `valid/` | data | 122 `.jpg` + `_annotations.csv` |
| `test/` | data | 60 `.jpg` + `_annotations.csv` |
| `D2DOVERLAY X86/` | binary | prebuilt `D2DOverlay.lib` (x86) |

Total repository size ≈ 303 MB (dominated by the image splits and the embedded font headers in `src/Fonts/`).

## 2. Build system

- Single project: `src/8 Ball Pool.vcxproj`, four configurations — `Debug|Win32`, `Release|Win32`, `Debug|x64`, `Release|x64`.
- `PlatformToolset` **v143** (Debug x64/Release x64) and **v142** (x86 configurations).
- `WindowsTargetPlatformVersion` = `10.0`; no `vcpkg.json`, `CMakeLists.txt`, `Makefile`, or CI configuration anywhere in the repo.
- Imports the NuGet package `Microsoft.Windows.CppWinRT.2.0.210806.1` (`Condition="Exists(...)"`, i.e. silently skipped if the package is not restored).
- `LanguageStandard` = `stdcpplatest`, `LanguageStandard_C` = `stdc17`.
- Links `D2DOVERLAY X86\D2DOverlay.lib` and `d3d9.lib`; entry point is `WinMain` (windows subsystem).
- **Buildability in this environment: NO.** The sandbox has `g++` only — `msbuild`, `dotnet`, `mono`, `cl`, and `clang++` are all absent, as is any Windows SDK or DX9/ImGui-for-Windows toolchain. The project cannot be configured, compiled, or linked here. No build was attempted, and none is claimed.

## 3. `src/` composition

~2522 lines of project-authored `.cpp`/`.h` (excluding bundled ImGui and fonts).

| File | Lines | Responsibility |
|---|---|---|
| `main.cpp` | 71 | `WinMain`; single-instance mutex `"8BPH"`; spawns auto-play thread; starts GUI + Menu loop |
| `Prediction.cpp` / `.h` | 964 / — | **The physics engine** (see `physics_source_audit.md`) |
| `Menu.cpp` / `.h` | 271 | ImGui menu window (settings/aimbot toggles), `runLoop()` |
| `GUI.cpp` / `.h` | 159 | DirectOverlay draw calls: circles, ball outlines, pocket markers, trajectories |
| `Memory.cpp` / `.h` | 128 | `OpenProcess` / `ReadProcessMemory` / `WriteProcessMemory` + AOB scan |
| `TableInfo.cpp` / `.h` | 110 | Reads pocket positions and table polygon from game memory |
| `GameManager.cpp` / `.h` | 69 | Reads game state, rules, turn, table pointer from memory |
| `Utils.cpp`, `Vector.cpp`, `GlobalVars.cpp`, `GenericData.cpp`, `AdsManager.cpp` | 59–36 | helpers, math, globals, ad panel |
| `Ball.cpp` / `.h` | 31 | per-ball getters, all reading game memory; hardcoded `getRadius()` |
| `Balls.cpp` / `.h` | 34 | ball list traversal from memory |
| `const.h` | 13 | `gTimePerTick = 0.005`, `maxBallsCount = 16`, `maxPocketCount = 6` |
| `Offsets.h` | 10 | **absolute addresses** of game structures |
| `OneTimeAssignment.h` | 16 | lazy-cache helper |
| `D2DOverlay/DirectOverlay.h` | 421 | overlay API declaration (d3d9; driver IOCTL `ctl_read`/`ctl_write`/`ctl_base`) |
| `ImGui/` | vendored | Dear ImGui + `imgui_impl_dx9`, `imgui_impl_win32` |
| `Fonts/*.hpp` | vendored | embedded font byte arrays |

## 4. Languages & frameworks

- **C++20** (`stdcpplatest`) with heavy Win32 API use; no C# / Python / JS anywhere in the repo.
- **Dear ImGui** (docking-free, vendored copy) rendered through **DirectX 9** on Win32.
- **D2DOverlay** — third-party overlay library, shipped as a prebuilt `.lib` plus a header. The header's IOCTL codes and `D2DOV_*` flags indicate it talks to a kernel-mode driver for drawing; it is not a pure user-mode overlay.
- **Roboflow-exported dataset** in CSV format (see `dataset_audit.md`).

## 5. Documentation present

Only three READMEs. There is **no** design doc, no architecture note, no licence file for the source code (the Roboflow README carries a CC BY 4.0 notice that applies to the *dataset*), no API documentation, and no test suite of any kind.

## 6. Observations relevant to later phases

1. The repository contains **no detector of any kind**. There is no ML/CV code, no model file, no inference dependency, and no code that touches the dataset in `train/`/`valid/`/`test/`. The dataset and the application are entirely disconnected: the app reads ball positions from game memory, the dataset is unused.
2. The application is a **game-memory cheat tool**, not a vision assistant. Its architecture (absolute offsets → `ReadProcessMemory` → physics simulation → driver-backed overlay) is the opposite of an image-based pipeline.
3. There is **no existing "game object"** with `resume`/`restart`/`set_sound`/`set_music` semantics, and no config/persistence mechanism. Any menu work in a later phase needs a new interface plus a stub implementation.
4. Nothing in the repository is buildable or testable in this Linux sandbox.
