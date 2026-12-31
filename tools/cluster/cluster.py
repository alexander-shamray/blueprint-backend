#!/usr/bin/env python3
"""A throwaway Kubernetes cluster that installs a service from its own chart, asks it for something and rolls it.

Usage: py -3.14 tools/cluster/cluster.py run [--keep], or down. README.md owns what a pass proves.
"""

from __future__ import annotations

import argparse
import base64
import contextlib
import io
import json
import os
import re
import ssl
import string
import subprocess
import sys
import tarfile
import tempfile
import urllib.error
import urllib.parse
import urllib.request
import uuid
from collections.abc import Callable, Iterator
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

import rollout
import traffic
from kube import HERE, NAME, ROOT, STATE, ClusterError, call, forwarded, kubectl, say, step, text, wait_for

COMPOSE_FILE = ROOT / "deploy" / "compose" / "docker-compose.yml"
REALM = ROOT / "deploy" / "compose" / "keycloak" / "realm-export.json"
CHART = ROOT / "deploy" / "helm" / "payments"
SOURCE = "src/Services/Payments"

# The tag for a reader, the digest for the bytes. Kubernetes in one container, so nothing is installed to run it.
K3S = ("rancher/k3s:v1.36.8-k3s1"
       "@sha256:be6b5f16c4979560eb7a6450470bff646e84e7c1f00d6cfc473c6c0894b2a834")
WORKLOAD = "payments-api"
BUILT = ("payments-api", "payments-migrator", "rabbitmq", "keycloak")
HOSTS = {"payments-api": "Payments.Api", "payments-migrator": "Payments.Migrator"}
REGISTRY = "blueprint.local"
BUILD_TAG = "cluster-build"
EARLIER_BUILD_TAG = "cluster-earlier-build"
# The release this checkout is, the one it replaces, and one whose migration fails.
TAG = "cluster"
EARLIER_TAG = "cluster-earlier"
UNMIGRATED_TAG = "cluster-unmigrated"
PROMETHEUS = f"{REGISTRY}/prometheus:{TAG}"
# What values/payments-api.yaml states, and deploy.yml pins again on every upgrade.
AUTHORITY = "https://keycloak.stores:8443/realms/commerce"
SAN = "DNS:sql.stores,DNS:rabbitmq.stores,DNS:keycloak.stores,DNS:localhost"

MSSQL_CONF = """[network]
tlscert = /tls/tls.crt
tlskey = /tls/tls.key
tlsprotocols = 1.2
forceencryption = 1
"""
RABBIT_CONF = """listeners.tcp = none
listeners.ssl.default = 5671
ssl_options.cacertfile = /tls/ca.crt
ssl_options.certfile = /tls/tls.crt
ssl_options.keyfile = /tls/tls.key
ssl_options.verify = verify_none
ssl_options.fail_if_no_peer_cert = false
"""

PEM = re.compile(r"-----BEGIN ([A-Z ]+)-----.*?-----END \1-----\n?", re.DOTALL)


def compose(*args: str, show: bool = False) -> str:
    # A project and a tag of its own, so the images a person's own stack runs are not retagged.
    return call(
        "docker",
        "compose",
        "-p",
        NAME,
        "-f",
        str(COMPOSE_FILE),
        *args,
        env={"BLUEPRINT_REGISTRY": REGISTRY, "BLUEPRINT_TAG": BUILD_TAG},
        show=show,
        timeout=2400)


def store_images(model: dict) -> dict[str, str]:
    """The stores' images as Compose names them, so their pins keep one owner."""
    return {name: model["services"][name].get("image") or f"{model['name']}-{name}"
            for name in ("sql", "rabbitmq", "keycloak")}


def certificates(broker_image: str, san: str = SAN) -> dict[str, str]:
    """The authority, the stores' certificate and its key, made in a container that is gone afterwards."""
    script = (HERE / "certificates.sh").read_text(encoding="utf-8")
    printed = call("docker", "run", "--rm", "-i", "--entrypoint", "sh", broker_image, "-s", san, stdin=script)
    return split_pem(printed)


def split_pem(printed: str) -> dict[str, str]:
    blocks = [(match[1], match[0]) for match in PEM.finditer(printed)]
    if [kind for kind, _ in blocks] != ["CERTIFICATE", "CERTIFICATE", "PRIVATE KEY"]:
        raise ClusterError(f"expected two certificates and a key, got {[kind for kind, _ in blocks]}")
    return dict(zip(("ca.crt", "tls.crt", "tls.key"), (block for _, block in blocks)))


def earlier_release() -> bytes:
    """The tree of the release this one replaces, as a tar: the commit before the last change to the service."""
    git = ("git", "-C", str(ROOT))
    changed = call(*git, "log", "-1", "--format=%H", "--", SOURCE).strip()
    revision = call(*git, "rev-parse", f"{changed}^").strip()
    say(f"  the earlier release is {revision}, which {changed[:9]} changed")
    with tempfile.TemporaryDirectory() as directory:
        tree = Path(directory, "tree.tar")
        call(*git, "archive", "-o", str(tree), revision)
        return tree.read_bytes()


def build(tree: bytes) -> None:
    """Both releases' images, and the ones that are pulled, side by side."""
    with ThreadPoolExecutor() as pool:
        work = [
            pool.submit(compose, "build", *BUILT, show=True),
            pool.submit(compose, "pull", "--policy", "missing", "-q", "sql", "otel-collector")]
        for name, project in HOSTS.items():
            image = f"{REGISTRY}/{name}:{EARLIER_BUILD_TAG}"
            dockerfile = f"{SOURCE}/{project}/Dockerfile"
            work.append(pool.submit(call, "docker", "build", "-q", "-t", image, "-f", dockerfile, "-", stdin=tree))
        for each in work:
            each.result()


def layered() -> dict[str, str]:
    """The Dockerfile of each image of the service the cluster runs, by the image's name."""
    files = {}
    for source, tag in ((BUILD_TAG, TAG), (EARLIER_BUILD_TAG, EARLIER_TAG)):
        for name in HOSTS:
            # The chart mounts no certificate, so the throwaway authority is in the image, the only one it trusts. The
            # metrics leave every five seconds, since the SDK's minute is half of a dwell here.
            files[f"{REGISTRY}/{name}:{tag}"] = (
                f"FROM {REGISTRY}/{name}:{source}\n"
                "COPY ca.crt /etc/ssl/certs/ca-certificates.crt\n"
                "ENV OTEL_METRIC_EXPORT_INTERVAL=5000\n")
    # The hook runs ahead of the pods, so no image of the host is asked for under this tag.
    files[f"{REGISTRY}/payments-migrator:{UNMIGRATED_TAG}"] = (
        f'FROM {REGISTRY}/payments-migrator:{BUILD_TAG}\nENTRYPOINT ["dotnet", "no-such-migrator.dll"]\n')
    # `docker save` drops the name of an image asked for by its digest, so this one is given a name.
    files[PROMETHEUS] = f"FROM {rollout.PROMETHEUS}\n"
    return files


def build_layered(ca: str, files: dict[str, str] | None = None) -> list[str]:
    files = layered() if files is None else files
    with tempfile.TemporaryDirectory() as context, ThreadPoolExecutor() as pool:
        Path(context, "ca.crt").write_text(ca, encoding="utf-8", newline="\n")
        work = []
        for number, (image, lines) in enumerate(files.items()):
            dockerfile = Path(context, f"{number}.Dockerfile")
            dockerfile.write_text(lines, encoding="utf-8")
            work.append(pool.submit(call, "docker", "build", "-q", "-t", image, "-f", str(dockerfile), context))
        for each in work:
            each.result()
    return list(files)


def side_load(images: list[str]) -> None:
    """Hand the node the images from this machine's Docker, so no registry holds a build nobody published."""
    save = subprocess.Popen(["docker", "save", *images], stdout=subprocess.PIPE)
    try:
        load = subprocess.run(
            ["docker", "exec", "-i", NAME, "ctr", "-n", "k8s.io", "images", "import", "-"],
            stdin=save.stdout,
            capture_output=True,
            timeout=900)
    except subprocess.TimeoutExpired:
        save.kill()
        save.wait()
        raise ClusterError("the node did not take the images within 900s") from None
    finally:
        save.stdout.close()
    if save.wait() or load.returncode:
        raise ClusterError(f"the node did not take the images: {text(load.stderr)}")


def point_at(kubeconfig: str, port: str) -> str:
    """k3s writes the port it listens on inside its container; this machine reaches it on the published one."""
    pointed, count = re.subn(r"(server: https://127\.0\.0\.1):\d+", rf"\1:{port}", kubeconfig)
    if count != 1:
        raise ClusterError("k3s wrote a kubeconfig with no server on 127.0.0.1")
    return pointed


def keep_kubeconfig(config: str) -> None:
    """Cluster-admin on a privileged container, so on a POSIX system no other user of the machine may read it.

    On Windows only a directory made here is private: one already there keeps its own access list.
    """
    STATE.mkdir(mode=0o700, parents=True, exist_ok=True)
    # `mkdir` leaves the mode of a directory already there, and `open` that of a file, so neither is taken as found.
    STATE.chmod(0o700)
    path = STATE / "kubeconfig"
    path.unlink(missing_ok=True)
    with os.fdopen(os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), "w", encoding="utf-8") as file:
        file.write(config)


def create_node() -> None:
    call(
        "docker",
        "create",
        "--name",
        NAME,
        "--privileged",
        "--tmpfs",
        "/run",
        "--tmpfs",
        "/var/run",
        # Loopback alone and a free port, so two checkouts' clusters differ by name only.
        "-p",
        "127.0.0.1::6443",
        K3S,
        "server",
        "--disable=traefik",
        "--disable=servicelb")


def start_node() -> None:
    call("docker", "start", NAME)


def start_cluster() -> None:
    port = call("docker", "port", NAME, "6443/tcp").strip().rpartition(":")[2]

    def written() -> bool:
        with contextlib.suppress(ClusterError):
            config = call("docker", "exec", NAME, "cat", "/etc/rancher/k3s/k3s.yaml")
            keep_kubeconfig(point_at(config, port))
            return True
        return False

    def resolves() -> bool:
        with contextlib.suppress(ClusterError):
            kubectl("-n", "kube-system", "rollout", "status", "deployment/coredns", "--timeout=5s")
            return True
        return False

    wait_for("the cluster's API", written, 90)
    wait_for("the cluster's DNS", resolves, 180)


def secret(namespace: str, name: str, values: dict[str, str]) -> dict:
    data = {key: base64.b64encode(value.encode()).decode() for key, value in values.items()}
    return {"apiVersion": "v1", "kind": "Secret", "metadata": {"name": name, "namespace": namespace}, "data": data}


def config_map(namespace: str, name: str, data: dict[str, str]) -> dict:
    return {"apiVersion": "v1", "kind": "ConfigMap", "metadata": {"name": name, "namespace": namespace}, "data": data}


def namespace(name: str, **labels: str) -> dict:
    return {"apiVersion": "v1", "kind": "Namespace", "metadata": {"name": name, "labels": labels}}


def sql_login(model: dict) -> str:
    return model["services"]["sql"]["environment"]["MSSQL_SA_PASSWORD"]


def verified(connection: str) -> str:
    """Compose's SQL connection, dialled at this cluster's address and without Compose's trust in any certificate."""
    kept = [part for part in connection.split(";") if part and part.partition("=")[0] != "TrustServerCertificate"]
    return ";".join("Server=sql.stores" if part.startswith("Server=") else part for part in kept)


def workload_secrets(model: dict) -> list[dict]:
    """The Secrets the chart names and never holds (§15.4), with the accounts Compose gives the service."""
    host = model["services"][WORKLOAD]["environment"]
    migrator = model["services"]["payments-migrator"]["environment"]
    account = urllib.parse.urlsplit(host["ConnectionStrings__RabbitMq"]).netloc.rpartition("@")[0]
    connections = {
        "payments-database": verified(host["ConnectionStrings__Payments"]),
        "payments-migrator-secret": verified(migrator["ConnectionStrings__PaymentsMigrator"]),
        "payments-rabbitmq": f"amqps://{account}@rabbitmq.stores:5671"}
    return [
        *(secret("commerce", name, {"connection-string": value}) for name, value in connections.items()),
        secret("commerce", "payments-provider", {"api-key": host["Payments__Channels__default__ApiKey"]})]


def prerequisites(model: dict, certs: dict[str, str]) -> dict:
    items = [
        namespace("stores"),
        # The posture the chart's pods claim (ADR-082), enforced by the API server.
        namespace("commerce", **{"pod-security.kubernetes.io/enforce": "restricted"}),
        secret("stores", "store-tls", certs),
        config_map("stores", "store-config", {"mssql.conf": MSSQL_CONF, "40-tls.conf": RABBIT_CONF}),
        config_map("stores", "realm", {"realm.json": REALM.read_text(encoding="utf-8")}),
        *workload_secrets(model)]
    return {"apiVersion": "v1", "kind": "List", "items": items}


def stores(model: dict, images: dict[str, str]) -> str:
    template = string.Template((HERE / "stores.yaml").read_text(encoding="utf-8"))
    return template.substitute(
        {f"{name}_image": image for name, image in images.items()},
        sql_password=sql_login(model))


def start_stores(model: dict, images: dict[str, str], certs: dict[str, str]) -> None:
    # Server-side, since a client-side apply copies the realm into an annotation too small for it.
    kubectl("apply", "--server-side", "-f", "-", stdin=json.dumps(prerequisites(model, certs)))
    kubectl("apply", "--server-side", "-f", "-", stdin=stores(model, images))
    for name in images:
        kubectl("-n", "stores", "rollout", "status", f"deployment/{name}", "--timeout=300s")


def install(tree: bytes) -> None:
    """The earlier release, from the chart in its own tree."""
    with tempfile.TemporaryDirectory() as directory:
        with tarfile.open(fileobj=io.BytesIO(tree)) as archive:
            charts = [member for member in archive if member.name.startswith("deploy/helm/")]
            archive.extractall(directory, charts, filter="data")
        install_chart(Path(directory) / CHART.relative_to(ROOT))

    # Helm waits for the one replica the Deployment starts at; the autoscaler raises it to the chart's minimum later.
    wait_for(f"{WORKLOAD}'s replicas", scaled, 180)


def install_chart(chart: Path) -> None:
    call("helm", "dependency", "update", str(chart))
    call(
        "helm",
        "upgrade",
        "--install",
        WORKLOAD,
        str(chart),
        "--kubeconfig",
        str(STATE / "kubeconfig"),
        "--namespace",
        "commerce",
        "--wait",
        "--timeout",
        "6m",
        "--values",
        str(HERE / "values" / f"{WORKLOAD}.yaml"),
        "--set-string",
        f"image.registry={REGISTRY}",
        "--set-string",
        f"image.tag={EARLIER_TAG}")


def scaled() -> bool:
    minimum = kubectl("-n", "commerce", "get", f"hpa/{WORKLOAD}", "-o", "jsonpath={.spec.minReplicas}")
    ready = kubectl("-n", "commerce", "get", f"deployment/{WORKLOAD}", "-o", "jsonpath={.status.readyReplicas}")
    return int(ready or 0) >= int(minimum)


def ask(
    url: str,
    token: str | None = None,
    form: dict[str, str] | None = None,
    ca: str | None = None,
    document: dict | None = None
) -> tuple[int, str]:
    """One request, a POST where it carries a form or a JSON document, and any status an answer."""
    request = urllib.request.Request(url, data=urllib.parse.urlencode(form).encode() if form else None)
    if document is not None:
        request.data = json.dumps(document).encode()
        request.add_header("Content-Type", "application/json")
    if token:
        request.add_header("Authorization", f"Bearer {token}")
    context = ssl.create_default_context(cadata=ca) if ca else None
    try:
        with urllib.request.urlopen(request, timeout=30, context=context) as answer:
            return answer.status, answer.read().decode()
    except urllib.error.HTTPError as error:
        return error.code, error.read().decode()
    except OSError as error:
        raise ClusterError(f"{url} did not answer: {error}") from None


def check(get: Callable[[str, str | None], tuple[int, str]], token: str) -> None:
    """The request that succeeds, between the two that show what it took."""
    unknown = f"/v1/payments/{uuid.uuid4()}"
    for what, path, bearer, wanted in (
        ("no token is refused", "/v1/payments/channels", None, 401),
        ("demo's token lists the payment channels", "/v1/payments/channels", token, 200),
        ("a payment nobody opened is looked up in the database and not found", unknown, token, 404)
    ):
        status, body = get(path, bearer)
        if status != wanted:
            raise ClusterError(f"{what}: GET {path} answered {status}, not {wanted}: {body[:500]}")
        say(f"  {status} {what}")


def demo_token(ca: str) -> str:
    with forwarded("stores", "service/keycloak", 8443) as port:
        status, body = ask(
            f"https://localhost:{port}/realms/commerce/protocol/openid-connect/token",
            form={"grant_type": "password", "client_id": "web-app", "username": "demo", "password": "demo"},
            ca=ca)
    if status != 200:
        raise ClusterError(f"Keycloak gave demo no token: {status} {body[:500]}")
    return json.loads(body)["access_token"]


def request(ca: str) -> None:
    token = demo_token(ca)
    with forwarded("commerce", f"service/{WORKLOAD}", 8080) as port:
        check(lambda path, bearer: ask(f"http://127.0.0.1:{port}{path}", bearer), token)


def roll(model: dict, images: dict[str, str], ca: str) -> None:
    """The releases rolled over the installed one, with orders and requests arriving all the while."""
    orders = traffic.Orders(model["services"]["ordering-api"]["environment"]["ConnectionStrings__RabbitMq"])
    tags = {"earlier": EARLIER_TAG, "later": TAG, "unmigrated": UNMIGRATED_TAG}
    traffic.start_requests(images["rabbitmq"], ca)
    orders.start()
    try:
        rollout.roll(REGISTRY, AUTHORITY, tags, orders)
    finally:
        orders.end()


def diagnose() -> None:
    """What the cluster looked like when a step failed, before it is gone."""
    for args in (
        ("get", "pods,jobs", "-A", "-o", "wide"),
        ("get", "events", "-A", "--field-selector", "type=Warning", "--sort-by", ".lastTimestamp"),
        ("-n", "stores", "logs", "-l", "app", "--tail", "40", "--prefix"),
        ("-n", "observability", "logs", "-l", "app", "--tail", "40", "--prefix"),
        ("-n", "commerce", "logs", "-l", "app.kubernetes.io/part-of=commerce", "--tail", "60", "--prefix"),
        ("-n", "commerce", "logs", "-l", "job-name", "--tail", "60", "--prefix")
    ):
        say(f"--- kubectl {' '.join(args)}")
        try:
            say(kubectl(*args, timeout=30))
        except ClusterError as error:
            say(str(error))


def down() -> None:
    call("docker", "rm", "-f", "-v", NAME)
    for name in ("kubeconfig", "ca.crt"):
        (STATE / name).unlink(missing_ok=True)


@contextlib.contextmanager
def node(keep: bool) -> Iterator[None]:
    """A node this run made and removes, unless the run passed and was asked to keep it."""
    # Outside the `try`: Docker refuses a name that is taken, and that node is another run's to remove.
    create_node()
    passed = False
    try:
        start_node()
        yield
        passed = True
    except ClusterError:
        diagnose()
        raise
    finally:
        if not (passed and keep):
            down()


def run(keep: bool) -> None:
    """Every step in order, on a cluster of its own."""
    rollout.check_helm()
    # First, so the node starts while the images build.
    with node(keep):
        model = json.loads(compose("config", "--format", "json"))
        images = store_images(model)
        collector = model["services"]["otel-collector"]["image"]
        tree = earlier_release()
        step("built and pulled the images", lambda: build(tree))
        certs = step("made the certificates", lambda: certificates(images["rabbitmq"]))
        layers = step("gave the hosts the authority", lambda: build_layered(certs["ca.crt"]))
        step("reached the cluster", start_cluster)
        (STATE / "ca.crt").write_text(certs["ca.crt"], encoding="utf-8")
        step("loaded the images", lambda: side_load([*images.values(), *layers, collector]))
        step("started the stores", lambda: start_stores(model, images, certs))
        step("started the telemetry", lambda: rollout.start_telemetry(collector, PROMETHEUS))
        step(f"installed the earlier {WORKLOAD}", lambda: install(tree))
        step("asked it", lambda: request(certs["ca.crt"]))
        roll(model, images, certs["ca.crt"])
        step("asked the release that replaced it", lambda: request(certs["ca.crt"]))


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("run").add_argument("--keep", action="store_true", help="leave the cluster running")
    commands.add_parser("down")
    args = parser.parse_args(argv)
    try:
        if args.command == "down":
            down()
        else:
            run(args.keep)
    except ClusterError as error:
        print(f"cluster: FAILED: {error}", file=sys.stderr)
        return 1
    say("cluster: OK")
    return 0


if __name__ == "__main__":
    # A redirected stream on Windows has the ANSI page, which cannot write every log line.
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    sys.stderr.reconfigure(encoding="utf-8", errors="replace")
    sys.exit(main(sys.argv[1:]))
