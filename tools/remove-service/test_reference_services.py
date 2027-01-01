# Removed with: Catalog, Exchange, Inventory, Notifications, Ordering, Payments, Privacy, Receipts, Shipping
"""What the tool does to the reference services, apart so that the rest of its suite stands without them."""

import json
import re
import shutil
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import remove_service  # first: it puts tools/new-service on sys.path
import cases
import chart_files
import named_files
import new_service
import shared_tests
from new_service import Names, ScaffoldError, plan as render_plan
from scaffold import composite
from scaffold.render import ORDERING_WAIT
from scaffold.template import FROZEN, SUFFIX
from test_remove_service import MIGRATION_ID, PROBE, REPO_ROOT, SHAPES, manifest, render_into, template_root
from test_what_is_left import emptied


class NamedFileListTests(unittest.TestCase):
    """The two lists of what may name a sample service, held to the tree with every one of them gone."""

    def test_every_file_that_still_names_a_service_is_on_one_list_and_no_line_is_idle(self):
        found = emptied()
        left = remove_service.mentions(found.root, found.services, remove_service.Plan(), [], {})
        self.assertEqual(found.code, 0)
        self.assertGreater(len(left), 0, "no file names a service, so this proves nothing")
        self.assertEqual(named_files.problems(found.root, left), [])

    def test_the_run_lists_the_files_owed_and_only_counts_those_on_purpose(self):
        listed = set(re.findall(r"^  (\S+): \d+ line\(s\), at ", emptied().out, re.MULTILINE))

        owed = named_files.read_list(named_files.OWED)
        self.assertEqual({named_files.entry_for(path, owed) for path in listed}, set(owed))
        self.assertNotIn("docs/roadmap.md", listed)
        self.assertRegex(emptied().out, r"\d+ files name one of them on purpose")


class CompositeHostTests(unittest.TestCase):
    """ADR-226's composite form without each reference service in turn."""

    def test_a_reference_service_leaves_the_form_whole(self):
        """The real tree: every host of the service, its settings, and each service extended from its unit."""
        services = sorted(
            path.name for path in (REPO_ROOT / "src" / "Services").iterdir()
            if path.is_dir() and path.name != "Catalog")
        for name in services:
            with self.subTest(service=name):
                rendered = remove_service.plan(REPO_ROOT, name)
                for relative in composite.COMPOSITE_FILES:
                    self.assertIn(relative, rendered.updated)
                    self.assertNotIn(f"Services\\{name}\\", rendered.updated[relative])
                    self.assertNotIn(f"Services/{name}/", rendered.updated[relative])
                    self.assertNotIn(f"services/{name.lower()}.yml,", rendered.updated[relative])
                    self.assertNotRegex(rendered.updated[relative], rf"\b{name}(Api|Worker)\b")
                    self.assertNotRegex(rendered.updated[relative], rf'(Hosts__|    "){name.lower()}-(api|worker)')
                self.assertEqual([note for note in rendered.absent if "omposite" in note], [])

                # What is left is still a list of rows, and the defaults still parse.
                table = rendered.updated[composite.HOST_TABLE].replace("\r\n", "\n")
                rows = re.findall(r'(?m)^        new\("[a-z-]+", \w+::Program\.Build\)(,?)$', table)
                self.assertEqual(rows, [","] * (len(rows) - 1) + [""])
                json.loads("\n".join(
                    line for line in rendered.updated[composite.COMPOSITE_DEFAULTS].replace("\r\n", "\n").split("\n")
                    if not line.lstrip().startswith("//")))

                # The waits that went are the services that went: none left on one the file no longer declares.
                before = (REPO_ROOT / composite.COMPOSITE_COMPOSE).read_text(encoding="utf-8").split("\n")
                after = rendered.updated[composite.COMPOSITE_COMPOSE].replace("\r\n", "\n").split("\n")
                gone = self.declared(before) - self.declared(after)
                self.assertIn(f"{name.lower()}-migrator", gone)
                self.assertEqual(self.waits(before) - self.waits(after), gone)

    @staticmethod
    def declared(compose: list[str]) -> set[str]:
        return {line.strip().removesuffix(":") for line in compose if new_service.SERVICE_KEY.fullmatch(line)}

    @staticmethod
    def waits(compose: list[str]) -> set[str]:
        start, _ = composite.service_block(compose, composite.COMPOSITE_SERVICE, "the composite file")
        return {
            wait.group(1) for line in compose[start:]
            if (wait := re.fullmatch(r"      ([a-z0-9-]+): \{ condition: \w+ \}", line)) is not None}


class ReferenceServiceTests(unittest.TestCase):
    """The six services the repository carries were rendered once and edited since."""

    def test_every_service_but_the_template_plans_against_the_real_tree(self):
        services = sorted(
            path.name for path in (REPO_ROOT / "src" / "Services").iterdir()
            if path.is_dir() and path.name != "Catalog")
        self.assertGreaterEqual(len(services), 6)
        for name in services:
            with self.subTest(service=name):
                rendered = remove_service.plan(REPO_ROOT, name)
                self.assertIn(f"src/Services/{name}", rendered.deleted)
                self.assertIn(f"deploy/compose/services/{name.lower()}.yml", rendered.deleted)
                self.assertIn("Platform.slnx", rendered.updated)
                self.assertNotIn(f'Services/{name}/', rendered.updated["Platform.slnx"])
                self.assertNotIn(f"services/{name.lower()}.yml", rendered.updated[new_service.COMPOSE_INDEX])


    def test_removing_notifications_leaves_the_bffs_and_the_walks_allow_list_entries(self):
        """The block the scaffold wrote under a service's heading is cut whole, so it must hold only its own."""
        path = f"{remove_service.SCAN_ALLOW_LIST}/deploy.txt"
        before = (REPO_ROOT / path).read_text(encoding="utf-8").splitlines()
        kept = [line for line in before
                if line.startswith("deploy/") and ("web-bff.yml" in line or "BFF" in line or "walk-an-order" in line)]
        self.assertGreaterEqual(len(kept), 7, "the entries this test guards were not found")

        after = remove_service.plan(REPO_ROOT, "Notifications").updated[path].splitlines()

        self.assertEqual([line for line in kept if line not in after], [])
        self.assertFalse([line for line in after if line.startswith("deploy/compose/services/notifications.yml |")])

    def test_no_rendered_block_in_the_real_allow_lists_holds_another_units_entries(self):
        """A block is cut whole on removal, so an entry for another service's unit inside it would go too."""
        blocks = 0
        for source in sorted((REPO_ROOT / remove_service.SCAN_ALLOW_LIST).glob("*.txt")):
            lines = source.read_text(encoding="utf-8").split("\n")
            for at, line in enumerate(lines):
                heading = remove_service.RENDERED_HEADING.fullmatch(line)
                if not heading:
                    continue
                blocks += 1
                unit = f"deploy/compose/services/{heading.group(1).lower()}.yml"
                for entry in lines[at:remove_service.block_end(lines, at)]:
                    path = entry.split("|")[0].strip()
                    if path.startswith("deploy/compose/services/") and path.endswith(".yml"):
                        with self.subTest(source=source.name, block=heading.group(1), entry=path):
                            self.assertEqual(path, unit)
        self.assertGreaterEqual(blocks, 6, "fewer rendered blocks were found than the real allow-lists carry")

    def test_a_block_before_the_bff_does_not_take_the_bffs_with_it(self):
        """ENV_MARKER skips "The BFF's", and Ordering's block sits directly above it."""
        rendered = remove_service.plan(REPO_ROOT, "Ordering")

        env = rendered.updated["deploy/compose/.env.example"]

        self.assertNotIn("# Ordering's two", env)
        self.assertIn("# The BFF's two §7.1 keys", env)

    def test_a_block_ends_before_a_paragraph_that_is_not_the_services(self):
        """The image registry's paragraph follows Privacy's block, and a worker's secret is its own service's."""
        privacy = remove_service.plan(REPO_ROOT, "Privacy").updated["deploy/compose/.env.example"]
        self.assertNotIn("PRIVACY_", privacy)
        self.assertIn("# BLUEPRINT_REGISTRY=", privacy)
        self.assertIn("# Receipts's two §7.1 keys", privacy)

        for service in ("Shipping", "Notifications"):
            with self.subTest(service):
                env = remove_service.plan(REPO_ROOT, service).updated["deploy/compose/.env.example"]
                self.assertNotIn(f"{service.upper()}_CLIENT_SECRET", env)


class SharedTestTests(unittest.TestCase):
    """ADR-439's cut of the test projects several services share, over a tree small enough to read."""

    def test_every_marker_in_the_real_tree_names_services_it_has(self):
        services = set(shared_tests.service_names(REPO_ROOT))
        marked = 0
        for project in shared_tests.projects_without(REPO_ROOT, []):
            for path in shared_tests.files_under(project.parent, ".cs"):
                first = path.read_text(encoding="utf-8-sig").split("\n", 1)[0]
                if first.startswith("// Removed with"):
                    marked += 1
                    found = shared_tests.REMOVED_WITH.match(first)
                    self.assertIsNotNone(found, f"{path}: {first!r} is not the marker's form")
                    self.assertLessEqual(set(found.group("names").split(", ")), services, path)
        self.assertGreaterEqual(marked, 1, "no marked file was read")

    def test_the_real_shared_suites_outlive_exchange_whole_but_for_its_own_file(self):
        rendered = remove_service.plan(REPO_ROOT, "Exchange")

        shared = [path for path in rendered.deleted if path.startswith("tests/Platform.")]
        self.assertEqual(shared, ["tests/Platform.IntegrationTests/ErpExchangeTests.cs"])


class KeptProtoTests(unittest.TestCase):
    """A .proto of a removed service that a remaining project compiles moves beside the contracts (ADR-443)."""

    def test_a_dry_run_names_what_a_moved_file_still_says(self):
        rendered = remove_service.plan(REPO_ROOT, "Ordering")
        self.assertTrue(rendered.moved)

        with mock.patch.object(remove_service.os, "walk", return_value=iter(())):
            found = remove_service.mentions(REPO_ROOT, [Names("Ordering")], rendered, [], {})

        self.assertEqual(sorted(found), sorted(rendered.moved.values()))


class RemainingListTests(unittest.TestCase):
    """The lists outside the scaffold's table that a test of what is left holds to the services."""

    def test_a_holder_leaves_every_list_and_the_later_ones_move_up(self):
        for name, holder in (("Payments", "payments"), ("Shipping", "shipping"), ("Receipts", "receipts")):
            updated = remove_service.plan(REPO_ROOT, name).updated
            for relative in remove_service.HOLDER_LISTS:
                with self.subTest(removed=name, file=relative):
                    before = [m["holder"] for m in remove_service.HOLDER.finditer(self.real(relative))]
                    after = [(int(m["index"]), m["holder"]) for m in remove_service.HOLDER.finditer(updated[relative])]
                    self.assertIn(holder, before)
                    self.assertEqual(after, list(enumerate(one for one in before if one != holder)))
            with self.subTest(removed=name, file=remove_service.HELM_SMOKE):
                before = remove_service.HELM_HOLDERS.search(self.real(remove_service.HELM_SMOKE))[2].split(",")
                after = remove_service.HELM_HOLDERS.search(updated[remove_service.HELM_SMOKE])[2].split(",")
                self.assertEqual(after, [one for one in before if one != holder])

    def test_a_service_that_holds_nothing_edits_no_list_of_holders(self):
        updated = remove_service.plan(REPO_ROOT, "Exchange").updated

        self.assertNotIn(remove_service.HELM_SMOKE, updated)
        self.assertNotIn("deploy/compose/services/privacy.yml", updated)

    def test_removing_privacy_rewrites_no_file_it_deletes(self):
        rendered = remove_service.plan(REPO_ROOT, "Privacy")

        inside = [path for path in rendered.updated if path.startswith(tuple(f"{gone}/" for gone in rendered.deleted))]
        self.assertEqual([*inside, *(set(rendered.updated) & set(rendered.deleted))], [])

    def test_the_composite_stress_override_loses_the_services_hosts_and_no_other(self):
        before = self.real(remove_service.COMPOSITE_STRESS).splitlines()
        after = remove_service.plan(REPO_ROOT, "Shipping").updated[remove_service.COMPOSITE_STRESS].splitlines()

        gone = [line for line in before if line not in after]
        self.assertTrue(gone)
        self.assertTrue(all(line.startswith("      Hosts__shipping-worker__") for line in gone), gone)

    @staticmethod
    def real(relative: str) -> str:
        return (REPO_ROOT / relative).read_text(encoding="utf-8")


class CaseTests(unittest.TestCase):
    """What CI removes, read from the tree."""

    def test_every_service_is_removed_alone_and_then_with_the_rest(self):
        services = shared_tests.service_names(REPO_ROOT)
        self.assertGreater(len(services), 1)

        removed = [case["removes"] for case in cases.cases(REPO_ROOT)]

        self.assertEqual(removed, [*services, "--all"])


class TemplateTests(unittest.TestCase):
    """Catalog's removal keeps what the scaffold renders from, and every render is the one it was (ADR-446)."""

    @classmethod
    def setUpClass(cls):
        cls._directory = tempfile.TemporaryDirectory()
        cls.before = template_root(Path(cls._directory.name) / "before")
        cls.after = Path(cls._directory.name) / "after"
        shutil.copytree(cls.before, cls.after)
        remove_service.apply(cls.after, remove_service.plan(cls.after, remove_service.TEMPLATE))

    @classmethod
    def tearDownClass(cls):
        cls._directory.cleanup()

    def test_catalog_is_gone_and_its_slice_is_not_kept(self):
        self.assertFalse((self.after / "src/Services/Catalog").exists())
        kept = [path for path in manifest(self.after / FROZEN) if "Product" in path]
        self.assertEqual(kept, [])

    def test_no_kept_file_is_one_a_build_or_a_restore_would_take(self):
        names = list(manifest(self.after / FROZEN))
        self.assertGreater(len(names), 50)
        self.assertEqual([name for name in names if not name.endswith(SUFFIX) and name != "shared.json"], [])

    def test_every_shape_renders_the_same_service_as_before(self):
        for label, shape in SHAPES.items():
            with self.subTest(shape=label):
                before, after = (
                    render_plan(root, PROBE, shape["port"], MIGRATION_ID, shape["host"], shape["pure_consumer"])
                    for root in (self.before, self.after))
                self.assertEqual(after.created, before.created)
                self.assertEqual(set(after.updated), set(before.updated))

    def test_a_removal_undoes_a_render_in_a_tree_without_catalog(self):
        untouched = manifest(self.after)
        for label, shape in SHAPES.items():
            with self.subTest(shape=label):
                root = Path(self._directory.name) / label.replace(" ", "-")
                shutil.copytree(self.after, root)
                render_into(root, PROBE, shape)

                remove_service.apply(root, remove_service.plan(root, PROBE))

                self.assertEqual(manifest(root), untouched)

    def test_the_template_renders_though_ordering_went_first_and_its_wait_with_it(self):
        root = Path(self._directory.name) / "ordering-first"
        shutil.copytree(self.before, root)
        unit = root / "deploy/compose/services/catalog.yml"
        text = unit.read_text(encoding="utf-8")
        self.assertEqual(text.count(ORDERING_WAIT), 1)
        unit.write_text(text.replace(ORDERING_WAIT, ""), encoding="utf-8")

        remove_service.apply(root, remove_service.plan(root, remove_service.TEMPLATE))

        (root / "src/Services/Ordering").mkdir(parents=True, exist_ok=True)
        created = render_into(root, PROBE, SHAPES["api"]).created
        self.assertNotIn("ordering", created[f"deploy/compose/services/{PROBE.lower()}.yml"])

    def test_a_template_that_no_longer_renders_refuses_the_removal(self):
        root = Path(self._directory.name) / "unrendered"
        shutil.copytree(self.before, root)
        unit = root / "deploy/compose/services/catalog.yml"
        unit.write_text(unit.read_text(encoding="utf-8").replace("web-bff:", "web-edge:"), encoding="utf-8")

        with self.assertRaisesRegex(ScaffoldError, "catalog.yml: expected exactly one"):
            remove_service.plan(root, remove_service.TEMPLATE)

    def test_a_tree_with_neither_catalog_nor_what_it_left_is_refused(self):
        root = Path(self._directory.name) / "neither"
        shutil.copytree(self.after, root)
        shutil.rmtree(root / FROZEN)

        with self.assertRaisesRegex(ScaffoldError, "no template to render"):
            render_into(root, PROBE, SHAPES["api"])

    def test_the_last_service_leaves_its_directory_in_git(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory) / "root"
            shutil.copytree(self.after, root)
            for path in (root / "src/Services").iterdir():
                if path.is_dir():
                    shutil.rmtree(path)
            render_into(root, PROBE, SHAPES["api"])

            self.assertIn("src/Services/.gitkeep", remove_service.plan(root, PROBE).updated)
        self.assertNotIn("src/Services/.gitkeep", remove_service.plan(REPO_ROOT, "Exchange").updated)


class ChartReaderTests(unittest.TestCase):
    """A build fails on an item that copies a file which is gone, so a chart's readers go with the chart."""

    READ = re.compile(r'Include="[.\\]+deploy\\helm\\(?P<chart>[\w-]+)\\')

    def test_no_project_that_stays_includes_a_file_of_a_chart_that_went(self):
        projects = [
            path for path in (REPO_ROOT / "tests").glob("*/*.csproj") if self.READ.search(path.read_text("utf-8"))
        ]
        self.assertTrue(projects, "no project reads a chart, so nothing here was asked")
        for name in shared_tests.service_names(REPO_ROOT):
            charts = set(chart_files.releases(REPO_ROOT, Names(name)).values())
            if not any(charts & set(self.READ.findall(path.read_text("utf-8"))) for path in projects):
                continue
            with self.subTest(removed=name):
                rendered = remove_service.plan(REPO_ROOT, name)
                for path in projects:
                    relative = path.relative_to(REPO_ROOT).as_posix()
                    if not relative.startswith(tuple(f"{gone}/" for gone in rendered.deleted)):
                        left = rendered.updated.get(relative) or path.read_text("utf-8")
                        self.assertEqual(charts & set(self.READ.findall(left)), set(), relative)


if __name__ == "__main__":
    unittest.main()
