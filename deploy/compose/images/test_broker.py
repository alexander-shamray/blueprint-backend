"""The Compose broker keeps a fixed hostname and its data volume, or a recreated container starts empty (§14.1).

    py -3.14 -m unittest discover -s deploy/compose/images
"""

from __future__ import annotations

import re
import unittest
from pathlib import Path

COMPOSE = Path(__file__).resolve().parent.parent
INFRASTRUCTURE = COMPOSE / "infrastructure.yml"
DATA_MOUNT = "rabbit-data:/var/lib/rabbitmq"
# A mount whose target is the data directory itself, in the short syntax or a long one's target line.
DATA_TARGET = re.compile(r":[ ]*/var/lib/rabbitmq/?(?::|$)")
RABBITMQ_KEY = re.compile(r"^  rabbitmq:(?:[ ]+(.*))?$")
HOSTNAME_KEY = re.compile(r"""^    (["']?)hostname\1[ ]*:""")
# A !reset or !override on the volumes key can drop the data mount without naming it.
TAGGED_VOLUMES = re.compile(r"""^    (["']?)volumes\1[ ]*:[ ]*!""")
# A literal name at the service's own depth: an interpolated or empty value is not a fixed one.
HOSTNAME = re.compile(r"""^    hostname:[ ]+(["']?)([A-Za-z0-9][A-Za-z0-9.-]*)\1[ ]*(?:[ ]#.*)?$""")


def service(lines: list[str], name: str) -> list[str]:
    """The lines under one service's key; a file without the service is a failure."""
    try:
        start = lines.index(f"  {name}:") + 1
    except ValueError:
        raise AssertionError(f"no {name} service to read, so nothing was checked") from None
    block: list[str] = []
    for line in lines[start:]:
        text = line.lstrip()
        if text and not text.startswith("#") and len(line) - len(text) <= 2:
            break
        block.append(line)
    return block


def fixed_hostname(block: list[str]) -> str | None:
    return next((match.group(2) for match in map(HOSTNAME.match, block) if match), None)


def mounts(block: list[str]) -> list[str]:
    """The entries of the service's own volumes key, in the flow or the block form."""
    entries: list[str] = []
    inside = False
    for line in block:
        text = line.split(" #")[0].strip()
        if not text or text.startswith("#"):
            continue
        if len(line) - len(line.lstrip()) == 4 and not text.startswith("-"):
            key, _, value = text.partition(":")
            inside = key == "volumes"
            if inside and value.strip().startswith("["):
                entries += value.strip().strip("[]").split(",")
        elif inside and text.startswith(("- ", "target:")):
            entries.append(text.removeprefix("- "))
    return [entry.strip().strip("\"'") for entry in entries]


def departures(lines: list[str], name: str) -> list[str]:
    """What another file's rabbitmq block sets that would move the broker off its data."""
    found: list[str] = []
    for index, line in enumerate(lines):
        key = RABBITMQ_KEY.match(line)
        if not key:
            continue
        # A flow mapping or a tag on the service is not read, so either is refused.
        inline = (key.group(1) or "").split("#")[0].strip()
        if inline.startswith("!") or "hostname" in inline or "/var/lib/rabbitmq" in inline:
            found.append(line.strip())
        block = service(["  rabbitmq:", *lines[index + 1:]], "rabbitmq")
        found += [own.strip() for own in block if HOSTNAME_KEY.match(own) and fixed_hostname([own]) != name]
        found += [own.strip() for own in block if TAGGED_VOLUMES.match(own)]
        found += [entry for entry in mounts(block) if DATA_TARGET.search(entry) and entry != DATA_MOUNT]
    return found


class BrokerHostnameTests(unittest.TestCase):
    def test_the_rabbitmq_service_has_a_fixed_hostname(self):
        lines = INFRASTRUCTURE.read_text(encoding="utf-8").splitlines()

        self.assertIsNotNone(
            fixed_hostname(service(lines, "rabbitmq")),
            "the rabbitmq service needs a literal hostname, or its data is lost on recreate (§14.1)")

    def test_only_the_services_own_literal_key_counts(self):
        def found(*body: str) -> str | None:
            lines = ["services:", "  rabbitmq:", *body, "", "  other:", "    hostname: other"]
            return fixed_hostname(service(lines, "rabbitmq"))

        self.assertEqual(found("    hostname: rabbitmq"), "rabbitmq")
        self.assertEqual(found("    ports: []", "  # a note", "    hostname: 'broker'  # why"), "broker")
        for body in (
            [],
            ["    # hostname: rabbitmq"],
            ["    hostname:"],
            ["    hostname: ''"],
            ["    hostname: ${BROKER_HOST:-rabbitmq}"],
            ["    build:", "      hostname: rabbitmq"]
        ):
            with self.subTest(body=body):
                self.assertIsNone(found(*body))

    def test_the_rabbitmq_service_keeps_its_data_on_the_volume(self):
        lines = INFRASTRUCTURE.read_text(encoding="utf-8").splitlines()

        self.assertIn(
            DATA_MOUNT,
            mounts(service(lines, "rabbitmq")),
            f"the rabbitmq service needs {DATA_MOUNT}, or its data is lost on recreate (§14.1)")

    def test_only_the_services_own_volume_entries_count(self):
        def found(*body: str) -> list[str]:
            return mounts(service(["  rabbitmq:", *body, "  other:", f"    volumes: [ {DATA_MOUNT} ]"], "rabbitmq"))

        for body in (
            [f"    volumes: [ {DATA_MOUNT} ]"],
            [f'    volumes: [ "{DATA_MOUNT}" ]  # why'],
            ["    volumes:", "    # a note", f"      - {DATA_MOUNT}"],
            ["    volumes:", f"    - '{DATA_MOUNT}'"]
        ):
            with self.subTest(body=body):
                self.assertEqual(found(*body), [DATA_MOUNT])
        for body in (
            [],
            [f"    # volumes: [ {DATA_MOUNT} ]"],
            ["    tmpfs:", f"      - {DATA_MOUNT}"],
            ["    volumes:", f"      # - {DATA_MOUNT}"]
        ):
            with self.subTest(body=body):
                self.assertEqual(found(*body), [])

    def test_no_other_compose_file_moves_the_broker_off_its_data(self):
        name = fixed_hostname(service(INFRASTRUCTURE.read_text(encoding="utf-8").splitlines(), "rabbitmq"))
        others = [path for pattern in ("*.yml", "*.yaml") for path in COMPOSE.rglob(pattern) if path != INFRASTRUCTURE]

        # The entry file and a unit, so that a search which stops reaching either is a failure.
        self.assertLessEqual({COMPOSE / "docker-compose.yml", COMPOSE / "services" / "ordering.yml"}, set(others))
        for path in others:
            with self.subTest(file=path.relative_to(COMPOSE).as_posix()):
                self.assertEqual(departures(path.read_text(encoding="utf-8").splitlines(), name), [])

    def test_a_block_that_sets_either_differently_is_a_departure(self):
        def found(*body: str) -> list[str]:
            return departures(["services:", *body], "rabbitmq")

        for body in (
            ["  rabbitmq:", "    hostname: broker"],
            ["  rabbitmq:", "    hostname: ${BROKER_HOST}"],
            ["  rabbitmq:  # why", "    'hostname': ''"],
            ["  rabbitmq: { hostname: rabbitmq }"],
            ["  rabbitmq:", "    volumes: [ other:/var/lib/rabbitmq ]"],
            ["  rabbitmq:", "    volumes:", "      - ${DATA:-x}:/var/lib/rabbitmq:ro"],
            ["  rabbitmq:", "    volumes:", "      - type: tmpfs", "        target: /var/lib/rabbitmq"],
            ["  rabbitmq:", "    volumes: !reset []"],
            ["  rabbitmq: !reset {}"],
            ["  rabbitmq:", "    volumes: !override", "      - ./a.conf:/etc/rabbitmq/a.conf:ro"]
        ):
            with self.subTest(body=body):
                self.assertEqual(len(found(*body)), 1)
        for body in (
            ["  rabbitmq:", "    ports: []"],
            ["  rabbitmq:", "    hostname: rabbitmq"],
            ["  rabbitmq:", f"    volumes: [ {DATA_MOUNT}, ./a.conf:/etc/rabbitmq/a.conf:ro ]"],
            ["  api:", "    hostname: api", "    depends_on:", "      rabbitmq: { condition: service_healthy }"]
        ):
            with self.subTest(body=body):
                self.assertEqual(found(*body), [])

    def test_a_file_without_the_service_is_a_failure(self):
        with self.assertRaises(AssertionError):
            service(["services:", "  redis:"], "rabbitmq")


if __name__ == "__main__":
    unittest.main()
