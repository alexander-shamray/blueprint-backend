"""The ADR index gate: its refusals over a small repository, the union merge it relies on, then this repository."""

from __future__ import annotations

import contextlib
import io
import os
import subprocess
import tempfile
import unittest
from pathlib import Path

import adr_index_gate as gate

GIT_ENV = {
    **os.environ,
    "GIT_AUTHOR_NAME": "t",
    "GIT_AUTHOR_EMAIL": "t@example.invalid",
    "GIT_COMMITTER_NAME": "t",
    "GIT_COMMITTER_EMAIL": "t@example.invalid"}


def git(root: Path, *args: str) -> subprocess.CompletedProcess[bytes]:
    return subprocess.run(["git", *args], cwd=root, capture_output=True, env=GIT_ENV)


def union_line() -> str:
    """This repository's own attribute line, so the merge test reads what ships rather than a copy."""
    text = (gate.REPO_ROOT / ".gitattributes").read_text(encoding="utf-8")
    return next(line for line in text.splitlines() if line.startswith(gate.APPENDIX))


def appendix(*rows: str) -> str:
    return "\n".join(["# Appendix A", "", *gate.TABLE_HEADER, *rows, "", "---", ""])


def run_gate(root: Path, *args: str) -> tuple[int, str, str]:
    out, err = io.StringIO(), io.StringIO()
    with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
        code = gate.main(["--root", str(root), *args])
    return code, out.getvalue(), err.getvalue()


class ARepository(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        git(self.root, "init", "-q", "-b", "main")
        (self.root / ".gitattributes").write_text(union_line() + "\n", encoding="utf-8")
        (self.root / gate.ADR_DIR).mkdir(parents=True)

    def adr(self, number: str, title: str, slug: str | None = None, heading: str | None = None) -> str:
        name = f"ADR-{number}-{slug or title.lower().replace(' ', '-')}.md"
        text = heading or f"# ADR-{number} — {title}"
        (self.root / gate.ADR_DIR / name).write_text(f"{text}\n\n**Decision.** x\n", encoding="utf-8")
        return gate.row(number, title, name)

    def index(self, *rows: str) -> None:
        (self.root / gate.APPENDIX).write_text(appendix(*rows), encoding="utf-8")

    def commit(self, message: str) -> None:
        git(self.root, "add", "-A")
        self.assertEqual(0, git(self.root, "commit", "-q", "-m", message).returncode)

    def test_one_row_per_file_in_number_order_passes(self) -> None:
        self.index(self.adr("001", "First"), self.adr("002", "Second"))
        code, out, err = run_gate(self.root)
        self.assertEqual((0, ""), (code, err))
        self.assertIn("2 rows", out)

    def test_a_file_with_no_row_is_named(self) -> None:
        first = self.adr("001", "First")
        second = self.adr("002", "Second")
        self.index(first)
        code, _, err = run_gate(self.root)
        self.assertEqual(1, code)
        self.assertIn(f"no row for {second}", err)

    def test_a_row_with_no_file_is_named(self) -> None:
        first = self.adr("001", "First")
        stray = gate.row("002", "Gone", "ADR-002-gone.md")
        self.index(first, stray)
        code, _, err = run_gate(self.root)
        self.assertEqual(1, code)
        self.assertIn(f"a row no file under adr/ calls for, {stray}", err)

    def test_a_title_that_differs_from_the_heading_is_both_missing_and_stray(self) -> None:
        self.adr("001", "First")
        stale = gate.row("001", "Old title", "ADR-001-first.md")
        self.index(stale)
        code, _, err = run_gate(self.root)
        self.assertEqual(1, code)
        self.assertIn(stale, err)

    def test_two_copies_of_one_row_are_refused(self) -> None:
        first = self.adr("001", "First")
        self.index(first, first)
        code, _, err = run_gate(self.root)
        self.assertEqual(1, code)
        self.assertIn(f"2 copies of {first}", err)

    def test_rows_out_of_order_are_refused_and_write_orders_them(self) -> None:
        first, second = self.adr("001", "First"), self.adr("002", "Second")
        self.index(second, first)
        code, _, err = run_gate(self.root)
        self.assertEqual(1, code)
        self.assertIn("not in number order", err)
        self.assertEqual(0, run_gate(self.root, "--write")[0])
        self.assertEqual(appendix(first, second), (self.root / gate.APPENDIX).read_text(encoding="utf-8"))
        self.assertEqual(0, run_gate(self.root)[0])

    def test_write_keeps_a_crlf_file_crlf(self) -> None:
        first, second = self.adr("001", "First"), self.adr("002", "Second")
        (self.root / gate.APPENDIX).write_bytes(appendix(second, first).replace("\n", "\r\n").encode("utf-8"))
        self.assertEqual(0, run_gate(self.root, "--write")[0])
        written = (self.root / gate.APPENDIX).read_bytes().decode("utf-8")
        self.assertEqual(appendix(first, second).replace("\n", "\r\n"), written)

    def test_two_files_with_one_number_are_refused_by_name_and_write_writes_nothing(self) -> None:
        first = self.adr("001", "First")
        self.adr("001", "Other")
        self.index(first)
        before = (self.root / gate.APPENDIX).read_text(encoding="utf-8")
        code, _, err = run_gate(self.root, "--write")
        self.assertEqual(1, code)
        self.assertIn("ADR-001: 2 files take it, ADR-001-first.md, ADR-001-other.md", err)
        self.assertIn("wrote nothing", err)
        self.assertEqual(before, (self.root / gate.APPENDIX).read_text(encoding="utf-8"))

    def test_a_heading_with_another_number_is_refused(self) -> None:
        self.adr("001", "First", heading="# ADR-002 — First")
        self.index()
        code, _, err = run_gate(self.root)
        self.assertEqual(1, code)
        self.assertIn("adr/ADR-001-first.md: its first line is not '# ADR-001 — <title>'", err)

    def test_a_file_not_named_as_an_adr_is_refused(self) -> None:
        (self.root / gate.ADR_DIR / "notes.md").write_text("# Notes\n", encoding="utf-8")
        self.index(self.adr("001", "First"))
        code, _, err = run_gate(self.root)
        self.assertEqual(1, code)
        self.assertIn("adr/notes.md: not named ADR-NNN-<slug>.md", err)

    def test_an_empty_adr_directory_fails_rather_than_passes(self) -> None:
        self.index()
        code, _, err = run_gate(self.root)
        self.assertEqual(1, code)
        self.assertIn("no ADR file", err)

    def test_an_appendix_with_no_table_fails(self) -> None:
        self.adr("001", "First")
        (self.root / gate.APPENDIX).write_text("# Appendix A\n", encoding="utf-8")
        code, _, err = run_gate(self.root)
        self.assertEqual(1, code)
        self.assertIn("no index table", err)

    def test_an_appendix_without_the_union_attribute_is_refused(self) -> None:
        (self.root / ".gitattributes").write_text("", encoding="utf-8")
        self.index(self.adr("001", "First"))
        code, _, err = run_gate(self.root)
        self.assertEqual(1, code)
        self.assertIn("does not give it merge=union", err)

    def test_base_refuses_a_number_another_file_holds_there(self) -> None:
        self.index()
        self.commit("fork")
        git(self.root, "checkout", "-q", "-b", "base")
        self.index(self.adr("001", "First"))
        self.commit("base")
        git(self.root, "checkout", "-q", "main")
        (self.root / gate.ADR_DIR).mkdir(exist_ok=True)
        self.index(self.adr("001", "Mine"))
        code, _, err = run_gate(self.root, "--base", "base")
        self.assertEqual(1, code)
        self.assertIn("adr/ADR-001-mine.md: base already gives ADR-001 to ADR-001-first.md", err)

    def test_base_passes_a_file_this_branch_renamed(self) -> None:
        self.index(self.adr("001", "First"))
        self.commit("base")
        git(self.root, "branch", "base")
        (self.root / gate.ADR_DIR / "ADR-001-first.md").unlink()
        self.index(self.adr("001", "First", slug="the-first"))
        self.assertEqual((0, ""), run_gate(self.root, "--base", "base")[::2])

    def test_base_refuses_a_second_file_under_a_number_both_sides_hold(self) -> None:
        first = self.adr("001", "First")
        self.index(first)
        self.commit("base")
        git(self.root, "branch", "base")
        self.index(first, self.adr("001", "Mine"))
        self.assertIn("adr/ADR-001-mine.md: base already gives ADR-001", run_gate(self.root, "--base", "base")[2])

    def test_base_passes_a_file_it_holds_itself(self) -> None:
        self.index(self.adr("001", "First"))
        self.commit("base")
        self.assertEqual(0, run_gate(self.root, "--base", "HEAD")[0])

    def test_two_branches_appending_a_row_each_rebase_without_conflict(self) -> None:
        first = self.adr("001", "First")
        self.index(first)
        self.commit("base")
        git(self.root, "checkout", "-q", "-b", "two")
        two = self.adr("002", "Two")
        self.index(first, two)
        self.commit("two")
        git(self.root, "checkout", "-q", "-b", "three", "main")
        three = self.adr("003", "Three")
        self.index(first, three)
        self.commit("three")
        rebase = git(self.root, "rebase", "two")
        self.assertEqual(0, rebase.returncode, rebase.stderr.decode("utf-8", "replace"))
        self.assertEqual(appendix(first, two, three), (self.root / gate.APPENDIX).read_text(encoding="utf-8"))
        self.assertEqual(0, run_gate(self.root)[0])


class ThisRepository(unittest.TestCase):
    def test_this_repositorys_index_passes(self) -> None:
        code, out, err = run_gate(gate.REPO_ROOT)
        self.assertEqual((0, ""), (code, err))
        self.assertIn("in number order", out)


if __name__ == "__main__":
    unittest.main()
