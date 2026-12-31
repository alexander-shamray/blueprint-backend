"""What the restore rehearsal takes for a loss, a restore and a failure, with the server stubbed. No Docker."""

import base64
import contextlib
import io
import unittest
from unittest import mock

import restore
from kube import ClusterError

NAMES = ["Bff", "Ordering"]


class Server:
    """The databases the stubs share: `kept` is what a backup holds, `rows` what the server does."""

    def __init__(self, deletes=True):
        self.rows, self.deletes = {"Bff": 10, "Ordering": 20}, deletes

    def stubs(self):
        return {
            "databases": lambda: sorted(self.rows),
            "rows": lambda names: {name: self.rows[name] for name in names},
            "back_up": lambda names: {name: str(self.rows[name]) for name in names},
            "delete_server": lambda: self.deletes and self.rows.clear(),
            "put_back": lambda copies: self.rows.update({name: int(copy) for name, copy in copies.items()})}


class Shop:
    """A buyer whose every order is a row in both databases."""

    def __init__(self, server):
        self.server, self.orders = server, {"kept": server.rows["Ordering"]}

    def place(self):
        order = f"order-{len(self.orders)}"
        for name in NAMES:
            self.server.rows[name] += 1
        self.orders[order] = self.server.rows["Ordering"]
        return order

    walk = place

    def watch(self, order):
        pass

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
            shop = Shop(server)
            stack.enter_context(mock.patch.object(restore, "orders_again", lambda buyer: "kept"))
            restore.rehearse(shop, "kept")
        return said.getvalue()

    def test_the_loss_and_the_minutes_are_reported(self):
        said = self.rehearse(Server())
        self.assertIn("1 order of 2 and 2 rows (Bff 1, Ordering 1)", said)
        self.assertRegex(said, r"time taken: \d+\.\d minutes until an order was taken")

    def test_an_order_that_outlived_the_server_fails_it(self):
        with self.assertRaisesRegex(ClusterError, "order-1 answered 200 dispatched, not 404"):
            self.rehearse(Server(deletes=False), put_back=lambda copies: None)

    def test_a_restore_that_lost_what_was_backed_up_fails_it(self):
        server = Server()
        with self.assertRaisesRegex(ClusterError, "order kept answered 404 None, not 200"):
            self.rehearse(server, put_back=lambda copies: server.rows.update(dict.fromkeys(NAMES, 0)))

    def test_a_database_that_did_not_come_back_fails_it(self):
        server = Server()
        with self.assertRaisesRegex(ClusterError, r"one side of the restore alone: \['Bff'\]"):
            self.rehearse(server, put_back=lambda copies: server.rows.update(Ordering=20))


class Deleting(unittest.TestCase):
    def delete(self, left):
        with (
            mock.patch.object(restore, "kubectl", return_value="pod/sql-1\n") as asked,
            mock.patch.object(restore, "databases", return_value=left)
        ):
            restore.delete_server()
        return [call.args for call in asked.call_args_list]

    def test_the_pod_that_holds_the_disk_is_deleted(self):
        self.assertIn("pod/sql-1", self.delete([])[1])

    def test_a_server_that_kept_its_databases_was_not_lost(self):
        with self.assertRaisesRegex(ClusterError, "still holds"):
            self.delete(["Ordering"])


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
