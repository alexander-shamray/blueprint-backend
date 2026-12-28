"""The report's suite, over transcripts written to a temporary directory.

    cd tools/token-usage && py -3.14 -m unittest
"""

import contextlib
import importlib.util
import io
import json
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest import mock

import token_usage
from token_usage import MAIN, NO_COMMAND, SUBAGENT, Addressed, Grepped, Piped, Report

RUNNER = importlib.util.spec_from_file_location(
    "quality_sets",
    Path(__file__).resolve().parents[1] / "quality-sets" / "quality_sets.py")
quality_sets = importlib.util.module_from_spec(RUNNER)
RUNNER.loader.exec_module(quality_sets)


def usage(read=0, write_5m=0, write_1h=0, output=0, fresh=0):
    return {
        "input_tokens": fresh,
        "cache_read_input_tokens": read,
        "output_tokens": output,
        "cache_creation_input_tokens": write_5m + write_1h,
        "cache_creation": {"ephemeral_5m_input_tokens": write_5m, "ephemeral_1h_input_tokens": write_1h},
    }


def reply(message_id, at="2026-10-07T10:00:00.000Z", model=None, **tokens):
    message = {"id": message_id, "usage": usage(**tokens)}
    if model:
        message["model"] = model
    return {"type": "assistant", "timestamp": at, "message": message}


def prompt(text, at="2026-10-07T09:00:00.000Z"):
    return {"type": "user", "timestamp": at, "origin": {"kind": "human"}, "message": {"content": text}}


def ship(at="2026-10-07T09:00:00.000Z"):
    return prompt("<command-message>ship</command-message>\n<command-name>/ship</command-name>", at)


def tool_result(at="2026-10-07T09:30:00.000Z", **result):
    return {
        "type": "user",
        "timestamp": at,
        "toolUseResult": result,
        "message": {"content": [{"type": "tool_result", "tool_use_id": "t1", "content": "done"}]}}


class Transcripts:
    def __init__(self, root: Path):
        self.root = root

    def write(self, relative, entries, extra_lines=()):
        path = self.root / relative
        path.parent.mkdir(parents=True, exist_ok=True)
        lines = [json.dumps(e) for e in entries] + list(extra_lines)
        path.write_text("\n".join(lines) + "\n", encoding="utf-8")
        return path


class ReportTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.addCleanup(self.directory.cleanup)
        self.root = Path(self.directory.name)
        self.files = Transcripts(self.root)

    def rows(self, since=None):
        report = Report(since)
        report.read_project(self.root)
        return {(r["command"], r["agent"]): r for r in report.rows()}, report

    def test_each_row_splits_by_the_model_that_answered(self):
        self.files.write(
            "s.jsonl",
            [
                ship(),
                reply("m1", model="opus", read=100),
                reply("m2", model="opus", read=50),
                reply("m3", model="sonnet", read=200),
                reply("m4", read=10)])
        report = Report()
        report.read_project(self.root)
        split = {(r["agent"], r["model"]): r for r in report.rows(by_model=True)}
        self.assertEqual(split[MAIN, "opus"]["calls"], 2)
        self.assertEqual(split[MAIN, "opus"]["cache_read"], 150)
        self.assertEqual(split[MAIN, "sonnet"]["cache_read"], 200)
        self.assertEqual(split[MAIN, token_usage.UNKNOWN_MODEL]["calls"], 1)
        self.assertEqual(split["", ""]["calls"], 4)
        plain = {r["agent"]: r for r in report.rows()}
        self.assertEqual(plain[MAIN]["calls"], 4)
        self.assertNotIn("model", plain[MAIN])

    def test_a_subagent_on_another_model_is_its_own_row(self):
        self.files.write("s.jsonl", [ship(), reply("m1", model="opus", read=100)])
        self.files.write("s/subagents/agent-a1.jsonl", [reply("a1", model="haiku", read=40)])
        (self.root / "s/subagents/agent-a1.meta.json").write_text('{"agentType": "Explore"}')
        report = Report()
        report.read_project(self.root)
        split = {(r["agent"], r["model"]): r["calls"] for r in report.rows(by_model=True)}
        self.assertEqual(split["Explore", "haiku"], 1)
        self.assertEqual(split[MAIN, "opus"], 1)

    def test_a_response_written_once_per_block_is_counted_once(self):
        self.files.write("s.jsonl", [ship(), reply("m1", read=100), reply("m1", read=100), reply("m2", read=50)])
        rows, _ = self.rows()
        self.assertEqual(rows["/ship", "main"]["calls"], 2)
        self.assertEqual(rows["/ship", "main"]["cache_read"], 150)

    def test_a_responses_output_is_the_largest_count_its_lines_carry_not_the_first_lines_snapshot(self):
        # One response's lines carry output counts of 16, 16 and 309; the input and cache counts repeat.
        self.files.write(
            "s.jsonl",
            [
                ship(),
                reply("m1", read=100, output=16, model="opus"),
                reply("m1", read=100, output=16, model="opus"),
                reply("m1", read=100, output=309, model="opus"),
                reply("m2", read=50, output=7, model="opus"),
                reply("m2", read=50, output=5, model="opus"),
            ])
        report = Report()
        report.read_project(self.root)
        rows = {(r["command"], r["agent"]): r for r in report.rows()}
        self.assertEqual(rows["/ship", "main"]["output"], 309 + 7)
        self.assertEqual(rows["/ship", "main"]["calls"], 2)
        self.assertEqual(rows["/ship", "main"]["cache_read"], 150)
        by_model = {r["model"]: r for r in report.rows(by_model=True) if r["command"] == "/ship"}
        self.assertEqual(by_model["opus"]["output"], 309 + 7)
        self.assertEqual(report.rows()[-1]["output"], 309 + 7)

    def test_usage_before_any_prompt_and_after_a_plain_prompt_has_no_command(self):
        self.files.write(
            "s.jsonl",
            [
                reply("m0", read=1),
                ship(),
                reply("m1", read=2),
                prompt("thanks", "2026-10-07T11:00:00.000Z"),
                reply("m2", read=4)])
        rows, _ = self.rows()
        self.assertEqual(rows[NO_COMMAND, "main"]["cache_read"], 5)
        self.assertEqual(rows["/ship", "main"]["cache_read"], 2)

    def test_text_the_harness_writes_as_a_user_entry_does_not_end_the_command(self):
        injected = [
            {
                "type": "user",
                "isCompactSummary": True,
                "timestamp": "2026-10-07T09:10:00.000Z",
                "message": {"content": "This session is being continued from a previous conversation..."}},
            prompt("<bash-input>git status</bash-input>", "2026-10-07T09:11:00.000Z"),
            prompt("<bash-stdout>On branch main</bash-stdout><bash-stderr></bash-stderr>", "2026-10-07T09:12:00.000Z"),
            prompt("<local-command-stdout>Compacted</local-command-stdout>", "2026-10-07T09:13:00.000Z"),
            {
                "type": "user",
                "timestamp": "2026-10-07T09:13:30.000Z",
                "message": {"content": [{"type": "text", "text": "[Request interrupted by user]"}]}},
        ]
        for entry in injected:
            entry.pop("origin", None)
        self.files.write("s.jsonl", [ship(), *injected, reply("m1", at="2026-10-07T09:14:00.000Z", read=7)])
        rows, _ = self.rows()
        self.assertEqual(rows["/ship", "main"]["cache_read"], 7)
        self.assertNotIn((NO_COMMAND, "main"), rows)

    def test_a_wake_keeps_the_command_and_its_work_is_counted_beside_it(self):
        def wake(at):
            return {
                "type": "user",
                "timestamp": at,
                "origin": {"kind": "task-notification"},
                "message": {"content": "<task-notification>pending</task-notification>"}}
        self.files.write(
            "s.jsonl",
            [
                ship(),
                reply("m1", read=10),
                wake("2026-10-07T11:00:00.000Z"),
                reply("m2", at="2026-10-07T11:01:00.000Z", read=20),
                wake("2026-10-07T12:00:00.000Z"),
                reply("m3", at="2026-10-07T12:01:00.000Z", read=40),
                prompt("thanks", "2026-10-07T13:00:00.000Z"),
                reply("m4", at="2026-10-07T13:01:00.000Z", read=80)])
        self.files.write("s/subagents/agent-w.jsonl", [reply("x1", at="2026-10-07T11:30:00.000Z", read=160)])
        rows, _ = self.rows()
        ship_main = rows["/ship", "main"]
        self.assertEqual((ship_main["cache_read"], ship_main["contexts"], ship_main["woken_equivalent"]), (70, 1, 6))
        self.assertEqual(rows["/ship", "subagent"]["woken_equivalent"], 16)
        plain = rows[NO_COMMAND, "main"]
        self.assertEqual((plain["cache_read"], plain["woken_equivalent"]), (80, 0))
        self.assertEqual(rows["TOTAL", ""]["woken_equivalent"], 22)

    def test_a_wakes_cache_writes_are_priced_by_their_ttl_apart_from_its_reads(self):
        wake = {
            "type": "user",
            "timestamp": "2026-10-07T11:00:00.000Z",
            "origin": {"kind": "task-notification"},
            "message": {"content": "<task-notification>pending</task-notification>"}}
        self.files.write(
            "s.jsonl",
            [
                ship(),
                reply("m1", write_5m=1000),
                wake,
                reply("m2", at="2026-10-07T11:01:00.000Z", write_5m=40, write_1h=10, read=100),
                reply("m3", at="2026-10-07T11:02:00.000Z", read=100)])
        rows, _ = self.rows()
        ship_main = rows["/ship", "main"]
        self.assertEqual((ship_main["woken_write"], ship_main["woken_equivalent"]), (70, 90))
        self.assertEqual(rows["TOTAL", ""]["woken_write"], 70)

    def test_a_harness_command_typed_mid_run_leaves_the_run_its_command(self):
        compact = prompt("<command-name>/compact</command-name>", "2026-10-07T10:00:00.000Z")
        reload = prompt("<command-name>/reload-plugins</command-name>", "2026-10-07T10:30:00.000Z")
        self.files.write(
            "s.jsonl",
            [
                ship(),
                reply("m1", read=1),
                compact,
                reply("m2", at="2026-10-07T10:01:00.000Z", read=2),
                reload,
                reply("m3", at="2026-10-07T10:31:00.000Z", read=4)])
        rows, _ = self.rows()
        self.assertEqual((rows["/ship", "main"]["cache_read"], rows["/ship", "main"]["contexts"]), (7, 1))
        self.assertEqual(set(rows), {("/ship", "main"), ("TOTAL", "")})

    def test_a_tool_result_does_not_end_the_command(self):
        self.files.write("s.jsonl", [ship(), tool_result(), reply("m1", read=7)])
        rows, _ = self.rows()
        self.assertEqual(rows["/ship", "main"]["cache_read"], 7)

    def test_each_prompt_is_one_context(self):
        self.files.write(
            "s.jsonl",
            [ship(), reply("m1"), ship("2026-10-07T12:00:00.000Z"), reply("m2", at="2026-10-07T12:01:00.000Z")])
        rows, _ = self.rows()
        self.assertEqual(rows["/ship", "main"]["contexts"], 2)

    def test_a_subagent_takes_its_type_from_its_meta_file_and_its_command_from_its_start(self):
        self.files.write("s.jsonl", [ship(), reply("m1"), prompt("other", "2026-10-07T13:00:00.000Z")])
        self.files.write(
            "s/subagents/agent-a1.jsonl",
            [
                {
                    "type": "user",
                    "isSidechain": True,
                    "timestamp": "2026-10-07T09:10:00.000Z",
                    "message": {"content": "task"}},
                reply("x1", at="2026-10-07T09:11:00.000Z", read=30, write_5m=10)])
        (self.root / "s/subagents/agent-a1.meta.json").write_text('{"agentType": "bug-auditor"}')
        rows, _ = self.rows()
        self.assertEqual(rows["/ship", "bug-auditor"]["cache_read"], 30)
        self.assertEqual(rows["/ship", "bug-auditor"]["cache_write"], 10)

    def test_a_subagent_without_a_meta_file_takes_its_type_from_the_parents_tool_result(self):
        self.files.write("s.jsonl", [ship(), tool_result(agentId="a2", agentType="Explore")])
        self.files.write("s/subagents/agent-a2.jsonl", [reply("x2", at="2026-10-07T09:20:00.000Z", read=3)])
        self.files.write("s/subagents/agent-a3.jsonl", [reply("x3", at="2026-10-07T09:20:00.000Z", read=5)])
        rows, _ = self.rows()
        self.assertEqual(rows["/ship", "Explore"]["cache_read"], 3)
        self.assertEqual(rows["/ship", "subagent"]["cache_read"], 5)

    def test_a_sidechain_inside_the_main_transcript_is_a_subagent(self):
        self.files.write("s.jsonl", [ship(), {**reply("x4", read=9), "isSidechain": True, "agentId": "a4"}])
        rows, _ = self.rows()
        self.assertEqual(rows["/ship", "subagent"]["cache_read"], 9)

    def test_a_skill_loaded_without_a_typed_command_names_the_work_after_it(self):
        loads = {
            "type": "assistant",
            "timestamp": "2026-10-07T09:05:00.000Z",
            "message": {
                "id": "m1",
                "usage": usage(read=1),
                "content": [{"type": "tool_use", "name": "Skill", "input": {"skill": "bug-sweep"}}]}}
        self.files.write("s.jsonl", [prompt("sweep the tree"), loads, reply("m2", read=2)])
        self.files.write("s/subagents/agent-a5.jsonl", [reply("x5", at="2026-10-07T09:06:00.000Z", read=4)])
        rows, _ = self.rows()
        self.assertEqual(rows["skill:bug-sweep", "main"]["cache_read"], 3)
        self.assertEqual(rows["skill:bug-sweep", "subagent"]["cache_read"], 4)

    def test_a_later_skill_relabels_a_run_a_skill_labelled(self):
        def loads(message_id, at, skill):
            return {
                "type": "assistant",
                "timestamp": at,
                "message": {
                    "id": message_id,
                    "usage": usage(read=1),
                    "content": [{"type": "tool_use", "name": "Skill", "input": {"skill": skill}}]}}
        self.files.write(
            "s.jsonl",
            [
                prompt("plan it"),
                loads("m1", "2026-10-07T09:05:00.000Z", "superpowers:writing-plans"),
                loads("m2", "2026-10-07T10:00:00.000Z", "superpowers:executing-plans"),
                reply("m3", at="2026-10-07T10:01:00.000Z", read=2)])
        rows, _ = self.rows()
        self.assertEqual(rows["skill:superpowers:writing-plans", "main"]["cache_read"], 1)
        self.assertEqual(rows["skill:superpowers:executing-plans", "main"]["cache_read"], 3)

    def test_a_repository_command_loaded_as_a_skill_keeps_the_commands_it_loads(self):
        def loads(message_id, at, skill):
            return {
                "type": "assistant",
                "timestamp": at,
                "message": {
                    "id": message_id,
                    "usage": usage(read=1),
                    "content": [{"type": "tool_use", "name": "Skill", "input": {"skill": skill}}]}}
        self.files.write(
            "s.jsonl",
            [
                prompt("ship it"),
                loads("m1", "2026-10-07T09:05:00.000Z", "ship"),
                loads("m2", "2026-10-07T10:00:00.000Z", "branch"),
                reply("m3", at="2026-10-07T10:01:00.000Z", read=2)])
        rows, _ = self.rows()
        self.assertEqual(rows["skill:ship", "main"]["cache_read"], 4)
        self.assertNotIn(("skill:branch", "main"), rows)

    def test_a_typed_plugin_command_keeps_the_skills_it_loads(self):
        loads = {
            "type": "assistant",
            "timestamp": "2026-10-07T09:05:00.000Z",
            "message": {
                "id": "m1",
                "usage": usage(read=1),
                "content": [{"type": "tool_use", "name": "Skill", "input": {"skill": "superpowers:writing-plans"}}]}}
        typed = prompt("<command-name>/superpowers:brainstorm</command-name>")
        self.files.write("s.jsonl", [typed, loads, reply("m2", at="2026-10-07T09:06:00.000Z", read=2)])
        rows, _ = self.rows()
        self.assertEqual(rows["/superpowers:brainstorm", "main"]["cache_read"], 3)

    def test_a_skill_loaded_by_a_typed_command_stays_that_command(self):
        loads = {
            "type": "assistant",
            "message": {
                "id": "m1",
                "usage": usage(read=1),
                "content": [{"type": "tool_use", "name": "Skill", "input": {"skill": "branch"}}]}}
        self.files.write("s.jsonl", [ship(), loads, reply("m2", read=2)])
        rows, _ = self.rows()
        self.assertEqual(rows["/ship", "main"]["cache_read"], 3)

    def test_a_session_started_as_an_agent_is_that_agent_under_the_command_it_was_read_as(self):
        setting = {"type": "agent-setting", "agentSetting": "security-auditor"}
        run = [
            setting,
            {**prompt("Root path: /t/secsweep-a1b2c3."), "cwd": "/t/secsweep-a1b2c3"},
            reply("m1", read=7),
            ship("2026-10-07T09:30:00.000Z"),
            reply("m2", read=3)]
        self.files.write("s.jsonl", run)
        report = Report()
        report.read_project(self.root, "quality-sets:sweep")
        rows = {(r["command"], r["agent"]): r["cache_read"] for r in report.rows()}
        self.assertEqual(rows[("quality-sets:sweep", "security-auditor")], 7)
        self.assertEqual(rows[("/ship", "security-auditor")], 3)
        self.assertEqual(report.trees, {"/t/secsweep-a1b2c3"})
        plain = Report()
        plain.read_project(self.root)
        self.assertIn((NO_COMMAND, "security-auditor"), {(r["command"], r["agent"]) for r in plain.rows()})
        self.assertEqual(plain.trees, set())

    def test_the_span_is_the_first_and_last_day_counted(self):
        self.files.write(
            "s.jsonl",
            [ship(), reply("m1", at="2026-09-01T00:00:00.000Z"), reply("m2", at="2026-10-02T00:00:00.000Z")])
        _, report = self.rows()
        self.assertEqual(report.span, ["2026-09-01", "2026-10-02"])

    def test_session_reads_only_the_session_named_with_its_subagents(self):
        self.files.write("aaa1.jsonl", [ship(), reply("m1", read=1)])
        self.files.write("aaa1/subagents/agent-x.jsonl", [reply("x1", at="2026-10-07T09:20:00.000Z", read=2)])
        self.files.write("bbb2.jsonl", [ship(), reply("m2", read=4)])
        report = Report(session="aaa")
        report.read_project(self.root)
        total = report.rows()[-1]
        self.assertEqual((total["cache_read"], total["calls"]), (3, 2))

    def test_since_drops_earlier_responses(self):
        self.files.write(
            "s.jsonl",
            [
                ship(),
                reply("m1", at="2026-10-01T00:00:00.000Z", read=1),
                reply("m2", at="2026-10-07T00:00:00.000Z", read=2)])
        rows, _ = self.rows(since="2026-10-05")
        self.assertEqual(rows["/ship", "main"]["cache_read"], 2)

    def test_an_unreadable_line_is_skipped_and_counted(self):
        self.files.write("s.jsonl", [ship(), reply("m1", read=1)], extra_lines=["{not json"])
        rows, report = self.rows()
        self.assertEqual(report.skipped, 1)
        self.assertEqual(rows["TOTAL", ""]["cache_read"], 1)

    def test_the_input_equivalent_prices_writes_and_reads_against_fresh_input(self):
        self.files.write("s.jsonl", [ship(), reply("m1", fresh=10, write_5m=100, write_1h=100, read=1000)])
        rows, _ = self.rows()
        self.assertEqual(rows["/ship", "main"]["input_equivalent"], 10 + 125 + 200 + 100)

    def test_the_mean_context_is_what_a_call_sent_counting_fresh_input_writes_and_reads(self):
        self.files.write(
            "s.jsonl",
            [
                ship(),
                reply("m1", fresh=10, write_5m=20, write_1h=30, read=140),
                reply("m2", read=400),
                reply("m3", read=0)])
        rows, _ = self.rows()
        self.assertEqual(rows["/ship", "main"]["mean_context"], (10 + 20 + 30 + 140 + 400) // 3)
        self.assertEqual(rows["TOTAL", ""]["mean_context"], 200)

    def test_the_total_sums_every_group(self):
        self.files.write("s.jsonl", [reply("m0", read=1, output=2), ship(), reply("m1", read=4, output=8)])
        rows, _ = self.rows()
        self.assertEqual((rows["TOTAL", ""]["cache_read"], rows["TOTAL", ""]["output"]), (5, 10))


    def test_each_subagent_is_a_spawn_with_its_task_and_its_own_cost(self):
        self.files.write("s.jsonl", [ship(), reply("m1", read=1)])
        self.files.write(
            "s/subagents/agent-a6.jsonl",
            [reply("x6", at="2026-10-07T09:20:00.000Z", read=10), reply("x7", at="2026-10-07T09:21:00.000Z", read=20)])
        (self.root / "s/subagents/agent-a6.meta.json").write_text(
            '{"agentType": "general-purpose", "description": "Review the diff"}')
        _, report = self.rows()
        spawn, = report.spawns
        self.assertEqual(
            (spawn["command"], spawn["agent"], spawn["description"]),
            ("/ship", "general-purpose", "Review the diff"))
        self.assertEqual((spawn["calls"], spawn["cache_read"], spawn["started"]), (2, 30, "2026-10-07"))

    def test_a_spawns_output_is_the_largest_count_each_response_carries(self):
        self.files.write("s.jsonl", [ship(), reply("m1", read=1)])
        self.files.write(
            "s/subagents/agent-a6.jsonl",
            [
                reply("x6", at="2026-10-07T09:20:00.000Z", read=10, output=16),
                reply("x6", at="2026-10-07T09:20:01.000Z", read=10, output=309),
                reply("x7", at="2026-10-07T09:21:00.000Z", read=20, output=4)])
        (self.root / "s/subagents/agent-a6.meta.json").write_text('{"agentType": "general-purpose"}')
        _, report = self.rows()
        spawn, = report.spawns
        self.assertEqual((spawn["calls"], spawn["cache_read"], spawn["output"]), (2, 30, 309 + 4))


    def test_tool_results_are_counted_per_command_and_tool_in_the_main_session(self):
        calls = {
            "type": "assistant",
            "timestamp": "2026-10-07T09:05:00.000Z",
            "message": {
                "id": "m1",
                "usage": usage(read=1),
                "content": [
                    {"type": "tool_use", "id": "t1", "name": "Bash", "input": {}},
                    {"type": "tool_use", "id": "t2", "name": "Read", "input": {}}]}}
        results = {
            "type": "user",
            "timestamp": "2026-10-07T09:06:00.000Z",
            "message": {"content": [
                {"type": "tool_result", "tool_use_id": "t1", "content": "x" * 40},
                {"type": "tool_result", "tool_use_id": "t2", "content": [{"type": "text", "text": "y" * 8}]}]}}
        sidechain = {**results, "isSidechain": True}
        self.files.write("s.jsonl", [ship(), calls, results, sidechain])
        _, report = self.rows()
        self.assertEqual(report.results, {("/ship", "Bash"): [1, 40], ("/ship", "Read"): [1, 8]})

    def test_a_request_blob_replaying_results_is_not_counted_again(self):
        calls = {
            "type": "assistant",
            "timestamp": "2026-10-07T09:05:00.000Z",
            "message": {
                "id": "m1",
                "usage": usage(read=1),
                "content": [
                    {"type": "tool_use", "id": "t1", "name": "Bash", "input": {}}]}}
        results = {
            "type": "user",
            "timestamp": "2026-10-07T09:06:00.000Z",
            "message": {"content": [
                {"type": "tool_result", "tool_use_id": "t1", "content": "x" * 40}]}}
        replayed = calls["message"]["content"] + results["message"]["content"]
        blob = {"type": "api-request-blob", "message": {"content": replayed}}
        self.files.write("s.jsonl", [ship(), calls, results, blob])
        _, report = self.rows(since="2026-10-07")
        self.assertEqual(report.results, {("/ship", "Bash"): [1, 40]})


def call(tool, at="2026-10-07T09:10:00.000Z", cwd="/r/repo", call_id=None, **given):
    return {
        "type": "assistant",
        "timestamp": at,
        "cwd": cwd,
        "message": {
            "id": call_id or tool + json.dumps(given),
            "content": [
                {"type": "tool_use", "id": call_id or tool + json.dumps(given), "name": tool, "input": given}]}}


class DocsTests(unittest.TestCase):
    def test_read_and_the_shell_printers_are_reads_and_grep_is_not(self):
        def read(tool, given):
            return [path for path, _ in token_usage.markdown_read(tool, given)]
        self.assertEqual(read("Read", {"file_path": "/r/repo/docs/a.md"}), ["/r/repo/docs/a.md"])
        self.assertEqual(read("Read", {"file_path": "/r/repo/src/A.cs"}), [])
        self.assertEqual(
            read("Bash", {"command": "cd x && sed -n 1,5p docs/a.md | head -3; cat 'docs/b.md'"}),
            ["x/docs/a.md", "x/docs/b.md"])
        self.assertEqual(read("Bash", {"command": "grep -n x docs/a.md"}), [])
        self.assertEqual(read("PowerShell", {"command": "Get-Content docs\\c.md"}), ["docs\\c.md"])
        self.assertEqual(read("Grep", {"path": "docs/a.md"}), [])
        self.assertEqual(read("Bash", {"command": "sed -i 's/a/b/' docs/a.md; sed --in-place s/a/b/ docs/a.md"}), [])
        self.assertEqual(read("Bash", {"command": "sed -ni p docs/a.md; sed --in-place=.bak p docs/a.md"}), [])
        self.assertEqual(read("Bash", {"command": "sed -n 1p docs/a.md"}), ["docs/a.md"])
        self.assertEqual(read("Bash", {"command": "cat docs/a.md > docs/b.md; cat > docs/c.md <<EOF"}), ["docs/a.md"])

    def test_a_read_after_cd_is_a_path_under_that_directory(self):
        def read(command):
            return [path for path, _ in token_usage.markdown_read("Bash", {"command": command})]
        self.assertEqual(read("cat a.md; cd x && cd 'y z' && cat a.md /r/b.md"), ["a.md", "x/y z/a.md", "/r/b.md"])
        self.assertEqual(read("cd /c/r/repo && cat a.md"), ["C:/r/repo/a.md"])
        self.assertEqual(read("cd x 2>/dev/null && cat a.md"), ["x/a.md"])
        # Where the shell went is unknown, so a relative path after it names no file; an absolute cd names one again.
        for elsewhere in ("cd", "cd -", "cd ~/r", 'cd "$ROOT"', "cd $(pwd)", "cd `pwd`"):
            with self.subTest(elsewhere):
                self.assertEqual(read(f"{elsewhere}; cat a.md /r/b.md; cd /r && cat c.md"), ["/r/b.md", "/r/c.md"])
        self.assertEqual(read("cd x | cat; cat a.md"), ["a.md"])

    def test_each_read_carries_the_span_it_printed(self):
        read = token_usage.markdown_read
        self.assertEqual(read("Read", {"file_path": "a.md"}), [("a.md", (1, 2000))])
        self.assertEqual(read("Read", {"file_path": "a.md", "offset": None, "limit": None}), [("a.md", (1, 2000))])
        self.assertEqual(read("Read", {"file_path": "a.md", "offset": 120}), [("a.md", (120, 2119))])
        self.assertEqual(read("Read", {"file_path": "a.md", "offset": 120, "limit": 40}), [("a.md", (120, 159))])
        self.assertEqual(
            read("Bash", {"command": "head -40 a.md; tail b.md; cat c.md; less d.md; head -n 7 e.md"}),
            [("a.md", (1, 40)), ("b.md", (-10, None)), ("c.md", (1, None)), ("d.md", (1, None)), ("e.md", (1, 7))])
        self.assertEqual(
            read("Bash", {"command": "tail -n +30 a.md; tail --lines=5 b.md"}),
            [("a.md", (30, None)), ("b.md", (-5, None))])
        self.assertEqual(
            read("Bash", {"command": "sed -n '1,5p' a.md; sed --quiet 2p b.md; sed s/x/y/ c.md"}),
            [("a.md", (1, 5)), ("b.md", (2, 2)), ("c.md", (1, None))])
        self.assertEqual(
            read("Bash", {"command": "sed -n '9,$p' a.md; sed -n '/^## 9/,/^## 10/p' b.md; sed 20q c.md"}),
            [("a.md", (9, None)), ("b.md", Addressed("^## 9", "^## 10")), ("c.md", (1, 20))])
        patterns = "sed -n '/^## /p' a.md; sed -nE '4,/^(x|y)$/p' b.md; sed -n '$p' c.md"
        self.assertEqual(
            read("Bash", {"command": patterns}),
            [
                ("a.md", Addressed("^## ", None, single=True)),
                ("b.md", Addressed(4, "^(x|y)$", extended=True)),
                ("c.md", (-1, None))])
        self.assertEqual(
            read("Bash", {"command": "sed -n '/a/,$p' a.md; sed -n '/a/Ip' b.md"}),
            [("a.md", Addressed("a", None)), ("b.md", None)])
        self.assertEqual(
            read("Bash", {"command": "sed -n '/x;y/p' a.md | grep -n 'p|q'"}),
            [("a.md", Grepped(Addressed("x;y", None, single=True), True))])
        self.assertEqual(read("Bash", {"command": "cat \"b|c.md\""}), [("b|c.md", (1, None))])
        self.assertEqual(
            read("PowerShell", {"command": "Get-Content a.md -TotalCount 9; gc b.md -Tail 3; gc c.md"}),
            [("a.md", (1, 9)), ("b.md", (-3, None)), ("c.md", (1, None))])

    def test_a_pipe_narrows_what_its_first_stage_read(self):
        read = token_usage.markdown_read
        self.assertEqual(
            read("Bash", {"command": "cat a.md | head -40; cat b.md | sort; cat c.md | tail -5"}),
            [("a.md", (1, 40)), ("b.md", None), ("c.md", (-5, None))])
        self.assertEqual(read("Bash", {"command": "cat b.md | grep -n x"}), [("b.md", Grepped((1, None), True))])
        self.assertEqual(
            read("Bash", {"command": "sed -n 5,9p a.md | grep -A2 x | head -3"}),
            [("a.md", Grepped((5, 9), False))])
        self.assertEqual(
            read("Bash", {"command": "sed -n '/^## 2/,/^## 3/p' a.md | grep --line-number x"}),
            [("a.md", Grepped(Addressed("^## 2", "^## 3"), True))])
        self.assertEqual(read("Bash", {"command": "cat a.md | grep -n x; grep -n y b.md"}), [("a.md", None)])
        self.assertEqual(read("Bash", {"command": "cat a.md | grep -n x && cat src/X.cs"}), [("a.md", None)])
        quiet = "cd docs && set -e && set -euo pipefail && set +u && export A=1 B=2 && cat a.md | grep -n x"
        self.assertEqual(read("Bash", {"command": quiet}), [("docs/a.md", Grepped((1, None), True))])
        for noisy in ("set", "export", "export -p", "set -o", "set -x", "set +o", "set -eo"):
            self.assertEqual(read("Bash", {"command": noisy + "; cat a.md | grep -n x"}), [("a.md", None)])
        # Where these two left the shell is unknown, so only an absolute path after them names a file.
        for noisy in ("cd -", "cd a b"):
            self.assertEqual(read("Bash", {"command": noisy + "; cat a.md /r/a.md | grep -n x"}), [("/r/a.md", None)])
        piped = "sed -n '/a/,/b/p' a.md | head -3; head -40 b.md | sed -n '/x/p'; tail -50 c.md | head -10"
        self.assertEqual(
            read("Bash", {"command": piped}),
            [
                ("a.md", Piped(Addressed("a", "b"), (1, 3))),
                ("b.md", Piped((1, 40), Addressed("x", None, single=True))),
                ("c.md", Piped((-50, None), (1, 10)))])
        piped = "sed -n 100,300p a.md | head -50; sed -n 100,300p b.md | sed -n 5,9p"
        self.assertEqual(read("Bash", {"command": piped}), [("a.md", (100, 149)), ("b.md", (104, 108))])
        self.assertEqual(
            read("PowerShell", {"command": "Get-Content a.md | Select-Object -Skip 10 -First 5"}),
            [("a.md", (11, 15))])
        self.assertEqual(
            read("PowerShell", {"command": "gc a.md | Select-Object -Last 4; gc b.md | Select -Skip 8"}),
            [("a.md", (-4, None)), ("b.md", (9, None))])
        self.assertEqual(read("Bash", {"command": "cat a.md || head -3 b.md"}), [("a.md", (1, None)), ("b.md", (1, 3))])

    def test_a_sed_address_covers_the_lines_sed_prints(self):
        lines = ["# T", "## 9.8", "a", "b", "## 9.9", "c", "## 9.8", "d", "(x)"]
        cover = token_usage.span_lines
        self.assertEqual(cover(Addressed("^## 9.8", "^## 9.9"), lines), {2, 3, 4, 5, 7, 8, 9})
        self.assertEqual(cover(Addressed("^## ", None, single=True), lines), {2, 5, 7})
        self.assertEqual(cover(Addressed("^## 9.9", 3), lines), {5})
        self.assertEqual(cover(Addressed(3, "^## "), lines), {3, 4, 5})
        self.assertEqual(cover(Addressed("^c", None), lines), {6, 7, 8, 9})
        self.assertEqual(cover(Addressed("^\\(a\\|b\\)$", None, single=True), lines), {3, 4})
        self.assertEqual(cover(Addressed("^(a|b)$", None, single=True, extended=True), lines), {3, 4})
        self.assertEqual(cover(Addressed("^(x)$", None, single=True), lines), {9})
        self.assertEqual(cover(Addressed("[", None, single=True), lines), set())
        self.assertEqual(cover(Addressed("^zzz", "^## "), lines), set())
        self.assertEqual(cover(Piped(Addressed("^## 9.8", "^## 9.9"), (1, 3)), lines), {2, 3, 4})
        self.assertEqual(cover(Piped((1, 4), Addressed("^## ", None, single=True)), lines), {2})
        self.assertEqual(cover(Piped((-3, None), (1, 2)), lines), {7, 8})

    def test_a_grep_after_a_read_covers_the_lines_its_result_printed(self):
        lines = ["a", "x1", "b", "x2", "c", "x1"]
        cover = token_usage.span_lines
        self.assertEqual(cover(Grepped((1, None), True, "2:x1\n3-b\n--\n6:x1"), lines), {2, 3, 6})
        self.assertEqual(cover(Grepped((3, 6), True, "2:x2\n9:gone"), lines), {4})
        self.assertEqual(cover(Grepped((3, 6), False, "x2\nx1"), lines), {4, 6})
        self.assertEqual(cover(Grepped((1, None), True, None), lines), set())
        self.assertEqual(cover(Grepped((1, None), True, "Exit code 1\n"), lines), set())
        blanks = ["a", "", "x1", "", "b", "", "---", "c", "---"]
        self.assertEqual(cover(Grepped((1, None), False, "x1\n\nb\n--\n---"), blanks), {3, 4, 5, 7})

    def test_a_grep_takes_its_calls_result_unless_the_call_made_another_open(self):
        with tempfile.TemporaryDirectory() as directory:
            files = Transcripts(Path(directory))
            def result(call_id, text):
                return {
                    "type": "user",
                    "timestamp": "2026-10-07T09:10:01.000Z",
                    "message": {"content": [
                        {"type": "tool_result", "tool_use_id": call_id, "content": text}]}}
            files.write(
                "s.jsonl",
                [
                    ship(),
                    call("Bash", call_id="c1", command="cat docs/a.md | grep -n x"),
                    result("c1", "4:x"),
                    call("Bash", call_id="c2", command="cat docs/a.md docs/b.md | grep x"),
                    result("c2", "x"),
                    call("Bash", call_id="c3", command="cat docs/c.md"),
                    result("c3", "whole"),
                    call("Bash", call_id="c4", command="cat docs/d.md | grep -n x; cat docs/e.md"),
                    result("c4", "1:x\n1:e")])
            report = Report()
            report.read_project(Path(directory))
        self.assertEqual(
            report.kept_opens(),
            [
                ("/r/repo/docs/a.md", "s", Grepped((1, None), True, "4:x")),
                ("/r/repo/docs/a.md", "s", None),
                ("/r/repo/docs/b.md", "s", None),
                ("/r/repo/docs/c.md", "s", (1, None)),
                ("/r/repo/docs/d.md", "s", None),
                ("/r/repo/docs/e.md", "s", (1, None))])
        self.assertEqual(report.printed, {"c1": "4:x", "c2": "x"})

    def test_a_read_is_placed_in_the_checkout_its_worktrees_and_forks_and_nowhere_else(self):
        inside = token_usage.repo_relative
        self.assertEqual(inside("/r/repo/docs/a.md", "/r/repo"), "docs/a.md")
        self.assertEqual(inside("/r/repo/.claude/worktrees/feature/docs/a.md", "/r/repo"), "docs/a.md")
        self.assertEqual(inside("/r/repo-fork/docs/a.md", "/r/repo"), "docs/a.md")
        self.assertIsNone(inside("/r/other/docs/a.md", "/r/repo"))
        self.assertEqual(inside(token_usage.absolute("Docs\\A.md", "c:\\Dev\\Repo"), "C:\\dev\\repo"), "Docs/A.md")
        self.assertEqual(inside("/t/secsweep-a1b2c3/docs/a.md", "/r/repo", {"/t/secsweep-a1b2c3"}), "docs/a.md")
        self.assertIsNone(inside("/t/secsweep-a1b2c3x/docs/a.md", "/r/repo", {"/t/secsweep-a1b2c3"}))
        self.assertEqual(
            inside("D:/Tmp/qs-review-x/tree/docs/a.md", "C:/r/repo", {"d:/tmp/qs-review-x/tree"}),
            "docs/a.md")
        self.assertEqual(token_usage.absolute("../docs/a.md", "/r/repo/src"), "/r/repo/docs/a.md")

    def test_a_document_is_named_by_path_by_a_relative_link_by_a_unique_name_or_by_a_template(self):
        docs = dict.fromkeys(
            [
                "docs/a.md",
                "docs/b.md",
                "docs/c/README.md",
                "README.md",
                "docs/commands/ship.md",
                "docs/commands/pr.md",
                "skill/references/x.md",
                "docs/unique.md",
                "skill/SKILL.md"],
            "")
        named = token_usage.named_in
        self.assertEqual(
            named("skill/SKILL.md", "see docs/a.md and references/x.md", docs),
            {"docs/a.md", "skill/references/x.md"})
        self.assertEqual(named("x/s.md", "unique.md, but README.md is two files", docs), {"docs/unique.md"})
        self.assertEqual(
            named("s.md", "docs/commands/<name>.md; <next-file>.md", docs),
            {"docs/commands/ship.md", "docs/commands/pr.md"})
        dotted = dict.fromkeys([".claude/commands/go.md", ".claude/commands/stop.md", "docs/commands/ship.md"], "")
        self.assertEqual(
            named("s.md", ".claude/commands/<name>.md", dotted),
            {".claude/commands/go.md", ".claude/commands/stop.md"})

    def test_each_document_is_grouped_by_who_names_it_and_counted_by_who_opened_it(self):
        docs = {
            "CLAUDE.md": "docs/claude.md",
            ".claude/commands/go.md": "read docs/named.md",
            "docs/named.md": "",
            "docs/claude.md": "",
            "docs/orphan.md": "",
            ".claude/notes/x.md": ""}
        reads = {
            ("/r/repo/docs/named.md", MAIN): 2,
            ("/r/repo/docs/named.md", SUBAGENT): 3,
            ("/r/repo/CLAUDE.md", MAIN): 9,
            ("/r/other/docs/orphan.md", MAIN): 4}
        rows = {r["doc"]: r for r in token_usage.doc_rows(docs, reads, [], "/r/repo")}
        self.assertNotIn("CLAUDE.md", rows)
        self.assertEqual(rows[".claude/commands/go.md"]["named_by"], "entry point")
        self.assertEqual(
            {k: rows["docs/named.md"][k] for k in ("named_by", "reads", "main", "subagents")},
            {"named_by": "named by entry", "reads": 5, "main": 2, "subagents": 3})
        self.assertEqual(rows["docs/claude.md"]["named_by"], "CLAUDE.md only")
        self.assertEqual((rows["docs/orphan.md"]["named_by"], rows["docs/orphan.md"]["reads"]), ("none", 0))
        self.assertEqual(rows[".claude/notes/x.md"]["named_by"], "none")
        self.assertIn("none: 2 files, 0.0 reads each, 2 never read", token_usage.link_summary(list(rows.values())))


class DocReadTests(unittest.TestCase):
    def test_reads_are_counted_once_per_call_across_main_sidechain_and_subagent_and_after_since(self):
        with tempfile.TemporaryDirectory() as directory:
            files = Transcripts(Path(directory))
            sidechain = {**call("Read", call_id="c2", file_path="/r/repo/docs/a.md"), "isSidechain": True}
            files.write(
                "s.jsonl",
                [
                    ship(),
                    call("Read", file_path="/r/repo/docs/a.md"),
                    call("Bash", command="sed -n 1,9p docs/a.md", cwd="/r/repo/.claude"),
                    call("Read", at="2026-10-01T00:00:00.000Z", file_path="/r/repo/docs/a.md"),
                    sidechain])
            files.write(
                "s/subagents/agent-a.jsonl",
                [sidechain, call("Read", call_id="c3", file_path="/r/repo/docs/a.md")])
            report = Report("2026-10-07")
            report.read_project(Path(directory))
        self.assertEqual(
            report.reads,
            {
                ("/r/repo/docs/a.md", MAIN): 1,
                ("/r/repo/.claude/docs/a.md", MAIN): 1,
                ("/r/repo/docs/a.md", SUBAGENT): 2})
        self.assertEqual(
            [(path, span) for path, _, span in report.kept_opens()],
            [
                ("/r/repo/docs/a.md", (1, 2000)),
                ("/r/repo/.claude/docs/a.md", (1, 9)),
                ("/r/repo/docs/a.md", (1, 2000)),
                ("/r/repo/docs/a.md", (1, 2000))])
        self.assertEqual([context for _, context, _ in report.kept_opens()], ["s", "s", "s/inline", "s/a"])

    def test_a_context_reads_over_half_of_a_document_by_the_lines_its_opens_cover_together(self):
        docs = {"docs/long.md": "x\n" * 10, "docs/short.md": "x\n" * 4, "docs/empty.md": ""}
        opens = [
            ("/r/repo/docs/long.md", "s/a", (1, 3)),
            ("/r/repo/docs/long.md", "s/a", (3, 6)),
            ("/r/repo/docs/long.md", "s/b", (-5, None)),
            ("/r/repo/docs/long.md", "s/c", None),
            ("/r/repo/docs/long.md", "s/d", (9, 2000)),
            ("/r/repo/docs/short.md", "s", (1, 2000)),
            ("/r/repo/docs/empty.md", "s", (1, None)),
            ("/r/other/docs/long.md", "s/e", (1, None))]
        rows = {r["doc"]: r for r in token_usage.doc_rows(docs, {}, opens, "/r/repo")}
        self.assertEqual((rows["docs/long.md"]["contexts"], rows["docs/long.md"]["over_half"]), (4, 1))
        self.assertEqual((rows["docs/short.md"]["contexts"], rows["docs/short.md"]["over_half"]), (1, 1))
        self.assertEqual((rows["docs/empty.md"]["contexts"], rows["docs/empty.md"]["over_half"]), (1, 0))

    def test_an_open_whose_call_failed_put_nothing_in_context(self):
        with tempfile.TemporaryDirectory() as directory:
            files = Transcripts(Path(directory))
            def error(call_id, text):
                return {
                    "type": "user",
                    "timestamp": "2026-10-07T09:10:01.000Z",
                    "message": {"content": [
                        {"type": "tool_result", "tool_use_id": call_id, "is_error": True, "content": text}]}}
            files.write(
                "s.jsonl",
                [
                    ship(),
                    call("Read", call_id="c1", file_path="/r/repo/docs/a.md"),
                    error("c1", "File content exceeds maximum allowed tokens"),
                    call("Read", call_id="c2", file_path="/r/repo/docs/a.md", offset=1, limit=9),
                    call("Bash", call_id="c3", command="sed -n 1,4p docs/b.md; grep -n x docs/c.txt"),
                    error("c3", [{"type": "text", "text": "Exit code 1\n1:b"}]),
                    call("Bash", call_id="c4", command="cat docs/d.md"),
                    error("c4", "Hook refused")])
            report = Report("2026-10-07")
            report.read_project(Path(directory))
        self.assertEqual(report.reads[("/r/repo/docs/a.md", MAIN)], 2)
        self.assertEqual(report.kept_opens(), [("/r/repo/docs/a.md", "s", (1, 9)), ("/r/repo/docs/b.md", "s", (1, 4))])

    def test_docs_lists_every_tracked_markdown_file_of_the_checkout(self):
        with tempfile.TemporaryDirectory() as directory:
            base = Path(directory).resolve()
            checkout, transcripts = base / "repo", base / "transcripts"
            (checkout / "docs").mkdir(parents=True)
            (checkout / "docs" / "read.md").write_text("", encoding="utf-8")
            (checkout / "docs" / "unread.md").write_text("", encoding="utf-8")
            subprocess.run(["git", "init", "-q"], cwd=checkout, check=True)
            subprocess.run(["git", "add", "."], cwd=checkout, check=True)
            Transcripts(transcripts).write("s.jsonl", [ship(), call("Read", file_path=str(checkout / "docs/read.md"))])
            out = io.StringIO()
            with mock.patch.object(token_usage.Path, "cwd", return_value=checkout), \
                    contextlib.redirect_stdout(out), contextlib.redirect_stderr(io.StringIO()):
                self.assertEqual(token_usage.main([str(transcripts), "--docs", "--json"]), 0)
        rows = {r["doc"]: r["reads"] for r in json.loads(out.getvalue())}
        self.assertEqual(rows, {"docs/read.md": 1, "docs/unread.md": 0})


class CommandLineTests(unittest.TestCase):
    def test_a_project_is_named_by_its_path_with_dashes_on_either_platform(self):
        self.assertEqual(token_usage.project_name("/home/user/blueprint-backend"), "-home-user-blueprint-backend")
        self.assertEqual(
            token_usage.project_name("C:\\dev\\ashamray\\blueprint-backend"),
            "C--dev-ashamray-blueprint-backend")

    def test_the_default_directory_is_under_the_home_projects_directory(self):
        root = Path.cwd().resolve()
        self.assertEqual(
            token_usage.default_project(root),
            Path.home() / ".claude" / "projects" / token_usage.project_name(str(root)))

    def test_the_default_reads_every_worktree_and_sibling_fork_from_the_checkout_or_a_worktree(self):
        with tempfile.TemporaryDirectory() as directory:
            base = Path(directory).resolve()
            checkout = base / "repo"
            worktree = checkout / ".claude" / "worktrees" / "feature"
            worktree.mkdir(parents=True)
            projects = base / "home" / ".claude" / "projects"
            main = projects / token_usage.project_name(str(checkout))
            beside = [projects / (main.name + suffix) for suffix in ("--claude-worktrees-feature", "-fork")]
            for directory in (main, *beside, projects / "unrelated"):
                directory.mkdir(parents=True)
            with mock.patch.object(token_usage.Path, "home", return_value=base / "home"):
                expected = [main, *beside]
                self.assertEqual(token_usage.default_projects(checkout), expected)
                self.assertEqual(token_usage.default_projects(worktree), expected)

    def test_the_default_reads_each_quality_sets_run_by_the_name_its_runner_gives_the_worktree(self):
        with tempfile.TemporaryDirectory() as directory:
            base = Path(directory).resolve()
            temp, checkout = base / "temp", base / "repo"
            temp.mkdir()
            projects = base / "home" / ".claude" / "projects"
            main = projects / token_usage.project_name(str(checkout))
            with mock.patch.object(tempfile, "tempdir", str(temp)), \
                    mock.patch.object(token_usage.Path, "home", return_value=base / "home"):
                review = projects / token_usage.project_name(str(quality_sets.review_workspace() / "tree"))
                sweep = projects / token_usage.project_name(str(quality_sets.sweep_root()))
                # A sweep command's mktemp worktree is never a session's directory, and its name is not hex.
                decoys = [projects / token_usage.project_name(str(temp / name))
                          for name in ("secsweep-AbC12z", "other")]
                for made in (main, review, sweep, *decoys):
                    made.mkdir(parents=True)
                self.assertEqual(token_usage.default_projects(checkout), [main, *sorted([review, sweep])])
                self.assertEqual(
                    [token_usage.runner_command(p) for p in (review, sweep, main, *decoys)],
                    ["quality-sets:review", "quality-sets:sweep", None, None, None])

    def test_docs_counts_a_quality_sets_runs_reads_of_its_worktree(self):
        with tempfile.TemporaryDirectory() as directory:
            base = Path(directory).resolve()
            temp, checkout = base / "temp", base / "repo"
            (checkout / "docs").mkdir(parents=True)
            (checkout / "docs" / "a.md").write_text("one\ntwo\n", encoding="utf-8")
            subprocess.run(["git", "init", "-q"], cwd=checkout, check=True)
            subprocess.run(["git", "add", "."], cwd=checkout, check=True)
            temp.mkdir()
            projects = base / "home" / ".claude" / "projects"
            projects.mkdir(parents=True)
            out = io.StringIO()
            with mock.patch.object(tempfile, "tempdir", str(temp)), \
                    mock.patch.object(token_usage.Path, "home", return_value=base / "home"), \
                    mock.patch.object(token_usage.Path, "cwd", return_value=checkout):
                tree = quality_sets.sweep_root()
                setting = {"type": "agent-setting", "agentSetting": "bug-auditor"}
                Transcripts(projects / token_usage.project_name(str(tree))).write(
                    "s.jsonl",
                    [
                        setting,
                        {**prompt("Root path."), "cwd": str(tree)},
                        call("Read", cwd=str(tree), file_path=str(tree / "docs" / "a.md"))])
                with contextlib.redirect_stdout(out), contextlib.redirect_stderr(io.StringIO()):
                    self.assertEqual(token_usage.main(["--docs", "--json"]), 0)
        rows = {r["doc"]: (r["subagents"], r["contexts"], r["over_half"]) for r in json.loads(out.getvalue())}
        self.assertEqual(rows, {"docs/a.md": (1, 1, 1)})

    def test_the_spawns_tools_and_docs_views_cannot_be_asked_for_together(self):
        for views in (["--spawns", "5", "--tools", "5"], ["--tools", "5", "--docs"]):
            with contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit) as refused:
                token_usage.main(views)
            self.assertEqual(refused.exception.code, 2)

    def test_models_cannot_be_asked_for_with_another_view(self):
        with contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit) as refused:
            token_usage.main(["--models", "--spawns", "5"])
        self.assertEqual(refused.exception.code, 2)

    def test_models_prints_a_model_column(self):
        with tempfile.TemporaryDirectory() as directory:
            Transcripts(Path(directory)).write("s.jsonl", [ship(), reply("m1", model="opus", read=100)])
            out = io.StringIO()
            with contextlib.redirect_stdout(out), contextlib.redirect_stderr(io.StringIO()):
                self.assertEqual(token_usage.main([directory, "--models"]), 0)
        self.assertIn("model", out.getvalue().splitlines()[0])
        self.assertIn("opus", out.getvalue())

    def test_a_missing_directory_exits_2(self):
        with contextlib.redirect_stderr(io.StringIO()):
            self.assertEqual(token_usage.main(["/no/such/transcripts"]), 2)

    def test_spawns_lists_the_costliest_first(self):
        with tempfile.TemporaryDirectory() as directory:
            files = Transcripts(Path(directory))
            files.write("s.jsonl", [ship()])
            files.write("s/subagents/agent-a.jsonl", [reply("x1", at="2026-10-07T09:20:00.000Z", read=10)])
            files.write("s/subagents/agent-b.jsonl", [reply("x2", at="2026-10-07T09:20:00.000Z", read=990)])
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                self.assertEqual(token_usage.main([directory, "--spawns", "1", "--json"]), 0)
        spawns = json.loads(out.getvalue())
        self.assertEqual([s["cache_read"] for s in spawns], [990])

    def test_a_description_the_console_cannot_encode_is_replaced_rather_than_fatal(self):
        with tempfile.TemporaryDirectory() as directory:
            files = Transcripts(Path(directory))
            files.write("s.jsonl", [ship()])
            files.write("s/subagents/agent-a.jsonl", [reply("x1", at="2026-10-07T09:20:00.000Z", read=1)])
            (Path(directory) / "s/subagents/agent-a.meta.json").write_text(
                '{"agentType": "Explore", "description": "Check \\u2192 ship"}',
                encoding="utf-8")
            raw = io.BytesIO()
            console = io.TextIOWrapper(raw, encoding="cp1252")
            with mock.patch.object(token_usage.sys, "stdout", console), contextlib.redirect_stderr(io.StringIO()):
                self.assertEqual(token_usage.main([directory, "--spawns", "1"]), 0)
            console.flush()
        self.assertIn(b"Check ? ship", raw.getvalue())

    def test_json_prints_the_rows(self):
        with tempfile.TemporaryDirectory() as directory:
            Transcripts(Path(directory)).write("s.jsonl", [ship(), reply("m1", read=3)])
            out = io.StringIO()
            with contextlib.redirect_stdout(out):
                self.assertEqual(token_usage.main([directory, "--json"]), 0)
        rows = json.loads(out.getvalue())
        self.assertEqual(rows[0]["command"], "/ship")
        self.assertEqual(rows[-1]["command"], "TOTAL")


if __name__ == "__main__":
    unittest.main()
