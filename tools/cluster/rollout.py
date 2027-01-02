"""One release promoted and three refused, by the steps deploy.yml runs. README.md owns what a pass proves."""

from __future__ import annotations

import base64
import contextlib
import http.client
import json
import os
import re
import secrets
import shutil
import string
import subprocess
import sys
import tempfile
import threading
import time
from collections.abc import Iterator
from pathlib import Path

import traffic
from kube import HERE, ROOT, STATE, ClusterError, call, forwarded, kubectl, say, step

WORKFLOW = ROOT / ".github" / "workflows" / "deploy.yml"
COLLECTOR_CONFIG = ROOT / "deploy" / "compose" / "otel" / "config.yaml"
# The version Compose's LGTM image carries, without the other stores in it.
PROMETHEUS = ("prom/prometheus:v3.17.0"
              "@sha256:a6f2ddb4d32d78318cb4b13444db5bc15121785be19b74599ae1067a9a20761c")
NAMESPACE = "commerce"
WORKLOAD = "payments-api"
CANARY = f"{WORKLOAD}-canary"
# canary.json's own dwell would make a run over an hour. What the warm-up leaves of this one holds more than one
# export of the SDK's minute, and `increase` reads nothing from a single sample.
DWELL_MINUTES = 5
# Above what a busy runner adds to a good release's p99 and below the slow one's; README.md, *The rollouts*, says why.
LATENCY_FLOOR_SECONDS = 0.5
# §13.6's error threshold, held to the requests here as the ladder holds it to the messages.
FAILED_REQUESTS = 0.01
STEP_SECONDS = 1800
# The endpoint that records an order; one whose every retry failed (§9.8) is in the queue of that name and `_error`.
EVENTS_QUEUE = "payments-events"
# The account that may read a parked message (ADR-072). It ships with no password, so the run gives it one.
OPERATOR = "dead-letter-operator"
# What MassTransit writes in the headers of a message it parks, and how many messages a failure prints them of.
FAULT = {
    "type": "MT-Fault-ExceptionType",
    "message": "MT-Fault-Message",
    "host": "MT-Host-MachineName",
    "time": "MT-Fault-Timestamp",
    "stack": "MT-Fault-StackTrace"}
FAULTS_SHOWN = 5
# How long the count of recorded orders may stand still, past an order's whole retry ladder, and the whole wait's bound.
STALL_SECONDS = 300
DRAIN_SECONDS = 900

LADDER = "Whether the workload climbs the ladder"
CLIMB = "Climb the ladder"
UNDO = "Undo everything the rollout raised"
STEPS = (
    "The workload is a deployable the plan describes",
    LADDER,
    "The tag has to be a tag",
    "The first rung has a price, and it is paid before anything rolls",
    CLIMB)

UNSIGNED = "the images are this run's own, so there is no registry and no signature"
NO_COMMIT = "a tag here names an image this run built, not a commit"
REALM = "realm.yml judges the realm, and nothing here holds its client's credential"
# Every other named step of the job and why it is not run, so that a new one is decided on rather than missed.
NOT_RUN = {
    "Production rolls from main": "it guards a dispatch",
    "Sign in to the registry": UNSIGNED,
    "Install cosign": UNSIGNED,
    "The images are the ones CI built and signed": UNSIGNED,
    "The image's facts come from the image's revision": NO_COMMIT,
    "The stable track's facts come from the image it is running": NO_COMMIT,
    "A host another release migrates rolls at that release's revision": NO_COMMIT,
    "A release that migrates another host's schema rolls only beside it": NO_COMMIT,
    "No version a release serves is broken by this one": NO_COMMIT,
    "A value another release reads is the one this release is given": "no release that shares a value is installed",
    "A value older workers misread stays empty while either track runs one": NO_COMMIT,
    "The plan agrees with the image about what it runs": NO_COMMIT,
    "The realm gate's negatives": REALM,
    "The realm to read is the realm this rollout installs": REALM,
    "Read the deployed realm": REALM,
    "The deployed realm holds section 11's token obligations": REALM,
    "The checked authority is the one that gets installed": REALM,
    "Roll a release off the ladder in place": f"{WORKLOAD} is on the ladder"}

# SQL Server knows the canary's pods by their host name, so one image is refused twice and then promoted, and nothing
# but how its pods behave tells the three rollouts apart.
TRIGGER = """CREATE OR ALTER TRIGGER payments.CanaryFault ON payments.PaymentOrders AFTER INSERT AS
BEGIN
    SET NOCOUNT ON;
    IF HOST_NAME() LIKE '{canary}-%' {fault}
END"""
# One write in ten: a retry holds its slot for the whole of §9.8's ladder, and a canary whose every message failed
# would handle too few to be judged on them.
ERRORS = "AND ABS(CHECKSUM(NEWID())) % 10 = 0 THROW 50001, 'a fault of the canary track', 1;"
SLOW = "WAITFOR DELAY '00:00:02';"


def workflow_steps(text: str) -> dict[str, str]:
    """Each named step of the rollout job with its script, empty where it has none in a literal block."""
    job = text[text.index("\n  rollout:\n"):]
    steps = {}
    for chunk in re.split(r"(?m)^      - ", job)[1:]:
        name = re.match(r"name: (.+)\n", chunk)
        if name is None:
            continue
        one_line = re.search(r"(?m)^        run: ([^|>\s].*)$", chunk)
        block = re.search(r"(?m)^        run: \|\n((?:          .*\n|[ \t]*\n)+)", chunk)
        steps[name[1]] = re.sub(r"(?m)^ {10}", "", block[1]) if block else f"{one_line[1]}\n" if one_line else ""
    return steps


def check_helm() -> None:
    """Refuse a Helm of another major than deploy.yml rolls with, since the steps are written for that one's flags."""
    wanted = re.search(
        r"uses: azure/setup-helm@.*\n +with:\n +version: (v\d+)\.",
        WORKFLOW.read_text(encoding="utf-8"))[1]
    found = call("helm", "version", "--template", "{{.Version}}").strip()
    if found.split(".")[0] != wanted:
        raise ClusterError(f"helm on PATH is {found}, and deploy.yml rolls with {wanted}")


def bash() -> str:
    """Git's own on Windows, where the first `bash` on PATH can be the one that starts WSL."""
    if os.name != "nt":
        return "bash"
    git = shutil.which("git")
    for folder in Path(git).resolve().parents if git else ():
        if (found := folder / "bin" / "bash.exe").is_file():
            return str(found)
    raise ClusterError("no Git Bash beside git, and deploy.yml's steps are bash")


def python_shim(directory: Path) -> None:
    """The `python` the steps call: this interpreter, with the line ends it writes on the runner."""
    shim = directory / "python"
    shim.write_text(
        f'#!/bin/bash\nset -o pipefail\n"{Path(sys.executable).as_posix()}" "$@" | tr -d "\\r"\n',
        encoding="utf-8",
        newline="\n")
    shim.chmod(0o755)


def assignments(written: str) -> dict[str, str]:
    """What a step wrote to GITHUB_ENV or GITHUB_OUTPUT, in the one form deploy.yml writes."""
    return dict(line.split("=", 1) for line in written.splitlines() if "=" in line)


def adapted(plan: dict) -> dict:
    """The plan with each rung's dwell brought down to this run's, and the p99's floor raised to it."""
    rungs = [{**rung, "dwellMinutes": min(rung["dwellMinutes"], DWELL_MINUTES)} for rung in plan["steps"]]
    thresholds = {**plan["thresholds"], "latencyP99FloorSeconds": LATENCY_FLOOR_SECONDS}
    return {**plan, "steps": rungs, "thresholds": thresholds}


class Rollout:
    """deploy.yml's rollout job, run from a copy of the tree whose plan is `adapted`."""

    def __init__(self, directory: Path, registry: str, authority: str, prometheus: int):
        self.tree, self.temp = directory / "tree", directory / "runner"
        tools = directory / "bin"
        for made in (self.temp, tools):
            made.mkdir()
        python_shim(tools)
        shutil.copytree(ROOT / "deploy", self.tree / "deploy")
        plan = self.tree / "deploy" / "canary" / "canary.json"
        plan.write_text(json.dumps(adapted(json.loads(plan.read_text(encoding="utf-8")))), encoding="utf-8")
        self.scripts = workflow_steps(WORKFLOW.read_text(encoding="utf-8"))
        self.shell = bash()
        self.environment = {
            # First inside the shell, since Git Bash puts its own directories ahead of the PATH it inherits.
            "TOOLS": tools.as_posix(),
            "KUBECONFIG": str(STATE / "kubeconfig"),
            "NAMESPACE": NAMESPACE,
            "WORKLOAD": WORKLOAD,
            "REGISTRY": registry,
            "API_DIGEST": "",
            "MIGRATOR_DIGEST": "",
            "CHECKED_AUTHORITY": authority,
            "IMAGE_SOURCE": ROOT.as_posix(),
            "INSTALLED_SOURCE": ROOT.as_posix(),
            "PROMETHEUS_URL": f"http://127.0.0.1:{prometheus}",
            "RUNNER_TEMP": self.temp.as_posix()}

    def dispatch(self, tag: str) -> tuple[str | None, str]:
        """The step that failed, None where none did, and everything the steps printed."""
        given, printed, failed = {"TAG": tag}, "", None
        try:
            for name in STEPS:
                code, output = self._run(name, given)
                printed += output
                if code:
                    failed = name
                    break
                if name == LADDER and given["ladder"] != "on":
                    raise ClusterError(f"{WORKLOAD} is off the ladder, so no rung judges a release of it")
        finally:
            code, output = self._run(UNDO, given)
        if code:
            raise ClusterError(f"`{UNDO}` exited {code}\n{output}")
        return failed, printed

    def _run(self, name: str, given: dict[str, str]) -> tuple[int, str]:
        script, written = self.temp / "step.sh", self.temp / "written"
        path = 'export PATH="$(cygpath -u "$TOOLS" 2>/dev/null || echo "$TOOLS"):$PATH"\n'
        script.write_text(path + self.scripts[name], encoding="utf-8", newline="\n")
        written.write_text("", encoding="utf-8")
        files = {"GITHUB_ENV": written.as_posix(), "GITHUB_OUTPUT": written.as_posix()}
        process = subprocess.Popen(
            [self.shell, "-e", script.as_posix()],
            cwd=self.tree,
            env={**os.environ, **self.environment, **given, **files},
            stdin=subprocess.DEVNULL,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            encoding="utf-8",
            errors="replace")
        limit = threading.Timer(STEP_SECONDS, process.kill)
        limit.start()
        lines = []
        with process:
            try:
                for line in process.stdout:
                    lines.append(line)
                    say(f"    {line.rstrip()}")
            except BaseException:
                process.kill()
                raise
            finally:
                limit.cancel()
        given.update(assignments(written.read_text(encoding="utf-8")))
        return process.returncode, "".join(lines)


def sql(batch: str, database: str = "Payments") -> str:
    """One batch in a service's database, as the login the Secrets hold."""
    command = ('/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -C -b -I -d "$2" '
               '-h -1 -W -w 4000 -Q "$1"')
    shell = ("/bin/sh", "-c", command, "sh", batch, database)
    return kubectl("-n", "stores", "exec", "deployment/sql", "--", *shell).strip()


@contextlib.contextmanager
def canary_fault(fault: str) -> Iterator[None]:
    sql(TRIGGER.format(canary=CANARY, fault=fault))
    try:
        yield
    finally:
        sql("DROP TRIGGER payments.CanaryFault")


def recorded(customer: str) -> int:
    return int(sql(
        f"SET NOCOUNT ON; SELECT COUNT(*) FROM payments.PaymentOrders WHERE CustomerId = '{customer}'"))


def rabbitmqctl(*args: str) -> str:
    return kubectl("-n", "stores", "exec", "deployment/rabbitmq", "--", "rabbitmqctl", "-q", *args)


def event_queues() -> str:
    """What the broker holds of the orders, waiting, with a consumer or given up on."""
    listed = rabbitmqctl(
        "list_queues",
        "--no-table-headers",
        "name",
        "messages_ready",
        "messages_unacknowledged")
    queues = [line.split("\t") for line in listed.splitlines() if line.startswith(EVENTS_QUEUE)]
    return "; ".join(f"{name}: {ready} ready, {taken} unacknowledged" for name, ready, taken in queues)


def parked() -> list[dict]:
    """The first messages of the error queue, each put back where it was."""
    password = secrets.token_hex(16)
    rabbitmqctl("change_password", OPERATOR, password)
    account = base64.b64encode(f"{OPERATOR}:{password}".encode()).decode()
    with forwarded("stores", "deployment/rabbitmq", 15672) as port:
        broker = http.client.HTTPConnection("127.0.0.1", port, timeout=30)
        broker.request(
            "POST",
            f"/api/queues/%2F/{EVENTS_QUEUE}_error/get",
            json.dumps({"count": FAULTS_SHOWN, "ackmode": "ack_requeue_true", "encoding": "auto"}),
            {"Authorization": f"Basic {account}", "Content-Type": "application/json"})
        answer = broker.getresponse()
        body = answer.read().decode()
    # MassTransit declares the queue when it parks the first message.
    if answer.status == 404:
        return []
    if answer.status != 200:
        raise ClusterError(f"the broker answered {answer.status} {body[:300]}")
    return json.loads(body)


def faults() -> str:
    """Why each parked order was given up on, a paragraph each; a broker that will not say is no second failure."""
    try:
        messages = parked()
    except (ClusterError, OSError, http.client.HTTPException, ValueError) as error:
        return f"\nthe parked messages could not be read: {error}"
    said = ""
    for message in messages:
        properties = message["properties"]
        headers = properties.get("headers") or {}
        fault = {name: headers.get(header, "not stated") for name, header in FAULT.items()}
        said += (f"\nparked {properties.get('message_id')} at {fault['time']} on {fault['host']}: "
                 f"{fault['type']}: {fault['message']}\n{fault['stack']}")
    return said


def await_recorded(customer: str, published: int) -> None:
    """Wait while the count grows, so a slow drain passes and orders that will not arrive are said to be missing."""
    started = grew = time.monotonic()
    count, unread = 0, ""
    while True:
        # A database that stalls fails this read too, which is no growth and not yet the end.
        try:
            latest, unread = recorded(customer), ""
        except ClusterError as error:
            latest, unread = count, f"; the last read failed: {error}"
        now = time.monotonic()
        if latest > count:
            count, grew = latest, now
        if count >= published:
            return
        stalled = now - grew >= STALL_SECONDS
        if stalled or now - started >= DRAIN_SECONDS:
            how = f"none for {now - grew:.0f}s" if stalled else f"still growing after {now - started:.0f}s"
            raise ClusterError(f"{count} of {published} orders recorded, {how}; {event_queues()}{unread}{faults()}")
        time.sleep(1)


def served(name: str) -> str:
    """The tag a Deployment's pods run, empty where there is no such Deployment."""
    image = kubectl(
        "-n",
        NAMESPACE,
        "get",
        f"deployment/{name}",
        "--ignore-not-found",
        "-o",
        "jsonpath={.spec.template.spec.containers[0].image}")
    return image.rpartition(":")[2]


def floor() -> str:
    return kubectl("-n", NAMESPACE, "get", f"hpa/{WORKLOAD}", "-o", "jsonpath={.spec.minReplicas}")


def check_settled(tag: str, before: str) -> None:
    """What a rollout owes once it is over, however it went: the tag served, no canary, the autoscaler's floor back."""
    if (stable := served(WORKLOAD)) != tag:
        raise ClusterError(f"the stable release serves {stable}, not {tag}")
    if served(CANARY):
        raise ClusterError("the canary is still installed")
    if (now := floor()) != before:
        raise ClusterError(f"the autoscaler's floor was left at {now}, not {before}")
    # So that no sample of this canary falls in the window the next one is judged on.
    kubectl(
        "-n",
        NAMESPACE,
        "wait",
        "--for=delete",
        "pod",
        "-l",
        f"app.kubernetes.io/name={WORKLOAD},app.kubernetes.io/track=canary",
        "--timeout=120s")


def refuse(rollout: Rollout, tag: str, serving: str, because: str) -> None:
    """A dispatch that has to fail at the climb, and to say `because`."""
    before = floor()
    failed, printed = rollout.dispatch(tag)
    if failed is None:
        raise ClusterError(f"{tag} was to be refused, and it was promoted")
    if failed != CLIMB or because not in printed:
        raise ClusterError(f"{tag} was refused at `{failed}`, and not for `{because}`")
    check_settled(serving, before)


def refuse_migration(rollout: Rollout, tag: str, serving: str) -> None:
    refuse(rollout, tag, serving, "pre-install")
    failed = kubectl(
        "-n",
        NAMESPACE,
        "get",
        f"job/{WORKLOAD}-migrate-{tag}",
        "-o",
        "jsonpath={.status.conditions[?(@.type=='Failed')].status}")
    if failed != "True":
        raise ClusterError(f"{tag} was refused, and its migration is not what failed")


def promote(rollout: Rollout, tag: str) -> None:
    before = floor()
    failed, _ = rollout.dispatch(tag)
    if failed:
        raise ClusterError(f"{tag} was to be promoted, and `{failed}` failed")
    check_settled(tag, before)


def start_telemetry(collector: str, prometheus: str) -> None:
    config = COLLECTOR_CONFIG.read_text(encoding="utf-8")
    items = [
        {"apiVersion": "v1", "kind": "Namespace", "metadata": {"name": "observability"}},
        {
            "apiVersion": "v1",
            "kind": "ConfigMap",
            "metadata": {"name": "collector", "namespace": "observability"},
            "data": {"config.yaml": config}}]
    kubectl("apply", "-f", "-", stdin=json.dumps({"apiVersion": "v1", "kind": "List", "items": items}))
    template = string.Template((HERE / "telemetry.yaml").read_text(encoding="utf-8"))
    kubectl("apply", "-f", "-", stdin=template.substitute(collector_image=collector, prometheus_image=prometheus))
    for name in ("prometheus", "otel-collector"):
        kubectl("-n", "observability", "rollout", "status", f"deployment/{name}", "--timeout=120s")


def check_traffic(orders: traffic.Orders) -> None:
    """Every order the broker took is recorded, and the requests that failed are counted and few."""
    published = orders.stop()
    await_recorded(orders.customer, published)
    say(f"  {published} orders were published and every one is recorded")
    answered, failed = traffic.answers()
    say(f"  {answered} requests were answered and {len(failed)} failed")
    for line in failed[:10]:
        say(f"    {line}")
    if not answered or len(failed) > FAILED_REQUESTS * (answered + len(failed)):
        raise ClusterError(f"{len(failed)} of {answered + len(failed)} requests failed while releases were rolled")


def roll(registry: str, authority: str, tags: dict[str, str], orders: traffic.Orders) -> None:
    """Three releases refused and one promoted, with the traffic on throughout."""
    earlier, later, unmigrated = tags["earlier"], tags["later"], tags["unmigrated"]
    with (
        tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as directory,
        forwarded("observability", "service/prometheus", 9090) as prometheus
    ):
        rollout = Rollout(Path(directory), registry, authority, prometheus)
        step("refused a release whose migration fails", lambda: refuse_migration(rollout, unmigrated, earlier))
        with canary_fault(ERRORS):
            step("refused a release that errors", lambda: refuse(rollout, later, earlier, "consume error rate"))
        with canary_fault(SLOW):
            step("refused a release that is slow", lambda: refuse(rollout, later, earlier, "consume p99"))
        step("promoted the release", lambda: promote(rollout, later))
    step("counted the traffic", lambda: check_traffic(orders))
