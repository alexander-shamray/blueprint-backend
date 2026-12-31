#!/usr/bin/env python3
"""Every release on one throwaway cluster: an order walked, the network policies dialled, the databases restored.

Usage: py -3.14 tools/cluster/releases.py [--keep]; cluster.py down removes a kept one. README.md owns what it proves.
"""

from __future__ import annotations

import argparse
import json
import re
import sys
import uuid
from collections.abc import Iterable
from concurrent.futures import FIRST_COMPLETED, ThreadPoolExecutor, wait
from graphlib import TopologicalSorter
from pathlib import Path

import cluster
import policies
import restore
import rollout
from buyer import buying
from cluster import BUILD_TAG, REGISTRY, TAG, config_map, secret
from kube import HERE, ROOT, STATE, ClusterError, call, kubectl, say, step, wait_for

DESCRIPTORS = ROOT / "deploy" / "canary" / "deployables"
CHARTS = ROOT / "deploy" / "helm"
VALUES = HERE / "releases.json"
COMMON = "every release"
# What is started beside cluster.py's three stores, by Compose's name for it and the port a pod dials it on.
CACHES = {"redis-cache": 6379, "redis-coordination": 6379}
SIMULATORS = ("psp-simulator", "carrier-simulator", "receipt-simulator", "sms-simulator")
MAIL, MAIL_PORT = "mailpit", 587
# Compose's image for the front of its object store, here the TLS in front of each simulator, which has none.
FRONT = "image-edge"
FRONT_CONF = """server {
    listen 443 ssl;
    ssl_certificate /tls/tls.crt;
    ssl_certificate_key /tls/tls.key;
    location / { proxy_pass http://127.0.0.1:80; }
}
"""
TLS_REDIS = (
    "--port 0 --tls-port 6379 --tls-cert-file /tls/tls.crt --tls-key-file /tls/tls.key "
    "--tls-ca-cert-file /tls/ca.crt --tls-auth-clients no").split()
# What a chart asks for and Compose has no use for: the mail sink takes any password and nothing dials the model.
MADE_UP = {"Mail__Password", "ANTHROPIC_API_KEY"}
INSTALLS_AT_ONCE = 4

SECRET_ENV = re.compile(
    r'- name: (\S+)\n\s+valueFrom:\n\s+secretKeyRef:\n\s+name: "?([^"\s]+)"?\n\s+key: "?([^"\s]+)"?')


def descriptors() -> dict[str, dict]:
    return {path.stem: json.loads(path.read_text(encoding="utf-8")) for path in sorted(DESCRIPTORS.glob("*.json"))}


def merged(base: dict, over: dict) -> dict:
    both = {key: merged(base[key], over[key]) for key in base.keys() & over.keys()
            if isinstance(base[key], dict) and isinstance(over[key], dict)}
    return {**base, **over, **both}


def peers(apps: str) -> list[dict]:
    return [
        {
            "namespaceSelector": {"matchLabels": {"kubernetes.io/metadata.name": "stores"}},
            "podSelector": {"matchLabels": {"app": app}}}
        for app in apps.split()]


def values(workload: str) -> dict:
    """What releases.json states for the release, its peers' names written out as the policies' selectors."""
    stated = json.loads(VALUES.read_text(encoding="utf-8"))
    result = merged(stated[COMMON], stated.get(workload, {}))
    for peer in result["networkPolicy"].values():
        if isinstance(peer.get("to"), str):
            peer["to"] = peers(peer["to"])
    return result


def helm(command: Iterable[str], workload: str, chart: str, *flags: str) -> str:
    return call(
        "helm",
        *command,
        workload,
        str(CHARTS / chart),
        "--namespace",
        "commerce",
        "--values",
        "-",
        "--set-string",
        f"image.registry={REGISTRY}",
        "--set-string",
        f"image.tag={TAG}",
        *flags,
        stdin=json.dumps(values(workload)))


def render(workload: str, chart: str) -> str:
    call("helm", "dependency", "update", str(CHARTS / chart))
    return helm(["template"], workload, chart)


def images(rendered: str) -> set[str]:
    """The names of the images a release runs, which are Compose's names for the services that build them."""
    return set(re.findall(rf'image: "{re.escape(REGISTRY)}/([\w-]+):{TAG}"', rendered))


def adapted(value: str) -> str:
    """A connection Compose states, dialled at this cluster's address over TLS, and any other value as it is."""
    if value.startswith("Server="):
        return cluster.verified(value)
    if value.startswith("amqp://"):
        account = value.removeprefix("amqp://").rpartition("@")[0]
        return f"amqps://{account}@rabbitmq.stores:5671"
    if value.startswith("redis-"):
        host, _, options = value.partition(":")
        return f"{host}.stores:{options},ssl=true"
    return value


def secrets(model: dict, rendered: Iterable[str]) -> list[dict]:
    """Every Secret the releases mount, each key with Compose's value for the same variable, or one of MADE_UP."""
    found: dict[str, dict[str, str]] = {}
    for text in rendered:
        given = {}
        for name in images(text):
            given |= model["services"][name].get("environment") or {}
        mounted = SECRET_ENV.findall(text)
        if len(mounted) != text.count("secretKeyRef:"):
            raise ClusterError("a chart mounts a Secret in a shape this does not read")
        for variable, name, key in mounted:
            if variable not in given and variable not in MADE_UP:
                raise ClusterError(f"Compose gives no {variable}, which the Secret {name} has to hold")
            value = adapted(given[variable]) if variable in given else uuid.uuid4().hex
            if found.setdefault(name, {}).setdefault(key, value) != value:
                raise ClusterError(f"two releases want different values in {name}'s {key}")
    return [secret("commerce", name, held) for name, held in found.items()]


def layered(model: dict, names: Iterable[str]) -> dict[str, str]:
    """The Dockerfile of each image, by its name: the authority added, and Compose's demo rows switched on."""
    files = {}
    for name in names:
        lines = [f"FROM {REGISTRY}/{name}:{BUILD_TAG}", "COPY ca.crt /etc/ssl/certs/ca-certificates.crt"]
        # No chart can switch the seeding on (§14.3), so the image does, and only a migrator Compose seeds.
        environment = model["services"][name].get("environment") or {}
        if environment.get("Seed__Enabled") == "true":
            lines.append("ENV Seed__Enabled=true DOTNET_ENVIRONMENT=Development")
        files[f"{REGISTRY}/{name}:{TAG}"] = "\n".join([*lines, ""])
    files[cluster.PROMETHEUS] = f"FROM {rollout.PROMETHEUS}\n"
    return files


def configured(model: dict, name: str) -> tuple[list[dict], list[dict], list[dict]]:
    """The files Compose binds into a service, as ConfigMaps, volumes and mounts."""
    maps, volumes, mounts = [], [], []
    binds = [each for each in model["services"][name].get("volumes", []) if each["type"] == "bind"]
    for number, bind in enumerate(binds):
        source, volume = Path(bind["source"]), f"{name}-{number}"
        files = sorted(source.iterdir()) if source.is_dir() else [source]
        maps.append(config_map("stores", volume, {file.name: file.read_text(encoding="utf-8") for file in files}))
        volumes.append({"name": volume, "configMap": {"name": volume}})
        mount = {"name": volume, "mountPath": bind["target"], "readOnly": True}
        mounts.append(mount if source.is_dir() else {**mount, "subPath": source.name})
    return maps, volumes, mounts


def container(model: dict, name: str, mounts: list[dict], **more) -> dict:
    service = model["services"][name]
    return {
        "name": name,
        "image": service["image"],
        "imagePullPolicy": "Never",
        "volumeMounts": [*mounts, {"name": "tls", "mountPath": "/tls", "readOnly": True}],
        **({"args": service["command"]} if service.get("command") else {}),
        **more}


def store(model: dict, name: str, port: int, **more) -> list[dict]:
    """One Compose service as a Deployment and a Service, dialled on `port`, over TLS."""
    maps, volumes, mounts = configured(model, name)
    ready = {"tcpSocket": {"port": port}, "periodSeconds": 2}
    listening = {"ports": [{"containerPort": port}], "readinessProbe": ready}
    containers = [container(model, name, mounts, **more)]
    if name in SIMULATORS:
        front = {"name": "front", "mountPath": "/etc/nginx/conf.d/default.conf", "subPath": "front.conf"}
        volumes.append({"name": "front", "configMap": {"name": "front"}})
        containers.append(container(model, FRONT, [front], **listening))
        # Probed, since a call before the simulator is up is a 502, and declared, so that the policy check dials it.
        containers[0]["ports"] = [{"containerPort": 80}]
        containers[0]["readinessProbe"] = {"tcpSocket": {"port": 80}, "periodSeconds": 2}
    else:
        containers[0].update(listening)
    labels = {"app": name}
    metadata = {"name": name, "namespace": "stores"}
    pod = {
        "enableServiceLinks": False,
        "containers": containers,
        "volumes": [*volumes, {"name": "tls", "secret": {"secretName": "store-tls"}}]}
    return [
        *maps,
        {
            "apiVersion": "v1",
            "kind": "Service",
            "metadata": metadata,
            "spec": {"selector": labels, "ports": [{"port": port}]}},
        {
            "apiVersion": "apps/v1",
            "kind": "Deployment",
            "metadata": metadata,
            "spec": {
                "selector": {"matchLabels": labels},
                "template": {"metadata": {"labels": labels}, "spec": pod}}}]


def more_stores(model: dict) -> list[dict]:
    items = [config_map("stores", "front", {"front.conf": FRONT_CONF})]
    for name, port in CACHES.items():
        items += store(model, name, port, args=[*model["services"][name]["command"], *TLS_REDIS])
    for name in SIMULATORS:
        items += store(model, name, 443)
    settings = {
        "MP_SMTP_BIND_ADDR": f"0.0.0.0:{MAIL_PORT}",
        "MP_SMTP_TLS_CERT": "/tls/tls.crt",
        "MP_SMTP_TLS_KEY": "/tls/tls.key",
        "MP_SMTP_REQUIRE_STARTTLS": "true",
        "MP_SMTP_AUTH_ACCEPT_ANY": "true"}
    return items + store(model, MAIL, MAIL_PORT, env=[{"name": key, "value": value} for key, value in settings.items()])


def san() -> str:
    """The certificate's names: cluster.py's stores and the ones started here."""
    return ",".join([cluster.SAN, *(f"DNS:{name}.stores" for name in (*CACHES, *SIMULATORS, MAIL))])


def pulled(model: dict) -> dict[str, str]:
    names = ("sql", "otel-collector", *CACHES, *SIMULATORS, MAIL, FRONT)
    return {name: model["services"][name]["image"] for name in names}


def build(model: dict, names: Iterable[str]) -> None:
    cluster.compose("build", *names, "rabbitmq", "keycloak", show=True)
    cluster.compose("pull", "--policy", "missing", "-q", *pulled(model))


def apply(items: list[dict]) -> None:
    # Server-side, as cluster.py's, since Secrets it made for one release are stated again here.
    everything = {"apiVersion": "v1", "kind": "List", "items": items}
    kubectl("apply", "--server-side", "-f", "-", stdin=json.dumps(everything))


def start_stores(model: dict, certs: dict[str, str]) -> None:
    cluster.start_stores(model, cluster.store_images(model), certs)
    apply(more_stores(model))
    for name in (*CACHES, *SIMULATORS, MAIL):
        kubectl("-n", "stores", "rollout", "status", f"deployment/{name}", "--timeout=120s")


def after(model: dict, rendered: dict[str, str]) -> dict[str, set[str]]:
    """The releases each one waits for: those that run what Compose's hosts and migrators wait for.

    A schema is there before a host that does not migrate it, and a subscriber's queue before Catalog announces the
    seeded prices, which the broker drops where no queue is bound.
    """
    def needs(name: str) -> set[str]:
        return set(model["services"][name].get("depends_on") or {})

    runs = {workload: images(text) for workload, text in rendered.items()}
    return {
        workload: {
            other for other, theirs in runs.items()
            if other != workload and any(theirs & needs(name) for name in mine)}
        for workload, mine in runs.items()}


def install(described: dict[str, dict], order: dict[str, set[str]]) -> None:
    flags = ("--wait", "--timeout", "10m", "--kubeconfig", str(STATE / "kubeconfig"))

    def one(workload: str) -> str:
        helm(["upgrade", "--install"], workload, described[workload]["chart"], *flags)
        say(f"  installed {workload}")
        return workload

    left = TopologicalSorter(order)
    left.prepare()
    with ThreadPoolExecutor(INSTALLS_AT_ONCE) as pool:
        running = set()
        while left.is_active():
            running |= {pool.submit(one, workload) for workload in left.get_ready()}
            ended, running = wait(running, return_when=FIRST_COMPLETED)
            left.done(*(each.result() for each in ended))
    # Helm waits for the one replica a Deployment starts at; the autoscaler raises it to the chart's minimum later.
    wait_for("every release's replicas", scaled, 300)


def scaled() -> bool:
    listed = json.loads(kubectl("-n", "commerce", "get", "deployments,hpa", "-o", "json"))["items"]
    floors = {each["metadata"]["name"]: each["spec"]["minReplicas"]
              for each in listed if each["kind"] == "HorizontalPodAutoscaler"}
    return all(
        each["status"].get("readyReplicas", 0) >= max(each["spec"]["replicas"], floors.get(each["metadata"]["name"], 0))
        for each in listed if each["kind"] == "Deployment")


def run(keep: bool) -> None:
    rollout.check_helm()
    described = descriptors()
    with cluster.node(keep):
        model = json.loads(cluster.compose("config", "--format", "json"))
        rendered = {workload: render(workload, each["chart"]) for workload, each in described.items()}
        order = after(model, rendered)
        names = sorted(set().union(*map(images, rendered.values())))
        step("built and pulled the images", lambda: build(model, names))
        own = cluster.store_images(model)
        others = pulled(model)
        certs = step("made the certificates", lambda: cluster.certificates(own["rabbitmq"], san()))
        files = layered(model, names)
        layers = step("gave the hosts the authority", lambda: cluster.build_layered(certs["ca.crt"], files))
        step("reached the cluster", cluster.start_cluster)
        (STATE / "ca.crt").write_text(certs["ca.crt"], encoding="utf-8")
        loaded = {*own.values(), *others.values(), *layers}
        step("loaded the images", lambda: cluster.side_load(sorted(loaded)))
        step("started the stores", lambda: start_stores(model, certs))
        collector = others["otel-collector"]
        step("started the telemetry", lambda: rollout.start_telemetry(collector, cluster.PROMETHEUS))
        apply(secrets(model, rendered.values()))
        step(f"installed the {len(described)} releases", lambda: install(described, order))
        with buying(certs["ca.crt"]) as buyer:
            sent = step("walked an order", buyer.walk)
            step("dialled past the network policies", lambda: policies.check(own["rabbitmq"], described))
            step("lost the databases' server and restored it", lambda: restore.rehearse(buyer, sent))


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--keep", action="store_true", help="leave a cluster that passed running")
    args = parser.parse_args(argv)
    try:
        run(args.keep)
    except ClusterError as error:
        print(f"releases: FAILED: {error}", file=sys.stderr)
        return 1
    say("releases: OK")
    return 0


if __name__ == "__main__":
    # A redirected stream on Windows has the ANSI page, which cannot write every log line.
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    sys.stderr.reconfigure(encoding="utf-8", errors="replace")
    sys.exit(main(sys.argv[1:]))
