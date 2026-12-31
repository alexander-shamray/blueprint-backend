"""compose_build.sh: every service a model builds reads its own tag of the layer cache."""
from __future__ import annotations

import json
import os
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path

from test_image_retry import BASH

HELPER = Path(__file__).resolve().parent / "compose_build.sh"
MODEL = {"services": {
    "sql": {"image": "sql:1"},
    "keycloak": {"build": {"context": "k"}},
    "api": {"image": "r/api:main", "build": {"context": "a"}}}}

# A layer the registry named and did not serve, in BuildKit's own words.
NOT_SERVED = (
    "target api: failed to solve: failed to copy: httpReadSeeker: failed open: could not fetch content descriptor "
    "sha256:5bea (application/vnd.oci.image.layer.v1.tar+gzip) from remote: not found")
UNSERVED = (
    NOT_SERVED,
    "failed to solve: failed to compute cache key: failed to copy: read tcp 10.1.0.4:1->140.82.1.1:443: read: "
    "connection reset by peer",
    "target api: failed to solve: r/a:1: failed to resolve source metadata for r/a:1: unexpected status from HEAD "
    "request to https://r/v2/a/manifests/1: 503 Service Unavailable",
    'failed to solve: r/a:1: failed to resolve source metadata for r/a:1: failed to do request: Head "https://r/v2/a": '
    "dial tcp: i/o timeout",
    "failed to solve: r/a:1: failed to authorize: failed to fetch anonymous token: Get "
    '"https://r/token": net/http: TLS handshake timeout')
OWN_FAULTS = (
    'target api: failed to solve: process "/bin/sh -c dotnet publish" did not complete successfully: exit code: 1',
    'failed to solve: process "/bin/sh -c echo failed to do request: " did not complete successfully: exit code: 1',
    "failed to solve: r/a:typo: failed to resolve source metadata for r/a:typo: r/a:typo: not found",
    "failed to solve: r/a:1: failed to authorize: failed to fetch anonymous token: unexpected status from GET request "
    "to https://r/token: 403 Forbidden",
    # A step that prints the registry's words, and a cache the build went on without.
    f"#9 1.2 {NOT_SERVED}\n#4 ERROR: failed to do request: Head \"https://r/v2/a\": EOF\n"
    "failed to solve: failed to read dockerfile: open Dockerfile: no such file or directory")

# `config` answers the model; `build` keeps its arguments and the override, which the helper deletes, and fails as often
# as FAILED_BUILDS says, with FAULT as its last words.
DOCKER = r"""#!/usr/bin/env bash
case " $* " in
  *" config "*) [ -z "$BROKEN" ] || exit 1; cat "$STATE/model.json" ;;
  *" build "*) printf '%s\n' "$@" > "$STATE/arguments"; cp "$5" "$STATE/override.json"
    echo build >> "$STATE/builds"
    [ "$(wc -l < "$STATE/builds")" -gt "$FAILED_BUILDS" ] || { printf '%s\n' "$FAULT" >&2; exit 17; } ;;
esac
"""
# The helper's shell reads it first, so a wait is written down and not sat through.
NO_SLEEP = 'sleep() { echo "$1" >> "$STATE/waits"; }\n'


@unittest.skipUnless(shutil.which("jq") or os.environ.get("CI"), "jq is not on this machine")
class ComposeBuildTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.temp = Path(directory.name)
        (self.temp / "model.json").write_text(json.dumps(MODEL), encoding="utf-8")
        (self.temp / "docker").write_text(DOCKER, encoding="utf-8", newline="\n")
        (self.temp / "docker").chmod(0o755)
        (self.temp / "no-sleep.sh").write_text(NO_SLEEP, encoding="utf-8", newline="\n")

    def helper(
        self,
        *arguments: str,
        cache: str = "r/compose-cache",
        broken: str = "",
        failed_builds: int = 0,
        fault: str = NOT_SERVED
    ) -> subprocess.CompletedProcess[str]:
        return subprocess.run(
            [BASH, HELPER.as_posix(), *arguments],
            capture_output=True,
            text=True,
            encoding="utf-8",
            check=False,
            env={
                **os.environ,
                "PATH": os.pathsep.join((str(self.temp), os.environ["PATH"])),
                "STATE": self.temp.as_posix(),
                "LAYER_CACHE": cache,
                "BROKEN": broken,
                "BASH_ENV": (self.temp / "no-sleep.sh").as_posix(),
                "FAILED_BUILDS": str(failed_builds),
                "FAULT": fault},
        )

    def lines(self, name: str) -> list[str]:
        file = self.temp / name
        return file.read_text(encoding="utf-8").split() if file.exists() else []

    def test_each_built_service_reads_its_own_tag_and_a_pulled_one_none(self) -> None:
        result = self.helper("m.yml", "keycloak", "api")

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(
            json.loads((self.temp / "override.json").read_text(encoding="utf-8")),
            {"services": {
                name: {"build": {"cache_from": [f"type=registry,ref=r/compose-cache:{name}"]}}
                for name in ("keycloak", "api")}})
        arguments = (self.temp / "arguments").read_text(encoding="utf-8").split()
        self.assertEqual(arguments[:4], ["compose", "-f", "m.yml", "-f"])
        self.assertEqual(arguments[5:], ["build", "keycloak", "api"])

    def test_a_model_that_does_not_resolve_builds_nothing(self) -> None:
        self.assertNotEqual(self.helper("m.yml", broken="1").returncode, 0)
        self.assertFalse((self.temp / "arguments").exists())

    def test_a_layer_the_registry_does_not_serve_is_asked_for_again_after_a_wait(self) -> None:
        for fault in UNSERVED:
            with self.subTest(fault=fault):
                for name in ("builds", "waits"):
                    (self.temp / name).unlink(missing_ok=True)
                result = self.helper("m.yml", failed_builds=1, fault=fault)
                self.assertEqual(result.returncode, 0, result.stderr)
                self.assertEqual(len(self.lines("builds")), 2)
                self.assertEqual(self.lines("waits"), ["30"])
                self.assertIn(fault, result.stdout)
                self.assertIn("::warning::", result.stdout)

    def test_an_outage_past_the_last_wait_fails_with_the_builds_own_status(self) -> None:
        result = self.helper("m.yml", failed_builds=9)

        self.assertEqual(result.returncode, 17)
        self.assertEqual(len(self.lines("builds")), 3)
        self.assertEqual(self.lines("waits"), ["30", "90"])

    def test_a_build_that_fails_for_its_own_reason_is_not_tried_again(self) -> None:
        for fault in OWN_FAULTS:
            with self.subTest(fault=fault):
                (self.temp / "builds").unlink(missing_ok=True)
                self.assertEqual(self.helper("m.yml", failed_builds=9, fault=fault).returncode, 17)
                self.assertEqual(len(self.lines("builds")), 1)
                self.assertEqual(self.lines("waits"), [])

    def test_no_cache_and_no_model_are_refused(self) -> None:
        self.assertNotEqual(self.helper("m.yml", cache="").returncode, 0)
        self.assertEqual(self.helper().returncode, 2)
        self.assertFalse((self.temp / "arguments").exists())


if __name__ == "__main__":
    unittest.main()
