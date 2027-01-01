"""A removed service out of the alerts, their promtool cases, the dashboards, the runbooks and the game days.

ADR-448. The metrics no source publishes once the service is gone decide what goes, read as the observability gate
reads them, so what is cut here is what that gate would refuse.
"""

from __future__ import annotations

import importlib.util
import json
import re
from pathlib import Path
from types import ModuleType

from ci_files import block_end, indent
from scaffold import Names, ScaffoldError, read, restore

TOOL_ROOT = Path(__file__).resolve().parents[2]
GATE = "deploy/observability/check.py"
LOADED = "deploy/observability/alerts/platform-alerts.yaml"
AWAITING = "deploy/observability/alerts/awaiting-signal.yaml"
CASES = "deploy/observability/alerts/platform-alerts.test.yaml"
DASHBOARDS = "deploy/observability/dashboards"
OWED_SIGNALS = "deploy/observability/README.md"
REMOVED = "deploy/observability/removed-runbooks.txt"
RUNBOOKS = "docs/runbooks"
SCENARIOS = "tools/game-day/scenarios"
COVERAGE = "tools/game-day/runbook_coverage.py"
COVERAGE_SUITE = "tools/game-day/test_coverage.py"

REMOVED_HEADING = """\
# Runbooks tools/remove-service deleted with a service, which 13-observability.md still names: the tool edits no
# chapter (ADR-448). Take the runbook's rows out of the chapter, then its line out of here; check 9 refuses a line
# the chapter no longer needs.
"""

ALERT = re.compile(r"^ *- alert: (?P<name>\S+)$")
GROUP = re.compile(r"^  - name: ")
SERIES = re.compile(r"^ *- series: (?P<metric>\w+)")
EXPRESSION = re.compile(r"^ *- expr: ")
SAMPLE = re.compile(r"""^ *- labels: '\{alertname="(?P<name>\w+)"\}'$""")
ALERT_NAME = re.compile(r'(?P<open>alertname=~?")(?P<names>[^"]+)(?P<close>")')
LABEL_ENTRY = re.compile(r'^    \("(?P<metric>\w+)", "(?P<label>\w+)"\): \[$')
EXCUSED = re.compile(r'^    "(?P<name>[\w.-]+\.md)": (?P<reason>.*)$')
CONSTANT = re.compile(r"[A-Z][A-Z_]+")


def load_gate(repo_root: Path) -> ModuleType | None:
    """This checkout's observability gate, aimed at a tree that has one: `--repo-root` chooses no Python to run."""
    source = TOOL_ROOT / GATE
    if not source.is_file() or not (repo_root / GATE).is_file():
        return None
    spec = importlib.util.spec_from_file_location("observability_check", source)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    module.ROOT = repo_root
    return module


def is_under(path: str, gone: list[str]) -> bool:
    """Whether the path is one of those removed, or inside one."""
    return path in gone or path.startswith(tuple(f"{tree}/" for tree in gone))


def gone_series(gate: ModuleType, repo_root: Path, gone: list[str]) -> set[str]:
    """What the sources publish today less what they publish without the removed trees."""
    sources = gate.instrument_sources(repo_root)
    before = gate.declared_instruments()
    gate.instrument_sources = lambda root: [
        (path, text) for path, text in sources if not is_under(path.relative_to(repo_root).as_posix(), gone)
    ]
    return before - gate.declared_instruments()


def cut_block(lines: list[str], start: int) -> None:
    """The block, the comment that opens it, and the blank line that set it apart, the one above for the last."""
    end = block_end(lines, start)
    first = start
    while first > 0 and lines[first - 1].startswith(" " * indent(lines[start]) + "#"):
        first -= 1
    del lines[first:end]
    if first < len(lines) - 1 and not lines[first]:
        del lines[first]
    elif first > 0 and not any(lines[first:]) and not lines[first - 1]:
        del lines[first - 1]


def cut_where(lines: list[str], pattern: re.Pattern[str], goes) -> None:
    """Each block the pattern opens and `goes` accepts, last first so an index stays true."""
    for start in reversed([i for i, line in enumerate(lines) if pattern.match(line)]):
        if goes(start):
            cut_block(lines, start)


def without_rules(lines: list[str], alerts: set[str]) -> None:
    """Each alert, and each group that has no other."""
    cut_where(lines, ALERT, lambda at: ALERT.match(lines[at])["name"] in alerts)

    def is_empty(at: int) -> bool:
        rest = [line for line in lines[at + 1:] if line.strip()]
        return rest[:1] == ["    rules:"] and (len(rest) == 1 or indent(rest[1]) <= indent(lines[at]))

    cut_where(lines, GROUP, is_empty)


def without_case_parts(case: list[str], alerts: set[str], gone: set[str]) -> list[str]:
    """One promtool case less the series and the expectations of what went; empty when it expects nothing more."""
    def is_idle(at: int) -> bool:
        """An expression over cut alerts alone, or one whose every expected sample was a cut alert's."""
        if (named := ALERT_NAME.search(case[at])) is not None:
            return set(named["names"].split("|")) <= alerts
        body = case[at:block_end(case, at)]
        return any(line.strip() == "exp_samples:" for line in body) and not any("value:" in line for line in body)

    cut_where(case, SERIES, lambda at: SERIES.match(case[at])["metric"] in gone)
    cut_where(case, SAMPLE, lambda at: SAMPLE.match(case[at])["name"] in alerts)
    cut_where(case, EXPRESSION, is_idle)
    if not any(EXPRESSION.match(line) for line in case):
        return []
    return [
        ALERT_NAME.sub(
            lambda m: m["open"] + "|".join(name for name in m["names"].split("|") if name not in alerts) + m["close"],
            line)
        for line in case
    ]


def without_cases(lines: list[str], alerts: set[str], gone: set[str]) -> None:
    """Each case, a `- name:` of its own, less what went."""
    for start in reversed([i for i, line in enumerate(lines) if GROUP.match(line)]):
        end = block_end(lines, start)
        case = lines[start:end]
        edited = without_case_parts(list(case), alerts, gone)
        if not edited:
            cut_block(lines, start)
        elif edited != case:
            lines[start:end] = edited


def without_panels(gate: ModuleType, relative: str, text: str, gone: set[str]) -> str:
    """Each panel that reads a series that went, and each row left with none; the rest stay as they were written."""
    lines = text.split("\n")
    opens = [i for i, line in enumerate(lines) if line == "    {"]
    blocks = [(start, next(i for i in range(start, len(lines)) if lines[i] in ("    }", "    },"))) for start in opens]
    panels = [json.loads("\n".join(lines[start:end + 1]).removesuffix(",")) for start, end in blocks]
    if panels != json.loads(text)["panels"]:
        raise ScaffoldError(f"{relative}: its panels are not one object each at four spaces, so none can be cut")

    def reads_what_went(panel: dict) -> bool:
        return any(gate.metrics_in(target.get("expr", "")) & gone for target in panel.get("targets", []))

    dropped = {i for i, panel in enumerate(panels) if reads_what_went(panel)}
    if not dropped:
        return text
    rows = [i for i, panel in enumerate(panels) if panel["type"] == "row"]
    for row, following in zip(rows, [*rows[1:], len(panels)]):
        if (under := set(range(row + 1, following))) and under <= dropped:
            dropped.add(row)
    kept = ["\n".join(lines[start:end]) + "\n    }" for i, (start, end) in enumerate(blocks) if i not in dropped]
    return "\n".join([*lines[:blocks[0][0]], ",\n".join(kept), *lines[blocks[-1][1] + 1:]])


def without_scripts(lines: list[str], runbooks: set[str]) -> None:
    """Each deleted runbook's reason for having no script, and a constant only those reasons used."""
    constants: set[str] = set()

    def goes(at: int) -> bool:
        entry = EXCUSED.match(lines[at])
        if entry["name"] in runbooks:
            constants.update(CONSTANT.findall(entry["reason"].split('"')[0]))
            return True
        return False

    cut_where(lines, EXCUSED, goes)
    for name in constants:
        if sum(bool(re.search(rf"\b{name}\b", line)) for line in lines) == 1:
            cut_where(lines, re.compile(rf"^{name} = "), lambda at: True)


def without_alerts(repo_root: Path, names: Names, gone: list[str]) -> tuple[dict[str, str], list[str]]:
    """The edited files and the deleted ones, for a tree that has the observability gate."""
    gate = load_gate(repo_root)
    if gate is None:
        return {}, []
    series = gone_series(gate, repo_root, gone)
    loaded, awaiting = gate.parse_rules(repo_root / LOADED), gate.parse_rules(repo_root / AWAITING)
    # Nothing publishes what an awaiting rule reads, so its metric's own name says whose it is.
    cut = [rule for rule in loaded if gate.metrics_in(rule["expr"]) & series] + [
        rule for rule in awaiting
        if any(metric.startswith(f"{names.lower}_") for metric in gate.metrics_in(rule["expr"]))
    ]
    alerts = {rule["alert"] for rule in cut}
    runbooks = {Path(rule["runbook"]).name for rule in cut} - {
        Path(rule["runbook"]).name for rule in [*loaded, *awaiting] if rule["alert"] not in alerts
    }
    modules = {name.removesuffix(".md").replace("-", "_") for name in runbooks}
    edits: dict[str, str] = {}

    def edit(relative: str, change) -> None:
        if not (repo_root / relative).is_file():
            return
        text, newline = read(repo_root, relative)
        lines = text.split("\n")
        change(lines)
        if (edited := "\n".join(lines)) != text:
            edits[relative] = restore(edited, newline)

    def without_lines(pattern: str):
        def change(lines: list[str]) -> None:
            lines[:] = [line for line in lines if not re.search(pattern, line)]
        return change

    def without_label_values(lines: list[str]) -> None:
        cut_where(
            lines,
            LABEL_ENTRY,
            lambda at: any(
                is_under(f"src/{path}", gone)
                for path, _ in gate.LABEL_VALUES.get(LABEL_ENTRY.match(lines[at]).groups(), [])))

    edit(GATE, without_label_values)
    for path in sorted((repo_root / DASHBOARDS).glob("*.json")):
        relative = f"{DASHBOARDS}/{path.name}"
        edit(
            relative,
            lambda lines: lines.__setitem__(
                slice(None),
                without_panels(gate, relative, "\n".join(lines), series).split("\n")))
    if not alerts:
        return edits, []

    for relative in (LOADED, AWAITING):
        edit(relative, lambda lines: without_rules(lines, alerts))
    edit(CASES, lambda lines: without_cases(lines, alerts, series))
    edit(OWED_SIGNALS, without_lines(rf"^\| `(?:{'|'.join(sorted(alerts))})` \|"))
    if not runbooks:
        return edits, []

    one_of = "|".join(re.escape(name) for name in sorted(runbooks))
    for path in sorted((repo_root / RUNBOOKS).glob("*.md")):
        if path.name == "README.md":
            edit(f"{RUNBOOKS}/{path.name}", without_lines(rf"^\|.*\]\((?:{one_of})\)"))
        elif path.name not in runbooks:
            # The words of a link stay without it, since the sentence around it does.
            edit(
                f"{RUNBOOKS}/{path.name}",
                lambda lines: lines.__setitem__(
                    slice(None),
                    re.sub(rf"\[([^\]\[]*)\]\((?:{one_of})(?:#[^)]*)?\)", r"\1", "\n".join(lines)).split("\n")))
    edit(COVERAGE, lambda lines: without_scripts(lines, runbooks))
    edit(COVERAGE_SUITE, without_lines(rf'^ +"(?:{"|".join(sorted(modules))})",$'))

    already = gate.removed_runbooks(repo_root / REMOVED)
    edits[REMOVED] = REMOVED_HEADING + "".join(f"{name}\n" for name in sorted(already | runbooks))
    deleted = [f"{RUNBOOKS}/{name}" for name in sorted(runbooks)]
    scripts = [f"{SCENARIOS}/{module}.py" for module in sorted(modules)]
    return edits, [*deleted, *(script for script in scripts if (repo_root / script).is_file())]
