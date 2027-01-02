#!/usr/bin/env python3
"""Name each pin that is moved by hand and has a newer release; the README owns the claim.

Exits 0 with every pin current, 1 with one behind, and 2 where a pin or a release list could not be read.
"""

from __future__ import annotations

import http.client
import json
import os
import re
import sys
import time
import urllib.request
from collections.abc import Callable, Iterable
from pathlib import Path
from typing import NamedTuple

REPO_ROOT = Path(__file__).resolve().parents[2]

DOTNET_RELEASES = "https://builds.dotnet.microsoft.com/dotnet/release-metadata/{channel}/releases.json"
GITHUB_RELEASES = "https://api.github.com/repos/{repo}/releases?per_page=100"
TIMEOUT_SECONDS = 30
# A lost connection on a weekly run would file an issue about nothing.
TRIES = 3
WAIT_SECONDS = 5

Version = tuple[int, ...]
Fetch = Callable[[str], object]

HELM = r"^ +version: v(\d+\.\d+\.\d+)$"
BROKER = "deploy/compose/rabbitmq/Dockerfile"


class PinError(Exception):
    """A pin or a release list that could not be read, so nothing may be said about it."""


class Pin(NamedTuple):
    name: str
    path: str
    # One group, the version as the file spells it.
    pattern: str
    # The newest release this pin could take, from the version it has now.
    newest: Callable[[Version, Fetch], Version]


def version(text: str) -> Version:
    return tuple(int(part) for part in text.split("."))


def spell(found: Version) -> str:
    return ".".join(map(str, found))


def fetch(url: str) -> object:
    headers = {"User-Agent": "pin-age"}
    token = os.environ.get("GH_TOKEN")
    if token and url.startswith("https://api.github.com/"):
        headers["Authorization"] = f"Bearer {token}"
    request = urllib.request.Request(url, headers=headers)
    for last in range(TRIES - 1, -1, -1):
        try:
            with urllib.request.urlopen(request, timeout=TIMEOUT_SECONDS) as answer:
                return json.load(answer)
        except (OSError, ValueError, http.client.HTTPException) as error:
            if not last:
                raise PinError(f"{url} was not read: {error}") from error
            time.sleep(WAIT_SECONDS)
    raise AssertionError("the last try returns or raises")


def newest_sdk(pinned: Version, get: Fetch) -> Version:
    """The channel's newest SDK; another channel is a move of the target framework, which is a decision."""
    url = DOTNET_RELEASES.format(channel=spell(pinned[:2]))
    answer = get(url)
    latest = answer.get("latest-sdk") if isinstance(answer, dict) else None
    if not isinstance(latest, str) or not re.fullmatch(r"\d+\.\d+\.\d+", latest):
        raise PinError(f"{url} names no released SDK")
    return version(latest)


def released(repo: str, get: Fetch) -> list[Version]:
    """Every full release of a GitHub repository, a draft, a prerelease and a tag that is no version left out."""
    url = GITHUB_RELEASES.format(repo=repo)
    answer = get(url)
    tags = [
        match[1]
        for release in (answer if isinstance(answer, list) else [])
        if not release.get("draft") and not release.get("prerelease")
        for match in [re.fullmatch(r"v?(\d+\.\d+\.\d+)(?:\+k3s\d+)?", release.get("tag_name") or "")]
        if match
    ]
    if not tags:
        raise PinError(f"{url} names no release")
    return [version(tag) for tag in tags]


def newest_release(repo: str, line: int = 0, width: int = 3) -> Callable[[Version, Fetch], Version]:
    """The newest release that shares the pin's first `line` numbers, cut to the `width` the pin is spelled in."""

    def newest(pinned: Version, get: Fetch) -> Version:
        same = [found for found in released(repo, get) if found[:line] == pinned[:line]]
        # The list is the newest hundred, so a line with none in it has ended rather than stood still.
        if not same:
            raise PinError(f"{repo} has no recent release of the {spell(pinned[:line])} line")
        return max(same)[:width]

    return newest


PINS = [
    Pin(".NET SDK", "global.json", r'"version": *"(\d+\.\d+\.\d+)"', newest_sdk),
    # Helm 4 changes what a chart renders to, so it is a decision and not a bump.
    Pin("Helm", ".github/workflows/helm.yml", HELM, newest_release("helm/helm", line=1)),
    Pin("Helm for the removals", ".github/workflows/ci.yml", HELM, newest_release("helm/helm", line=1)),
    # Removed with: Catalog, Inventory, Notifications, Ordering, Payments, Receipts, Shipping
    Pin("Helm for the cluster run", ".github/workflows/cluster.yml", HELM, newest_release("helm/helm", line=1)),
    # /Removed with
    Pin("Helm for the rollout", ".github/workflows/deploy.yml", HELM, newest_release("helm/helm", line=1)),
    # Removed with: Catalog, Inventory, Notifications, Ordering, Payments, Receipts, Shipping
    Pin(
        "Prometheus for the cluster run",
        "tools/cluster/rollout.py",
        r"prom/prometheus:v(\d+\.\d+\.\d+)",
        newest_release("prometheus/prometheus", line=1)),
    # The Kubernetes a chart is tried on is chosen; its patches are not.
    Pin(
        "k3s",
        "tools/cluster/cluster.py",
        r"rancher/k3s:v(\d+\.\d+\.\d+)-k3s\d+",
        newest_release("k3s-io/k3s", line=2)),
    # /Removed with
    Pin(
        "actionlint",
        ".github/workflows/ci.yml",
        r"^ +ACTIONLINT_VERSION: (\d+\.\d+\.\d+)$",
        newest_release("rhysd/actionlint")),
    # The tag is a minor's, whose patches Dependabot brings by digest or a rebuild takes.
    Pin(
        "RabbitMQ",
        BROKER,
        r"^FROM rabbitmq:(\d+\.\d+)-",
        newest_release("rabbitmq/rabbitmq-server", line=1, width=2)),
    # Built for one broker line, so it moves inside the line it has (ADR-438).
    Pin(
        "RabbitMQ delayed exchange",
        BROKER,
        r"/rabbitmq-delayed-message-exchange/releases/download/v(\d+\.\d+\.\d+)/",
        newest_release("cloudamqp/rabbitmq-delayed-message-exchange", line=2)),
]


def pinned(root: Path, pin: Pin) -> Version:
    try:
        text = (root / pin.path).read_text(encoding="utf-8")
    except OSError as error:
        raise PinError(f"{pin.path} was not read: {error}") from error
    found = set(re.findall(pin.pattern, text, re.MULTILINE))
    if len(found) != 1:
        raise PinError(f"{pin.path} names {len(found)} versions of {pin.name} where this reads one")
    return version(found.pop())


def behind(root: Path, pins: Iterable[Pin], get: Fetch) -> tuple[list[str], list[str]]:
    """The pins with a newer release and the ones not read, a line each; one unread hides no other."""
    stale, unread = [], []
    for pin in pins:
        try:
            now = pinned(root, pin)
            newest = pin.newest(now, get)
        except PinError as error:
            unread.append(f"{pin.name}: {error}")
            continue
        if newest > now:
            stale.append(f"{pin.name}: {spell(now)} in {pin.path}, {spell(newest)} is released")
    return stale, unread


def main(root: Path = REPO_ROOT, get: Fetch = fetch) -> int:
    stale, unread = behind(root, PINS, get)
    for line in stale:
        print(f"behind: {line}")
    for line in unread:
        print(f"not read: {line}")
    if unread:
        return 2
    if stale:
        return 1
    print(f"All {len(PINS)} pins moved by hand are on their newest release.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
