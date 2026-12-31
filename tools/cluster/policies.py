"""Every release's pods dial every port the others declare, and what opens is held to what the policies name."""

from __future__ import annotations

import json
import tempfile
from collections.abc import Iterable
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass
from pathlib import Path

from kube import ClusterError, kubectl, say, wait_for

NAMESPACES = ("commerce", "stores", "observability")
PROBE = "policy-probe"
STRANGER = "stranger"
# Longer than a dial between two pods of one node takes, and what each refused one costs.
DIAL_SECONDS = 3
PROBES_AT_ONCE = 8
RESTRICTED = {
    "allowPrivilegeEscalation": False,
    "runAsNonRoot": True,
    "runAsUser": 1000,
    "capabilities": {"drop": ["ALL"]},
    "seccompProfile": {"type": "RuntimeDefault"}}


@dataclass(frozen=True)
class Pod:
    """One pod of a workload; `ports` holds each port's name, or its number where it has none."""
    namespace: str
    workload: str
    name: str
    address: str
    labels: frozenset[tuple[str, str]]
    ports: tuple[tuple[str, int], ...]

    def __str__(self) -> str:
        return f"{self.namespace}/{self.workload}"


@dataclass(frozen=True)
class Target:
    """A port to dial. `pod` is None for an address no pod has, which is the cluster's API."""
    pod: Pod | None
    address: str
    port: tuple[str, int]

    def __str__(self) -> str:
        return f"{self.pod or 'the API server'}:{self.port[1]}"


def matches(selector: dict, labels: Iterable[tuple[str, str]]) -> bool:
    if unread := set(selector) - {"matchLabels"}:
        raise ClusterError(f"a selector here is read by its matchLabels alone, and one has {sorted(unread)}")
    return set(selector.get("matchLabels", {}).items()) <= set(labels)


def names(peers: list[dict], other: Pod | None, namespace: str) -> bool:
    """Whether a rule's peers hold the other end, `namespace` being the policy's own; None is outside the cluster."""
    for peer in peers:
        if "ipBlock" in peer:
            raise ClusterError("a policy here names an ipBlock, and this reads selectors alone")
        if other is None:
            continue
        inside = (
            matches(peer["namespaceSelector"], {("kubernetes.io/metadata.name", other.namespace)})
            if "namespaceSelector" in peer else other.namespace == namespace)
        if inside and matches(peer.get("podSelector", {}), other.labels):
            return True
    return False


def allows(policies: list[dict], pod: Pod, direction: str, other: Pod | None, port: tuple[str, int]) -> bool:
    """Whether the policies on `pod` let this connection through; a pod that none selects is open."""
    kind, side = ("Egress", "to") if direction == "egress" else ("Ingress", "from")
    fences = [
        policy for policy in policies
        if policy["metadata"]["namespace"] == pod.namespace
        and kind in policy["spec"]["policyTypes"]
        and matches(policy["spec"]["podSelector"], pod.labels)]
    if not fences:
        return True
    return any(
        ("ports" not in rule or any(each.get("port") in port for each in rule["ports"]))
        and (side not in rule or names(rule[side], other, policy["metadata"]["namespace"]))
        for policy in fences
        for rule in policy["spec"].get(direction) or [])


def permitted(policies: list[dict], source: Pod, target: Target) -> bool:
    """Both ends have to agree, the source's egress and a target pod's ingress; no policy keeps a pod from itself."""
    return source == target.pod or allows(policies, source, "egress", target.pod, target.port) and (
        target.pod is None or allows(policies, target.pod, "ingress", source, target.port))


def pods(listed: dict) -> list[Pod]:
    """One ready pod of each workload."""
    found: dict[tuple[str, str], Pod] = {}
    for item in listed["items"]:
        labels, namespace = item["metadata"]["labels"], item["metadata"]["namespace"]
        workload = labels.get("app.kubernetes.io/name") or labels.get("app")
        ready = any(
            condition["type"] == "Ready" and condition["status"] == "True"
            for condition in item["status"].get("conditions", []))
        if namespace not in NAMESPACES or not workload or not ready or "deletionTimestamp" in item["metadata"]:
            continue
        ports = tuple(
            (port.get("name", str(port["containerPort"])), port["containerPort"])
            for container in item["spec"]["containers"]
            for port in container.get("ports", []))
        address = item["status"]["podIP"]
        pod = Pod(namespace, workload, item["metadata"]["name"], address, frozenset(labels.items()), ports)
        found.setdefault((namespace, workload), pod)
    return list(found.values())


def unready(deployed: dict, running: list[Pod]) -> set[str]:
    """The Deployments with no ready pod, by the label `pods` knows a workload by."""
    wanted = set()
    for item in deployed["items"]:
        labels = item["spec"]["template"]["metadata"]["labels"]
        if item["metadata"]["namespace"] in NAMESPACES:
            wanted.add(f"{item['metadata']['namespace']}/{labels.get('app.kubernetes.io/name') or labels.get('app')}")
    return wanted - set(map(str, running))


def script(targets: Iterable[Target]) -> str:
    """Dials side by side, so that a pod whose every dial is refused takes one dial's time."""
    dials = [
        f"(nc -z -w {DIAL_SECONDS} {target.address} {target.port[1]} && echo open {target.address} {target.port[1]}) &"
        for target in targets]
    return "\n".join([*dials, "wait", "echo done"])


def dial(source: Pod, image: str, targets: list[Target]) -> set[Target]:
    """The targets that open to a container put into the source's own pod, whose network and policy it shares."""
    with tempfile.TemporaryDirectory() as directory:
        custom = Path(directory, "container.json")
        custom.write_text(json.dumps({"securityContext": RESTRICTED}), encoding="utf-8")
        kubectl(
            "-n",
            source.namespace,
            "debug",
            f"pod/{source.name}",
            f"--image={image}",
            "--image-pull-policy=Never",
            f"--container={PROBE}",
            "--profile=restricted",
            f"--custom={custom}",
            "--",
            "sh",
            "-c",
            script(targets))

    def lines() -> list[str]:
        try:
            return kubectl("-n", source.namespace, "logs", source.name, "-c", PROBE).splitlines()
        except ClusterError:
            # The container has not started.
            return []

    wait_for(f"the dials from {source}", lambda: "done" in lines(), 120)
    said = set(lines())
    return {target for target in targets if f"open {target.address} {target.port[1]}" in said}


def stranger(namespace: str, image: str) -> dict:
    """A pod no policy names on either end, so what refuses it is the other end's fence."""
    return {
        "apiVersion": "v1",
        "kind": "Pod",
        "metadata": {"name": STRANGER, "namespace": namespace, "labels": {"app": STRANGER}},
        "spec": {
            "automountServiceAccountToken": False,
            "terminationGracePeriodSeconds": 0,
            "containers": [{
                "name": STRANGER,
                "image": image,
                "imagePullPolicy": "Never",
                "command": ["sleep", "3600"],
                "securityContext": RESTRICTED}]}}


def judge(policies: list[dict], found: dict[Pod, set[Target]], targets: list[Target]) -> list[str]:
    """Every dial that did not end as the policies say, and every release with no fence on a side."""
    wrong = []
    for source, reached in found.items():
        if source.workload != STRANGER:
            wrong += [
                f"{source} has no {kind} policy" for kind in ("Ingress", "Egress")
                if not any(
                    policy["metadata"]["namespace"] == source.namespace
                    and kind in policy["spec"]["policyTypes"]
                    and matches(policy["spec"]["podSelector"], source.labels)
                    for policy in policies)]
        for target in targets:
            if permitted(policies, source, target) != (target in reached):
                wrong.append(
                    f"{source} reached {target}, which no policy allows" if target in reached
                    else f"{source} did not reach {target}, which the policies allow")
    return wrong


def check(image: str, releases: Iterable[str]) -> None:
    """The dials from every release and from a stranger in each of two namespaces, judged."""
    strangers = [stranger(namespace, image) for namespace in ("commerce", "stores")]
    kubectl("apply", "-f", "-", stdin=json.dumps({"apiVersion": "v1", "kind": "List", "items": strangers}))
    for namespace in ("commerce", "stores"):
        kubectl("-n", namespace, "wait", "--for=condition=Ready", f"pod/{STRANGER}", "--timeout=60s")
    policies = json.loads(kubectl("get", "networkpolicies", "-A", "-o", "json"))["items"]
    deployed = json.loads(kubectl("get", "deployments", "-A", "-o", "json"))
    running = pods(json.loads(kubectl("get", "pods", "-A", "-o", "json")))
    if missing := unready(deployed, running) | {f"commerce/{each}" for each in releases} - set(map(str, running)):
        raise ClusterError(f"no ready pod to dial, so no refusal would mean anything: {sorted(missing)}")
    api = kubectl("-n", "default", "get", "service/kubernetes", "-o", "jsonpath={.spec.clusterIP}")
    targets = [Target(pod, pod.address, port) for pod in running for port in pod.ports]
    targets.append(Target(None, api, ("https", 443)))
    sources = [pod for pod in running if pod.namespace == "commerce" or pod.workload == STRANGER]
    with ThreadPoolExecutor(PROBES_AT_ONCE) as pool:
        found = dict(zip(sources, pool.map(lambda source: dial(source, image, targets), sources)))
    if wrong := judge(policies, found, targets):
        raise ClusterError("the policies did not hold:\n" + "\n".join(wrong))
    reached = sum(len(each) for each in found.values())
    say(f"  {len(sources) * len(targets)} dials from {len(sources)} pods to {len(targets)} ports: {reached} opened, "
        "each one the policies name, and every other was refused")
    others = {target for source, each in found.items() for target in each if target.pod != source}
    say(f"  opened to no other pod: {', '.join(sorted(str(each) for each in set(targets) - others)) or 'none'}")
