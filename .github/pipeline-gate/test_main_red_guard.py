"""main_red_guard.py, and the workflows it decides for: what runs at merge time, and what a call of ci.yml reaches."""
from __future__ import annotations

import io
import json
import re
import subprocess
import tempfile
import unittest
from contextlib import redirect_stderr, redirect_stdout
from pathlib import Path

import main_red_guard
import pipeline_gate

ROOT = Path(main_red_guard.__file__).resolve().parents[2]
WORKFLOWS = ROOT / ".github" / "workflows"
CI = (WORKFLOWS / "ci.yml").read_text(encoding="utf-8")
GUARD = (WORKFLOWS / "main-red-guard.yml").read_text(encoding="utf-8")

# A top-level `&&` term that is false for the guard's call: a dispatch on main, with `inputs.ref` set and no change
# for `changes` to have read.
NOT_ON_A_CALL = {
    "!inputs.ref",
    "github.event_name == 'pull_request'",
    "github.event_name == 'push'",
    "github.ref != 'refs/heads/main'",
    "needs.changes.outputs.guard == 'true'",
}
CHECKOUT_STEP = re.compile(r"^      - uses: actions/checkout@.*\n((?:        .*\n)*)", flags=re.MULTILINE)

# A workflow a push to main runs and no pull request does, or not for the same paths, and why the guard leaves it.
LEFT_TO_MAIN = {
    "cache-cleanup.yml": "deletes caches and tests nothing",
    "setup-site.yml": "gates.yml builds the site on the pull request",
    "setup-tools.yml": "skips every step but the checkout while there is no setup/manifest.json",
}


def job_texts(workflow: str) -> dict[str, str]:
    return {job: "\n".join(lines) + "\n" for job, lines in pipeline_gate.read_jobs(workflow).items()}


def grants(job: str) -> dict[str, str]:
    """The scopes of a job's own `permissions:` block."""
    block = re.search(r"^    permissions:\n((?:      .*\n)+)", job, flags=re.MULTILINE)
    return dict(re.findall(r"^      ([a-z-]+): (read|write)$", block.group(1), flags=re.MULTILINE)) if block else {}


def call_problems(workflow: str) -> list[str]:
    """What would make the guard's call test less than the stages, or test `main` in place of the merge."""
    problems: list[str] = []
    for job, text in job_texts(workflow).items():
        terms = pipeline_gate._conjuncts(pipeline_gate.read_job_condition(workflow, job) or "")
        if NOT_ON_A_CALL & set(terms):
            if pipeline_gate.CODE_GATE in text:
                problems.append(f"{job} is a stage a pull request skips, and the call skips it too")
            continue
        for keys in CHECKOUT_STEP.findall(text):
            if "if: github.event_name == 'pull_request'" in keys:
                continue
            if "          ref: ${{ inputs.ref }}\n" not in keys:
                problems.append(f"{job} runs on the call and checks out main")
            if "write" in grants(text).values():
                problems.append(f"{job} runs the merge's code beside a write grant")
    return problems


class Merge(unittest.TestCase):
    """A scratch repository whose HEAD merges a pull request's head into `main`."""

    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.git("init", "--quiet", "--initial-branch=main")
        self.write(".github/workflows/ci.yml", CI)
        self.causes([])
        self.commit("base")

    def git(self, *arguments: str) -> str:
        identity = ["-c", "user.name=t", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false"]
        return subprocess.run(
            ["git", "-C", str(self.root), *identity, *arguments],
            capture_output=True,
            encoding="utf-8",
            check=True
        ).stdout.strip()

    def write(self, path: str, text: str) -> None:
        file = self.root / path
        file.parent.mkdir(parents=True, exist_ok=True)
        file.write_text(text, encoding="utf-8", newline="\n")

    def causes(self, causes: list) -> None:
        self.write(main_red_guard.CAUSES, json.dumps({"causes": causes}))

    def commit(self, message: str) -> str:
        self.git("add", "--all")
        self.git("commit", "--quiet", "--message", message)
        return self.git("rev-parse", "HEAD")

    def head(self, *paths: str) -> str:
        """Commits a change to each path on the pull request's branch."""
        if self.git("branch", "--list", "change"):
            self.git("switch", "--quiet", "change")
        else:
            self.git("switch", "--quiet", "--create", "change")
        for path in paths:
            self.write(path, f"{self.git('rev-parse', 'HEAD')}\n")
        return self.commit("change")

    def merge(self) -> None:
        self.git("switch", "--quiet", "--detach", "main")
        self.git("merge", "--quiet", "--no-ff", "--message", "merge", "change")

    def decide(self, since: str = "") -> dict:
        return main_red_guard.decide(self.root, self.git("rev-parse", "main"), since)


CAUSE = {"issue": 7, "paths": ["docs/runbooks/"], "os": "ubuntu-latest", "run": "true"}


class TheStages(Merge):
    def test_a_change_no_stage_reads_runs_them(self) -> None:
        self.head("docs/roadmap.md", ".claude/hooks/a.py")
        self.merge()
        self.assertTrue(self.decide()["stages"])

    def test_a_change_its_own_run_tested_does_not(self) -> None:
        self.head("docs/roadmap.md", "src/A.cs")
        self.merge()
        self.assertFalse(self.decide()["stages"])

    def test_a_document_a_stage_reads_was_tested(self) -> None:
        self.head("docs/personal-data.md")
        self.merge()
        self.assertFalse(self.decide()["stages"])

    def test_what_main_changed_meanwhile_is_not_the_pull_requests(self) -> None:
        self.head("docs/roadmap.md")
        self.git("switch", "--quiet", "main")
        self.write("src/A.cs", "main's\n")
        self.commit("main moves")
        self.merge()
        self.assertTrue(self.decide()["stages"])

    def test_a_commit_that_is_no_merge_is_refused(self) -> None:
        self.head("docs/roadmap.md")
        with self.assertRaisesRegex(main_red_guard.GuardError, "no merge commit"):
            self.decide()

    def test_filters_that_cannot_be_read_are_refused(self) -> None:
        self.write(".github/workflows/ci.yml", "name: CI\n")
        self.commit("no filters")
        self.head("docs/roadmap.md")
        self.merge()
        with self.assertRaises(main_red_guard.GuardError):
            self.decide()


class AMergeOfAnOlderMain(Merge):
    """`main` has moved since GitHub built the merge."""

    def main_moves(self, path: str, text: str) -> None:
        """Commits to `main` after the merge, and leaves the merge checked out as the workflow does."""
        merge = self.git("rev-parse", "HEAD")
        self.git("switch", "--quiet", "main")
        self.write(path, text)
        self.commit("main moves")
        self.git("switch", "--quiet", "--detach", merge)

    def test_the_stages_run_on_it_and_the_run_says_so(self) -> None:
        self.head("docs/roadmap.md")
        base = self.git("rev-parse", "main")
        self.merge()
        self.main_moves("src/A.cs", "main's\n")
        with redirect_stderr(io.StringIO()) as err:
            self.assertTrue(self.decide()["stages"])
        self.assertIn(
            f"::notice::GitHub's merge is into {base}, older than main's {self.git('rev-parse', 'main')}",
            err.getvalue())

    def test_stages_main_changed_since_are_refused_with_the_rebase_they_need(self) -> None:
        """The call runs `main`'s ci.yml, whose new step may read a file the older merge lacks."""
        self.head("docs/roadmap.md")
        self.merge()
        self.main_moves(main_red_guard.STAGES, CI + "# main's\n")
        with self.assertRaisesRegex(main_red_guard.GuardError, "ci.yml it lacks: rebase the branch onto main"):
            self.decide()

    def test_a_cause_it_holds_runs_on_it(self) -> None:
        self.causes([CAUSE])
        self.commit("a cause")
        self.head("src/A.cs", "docs/runbooks/a.md")
        self.merge()
        self.main_moves("src/B.cs", "main's\n")
        with redirect_stderr(io.StringIO()):
            self.assertEqual({"stages": False, "causes": [CAUSE]}, self.decide())

    def test_one_from_before_the_guard_passes_where_nothing_is_to_run(self) -> None:
        self.git("rm", "--quiet", main_red_guard.CAUSES)
        self.commit("no guard yet")
        self.head("src/A.cs")
        self.merge()
        self.main_moves(main_red_guard.CAUSES, json.dumps({"causes": []}))
        self.assertEqual({"stages": False, "causes": []}, self.decide())

    def test_a_cause_main_gained_since_is_read_and_refused(self) -> None:
        self.head("src/A.cs", "docs/runbooks/a.md")
        self.merge()
        self.main_moves(main_red_guard.CAUSES, json.dumps({"causes": [CAUSE]}))
        with self.assertRaisesRegex(main_red_guard.GuardError, "causes.json it lacks: rebase the branch onto main"):
            self.decide()

    def test_a_filter_main_gained_since_does_not_say_the_stages_ran(self) -> None:
        """The pull request's own run read the older filters, by which it skipped them."""
        self.head("docs/roadmap.md")
        self.merge()
        read = "              - 'docs/personal-data.md'\n"
        self.assertIn(read, CI)
        self.main_moves(".github/workflows/ci.yml", CI.replace(read, read + "              - 'docs/roadmap.md'\n"))
        with self.assertRaisesRegex(main_red_guard.GuardError, "rebase the branch onto main"):
            self.decide()

    def test_a_head_that_no_longer_merges_is_refused_as_that(self) -> None:
        self.head("src/A.cs")
        self.merge()
        self.main_moves("src/A.cs", "main's\n")
        with self.assertRaisesRegex(main_red_guard.GuardError, "does not merge.*rebase the branch onto main"):
            self.decide()

    def test_a_main_this_clone_lacks_is_refused(self) -> None:
        self.head("src/A.cs")
        self.merge()
        with self.assertRaisesRegex(main_red_guard.GuardError, "lacks main's"):
            main_red_guard.decide(self.root, "0" * 39 + "1")

    def test_a_merge_of_a_newer_main_than_the_runs_is_current(self) -> None:
        started = self.git("rev-parse", "main")
        self.head("docs/roadmap.md")
        self.git("switch", "--quiet", "main")
        self.write("src/A.cs", "main's\n")
        self.commit("main moves")
        self.merge()
        self.assertTrue(main_red_guard.decide(self.root, started)["stages"])


class AfterAPass(Merge):
    def test_nothing_changed_since_runs_nothing(self) -> None:
        since = self.head("docs/roadmap.md")
        self.merge()
        self.assertFalse(self.decide(since)["stages"])

    def test_a_later_commit_runs_the_stages_again(self) -> None:
        since = self.head("docs/roadmap.md")
        self.head("docs/testing.md")
        self.merge()
        self.assertTrue(self.decide(since)["stages"])

    def test_the_pull_requests_run_is_judged_over_the_whole_of_it(self) -> None:
        since = self.head("src/A.cs")
        self.head("docs/roadmap.md")
        self.merge()
        self.assertFalse(self.decide(since)["stages"])

    def test_main_moving_past_it_runs_the_whole_again(self) -> None:
        since = self.head("docs/roadmap.md")
        self.git("switch", "--quiet", "main")
        self.write("src/A.cs", "main's\n")
        self.commit("main moves")
        self.merge()
        self.assertTrue(self.decide(since)["stages"])

    def test_a_head_this_clone_lacks_runs_the_whole_again(self) -> None:
        self.head("docs/roadmap.md")
        self.merge()
        self.assertTrue(self.decide("0" * 39 + "1")["stages"])


class TheCauses(Merge):
    def listed(self) -> None:
        self.causes([CAUSE])
        self.commit("a cause")

    def test_one_whose_paths_are_touched_runs(self) -> None:
        self.listed()
        self.head("docs/runbooks/a.md")
        self.merge()
        self.assertEqual([CAUSE], self.decide()["causes"])

    def test_one_whose_paths_are_not_does_not(self) -> None:
        self.listed()
        self.head("docs/roadmap.md")
        self.merge()
        self.assertEqual([], self.decide()["causes"])

    def test_one_is_not_run_again_for_what_already_passed(self) -> None:
        self.listed()
        since = self.head("docs/runbooks/a.md")
        self.head("docs/roadmap.md")
        self.merge()
        self.assertEqual([], self.decide(since)["causes"])

    def test_one_listed_after_the_pass_reads_the_whole(self) -> None:
        since = self.head("docs/runbooks/a.md")
        self.causes([CAUSE])
        self.commit("a cause")
        self.merge()
        self.assertEqual([CAUSE], self.decide(since)["causes"])

    def test_an_entry_the_matrix_could_not_run_is_refused(self) -> None:
        for wrong in (
            {"issue": "7"},
            {"issue": True},
            {"issue": 0},
            {"paths": []},
            {"paths": "docs/"},
            {"paths": [""]},
            {"os": "self-hosted"},
            {"run": " "},
            {"extra": 1},
        ):
            with self.subTest(wrong):
                self.causes([CAUSE | wrong])
                with self.assertRaises(main_red_guard.GuardError):
                    main_red_guard.load_causes(self.root)
        self.write(main_red_guard.CAUSES, "[]")
        with self.assertRaises(main_red_guard.GuardError):
            main_red_guard.load_causes(self.root)

    def test_the_repositorys_own_list_is_readable(self) -> None:
        main_red_guard.load_causes(ROOT)


class TheOutputs(Merge):
    def run_main(self, *arguments: str) -> tuple[int, str, str]:
        out, err = io.StringIO(), io.StringIO()
        with redirect_stdout(out), redirect_stderr(err):
            code = main_red_guard.main(["main_red_guard.py", *arguments])
        return code, out.getvalue(), err.getvalue()

    def test_two_lines_the_workflow_reads(self) -> None:
        self.causes([CAUSE | {"run": "a\nb"}])
        self.commit("a cause")
        self.head("docs/runbooks/a.md")
        self.merge()
        code, out, _ = self.run_main(str(self.root), "--main", self.git("rev-parse", "main"), "--since", "")
        self.assertEqual(0, code)
        stages, causes = out.splitlines()
        self.assertEqual("stages=true", stages)
        self.assertEqual([CAUSE | {"run": "a\nb"}], json.loads(causes.removeprefix("causes=")))

    def test_a_refusal_prints_no_output(self) -> None:
        code, out, err = self.run_main(str(self.root), "--main", self.git("rev-parse", "main"))
        self.assertEqual((1, ""), (code, out))
        self.assertIn("no merge commit", err)


class TheCallOfCi(unittest.TestCase):
    def test_every_stage_runs_on_the_merge_and_holds_no_write_grant(self) -> None:
        self.assertEqual([], call_problems(CI))

    def test_the_gated_jobs_are_found(self) -> None:
        gated = {job for job, text in job_texts(CI).items() if pipeline_gate.CODE_GATE in text}
        self.assertLessEqual({"scaffold-build", "packages", *pipeline_gate.CODE_GATED_JOBS}, gated)

    def test_each_way_the_call_could_test_less_is_seen(self) -> None:
        gate = f"    if: {pipeline_gate.CODE_GATE}\n"
        for old, new, problem in (
            ("          ref: ${{ inputs.ref }}\n", "          fetch-depth: 1\n", "checks out main"),
            (gate, gate.rstrip("\n") + " && !inputs.ref\n", "the call skips it too"),
            # The comment is a called job's, where the first 30-minute bound in the file is not.
            (
                "ends any other hang itself.\n    timeout-minutes: 30\n    steps:\n",
                "ends any other hang itself.\n    timeout-minutes: 30\n    permissions:\n      issues: write\n    steps:\n",
                "beside a write grant"),
        ):
            with self.subTest(problem):
                self.assertIn(old, CI)
                self.assertTrue(any(problem in found for found in call_problems(CI.replace(old, new, 1))))

    def test_the_caller_grants_what_every_called_job_asks_for(self) -> None:
        """GitHub refuses to start a run whose called jobs, skipped or not, ask for more than their caller holds."""
        union: dict[str, str] = {"contents": "read"}
        for text in job_texts(CI).values():
            for scope, level in grants(text).items():
                union[scope] = "write" if "write" in (level, union.get(scope)) else "read"
        self.assertEqual(union, grants(job_texts(GUARD)["ci"]))

    def test_the_guards_own_jobs_that_check_the_merge_out_hold_no_write_grant(self) -> None:
        for job in ("decide", "cause"):
            with self.subTest(job=job):
                self.assertEqual("read", grants(job_texts(GUARD)[job]).get("contents"))
                self.assertNotIn("write", grants(job_texts(GUARD)[job]).values())

    def test_the_guard_calls_it_and_runs_this_file(self) -> None:
        here = Path(main_red_guard.__file__).resolve().relative_to(ROOT).as_posix()
        self.assertIn(f'python {here} merge --main "$GITHUB_SHA" ', GUARD)
        self.assertIn("    uses: ./.github/workflows/ci.yml\n", job_texts(GUARD)["ci"])

    def test_nothing_it_runs_can_save_to_mains_cache(self) -> None:
        """A job's own `cache-mode` would lift the workflow's, and one in ci.yml asking for more would not start."""
        self.assertRegex(GUARD, r"(?m)^cache-mode: read$")
        self.assertNotRegex(GUARD, r"(?m)^ +[\"']?cache-mode\b")
        self.assertNotRegex(CI, r"(?m)^ *[\"']?cache-mode\b")

    def test_a_causes_check_fails_on_any_of_its_commands(self) -> None:
        """The inner shell takes none of the step's options, so a last command that passes would pass the check."""
        self.assertIn('        run: bash -eo pipefail -c "$CHECK"\n', job_texts(GUARD)["cause"])


class WhatMainRunsBeside(unittest.TestCase):
    def test_a_pull_request_runs_it_too_or_it_is_named_here(self) -> None:
        """ci.yml's own skips are above; codeql.yml's, of a language the change holds none of, are the README's."""
        left: set[str] = set()
        pushed = 0
        for path in WORKFLOWS.glob("*.yml"):
            text = path.read_text(encoding="utf-8")
            if not pipeline_gate.runs_on_main_push(text):
                continue
            pushed += 1
            events = pipeline_gate.read_events(text)
            filters = [
                pipeline_gate._list(*found) if (found := pipeline_gate._key(events.get(event, []), "paths", 4)) else []
                for event in ("push", "pull_request")
            ]
            types = pipeline_gate._key(events.get("pull_request", []), "types", 4)
            opened = "pull_request" in events and (types is None or "opened" in pipeline_gate._list(*types))
            if not opened or filters[0] != filters[1]:
                left.add(path.name)
        self.assertGreater(pushed, len(LEFT_TO_MAIN))
        self.assertEqual(set(LEFT_TO_MAIN), left)

    def test_setup_tools_still_tests_nothing(self) -> None:
        """Its legs are the guard's to run once this repository keeps a setup manifest."""
        self.assertIn("hashFiles('setup/manifest.json') != ''", (WORKFLOWS / "setup-tools.yml").read_text("utf-8"))
        self.assertFalse((ROOT / "setup" / "manifest.json").exists())


if __name__ == "__main__":
    unittest.main()
