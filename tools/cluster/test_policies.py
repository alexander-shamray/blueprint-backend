"""What the policy check expects of a dial, and that it reports each one that ended otherwise. No Docker."""

import unittest
from dataclasses import replace

import policies
from kube import ClusterError
from policies import Pod, Target

COMMERCE = "app.kubernetes.io/name"
HTTP, GRPC = ("http", 8080), ("grpc", 8081)


def pod(workload, namespace="commerce", ports=(), key=COMMERCE):
    return Pod(namespace, workload, f"{workload}-1", f"address-of-{workload}", frozenset({(key, workload)}), ports)


CALLER, HOST = pod("caller", ports=(HTTP,)), pod("host", ports=(HTTP, GRPC))
STORE = pod("sql", "stores", (("1433", 1433),), "app")
OUTSIDER = pod(policies.STRANGER, key="app")
API = Target(None, "address-of-the-api", ("https", 443))
TARGETS = [Target(each, each.address, port) for each in (CALLER, HOST, STORE) for port in each.ports] + [API]


def workload(name):
    return {"podSelector": {"matchLabels": {COMMERCE: name}}}


def policy(name, ingress=(), egress=()):
    return {
        "metadata": {"namespace": "commerce"},
        "spec": {
            **workload(name),
            "policyTypes": ["Ingress", "Egress"],
            "ingress": list(ingress),
            "egress": list(egress)}}


TO_STORE = {
    "to": [{
        "namespaceSelector": {"matchLabels": {"kubernetes.io/metadata.name": "stores"}},
        "podSelector": {"matchLabels": {"app": "sql"}}}],
    "ports": [{"port": 1433}]}
POLICIES = [
    policy("caller", egress=[{"to": [workload("host")], "ports": [{"port": "http"}]}]),
    policy("host", ingress=[{"from": [workload("caller")], "ports": [{"port": "http"}]}], egress=[TO_STORE])]


def target(owner, port):
    return next(each for each in TARGETS if each.pod == owner and each.port == port)


def reached(source):
    return {each for each in TARGETS if policies.permitted(POLICIES, source, each)}


OWN = {source: {each for each in TARGETS if each.pod == source} for source in (CALLER, HOST)}


class Expecting(unittest.TestCase):
    def test_a_release_reaches_what_both_ends_name_and_nothing_else(self):
        self.assertEqual({target(HOST, HTTP)}, reached(CALLER) - OWN[CALLER])
        self.assertEqual({target(STORE, ("1433", 1433))}, reached(HOST) - OWN[HOST])

    def test_a_pod_reaches_itself_and_not_another_of_its_workload(self):
        self.assertLessEqual(OWN[HOST], reached(HOST))
        sibling = replace(HOST, name="host-2", address="address-of-host-2")
        self.assertFalse(OWN[HOST] & reached(sibling))

    def test_a_pod_with_no_fence_is_refused_by_the_others(self):
        self.assertEqual({target(STORE, ("1433", 1433)), API}, reached(OUTSIDER))

    def test_an_edge_one_end_does_not_name_is_closed(self):
        one_sided = [policy("caller", egress=[{"to": [workload("host")]}]), policy("host")]
        self.assertFalse(policies.permitted(one_sided, CALLER, target(HOST, HTTP)))

    def test_a_pod_of_the_name_in_another_namespace_is_another_pod(self):
        elsewhere = pod("caller", "stores")
        self.assertFalse(policies.permitted(POLICIES, elsewhere, target(HOST, HTTP)))

    def test_what_it_cannot_read_is_refused_rather_than_guessed(self):
        address = policy("caller", egress=[{"to": [{"ipBlock": {"cidr": "10.0.0.0/8"}}]}])
        expression = policy("caller", egress=[{"to": [{"podSelector": {"matchExpressions": []}}]}])
        for unread in (address, expression):
            with self.subTest(unread), self.assertRaises(ClusterError):
                policies.permitted([unread], CALLER, target(HOST, HTTP))


class Judging(unittest.TestCase):
    FOUND = {source: reached(source) for source in (CALLER, HOST, OUTSIDER)}

    def test_dials_that_ended_as_the_policies_say_pass(self):
        self.assertEqual([], policies.judge(POLICIES, self.FOUND, TARGETS))

    def test_a_port_that_opened_past_the_policy_is_named(self):
        found = {**self.FOUND, OUTSIDER: self.FOUND[OUTSIDER] | {target(HOST, GRPC)}}
        self.assertEqual(
            ["commerce/stranger reached commerce/host:8081, which no policy allows"],
            policies.judge(POLICIES, found, TARGETS))

    def test_an_edge_that_stayed_shut_is_named(self):
        self.assertEqual(
            ["commerce/caller did not reach commerce/host:8080, which the policies allow"],
            policies.judge(POLICIES, {**self.FOUND, CALLER: OWN[CALLER]}, TARGETS))

    def test_a_release_with_no_policy_is_named_though_every_dial_agrees(self):
        bare = pod("bare")
        found = {bare: {each for each in TARGETS if policies.permitted(POLICIES, bare, each)}}
        self.assertEqual(
            ["commerce/bare has no Ingress policy", "commerce/bare has no Egress policy"],
            policies.judge(POLICIES, found, TARGETS))


class Reading(unittest.TestCase):
    def item(self, name, ready="True", **metadata):
        return {
            "metadata": {"name": name, "namespace": "commerce", "labels": {COMMERCE: "host"}, **metadata},
            "spec": {"containers": [{"ports": [{"name": "http", "containerPort": 8080}, {"containerPort": 9}]}]},
            "status": {"podIP": f"address-of-{name}", "conditions": [{"type": "Ready", "status": ready}]}}

    def test_one_ready_pod_stands_for_its_workload(self):
        listed = [
            self.item("starting", ready="False"),
            self.item("leaving", deletionTimestamp="now"),
            self.item("serving"),
            self.item("another")]
        (found,) = policies.pods({"items": listed})
        self.assertEqual(("serving", "host"), (found.name, found.workload))
        self.assertEqual((("http", 8080), ("9", 9)), found.ports)

    def test_a_workload_with_no_ready_pod_is_missed(self):
        def deployment(namespace, name, key):
            template = {"metadata": {"labels": {key: name}}}
            return {"metadata": {"namespace": namespace}, "spec": {"template": template}}

        deployed = [
            deployment("commerce", "host", COMMERCE),
            deployment("stores", "sql", "app"),
            deployment("stores", "mailpit", "app"),
            deployment("kube-system", "coredns", "app")]
        self.assertEqual({"stores/mailpit"}, policies.unready({"items": deployed}, [HOST, STORE]))


if __name__ == "__main__":
    unittest.main()
