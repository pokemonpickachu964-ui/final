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
