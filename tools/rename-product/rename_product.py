#!/usr/bin/env python3
"""Rename the product and the package prefix in a fresh clone, and find any old name left (ADR-445).

README.md owns what is renamed, what is allowed to keep the old name, and what is refused.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import subprocess
import sys
from dataclasses import dataclass, field
from pathlib import Path, PurePosixPath

REPO_ROOT = Path(__file__).resolve().parents[2]
MANIFEST = ".harness/manifest.json"

# One word, so that every form is legal: a Helm template, a Java package, a URL scheme, a variable, a host name.
NAME = re.compile(r"[A-Z][A-Za-z0-9]{1,19}")
OLD = (b"commerce", b"blueprint")
# A Java package name holds none of these; the literals are refused with the keywords.
JAVA_RESERVED = frozenset(
    "abstract assert boolean break byte case catch char class const continue default do double else enum extends false "
    "final finally float for goto if implements import instanceof int interface long native new null package private "
    "protected public return short static strictfp super switch synchronized this throw throws transient true try void "
    "volatile while".split())

# Places that keep the old names, whole. A trailing slash is a directory; the harness's own list is added to these.
ALLOWED_PATHS = (
    ".harness/",
    "docs/backend-architecture/adr/",
    "docs/backend-architecture/appendix-a-adrs.md",
    "docs/lessons.md",
    "docs/pr-decision-log.md",
    "docs/superpowers/",
    "tools/quality-sets/reviews.json",
    "tools/quality-sets/sweeps.json",
    "tools/rename-product/",
)

# Forms that keep the old word wherever they stand.
ALLOWED_FORMS = (
    rb"\bADR-\d+-[a-z0-9-]*",  # a record's file name, which does not move
    rb"\bdocs/superpowers/[\w./-]*",
    rb"(?<![A-Za-z0-9])[Ee]-?commerce",
    rb"\b[Bb]lueprint-(?:admin|backend|frontend|harness)\b",  # the repositories
    rb"(?i:validate[-_]?blueprint)",  # the command that audits the specification
)

# "The blueprint" is the specification under docs/backend-architecture/, not the product. Markdown says it freely;
# anywhere else the bare word could be a setting, so it has to stand in one of these forms.
NOT_JOINED = rb"(?![A-Za-z0-9_]|[-./:=@][A-Za-z0-9_{$*])"
PROSE_IN_MARKDOWN = rb"(?<![\w./:=@$<>-])[Bb]lueprint" + NOT_JOINED
PROSE_ELSEWHERE = (
    rb"\b[Tt]he(?:[ \t]|\r?\n[ \t]*(?:#|//+|\*|--)?[ \t]*)[Bb]lueprint" + NOT_JOINED,
    rb"(?<![\w./:=@$<>-])blueprint(?= (?:tree|files)\b)",
    rb"(?m:^BLUEPRINT)(?= = Path\()",
    rb"(?<=/ )BLUEPRINT\b(?!_)",
    rb"(?<=\{)BLUEPRINT(?=\})",
)

# Every use of "blueprint" that is part of the name. All of them follow the package prefix; "commerce" is the product.
PREFIX_FORMS = (
    rb"\bBlueprint(?=\.[A-Z$*`])",  # the package id
    rb"\bBLUEPRINT(?=_[A-Z])",  # the image variables
    rb"\bblueprint(?=://)",  # the mobile app's redirect
    rb"\bblueprint(?=\.local\b)",  # the image registry's default
    rb"\bblueprint(?=[./]phonesignin\b)",  # the Java package and its directory
    rb"(?<=<groupId>)blueprint(?=</groupId>)",
    rb"\bblueprint(?=-cluster\b)",  # the throwaway cluster and its certificate
    rb"(?<=/CN=)blueprint\b",
)
PRODUCT_FORMS = (rb"commerce", rb"Commerce", rb"COMMERCE")


def one_of(name: str, forms: tuple[bytes, ...]) -> bytes:
    return b"(?P<" + name.encode() + b">" + b"|".join(forms) + b")"


def grammar(prose: tuple[bytes, ...]) -> re.Pattern[bytes]:
    """Every use of an old name, sorted by its group: allowed first, so an allowed form is never cut into."""
    return re.compile(b"|".join((
        one_of("allowed", (*ALLOWED_FORMS, *prose)),
        one_of("prefix", PREFIX_FORMS),
        one_of("product", PRODUCT_FORMS),
        b"(?i:" + b"|".join(OLD) + b")",
    )))


MARKDOWN = grammar((PROSE_IN_MARKDOWN,))
ELSEWHERE = grammar(PROSE_ELSEWHERE)


def names_the_old(text: bytes) -> bool:
    """Whether either word is there in any case: most files hold neither, and the grammar is slow to say so."""
    lowered = text.lower()
    return any(word in lowered for word in OLD)


class RenameError(Exception):
    """A refusal. Nothing has been written."""


@dataclass(frozen=True)
class Names:
    product: str
    prefix: str

    def replace(self, match: re.Match[bytes]) -> bytes:
        if match["product"] is None and match["prefix"] is None:
            return match[0]
        name, old = (self.prefix, match["prefix"]) if match["prefix"] else (self.product, match["product"])
        spelt = name.upper() if old.isupper() else name if old[:1].isupper() else name.lower()
        return spelt.encode()


@dataclass
class Plan:
    """Everything the run would change, before any of it is."""

    read: int = 0
    written: dict[str, bytes] = field(default_factory=dict)
    moved: dict[str, str] = field(default_factory=dict)
    left: list[str] = field(default_factory=list)


def git(root: Path, *args: str) -> str:
    done = subprocess.run(["git", "-C", str(root), *args], capture_output=True, encoding="utf-8")
    if done.returncode != 0:
        raise RenameError(f"git {args[0]} failed: {done.stderr.strip()}")
    return done.stdout


def files(root: Path) -> list[str]:
    """Every file of the clone git does not ignore, tracked or not, that is there to read."""
    listed = git(root, "ls-files", "-z", "--cached", "--others", "--exclude-standard").split("\0")
    return sorted({path for path in listed if path and (root / path).is_file()})


def managed(root: Path) -> frozenset[str]:
    """The files the harness owns, where a clone still has it."""
    manifest = root / MANIFEST
    if not manifest.is_file():
        return frozenset()
    return frozenset(json.loads(manifest.read_text(encoding="utf-8"))["files"])


def is_allowed(path: str, owned: frozenset[str]) -> bool:
    return path in owned or any(path == place or place.endswith("/") and path.startswith(place)
                                for place in ALLOWED_PATHS)


def grammar_of(path: str) -> re.Pattern[bytes]:
    return MARKDOWN if PurePosixPath(path).suffix == ".md" else ELSEWHERE


def judged(root: Path) -> list[str]:
    owned = managed(root)
    return [path for path in files(root) if not is_allowed(path, owned)]


def leftovers(path: str, text: bytes) -> list[str]:
    """Each use of an old name in a file's path and text that is neither allowed there nor already gone."""
    uses = [f"{path}: the path" for match in ELSEWHERE.finditer(path.encode()) if not match["allowed"]]
    if not names_the_old(text):
        return uses
    for match in grammar_of(path).finditer(text):
        if not match["allowed"]:
            line = text.count(b"\n", 0, match.start()) + 1
            shown = text.splitlines()[line - 1].strip()[:120].decode("utf-8", "replace")
            uses.append(f"{path}:{line}: {shown}")
    return uses


def plan(root: Path, names: Names) -> Plan:
    """The rename worked out in memory, with whatever it would leave behind."""
    result = Plan()
    for path in judged(root):
        text = (root / path).read_bytes()
        result.read += 1
        renamed = grammar_of(path).sub(names.replace, text) if names_the_old(text) else text
        target = ELSEWHERE.sub(names.replace, path.encode()).decode()
        if renamed != text:
            result.written[path] = renamed
        if target != path:
            if (root / target).exists():
                raise RenameError(f"{path} would become {target}, which is already there")
            result.moved[path] = target
        result.left.extend(leftovers(target, renamed))
    return result


def apply(root: Path, planned: Plan) -> None:
    for path, text in planned.written.items():
        (root / path).write_bytes(text)
    for path, target in planned.moved.items():
        os.renames(root / path, root / target)


def taken(root: Path) -> frozenset[str]:
    """The first word of each project, which a product of that name could not be told from."""
    solution = (root / "Platform.slnx").read_text(encoding="utf-8")
    return frozenset(name.lower() for name in re.findall(r'Path="[^"]*/([A-Za-z0-9]+)[^/"]*\.csproj"', solution))


def checked_name(root: Path, name: str, what: str) -> str:
    if NAME.fullmatch(name) is None:
        raise RenameError(f"{what} '{name}' is not one PascalCase word of 2 to 20 letters and digits")
    if names_the_old(name.encode()):
        raise RenameError(f"{what} '{name}' holds a name this command removes")
    if name.lower() in JAVA_RESERVED:
        raise RenameError(f"{what} '{name}' is a reserved word of Java, and cannot name its package")
    if name.lower() in taken(root):
        raise RenameError(f"{what} '{name}' is already the first word of a project in Platform.slnx")
    return name


def rename(root: Path, product: str, prefix: str, *, dry_run: bool) -> int:
    names = Names(checked_name(root, product, "product"), checked_name(root, prefix, "prefix"))
    if not dry_run and git(root, "status", "--porcelain"):
        raise RenameError("the working tree is not clean: commit first, so that the rename can be read and undone alone")
    planned = plan(root, names)
    if planned.left:
        print_left(planned.left)
        raise RenameError("nothing was written: each use above needs a rule in this file, or another spelling")
    if not planned.written and not planned.moved:
        raise RenameError("no old name was found: this clone has been renamed already")
    if not dry_run:
        apply(root, planned)
    for path, target in planned.moved.items():
        print(f"moved   {path} -> {target}")
    done = "would change" if dry_run else "changed"
    print(f"{done} {len(planned.written)} files and moved {len(planned.moved)}, of {planned.read} read")
    return 0


def print_left(left: list[str]) -> None:
    for use in left:
        print(f"left    {use}")


def check(root: Path) -> int:
    paths = judged(root)
    if not paths:
        raise RenameError("no file was read, so nothing was checked")
    left = [use for path in paths for use in leftovers(path, (root / path).read_bytes())]
    print_left(left)
    print(f"{len(left)} uses of an old name in {len(paths)} files read")
    return 1 if left else 0


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--repo-root", type=Path, default=REPO_ROOT)
    commands = parser.add_subparsers(dest="command", required=True)
    renaming = commands.add_parser("rename", help="rename this clone")
    renaming.add_argument("product", help="the product, one PascalCase word: Acme")
    renaming.add_argument("--prefix", help="the package prefix, one PascalCase word; the product when left out")
    renaming.add_argument("--dry-run", action="store_true", help="work it out, check it, and write nothing")
    commands.add_parser("check", help="fail on an old name left in a renamed clone")
    args = parser.parse_args(argv)
    try:
        if args.command == "check":
            return check(args.repo_root)
        return rename(args.repo_root, args.product, args.prefix or args.product, dry_run=args.dry_run)
    except RenameError as error:
        print(f"refused: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    sys.exit(main())
