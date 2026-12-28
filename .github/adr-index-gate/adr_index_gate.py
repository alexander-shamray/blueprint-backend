#!/usr/bin/env python3
"""Fail the build on an Appendix A index that is not one row per ADR file, in number order.

The subject is adr/ and the table indexing it; the README owns the claim and why the file merges by union.
"""

from __future__ import annotations

import argparse
import re
import subprocess
import sys
from collections import Counter
from pathlib import Path

GATE_DIR = Path(__file__).resolve().parent
REPO_ROOT = GATE_DIR.parents[1]

APPENDIX = "docs/backend-architecture/appendix-a-adrs.md"
ADR_DIR = "docs/backend-architecture/adr"

FILE_NAME = re.compile(r"^ADR-(\d{3})-.+\.md$")
HEADING = re.compile(r"^# ADR-(\d{3}) — (.+)$")
TABLE_HEADER = ("| | |", "|---|---|")


def row(number: str, title: str, name: str) -> str:
    return f"| **ADR-{number}** | [{title}](adr/{name}) |"


def expected_rows(root: Path) -> tuple[list[str], list[str]]:
    """The rows the files call for, in number order, and what stops a file from having one."""
    problems: list[str] = []
    found: list[tuple[str, str]] = []
    by_number: dict[str, list[str]] = {}
    directory = root / ADR_DIR
    for path in sorted(directory.iterdir()) if directory.is_dir() else []:
        name = path.name
        match = FILE_NAME.match(name)
        if not match:
            problems.append(f"adr/{name}: not named ADR-NNN-<slug>.md")
            continue
        number = match.group(1)
        lines = path.read_text(encoding="utf-8").splitlines()
        heading = HEADING.match(lines[0]) if lines else None
        if not heading or heading.group(1) != number:
            problems.append(f"adr/{name}: its first line is not '# ADR-{number} — <title>'")
            continue
        by_number.setdefault(number, []).append(name)
        found.append((number, row(number, heading.group(2), name)))
    for number, names in sorted(by_number.items()):
        if len(names) > 1:
            problems.append(f"ADR-{number}: {len(names)} files take it, {', '.join(names)}; the branch that"
                            " landed second renumbers its own")
    return [text for _, text in sorted(found)], problems


def table(lines: list[str]) -> tuple[int, int]:
    """The half-open line range of the index's rows, after its two header lines."""
    for index in range(len(lines) - 1):
        if (lines[index], lines[index + 1]) == TABLE_HEADER:
            start = end = index + 2
            while end < len(lines) and lines[end].startswith("|"):
                end += 1
            return start, end
    raise ValueError(f"{APPENDIX}: no index table, the header '{TABLE_HEADER[0]}' over '{TABLE_HEADER[1]}'")


def compare(rows: list[str], wanted: list[str]) -> list[str]:
    problems = [f"{APPENDIX}: no row for {text}" for text in wanted if text not in rows]
    problems += [f"{APPENDIX}: a row no file under adr/ calls for, {text}" for text in rows if text not in wanted]
    problems += [f"{APPENDIX}: {count} copies of {text}" for text, count in Counter(rows).items() if count > 1]
    if not problems and rows != wanted:
        problems.append(f"{APPENDIX}: the rows are not in number order")
    return problems


def merges_by_union(root: Path) -> bool:
    attribute = subprocess.run(
        ["git", "check-attr", "merge", "--", APPENDIX],
        cwd=root,
        capture_output=True,
        check=True).stdout.decode("utf-8")
    return attribute.strip().endswith(": merge: union")


def names_on(root: Path, ref: str) -> set[str]:
    """The file names ref holds under the ADR directory."""
    listing = subprocess.run(
        ["git", "ls-tree", "-z", "--name-only", ref, "--", f"{ADR_DIR}/"],
        cwd=root,
        capture_output=True,
        check=True).stdout
    return {entry.decode("utf-8").rsplit("/", 1)[-1] for entry in listing.split(b"\0")}


def names_forked_from(root: Path, ref: str) -> set[str]:
    """The names the merge base with ref holds, or none where the two share no history this clone has."""
    base = subprocess.run(["git", "merge-base", "HEAD", ref], cwd=root, capture_output=True)
    return names_on(root, base.stdout.decode("ascii").strip()) if base.returncode == 0 else set()


def taken_on(root: Path, ref: str) -> list[str]:
    """Each ADR file here whose number a different file already holds on ref, but for one this branch renamed."""
    renamed = {name for name in names_forked_from(root, ref) if not (root / ADR_DIR / name).exists()}
    theirs = {match.group(1): name for name in names_on(root, ref) - renamed if (match := FILE_NAME.match(name))}
    problems = []
    directory = root / ADR_DIR
    for path in sorted(directory.iterdir()) if directory.is_dir() else []:
        match = FILE_NAME.match(path.name)
        if match and theirs.get(match.group(1), path.name) != path.name:
            problems.append(f"adr/{path.name}: {ref} already gives ADR-{match.group(1)} to"
                            f" {theirs[match.group(1)]}; renumber this branch's")
    return problems


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=REPO_ROOT)
    parser.add_argument("--write", action="store_true", help="rewrite the rows from the files, in number order")
    parser.add_argument("--base", help="also refuse a number a different file already holds on this ref")
    args = parser.parse_args(argv)

    wanted, problems = expected_rows(args.root)
    if not wanted and not problems:
        problems.append(f"{ADR_DIR}: no ADR file, so no row was judged")
    if args.base:
        problems += taken_on(args.root, args.base)
    if not merges_by_union(args.root):
        problems.append(f"{APPENDIX}: .gitattributes does not give it merge=union, so two appended rows conflict")

    path = args.root / APPENDIX
    with path.open(encoding="utf-8", newline="") as handle:
        text = handle.read()
    newline = "\r\n" if "\r\n" in text else "\n"
    lines = text.split(newline)
    try:
        start, end = table(lines)
    except ValueError as error:
        problems.append(str(error))
        start = end = 0
    rows = lines[start:end]

    if args.write and not problems:
        lines[start:end] = wanted
        with path.open("w", encoding="utf-8", newline="") as handle:
            handle.write(newline.join(lines))
        print(f"adr-index-gate: wrote {len(wanted)} rows to {APPENDIX}")
        return 0
    if end > start or not problems:
        problems += compare(rows, wanted)
    for problem in problems:
        print(f"adr-index-gate: {problem}", file=sys.stderr)
    if problems:
        if args.write:
            print(
                "adr-index-gate: wrote nothing, since rows written over the problems above would hide them",
                file=sys.stderr)
        return 1
    print(f"adr-index-gate: {len(rows)} rows, one per file under adr/, in number order")
    return 0


if __name__ == "__main__":
    sys.exit(main())
