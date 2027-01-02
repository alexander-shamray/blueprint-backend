#!/usr/bin/env python3
"""What the check would report, which a run against this repository's current pins does not say.

    py -3.14 -m unittest discover -s .github/pin-age
"""

from __future__ import annotations

import contextlib
import http.client
import io
import tempfile
import unittest
import urllib.error
from pathlib import Path
from unittest import mock

import pin_age


def release(tag: str, **more: bool) -> dict[str, object]:
    return {"tag_name": tag, "draft": False, "prerelease": False, **more}


class PinAgeTests(unittest.TestCase):
    def setUp(self) -> None:
        self._tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self._tmp.cleanup)
        self.root = Path(self._tmp.name)
        self.write("global.json", '{"sdk": {"version": "10.0.405", "rollForward": "disable"}}')
        self.write(".github/workflows/helm.yml", "        with:\n          version: v3.22.2\n")
        # Removed with: Catalog, Inventory, Notifications, Ordering, Payments, Receipts, Shipping
        self.write(".github/workflows/cluster.yml", "        with:\n          version: v3.22.2\n")
        # /Removed with
        self.write(".github/workflows/deploy.yml", "        with:\n          version: v3.22.2\n")
        # Removed with: Catalog, Inventory, Notifications, Ordering, Payments, Receipts, Shipping
        self.write("tools/cluster/rollout.py", 'PROMETHEUS = "prom/prometheus:v3.17.0@sha256:0"\n')
        self.write("tools/cluster/cluster.py", 'K3S = "rancher/k3s:v1.36.8-k3s1@sha256:0"\n')
        # /Removed with
        self.write(
            ".github/workflows/ci.yml",
            "        env:\n          ACTIONLINT_VERSION: 1.7.12\n        with:\n          version: v3.22.2\n")
        self.write(
            pin_age.BROKER,
            "FROM rabbitmq:4.4-management-alpine\n"
            "ADD https://github.com/cloudamqp/rabbitmq-delayed-message-exchange/releases/download/v4.4.1/x.zip /tmp/\n")
        self.sdk: object = {"latest-sdk": "10.0.405"}
        self.releases = {
            "helm/helm": [release("v3.22.2")],
            "k3s-io/k3s": [release("v1.36.8+k3s1")],
            "prometheus/prometheus": [release("v3.17.0")],
            "rhysd/actionlint": [release("v1.7.12")],
            "rabbitmq/rabbitmq-server": [release("v4.4.2")],
            "cloudamqp/rabbitmq-delayed-message-exchange": [release("v4.4.1")],
        }

    def write(self, name: str, text: str) -> None:
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8")

    def get(self, url: str) -> object:
        if url == pin_age.DOTNET_RELEASES.format(channel="10.0"):
            return self.sdk
        for repo, releases in self.releases.items():
            if url == pin_age.GITHUB_RELEASES.format(repo=repo):
                return releases
        raise AssertionError(url)

    def run_check(self) -> tuple[int, str]:
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            code = pin_age.main(self.root, self.get)
        return code, out.getvalue()

    def test_current_pins_pass(self) -> None:
        code, out = self.run_check()
        self.assertEqual(0, code, out)

    def test_each_pin_behind_is_named_with_its_file(self) -> None:
        self.sdk = {"latest-sdk": "10.0.500"}
        for repo, tag in (
                ("helm/helm", "v3.23.0"),
                ("k3s-io/k3s", "v1.36.9+k3s2"),
                ("prometheus/prometheus", "v3.18.0"),
                ("rhysd/actionlint", "v2.0.0"),
                ("rabbitmq/rabbitmq-server", "v4.5.0"),
                ("cloudamqp/rabbitmq-delayed-message-exchange", "v4.4.10")):
            self.releases[repo].append(release(tag))
        code, out = self.run_check()
        self.assertEqual(1, code)
        self.assertEqual(
            [
                "behind: .NET SDK: 10.0.405 in global.json, 10.0.500 is released",
                "behind: Helm: 3.22.2 in .github/workflows/helm.yml, 3.23.0 is released",
                "behind: Helm for the removals: 3.22.2 in .github/workflows/ci.yml, 3.23.0 is released",
                # Removed with: Catalog, Inventory, Notifications, Ordering, Payments, Receipts, Shipping
                "behind: Helm for the cluster run: 3.22.2 in .github/workflows/cluster.yml, 3.23.0 is released",
                # /Removed with
                "behind: Helm for the rollout: 3.22.2 in .github/workflows/deploy.yml, 3.23.0 is released",
                # Removed with: Catalog, Inventory, Notifications, Ordering, Payments, Receipts, Shipping
                "behind: Prometheus for the cluster run: 3.17.0 in tools/cluster/rollout.py, 3.18.0 is released",
                "behind: k3s: 1.36.8 in tools/cluster/cluster.py, 1.36.9 is released",
                # /Removed with
                "behind: actionlint: 1.7.12 in .github/workflows/ci.yml, 2.0.0 is released",
                f"behind: RabbitMQ: 4.4 in {pin_age.BROKER}, 4.5 is released",
                f"behind: RabbitMQ delayed exchange: 4.4.1 in {pin_age.BROKER}, 4.4.10 is released",
            ],
            out.splitlines())

    def test_a_line_that_is_a_decision_or_the_plugin_is_not_built_for_is_left_out(self) -> None:
        self.releases["helm/helm"].append(release("v4.3.3"))
        self.releases["k3s-io/k3s"] += [release("v1.37.4+k3s1"), release("v1.36.9-rc1+k3s1")]
        self.releases["rabbitmq/rabbitmq-server"].append(release("v5.0.0"))
        self.releases["cloudamqp/rabbitmq-delayed-message-exchange"].append(release("v4.5.0"))
        code, out = self.run_check()
        self.assertEqual(0, code, out)

    def test_a_draft_a_prerelease_and_a_tag_that_is_no_version_are_not_releases(self) -> None:
        self.releases["helm/helm"] += [
            release("v3.23.0", draft=True),
            release("v3.24.0", prerelease=True),
            release("v3.25.0-rc.1")]
        code, out = self.run_check()
        self.assertEqual(0, code, out)

    def test_a_pin_that_is_not_read_fails_and_hides_no_other(self) -> None:
        self.write(".github/workflows/helm.yml", "          version: latest\n")
        self.sdk = {"latest-sdk": "10.0.500"}
        code, out = self.run_check()
        self.assertEqual(2, code)
        self.assertIn("not read: Helm: .github/workflows/helm.yml names 0 versions", out)
        self.assertIn("behind: .NET SDK", out)

    def test_two_versions_of_one_pin_are_refused(self) -> None:
        self.write(".github/workflows/helm.yml", "  version: v3.22.2\n  version: v3.22.1\n")
        code, out = self.run_check()
        self.assertEqual(2, code)
        self.assertIn("names 2 versions of Helm", out)

    def test_a_list_with_no_release_and_a_line_that_ended_are_not_read_as_current(self) -> None:
        self.sdk = []
        self.releases["rhysd/actionlint"] = []
        self.releases["helm/helm"] = [release("v4.3.3")]
        code, out = self.run_check()
        self.assertEqual(2, code)
        # Helm is pinned in more than one file, and the cluster run's may be gone (ADR-461).
        helm = sum(pin.name.startswith("Helm") for pin in pin_age.PINS)
        self.assertEqual(2 + helm, out.count("not read: "), out)

    def test_a_missing_file_is_not_read(self) -> None:
        (self.root / "global.json").unlink()
        code, out = self.run_check()
        self.assertEqual(2, code)
        self.assertIn("not read: .NET SDK: global.json was not read", out)


class FetchTests(unittest.TestCase):
    def setUp(self) -> None:
        patcher = mock.patch.object(pin_age.time, "sleep")
        patcher.start()
        self.addCleanup(patcher.stop)

    def test_a_lost_connection_is_tried_again(self) -> None:
        answers = [urllib.error.URLError("reset"), contextlib.nullcontext(io.BytesIO(b"[1]"))]
        with mock.patch.object(pin_age.urllib.request, "urlopen", side_effect=answers):
            self.assertEqual([1], pin_age.fetch("https://example.test/"))

    def test_an_answer_cut_in_its_body_is_tried_again(self) -> None:
        cut = mock.Mock()
        cut.read.side_effect = http.client.IncompleteRead(b"[")
        answers = [contextlib.nullcontext(cut), contextlib.nullcontext(io.BytesIO(b"[1]"))]
        with mock.patch.object(pin_age.urllib.request, "urlopen", side_effect=answers):
            self.assertEqual([1], pin_age.fetch("https://example.test/"))

    def test_the_last_failure_is_a_pin_error(self) -> None:
        with mock.patch.object(pin_age.urllib.request, "urlopen", side_effect=urllib.error.URLError("reset")) as opened:
            with self.assertRaises(pin_age.PinError):
                pin_age.fetch("https://example.test/")
        self.assertEqual(pin_age.TRIES, opened.call_count)

    def test_the_token_goes_to_github_alone(self) -> None:
        with (
                mock.patch.dict(pin_age.os.environ, {"GH_TOKEN": "t"}),
                mock.patch.object(pin_age.urllib.request, "urlopen") as opened):
            opened.side_effect = lambda *_, **__: contextlib.nullcontext(io.BytesIO(b"[]"))
            for url in ("https://api.github.com/repos/a/b/releases", "https://builds.dotnet.microsoft.com/x"):
                pin_age.fetch(url)
        self.assertEqual(
            ["Bearer t", None],
            [call.args[0].get_header("Authorization") for call in opened.call_args_list])


class RepositoryTests(unittest.TestCase):
    def test_every_pin_is_found_in_this_checkout(self) -> None:
        for pin in pin_age.PINS:
            with self.subTest(pin.name):
                self.assertTrue(pin_age.pinned(pin_age.REPO_ROOT, pin))


if __name__ == "__main__":
    unittest.main()
