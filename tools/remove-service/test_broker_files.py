"""The broker directory's half of a removal, over made-up trees. Run: cd tools/remove-service && py -3.14 -m unittest"""

import json
import tempfile
import unittest
from pathlib import Path

import remove_service  # noqa: F401  first: it puts tools/new-service on sys.path
import broker_files
from new_service import Names

OWN = "^(loyalty-|Loyalty\\.|"
EVENTS = {
    "Yankee": "Common\\.Contracts\\.Yankee\\.V2:Made$",
    "Yankee, both": "Common\\.Contracts\\.Yankee\\.V1:(Made|Sold)$",
    "Zulu": "Common\\.Contracts\\.Zulu\\.V1:Made$",
}
README = """\
| Page | For |
|---|---|
| [`outside-zulu.md`](outside-zulu.md) | Zulu |
| [`other.md`](other.md) | [`outside-service.json`](outside-service.json) |

1. Step:

   | Asks Zulu | as in [`outside-zulu.json`](outside-zulu.json) |
   | Says so | with no file |
"""
MARKED = {
    "outside-zulu.md": "<!-- Removed with: Yankee, Zulu -->\n# Z\n",
    "outside-zulu.json": "{}",
    "outside-other.json": "{}",
    "other.md": "# O\nFirst take [its `name`](outside-zulu.md), then [that](README.md).\n",
    "test_zulu.py": "# Removed with: Zulu\n",
    "test_gate.py": "# Not removed with: Zulu\n",
    "README.md": README,
}


class BrokerFilesTests(unittest.TestCase):
    def removed(self, name: str, grant: str = "") -> tuple[dict[str, str], list[str]]:
        with tempfile.TemporaryDirectory() as directory:
            broker = Path(directory) / broker_files.BROKER
            broker.mkdir(parents=True)
            for file, text in MARKED.items():
                (broker / file).write_bytes(text.encode("utf-8"))
            (broker / "outside-service.json").write_text(json.dumps({"read": grant}), encoding="utf-8")
            return broker_files.without_broker_offer(Path(directory), Names(name))

    def left_of(self, name: str, grant: str) -> str:
        edits, _ = self.removed(name, grant)
        return json.loads(edits[broker_files.EXAMPLE])["read"] if broker_files.EXAMPLE in edits else grant

    def test_a_page_goes_with_the_grant_of_its_name_and_a_suite_by_its_own_first_line(self):
        _, gone = self.removed("Zulu")
        self.assertEqual(
            gone,
            [f"{broker_files.BROKER}/{name}" for name in ("outside-zulu.json", "outside-zulu.md", "test_zulu.py")])
        self.assertEqual(self.removed("Xray"), ({}, []))

    def test_the_readme_loses_each_row_that_links_what_went(self):
        edits, _ = self.removed("Zulu")
        left = edits[broker_files.README]
        self.assertNotIn("outside-zulu", left)
        self.assertEqual(len(README.splitlines()) - 2, len(left.splitlines()))

    def test_a_page_that_stays_keeps_the_words_of_a_link_to_one_that_went(self):
        edits, _ = self.removed("Zulu")
        self.assertEqual(
            edits[f"{broker_files.BROKER}/other.md"],
            "# O\nFirst take its `name`, then [that](README.md).\n")

    def test_the_example_loses_the_service_s_events_and_their_faults_alone(self):
        faults = "|".join(event.removesuffix("$") + "--$" for event in EVENTS.values())
        grant = f"{OWN}{'|'.join(EVENTS.values())}|MassTransit:(ReceiveFault$|Fault--(Loyalty\\.|{faults})))"
        zulu = EVENTS["Zulu"]
        self.assertEqual(
            self.left_of("Yankee", grant),
            f"{OWN}{zulu}|MassTransit:(ReceiveFault$|Fault--(Loyalty\\.|{zulu.removesuffix('$')}--$)))")
        self.assertEqual(self.left_of("Yan", grant), grant)

    def test_the_queue_a_responder_answers_on_goes_with_privacy_alone(self):
        grant = f"{OWN}privacy-completions$|MassTransit:)"
        self.assertEqual(self.left_of("Privacy", grant), f"{OWN}MassTransit:)")
        self.assertEqual(self.left_of("Zulu", grant), grant)


if __name__ == "__main__":
    unittest.main()
