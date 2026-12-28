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

# `config` answers the model; `build` keeps its arguments and the override, which the helper deletes.
DOCKER = r"""#!/usr/bin/env bash
case " $* " in
  *" config "*) [ -z "$BROKEN" ] || exit 1; cat "$STATE/model.json" ;;
  *" build "*) printf '%s\n' "$@" > "$STATE/arguments"; cp "$5" "$STATE/override.json" ;;
esac
"""


@unittest.skipUnless(shutil.which("jq") or os.environ.get("CI"), "jq is not on this machine")
class ComposeBuildTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.temp = Path(directory.name)
        (self.temp / "model.json").write_text(json.dumps(MODEL), encoding="utf-8")
        (self.temp / "docker").write_text(DOCKER, encoding="utf-8", newline="\n")
        (self.temp / "docker").chmod(0o755)

    def helper(
        self,
        *arguments: str,
        cache: str = "r/compose-cache",
        broken: str = ""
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
                "BROKEN": broken},
        )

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

    def test_no_cache_and_no_model_are_refused(self) -> None:
        self.assertNotEqual(self.helper("m.yml", cache="").returncode, 0)
        self.assertEqual(self.helper().returncode, 2)
        self.assertFalse((self.temp / "arguments").exists())


if __name__ == "__main__":
    unittest.main()
