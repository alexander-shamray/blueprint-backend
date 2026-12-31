"""The remove tool's tests, run against the real repository.

The subject is the scaffold README's table of shared files: render then remove
must leave every file as it was. Run: cd tools/remove-service && py -3.14 -m unittest
"""

import contextlib
import hashlib
import io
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
import kept_protos
import shared_tests
import new_service
from new_service import Names, ScaffoldError, plan as render_plan, apply as render_apply
from scaffold import composite
from scaffold.render import ORDERING_WAIT
from scaffold.template import FROZEN, SUFFIX
from scaffold.verify import SCAN_ALLOW_LIST, SCAN_GATE, load_scan_gate

REPO_ROOT = Path(__file__).resolve().parents[2]
README = REPO_ROOT / "tools" / "new-service" / "README.md"
MIGRATION_ID = "20260809120000"

# Names the platform will never take, as in the scaffold's own suite.
PROBE = "Zulu"
SECOND_PROBE = "Yankee"

# The three shapes a render has: an API on a port, a worker, and a pure consumer.
SHAPES = {
    "api": {"name": PROBE, "port": 5199, "host": new_service.API_HOST, "pure_consumer": False},
    "worker": {"name": PROBE, "port": None, "host": new_service.WORKER_HOST, "pure_consumer": False},
    "pure consumer": {"name": PROBE, "port": None, "host": new_service.WORKER_HOST, "pure_consumer": True},
}


def readme_table() -> list[str]:
    """The paths in the table that follows the README's sentence about `plan()`."""
    lines = README.read_text(encoding="utf-8").splitlines()
    anchor = next(i for i, line in enumerate(lines) if "table matches `plan()`" in line)
    rows: list[str] = []
    for line in lines[anchor + 1:]:
        if rows and not line.startswith("|"):
            break
        if (cell := re.match(r"\| `([^`]+)` \|", line)) is not None:
            rows.append(cell.group(1))
    return rows


def table_patterns(name: str) -> list[re.Pattern[str]]:
    """Each README row as a pattern: `<name>` is the service key, `<tree>` any one segment."""
    patterns = []
    for row in readme_table():
        spelt = re.escape(row).replace(re.escape("<name>"), re.escape(name.lower()))
        spelt = spelt.replace(re.escape("<tree>"), "[^/]+")
        patterns.append(re.compile(spelt))
    return patterns


def manifest(root: Path) -> dict[str, str]:
    """Every file under a root with a digest of its bytes, bytecode caches aside.

    Loading the secret scan writes its `__pycache__`, which is Python's and not
    the render's.
    """
    return {
        path.relative_to(root).as_posix(): hashlib.sha256(path.read_bytes()).hexdigest()
        for path in sorted(root.rglob("*"))
        if path.is_file() and "__pycache__" not in path.parts
    }


def template_root(destination: Path) -> Path:
    """The template, every shared file the README names, and §15.1's secret scan.

    Copied from the real repository, because a fixture tree cannot drift from
    the table; the Compose index's units come too, which the port check reads.
    """
    for root in new_service.COPY_ROOTS:
        shutil.copytree(REPO_ROOT / root, destination / root, ignore=shutil.ignore_patterns("bin", "obj"))
    shutil.copytree(
        REPO_ROOT / Path(SCAN_GATE).parent,
        destination / Path(SCAN_GATE).parent,
        ignore=shutil.ignore_patterns("__pycache__"),
    )
    for row in readme_table():
        if "<" in row:
            continue
        (destination / row).parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(REPO_ROOT / row, destination / row)
    for _, entry in new_service.compose_included(REPO_ROOT):
        included = f"{new_service.COMPOSE_DIR}/{entry}"
        (destination / included).parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(REPO_ROOT / included, destination / included)
    return destination


def render_into(root: Path, name: str, shape: dict) -> new_service.Plan:
    rendered = render_plan(root, name, shape["port"], MIGRATION_ID, shape["host"], shape["pure_consumer"])
    render_apply(root, rendered)
    return rendered


class RoundTripTests(unittest.TestCase):
    """Render and remove, then compare the whole tree."""

    @classmethod
    def setUpClass(cls):
        cls._directory = tempfile.TemporaryDirectory()
        cls.base = template_root(Path(cls._directory.name) / "base")

    @classmethod
    def tearDownClass(cls):
        cls._directory.cleanup()

    def fresh_root(self) -> Path:
        copy = Path(tempfile.mkdtemp(dir=self._directory.name)) / "root"
        shutil.copytree(self.base, copy)
        self.addCleanup(shutil.rmtree, copy.parent, ignore_errors=True)
        return copy

    def test_remove_undoes_a_render_in_every_shape(self):
        for label, shape in SHAPES.items():
            with self.subTest(shape=label):
                root = self.fresh_root()
                before = manifest(root)
                render_into(root, PROBE, shape)
                self.assertNotEqual(manifest(root), before, "the render changed nothing, so this proves nothing")

                remove_service.apply(root, remove_service.plan(root, PROBE))

                self.assertEqual(manifest(root), before)

    def test_removal_is_independent_of_the_order_services_were_rendered_in(self):
        for first, second in ((PROBE, SECOND_PROBE), (SECOND_PROBE, PROBE)):
            with self.subTest(removed_first=first):
                root = self.fresh_root()
                before = manifest(root)
                render_into(root, PROBE, SHAPES["api"])
                render_into(root, SECOND_PROBE, {**SHAPES["worker"]})
                both = manifest(root)

                remove_service.apply(root, remove_service.plan(root, first))
                self.assertNotEqual(manifest(root), both)
                self.assertNotEqual(manifest(root), before, f"{second} is still rendered")
                remove_service.apply(root, remove_service.plan(root, second))

                self.assertEqual(manifest(root), before)

    def test_every_path_a_render_writes_is_a_row_of_the_readme_table(self):
        root = self.fresh_root()
        for label, shape in SHAPES.items():
            with self.subTest(shape=label):
                rendered = render_plan(root, PROBE, shape["port"], MIGRATION_ID, shape["host"], shape["pure_consumer"])
                patterns = table_patterns(PROBE)
                outside = [
                    path for path in {**rendered.created, **rendered.updated}
                    if not path.startswith(("src/Services/", "tests/"))
                    and not any(pattern.fullmatch(path) for pattern in patterns)
                ]
                self.assertEqual(outside, [], "the render writes a path the README table does not name")

    def test_every_row_of_the_readme_table_is_something_a_render_writes(self):
        root = self.fresh_root()
        rendered = render_plan(root, PROBE, 5199, MIGRATION_ID)
        written = {**rendered.created, **rendered.updated}
        for row, pattern in zip(readme_table(), table_patterns(PROBE)):
            with self.subTest(row=row):
                self.assertTrue(any(pattern.fullmatch(path) for path in written), row)

    def test_a_path_the_remove_tool_does_not_know_fails_the_round_trip(self):
        """The control: a splice and a created file that nothing removes show as differences."""
        root = self.fresh_root()
        before = manifest(root)
        render_into(root, PROBE, SHAPES["api"])
        slnx = root / "Platform.slnx"
        slnx.write_bytes(b"<!-- a splice only the render knows -->\n" + slnx.read_bytes())
        (root / "deploy" / "extra.txt").write_text("created by a render that learned a new file\n")

        remove_service.apply(root, remove_service.plan(root, PROBE))

        differing = {path for path, digest in manifest(root).items() if before.get(path) != digest}
        self.assertEqual(differing, {"Platform.slnx", "deploy/extra.txt"})

    def test_a_directory_left_empty_goes_as_a_clone_would_have_it(self):
        root = self.fresh_root()
        for path in ("deploy/only/yankee/a.sh", "deploy/only/zulu.sh", "deploy/kept/a.sh", "deploy/kept/b.sh"):
            (root / path).parent.mkdir(parents=True, exist_ok=True)
            (root / path).write_text("a\n", encoding="utf-8")

        gone = ["deploy/only/yankee", "deploy/only/zulu.sh", "deploy/kept/a.sh"]
        remove_service.apply(root, remove_service.Plan(deleted=gone))

        self.assertFalse((root / "deploy/only").exists())
        self.assertTrue((root / "deploy/kept/b.sh").is_file())

    def test_plan_writes_nothing(self):
        root = self.fresh_root()
        render_into(root, PROBE, SHAPES["api"])
        before = manifest(root)

        remove_service.plan(root, PROBE)

        self.assertEqual(manifest(root), before)

    def test_a_missing_splice_refuses_and_leaves_the_tree_alone(self):
        for relative in ("Platform.slnx", "deploy/compose/docker-compose.yml"):
            with self.subTest(file=relative):
                root = self.fresh_root()
                render_into(root, PROBE, SHAPES["api"])
                original = (root / relative).read_bytes()
                (root / relative).write_bytes(
                    re.sub(rb"(?m)^.*(?:zulu\.yml|Services/Zulu/).*\r?\n", b"", original, count=1))
                before = manifest(root)

                with self.assertRaises(ScaffoldError):
                    remove_service.plan(root, PROBE)

                self.assertEqual(manifest(root), before)

    def test_a_splice_found_twice_is_refused(self):
        root = self.fresh_root()
        render_into(root, PROBE, SHAPES["api"])
        users = root / "deploy" / "compose" / "redis" / "users.conf"
        users.write_bytes(users.read_bytes() + b"user zulu-svc on >again\n")

        with self.assertRaisesRegex(ScaffoldError, "2 Redis user zulu-svc"):
            remove_service.plan(root, PROBE)

    def test_a_splice_the_service_no_longer_carries_is_reported_and_skipped(self):
        root = self.fresh_root()
        render_into(root, PROBE, SHAPES["api"])
        users = root / "deploy" / "compose" / "redis" / "users.conf"
        users.write_bytes(re.sub(rb"(?m)^user zulu-svc .*\r?\n", b"", users.read_bytes()))

        rendered = remove_service.plan(root, PROBE)

        self.assertNotIn("deploy/compose/redis/users.conf", rendered.updated)
        self.assertEqual(rendered.absent, ["deploy/compose/redis/users.conf: no Redis user zulu-svc"])

    def test_a_duplicated_migrator_key_is_not_a_pair(self):
        root = self.fresh_root()
        render_into(root, PROBE, SHAPES["api"])
        override = root / "deploy" / "compose" / "docker-compose.infra-only.yml"
        text = override.read_bytes().decode("utf-8")
        override.write_bytes(re.sub(
            r'(?m)^  zulu-api:(\r?\n)    profiles: \[ "excluded" \]',
            lambda m: f'  zulu-migrator:{m.group(1)}    profiles: [ "excluded" ]',
            text).encode("utf-8"))

        with self.assertRaisesRegex(ScaffoldError, "will not remove half of one"):
            remove_service.plan(root, PROBE)

    def test_a_permissions_entry_left_without_its_user_goes_and_is_reported(self):
        root = self.fresh_root()
        render_into(root, PROBE, SHAPES["api"])
        definitions = root / "deploy" / "compose" / "rabbitmq" / "definitions.json"
        data = json.loads(definitions.read_text(encoding="utf-8"))
        data["users"] = [entry for entry in data["users"] if entry["name"] != "zulu-svc"]
        definitions.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8", newline="")

        rendered = remove_service.plan(root, PROBE)

        remaining = json.loads(rendered.updated["deploy/compose/rabbitmq/definitions.json"])
        self.assertEqual([entry for entry in remaining["permissions"] if entry["user"] == "zulu-svc"], [])
        self.assertIn("deploy/compose/rabbitmq/definitions.json: no broker user zulu-svc", rendered.absent)

    def test_half_a_compose_pair_is_refused(self):
        root = self.fresh_root()
        render_into(root, PROBE, SHAPES["api"])
        override = root / "deploy" / "compose" / "docker-compose.infra-only.yml"
        override.write_bytes(
            re.sub(rb'(?m)^  zulu-migrator:\r?\n    profiles: \[ "excluded" \]\r?\n', b"", override.read_bytes()))

        with self.assertRaisesRegex(ScaffoldError, "will not remove half of one"):
            remove_service.plan(root, PROBE)

    def _with_a_second_host(self, root: Path) -> Path:
        """The rendered override with a worker's entry beside the api's, as a service with both hosts has."""
        override = root / "deploy" / "compose" / "docker-compose.infra-only.yml"
        override.write_bytes(re.sub(
            rb'(?m)^(  zulu-api:(\r?\n)    profiles: \[ "excluded" \]\r?\n)',
            lambda m: m.group(1) + b'  zulu-worker:' + m.group(2) + b'    profiles: [ "excluded" ]' + m.group(2),
            override.read_bytes()))
        return override

    def test_a_migrator_with_both_hosts_goes_whole(self):
        # ADR-118: the second host is gated on the one migrator, so the three are one unit to remove.
        root = self.fresh_root()
        render_into(root, PROBE, SHAPES["api"])
        self._with_a_second_host(root)

        rendered = remove_service.plan(root, PROBE)

        remaining = rendered.updated["deploy/compose/docker-compose.infra-only.yml"]
        self.assertNotIn("zulu-", remaining)

    def test_the_stress_override_loses_every_host_of_the_service_and_no_other(self):
        root = self.fresh_root()
        render_into(root, PROBE, SHAPES["api"])
        override = root / "deploy" / "compose" / "docker-compose.stress.yml"
        override.write_bytes(re.sub(
            rb"(?m)^(  zulu-api:(\r?\n))",
            lambda m: b"  # The worker's own pacing." + m.group(2) + b"  zulu-worker:" + m.group(2)
            + b'    ports: !reset []' + m.group(2) + m.group(2) + m.group(1),
            override.read_bytes()))

        rendered = remove_service.plan(root, PROBE)

        remaining = rendered.updated["deploy/compose/docker-compose.stress.yml"]
        self.assertNotIn("zulu-", remaining)
        self.assertNotIn("own pacing", remaining)
        self.assertIn("catalog-api:", remaining)

    def test_both_hosts_without_their_migrator_are_refused(self):
        root = self.fresh_root()
        render_into(root, PROBE, SHAPES["api"])
        override = self._with_a_second_host(root)
        override.write_bytes(
            re.sub(rb'(?m)^  zulu-migrator:\r?\n    profiles: \[ "excluded" \]\r?\n', b"", override.read_bytes()))

        with self.assertRaisesRegex(ScaffoldError, r"found \['api', 'worker'\] for zulu"):
            remove_service.plan(root, PROBE)


class CompositeHostTests(unittest.TestCase):
    """ADR-226's composite form: a removed service leaves it as a render found it, and builds without it."""

    @classmethod
    def setUpClass(cls):
        cls._directory = tempfile.TemporaryDirectory()
        cls.base = template_root(Path(cls._directory.name) / "base")

    @classmethod
    def tearDownClass(cls):
        cls._directory.cleanup()

    def rendered_root(self, shape: str = "api") -> Path:
        copy = Path(tempfile.mkdtemp(dir=self._directory.name)) / "root"
        shutil.copytree(self.base, copy)
        self.addCleanup(shutil.rmtree, copy.parent, ignore_errors=True)
        render_into(copy, PROBE, SHAPES[shape])
        return copy

    def test_every_file_of_the_form_is_restored_byte_for_byte_in_every_shape(self):
        for label in SHAPES:
            for relative in composite.COMPOSITE_FILES:
                with self.subTest(shape=label, file=relative):
                    root = self.rendered_root(label)
                    self.assertNotEqual(
                        (root / relative).read_bytes(),
                        (self.base / relative).read_bytes(),
                        "the render did not edit the file, so this proves nothing")

                    remove_service.apply(root, remove_service.plan(root, PROBE))

                    self.assertEqual((root / relative).read_bytes(), (self.base / relative).read_bytes())

    def test_a_tree_without_the_composite_host_is_removed_from_without_it(self):
        root = self.rendered_root()
        shutil.rmtree(root / composite.COMPOSITE_ROOT)

        rendered = remove_service.plan(root, PROBE)

        self.assertEqual([path for path in rendered.updated if "omposite" in path], [])
        self.assertEqual([note for note in rendered.absent if "omposite" in note], [])

    def test_a_form_missing_one_of_its_files_is_refused_naming_it(self):
        for relative in composite.COMPOSITE_FILES:
            with self.subTest(file=relative):
                root = self.rendered_root()
                (root / relative).unlink()

                with self.assertRaisesRegex(ScaffoldError, re.escape(relative)):
                    remove_service.plan(root, PROBE)

    def test_a_service_that_never_joined_the_form_is_skipped_and_reported_file_by_file(self):
        """A service scaffolded before the scaffold learned the form has no row to take out."""
        root = self.rendered_root()
        for relative in composite.COMPOSITE_FILES:
            shutil.copy2(self.base / relative, root / relative)

        rendered = remove_service.plan(root, PROBE)

        for relative in composite.COMPOSITE_FILES:
            with self.subTest(file=relative):
                self.assertNotIn(relative, rendered.updated)
                self.assertTrue([note for note in rendered.absent if note.startswith(f"{relative}: no ")])

    def test_a_splice_found_twice_is_refused_naming_its_file(self):
        doubled = (
            (composite.COMPOSITE_PROJECT, rb'(?m)^.*Aliases="ZuluApi".*\r?\n'),
            (composite.HOST_TABLE, rb'(?m)^ *new\("zulu-api".*\r?\n'),
        )
        for relative, line in doubled:
            with self.subTest(file=relative):
                root = self.rendered_root()
                text = (root / relative).read_bytes()
                (root / relative).write_bytes(re.sub(line, lambda found: found.group(0) * 2, text))

                with self.assertRaisesRegex(ScaffoldError, re.escape(relative) + ": 2 "):
                    remove_service.plan(root, PROBE)

    def test_the_last_row_and_the_last_subtree_give_up_the_comma_above_them(self):
        """A removed host need not be where a render puts it: the table and the defaults stay well formed."""
        root = self.rendered_root()
        table = root / composite.HOST_TABLE
        text = table.read_bytes().decode("utf-8")
        row = '        new("zulu-api", ZuluApi::Program.Build),'
        last = '        new("gateway", GatewayApi::Program.Build)'
        self.assertIn(row, text)
        table.write_bytes(
            text.replace(row, "\0").replace(last, row.removesuffix(",")).replace("\0", f"{last},").encode("utf-8"))

        rendered = remove_service.plan(root, PROBE)

        self.assertEqual(
            rendered.updated[composite.HOST_TABLE],
            (self.base / composite.HOST_TABLE).read_bytes().decode("utf-8"))
        # A render appends the subtree, so the defaults' last is the removed one as rendered.
        defaults = rendered.updated[composite.COMPOSITE_DEFAULTS].replace("\r\n", "\n")
        self.assertTrue(defaults.endswith("\n    }\n  }\n}\n"))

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


class RefusalTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.root = Path(self.directory.name)
        (self.root / "src" / "Services" / "Yankee").mkdir(parents=True)
        (self.root / "src" / "Services" / "Catalog").mkdir()

    def test_a_service_that_is_not_there_is_refused(self):
        with self.assertRaisesRegex(ScaffoldError, "does not exist"):
            remove_service.plan(self.root, "Xray")

    def test_a_different_casing_is_not_the_service(self):
        with self.assertRaisesRegex(ScaffoldError, "does not exist"):
            remove_service.plan(self.root, "YANKEE")

    def test_a_name_that_is_not_pascal_case_is_refused(self):
        for name in ("yankee", "Yan kee", "../Yankee", "Yankee\n", ""):
            with self.subTest(name=name), self.assertRaisesRegex(ScaffoldError, "PascalCase"):
                remove_service.plan(self.root, name)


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


class MentionTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.root = Path(self.directory.name)

    def write(self, relative: str, text: str) -> None:
        path = self.root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8", newline="")

    def test_mentions_are_files_outside_the_removal_with_their_lines(self):
        self.write("src/BuildingBlocks/Common.Contracts/Zulu/V1/Events.cs", "ok\nrecord ZuluMade();\n")
        self.write("src/Services/Zulu/Zulu.Domain/Order.cs", "class Zulu {}\n")
        self.write("docs/ch.md", "the zulu service\n")
        self.write("docs/clean.md", "nothing here\n")
        self.write("docs/bin-copy.md", "ZULU\n")
        self.write(".git/config", "Zulu\n")
        self.write("obj/x.txt", "Zulu\n")
        self.write(".claude/worktrees/other/docs/ch.md", "Zulu\n")
        self.write("docs/image.bin", "")
        (self.root / "docs" / "image.bin").write_bytes(b"\xff\xfeZulu")
        rendered = remove_service.Plan(deleted=["src/Services/Zulu"], updated={"docs/ch.md": "no mention\n"})

        found = remove_service.mentions(self.root, [Names("Zulu")], rendered, [], {})

        self.assertEqual(
            found,
            {
                "docs/bin-copy.md": [1],
                "src/BuildingBlocks/Common.Contracts/Zulu/V1/Events.cs": [2],
            })

    def test_a_directory_sharing_the_prefix_is_not_the_removed_one(self):
        self.write("src/Services/Zulu2/Notes.md", "Zulu\n")
        rendered = remove_service.Plan(deleted=["src/Services/Zulu"])

        found = remove_service.mentions(self.root, [Names("Zulu")], rendered, [], {})

        self.assertEqual(list(found), ["src/Services/Zulu2/Notes.md"])

    def test_a_file_that_cannot_be_read_is_reported_and_does_not_stop_the_search(self):
        self.write("docs/locked.md", "Zulu\n")
        self.write("docs/open.md", "Zulu\n")
        read_bytes = Path.read_bytes

        def refuse_one(path: Path) -> bytes:
            if path.name == "locked.md":
                raise PermissionError("locked")
            return read_bytes(path)

        unread: list[str] = []
        with mock.patch.object(Path, "read_bytes", refuse_one):
            found = remove_service.mentions(self.root, [Names("Zulu")], remove_service.Plan(), unread, {})

        self.assertEqual(unread, ["docs/locked.md"])
        self.assertEqual(list(found), ["docs/open.md"])

    def test_files_the_search_cannot_read_as_text_are_counted_not_dropped(self):
        self.write("docs/open.md", "Zulu\n")
        self.write("docs/big.md", "Zulu" * 5)
        (self.root / "docs" / "binary.bin").write_bytes(b"\xff\xfeZulu")

        unsearched: dict[str, int] = {}
        with mock.patch.object(remove_service, "MAX_MENTION_BYTES", 10):
            found = remove_service.mentions(self.root, [Names("Zulu")], remove_service.Plan(), [], unsearched)

        self.assertEqual(list(found), ["docs/open.md"])
        self.assertEqual(unsearched, {"too large": 1, "not UTF-8": 1})


class AllowListTests(unittest.TestCase):
    HEAD = "# covers: tests/\n\ntests/Catalog.Api.Tests/A.cs | rule | f00 | hand-written\n"

    def block(self, name: str, entries: list[str]) -> str:
        heading = f"# --- {name}, rendered by tools/new-service "
        return "\n".join(
            ["", "", heading + "-" * (76 - len(heading)), "#", "# a sentence", ""] + entries) + "\n"

    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.root = Path(self.directory.name)
        (self.root / remove_service.SCAN_ALLOW_LIST).mkdir(parents=True)

    def write(self, text: str) -> None:
        (self.root / remove_service.SCAN_ALLOW_LIST / "tests.txt").write_text(text, encoding="utf-8", newline="")

    def edited(self, name: str) -> str | None:
        found = remove_service.without_allowed_entries(self.root, Names(name))
        return found.get(f"{remove_service.SCAN_ALLOW_LIST}/tests.txt")

    def test_the_last_block_goes_and_the_file_keeps_its_newline(self):
        yankee = self.block("Yankee", ["tests/Yankee.Api.Tests/B.cs | rule | f01 | r"])
        self.write(self.HEAD + yankee)

        self.assertEqual(self.edited("Yankee"), self.HEAD)

    def test_a_block_in_the_middle_goes_and_its_neighbours_stay(self):
        yankee = self.block("Yankee", ["tests/Yankee.Api.Tests/B.cs | rule | f01 | r"])
        zulu = self.block("Zulu", ["tests/Zulu.Api.Tests/C.cs | rule | f02 | r"])
        self.write(self.HEAD + yankee + zulu)

        self.assertEqual(self.edited("Yankee"), self.HEAD + zulu)

    def test_an_entry_written_by_hand_after_the_last_block_stays(self):
        yankee = self.block("Yankee", ["tests/Yankee.Api.Tests/B.cs | rule | f01 | r"])
        later = "\ntests/Other.Api.Tests/E.cs | rule | f04 | added by hand later\n"
        self.write(self.HEAD + yankee + later)

        self.assertEqual(self.edited("Yankee"), self.HEAD + later)

    def test_hand_written_entries_for_the_services_trees_go_and_others_stay(self):
        self.write(
            self.HEAD
            + "tests/Yankee.Api.Tests/B.cs | rule | f01 | hand\n"
            + "tests/Yankee2.Api.Tests/D.cs | rule | f03 | another service\n")

        self.assertEqual(
            self.edited("Yankee"),
            self.HEAD + "tests/Yankee2.Api.Tests/D.cs | rule | f03 | another service\n")

    def test_a_file_with_nothing_of_the_services_is_not_rewritten(self):
        self.write(self.HEAD)

        self.assertIsNone(self.edited("Yankee"))


class SharedTestTests(unittest.TestCase):
    """ADR-439's cut of the test projects several services share, over a tree small enough to read."""

    PROJECT = (
        '<Project Sdk="Microsoft.NET.Sdk">\n\n'
        '  <ItemGroup>\n'
        '    <ProjectReference Include="..\\Catalog.TestSupport\\Catalog.TestSupport.csproj" />\n'
        '    <ProjectReference Include="..\\Yankee.TestSupport\\Yankee.TestSupport.csproj" />\n'
        '    <ProjectReference Include="..\\*.TestSupport\\*.TestSupport.csproj" />\n'
        '  </ItemGroup>\n\n'
        '  <ItemGroup>\n'
        '    <!-- Read as it ships. -->\n'
        '    <None Include="..\\..\\deploy\\compose\\services\\yankee.yml" Link="unit.yml"\n'
        '          CopyToOutputDirectory="PreserveNewest" />\n'
        '  </ItemGroup>\n\n'
        '</Project>\n')
    GONE = ["src/Services/Yankee", "tests/Yankee.TestSupport", "deploy/compose/services/yankee.yml"]

    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        for relative in (
                "src/Services/Catalog/Catalog.Api/Catalog.Api.csproj",
                "src/Services/Yankee/Yankee.Domain/Yankee.Domain.csproj",
                "tests/Yankee.TestSupport/Yankee.TestSupport.csproj"):
            self.write(relative, "<Project />\n")
        self.write("tests/Platform.Shared/Platform.Shared.csproj", self.PROJECT)
        self.write("tests/Platform.Shared/Stays.cs", "public class Stays;\n")

    def write(self, relative: str, text: str) -> None:
        path = self.root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(text.encode("utf-8"))

    def cut(self, **files: str) -> tuple[dict[str, str], list[str]]:
        for name, text in files.items():
            self.write(f"tests/Platform.Shared/{name}.cs", text)
        updated, deleted = remove_service.without_service(self.root, Names("Yankee"), self.GONE, {})
        return updated, [Path(path).stem for path in deleted]

    def test_the_project_loses_each_item_of_the_services_and_a_group_left_empty(self):
        updated, _ = self.cut()

        self.assertEqual(
            updated,
            {"tests/Platform.Shared/Platform.Shared.csproj": (
                '<Project Sdk="Microsoft.NET.Sdk">\n\n'
                '  <ItemGroup>\n'
                '    <ProjectReference Include="..\\Catalog.TestSupport\\Catalog.TestSupport.csproj" />\n'
                '    <ProjectReference Include="..\\*.TestSupport\\*.TestSupport.csproj" />\n'
                '  </ItemGroup>\n\n'
                '</Project>\n')})

    def test_a_file_that_uses_the_service_goes_with_every_file_that_uses_its_types(self):
        _, deleted = self.cut(
            Direct="using Yankee.Domain;\ninternal sealed class World;\n",
            Second="internal sealed class Journey { World world; }\n",
            Third="internal sealed class Walk { Journey journey; }\n")

        self.assertEqual(deleted, ["Direct", "Second", "Third"])

    def test_a_partial_type_kept_elsewhere_takes_nothing_with_it(self):
        _, deleted = self.cut(
            World="public partial class World { partial void Add(); }\n",
            WorldYankee="using Yankee.Domain;\npublic partial class World { partial void Add() { } }\n",
            Reads="public class Reads { World world; }\n")

        self.assertEqual(deleted, ["WorldYankee"])

    def test_a_name_in_a_comment_a_literal_or_another_assemblys_namespace_is_not_a_use(self):
        _, deleted = self.cut(
            Comment="// Yankee.Domain says why\n/* Yankee.Domain */\npublic class A;\n",
            Literal='public class B { string x = "Yankee.Domain"; string y = @"c:\\"; string z = "Yankee.Domain"; }\n',
            Contract="using Common.Contracts.Yankee.Domain;\nusing Bff::Yankee.Domain;\npublic class C;\n",
            Longer="using Yankee.DomainModel;\nusing MyYankee.Domain;\npublic class D;\n")

        self.assertEqual(deleted, [])

    def test_a_nested_types_name_is_not_followed(self):
        _, deleted = self.cut(
            Direct="using Yankee.Domain;\npublic class Direct\n{\n    private sealed record Line;\n}\n",
            Other="public class Other { int Line; }\n")

        self.assertEqual(deleted, ["Direct"])

    def test_the_marker_names_a_file_that_needs_the_service_only_at_run_time(self):
        marked = "// Removed with: {}\npublic class {};\n"
        _, deleted = self.cut(
            Walk=marked.format("Xray, Yankee", "Walk"),
            Neighbour=marked.format("Xray, YankeeTwo", "Neighbour"))

        self.assertEqual(deleted, ["Walk"])

    def test_another_services_suite_loses_the_file_marked_for_this_one_and_no_other(self):
        self.write("tests/Catalog.Api.Tests/Catalog.Api.Tests.csproj", "<Project />\n")
        self.write("tests/Catalog.Api.Tests/Hears.cs", "// Removed with: Yankee\npublic class Hears;\n")
        self.write("tests/Catalog.Api.Tests/Own.cs", "public class Own;\n")

        self.assertEqual(self.cut(), ({"tests/Platform.Shared/Platform.Shared.csproj": mock.ANY}, ["Hears"]))

    def test_a_suite_nothing_would_be_left_of_is_refused(self):
        self.write("tests/Platform.Shared/Stays.cs", "using Yankee.Domain;\npublic class Stays;\n")

        with self.assertRaisesRegex(ScaffoldError, "tests/Platform.Shared: every file needs Yankee"):
            self.cut()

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

    def test_an_allow_list_entry_for_a_deleted_shared_file_goes_with_it(self):
        self.write(
            f"{remove_service.SCAN_ALLOW_LIST}/tests.txt",
            "tests/P/A.cs | r | 1 | x\ntests/P/B.cs | r | 1 | y\n")

        found = remove_service.without_allowed_entries(self.root, Names("Yankee"), ["tests/P/A.cs"])

        self.assertEqual(found, {f"{remove_service.SCAN_ALLOW_LIST}/tests.txt": "tests/P/B.cs | r | 1 | y\n"})

    def test_an_entry_under_the_heading_for_a_file_that_stays_is_kept(self):
        kept = "deploy/shared.yml | r | 1 | x"
        self.write("deploy/shared.yml", "a: b\n")
        self.write(
            f"{remove_service.SCAN_ALLOW_LIST}/deploy.txt",
            "# --- Yankee, rendered by tools/new-service ---\n#\n\n"
            f"deploy/compose/services/yankee.yml | r | 1 | y\n{kept}\n")

        found = remove_service.without_allowed_entries(self.root, Names("Yankee"))

        self.assertEqual(found, {f"{remove_service.SCAN_ALLOW_LIST}/deploy.txt": f"{kept}\n"})


class KeptProtoTests(unittest.TestCase):
    """A .proto of a removed service that a remaining project compiles moves beside the contracts (ADR-443)."""

    OWNED = "src/Services/Yankee/Yankee.Api/Protos/orders.proto"
    MOVED = f"{kept_protos.KEPT}/Yankee/orders.proto"

    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.write(self.OWNED, 'syntax = "proto3";\n')
        self.write("src/Services/Yankee/Yankee.Api/Protos/own.proto", 'syntax = "proto3";\n')
        self.write(
            "src/Services/Yankee/Yankee.Api/Yankee.Api.csproj",
            '<Protobuf Include="Protos\\orders.proto" /><Protobuf Include="Protos\\own.proto" />\n')
        self.link(
            "src/Services/Zulu/Zulu.Worker/Zulu.Worker.csproj",
            "..\\..\\Yankee\\Yankee.Api\\Protos\\orders.proto")

    def write(self, relative: str, text: str) -> None:
        path = self.root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(text.encode("utf-8"))

    def link(self, project: str, include: str) -> None:
        self.write(project, f'<Protobuf\n  Include="{include}"\n  Link="Protos\\orders.proto" />\n')

    def without(self, name: str):
        return kept_protos.without_owner(self.root, Names(name), [f"src/Services/{name}"])

    def test_the_one_a_remaining_project_links_moves_and_the_link_follows(self):
        moved, updated, unlinked = self.without("Yankee")

        self.assertEqual(moved, {self.OWNED: self.MOVED})
        self.assertEqual(list(updated), ["src/Services/Zulu/Zulu.Worker/Zulu.Worker.csproj"])
        self.assertIn(
            'Include="..\\..\\..\\BuildingBlocks\\Common.Contracts\\Protos\\Yankee\\orders.proto"\n'
            '  Link="Protos\\orders.proto"',
            next(iter(updated.values())))
        self.assertEqual(unlinked, [])

    def test_an_image_copies_the_new_directory_and_a_comment_stays(self):
        copy = "COPY {0} {0}\n"
        home = "src/Services/Yankee/Yankee.Api/Protos/"
        self.write("src/Services/Zulu/Zulu.Worker/Dockerfile", f"# {home}\n" + copy.format(home))

        _, updated, _ = self.without("Yankee")

        self.assertEqual(
            updated["src/Services/Zulu/Zulu.Worker/Dockerfile"],
            f"# {home}\n" + copy.format(f"{kept_protos.KEPT}/Yankee/"))

    def test_a_kept_one_goes_with_the_last_project_that_links_it(self):
        self.write(self.MOVED, 'syntax = "proto3";\n')
        kept = "..\\..\\..\\BuildingBlocks\\Common.Contracts\\Protos\\Yankee\\orders.proto"
        self.link("src/Services/Zulu/Zulu.Worker/Zulu.Worker.csproj", kept)

        self.assertEqual(self.without("Xray")[2], [])
        self.assertEqual(self.without("Zulu"), ({}, {}, [self.MOVED]))

    def test_a_stale_file_where_one_moves_to_is_replaced_and_not_deleted(self):
        self.write(self.MOVED, "stale\n")

        moved, _, unlinked = self.without("Yankee")

        self.assertEqual((moved, unlinked), ({self.OWNED: self.MOVED}, []))

    def test_every_proto_a_project_of_the_real_tree_links_is_there_after_any_removal(self):
        for name in shared_tests.service_names(REPO_ROOT):
            with self.subTest(removed=name):
                rendered = remove_service.plan(REPO_ROOT, name)
                gone = [path for path in rendered.deleted if (REPO_ROOT / path).is_dir()]
                projects, images = kept_protos.tree_files(REPO_ROOT, gone)
                read = 0
                for relative in [*projects, *images]:
                    text = rendered.updated.get(relative) or (REPO_ROOT / relative).read_text(encoding="utf-8")
                    self.assertNotRegex(text, rf'(?m)^COPY src/Services/{name}/', relative)
                    for link in kept_protos.INCLUDE.finditer(text) if relative.endswith(".csproj") else ():
                        read += 1
                        path = kept_protos.target(relative, link["path"])
                        self.assertFalse(path.startswith(f"src/Services/{name}/"), f"{relative}: {path}")
                        self.assertTrue(path in rendered.updated or (REPO_ROOT / path).is_file(), f"{relative}: {path}")
                self.assertGreater(read, 0, "no link was read")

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

    def test_a_pending_service_is_not_removed_and_holds_the_combined_case_back(self):
        pending = mock.patch.object(cases, "PENDING", frozenset({"Zulu"}))
        with tempfile.TemporaryDirectory() as directory, pending:
            for name in ("Catalog", "Yankee", "Zulu"):
                (Path(directory) / "src" / "Services" / name).mkdir(parents=True)

            self.assertEqual([case["removes"] for case in cases.cases(Path(directory))], ["Catalog", "Yankee"])

    def test_a_service_added_later_is_in_both_kinds_of_case_with_no_edit(self):
        with tempfile.TemporaryDirectory() as directory:
            for name in ("Catalog", "Yankee", "Zulu"):
                (Path(directory) / "src" / "Services" / name).mkdir(parents=True)

            removed = [case["removes"] for case in cases.cases(Path(directory))]
            self.assertEqual(removed, ["Catalog", "Yankee", "Zulu", "--all"])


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


class ScanTests(unittest.TestCase):
    """§15.1's scan is as green after a removal as before it."""

    def test_no_entry_is_left_for_a_literal_that_went_and_none_goes_whose_literal_stands(self):
        gate = load_scan_gate(REPO_ROOT)
        rules = {rule.id for rule in gate.RULES}
        for name in shared_tests.service_names(REPO_ROOT):
            with self.subTest(removed=name), tempfile.TemporaryDirectory() as directory:
                rendered = remove_service.plan(REPO_ROOT, name)
                doomed = tuple(f"{path}/" for path in rendered.deleted)
                for source in (REPO_ROOT / SCAN_ALLOW_LIST).glob("*.txt"):
                    text = rendered.updated.get(f"{SCAN_ALLOW_LIST}/{source.name}", source.read_text(encoding="utf-8"))
                    (Path(directory) / source.name).write_text(text, encoding="utf-8", newline="")
                entries, problems = gate.read_allowed(Path(directory), rules)
                self.assertEqual(problems, [])
                accepted = {entry.key() for entry in entries}
                before, _ = gate.read_allowed(REPO_ROOT / SCAN_ALLOW_LIST, rules)

                standing = set()
                for relative in {entry.path for entry in [*before, *entries]} | set(rendered.updated):
                    if relative in rendered.deleted or relative.startswith(doomed):
                        continue
                    text = rendered.updated.get(relative)
                    if text is None:
                        text = (REPO_ROOT / relative).read_text(encoding="utf-8")
                    if not relative.startswith(SCAN_ALLOW_LIST):
                        standing |= {finding.key() for finding in gate.scan_text(relative, text, gate.RULES)}

                self.assertEqual(accepted, standing)


class ChartReaderTests(unittest.TestCase):
    """A build fails on an item that copies a file which is gone, so a chart's readers go with the chart."""

    READ = re.compile(r'Include="[.\\]+deploy\\helm\\(?P<chart>[\w-]+)\\')

    def test_no_project_that_stays_includes_a_file_of_a_chart_that_went(self):
        projects = [path for path in (REPO_ROOT / "tests").glob("*/*.csproj") if self.READ.search(path.read_text("utf-8"))]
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


class CommandLineTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls._directory = tempfile.TemporaryDirectory()
        cls.base = template_root(Path(cls._directory.name) / "base")
        render_into(cls.base, PROBE, SHAPES["api"])

    @classmethod
    def tearDownClass(cls):
        cls._directory.cleanup()

    def run_main(self, *argv: str) -> tuple[int, str, str]:
        out, err = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = remove_service.main(list(argv))
        return code, out.getvalue(), err.getvalue()

    def copy(self) -> Path:
        root = Path(tempfile.mkdtemp(dir=self._directory.name)) / "root"
        shutil.copytree(self.base, root)
        self.addCleanup(shutil.rmtree, root.parent, ignore_errors=True)
        return root

    def test_a_dry_run_names_the_removal_and_changes_nothing(self):
        root = self.copy()
        before = manifest(root)

        code, out, _ = self.run_main(PROBE, "--dry-run", "--repo-root", str(root))

        self.assertEqual(code, 0)
        self.assertIn(f"would delete", out)
        self.assertIn(f"src/Services/{PROBE}", out)
        self.assertEqual(manifest(root), before)

    def test_a_run_removes_the_service_and_says_nothing_else_names_it(self):
        root = self.copy()
        # The count's subject, planted: the scaffold leaves no bytecode, so nothing else here is not UTF-8.
        (root / "unsearched.bin").write_bytes(b"\xff\xfe")

        code, out, err = self.run_main(PROBE, "--repo-root", str(root))

        self.assertEqual((code, err), (0, ""))
        self.assertFalse((root / "src" / "Services" / PROBE).exists())
        self.assertIn(f"Nothing else names {PROBE}", out)
        self.assertRegex(out, r"Not searched, so the list is not complete: \d+ not UTF-8")

    def test_all_is_every_service_removed_one_after_another(self):
        one_by_one, together = self.copy(), self.copy()
        for name in shared_tests.service_names(one_by_one):
            self.assertEqual(self.run_main(name, "--repo-root", str(one_by_one))[0], 0)
        before = manifest(together)

        code, planned, _ = self.run_main("--all", "--dry-run", "--repo-root", str(together))
        self.assertEqual((code, manifest(together)), (0, before))
        code, out, err = self.run_main("--all", "--repo-root", str(together))

        self.assertEqual((code, err), (0, ""))
        self.assertEqual(manifest(together), manifest(one_by_one))
        self.assertEqual(shared_tests.service_names(together), [])
        for name in ("Catalog", PROBE):
            self.assertIn(f"{name}: would delete", planned)
            self.assertIn(f"{name}: deleted", out)

    def test_all_changes_nothing_where_a_later_service_is_refused(self):
        root = self.copy()
        index = root / "deploy/compose/docker-compose.yml"
        line = f"services/{PROBE.lower()}.yml"
        text = index.read_text(encoding="utf-8")
        self.assertEqual(text.count(line), 1)
        index.write_text(text.replace(line, "services/other.yml"), encoding="utf-8")
        before = manifest(root)

        code, out, err = self.run_main("--all", "--repo-root", str(root))

        self.assertEqual((code, out), (1, ""))
        self.assertIn(PROBE.lower(), err.lower())
        self.assertEqual(manifest(root), before)

    def test_all_changes_nothing_where_a_file_cannot_be_read(self):
        root = self.copy()
        (root / "locked.txt").write_text("held by another program", encoding="utf-8")
        before = manifest(root)
        copytree = shutil.copytree

        def refusing(source, target, **options):
            if Path(source).name == "locked.txt":
                raise PermissionError(13, "in use", source)
            return shutil.copy2(source, target, **options)

        def outermost(*paths, **options):
            # copytree hands its own calls the function by position.
            return copytree(*paths, **options, **({"copy_function": refusing} if len(paths) == 2 else {}))

        with mock.patch.object(shutil, "copytree", outermost):
            code, out, err = self.run_main("--all", "--repo-root", str(root))

        self.assertEqual((code, out), (1, ""))
        self.assertRegex(err, r"^remove_service\.py: could not read locked\.txt; .*\n$")
        self.assertEqual(manifest(root), before)

    def test_all_in_a_tree_with_no_service_is_refused(self):
        with tempfile.TemporaryDirectory() as directory:
            code, _, err = self.run_main("--all", "--repo-root", directory)

        self.assertEqual(code, 1)
        self.assertIn("holds no service to remove", err)

    def test_a_name_and_all_are_one_or_the_other(self):
        for argv in ([], [PROBE, "--all"]):
            with self.subTest(argv=argv), self.assertRaises(SystemExit) as refused:
                self.run_main(*argv, "--repo-root", str(self.base))
            self.assertEqual(refused.exception.code, 2)

    def test_a_refusal_is_one_line_on_stderr_and_exit_one(self):
        code, out, err = self.run_main("Xray", "--repo-root", str(self.base))

        self.assertEqual((code, out), (1, ""))
        self.assertRegex(err, r"^remove_service\.py: src/Services/Xray does not exist; .*\n$")


if __name__ == "__main__":
    unittest.main()
