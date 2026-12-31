"""What reaches the service while it is rolled: orders on the broker and requests from a pod, both counted."""

from __future__ import annotations

import base64
import contextlib
import http.client
import json
import threading
import time
import urllib.parse
import uuid
from datetime import datetime, timezone

from kube import HERE, ClusterError, forwarded, kubectl

# The exchange of the event Payments records an order by (§9.4, ADR-191), and the type its envelope names.
EXCHANGE = "Common.Contracts.Ordering.V2:OrderPlaced"
ORDERS_PER_SECOND = 60
PUBLISHERS = 3
REQUESTS = "requests"


def order_placed(order: str, customer: str) -> dict:
    """One OrderPlaced in MassTransit's envelope, as the management API publishes it."""
    now = datetime.now(timezone.utc).isoformat()
    message = {
        "messageId": order,
        "correlationId": order,
        "occurredAt": now,
        "orderId": order,
        "customerId": customer,
        "totalAmount": 10.00,
        "authorisationAmount": 10.00,
        "currency": "EUR",
        "lines": [],
        "erasedUnder": []}
    envelope = {
        "messageId": order,
        "messageType": [f"urn:message:{EXCHANGE}"],
        "message": message,
        "sentTime": now}
    return {
        "properties": {
            "content_type": "application/vnd.masstransit+json",
            "message_id": order,
            "delivery_mode": 2},
        "routing_key": "",
        "payload": json.dumps(envelope),
        "payload_encoding": "string"}


class Orders:
    """Orders published at a steady rate until stopped, by the account Ordering publishes with."""

    def __init__(self, connection: str):
        account = urllib.parse.urlsplit(connection)
        self.customer = str(uuid.uuid4())
        self.published = 0
        self.refused: str | None = None
        self._user = account.username
        self._authorisation = "Basic " + base64.b64encode(f"{account.username}:{account.password}".encode()).decode()
        self._lock = threading.Lock()
        self._stop = threading.Event()
        self._threads = [threading.Thread(target=self._publish, daemon=True) for _ in range(PUBLISHERS)]

    def start(self) -> None:
        # The management API answers no account without a tag; what it may write stays the broker's own rule.
        kubectl(
            "-n",
            "stores",
            "exec",
            "deployment/rabbitmq",
            "--",
            "rabbitmqctl",
            "set_user_tags",
            self._user,
            "management")
        for thread in self._threads:
            thread.start()

    def end(self) -> None:
        self._stop.set()

    def stop(self) -> int:
        """End the publishing and return how many orders the broker took."""
        self.end()
        for thread in self._threads:
            thread.join(60)
        if self.refused:
            raise ClusterError(f"the broker took no order: {self.refused}")
        return self.published

    def _publish(self) -> None:
        order = str(uuid.uuid4())
        while not self._stop.is_set():
            # A forward that drops is opened again, and the order it was carrying is sent again under its own id.
            with contextlib.suppress(OSError, http.client.HTTPException, ClusterError):
                with forwarded("stores", "deployment/rabbitmq", 15672) as port:
                    broker = http.client.HTTPConnection("127.0.0.1", port, timeout=30)
                    while not self._stop.is_set():
                        started = time.monotonic()
                        if not self._send(broker, order):
                            return
                        order = str(uuid.uuid4())
                        self._stop.wait(max(0.0, PUBLISHERS / ORDERS_PER_SECOND - (time.monotonic() - started)))
            self._stop.wait(1)

    def _send(self, broker: http.client.HTTPConnection, order: str) -> bool:
        broker.request(
            "POST",
            f"/api/exchanges/%2F/{urllib.parse.quote(EXCHANGE, safe='')}/publish",
            json.dumps(order_placed(order, self.customer)),
            {"Authorization": self._authorisation, "Content-Type": "application/json"})
        answer = broker.getresponse()
        body = answer.read().decode()
        with self._lock:
            if answer.status != 200 or not json.loads(body).get("routed"):
                self.refused = f"{answer.status} {body[:300]}"
                return False
            self.published += 1
        return True


def requests_pod(image: str) -> dict:
    """A pod that asks the service through its Service, under the name the chart's policy admits: the gateway's."""
    script = (HERE / "requests.sh").read_text(encoding="utf-8")
    container = {
        "name": REQUESTS,
        "image": image,
        "imagePullPolicy": "Never",
        "command": ["sh", "-c", script],
        "env": [{"name": "SSL_CERT_FILE", "value": "/authority/ca.crt"}],
        "securityContext": {"allowPrivilegeEscalation": False, "capabilities": {"drop": ["ALL"]}},
        "volumeMounts": [{"name": "authority", "mountPath": "/authority", "readOnly": True}]}
    return {
        "apiVersion": "v1",
        "kind": "Pod",
        "metadata": {
            "name": REQUESTS,
            "namespace": "commerce",
            "labels": {"app.kubernetes.io/name": "gateway", "app.kubernetes.io/part-of": "commerce"}},
        "spec": {
            "automountServiceAccountToken": False,
            "enableServiceLinks": False,
            "restartPolicy": "Never",
            "terminationGracePeriodSeconds": 0,
            "securityContext": {
                "runAsNonRoot": True,
                "runAsUser": 1000,
                "seccompProfile": {"type": "RuntimeDefault"}},
            "containers": [container],
            "volumes": [{"name": "authority", "configMap": {"name": "authority"}}]}}


def start_requests(image: str, ca: str) -> None:
    authority = {
        "apiVersion": "v1",
        "kind": "ConfigMap",
        "metadata": {"name": "authority", "namespace": "commerce"},
        "data": {"ca.crt": ca}}
    items = {"apiVersion": "v1", "kind": "List", "items": [authority, requests_pod(image)]}
    kubectl("apply", "-f", "-", stdin=json.dumps(items))
    kubectl("-n", "commerce", "wait", "--for=condition=Ready", f"pod/{REQUESTS}", "--timeout=60s")


def answers() -> tuple[int, list[str]]:
    """How many requests were answered so far, and what each one that failed said."""
    lines = kubectl("-n", "commerce", "logs", REQUESTS).splitlines()
    return lines.count("ok"), [line for line in lines if line != "ok"]
