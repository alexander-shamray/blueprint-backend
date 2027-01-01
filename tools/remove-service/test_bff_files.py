"""The BFF after a removal, over a made-up host and the repository's own.

Run: cd tools/remove-service && py -3.14 -m unittest
"""

import json
import re
import tempfile
import unittest
from pathlib import Path

import remove_service  # first: it puts tools/new-service on sys.path
import bff_files
import kept_protos
import shared_tests
from new_service import Names
from test_what_is_left import REPO_ROOT, emptied

HOST = f"{bff_files.BFF}/Web.Bff"
PROTOS = "src/Services/{0}/{0}.Api/Protos/"
LINK = '    <Protobuf\n      Include="..\\..\\Services\\{0}\\{0}.Api\\Protos\\{1}.proto"\n      GrpcServices="Client" />\n'
PROJECT = "<Project>\n\n  <ItemGroup>\n    <!-- Each. -->\n{}  </ItemGroup>\n\n</Project>\n"


class BffFilesTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        for name in ("Yankee", "Zulu"):
            self.write(PROTOS.format(name) + f"{name.lower()}.proto", 'syntax = "proto3";\n')
        self.write(f"{HOST}/Program.cs", "class Program;\n")
        self.write(f"{HOST}/Program.Yankee.cs", "// Removed with: Yankee\nclass Part;\n")
        self.write(
            f"{HOST}/Web.Bff.csproj",
            PROJECT.format(
                LINK.format("Yankee", "yankee") + LINK.format("Zulu", "zulu")))
        self.write(
            f"{HOST}/Dockerfile",
            "# Protos.\n" + "".join(
                "COPY {0} {0}\n".format(PROTOS.format(name)) for name in ("Yankee", "Zulu")))
        for relative in bff_files.COMPOSE:
            self.write(relative, "a:\n  # Removed with: Yankee\n  y: 1\n  # /Removed with\n  z: 2\n")

    def write(self, relative: str, text: str) -> None:
        path = self.root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(text.replace("\n", "\r\n").encode("utf-8"))

    def removed(self, name: str) -> tuple[list[str], dict[str, str]]:
        names = Names(name)
        part = bff_files.bff_part(self.root, names)
        return part, bff_files.without_bff_part(self.root, names, part, {})

    def test_the_part_goes_with_its_link_its_copy_line_and_its_keys(self):
        part, edits = self.removed("Yankee")

        self.assertEqual(part, [f"{HOST}/Program.Yankee.cs"])
        self.assertEqual(
            {relative: text.replace("\r\n", "\n") for relative, text in edits.items()},
            {
                f"{HOST}/Web.Bff.csproj": PROJECT.format(LINK.format("Zulu", "zulu")),
                f"{HOST}/Dockerfile": "# Protos.\nCOPY {0} {0}\n".format(PROTOS.format("Zulu")),
                **dict.fromkeys(bff_files.COMPOSE, "a:\n  z: 2\n")})
        for text in edits.values():
            self.assertEqual(text.count("\n"), text.count("\r\n"))

    def test_a_service_with_no_part_leaves_the_host_as_it_is(self):
        self.assertEqual(self.removed("Zulu"), ([], {}))

    def test_a_contract_is_kept_for_a_caller_that_stays_and_not_for_the_part(self):
        def kept(cut: tuple[str, ...]) -> list[str]:
            return list(kept_protos.without_owner(self.root, Names("Yankee"), ["src/Services/Yankee"], cut)[0])

        self.assertEqual(kept(()), [PROTOS.format("Yankee") + "yankee.proto"])
        self.assertEqual(kept(bff_files.CALLERS), [])
        self.write(
            "src/Services/Zulu/Zulu.Api/Zulu.Api.csproj",
            PROJECT.format(
                LINK.format("Yankee", "yankee").replace("..\\..\\Services", "..\\..")))
        self.assertEqual(kept(bff_files.CALLERS), [PROTOS.format("Yankee") + "yankee.proto"])

    def test_a_caller_loses_its_clients_of_the_removed_ports_and_the_last_one_its_comma(self):
        def hops(*ports: int) -> list[str]:
            clients = [f'        "c-{port}": {{ "Address": "http://127.0.0.1:{port}" }}' for port in ports]
            return ['      "GrpcClients": {', *",\n".join(clients).splitlines(), "      }"]

        self.assertEqual(remove_service.without_hops(hops(1, 2, 3), {3}), hops(1, 2))
        self.assertEqual(remove_service.without_hops(hops(1, 2, 3), {1, 2}), hops(3))
        self.assertEqual(remove_service.without_hops(hops(1), {1}), hops())


class RealBffTests(unittest.TestCase):
    """What each removal leaves of the repository's own host."""

    def test_a_removal_takes_the_part_and_every_link_to_its_contracts(self):
        for name in shared_tests.service_names(REPO_ROOT):
            if not (part := bff_files.bff_part(REPO_ROOT, Names(name))):
                continue
            rendered = remove_service.plan(REPO_ROOT, name)
            with self.subTest(service=name):
                self.assertLessEqual(set(part), set(rendered.deleted))
                for project in kept_protos.tree_files(REPO_ROOT, rendered.deleted)[0]:
                    if project.startswith(bff_files.CALLERS):
                        text = rendered.updated.get(project) or (REPO_ROOT / project).read_text(encoding="utf-8")
                        self.assertNotIn(f"\\{name}\\", text, project)

    def test_the_empty_platform_has_no_client_in_the_defaults_and_no_open_block(self):
        defaults = (emptied().root / remove_service.COMPOSITE_DEFAULTS).read_text(encoding="utf-8")
        hosts = json.loads(re.sub(r"(?m)^ *//.*$", "", defaults))["Hosts"]

        self.assertEqual(hosts["web-bff"]["GrpcClients"], {})
        for relative in bff_files.COMPOSE:
            self.assertNotIn("Removed with", (emptied().root / relative).read_text(encoding="utf-8"), relative)


if __name__ == "__main__":
    unittest.main()
