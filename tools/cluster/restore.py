"""The databases' server deleted and restored: what was lost, and how long until the platform took an order again."""

from __future__ import annotations

import base64
import contextlib
import time

from buyer import Buyer
from kube import ClusterError, kubectl, say, wait_for
from rollout import sql

BACKUP = "/var/opt/mssql/data/{name}.bak"
RECOVERY_SECONDS = 600


def on_server(command: str, *args: str, stdin: str | None = None) -> str:
    shell = ("/bin/sh", "-c", command, "sh", *args)
    return kubectl("-n", "stores", "exec", "-i", "deployment/sql", "--", *shell, stdin=stdin)


def databases() -> list[str]:
    return sql("SET NOCOUNT ON; SELECT name FROM sys.databases WHERE database_id > 4 ORDER BY name", "master").split()


def rows(names: list[str]) -> dict[str, int]:
    """How many rows each database's tables hold."""
    count = ("SET NOCOUNT ON; SELECT SUM(p.rows) FROM sys.partitions p JOIN sys.tables t ON t.object_id = p.object_id "
             "WHERE p.index_id IN (0, 1)")
    return {name: int(sql(count, name)) for name in names}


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


def delete_server() -> None:
    """The pod and the disk it held, then the empty server the Deployment puts in its place."""
    before = kubectl("-n", "stores", "get", "pod", "-l", "app=sql", "-o", "name").strip()
    kubectl("-n", "stores", "delete", before, "--grace-period=0", "--force", "--wait=true")
    kubectl("-n", "stores", "rollout", "status", "deployment/sql", "--timeout=300s")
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
    """`kept` was sent before the backup and has to be there after it; an order placed after the backup is the loss."""
    names = databases()
    copies = back_up(names)
    backed_up = time.monotonic()
    say(f"  backed up {len(names)} databases, {sum(map(len, copies.values())) * 3 // 4 // 1024} KiB")
    late = buyer.walk()
    before = rows(names)

    deleted = time.monotonic()
    delete_server()
    empty = time.monotonic()
    put_back(copies)
    restored = time.monotonic()
    if back := set(names) ^ set(databases()):
        raise ClusterError(f"these databases are on one side of the restore alone: {sorted(back)}")
    after = rows(names)
    first = orders_again(buyer)
    ordering = time.monotonic()

    lost = {name: before[name] - after[name] for name in names if before[name] > after[name]}
    for order, wanted in ((kept, 200), (late, 404)):
        code, status = buyer.reads(order)
        if code != wanted:
            raise ClusterError(f"after the restore the read of order {order} answered {code} {status}, not {wanted}")
    buyer.watch(first)
    report(deleted - backed_up, lost, (empty - deleted, restored - empty, ordering - restored))


def report(window: float, lost: dict[str, int], took: tuple[float, float, float]) -> None:
    server, data, hosts = took
    say(f"  data lost: what was written in the {window:.0f}s between the backup and the loss, 1 order of 2 and "
        f"{sum(lost.values())} rows ({', '.join(f'{name} {count}' for name, count in lost.items())})")
    say(f"  time taken: {sum(took) / 60:.1f} minutes until an order was taken: {server:.0f}s to an empty server, "
        f"{data:.0f}s to restore the databases, {hosts:.0f}s until the platform took an order")
