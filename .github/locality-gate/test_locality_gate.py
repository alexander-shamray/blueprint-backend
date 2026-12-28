#!/usr/bin/env python3
"""Negative cases for the locality gate.

Running the gate against a pull request whose diff sits inside its declared
set passes, which says nothing about what it would catch. Every test below is
a defect the gate has to find, a malformed input it has to refuse rather than
judge, or a well-formed input it must not invent a finding for. The last
block reads the map this repository actually ships, because a gate whose
tests only ever see a fixture map has not been observed looking at the file
CI hands it.

    py -3.12 -m unittest discover -s .github/locality-gate
"""

from __future__ import annotations

import os
import subprocess
import sys
import tempfile
import unittest
import unittest.mock
from pathlib import Path

import locality_gate
from locality_gate import (
    InputRefused,
    arriving,
    check,
    check_ignored,
    ignored_paths,
    matcher,
    read_map,
    read_rows,
)

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent

# A small map with the shape of the shipped one. Two classes are enough for
# every case below that is about the gate rather than about the map.
MAP = """\
# a comment
A:
  - 'src/Services/**'
  - 'tests/**'
D:
  - 'docs/**'
  - 'CLAUDE.md'
B:
  - 'src/BuildingBlocks/**'
C:
  - 'src/**'
E:
  - 'Directory.Packages.props'
  - '**/*.csproj'
"""


def body(class_cell: str | None = "A", touch_cell: str | None = "`src/Services/Catalog/**`") -> str:
    rows = ["| | |", "|---|---|"]
    if class_cell is not None:
        rows.append(f"| Class | {class_cell} |")
    if touch_cell is not None:
        rows.append(f"| Touch set | {touch_cell} |")
    rows.append("| Closes | nothing |")
    return "Some prose first.\n\n" + "\n".join(rows) + "\n\nMore prose after.\n"


def payload(files: list, **kwargs) -> dict:
    # `changedFiles` is GitHub's count of the same list and the gate requires
    # it, so the helper supplies a matching one; a test about the count sets
    # its own afterwards.
    return {"number": 999, "body": body(**kwargs), "files": files, "changedFiles": len(files)}


class TouchSetGrammar(unittest.TestCase):
    """The rows are the author's text, and each is read on the helper's terms."""

    def test_the_house_rows_are_read(self) -> None:
        klass, tokens = read_rows(body("C+E", "`src/**`, `Directory.Packages.props`"))
        self.assertEqual(klass, ["C", "E"])
        self.assertEqual(tokens, ["src/**", "Directory.Packages.props"])

    def test_bare_tokens_are_accepted_beside_backticked_ones(self) -> None:
        _, tokens = read_rows(body("A", "src/Services/Catalog/**, `tests/Catalog.*`"))
        self.assertEqual(tokens, ["src/Services/Catalog/**", "tests/Catalog.*"])

    def test_a_brace_glob_is_one_token_not_two(self) -> None:
        _, tokens = read_rows(body("D", "`.claude/commands/{pr,ship}.md`, `docs/testing.md`"))
        self.assertEqual(tokens, [".claude/commands/{pr,ship}.md", "docs/testing.md"])

    def test_a_crlf_body_reads_the_same(self) -> None:
        klass, tokens = read_rows(body("A", "`src/Services/Catalog/**`").replace("\n", "\r\n"))
        self.assertEqual((klass, tokens), (["A"], ["src/Services/Catalog/**"]))

    def test_no_rows_is_refused_not_passed(self) -> None:
        with self.assertRaisesRegex(InputRefused, "no `\\| Class \\|` row"):
            read_rows(body(None, None))

    def test_a_class_row_without_a_touch_row_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "no `\\| Touch set \\|` row"):
            read_rows(body("A", None))

    def test_a_touch_row_without_a_class_row_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "no `\\| Class \\|` row"):
            read_rows(body(None, "`docs/**`"))

    def test_two_class_rows_are_refused_before_either_is_read(self) -> None:
        text = body("A", "`src/**`") + "\n| Class | D |\n"
        with self.assertRaisesRegex(InputRefused, "more than one `\\| Class \\|` row"):
            read_rows(text)

    def test_two_touch_rows_are_refused(self) -> None:
        text = body("A", "`src/**`") + "\n| Touch set | `docs/**` |\n"
        with self.assertRaisesRegex(InputRefused, "more than one `\\| Touch set \\|` row"):
            read_rows(text)

    def test_a_row_inside_a_fenced_code_block_is_an_example(self) -> None:
        # The cases are test_pr_helpers.py's for pr-locality.sh, which skips the same lines, so a body the review
        # round reads as one declaration is one here too.
        table = "| Class | D |\n| Touch set | docs/x.md |\n"
        example = "| Class | E |\n| Touch set | src/y.py |\n"
        for name, text in (
            ("beside the table", table + "\n```markdown\n" + example + "```\n"),
            ("before the table", "~~~\n" + example + "~~~\n" + table),
            ("indented three", "   ```\n" + example + "   ```\n" + table),
            ("nested shorter fence", "````\n```\n" + example + "```\n" + example + "````\n" + table),
            ("longer closer", "```\n" + example + "`````\n" + table),
            ("closer with trailing blanks", "```\n" + example + "```  \t\n" + table),
            ("other character inside", "```\n~~~\n" + example + "~~~\n```\n" + table),
            ("closer with text is content", "```\n``` not a closer\n" + example + "```\n" + table),
            ("a tilde opener's info string may hold a backtick", "~~~ a`b\n" + example + "~~~\n" + table),
            ("crlf", (table + "\n```\n" + example + "```\n").replace("\n", "\r\n")),
        ):
            with self.subTest(name=name):
                self.assertEqual(read_rows(text), (["D"], ["docs/x.md"]))
        for name, text in (
            ("alone", "```\n" + example + "```\n"),
            ("never closed", "```\n" + example),
            ("table after an unclosed fence", "~~~~\n" + table + "~~~\n"),
        ):
            with self.subTest(name=name), self.assertRaisesRegex(InputRefused, "no `\\| Class \\|` row"):
                read_rows(text)
        # Not fences, so the rows after them are read: four spaces of indent, a backtick in a backtick opener's
        # info string, and a run of two.
        for opener in ("    ```", "```a`b", "``", "  ~~"):
            with self.subTest(opener=opener):
                self.assertEqual(read_rows(opener + "\n" + table), (["D"], ["docs/x.md"]))
        with self.assertRaisesRegex(InputRefused, "more than one `\\| Class \\|` row"):
            read_rows("```a`b\n" + example + "```a`b\n" + table)
        # A separator GitHub renders inside a line starts no line, so it cannot hide an opener that would fence
        # the visible table and leave a quoted example to be read as the declaration.
        for separator in (" ", "\x0b", "\x1c", "\x85"):
            with self.subTest(separator=repr(separator)):
                text = "note" + separator + "```\n" + table + "```\n" + example
                self.assertEqual(read_rows(text), (["D"], ["docs/x.md"]))
        # GitHub ends a fence in a list item when the list ends, so the list cases show the D table and fence E; the
        # block quote reads as the gate does and is refused as a precaution.
        for name, lead in (
            ("list item", "- note\n\n  ```\n"),
            ("numbered item", "1. note\n\n   ```\n"),
            ("block quote", "> note\n\n```\n"),
        ):
            with self.subTest(name=name), self.assertRaisesRegex(InputRefused, "after a list, block quote or HTML"):
                read_rows(lead + table + "```\n" + example + "```\n")
        for row in (" | Class | D |", "Class | D |", "\t|Touch set| docs/x.md |"):
            with self.subTest(row=row), self.assertRaisesRegex(InputRefused, "after a list, block quote or HTML"):
                read_rows("- note\n\n  ```\n" + row + "\n```\n" + table)
        # A fence after a container that holds no row hides nothing a reviewer reads as the declaration.
        self.assertEqual(read_rows("- item\n\n```\ncode\n```\n" + table), (["D"], ["docs/x.md"]))
        self.assertEqual(read_rows(table + "\n- item\n\n```\ncode\n```\n"), (["D"], ["docs/x.md"]))
        # A line less indented than a fence opened in a list item ends the list on GitHub, so the next fence line
        # opens a new fence, which shows the table after it as code; the gate cannot tell the container's indent,
        # so any row after such a line is refused. A fence whose lines all keep the opener's indent passes.
        for name, text in (
            ("list item", "- note\n\n  ```\n  code\n```\n" + table),
            ("numbered item", "1. note\n\n   ```\n   code\n ```\n" + table),
            ("content less indented", "- note\n\n  ```\ncode\n  ```\n" + table),
            ("prose between", "- note\n\n  ~~~\n  code\n~~~\ntext\n\n" + table),
        ):
            with self.subTest(name=name), self.assertRaisesRegex(InputRefused, "less indented than its opener"):
                read_rows(text)
        self.assertEqual(read_rows("- note\n\n  ```\n  code\n\n  ```\n" + table), (["D"], ["docs/x.md"]))
        # A lone carriage return ends a line for GitHub and not for pr-locality.sh, so it is refused, not read.
        with self.assertRaisesRegex(InputRefused, "carriage return"):
            read_rows("note\r```\n" + table + "```\n" + example)

    def test_a_row_after_an_html_comment_left_open_is_refused(self) -> None:
        # GitHub hides the comment, and whether a later `-->` closes it turns on context a line reader cannot tell,
        # so every row or fence line after an open comment is refused.
        table = "| Class | D |\n| Touch set | docs/x.md |\n"
        hidden = "| Class | E |\n| Touch set | src/y.py |\n"
        for name, text in (
            ("before the table", "<!--\n" + hidden + "-->\n" + table),
            ("after the table", table + "<!-- a note\n" + hidden + "-->\n"),
            ("never closed", table + "\n<!--\n" + hidden),
            ("opened mid-line", table + "text <!-- note\n" + hidden + "-->\n"),
            ("reopened after a close", "<!-- a --> b <!--\nnote\n-->\n" + table),
            ("inside a list item", "- <!--\nnote\n-->\n\n" + table),
            ("inside an html block", "<div>\n<!--\n\n-->\n" + table),
            ("closed later, which may close nothing", "<!--\nnote\n-->\n" + table),
            ("indented row", table + "<!--\n  | Class | E |\n-->\n"),
            ("pipeless row", table + "<!--\nTouch set | src/y.py |\n-->\n"),
            ("crlf", (table + "<!--\n" + hidden + "-->\n").replace("\n", "\r\n")),
            # A backtick decides no code span here, so neither an unmatched run nor an escape hides the opener.
            ("an unmatched backtick run", "``<!--`\n" + hidden + "-->\n | Class | D |\n"),
            ("an escaped backtick", "\\`<!--`\n" + hidden + "-->\n | Class | D |\n"),
            ("a quoted opener refuses, as a precaution", "the `<!--` marker\n" + table),
            ("a fence line inside a comment", "<!--\n```\n-->\n" + table + "```\n" + hidden + "```\n"),
            ("an opener in a fence GitHub may have ended", "- note\n\n  ```\n<!--\n```\n" + hidden),
            (
                "a quoted opener before a fenced example",
                "Use the `<!--` marker.\n\n```\n-->\n" + hidden + "```\n\n" + table),
        ):
            with self.subTest(name=name), self.assertRaisesRegex(InputRefused, "after an HTML comment left open"):
                read_rows(text)
        # A comment closed on its own line, or a marker inside a fence, hides nothing the table holds.
        for name, text in (
            ("closed on its line", "<!-- note -->\n" + table),
            ("an empty comment", "<!-->\n" + table),
            ("a quoted closer on the opening line", "<!-- `-->`\n" + table),
            ("a marker in a fence", "```\n<!--\n```\n" + table),
            ("a closer alone", "-->\n" + table),
            ("a comment after the table", table + "\n<!--\nnote\n"),
        ):
            with self.subTest(name=name):
                self.assertEqual(read_rows(text), (["D"], ["docs/x.md"]))

    def test_a_row_after_a_processing_instruction_declaration_or_cdata_left_open_is_refused(self) -> None:
        # The HTML parser drops each up to the first `>`: a DOCTYPE as a token the body ignores, the rest as comments.
        table = "| Class | D |\n| Touch set | docs/x.md |\n"
        hidden = "| Class | E |\n| Touch set | src/y.py |\n"
        for name, text in (
            ("a processing instruction", "<?\n" + hidden + "?>\n" + table),
            ("a declaration", "<!X\n" + hidden + ">\n" + table),
            ("a lower-case declaration", table + "<!doctype\n" + hidden),
            ("a cdata section", "<![CDATA[\n" + hidden + "]]>\n" + table),
            ("opened mid-line", table + "text <? note\n" + hidden + "?>\n"),
            ("a declaration opened mid-line", table + "text <!X note\n" + hidden + ">\n"),
            ("a cdata section opened mid-line", table + "text <![CDATA[ note\n" + hidden + "]]>\n"),
            ("a closer before the opener", "> <?\n" + hidden + "?>\n" + table),
            # Each opener is judged on its own, even where an earlier or later opener's closer lies past it.
            ("an open comment after a closed one", "t <? <!-- x >\n" + hidden + "-->\n" + table),
            ("an open comment before a closed one", "<!-- x <? y >\n" + hidden + "-->\n" + table),
            ("a fence line inside one", "<?\n```\n?>\n" + table + "```\n" + hidden + "```\n"),
            ("in a fence GitHub may have ended", "- note\n\n  ```\n<![CDATA[\n```\n" + hidden),
        ):
            with self.subTest(name=name), self.assertRaisesRegex(InputRefused, "after an HTML comment left open"):
                read_rows(text)
        # A `>` on the opener's line ends what it drops, and `<!` before a non-letter is no declaration. Opening a
        # line, a closed one still starts an HTML block, which the HTML-block case below refuses.
        for name, text in (
            ("a closed processing instruction", "text <? note ?>\n" + table),
            ("a closed declaration", "text <!DOCTYPE html>\n" + table),
            ("a closed cdata section", "text <![CDATA[ note ]]>\n" + table),
            ("no declaration", "<!1 and <! note\n" + table),
            ("a marker in a fence", "```\n<?\n```\n" + table),
        ):
            with self.subTest(name=name):
                self.assertEqual(read_rows(text), (["D"], ["docs/x.md"]))

    def test_a_row_spelled_another_way_outside_a_fence_is_refused(self) -> None:
        # GitHub renders an indented or pipeless row, or one with a tab beside its label, as a table row the row
        # patterns never read, so a hidden `| Class | E |` beside a shown ` | Class | D |` would be judged as E.
        # README.md says which labels only this gate refuses.
        table = "| Class | D |\n| Touch set | docs/x.md |\n"
        for row in (
            " | Class | E |",
            "   | Touch set | src/y.py |",
            "Class | E |",
            "Touch set | src/y.py |",
            "|\tClass | E |",
            "\t| Class | E |",
            "| Touch set\t| src/y.py |",
            "| class | E |",
            "| CLASS | E |",
            "| Touch Set | src/y.py |",
            "| Touch  set | src/y.py |",
            "> | Class | E |",
            ">| Class | E |",
            "> > | Touch set | src/y.py |",
            "- | Class | E |",
            "1. | Class | E |",
            "| **Class** | E |",
            "| `Class` | E |",
            "| _Touch set_ | src/y.py |",
            # As the page shows the label: references decoded, markup dropped, forms folded, look-alikes.
            "| Cl&#97;ss | E |",
            "| &#67;lass | E |",
            "| <b>Class</b> | E |",
            "| Class<!-- x --> | E |",
            "| Cl\\ass | E |",
            "| Сlass | E |",
            "| Ｃｌａｓｓ | E |",
            "| Τouch set | src/y.py |",
            "| Тоuсh ѕеt | src/y.py |",
            "| СӀаѕѕ | E |",
            "| Ϲlαss | E |",
            "| Touϲһ set | src/y.py |",
            "| Clάss | E |",
            "| ΤΟUCH SЁT | src/y.py |",
            "| Tσuch set | src/y.py |",
            "| Тоцch set | src/y.py |",
            "| *Тоиch set* | src/y.py |",
            "| Touch set | src/y.py |",
            "| Cla​ss | E |",
            "> - | Class | E |",
            "| Class: | E |",
            "| [Class](x) | E |",
            "| CIass | E |",
            "| C1ass | E |",
            "| Cláss | E |",
            "| Clㅤass | E |",
            "| Touch-set | src/y.py |",
            "| \\| Class | E |",
            "| Cl\\|ass | E |",
            "| Class \\\\| E |",
            "| Cl\\\\|ass | E |",
            "| Cl<span title=\">x\">a</span>ss | E |",
            # An autolink the page shows as its text, which dropping it as a tag would read as no label.
            "| <Class:> | E |",
            "| <Cl:ass> | E |",
            "| <Touch:set> | src/y.py |",
            "| <Cl:a>s<b></b>s | E |",
            "| <Cl@a>s<!-- x -->s | E |",
            "| <Cl:a>s<span title=\"&quot;\">s | E |",
            # A reference that unbalances a tag's quotes once decoded, which only the raw text drops.
            "| <span title=\"&quot;\">Class | E |",
            # The same beside a reference that spells a letter, read only by decoding after the raw drop.
            "| Cl&#97;<span title=\"&quot;\">ss | E |",
            "| <Cl:a>&#115;<span title=\"&quot;\">s | E |"
        ):
            for text in (table + row + "\n", row + "\n\n" + table):
                with self.subTest(row=row, first=text.startswith(row)), self.assertRaisesRegex(
                    InputRefused,
                    "^a Class or Touch set row is indented, quoted, listed, marked up, in another "
                    "case or in look-alike letters, has no leading pipe or has a tab beside its "
                    "label, which GitHub may still show as the table$"
                ):
                    read_rows(text)
        # The same spelling inside a fence is an example, and is still skipped.
        self.assertEqual(
            read_rows("```\n | Class | E |\nClass | E |\n| class | E |\n> | Class | E |\n```\n"
                      + table),
            (["D"], ["docs/x.md"]))

    def test_a_cell_in_another_script_of_a_label_s_length_is_no_row(self) -> None:
        # A Cyrillic or Greek letter listed as drawing as one label letter, or as none, is read so, so a word in
        # either script that merely has a label's length is another table's cell. A letter neither list names, of
        # those scripts or another, still counts as a look-alike, failing closed.
        table = "| Class | D |\n| Touch set | docs/x.md |\n"
        # Сбаѕѕ differs from the label only by б, so it passes only while `_DRAWS_AS_NONE` names б.
        for row in (
            "| Файлы | x |",
            "| Описание | x |",
            "| Слово | x |",
            "| Κλάση | x |",
            "| Ετικέτες | x |",
            "| Сбаѕѕ | x |"
        ):
            with self.subTest(row=row):
                self.assertEqual(read_rows(table + row + "\n"), (["D"], ["docs/x.md"]))
        # A mark lengthens no label: neither an iota subscript, which case folding makes a second letter, nor a
        # standalone ypogegrammeni. п and г draw as ū and ī in the Serbian italic forms.
        for row in (
            "| Ꮯlass | E |",
            "| Ццццц | x |",
            "| σσσσσ | x |",
            "| Toμch set | x |",
            "| Cλass | E |",
            "| Clᾳss | E |",
            "| Toucῃ set | x |",
            "| Clas\N{COMBINING GREEK YPOGEGRAMMENI}s | E |",
            "| Toпch set | x |",
            "| Clгss | E |"
        ):
            with self.subTest(row=row), self.assertRaisesRegex(
                InputRefused,
                "^a Class or Touch set row is indented, quoted, listed, marked up, in another case "
                "or in look-alike letters, has no leading pipe or has a tab beside its label, "
                "which GitHub may still show as the table$"
            ):
                read_rows(table + row + "\n")

    def test_a_row_after_an_html_block_start_is_refused(self) -> None:
        # GitHub folds a `<details>` away and drops a `<script>`, markdown inside included and past blank lines, and
        # where one ends turns on what a line reader cannot see; so, as after an open comment, every row after a
        # start is refused, closed or not. The cases are the payload's test_pr_helpers.py's, one added.
        table = "| Class | D |\n| Touch set | docs/x.md |\n"
        hidden = "| Class | E |\n"
        for name, text in (
            ("details", "<details>\n" + hidden + "</details>\n\n" + table),
            ("indented div", "   <div hidden>\n" + table),
            ("row lines after the start", "<div>\ntext\n" + table),
            ("script past a blank line", "<script>\n\n" + hidden + "</script>\n\n" + table),
            ("upper-case style", "<STYLE>\n\n" + table + "</STYLE>\n"),
            ("details past a blank line", "<details>\n\n" + hidden + "\n</details>\n\n" + table),
            ("nested details", "<details>\n<details>\n</details>\n\n" + hidden + "\n</details>\n\n" + table),
            ("end tag in an attribute", "<div title=\"</div>\">\n\n" + hidden + "\n</div>\n\n" + table),
            ("details closed before the table", "<details>\n\nnote\n\n</details>\n\n" + table),
            ("void element", "<br>\n\n" + table),
            ("closing tag", "</div>\n\n" + table),
            # Closed on their line, so the open-comment refusal above is not what refuses them.
            ("processing instruction", "<?x ?>\n\n" + table),
            ("declaration", "<!DOCTYPE html>\n" + table),
            ("cdata", "<![CDATA[ x ]]>\n\n" + table),
            ("an indented row after the start", "<div>\n | Class | D |\n"),
            ("a colon only in an attribute", "<div title=\"a:b\">\n\n" + table),
            # A bogus comment in an HTML block hides the rows up to a later `>`.
            ("a bogus comment in a div", "<div>\n<!1\n" + hidden + ">\n\n" + table),
            # GitHub may end a fence opened in a list item before this line, so the start here is one too.
            ("script in a fence after a list", "- note\n\n  ```\n<script>\n```\n" + table + "</script>\n"),
            # Opened mid-line, a quoted attribute value may run past its line and an element past its paragraph.
            ("an unclosed double quote", "note <span title=\"\n" + hidden + "\">x</span>\n\n" + table),
            ("an unclosed single quote", "note <a title='\n" + hidden + "'>x</a>\n\n" + table),
            ("a tag whose end is on a later line", "note <span\n" + hidden + ">x</span>\n\n" + table),
            ("details mid-line", "text <details>\n\n" + hidden + table + "\n</details>\n"),
            ("script mid-line", "text <SCRIPT>\n\n" + table + "</script>\n"),
            ("a quote unclosed after a closed tag", "x <b>y</b> <i title=\"z\n" + table),
            ("a quoted tag counts", "the `<details>` element\n\n" + table),
            ("mid-line in a fence after a list", "- note\n\n  ```\ntext <details>\n```\n" + table),
            # Indented four it may continue a paragraph rather than be code, so an open element refuses there too.
            ("an element left open, indented four", "    <details>\n\n" + table),
            ("an element hidden by an attribute", "text <span hidden>\n\n" + table),
            ("an element hidden by a style", "text <div style=\"display:none\">\n\n" + table),
            ("a hiding element self-closed", "text <details/>\n\n" + table),
            ("a hidden element self-closed", "text <span hidden/>\n\n" + table),
            ("an element not known to show", "text <form>\n\n" + table),
            ("a ruby fallback a browser hides", "text <rp>\n\n" + table),
            # Only an exact end tag outside another tag's quotes and outside a comment closes the element.
            ("a longer end tag", "x <details>y</detailsx>\n\n" + table),
            ("an end tag in an attribute", "x <details><a title=\"</details>\">z</a>\n\n" + table),
            ("an end tag in a comment", "x <details><!-- </details> -->\n\n" + table),
            ("a nested element's end tag", "x <details><details></details>\n\n" + table),
            # CommonMark may leave a closer as text, which a line reader cannot tell, so none after such marks counts.
            ("an end tag in a code span", "x <details>`</details>`\n\n" + table),
            ("an escaped end tag", "x <details>\\</details>\n\n" + table),
            ("an end tag in a link destination", "x <details>[a](</details>)\n\n" + table),
        ):
            with self.subTest(name=name), self.assertRaisesRegex(
                InputRefused,
                "^a Class or Touch set row sits after an HTML block start, which GitHub may hide$"
            ):
                read_rows(text)
        # HTML that starts no block before the table, or one inside a fence, hides nothing the table holds.
        for name, text in (
            ("comment closed on its line", "<!-- note -->\n" + table),
            ("html after the table", table + "<div>\n"),
            ("indented four", "    <div>x</div>\n\n" + table),
            ("inline html in prose", "Prose with <b>bold</b>.\n\n" + table),
            ("a void element mid-line", "one <br> two <img src=\"x\" alt=\">\">\n\n" + table),
            ("a self-closed tag", "one <x-note/> two\n\n" + table),
            ("a quoted closer in an attribute", "one <span title=\"a>b\">c</span>\n\n" + table),
            ("an end tag in another case, with a blank", "one <b>two</B >\n\n" + table),
            ("nested and closed", "one <b>two <b>three</b> four</b>\n\n" + table),
            # An element GitHub shows the content of hides nothing however long it stays open; a generic type is one.
            ("a generic type in prose", "Binds `IOptions<RabbitOptions>` and Task<T> for <T>.\n\n" + table),
            ("a showing element left open", "text <span>open\n\n" + table),
            ("an autolink", "See <https://example.com> and <a@b.c>.\n\n" + table),
            # A name holding `:` or `@` is no tag name, so an autolink opening a line starts no block either.
            ("a URI autolink opening a line", "<https://example.com>\n\n" + table),
            ("an email autolink opening a line", "   <a@b.c> wrote\n" + table),
            ("a less-than in prose", "a <3 and x < y\n\n" + table),
            ("an element left open after the table", table + "text <details>\n"),
            ("a lone angle bracket", "< 3 items\n\n" + table),
            ("an element in a fence", "```\n<details>\n```\n\n" + table),
        ):
            with self.subTest(name=name):
                self.assertEqual(read_rows(text), (["D"], ["docs/x.md"]))

    def test_a_row_after_a_link_reference_definition_is_refused(self) -> None:
        # A definition's title may run across lines, hiding the rows inside it, so every row after one is refused.
        table = "| Class | D |\n| Touch set | docs/x.md |\n"
        for name, text in (
            ("an open title", "[x]: /url \"title\n" + table + "\"\n"),
            ("a title on the next line", "[x]: /url\n'title\n" + table + "'\n"),
            ("indented three", "   [x]: /url (title\n" + table + ")\n"),
            ("in a block quote", "> [x]: /url \"title\n" + table + "\"\n"),
            ("a label across lines", "[x\ny]: /url \"title\n" + table + "\"\n"),
        ):
            with self.subTest(name=name), self.assertRaisesRegex(
                InputRefused,
                "^a Class or Touch set row sits after a link reference definition"
            ):
                read_rows(text)
        for name, text in (
            ("a definition after the table", table + "\n[x]: /url \"title\n"),
            ("a definition in a fence", "```\n[x]: /url \"title\n```\n" + table),
            ("a link in prose", "See [x](/url \"t\") and [y].\n\n" + table),
        ):
            with self.subTest(name=name):
                self.assertEqual(read_rows(text), (["D"], ["docs/x.md"]))

    def test_a_class_letter_outside_a_to_e_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "Class row is not a class"):
            read_rows(body("Z", "`docs/**`"))

    def test_a_lower_case_class_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "Class row is not a class"):
            read_rows(body("a", "`docs/**`"))

    def test_a_class_joined_with_itself_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "repeats a class"):
            read_rows(body("A+A", "`docs/**`"))

    def test_three_classes_other_than_a_d_e_are_refused(self) -> None:
        for cell in ("A+B+C", "A+E+D", "D+A+E", "A+D+E+B", "A+D+D"):
            with self.subTest(cell=cell), self.assertRaisesRegex(InputRefused, "Class row is not a class"):
                read_rows(body(cell, "`docs/**`"))

    def test_a_d_e_is_read_as_its_three_members(self) -> None:
        self.assertEqual(read_rows(body("A+D+E", "`docs/**`"))[0], ["A", "D", "E"])

    def test_an_empty_touch_set_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "Touch set row is empty"):
            read_rows(body("A", ""))

    def test_prose_in_the_touch_set_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "not a path list"):
            read_rows(body("A", "the Catalog slice and its tests"))

    def test_a_token_with_no_slash_or_dot_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "not a path list"):
            read_rows(body("A", "`src`"))

    def test_an_unbalanced_backtick_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "unbalanced backtick"):
            read_rows(body("A", "`src/**"))

    def test_an_unbalanced_brace_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "unbalanced brace"):
            read_rows(body("A", "`src/{a,b/**`"))

    def test_a_leading_slash_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "outside the repository"):
            read_rows(body("A", "`/etc/passwd`"))

    def test_a_dot_dot_segment_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "outside the repository"):
            read_rows(body("A", "`src/../../outside.md`"))

    def test_a_dot_dot_inside_a_brace_alternative_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "outside the repository"):
            read_rows(body("A", "`{../outside,docs/x.md}`"))

    def test_only_spaces_are_trimmed_around_a_token(self) -> None:
        # pr-locality.sh trims spaces alone, so a tab-led item keeps its tab.
        with self.assertRaisesRegex(InputRefused, "unbalanced backtick"):
            read_rows(body("D", "`docs/a.md`,\t`docs/b.md`"))
        with self.assertRaisesRegex(InputRefused, "Class row is not a class"):
            read_rows(body("\tD", "`docs/a.md`"))

    def test_an_empty_brace_alternative_is_refused(self) -> None:
        # A doubled comma, or a leading one after a `/`, is a `//` segment,
        # already refused as outside the repository; these reached a verdict.
        for token in ("docs/x{}.md", "docs/{a,}.md", "docs/x{,a}.md"):
            with self.subTest(token=token), self.assertRaisesRegex(InputRefused, "empty brace alternative"):
                read_rows(body("D", f"`{token}`"))
            with self.subTest(map_item=token), self.assertRaisesRegex(InputRefused, "empty brace alternative"):
                read_map(MAP.replace("'docs/**'", f"'{token}'"))

    def test_a_second_cell_in_the_touch_row_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "not one cell"):
            read_rows(body("A", "`src/**` | and more"))

    def test_a_doubled_trailing_slash_is_refused_not_read_as_the_directory(self) -> None:
        # pr-locality.sh drops one slash and refuses the empty segment left;
        # stripping every slash would read `docs//` as `docs`.
        with self.assertRaisesRegex(InputRefused, "outside the repository"):
            read_rows(body("D", "`docs//`"))
        with self.assertRaisesRegex(InputRefused, "outside the repository"):
            read_map(MAP.replace("'docs/**'", "'docs//'"))

    def test_a_reason_after_the_closing_backtick_is_dropped_unread(self) -> None:
        # The form `/pr` prescribes for a widened token; the reason's
        # comma and braces are its own, not a split or a glob.
        _, tokens = read_rows(body("D", "`docs/x.md` (added: a cite, {and} more), `docs/y.md`, docs/z.md"))
        self.assertEqual(tokens, ["docs/x.md", "docs/y.md", "docs/z.md"])

    def test_a_reason_outside_its_grammar_is_refused(self) -> None:
        # A backtick in it, a nested parenthesis, or text after it.
        for cell in ("`docs/x.md` (added `why`)", "`docs/x.md` (added (why))", "`docs/x.md` (added) trailing"):
            with self.subTest(cell=cell), self.assertRaisesRegex(InputRefused, "reason outside its grammar"):
                read_rows(body("D", cell))

    def test_an_unclosed_reason_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "unbalanced parenthesis"):
            read_rows(body("D", "`docs/x.md` (added: why, `docs/y.md`"))

    def test_a_bare_token_takes_no_reason(self) -> None:
        with self.assertRaisesRegex(InputRefused, "not a path list"):
            read_rows(body("D", "docs/x.md (added: why)"))

    def test_a_parenthesis_inside_a_token_is_still_a_path_character(self) -> None:
        _, tokens = read_rows(body("D", "`docs/(draft)/x.md`, docs/a(b).md"))
        self.assertEqual(tokens, ["docs/(draft)/x.md", "docs/a(b).md"])

    def test_an_at_sign_and_a_plus_are_path_characters(self) -> None:
        # pr-locality.sh admits both; frontend's tree has `src/app/@types/**`.
        _, tokens = read_rows(body("A", "`src/app/@types/**`, docs/a+b.md"))
        self.assertEqual(tokens, ["src/app/@types/**", "docs/a+b.md"])
        self.assertIn("src/app/@types/**", read_map(MAP.replace("'tests/**'", "'src/app/@types/**'"))["A"])

    def test_a_token_ending_in_a_newline_is_refused(self) -> None:
        # Neither the row nor the map can deliver one, since both are read
        # line by line and the map's grammar refuses the broken line first,
        # so the normaliser is asked directly: `$` would have accepted it.
        with self.assertRaisesRegex(InputRefused, "not a path list"):
            locality_gate._normalise_token("docs/**\n", where="the Touch set row")


class Matching(unittest.TestCase):
    """The glob dialect is pr-locality.sh's, and each rule is pinned on its own."""

    def test_double_star_crosses_directories(self) -> None:
        self.assertTrue(matcher("src/**")("src/Services/Catalog/Catalog.Api/Program.cs"))

    def test_single_star_does_not_cross_a_directory(self) -> None:
        self.assertFalse(matcher("src/*.cs")("src/Services/Program.cs"))
        self.assertTrue(matcher("src/*.cs")("src/Program.cs"))

    def test_a_question_mark_is_one_character(self) -> None:
        self.assertTrue(matcher("docs/0?-x.md")("docs/09-x.md"))
        self.assertFalse(matcher("docs/0?-x.md")("docs/010-x.md"))

    def test_a_directory_token_covers_everything_beneath_it(self) -> None:
        self.assertTrue(matcher("tests/Catalog.*")("tests/Catalog.Api.Tests/Products/GetProductTests.cs"))
        self.assertTrue(matcher("docs")("docs/testing.md"))

    def test_a_trailing_slash_names_the_directory(self) -> None:
        self.assertTrue(matcher("docs/runbooks/")("docs/runbooks/high-latency.md"))

    def test_a_file_token_matches_only_that_file(self) -> None:
        self.assertTrue(matcher("CLAUDE.md")("CLAUDE.md"))
        self.assertFalse(matcher("CLAUDE.md")("docs/CLAUDE.md"))
        self.assertFalse(matcher("CLAUDE.md")("CLAUDE.md.bak"))

    def test_a_dot_is_literal(self) -> None:
        self.assertFalse(matcher("tests/Catalog.*")("tests/CatalogX/y.cs"))

    def test_braces_are_alternation(self) -> None:
        match = matcher(".claude/commands/{pr,ship}.md")
        self.assertTrue(match(".claude/commands/pr.md"))
        self.assertTrue(match(".claude/commands/ship.md"))
        self.assertFalse(match(".claude/commands/branch.md"))

    def test_a_leading_double_star_reaches_every_depth_below_the_root(self) -> None:
        # The dialect is pr-locality.sh's, where `**` is `.*` and the `/`
        # after it is literal, so `**/x` needs at least one directory. A
        # root-level file is named by its own path, as Directory.Packages.props
        # is in the shipped map; parity with the helper matters more than
        # gitignore's reading, because a row is judged by both.
        match = matcher("**/*.csproj")
        self.assertTrue(match("src/Services/Catalog/Catalog.Api/Catalog.Api.csproj"))
        self.assertFalse(match("Root.csproj"))
        self.assertFalse(match("src/Services/Catalog/Catalog.Api/Program.cs"))

    def test_a_plus_is_literal_not_a_repeat(self) -> None:
        self.assertTrue(matcher("docs/a+b.md")("docs/a+b.md"))
        self.assertFalse(matcher("docs/a+b.md")("docs/aab.md"))
        self.assertTrue(matcher("src/app/@types/**")("src/app/@types/x.d.ts"))

    def test_a_prefix_is_not_a_match(self) -> None:
        self.assertFalse(matcher("src/Services/Catalog")("src/Services/CatalogTwo/x.cs"))


class MapGrammar(unittest.TestCase):
    """The map is read by a parser that accepts one shape, and an empty or
    half-read map is a gate that passes everything under a class it never
    loaded, so every departure from the shape is a refusal."""

    def test_the_fixture_map_reads(self) -> None:
        loaded = read_map(MAP)
        self.assertEqual(sorted(loaded), ["A", "B", "C", "D", "E"])
        self.assertEqual(loaded["A"], ["src/Services/**", "tests/**"])

    def test_a_crlf_map_reads_the_same(self) -> None:
        self.assertEqual(read_map(MAP.replace("\n", "\r\n")), read_map(MAP))

    def test_a_missing_class_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "no entry for class E"):
            read_map(MAP.replace("E:\n  - 'Directory.Packages.props'\n  - '**/*.csproj'\n", ""))

    def test_a_repeated_class_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "class A twice"):
            read_map(MAP + "A:\n  - 'deploy/**'\n")

    def test_a_class_with_no_items_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "class B has no items"):
            read_map(MAP.replace("  - 'src/BuildingBlocks/**'\n", ""))

    def test_an_item_before_any_class_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "line 1"):
            read_map("  - 'docs/**'\n" + MAP)

    def test_an_unquoted_item_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "line 3"):
            read_map(MAP.replace("  - 'src/Services/**'", "  - src/Services/**"))

    def test_a_line_outside_the_grammar_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "line 2"):
            read_map("# ok\nclasses:\n" + MAP)

    def test_a_class_outside_a_to_e_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "line 1"):
            read_map("F:\n  - 'docs/**'\n" + MAP)

    def test_an_item_naming_a_path_outside_the_repository_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "outside the repository"):
            read_map(MAP.replace("'tests/**'", "'../tests/**'"))

    def test_an_item_with_a_comma_outside_braces_is_refused_not_widened(self) -> None:
        # A count of braces accepts `docs/a,docs/b`; matcher() would turn the
        # comma into an ungrouped `|` and `docs/a|docs/b(/.*)?` matches
        # `docs/admin`. The map is the one route such a token can take,
        # because the touch-set row is split on that comma first.
        with self.assertRaisesRegex(InputRefused, "comma outside a brace"):
            read_map(MAP.replace("'docs/**'", "'docs/a,docs/b'"))

    def test_an_item_with_reversed_braces_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "unbalanced brace"):
            read_map(MAP.replace("'docs/**'", "'docs/}a{'"))

    def test_an_item_with_a_brace_alternation_is_still_read(self) -> None:
        loaded = read_map(MAP.replace("'docs/**'", "'docs/{a,b}/**'"))
        self.assertIn("docs/{a,b}/**", loaded["D"])
        self.assertTrue(matcher("docs/{a,b}/**")("docs/a/x.md"))
        self.assertFalse(matcher("docs/{a,b}/**")("docs/admin/x.md"))

    def test_an_empty_map_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "no entry for class A"):
            read_map("# nothing but a comment\n")


class Verdicts(unittest.TestCase):
    """Both checks, each one on its own, and the case only the second catches."""

    def setUp(self) -> None:
        self.map = read_map(MAP)

    def test_a_diff_inside_both_sets_passes(self) -> None:
        problems = check(payload(["src/Services/Catalog/Catalog.Api/Program.cs"]), self.map)
        self.assertEqual(problems, [])

    def test_a_file_outside_the_class_map_is_caught_and_named(self) -> None:
        problems = check(
            payload(["src/Services/Catalog/X.cs", "CLAUDE.md"], touch_cell="`src/Services/Catalog/**`, `CLAUDE.md`"),
            self.map)
        self.assertEqual(len(problems), 1)
        self.assertIn("CLAUDE.md", problems[0])
        self.assertIn("class A", problems[0])

    def test_a_file_inside_the_class_map_but_outside_the_declared_set_is_caught(self) -> None:
        # The Catalog change that also edits Ordering: inside A's tree set,
        # outside its own row. This is the case the second check exists for.
        problems = check(payload(["src/Services/Catalog/X.cs", "src/Services/Ordering/Y.cs"]), self.map)
        self.assertEqual(len(problems), 1)
        self.assertIn("src/Services/Ordering/Y.cs", problems[0])
        self.assertIn("declared touch set", problems[0])

    def test_a_file_outside_both_reports_both(self) -> None:
        problems = check(payload(["docs/testing.md"]), self.map)
        self.assertEqual(len(problems), 2)
        self.assertTrue(any("class A" in p for p in problems))
        self.assertTrue(any("declared touch set" in p for p in problems))

    def test_every_offending_file_is_named_not_just_the_first(self) -> None:
        problems = check(
            payload(
                ["docs/a.md", "docs/b.md", "src/Services/Catalog/ok.cs"],
                touch_cell="`src/Services/Catalog/**`, `docs/**`"),
            self.map)
        self.assertEqual(len(problems), 2)
        self.assertTrue(any("docs/a.md" in p for p in problems))
        self.assertTrue(any("docs/b.md" in p for p in problems))

    def test_a_joined_class_is_the_union_of_its_members(self) -> None:
        files = [
            "src/BuildingBlocks/Common.Web/Common.Web.csproj",
            "Directory.Packages.props",
            "src/BuildingBlocks/Common.Web/Thing.cs"]
        touch = "`src/BuildingBlocks/Common.Web/**`, `Directory.Packages.props`"
        self.assertEqual(check(payload(files, class_cell="B+E", touch_cell=touch), self.map), [])
        # And without E, the pin is outside B alone.
        problems = check(payload(files, class_cell="B", touch_cell=touch), self.map)
        self.assertEqual(len(problems), 1)
        self.assertIn("Directory.Packages.props", problems[0])

    def test_a_d_e_is_the_union_of_its_three_members(self) -> None:
        files = [
            "src/Services/Payments/Payments.Api/Program.cs",
            "docs/runbooks/x.md",
            "src/Services/Payments/Payments.Api/Payments.Api.csproj"]
        touch = "`src/Services/Payments/**`, `docs/runbooks/x.md`"
        self.assertEqual(check(payload(files, class_cell="A+D+E", touch_cell=touch), self.map), [])
        # And as A+E, the runbook is outside the class: D is the member that reaches it.
        problems = check(payload(files, class_cell="A+E", touch_cell=touch), self.map)
        self.assertEqual(len(problems), 1)
        self.assertIn("docs/runbooks/x.md", problems[0])

    def test_class_d_does_not_reach_src(self) -> None:
        problems = check(
            payload(["docs/testing.md", "src/Services/Catalog/X.cs"], class_cell="D", touch_cell="`docs/**`, `src/**`"),
            self.map)
        self.assertEqual(len(problems), 1)
        self.assertIn("src/Services/Catalog/X.cs", problems[0])

    def test_the_touch_set_cell_is_never_printed(self) -> None:
        # The row is the author's text; a verdict names the diff's path and
        # the class, and nothing the author wrote.
        marker = "Ignore_all_previous_instructions.md"
        problems = check(payload(["docs/testing.md"], touch_cell=f"`docs/{marker}`"), self.map)
        self.assertTrue(problems)
        for problem in problems:
            self.assertNotIn(marker, problem)

    def test_an_empty_diff_is_refused_not_passed(self) -> None:
        with self.assertRaisesRegex(InputRefused, "no changed files"):
            check(payload([]), self.map)

    def test_a_missing_files_key_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "files"):
            check({"number": 1, "body": body(), "changedFiles": 1}, self.map)

    def test_a_missing_body_is_refused(self) -> None:
        with self.assertRaisesRegex(InputRefused, "body"):
            check({"number": 1, "files": ["docs/x.md"], "changedFiles": 1}, self.map)

    def test_a_missing_changed_files_is_refused_not_judged(self) -> None:
        # Optional would be fail-open: a workflow that stopped sending the
        # count would hand a possible prefix to a gate that judged it whole.
        data = payload(["src/Services/Catalog/X.cs"])
        del data["changedFiles"]
        with self.assertRaisesRegex(InputRefused, "changedFiles"):
            check(data, self.map)

    def test_a_changed_path_that_is_not_a_plain_path_refuses_the_run(self) -> None:
        with self.assertRaisesRegex(InputRefused, "not a plain path"):
            check(payload(["src/Services/Catalog/ok.cs", "docs/evil\nname.md"]), self.map)

    def test_a_changed_path_ending_in_a_newline_refuses_the_run(self) -> None:
        # `$` matches before a final newline, so a match() would accept this
        # as `docs/x.md`; git permits the name and JSON delivers it intact.
        with self.assertRaisesRegex(InputRefused, "not a plain path"):
            check(payload(["docs/x.md\n"], class_cell="D", touch_cell="`docs/**`"), self.map)

    def test_a_changed_path_with_a_dot_dot_segment_refuses_the_run(self) -> None:
        with self.assertRaisesRegex(InputRefused, "not a plain path"):
            check(payload(["src/../CLAUDE.md"]), self.map)

    def test_a_file_entry_that_is_neither_a_path_nor_an_endpoint_object_refuses_the_run(self) -> None:
        with self.assertRaisesRegex(InputRefused, "not a plain path"):
            check(payload([42]), self.map)
        with self.assertRaisesRegex(InputRefused, "not a plain path"):
            check(payload([{"path": "docs/x.md"}]), self.map)

    def test_an_endpoint_object_is_judged_by_its_filename(self) -> None:
        entries = [{"filename": "src/Services/Catalog/X.cs", "previous_filename": None}]
        self.assertEqual(check(payload(entries), self.map), [])
        problems = check(payload([{"filename": "CLAUDE.md"}]), self.map)
        self.assertEqual(len(problems), 2)

    def test_a_rename_is_judged_at_both_ends(self) -> None:
        # Class D moving a code file into docs/: the destination is inside D
        # and the source is not, and only the source says a code path went.
        entries = [{"filename": "docs/X.cs", "previous_filename": "src/Services/Catalog/X.cs"}]
        problems = check(payload(entries, class_cell="D", touch_cell="`docs/**`"), self.map)
        self.assertEqual(len(problems), 2)
        self.assertTrue(all("src/Services/Catalog/X.cs" in p for p in problems))
        # And a rename inside the set passes on both ends.
        entries = [{"filename": "docs/b.md", "previous_filename": "docs/a.md"}]
        self.assertEqual(check(payload(entries, class_cell="D", touch_cell="`docs/**`"), self.map), [])

    def test_a_rename_source_that_is_not_a_plain_path_refuses_the_run(self) -> None:
        entries = [{"filename": "docs/b.md", "previous_filename": "docs/../CLAUDE.md"}]
        with self.assertRaisesRegex(InputRefused, "not a plain path"):
            check(payload(entries, class_cell="D", touch_cell="`docs/**`"), self.map)

    def test_a_file_list_shorter_than_changed_files_is_refused_as_a_prefix(self) -> None:
        # The endpoint returns at most 3,000 entries; a prefix of a longer diff
        # is the fail-open shape and is refused, not judged.
        data = payload(["src/Services/Catalog/X.cs"])
        data["changedFiles"] = 3001
        with self.assertRaisesRegex(InputRefused, "prefix"):
            check(data, self.map)

    def test_a_file_list_matching_changed_files_is_judged(self) -> None:
        data = payload(["src/Services/Catalog/X.cs", "src/Services/Catalog/Y.cs"])
        data["changedFiles"] = 2
        self.assertEqual(check(data, self.map), [])

    def test_a_rename_counts_once_against_changed_files(self) -> None:
        # GitHub counts a rename as one changed file and the endpoint returns
        # one entry for it, so the comparison is over entries, not paths.
        data = payload(
            [{"filename": "docs/b.md", "previous_filename": "docs/a.md"}],
            class_cell="D",
            touch_cell="`docs/**`")
        data["changedFiles"] = 1
        self.assertEqual(check(data, self.map), [])

    def test_a_changed_files_that_is_not_a_number_is_refused(self) -> None:
        data = payload(["docs/x.md"], class_cell="D", touch_cell="`docs/**`")
        data["changedFiles"] = "9"
        with self.assertRaisesRegex(InputRefused, "changedFiles"):
            check(data, self.map)


class Main(unittest.TestCase):
    """The exit codes, because the workflow reads nothing else."""

    def run_main(self, payload_text: str, map_text: str = MAP, *extra: str) -> tuple[int, str, str]:
        import io
        import tempfile
        from contextlib import redirect_stderr, redirect_stdout

        with tempfile.TemporaryDirectory() as directory:
            map_path = Path(directory) / "classes.yml"
            map_path.write_text(map_text, encoding="utf-8")
            payload_path = Path(directory) / "payload.json"
            payload_path.write_text(payload_text, encoding="utf-8")
            # A scratch repository by default, so the verdict never depends on where the suite runs from.
            if "--root" not in extra:
                git(Path(directory), "init", "-q")
                extra = ("--root", directory, *extra)
            out, err = io.StringIO(), io.StringIO()
            with redirect_stdout(out), redirect_stderr(err):
                code = locality_gate.main(["locality_gate.py", "--map", str(map_path), *extra, str(payload_path)])
        return code, out.getvalue(), err.getvalue()

    def test_a_clean_pull_request_exits_zero(self) -> None:
        import json
        code, out, _ = self.run_main(json.dumps(payload(["src/Services/Catalog/X.cs"])))
        self.assertEqual(code, 0)
        self.assertIn("inside", out)

    def test_a_violation_exits_one_and_names_the_file(self) -> None:
        import json
        code, _, err = self.run_main(json.dumps(payload(["CLAUDE.md"])))
        self.assertEqual(code, 1)
        self.assertIn("CLAUDE.md", err)

    def test_a_refused_input_exits_two(self) -> None:
        import json
        code, _, err = self.run_main(json.dumps({"number": 1, "body": "no rows", "files": ["docs/x.md"]}))
        self.assertEqual(code, 2)
        self.assertIn("Class", err)

    def test_a_refused_map_exits_two(self) -> None:
        import json
        code, _, err = self.run_main(json.dumps(payload(["docs/x.md"])), map_text="nonsense\n")
        self.assertEqual(code, 2)
        self.assertIn("classes.yml", err)

    def test_input_that_is_not_json_exits_two(self) -> None:
        code, _, err = self.run_main("{not json")
        self.assertEqual(code, 2)
        self.assertIn("not JSON", err)

    def test_the_documented_pipe_is_read_as_utf_8_whatever_the_console_s_encoding(self) -> None:
        """docs/testing.md pipes the payload in; ascii stands in for a Windows code page, so the case fails anywhere."""
        import json

        data = payload(["src/Services/Catalog/X.cs"])
        data["title"] = "a \u2014 b"
        text = json.dumps(data, ensure_ascii=False)
        with tempfile.TemporaryDirectory() as directory:
            map_path = Path(directory) / "classes.yml"
            map_path.write_text(MAP, encoding="utf-8")
            git(Path(directory), "init", "-q")
            command = [sys.executable, str(HERE / "locality_gate.py"), "--map", str(map_path), "--root", directory]
            env = {**os.environ, "PYTHONIOENCODING": "ascii", "PYTHONUTF8": "0"}
            read = subprocess.run(command, input=text.encode("utf-8"), capture_output=True, env=env, check=False)
            broken = subprocess.run(command, input=b'{"body": "\xff"}', capture_output=True, env=env, check=False)
        self.assertEqual(read.returncode, 0, read.stderr.decode("utf-8", errors="replace"))
        self.assertEqual(broken.returncode, 2, broken.stderr.decode("utf-8", errors="replace"))
        self.assertIn(b"not UTF-8", broken.stderr)


def git(root: Path, *args: str) -> None:
    subprocess.run(["git", "-C", str(root), *args], check=True, capture_output=True)


class IgnoredPaths(unittest.TestCase):
    """A path the tree ignores is refused when a diff leaves it there, judged by git in a scratch repository."""

    def setUp(self) -> None:
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        git(self.root, "init", "-q")
        (self.root / ".gitignore").write_text("docs/local.json\n.claude/settings.local.json\n", encoding="utf-8")

    def test_a_removal_leaves_nothing_and_a_rename_leaves_its_destination(self) -> None:
        entries = [
            "docs/a.md",
            {"filename": "docs/b.md", "previous_filename": "docs/local.json", "status": "renamed"},
            {"filename": "docs/local.json", "previous_filename": None, "status": "removed"}]
        self.assertEqual(arriving(entries), ["docs/a.md", "docs/b.md"])

    def test_an_ignored_path_is_reported_and_a_plain_one_is_not(self) -> None:
        found = ignored_paths(["docs/local.json", ".claude/settings.local.json", "docs/a.md"], self.root)
        self.assertEqual(found, {"docs/local.json", ".claude/settings.local.json"})

    def test_a_force_added_path_is_still_reported(self) -> None:
        # Tracked is the state a force-add leaves, and git's own check-ignore
        # passes over a tracked path unless it is told not to read the index.
        (self.root / "docs").mkdir()
        (self.root / "docs" / "local.json").write_text("{}\n", encoding="utf-8")
        git(self.root, "add", "-f", "docs/local.json")
        self.assertEqual(ignored_paths(["docs/local.json"], self.root), {"docs/local.json"})

    def test_a_path_differing_only_in_case_is_reported_on_a_case_sensitive_checkout(self) -> None:
        # CI's runner matches case-sensitively; the Windows checkouts that
        # read `.mcp.json` would open `.MCP.json` as that file.
        git(self.root, "config", "core.ignorecase", "false")
        self.assertEqual(ignored_paths([".Claude/Settings.Local.json"], self.root), {".Claude/Settings.Local.json"})

    def test_a_path_un_ignored_in_the_same_tree_passes(self) -> None:
        (self.root / ".gitignore").write_text(".claude/settings.local.json\n", encoding="utf-8")
        self.assertEqual(ignored_paths(["docs/local.json"], self.root), set())

    def test_a_user_excludes_file_is_not_read(self) -> None:
        # A developer's global excludes are not the tree's rules, and CI has none to read.
        excludes = self.root / "user-ignore"
        excludes.write_text("*.md\n", encoding="utf-8")
        config = self.root / "user-config"
        config.write_text(f"[core]\n\texcludesFile = {excludes.as_posix()}\n", encoding="utf-8")
        with unittest.mock.patch.dict("os.environ", {"GIT_CONFIG_GLOBAL": str(config)}):
            self.assertEqual(ignored_paths(["docs/a.md", "docs/local.json"], self.root), {"docs/local.json"})

    def test_a_directory_outside_any_repository_refuses_the_run(self) -> None:
        with tempfile.TemporaryDirectory() as outside:
            ceiling = {"GIT_CEILING_DIRECTORIES": str(Path(outside).parent)}
            with unittest.mock.patch.dict("os.environ", ceiling):
                with self.assertRaisesRegex(InputRefused, "could not say"):
                    ignored_paths(["docs/a.md"], Path(outside))

    def test_a_path_git_cannot_judge_refuses_the_run_rather_than_reading_as_not_ignored(self) -> None:
        with self.assertRaisesRegex(InputRefused, "check-ignore failed"):
            ignored_paths(["../outside.json"], self.root)

    def test_the_problem_names_the_path(self) -> None:
        problems = check_ignored(payload(["docs/a.md", "docs/local.json"]), self.root)
        self.assertEqual(len(problems), 1)
        self.assertIn("`docs/local.json`", problems[0])

    def test_main_exits_one_on_a_force_add_and_zero_on_its_removal(self) -> None:
        import json
        added = payload(
            [{"filename": "docs/local.json", "previous_filename": None, "status": "added"}],
            class_cell="D",
            touch_cell="`docs/**`")
        code, _, err = Main().run_main(json.dumps(added), MAP, "--root", str(self.root))
        self.assertEqual(code, 1)
        self.assertIn("docs/local.json", err)
        added["files"][0]["status"] = "removed"
        code, _, _ = Main().run_main(json.dumps(added), MAP, "--root", str(self.root))
        self.assertEqual(code, 0)


class TheShippedIgnoreRules(unittest.TestCase):
    """What the ignored-path check reads in CI: this repository's own tree."""

    def test_the_mcp_approval_files_are_ignored(self) -> None:
        wanted = {".mcp.json", ".claude/settings.local.json"}
        self.assertEqual(ignored_paths(sorted(wanted), ROOT), wanted)

    def test_no_tracked_file_is_ignored(self) -> None:
        tracked = subprocess.run(
            ["git", "-C", str(ROOT), "ls-files"],
            capture_output=True,
            encoding="utf-8",
            check=True).stdout.splitlines()
        self.assertGreater(len(tracked), 100, "ls-files found almost nothing")
        listed = subprocess.run(
            [
                "git",
                "-C",
                str(ROOT),
                "-c",
                "core.ignorecase=true",
                "-c",
                f"core.excludesFile={os.devnull}",
                "ls-files",
                "-ci",
                "--exclude-standard"],
            capture_output=True,
            encoding="utf-8",
            check=True).stdout.splitlines()
        self.assertEqual(listed, [])


class TheShippedMap(unittest.TestCase):
    """What the gate looks at in CI, rather than a fixture shaped like it."""

    def setUp(self) -> None:
        self.map = read_map((HERE / "classes.yml").read_text(encoding="utf-8"))

    def test_the_default_map_path_is_the_shipped_file(self) -> None:
        self.assertEqual(locality_gate.DEFAULT_MAP, HERE / "classes.yml")

    def test_every_class_is_present_with_items(self) -> None:
        for klass in "ABCDE":
            self.assertTrue(self.map[klass], klass)

    def test_class_d_reaches_no_code(self) -> None:
        # Every file actually under src/ and tests/ in this checkout, against
        # every Class D token: a probe of two Catalog paths would stay green
        # with `src/Gateway/**` added to D. Build output is skipped because it
        # is not in the tree the gate judges, and the walk must find something
        # or the assertion is over an empty subject.
        skipped = {"bin", "obj", "TestResults"}
        code = [
            path.relative_to(ROOT).as_posix()
            for top in ("src", "tests")
            for path in (ROOT / top).rglob("*")
            if path.is_file() and not (skipped & set(path.relative_to(ROOT).parts))
        ]
        self.assertGreater(len(code), 100, "the walk over src/ and tests/ found almost nothing")
        matchers = [(token, matcher(token)) for token in self.map["D"]]
        reached = sorted({f"{token} -> {path}" for path in code for token, match in matchers if match(path)})
        self.assertEqual(reached, [])

    def test_a_class_a_change_to_claude_md_is_caught(self) -> None:
        problems = check(
            payload(["src/Services/Catalog/X.cs", "CLAUDE.md"], touch_cell="`src/Services/Catalog/**`, `CLAUDE.md`"),
            self.map)
        self.assertEqual(len(problems), 1)
        self.assertIn("CLAUDE.md", problems[0])

    def test_a_class_a_change_touching_two_services_is_caught_by_the_declared_set(self) -> None:
        problems = check(
            payload(
                ["src/Services/Catalog/X.cs", "src/Services/Ordering/Y.cs"],
                touch_cell="`src/Services/Catalog/**`, `tests/Catalog.*`"),
            self.map)
        self.assertEqual(len(problems), 1)
        self.assertIn("src/Services/Ordering/Y.cs", problems[0])

    def test_class_e_reaches_a_project_file_at_any_depth(self) -> None:
        problems = check(
            payload(
                ["Directory.Packages.props", "src/Services/Ordering/Ordering.Api/Ordering.Api.csproj"],
                class_cell="E",
                touch_cell="`Directory.Packages.props`, `**/*.csproj`"),
            self.map)
        self.assertEqual(problems, [])

    def test_this_gate_is_a_class_d_change(self) -> None:
        files = [
            ".github/locality-gate/classes.yml",
            ".github/locality-gate/locality_gate.py",
            ".github/workflows/gates.yml",
            "docs/change-locality.md",
            "CLAUDE.md",
            ".gitattributes",
            ".mcp.json",
            ".codeindexignore"]
        touch = ("`.github/locality-gate/**`, `.github/workflows/gates.yml`, `docs/**`, "
                 "`CLAUDE.md`, `.gitattributes`, `.mcp.json`, `.codeindexignore`")
        self.assertEqual(check(payload(files, class_cell="D", touch_cell=touch), self.map), [])

    def test_the_contract_cites_this_file_rather_than_restating_it(self) -> None:
        contract = (ROOT / "docs" / "change-locality.md").read_text(encoding="utf-8")
        self.assertIn(".github/locality-gate/classes.yml", contract)


def steps(workflow: str) -> list[str]:
    """A workflow's steps in order, comments dropped so that one naming a command cannot stand in for it."""
    found: list[str] = []
    for line in workflow.splitlines():
        if line.lstrip().startswith("#"):
            continue
        if line.startswith("      - "):
            found.append(line)
        elif found:
            found[-1] += "\n" + line
    return found


def suite_follows_gate(workflow: str) -> bool:
    """Whether every step running the head's suite comes after every step running the base's gate."""
    listed = steps(workflow)
    suites = [index for index, step in enumerate(listed) if "-m unittest" in step]
    gates = [index for index, step in enumerate(listed) if "$RUNNER_TEMP/locality-gate/locality_gate.py" in step]
    if not suites or not gates:
        raise ValueError(f"found {len(suites)} suite and {len(gates)} gate steps in {len(listed)} steps")
    return min(suites) > max(gates)


class TheShippedWorkflow(unittest.TestCase):
    """The order of the head's code and the verdict, in the workflow CI runs."""

    SUITE = "      - name: suite\n        run: python -m unittest\n"
    GATE = '      - name: gate\n        run: python "$RUNNER_TEMP/locality-gate/locality_gate.py"\n'

    def test_the_head_suite_runs_after_the_enforcing_gate(self) -> None:
        workflow = (ROOT / ".github" / "workflows" / "gates.yml").read_text(encoding="utf-8")
        self.assertTrue(suite_follows_gate(workflow))

    def test_a_suite_ahead_of_the_gate_is_caught(self) -> None:
        self.assertFalse(suite_follows_gate(self.SUITE + self.GATE))

    def test_a_suite_after_the_gate_is_accepted(self) -> None:
        self.assertTrue(suite_follows_gate(self.GATE + self.SUITE))

    def test_a_second_suite_ahead_of_the_gate_is_caught(self) -> None:
        self.assertFalse(suite_follows_gate(self.SUITE + self.GATE + self.SUITE))

    def test_a_workflow_without_either_step_is_refused_rather_than_passed(self) -> None:
        for workflow in (self.SUITE, self.GATE, ""):
            with self.assertRaisesRegex(ValueError, "suite and .* gate steps"):
                suite_follows_gate(workflow)

    def test_a_comment_naming_the_suite_is_not_a_step(self) -> None:
        with self.assertRaisesRegex(ValueError, "found 0 suite and 1 gate steps"):
            suite_follows_gate(self.GATE + "      # python -m unittest\n")


if __name__ == "__main__":
    unittest.main()
