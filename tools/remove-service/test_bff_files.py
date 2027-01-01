"""The BFF after a removal, over a made-up host and the repository's own.

Run: cd tools/remove-service && py -3.14 -m unittest
"""

import json
import re
import shutil
import tempfile
import unittest
from pathlib import Path

import remove_service  # first: it puts tools/new-service on sys.path
import bff_files
import kept_protos
import realm_files
import shared_tests
import simulator_files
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

    def test_a_file_of_two_services_goes_with_the_last_of_them(self):
        shared = f"{HOST}/Program.Shared.cs"
        self.write(shared, "// Removed with the last of: Yankee, Zulu\nclass Shared;\n")
        self.assertNotIn(shared, self.removed("Yankee")[0])

        shutil.rmtree(self.root / "src/Services/Yankee")

        self.assertEqual(self.removed("Zulu")[0], [shared])

    def test_the_grant_is_idle_once_the_part_holds_every_hop_that_presents_it(self):
        hop = "class {0}\n{{\n    client.AddHttpMessageHandler<ClientCredentialsHandler>();\n}}\n"
        yankee, zulu = f"{HOST}/Program.Yankee.cs", f"{HOST}/Program.Zulu.cs"
        self.assertFalse(bff_files.holds_the_last(self.root, [yankee], bff_files.PRESENTS))

        self.write(yankee, "// Removed with: Yankee\n" + hop.format("Y"))
        self.write(zulu, "// Removed with: Zulu\n" + hop.format("Z"))
        self.assertFalse(bff_files.holds_the_last(self.root, [yankee], bff_files.PRESENTS))

        (self.root / zulu).unlink()
        self.assertTrue(bff_files.holds_the_last(self.root, [yankee], bff_files.PRESENTS))

    def test_the_consume_signal_goes_with_the_last_consumer(self):
        descriptor = (
            '{{\n  "source": "{0}",\n  "signals": ["http"{1}]{2}\n}}\n')
        bff, other = (f"{bff_files.DESCRIPTORS}/{name}.json" for name in ("web-bff", "zulu-api"))
        alone = f"{bff_files.DESCRIPTORS}/web-bff-alone.json"
        self.write(bff, descriptor.format(HOST, ', "consume"', ""))
        self.write(
            alone,
            descriptor.format(HOST, "", "").replace(
                '  "signals"',
                '  "consumeExemption": "None is registered.",\n  "signals"'))
        self.write(other, descriptor.format("src/Services/Zulu/Zulu.Api", ', "consume"', ""))
        yankee, zulu = f"{HOST}/Messaging/Yankee.cs", f"{HOST}/Messaging/Zulu.cs"
        self.assertEqual(bff_files.without_consume(self.root, [yankee]), {})

        self.write(yankee, "x.AddConsumer<A>();\n")
        self.write(zulu, "x.AddConsumer<B>();\n")
        self.assertEqual(bff_files.without_consume(self.root, [yankee]), {})

        self.write(zulu, "// x.AddConsumer<B>();\n")
        plain = descriptor.format(HOST, "", "").replace("\n", "\r\n")
        self.assertEqual(bff_files.without_consume(self.root, [yankee]), {bff: plain, alone: plain})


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

    def test_one_of_two_hops_gone_leaves_the_grant_to_the_other(self):
        for name in ("Catalog", "Inventory"):
            if not (REPO_ROOT / "src/Services" / name).is_dir():
                continue
            part = bff_files.bff_part(REPO_ROOT, Names(name))
            other = ({"Catalog", "Inventory"} - {name}).pop()
            with self.subTest(service=name):
                self.assertEqual(
                    bff_files.holds_the_last(REPO_ROOT, part, bff_files.PRESENTS),
                    not (REPO_ROOT / "src/Services" / other).is_dir())

    def test_no_release_of_the_bff_holds_a_grant_on_the_empty_platform(self):
        root = emptied().root
        for chart in ("web-bff", "web-bff-assistant"):
            values = (root / bff_files.HELM / chart / "values.yaml").read_text(encoding="utf-8")
            descriptor = (root / bff_files.DESCRIPTORS / f"{chart}.json").read_text(encoding="utf-8")
            with self.subTest(chart=chart):
                self.assertIn("  clientCredentials: false\n", values)
                self.assertNotIn("clientSecretRef", values)
                self.assertNotIn("clientCredentials", json.loads(descriptor)["smoke"]["capabilities"])
                self.assertNotIn("identity.", descriptor)
                self.assertNotIn("consume", descriptor)
        self.assertEqual(self.charts_of(bff_files.GRANT), "")
        realm = json.loads((root / realm_files.REALM).read_text(encoding="utf-8"))
        self.assertNotIn(bff_files.CLIENT, [client["clientId"] for client in realm["clients"]])

    def test_no_release_of_the_bff_holds_a_store_once_what_signs_for_it_is_gone(self):
        root = emptied().root
        for chart in ("web-bff", "web-bff-assistant"):
            values = (root / bff_files.HELM / chart / "values.yaml").read_text(encoding="utf-8")
            descriptor = (root / bff_files.DESCRIPTORS / f"{chart}.json").read_text(encoding="utf-8")
            with self.subTest(chart=chart):
                self.assertIn("\nobjectStore:\n  enabled: false\n", values)
                self.assertNotIn("objects.example.com", values)
                self.assertNotIn("objectStore", descriptor)
        self.assertEqual(self.charts_of(bff_files.STORE), "")

    def test_the_empty_platform_runs_no_object_store_and_mirrors_no_image_of_one(self):
        root = emptied().root
        for gone in ("deploy/compose/object-store", "deploy/objectstore", ".github/workflows/object-store.yml"):
            self.assertFalse((root / gone).exists(), gone)
        for relative in (*bff_files.COMPOSE, simulator_files.MIRROR, simulator_files.MAIN_RED):
            text = (root / relative).read_text(encoding="utf-8")
            for name in ("object-store", "image-edge", "seaweedfs", "nginx", "ProductImages", "Object store"):
                self.assertNotIn(name, text, relative)

    def charts_of(self, capability: bff_files.Capability) -> str:
        """The charts the library lists for it on the empty platform."""
        listed = (emptied().root / bff_files.PARTS).read_text(encoding="utf-8")
        return listed.split(f'{{{{- define "{capability.charts}" -}}}}\n')[1].split("{{-")[0]

    def test_the_empty_platform_has_no_client_in_the_defaults_and_no_open_block(self):
        defaults = (emptied().root / remove_service.COMPOSITE_DEFAULTS).read_text(encoding="utf-8")
        hosts = json.loads(re.sub(r"(?m)^ *//.*$", "", defaults))["Hosts"]

        self.assertEqual(hosts["web-bff"]["GrpcClients"], {})
        for relative in bff_files.COMPOSE:
            self.assertNotIn("Removed with", (emptied().root / relative).read_text(encoding="utf-8"), relative)


if __name__ == "__main__":
    unittest.main()
