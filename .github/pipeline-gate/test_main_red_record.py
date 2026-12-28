"""main-red.yml's filing step and the record it hands a new issue to (ADR-342)."""
from __future__ import annotations

import os
import re
import subprocess
import tempfile
import textwrap
import unittest
from pathlib import Path

import pipeline_gate
from test_commit_builds import BASH, setUpModule  # noqa: F401 - unittest runs it, so no bash is a failure here too

ROOT = Path(pipeline_gate.__file__).resolve().parents[2]
WORKFLOW = (ROOT / ".github" / "workflows" / "main-red.yml").read_text(encoding="utf-8")
RETRY = (ROOT / ".github" / "main-red" / "retry.sh").read_text(encoding="utf-8")
CI = (ROOT / ".github" / "workflows" / "ci.yml").read_text(encoding="utf-8")
FILE_JOB = "\n".join(pipeline_gate.read_jobs(WORKFLOW)["file"]) + "\n"
FILING_STEP = "      - name: A red main is an issue, not a notification\n"
RECORD_STEP = "      - name: Record it on the red main tracker\n"
RUN = "https://github.com/o/r/actions/runs/"

GH = """\
#!/usr/bin/env bash
echo "$1 $2" >> "$CALLS"
case "$1 $2" in
  "issue list") printf '%s' "$OPEN" ;;
  "issue create") echo "https://github.com/o/r/issues/12" ;;
  "issue comment") printf '%s' "$5" > "$COMMENT"; echo "https://github.com/o/r/issues/11#issuecomment-1" ;;
esac
"""


def step(name: str) -> str:
    return FILE_JOB.split(name, 1)[1].split("\n      - ", 1)[0]


class TheFilingStep(unittest.TestCase):
    def run_step(self, open_issues: str, rerun: str = "") -> tuple[list[str], str]:
        """The step's own script with `gh` stubbed: its calls and outputs; `self.comment` is a comment's text."""
        block = re.search(r"^        run: \|\n((?:          .*\n|\n)+)", step(FILING_STEP), flags=re.MULTILINE)
        script = textwrap.dedent(block.group(1))
        with tempfile.TemporaryDirectory() as directory:
            home = Path(directory)
            stub = home / "gh"
            stub.write_text(GH, encoding="utf-8", newline="\n")
            stub.chmod(0o755)
            for name in ("calls", "output", "comment"):
                (home / name).touch()
            (home / "step.sh").write_text('export PATH="$PWD:$PATH"\n' + script, encoding="utf-8", newline="\n")
            done = subprocess.run(
                [BASH, "step.sh"],
                cwd=home,
                capture_output=True,
                encoding="utf-8",
                check=False,
                env=os.environ | {
                    "CALLS": "calls",
                    "COMMENT": "comment",
                    "GITHUB_OUTPUT": "output",
                    "OPEN": open_issues,
                    "WORKFLOW": "CI",
                    "CONCLUSION": "failure",
                    "RERUN": rerun,
                    "WHY": "",
                    "HEAD_SHA": "a" * 40,
                    "RUN_URL": f"{RUN}60",
                },
            )
            self.assertEqual(0, done.returncode, done.stderr)
            self.comment = (home / "comment").read_text("utf-8")
            return (home / "calls").read_text("utf-8").split("\n")[:-1], (home / "output").read_text("utf-8")

    def test_a_new_issue_is_handed_to_the_record(self) -> None:
        calls, output = self.run_step('[{"number": 11, "title": "main is red: Helm"}]')
        self.assertEqual(["issue list", "issue create"], calls)
        self.assertEqual("issue=12\n", output)

    def test_a_comment_on_the_open_one_is_not(self) -> None:
        calls, output = self.run_step('[{"number": 11, "title": "main is red: CI"}]')
        self.assertEqual(["issue list", "issue comment"], calls)
        self.assertEqual("", output)

    def test_a_comment_is_one_the_retry_counts_and_names_the_red_run(self) -> None:
        counted = re.search(
            r'startswith\("([^"]+)"\)\) then\s+\["again", \$at, \(\.body \| capture\("([^"]+)"\)\.id\)',
            RETRY
        )
        self.assertIsNotNone(counted, "retry.sh no longer reads a later red run's comment in the form known here")
        opening, link = counted.groups()
        self.run_step('[{"number": 11, "title": "main is red: CI"}]', rerun=f"Rerun beside {RUN}59.")
        self.assertEqual(opening, self.comment[:len(opening)])
        self.assertEqual("60", re.search(link.replace("(?<", "(?P<"), self.comment)["id"])


class TheRecordStep(unittest.TestCase):
    def test_it_runs_the_recorder_for_a_new_issue_alone(self) -> None:
        text = step(RECORD_STEP)
        self.assertTrue((ROOT / ".github" / "main-red" / "record.sh").is_file())
        self.assertIn('        run: bash .github/main-red/record.sh "$ISSUE"\n', text)
        self.assertEqual(2, FILE_JOB.count("if: steps.file.outputs.issue != ''\n"))
        self.assertIn("          sparse-checkout: .github/main-red\n", FILE_JOB)

    def test_it_is_given_every_variable_the_recorder_reads(self) -> None:
        usage = (ROOT / ".github" / "main-red" / "record.sh").read_text(encoding="utf-8")
        for name in ("GH_REPO", "RUN_ID", "RUN_URL", "HEAD_SHA", "WORKFLOW", "CODE_JOBS", "CODE_TESTS"):
            with self.subTest(name):
                self.assertIn(name, usage)
                self.assertIn(f"          {name}: ", step(RECORD_STEP))

    def matches(self, variable: str, names: list[str]) -> set[str]:
        """The names record.sh's own `[[ $name == $PATTERN ]]` admits."""
        pattern = re.search(rf"^          {variable}: '(.*)'$", step(RECORD_STEP), flags=re.MULTILINE).group(1)
        done = subprocess.run(
            [BASH, "-c", 'for n in "$@"; do if [[ $n == $P ]]; then echo "$n"; fi; done', "-", *names],
            capture_output=True,
            encoding="utf-8",
            check=True,
            env=os.environ | {"P": pattern},
        )
        return set(done.stdout.splitlines())

    def test_a_job_is_harness_where_it_runs_a_claude_suite_and_code_anywhere_else(self) -> None:
        jobs = {job: "\n".join(lines) for job, lines in pipeline_gate.read_jobs(CI).items()}
        harness = {job for job, text in jobs.items() if re.search(r"^ +run: python .*\.claude/", text, re.MULTILINE)}
        self.assertTrue(harness)
        legs = {job: f"{job} (windows-latest)" if "matrix:" in jobs[job] else job for job in jobs}
        self.assertEqual({legs[job] for job in jobs if job not in harness}, self.matches("CODE_JOBS", [*legs.values()]))

    def test_the_one_code_suite_a_harness_job_runs_is_named(self) -> None:
        code, harness = "test_suite_budget.Budget.test_x", "test_main_red_open.Open.test_x"
        self.assertTrue((ROOT / "tools" / "suite-budget" / "test_suite_budget.py").is_file())
        self.assertEqual({code}, self.matches("CODE_TESTS", [code, harness]))


if __name__ == "__main__":
    unittest.main()
