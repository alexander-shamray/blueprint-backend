#!/usr/bin/env python3
"""What `main-red-guard.yml` runs at merge time; the README beside it owns why.

Prints `stages=true|false` and `causes=<json>` for `$GITHUB_OUTPUT`, read from a pull request's merge commit.
"""

from __future__ import annotations

import argparse
import json
import subprocess
import sys
from pathlib import Path

import pipeline_gate

CAUSES = ".github/main-red-guard/causes.json"
STAGES = ".github/workflows/ci.yml"
CAUSE_KEYS = {"issue", "paths", "os", "run"}
RUNNERS = ("ubuntu-latest", "macos-latest", "windows-latest")
# The merge built here is read and never pushed, so its author is nobody.
NOBODY = ("-c", "user.name=main-red-guard", "-c", "user.email=main-red-guard@example.invalid")
REBASE = "rebase the branch onto main, whose push has GitHub build the merge again"


class GuardError(Exception):
    """The guard refuses, so no output is printed."""


def _git(root: Path, *arguments: str) -> str | None:
    """One read's output, or None where git refused it."""
    done = subprocess.run(
        ["git", "-C", str(root), *arguments],
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="surrogateescape",
        check=False,
    )
    return done.stdout if done.returncode == 0 else None


def _changed(root: Path, base: str, head: str) -> list[str] | None:
    # `-z` and no renames, as commit_builds.py reads a diff.
    out = _git(root, "diff", "--name-only", "--no-renames", "-z", base, head)
    return None if out is None else [path for path in out.split("\0") if path]


def load_causes(root: Path) -> list[dict]:
    """Each cause as the file writes it, the file refused whole on an entry the matrix could not run."""
    try:
        data = json.loads((root / CAUSES).read_text(encoding="utf-8"))
    except (OSError, ValueError) as error:
        raise GuardError(f"{CAUSES}: {error}") from error
    causes = data.get("causes") if isinstance(data, dict) else None
    if not isinstance(causes, list):
        raise GuardError(f"{CAUSES}: no `causes` list")
    for number, cause in enumerate(causes):
        where = f"{CAUSES}: cause {number}"
        if not isinstance(cause, dict) or set(cause) != CAUSE_KEYS:
            raise GuardError(f"{where} must hold exactly {', '.join(sorted(CAUSE_KEYS))}")
        if type(cause["issue"]) is not int or cause["issue"] <= 0:
            raise GuardError(f"{where}: issue is not an issue number")
        paths = cause["paths"]
        if not isinstance(paths, list) or not paths or not all(isinstance(path, str) and path for path in paths):
            raise GuardError(f"{where}: paths is not a list of path prefixes")
        if cause["os"] not in RUNNERS:
            raise GuardError(f"{where}: os is not one of {', '.join(RUNNERS)}")
        if not isinstance(cause["run"], str) or not cause["run"].strip():
            raise GuardError(f"{where}: run is empty")
    return causes


def skipped_stages(root: Path, paths: list[str]) -> bool:
    """Whether the pull request's own run answered `code` false, by the filters that run read: the merge's."""
    try:
        text = (root / STAGES).read_text(encoding="utf-8")
    except OSError as error:
        raise GuardError(f"ci.yml: {error}") from error
    filters = pipeline_gate.read_filters_by_name(text)
    if problems := pipeline_gate.check_code_filters(filters):
        raise GuardError("; ".join(problems))
    return not any(pipeline_gate.is_code(filters, path) for path in paths)


def _after(root: Path, since: str) -> list[str] | None:
    """What the head changed after `since`, or None to read the whole: the merge's `main` holds a commit
    `since` lacks, or this clone lacks `since`, as after a rebase."""
    if _git(root, "merge-base", "--is-ancestor", "HEAD^1", since) is None:
        return None
    return _changed(root, since, "HEAD^2")


def _older(root: Path, main: str) -> str | None:
    """The merge at `root` where it lacks `main`, the same head's merge into `main` then checked out in its place;
    None where it is current."""
    if _git(root, "merge-base", "--is-ancestor", main, "HEAD^1") is not None:
        return None
    merge, head = (_git(root, "rev-parse", revision).strip() for revision in ("HEAD", "HEAD^2"))
    if _git(root, "checkout", "--quiet", "--detach", main) is None:
        raise GuardError(f"this clone lacks main's {main}")
    if _git(root, *NOBODY, "merge", "--quiet", "--no-ff", "--no-gpg-sign", "--message", "merge", head) is None:
        raise GuardError(f"the head does not merge with main's {main}: {REBASE}")
    return merge


def decide(root: Path, main: str, since: str = "") -> dict:
    """Whether the stages run, and the causes whose checks do, for the merge commit checked out at `root`.

    The jobs can check out GitHub's merge alone, so one into an older `main` is refused where what is to run is not
    what it holds, and is otherwise tested with a notice."""
    if _git(root, "rev-parse", "--verify", "--quiet", "HEAD^2") is None:
        raise GuardError("HEAD is no merge commit, so it is not a pull request's merge")
    whole = _changed(root, "HEAD^1", "HEAD")
    if whole is None:
        raise GuardError("git could not say what the merge changes")
    # The pull request's run decided over the whole merge, so `since` narrows what runs, not whether it skipped.
    skipped = skipped_stages(root, whole)
    older = _older(root, main)
    if older and (whole := _changed(root, "HEAD^1", "HEAD")) is None:
        raise GuardError("git could not say what the merge into main changes")
    after = _after(root, since) if since else None
    paths = whole if after is None else after
    # A cause listed after `since` passed was never checked against what came before it.
    same = not since or _git(root, "show", f"{since}:{CAUSES}") == _git(root, "show", f"HEAD:{CAUSES}")
    reach = paths if same else whole
    causes = [cause for cause in load_causes(root) if any(path.startswith(tuple(cause["paths"])) for path in reach)]
    stages = skipped and bool(paths)
    if older and (stages or causes):
        told = f"GitHub's merge is into {_git(root, 'rev-parse', f'{older}^1').strip()}, older than main's {main}"
        for runs, path in ((stages, STAGES), (causes, CAUSES)):
            if runs and _git(root, "show", f"{older}:{path}") != _git(root, "show", f"HEAD:{path}"):
                raise GuardError(f"{told}, whose {path} it lacks: {REBASE}")
        print(f"::notice::{told}, and is what the jobs test", file=sys.stderr)
    return {"stages": stages, "causes": causes}


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("root", type=Path, help="a checkout of the pull request's merge commit, with its history")
    parser.add_argument("--main", required=True, help="the commit of `main` to decide for")
    parser.add_argument("--since", default="", help="the head the guard last passed on")
    arguments = parser.parse_args(argv[1:])
    try:
        decision = decide(arguments.root, arguments.main, arguments.since)
    except GuardError as error:
        print(f"::error::main-red-guard: {error}", file=sys.stderr)
        return 1
    print(f"stages={str(decision['stages']).lower()}")
    print(f"causes={json.dumps(decision['causes'], separators=(',', ':'))}")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
