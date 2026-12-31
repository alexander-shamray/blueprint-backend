"""The databases' server deleted and restored: what was lost, and how long until the platform took an order again."""

from __future__ import annotations

import base64
import contextlib
import json
import re
import time
from collections.abc import Iterable

from buyer import CONFIRMED, Buyer
from kube import ClusterError, kubectl, say, wait_for
from rollout import sql

BACKUP = "/var/opt/mssql/data/{name}.bak"
RECOVERY_SECONDS = 600
COPY_TRIES = 5
# What a restore has to bring back as it was: each order, each payment, and each saga with the timer it waits for.
RECORDS = {
    "Ordering": (
        "SELECT CONCAT('order ', Id, ' ', Status) FROM ordering.Orders",
        "SELECT CONCAT('saga ', OrderId, ' ', CurrentState, ' ', DespatchTimeoutTokenId) "
        "FROM ordering.OrderFulfilmentStates"),
    "Payments": (
        "SELECT CONCAT('payment ', OrderId, ' ', Sequence, ' ', Status, ' ', Amount, ' ', CapturedAmount) "
        "FROM payments.PaymentIntents",)}
# The broker's own count (deploy/compose/rabbitmq/UPGRADE.md), of the one exchange that holds the saga's timers. A pair,
# since Erlang prints a list of small numbers as text.
SAGA_TIMERS = "ordering-fulfilment-saga_delay"
HELD = ("Held = [rabbit_delayed_message:messages_delayed(E) || E <- rabbit_exchange:list(<<\"/\">>), "
        f"element(4, element(2, E)) =:= <<\"{SAGA_TIMERS}\">>], {{length(Held), lists:sum(Held)}}.")
# When a confirmed order's shorter timers go off after it is placed, OrderFulfilmentSaga's delays; the despatch one runs
# for three days. LAG_SECONDS is how much later than the order itself the last of them may be armed.
SHORT_TIMERS = (300, 600, 900)
LAG_SECONDS = 90


def on_server(command: str, *args: str, stdin: str | None = None) -> str:
    shell = ("/bin/sh", "-c", command, "sh", *args)
    return kubectl("-n", "stores", "exec", "-i", "deployment/sql", "--", *shell, stdin=stdin)


def databases() -> list[str]:
    return sql("SET NOCOUNT ON; SELECT name FROM sys.databases WHERE database_id > 4 ORDER BY name", "master").split()


def rows(names: list[str]) -> dict[str, int]:
    """How many rows each database's tables hold."""
    count = ("SET NOCOUNT ON; SELECT SUM(rows) FROM sys.partitions "
             "WHERE index_id IN (0, 1) AND OBJECTPROPERTY(object_id, 'IsUserTable') = 1")
    return {name: int(sql(count, name)) for name in names}


def records() -> set[str]:
    return {
        line for database, queries in RECORDS.items() for query in queries
        for line in sql(f"SET NOCOUNT ON; {query}", database).splitlines()}


def timers() -> int:
    """How many timers the broker holds for the sagas."""
    said = kubectl("-n", "stores", "exec", "deployment/rabbitmq", "--", "rabbitmqctl", "eval", HELD)
    if (count := re.fullmatch(r"\{1,(\d+)\}", said.strip())) is None:
        raise ClusterError(f"the broker names no one exchange {SAGA_TIMERS}: {said.strip()}")
    return int(count[1])


def may_fire(placed: Iterable[float], start: float, end: float) -> int:
    """How many of these orders' shorter timers can go off between the two times."""
    return sum(at + delay <= end and at + delay + LAG_SECONDS >= start for at in placed for delay in SHORT_TIMERS)


def despatch(replicas: int) -> int:
    """Set how many pods book parcels, wait for them, and return how many there were."""
    shipping = ("-n", "commerce", "deployment/shipping")
    before = int(kubectl("get", *shipping, "-o", "jsonpath={.spec.replicas}"))
    kubectl("scale", *shipping, f"--replicas={replicas}")
    kubectl("rollout", "status", *shipping, "--timeout=180s")
    if not replicas:
        pods = ("pod", "-l", "app.kubernetes.io/name=shipping")
        kubectl("-n", "commerce", "wait", "--for=delete", *pods, "--timeout=120s")
    return before


def held_order(buyer: Buyer) -> str:
    """An order that waits for its parcel, its saga and the saga's three-day timer with it."""
    order = buyer.walk(CONFIRMED)
    waiting = f"saga {order} Confirmed "

    def armed() -> bool:
        return any(re.fullmatch(f"{waiting}\\S+", line, re.IGNORECASE) for line in records())

    wait_for(f"the timer of order {order}", armed, 60)
    return order


def copied(names: list[str]) -> tuple[dict[str, str], set[str]]:
    """The backups, and the records they hold: read before and after, and again where something moved between."""
    for _ in range(COPY_TRIES):
        before = records()
        copies = back_up(names)
        if records() == before:
            return copies, before
    raise ClusterError(f"the orders and payments did not hold still for a backup in {COPY_TRIES} tries")


def back_up(names: list[str]) -> dict[str, str]:
    """A full backup of each database, copied off the server in base64, since the server's disk goes with it."""
    copies = {}
    for name in names:
        path = BACKUP.format(name=name)
        sql(f"BACKUP DATABASE [{name}] TO DISK = '{path}' WITH INIT, COMPRESSION, CHECKSUM", "master")
        copies[name] = on_server('base64 -w 0 "$1"', path)
        if len(base64.b64decode(copies[name], validate=True)) == 0:
            raise ClusterError(f"the backup of {name} is empty")
    return copies


def ready_servers() -> set[str]:
    pods = json.loads(kubectl("-n", "stores", "get", "pod", "-l", "app=sql", "-o", "json"))["items"]
    return {
        f"pod/{pod['metadata']['name']}" for pod in pods
        if any(each["type"] == "Ready" and each["status"] == "True" for each in pod["status"].get("conditions", []))}


def delete_server() -> None:
    """The pod and the disk it held, then the empty server the Deployment puts in its place."""
    before = kubectl("-n", "stores", "get", "pod", "-l", "app=sql", "-o", "name").strip()
    kubectl("-n", "stores", "delete", before, "--grace-period=0", "--force", "--wait=true")
    # Not the Deployment's status, which can still count the pod just deleted.
    wait_for("the server in the lost one's place", lambda: bool(ready_servers() - {before}), 300)
    if left := databases():
        raise ClusterError(f"the server was not lost: it still holds {left}")


def put_back(copies: dict[str, str]) -> None:
    for name, copy in copies.items():
        path = BACKUP.format(name=name)
        on_server('base64 -d > "$1"', path, stdin=copy)
        sql(f"RESTORE DATABASE [{name}] FROM DISK = '{path}' WITH CHECKSUM", "master")


def orders_again(buyer: Buyer) -> str:
    """The first order the platform takes, asked for until it takes one."""
    taken = []

    def placed() -> bool:
        with contextlib.suppress(ClusterError):
            taken.append(buyer.place())
        return bool(taken)

    wait_for("an order taken after the restore", placed, RECOVERY_SECONDS)
    return taken[0]


def rehearse(buyer: Buyer, kept: str) -> None:
    """`kept` was sent before the backup. A second order waits across it, and a third, placed after it, is the loss."""
    names = databases()
    parcels = despatch(0)
    waiting = held_order(buyer)
    copies, copy = copied(names)
    backed_up = time.monotonic()
    say(f"  backed up {len(names)} databases, {sum(map(len, copies.values())) * 3 // 4 // 1024} KiB")
    late = held_order(buyer)
    before = rows(names)
    counted, held = time.monotonic(), timers()

    deleted = time.monotonic()
    delete_server()
    empty = time.monotonic()
    put_back(copies)
    restored = time.monotonic()
    if back := set(names) ^ set(databases()):
        raise ClusterError(f"these databases are on one side of the restore alone: {sorted(back)}")
    after = rows(names)
    if moved := copy ^ records():
        raise ClusterError("the restore did not bring back what was copied:\n" + "\n".join(sorted(moved)))
    still = timers()
    # Before another order is taken, whose own timers would stand for a lost one.
    if still < held - may_fire(buyer.placed.values(), counted, time.monotonic()):
        raise ClusterError(f"the broker held {held} timers before the loss and {still} after it, and too few were due")
    first = orders_again(buyer)
    ordering = time.monotonic()

    for order, wanted in ((kept, 200), (waiting, 200), (late, 404)):
        code, status = buyer.reads(order)
        if code != wanted:
            raise ClusterError(f"after the restore the read of order {order} answered {code} {status}, not {wanted}")
    despatch(parcels)
    for order in (waiting, first):
        buyer.watch(order)

    say(f"  {len(copy)} orders, payments and sagas are as they were copied, and the broker holds {still} timers, "
        f"{held} before the loss")
    lost = {name: before[name] - after[name] for name in names if before[name] > after[name]}
    report(deleted - backed_up, lost, (empty - deleted, restored - empty, ordering - restored))


def report(window: float, lost: dict[str, int], took: tuple[float, float, float]) -> None:
    server, data, hosts = took
    say(f"  data lost: what was written in the {window:.0f}s between the backup and the loss, 1 order of 3 and "
        f"{sum(lost.values())} rows ({', '.join(f'{name} {count}' for name, count in lost.items())})")
    say(f"  time taken: {sum(took) / 60:.1f} minutes until an order was taken: {server:.0f}s to an empty server, "
        f"{data:.0f}s to restore the databases, {hosts:.0f}s until the platform took an order")
