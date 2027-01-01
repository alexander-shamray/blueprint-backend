"""Compose's README after a removal, over a made-up one and the repository's own.

Run: cd tools/remove-service && py -3.14 -m unittest
"""

import re
import tempfile
import unittest
from pathlib import Path

import remove_service  # noqa: F401  first: it puts tools/new-service on sys.path
import recipe_files
from new_service import Names, ScaffoldError
from test_what_is_left import REPO_ROOT, emptied

CLOSE = recipe_files.CLOSING
TEXT = f"""\
Before.

<!-- Removed with: Yankee -->
Yankee's.

{CLOSE}
<!-- Removed with the last of: Yankee, Zulu -->
Either's.

{CLOSE}
<!-- Removed with: Yankee, Zulu -->
Both's.

{CLOSE}
```bash
export ReverseProxy__Clusters__yankee__Destinations__d1__Address='a'
export ReverseProxy__Clusters__zulu__Destinations__d1__Address='b'
```
"""


class RecipeFilesTests(unittest.TestCase):
    def removed(self, name: str, *services: str, text: str = TEXT) -> str | None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            for service in services:
                (root / "src/Services" / service).mkdir(parents=True)
            readme = root / recipe_files.README
            readme.parent.mkdir(parents=True)
            readme.write_bytes(text.replace("\n", "\r\n").encode("utf-8"))
            edits = recipe_files.without_recipes(root, Names(name), {})
            left = edits.get(recipe_files.README)
            if left is not None:
                self.assertEqual(left.count("\n"), left.count("\r\n"))
                left = left.replace("\r\n", "\n")
            return left

    def test_a_block_goes_with_any_service_it_names_and_one_of_the_last_with_the_last(self):
        first = self.removed("Yankee", "Yankee", "Zulu")
        self.assertTrue(first.startswith(
            f"Before.\n\n<!-- Removed with the last of: Yankee, Zulu -->\nEither's.\n\n{CLOSE}\n```bash\n"))
        self.assertNotIn("__yankee__", first)
        self.assertIn("__zulu__", first)

        self.assertEqual(self.removed("Zulu", "Zulu", text=first), "Before.\n\n```bash\n```\n")
        self.assertIsNone(self.removed("Xray", "Xray", "Yankee"))

    def test_an_edit_made_already_is_the_text_it_reads(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "src/Services/Yankee").mkdir(parents=True)
            (root / recipe_files.README).parent.mkdir(parents=True)
            (root / recipe_files.README).write_text(TEXT, encoding="utf-8", newline="\n")
            edited = {recipe_files.README: TEXT.replace("Before.", "Edited.")}

            left = recipe_files.without_recipes(root, Names("Yankee"), edited)

        self.assertTrue(left[recipe_files.README].startswith("Edited.\n\n```bash\n"))

    def test_a_marker_with_no_other_half_is_refused(self):
        opening = "<!-- Removed with: Yankee -->"
        for text, refusal in (
            (f"{opening}\n", "README.md:1: the block is never closed"),
            (f"{opening}\n{opening}\n{CLOSE}\n", "README.md:2: a block opens inside the one line 1 opened"),
            (f"a\n{CLOSE}\n", "README.md:2: closes a block nothing opened"),
        ):
            with self.subTest(text=text), self.assertRaisesRegex(ScaffoldError, re.escape(refusal)):
                self.removed("Yankee", "Yankee", text=text)

    def test_the_empty_platform_s_names_no_service(self):
        """on-purpose.txt excuses the whole file, so this reads what that line would hide."""
        readme = (emptied().root / recipe_files.README).read_text(encoding="utf-8")
        # The broker's exchanges, and the permission the BFF's own client is capped at.
        read = readme.replace("rabbitmqctl list_exchanges", "").replace("`catalog:write`", "")
        names = [name for service in emptied().services for name in (service.pascal, service.lower, service.upper)]

        self.assertEqual([line for line in read.splitlines() if any(name in line for name in names)], [])
        self.assertNotIn("Removed with", readme)
        self.assertEqual(readme.count("```") % 2, 0)

    def test_every_marker_of_this_repository_s_names_a_service_it_has(self):
        """A misspelt name is a block nothing ever takes."""
        text = (REPO_ROOT / recipe_files.README).read_text(encoding="utf-8")
        opened = [line for line in text.splitlines() if line.startswith("<!-- Removed")]
        markers = [recipe_files.OPENING.match(line) for line in opened]

        self.assertNotIn(None, markers)
        services = {service.pascal for service in emptied().services}
        for marker in markers:
            named = set(marker["names"].split(", "))
            with self.subTest(marker=marker[0]):
                # One of the last keeps the name of a service that went before it.
                self.assertTrue(named & services if marker["last"] else named <= services)


if __name__ == "__main__":
    unittest.main()
