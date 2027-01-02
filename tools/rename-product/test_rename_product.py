"""The rename tool's tests, run against the real repository and against small clones of their own.

The subject is what the check looks at: every file git lists, less the list the README gives.
Run: cd tools/rename-product && py -3.14 -m unittest
"""

import contextlib
import io
import re
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path

import rename_product
from rename_product import ALLOWED_PATHS, Names, RenameError

REPO_ROOT = Path(__file__).resolve().parents[2]
README = Path(__file__).with_name("README.md")
NAMES = Names("Acme", "Contoso")

# A renamed clone keeps this suite, and has nothing left to rename.
RENAMED = "<PackageId>Blueprint." not in (REPO_ROOT / "Directory.Build.props").read_text(encoding="utf-8")


def renamed(text: str, path: str = "deploy/x.yml") -> str:
    return rename_product.grammar_of(path).sub(NAMES.replace, text.encode()).decode()


def left(text: str, path: str = "deploy/x.yml") -> list[str]:
    """What the check says of a text once the command has been over it."""
    return rename_product.leftovers(path, renamed(text, path).encode())


@unittest.skipIf(RENAMED, "this clone has been renamed")
class ThisRepositoryTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.plan = rename_product.plan(REPO_ROOT, NAMES)

    def test_the_command_leaves_no_old_name(self) -> None:
        self.assertEqual(self.plan.left, [])

    def test_every_file_git_lists_is_read_or_allowed(self) -> None:
        listed = subprocess.run(
            ["git", "-C", str(REPO_ROOT), "ls-files", "-z"],
            capture_output=True,
            check=True,
            encoding="utf-8",
        ).stdout.split("\0")
        owned = rename_product.managed(REPO_ROOT)
        read = set(rename_product.judged(REPO_ROOT))
        self.assertGreater(len(read), len(owned))
        for path in filter(None, listed):
            if path not in read and (REPO_ROOT / path).is_file():
                with self.subTest(path):
                    self.assertTrue(rename_product.is_allowed(path, owned))

    def test_each_name_the_parts_share_changes_in_every_part(self) -> None:
        for path, new in {
            "Directory.Build.props": "<PackageId>Contoso.$(MSBuildProjectName)</PackageId>",
            ".github/workflows/ci.yml": "artifacts/package/release/Contoso.$project",
            ".github/workflows/compose.yml": "CONTOSO_REGISTRY: ",
            "deploy/compose/docker-compose.yml": "\nname: acme",
            "deploy/compose/services/web-bff.yml": "${CONTOSO_REGISTRY:-contoso.local}/web-bff:${CONTOSO_TAG:-",
            "deploy/compose/keycloak/realm-export.json": '"contoso://auth/callback"',
            "deploy/helm/common/Chart.yaml": "name: acme-common",
            "deploy/keycloak/phone-sign-in/pom.xml": "<groupId>contoso</groupId>",
            "src/BuildingBlocks/Common.Web/ObservabilityExtensions.cs": '"Acme.Requests"',
            # Removed with: Catalog, Inventory, Notifications, Ordering, Payments, Receipts, Shipping
            "tools/cluster/cluster.py": 'REGISTRY = "contoso.local"',
            # /Removed with
        }.items():
            with self.subTest(path):
                self.assertIn(new, self.plan.written[path].decode().replace("\r\n", "\n"))

    def test_a_file_or_a_directory_named_after_the_product_moves(self) -> None:
        self.assertEqual(
            self.plan.moved["deploy/compose/rabbitmq/20-commerce.conf"],
            "deploy/compose/rabbitmq/20-acme.conf")
        java = "deploy/keycloak/phone-sign-in/src/main/java"
        self.assertEqual(
            self.plan.moved[f"{java}/blueprint/phonesignin/Codes.java"],
            f"{java}/contoso/phonesignin/Codes.java")


class AllowedListTests(unittest.TestCase):
    def test_the_readme_lists_the_places_the_check_allows(self) -> None:
        after = README.read_text(encoding="utf-8").split("\n## The places that keep the old name\n")[1]
        section = after.split("\n## ")[0]
        rows = re.findall(r"^\| `([^`]+)` \|", section, re.MULTILINE)
        self.assertEqual(sorted(rows), sorted(ALLOWED_PATHS))

    def test_each_allowed_place_exists(self) -> None:
        for place in ALLOWED_PATHS:
            with self.subTest(place):
                self.assertTrue((REPO_ROOT / place).exists())

    def test_a_directory_allows_what_is_under_it_and_a_file_itself_alone(self) -> None:
        owned = frozenset({".github/closure-gate/README.md"})
        for path, allowed in {
            "docs/superpowers/plans/x.md": True,
            "docs/lessons.md": True,
            "docs/lessons.md.bak": False,
            "docs/superpowers.md": False,
            ".github/closure-gate/README.md": True,
            ".github/closure-gate/other.py": False,
        }.items():
            with self.subTest(path):
                self.assertEqual(rename_product.is_allowed(path, owned), allowed)


class FormTests(unittest.TestCase):
    def test_a_form_takes_the_case_it_had(self) -> None:
        for old, new in {
            'AddMeter("Commerce.Requests")': 'AddMeter("Acme.Requests")',
            '{{ include "commerce.name" . }}': '{{ include "acme.name" . }}',
            "default-roles-commerce": "default-roles-acme",
            "COMMERCE_X": "ACME_X",
            "`Blueprint.Common.Domain`": "`Contoso.Common.Domain`",
            "BLUEPRINT_TAG: main": "CONTOSO_TAG: main",
            "blueprint-cluster": "contoso-cluster",
        }.items():
            with self.subTest(old):
                self.assertEqual(renamed(old), new)

    def test_what_is_not_the_name_stays(self) -> None:
        for path, text in (
            ("docs/x.md", "An e-commerce domain, which the blueprint calls E-commerce."),
            ("docs/x.md", "[a record](adr/ADR-134-compose-names-the-blueprint-registry.md)"),
            ("docs/x.md", "docs/superpowers/specs/2026-09-10-blueprint-storefront-design.md"),
            ("docs/x.md", "https://github.com/alexander-shamray/blueprint-backend/issues/1"),
            ("src/X.cs", "// The rule is the\n    // blueprint's, and blueprint-admin reads it."),
            ("gate.py", 'BLUEPRINT = Path("docs")\nbase = root / BLUEPRINT\nraise X(f"under {BLUEPRINT}")'),
            ("gate.py", "# every file of the blueprint tree, and blueprint files"),
            (".claude/x.py", "validate-blueprint AUDITED_BY_VALIDATE_BLUEPRINT ValidateBlueprintDispatches"),
        ):
            with self.subTest(text):
                self.assertEqual(renamed(text, path), text)
                self.assertEqual(left(text, path), [])

    def test_a_new_use_no_rule_names_is_left_and_fails(self) -> None:
        for path, text in (
            ("deploy/x.yml", "name: blueprint"),
            ("deploy/x.yml", 'user: "blueprint"'),
            ("deploy/x.yml", "host: blueprint-gateway"),
            ("deploy/x.yml", "url: https://blueprint.example.com"),
            ("deploy/x.yml", "BLUEPRINT-X"),
            ("deploy/x.yml", "name: BLUEPRINT"),
            ("deploy/x.env", "BLUEPRINT=main"),
            ("src/X.cs", "class BlueprintOptions"),
            ("src/X.cs", "CoMMerce"),
            ("docs/x.md", "the `myblueprint` queue"),
            ("docs/x.md", "the blueprint_orders table"),
            ("docs/x.md", "blueprint.example.com"),
        ):
            with self.subTest(text):
                self.assertEqual(len(left(text, path)), 1)

    def test_a_leftover_is_named_by_its_line(self) -> None:
        self.assertEqual(left("a\r\nb\r\n  name: blueprint\r\n"), ["deploy/x.yml:3: name: blueprint"])

    def test_a_path_is_judged_as_well(self) -> None:
        self.assertEqual(
            rename_product.leftovers("deploy/blueprint-x/a.txt", b""),
            ["deploy/blueprint-x/a.txt: the path"])


class CloneTests(unittest.TestCase):
    """The command itself, in a small repository."""

    def setUp(self) -> None:
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.git("init", "-q")
        self.write("Platform.slnx", b'<Project Path="src/Services/Catalog/Catalog.Api/Catalog.Api.csproj" />\n')
        self.write("deploy/20-commerce.conf", b"\xef\xbb\xbfname = commerce\r\n")
        self.write("docs/lessons.md", b"commerce\n")
        self.write("logo.png", b"\x89PNG\xff\x00")
        self.commit()

    def git(self, *args: str) -> str:
        return subprocess.run(
            [
                "git",
                "-C",
                str(self.root),
                "-c",
                "user.name=t",
                "-c",
                "user.email=t@example.invalid",
                "-c",
                "core.autocrlf=false",
                *args],
            capture_output=True,
            check=True,
            encoding="utf-8").stdout

    def write(self, path: str, text: bytes) -> None:
        (self.root / path).parent.mkdir(parents=True, exist_ok=True)
        (self.root / path).write_bytes(text)

    def commit(self) -> None:
        self.git("add", "-A")
        self.git("commit", "-q", "-m", "x")

    def run_tool(self, *args: str) -> tuple[int, str]:
        out = io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(out):
            code = rename_product.main(["--repo-root", str(self.root), *args])
        return code, out.getvalue()

    def refused(self, *args: str) -> str:
        before = self.git("status", "--porcelain")
        code, out = self.run_tool(*args)
        self.assertEqual(code, 1, out)
        self.assertEqual(self.git("status", "--porcelain"), before)
        return out

    def test_it_renames_bytes_and_paths_and_the_check_then_passes(self) -> None:
        self.assertEqual(self.run_tool("check")[0], 1)
        code, out = self.run_tool("rename", "Acme")
        self.assertEqual(code, 0, out)
        self.assertFalse((self.root / "deploy/20-commerce.conf").exists())
        self.assertEqual((self.root / "deploy/20-acme.conf").read_bytes(), b"\xef\xbb\xbfname = acme\r\n")
        self.assertEqual((self.root / "docs/lessons.md").read_bytes(), b"commerce\n")
        self.assertEqual(self.run_tool("check")[0], 0)

    def test_the_check_reads_a_file_nobody_has_added_to_git(self) -> None:
        self.run_tool("rename", "Acme")
        self.write("deploy/new.yml", b"name: commerce\n")
        code, out = self.run_tool("check")
        self.assertEqual(code, 1)
        self.assertIn("deploy/new.yml:1: name: commerce", out)

    def test_the_prefix_is_the_product_unless_it_is_given(self) -> None:
        self.write("a.yml", b"x: ${BLUEPRINT_TAG} commerce\n")
        self.commit()
        self.run_tool("rename", "Acme")
        self.assertEqual((self.root / "a.yml").read_bytes(), b"x: ${ACME_TAG} acme\n")
        self.git("reset", "-q", "--hard")
        self.git("clean", "-fdq")
        self.run_tool("rename", "Acme", "--prefix", "Contoso")
        self.assertEqual((self.root / "a.yml").read_bytes(), b"x: ${CONTOSO_TAG} acme\n")

    def test_a_dry_run_writes_nothing(self) -> None:
        code, out = self.run_tool("rename", "Acme", "--dry-run")
        self.assertEqual(code, 0)
        self.assertIn("would change 1 files and moved 1", out)
        self.assertEqual(self.git("status", "--porcelain"), "")

    def test_a_use_no_rule_names_refuses_the_whole_rename(self) -> None:
        self.write("deploy/x.yml", b"name: blueprint\n")
        self.commit()
        self.assertIn("deploy/x.yml:1: name: blueprint", self.refused("rename", "Acme"))

    def test_a_changed_tree_is_refused(self) -> None:
        self.write("deploy/x.yml", b"name: mine\n")
        self.assertIn("not clean", self.refused("rename", "Acme"))

    def test_a_taken_target_is_refused(self) -> None:
        self.write("deploy/20-acme.conf", b"")
        self.commit()
        self.assertIn("already there", self.refused("rename", "Acme"))

    def test_a_second_rename_is_refused(self) -> None:
        self.run_tool("rename", "Acme")
        self.commit()
        self.assertIn("renamed already", self.refused("rename", "Other"))

    def test_a_name_that_cannot_serve_everywhere_is_refused(self) -> None:
        for name in (
            "acme",
            "Acme.Shop",
            "Acme-Shop",
            "A",
            "A" * 21,
            "Ünion",
            "ECommerce",
            "MyBlueprint",
            "Catalog",
            "Native"
        ):
            with self.subTest(name):
                self.assertIn("refused: product", self.refused("rename", name))
                self.assertIn("refused: prefix", self.refused("rename", "Acme", "--prefix", name))

    def test_a_directory_that_is_no_repository_is_refused(self) -> None:
        shutil.rmtree(self.root / ".git", onexc=lambda remove, path, _: (Path(path).chmod(0o700), remove(path)))
        with self.assertRaises(RenameError):
            rename_product.files(self.root / "deploy")


if __name__ == "__main__":
    unittest.main()
