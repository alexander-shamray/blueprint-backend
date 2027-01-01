#!/usr/bin/env python3
"""§3.2's publisher and subscriber table, held to the code that publishes and
consumes. The README beside it owns what this refuses. Stdlib only, on the
licence gate's terms.
"""

from __future__ import annotations

import argparse
import json
import re
import sys
from dataclasses import dataclass, field
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
TABLE_FILE = Path("docs/backend-architecture/appendix-e-reference-domain.md")
OWED = Path(__file__).resolve().parent / "owed.txt"
OUTSIDE = Path(__file__).resolve().parent / "outside.txt"
REMOVED = Path(__file__).resolve().parent / "removed.txt"

COLUMNS = ("publishes", "consumes", "accepts")
HEADER = "| Service | Owns | Publishes (events) | Consumes (events) | Accepts (commands) |"

# What the code says, each read where the registration lives (§9.3, §9.4, §9.6).
# The table names a message without its version, so `V2.OrderPlaced` is read as `OrderPlaced` (ADR-282).
TO_CONTRACT = re.compile(r"private static (?:\w+\.)*(\w+) ToContract\(\s*(?:\w+\.)*(\w+)")
REGISTERED = re.compile(r"typeof\(\s*(?:\w+\.)*(\w+)\s*\)")
# A string or character literal is matched first and kept, so a comment opener inside one opens nothing.
LITERAL_OR_COMMENT = re.compile(
    r'''("{3,}).*?\1|\$?@\$?"(?:[^"]|"")*"|"(?:\\.|[^"\\\n])*"|'(?:\\.|[^'\\\n])*'|(//[^\n]*|/\*.*?\*/)''',
    flags=re.DOTALL)
BOUND_EVENT = re.compile(r"ConfigureConsumer<\s*IntegrationEventConsumer<\s*(?:\w+\.)*(\w+)\s*>\s*>")
STATE_MACHINE = re.compile(r"MassTransitStateMachine<\s*(\w+)\s*>")
SAGA_EVENT = re.compile(r"public Event<(?:\w+\.)*(\w+)> \w+ \{")
BOUND_SAGA = re.compile(r"ConfigureSaga<\s*(\w+)\s*>")
BOUND_COMMAND = re.compile(r"ConfigureConsumer<\s*CommandConsumer<\s*(?:\w+\.)*(\w+)\s*,")
NAMED = re.compile(r"`(\w+)`")
ROW_NAME = re.compile(r"^\*\*([\w.]+)\*\*")
OWED_LINE = re.compile(r"^([\w.]+) (publishes|consumes|accepts) (\w+) (#\d+)$")
REMOVED_LINE = re.compile(r"^(?:(\w+)|([\w.]+) consumes (\w+))()$")
OUTSIDE_LINE = re.compile(r"^([\w.]+) (\w+) (ADR-\d{3})$")


@dataclass
class Host:
    publishes: set[str] = field(default_factory=set)
    consumes: set[str] = field(default_factory=set)
    accepts: set[str] = field(default_factory=set)

    def column(self, name: str) -> set[str]:
        return getattr(self, name)


def fail(problems: list[str]) -> int:
    if not problems:
        return 0
    print(f"messaging-gate: {len(problems)} problem(s) with §3.2's table:\n", file=sys.stderr)
    for problem in problems:
        print(f"  - {problem}", file=sys.stderr)
    return 1


def host_directories(root: Path) -> dict[str, Path]:
    """Every service under src/Services, and the BFF, by the name §3.2's row gives each.

    A service is a directory of its projects; the BFF's projects sit directly under src/BFF, so the
    host is that whole tree, named by the one project whose name prefixes the others (§4.1).
    """
    found = {d.name: d for d in sorted((root / "src/Services").glob("*")) if d.is_dir()}
    bff = sorted(d.name for d in (root / "src/BFF").glob("*") if d.is_dir())
    if bff:
        name = min(bff, key=len)
        if all(other.startswith(name) for other in bff):
            found[name] = root / "src/BFF"
        else:
            found.update({other: root / "src/BFF" / other for other in bff})
    return found


def without_comments(source: str) -> str:
    return LITERAL_OR_COMMENT.sub(lambda found: " " if found.group(2) else found.group(), source)


def read_host(directory: Path) -> Host:
    host = Host()
    saga_events: dict[str, set[str]] = {}
    bound_sagas: set[str] = set()
    for path in sorted(directory.rglob("*.cs")):
        if {"obj", "bin", "Migrations"} & set(path.parts):
            continue
        text = without_comments(path.read_text(encoding="utf-8-sig"))
        if path.name.endswith("IntegrationEventMapper.cs"):
            # The mapper publishes what its Registry names; a method no entry reaches maps nothing.
            registered = set(REGISTERED.findall(text))
            host.publishes |= {contract for contract, event in TO_CONTRACT.findall(text) if event in registered}
        host.consumes |= set(BOUND_EVENT.findall(text))
        # Each machine's events run from its declaration to the next one's, keyed by its instance type.
        machines = list(STATE_MACHINE.finditer(text))
        for machine, after in zip(machines, machines[1:] + [None]):
            body = text[machine.end():after.start() if after else len(text)]
            saga_events.setdefault(machine.group(1), set()).update(SAGA_EVENT.findall(body))
        bound_sagas |= set(BOUND_SAGA.findall(text))
        host.accepts |= set(BOUND_COMMAND.findall(text))
    # A state machine is bound by its instance type, wherever the endpoint that binds it is declared.
    for instance in saga_events.keys() & bound_sagas:
        host.consumes |= saga_events[instance]
    return host


def read_code(root: Path) -> dict[str, Host]:
    return {name: read_host(directory) for name, directory in host_directories(root).items()}


def read_table(text: str) -> dict[str, Host]:
    """§3.2's rows by service, each cell as the set of names it puts in backticks."""
    lines = text.splitlines()
    try:
        start = lines.index("### E.1.1 §3.2: the service responsibilities table")
        header = lines.index(HEADER, start)
    except ValueError:
        return {}

    table: dict[str, Host] = {}
    for line in lines[header + 2:]:
        if not line.startswith("|"):
            break
        cells = [cell.strip() for cell in line.strip().strip("|").split("|")]
        name = ROW_NAME.match(cells[0])
        if name is None or len(cells) != 5:
            continue
        # A Consumes cell glosses its own events in parentheses, which carry no other name in backticks.
        table[name.group(1)] = Host(*(set(NAMED.findall(cell)) for cell in cells[2:]))
    return table


def read_lines(text: str, file: str, pattern: re.Pattern[str], shape: str) -> tuple[set[tuple[str, ...]], list[str]]:
    """Each line's names without the issue or the record that closes it, and the lines in no such shape."""
    stated, problems = set(), []
    for number, line in enumerate(text.splitlines(), start=1):
        if not line.strip() or line.startswith("#"):
            continue
        found = pattern.match(line)
        if found is None:
            problems.append(f"{file}:{number} is not `{shape}`: {line!r}")
            continue
        stated.add(found.groups()[:-1])
    return stated, problems


def read_owed(text: str) -> tuple[set[tuple[str, ...]], list[str]]:
    return read_lines(text, "owed.txt", OWED_LINE, "<host> <column> <name> #<issue>")


def read_outside(text: str) -> tuple[set[tuple[str, ...]], list[str]]:
    return read_lines(text, "outside.txt", OUTSIDE_LINE, "<host> <event> ADR-<nnn>")


def read_removed(path: Path) -> tuple[set[str], set[tuple[str, str]], list[str]]:
    """The services tools/remove-service took out, whose rows the appendix still has (ADR-452), and each event a host
    that stays consumed by a part that went with one (ADR-456)."""
    text = path.read_text(encoding="utf-8") if path.exists() else ""
    stated, problems = read_lines(text, "removed.txt", REMOVED_LINE, "<service>` or `<host> consumes <event>")
    unheard = {(host, event) for _, host, event in stated if host}
    return {name for name, *_ in stated if name}, unheard, problems


def check(
    root: Path = ROOT,
    owed_path: Path = OWED,
    outside_path: Path = OUTSIDE,
    removed_path: Path = REMOVED,
) -> list[str]:
    try:
        table = read_table((root / TABLE_FILE).read_text(encoding="utf-8"))
    except OSError as error:
        return [f"{TABLE_FILE} is not readable: {error}"]
    code = read_code(root)

    # An empty side compares equal to nothing and passes every check below, so it is the reader that is broken.
    if not table:
        return [f"found no rows under §3.2's `{HEADER}` in {TABLE_FILE}: the parser or the appendix is broken"]
    if not code:
        return ["found no host under src/Services or src/BFF: the parser or the tree is broken"]

    owed, problems = read_owed(owed_path.read_text(encoding="utf-8") if owed_path.exists() else "")

    for name in sorted(set(code) - set(table)):
        problems.append(f"{name} is a host under src/ and has no row in §3.2's table")
    removed, unheard, malformed = read_removed(removed_path)
    problems += malformed
    for name in sorted(set(table) - set(code) - removed):
        problems.append(f"§3.2's {name} row names no host under src/Services or src/BFF")
    for name in sorted(removed - (set(table) - set(code))):
        problems.append(f"removed.txt says {name} is gone with its row still in §3.2, and it is not so: delete the line")

    for name, event in sorted(unheard):
        if name not in code or event in code[name].consumes or event not in table.get(name, Host()).consumes:
            problems.append(f"removed.txt says {name} consumes {event} by §3.2 alone, and it is not so: delete the line")

    used: set[tuple[str, str, str]] = set()
    for name in sorted(set(table) & set(code)):
        for column in COLUMNS:
            stated, built = table[name].column(column), code[name].column(column)
            for missing in sorted(stated - built):
                if column == "consumes" and (name, missing) in unheard:
                    continue
                if (name, column, missing) in owed:
                    used.add((name, column, missing))
                    continue
                problems.append(f"§3.2's {name} row {column} {missing} and the code does not")
            for extra in sorted(built - stated):
                problems.append(f"{name}'s code {column} {extra} and §3.2's {name} row does not say so")

    for stale in sorted(owed - used):
        problems.append(
            f"owed.txt says {stale[0]} {stale[1]} {stale[2]} is unbuilt, and it is no longer a difference: "
            "delete the line")

    # §3.2's closure paragraph, both directions, over the table itself.
    publishers: dict[str, list[str]] = {}
    for name, row in table.items():
        for event in row.publishes:
            publishers.setdefault(event, []).append(name)
    consumed = {event for row in table.values() for event in row.consumes}
    for event in sorted(consumed):
        if len(publishers.get(event, [])) != 1:
            problems.append(f"§3.2 has {event} consumed and published by {sorted(publishers.get(event, []))}, "
                            "not exactly one row")
    outside, malformed = read_outside(outside_path.read_text(encoding="utf-8") if outside_path.exists() else "")
    problems += malformed
    unread = {(name, event) for event in set(publishers) - consumed for name in publishers[event]}
    for event in sorted({event for _, event in unread - outside}):
        problems.append(f"§3.2 has {event} published by {publishers[event]} and consumed by no row")
    for name, event in sorted(outside - unread):
        problems.append(
            f"outside.txt says {name} publishes {event} for a consumer outside this repository, and §3.2 has {name} "
            "publish no such event, or a row consume it: delete the line")
    return problems


def report(root: Path = ROOT) -> dict[str, dict[str, list[str]]]:
    """The table the code implies, the machine-readable form a sibling's broker map compares with."""
    return {name: {column: sorted(host.column(column)) for column in COLUMNS}
            for name, host in read_code(root).items()}


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)
    sub.add_parser("check", help="§3.2's table matches the code and closes in both directions")
    sub.add_parser("report", help="print the table the code implies, as JSON")
    args = parser.parse_args(argv[1:])

    if args.command == "report":
        print(json.dumps(report(), indent=2))
        return 0
    if code := fail(check()):
        return code
    print("messaging-gate: §3.2's table matches what every host publishes, consumes and accepts.")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
