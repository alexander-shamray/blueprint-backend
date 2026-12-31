#!/usr/bin/env python3
"""Delete the GHCR versions ADR-199, ADR-307 and ADR-371 do not keep. Without --delete, only report.

    python tools/ci-cost/ghcr_prune.py [--repo owner/name] [--delete | --unmatrixed]
"""

from __future__ import annotations

import argparse
import re
import sys
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timedelta, timezone
from itertools import islice
from pathlib import Path
from typing import Callable

from ci_cost import (
    Fetch,
    Manifest,
    SEARCH_CAP,
    WORKERS,
    gh,
    gh_text,
    origin_repo,
    package_root,
    paged,
    parse,
    registry,
    stamp,
    versions_path)

KEEP_DAYS = 14
# A conformance image's own window (ADR-371): the repository that pins one records nothing a prune can read.
CONFORMANCE_KEEP_DAYS = 180
CONFORMANCE_SUFFIX = "-conformance"
KEEP_NEWEST = 10
# What one bad run can do. Raising it is the owner's trade-off, and a backlog that grows past it fails (ADR-414).
MAX_DELETES = 400
# What a deleting run asks to find of the hour's requests before it starts: about 310 of them list the versions. The
# reserve is what its deletions leave, for the comparison after them and for the other jobs' tokens (ADR-432).
RUN_REQUESTS = 600
RESERVE = 100
COMMIT_TAG = re.compile(r"[0-9a-f]{40}")
REFERRER_TAG = re.compile(r"sha256-[0-9a-f]{64}")
# deploy.yml's run-name, which is the one place the API keeps a dispatch's inputs.
ROLLOUT_TITLE = re.compile(r"Roll \S+ to (.*)")
ROLLOUT_RUNS = "actions/workflows/deploy.yml/runs?event=workflow_dispatch"
CI_WORKFLOW = Path(__file__).parents[2] / ".github" / "workflows" / "ci.yml"
IMAGE_LEG = re.compile(r"^\s+image: ([a-z0-9-]+)\s*$", re.MULTILINE)
# The package compose.yml's LAYER_CACHE names, under the repository's name as the matrix's are.
LAYER_CACHE = "compose-cache"
# The span a backlog is judged over, and how many earlier runs may be asked for the figure at its far end (ADR-414).
TREND = timedelta(days=2)
TREND_RUNS = 20
PRUNE_RUNS = "actions/workflows/ghcr-prune.yml/runs"
# The events whose runs hold that figure: a dispatch is a person asking (ADR-432).
PRUNE_EVENTS = ("schedule", "workflow_run")
PRUNE_JOB = "prune"
# What a run prints of its backlog and of a package it could not judge, which a later run reads back from its log.
OWED = "versions in all, of which a run deletes at most"
UNJUDGED = "nothing judged, a read was refused"
OWED_LINE = re.compile(rf"^(?:\S+ )?([\d,]+) {OWED} ", re.MULTILINE)

ReadLog = Callable[[str], str]


def image_packages(repo: str, workflow: Path = CI_WORKFLOW) -> list[str]:
    """The packages `ci.yml`'s matrix pushes (ADR-200), under the repository's name, since `$REGISTRY` carries it."""
    images = IMAGE_LEG.findall(workflow.read_text(encoding="utf-8"))
    if not images:
        raise LookupError(f"{workflow} names no image, so the matrix's shape moved and this read is what is broken")
    return sorted({f"{repo.split('/')[1]}/{image}" for image in images})


def cache_package(repo: str) -> str:
    """The compose smoke's layer cache, which the prune judges beside the matrix's images (ADR-307)."""
    return f"{repo.split('/')[1]}/{LAYER_CACHE}"


def unmatrixed(fetch: Fetch, repo: str, root: str, matrix: list[str]) -> list[str]:
    """The repository's container packages the matrix no longer names, which the prune never judges again.

    The layer cache is in no image leg and is judged all the same (ADR-307), so it is set aside by name.
    The owner's package listing answers a job's token with HTTP 400 (ADR-200), so only a person's token reads it.
    """
    listed = {package["name"] for package in paged(fetch, f"{root}?package_type=container")
              if (package.get("repository") or {}).get("full_name", "").casefold() == repo.casefold()}
    if not listed & set(matrix):
        raise LookupError(f"the listing holds none of the matrix's packages for {repo}: it was refused, "
                          "emptied by a token without read:packages, or filtered by another spelling of the name")
    return sorted(listed - set(matrix) - {cache_package(repo)})


def rolled_tags(fetch: Fetch, repo: str) -> set[str]:
    """Every commit a dispatch of the rollout named. A title this cannot read refuses, since a miss loses an image.

    A tag that is no commit names nothing: `image_revision` refuses that rollout, so no release pins what it named.
    """
    runs = f"repos/{repo}/{ROLLOUT_RUNS}"
    total = fetch(f"{runs}&per_page=1")["total_count"]
    if total > SEARCH_CAP:
        raise LookupError(f"{total} rollouts, more than the runs endpoint answers: a rolled tag could be missed")
    tags = set()
    for run in paged(fetch, runs, "workflow_runs"):
        match = ROLLOUT_TITLE.fullmatch(run["display_title"])
        if not match:
            raise LookupError(f"run {run['id']} is titled {run['display_title']!r}, which names no tag: read what "
                              "it rolled, keep that image by a tag of its own, and delete the run")
        if COMMIT_TAG.fullmatch(match[1]):
            tags.add(match[1])
    return tags


def tags_of(version: dict) -> list[str]:
    return version["metadata"]["container"]["tags"]


def touched(version: dict) -> datetime:
    # A rebuild of identical bytes tags an existing version, which moves only its updated_at.
    return max(parse(version["created_at"]), parse(version["updated_at"]))


def keep_days(package: str) -> int:
    return CONFORMANCE_KEEP_DAYS if package.endswith(CONFORMANCE_SUFFIX) else KEEP_DAYS


def kept_for_themselves(versions: list[dict], rolled: set[str], now: datetime, days: int = KEEP_DAYS) -> list[dict]:
    """The versions kept whatever else names them: recent, among the newest images, rolled, or with another tag.

    Another tag is neither a commit nor a referrers tag: `main`, one put on by hand, and the rollout's own on the
    digest it verified (ADR-201), so a rebuilt commit tag moves alone.
    """
    cut = now - timedelta(days=days)
    images = [v for v in versions if any(COMMIT_TAG.fullmatch(tag) for tag in tags_of(v))]
    newest = sorted(images, key=touched, reverse=True)[:KEEP_NEWEST]
    return [v for v in versions if v in newest or touched(v) >= cut or any(
        tag in rolled or not (COMMIT_TAG.fullmatch(tag) or REFERRER_TAG.fullmatch(tag)) for tag in tags_of(v))]


def closure(manifest: Manifest, package: str, version: dict, referrers: dict[str, str]) -> set[str]:
    """The digests one version needs: an index's children, and each one's signature and attestations."""
    needed: set[str] = set()
    waiting = [version["name"]]
    while waiting:
        digest = waiting.pop()
        if digest in needed:
            continue
        needed.add(digest)
        waiting += [child["digest"] for child in manifest(package, digest).get("manifests", [])]
        if digest.replace(":", "-") in referrers:
            waiting.append(referrers[digest.replace(":", "-")])
    return needed


def deletion_order(version: dict) -> tuple[int, datetime]:
    """Images, then other tags, then what they name, so a capped run never leaves a tag that no longer pulls."""
    tags = tags_of(version)
    return (0 if any(COMMIT_TAG.fullmatch(tag) for tag in tags) else 1 if tags else 2, touched(version))


def within_cap(doomed: list[tuple[str, dict]], cap: int) -> list[tuple[str, dict]]:
    """A run's deletions, the cap shared among the packages in proportion to what each has to lose (ADR-391).

    One queue by age would leave a package whose doomed versions are the youngest waiting on all the others.
    """
    queues: dict[str, list[dict]] = {}
    for package, version in doomed:
        queues.setdefault(package, []).append(version)
    placed = [(place / len(queue), package, version) for package, queue in queues.items()
              for place, version in enumerate(sorted(queue, key=deletion_order))]
    return [(package, version) for _, package, version in sorted(placed, key=lambda entry: entry[0])[:cap]]


def plan(
    manifest: Manifest,
    package: str,
    versions: list[dict],
    rolled: set[str],
    now: datetime,
    workers: int = WORKERS
) -> list[dict]:
    """What may go. Any manifest left unread raises, so a package is never judged on half its graph."""
    kept = kept_for_themselves(versions, rolled, now, keep_days(package))
    referrers = {tag: v["name"] for v in versions for tag in tags_of(v) if REFERRER_TAG.fullmatch(tag)}
    needed = {v["name"] for v in kept}
    with ThreadPoolExecutor(workers) as pool:
        for digests in pool.map(lambda v: closure(manifest, package, v, referrers), [v for v in kept if tags_of(v)]):
            needed |= digests
    return [v for v in versions if v["name"] not in needed]


def cache_plan(versions: list[dict]) -> list[dict]:
    """What may go from the layer cache (ADR-307): each version no tag names, whatever its age.

    An export re-points its service's tag and leaves the one it replaced bare, and a cache manifest names blobs,
    never another manifest, so a tag keeps all its version needs and no manifest is read.
    """
    return [v for v in versions if not tags_of(v)]


def requests_left(fetch: Fetch, when: str) -> int:
    """What is left of the hour's requests, which the repository's job tokens share. GitHub counts no such read.

    The whole figure is printed, since a green run's log is the only place a job's limit and its sharing show (ADR-432).
    """
    core = fetch("rate_limit")["resources"]["core"]
    reset = stamp(datetime.fromtimestamp(core["reset"], timezone.utc))
    print(f"the hour's requests {when}: {core['remaining']:,} of {core['limit']:,} left, {core['used']:,} used, "
          f"reset at {reset}")
    return core["remaining"]


def owed_in(log: str) -> int | None:
    """The backlog a run's log gives, or None where it gives none or left a package out of it."""
    found = OWED_LINE.search(log)
    return int(found[1].replace(",", "")) if found and UNJUDGED not in log else None


def earlier_backlog(fetch: Fetch, read_log: ReadLog, repo: str, now: datetime) -> tuple[int, str] | None:
    """The newest backlog a run at least TREND old found, of PRUNE_EVENTS, and when that run was created (ADR-414).

    None is where no run tried holds one, which only later runs mend. A refused read raises where none gave a figure.
    """
    before = stamp(now - TREND).replace(":", "%3A")
    listing = paged(fetch, f"repos/{repo}/{PRUNE_RUNS}?created=%3C%3D{before}", "workflow_runs")
    # A skipped run was not opted in, or followed no push, so it owes no figure and takes no place.
    runs = list(islice(
        (run for run in listing if run["event"] in PRUNE_EVENTS and run["conclusion"] != "skipped"),
        TREND_RUNS))
    refused = 0
    for run in runs:
        try:
            # The first attempt, since a re-run's log would date its figure later than the run.
            jobs = fetch(f"repos/{repo}/actions/runs/{run['id']}/attempts/1/jobs")["jobs"]
            job = next((job for job in jobs if job["name"] == PRUNE_JOB), None)
            owed = owed_in(read_log(f"repos/{repo}/actions/jobs/{job['id']}/logs")) if job else None
        except LookupError as error:
            print(f"run {run['id']}: its log was not read: {error}")
            # An expired log is gone for good, so it is a run with no figure rather than a refusal to act on.
            refused += "(HTTP 410)" not in str(error)
            continue
        if owed is not None:
            return owed, run["created_at"]
        print(f"run {run['id']}: its log gives no whole backlog")
    if refused:
        raise LookupError(f"none of the {len(runs)} runs before {stamp(now - TREND)} gave a backlog, and "
                          f"{refused} of them could not be read")
    return None


def falls_behind(fetch: Fetch, read_log: ReadLog, repo: str, now: datetime, owed: int, left: int) -> bool:
    """Whether a backlog the next run cannot clear has grown over TREND, or a refused read hid it (ADR-414)."""
    over = f"{left:,} versions left, more than the {MAX_DELETES:,} the next run can delete"
    try:
        earlier = earlier_backlog(fetch, read_log, repo, now)
    except LookupError as error:
        print(f"::error::{over}, and no earlier backlog was read to judge them by: {error}")
        return True
    if earlier is None:
        print(f"::warning::{over}; no earlier run tried holds a figure to say whether the backlog grows")
        return False
    was, when = earlier
    trend = f"this run found {owed:,} and the run of {when} found {was:,}"
    if owed > was:
        print(f"::error::{over}, and the backlog grows: {trend}")
        return True
    print(f"{over}, but the backlog {'shrinks' if owed < was else 'is level'}: {trend}")
    return False


def main(
    argv: list[str] | None = None,
    fetch: Fetch = gh,
    manifest: Manifest | None = None,
    now: datetime | None = None,
    delete: Fetch | None = None,
    packages: list[str] | None = None,
    read_log: ReadLog = gh_text
) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--repo", help="owner/name; the origin remote's by default")
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--delete", action="store_true", help="delete what the report names")
    mode.add_argument(
        "--unmatrixed",
        action="store_true",
        help="only list the packages the image matrix dropped; needs a person's token, not a job's")
    args = parser.parse_args(argv)
    repo = args.repo or origin_repo()
    # Before any other request, since one the hour cannot pay for is refused and waits for its reset.
    if args.delete and (hour := requests_left(fetch, "at the start")) < RUN_REQUESTS:
        print(f"::notice::nothing read or deleted: {hour:,} of the hour's requests are left, and a run starts with at "
              f"least {RUN_REQUESTS:,}")
        return 0
    root = package_root(fetch, repo)
    if args.unmatrixed:
        try:
            dropped = unmatrixed(fetch, repo, root, packages or image_packages(repo))
        except LookupError as error:
            print(f"nothing judged: {error}")
            return 2
        for package in dropped:
            print(f"{package}: in no image leg of ci.yml, so no run prunes it")
        print(f"{len(dropped):,} packages the matrix dropped")
        return 1 if dropped else 0
    now = now or datetime.now(timezone.utc)
    manifest = manifest or registry(repo)
    rolled = rolled_tags(fetch, repo)

    failed = 0
    doomed: list[tuple[str, dict]] = []
    for package in packages or [*image_packages(repo), cache_package(repo)]:
        try:
            versions = list(paged(fetch, versions_path(root, package)))
            going = (cache_plan(versions) if package == cache_package(repo)
                     else plan(manifest, package, versions, rolled, now))
        except LookupError as error:
            print(f"{package}: {UNJUDGED}: {error}")
            failed += 1
            continue
        print(f"{package}: {len(versions):,} versions, {len(going):,} not kept")
        doomed += [(package, version) for version in going]

    unjudged = failed
    print(f"{len(doomed):,} {OWED} {MAX_DELETES:,}")
    if not args.delete:
        print("Nothing deleted: this run was not asked to.")
        return 1 if failed else 0

    remove = delete or (lambda path: gh(path, "DELETE"))
    deleted = 0
    # A tag that would not go keeps what it names until a later run gets past it.
    blocked: set[str] = set()
    cap = min(MAX_DELETES, max(0, requests_left(fetch, "before deleting") - RESERVE))
    if cap < min(MAX_DELETES, len(doomed)):
        print(f"{cap:,} deletions at most, since the hour's requests are nearly spent")
    for package, version in within_cap(doomed, cap):
        if package in blocked and not any(COMMIT_TAG.fullmatch(tag) for tag in tags_of(version)):
            continue
        try:
            remove(f"{versions_path(root, package)}/{version['id']}")
            deleted += 1
        except LookupError as error:
            print(f"{package}@{version['name']} not deleted: {error}")
            failed += 1
            blocked.add(package)
    print(f"{deleted:,} versions deleted")
    left = len(doomed) - deleted
    # A run that left a package out is red already, and its backlog is too short to compare.
    behind = left > MAX_DELETES and not unjudged and falls_behind(fetch, read_log, repo, now, len(doomed), left)
    return 1 if failed or behind else 0


if __name__ == "__main__":
    sys.exit(main())
