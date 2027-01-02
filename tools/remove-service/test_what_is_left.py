"""The tree every removal leaves, made once from this repository: its CI files, its gates and the files that still name
a sample service (ADR-447). Run: cd tools/remove-service && py -3.14 -m unittest
"""

import atexit
import contextlib
import functools
import io
import re
import shutil
import subprocess
import tempfile
import unittest
from dataclasses import dataclass
from pathlib import Path
from unittest import mock

import remove_service  # first: it puts tools/new-service on sys.path
import ci_files
import gates_after
import message_files
import named_files
import shared_tests
from new_service import Names, ScaffoldError

REPO_ROOT = Path(__file__).resolve().parents[2]


def copy_of_the_repository(destination: Path) -> Path:
    """Every file a commit would hold, so a developer's own ignored files decide nothing."""
    listed = subprocess.run(
        ["git", "ls-files", "-z", "--cached", "--others", "--exclude-standard"],
        cwd=REPO_ROOT,
        capture_output=True,
        check=True).stdout.decode("utf-8")
    made: set[Path] = set()
    for relative in filter(None, listed.split("\0")):
        source, target = REPO_ROOT / relative, destination / relative
        if not source.is_file():
            continue
        if target.parent not in made:
            target.parent.mkdir(parents=True, exist_ok=True)
            made.add(target.parent)
        shutil.copyfile(source, target)
    return destination


@dataclass(frozen=True)
class Emptied:
    """A copy of this repository with every service removed, and what that run answered and printed."""

    root: Path
    services: list[Names]
    code: int
    out: str


@functools.cache
def emptied() -> Emptied:
    """One copy for every class that reads it, since making it is most of their time."""
    directory = tempfile.TemporaryDirectory(prefix="rs-")
    atexit.register(directory.cleanup)
    root = copy_of_the_repository(Path(directory.name) / "t")
    services = [Names(name) for name in shared_tests.service_names(root)]
    out = io.StringIO()
    with contextlib.redirect_stdout(out):
        # The empty platform has nothing left to take.
        code = remove_service.main(["--all", "--repo-root", str(root)]) if services else 0
    return Emptied(root, services, code, out.getvalue())


class EmptyPlatformTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.root, cls.services = emptied().root, emptied().services

    def test_each_gate_passes_and_refuses_the_mistake_planted_for_it(self):
        before = (self.root / ci_files.CI).read_bytes()

        self.assertEqual(gates_after.problems(self.root), [])

        self.assertEqual((self.root / ci_files.CI).read_bytes(), before)
        self.assertEqual([path.name for path in (self.root / "src/Services").iterdir()], [".gitkeep"])

    def test_the_ci_files_name_no_removed_path(self):
        for relative in (ci_files.CI, ci_files.DEPENDABOT):
            lines = (self.root / relative).read_text(encoding="utf-8").splitlines()
            for names in self.services:
                wired = [
                    line for line in lines
                    if re.search(rf"^ *(?:- '|- /|dockerfile: )(?:src/Services|tests)/{names.pascal}\b", line)
                    or f"Name~{names.pascal}." in line or f"outputs.{names.lower} " in line
                ]
                with self.subTest(file=relative, service=names.pascal):
                    self.assertEqual(wired, [])


class GateRunnerTests(unittest.TestCase):
    """The runner itself: a red gate, one that sees nothing and one red for another reason are each a problem."""

    def problems(self, script: str) -> list[str]:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "gate.py").write_text(script, encoding="utf-8")

            @contextlib.contextmanager
            def plant(tree: Path):
                (tree / "planted").touch()
                yield
                (tree / "planted").unlink()

            return gates_after.problems(root, (gates_after.Gate(("gate.py",), plant, "planted is wrong"),))

    def test_a_gate_that_refuses_the_mistake_by_name_is_the_one_that_passes(self):
        planted = "import os, sys\nsys.exit('planted is wrong' if os.path.exists('planted') else 0)\n"
        self.assertEqual(self.problems(planted), [])
        self.assertIn("fails on the tree", self.problems("raise SystemExit(1)\n")[0])
        self.assertIn("passes over the mistake", self.problems("")[0])
        self.assertIn("for another reason", self.problems(planted.replace("'planted is wrong'", "'no'"))[0])


class NamedFilesTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        for constant, text in (
            ("ON_PURPOSE", "# a comment\n\ndocs/ | prose\ntests/Common. | fixtures\n"),
            ("OWED", "docs/runbooks/ | alerts\n"),
        ):
            source = self.root / f"{constant}.txt"
            source.write_text(text, encoding="utf-8")
            patched = mock.patch.object(named_files, constant, source)
            patched.start()
            self.addCleanup(patched.stop)

    def test_the_longest_line_decides(self):
        paths = ["docs/a.md", "docs/runbooks/b.md", "tests/Common.Web.Tests/C.cs", "src/d.cs"]

        self.assertEqual(named_files.not_on_purpose(self.root, paths), ["docs/runbooks/b.md", "src/d.cs"])

    def test_a_file_on_no_list_and_a_line_no_file_needs_are_each_a_problem(self):
        found = named_files.problems(self.root, ["docs/runbooks/b.md", "tests/Common.Web.Tests/C.cs", "src/d.cs"])

        self.assertEqual(len(found), 2)
        self.assertIn("src/d.cs names a sample service", found[0])
        self.assertIn("no file needs the line for docs/", found[1])

    def test_a_file_the_harness_manages_needs_no_line(self):
        (self.root / ".harness").mkdir()
        (self.root / named_files.MANIFEST).write_text('{"files": {"src/d.cs": "x"}}', encoding="utf-8")

        self.assertEqual(named_files.not_on_purpose(self.root, ["src/d.cs"]), [])

    def test_a_path_on_both_lists_a_repeated_one_and_a_line_with_no_reason_are_refused(self):
        named_files.OWED.write_text("docs/ | alerts\n", encoding="utf-8")
        self.assertIn("docs/ is on both lists", named_files.problems(self.root, []))
        for text in ("docs/ | a\ndocs/ | b\n", "docs/\n", "docs/ | \n"):
            with self.subTest(text=text), self.assertRaises(ScaffoldError):
                named_files.OWED.write_text(text, encoding="utf-8")
                named_files.read_list(named_files.OWED)


CI_TEXT = """\
jobs:
  changes:
    outputs:
      yankee: ${{ steps.changes.outputs.yankee }}
      probe: ${{ steps.changes.outputs.probe }}
      zulu: ${{ steps.changes.outputs.zulu }}
    steps:
      - with:
          filters: |
            yankee:
              - 'src/Services/Yankee/**'
              - 'tests/Yankee.*/**'
              - 'src/Services/Zulu/Zulu.Api/Protos/**'

            # The probe's own.
            probe:
              - 'tests/Zulu.Probe/**'
            # Zulu's.
            zulu:
              - 'src/Services/Zulu/**'
              - 'tests/Zulu.*/**'
              - 'deploy/zulu-simulator/**'
            all:
              - 'src/Services/**'
              - 'src/Services/Zulu2/**'
  integration:
    strategy:
      matrix:
        include:
          - shard: zulu
            selects: FullyQualifiedName~Zulu.
          - shard: yankee
            selects: >-
              FullyQualifiedName~Yankee.&FullyQualifiedName!~Zulu.
          - shard: rest
            selects: FullyQualifiedName!~Zulu.&FullyQualifiedName!~Yankee.
  images:
    strategy:
      matrix:
        include:
          - filter: yankee
            image: yankee-api
            dockerfile: src/Services/Yankee/Yankee.Api/Dockerfile
          # The probe's image.
          - filter: probe
            image: probe
            dockerfile: tests/Zulu.Probe/Dockerfile
          - filter: zulu
            image: zulu-api
            dockerfile: src/Services/Zulu/Zulu.Api/Dockerfile
"""
CI_LEFT = """\
jobs:
  changes:
    outputs:
      yankee: ${{ steps.changes.outputs.yankee }}
    steps:
      - with:
          filters: |
            yankee:
              - 'src/Services/Yankee/**'
              - 'tests/Yankee.*/**'

            all:
              - 'src/Services/**'
              - 'src/Services/Zulu2/**'
  integration:
    strategy:
      matrix:
        include:
          - shard: yankee
            selects: >-
              FullyQualifiedName~Yankee.
          - shard: rest
            selects: FullyQualifiedName!~Yankee.
  images:
    strategy:
      matrix:
        include:
          - filter: yankee
            image: yankee-api
            dockerfile: src/Services/Yankee/Yankee.Api/Dockerfile
"""


class MessageFilesTests(unittest.TestCase):
    TABLE = ("| **Zulu** | another table's row |\n"
             "### E.1.1 §3.2: the service responsibilities table\n"
             f"{message_files.messaging_gate.HEADER}\n|---|---|---|---|---|\n"
             "| **Yankee** | — | — | — | — |\n")

    def test_a_line_is_written_for_a_service_in_the_table_the_gate_reads_and_for_no_other(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / message_files.GATE).mkdir(parents=True)
            (root / message_files.TABLE).parent.mkdir(parents=True)
            (root / message_files.TABLE).write_text(self.TABLE, encoding="utf-8")
            (root / message_files.REMOVED).write_text("Xray\n", encoding="utf-8", newline="")

            self.assertEqual(message_files.without_messages(root, Names("Zulu"), []), {})
            self.assertEqual(
                message_files.without_messages(root, Names("Yankee"), []),
                {message_files.REMOVED: message_files.HEADING + "Xray\nYankee\n"})

    def test_an_event_only_the_part_heard_gets_a_line_of_its_own(self):
        bind = "e.ConfigureConsumer<IntegrationEventConsumer<{0}>>(context);\n"
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            messaging = root / message_files.BFF / "Web.Bff"
            messaging.mkdir(parents=True)
            part = messaging / "Bus.Yankee.cs"
            part.write_text(bind.format("Made") + bind.format("Sold") + "// " + bind.format("Lost"), encoding="utf-8")
            (messaging / "Bus.cs").write_text(bind.format("Sold"), encoding="utf-8")

            self.assertEqual(
                message_files.unheard(root, [part.relative_to(root).as_posix()]),
                {"Web.Bff consumes Made"})
            self.assertEqual(message_files.unheard(root, []), set())


class CiFilesTests(unittest.TestCase):
    GONE = ["src/Services/Zulu", "tests/Zulu.Probe"]

    def edited(self, ci: str, dependabot: str = "") -> dict[str, str]:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / ci_files.CI).parent.mkdir(parents=True)
            (root / ci_files.CI).write_text(ci, encoding="utf-8", newline="")
            (root / ci_files.DEPENDABOT).write_text(dependabot, encoding="utf-8", newline="")
            return ci_files.without_ci(root, Names("Zulu"), self.GONE)

    def test_the_service_leaves_the_filters_the_outputs_the_shards_and_the_matrix(self):
        self.assertEqual(self.edited(CI_TEXT), {ci_files.CI: CI_LEFT})
        self.assertEqual(self.edited(CI_TEXT.replace("\n", "\r\n")), {ci_files.CI: CI_LEFT.replace("\n", "\r\n")})
        self.assertEqual(self.edited(CI_LEFT), {})

    def test_a_filter_another_image_still_reads_stays_without_the_removed_paths(self):
        text = CI_TEXT.replace("- filter: yankee", "- filter: zulu")

        left = self.edited(text)[ci_files.CI]

        self.assertIn("            zulu:\n              - 'deploy/zulu-simulator/**'\n", left)
        self.assertIn("outputs.zulu }}", left)

    def test_no_job_pulls_an_image_the_stack_lost(self):
        before = "            pulls: sql mail mailpit\n        run: bash .github/pipeline-gate/shard_images.sh pull sql mail\n"
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / ci_files.CI).parent.mkdir(parents=True)
            (root / ci_files.CI).write_text(before, encoding="utf-8", newline="")

            edits = ci_files.without_ci(root, Names("Zulu"), [], {"mail"})

        self.assertEqual(edits, {ci_files.CI: before.replace(" mail ", " ").replace(" mail\n", "\n")})

    def test_a_shard_no_suite_answers_any_longer_goes_with_its_exclusion(self):
        kept = ("          - shard: rest\n"
                "            selects: FullyQualifiedName!~Nobody.\n"
                "            pulls: sql\n")
        api = ("          # The API suites.\n"
               "          - shard: api\n"
               "            selects: FullyQualifiedName~Api.Tests.&FullyQualifiedName!~Nobody.\n"
               "            pulls: sql\n")
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / ci_files.CI).parent.mkdir(parents=True)
            (root / ci_files.CI).write_text(
                api + kept.replace("!~Nobody.", "!~Nobody.&FullyQualifiedName!~Api.Tests."),
                encoding="utf-8",
                newline="")
            projects = ["tests/Zulu.Api.Tests", "tests/Shared.Tests"]
            (root / "Platform.slnx").write_text(
                "".join(f'<Project Path="{p}/{p.split("/")[1]}.csproj" />\n' for p in projects),
                encoding="utf-8")
            for project in projects:
                (root / project).mkdir(parents=True)
                (root / project / "Probe.cs").write_text(
                    f'namespace {project.split("/")[1]};\n[Trait("Category", "Integration")]\npublic class Probe;\n',
                    encoding="utf-8")

            stays = ci_files.without_ci(root, Names("Yankee"), [])
            edits = ci_files.without_ci(root, Names("Zulu"), ["tests/Zulu.Api.Tests"])

            (root / ci_files.CI).write_text(
                (api + kept).replace("&FullyQualifiedName!~Nobody.", "").replace("Nobody.", "Api.Tests."),
                encoding="utf-8",
                newline="")
            alone = ci_files.without_ci(root, Names("Zulu"), ["tests/Zulu.Api.Tests"])
            # A shared suite stays and loses the one file that carried the category.
            by_file = ci_files.without_ci(root, Names("Zulu"), ["tests/Zulu.Api.Tests/Probe.cs"])

        self.assertEqual(stays, {})
        self.assertEqual(edits, {ci_files.CI: kept})
        self.assertEqual(alone, {ci_files.CI: kept.replace("!~Nobody.", "~.")})
        self.assertEqual(by_file, alone)

    def test_a_loop_over_suites_loses_the_removed_directories_alone(self):
        text = "          for suite in deploy/keycloak tests/Zulu.Probe; do\n          for suite in $suites; do\n"

        self.assertEqual(self.edited(text)[ci_files.CI], text.replace(" tests/Zulu.Probe", ""))

    def test_dependabot_loses_the_removed_directories_alone(self):
        text = "    directories:\n      - /src/**/*\n      - /tests/Zulu.Probe\n      - /tests/Yankee.Probe\n"

        self.assertEqual(
            self.edited(CI_LEFT, text),
            {ci_files.DEPENDABOT: text.replace("      - /tests/Zulu.Probe\n", "")})

    def test_a_tree_without_either_file_is_left_alone(self):
        with tempfile.TemporaryDirectory() as directory:
            self.assertEqual(ci_files.without_ci(Path(directory), Names("Zulu"), self.GONE), {})


if __name__ == "__main__":
    unittest.main()
