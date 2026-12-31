#!/usr/bin/env python3
"""A throwaway Kubernetes cluster that installs a service from its own chart and asks it for something.

Usage: py -3.14 tools/cluster/cluster.py run [--keep], or down. README.md owns what a pass proves.
"""

from __future__ import annotations

import argparse
import base64
import contextlib
import json
import os
import re
import ssl
import string
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from collections.abc import Callable, Iterator
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
HERE = Path(__file__).resolve().parent
COMPOSE_FILE = ROOT / "deploy" / "compose" / "docker-compose.yml"
REALM = ROOT / "deploy" / "compose" / "keycloak" / "realm-export.json"
CHART = ROOT / "deploy" / "helm" / "payments"
STATE = ROOT / "artifacts" / "cluster"

NAME = "blueprint-cluster"
# The tag for a reader, the digest for the bytes. Kubernetes in one container, so nothing is installed to run it.
K3S = ("rancher/k3s:v1.36.8-k3s1"
       "@sha256:be6b5f16c4979560eb7a6450470bff646e84e7c1f00d6cfc473c6c0894b2a834")
WORKLOAD = "payments-api"
BUILT = ("payments-api", "payments-migrator", "rabbitmq", "keycloak")
TRUSTING = ("payments-api", "payments-migrator")
REGISTRY = "blueprint.local"
BUILD_TAG = "cluster-build"
TAG = "cluster"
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


class ClusterError(Exception):
    """A step that did not do what it was asked."""


def say(message: str) -> None:
    print(message, flush=True)


def text(output: bytes | None) -> str:
    return (output or b"").decode("utf-8", errors="replace")


def call(
    *argv: str,
    stdin: str | None = None,
    env: dict[str, str] | None = None,
    show: bool = False,
    timeout: float = 900
) -> str:
    """Run one command to its end and return its output; `show` lets a long one print as it goes instead."""
    try:
        done = subprocess.run(
            argv,
            # Bytes, since text mode on Windows hands a container's shell CRLF.
            input=(stdin or "").encode(),
            stdout=None if show else subprocess.PIPE,
            stderr=None if show else subprocess.PIPE,
            env={**os.environ, **(env or {})},
            timeout=timeout)
    except FileNotFoundError:
        raise ClusterError(f"{argv[0]} is not on PATH") from None
    except subprocess.TimeoutExpired:
        raise ClusterError(f"`{' '.join(argv[:4])} …` did not end within {timeout:.0f}s") from None
    if done.returncode:
        raise ClusterError(f"`{' '.join(argv[:4])} …` exited {done.returncode}\n{text(done.stderr)}")
    return text(done.stdout)


def wait_for(what: str, ready: Callable[[], bool], seconds: float) -> None:
    """Ask until it holds, and once more at the deadline."""
    deadline = time.monotonic() + seconds
    while not ready():
        if time.monotonic() >= deadline:
            raise ClusterError(f"{what}: not within {seconds:.0f}s")
        time.sleep(1)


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


def certificates(broker_image: str) -> dict[str, str]:
    """The authority, the stores' certificate and its key, made in a container that is gone afterwards."""
    script = (HERE / "certificates.sh").read_text(encoding="utf-8")
    printed = call("docker", "run", "--rm", "-i", "--entrypoint", "sh", broker_image, "-s", SAN, stdin=script)
    return split_pem(printed)


def split_pem(printed: str) -> dict[str, str]:
    blocks = [(match[1], match[0]) for match in PEM.finditer(printed)]
    if [kind for kind, _ in blocks] != ["CERTIFICATE", "CERTIFICATE", "PRIVATE KEY"]:
        raise ClusterError(f"expected two certificates and a key, got {[kind for kind, _ in blocks]}")
    return dict(zip(("ca.crt", "tls.crt", "tls.key"), (block for _, block in blocks)))


def build_trusting(ca: str) -> list[str]:
    """Each host's image with the throwaway authority as the only one it trusts: the chart mounts no certificate."""
    built = []
    with tempfile.TemporaryDirectory() as context:
        Path(context, "ca.crt").write_text(ca, encoding="utf-8", newline="\n")
        for name in TRUSTING:
            Path(context, "Dockerfile").write_text(
                f"FROM {REGISTRY}/{name}:{BUILD_TAG}\nCOPY ca.crt /etc/ssl/certs/ca-certificates.crt\n",
                encoding="utf-8")
            image = f"{REGISTRY}/{name}:{TAG}"
            call("docker", "build", "-q", "-t", image, context)
            built.append(image)
    return built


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

    Windows keeps no such mode: there the file is as private as the checkout's own access list makes it.
    """
    STATE.mkdir(mode=0o700, parents=True, exist_ok=True)
    # `mkdir` leaves the mode of a directory already there, and `open` that of a file, so neither is taken as found.
    STATE.chmod(0o700)
    path = STATE / "kubeconfig"
    path.unlink(missing_ok=True)
    with os.fdopen(os.open(path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), "w", encoding="utf-8") as file:
        file.write(config)


def kubectl(*args: str, stdin: str | None = None, timeout: float = 900) -> str:
    return call("kubectl", "--kubeconfig", str(STATE / "kubeconfig"), *args, stdin=stdin, timeout=timeout)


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


def install() -> None:
    call("helm", "dependency", "update", str(CHART))
    call(
        "helm",
        "upgrade",
        "--install",
        WORKLOAD,
        str(CHART),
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
        f"image.tag={TAG}")

    # Helm waits for the one replica the Deployment starts at; the autoscaler raises it to the chart's minimum later.
    wait_for(f"{WORKLOAD}'s replicas", scaled, 180)


def scaled() -> bool:
    minimum = kubectl("-n", "commerce", "get", f"hpa/{WORKLOAD}", "-o", "jsonpath={.spec.minReplicas}")
    ready = kubectl("-n", "commerce", "get", f"deployment/{WORKLOAD}", "-o", "jsonpath={.status.readyReplicas}")
    return int(ready or 0) >= int(minimum)


@contextlib.contextmanager
def forwarded(namespace_: str, service: str, port: int) -> Iterator[int]:
    """A Service's port on this machine, on a free one kubectl picks and prints."""
    process = subprocess.Popen(
        [
            "kubectl",
            "--kubeconfig",
            str(STATE / "kubeconfig"),
            "-n",
            namespace_,
            "port-forward",
            f"service/{service}",
            f":{port}"],
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        encoding="utf-8")
    try:
        line = process.stdout.readline()
        match = re.search(r"127\.0\.0\.1:(\d+)", line)
        if match is None:
            raise ClusterError(f"no port-forward to {service}: {line.strip()}")
        yield int(match[1])
    finally:
        process.terminate()
        process.wait()


def ask(
    url: str,
    token: str | None = None,
    form: dict[str, str] | None = None,
    ca: str | None = None
) -> tuple[int, str]:
    """One request, any status an answer."""
    request = urllib.request.Request(url, data=urllib.parse.urlencode(form).encode() if form else None)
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


def request(ca: str) -> None:
    with forwarded("stores", "keycloak", 8443) as port:
        status, body = ask(
            f"https://localhost:{port}/realms/commerce/protocol/openid-connect/token",
            form={"grant_type": "password", "client_id": "web-app", "username": "demo", "password": "demo"},
            ca=ca)
    if status != 200:
        raise ClusterError(f"Keycloak gave demo no token: {status} {body[:500]}")
    token = json.loads(body)["access_token"]
    with forwarded("commerce", WORKLOAD, 8080) as port:
        check(lambda path, bearer: ask(f"http://127.0.0.1:{port}{path}", bearer), token)


def diagnose() -> None:
    """What the cluster looked like when a step failed, before it is gone."""
    for args in (
        ("get", "pods,jobs", "-A", "-o", "wide"),
        ("get", "events", "-A", "--field-selector", "type=Warning", "--sort-by", ".lastTimestamp"),
        ("-n", "stores", "logs", "-l", "app", "--tail", "40", "--prefix"),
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


def step(what: str, action: Callable):
    started = time.monotonic()
    result = action()
    say(f"[{time.monotonic() - started:4.0f}s] {what}")
    return result


def run(keep: bool) -> None:
    """Every step in order, on a cluster this run made and removes, unless it passed and was asked to keep it."""
    # Outside the `try`: Docker refuses a name that is taken, and that node is another run's to remove.
    create_node()
    passed = False
    try:
        # First, so the node starts while the images build.
        start_node()
        model = json.loads(compose("config", "--format", "json"))
        images = store_images(model)
        step("built the images", lambda: compose("build", *BUILT, show=True))
        step("pulled SQL Server", lambda: compose("pull", "--policy", "missing", "-q", "sql"))
        certs = step("made the certificates", lambda: certificates(images["rabbitmq"]))
        trusting = step("gave the hosts the authority", lambda: build_trusting(certs["ca.crt"]))
        step("reached the cluster", start_cluster)
        (STATE / "ca.crt").write_text(certs["ca.crt"], encoding="utf-8")
        step("loaded the images", lambda: side_load([*images.values(), *trusting]))
        step("started the stores", lambda: start_stores(model, images, certs))
        step(f"installed {WORKLOAD}", install)
        step("asked it", lambda: request(certs["ca.crt"]))
        passed = True
    except ClusterError:
        diagnose()
        raise
    finally:
        if not (passed and keep):
            down()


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
