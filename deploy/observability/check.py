#!/usr/bin/env python3
"""Gate for deploy/observability and docs/runbooks: §13.9's pairing of alert and runbook, and §13.6's signal behind
every condition. README.md, The gate, owns the numbered checks.

    py -3.14 deploy/observability/check.py"""

from __future__ import annotations

import functools
import json
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "workflow_paths"))
import workflow_paths  # noqa: E402  (ADR-132 holds the workflow-filter checks there)

ROOT = Path(__file__).resolve().parents[2]
OBSERVABILITY = ROOT / "deploy" / "observability"
RUNBOOKS = ROOT / "docs" / "runbooks"
WORKFLOW_PATH = ".github/workflows/observability.yml"
WORKFLOW = ROOT / WORKFLOW_PATH

LOADED_RULES = OBSERVABILITY / "alerts" / "platform-alerts.yaml"
AWAITING_RULES = OBSERVABILITY / "alerts" / "awaiting-signal.yaml"
DOCKERFILE = OBSERVABILITY / "Dockerfile"
REMOVED_RUNBOOKS = OBSERVABILITY / "removed-runbooks.txt"
CHAPTER = ROOT / "docs" / "backend-architecture" / "13-observability.md"
CORRELATION_MIDDLEWARE = ROOT / "src" / "BuildingBlocks" / "Common.Web" / "CorrelationIdExtensions.cs"
SCOPE_KEY = re.compile(r"BeginScope\(new Dictionary<string, object> \{ \[\"(\w+)\"\]")

# The names a LogQL expression compares with a string that holds the correlation_id variable, in either quoting.
COMPARED_WITH_THE_ID = re.compile(r"(\w+)\s*(?:=~|!=|!~|=)\s*[\"`][^\"`]*\$\{?correlation_id\b")

# EVERY PATH OUTSIDE deploy/observability THAT THIS SCRIPT READS, declared once.
#
# The workflow's path filter must cover each of them, or a change to one is a
# green pull request that skips the gate watching it. deploy/helm/smoke.sh
# learned this three times over and ended it the same way: declare the list
# beside the reads and assert the other copy matches. Check 7 is that assertion.
SOURCE_INPUTS = [
    "src",
    "docs/runbooks",
    "docs/backend-architecture/13-observability.md",
    workflow_paths.HOME,
    # Not read here: the workflow's promtool job takes its image from it.
    "deploy/compose/infrastructure.yml",
    # Nor this: the workflow's stress suite reads it.
    "deploy/compose/docker-compose.stress.yml",
]

# The one file under docs/runbooks that is not a runbook. Declared rather than
# pattern-matched, so a second non-runbook file has to be argued for.
NOT_A_RUNBOOK = {"README.md"}

# The k6 runs, a directory each: an engine of the same name, and the journey it drives.
LOAD_RUNS = ("slo", "stress")
GATEWAY_ROUTES = "src/Gateway/Gateway.Api/appsettings.json"

# Runbooks a MORE THAN ONE rule may name, each with the reason. §13.9 requires
# every alert to have a runbook and every runbook an alert; it does not require
# one-to-one, and "exactly one" was this gate's own invention.
#
# The allowance is declared rather than dropped, because the usual cause of two
# rules sharing a runbook is a copy-paste that wanted a second procedure — and
# a check that silently permits it is one fewer place that notices.
SHARED_RUNBOOKS = {
    "error-rate.md":
        "ErrorRateGateway and ErrorRateService are one condition split by "
        "§13.8's ownership — gateway 5xx is Platform's, a service's is its "
        "team's, and a static owner label on one rule routes both to whoever "
        "it names. The procedure is the same, and it branches on which fired.",
    "queue-backlog.md":
        "QueueBacklogGrowing and DeliveryLagHigh are one condition read from "
        "opposite ends — messages waiting on the broker, and messages reaching "
        "their consumer late — and both are answered by deciding whether "
        "arrival rose or service fell. QueueWithoutConsumer is the lookalike "
        "that procedure rules out first, a consumer that is not there.",
}

# Metrics that no C# file declares because nothing in this solution declares
# them — each is published by an exporter or an instrumentation package that is
# part of the target deployment. A name that is neither found in C# nor listed
# here is a typo, which is the entire point of keeping this list short.
# Each carries its kind, so the same exact-series rule applies to them as to the
# solution's own instruments — a name plus a suffix that kind never exports is
# still a typo, wherever it is published from.
EXTERNAL_METRICS = {
    "http_server_request_duration_seconds": (
        "Histogram",
        "ASP.NET Core instrumentation, enabled in §13.2; Common.Web's RequestMetricTags adds the last two labels",
        {"service_name", "http_route", "http_response_status_code", "http_response_streamed", "rpc_grpc_status_code"}),
    "rabbitmq_queue_messages": (
        "Gauge",
        "the broker's rabbitmq_prometheus plugin, per-object, scraped "
        "by §14.1's collector; §13.6's error-queue, skipped-queue "
        "and queue-backlog alerts read it",
        {"queue"}),
    "rabbitmq_queue_consumers": ("Gauge", "the same plugin, per-object — how many consumers a queue has", {"queue"}),
    "kube_deployment_spec_replicas": (
        "Gauge",
        "kube-state-metrics — zero on a release ADR-104 suspends",
        {"namespace", "deployment"}),
    "kube_job_failed": (
        "Gauge",
        "kube-state-metrics — the Job's Failed CONDITION, which is "
        "retries exhausted. `kube_job_status_failed` counts failed "
        "pods and goes above zero mid-retry under `backoffLimit: 2`",
        {"namespace", "job_name", "condition"}),
    "kube_job_created": (
        "Gauge",
        "kube-state-metrics — which migration Job of a workload is the newest",
        {"namespace", "job_name"}),
    "kube_job_status_start_time": (
        "Gauge",
        "kube-state-metrics — the stuck half of §13.6's migration alert",
        {"namespace", "job_name"}),
    "kube_job_status_completion_time": (
        "Gauge",
        "kube-state-metrics — present once a Job has succeeded",
        {"namespace", "job_name"}),
}

# An external metric's labels stand third in its entry above, since no C# here writes them for check 11 to find.

# Labels whose values come from outside this source, a route, a queue or a host's name, so a matcher over one is
# held to the label alone, as is a bucket's `le`. Every other label compared needs its values in LABEL_VALUES.
OPEN_LABELS = {
    "service_name",
    "queue",
    "http_route",
    "http_response_status_code",
    "rpc_grpc_status_code",
    "request",
    "job_name",
    "condition",
    "deployment",
    "le",
}

CONSTANTS = r'const string \w+ = "([^"]+)"'

# (instrument, label) to the (file under src, pattern) pairs that find every value the code records there. The
# values are read and never copied, so a renamed constant fails the rule that still matches the old spelling.
LABEL_VALUES = {
    ("http_server_request_duration_seconds", "http_response_streamed"): [
        ("BuildingBlocks/Common.Web/RequestMetricTags.cs", r'\(Streamed, "([^"]+)"\)')],
    ("outbox_oldest_age", "lane"): [
        ("BuildingBlocks/Common.Application/OutboxLane.cs", r"^\s+(\w+),?\s*$")],
    ("outbox_delivery_duration", "outcome"): [
        (
            "BuildingBlocks/Common.Infrastructure.Messaging/Outbox/OutboxDispatcher.cs",
            r'OutboxDelivered\(\w+, "([^"]+)"')],
    ("receipts_ended", "outcome"): [
        ("Services/Receipts/Receipts.Infrastructure/Fiscal/FiscalMetrics.cs", r'ReceiptState\.\w+ => "([^"]+)"')],
    ("payments_reconciliation", "outcome"): [
        ("Services/Payments/Payments.Application/Reconciliation/ReconciliationOutcomes.cs", CONSTANTS),
        (
            "Services/Payments/Payments.Infrastructure/Reconciliation/ReconciliationWorker.cs",
            r'const string Fault = "([^"]+)"')],
    ("payments_notifications", "outcome"): [
        (
            "Services/Payments/Payments.Api/Endpoints/NotificationMetrics.cs",
            r'const string (?!MeterName|UnknownChannel)\w+ = "([^"]+)"')],
    # The other channels are configuration's, and the rules exclude this one alone.
    ("payments_notifications", "channel"): [
        (
            "Services/Payments/Payments.Api/Endpoints/NotificationMetrics.cs",
            r'const string UnknownChannel = "([^"]+)"')],
    ("payments_captures", "outcome"): [
        ("Services/Payments/Payments.Application/Intents/TakeCapture/TakeCaptureCommand.cs", CONSTANTS)],
}

# The cache row has no predicate here: it is owed an instrument, and a host calling `AddRedisConnections`
# publishes none, because the pinned HybridCache has no `Meter` (`awaiting-signal.yaml` records the read).
# Gating on the consumer would move a rule that cannot fire into the loaded file. A bridge written here is a
# `Create*` call check 5 sees; a package release that publishes a `Meter` is invisible to this gate (§13.6).

# Services that host §9.4's dispatcher and publish NO outbox gauges, each with
# the reason. Check 8 requires an entry here for every such service, so the
# absence is a decision somebody argued rather than a dashboard nobody noticed
# was empty.
#
# The four loaded outbox alerts group `by (service_name)` and read gauges only
# a service that registers OutboxMetrics publishes. A dispatcher-hosting
# service that does not register it is the silent case §13.6 spends its
# callout on.
OUTBOX_METRICS_EXEMPT: dict[str, str] = {}

# PromQL keywords that survive the stripping below and are not metric names.
PROMQL_KEYWORDS = {
    "and",
    "or",
    "unless",
    "by",
    "without",
    "on",
    "ignoring",
    "group_left",
    "group_right",
    "offset",
    "bool",
    "le",
    "inf",
    "nan",
    "start",
    "end",
}

# Suffixes the OpenTelemetry Prometheus exporter appends. Stripped
# progressively when matching a PromQL name back to a C# instrument, because
# `request.duration` with unit `s` is exported as
# `request_duration_seconds_bucket`.
# UCUM units the OpenTelemetry Prometheus exporter turns into a name suffix.
# An annotation unit — anything in braces, like `{message}` — is dropped.
UNIT_SUFFIX = {"s": "_seconds", "By": "_bytes", "1": "_ratio"}

# The generic argument is OPTIONAL, and that is not tidiness. CreateHistogram
# and CreateCounter are always written `<double>` / `<long>`, but
# CreateObservableGauge infers its type from the callback and is written with no
# type argument at all — so a pattern requiring `<...>` finds the histograms,
# finds the counters, and silently misses every gauge §13.6 added. It did, on
# the first run of this gate, and the symptom was four correct alerts reported
# as having no signal.
#
# The KIND is captured too, because a metric's exported series depend on it: a
# histogram exports `_bucket`/`_count`/`_sum`, a counter `_total`, a gauge the
# bare name. Matching on a stripped prefix instead — which this did until
# Copilot's sixth round — accepts `outbox_pending_count_total` for a gauge that
# exports no `_total` series at all, so check 4 could certify an alert that
# queries a name nothing writes. The whole point of check 4 is that it cannot.
INSTRUMENT = re.compile(
    r"Create(Observable)?(Histogram|Counter|Gauge|UpDownCounter)"
    # The arguments read a string whole, since strip_comments keeps strings and a description may hold a `;`.
    r"\s*(?:<[^>]+>)?\s*\(\s*\"([^\"]+)\"((?:\"(?:[^\"\\]|\\.)*\"|[^;\"])*?)\)\s*;",
    re.DOTALL)

# Every instrument call, read or not, so a call INSTRUMENT cannot read is counted rather than dropped.
INSTRUMENT_CALL = re.compile(r"Create(?:Observable)?(?:Histogram|Counter|Gauge|UpDownCounter)\s*(?:<[^>]+>)?\s*\(")

STRING = re.compile(r"\"(?:[^\"\\]|\\.)*\"")
NAMED = re.compile(r"(\w+)\s*:(?!:)")
GENERIC = re.compile(r"(?<=\w)<[^<>;()]*(?:<[^<>;()]*>[^<>;()]*)*>")


def top_level_arguments(rest: str) -> list[str] | None:
    """The arguments after an instrument's name, split where no bracket, generic or string encloses; None
    when the name is more than its literal or the arguments do not close where INSTRUMENT ended them."""
    arguments, current, depth, i = [], "", 0, 0
    while i < len(rest):
        enclosed = STRING.match(rest, i) or GENERIC.match(rest, i)
        if enclosed:
            current += enclosed.group(0)
            i = enclosed.end()
            continue
        char = rest[i]
        depth += (char in "([{") - (char in ")]}")
        if depth < 0:
            return None
        if char == "," and depth == 0:
            arguments.append(current.strip())
            current = ""
        else:
            current += char
        i += 1
    arguments.append(current.strip())
    # Anything between the name and the first comma, `+ Suffix` or `.ToLower()`, would make the name a misreading.
    return arguments[1:] if depth == 0 and not arguments[0] else None


failures: list[str] = []


def fail(message: str) -> None:
    failures.append(message)


# ----------------------------------------------------------------- parsing --


def read(path: Path) -> str:
    # newline="" is deliberately absent: this reads text and never asserts on
    # line endings, so universal newlines is what is wanted. .gitattributes
    # pins this tree to LF for the tools that DO care.
    return path.read_text(encoding="utf-8")


def strip_comments(text: str) -> str:
    """C# source with every comment blanked out and every string left intact.

    **A regex over raw source counts a commented-out instrument as a live
    publisher**, and that is the one direction check 4 must not fail in: it
    would certify a loaded alert whose instrument does not exist at runtime,
    which is the silent gap this whole file exists to close. So comments go
    before the scan — and only comments, because an instrument's name is a
    string literal and blanking strings would leave nothing to find.

    Whitespace replaces each comment character rather than nothing, so a `;`
    inside a comment cannot join two statements INSTRUMENT then reads as one.

    **`#if false` is NOT covered, and is named here rather than half-handled.**
    Excluding a disabled region means evaluating C# preprocessor conditionals —
    defined symbols, `#elif`, nesting — which is a compiler and not a scanner.
    `src/` contains no `#if` today, so the residual is a shape nobody has yet
    written; a `Create` call inside one would still be counted.
    """
    out: list[str] = []
    i, n = 0, len(text)
    while i < n:
        ch = text[i]

        if text.startswith("//", i):
            while i < n and text[i] != "\n":
                out.append(" ")
                i += 1
            continue

        if text.startswith("/*", i):
            close = text.find("*/", i + 2)
            end = n if close < 0 else close + 2
            out.append("".join(c if c == "\n" else " " for c in text[i:end]))
            i = end
            continue

        # A raw string literal closes on a quote run of its own length, so the
        # opening run is measured rather than assumed to be three. OutboxStats
        # composes its SQL in one, and an unmeasured fence would swallow the
        # rest of that file.
        if text.startswith('"""', i):
            fence = 0
            while i + fence < n and text[i + fence] == '"':
                fence += 1
            close = text.find('"' * fence, i + fence)
            end = n if close < 0 else close + fence
            out.append(text[i:end])
            i = end
            continue

        if text.startswith('@"', i):
            j = i + 2
            while j < n:
                if text[j] != '"':
                    j += 1
                elif text.startswith('""', j):
                    j += 2
                else:
                    j += 1
                    break
            out.append(text[i:j])
            i = j
            continue

        if ch in ('"', "'"):
            j = i + 1
            while j < n:
                if text[j] == "\\":
                    j += 2
                elif text[j] == ch:
                    j += 1
                    break
                else:
                    j += 1
            out.append(text[i:j])
            i = j
            continue

        out.append(ch)
        i += 1

    return "".join(out)


def parse_rules(path: Path) -> list[dict[str, object]]:
    """Extract alert name, expression and runbook from a Prometheus rules file.

    A regex rather than a YAML parser, because the stdlib has none and this
    gate refuses dependencies for the reason the licence gate does. The shape
    it accepts is narrow — `- alert:`, `expr:` and `runbook_url:` — and check 6
    fails loudly if a rule comes back without an expression, so a file this
    cannot read is a red gate rather than a silent pass.
    """
    rules: list[dict[str, object]] = []
    current: dict[str, object] | None = None
    expr_lines: list[str] = []
    in_expr = False
    expr_indent = 0

    for raw in read(path).splitlines():
        line = raw.rstrip()
        stripped = line.strip()

        match = re.match(r"-\s*alert:\s*(\S+)", stripped)
        if match:
            if current is not None:
                current["expr"] = " ".join(expr_lines)
                rules.append(current)
            current = {"alert": match.group(1), "expr": "", "runbook": None}
            expr_lines = []
            in_expr = False
            continue

        if current is None or stripped.startswith("#"):
            continue

        match = re.match(r"expr:\s*(.*)$", stripped)
        if match:
            rest = match.group(1).strip()
            if rest in ("|", ">-", ">", "|-"):
                in_expr = True
                expr_indent = len(line) - len(line.lstrip())
            else:
                expr_lines.append(rest)
                in_expr = False
            continue

        match = re.match(r"runbook_url:\s*(\S+)", stripped)
        if match:
            current["runbook"] = match.group(1).strip("\"'")
            in_expr = False
            continue

        # YAML's own rule: the block ends at the first line indented no deeper
        # than its key, so a PromQL line opening `- ` is a subtraction, kept.
        if in_expr and stripped:
            if len(line) - len(line.lstrip()) <= expr_indent:
                in_expr = False
            else:
                expr_lines.append(stripped)

    if current is not None:
        current["expr"] = " ".join(expr_lines)
        rules.append(current)

    return rules


def metrics_in(expression: str) -> set[str]:
    """Metric names referenced by a PromQL expression.

    Everything that is not a metric name is removed first — quoted strings,
    label matchers, durations, and the label lists after by/without/on/ignoring
    — and what survives that is an identifier not followed by `(`. Function
    names are excluded for free, because a function is always followed by one.
    """
    text = expression
    text = re.sub(r"\"[^\"]*\"|'[^']*'", " ", text)
    text = re.sub(r"\{[^}]*\}", " ", text)
    text = re.sub(r"\[[^\]]*\]", " ", text)

    # Duration literals OUTSIDE a range selector, which the bracket strip above
    # does not reach — `offset 1w`, `offset 5m`. The number is not an identifier
    # so the tokeniser skips it, and the unit is left behind as a metric called
    # `w`, which check 4 would reject in BusinessVolumeDrop's week-old baseline.
    text = re.sub(r"\b\d+(?:ms|[smhdwy])\b", " ", text)
    text = re.sub(r"\b(?:by|without|on|ignoring|group_left|group_right)\s*\([^)]*\)", " ", text)

    found = set()
    for token in re.finditer(r"[A-Za-z_][A-Za-z0-9_]*", text):
        name = token.group(0)
        # The WHOLE remainder, left-stripped — not one character of it. Reading
        # a single character means `sum (…)`, with the `by (…)` group already
        # removed, looks like a metric called `sum`: the next character is a
        # space, and a one-character slice has nothing left after stripping it.
        if text[token.end():].lstrip().startswith("("):
            continue
        if name in PROMQL_KEYWORDS:
            continue
        found.add(name)

    return found


def exported_series(name: str, kind: str, unit: str) -> set[str]:
    """The exact Prometheus series one instrument exports — no more.

    Dots become underscores, a UCUM unit becomes a suffix and an annotation unit
    is dropped, and then the KIND decides the rest. Nothing else is accepted:
    that is what stops a rule querying a name the instrument never writes.
    """
    base = name.replace(".", "_")
    suffix = UNIT_SUFFIX.get(unit, "")
    # The unit 1 names a gauge alone a ratio, and no suffix is written twice.
    if not base.endswith(suffix) and (suffix != "_ratio" or kind == "Gauge"):
        base += suffix

    if kind == "Histogram":
        return {f"{base}_bucket", f"{base}_count", f"{base}_sum"}
    if kind == "Counter":
        return {f"{base}_total"}

    return {base}                        # Gauge, UpDownCounter


@functools.lru_cache(maxsize=1)
def instrument_sources(root: Path) -> list[tuple[Path, str]]:
    """Each C# file under src that calls an instrument's constructor, comments blanked."""
    return [
        (source, text)
        for source in (root / "src").rglob("*.cs")
        if "/obj/" not in source.as_posix() and "/bin/" not in source.as_posix()
        and "Create" in (raw := read(source)) and INSTRUMENT_CALL.search(text := strip_comments(raw))
    ]


def declared_instruments() -> set[str]:
    """Every series this solution's own instruments export."""
    names: set[str] = set()
    for source, text in instrument_sources(ROOT):
        matches = list(INSTRUMENT.finditer(text))
        matched = {match.start() for match in matches}
        unread = sum(1 for call in INSTRUMENT_CALL.finditer(text) if call.start() not in matched)
        if unread:
            # A name passed by `name:` or a constant, or a call not ending its statement, would otherwise vanish.
            fail(f"{source.relative_to(ROOT).as_posix()}: {unread} instrument call(s) INSTRUMENT cannot read; "
                 "pass the name as the first argument, a string literal, and end the statement with the call's );")
        for match in matches:
            observable, kind, name, rest = match.groups()
            where = f"{source.relative_to(ROOT).as_posix()}: {name}"
            arguments = top_level_arguments(rest or "")
            if arguments is None:
                fail(f"{where}: its name is more than a literal, or its arguments do not close where INSTRUMENT "
                     "ends them, so it cannot be read")
                continue
            named = {m.group(1): a[m.end():].strip() for a in arguments if (m := NAMED.match(a))}
            # An observable's callback comes first; any positional argument after it is refused, as one is the unit.
            positional = [a for a in arguments[1 if observable else 0:] if not NAMED.match(a)]
            if positional:
                fail(f"{where} passes {positional[0]!r} by position; name it unit: or description:")
                continue
            unit = named.get("unit", '""')
            if not STRING.fullmatch(unit):
                fail(f"{where} passes unit {unit!r}, which is not a string literal the scan can read")
                continue
            unit = unit[1:-1]
            if unit and unit not in UNIT_SUFFIX and not (unit.startswith("{") and unit.endswith("}")):
                # A suffix this map does not know would name a series nobody writes, and check 4 would pass it.
                fail(f"{where} has unit {unit!r}, which UNIT_SUFFIX "
                     "does not map; teach it the exporter's suffix for that unit")
                continue

            # An observable counter still exports `_total`; `Observable` only
            # says how the value is produced, not what shape it has.
            names |= exported_series(name, kind, unit)

    return names


def external_series() -> set[str]:
    return {
        series
        for name, (kind, *_) in EXTERNAL_METRICS.items()
        for series in exported_series(name, kind, "")
    }


def is_published(metric: str, instruments: set[str]) -> bool:
    # An exact membership test on both sides. Nothing is stripped, because a
    # stripped name is a name nobody exports.
    return metric in instruments or metric in external_series()


# ------------------------------------------------------------------ checks --


def main() -> int:
    for path in (LOADED_RULES, AWAITING_RULES, RUNBOOKS, WORKFLOW, CHAPTER):
        if not path.exists():
            fail(f"missing: {path.relative_to(ROOT).as_posix()}")

    if failures:
        return report()

    loaded = parse_rules(LOADED_RULES)
    awaiting = parse_rules(AWAITING_RULES)
    every_rule = loaded + awaiting
    instruments = declared_instruments()


    runbooks = {
        path.name for path in RUNBOOKS.glob("*.md") if path.name not in NOT_A_RUNBOOK
    }

    # 6. THE GATE'S OWN SUBJECT, asserted before anything that relies on it.
    #    A parser that quietly returned nothing would pass every check below
    #    vacuously.
    if not loaded:
        fail("parsed no rules from platform-alerts.yaml — the parser, not the file")
    if not awaiting:
        fail("parsed no rules from awaiting-signal.yaml — the parser, not the file")
    if not runbooks:
        fail("found no runbooks in docs/runbooks")
    if not instruments:
        fail("found no instruments in src/**/*.cs — the INSTRUMENT pattern matched nothing")

    #    strip_comments is part of that subject, and it needs its own probe
    #    because only one of its two failure directions is caught above. A
    #    stripper that removed everything would empty `instruments` and fail
    #    there; a stripper that removed NOTHING restores the defect it was
    #    written for and leaves every check green. So both directions are
    #    asserted, on a sample rather than on the tree.
    #
    #    The sample is the shape that actually bit. Commenting a declaration out
    #    line-by-line is already invisible to INSTRUMENT — a `// ` at the head of
    #    the continuation lines breaks `\s*\(\s*"` — so the first probe tried
    #    reported the defect as absent. A block comment, and a whole call on one
    #    commented line, are the two that match and were counted.
    probe = strip_comments(
        'var a = "http://x/y";  // CreateCounter<long>("ghost.one");\n'
        '/* CreateCounter<long>("ghost.two"); */\n'
        'CreateCounter<long>("real.one");\n')
    stripped = {match.group(3) for match in INSTRUMENT.finditer(probe)}
    if stripped != {"real.one"}:
        fail(f"strip_comments: expected only the live instrument, found {sorted(stripped)}")
    if "http://x/y" not in probe:
        fail("strip_comments: a `//` inside a string literal was read as a comment")

    for rule in every_rule:
        if not rule["expr"]:
            fail(f"{rule['alert']}: no expression parsed")
        elif not metrics_in(str(rule["expr"])):
            fail(f"{rule['alert']}: expression parsed but no metric names found in it")

    if failures:
        return report()

    # 1. Every alert names a runbook, and that runbook exists.
    claimed: dict[str, list[str]] = {}
    for rule in every_rule:
        runbook = rule["runbook"]
        if not runbook:
            fail(f"{rule['alert']}: no runbook_url")
            continue

        name = str(runbook).rsplit("/", 1)[-1]
        if name not in runbooks:
            fail(f"{rule['alert']}: runbook_url names {name}, which is not in docs/runbooks")
        claimed.setdefault(name, []).append(str(rule["alert"]))

    # 2. Every runbook is named by an alert — the other direction, and the one
    #    a reviewer never checks by hand.
    for name in sorted(runbooks - set(claimed)):
        fail(f"docs/runbooks/{name}: no alert points at it (§13.9)")

    for name, alerts in sorted(claimed.items()):
        if len(alerts) > 1 and name not in SHARED_RUNBOOKS:
            fail(
                f"docs/runbooks/{name}: claimed by more than one alert — "
                f"{', '.join(alerts)}. Add it to SHARED_RUNBOOKS with a reason, or "
                f"give one of them its own procedure")

    # The other direction, so the allowance cannot outlive what it allows.
    for name in sorted(SHARED_RUNBOOKS.keys() - {k for k, v in claimed.items() if len(v) > 1}):
        fail(f"docs/runbooks/{name}: in SHARED_RUNBOOKS but no longer shared. Remove the entry")

    # 3. No alert is in both files.
    both = {str(r["alert"]) for r in loaded} & {str(r["alert"]) for r in awaiting}
    for name in sorted(both):
        fail(f"{name}: defined in both platform-alerts.yaml and awaiting-signal.yaml")

    # 4. Every metric a LOADED rule reads is published by something.
    for rule in loaded:
        for metric in sorted(metrics_in(str(rule["expr"]))):
            if not is_published(metric, instruments):
                fail(
                    f"{rule['alert']}: reads `{metric}`, which no C# instrument declares "
                    f"and EXTERNAL_METRICS does not list. A loaded rule with no signal is "
                    f"silent, and silence reads as health (§13.6)")

    # 5. Every metric an AWAITING rule reads is published by NOTHING. This is
    #    the self-clearing half: it goes red on the day the instrument lands.
    for rule in awaiting:
        for metric in sorted(metrics_in(str(rule["expr"]))):
            if is_published(metric, instruments):
                fail(
                    f"{rule['alert']}: reads `{metric}`, which now HAS a signal. "
                    f"Move this rule from awaiting-signal.yaml into platform-alerts.yaml")

    # 6. Every metric a dashboard panel reads is published. A panel over a
    #    metric nothing publishes draws a flat empty line, which reads as "no
    #    traffic" rather than as "this panel is broken" — the same trap as a
    #    silent alert, one artefact over.
    check_dashboards(instruments)

    # 11. Every label those rules and panels group by or match is one the metric is
    #     written with, and every value matched is one the code records.
    check_labels(loaded)

    # 8. Every service hosting the outbox dispatcher publishes outbox gauges,
    #    or is on a declared exemption with a reason. Checks 4 and 5 are about
    #    metric NAMES and cannot see a service missing from a series.
    check_outbox_metrics_per_service()

    # 9. §13.6's and §13.9's tables restate the runbook set in prose, and until
    #    now nothing read them — so the chapter could disagree with the files
    #    written from it and this gate would stay green, which is exactly what
    #    happened (#155).
    check_chapter_inventories(runbooks)

    # 12. Each load run asks for what the platform serves and publishes.
    check_load_runs(instruments)

    # 10. The published image holds the files judged above and no other.
    check_published_image()

    # 7. The workflow's triggers cover every path this script reads outside its
    #    own tree — asserted on BOTH triggers, because a merged change that
    #    skips the gate on `main` is the same defect one branch later.
    check_source_inputs_covers_reads()
    check_workflow_covers_inputs()

    return report()


def check_dashboards(instruments: set[str]) -> None:
    dashboards = sorted((OBSERVABILITY / "dashboards").glob("*.json"))

    if not dashboards:
        fail("found no dashboards in deploy/observability/dashboards")
        return

    for path in dashboards:
        try:
            document = json.loads(read(path))
        except json.JSONDecodeError as error:
            fail(f"{path.name}: not valid JSON — {error}")
            continue

        targets = [
            (data_source_type(target.get("datasource") or panel.get("datasource")), target)
            for panel in panels_in(document.get("panels", []))
            for target in panel.get("targets", [])
        ]

        # Subject again: a dashboard whose panels this cannot read would pass
        # the loop below by having nothing to check. Row panels carry no
        # targets, so the assertion is per FILE rather than per panel.
        if not any("expr" in target or "query" in target for _, target in targets):
            fail(f"{path.name}: no panel expressions found — the reader, not the file")
            continue

        compared: set[str] = set()
        for kind, target in targets:
            if kind == "prometheus":
                for metric in sorted(metrics_in(target.get("expr", ""))):
                    if not is_published(metric, instruments):
                        fail(
                            f"{path.name}: a panel reads `{metric}`, which no C# instrument "
                            f"declares and EXTERNAL_METRICS does not list")
            elif kind == "loki":
                compared.update(COMPARED_WITH_THE_ID.findall(target.get("expr", "")))
            elif kind != "tempo":
                # A source this cannot judge would otherwise pass unread.
                fail(f"{path.name}: a panel queries `{kind}`, which this gate has no check for")

        variables = document.get("templating", {}).get("list", [])
        check_variables(path.name, variables, instruments)
        if "correlation_id" in {v.get("name") for v in variables}:
            check_correlation_queries(path.name, compared)


# ----------------------------------------------------------------- labels --

SELECTOR = re.compile(r"(\w*)\s*\{([^}]*)\}")
MATCHER = re.compile(r'(\w+)\s*(?:=~|!~|!=|=)\s*"([^"]*)"')
GROUPING = re.compile(r"\b(by|without|on|ignoring|group_left|group_right)\s*\(([^)]*)\)")
RELABELLED = re.compile(r',\s*"(\w+)"\s*,\s*"[^"]*"\s*,\s*"(\w+)"\s*,\s*"[^"]*"\s*\)')
LABEL_LITERAL = re.compile(r'"(\w+(?:\.\w+)*)"')
SERIES_SUFFIX = r"(?:_seconds|_bytes|_ratio)?(?:_bucket|_count|_sum|_total)?"


def series_labels() -> dict[str, set[str]]:
    """Every published series to the labels it may carry.

    An instrument kept in a field carries the literals its own `Add` or `Record` statements name. An observable one
    is written by a callback this cannot follow, so it carries every literal of its file: the wider reading.
    """
    found: dict[str, set[str]] = {}
    for _, text in instrument_sources(ROOT):
        for match in INSTRUMENT.finditer(text):
            name, unit = match.group(3), re.search(r'unit:\s*"([^"]*)"', match.group(4) or "")
            field = re.search(r"(\w+)\s*=\s*\w+\.$", text[:match.start()])
            written = text if match.group(1) or field is None else " ".join(
                re.findall(rf"\b{field.group(1)}\.(?:Add|Record)\(.*?;", text, re.S))
            labels = {literal.replace(".", "_") for literal in LABEL_LITERAL.findall(written)} | {"service_name"}
            for series in exported_series(name, match.group(2), unit.group(1) if unit else ""):
                found[series] = labels
    for name, (kind, _, labels) in EXTERNAL_METRICS.items():
        found |= {series: labels for series in exported_series(name, kind, "")}
    return {series: labels | {"le"} if series.endswith("_bucket") else labels for series, labels in found.items()}


def label_values() -> dict[tuple[str, str], set[str]]:
    """LABEL_VALUES with each pattern run; one that finds nothing is a failure, never an empty set of values."""
    found: dict[tuple[str, str], set[str]] = {}
    for key, places in LABEL_VALUES.items():
        found[key] = set()
        for path, pattern in places:
            source = ROOT / "src" / path
            values = re.findall(pattern, strip_comments(read(source)), re.M) if source.exists() else []
            if not values:
                fail(f"LABEL_VALUES: {path} gives `{key[1]}` of {key[0]} no value; the pattern has lost its source")
            found[key].update(values)
    return found


def aggregated(expression: str, start: int, end: int) -> str:
    """What the aggregation whose `by (…)` spans start to end reads: the parentheses after it, or before it."""
    # Same length, so an offset holds: a parenthesis inside a string closes nothing.
    text = STRING.sub(lambda match: " " * len(match.group(0)), expression)
    after = len(text) - len(text[end:].lstrip())
    step, at = (1, after) if text[after:after + 1] == "(" else (-1, len(text[:start].rstrip()) - 1)
    depth, i = 0, at
    while 0 <= i < len(text):
        depth += (text[i] == "(") - (text[i] == ")")
        if depth == 0:
            break
        i += step
    return expression[min(at, i):max(at, i) + 1]


def joined(expression: str, match: re.Match[str]) -> list[str]:
    """The operands a join's label is asked of: both for `on`, and the one side `group_left` or `group_right` copies."""
    text = STRING.sub(lambda string: " " * len(string.group(0)), expression)
    depth = [0]
    for character in text:
        depth.append(depth[-1] + (character == "(") - (character == ")"))
    level = depth[match.start()]
    first = next((i for i in range(match.start(), 0, -1) if depth[i] < level), 0)
    last = next((i for i in range(match.end(), len(text)) if depth[i] < level), len(text))
    joins = [
        join.span() for join in GROUPING.finditer(expression, first, last)
        if join.group(1) in ("on", "ignoring") and depth[join.start()] == level
    ]
    # In a chain the first operand is the one whose series, and so whose labels, are left to join.
    left = expression[first:min([match.start()] + [start for start, _ in joins])]
    right = expression[match.end():min([last] + [start for start, _ in joins if start >= match.end()])]
    return {"on": [left, right], "group_left": [right], "group_right": [left]}[match.group(1)]


def label_problems(
    expression: str,
    labels: dict[str, set[str]],
    values: dict[tuple[str, str], set[str]],
    used: set[tuple[str, str]]
) -> list[str]:
    """What check 11 finds in one expression; `used` gains each LABEL_VALUES entry a matcher was judged by."""
    problems = []
    # A panel's `$variable` stands for whatever was picked, so nothing is asked of it.
    for metric, matchers in SELECTOR.findall(expression):
        if not metric:
            problems.append(f"selects `{{{matchers}}}` with no metric name before it, which this gate cannot judge")
            continue
        for label, compared in MATCHER.findall(matchers):
            if label not in labels.get(metric, {label}):
                problems.append(f"matches `{label}` on `{metric}`, which is not written with it")
                continue
            if label in OPEN_LABELS or "$" in compared or not compared:
                continue
            key = next((k for k in values if k[1] == label and re.fullmatch(k[0] + SERIES_SUFFIX, metric)), None)
            if key is None:
                problems.append(f"compares `{label}` of `{metric}`, whose values LABEL_VALUES does not find")
                continue
            used.add(key)
            for one in compared.split("|"):
                if not any(re.fullmatch(one, value) for value in values[key]):
                    problems.append(f"matches `{label}` of `{metric}` with `{one}`, a value nothing records")

    read_from = [(source, expression) for _, source in RELABELLED.findall(expression)]
    for match in GROUPING.finditer(expression):
        if match.group(1) in ("by", "without"):
            scopes = [aggregated(expression, *match.span())]
        elif match.group(1) == "ignoring":
            scopes = [expression]        # a label one side alone carries is why it is ignored
        else:
            scopes = [operand for operand in joined(expression, match) if metrics_in(operand)]
        read_from += [(name.strip(), scope) for name in match.group(2).split(",") if name.strip() for scope in scopes]
    for label, scope in read_from:
        metrics = metrics_in(scope)
        # A name nothing publishes is checks 4 and 6's finding, not a label's.
        relabelled = {target for target, _ in RELABELLED.findall(scope)}
        if label not in relabelled and not any(label in labels.get(metric, {label}) for metric in metrics):
            problems.append(f"reads `{label}`, which none of {', '.join(sorted(metrics)) or 'nothing'} is written with")
    return problems


def check_labels(loaded: list[dict[str, object]]) -> None:
    """Every label and value a loaded rule or a panel reads, against what the code writes.

    Grouping by a label the metric lacks, or matching a value nothing records, is as silent as an unpublished name.
    """
    labels, values = series_labels(), label_values()
    used: set[tuple[str, str]] = set()
    expressions = [(str(rule["alert"]), str(rule["expr"])) for rule in loaded]
    for path in sorted((OBSERVABILITY / "dashboards").glob("*.json")):
        try:
            panels = panels_in(json.loads(read(path)).get("panels", []))
        except json.JSONDecodeError:
            continue                     # check 6 has said so
        expressions += [
            (path.name, target.get("expr", ""))
            for panel in panels
            for target in panel.get("targets", [])
            if data_source_type(target.get("datasource") or panel.get("datasource")) == "prometheus"
        ]
    for where, expression in expressions:
        for problem in label_problems(expression, labels, values, used):
            fail(f"{where}: {problem} (check 11)")
    for metric, label in sorted(LABEL_VALUES.keys() - used):
        fail(f"LABEL_VALUES: no rule or panel compares `{label}` of {metric}. Remove the entry")


def metrics_in_variable(query: str) -> set[str] | None:
    """Every metric one templating query reads, or None for a query this cannot read."""
    query = query.strip()
    if re.fullmatch(r"label_(?:values|names)\(\s*\w*\s*\)", query):
        return set()
    call = re.fullmatch(r"label_values\((.*),\s*\w+\s*\)|query_result\((.*)\)", query, re.S)
    if call is None:
        return None
    selector = call.group(1) or call.group(2) or ""
    named = re.findall(r'__name__\s*=~?\s*"([^"]*)"', selector)
    return metrics_in(selector) | {name for names in named for name in names.split("|")}


def check_variables(name: str, variables: list[dict], instruments: set[str]) -> None:
    """A variable over a series nothing writes is an empty list, and every panel filtering by it draws nothing."""
    for variable in variables:
        if variable.get("type") != "query" or data_source_type(variable.get("datasource")) != "prometheus":
            continue
        query = variable.get("query", "")
        query = query.get("query", "") if isinstance(query, dict) else query
        metrics = metrics_in_variable(query)
        if metrics is None:
            fail(f"{name}: the variable `{variable.get('name')}` asks `{query}`, which this gate cannot read")
            continue
        for metric in sorted(metrics):
            if not is_published(metric, instruments):
                fail(f"{name}: the variable `{variable.get('name')}` reads `{metric}`, which no C# instrument "
                     f"declares and EXTERNAL_METRICS does not list")


def check_published_image() -> None:
    """ADR-279's image: the loaded rules and the whole dashboards directory, so a new dashboard joins unasked."""
    expected = [
        ("deploy/observability/alerts/platform-alerts.yaml", "/alerts/"),
        ("deploy/observability/dashboards/", "/dashboards/"),
    ]
    # Every COPY or ADD, so one with a flag reads as a pair nothing expects rather than as no line.
    copied = [
        tuple(arguments.split())
        for arguments in re.findall(r"^\s*(?:COPY|ADD)\s+(.*?)\s*$", read(DOCKERFILE), re.M | re.I)
    ]
    if sorted(copied) != expected:
        fail(f"{DOCKERFILE.name}: copies {copied}, not {expected}. It publishes what this gate "
             f"judged, and awaiting-signal.yaml's rules cannot fire")

    # COPY takes the directory whole, and check 6 judges its own JSON files alone.
    dashboards = OBSERVABILITY / "dashboards"
    for path in sorted(set(dashboards.rglob("*")) - set(dashboards.glob("*.json"))):
        if path.is_file():
            fail(f"{path.relative_to(OBSERVABILITY).as_posix()}: published with the dashboards and judged by "
                 f"no check here, which read the JSON files directly under dashboards/")


# A load run's engine takes these names from journey.js, and k6 finds a scenario's function by `exec` among them.
TAKEN = re.compile(r"^import \{([^}]*)\} from '\./journey\.js';", re.MULTILINE)
EXPORTED = re.compile(r"^export (?:function|const) (\w+)", re.MULTILINE)
EXECUTED = re.compile(r"\bexec: '(\w+)'")
ASKED_FOR = re.compile(r"/(?:api|bff)/v\d+/[\w/-]*")
ROUTE_PATH = re.compile(r'"Path": "([^"]+)"')
JS_COMMENT = re.compile(
    r"""('(?:\\.|[^'\\\n])*'|"(?:\\.|[^"\\\n])*"|`(?:\\.|[^`\\])*`)|//[^\n]*|/\*.*?\*/""",
    re.DOTALL)
# A PromQL expression where the runs write one: a `query:`, its range handed in or not, or instantQuery's argument.
QUERY_OPENS = re.compile(r"\bquery: (?!\{)|\binstantQuery\((?=[`'])")
QUERY_TEXT = re.compile(r"(?:\(\w+\) =>\s*)?((?:[`'][^`']*[`']\s*(?:\+\s*)?)+)")


def check_load_runs(instruments: set[str]) -> None:
    """§13.7's run and the stress run: what journey.js gives, asks for and reads, held to the engine and the tree."""
    text = read(ROOT / GATEWAY_ROUTES)
    routes = [path.split("{")[0].rstrip("/") for path in ROUTE_PATH.findall(strip_comments(text))]
    projects = {project.stem for project in (ROOT / "src").rglob("*.csproj")}
    for run in LOAD_RUNS:
        directory = ROOT / "deploy" / "observability" / run
        engine = TAKEN.search(read(directory / f"{run}.js"))
        if engine is None:
            fail(f"{run}/{run}.js takes nothing from journey.js in a form TAKEN can read")
            continue
        taken = {name.strip() for name in engine.group(1).split(",")} - {""}
        # The outcomes are the summary's half of the journey, and only the stress run has them.
        for path in sorted(directory.glob("*journey.js")) + sorted(directory.glob("outcomes.js")):
            where = f"{run}/{path.name}"
            code = JS_COMMENT.sub(lambda match: match.group(1) or " ", read(path))
            if path.name != "outcomes.js":
                for name in sorted((taken | set(EXECUTED.findall(code))) - set(EXPORTED.findall(code))):
                    fail(f"{where} exports no {name}, which the run takes from it")
            for asked in sorted(set(ASKED_FOR.findall(code))):
                if not any(f"{asked.rstrip('/')}/".startswith(f"{route}/") for route in routes):
                    fail(f"{where} asks for {asked}, which no route of the gateway serves")
            check_load_queries(where, code, instruments, projects)


def check_load_queries(where: str, code: str, instruments: set[str], projects: set[str]) -> None:
    """Every series a load run reads is published, and every service it names is a project."""
    for opened in QUERY_OPENS.finditer(code):
        written = QUERY_TEXT.match(code, opened.end())
        if written is None:
            fail(f"{where}: a query QUERY_TEXT cannot read, near {code[opened.start():][:60]!r}")
            continue
        expression = "".join(re.findall(r"[`']([^`']*)[`']", written.group(1)))
        for metric in sorted(metrics_in(re.sub(r"\$\{\w+\}", "1m", expression))):
            if not is_published(metric, instruments):
                fail(f"{where} reads `{metric}`, which no C# instrument or known exporter publishes")
        for service in sorted(set(re.findall(r'service_name="([^"]+)"', expression)) - projects):
            fail(f"{where} reads the series of {service}, which is no project")


def data_source_type(source: object) -> str:
    """A panel's data source type; Grafana's older form names a source as a bare string, which has none."""
    if isinstance(source, str):
        return source
    return (source or {}).get("type", "prometheus")


def correlation_scope_key() -> str | None:
    """The log attribute §10.4's middleware writes the id under, read from its scope."""
    match = SCOPE_KEY.search(strip_comments(read(CORRELATION_MIDDLEWARE)))
    return match.group(1) if match else None


def check_correlation_queries(name: str, compared: set[str]) -> None:
    """A log query over a name nothing writes draws an empty panel, which reads as "no such request"."""
    key = correlation_scope_key()
    if key is None:
        fail("CorrelationIdExtensions.cs: found no log scope — the pattern, not the file")
        return

    # trace_id is the log record's own, for the id a host minted from its trace (§10.4).
    for other in sorted(compared - {key, "trace_id"}):
        fail(f"{name}: a log query compares the id with `{other}`, which §10.4's scope does not write")

    if key not in compared:
        fail(f"{name}: no log query filters `{key}`, the name §10.4's scope writes")


def panels_in(panels: list[dict[str, object]]) -> list[dict[str, object]]:
    """Every panel, with those a collapsed row holds under its own `panels` key."""
    found = []
    for panel in panels:
        found.append(panel)
        found.extend(panels_in(panel.get("panels", [])))
    return found


def has_domain_project(service: Path) -> bool:
    """Whether §4.1 gives a service a Domain project, the selector for owing §9.4's outbox."""
    return any(service.glob(f"{service.name}.Domain/*.csproj"))


def check_outbox_metrics_per_service() -> None:
    """Every service hosting §9.4's dispatcher publishes outbox gauges, or says why not.

    The loaded outbox alerts are service-agnostic — they group `by
    (service_name)` — so a service that runs a dispatcher and publishes no
    gauges is covered by four alerts that can never fire for it. That is the
    silent-dashboard case, arriving through a *service* rather than through a
    metric name, which is why checks 4 and 5 cannot see it.
    """
    services = sorted((ROOT / "src" / "Services").glob("*"))

    if not services:
        fail("found no services under src/Services — the reader, not the tree")
        return
    if [entry.name for entry in services] == [".gitkeep"]:
        return                           # tools/remove-service --all leaves this and nothing else (ADR-447)

    dispatching, instrumented, owed = set(), set(), set()
    for service in services:
        if not service.is_dir():
            continue
        if has_domain_project(service):
            owed.add(service.name)
        for source in service.rglob("*.cs"):
            if "/obj/" in source.as_posix() or "/bin/" in source.as_posix():
                continue
            # Comments blanked, as for the instruments: a commented-out
            # registration is not one, and a mention in prose is not a host.
            body = strip_comments(read(source))
            if "AddHostedService<OutboxDispatcher>" in body:
                dispatching.add(service.name)
            if "AddSingleton<OutboxMetrics>" in body:
                instrumented.add(service.name)

    # Subject: a matcher that found no dispatcher at all would pass this
    # vacuously, and Ordering is known to host one.
    if not dispatching:
        fail("found no service hosting OutboxDispatcher — the matcher, not the tree")
        return

    # A Domain project raises the events §9.4's outbox carries, so its service
    # hosts the dispatcher; a service with none publishes nothing (§3.2), hosts
    # none, and is owed no gauges. Both directions, read from the tree.
    for name in sorted(owed - dispatching):
        fail(
            f"{name} has a Domain project and hosts no OutboxDispatcher, so the events "
            f"it raises reach no outbox (§9.4)")
    for name in sorted(dispatching - owed):
        fail(
            f"{name} hosts OutboxDispatcher with no Domain project; §4.1 gives such a "
            f"service nothing to publish (§3.2)")

    for name in sorted(dispatching - instrumented - OUTBOX_METRICS_EXEMPT.keys()):
        fail(
            f"{name} hosts OutboxDispatcher and registers no OutboxMetrics, and is not "
            f"in OUTBOX_METRICS_EXEMPT. Four loaded alerts read gauges it never "
            f"publishes, so a stalled lane there is silent (§13.6)")

    # The other direction: an exemption for a service that no longer needs one
    # is a stale excuse, and stale excuses are how a list stops being read.
    for name in sorted(OUTBOX_METRICS_EXEMPT.keys() - (dispatching - instrumented)):
        fail(
            f"{name} is in OUTBOX_METRICS_EXEMPT but no longer needs to be — it "
            f"either publishes outbox gauges now or hosts no dispatcher. Remove the entry")


def removed_runbooks(source: Path) -> set[str]:
    """The runbooks tools/remove-service deleted and the chapter still names (ADR-448); none without the file."""
    lines = read(source).splitlines() if source.is_file() else []
    return {line.strip() for line in lines if line.strip() and not line.startswith("#")}


def check_chapter_inventories(runbooks: set[str]) -> None:
    """§13.6's Runbook columns and §13.9's table, against the runbooks on disk.

    Checks 1 and 2 pair the RULE FILES with `docs/runbooks`, both ways, and
    nothing reads the chapter those files were written from. So the chapter is
    the one inventory here that could go stale silently — and it did: a
    thirteenth condition landed and five prose sites went on saying twelve,
    while this gate stayed green because it has never counted anything.

    Counting is still not what closes it. A total in front of a table only
    says how stale the sentence is, which is why the fix that shipped with
    this check DROPPED the numerals rather than incrementing them: the table
    is the claim a reader can check, and this makes it one a build checks too.

    Two spellings, because the chapter uses two. §13.9 names each runbook with
    its `docs/runbooks/` prefix; §13.6's alert tables name it bare in the
    Runbook column. **A bare `*.md` in this chapter is a runbook reference by
    construction** — that is a convention this check imposes rather than one it
    infers, and a chapter that ever needs to name some other document bare will
    fail here and say so.
    """
    text = read(CHAPTER)

    prefixed = set(re.findall(r"`docs/runbooks/([A-Za-z0-9._-]+\.md)`", text))
    bare = set(re.findall(r"`([A-Za-z0-9._-]+\.md)`", text))

    # Subject first, as everywhere else in this file. A pattern that matched
    # nothing would agree with any runbook set at all, which is this gate's own
    # most-repeated failure pointed at its newest surface.
    if not prefixed:
        fail("13-observability.md: found no `docs/runbooks/…` references — "
             "the pattern, not the chapter (§13.9's table is the subject)")
        return
    if not bare:
        fail("13-observability.md: found no bare `….md` references — "
             "the pattern, not the chapter (§13.6's Runbook column is the subject)")
        return

    # README.md is reachable in the prose because the gate's own paragraph
    # names it; it is not a runbook, on check 1 and 2's terms.
    prefixed -= NOT_A_RUNBOOK

    # A listed name is excused from the disk, never from the chapter: a line that excuses nothing is refused.
    removed = removed_runbooks(REMOVED_RUNBOOKS)
    for name in sorted(removed & runbooks):
        fail(f"{REMOVED_RUNBOOKS.name}: {name} is in docs/runbooks. Remove the line")
    for name in sorted(removed - prefixed - bare):
        fail(f"{REMOVED_RUNBOOKS.name}: 13-observability.md no longer names {name}. Remove the line")
    prefixed -= removed - runbooks
    bare -= removed - runbooks

    for name in sorted(prefixed - runbooks):
        fail(f"13-observability.md: §13.9's table names docs/runbooks/{name}, "
             f"which is not in docs/runbooks")
    for name in sorted(runbooks - prefixed):
        fail(f"docs/runbooks/{name}: §13.9's table does not name it. The table is "
             f"the chapter's inventory of procedures, and a runbook missing from "
             f"it is one no reader of §13.9 knows exists")

    for name in sorted(bare - runbooks):
        fail(f"13-observability.md: names `{name}` where a runbook is expected, "
             f"and docs/runbooks has no such file")
    for name in sorted(runbooks - bare):
        fail(f"docs/runbooks/{name}: no alert row in §13.6 names it. Checks 1 and 2 "
             f"pair the RULE FILES with the runbooks; this is the chapter those "
             f"files were written from, and it disagrees")


def check_source_inputs_covers_reads() -> None:
    """SOURCE_INPUTS against the reads it claims to enumerate, not the workflow.

    Check 7 below compares the list to the triggers, which is the half that
    stays green when the list is SHORT — a workflow can only be checked for
    entries the list already contains, so a read nobody declared is invisible
    from both sides. `deploy/canary/canary.py` shipped exactly that defect:
    two paths declared, three opened, and its trigger assertion green
    throughout.

    docs/lessons.md states the fix as owed by every copy of this pattern rather
    than by the copy that was caught, so this is that debt paid here. The subject is
    this file's own source: every `ROOT / "…"` construction outside
    deploy/observability must be declared.
    """
    source = read(Path(__file__))

    reads = set()
    for segments in re.findall(
            r'ROOT\s*/\s*"([a-z]+)"(?:\s*/\s*"([a-z-]+)")?(?:\s*/\s*"([a-z0-9.-]+)")?',
            source):
        # As many segments as there are, because the declarable unit is not
        # always the top level: `docs` is too wide to declare (this gate does
        # not want every chapter) and `deploy` is too wide to be correct
        # (deploy/compose must not trigger it). The coverage test below accepts
        # a declared entry that is a prefix, so a one-segment declaration still
        # covers a deeper read where that is what somebody meant.
        #
        # THE THIRD SEGMENT IS A FILE AND ITS CHARACTER CLASS SAYS SO — digits
        # and a dot, which the first two do not admit. It exists because
        # `docs/backend-architecture` is the same "too wide" this comment
        # already rejects one directory up: check 9 reads ONE chapter, and
        # declaring its parent would trigger this workflow on all twenty
        # blueprint files. A read this regex truncated would resolve to that
        # parent and be declared there, which is the quiet direction — the list
        # would look covered while watching nineteen files too many.
        reads.add("/".join(part for part in segments if part))

    for problem in workflow_paths.check_reads_declared(
        reads,
        SOURCE_INPUTS + ["deploy/observability"],
        reader="check.py",
        label=WORKFLOW.name
    ):
        fail(problem)


def check_workflow_covers_inputs() -> None:
    # The workflow itself is on the list because the gate READS it — check 7
    # is an assertion about this file, so a filter that does not rebuild on
    # a change to it can let the filter rot untested.
    for problem in workflow_paths.check_workflow_covers_inputs(
        WORKFLOW,
        SOURCE_INPUTS + ["deploy/observability", WORKFLOW_PATH],
        reader="check.py"
    ):
        fail(problem)


def report() -> int:
    if failures:
        print("observability gate: FAILED", file=sys.stderr)
        for message in failures:
            print(f"  - {message}", file=sys.stderr)
        return 1

    print("observability gate: OK")
    return 0


if __name__ == "__main__":
    sys.exit(main())
