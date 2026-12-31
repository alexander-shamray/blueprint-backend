"""One buyer's orders through the gateway, as deploy/compose/walk-an-order.sh places and watches one."""

from __future__ import annotations

import contextlib
import json
import time
import uuid
from collections.abc import Iterator, Set

from cluster import ask, demo_token
from kube import ClusterError, forwarded, say

# A seeded product with stock (deploy/compose/README.md), the one walk-an-order.sh buys.
PRODUCT = "5eed0000-0000-0000-0000-000000000003"
SENT = {"dispatched", "delivered"}
CONFIRMED = {"confirmed"}
ENDED_UNSENT = {"cancelled", "out_of_stock", "declined"}
WALK_SECONDS = 240


class Buyer:
    """`demo`, with a fresh token for each order, since a restore can outlast one."""

    def __init__(self, gateway: int, ca: str):
        self._gateway, self._ca = f"http://127.0.0.1:{gateway}", ca
        self._token = ""
        self.placed: dict[str, float] = {}

    def place(self) -> str:
        self._token = demo_token(self._ca)
        status, body = ask(
            f"{self._gateway}/api/v1/orders",
            self._token,
            document={
                "commandId": str(uuid.uuid4()),
                "items": [{"productId": PRODUCT, "quantity": 1}],
                "shippingAddress": {
                    "line1": "1 Test Street",
                    "city": "Almaty",
                    "postalCode": "050000",
                    "country": "KZ"},
                "currency": "EUR"})
        with contextlib.suppress(ValueError):
            if status < 300 and isinstance(order := json.loads(body), str):
                self.placed[order] = time.monotonic()
                return order
        raise ClusterError(f"the order was refused: {status} {body[:500]}")

    def reads(self, order: str) -> tuple[int, str | None]:
        """The answer's status code, and the order's status where the buyer's read has the order."""
        code, body = ask(f"{self._gateway}/bff/v1/orders/{order}", self._token)
        return code, json.loads(body)["status"] if code == 200 else None

    def watch(self, order: str, until: Set[str] = SENT) -> None:
        """Until the order has one of these statuses. A read that failed in transit is asked again."""
        started, last = time.monotonic(), None
        while (waited := time.monotonic() - started) < WALK_SECONDS:
            status = last
            with contextlib.suppress(ClusterError):
                status = self.reads(order)[1]
            if status != last:
                say(f"  [{waited:3.0f}s] the buyer's read says {status}")
                last = status
            if status in until:
                return
            if status in ENDED_UNSENT:
                break
            time.sleep(1)
        wanted = " or ".join(sorted(until))
        raise ClusterError(f"order {order} was not {wanted} within {WALK_SECONDS}s; its last status was {last}")

    def walk(self, until: Set[str] = SENT) -> str:
        order = self.place()
        say(f"  placed {order}")
        self.watch(order, until)
        return order


@contextlib.contextmanager
def buying(ca: str) -> Iterator[Buyer]:
    with forwarded("commerce", "service/gateway", 8080) as port:
        yield Buyer(port, ca)
