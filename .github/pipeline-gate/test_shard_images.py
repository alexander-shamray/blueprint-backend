"""shard_images.sh: what a shard's suites start is pulled before them, and the check that sees a pull they made."""
from __future__ import annotations

import os
import re
import subprocess
import tempfile
import unittest
from pathlib import Path

from pipeline_gate import _integration_job, read_shards
from test_image_retry import BASH

HELPER = Path(__file__).resolve().parent / "shard_images.sh"
ROOT = HELPER.parents[2]
WORKFLOW = ROOT / ".github" / "workflows" / "ci.yml"

# A daemon kept in a file: a pull adds its image, unless the registry refuses it or stalls. A stub on PATH and not a
# function, since the helper runs it through `timeout`, which no function reaches.
DOCKER = r"""#!/usr/bin/env bash
case "$1" in
  image) cat "$STATE/daemon" ;;
  pull)
    echo "$3" >> "$STATE/pulls"
    if [ "$(grep -cxF -- "$3" "$STATE/pulls")" -le "$FAILED_PULLS" ]; then
      [ -z "$STALL" ] || exec sleep 60
      exit 1
    fi
    echo "$3" >> "$STATE/daemon"
    ;;
esac
"""


class ShardImagesTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.temp = Path(directory.name)
        self.daemon = self.temp / "daemon"
        self.daemon.write_text("moby/buildkit:v1\n", encoding="utf-8", newline="\n")
        self.stubs = self.temp / "stubs"
        self.stubs.mkdir()
        (self.stubs / "docker").write_text(DOCKER, encoding="utf-8", newline="\n")
        (self.stubs / "docker").chmod(0o755)
        self.tree = self.temp / "tree"
        for path, text in (
            ("deploy/compose/images/Dockerfile", "# mirror\nFROM r/sql:1 AS sql\nFROM redis:2 AS redis\n"),
            ("deploy/compose/rabbitmq/Dockerfile", "FROM rabbitmq:3\nRUN true\n"),
            ("deploy/keycloak/phone-sign-in/Dockerfile", "FROM maven:4 AS build\nRUN true\nFROM q/keycloak:5\n"),
        ):
            file = self.tree / path
            file.parent.mkdir(parents=True)
            file.write_text(text, encoding="utf-8", newline="\n")

    def helper(
        self,
        *arguments: str,
        failed: int = 0,
        root: Path | None = None,
        **env: str
    ) -> subprocess.CompletedProcess[str]:
        return subprocess.run(
            [BASH, HELPER.as_posix(), *arguments],
            capture_output=True,
            text=True,
            encoding="utf-8",
            check=False,
            env={
                **os.environ,
                "PATH": os.pathsep.join((str(self.stubs), os.environ["PATH"])),
                "STATE": self.temp.as_posix(),
                "STALL": "",
                "RUNNER_TEMP": self.temp.as_posix(),
                "SHARD_IMAGES_ROOT": (root or self.tree).as_posix(),
                "IMAGE_RETRY_WAIT_SECONDS": "0",
                "FAILED_PULLS": str(failed),
                **env,
            },
        )

    def pulls(self) -> list[str]:
        record = self.temp / "pulls"
        return sorted(record.read_text(encoding="utf-8").split()) if record.exists() else []

    def late(self, *images: str) -> subprocess.CompletedProcess[str]:
        """The check, after a stage that left `images` on the daemon."""
        self.assertEqual(self.helper("pull", "sql").returncode, 0)
        with self.daemon.open("a", encoding="utf-8", newline="\n") as daemon:
            daemon.writelines(f"{image}\n" for image in images)
        return self.helper("check")

    def test_each_name_is_pulled_from_the_file_that_pins_it(self) -> None:
        """Keycloak by its last stage, the one its image runs, and not by the build stage above it."""
        result = self.helper("pull", "sql", "redis", "rabbitmq", "keycloak")

        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(self.pulls(), ["q/keycloak:5", "r/sql:1", "rabbitmq:3", "redis:2"])

    def test_a_pull_that_stalls_is_ended_and_tried_again(self) -> None:
        """The stall a hang limit saw: no error, so only a limit on the pull itself reaches the retry."""
        result = self.helper("pull", "sql", failed=1, STALL="yes", SHARD_IMAGES_PULL_SECONDS="2")

        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(self.pulls(), ["r/sql:1"] * 2)

    def test_a_pull_that_fails_is_tried_again(self) -> None:
        result = self.helper("pull", "sql", failed=2)

        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(self.pulls(), ["r/sql:1"] * 3)

    def test_a_registry_that_stays_down_fails_under_its_images_name(self) -> None:
        result = self.helper("pull", "sql", "redis", failed=9)

        self.assertEqual(result.returncode, 1)
        self.assertIn("::error::r/sql:1 was not pulled", result.stdout)
        self.assertEqual(self.pulls(), ["r/sql:1"] * 3 + ["redis:2"] * 3)

    def test_a_name_no_file_pins_pulls_nothing(self) -> None:
        for name, code in (("postgres", 1), ("sq.", 2), ("", 2)):
            with self.subTest(name=name):
                self.assertEqual(self.helper("pull", "sql", name).returncode, code)
        self.assertEqual(self.pulls(), [])

    def test_a_malformed_call_runs_nothing(self) -> None:
        for arguments in ((), ("pull",), ("check", "extra"), ("other",)):
            with self.subTest(arguments=arguments):
                self.assertEqual(self.helper(*arguments).returncode, 2)
        self.assertEqual(self.pulls(), [])

    def test_a_stage_that_pulled_nothing_passes(self) -> None:
        """Its own builds, their untagged layers and Testcontainers' reaper are no pull the matrix could name."""
        result = self.late("ashamray-test-broker-ordering:4.1-delayed", "testcontainers/ryuk:0.14.0", "<none>:<none>")

        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_an_image_the_shard_does_not_name_fails_the_check_by_name(self) -> None:
        result = self.late("nginx:6", "ashamray-test-broker-ordering:4.1-delayed", "redis:2")

        self.assertEqual(result.returncode, 1)
        self.assertIn("nginx:6, redis:2.", result.stdout)

    def test_a_check_with_no_record_of_the_pull_fails(self) -> None:
        self.assertEqual(self.helper("check").returncode, 1)

    def test_every_shard_names_images_this_tree_pins(self) -> None:
        text = WORKFLOW.read_text(encoding="utf-8")
        named = [found.group(1) for line in _integration_job(text) if (found := re.match(r"^ +pulls: (.+)$", line))]
        self.assertEqual(len(named), len(read_shards(text)), "a shard names no images, so its suites pull their own")

        result = self.helper("pull", *sorted({name for names in named for name in names.split()}), root=ROOT)

        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertTrue(any("/mssql/server:" in image for image in self.pulls()), self.pulls())


if __name__ == "__main__":
    unittest.main()
