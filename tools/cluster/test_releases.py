"""What the run over every release states, starts and mounts, read from the charts and Compose. No Docker."""

import base64
import contextlib
import io
import json
import re
import unittest
from pathlib import Path
from unittest import mock

import buyer
import cluster
import releases
from kube import ClusterError

ACCOUNT = "account"
SIMULATED = {"image": "example/simulator:1", "volumes": []}
MODEL = {
    "services": {
        "ordering-api": {
            "environment": {
                "ConnectionStrings__Ordering": f"Server=sql;User Id={ACCOUNT};TrustServerCertificate=True",
                "ConnectionStrings__RabbitMq": f"amqp://{ACCOUNT}:word@rabbitmq:5672",
                "ConnectionStrings__RedisCache": f"redis-cache:6379,user={ACCOUNT}"}},
        "ordering-migrator": {"environment": {"Seed__Enabled": "true"}},
        **{name: SIMULATED for name in releases.SIMULATORS},
        **{name: {"image": "example/redis:1", "command": ["redis-server"]} for name in releases.CACHES},
        "mailpit": {"image": "example/mailpit:1"},
        "image-edge": {"image": "example/nginx:1", "command": None}}}
IMAGE = f'image: "{cluster.REGISTRY}/ordering-api:{cluster.TAG}"\n'


def mounted(variable, name="ordering", key="connection-string"):
    return f"""            - name: {variable}
              valueFrom:
                secretKeyRef:
                  name: "{name}"
                  key: "{key}"
"""


class Stating(unittest.TestCase):
    def test_every_block_is_a_deployables(self):
        stated = set(json.loads(releases.VALUES.read_text(encoding="utf-8"))) - {releases.COMMON}
        self.assertEqual(set(), stated - set(releases.descriptors()))

    def test_the_values_the_descriptors_say_two_releases_share_are_one(self):
        for workload, described in releases.descriptors().items():
            for other, keys in described.get("sharesValues", {}).items():
                for key in keys:
                    with self.subTest(workload=workload, other=other, key=key):
                        mine, theirs = releases.values(workload), releases.values(other)
                        for part in key.split("."):
                            mine, theirs = (mine or {}).get(part), (theirs or {}).get(part)
                        self.assertEqual(theirs, mine)

    def test_no_release_opts_out_of_tls(self):
        text = releases.VALUES.read_text(encoding="utf-8")
        self.assertNotIn("plaintext", text)
        self.assertNotIn("http://", text)

    def test_a_peer_is_one_store_and_not_its_namespace(self):
        policy = releases.values("ordering-api")["networkPolicy"]
        (database,) = policy["database"]["to"]
        self.assertEqual({"matchLabels": {"app": "sql"}}, database["podSelector"])
        self.assertEqual(2, len(policy["redis"]["to"]))


class Ordering(unittest.TestCase):
    """Compose's own units, read as text, and an image list as the charts name it."""

    COMPOSE = "\n".join(
        path.read_text(encoding="utf-8")
        for path in sorted(cluster.COMPOSE_FILE.with_name("services").glob("*.yml")))
    UNITS = dict(re.findall(r"(?m)^  ([\w-]+):\n((?:(?:    .*)?\n)+)", COMPOSE))

    def order(self):
        model, rendered = {"services": {}}, {}
        for name, unit in self.UNITS.items():
            needs = re.search(r"(?m)^    depends_on:\n((?:      .*\n)+)", unit)
            names = re.findall(r"(?m)^      ([\w-]+):", needs[1]) if needs else []
            model["services"][name] = {"depends_on": dict.fromkeys(names, {})}
        for workload, described in releases.descriptors().items():
            chart = (releases.CHARTS / described["chart"] / "values.yaml").read_text(encoding="utf-8")
            names = re.findall(r"(?m)^  (?:api|migrator): (\S+)$", chart)
            rendered[workload] = "\n".join(f'image: "{cluster.REGISTRY}/{name}:{cluster.TAG}"' for name in names)
        return releases.after(model, rendered)

    def test_a_release_comes_after_the_one_that_migrates_it(self):
        order = self.order()
        migrated = {
            workload: described["migratedBy"]
            for workload, described in releases.descriptors().items() if "migratedBy" in described}
        self.assertTrue(migrated)
        for workload, migrates in migrated.items():
            self.assertIn(migrates, order[workload])

    def test_the_seeded_prices_and_stock_find_their_subscribers(self):
        order = self.order()
        self.assertLessEqual({"ordering-api", "web-bff"}, order["catalog-api"])
        self.assertIn("catalog-api", order["inventory-api"])

    def test_every_release_is_installed_once_and_after_what_it_waits_for(self):
        order, installed = self.order(), []
        with (
            contextlib.redirect_stdout(io.StringIO()),
            mock.patch.object(releases, "helm", lambda command, workload, *rest: installed.append(workload)),
            mock.patch.object(releases, "wait_for")
        ):
            releases.install(releases.descriptors(), order)
        self.assertEqual(sorted(releases.descriptors()), sorted(installed))
        for workload, needed in order.items():
            self.assertLessEqual(needed, set(installed[:installed.index(workload)]))

    def test_a_release_that_fails_ends_the_installs(self):
        with (
            contextlib.redirect_stdout(io.StringIO()),
            mock.patch.object(releases, "helm", side_effect=ClusterError("no")),
            self.assertRaises(ClusterError)
        ):
            releases.install(releases.descriptors(), self.order())


class Mounting(unittest.TestCase):
    def secrets(self, *lines):
        made = releases.secrets(MODEL, [IMAGE + "".join(lines)])
        return {item["metadata"]["name"]: {key: base64.b64decode(value).decode() for key, value in item["data"].items()}
                for item in made}

    def test_each_store_is_dialled_here_and_over_tls(self):
        found = self.secrets(
            mounted("ConnectionStrings__Ordering", "database"),
            mounted("ConnectionStrings__RabbitMq", "broker"),
            mounted("ConnectionStrings__RedisCache", "redis"))
        self.assertEqual({"connection-string": f"Server=sql.stores;User Id={ACCOUNT}"}, found["database"])
        self.assertEqual({"connection-string": f"amqps://{ACCOUNT}:word@rabbitmq.stores:5671"}, found["broker"])
        self.assertEqual({"connection-string": f"redis-cache.stores:6379,user={ACCOUNT},ssl=true"}, found["redis"])

    def test_a_variable_compose_does_not_give_is_refused(self):
        with self.assertRaisesRegex(ClusterError, "gives no Another__Key"):
            self.secrets(mounted("Another__Key"))

    def test_a_shape_it_does_not_read_is_refused(self):
        with self.assertRaisesRegex(ClusterError, "a shape this does not read"):
            self.secrets("  secretKeyRef: { name: a, key: b }\n".replace(" {", "\n {"))

    def test_two_values_for_one_key_are_refused(self):
        with self.assertRaisesRegex(ClusterError, "want different values"):
            self.secrets(mounted("ConnectionStrings__Ordering"), mounted("ConnectionStrings__RabbitMq"))


class Imaging(unittest.TestCase):
    def test_only_what_compose_seeds_is_seeded(self):
        files = releases.layered(MODEL, ["ordering-api", "ordering-migrator"])
        seeded = [name for name, lines in files.items() if "Seed__Enabled=true" in lines]
        self.assertEqual([f"{cluster.REGISTRY}/ordering-migrator:{cluster.TAG}"], seeded)
        for name in ("ordering-api", "ordering-migrator"):
            self.assertIn("ca-certificates.crt", files[f"{cluster.REGISTRY}/{name}:{cluster.TAG}"])

    def test_a_release_runs_what_its_chart_names(self):
        self.assertEqual({"ordering-api"}, releases.images(IMAGE))


class Storing(unittest.TestCase):
    ITEMS = releases.more_stores(MODEL)

    def test_the_certificate_names_every_store(self):
        named = {f"DNS:{item['metadata']['name']}.stores" for item in self.ITEMS if item["kind"] == "Service"}
        self.assertEqual(named, set(releases.san().split(",")) - set(cluster.SAN.split(",")))

    def test_a_simulator_is_served_through_its_tls_front_and_declares_its_plain_port_to_the_policy_check(self):
        for item in self.ITEMS:
            if item["metadata"]["name"] not in releases.SIMULATORS:
                continue
            if item["kind"] == "Service":
                self.assertEqual([{"port": 443}], item["spec"]["ports"])
            if item["kind"] == "Deployment":
                ports = [port["containerPort"] for each in item["spec"]["template"]["spec"]["containers"]
                         for port in each["ports"]]
                self.assertEqual([80, 443], ports)

    def test_no_store_pulls_an_image(self):
        for item in self.ITEMS:
            if item["kind"] == "Deployment":
                for each in item["spec"]["template"]["spec"]["containers"]:
                    self.assertEqual("Never", each["imagePullPolicy"])


class Buying(unittest.TestCase):
    def watch(self, *statuses):
        demo = buyer.Buyer(1, "authority")
        answers = [each if isinstance(each, Exception) else (200, each) for each in statuses]
        with (
            contextlib.redirect_stdout(io.StringIO()),
            mock.patch.object(demo, "reads", side_effect=answers),
            mock.patch.object(buyer.time, "sleep")
        ):
            demo.watch("order")

    def test_a_dispatched_order_ends_the_watch_whatever_failed_on_the_way(self):
        self.watch(None, ClusterError("reset"), "confirmed", "dispatched")

    def test_an_order_that_will_not_be_sent_fails_it_at_once(self):
        with self.assertRaisesRegex(ClusterError, "was not delivered or dispatched .* last status was declined"):
            self.watch("placed", "declined")

    def test_the_order_is_the_one_the_compose_walk_places(self):
        script = Path(cluster.COMPOSE_FILE).with_name("walk-an-order.sh").read_text(encoding="utf-8")
        self.assertIn(f"PRODUCT:-{buyer.PRODUCT}}}", script)
        self.assertEqual(buyer.SENT, set(re.search(r"\n    (.+)\) exit 0", script)[1].split(" | ")))
        self.assertEqual(buyer.ENDED_UNSENT, set(re.search(r"\n    (.+)\) exit 1", script)[1].split(" | ")))

    def test_a_refused_order_carries_the_answer(self):
        with (
            mock.patch.object(buyer, "demo_token", return_value="token"),
            mock.patch.object(buyer, "ask", return_value=(422, '{"title":"no stock"}'))
        ):
            with self.assertRaisesRegex(ClusterError, "422 .*no stock"):
                buyer.Buyer(1, "authority").place()


if __name__ == "__main__":
    unittest.main()
