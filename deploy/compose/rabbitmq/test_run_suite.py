"""run_suite.py: every class discovery finds is run, and one failure anywhere fails the run."""

from __future__ import annotations

import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).resolve().parent
SUITE = """import unittest


class {name}(unittest.TestCase):
    def test_one(self):
        self.assertTrue({holds})

    def test_two(self):
        pass
"""


class RunSuiteTests(unittest.TestCase):
    def suite(self, **classes: bool) -> subprocess.CompletedProcess[str]:
        with tempfile.TemporaryDirectory() as directory:
            for name, holds in classes.items():
                (Path(directory) / f"test_{name.lower()}.py").write_text(
                    SUITE.format(name=name, holds=holds),
                    encoding="utf-8")
            code = "import sys, pathlib, run_suite; sys.exit(run_suite.main(pathlib.Path(sys.argv[1])))"
            return subprocess.run(
                [sys.executable, "-c", code, directory],
                cwd=HERE,
                capture_output=True,
                text=True,
                encoding="utf-8",
                check=False)

    def test_every_class_of_every_file_runs(self) -> None:
        result = self.suite(First=True, Second=True)

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("4 tests in 2 classes, 0 classes failed", result.stdout)

    def test_one_failing_class_fails_the_run_and_is_shown(self) -> None:
        result = self.suite(First=True, Second=False)

        self.assertEqual(result.returncode, 1)
        self.assertIn("test_second.Second", result.stdout)
        self.assertIn("AssertionError", result.stderr)

    def test_a_directory_with_no_test_fails_rather_than_passing(self) -> None:
        self.assertEqual(self.suite().returncode, 1)


if __name__ == "__main__":
    unittest.main()
