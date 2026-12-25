"""One-command verification of the overlay solution on Windows.

Run from anywhere with the .NET 10 SDK installed (Windows only - the shell is WPF):

    python overlay/tools/verify_windows.py

It performs the automated half of the Windows checklist in
``Documentation/PROJECT_STATUS.md`` section 16.7 - build the solution, run the C# test suites, run
the Python suite and the C# static checks - writes a log file, and then prints the manual half (the
UI checks that need a desktop) with the exact expected result for every step.

    --dry-run        print the commands and the checklist without running anything
    --log PATH       write the log somewhere other than the default temp file

Exit codes: 0 every automated step passed, 1 a step failed, 2 the toolchain is missing or this is not
Windows. Nothing here is evidence about the UI checks: they stay manual, and the log says so.
"""
from __future__ import annotations

import argparse
import datetime
import os
import pathlib
import subprocess
import sys
import tempfile
from dataclasses import dataclass

REPOSITORY_ROOT = pathlib.Path(__file__).resolve().parents[2]

SOLUTION = pathlib.Path("overlay") / "OverlayAssistant.sln"
TEST_PROJECT = pathlib.Path("overlay") / "tests" / "Overlay.Core.Tests" / "Overlay.Core.Tests.csproj"
STATIC_CHECKS = pathlib.Path("tools") / "check_static.py"

MANUAL_CHECKLIST = (
    (
        "Open the placement window (Manual placement, then Open placement window)",
        "The captured frame appears letterboxed inside the panel, not stretched: the aspect ratio is "
        "preserved and the table image is centred.",
    ),
    (
        "Resize the window, then click the same ball again",
        "The marker lands on the same ball at the new window size - the coordinate mapping is "
        "recomputed on resize.",
    ),
    (
        "Click in the grey band beside the table image",
        "The status line refuses the click ('outside the table image') and nothing is placed: the "
        "band is not clamped to an edge.",
    ),
    (
        "Place the cue ball",
        "A violet ring with a crosshair and a 'cue (manual)' chip sits on the ball; the 'Detect cue' "
        "button becomes disabled and the cue status text explains that the position is manual.",
    ),
    (
        "Place the target ball",
        "A coral ring with a 'target (manual)' chip; the overlay caption names both positions and "
        "says they were placed by click, not detected.",
    ),
    (
        "Switch to Automatic detection",
        "The manual markers disappear, 'Detect cue' re-enables, the tracker runs as before, and the "
        "stored clicks are still listed as 'stored but not in use'.",
    ),
    (
        "Switch back to Manual placement (or place again)",
        "The markers reappear at the same coordinates. If the overlay was never started, placing a "
        "ball starts it and the marker is projected onto it.",
    ),
    (
        "Press 'Capture again', then close the window",
        "Recapturing drops the previous positions with a message. After closing, "
        "%LOCALAPPDATA%\\OverlayAssistant\\placement\\frames is empty (privacy cleanup).",
    ),
)


@dataclass(frozen=True)
class Step:
    """One command, and the text its output must contain for the step to count as passed."""

    name: str
    argv: tuple
    cwd: pathlib.Path
    expect: tuple = ()


def build_steps(root: pathlib.Path = REPOSITORY_ROOT, python: str = "") -> tuple:
    """The automated steps, in order. Exposed for tests so the list cannot drift unnoticed."""
    python = python or sys.executable
    root = pathlib.Path(root)

    return (
        Step("SDK present", ("dotnet", "--list-sdks"), root),
        Step("Build solution", ("dotnet", "build", str(root / SOLUTION), "-c", "Release"), root),
        Step(
            "Core test suites",
            ("dotnet", "run", "--project", str(root / TEST_PROJECT), "-c", "Release"),
            root,
            ("RESULT: PASS", "BallPositionSelection"),
        ),
        Step(
            "Python suite",
            (python, "-m", "unittest", "discover", "-s", "tests", "-p", "test_*.py"),
            root,
            ("OK",),
        ),
        Step(
            "Static checks",
            (python, str(STATIC_CHECKS),),
            root / "overlay",
            ("static checks: OK",),
        ),
    )


def describe_steps(steps) -> list:
    """The commands as they would be typed, for --dry-run and for the log."""
    lines = []

    for step in steps:
        lines.append(f"[{step.name}]  cd {step.cwd}")
        lines.append(f"    {' '.join(step.argv)}")

    return lines


def render_checklist() -> str:
    """The manual (UI) half, numbered, with the expected result of each step."""
    lines = ["", "MANUAL CHECKLIST (needs a desktop; nothing above proves any of this)", ""]

    for index, (action, expected) in enumerate(MANUAL_CHECKLIST, 1):
        lines.append(f"  {index}. {action}")
        lines.append(f"     expect: {expected}")

    lines.append("")
    lines.append("Record what you saw next to each step; an unticked step is not a passed step.")
    lines.append("")

    return "\n".join(lines)


def run_steps(steps, runner=subprocess.run) -> tuple:
    """Runs every step; returns (status, log lines). Status is 'ok', 'failed' or 'missing'."""
    lines = []

    for step in steps:
        lines.append(f"$ {' '.join(step.argv)}   (cwd {step.cwd})")

        try:
            completed = runner(
                list(step.argv),
                cwd=str(step.cwd),
                text=True,
                capture_output=True,
            )
        except FileNotFoundError:
            lines.append(f"  MISSING: '{step.argv[0]}' is not on PATH")
            return "missing", lines
        except OSError as exc:
            lines.append(f"  MISSING: {exc}")
            return "missing", lines

        output = (completed.stdout or "") + (completed.stderr or "")
        lines.append(f"  exit={completed.returncode}")

        for line in output.strip().splitlines()[-25:]:
            lines.append(f"  | {line}")

        absent = [marker for marker in step.expect if marker not in output]
        expected = f" (output did not contain {absent!r})" if absent else ""

        if completed.returncode != 0 or absent:
            lines.append(f"  FAILED: {step.name}{expected}")
            return "failed", lines

        lines.append(f"  PASSED: {step.name}")

    return "ok", lines


def build_log(steps, status, lines, started, finished) -> str:
    header = [
        "Overlay assistant - Windows verification log",
        f"started  : {started.isoformat(timespec='seconds')}",
        f"finished : {finished.isoformat(timespec='seconds')}",
        f"result   : {status}",
        f"python   : {sys.version.split()[0]}",
        f"platform : {sys.platform}",
        "",
        "PLAN",
        *describe_steps(steps),
        "",
        "OUTPUT",
        *lines,
        "",
        "The manual checklist below was printed, not executed. A green run here is a build and test",
        "result only; it is not evidence that any UI step behaves as described.",
        render_checklist(),
    ]

    return "\n".join(header) + "\n"


def main(argv=None, runner=subprocess.run, os_name: str = os.name, root=REPOSITORY_ROOT) -> int:
    parser = argparse.ArgumentParser(
        description="Build and test the overlay solution on Windows, then print the manual checks.")
    parser.add_argument("--dry-run", action="store_true", help="print the plan and the checklist only")
    parser.add_argument("--log", default="", help="where to write the log (default: a temp file)")
    args = parser.parse_args(argv)

    steps = build_steps(root)

    if args.dry_run:
        print("\n".join(describe_steps(steps)))
        print(render_checklist())
        return 0

    if os_name != "nt":
        print("This script verifies the WPF solution, which only builds and runs on Windows.")
        print(f"Nothing was run. Detected platform: {sys.platform}.")
        return 2

    started = datetime.datetime.now()
    status, lines = run_steps(steps, runner)
    finished = datetime.datetime.now()

    log_text = build_log(steps, status, lines, started, finished)
    log_path = pathlib.Path(args.log) if args.log else (
        pathlib.Path(tempfile.gettempdir())
        / f"overlay-windows-verification-{started.strftime('%Y%m%d-%H%M%S')}.log")

    try:
        log_path.write_text(log_text, encoding="utf-8")
        print(f"log written to {log_path}")
    except OSError as exc:
        print(f"the log could not be written ({exc}); printing it instead")

    print("\n".join(lines))
    print(render_checklist())

    if status == "ok":
        print("AUTOMATED RESULT: PASS - the solution built and every suite passed.")
        return 0

    if status == "missing":
        print("AUTOMATED RESULT: TOOLCHAIN MISSING - install the .NET 10 SDK "
              "(winget install Microsoft.DotNet.SDK.10) and re-run.")
        return 2

    print("AUTOMATED RESULT: FAIL - the first failing step is reported above.")
    return 1


if __name__ == "__main__":
    sys.exit(main())
