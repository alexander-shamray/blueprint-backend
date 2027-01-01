"""Each simulator is started by a Compose file, and each protocol is listed with a simulator that serves it (§14.1).

    py -3.14 -m unittest discover -s deploy/compose/images
"""

from __future__ import annotations

import re
import shutil
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
README = "docs/protocols/README.md"
# A mount of its mappings or the build of its Dockerfile, which a caller's address and a comment are not.
STARTED = re.compile(r"^ +(?:- \.{1,2}/|dockerfile: deploy/compose/)([\w-]+-simulator)/", re.MULTILINE)
PROJECT = re.compile(r'<Project Path="(tools/[\w-]+-simulator)/')
ROW = re.compile(r"^\| .*?\]\((?P<document>[\w.-]+\.yaml)\).*\]\(\.\./\.\./(?P<simulator>deploy/compose/[\w-]+)/README\.md\)")


def compose_files(root: Path) -> list[Path]:
    compose = root / "deploy" / "compose"
    return [*sorted(compose.glob("*.yml")), *sorted((compose / "services").glob("*.yml"))]


def problems(root: Path) -> list[str]:
    compose = root / "deploy" / "compose"
    started = "\n".join(path.read_text(encoding="utf-8") for path in compose_files(root))
    simulators = {path.name for path in compose.glob("*-simulator") if path.is_dir()}
    found = [
        f"deploy/compose/{name} is started by no Compose file"
        for name in sorted(simulators - set(STARTED.findall(started)))
    ]
    services = set(re.findall(r"^  ([\w-]+-simulator):$", started, re.MULTILINE))
    found += [f"Compose starts {name}, and deploy/compose/{name} is not there" for name in sorted(services - simulators)]

    rows = {
        row["document"]: row["simulator"]
        for line in (root / README).read_text(encoding="utf-8").splitlines() if (row := ROW.match(line))
    }
    documents = {path.name for path in (root / README).parent.glob("*.yaml")}
    found += [f"{README} has no row for {name}" for name in sorted(documents - rows.keys())]
    found += [f"{README} lists {name}, which is not there" for name in sorted(rows.keys() - documents)]
    found += [
        f"{README} gives {name} the simulator {where}, which is not there"
        for name, where in sorted(rows.items()) if not (root / where).is_dir()
    ]

    built = set(PROJECT.findall((root / "Platform.slnx").read_text(encoding="utf-8")))
    tools = {f"tools/{path.parent.name}" for path in (root / "tools").glob("*-simulator/*.csproj")}
    return found + [f"{name} is in Platform.slnx or on disk, and not both" for name in sorted(built ^ tools)]


class SimulatorTests(unittest.TestCase):
    def test_the_workflow_that_runs_this_starts_on_a_change_to_either_half(self):
        text = (ROOT / ".github/workflows/compose-images.yml").read_text(encoding="utf-8")

        for path in ("deploy/compose/**", "docs/protocols/**", "tools/*-simulator/**", "Platform.slnx"):
            self.assertEqual(text.count(f"      - '{path}'\n"), 2, path)

    def test_this_repository_has_no_simulator_nothing_starts_and_no_protocol_nobody_serves(self):
        # The phone sign-in's is always there, so a reader that found none was broken.
        self.assertIn("sms-simulator", {path.name for path in (ROOT / "deploy/compose").glob("*-simulator")})
        self.assertEqual(problems(ROOT), [])


class RefusalTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.write("deploy/compose/a-simulator/README.md", "")
        self.write("deploy/compose/services/a.yml", "  a-simulator:\n    - ../a-simulator/mappings:/m\n")
        self.write("docs/protocols/a-v1.yaml", "")
        self.row = "| A | [`a`](a-v1.yaml) | — | [`a`](../../deploy/compose/a-simulator/README.md) |\n"
        self.write(README, self.row)
        self.write("tools/a-simulator/A.csproj", "")
        self.write("Platform.slnx", '<Project Path="tools/a-simulator/A.csproj" />')

    def write(self, path: str, text: str) -> None:
        target = self.root / path
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text(text, encoding="utf-8")

    def test_a_tree_whose_parts_name_each_other_passes(self):
        self.assertEqual(problems(self.root), [])

    def test_each_half_left_without_the_other_is_named(self):
        for path, text, said in (
            ("deploy/compose/b-simulator/README.md", "", "b-simulator is started by no Compose file"),
            (
                "deploy/compose/services/a.yml",
                "  # ../a-simulator/README.md\n      Url: http://a-simulator/\n",
                "a-simulator is started by no Compose file"),
            ("deploy/compose/b.yml", "  c-simulator:\n", "Compose starts c-simulator"),
            ("docs/protocols/b-v1.yaml", "", "no row for b-v1.yaml"),
            (README, self.row + self.row.replace("a-v1", "d-v1"), "lists d-v1.yaml, which is not there"),
            ("tools/e-simulator/E.csproj", "", "tools/e-simulator is in Platform.slnx or on disk, and not both")
        ):
            with self.subTest(path=path):
                tree = self.root / "tree"
                shutil.rmtree(tree, ignore_errors=True)
                shutil.copytree(self.root, tree, ignore=shutil.ignore_patterns("tree"))
                self.write(f"tree/{path}", text)
                self.assertTrue(any(said in problem for problem in problems(tree)), problems(tree))


if __name__ == "__main__":
    unittest.main()
