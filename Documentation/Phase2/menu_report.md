# Phase 2 — Main Menu Report

A new, standalone main-menu module with the five required buttons, built on the
repository's existing ImGui copy. It has **no dependency on the game-memory
code**: it never includes or calls `Offsets.h`, `Memory.*`, `GameManager.*`,
`Ball(s).*`, `TableInfo.*`, `Prediction.*`, `GUI.*`, and none of those files were
modified.

## 1. Files added

| File | Purpose |
|---|---|
| `src/menu/GameState.h` | the `GameState` interface: `in_progress()`, `resume()`, `restart()`, `set_sound(bool)`, `set_music(bool)`, plus `sound_enabled()`/`music_enabled()` |
| `src/menu/StubGameState.h/.cpp` | self-contained implementation used for development, demos and tests |
| `src/menu/Settings.h/.cpp` | the project's first config mechanism (`key=value` text file) |
| `src/menu/MenuLogic.h/.cpp` | ImGui-free menu behaviour: `MenuFlags`, `compute_menu_flags()`, `MenuModel` |
| `src/menu/MainMenu.h/.cpp` | the ImGui drawing code (five buttons + Settings/Credits panels) |
| `src/menu/Version.h` | single version constant + developer credits |
| `tests/menu_state_test.cpp` | 56 assertions over state, persistence, flags, panels, quit |

No existing file was edited except the additions listed above. **`src/8 Ball
Pool.vcxproj` was deliberately not modified** — see §7.

## 2. Button behaviour

| Button | Behaviour | Action path |
|---|---|---|
| **Resume** | Resumes a paused game. Calls `GameState::resume()`; the return value is ignored by the UI because the button is already disabled when it cannot succeed. | `MenuModel::activate_resume()` → `GameState::resume()` |
| **Restart** | Restarts the current game. | `MenuModel::activate_restart()` → `GameState::restart()` |
| **Settings** | Toggles an inline panel with two checkboxes: **Sound** and **Background music**. Clicking again (or *Back*) closes it. | `MenuModel::open(MenuPanel::Settings)` → `set_sound()` / `set_music()` |
| **Credits** | Inline panel showing the app title, `Version <kAppVersion>`, the developer list, and the note "Image-only baseline; no game connection." | `MenuModel::open(MenuPanel::Credits)`, reads `src/menu/Version.h` |
| **Quit** | Sets a quit **request** rather than exiting inside the UI callback, so the host can tear down DX9/ImGui cleanly. | `MenuModel::activate_quit()` → `quit_requested()` |

### Disabled-state logic

Computed in one place, `compute_menu_flags(const GameState&)` in
`MenuLogic.cpp`, so it cannot drift between panels:

| Flag | Rule |
|---|---|
| `resume_enabled` | `state.in_progress()` |
| `restart_enabled` | `state.in_progress()` |
| `settings_enabled` | always true |
| `credits_enabled` | always true |
| `quit_enabled` | always true |

Rendering uses `ImGui::BeginDisabled(!flag)` … `ImGui::EndDisabled()` (available
in the repo's ImGui 1.88 WIP). Disabled buttons additionally show a
"No game in progress" tooltip via `IsItemHovered(ImGuiHoveredFlags_AllowWhenDisabled)`.

Enforcement is not left to the UI: `StubGameState::resume()` and `restart()`
**return false and do nothing** when no game is in progress, and count the
rejection (`rejected_calls()`), which the tests assert.

## 3. Settings persistence

The audit found no configuration mechanism in the repository, so a minimal one
was added (`src/menu/Settings.*`):

```ini
# 8 Ball Pool Vision Assistant settings
sound=1
music=0
```

| Aspect | Decision |
|---|---|
| Format | flat `key=value`, `#` comments |
| Location | `8ballpool_vision.cfg` next to the binary (`Settings::default_path()`), overridable via the `StubGameState(path)` constructor |
| When written | immediately on every toggle, so a crash cannot lose the setting |
| When read | at construction (`reload_settings()`), applied to the game state at start-up |
| Missing file | not an error — defaults are `sound=on`, `music=on` |
| Malformed input | unknown keys, blank lines, CRLF, stray spaces and comments are ignored; an unwritable path makes `save()` return `false` instead of throwing |
| **Not** persisted | `in_progress` — a fresh process has no game in progress by definition |

This satisfies "persist the toggle state if the project already has a config
mechanism". The project has none, so the *minimal* mechanism above was added
rather than an elaborate settings system.

## 4. Version constant

`src/menu/Version.h`:

```cpp
inline constexpr const char* kAppVersion = "0.2.0";
```

The Credits panel reads `app::kAppVersion`; no version string is written
anywhere else. A test asserts the constant exists and is non-empty, and
`grep -rn "0\.2\.0" src/` finds it only in that header.

## 5. Verification — what was actually run

| Check | Command | Result |
|---|---|---|
| Logic/state/settings tests build | `g++ -std=c++17 -Wall -Wextra -Isrc/menu -o /tmp/menu_state_test tests/menu_state_test.cpp src/menu/StubGameState.cpp src/menu/Settings.cpp src/menu/MenuLogic.cpp` | **built**, no warnings |
| …and run | `/tmp/menu_state_test` | **56 checks, 0 failures** (exit 0) |
| ImGui menu compiles against the repo's headers | `g++ -std=c++17 -Wall -Wextra -fsyntax-only -Isrc/menu -Isrc/ImGui src/menu/MainMenu.cpp` | **OK** — parsed and type-checked against `src/ImGui/imgui.h` ("1.88 WIP") |

### What is NOT verified

- **The DX9/ImGui rendering target was never built or run.** The sandbox has no
  MSVC (`msbuild`, `cl`, `dotnet` all absent), no Windows SDK and no DirectX 9.
  `MainMenu.cpp` was only *compiled* (syntax/semantic check against the real
  `imgui.h`); it has never been linked against `imgui_impl_dx9`/`imgui_impl_win32`
  or executed. **No claim of a working Windows build is made.**
- The `WinMain` integration (§7) is a code-reading exercise, not a tested change.
- No screenshot of the menu exists, because it cannot be rendered here.

## 6. Test coverage (`tests/menu_state_test.cpp`)

56 assertions across 8 cases:

1. defaults used when the config file is absent;
2. Resume/Restart rejected with no game in progress (and counted);
3. Resume/Restart enabled during a game, disabled again after it ends;
4. audio toggles applied and persisted across fresh instances;
5. settings round-trip, tolerance of comments/CRLF/unknown keys/odd spacing,
   missing file keeps defaults, unwritable path returns false;
6. panel switching and quit-request arbitration;
7. version constant and developer list non-empty;
8. use purely through the `GameState&` interface (polymorphism).

Test artefacts go to `$TMPDIR` (default `/tmp`), never into the repository.

## 7. Integrating with the existing (Windows) application

The existing `src/Menu.cpp` already owns the DX9 device, the ImGui context and
the frame loop (`Menu::init`, `Menu::runLoop`, `Menu::end`). To wire the new menu
in, a host would:

1. Add the new sources to `src/8 Ball Pool.vcxproj` (not done here, because it
   could not be verified):
   ```xml
   <ClCompile Include="menu\MenuLogic.cpp" />
   <ClCompile Include="menu\MainMenu.cpp" />
   <ClCompile Include="menu\Settings.cpp" />
   <ClCompile Include="menu\StubGameState.cpp" />
   <ClInclude Include="menu\MenuLogic.h" />
   <ClInclude Include="menu\MainMenu.h" />
   <ClInclude Include="menu\Settings.h" />
   <ClInclude Include="menu\StubGameState.h" />
   <ClInclude Include="menu\GameState.h" />
   <ClInclude Include="menu\Version.h" />
   ```
2. Create one `StubGameState` and one `MenuModel` at start-up, after
   `ImGui_ImplDX9_Init`.
3. Inside `Menu::runLoop()`'s `if (ImGui::Begin(...)) { … }` block, add
   `MainMenu::draw(model);`.
4. After the frame, check `model.quit_requested()` and, if set, leave the loop
   and run the existing `Menu::end(hInstance)` teardown — that is the "clean
   exit" path.

The existing `Menu.cpp` was **not** modified, so current gameplay behaviour is
untouched.

## 8. Constraints check

| Constraint | Status |
|---|---|
| Menu in its own module/file, separate from game logic | yes — `src/menu/`, no game includes |
| `GameState` exposes `resume`, `restart`, `set_sound`, `set_music`, in-progress | yes — `GameState.h` |
| Stub implementation | yes — `StubGameState` |
| Existing ImGui DX9/Win32 stack used | yes — includes the repo's `imgui.h`, designed for `Menu::runLoop`; **runtime unverified** |
| Settings persistence | yes — minimal config file, documented |
| Version from a single constant | yes — `src/menu/Version.h` |
| Quit exits cleanly | yes — request flag, host performs teardown |
| No memory reading / offsets / process access / injection / hooks | yes — none referenced; `src/Offsets.h` untouched |
| No overlay / trajectory / game integration | yes — out of scope this phase |
