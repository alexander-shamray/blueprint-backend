"""What the restore rehearsal takes for a loss, a restore and a failure, with the server stubbed. No Docker."""

import base64
import contextlib
import io
import json
import re
import unittest
from unittest import mock

import restore
from kube import ROOT, ClusterError

NAMES = ["Bff", "Ordering"]


class Server:
    """The databases the stubs share: `kept` is what a backup holds, `rows` what the server does."""

    def __init__(self, deletes=True):
        self.rows, self.deletes = {"Bff": 10, "Ordering": 20}, deletes

    def stubs(self):
        return {
            "databases": lambda: sorted(self.rows),
            "rows": lambda names: {name: self.rows[name] for name in names},
            "records": lambda: {f"order-{number} Confirmed" for number in range(self.rows.get("Ordering", 0))},
            "timers": lambda: 9,
            "despatch": lambda replicas: 3,
            "held_order": lambda buyer: buyer.place(),
            "back_up": lambda names: {name: str(self.rows[name]) for name in names},
            "delete_server": lambda: self.deletes and self.rows.clear(),
            "put_back": lambda copies: self.rows.update({name: int(copy) for name, copy in copies.items()})}


class Shop:
    """A buyer whose every order is a row in both databases."""

    def __init__(self, server):
        self.server, self.orders, self.watched = server, {"kept": server.rows["Ordering"]}, []
        self.placed = {}

    def place(self):
        order = f"order-{len(self.orders)}"
        for name in NAMES:
            self.server.rows[name] += 1
        self.orders[order] = self.server.rows["Ordering"]
        return order

    def watch(self, order):
        self.watched.append(order)

    def reads(self, order):
        return (200, "dispatched") if self.orders[order] <= self.server.rows["Ordering"] else (404, None)


class Rehearsing(unittest.TestCase):
    def rehearse(self, server, **over):
        said = io.StringIO()
        with contextlib.ExitStack() as stack:
            stack.enter_context(contextlib.redirect_stdout(said))
            for name, stub in {**server.stubs(), **over}.items():
                stack.enter_context(mock.patch.object(restore, name, stub))
            # The order taken after the restore would stand for the lost one in a count of rows.
            shop = self.shop = Shop(server)
            stack.enter_context(mock.patch.object(restore, "orders_again", lambda buyer: "kept"))
            restore.rehearse(shop, "kept")
        return said.getvalue()

    def test_the_loss_and_the_minutes_are_reported(self):
        said = self.rehearse(Server())
        self.assertIn("1 order of 3 and 2 rows (Bff 1, Ordering 1)", said)
        self.assertRegex(said, r"time taken: \d+\.\d minutes until an order was taken")

    def test_the_order_that_waited_across_the_restore_has_to_be_sent(self):
        self.rehearse(Server())
        self.assertEqual("order-1", self.shop.watched[0])

    def test_a_server_that_kept_the_later_order_fails_it(self):
        with self.assertRaisesRegex(ClusterError, "did not bring back what was copied:\norder-21 Confirmed"):
            self.rehearse(Server(deletes=False), put_back=lambda copies: None)

    def test_a_read_that_still_has_the_lost_order_fails_it(self):
        with mock.patch.object(Shop, "reads", lambda shop, order: (200, "dispatched")):
            with self.assertRaisesRegex(ClusterError, "order-2 answered 200 dispatched, not 404"):
                self.rehearse(Server())

    def test_a_restore_that_lost_what_was_backed_up_fails_it(self):
        server = Server()
        with self.assertRaisesRegex(ClusterError, "did not bring back what was copied"):
            self.rehearse(server, put_back=lambda copies: server.rows.update(dict.fromkeys(NAMES, 0)))

    def test_a_timer_the_broker_no_longer_holds_fails_it_though_others_remain(self):
        with self.assertRaisesRegex(ClusterError, "held 9 timers before the loss and 8 after"):
            self.rehearse(Server(), timers=mock.Mock(side_effect=[9, 8]))

    def test_a_timer_that_was_due_is_not_a_lost_one(self):
        self.rehearse(Server(), timers=mock.Mock(side_effect=[9, 8]), may_fire=lambda placed, start, end: 1)

    def test_a_database_that_did_not_come_back_fails_it(self):
        server = Server()
        with self.assertRaisesRegex(ClusterError, r"one side of the restore alone: \['Bff'\]"):
            self.rehearse(server, put_back=lambda copies: server.rows.update(Ordering=20))


class Deleting(unittest.TestCase):
    def delete(self, left):
        with (
            mock.patch.object(restore, "kubectl", return_value="pod/sql-1\n") as asked,
            mock.patch.object(restore, "ready_servers", side_effect=[{"pod/sql-1"}, set(), {"pod/sql-2"}]) as ready,
            mock.patch("kube.time.sleep"),
            mock.patch.object(restore, "databases", return_value=left)
        ):
            restore.delete_server()
        self.assertEqual(3, ready.call_count)
        return [call.args for call in asked.call_args_list]

    def test_the_pod_that_holds_the_disk_is_deleted(self):
        self.assertIn("pod/sql-1", self.delete([])[1])

    def test_a_pod_still_starting_is_not_a_server(self):
        def pod(name, **status):
            return {"metadata": {"name": name}, "status": status}

        pods = [
            pod("new"),
            pod("starting", conditions=[{"type": "Ready", "status": "False"}]),
            pod("up", conditions=[{"type": "Initialized", "status": "True"}, {"type": "Ready", "status": "True"}])]
        with mock.patch.object(restore, "kubectl", return_value=json.dumps({"items": pods})):
            self.assertEqual({"pod/up"}, restore.ready_servers())

    def test_a_server_that_kept_its_databases_was_not_lost(self):
        with self.assertRaisesRegex(ClusterError, "still holds"):
            self.delete(["Ordering"])


class Copying(unittest.TestCase):
    def copied(self, *read):
        with (
            mock.patch.object(restore, "records", side_effect=[{each} for each in read]),
            mock.patch.object(restore, "back_up", side_effect=[{"Ordering": str(number)} for number in range(9)])
        ):
            return restore.copied(NAMES)

    def test_a_backup_something_moved_under_is_taken_again(self):
        self.assertEqual(({"Ordering": "1"}, {"captured"}), self.copied("held", "captured", "captured", "captured"))

    def test_records_that_never_hold_still_fail_it(self):
        with self.assertRaisesRegex(ClusterError, "did not hold still"):
            self.copied(*map(str, range(2 * restore.COPY_TRIES)))

    def test_the_brokers_count_is_read(self):
        with mock.patch.object(restore, "kubectl", return_value="{1,12}\n"):
            self.assertEqual(12, restore.timers())

    def test_a_broker_with_no_such_exchange_is_no_count(self):
        with mock.patch.object(restore, "kubectl", return_value="{0,0}\n"):
            with self.assertRaisesRegex(ClusterError, "names no one exchange"):
                restore.timers()

    def test_the_timers_are_the_sagas(self):
        messaging = ROOT / "src" / "Services" / "Ordering" / "Ordering.Infrastructure" / "Messaging"
        queue = (messaging / "DependencyInjection.cs").read_text(encoding="utf-8")
        self.assertIn(f'FulfilmentSagaQueue = "{restore.SAGA_TIMERS.removesuffix("_delay")}"', queue)
        saga = (messaging / "OrderFulfilmentSaga.cs").read_text(encoding="utf-8")
        minutes = {int(each) * 60 for each in re.findall(r"TimeoutDelay = TimeSpan.FromMinutes\((\d+)\)", saga)}
        self.assertEqual(set(restore.SHORT_TIMERS), minutes)

    def test_a_timer_may_fire_from_when_it_is_due_until_the_latest_it_can_have_been_armed(self):
        self.assertEqual(0, restore.may_fire([0], 0, 299))
        self.assertEqual(1, restore.may_fire([0], 0, 300))
        self.assertEqual(1, restore.may_fire([0], 390, 400))
        self.assertEqual(0, restore.may_fire([0], 391, 400))


class BackingUp(unittest.TestCase):
    def back_up(self, copied):
        with (
            mock.patch.object(restore, "sql") as asked,
            mock.patch.object(restore, "on_server", return_value=base64.b64encode(copied).decode())
        ):
            return restore.back_up(NAMES), asked

    def test_every_database_is_backed_up_and_copied_off(self):
        copies, asked = self.back_up(b"pages")
        self.assertEqual(NAMES, list(copies))
        self.assertIn("BACKUP DATABASE [Ordering]", asked.call_args.args[0])

    def test_an_empty_copy_is_no_backup(self):
        with self.assertRaisesRegex(ClusterError, "backup of Bff is empty"):
            self.back_up(b"")


if __name__ == "__main__":
    unittest.main()
