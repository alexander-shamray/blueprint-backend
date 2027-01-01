# Removed with: Catalog, Inventory, Ordering, Payments, Shipping
"""What the two-version run starts, on which image, and what it takes for a break; the run itself needs Docker."""

from __future__ import annotations

import contextlib
import io
import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path, PurePosixPath
from unittest import mock

import release_gate as gate
import two_versions as run

sys.path.append(str(run.ROOT / "deploy" / "workflow_paths"))
import workflow_paths  # noqa: E402

DONE = "service_completed_successfully"


def service(name: str = "", **waits: str) -> dict:
    built = {"build": {"context": "."}, "image": f"blueprint.local/{name}:local"} if name else {"image": "redis:8"}
    return {**built, "depends_on": {on: {"condition": how} for on, how in waits.items()}}


MODEL = {"services": {
    "sample-migrator": service("sample-migrator", store="service_healthy"),
    "sample-api": service("sample-api", **{"sample-migrator": DONE, "store-init": DONE}),
    "fresh-api": service("fresh-api", **{"sample-migrator": DONE}),
    "broker": {"build": {"context": "."}},
    "store-init": service(),
    "store": service()}}
UNITS = "    image: ${R}/sample-migrator:${T}\n    image: ${R}/sample-api:${T}\n"


class ImagesTests(unittest.TestCase):
    def setUp(self) -> None:
        self.held = run.images(MODEL, UNITS)

    def images(self, **on: bool) -> dict[str, str]:
        chosen = self.held.chosen("old/{}:main", "new/{}:local", **on)
        return {service: said["image"] for service, said in chosen["services"].items()}

    def test_the_hosts_and_the_migrators_come_from_the_model(self) -> None:
        self.assertEqual(["fresh-api", "sample-api"], self.held.hosts)
        self.assertEqual({"sample-migrator"}, self.held.migrators)

    def test_each_half_takes_its_own_version(self) -> None:
        self.assertEqual(
            {
                "sample-migrator": "new/sample-migrator:local",
                "sample-api": "old/sample-api:main",
                "fresh-api": "new/fresh-api:local"},
            self.images(hosts_new=False, migrators_new=True))
        self.assertEqual("new/sample-api:local", self.images(hosts_new=True, migrators_new=True)["sample-api"])

    def test_a_service_the_running_version_lacks_is_never_asked_of_it(self) -> None:
        self.assertEqual(
            {
                "sample-migrator": "old/sample-migrator:main",
                "sample-api": "old/sample-api:main",
                "fresh-api": "new/fresh-api:local"},
            self.images(hosts_new=False, migrators_new=False))

    def test_a_run_that_would_compare_nothing_is_refused(self) -> None:
        for units in ("", "image: ${R}/sample-api:${T}", "image: ${R}/sample-migrator:${T}"):
            with self.subTest(units), self.assertRaises(run.Broken):
                run.images(MODEL, units)


class StackTests(unittest.TestCase):
    def project(self, *arguments: str) -> list[str]:
        """What names the project in the first command to reach Compose."""
        failed = subprocess.CompletedProcess([], 1, "", "")
        with (
            mock.patch.object(run, "excepted", return_value=[]),
            mock.patch.object(run, "model_of", return_value=MODEL),
            mock.patch.object(run, "units_at", return_value=UNITS),
            mock.patch.object(run.subprocess, "run", return_value=failed) as asked,
            contextlib.redirect_stdout(io.StringIO()),
            contextlib.redirect_stderr(io.StringIO())
        ):
            self.assertEqual(1, run.main(["--base", "HEAD", "--old", "old/{}:main", *arguments]))
        command = asked.call_args_list[0].args[0]
        return command[2:command.index("-f")]

    def test_the_stack_is_the_models_own_project_which_the_build_and_the_teardown_use(self) -> None:
        self.assertEqual([], self.project())
        self.assertEqual(["-p", "other"], self.project("--project", "other"))


    def test_sql_server_starts_alone_and_healthy_before_the_rest(self) -> None:
        stack = mock.Mock()
        stack.held.known = {"sample-api"}
        stack.walk.side_effect = run.Broken("far enough")
        with contextlib.redirect_stdout(io.StringIO()), self.assertRaises(run.Broken):
            run.run(stack)
        names = [name for name, _, _ in stack.method_calls]
        started = [call.args for call in stack.compose.call_args_list if call.args[0] == "up"]
        self.assertEqual(1, len(started))
        self.assertEqual("sql", started[0][-1])
        self.assertIn("--wait", started[0])
        self.assertLess(max(at for at, name in enumerate(names) if name == "compose"), names.index("up"))


class CarryTests(unittest.TestCase):
    def carried(self, walking: mock.Mock, **compose: object) -> str:
        """What `carry` refuses with, the walk being `walking`."""
        with (
            tempfile.TemporaryDirectory() as scratch,
            mock.patch.object(run.subprocess, "Popen", return_value=walking),
            mock.patch.object(run.Stack, "compose", **compose),
            contextlib.redirect_stdout(io.StringIO()),
            self.assertRaises(run.Broken) as refused
        ):
            stack = run.Stack(None, "old/{}", "new/{}", run.images(MODEL, UNITS), Path(scratch))
            stack.carry(hosts_new=True)
        return str(refused.exception)

    def test_a_stack_that_does_not_start_ends_the_walk_and_is_what_is_reported(self) -> None:
        walking = mock.Mock(**{"poll.return_value": 1})
        self.assertEqual("no start", self.carried(walking, side_effect=run.Broken("no start")))
        walking.kill.assert_called_once_with()

    def test_a_walk_that_failed_before_the_hosts_stopped_is_not_laid_on_the_other_version(self) -> None:
        early = mock.Mock(**{"poll.return_value": 1, "wait.return_value": 1})
        self.assertEqual(run.UNFINISHED, self.carried(early, return_value=""))
        late = mock.Mock(**{"poll.side_effect": [1, None], "wait.return_value": 1})
        self.assertIn("not finished by the other", self.carried(late, return_value=""))


class ScratchTests(unittest.TestCase):
    def test_a_file_still_held_in_the_scratch_folder_does_not_hide_the_refusal(self) -> None:
        def held(stack: run.Stack) -> None:
            log = (stack.scratch / "walk.log").open("w", encoding="utf-8")
            self.addCleanup(log.close)
            raise run.Broken("the refusal")

        said = io.StringIO()
        with (
            mock.patch.object(run, "excepted", return_value=[]),
            mock.patch.object(run, "model_of", return_value=MODEL),
            mock.patch.object(run, "units_at", return_value=UNITS),
            mock.patch.object(run, "run", held),
            contextlib.redirect_stderr(said)
        ):
            self.assertEqual(1, run.main(["--base", "HEAD", "--old", "old/{}:main"]))
        self.assertIn("the refusal", said.getvalue())


class DeadTests(unittest.TestCase):
    def test_only_an_error_queue_that_holds_a_message_counts(self) -> None:
        self.assertEqual(
            ["sample_error holds 2"],
            run.dead("name\tmessages\nsample\t4\nsample_error\t2\nother_error\t0\n"))


class ExceptedTests(unittest.TestCase):
    ADR = "docs/backend-architecture/adr/ADR-900-a-stop.md"

    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.git("init", "--quiet")
        self.record("Count")
        self.git("-c", "user.name=t", "-c", "user.email=t@t", "-c", "commit.gpgsign=false", "commit", "-qm", "main")

    def git(self, *arguments: str) -> None:
        subprocess.run(["git", "-C", str(self.root), *arguments], check=True, capture_output=True)

    def record(self, *columns: str, adr: str = "ADR-900") -> None:
        """Stages a record, and leaves HEAD where it was."""
        entries = [{
            "breaks": f"schema Sample sample.Items.{column} removed",
            "adr": adr,
            "approved": "https://github.com/o/r/issues/7"} for column in columns]
        for path, text in {gate.RECORD: json.dumps(entries), self.ADR: ""}.items():
            (self.root / path).parent.mkdir(parents=True, exist_ok=True)
            (self.root / path).write_text(text, encoding="utf-8")
        self.git("add", "--all")

    def ran(self) -> tuple[int, bool, str]:
        """The exit, whether the servers were asked for, and what was said."""
        said = io.StringIO()
        with (
            mock.patch.object(run, "ROOT", self.root),
            mock.patch.object(run, "model_of", side_effect=run.Broken("asked")) as asked,
            contextlib.redirect_stdout(said),
            contextlib.redirect_stderr(said)
        ):
            code = run.main(["--base", "HEAD", "--old", "old/{}:main"])
        return code, asked.called, said.getvalue()

    def test_a_break_this_change_is_let_through_with_is_said_and_starts_nothing(self) -> None:
        self.record("Count", "Name")
        code, asked, said = self.ran()
        self.assertEqual((0, False), (code, asked))
        self.assertIn("ADR-900", said)
        self.assertIn("sample.Items.Name removed", said)
        self.assertNotIn("sample.Items.Count", said)

    def test_an_entry_an_earlier_change_made_lets_nothing_off(self) -> None:
        self.assertEqual((1, True), self.ran()[:2])

    def test_a_record_that_does_not_read_is_no_pass(self) -> None:
        self.record("Count", "Name", adr="ADR-901")
        code, asked, said = self.ran()
        self.assertEqual((2, False), (code, asked))
        self.assertIn("ADR-901 is no decision", said)


class RepositoryTests(unittest.TestCase):
    def test_a_change_to_any_schema_stored_value_contract_or_proto_starts_the_run(self) -> None:
        head = gate.Revision(gate.ROOT, "HEAD")
        sources = head.read(head.paths(gate.SOURCE))
        stored = gate.vocabularies(sources)
        declaring = {path for path, source in sources.items()
                     if any((owner, name) in stored for owner in (gate.owner_of(path), "contracts")
                            for name, _ in (*gate.said_by(source).enums, *gate.said_by(source).constants))}
        self.assertTrue(declaring)
        workflow = (run.ROOT / ".github" / "workflows" / "release-gate.yml").read_text(encoding="utf-8")
        filters = workflow_paths.trigger_paths(workflow, "pull_request")
        for path in {*declaring, *head.paths(gate.SNAPSHOT), *head.paths(gate.MIGRATION), *head.paths(gate.PROTO)}:
            with self.subTest(path):
                self.assertTrue(any(PurePosixPath(path).full_match(each) for each in filters))

    def test_the_workflow_keeps_sql_servers_report_before_it_tears_the_stack_down(self) -> None:
        workflow = (run.ROOT / ".github" / "workflows" / "release-gate.yml").read_text(encoding="utf-8")
        steps = [line for line in workflow.splitlines() if line.lstrip().startswith("run: ")]
        kept = [at for at, line in enumerate(steps) if "deploy/compose/keep-sql-report.sh" in line]
        down = [at for at, line in enumerate(steps) if " down -v" in line]
        self.assertEqual((1, 1), (len(kept), len(down)))
        self.assertLess(kept[0], down[0])

    def test_every_published_image_is_found_where_the_running_versions_are_read(self) -> None:
        inside = subprocess.run(
            ["git", "grep", "-hoE", r"/[a-z-]+:\$\{BLUEPRINT_TAG", "HEAD", "--", run.UNITS],
            cwd=run.ROOT,
            capture_output=True,
            encoding="utf-8",
            check=True).stdout.split()
        self.assertTrue(inside)
        self.assertEqual(len(inside), run.units_at("HEAD").count("BLUEPRINT_TAG"))


if __name__ == "__main__":
    unittest.main()
