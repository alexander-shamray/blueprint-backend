"""image_retry.sh: bounded retries, a record of them, and the command's own exit status."""
from __future__ import annotations

import os
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

HELPER = Path(__file__).resolve().parent / "image_retry.sh"
WORKFLOW = Path(__file__).resolve().parents[1] / "workflows" / "ci.yml"
DIGEST = "sha256:" + "a" * 64
NEWER_DIGEST = "sha256:" + "b" * 64

# What the main tags named when main's history was rewritten on 2026-12-27 (ADR-134).
BEFORE_THE_REWRITE = (
    "17596132be8b7fb6798b2f3333ff6f7b3a580312",
    "02b2c7d4eb6355797768a53b30d70bf049191138",
)

# A registry of one tag, kept as `<revision> <digest>`. A failed push may leave the tag to a newer build.
DOCKER = r"""#!/usr/bin/env bash
case "$1 ${2:-}" in
  "buildx imagetools")
    [ -f "$STATE/tag" ] || { echo "not found" >&2; exit 1; }
    read -r revision digest < "$STATE/tag"
    if [ "$#" -gt 4 ]; then
      echo "{\"config\":{\"Labels\":{\"org.opencontainers.image.revision\":\"$revision\"}}}"
    else
      echo "Digest: $digest"
    fi
    ;;
  "push "*)
    echo push >> "$STATE/pushes"
    if [ "$(wc -l < "$STATE/pushes")" -le "$FAILED_PUSHES" ]; then
      [ -z "$NEWER" ] || echo "$NEWER" > "$STATE/tag"
      exit 1
    fi
    echo "$GITHUB_SHA $DIGEST" > "$STATE/tag"
    ;;
esac
"""
# Every filter the step gives jq reads the one label, and a Windows jq ends its line with a carriage return.
JQ = r"""#!/usr/bin/env bash
sed -n 's/.*revision":"\([0-9a-f]*\)".*/\1/p'
"""


def find_bash() -> str | None:
    # Git for Windows' bash first: a bare `bash` on a Windows PATH can be WSL's.
    if sys.platform == "win32" and shutil.which("git"):
        top = Path(shutil.which("git")).resolve().parent.parent
        for candidate in (top / "bin" / "bash.exe", top.parent / "bin" / "bash.exe"):
            if candidate.is_file():
                return str(candidate)
    return shutil.which("bash")


BASH = find_bash()


def setUpModule() -> None:
    # Not a skip: a skip reports a pass for a helper nothing has run.
    if BASH is None:
        raise RuntimeError("bash is needed to run image_retry.sh")


class ImageRetryTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.temp = Path(directory.name)
        self.record = self.temp / "image-retries.txt"
        self.calls = self.temp / "calls"

    def helper(self, *arguments: str, **env: str) -> subprocess.CompletedProcess[str]:
        return subprocess.run(
            [BASH, HELPER.as_posix(), *arguments],
            capture_output=True,
            text=True,
            encoding="utf-8",
            check=False,
            env={**os.environ, "RUNNER_TEMP": self.temp.as_posix(), "IMAGE_RETRY_WAIT_SECONDS": "0", **env},
        )

    def failing(self, times: int, code: int = 7) -> tuple[str, ...]:
        """A command that counts its calls and fails the first `times` of them."""
        script = (
            f'echo call >> "{self.calls.as_posix()}"; '
            f'[ "$(wc -l < "{self.calls.as_posix()}")" -gt {times} ] || exit {code}'
        )
        return (BASH, "-c", script)

    def call_count(self) -> int:
        return len(self.calls.read_text(encoding="utf-8").splitlines()) if self.calls.exists() else 0

    def test_a_step_that_passes_runs_once_and_notes_nothing(self) -> None:
        result = self.helper("run", "Build", *self.failing(0))

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(self.call_count(), 1)
        self.assertFalse(self.record.exists())

    def test_a_step_that_recovers_passes_and_is_noted(self) -> None:
        result = self.helper("run", "Sign", *self.failing(1))

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(self.call_count(), 2)
        self.assertEqual(self.record.read_text(encoding="utf-8"), "Sign\n")
        self.assertIn("::warning::", result.stdout)

    def test_the_retry_is_bounded_and_a_second_failure_fails_the_step(self) -> None:
        """The failure closes: what follows the step does not run on an unsigned image."""
        result = self.helper("run", "Sign", *self.failing(5, code=7))

        self.assertEqual(result.returncode, 7)
        self.assertEqual(self.call_count(), 2)

    def test_a_step_given_more_attempts_takes_them_and_no_more(self) -> None:
        recovered = self.helper("run", "Sign", *self.failing(4), IMAGE_RETRY_ATTEMPTS="5")

        self.assertEqual(recovered.returncode, 0, recovered.stderr)
        self.assertEqual(self.call_count(), 5)
        self.assertEqual(self.record.read_text(encoding="utf-8"), "Sign\n" * 4)

        self.calls.unlink()
        refused = self.helper("run", "Sign", *self.failing(9, code=7), IMAGE_RETRY_ATTEMPTS="5")

        self.assertEqual(refused.returncode, 7)
        self.assertEqual(self.call_count(), 5)

    def test_an_attempt_count_that_is_no_count_runs_nothing(self) -> None:
        """Read as a number it would be 0, and the step would lose its retry unsaid."""
        for attempts in ("0", "five", "-1"):
            with self.subTest(attempts=attempts):
                result = self.helper("run", "Sign", *self.failing(0), IMAGE_RETRY_ATTEMPTS=attempts)

                self.assertEqual(result.returncode, 2)
                self.assertEqual(self.call_count(), 0)

    def test_each_wait_for_one_step_is_longer_than_the_last(self) -> None:
        """Counted by label from the record, since an action's attempts are steps that share nothing else."""
        waits = self.temp / "waits"
        # A function and not a stub on PATH, which Git for Windows' bash puts its own /usr/bin before.
        stub = self.temp / "sleep.sh"
        stub.write_text(f'sleep() {{ echo "$1" >> "{waits.as_posix()}"; }}\n', encoding="utf-8", newline="\n")
        env = {"BASH_ENV": stub.as_posix(), "IMAGE_RETRY_WAIT_SECONDS": "60"}

        for label in ("SBOM", "SBOM attestation", "SBOM attestation", "SBOM attestation"):
            self.assertEqual(self.helper("note", label, **env).returncode, 0)
        self.helper("run", "Sign", *self.failing(9), IMAGE_RETRY_ATTEMPTS="3", **env)

        self.assertEqual(waits.read_text(encoding="utf-8").split(), ["60", "60", "120", "180", "60", "120"])

    def test_the_command_keeps_its_arguments_word_for_word(self) -> None:
        output = self.temp / "out"
        script = f'printf "%s|" "$@" > "{output.as_posix()}"'

        result = self.helper("run", "Build", BASH, "-c", script, "bash", "one word", "$HOME", "two  spaces")

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(output.read_text(encoding="utf-8"), "one word|$HOME|two  spaces|")

    def test_the_note_appends_for_a_step_an_action_runs(self) -> None:
        self.assertEqual(self.helper("note", "SBOM").returncode, 0)
        self.assertEqual(self.helper("note", "Provenance").returncode, 0)

        self.assertEqual(self.record.read_text(encoding="utf-8"), "SBOM\nProvenance\n")

    def test_a_malformed_call_runs_nothing(self) -> None:
        for arguments in ((), ("run",), ("run", "Build"), ("note",), ("note", "SBOM", "extra"), ("other", "SBOM")):
            with self.subTest(arguments=arguments):
                self.assertEqual(self.helper(*arguments).returncode, 2)
        self.assertFalse(self.record.exists())

    def test_the_report_names_every_label_a_full_record_holds(self) -> None:
        """ci.yml's own line: a label repeated by each failure must not use up the cap the last labels need."""
        line = next(line.strip() for line in WORKFLOW.read_text(encoding="utf-8").splitlines()
                    if line.strip().startswith("retried="))
        rekor = ["Sign", "Provenance", "SBOM attestation"]
        record = [*(label for label in rekor for _ in range(4)), "Main tag"]
        self.record.write_text("".join(f"{label}\n" for label in record), encoding="utf-8", newline="\n")

        result = subprocess.run(
            [BASH, "-c", f'f="$1"; {line}; echo "$retried"', "bash", self.record.as_posix()],
            capture_output=True,
            text=True,
            encoding="utf-8",
            check=True,
        )

        self.assertEqual(result.stdout.strip(), ",".join((*rekor, "Main tag")))


class MoveTheMainTagTests(unittest.TestCase):
    """ci.yml's own step, run over a registry in a file and real history."""

    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.temp = Path(directory.name)
        self.tag = self.temp / "tag"
        self.origin, self.checkout, stubs = (self.temp / name for name in ("origin", "checkout", "stubs"))

        self.git(self.temp, "init", "--quiet", "--initial-branch=main", str(self.origin))
        self.older, self.built = self.commit(), self.commit()
        self.git(self.temp, "clone", "--quiet", str(self.origin), str(self.checkout))
        # After the clone, as a build that lands while this one runs is.
        self.newer = self.commit()

        helper = self.checkout / ".github" / "pipeline-gate" / HELPER.name
        helper.parent.mkdir(parents=True)
        shutil.copy(HELPER, helper)
        stubs.mkdir()
        for name, text in (("docker", DOCKER), ("jq", JQ)):
            (stubs / name).write_text(text, encoding="utf-8", newline="\n")
            (stubs / name).chmod(0o755)

    def git(self, directory: Path, *arguments: str) -> str:
        identity = ("-c", "user.name=t", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false")
        return subprocess.run(
            ["git", "-C", str(directory), *identity, *arguments],
            capture_output=True,
            text=True,
            encoding="utf-8",
            check=True,
        ).stdout.strip()

    def commit(self, message: str = "c") -> str:
        self.git(self.origin, "commit", "--quiet", "--allow-empty", "--message", message)
        return self.git(self.origin, "rev-parse", "HEAD")

    def move(self, *, failed_pushes: int = 0, newer: str = "") -> subprocess.CompletedProcess[str]:
        lines = WORKFLOW.read_text(encoding="utf-8").splitlines()
        start = lines.index("        run: |", lines.index("      - name: Move the main tag of ${{ matrix.image }}"))
        end = lines.index("        env:", start)
        script = "\n".join(line[10:] for line in lines[start + 1:end])
        script = script.replace("${{ matrix.image }}", "web").replace("${{ github.sha }}", self.built)
        return subprocess.run(
            [BASH, "-e", "-c", script],
            capture_output=True,
            text=True,
            encoding="utf-8",
            check=False,
            cwd=self.checkout,
            env={
                **os.environ,
                "PATH": os.pathsep.join((str(self.temp / "stubs"), os.environ["PATH"])),
                "RUNNER_TEMP": self.temp.as_posix(),
                "IMAGE_RETRY_WAIT_SECONDS": "0",
                "REGISTRY": "registry.invalid",
                "GITHUB_SHA": self.built,
                "DIGEST": DIGEST,
                "STATE": self.temp.as_posix(),
                "FAILED_PUSHES": str(failed_pushes),
                "NEWER": newer,
            },
        )

    def pushes(self) -> int:
        record = self.temp / "pushes"
        return len(record.read_text(encoding="utf-8").splitlines()) if record.exists() else 0

    def test_a_push_that_recovers_moves_the_tag_and_is_noted(self) -> None:
        self.tag.write_text(f"{self.older} {NEWER_DIGEST}\n", encoding="utf-8")

        result = self.move(failed_pushes=1)

        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(self.tag.read_text(encoding="utf-8").split(), [self.built, DIGEST])
        self.assertEqual((self.temp / "image-retries.txt").read_text(encoding="utf-8"), "Main tag\n")

    def test_a_tag_a_newer_build_moved_during_the_wait_stays(self) -> None:
        """A retry of the push alone would move the tag back (ADR-134)."""
        result = self.move(failed_pushes=1, newer=f"{self.newer} {NEWER_DIGEST}")

        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("::notice::", result.stdout)
        self.assertEqual(self.pushes(), 1)
        self.assertEqual(self.tag.read_text(encoding="utf-8").split(), [self.newer, NEWER_DIGEST])

    def test_a_tag_a_newer_build_already_holds_stays(self) -> None:
        self.tag.write_text(f"{self.newer} {NEWER_DIGEST}\n", encoding="utf-8")

        result = self.move()

        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("a newer build finished first", result.stdout)
        self.assertEqual(self.pushes(), 0)
        self.assertEqual(self.tag.read_text(encoding="utf-8").split(), [self.newer, NEWER_DIGEST])

    def test_a_tag_of_the_history_before_the_rewrite_is_moved_over(self) -> None:
        """This history holds neither commit, as a runner's does once GitHub stops serving them."""
        for named in BEFORE_THE_REWRITE:
            with self.subTest(named=named):
                self.tag.write_text(f"{named} {NEWER_DIGEST}\n", encoding="utf-8")

                result = self.move()

                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                self.assertIn("before its rewrite", result.stdout)
                self.assertEqual(self.tag.read_text(encoding="utf-8").split(), [self.built, DIGEST])

    def test_a_tag_whose_commit_main_never_held_fails_the_step(self) -> None:
        """Read as a newer build, it would keep every later build off the tag."""
        self.git(self.origin, "checkout", "--quiet", "-b", "aside", self.older)
        # Its own message, or it is built's twin made in the same second, and has the same id.
        aside = self.commit("aside")

        # A commit of another line, one no remote gives, and a label that is no commit id.
        for named in (aside, "f" * 40, "abc123"):
            with self.subTest(named=named):
                self.tag.write_text(f"{named} {NEWER_DIGEST}\n", encoding="utf-8")

                result = self.move()

                self.assertEqual(result.returncode, 1, result.stdout + result.stderr)
                self.assertIn("::error::", result.stdout)
                self.assertEqual(self.pushes(), 0)

    def test_a_push_that_fails_twice_fails_the_step(self) -> None:
        """`-e` holds inside the helper, so the read-back cannot pass a push that failed."""
        self.tag.write_text(f"{self.built} {DIGEST}\n", encoding="utf-8")

        result = self.move(failed_pushes=5)

        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(self.pushes(), 2)


if __name__ == "__main__":
    unittest.main()
