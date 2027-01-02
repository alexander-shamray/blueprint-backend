#!/usr/bin/env python3
"""Each row refuses what it forbids, and the gate refuses a tree it could not read.

A gate over an empty set passes, so half of these are about the subject and not the verdict."""
from __future__ import annotations

import contextlib
import io
import json
import tempfile
import unittest
from pathlib import Path

import declared_reference_gate as gate

DOMAIN = "src/Services/Alpha/Alpha.Domain/Alpha.Domain.csproj"
APPLICATION = "src/Services/Alpha/Alpha.Application/Alpha.Application.csproj"
INFRASTRUCTURE = "src/Services/Alpha/Alpha.Infrastructure/Alpha.Infrastructure.csproj"
MIGRATOR = "src/Services/Alpha/Alpha.Migrator/Alpha.Migrator.csproj"
API = "src/Services/Alpha/Alpha.Api/Alpha.Api.csproj"
WORKER = "src/Services/Alpha/Alpha.Worker/Alpha.Worker.csproj"
FOREIGN = "src/Services/Beta/Beta.Domain/Beta.Domain.csproj"
ASSISTANT = "src/BuildingBlocks/Common.Assistant/Common.Assistant.csproj"
ASPNET = "Microsoft.AspNetCore.App"


def block(name: str) -> str:
    return f"src/BuildingBlocks/{name}/{name}.csproj"


# A service whose every project declares something its row allows: the positive control of each case below.
CLEAN: dict[str, tuple[list[str], list[str]]] = {
    DOMAIN: ([block("Common.Domain")], ["Microsoft.CodeAnalysis.BannedApiAnalyzers"]),
    APPLICATION: ([DOMAIN, block("Common.Application"), block("Common.Contracts")], ["Dapper", "FluentValidation"]),
    INFRASTRUCTURE: ([DOMAIN, APPLICATION, block("Common.Infrastructure")], ["MassTransit.RabbitMQ"]),
    MIGRATOR: ([INFRASTRUCTURE], ["Microsoft.Extensions.Hosting", "Microsoft.EntityFrameworkCore.Design"]),
    API: ([APPLICATION, INFRASTRUCTURE, block("Common.Web")], ["Grpc.AspNetCore"]),
    WORKER: ([APPLICATION, INFRASTRUCTURE, block("Common.Web")], [])
}


class Fixture(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        for project, (projects, packages) in CLEAN.items():
            self.declare(project, projects, packages)

    def write(self, path: str, text: str) -> None:
        (self.root / path).parent.mkdir(parents=True, exist_ok=True)
        (self.root / path).write_text(text, encoding="utf-8")

    def assets(self, project: str) -> str:
        return f"artifacts/obj/{Path(project).stem}/project.assets.json"

    def declare(
        self,
        project: str,
        projects: list[str],
        packages: list[str],
        frameworks: tuple[str, ...] = (),
        base: str = "/checkout/"
    ) -> None:
        """The project file and the restore of it, as Linux writes them unless `base` is a Windows root."""
        up = "../" * 4
        items = "".join(f'<ProjectReference Include="{up}{path}" />' for path in projects)
        items += "".join(f'<PackageReference Include="{name}" />' for name in packages)
        items += "".join(f'<FrameworkReference Include="{name}" />' for name in frameworks)
        self.write(project, f"<Project><ItemGroup>{items.replace('/src/', chr(92) + 'src/')}</ItemGroup></Project>")

        def spelled(path: str) -> str:
            return f"{base}{path}" if base.startswith("/") else f"{base}{path}".replace("/", "\\")

        references = {spelled(path): {"projectPath": spelled(path)} for path in projects}
        spec: dict[str, object] = {"frameworkReferences": {name: {} for name in ("Microsoft.NETCore.App", *frameworks)}}
        if packages:
            spec["dependencies"] = {name: {"target": "Package"} for name in packages}
        self.write(
            self.assets(project),
            json.dumps({
                "project": {
                    "restore": {
                        "projectPath": spelled(project),
                        "frameworks": {"net10.0": {"projectReferences": references}}
                    },
                    "frameworks": {"net10.0": spec}
                }
            }))

    def edit_assets(self, project: str, old: str, new: str) -> None:
        text = (self.root / self.assets(project)).read_text(encoding="utf-8")
        self.assertIn(old, text)
        self.write(self.assets(project), text.replace(old, new))

    def only_finding(self) -> str:
        findings = gate.audit(self.root)
        self.assertEqual(len(findings), 1, findings)
        return findings[0]


class Rows(Fixture):
    def test_a_service_inside_the_table_passes(self) -> None:
        self.assertEqual(gate.audit(self.root), [])

    def test_every_row_refuses_a_project_it_does_not_name(self) -> None:
        cases = {
            DOMAIN: [FOREIGN, block("Common.Application"), block("Common.TestSupport")],
            APPLICATION: [FOREIGN, INFRASTRUCTURE, block("Common.Infrastructure"), block("Common.Domain")],
            INFRASTRUCTURE: [FOREIGN, MIGRATOR, API, ASSISTANT],
            MIGRATOR: [FOREIGN, APPLICATION, block("Common.Domain"), ASSISTANT],
            API: [FOREIGN, MIGRATOR, WORKER, ASSISTANT],
            WORKER: [FOREIGN, MIGRATOR, API, ASSISTANT]
        }
        self.assertEqual({gate.layer_of(project) for project in cases}, set(gate.ROWS))
        for project, forbidden in cases.items():
            projects, packages = CLEAN[project]
            for reference in forbidden:
                with self.subTest(project=project, reference=reference):
                    self.declare(project, [*projects, reference], packages)
                    self.assertIn(f"{project} declares ProjectReference {reference},", self.only_finding())
            self.declare(project, projects, packages)

    def test_every_allow_list_row_refuses_a_package_it_does_not_name(self) -> None:
        cases = {DOMAIN: "Dapper", APPLICATION: "Microsoft.EntityFrameworkCore", MIGRATOR: "MassTransit"}
        self.assertEqual(
            {gate.layer_of(project) for project in cases},
            {layer for layer, row in gate.ROWS.items() if row.packages is not None})
        for project, package in cases.items():
            with self.subTest(project=project):
                projects, packages = CLEAN[project]
                self.declare(project, projects, [*packages, package])
                self.assertIn(f"{project} declares PackageReference {package},", self.only_finding())
                self.declare(project, projects, packages)

    def test_an_allow_list_row_refuses_aspnet_as_a_shared_framework(self) -> None:
        for project in (DOMAIN, APPLICATION, MIGRATOR):
            with self.subTest(project=project):
                self.declare(project, *CLEAN[project], frameworks=(ASPNET,))
                self.assertIn(f"{project} declares FrameworkReference {ASPNET},", self.only_finding())
                self.declare(project, *CLEAN[project])

        self.declare(API, *CLEAN[API], frameworks=(ASPNET,))
        self.assertEqual(gate.audit(self.root), [])

    def test_a_reference_an_imported_file_adds_is_judged(self) -> None:
        self.edit_assets(DOMAIN, '"dependencies": {', '"dependencies": {"Dapper": {}, ')

        self.assertIn("PackageReference Dapper", self.only_finding())

    def test_a_restore_written_on_windows_reads_the_same(self) -> None:
        for project, (projects, packages) in CLEAN.items():
            self.declare(project, projects, packages, base="C:\\checkout\\")
        self.assertEqual(gate.audit(self.root), [])

        self.declare(DOMAIN, [FOREIGN], [], base="C:\\checkout\\")
        self.assertIn(f"ProjectReference {FOREIGN},", self.only_finding())

    def test_a_block_by_name_outside_the_blocks_directory_is_refused(self) -> None:
        elsewhere = "tools/Common.Domain/Common.Domain.csproj"
        self.declare(DOMAIN, [elsewhere], [])

        self.assertIn(f"ProjectReference {elsewhere},", self.only_finding())

    def test_a_service_nobody_listed_is_judged(self) -> None:
        self.declare(FOREIGN, [DOMAIN], [])

        self.assertIn(f"{FOREIGN} declares ProjectReference {DOMAIN},", self.only_finding())


class Subject(Fixture):
    def test_no_project_fails_rather_than_passing_empty(self) -> None:
        with tempfile.TemporaryDirectory() as empty:
            self.assertIn("holds no project", gate.audit(Path(empty))[0])

    def test_a_platform_emptied_on_purpose_passes_until_a_service_is_there(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            services = Path(directory) / gate.SERVICES
            services.mkdir(parents=True)
            (services / ".gitkeep").touch()
            self.assertEqual(gate.audit(Path(directory)), [])

            (services / "Alpha").mkdir()
            self.assertIn("nothing was judged", gate.audit(Path(directory))[0])

    def test_a_service_directory_with_no_project_fails(self) -> None:
        (self.root / "src/Services/Gamma").mkdir()

        self.assertIn("src/Services/Gamma/ holds no project", self.only_finding())

    def test_a_project_in_no_row_fails(self) -> None:
        for project in (
            "src/Services/Alpha/Alpha.Jobs/Alpha.Jobs.csproj",
            "src/Services/Alpha/Beta.Domain/Beta.Domain.csproj",
            "src/Services/Alpha/Alpha.Domain/Alpha.Domain.fsproj"
        ):
            with self.subTest(project=project):
                self.write(project, "<Project />")
                self.assertIn("no row judges it", self.only_finding())
                (self.root / project).unlink()

    def test_a_project_no_restore_reached_fails(self) -> None:
        (self.root / self.assets(DOMAIN)).unlink()

        self.assertIn("does not exist", self.only_finding())

    def test_assets_in_another_shape_fail(self) -> None:
        for old, new in (
            ('{"project"', '["project"'),
            ('"project": {"restore"', '"projekt": {"restore"'),
            ('"restore"', '"restored"'),
            ('"projectPath": "/checkout/src/Services/Alpha', '"path": "/checkout/src/Services/Alpha'),
            ('"frameworkReferences"', '"sharedFrameworks"'),
            ('{"net10.0": {"frameworkReferences"', '{"net11.0": {"frameworkReferences"')
        ):
            with self.subTest(old=old):
                self.edit_assets(DOMAIN, old, new)
                self.assertIn(f"{DOMAIN} could not be judged", self.only_finding())
                self.declare(DOMAIN, *CLEAN[DOMAIN])

    def test_assets_with_no_target_framework_fail(self) -> None:
        restore = {"projectPath": f"/checkout/{DOMAIN}", "frameworks": {}}
        self.write(self.assets(DOMAIN), json.dumps({"project": {"restore": restore, "frameworks": {}}}))

        self.assertIn("names no target framework", self.only_finding())

    def test_the_restore_of_another_project_fails(self) -> None:
        self.edit_assets(DOMAIN, f"/checkout/{DOMAIN}", f"/checkout/{APPLICATION}")

        self.assertIn("is the restore of", self.only_finding())

    def test_a_restore_without_what_the_project_file_declares_fails(self) -> None:
        # A stale restore, and a key NuGet renamed, both read as a project that declares nothing.
        for old in ('"projectReferences"', '"dependencies"'):
            with self.subTest(key=old):
                self.edit_assets(APPLICATION, old, '"renamed"')
                self.assertIn("restore again", self.only_finding())
                self.declare(APPLICATION, *CLEAN[APPLICATION])

    def test_a_conditional_reference_is_left_to_the_restore(self) -> None:
        item = '<PackageReference Include="Dapper" />'
        self.write(
            DOMAIN,
            f"""<Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
            <ItemGroup Condition="false">{item}</ItemGroup>
            <ItemGroup><PackageReference Include="Dapper" Condition="false" /></ItemGroup></Project>""")
        self.assertEqual(gate.audit(self.root), [])

        self.write(DOMAIN, f'<Project xmlns="urn:x"><ItemGroup>{item}</ItemGroup></Project>')
        self.assertIn("does not hold Dapper", self.only_finding())

    def test_a_project_file_that_does_not_parse_fails(self) -> None:
        self.write(DOMAIN, "<Project>")

        self.assertIn("does not parse", self.only_finding())


class Command(Fixture):
    def run_gate(self) -> tuple[int, str]:
        captured = io.StringIO()
        with contextlib.redirect_stdout(captured):
            code = gate.main(["--repo", str(self.root)])
        return code, captured.getvalue()

    def test_the_exit_code_and_the_output_say_which(self) -> None:
        code, output = self.run_gate()
        self.assertEqual((code, f"{len(CLEAN)} service project(s)" in output), (0, True), output)

        self.declare(DOMAIN, [FOREIGN], [])
        code, output = self.run_gate()
        self.assertEqual((code, f"ProjectReference {FOREIGN}" in output), (1, True), output)


class ThisRepository(unittest.TestCase):
    """Read against the checkout and needing no restore: what the gate would be looking at here."""

    def test_every_service_project_the_solution_lists_is_found_and_has_a_row(self) -> None:
        solution = gate.ElementTree.parse(gate.REPO_ROOT / "Platform.slnx").getroot()
        listed = sorted(
            path for path in (element.get("Path", "").replace("\\", "/") for element in solution.iter("Project"))
            if path.startswith(f"{gate.SERVICES}/"))

        # `.gitkeep` alone says every service was removed (ADR-447), and then there is none to list.
        emptied = [path.name for path in (gate.REPO_ROOT / gate.SERVICES).iterdir()] == [".gitkeep"]
        self.assertEqual(bool(listed), not emptied, "Platform.slnx and src/Services disagree on whether one is left")
        self.assertEqual(gate.find_projects(gate.REPO_ROOT), listed)
        self.assertEqual([path for path in listed if gate.layer_of(path) is None], [])

    def test_every_service_project_file_yields_a_reference(self) -> None:
        for project in gate.find_projects(gate.REPO_ROOT):
            with self.subTest(project=project):
                self.assertTrue(gate.read_project_file(gate.REPO_ROOT, project).projects)

    def test_every_building_block_a_row_names_exists(self) -> None:
        for name in {name for row in gate.ROWS.values() for name in row.blocks}:
            with self.subTest(block=name):
                self.assertTrue((gate.REPO_ROOT / gate.block_project(name)).is_file())


if __name__ == "__main__":
    unittest.main()
