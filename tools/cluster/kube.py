"""What the steps of a cluster run share: commands and their failures, the cluster's API and a Service's port."""

from __future__ import annotations

import contextlib
import os
import re
import subprocess
import time
from collections.abc import Callable, Iterator
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
HERE = Path(__file__).resolve().parent
STATE = ROOT / "artifacts" / "cluster"

NAME = "blueprint-cluster"


class ClusterError(Exception):
    """A step that did not do what it was asked."""


def say(message: str) -> None:
    print(message, flush=True)


def text(output: bytes | None) -> str:
    return (output or b"").decode("utf-8", errors="replace")


def call(
    *argv: str,
    stdin: str | bytes | None = None,
    env: dict[str, str] | None = None,
    show: bool = False,
    timeout: float = 900
) -> str:
    """Run one command to its end and return its output; `show` lets a long one print as it goes instead."""
    try:
        done = subprocess.run(
            argv,
            # Bytes, since text mode on Windows hands a container's shell CRLF.
            input=stdin if isinstance(stdin, bytes) else (stdin or "").encode(),
            stdout=None if show else subprocess.PIPE,
            stderr=None if show else subprocess.PIPE,
            env={**os.environ, **(env or {})},
            timeout=timeout)
    except FileNotFoundError:
        raise ClusterError(f"{argv[0]} is not on PATH") from None
    except subprocess.TimeoutExpired:
        raise ClusterError(f"`{' '.join(argv[:4])} …` did not end within {timeout:.0f}s") from None
    if done.returncode:
        raise ClusterError(f"`{' '.join(argv[:4])} …` exited {done.returncode}\n{text(done.stderr)}")
    return text(done.stdout)


def wait_for(what: str, ready: Callable[[], bool], seconds: float) -> None:
    """Ask until it holds, and once more at the deadline."""
    deadline = time.monotonic() + seconds
    while not ready():
        if time.monotonic() >= deadline:
            raise ClusterError(f"{what}: not within {seconds:.0f}s")
        time.sleep(1)


def kubectl(*args: str, stdin: str | None = None, timeout: float = 900) -> str:
    return call("kubectl", "--kubeconfig", str(STATE / "kubeconfig"), *args, stdin=stdin, timeout=timeout)


@contextlib.contextmanager
def forwarded(namespace: str, target: str, port: int) -> Iterator[int]:
    """A port of `service/<name>` or `deployment/<name>` on this machine, on a free one kubectl picks and prints."""
    process = subprocess.Popen(
        [
            "kubectl",
            "--kubeconfig",
            str(STATE / "kubeconfig"),
            "-n",
            namespace,
            "port-forward",
            target,
            f":{port}"],
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        encoding="utf-8")
    try:
        line = process.stdout.readline()
        match = re.search(r"127\.0\.0\.1:(\d+)", line)
        if match is None:
            raise ClusterError(f"no port-forward to {target}: {line.strip()}")
        yield int(match[1])
    finally:
        process.terminate()
        process.wait()


def step(what: str, action: Callable):
    started = time.monotonic()
    result = action()
    say(f"[{time.monotonic() - started:4.0f}s] {what}")
    return result
