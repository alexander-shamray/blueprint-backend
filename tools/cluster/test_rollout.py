"""The rollout's suite: which of deploy.yml's steps run, in what shell, and what counts as refused. No Docker."""

import contextlib
import io
import json
import re
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import rollout
import traffic
from kube import ClusterError

sys.path.append(str(rollout.ROOT / "deploy" / "canary"))
import analysis  # noqa: E402  the verdict the climb is judged by

JOB = """jobs:
  check:
    steps:
      - name: Not this job's
        run: exit 1
  rollout:
    steps:
      # A comment.
      - uses: actions/checkout@1

      - name: One line
        run: echo one

      - name: A block
        if: always()
        run: |
          if true; then
            echo "two"
          fi

          python -c 'import sys
          print(1)'
        env:
          TAG: x

      - name: Folded
        run: >
          echo
          three
      - name: An action
        uses: some/action@1
"""


class Steps(unittest.TestCase):
    def test_a_block_is_read_whole_and_at_the_runners_indent(self):
        steps = rollout.workflow_steps(JOB)
        self.assertEqual("if true; then\n  echo \"two\"\nfi\n\npython -c 'import sys\nprint(1)'\n", steps["A block"])
        self.assertEqual("echo one\n", steps["One line"])

    def test_only_the_rollout_job_is_read(self):
        self.assertEqual(["One line", "A block", "Folded", "An action"], list(rollout.workflow_steps(JOB)))

    def test_every_step_of_the_job_is_run_or_argued(self):
        named = rollout.workflow_steps(rollout.WORKFLOW.read_text(encoding="utf-8"))
        run = [*rollout.STEPS, rollout.UNDO]
        self.assertEqual(sorted(named), sorted([*run, *rollout.NOT_RUN]))
        self.assertEqual(run, [name for name in named if name in run])
        for name in run:
            self.assertTrue(named[name].strip(), name)

    def test_the_steps_are_given_every_variable_they_read(self):
        text = rollout.WORKFLOW.read_text(encoding="utf-8")
        scripts = "".join(rollout.workflow_steps(text)[name] for name in (*rollout.STEPS, rollout.UNDO))
        read = set(re.findall(r"\$\{?([A-Z][A-Z_]+)", scripts))
        assigned = set(re.findall(r"\b([A-Z][A-Z_]+)=|\bfor ([A-Z]+) in ", scripts))
        assigned = {name for pair in assigned for name in pair}
        with tempfile.TemporaryDirectory() as directory:
            given = set(rollout.Rollout(Path(directory), "r", "a", 1).environment)
        given |= {"TAG", "GITHUB_ENV", "GITHUB_OUTPUT"}
        self.assertEqual(set(), {name for name in read - assigned - given if not name.startswith("CANARY_")})


class Plan(unittest.TestCase):
    CONSUME = {"consume": {"absolute": ["errorRate"]}}

    def setUp(self):
        self.plan = json.loads((rollout.ROOT / "deploy" / "canary" / "canary.json").read_text(encoding="utf-8"))
        self.adapted = rollout.adapted(self.plan)

    def verdict(self, canary, baseline):
        tracks = {
            track: {"consume": {"errorRate": 0.0, "latencyP99Seconds": p99, "requests": 170}}
            for track, p99 in (("canary", canary), ("baseline", baseline))}
        return analysis.analyse(tracks, self.adapted["thresholds"], self.CONSUME)

    def test_the_dwell_and_the_latency_floor_are_all_that_differ(self):
        thresholds = {**self.plan["thresholds"], "latencyP99FloorSeconds": 0.5}
        self.assertEqual({**self.plan, "steps": None, "thresholds": thresholds}, {**self.adapted, "steps": None})
        self.assertEqual(
            [rung["weight"] for rung in self.plan["steps"]],
            [rung["weight"] for rung in self.adapted["steps"]])
        self.assertEqual([5, 5, 5, 0], [rung["dwellMinutes"] for rung in self.adapted["steps"]])

    def test_the_copy_is_raised_and_the_production_file_is_not(self):
        production = rollout.ROOT / "deploy" / "canary" / "canary.json"
        before = production.read_bytes()
        with tempfile.TemporaryDirectory() as directory:
            tree = rollout.Rollout(Path(directory), "r", "a", 1).tree
            copy = json.loads((tree / "deploy" / "canary" / "canary.json").read_text(encoding="utf-8"))
        self.assertEqual(self.adapted, copy)
        self.assertEqual(before, production.read_bytes())
        self.assertEqual(0.05, self.plan["thresholds"]["latencyP99FloorSeconds"])

    def test_a_good_release_a_busy_runner_slowed_is_promoted(self):
        self.assertEqual(analysis.PROMOTE, self.verdict(0.172, 0.080)["decision"])

    def test_the_slow_release_is_still_refused_on_its_p99(self):
        waits = int(re.fullmatch(r"WAITFOR DELAY '00:00:(\d\d)';", rollout.SLOW)[1])
        verdict = self.verdict(waits, 0.080)
        self.assertEqual(analysis.ROLLBACK, verdict["decision"])
        self.assertIn("consume p99", verdict["reason"])


class Dispatching(unittest.TestCase):
    """`dispatch` over scripts of the suite's own, in the shell the real ones run in."""

    def dispatch(self, **scripts):
        directory = Path(self.enterContext(tempfile.TemporaryDirectory(ignore_cleanup_errors=True)))
        subject = rollout.Rollout(directory, "registry", "authority", 1)
        quiet = {name: "true\n" for name in (*rollout.STEPS, rollout.UNDO)}
        ladder = {rollout.LADDER: 'echo "ladder=on" >> "$GITHUB_OUTPUT"\n'}
        subject.scripts = {**quiet, **ladder, **{getattr(rollout, name): text for name, text in scripts.items()}}
        said = io.StringIO()
        with contextlib.redirect_stdout(said):
            try:
                return subject.dispatch("a-tag"), said.getvalue()
            except ClusterError as error:
                return error, said.getvalue()

    def test_the_real_steps_that_need_no_cluster_pass_in_the_copied_tree(self):
        named = rollout.workflow_steps(rollout.WORKFLOW.read_text(encoding="utf-8"))
        directory = Path(self.enterContext(tempfile.TemporaryDirectory(ignore_cleanup_errors=True)))
        subject = rollout.Rollout(directory, "registry", "authority", 1)
        subject.scripts = {name: named[name] if name in rollout.STEPS[:3] else "true\n" for name in named}
        with contextlib.redirect_stdout(io.StringIO()):
            self.assertIsNone(subject.dispatch("cluster-unmigrated")[0])

    def test_what_one_step_exports_the_next_reads(self):
        (failed, printed), _ = self.dispatch(
            CLIMB='echo "PROMOTED=$ladder-$TAG" >> "$GITHUB_ENV"\n',
            UNDO='echo "undone $PROMOTED"\n')
        self.assertIsNone(failed)
        self.assertEqual("", printed)

    def test_a_failed_step_is_named_and_the_undo_still_runs(self):
        (failed, printed), said = self.dispatch(CLIMB="echo because; exit 1\n", UNDO='echo "undone"\n')
        self.assertEqual(rollout.CLIMB, failed)
        self.assertEqual("because\n", printed)
        self.assertIn("undone", said)

    def test_an_undo_that_fails_is_an_error(self):
        error, _ = self.dispatch(UNDO="exit 1\n")
        self.assertIsInstance(error, ClusterError)

    def test_a_workload_off_the_ladder_is_an_error_and_is_undone(self):
        error, said = self.dispatch(LADDER='echo "ladder=off" >> "$GITHUB_OUTPUT"\n', UNDO='echo "undone"\n')
        self.assertIsInstance(error, ClusterError)
        self.assertIn("undone", said)

    def test_python_is_this_one_with_the_runners_line_ends_and_its_exit_code(self):
        (_, printed), _ = self.dispatch(CLIMB="VALUE=$(python -c 'print(\"True\")'); [ \"$VALUE\" = True ] && echo same\n")
        self.assertEqual("same\n", printed)
        (failed, _), _ = self.dispatch(CLIMB="python -c 'raise SystemExit(3)'\n")
        self.assertEqual(rollout.CLIMB, failed)


class Refusing(unittest.TestCase):
    def refuse(self, failed, printed, serving="earlier", canary="", floors=("3", "3")):
        subject = mock.Mock()
        subject.dispatch.return_value = failed, printed
        with (
            mock.patch.object(rollout, "served", side_effect=lambda name: canary if "canary" in name else serving),
            mock.patch.object(rollout, "floor", side_effect=floors),
            mock.patch.object(rollout, "kubectl")
        ):
            rollout.refuse(subject, "later", "earlier", "consume p99")

    def test_a_climb_refused_for_its_reason_passes(self):
        self.refuse(rollout.CLIMB, "Rolling back: consume p99 2.000s is more than")

    def test_every_other_ending_fails(self):
        why = "consume p99"
        for ending in (
            {"failed": None, "printed": why},
            {"failed": rollout.STEPS[0], "printed": why},
            {"failed": rollout.CLIMB, "printed": "the canary's consume signal counted 12"},
            {"failed": rollout.CLIMB, "printed": why, "serving": "later"},
            {"failed": rollout.CLIMB, "printed": why, "canary": "later"},
            {"failed": rollout.CLIMB, "printed": why, "floors": ("3", "19")}
        ):
            with self.subTest(ending), self.assertRaises(ClusterError):
                self.refuse(**ending)


class Helm(unittest.TestCase):
    def test_the_major_deploy_yml_pins_is_the_only_one_taken(self):
        with mock.patch.object(rollout, "call", return_value="v3.1.0\n"):
            rollout.check_helm()
        with mock.patch.object(rollout, "call", return_value="v4.2.4\n"):
            with self.assertRaisesRegex(ClusterError, "v4.2.4, and deploy.yml rolls with v3"):
                rollout.check_helm()


class Faults(unittest.TestCase):
    def test_a_fault_is_removed_even_when_the_rollout_raised(self):
        with mock.patch.object(rollout, "sql") as sql, self.assertRaises(ClusterError):
            with rollout.canary_fault(rollout.SLOW):
                raise ClusterError("no")
        placed, removed = (call.args[0] for call in sql.call_args_list)
        self.assertIn("LIKE 'payments-api-canary-%' WAITFOR", placed)
        self.assertEqual("DROP TRIGGER payments.CanaryFault", removed)


class Traffic(unittest.TestCase):
    def count(self, answered, failed):
        orders = mock.Mock(customer="c")
        orders.stop.return_value = 5
        with (
            contextlib.redirect_stdout(io.StringIO()),
            mock.patch.object(rollout, "recorded", return_value=5),
            mock.patch.object(traffic, "answers", return_value=(answered, ["refused"] * failed))
        ):
            rollout.check_traffic(orders)

    def test_one_request_in_a_hundred_may_fail_and_no_more(self):
        self.count(answered=99, failed=1)
        for answered, failed in ((98, 2), (0, 0)):
            with self.subTest(answered=answered, failed=failed), self.assertRaises(ClusterError):
                self.count(answered, failed)

    def drain(self, counts, queues="payments-events\t0\t0\n", seconds=60, parked=()):
        """`await_recorded` for ten orders, on a clock each wait moves by `seconds`; the last count then stands."""
        counts, now = list(counts), [0.0]

        def read(_):
            count = counts.pop(0) if len(counts) > 1 else counts[0]
            if count is None:
                raise ClusterError("no login")
            return count

        clock = mock.Mock(monotonic=lambda: now[0], sleep=lambda _: now.__setitem__(0, now[0] + seconds))
        with (
            mock.patch.object(rollout, "time", clock),
            mock.patch.object(rollout, "recorded", read),
            mock.patch.object(rollout, "kubectl", return_value=queues),
            mock.patch.object(rollout, "parked", side_effect=[parked])
        ):
            rollout.await_recorded("c", 10)
        return now[0]

    def test_a_count_that_grows_is_waited_for_past_the_stall(self):
        self.assertGreater(self.drain(range(11)), rollout.STALL_SECONDS)

    def test_a_count_that_stands_still_fails_with_it_and_with_the_queues(self):
        queues = "ordering-commands\t4\t0\npayments-events\t0\t1\npayments-events_error\t2\t0\n"
        with self.assertRaises(ClusterError) as raised:
            self.drain([6, 7], queues)
        said = str(raised.exception)
        self.assertIn("7 of 10 orders recorded", said)
        self.assertIn("payments-events: 0 ready, 1 unacknowledged", said)
        self.assertIn("payments-events_error: 2 ready, 0 unacknowledged", said)
        self.assertNotIn("ordering-commands", said)

    def test_a_failure_says_why_an_order_was_parked(self):
        headers = {
            "MT-Fault-ExceptionType": "System.ObjectDisposedException",
            "MT-Fault-Message": "Cannot access a disposed object.",
            "MT-Fault-Timestamp": "2027-01-01T23:36:50Z",
            "MT-Host-MachineName": "payments-api-1",
            "MT-Fault-StackTrace": "   at Somewhere"}
        with self.assertRaises(ClusterError) as raised:
            self.drain([9], parked=[{"properties": {"message_id": "an-order", "headers": headers}}])
        self.assertIn(
            "parked an-order at 2027-01-01T23:36:50Z on payments-api-1: "
            "System.ObjectDisposedException: Cannot access a disposed object.\n   at Somewhere",
            str(raised.exception))

    def test_a_parked_message_that_cannot_be_read_leaves_the_failure_as_it_was(self):
        for why in (ClusterError("no broker"), OSError("reset"), ValueError("not JSON")):
            with (
                self.subTest(why),
                self.assertRaisesRegex(ClusterError, f"(?s)9 of 10 orders recorded.+could not be read: {why}")
            ):
                self.drain([9], parked=why)

    def test_a_parked_message_is_read_by_the_operator_and_put_back(self):
        answer = mock.Mock(status=200, **{"read.return_value": b"[]"})
        broker = mock.Mock(**{"getresponse.return_value": answer})
        with (
            mock.patch.object(rollout, "kubectl") as kubectl,
            mock.patch.object(rollout, "forwarded", return_value=contextlib.nullcontext(1)),
            mock.patch.object(rollout.http.client, "HTTPConnection", return_value=broker)
        ):
            self.assertEqual([], rollout.parked())
            answer.status = 404
            self.assertEqual([], rollout.parked())
            answer.status = 401
            with self.assertRaisesRegex(ClusterError, "answered 401"):
                rollout.parked()
        method, path, body, _ = broker.request.call_args.args
        self.assertEqual(("POST", "/api/queues/%2F/payments-events_error/get"), (method, path))
        self.assertEqual("ack_requeue_true", json.loads(body)["ackmode"])
        *_, command, user, _ = kubectl.call_args.args
        self.assertEqual(("change_password", "dead-letter-operator"), (command, user))
        definitions = rollout.ROOT / "deploy" / "compose" / "rabbitmq" / "definitions.json"
        users = {each["name"]: each["tags"] for each in json.loads(definitions.read_text(encoding="utf-8"))["users"]}
        self.assertIn("management", users[user])

    def test_a_read_that_fails_is_no_growth_and_does_not_end_the_wait(self):
        self.drain([7, None, None, 10])
        with self.assertRaisesRegex(ClusterError, "7 of 10 orders recorded.+payments-events: 0 ready.+no login"):
            self.drain([7, None])

    def test_a_count_that_grows_too_slowly_still_ends(self):
        with self.assertRaisesRegex(ClusterError, "still growing"):
            self.drain([0] * 2 + [1] * 2 + [2] * 2 + [3] * 2 + [4] * 2 + [5] * 2 + [6] * 2 + [7] * 20, seconds=90)

    def test_the_queue_read_is_the_one_the_service_takes_orders_from(self):
        source = (rollout.ROOT / "src/Services/Payments/Payments.Infrastructure/Messaging/DependencyInjection.cs")
        self.assertIn(f'EventsQueue = "{rollout.EVENTS_QUEUE}"', source.read_text(encoding="utf-8"))

    def test_an_order_is_one_message_the_service_can_tell_from_any_other(self):
        sent = traffic.order_placed("an-order", "a-customer")
        envelope = json.loads(sent["payload"])
        self.assertEqual(["urn:message:Common.Contracts.Ordering.V2:OrderPlaced"], envelope["messageType"])
        self.assertEqual("an-order", sent["properties"]["message_id"])
        self.assertEqual("an-order", envelope["messageId"])
        self.assertEqual(
            ("an-order", "a-customer"),
            (envelope["message"]["orderId"], envelope["message"]["customerId"]))

    def test_the_order_carries_every_member_its_contract_requires(self):
        contract = (rollout.ROOT / "src/BuildingBlocks/Common.Contracts/Ordering/V2/OrderPlaced.cs").read_text(
            encoding="utf-8")
        required = re.findall(r"public required \S+ (\w+) ", contract)
        self.assertGreaterEqual(len(required), 8)
        message = json.loads(traffic.order_placed("o", "c")["payload"])["message"]
        self.assertEqual(set(), {name[0].lower() + name[1:] for name in required} - set(message))

    def test_a_request_that_was_not_answered_is_what_it_said(self):
        with mock.patch.object(traffic, "kubectl", return_value="ok\n12:00:00 wget: refused\nok\nno token: x\n"):
            self.assertEqual((2, ["12:00:00 wget: refused", "no token: x"]), traffic.answers())


class Telemetry(unittest.TestCase):
    def test_the_hosts_errors_reach_the_collectors_own_log(self):
        text = (rollout.HERE / "telemetry.yaml").read_text(encoding="utf-8")
        logs = re.search(r"(?m)^ +logs: \{ (processors: .+) \}$", text)[1]
        self.assertIn("filter/errors", logs)
        self.assertIn("exporters: [ debug ]", logs)

    def test_no_image_is_pulled_by_the_node(self):
        text = (rollout.HERE / "telemetry.yaml").read_text(encoding="utf-8")
        self.assertEqual(len(re.findall(r"(?m)^ +image: ", text)), text.count("imagePullPolicy: Never"))


if __name__ == "__main__":
    unittest.main()
