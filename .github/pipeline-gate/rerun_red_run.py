"""Rerun a red first attempt of a push run on main once, unless a newer run stands in (ADR-210, ADR-396, ADR-400).

Usage: rerun_red_run.py <owner/repo> <run-id>; it writes `second`, `conclusion` and `why` to `$GITHUB_OUTPUT`
and exits 0 whatever the rerun did, as `main-red.yml`'s `file` job files every `second` but `passed`,
`replaced` and `superseded`."""

from __future__ import annotations

import json
import os
import re
import secrets
import subprocess
import sys
import tempfile
import time
from collections.abc import Callable, Mapping
from pathlib import Path

import pipeline_gate
import read_cancelled_run

TRACKER = "Flaky tests tracker"
POLL_SECONDS = 60
# Under the job's `timeout-minutes`, so a rerun that outlasts it is filed rather than cut off unheard.
DEADLINE_MINUTES = 300
UNREAD = "- its jobs could not be read"

_PASSED = ("success", "skipped", "neutral")
# Each job a JSON line, with the names of its steps that did not pass.
_JOBS = ('.jobs[] | {name, conclusion, steps: [(.steps // [])[]'
         ' | select(.conclusion | IN("failure", "cancelled", "timed_out")) | .name]} | @json')

# What ci.yml's jobs and steps that push an image or a package are named by; the suite holds it to that.
PUBLISHING_JOB = "publish-"
PUBLISHING_STEP = "Push "
# Each publishing job a JSON line, with how it and each of its publishing steps ended.
_PUBLISHED = (f'.jobs[] | select(.name | startswith("{PUBLISHING_JOB}"))'
              ' | {name, conclusion, pushes: [(.steps // [])[]'
              f' | select(.name | startswith("{PUBLISHING_STEP}")) | .conclusion]}} | @json')

IMAGES = "publish-images"
PACKAGES = "publish-packages"
# The artifact ci.yml's `changes` job keeps the names of the path filters a push matched in.
MATCHED = "changed-filters"

Gh = Callable[..., str]


def read_first(gh: Gh, repo: str, run_id: str) -> list[dict] | None:
    """Each job of the first attempt, None when they cannot be read.

    Read before the rerun, which makes a second attempt the run's latest.
    """
    try:
        lines = gh(
            "api",
            "--paginate",
            f"repos/{repo}/actions/runs/{run_id}/attempts/1/jobs?per_page=100",
            "--jq",
            _JOBS).splitlines()
        return [json.loads(line) for line in lines if line.strip()]
    except (subprocess.CalledProcessError, ValueError):
        return None


def describe(jobs: list[dict] | None) -> str:
    """Each failed job and its steps that did not pass, a Markdown line each."""
    return "\n".join(
        f"- `{job['name']}` ({job['conclusion']}): "
        + (", ".join(f"`{step}`" for step in job["steps"]) or "no step failed")
        for job in jobs or () if job["conclusion"] not in _PASSED
    ) or UNREAD


def publishing_filters(workflow_text: str) -> dict[str, set[str]]:
    """The path filters that decide what each publishing job of ci.yml pushes."""
    condition = pipeline_gate.read_job_condition(workflow_text, PACKAGES) or ""
    return {
        IMAGES: {name for name, _ in pipeline_gate.read_image_matrix(workflow_text)},
        PACKAGES: set(re.findall(r"needs\.changes\.outputs\.([a-z-]+) == 'true'", condition)),
    }


def matched_filters(gh: Gh, repo: str, run_id: str) -> set[str] | None:
    """The path filters the run's push matched, None when it kept no list of them that can be read."""
    with tempfile.TemporaryDirectory() as directory:
        try:
            gh("run", "download", run_id, "-R", repo, "-n", MATCHED, "-D", directory)
            return set(json.loads((Path(directory) / f"{MATCHED}.json").read_text(encoding="utf-8")))
        except (subprocess.CalledProcessError, ValueError, OSError):
            return None


def owed_publishes(gh: Gh, repo: str, run_id: str, jobs: list[dict]) -> list[str]:
    """The publishing jobs that pushed nothing they should have, by name, or by what their legs' names open with.

    `publish-packages` skipped behind a failure reads as when its filters skip it, and `publish-images` skipped
    whole names no leg, so the filters the push matched say what was due (ADR-400). Unread, a job is owed whole.
    """
    unpushed = {job["name"]: job["conclusion"] for job in jobs
                if job["name"].startswith(PUBLISHING_JOB) and job["conclusion"] not in ("success", "neutral")}
    if IMAGES not in unpushed and unpushed.get(PACKAGES) != "skipped":
        return list(unpushed)
    filters = publishing_filters(pipeline_gate.WORKFLOW.read_text(encoding="utf-8"))
    matched = matched_filters(gh, repo, run_id)
    owed = []
    for name, conclusion in unpushed.items():
        if matched is not None and name == IMAGES:
            owed += [f"{name} ({leg}" for leg in sorted(filters[name] & matched)]
        elif matched is None or conclusion != "skipped" or filters[PACKAGES] & matched:
            owed.append(name)
    return owed


def pays(name: str, jobs: list[dict]) -> bool:
    """Whether a run's publishing jobs include every push `name` stands for, each of them passed."""
    legs = [job for job in jobs if job["name"] == name or job["name"].startswith(f"{name}, ")]
    return bool(legs) and all(
        job["conclusion"] == "success" and job["pushes"] and all(push == "success" for push in job["pushes"])
        for job in legs)


def unpublished(gh: Gh, repo: str, run_id: str, jobs: list[dict], newer: list[str]) -> list[str]:
    """The publishes this run owes that no newer run made in its place (ADR-396).

    A publishing job is path-filtered, so a newer run may skip it, or pass it with its push skipped. A newer
    run whose jobs cannot be read published nothing that is known.
    """
    owed = owed_publishes(gh, repo, run_id, jobs)
    for newer_id in newer:
        if not owed:
            break
        try:
            lines = gh(
                "api",
                "--paginate",
                f"repos/{repo}/actions/runs/{newer_id}/jobs?per_page=100",
                "--jq",
                _PUBLISHED).splitlines()
            published = [json.loads(line) for line in lines if line.strip()]
        except (subprocess.CalledProcessError, ValueError):
            continue
        owed = [name for name in owed if not pays(name, published)]
    return owed


def comment_on_tracker(gh: Gh, repo: str, body: str) -> None:
    """A flake that reruns green is still written down; a tracker that cannot take it is a warning.

    The rerun, which is what unblocks `main`, has already started by then.
    """
    try:
        issues = json.loads(gh(
            "issue",
            "list",
            "-R",
            repo,
            "--state",
            "open",
            "--label",
            "flaky",
            "--limit",
            "100",
            "--json",
            "number,title"))
        tracker = next((issue["number"] for issue in issues if issue["title"] == TRACKER), None)
        if tracker is None:
            print(f"::warning::no open {TRACKER} issue, so the first red attempt is not recorded")
            return
        gh("issue", "comment", str(tracker), "-R", repo, "--body", body)
    except (subprocess.CalledProcessError, ValueError):
        print(f"::warning::the {TRACKER} could not be commented on, so the first red attempt is not recorded")


def wait_for_second(
    gh: Gh,
    repo: str,
    run_id: str,
    sleep: Callable[[float], None],
    clock: Callable[[], float],
    deadline: float
) -> str | None:
    """The conclusion of the run's second attempt once it completes, None past the deadline."""
    while True:
        try:
            attempt, status, conclusion = gh(
                "api",
                f"repos/{repo}/actions/runs/{run_id}",
                "--jq",
                '[.run_attempt, .status, (.conclusion // "")] | @tsv').rstrip("\n").split("\t")
            if int(attempt) >= 2 and status == "completed":
                return conclusion
        except (subprocess.CalledProcessError, ValueError):
            pass  # A read that fails once is read again; the deadline bounds it.
        if clock() >= deadline:
            return None
        sleep(POLL_SECONDS)


def newer_runs(gh: Gh, repo: str, run_id: str, workflow_id: str) -> str | None:
    """The ids of the workflow's push runs on main newer than this one, None when they cannot be read.

    A newer run tests main's newer head and is heard on its own; rerunning this one beside it would, under
    the ref-keyed `cancel-in-progress` groups most watched workflows use, cancel it or its own rerun.
    """
    try:
        return gh(
            "api",
            f"repos/{repo}/actions/workflows/{workflow_id}/runs?branch=main&event=push&per_page=20",
            "--jq",
            f".workflow_runs[] | select(.id > {int(run_id)}) | .id").strip()
    except (subprocess.CalledProcessError, ValueError):
        return None


def rerun_attempt(gh: Gh, repo: str, run_id: str) -> int:
    """The run's latest attempt, 1 when it cannot be read."""
    try:
        return int(gh("api", f"repos/{repo}/actions/runs/{run_id}", "--jq", ".run_attempt").strip())
    except (subprocess.CalledProcessError, ValueError):
        return 1


def judge_second(gh: Gh, repo: str, run_id: str, conclusion: str) -> tuple[str, str]:
    """`passed`, `replaced` or `red`, and why a red one is red, read as ADR-196 reads a first attempt."""
    if conclusion in _PASSED:
        return "passed", ""
    if conclusion != "cancelled":
        return "red", ""
    try:
        reason = read_cancelled_run.read_run(gh, repo, run_id)
    except (subprocess.CalledProcessError, ValueError):
        reason = "Its jobs could not be read."
    return ("replaced", "") if not reason else ("red", reason)


def rerun(
    gh: Gh,
    repo: str,
    run_id: str,
    env: Mapping[str, str],
    sleep: Callable[[float], None],
    clock: Callable[[], float]
) -> dict[str, str]:
    deadline = clock() + DEADLINE_MINUTES * 60
    jobs = read_first(gh, repo, run_id)
    failed = describe(jobs)
    newer = newer_runs(gh, repo, run_id, env.get("WORKFLOW_ID", ""))
    if newer is None:
        return {
            "second": "unread",
            "conclusion": "",
            "why": "Whether a newer run of it on main exists could not be read, and a rerun beside one "
                   f"could cancel it, so its failed jobs were not rerun.\n\n{failed}"}
    if newer:
        if jobs is None:
            return {
                "second": "unread",
                "conclusion": "",
                "why": "A newer run of it on main exists, but whether this one left an image or a package "
                       f"unpublished could not be read, so its failed jobs were not rerun.\n\n{failed}"}
        owed = unpublished(gh, repo, run_id, jobs, newer.split())
        if not owed:
            print(f"a newer push run on main ({newer.split()[0]}) is the one heard, so this one is not rerun")
            return {"second": "superseded", "conclusion": "", "why": ""}
        print(f"no newer push run on main published what these did not, so this one is rerun: {', '.join(owed)}")
    try:
        gh("run", "rerun", run_id, "--failed", "-R", repo)
    except subprocess.CalledProcessError:
        # A person may have rerun it first; then that attempt is the second one.
        if rerun_attempt(gh, repo, run_id) < 2:
            print("::error::the failed jobs could not be rerun, so the first attempt is filed")
            return {
                "second": "refused",
                "conclusion": "",
                "why": f"GitHub refused to rerun its failed jobs, so this is its first attempt.\n\n{failed}"}

    workflow = env.get("WORKFLOW", "")
    comment_on_tracker(
        gh,
        repo,
        "\n".join((
            f"The `{workflow}` push run on `main` at {env.get('HEAD_SHA', '')} ended "
            f"`{env.get('CONCLUSION', '')}` on its first attempt, and its failed jobs were rerun once: "
            f"{env.get('RUN_URL', '')}",
            "",
            failed,
            "",
            f"A second attempt that passes makes it a flake; a red one files `main is red: {workflow}`.",
            "",
            "Commented by main-red.yml (ADR-210).",
        )))

    conclusion = wait_for_second(gh, repo, run_id, sleep, clock, deadline)
    if conclusion is None:
        return {
            "second": "unfinished",
            "conclusion": "",
            "why": f"Its failed jobs were rerun once, and the second attempt had not finished after "
                   f"{DEADLINE_MINUTES} minutes.\n\nWhat failed on the first attempt:\n{failed}"}
    second, reason = judge_second(gh, repo, run_id, conclusion)
    why = f"Its failed jobs were rerun once, and the second attempt ended `{conclusion}` too."
    if reason:
        why += f" {reason}"
    return {"second": second, "conclusion": conclusion, "why": f"{why}\n\nWhat failed on the first attempt:\n{failed}"}


def write_outputs(path: str, outputs: Mapping[str, str]) -> None:
    """In `$GITHUB_OUTPUT`'s delimited form, since `why` runs over several lines."""
    with open(path, "a", encoding="utf-8") as output:
        for key, value in outputs.items():
            delimiter = f"EOF_{secrets.token_hex(16)}"
            output.write(f"{key}<<{delimiter}\n{value}\n{delimiter}\n")


def run_gh(*arguments: str) -> str:
    return subprocess.run(["gh", *arguments], capture_output=True, encoding="utf-8", check=True).stdout


def main(
    argv: list[str],
    gh: Gh = run_gh,
    env: Mapping[str, str] = os.environ,
    sleep: Callable[[float], None] = time.sleep,
    clock: Callable[[], float] = time.monotonic
) -> int:
    repo, run_id = argv[1:]
    outputs = rerun(gh, repo, run_id, env, sleep, clock)
    print(f"second attempt: {outputs['second']}")
    write_outputs(env["GITHUB_OUTPUT"], outputs)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
