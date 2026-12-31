"""The cluster tool's suite: what it renders, what it refuses and what it removes. No Docker.
Run: cd tools/cluster && py -3.14 -m unittest
"""

import base64
import contextlib
import io
import json
import os
import re
import stat
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import cluster
import kube
import releases
import rollout

sys.path.append(str(cluster.ROOT / "deploy" / "workflow_paths"))
import workflow_paths  # noqa: E402

IMAGES = {"sql": "example/sql:1", "rabbitmq": "example/rabbitmq:1", "keycloak": "example/keycloak:1"}
MARK = "from-the-model"
TRUST = "TrustServerCertificate=True"
MODEL = {
    "name": "p",
    "services": {
        "sql": {"image": "example/sql:1", "environment": {"MSSQL_SA_PASSWORD": MARK}},
        "rabbitmq": {},
        "keycloak": {},
        "otel-collector": {"image": "example/collector:1"},
        "payments-migrator": {
            "environment": {"ConnectionStrings__PaymentsMigrator": f"Server=sql;User Id=ddl;{TRUST}"}},
        "payments-api": {
            "environment": {
                "ConnectionStrings__Payments": f"Server=sql;User Id=dml;{TRUST}",
                "ConnectionStrings__RabbitMq": f"amqp://account:{MARK}@rabbitmq:5672",
                "Payments__Channels__default__ApiKey": MARK}}}}
CERTS = {"ca.crt": "authority", "tls.crt": "certificate", "tls.key": "key"}


def pem(kind, body="AAAA"):
    return f"-----BEGIN {kind}-----\n{body}\n-----END {kind}-----\n"


class Rendering(unittest.TestCase):
    def test_every_store_runs_the_image_it_is_given_and_never_pulls_one(self):
        rendered = cluster.stores(MODEL, IMAGES)
        self.assertEqual(list(IMAGES.values()), re.findall(r"^ +image: (.+)$", rendered, re.MULTILINE))
        self.assertEqual(len(IMAGES), rendered.count("imagePullPolicy: Never"))

    def test_the_probe_reads_the_password_in_the_container(self):
        rendered = cluster.stores(MODEL, IMAGES)
        self.assertIn('-P "$MSSQL_SA_PASSWORD"', rendered)
        self.assertNotIn("${", rendered)

    def test_the_stores_an_order_passes_through_reserve_a_processor_share(self):
        rendered = cluster.stores(MODEL, IMAGES)
        for name in ("sql", "rabbitmq"):
            container = rendered.split(f"        - name: {name}\n")[1].split("\n---")[0]
            with self.subTest(name):
                self.assertRegex(container, r"(?m)^          resources: \{ requests: \{ cpu: \d+m \} \}$")

    def test_a_store_with_no_image_is_refused(self):
        with self.assertRaises(KeyError):
            cluster.stores(MODEL, {"sql": "example/sql:1"})

    def test_every_secret_the_values_and_the_chart_name_is_made(self):
        chart = (cluster.CHART / "values.yaml").read_text(encoding="utf-8")
        named = set(re.findall(r"SecretRef:\n +name: (\S+)", chart, re.IGNORECASE))
        self.assertGreaterEqual(len(named), 4)
        self.assertEqual(named, {item["metadata"]["name"] for item in cluster.workload_secrets(MODEL)})

    def test_no_connection_opts_out_of_verified_tls(self):
        strings = [base64.b64decode(value).decode()
                   for item in cluster.workload_secrets(MODEL)
                   for key, value in item["data"].items() if key == "connection-string"]
        self.assertEqual(3, len(strings))
        self.assertIn(f"amqps://account:{MARK}@rabbitmq.stores:5671", strings)
        self.assertIn("Server=sql.stores;User Id=dml", strings)
        self.assertIn("Server=sql.stores;User Id=ddl", strings)
        for value in strings:
            self.assertNotRegex(value, r"(?i)trust|encrypt|amqp:")
        values = (cluster.HERE / "values" / "payments-api.yaml").read_text(encoding="utf-8")
        self.assertNotIn("plaintext", values)

    def test_the_certificate_names_every_store_and_this_machine(self):
        rendered = cluster.stores(MODEL, IMAGES)
        services = re.findall(r"kind: Service\nmetadata: \{ name: (\S+), namespace: stores }", rendered)
        self.assertEqual(sorted(IMAGES), sorted(services))
        self.assertEqual({f"DNS:{name}.stores" for name in services} | {"DNS:localhost"}, set(cluster.SAN.split(",")))

    def test_the_workloads_namespace_enforces_the_restricted_posture(self):
        items = cluster.prerequisites(MODEL, CERTS)["items"]
        commerce = next(i for i in items if i["kind"] == "Namespace" and i["metadata"]["name"] == "commerce")
        self.assertEqual({"pod-security.kubernetes.io/enforce": "restricted"}, commerce["metadata"]["labels"])


class Releases(unittest.TestCase):
    def test_both_releases_trust_the_authority_and_run_their_own_build(self):
        files = cluster.layered()
        for name in cluster.HOSTS:
            for tag, build in (("cluster", "cluster-build"), ("cluster-earlier", "cluster-earlier-build")):
                with self.subTest(name=name, tag=tag):
                    dockerfile = files[f"blueprint.local/{name}:{tag}"]
                    self.assertTrue(dockerfile.startswith(f"FROM blueprint.local/{name}:{build}\n"))
                    self.assertIn("/etc/ssl/certs/ca-certificates.crt\n", dockerfile)

    def test_the_metrics_leave_at_the_sdks_own_interval(self):
        """A shorter one hides the first export that comes after the canary's warm-up."""
        for image, dockerfile in cluster.layered().items():
            with self.subTest(image=image):
                self.assertNotIn("OTEL_METRIC_EXPORT", dockerfile)

    def test_the_release_that_cannot_migrate_differs_in_its_migrator_alone(self):
        tagged = [image for image in cluster.layered() if image.endswith(f":{cluster.UNMIGRATED_TAG}")]
        self.assertEqual(["blueprint.local/payments-migrator:cluster-unmigrated"], tagged)

    def test_the_authority_a_rollout_pins_is_the_one_the_release_was_installed_with(self):
        values = (cluster.HERE / "values" / "payments-api.yaml").read_text(encoding="utf-8")
        self.assertIn(f"\n  authority: {cluster.AUTHORITY}\n", values)

    def test_the_earlier_release_is_the_commit_before_the_services_last_change(self):
        asked = []

        def git(*argv):
            asked.append(argv[3:])
            if argv[3] == "archive":
                Path(argv[5]).write_bytes(b"tar")
            return "abc123\n" if argv[3] == "log" else "def456\n"

        with contextlib.redirect_stdout(io.StringIO()), mock.patch.object(cluster, "call", side_effect=git):
            self.assertEqual(b"tar", cluster.earlier_release())
        self.assertEqual(("log", "-1", "--format=%H", "--", "src/Services/Payments"), asked[0])
        self.assertEqual(("rev-parse", "abc123^"), asked[1])
        self.assertEqual("def456", asked[2][-1])


class Reading(unittest.TestCase):
    def test_a_store_compose_names_no_image_for_is_named_as_compose_builds_it(self):
        self.assertEqual(
            {"sql": "example/sql:1", "rabbitmq": "p-rabbitmq", "keycloak": "p-keycloak"},
            cluster.store_images(MODEL))

    def test_the_three_pem_blocks_are_told_apart(self):
        certs = cluster.split_pem(pem("CERTIFICATE", "ca") + pem("CERTIFICATE", "leaf") + pem("PRIVATE KEY"))
        self.assertIn("ca", certs["ca.crt"])
        self.assertIn("leaf", certs["tls.crt"])
        self.assertIn("PRIVATE KEY", certs["tls.key"])

    def test_a_missing_block_is_refused(self):
        with self.assertRaises(cluster.ClusterError):
            cluster.split_pem(pem("CERTIFICATE") + pem("PRIVATE KEY"))

    def test_the_kubeconfig_is_pointed_at_the_published_port(self):
        self.assertEqual(
            "    server: https://127.0.0.1:49153\n",
            cluster.point_at("    server: https://127.0.0.1:6443\n", "49153"))

    def test_a_kubeconfig_of_another_shape_is_refused(self):
        with self.assertRaises(cluster.ClusterError):
            cluster.point_at("server: https://example:6443", "1")


class Checking(unittest.TestCase):
    def answers(self, anonymous=401, channels=200, unknown=404):
        def get(path, bearer):
            if bearer is None:
                return anonymous, ""
            return (channels if path.endswith("/channels") else unknown), ""
        return get

    def check(self, **answers):
        with contextlib.redirect_stdout(io.StringIO()):
            cluster.check(self.answers(**answers), "token")

    def test_the_three_answers_pass(self):
        self.check()

    def test_each_wrong_answer_fails(self):
        for wrong in ({"anonymous": 200}, {"channels": 401}, {"channels": 500}, {"unknown": 500}, {"unknown": 403}):
            with self.subTest(wrong), self.assertRaises(cluster.ClusterError):
                self.check(**wrong)


class Scaling(unittest.TestCase):
    def scaled(self, minimum, ready):
        with mock.patch.object(cluster, "kubectl", side_effect=[minimum, ready]):
            return cluster.scaled()

    def test_the_charts_minimum_or_more_is_ready(self):
        self.assertTrue(self.scaled("3", "3"))
        self.assertTrue(self.scaled("3", "4"))

    def test_fewer_and_none_are_not(self):
        self.assertFalse(self.scaled("3", "1"))
        self.assertFalse(self.scaled("3", ""))


class Lifetime(unittest.TestCase):
    """`run` with every step stubbed, so what is left is which cluster it removes and when."""

    STEPS = (
        "earlier_release",
        "build",
        "certificates",
        "build_layered",
        "create_node",
        "start_node",
        "start_cluster",
        "side_load",
        "start_stores",
        "install",
        "request",
        "roll",
        "diagnose",
        "down")

    def run_with(self, keep=False, **failing):
        with contextlib.ExitStack() as stack:
            stack.enter_context(contextlib.redirect_stdout(io.StringIO()))
            stubs = {name: stack.enter_context(mock.patch.object(cluster, name)) for name in self.STEPS}
            stubs["certificates"].return_value = CERTS
            stubs["build_layered"].return_value = []
            stack.enter_context(mock.patch.object(cluster, "compose", return_value=json.dumps(MODEL)))
            stack.enter_context(mock.patch.object(rollout, "check_helm"))
            stack.enter_context(mock.patch.object(rollout, "start_telemetry"))
            stack.enter_context(mock.patch.object(cluster, "STATE", mock.MagicMock()))
            for name, error in failing.items():
                stubs[name].side_effect = error
            try:
                cluster.run(keep)
                error = None
            except BaseException as raised:
                error = raised
        return stubs, error

    def test_a_pass_removes_the_cluster(self):
        stubs, error = self.run_with()
        self.assertIsNone(error)
        stubs["down"].assert_called_once()
        stubs["diagnose"].assert_not_called()

    def test_a_pass_that_is_kept_leaves_it(self):
        stubs, error = self.run_with(keep=True)
        self.assertIsNone(error)
        stubs["down"].assert_not_called()

    def test_a_failure_is_diagnosed_and_then_removed_even_when_kept(self):
        stubs, error = self.run_with(keep=True, install=cluster.ClusterError("no"))
        self.assertIsInstance(error, cluster.ClusterError)
        stubs["diagnose"].assert_called_once()
        stubs["down"].assert_called_once()

    def test_a_rollout_that_went_wrong_fails_the_run(self):
        stubs, error = self.run_with(roll=cluster.ClusterError("promoted"))
        self.assertIsInstance(error, cluster.ClusterError)
        stubs["diagnose"].assert_called_once()
        stubs["down"].assert_called_once()

    def test_an_interrupted_run_removes_it(self):
        stubs, error = self.run_with(install=KeyboardInterrupt())
        self.assertIsInstance(error, KeyboardInterrupt)
        stubs["down"].assert_called_once()

    def test_a_node_that_was_made_and_did_not_start_is_removed(self):
        stubs, error = self.run_with(start_node=cluster.ClusterError("no port"))
        self.assertIsInstance(error, cluster.ClusterError)
        stubs["down"].assert_called_once()

    def test_a_cluster_already_there_is_refused_and_left(self):
        stubs, error = self.run_with(create_node=cluster.ClusterError("name in use"))
        self.assertIsInstance(error, cluster.ClusterError)
        stubs["install"].assert_not_called()
        stubs["down"].assert_not_called()


class Keeping(unittest.TestCase):
    """The kubeconfig `start_cluster` leaves, over one an earlier run left open to every user."""

    def setUp(self):
        self.state = Path(self.enterContext(tempfile.TemporaryDirectory())) / "artifacts" / "cluster"
        self.state.mkdir(parents=True)
        self.state.chmod(0o755)
        self.kubeconfig = self.state / "kubeconfig"
        self.kubeconfig.write_text("an earlier run's", encoding="utf-8")
        self.kubeconfig.chmod(0o644)

    def start(self):
        said = mock.Mock(side_effect=["127.0.0.1:49153\n", "server: https://127.0.0.1:6443\n", "rolled out"])
        with (
            contextlib.redirect_stdout(io.StringIO()),
            mock.patch.object(cluster, "STATE", self.state),
            mock.patch.object(cluster, "call", said),
            mock.patch.object(kube, "call", said)
        ):
            cluster.start_cluster()

    def test_an_earlier_kubeconfig_is_replaced(self):
        self.start()
        self.assertEqual("server: https://127.0.0.1:49153\n", self.kubeconfig.read_text(encoding="utf-8"))

    @unittest.skipUnless(os.name == "posix", "Windows keeps no POSIX mode to read")
    def test_no_other_user_can_read_the_kubeconfig(self):
        self.addCleanup(os.umask, os.umask(0))
        self.start()
        self.assertEqual(0o700, stat.S_IMODE(self.state.stat().st_mode))
        self.assertEqual(0o600, stat.S_IMODE(self.kubeconfig.stat().st_mode))


class Calling(unittest.TestCase):
    def test_a_script_reaches_the_process_with_its_line_ends_unchanged(self):
        echo = "import sys; sys.stdout.write(repr(sys.stdin.buffer.read()))"
        self.assertEqual("b'a\\nb\\n'", cluster.call(sys.executable, "-c", echo, stdin="a\nb\n"))

    def test_a_failure_carries_what_the_command_said(self):
        with self.assertRaisesRegex(cluster.ClusterError, "exited 3\nbroken"):
            cluster.call(sys.executable, "-c", "import sys; sys.stderr.write('broken'); sys.exit(3)")

    def test_a_load_past_its_time_is_a_failure_and_its_save_is_ended(self):
        with mock.patch.object(subprocess, "Popen") as save:
            with mock.patch.object(subprocess, "run", side_effect=subprocess.TimeoutExpired("docker", 900)):
                with self.assertRaisesRegex(cluster.ClusterError, "did not take the images within"):
                    cluster.side_load(["example/sql:1"])
        save.return_value.kill.assert_called_once()
        save.return_value.wait.assert_called_once()

    def test_a_program_that_is_not_there_is_named(self):
        with self.assertRaisesRegex(cluster.ClusterError, "no-such-program is not on PATH"):
            cluster.call("no-such-program")

    def test_a_command_past_its_time_is_a_failure(self):
        with mock.patch.object(subprocess, "run", side_effect=subprocess.TimeoutExpired("docker", 5)):
            with self.assertRaisesRegex(cluster.ClusterError, "did not end within 5s"):
                cluster.call("docker", timeout=5)


class Workflow(unittest.TestCase):
    PATH = cluster.ROOT / ".github" / "workflows" / "cluster.yml"

    def test_both_triggers_cover_the_tool_and_the_charts_it_installs(self):
        required = [
            "tools/cluster",
            ".github/workflows/cluster.yml",
            ".github/workflows/helm.yml",
            rollout.WORKFLOW.relative_to(cluster.ROOT).as_posix(),
            "deploy/canary",
            rollout.COLLECTOR_CONFIG.relative_to(cluster.ROOT).as_posix(),
            workflow_paths.HOME,
            releases.CHARTS.relative_to(cluster.ROOT).as_posix(),
            releases.DESCRIPTORS.relative_to(cluster.ROOT).as_posix()]
        self.assertEqual(
            [],
            workflow_paths.check_workflow_covers_inputs(self.PATH, required, reader="the cluster run"))

    def test_the_run_has_the_history_the_earlier_release_is_read_from(self):
        self.assertRegex(self.PATH.read_text(encoding="utf-8"), r"  run:\n(?:.*\n)*?          fetch-depth: 0\n")

    def test_the_images_it_builds_from_the_cache_are_the_tools(self):
        text = self.PATH.read_text(encoding="utf-8")
        self.assertIn(f"deploy/compose/docker-compose.yml\n          {' '.join(cluster.BUILT)}\n", text)

    def test_helm_is_the_version_the_charts_are_rendered_and_rolled_with(self):
        rendered = (self.PATH.parent / "helm.yml").read_text(encoding="utf-8")
        pin = re.search(r"uses: azure/setup-helm@.*\n +with:\n +version: v[\d.]+\n", rendered)[0]
        for path, jobs in ((self.PATH, 2), (rollout.WORKFLOW, 1)):
            self.assertEqual(jobs, path.read_text(encoding="utf-8").count(pin), path.name)

    def test_a_red_schedule_of_any_job_is_filed(self):
        text = self.PATH.read_text(encoding="utf-8")
        jobs = re.findall(r"(?m)^  (\S+):\n(?:    .*\n)*?    runs-on:", text[text.index("\njobs:\n"):])
        self.assertEqual("file", jobs[-1])
        self.assertIn(f"\n    needs: [{', '.join(jobs[:-1])}]\n", text)


if __name__ == "__main__":
    unittest.main()
