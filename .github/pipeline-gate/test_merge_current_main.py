"""merge_current_main.sh: a pull request's checkout takes `main` as it is now, or asks for a rebase (ADR-331)."""
from __future__ import annotations

import os
import re
import subprocess
import tempfile
import unittest
from pathlib import Path

from test_image_retry import BASH

HELPER = Path(__file__).resolve().parent / "merge_current_main.sh"
WORKFLOW = Path(__file__).resolve().parents[1] / "workflows" / "compose.yml"
MODEL = "deploy/compose/services/"


def published_job() -> str:
    return re.split(r"\n  (?=[\w-]+:\n)", WORKFLOW.read_text(encoding="utf-8").split("\n  published:\n", 1)[1])[0]


class MergeCurrentMainTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.temp = Path(directory.name)
        self.origin = self.temp / "origin"
        self.checkout = self.temp / "checkout"
        self.origin.mkdir()
        self.git("init", "--quiet", "--initial-branch=main")
        self.git("config", "user.email", "ci@example.invalid")
        self.git("config", "user.name", "CI")
        self.git("config", "core.autocrlf", "false")
        self.commit({MODEL + "api.yml": "api: 1\n", MODEL + "old.yml": "old: 1\n"})

    def git(self, *arguments: str, at: Path | None = None) -> str:
        return subprocess.run(
            ["git", *arguments],
            cwd=at or self.origin,
            capture_output=True,
            text=True,
            encoding="utf-8",
            check=True).stdout.strip()

    def commit(self, files: dict[str, str | None]) -> str:
        for name, content in files.items():
            path = self.origin / name
            path.parent.mkdir(parents=True, exist_ok=True)
            if content is None:
                path.unlink()
            else:
                path.write_text(content, encoding="utf-8", newline="\n")
        self.git("add", "--all")
        self.git("commit", "--quiet", "--message", "a commit")
        return self.git("rev-parse", "HEAD")

    def pull_request(self, files: dict[str, str | None], base: str = "main") -> None:
        """Checks out the merge of a change into `base`, as a pull request's run does, and leaves `main` checked out."""
        self.git("switch", "--quiet", "--create", "change", base)
        self.commit(files)
        self.git("switch", "--quiet", "--detach", base)
        self.git("merge", "--quiet", "--no-ff", "--message", "the merge ref", "change")
        self.git("branch", "merge-ref")
        self.git(
            "clone",
            "--quiet",
            "--config",
            "core.autocrlf=false",
            "--branch",
            "merge-ref",
            str(self.origin),
            str(self.checkout),
            at=self.temp)
        self.git("switch", "--quiet", "main")

    def helper(self) -> subprocess.CompletedProcess[str]:
        return subprocess.run(
            [BASH, HELPER.as_posix()],
            cwd=self.checkout,
            capture_output=True,
            text=True,
            encoding="utf-8",
            check=False,
            env={**os.environ, "GITHUB_OUTPUT": (self.temp / "output").as_posix()})

    def model(self) -> dict[str, str]:
        return {path.name: path.read_text(encoding="utf-8") for path in (self.checkout / MODEL).iterdir()}

    def test_the_model_is_the_change_on_main_as_it_is_now(self) -> None:
        self.pull_request({MODEL + "mine.yml": "mine: 1\n"})
        tip = self.commit({MODEL + "api.yml": "api: 2\n", MODEL + "new.yml": "new: 1\n", MODEL + "old.yml": None})

        result = self.helper()

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(self.model(), {"api.yml": "api: 2\n", "new.yml": "new: 1\n", "mine.yml": "mine: 1\n"})
        self.assertEqual((self.temp / "output").read_text(encoding="utf-8"), f"sha={tip}\n")

    def test_a_checkout_already_on_the_tip_is_left_as_it_is(self) -> None:
        self.pull_request({MODEL + "api.yml": "api: mine\n"})

        self.assertEqual(self.helper().returncode, 0)

        self.assertEqual(self.model(), {"api.yml": "api: mine\n", "old.yml": "old: 1\n"})
        self.assertEqual(self.git("status", "--porcelain", at=self.checkout), "")

    def test_a_change_on_another_branch_keeps_that_branchs_model(self) -> None:
        self.git("switch", "--quiet", "--create", "below")
        self.commit({MODEL + "below.yml": "below: 1\n"})
        self.pull_request({MODEL + "mine.yml": "mine: 1\n"}, base="below")
        self.commit({MODEL + "new.yml": "new: 1\n"})

        self.assertEqual(self.helper().returncode, 0)

        self.assertEqual(sorted(self.model()), ["api.yml", "below.yml", "mine.yml", "new.yml", "old.yml"])

    def test_a_conflict_fails_and_asks_for_a_rebase(self) -> None:
        self.pull_request({MODEL + "api.yml": "api: mine\n"})
        self.commit({MODEL + "api.yml": "api: main\n"})

        result = self.helper()

        self.assertEqual(result.returncode, 1)
        self.assertRegex(result.stdout, r"(?m)^::error::.*[Rr]ebase")
        self.assertIn(MODEL + "api.yml", result.stdout)
        self.assertEqual(self.model()["api.yml"], "api: mine\n")
        self.assertFalse((self.temp / "output").exists())

    def test_a_main_that_cannot_be_read_is_not_called_a_conflict(self) -> None:
        self.pull_request({MODEL + "mine.yml": "mine: 1\n"})
        self.git("remote", "set-url", "origin", str(self.temp / "nowhere"), at=self.checkout)

        result = self.helper()

        self.assertNotEqual(result.returncode, 0)
        self.assertNotIn("ebase", result.stdout)
        self.assertFalse((self.temp / "output").exists())


class PublishedJobTests(unittest.TestCase):
    def test_a_pull_request_takes_main_before_the_model_is_read(self) -> None:
        job = published_job()
        merge = job.index("run: bash .github/pipeline-gate/merge_current_main.sh")

        self.assertLess(merge, job.index("docker compose"))
        self.assertIn("if: github.event_name == 'pull_request'", job[:merge])
        self.assertIn("fetch-depth: 0", job[:merge])
        self.assertIn("BASE: ${{ steps.main.outputs.sha || github.event.before }}", job[merge:])

    def test_each_script_the_job_runs_starts_the_workflow(self) -> None:
        triggers = WORKFLOW.read_text(encoding="utf-8").split("\npermissions:", 1)[0]
        scripts = set(re.findall(r"\.github/pipeline-gate/\w+\.sh", published_job()))

        self.assertGreater(len(scripts), 1)
        for script in scripts:
            self.assertEqual(triggers.count(f"- '{script}'"), 2, script)


if __name__ == "__main__":
    unittest.main()
