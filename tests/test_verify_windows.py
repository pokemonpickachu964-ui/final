"""Tests for tools/verify_windows.py: the plan it runs, the checklist it prints, and its exit codes."""
from __future__ import annotations

import io
import subprocess
import sys
import tempfile
import unittest
from contextlib import redirect_stdout
from pathlib import Path

TOOLS = Path(__file__).resolve().parent.parent / "overlay" / "tools"
sys.path.insert(0, str(TOOLS))

import verify_windows as verify  # noqa: E402


class FakeRunner:
    """Stands in for subprocess.run: matches a step by a substring of its command line."""

    def __init__(self, outcomes):
        self.outcomes = list(outcomes)
        self.commands = []

    def __call__(self, argv, cwd=None, text=None, capture_output=None):
        command = " ".join(str(part) for part in argv)
        self.commands.append(command)

        for index, (marker, code, out) in enumerate(self.outcomes):
            if marker in command:
                self.outcomes.pop(index)
                return subprocess.CompletedProcess(argv, code, out, "")

        return subprocess.CompletedProcess(argv, 0, "", "")


def success_runner():
    return FakeRunner(
        [
            ("--list-sdks", 0, "10.0.100 [/usr/share/dotnet/sdk]\n"),
            ("build", 0, "Build succeeded.\n    0 Warning(s)\n    0 Error(s)\n"),
            (
                "Overlay.Core.Tests.csproj",
                0,
                "BallPositionSelection  141 checks\nchecks run : 1234\nRESULT: PASS\n",
            ),
            ("unittest", 0, "Ran 452 tests in 33.0s\n\nOK\n"),
            ("check_static.py", 0, "cs=93 xaml=4 suites=24\n\nstatic checks: OK\n"),
        ]
    )


def run_main(argv, runner, os_name="nt"):
    buffer = io.StringIO()

    with redirect_stdout(buffer):
        code = verify.main(argv, runner=runner, os_name=os_name)

    return code, buffer.getvalue()


class PlanTests(unittest.TestCase):
    def test_plan_builds_tests_and_runs_the_static_checks(self):
        steps = verify.build_steps()

        self.assertEqual(
            ["SDK present", "Build solution", "Core test suites", "Python suite", "Static checks"],
            [step.name for step in steps],
        )
        self.assertEqual("dotnet", steps[1].argv[0])
        self.assertIn("OverlayAssistant.sln", " ".join(steps[1].argv))
        self.assertIn("Overlay.Core.Tests.csproj", " ".join(steps[2].argv))
        self.assertEqual(verify.REPOSITORY_ROOT / "overlay", Path(steps[4].cwd))

    def test_test_step_insists_on_the_manual_placement_suite(self):
        steps = verify.build_steps()

        self.assertIn("RESULT: PASS", steps[2].expect)
        self.assertIn("BallPositionSelection", steps[2].expect)

    def test_static_checks_run_from_the_overlay_directory(self):
        steps = verify.build_steps()

        self.assertTrue(str(steps[4].cwd).endswith("overlay"))
        self.assertIn("static checks: OK", steps[4].expect)

    def test_dry_run_prints_every_command_as_it_would_be_typed(self):
        lines = "\n".join(verify.describe_steps(verify.build_steps()))

        self.assertIn("dotnet build", lines)
        self.assertIn("dotnet run --project", lines)
        self.assertIn("unittest discover", lines)
        self.assertIn("check_static.py", lines)


class ChecklistTests(unittest.TestCase):
    def test_checklist_covers_every_requested_ui_check(self):
        text = verify.render_checklist()
        expectations = {
            "letterbox": "letterboxed",
            "resize mapping": "Resize the window",
            "letterbox rejection": "grey band",
            "manual cue and detector": "Detect cue",
            "provenance chips": "cue (manual)",
            "target chip": "target (manual)",
            "mode switching": "Switch to Automatic detection",
            "stored but inactive": "stored but not in use",
            "overlay startup": "overlay was never started",
            "cleanup": "placement\\frames is empty",
        }

        for purpose, needle in expectations.items():
            with self.subTest(purpose):
                self.assertIn(needle, text)

    def test_checklist_is_numbered_and_says_it_is_not_evidence(self):
        text = verify.render_checklist()

        for number in range(1, len(verify.MANUAL_CHECKLIST) + 1):
            self.assertIn(f"  {number}. ", text)

        self.assertIn("nothing above proves any of this", text)
        self.assertIn("an unticked step is not a passed step", text)

    def test_every_checklist_item_has_an_expected_result(self):
        for action, expected in verify.MANUAL_CHECKLIST:
            self.assertTrue(action.strip())
            self.assertTrue(expected.strip())
            self.assertGreater(len(expected), 40, f"the expectation for '{action}' is too vague")


class RunTests(unittest.TestCase):
    def test_dry_run_never_starts_a_process(self):
        class Exploding:
            def __call__(self, *args, **kwargs):
                raise AssertionError("a dry run must not run anything")

        code, out = run_main(["--dry-run"], Exploding())

        self.assertEqual(0, code)
        self.assertIn("dotnet build", out)
        self.assertIn("MANUAL CHECKLIST", out)

    def test_refuses_to_run_off_windows(self):
        class Exploding:
            def __call__(self, *args, **kwargs):
                raise AssertionError("nothing may run off Windows")

        code, out = run_main([], Exploding(), os_name="posix")

        self.assertEqual(2, code)
        self.assertIn("only builds and runs on Windows", out)
        self.assertIn("Nothing was run", out)

    def test_all_steps_passing_writes_a_log_and_exits_zero(self):
        with tempfile.TemporaryDirectory() as tmp:
            log = Path(tmp) / "verification.log"
            code, out = run_main(["--log", str(log)], success_runner())

            self.assertEqual(0, code)
            self.assertIn("AUTOMATED RESULT: PASS", out)
            self.assertIn("MANUAL CHECKLIST", out)
            self.assertTrue(log.exists(), "the log was not written")
            text = log.read_text(encoding="utf-8")

        self.assertIn("PASSED: Build solution", text)
        self.assertIn("PASSED: Core test suites", text)
        self.assertIn("result   : ok", text)
        self.assertIn("it is not evidence that any UI step behaves as described", text)

    def test_a_failing_build_stops_the_run_and_exits_one(self):
        runner = FakeRunner(
            [
                ("--list-sdks", 0, "10.0.100\n"),
                ("build", 1, "error CS0103: The name 'FrameHost' does not exist.\n"),
            ]
        )
        with tempfile.TemporaryDirectory() as tmp:
            log = Path(tmp) / "verification.log"
            code, out = run_main(["--log", str(log)], runner)

        self.assertEqual(1, code)
        self.assertIn("FAILED: Build solution", out)
        self.assertIn("AUTOMATED RESULT: FAIL", out)
        self.assertEqual(2, len(runner.commands), "the run must stop at the failing step")
        self.assertNotIn("PASSED: Static checks", out)

    def test_output_without_the_expected_marker_fails_the_step(self):
        runner = FakeRunner(
            [
                ("--list-sdks", 0, "10.0.100\n"),
                ("build", 0, "Build succeeded.\n"),
                ("Overlay.Core.Tests.csproj", 0, "BallPositionSelection 2 checks\nRESULT: FAIL\n"),
            ]
        )
        code, out = run_main(["--log", str(Path(tempfile.gettempdir()) / "unused.log")], runner)

        self.assertEqual(1, code)
        self.assertIn("FAILED: Core test suites", out)
        self.assertIn("RESULT: FAIL", out)

    def test_missing_dotnet_exits_two_with_the_install_command(self):
        class NoDotnet:
            def __call__(self, argv, cwd=None, text=None, capture_output=None):
                raise FileNotFoundError(2, "No such file or directory", argv[0])

        code, out = run_main(["--log", str(Path(tempfile.gettempdir()) / "unused.log")], NoDotnet())

        self.assertEqual(2, code)
        self.assertIn("TOOLCHAIN MISSING", out)
        self.assertIn("Microsoft.DotNet.SDK.10", out)

    def test_the_default_log_lands_in_the_temp_directory(self):
        with tempfile.TemporaryDirectory() as tmp:
            previous = tempfile.tempdir
            tempfile.tempdir = tmp

            try:
                code, out = run_main([], success_runner())
                logs = list(Path(tmp).glob("overlay-windows-verification-*.log"))
            finally:
                tempfile.tempdir = previous

        self.assertEqual(0, code)
        self.assertEqual(1, len(logs), "exactly one log file was expected")
        self.assertIn("log written to", out)


if __name__ == "__main__":
    unittest.main()
