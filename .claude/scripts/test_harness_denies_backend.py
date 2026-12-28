"""`/validate-blueprint`'s and `/review-branch`'s `disallowed-tools`, held against this repository's tracked tree.

`test_harness_denies.py` is the payload's and holds settings.json's deny list and the no-symbolic-link case; this class
is local because both commands and every tree and root file it enumerates are this repository's.
"""

import re
import subprocess
import unittest

from review_helpers import (
    SCRIPTS,
    COMMANDS,
    GIT,
    setUpModule,
)


class CommandsEnforceTheEditingBoundariesTheyState(unittest.TestCase):
    """A command that promises not to edit a tree is denied it in frontmatter.

    `docs/commands/validate-blueprint.md` and `docs/commands/review-branch.md` argue the boundary. The list is a
    deny-list, so a tree added later is editable until added; these cases' subject is what the list is looking at.
    """

    # The one tree each command's job is, exempt because denying it would break
    # the command rather than bound it. `.claude` is not exempt: settings.json
    # denies nothing under it, so each command's own frontmatter is its only
    # deny there, on that tree, which leaves the worktree root writable.
    SUBJECTS = {
        "validate-blueprint.md": {"docs"},
        "review-branch.md": set(),
    }
    GLOBALLY_DENIED = frozenset()

    @classmethod
    def tracked_trees(cls):
        """Every top-level directory git actually tracks.

        Read from git rather than listed here, because a list in this file is
        the same copy that rots one directory over.
        """
        out = subprocess.run(
            [GIT, "ls-files"],
            cwd=str(SCRIPTS.parent.parent),
            capture_output=True,
            text=True,
            encoding="utf-8",
        )
        if out.returncode != 0:
            raise AssertionError(f"git ls-files failed: {out.stderr}")
        return {
            line.split("/")[0] for line in out.stdout.splitlines() if "/" in line
        }

    @staticmethod
    def disallowed(name):
        text = (COMMANDS / name).read_text(encoding="utf-8")
        found = re.findall(r"^disallowed-tools:\s*(.+)$", text, re.MULTILINE)
        if len(found) != 1:
            raise AssertionError(
                f"expected exactly one disallowed-tools line in {name}, "
                f"found {len(found)}"
            )
        return [entry.strip() for entry in found[0].split(",")]

    def test_the_tree_listing_is_not_vacuous(self):
        # The positive control, and it carries every case below: a listing that
        # silently came back empty would satisfy all of them.
        trees = self.tracked_trees()
        self.assertGreater(len(trees), 4)
        for expected in ("src", "tests", "docs", ".github"):
            self.assertIn(expected, trees)

    def test_every_tracked_tree_is_denied_in_both_spellings(self):
        # Every tree that exists rather than a listed few, so adding one is a
        # red build rather than a quiet widening.
        for name, subject in self.SUBJECTS.items():
            rules = self.disallowed(name)
            for tree in self.tracked_trees() - subject - self.GLOBALLY_DENIED:
                for prefix in ("", "./"):
                    with self.subTest(command=name, tree=tree, prefix=prefix):
                        self.assertIn(f"Edit({prefix}{tree}/**)", rules)

    def test_each_commands_own_subject_stays_editable(self):
        # The other side. A control that over-reaches breaks the flow it was
        # meant to protect — `/validate-blueprint` exists to amend chapters, so
        # denying `docs/**` would leave it able to find drift and not fix it.
        for name, subject in self.SUBJECTS.items():
            rules = self.disallowed(name)
            for tree in subject:
                for prefix in ("", "./"):
                    with self.subTest(command=name, tree=tree, prefix=prefix):
                        self.assertNotIn(f"Edit({prefix}{tree}/**)", rules)

    def test_the_rules_are_edit_and_never_write(self):
        # File permissions are checked against `Edit(path)` and `Read(path)`
        # only, so a `Write(path)` entry is accepted and never consulted — a
        # control that reads as present and matches nothing.
        for name in self.SUBJECTS:
            for rule in self.disallowed(name):
                with self.subTest(command=name, rule=rule):
                    self.assertFalse(
                        rule.startswith("Write("),
                        "a Write(path) rule is never consulted; use Edit(path)",
                    )

    @classmethod
    def tracked_root_files(cls):
        """Every tracked file at the repository root, read from git."""
        out = subprocess.run(
            [GIT, "ls-files"],
            cwd=str(SCRIPTS.parent.parent),
            capture_output=True,
            text=True,
            encoding="utf-8",
        )
        if out.returncode != 0:
            raise AssertionError(f"git ls-files failed: {out.stderr}")
        return {line for line in out.stdout.splitlines() if line and "/" not in line}

    def test_the_root_file_listing_is_not_vacuous(self):
        # The positive control for the case below.
        files = self.tracked_root_files()
        self.assertGreater(len(files), 4)
        for expected in ("CLAUDE.md", "Platform.slnx", "global.json"):
            self.assertIn(expected, files)

    def test_every_tracked_root_file_is_denied_in_both_spellings(self):
        # Denying directories leaves every root file writable, and `CLAUDE.md`,
        # `global.json`, `Directory.Build.props` and `Platform.slnx` all sit at
        # the root — a tree-only deny is a boundary with a hole exactly where
        # this repository keeps its build inputs.
        for name in self.SUBJECTS:
            rules = self.disallowed(name)
            for path in self.tracked_root_files():
                for prefix in ("", "./"):
                    with self.subTest(command=name, path=path, prefix=prefix):
                        self.assertIn(f"Edit({prefix}{path})", rules)

    # Every name MSBuild reads without being asked. Finite and documented,
    # unlike git's refspec grammar — which is what makes an enumeration the
    # right shape here and the wrong one there.
    AUTO_IMPORTED = (
        "Directory.Build.props",
        "Directory.Build.targets",
        "Directory.Build.rsp",
        "Directory.Packages.props",
        "Directory.Solution.props",
        "Directory.Solution.targets",
        "MSBuild.rsp",
        "nuget.config",
        "NuGet.config",
        "NuGet.Config",
        "global.json",
    )

    def test_the_msbuild_auto_import_surface_is_denied(self):
        # `tracked_root_files` reads `git ls-files`, so the dangerous file is one that does not exist yet. MSBuild
        # imports `Directory.Build.targets` into every build beneath it, so an `Exec` in a new root `.targets` is host
        # code execution that `dotnet build` reports as success.
        for name in self.SUBJECTS:
            rules = self.disallowed(name)
            for target in self.AUTO_IMPORTED:
                with self.subTest(command=name, target=target):
                    self.assertIn(f"Edit({target})", rules)
                    self.assertIn(f"Edit(./{target})", rules)

    def test_the_auto_imported_names_are_not_all_tracked(self):
        # The positive control for the case above: at least one auto-imported
        # name is absent from the repository, so a test built on `git ls-files`
        # cannot reach it. If every name here became tracked this assertion
        # fails, which is the signal to re-derive the list rather than to
        # delete this test.
        tracked = self.tracked_root_files()
        absent = [n for n in self.AUTO_IMPORTED if n not in tracked]
        self.assertIn("Directory.Build.targets", absent)

    # A `dotnet` grant in any spelling: a subcommand, the bare prefix, a wildcard, `.exe`, any case or an env prefix.
    DOTNET_GRANT = re.compile(r"(?:\w+=\S*\s+)*dotnet(?:\.exe)?(?:[\s*:]|$)", re.IGNORECASE)

    def test_no_command_grants_a_free_form_dotnet(self):
        # `dotnet test:*` admits an arbitrary project and `/p:CustomBeforeMicrosoftCommonTargets=<file>`, which imports
        # whatever it points at, `suggestions.md` included. The executor is `dotnet-test.sh`, whose one variable is one
        # word out of two. Asserted over every command, because a withdrawal naming two files leaves a third.
        for path in sorted(COMMANDS.glob("*.md")):
            text = path.read_text(encoding="utf-8")
            granted = re.findall(r"^allowed-tools:\s*(.+)$", text, re.MULTILINE)
            for line in granted:
                for grant in re.findall(r"Bash\(([^)]*)\)", line):
                    with self.subTest(command=path.name, grant=grant):
                        self.assertIsNone(self.DOTNET_GRANT.match(grant))

    def test_a_dotnet_grant_is_seen_in_every_spelling(self):
        for grant in (
            "dotnet:*",
            "dotnet*",
            "dotnet",
            "dotnet test",
            "dotnet test:*",
            "dotnet.exe test:*",
            "DOTNET:*",
            "DOTNET_CLI_HOME=x dotnet test"
        ):
            with self.subTest(grant=grant):
                self.assertIsNotNone(self.DOTNET_GRANT.match(grant))
        self.assertIsNone(self.DOTNET_GRANT.match("bash .claude/scripts/dotnet-test.sh:*"))

    def test_the_test_runner_helper_takes_no_free_parameter(self):
        # The helper leaves nothing to steer: the solution, the filter and the
        # flags are literals set by a fixed case, and the one argument is matched
        # against that case rather than passed on. After the case, `$mode`
        # reaches only the timings recorder's `--mode`.
        source = (SCRIPTS / "dotnet-test.sh").read_text(encoding="utf-8")
        code = [line.strip() for line in source.splitlines() if not line.lstrip().startswith("#")]
        self.assertIn("all) args=(Platform.slnx) ;;", code)
        self.assertIn('fast) args=(Platform.slnx --filter "Category!=Integration") ;;', code)
        # The one `dotnet` line whole, and a positional parameter in any spelling read only by the
        # mode assignment: a word added to either is a parameter however it is spelled.
        self.assertEqual(
            ['dotnet test "${args[@]}" || code=$?'],
            [line for line in code if re.search(r"\bdotnet\s", line)])
        positional = re.compile(r"\$(?:\{[#!]?)?[0-9@*]|\bshift\b|\bset --|BASH_ARGV")
        self.assertEqual(['mode="${1:-all}"'], [line for line in code if positional.search(line)])
        self.assertNotIn("$mode\"", source.replace('"$mode" in', "").replace('--mode "$mode"', ""))

    def test_the_timings_record_runs_on_pick_python_s_choice(self):
        # The interpreter is pick-python.sh's, the one rule every launcher takes; with none the record is
        # skipped rather than run on a name that may be the Store alias, and the exit is still the run's.
        source = (SCRIPTS / "dotnet-test.sh").read_text(encoding="utf-8")
        code = [line.strip() for line in source.splitlines() if not line.lstrip().startswith("#")]
        self.assertIn('. "$root/.claude/scripts/pick-python.sh"', code)
        guard = code.index("if pick_python; then")
        self.assertTrue(code[guard + 1].startswith("$python -I .claude/scripts/harness_timings.py record "))
        self.assertEqual([], [line for line in code if re.search(r"^py |python3|python=", line)])
        self.assertEqual('exit "$code"', code[-1])

    # What `/validate-blueprint` actually audits, from its own opening lines.
    AUDITED_BY_VALIDATE_BLUEPRINT = {
        "backend-architecture",
        "roadmap.md",
        "testing.md",
    }

    def test_validate_blueprint_may_only_edit_what_it_audits(self):
        # `docs/` is exempt as a tree and the command audits three paths inside it, so the rest is denied entry by
        # entry. The entries are read from git, so a new file under `docs/` fails this until someone decides its side.
        out = subprocess.run(
            [GIT, "ls-files", "docs/"],
            cwd=str(SCRIPTS.parent.parent),
            capture_output=True,
            text=True,
            encoding="utf-8",
        )
        if out.returncode != 0:
            raise AssertionError(f"git ls-files failed: {out.stderr}")

        entries = {
            line.split("/")[1] for line in out.stdout.splitlines()
            if line.startswith("docs/") and len(line.split("/")) > 1
        }
        self.assertTrue(entries, "found no entries under docs/")
        self.assertTrue(
            self.AUDITED_BY_VALIDATE_BLUEPRINT <= entries,
            "the audited set names something docs/ does not hold: "
            f"{self.AUDITED_BY_VALIDATE_BLUEPRINT - entries}")

        rules = self.disallowed("validate-blueprint.md")
        for entry in sorted(entries - self.AUDITED_BY_VALIDATE_BLUEPRINT):
            with self.subTest(entry=entry):
                suffix = "/**" if "." not in entry else ""
                for prefix in ("", "./"):
                    self.assertIn(f"Edit({prefix}docs/{entry}{suffix})", rules)

    def test_gits_own_control_directory_is_denied(self):
        # `.git` is absent from `git ls-files`, so the coverage test cannot
        # reach it. With an unrestricted `Edit` a command could write
        # `.git/config`, set `diff.external`, and get host execution out of its
        # own approved `git diff`. Denied as a tree and as a file, because in a
        # worktree `.git` is a file pointing at the real directory.
        for name in self.SUBJECTS:
            rules = self.disallowed(name)
            for target in (".git/**", "./.git/**", ".git", "./.git"):
                with self.subTest(command=name, target=target):
                    self.assertIn(f"Edit({target})", rules)

    def test_the_git_directory_is_not_tracked(self):
        # The positive control, and the reason the case above cannot be folded
        # into the tracked-file test: `git ls-files` never reports `.git`, so
        # an inventory read from it is blind here by construction.
        self.assertNotIn(".git", self.tracked_root_files())
        self.assertNotIn(".git", self.tracked_trees())

    def test_the_one_legitimate_output_stays_writable(self):
        # The reason the root is enumerated rather than denied wholesale:
        # `suggestions.md` is `/review-branch`'s only output and is untracked,
        # so denying every tracked root file leaves it alone where a blanket
        # `Edit(**)` would take the command's own deliverable with it.
        self.assertNotIn("suggestions.md", self.tracked_root_files())
        for name in self.SUBJECTS:
            for rule in self.disallowed(name):
                with self.subTest(command=name, rule=rule):
                    self.assertNotIn("suggestions.md", rule)
                    self.assertNotEqual("Edit(**)", rule)
                    self.assertNotEqual("Edit(./**)", rule)
                    self.assertNotEqual("Edit(/*)", rule)


if __name__ == "__main__":
    unittest.main()
