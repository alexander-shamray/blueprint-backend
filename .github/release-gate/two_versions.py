#!/usr/bin/env python3
# Removed with: Catalog, Inventory, Ordering, Payments, Shipping
"""The running version and a change's run one after the other on one set of real servers (ADR-440, clause 1): orders are
carried across the migration, the roll and the rollback. The README beside it owns what this claims. Stdlib only.
"""

from __future__ import annotations

import argparse
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
from dataclasses import dataclass
from pathlib import Path

import release_gate

ROOT = Path(__file__).resolve().parents[2]
MODEL = "deploy/compose/docker-compose.yml"
UNITS = "deploy/compose/services"
WALK = "deploy/compose/walk-an-order.sh"
# How many orders are tried before one is caught between its placing and its despatch.
CATCHES = 3
UNFINISHED = "an order placed now does not reach its despatch"
# By PATH, since Windows looks in System32 first and finds WSL's there.
BASH = shutil.which("bash") or "bash"


class Broken(Exception):
    """What one of the two versions could not do."""


@dataclass(frozen=True)
class Images:
    """The model's images by service. `known` are the services the running version has an image of."""

    names: dict[str, str]
    migrators: set[str]
    known: set[str]

    @property
    def hosts(self) -> list[str]:
        return sorted(self.names.keys() - self.migrators)

    def chosen(self, old: str, new: str, hosts_new: bool, migrators_new: bool) -> dict:
        """An override of the model: each service on one version. One the running version never had is always new."""
        return {"services": {
            service: {"image": f"{new if service not in self.known or late else old}".replace("{}", name)}
            for service, name in self.names.items()
            for late in [migrators_new if service in self.migrators else hosts_new]}}


def images(model: dict, units: str) -> Images:
    """`model` as `docker compose config` prints it, and `units` the text of the running version's Compose units."""
    services = model["services"]
    names = {service: said["image"].rpartition("/")[2].partition(":")[0]
             for service, said in services.items() if "build" in said and "image" in said}
    waited = {
        on for said in services.values() for on, how in said.get("depends_on", {}).items()
        if how["condition"] == "service_completed_successfully"}
    known = {service for service, name in names.items() if f"/{name}:" in units}
    found = Images(names, names.keys() & waited, known)
    if not known & found.migrators or not known - found.migrators:
        raise Broken("the model and the running version share no host or no migrator, so this would compare nothing")
    return found


def dead(listed: str) -> list[str]:
    """The error queues that hold a message, from `rabbitmqctl list_queues name messages`."""
    rows = [line.split() for line in listed.splitlines()]
    return [f"{row[0]} holds {row[1]}" for row in rows if len(row) == 2 and row[0].endswith("_error") and row[1] != "0"]


class Stack:
    def __init__(self, project: str | None, old: str, new: str, held: Images, scratch: Path) -> None:
        self.project, self.old, self.new, self.held, self.scratch = project, old, new, held, scratch
        self.choice = scratch / "images.json"

    def compose(self, *arguments: str, capture: bool = False) -> str:
        named = ["-p", self.project] if self.project else []
        done = subprocess.run(
            ["docker", "compose", *named, "-f", MODEL, "-f", str(self.choice), *arguments],
            cwd=ROOT,
            capture_output=capture,
            encoding="utf-8")
        if done.returncode:
            said = done.stderr or "its output is above"
            raise Broken(f"docker compose {arguments[0]} exited {done.returncode}: {said}")
        return done.stdout or ""

    def choose(self, *, hosts_new: bool, migrators_new: bool) -> None:
        said = self.held.chosen(self.old, self.new, hosts_new, migrators_new)
        self.choice.write_text(json.dumps(said), encoding="utf-8")

    def up(self) -> None:
        self.compose("up", "-d", "--wait", "--no-build", "--quiet-pull")

    def settled(self) -> None:
        """No message was given up on."""
        left = dead(self.compose(
            "exec",
            "-T",
            "rabbitmq",
            "rabbitmqctl",
            "-q",
            "list_queues",
            "name",
            "messages",
            capture=True))
        if left:
            raise Broken(f"a message was given up on: {', '.join(left)}")

    def walk(self) -> None:
        if subprocess.run([BASH, WALK], cwd=ROOT).returncode:
            raise Broken(UNFINISHED)
        self.settled()

    def carry(self, *, hosts_new: bool) -> None:
        """Places an order, stops every host before its despatch, and has the other version finish it."""
        for _ in range(CATCHES):
            log = self.scratch / "walk.log"
            with log.open("w", encoding="utf-8") as said:
                walking = subprocess.Popen(
                    [BASH, WALK],
                    cwd=ROOT,
                    stdout=said,
                    stderr=subprocess.STDOUT,
                    env={**os.environ, "DEADLINE_SECONDS": "280"})
            try:
                while "placed" not in log.read_text(encoding="utf-8") and walking.poll() is None:
                    time.sleep(0.05)
                self.compose("stop", *self.held.hosts)
                caught = walking.poll() is None
                if caught:
                    self.choose(hosts_new=hosts_new, migrators_new=True)
                self.up()
                ended = walking.wait()
            finally:
                # Left alone, it would poll to its own deadline.
                walking.kill()
                walking.wait()
            print(log.read_text(encoding="utf-8"), flush=True)
            if ended:
                raise Broken("an order one version placed is not finished by the other" if caught else UNFINISHED)
            if caught:
                return self.settled()
        raise Broken(f"each of {CATCHES} orders was despatched before the hosts stopped, so none was carried over")


def model_of(files: list[str]) -> dict:
    done = subprocess.run(
        ["docker", "compose", *(part for file in files for part in ("-f", file)), "config", "--format", "json"],
        cwd=ROOT,
        capture_output=True,
        encoding="utf-8")
    if done.returncode:
        raise Broken(f"the model does not read: {done.stderr}")
    return json.loads(done.stdout)


def units_at(revision: str) -> str:
    done = subprocess.run(
        ["git", "grep", "-hE", "^ *image:", revision, "--", UNITS],
        cwd=ROOT,
        capture_output=True,
        encoding="utf-8")
    if done.returncode:
        raise Broken(f"no image is named under {UNITS} at {revision}: {done.stderr}")
    return done.stdout


def excepted(base: str) -> list[release_gate.Excepted]:
    """The breaks this change is let through with, read from the index, since CI's HEAD is not the tree it checks out
    (merge_current_main.sh)."""
    tree = release_gate.git(ROOT, "write-tree").strip()
    return release_gate.added(release_gate.Revision(ROOT, base), release_gate.Revision(ROOT, tree))


def run(stack: Stack) -> None:
    def step(what: str) -> None:
        print(f"[two-versions +{time.monotonic() - began:.0f}s] {what}", flush=True)

    began = time.monotonic()
    stack.choose(hosts_new=False, migrators_new=False)
    step("the running version starts, and an order gives it rows")
    # The tag moves, so an image already on the machine may be an older `main`.
    stack.compose("pull", "--quiet", *sorted(stack.held.known))
    # SQL Server can crash in its first seconds while the other containers' start-up holds every core.
    stack.compose("up", "-d", "--wait", "--quiet-pull", "sql")
    stack.up()
    stack.walk()
    step("the change's migrators run under the running version, which then restarts on their schema")
    stack.choose(hosts_new=False, migrators_new=True)
    stack.up()
    stack.compose("restart", *stack.held.hosts)
    stack.up()
    stack.walk()
    step("the change takes over an order the running version placed")
    stack.carry(hosts_new=True)
    stack.walk()
    step("the running version takes over an order the change placed, as a rollback does")
    stack.carry(hosts_new=False)
    stack.walk()
    step("each version finished what the other began")


def main(arguments: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--base", required=True, help="the running version's commit, whose units name its images")
    parser.add_argument("--old", required=True, help="the running version's images, {} standing for the name")
    parser.add_argument("--new", default="blueprint.local/{}:local", help="the change's images, written the same way")
    parser.add_argument("--project", help="the Compose project, the model's own unless named")
    options = parser.parse_args(arguments)
    try:
        if let := excepted(options.base):
            for each in let:
                print(f"::notice::two-versions: not run, since {each.adr} lets the change break the running version: "
                      f"{each.breaks} (ADR-440)")
            return 0
        held = images(model_of([MODEL]), units_at(options.base))
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as scratch:
            run(Stack(options.project, options.old, options.new, held, Path(scratch)))
    except Broken as broken:
        print(f"::error::two-versions: {broken} (ADR-440)", file=sys.stderr)
        return 1
    except release_gate.Refused as refusal:
        print(f"::error::two-versions: could not read: {refusal}", file=sys.stderr)
        return 2
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
