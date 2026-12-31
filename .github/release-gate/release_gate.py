#!/usr/bin/env python3
"""A change's definitions held to the version still running (ADR-440): schema, stored values, message contracts,
`.proto` files and OpenAPI documents, read as text from two revisions. The README beside it owns what this refuses.
Stdlib only, on the licence gate's terms.
"""

from __future__ import annotations

import argparse
import copy
import json
import posixpath
import re
import subprocess
import sys
from collections import Counter
from collections.abc import Callable
from concurrent.futures import ProcessPoolExecutor
from dataclasses import dataclass, field
from functools import lru_cache
from itertools import repeat
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]

SNAPSHOT = re.compile(r"(?:^|/)Migrations/\w+ModelSnapshot\.cs$")
MIGRATION = re.compile(r"(?:^|/)Migrations/\d{14}_\w+(?<!\.Designer)\.cs$")
SHAPES = re.compile(r"(?:^|/)contract-shapes\.json$")
PROTO = re.compile(r"^src/.*\.proto$")
OPENAPI = re.compile(r"^tests/[^/]+/openapi\.json$")
SOURCE = re.compile(r"^src/.*(?<!\.Designer)(?<!Snapshot)\.cs$")
RECORD = ".github/release-gate/exceptions.json"
DESCRIPTORS = "deploy/canary/deployables"
NAMESPACE = re.compile(r"\bCommon\.Contracts\.\w+\.V\d+\b")
CALLED = re.compile(r'(\bMap\w*\(\s*)?"/?(v\d+/[^"{?\s]+)')
VERSIONED = re.compile(r"src/BuildingBlocks/Common\.Contracts/(\w+)/(V\d+)/")
LINKED = re.compile(r'<Protobuf\s[^>]*?\bInclude="([^"]+)"')
DECISION = re.compile(r"^docs/backend-architecture/adr/(ADR-\d+)-[^/]*\.md$")
APPROVAL = re.compile(r"https://github\.com/[\w.-]+/[\w.-]+/(?:issues|pull)/\d+(?:#[\w-]+)?")

# What a refusal tells the reader to do instead, one order to a kind of break (ADR-440, clause 4).
EXPAND = ("roll a version that adds the new shape beside the old and writes both, then one that reads only the new, "
          "then one that drops the old")
WIDEN = "roll a version that reads both shapes first, then this change"
LOOSEN = "roll a version whose writes already satisfy this first, then this change"
VALUE = "roll a version that declares and handles the value and writes it nowhere first, then the one that writes it"
CONTRACT = "publish a new version of the contract in the order ADR-282 gives, and remove this one last"
OPTIONAL = "add the member as optional (§9.2)"
PROTOCOL = "serve the new member beside the old first, move every caller, then remove the old"
ASKED = "take it as optional, or in both shapes, first, move every caller, then this change"
ANSWERED = "roll every caller to a version that reads both answers first, then this change"


class Refused(Exception):
    """An input this cannot read, which is never a pass."""


@dataclass(frozen=True, order=True)
class Break:
    """One thing the running version cannot live beside; `name` is stable, so a record can cite it."""

    kind: str
    owner: str
    what: str
    why: str
    order: str

    @property
    def name(self) -> str:
        return f"{self.kind} {self.owner} {self.what}"


# --- two revisions, read from git -----------------------------------------------------------------------------------


def parsed[T](path: str, parse: Callable[[str], T], text: str) -> T:
    """`parse` over one file, whose failure is a file this cannot read and not a verdict on it."""
    try:
        return parse(text)
    except (Refused, ValueError, IndexError, KeyError, AttributeError, TypeError) as failure:
        raise Refused(f"{path}: {failure}") from failure


class Revision:
    def __init__(self, root: Path, name: str) -> None:
        self.root = root
        tree = git(root, "rev-parse", "--verify", "--end-of-options", f"{name}^{{tree}}").strip()
        self.blobs: dict[str, str] = {}
        for entry in git(root, "ls-tree", "-r", "-z", tree).split("\0"):
            if entry:
                meta, path = entry.split("\t", 1)
                self.blobs[path] = meta.split()[2]

    def paths(self, pattern: re.Pattern[str]) -> list[str]:
        return [path for path in self.blobs if pattern.search(path)]

    def read(self, paths: list[str]) -> dict[str, str]:
        return dict(zip(paths, contents(self.root, [self.blobs[path] for path in paths])))


CACHE: dict[str, str] = {}


def git(root: Path, *arguments: str) -> str:
    done = subprocess.run(["git", "-C", str(root), *arguments], capture_output=True)
    if done.returncode:
        raise Refused(f"git {arguments[0]}: {done.stderr.decode('utf-8', 'replace').strip()}")
    return done.stdout.decode("utf-8")


def contents(root: Path, blobs: list[str]) -> list[str]:
    missing = list(dict.fromkeys(blob for blob in blobs if blob not in CACHE))
    if missing:
        done = subprocess.run(
            ["git", "-C", str(root), "cat-file", "--batch"],
            capture_output=True,
            input="".join(f"{blob}\n" for blob in missing).encode())
        if done.returncode:
            raise Refused(f"git cat-file: {done.stderr.decode('utf-8', 'replace').strip()}")
        at = 0
        for blob in missing:
            end = done.stdout.index(b"\n", at)
            size = int(done.stdout[at:end].split()[2])
            CACHE[blob] = parsed(
                blob,
                lambda _: done.stdout[end + 1:end + 1 + size].decode("utf-8-sig"),
                blob).replace("\r\n", "\n")
            at = end + size + 2
    return [CACHE[blob] for blob in blobs]


def owner_of(path: str) -> str:
    """The service, or the host, a path under `src/` belongs to: a directory's name, so no list holds one."""
    parts = path.split("/")
    return parts[2] if len(parts) > 3 and parts[1] == "Services" else parts[1] if len(parts) > 2 else path


# --- C#, as far as a snapshot and a migration need it ---------------------------------------------------------------


OPEN, CLOSE = "([{", ")]}"


def pieces(source: str, separator: str) -> list[str]:
    """`source` cut at each `separator` outside every bracket and string."""
    found, depth, start, at = [], 0, 0, 0
    while at < len(source):
        char = source[at]
        if char == '"':
            at = string_end(source, at)
            continue
        if char in OPEN:
            depth += 1
        elif char in CLOSE:
            depth -= 1
        elif char == separator and depth == 0:
            found.append(source[start:at].strip())
            start = at + 1
        at += 1
    found.append(source[start:].strip())
    return [piece for piece in found if piece]


def string_end(source: str, at: int) -> int:
    if source.startswith('"""', at):
        return source.index('"""', at + 3) + 3
    verbatim = at > 0 and (source[at - 1] == "@" or source[max(at - 2, 0):at] == "@$")
    at += 1
    while source[at] != '"' or (verbatim and source[at:at + 2] == '""'):
        at += 2 if (source[at] == "\\" and not verbatim) or source[at] == '"' else 1
    return at + 1


def enclosed(source: str, at: int) -> str:
    """What the bracket at `at` holds."""
    depth, start = 0, at
    while at < len(source):
        if source[at] == '"':
            at = string_end(source, at)
            continue
        depth += (source[at] in OPEN) - (source[at] in CLOSE)
        if depth == 0:
            return source[start + 1:at]
        at += 1
    raise Refused("a bracket with no end")


def calls(statement: str) -> list[tuple[str, str]]:
    """`b.Property<int>("A").HasColumnType("int")` as `(Property<int>, "A")` and `(HasColumnType, "int")`."""
    found = []
    for link in pieces(statement, "."):
        opened = link.find("(")
        if opened > 0:
            found.append((link[:opened].strip(), enclosed(link, opened).strip()))
    return found


def texts(arguments: str) -> list[str]:
    """Each argument that is a string, the constants a `+` joins made one."""
    found = []
    for piece in pieces(arguments, ","):
        parts = re.findall(r'"((?:[^"\\]|\\.)*)"', piece)
        if parts and piece.lstrip("$@").startswith('"'):
            found.append("".join(parts))
    return found


# --- the schema a model snapshot holds ------------------------------------------------------------------------------


@dataclass
class Column:
    type: str
    nullable: bool
    filled: bool  # by a default, an identity, a computation or a row version: an insert may leave it out


@dataclass
class Table:
    columns: dict[str, Column] = field(default_factory=dict)
    unique: dict[tuple[str, ...], str] = field(default_factory=dict)
    checks: dict[str, str] = field(default_factory=dict)
    foreign: dict[tuple[str, ...], str] = field(default_factory=dict)  # the table each points at, by its columns


@dataclass
class Entity:
    table: str = ""
    base: str = ""
    names: dict[str, str] = field(default_factory=dict)
    shape: Table = field(default_factory=Table)


REFERENCE = {"string", "byte[]", "object"}


@lru_cache(maxsize=None)
def schema(source: str) -> dict[str, Table]:
    opened = source.find("BuildModel(ModelBuilder modelBuilder)")
    if opened < 0:
        raise Refused("a model snapshot with no BuildModel")
    body = enclosed(source, source.index("{", opened))
    body = re.sub(r"^\s*#pragma[^\n]*", "", body, flags=re.MULTILINE)
    default = re.search(r'\.HasDefaultSchema\("([^"]+)"\)', body)
    entities: dict[str, Entity] = {}
    for statement in pieces(body, ";"):
        if statement.startswith("modelBuilder.Entity("):
            arguments = pieces(enclosed(statement, statement.index("(")), ",")
            name = texts(arguments[0])[0]
            entity(name, statement[statement.index("=>"):], entities, default[1] if default else "dbo", "")
    tables: dict[str, Table] = {}
    for found in entities.values():
        root = found
        while not root.table and root.base in entities:
            root = entities[root.base]
        if not root.table:
            continue
        table = tables.setdefault(root.table, Table())
        for name, column in found.shape.columns.items():
            if root is not found:
                column.nullable = True
            table.columns.setdefault(name, column)
        table.unique.update(found.shape.unique)
        table.checks.update(found.shape.checks)
        for key, principal in found.shape.foreign.items():
            table.foreign[key] = entities[principal].table if principal in entities else principal
    if not tables:
        raise Refused("a model snapshot that maps no table")
    return tables


def entity(
    name: str,
    lambda_: str,
    entities: dict[str, Entity],
    default: str,
    prefix: str,
    into: Entity | None = None
) -> None:
    held = into or entities.setdefault(name, Entity())
    for statement in pieces(enclosed(lambda_, lambda_.index("{")), ";"):
        chain = calls(statement)
        if not chain:
            continue
        verb, arguments = chain[0]
        named = [call for call, _ in chain]
        if verb.startswith("Property<"):
            column(verb[9:-1], arguments, chain, held, prefix)
        elif verb == "ComplexProperty":
            inner = texts(arguments)[0]
            already = set(held.shape.columns)
            nested = arguments[arguments.index("=>"):]
            entity(name, nested, entities, default, f"{prefix}{inner}_", held)
            if not re.match(r"=>\s*\{\s*\w+\.IsRequired\(\)", nested):
                for added in held.shape.columns.keys() - already:
                    held.shape.columns[added].nullable = True
        elif verb in ("OwnsOne", "OwnsMany"):
            owned = f"{name}.{texts(arguments)[1]}"
            entity(owned, arguments[arguments.index("=>"):], entities, default, "")
        elif verb == "ToTable":
            where = [text for piece in pieces(arguments, ",") if "=>" not in piece for text in texts(piece)]
            if where:
                held.table = f"{where[1] if len(where) > 1 else default}.{where[0]}"
            for check in re.finditer(r"\.HasCheckConstraint\(", arguments):
                said = texts(enclosed(arguments, check.end() - 1))
                held.shape.checks[said[0]] = " ".join(said[1].split())
        elif verb == "HasBaseType":
            held.base = texts(arguments)[0]
        elif verb in ("HasKey", "HasAlternateKey"):
            key = tuple(held.names.get(part, part) for part in texts(arguments))
            held.shape.unique[key] = ""
            for part in key:
                if part in held.shape.columns:
                    held.shape.columns[part].nullable = False
        elif verb == "HasIndex" and "IsUnique" in named:
            filtered = next((texts(said)[0] for call, said in chain if call == "HasFilter" and texts(said)), "")
            key = pieces(arguments, ",")
            parts = texts(arguments) if not key[0].startswith("new") else texts(enclosed(key[0], key[0].index("{")))
            held.shape.unique[tuple(held.names.get(part, part) for part in parts)] = filtered
        elif "HasForeignKey" in named:
            said = texts(next(said for call, said in chain if call == "HasForeignKey"))
            principal = texts(arguments)[0] if texts(arguments) else name.rpartition(".")[0]
            held.shape.foreign[tuple(held.names.get(part, part) for part in said if part in held.names)] = principal


def column(clr: str, arguments: str, chain: list[tuple[str, str]], held: Entity, prefix: str) -> None:
    prop = texts(arguments)[0]
    said = dict(chain[1:])
    name = texts(said["HasColumnName"])[0] if "HasColumnName" in said else f"{prefix}{prop}"
    held.names.setdefault(prop, name)
    kind = texts(said["HasColumnType"])[0] if "HasColumnType" in said else clr.rstrip("?")
    nullable = clr.endswith("?") or (clr in REFERENCE and "IsRequired" not in said)
    filled = kind == "rowversion" or any(
        call in said for call in ("HasDefaultValue", "HasDefaultValueSql", "HasComputedColumnSql"))
    identity = "ValueGeneratedOnAdd" in said and kind in ("int", "bigint")
    held.shape.columns[name] = Column(kind, nullable, filled or identity)


OPERATION = re.compile(r"migrationBuilder\s*\.(AddColumn|AlterColumn)<[^(]*>\(")


def defaults(migrations: tuple[str, ...]) -> set[tuple[str, str]]:
    """The table and column of each default these migrations leave in the database, the last word on one winning."""
    left: set[tuple[str, str]] = set()
    for source in migrations:
        end = source.find("void Down(")
        up = source[:end] if end > 0 else source
        for call in OPERATION.finditer(up):
            said = dict(re.findall(
                r"^(\w+):\s*(.*)$",
                "\n".join(pieces(enclosed(up, call.end() - 1), ",")),
                flags=re.MULTILINE))
            key = (said.get("table", "").strip('"'), said.get("name", "").strip('"'))
            has = any(name in said for name in ("defaultValue", "defaultValueSql", "computedColumnSql"))
            left.add(key) if has else left.discard(key)
    return left


LIST = re.compile(r"\bIN \(([^()]*)\)")
TURNED = re.compile(r"(?<!\bIS )\bNOT\b")


def admits(old: str, new: str) -> bool:
    """Whether a check constraint lets through every row an older one did: the same rule, or the same with more values
    in a list, which only a NOT makes narrower."""
    if old == new or TURNED.search(new):
        return old == new
    lists = [[set(pieces(said, ",")) for said in LIST.findall(rule)] for rule in (old, new)]
    return LIST.sub("IN ()", old) == LIST.sub("IN ()", new) and all(map(set.issubset, *lists))


def unjudged(old: dict[str, Table], new: dict[str, Table]) -> list[str]:
    """Each check constraint that reads a new column beside the rows the running version writes."""
    found = []
    for name in old.keys() & new.keys():
        added = new[name].columns.keys() - old[name].columns.keys()
        found += [f"{name} check {check}: over a new column" for check, rule in new[name].checks.items()
                  if not any(admits(older, rule) for older in old[name].checks.values()) and added & set(re.findall(
                      r"\[(\w+)\]",
                      rule))]
    return sorted(found)


SIZED = re.compile(r"^(n?)(var)?(char|binary)\((\d+|max)\)$")
DECIMAL = re.compile(r"^decimal\((\d+),(\d+)\)$")


def holds(old: str, new: str) -> bool:
    """Whether code written for a column of `old` reads and writes one of `new`."""
    if old == new:
        return True
    before, after = SIZED.match(old), SIZED.match(new)
    if before and after and before.group(2, 3) == after.group(2, 3) and (after[1] or not before[1]):
        room = [float("inf") if size == "max" else int(size) for size in (before[4], after[4])]
        return room[1] >= room[0]
    before, after = DECIMAL.match(old), DECIMAL.match(new)
    return bool(before and after and before[2] == after[2] and int(after[1]) >= int(before[1]))


def schema_breaks(owner: str, old: dict[str, Table], new: dict[str, Table], left: set[tuple[str, str]]) -> list[Break]:
    found = []

    def refuse(what: str, why: str, order: str) -> None:
        found.append(Break("schema", owner, what, why, order))

    for name, before in old.items():
        after = new.get(name)
        if after is None:
            refuse(f"{name} removed", "the running version still maps the table", EXPAND)
            continue
        bare = name.partition(".")[2]
        added = after.columns.keys() - before.columns.keys()
        for column_, was in before.columns.items():
            now = after.columns.get(column_)
            at = f"{name}.{column_}"
            if now is None:
                refuse(f"{at} removed", "the running version still maps the column", EXPAND)
                continue
            if not holds(was.type, now.type):
                refuse(f"{at} {was.type} -> {now.type}", "the running version reads and writes the old type", WIDEN)
            if now.nullable and not was.nullable:
                refuse(f"{at} may be null", "the running version reads it as always there", WIDEN)
            if was.nullable and not now.nullable:
                refuse(f"{at} may not be null", "the running version may write it null", LOOSEN)
            if was.filled and not now.filled and not now.nullable and (bare, column_) not in left:
                refuse(f"{at} default removed", "the running version may leave it to the default", LOOSEN)
        for column_ in sorted(added):
            now = after.columns[column_]
            if not (now.nullable or now.filled or (bare, column_) in left):
                refuse(
                    f"{name}.{column_} required with no default",
                    "the running version inserts rows without it",
                    "add it nullable or with a default, and tighten it a version later")
        # What a row the running version writes holds in each of these is null, and nothing else.
        empty = {name_ for name_ in added
                 if after.columns[name_].nullable and not after.columns[name_].filled and (bare, name_) not in left}
        for key, filtered in after.unique.items():
            held = any(set(older) <= set(key) and before.unique[older] in ("", filtered) for older in before.unique)
            if not held and not empty & set(re.findall(r"\[(\w+)\] IS NOT NULL", filtered)):
                refuse(
                    f"{name} unique on {', '.join(key)}",
                    "the running version may write a second row for one key",
                    LOOSEN)
        for check, rule in after.checks.items():
            held = any(admits(older, rule) for older in before.checks.values())
            if not held and not added & set(re.findall(r"\[(\w+)\]", rule)):
                refuse(f"{name} check {check}", "the running version was not written to satisfy it", LOOSEN)
        for key, principal in after.foreign.items():
            if key and before.foreign.get(key) != principal and not empty & set(key):
                refuse(
                    f"{name} foreign key on {', '.join(key)}",
                    "the running version may write a key it refuses",
                    LOOSEN)
    return found


# --- values one version writes and another reads --------------------------------------------------------------------


COMMENT = re.compile(r'("{3}.*?"{3}|@?"(?:\\.|[^"\\\n])*")|//[^\n]*|/\*.*?\*/', flags=re.DOTALL)
ENUM = re.compile(r"\benum\s+(\w+)[^{;]*\{([^}]*)\}")
STORED = re.compile(r"\.Property\(\s*\w+\s*=>\s*(?:\w+!?\.)+(\w+)\s*\)\s*(?:\.\w+\([^;()]*\)\s*)*?"
                    r"\.HasConversion<string>\(\)")
CONSTANTS = re.compile(r"\bstatic\s+class\s+(\w+)[^{;]*\{")
CONSTANT = re.compile(r'\bconst\s+string\s+(\w+)\s*=\s*([^;]+);')


@lru_cache(maxsize=None)
def without_comments(source: str) -> str:
    return COMMENT.sub(lambda found: found[1] or " ", source)


@dataclass(frozen=True)
class Said:
    """What one C# file says of closed sets."""

    enums: tuple[tuple[str, dict[str, str]], ...]
    constants: tuple[tuple[str, dict[str, str]], ...]
    stored: frozenset[str]
    typed: frozenset[tuple[str, str]]


@lru_cache(maxsize=None)
def said_by(source: str) -> Said:
    source = without_comments(source)
    enums = tuple((name, {member: member for member in re.findall(r"(?:^|,)\s*(?:\[[^\]]*\]\s*)*(\w+)", members)})
                  for name, members in ENUM.findall(source))
    constants = tuple((held[1], dict(CONSTANT.findall(enclosed(source, held.end() - 1))))
                      for held in CONSTANTS.finditer(source) if CONSTANT.search(source))
    typed = frozenset(re.findall(r"\b([A-Z]\w+)\??\s+([A-Z]\w+)\s*\{\s*get", source))
    stored = frozenset(STORED.findall(source)) if "HasConversion" in source else frozenset()
    return Said(enums, constants, stored, typed)


def vocabularies(sources: dict[str, str]) -> dict[tuple[str, str], dict[str, str]]:
    """Each closed set whose members leave the process, by owner and type, as each member's name and its text: an enum
    a column stores by name, and a class of string constants among the message contracts."""
    enums: dict[tuple[str, str], dict[str, str]] = {}
    stored: dict[str, set[str]] = {}
    typed: dict[str, set[tuple[str, str]]] = {}
    found: dict[tuple[str, str], dict[str, str]] = {}
    for path, source in sources.items():
        owner, said = owner_of(path), parsed(path, said_by, source)
        enums.update({(owner, name): members for name, members in said.enums})
        stored.setdefault(owner, set()).update(said.stored)
        typed.setdefault(owner, set()).update(said.typed)
        if "/Common.Contracts/" in path:
            found.update({("contracts", name): members for name, members in said.constants if members})
    for owner, pairs in typed.items():
        for type_, name in pairs:
            for home in ((owner, type_), ("BuildingBlocks", type_)):
                if name in stored[owner] and home in enums:
                    found[(owner, type_)] = enums[home]
                    break
    return found


ASKED_BEFORE = re.compile(r"(?:==|!=|\b(?:is|not|or|and|case|when))$")
ASKED_AFTER = re.compile(r"\s*(?:==|!=|=>|(?:or|and|when)\b)")
PUT = re.compile(r"(?:\breturn|(?<![=!<>])=|=>|\?|\s:)$")
NAMED = re.compile(r"(?<=[(,])\s*\w+:$")
QUESTIONS = {"is", "not", "or", "and", "case", "when", "if", "while", "switch"}
CLAUSE = re.compile(r"\b(SET|VALUES|WHERE|ON|HAVING|WHEN|THEN|ELSE|SELECT)\b")


def written(type_: str, member: str, sources: dict[str, str]) -> str:
    """The first file that puts the member somewhere rather than asking whether it is there."""
    use = re.compile(rf"(?:\w+\.)*\b{type_}\.{member}\b")

    def found(source: str) -> bool:
        source = without_comments(source)
        return any(puts(source, *each.span()) for each in use.finditer(source))

    return next((path for path, source in sources.items() if parsed(path, found, source)), "")


def puts(source: str, start: int, end: int) -> bool:
    """Whether the expression at `start` is assigned, returned, a branch's result, a call's argument or SQL's new value.
    A tuple, a pair of brackets and a `nameof` are judged by where they stand."""
    lead = source[:start].rstrip()
    if ASKED_AFTER.match(source, end) or ASKED_BEFORE.search(lead):
        return False
    if PUT.search(lead):
        return True
    if lead.endswith("{"):
        said, closed = lead[lead.rfind(";") + 1:], 1
        while closed:
            said, closed = re.subn(r"\([^()]*\)", " ", said)
        clauses = CLAUSE.findall(said)
        # A CASE's result is written where the CASE stands, and its WHEN only asks.
        if clauses and clauses[-1] in ("THEN", "ELSE"):
            clauses = [clause for clause in clauses if clause not in ("WHEN", "THEN", "ELSE")]
        return bool(clauses) and clauses[-1] in ("SET", "VALUES")
    lead = NAMED.sub("", lead)
    at = opening(lead) if lead.endswith(("(", ",")) else -1
    if at < 0 or source[at] != "(":
        return False
    called = re.search(r"([\w>]+)$", source[:at])
    if called and called[1] != "nameof":
        return called[1] not in QUESTIONS
    whole = called.start() if called else at
    return puts(source, whole, at + len(enclosed(source, at)) + 2)


def opening(lead: str) -> int:
    """Where the bracket still open at the end of `lead` is, or -1."""
    depth = 0
    for at in range(len(lead) - 1, -1, -1):
        depth += (lead[at] in CLOSE) - (lead[at] in OPEN)
        if depth < 0:
            return at
    return -1


def renamed(
    owner: str,
    members: dict[str, str],
    known: dict[tuple[str, str], dict[str, str]],
    told: dict[tuple[str, str], dict[str, str]]
) -> bool:
    """Whether a type new to the owner holds every member as it was: the name of a type is stored nowhere."""
    return any(key[0] == owner and key not in known and members.items() <= held.items() for key, held in told.items())


def value_breaks(old: Revision, new: Revision) -> list[Break]:
    if not moved(old, new, SOURCE):
        return []
    before = old.read(old.paths(SOURCE))
    after = new.read(new.paths(SOURCE))
    known, told, found = vocabularies(before), vocabularies(after), []

    def writes(sources: dict[str, str], owner: str, type_: str, member: str) -> str:
        return written(
            type_,
            member,
            {path: source for path, source in sources.items()
             if owner in ("contracts", owner_of(path)) and f"{type_}.{member}" in source})

    for (owner, type_), members in known.items():
        now = told.get((owner, type_))
        if now is None and (renamed(owner, members, known, told) or not any(owner_of(path) == owner for path in after)
                            and owner != "contracts"):
            continue
        for member, text in members.items():
            what = f"{type_}.{member}"
            if member not in (now or {}):
                if writes(before, owner, type_, member):
                    found.append(Break(
                        "value",
                        owner,
                        f"{what} removed",
                        "a row or a message the running version writes may hold it",
                        "roll a version that no longer writes the value first, then this change"))
            elif now[member] != text:
                found.append(Break(
                    "value",
                    owner,
                    f"{what} {text} -> {now[member]}",
                    "the two versions read each other's messages",
                    VALUE))
        for member in (now or {}).keys() - members.keys():
            where = writes(after, owner, type_, member)
            if where:
                found.append(Break(
                    "value",
                    owner,
                    f"{type_}.{member} declared and written",
                    f"the running version does not know it, and {where} writes it",
                    VALUE))
    return found


# --- messages and gRPC ----------------------------------------------------------------------------------------------


def contract_breaks(old: dict[str, dict[str, str]], new: dict[str, dict[str, str]]) -> list[Break]:
    found = []

    def refuse(what: str, why: str, order: str) -> None:
        found.append(Break("contract", ".".join(contract.split(".")[2:3]), what, why, order))

    for contract, before in old.items():
        after = new.get(contract)
        if after is None:
            refuse(f"{contract} removed", "the running version may still publish or consume it", CONTRACT)
            continue
        for member, was in before.items():
            now = after.get(member)
            if now is None:
                refuse(f"{contract}.{member} removed", "the running version reads it", CONTRACT)
            elif now != was:
                refuse(f"{contract}.{member} {was} -> {now}", "the two versions read each other's messages", CONTRACT)
        for member in after.keys() - before.keys():
            if after[member].startswith("required "):
                refuse(f"{contract}.{member} required", "the running version publishes without it", OPTIONAL)
    return found


FIELD = re.compile(r"^(?:(repeated|optional)\s+)?(map\s*<[^>]+>|[\w.]+)\s+(\w+)\s*=\s*(\d+)")
RPC = re.compile(r"\brpc\s+(\w+)\s*\(\s*(stream\s+)?([\w.]+)\s*\)\s*returns\s*\(\s*(stream\s+)?([\w.]+)\s*\)")


def proto(source: str) -> dict[str, str]:
    """Every name a caller compiled against, with what the wire makes of it: `Message.1` and `Service.Rpc`."""
    source = without_comments(source)
    package = re.search(r"\bpackage\s+([\w.]+)\s*;", source)
    found: dict[str, str] = {}

    def block(text: str, prefix: str) -> None:
        at = 0
        while opened := re.compile(r"\b(message|enum|service|oneof)\s+(\w+)\s*\{").search(text, at):
            fields(text[at:opened.start()], prefix)
            inner = enclosed(text, opened.end() - 1)
            name = prefix if opened[1] == "oneof" else f"{prefix}{opened[2]}."
            if opened[1] == "service":
                for rpc in RPC.finditer(inner):
                    found[f"{name}{rpc[1]}"] = f"{rpc[2] or ''}{rpc[3]} -> {rpc[4] or ''}{rpc[5]}"
            elif opened[1] == "enum":
                for number in re.findall(r"\b\w+\s*=\s*(-?\d+)", inner):
                    found[f"{name}{number}"] = "a value"
            else:
                block(inner, name)
            at = opened.end() + len(inner)
        fields(text[at:], prefix)

    def fields(text: str, prefix: str) -> None:
        for statement in text.replace("}", ";").split(";"):
            said = FIELD.match(statement.strip())
            if said and prefix:
                found[f"{prefix}{said[4]}"] = f"{'repeated ' if said[1] == 'repeated' else ''}{said[2]}"

    block(source, f"{package[1]}." if package else "")
    return found


def proto_breaks(owner: str, old: dict[str, str], new: dict[str, str]) -> list[Break]:
    found = []
    for name, was in old.items():
        if name not in new:
            found.append(Break("grpc", owner, f"{name} removed", "a caller still running uses it", PROTOCOL))
        elif new[name] != was:
            found.append(Break(
                "grpc",
                owner,
                f"{name} {was} -> {new[name]}",
                "a caller still running reads the old one",
                PROTOCOL))
    return found


# --- HTTP, as each host's recorded OpenAPI document has it ----------------------------------------------------------


VERBS = ("get", "put", "post", "delete", "options", "head", "patch", "trace")
NUMBERS = {"integer", "number"}
KINDS = {bool: "boolean", float: "number", int: "integer", str: "string"}
TYPES = {"array", "boolean", "integer", "null", "number", "object", "string"}
GROWN = {("int32", "int64"), ("int32", "double"), ("float", "double")}
# What `Http.shape` reads by name, and what says nothing a caller holds to. Any other keyword is compared whole.
READ = {"$ref", "type", "format", "enum", "properties", "required", "items", "additionalProperties"}
SAID = {"default", "deprecated", "description", "example", "examples", "title"}


def within(inner: set[str], outer: set[str]) -> bool:
    return inner <= (outer | {"integer"} if "number" in outer else outer)


class Http:
    """One host's document at both revisions. A caller is the older side of each: it sends what the new version has to
    take, and reads what the new version answers."""

    def __init__(self, owner: str, old: dict, new: dict) -> None:
        self.owner, self.old, self.new = owner, old, new
        self.found: list[Break] = []
        self.met: set[tuple[str, str, bool]] = set()
        self.operation = ""

    def refuse(self, what: str, why: str, order: str) -> None:
        self.found.append(Break("http", self.owner, what, f"a caller of {self.operation} still running {why}", order))

    def breaks(self) -> list[Break]:
        after = {key: said for key, _, said in self.operations(self.new)}
        for key, name, was in self.operations(self.old):
            self.operation = name
            if key not in after:
                self.refuse(f"{name} removed", "calls it", PROTOCOL)
                continue
            self.parameters(was["parameters"], after[key]["parameters"])
            self.body(was.get("requestBody"), after[key].get("requestBody"))
            self.answers(was["responses"], after[key]["responses"])
        return self.found

    @staticmethod
    def operations(document: dict) -> list[tuple[str, str, dict]]:
        """Each operation by what a caller sends, where a route parameter's name is not part of the path."""
        found = []
        for path, item in document["paths"].items():
            for verb in VERBS:
                if verb not in item:
                    continue
                places = re.findall(r"\{([^}]*)\}", path)
                parameters = {}
                for each in item.get("parameters", []) + item[verb].get("parameters", []):
                    at = str(places.index(each["name"])) if each["in"] == "path" else each["name"].lower()
                    parameters[(each["in"], at)] = each
                key = f"{verb} {re.sub(r'{[^}]*}', '{}', path)}"
                found.append((key, f"{verb.upper()} {path}", {**item[verb], "parameters": parameters}))
        return found

    def parameters(self, old: dict, new: dict) -> None:
        for key, was in old.items():
            at = f"{self.operation} {was['in']} {was['name']}"
            if key not in new:
                self.refuse(f"{at} removed", "sends it", PROTOCOL)
                continue
            if new[key].get("required") and not was.get("required"):
                self.refuse(f"{at} required", "may leave it out", ASKED)
            self.shape(was["schema"], new[key]["schema"], at, True)
        for key in new.keys() - old.keys():
            if new[key].get("required"):
                at = f"{self.operation} {new[key]['in']} {new[key]['name']}"
                self.refuse(f"{at} required", "does not send it", ASKED)

    def body(self, old: dict | None, new: dict | None) -> None:
        at = f"{self.operation} body"
        if new and new.get("required") and not (old or {}).get("required"):
            self.refuse(f"{at} required", "may send none", ASKED)
        if old and not new:
            self.refuse(f"{at} removed", "sends it", PROTOCOL)
        elif old:
            self.content(old, new, at, True)

    def answers(self, old: dict, new: dict) -> None:
        for status, was in old.items():
            at = f"{self.operation} {status}"
            if status in new:
                self.content(was, new[status], at, False)
            elif status.startswith("2"):
                self.refuse(f"{at} removed", "waits for it", ANSWERED)

    def content(self, old: dict, new: dict, at: str, sent: bool) -> None:
        for media, was in old.get("content", {}).items():
            now = new.get("content", {}).get(media)
            if now is None:
                self.refuse(f"{at} {media} removed", "sends it" if sent else "reads it", PROTOCOL)
            else:
                self.shape(was.get("schema", {}), now.get("schema", {}), at, sent)

    def shape(self, old: dict, new: dict, at: str, sent: bool) -> None:
        """`sent` is a shape the caller writes, which may only widen; the other it reads, which may only narrow."""
        was, now = self.schema(self.old, old), self.schema(self.new, new)
        verb, order = ("sends", ASKED) if sent else ("reads", ANSWERED)
        # Whoever writes a value has to stay inside what the other side reads.
        writes, reads = (was, now) if sent else (now, was)
        old_type, new_type = was.spelt, now.spelt
        formats = (writes.said.get("format"), reads.said.get("format"))
        if not within(writes.types - {"null"}, reads.types) or not (
                formats[1] is None or formats[0] == formats[1] or formats in GROWN):
            self.refuse(f"{at} {old_type} -> {new_type}", f"{verb} the old type", order)
            return
        if "null" in writes.types and "null" not in reads.types:
            self.refuse(
                f"{at} may {'not ' if sent else ''}be null",
                "may send null" if sent else "reads it as always there",
                order)
        # What a named schema holds is judged once a side, under its name and the side, so one entry of the record
        # covers one of the two. It also ends a schema that holds itself.
        if was.name and now.name:
            if (was.name, now.name, sent) in self.met:
                return
            self.met.add((was.name, now.name, sent))
        at = f"{'sent' if sent else 'read'} {was.name}" if was.name else at
        if "enum" in reads.said:
            added = [value for value in writes.said.get("enum", ["any value"]) if value not in reads.said["enum"]]
            for value in added:
                self.refuse(
                    f"{at} {value} {'refused' if sent else 'answered'}",
                    "may send it" if sent else "does not know it",
                    order)
        for keyword in sorted(reads.said.keys() - READ - SAID):
            # The generator writes a number's pattern from its type, which is judged above.
            if keyword == "pattern" and old_type != new_type and was.types & NUMBERS and now.types & NUMBERS:
                continue
            if self.whole(self.old, was.said.get(keyword)) != self.whole(
                self.new,
                now.said.get(keyword)
            ):
                self.refuse(f"{at} {keyword} changed", f"{verb} what the old one allows", order)
        self.members(was, now, at, sent)

    def members(self, was: Shape, now: Shape, at: str, sent: bool) -> None:
        before, after = was.said.get("properties", {}), now.said.get("properties", {})
        needed, given = set(was.said.get("required", [])), set(now.said.get("required", []))
        for name, held in before.items():
            if name not in after:
                self.refuse(f"{at}.{name} removed", "sends it" if sent else "reads it", PROTOCOL)
                continue
            if sent and name in given - needed:
                self.refuse(f"{at}.{name} required", "may leave it out", ASKED)
            if not sent and name in needed - given:
                self.refuse(f"{at}.{name} may be absent", "reads it as always there", ANSWERED)
            self.shape(held, after[name], f"{at}.{name}", sent)
        for name in sorted(given - before.keys()) if sent else ():
            self.refuse(f"{at}.{name} required", "does not send it", ASKED)
        for keyword, mark in (("items", "[]"), ("additionalProperties", "{}")):
            # A schema that says nothing allows anything, as an absent one does.
            old, new = (True if held == {} else held for held in (was.said.get(keyword, {}), now.said.get(keyword, {})))
            writes, reads = (old, new) if sent else (new, old)
            if isinstance(old, dict) and isinstance(new, dict):
                self.shape(old, new, f"{at}{mark}", sent)
            elif old != new and reads is not True and writes is not False:
                self.refuse(
                    f"{at} {keyword} changed",
                    f"{'sends' if sent else 'reads'} what the old one allows",
                    ASKED if sent else ANSWERED)

    @staticmethod
    def schema(document: dict, node: dict) -> Shape:
        """A schema with its reference followed, and a null beside one other shape read as that shape or null."""
        name, null = "", False
        while True:
            others = [each for each in node.get("oneOf", []) if each != {"type": "null"}]
            if "$ref" in node:
                name = name or node["$ref"].removeprefix("#/components/schemas/").replace("/", ".")
                node = pointed(document, node["$ref"])
            elif len(others) == 1:
                null, node = null or len(node["oneOf"]) > 1, others[0]
            else:
                break
        kinds = node.get("type", [])
        types = {kinds} if isinstance(kinds, str) else set(kinds)
        if "enum" in node:
            values = [value for value in node["enum"] if value is not None]
            types = types or {KINDS[type(value)] for value in values}
            node, null = {**node, "enum": values}, null or len(values) < len(node["enum"])
        return Shape(name, (types or TYPES) | ({"null"} if null else set()), node)

    def whole(self, document: dict, value: object, inside: tuple[str, ...] = (), named: bool = False) -> object:
        """A keyword's value with every reference in it followed once, so a change behind one is a change."""
        if isinstance(value, dict):
            if (to := value.get("$ref")) and to not in inside:
                return self.whole(document, pointed(document, to), (*inside, to))
            # Under `properties` a key is a member's name, whatever keyword it spells.
            return {key: self.whole(document, held, inside, key == "properties" and not named)
                    for key, held in value.items() if named or key not in SAID}
        return [self.whole(document, held, inside) for held in value] if isinstance(value, list) else value


@dataclass(frozen=True)
class Shape:
    name: str
    types: set[str]
    said: dict

    @property
    def spelt(self) -> str:
        kinds = "any" if self.types >= TYPES else "|".join(sorted(self.types - {"null"}))
        return f"{kinds} {self.said['format']}" if "format" in self.said else kinds


def pointed(document: dict, reference: str) -> dict:
    if not reference.startswith("#/"):
        raise Refused(f"a reference outside the document, {reference}")
    node = document
    for part in reference[2:].split("/"):
        step = part.replace("~1", "/").replace("~0", "~")
        node = node[int(step)] if isinstance(node, list) else node[step]
    return node


def http_breaks(old: dict[str, str], new: dict[str, str]) -> list[Break]:
    """Each host's document, by the suite that records it."""
    found = []
    after = {path: parsed(path, json.loads, text) for path, text in new.items()}
    for path, text in old.items():
        owner = path.split("/")[1].removesuffix(".Tests")
        if path not in after:
            found.append(Break("http", owner, f"{path} removed", "a caller still running uses it", PROTOCOL))
            continue
        found += parsed(path, lambda said: Http(owner, json.loads(said), after[path]).breaks(), text)
    return found


# --- the comparison -------------------------------------------------------------------------------------------------


def shapes(texts_: dict[str, str]) -> dict[str, dict[str, str]]:
    return {name: members for path, text in texts_.items() for name, members in parsed(path, json.loads, text).items()}


def moved(old: Revision, new: Revision, pattern: re.Pattern[str]) -> bool:
    return {p: old.blobs[p] for p in old.paths(pattern)} != {p: new.blobs[p] for p in new.paths(pattern)}


def compare(old: Revision, new: Revision) -> tuple[list[Break], list[str]]:
    """What the running version cannot live beside, and what this could not judge."""
    found: list[Break] = []
    unread: list[str] = []
    after = new.read(new.paths(SNAPSHOT))
    for path, text in old.read(old.paths(SNAPSHOT)).items():
        owner, folder = owner_of(path), path.rpartition("/")[0]
        if path not in after:
            if any(owner_of(other) == owner for other in new.blobs if other.startswith("src/")):
                found.append(Break(
                    "schema",
                    owner,
                    f"{path} removed",
                    "the running version still maps its tables",
                    EXPAND))
            continue
        added = sorted(p for p in new.paths(MIGRATION) if p.startswith(f"{folder}/") and p not in old.blobs)
        sources = new.read(added)
        unread += [f"{p}: SQL written by hand" for p, source in sources.items()
                   if "migrationBuilder.Sql(" in source.partition("void Down(")[0]]
        if text != after[path]:
            before, now = parsed(path, schema, text), parsed(path, schema, after[path])
            found += schema_breaks(owner, before, now, parsed(folder, defaults, tuple(sources.values())))
            unread += unjudged(before, now)
    if moved(old, new, SHAPES):
        found += contract_breaks(shapes(old.read(old.paths(SHAPES))), shapes(new.read(new.paths(SHAPES))))
    if moved(old, new, PROTO):
        served: dict[str, str] = {}
        for path, text in new.read(new.paths(PROTO)).items():
            served.update(parsed(path, proto, text))
        for path, text in old.read(old.paths(PROTO)).items():
            found += proto_breaks(owner_of(path), parsed(path, proto, text), served)
    if moved(old, new, OPENAPI):
        found += http_breaks(old.read(old.paths(OPENAPI)), new.read(new.paths(OPENAPI)))
    found += value_breaks(old, new)
    return sorted(set(found)), unread


# --- the record of exceptions (ADR-440, clauses 5 to 7) --------------------------------------------------------------


@dataclass(frozen=True)
class Excepted:
    """One break let through: `breaks` is a `Break.name`, whole."""

    breaks: str
    adr: str
    approved: str


def recorded(revision: Revision) -> list[Excepted]:
    def entries(text: str) -> list[Excepted]:
        held = json.loads(text)
        if not isinstance(held, list):
            raise Refused("not a list of entries")
        return [entry(said) for said in held]

    def entry(said: object) -> Excepted:
        keys = ("breaks", "adr", "approved")
        if not isinstance(said, dict) or said.keys() != set(keys) or not all(isinstance(said[k], str) for k in keys):
            raise Refused(f"an entry holds {', '.join(keys)}, each a text, and nothing else: {said}")
        if said["adr"] not in decisions:
            raise Refused(f"{said['adr']} is no decision under docs/backend-architecture/adr/")
        if not APPROVAL.fullmatch(said["approved"]):
            raise Refused(f"{said['approved']} links to no issue, pull request or comment")
        return Excepted(**said)

    decisions = {said[1] for path in revision.blobs if (said := DECISION.match(path))}
    return [each for text in revision.read([RECORD] if RECORD in revision.blobs else []).values()
            for each in parsed(RECORD, entries, text)]


def added(old: Revision, new: Revision) -> list[Excepted]:
    """The entries that count: one left from an earlier change never lets a later break of the same name past."""
    before = recorded(old)
    return [each for each in recorded(new) if each not in before]


def settled(found: list[Break], old: Revision, new: Revision) -> tuple[list[Break], list[Excepted]]:
    """What is still refused, and the entries that let the rest through."""
    entries = added(old, new)
    names = {each.name for each in found}
    idle = [Break(
        "record",
        "exceptions",
        f"entry for `{each.breaks}`",
        "the change makes no break of that name",
        "copy the name from the refusal it is for, or take the entry out")
        for each in entries if each.breaks not in names]
    let = [each for each in entries if each.breaks in names]
    return [each for each in found if each.name not in {held.breaks for held in let}] + idle, let


# --- the rollout ----------------------------------------------------------------------------------------------------


def unit_of(root: Path, workload: str) -> str:
    """The folder a workload shares with every other on its schema, from its descriptor."""
    path = root / DESCRIPTORS / f"{workload}.json"
    try:
        parts = json.loads(path.read_text(encoding="utf-8"))["source"].split("/")
    except (OSError, ValueError, KeyError, AttributeError) as failure:
        raise Refused(f"{workload} has no source in {DESCRIPTORS}: {failure!r}") from failure
    return "/".join(parts[:3 if parts[1:2] == ["Services"] else 2])


class Image:
    """What a release was built from: its own folder with its records, the building blocks, the `.proto` files its
    projects compile from any service, and the contracts and the routes its code names."""

    def __init__(self, revision: Revision, unit: str) -> None:
        name = unit.rpartition("/")[2]

        def taken(path: str) -> bool:
            record = SHAPES.search(path) and path.split("/")[-2] == name
            document = OPENAPI.search(path) and path.startswith(f"tests/{name}.")
            return bool(path.startswith((f"{unit}/", "src/BuildingBlocks/")) or record or document)

        self.tree, self.unit = copy.copy(revision), unit
        self.tree.blobs = {path: blob for path, blob in revision.blobs.items() if taken(path)}
        own = self.tree.read([path for path in self.tree.blobs
                              if path.startswith(f"{unit}/") and path.endswith((".cs", ".csproj"))])
        self.protos = {posixpath.normpath(posixpath.join(posixpath.dirname(path), linked.replace("\\", "/")))
                       for path, source in own.items() if path.endswith(".csproj") for linked in LINKED.findall(source)}
        if missing := self.protos - revision.blobs.keys():
            raise Refused(f"{unit} compiles {', '.join(sorted(missing))}, which its revision does not hold")
        self.served = {path: parsed(path, proto, text) for path, text in revision.read(sorted(self.protos)).items()}
        self.namespaces = {name for source in own.values() for name in NAMESPACE.findall(source)}
        self.shapes = shapes(revision.read(revision.paths(SHAPES)))
        self.routes = tuple({
            f"/{route}" for source in own.values() for maps, route in CALLED.findall(source) if not maps})
        self.documents = revision.read(revision.paths(OPENAPI))

    def naming(self, namespaces: set[str]) -> Revision:
        """Its tree with no contract but those of `namespaces`, since another's vocabulary is not its to answer for."""
        tree = copy.copy(self.tree)
        tree.blobs = {path: blob for path, blob in tree.blobs.items()
                      if not (said := VERSIONED.match(path)) or f"Common.Contracts.{said[1]}.{said[2]}" in namespaces}
        return tree

    def called(self, host: Image, documents: dict[str, str]) -> dict[str, str]:
        """The documents of `host`'s service, cut to the operations this one's code names a route of."""
        found = {}
        for path, text in documents.items():
            if path.startswith(f"tests/{host.unit.rpartition('/')[2]}."):
                document = parsed(path, json.loads, text)
                paths = {at: said for at, said in document["paths"].items() if at.startswith(self.routes)}
                if paths:
                    found[path] = json.dumps({**document, "paths": paths})
        return found

    def owns(self, path: str) -> bool:
        return path.startswith(f"{self.unit}/")

    def publishes(self, namespace: str) -> bool:
        return namespace.split(".")[2] == self.unit.rpartition("/")[2]


def met(old: Image, new: Image) -> list[Break]:
    """What two services say to each other and the newer one changed. What either no longer uses binds neither, unless
    the newer one is whose it was."""
    found = []
    served = {name: said for each in new.served.values() for name, said in each.items()}
    for path, said in old.served.items():
        if path in new.protos or new.owns(path):
            found += proto_breaks(owner_of(path), said, served)
    both = {name for name in old.namespaces if name in new.namespaces or new.publishes(name)}
    if both:
        found += contract_breaks(
            {name: members for name, members in old.shapes.items() if name.rpartition(".")[0] in both},
            new.shapes)
        found += [each for each in value_breaks(old.naming(both), new.naming(both)) if each.owner == "contracts"]
    for caller, host in ((old, new), (new, old)):
        found += http_breaks(caller.called(host, old.documents), new.documents)
    return sorted(set(found))


def rolled(root: Path, workload: str, head: str, served: list[tuple[str, str]]) -> list[tuple[str, list[Break]]]:
    """Each release that cannot live beside the roll, and why. The older of the two is always the one asked, since a
    rollback takes no migration back and a peer may be ahead of the tag."""
    def commit(name: str) -> str:
        return git(root, "rev-parse", "--verify", "--end-of-options", f"{name}^{{commit}}").strip()

    tag, unit, refused = commit(head), unit_of(root, workload), []
    for release, name in served:
        other, home = commit(name), unit_of(root, release)
        base = git(root, "merge-base", tag, other).strip()
        if base not in (tag, other):
            raise Refused(f"{release} serves {name}, which is on another line of history than {head}")
        ahead = base == other
        first, last = (other, tag) if ahead else (tag, other)
        older, newer = Revision(root, first), Revision(root, last)
        old, new = Image(older, home if ahead else unit), Image(newer, unit if ahead else home)
        if home == unit:
            found = compare(old.naming(old.namespaces), new.naming(old.namespaces))[0]
        else:
            found = met(old, new)
        if found:
            names = (release, workload) if ahead else (workload, release)
            refused.append((f"{names[0]} at {first[:9]} cannot live beside {names[1]} at {last[:9]}", found))
    return refused


def pushes(root: Path, since: str, until: str) -> list[tuple[str, str, str]]:
    """Each push of a range as its parent, its last commit and its pull request, read from the `PR:` trailers."""
    grouped: list[list[str]] = []
    form = "--format=%H%x09%P%x09%(trailers:key=PR,valueonly,separator=%x20)%x09%s"
    listed = git(root, "log", "--reverse", "--first-parent", form, "--end-of-options", f"{since}..{until}")
    for line in listed.splitlines():
        commit, parents, pull, subject = line.split("\t", 3)
        number = re.search(r"#\d+", pull)
        label = number[0] if number else f"{commit[:9]} {subject}"
        if grouped and grouped[-1][2] == label:
            grouped[-1][1] = commit
        elif parents:
            grouped.append([parents.split()[0], commit, label])
    return [(parent, commit, label) for parent, commit, label in grouped]


def judge(root: Path, push: tuple[str, str, str]) -> list[Break]:
    old, new = Revision(root, push[0]), Revision(root, push[1])
    return settled(compare(old, new)[0], old, new)[0]


def report(found: list[Break], unread: list[str]) -> None:
    for each in found:
        print(f"  - {each.name}: {each.why}. Instead: {each.order}.")
    for each in unread:
        print(f"  ? {each}, which this does not read.")


def main(arguments: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    commands = parser.add_subparsers(dest="command", required=True)
    checking = commands.add_parser("check", help="refuse a change the running version cannot live beside")
    checking.add_argument("--base", required=True, help="the running version")
    checking.add_argument("--head", default="HEAD")
    past = commands.add_parser("history", help="report what `check` would have said of each past push")
    past.add_argument("--since", required=True)
    past.add_argument("--until", default="HEAD")
    past.add_argument("--jobs", type=int, default=1, help="how many processes share the range")
    rolling = commands.add_parser("rollout", help="refuse a roll that a version some release serves cannot live beside")
    rolling.add_argument("--workload", required=True, help="the descriptor to roll")
    rolling.add_argument("--head", required=True, help="the commit its tag names")
    rolling.add_argument(
        "--served",
        required=True,
        action="append",
        metavar="WORKLOAD=COMMIT",
        help="what an installed release serves, the one being rolled included")
    for command in (checking, past, rolling):
        command.add_argument("--root", type=Path, default=ROOT)
    options = parser.parse_args(arguments)
    try:
        if options.command == "check":
            old, new = Revision(options.root, options.base), Revision(options.root, options.head)
            found, unread = compare(old, new)
            found, let = settled(found, old, new)
            if found:
                print(f"release-gate: the running version cannot live beside {len(found)} change(s) (ADR-440):")
            else:
                but = ", but for what is excepted" if let else ""
                print(f"release-gate: no definition breaks the running version{but}")
            report(found, unread)
            for each in let:
                print(f"  = {each.breaks}: excepted by {each.adr}, approved at {each.approved}. No rollout crosses it.")
            return 1 if found else 0
        if options.command == "rollout":
            served = [tuple(each.split("=", 1)) for each in options.served if "=" in each]
            if len(served) != len(options.served) or options.workload not in dict(served):
                raise Refused(f"--served names each release as WORKLOAD=COMMIT, {options.workload} among them")
            refused = rolled(options.root, options.workload, options.head, served)
            for beside, found in refused:
                print(f"release-gate: {beside} (ADR-440):")
                report(found, [])
            if not refused:
                print(f"release-gate: {options.workload} breaks none of the {len(served)} release(s) served")
            return 1 if refused else 0
        every = pushes(options.root, options.since, options.until)
        size = max(1, len(every) // (options.jobs * 4))
        kinds: Counter[str] = Counter()
        refused = 0
        with ProcessPoolExecutor(options.jobs) as pool:
            judged = pool.map(judge, repeat(options.root), every, chunksize=size)
            for (_, commit, label), found in zip(every, judged):
                if found:
                    refused += 1
                    kinds.update(each.kind for each in found)
                    print(f"{label} ({commit[:9]})")
                    report(found, [])
        print(f"release-gate: {refused} of {len(every)} push(es) refused; {dict(kinds)}")
        return 0
    except Refused as refusal:
        print(f"release-gate: could not read: {refusal}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
