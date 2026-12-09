"""The Compose broker keeps a fixed hostname, without which a recreated container starts empty (§14.1).

    py -3.12 -m unittest discover -s deploy/compose/images
"""

from __future__ import annotations

import re
import unittest
from pathlib import Path

INFRASTRUCTURE = Path(__file__).resolve().parent.parent / "infrastructure.yml"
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


class BrokerHostnameTests(unittest.TestCase):
    def test_the_rabbitmq_service_has_a_fixed_hostname(self):
        lines = INFRASTRUCTURE.read_text(encoding="utf-8").splitlines()

        self.assertIsNotNone(fixed_hostname(service(lines, "rabbitmq")),
                             "the rabbitmq service needs a literal hostname, or its data is lost on recreate (§14.1)")

    def test_only_the_services_own_literal_key_counts(self):
        def found(*body: str) -> str | None:
            lines = ["services:", "  rabbitmq:", *body, "", "  other:", "    hostname: other"]
            return fixed_hostname(service(lines, "rabbitmq"))

        self.assertEqual(found("    hostname: rabbitmq"), "rabbitmq")
        self.assertEqual(found("    ports: []", "  # a note", "    hostname: 'broker'  # why"), "broker")
        for body in ([], ["    # hostname: rabbitmq"], ["    hostname:"], ["    hostname: ''"],
                     ["    hostname: ${BROKER_HOST:-rabbitmq}"], ["    build:", "      hostname: rabbitmq"]):
            with self.subTest(body=body):
                self.assertIsNone(found(*body))

    def test_a_file_without_the_service_is_a_failure(self):
        with self.assertRaises(AssertionError):
            service(["services:", "  redis:"], "rabbitmq")


if __name__ == "__main__":
    unittest.main()
