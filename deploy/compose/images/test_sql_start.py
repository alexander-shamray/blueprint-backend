"""A workflow that starts the whole Compose stack starts SQL Server alone first, and keeps its report when it fails.

    py -3.14 -m unittest discover -s deploy/compose/images
"""

from __future__ import annotations

import re
import unittest
from pathlib import Path

WORKFLOWS = Path(__file__).resolve().parents[3] / ".github" / "workflows"
JOB = re.compile(r"^  ([\w-]+):\s*$")
UP = re.compile(r"docker compose (?:-f \S+ )+up (?P<arguments>.*)$")
KEEP = "deploy/compose/keep-sql-report.sh"
DOWN = re.compile(r"docker compose (?:-f \S+ )+down\b")


def jobs(text: str) -> dict[str, list[str]]:
    """Each job's lines, comments left out."""
    found: dict[str, list[str]] = {}
    lines = iter(text.splitlines())
    for line in lines:
        if line.rstrip() == "jobs:":
            break
    name = None
    for line in lines:
        if line.lstrip().startswith("#"):
            continue
        key = JOB.match(line)
        if key:
            name = key.group(1)
            found[name] = []
        elif name:
            found[name].append(line)
    return found


def services(line: str) -> list[str] | None:
    """The services an `up` on this line names, empty for the whole stack; None where the line has no `up`."""
    match = UP.search(line)
    return None if match is None else [word for word in match["arguments"].split() if not word.startswith("-")]


def problems(job: list[str]) -> list[str]:
    """What a job that starts the whole stack leaves out; a job that starts none leaves out nothing."""
    ups = [(index, named) for index, named in enumerate(map(services, job)) if named is not None]
    whole = [index for index, named in ups if not named]
    if not whole:
        return []
    found = []
    if ups[0][1] != ["sql"] or "--wait" not in job[ups[0][0]]:
        found.append("the first `up` is not SQL Server alone, waited for")
    kept = [index for index, line in enumerate(job) if KEEP in line]
    down = [index for index, line in enumerate(job) if DOWN.search(line)]
    if not kept or (down and kept[0] > down[0]):
        found.append(f"{KEEP} does not run before the stack is torn down")
    return found


class SqlStartTests(unittest.TestCase):
    def test_every_job_that_starts_the_stack_starts_sql_server_first_and_keeps_its_report(self):
        starting = set()
        for path in sorted(WORKFLOWS.glob("*.yml")):
            for name, job in jobs(path.read_text(encoding="utf-8")).items():
                if any(services(line) == [] for line in job):
                    starting.add((path.name, name))
                with self.subTest(workflow=path.name, job=name):
                    self.assertEqual(problems(job), [])

        # So that a search which stops reaching a job is a failure. The game days may be gone (ADR-460).
        known = {("compose.yml", "smoke"), ("compose.yml", "published")}
        if (WORKFLOWS / "game-day.yml").exists():
            known.add(("game-day.yml", "run"))
        self.assertLessEqual(known, starting)

    def test_the_workflow_that_runs_this_starts_on_a_change_to_any_workflow(self):
        text = (WORKFLOWS / "compose-images.yml").read_text(encoding="utf-8")

        self.assertEqual(text.count("      - '.github/workflows/**'\n"), 2)

    def test_a_job_that_starts_the_rest_first_or_drops_the_report_is_named(self):
        first = '        run: docker compose -f "$MODEL" up -d --wait sql'
        rest = '        run: docker compose -f "$MODEL" up -d --wait'
        keep = f'        run: bash {KEEP} "$MODEL" out'
        down = '        run: docker compose -f "$MODEL" down -v'

        self.assertEqual(problems([first, rest, keep, down]), [])
        self.assertEqual(problems([down]), [])
        for job in (
            [rest, keep, down],
            [rest, first, keep, down],
            [first.replace(" --wait", ""), rest, keep, down],
            [first, rest, down],
            [first, rest, down, keep]
        ):
            with self.subTest(job=job):
                self.assertEqual(len(problems(job)), 1)


if __name__ == "__main__":
    unittest.main()
