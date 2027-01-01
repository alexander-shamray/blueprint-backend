"""leg_projects.py: a shard's projects are every one a test of its filter could be in, read from the tree."""

from __future__ import annotations

import json
import tempfile
import unittest
from pathlib import Path

import leg_projects
import pipeline_gate

COLLECTION = '[Trait("Category", "Integration")]\npublic sealed class Containers;\n'


class LegProjectsTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.projects: list[str] = []

    def project(self, name: str, text: str) -> None:
        self.projects.append(f'<Project Path="tests/{name}/{name}.csproj" />')
        (self.root / "Platform.slnx").write_text("".join(self.projects), encoding="utf-8")
        (self.root / "tests" / name).mkdir(parents=True)
        (self.root / "tests" / name / "Tests.cs").write_text(text, encoding="utf-8")

    def chosen(self, selects: str) -> list[str]:
        found = leg_projects.projects(selects, leg_projects.integration_classes(self.root))
        return [Path(project).stem for project in found]

    def test_a_shard_takes_its_projects_and_the_remainder_the_others(self) -> None:
        self.project("Payments.Api.Tests", f"namespace Payments.Api.Tests;\n{COLLECTION}")
        self.project("Web.Bff.Tests", f"namespace Web.Bff.Tests;\n{COLLECTION}")

        self.assertEqual(self.chosen("FullyQualifiedName~Payments."), ["Payments.Api.Tests"])
        self.assertEqual(self.chosen("FullyQualifiedName!~Payments."), ["Web.Bff.Tests"])

    def test_a_project_without_the_category_is_in_no_shard(self) -> None:
        self.project("Payments.Domain.Tests", "namespace Payments.Domain.Tests;\npublic class MoneyTests;\n")

        self.assertEqual(self.chosen("FullyQualifiedName~Payments."), [])

    def test_a_class_or_a_namespace_deeper_in_another_project_brings_that_project(self) -> None:
        """The filter reads a test's whole name, so the project's own is not what decides."""
        self.project("Platform.IntegrationTests", f"namespace Platform.IntegrationTests.Payments;\n{COLLECTION}")
        self.project("Web.Bff.Tests", f"namespace Web.Bff.Tests;\n{COLLECTION}public class RefundsPayments;\n")

        self.assertEqual(self.chosen("FullyQualifiedName~Payments."), ["Platform.IntegrationTests", "Web.Bff.Tests"])

    def test_the_category_is_read_in_every_form_the_compiler_takes(self) -> None:
        for number, trait in enumerate((
            'Trait("Category","Integration")',
            'Trait("Category",\n    "Integration")',
            'TraitAttribute("Category", "Integration")',
            'Trait( "Category" , "Integration" )'
        )):
            with self.subTest(trait=trait):
                self.project(f"P{number}.Tests", f"namespace P{number}.Tests;\n[{trait}]\npublic class Containers;\n")

                self.assertEqual(self.chosen(f"FullyQualifiedName~P{number}."), [f"P{number}.Tests"])

    def test_a_category_the_reader_cannot_read_is_refused(self) -> None:
        self.project("Web.Bff.Tests", "namespace Web.Bff.Tests;\n[Trait(Categories.Name, Categories.Containers)]\n")

        with self.assertRaises(SystemExit) as raised:
            self.chosen("FullyQualifiedName~Web.")

        self.assertIn("not two literals", str(raised.exception))

    def test_a_term_of_another_kind_is_refused(self) -> None:
        with self.assertRaises(SystemExit):
            leg_projects.matches("Category=Integration", "Web.Bff.Tests.Any.")

    def test_the_filter_names_the_solution_from_where_it_is_written(self) -> None:
        text = leg_projects.solution_filter(
            ["tests/A.Tests/A.Tests.csproj"],
            self.root / "Platform.slnx",
            self.root / "artifacts" / "shard.slnf")

        self.assertEqual(
            json.loads(text),
            {"solution": {"path": "../Platform.slnx", "projects": ["tests/A.Tests/A.Tests.csproj"]}})

    def test_the_real_shards_leave_no_project_out(self) -> None:
        """The subject: this tree's matrix over this tree's projects."""
        classes = leg_projects.integration_classes()
        shards = pipeline_gate.read_shards(pipeline_gate.WORKFLOW.read_text(encoding="utf-8"))
        chosen = {shard: leg_projects.projects(selects, classes) for shard, selects in shards}

        # No removal takes this project, so a reader that missed it saw nothing.
        self.assertIn("tests/Common.Infrastructure.Tests/Common.Infrastructure.Tests.csproj", classes)
        self.assertEqual({project for found in chosen.values() for project in found}, set(classes))
        self.assertEqual([shard for shard, found in chosen.items() if not found], [])


if __name__ == "__main__":
    unittest.main()
