"""A removed service's account out of the object store: Compose's, and the pair the deployed store is asked with.

ADR-447. The identity named as the service is goes from `s3.json`, with each policy no other identity names, its line of
`init.txt`, and its pair in `store_check.py`, in the workflow that hands the pair over and in the README's secrets.
"""

from __future__ import annotations

import json
import re
from pathlib import Path

from scaffold import Names, ScaffoldError, read, restore

STORE = "deploy/compose/object-store"
IDENTITIES = f"{STORE}/s3.json"
SCRIPT = f"{STORE}/init.txt"
CHECK = "deploy/objectstore/store_check.py"
WORKFLOW = ".github/workflows/object-store.yml"
NEEDS = "deploy/objectstore/README.md"


def without_store_account(repo_root: Path, names: Names) -> tuple[dict[str, str], list[str]]:
    """The edits, and the policy files that go."""
    if not (repo_root / IDENTITIES).is_file():
        return {}, []
    text, newline = read(repo_root, IDENTITIES)
    identities = json.loads(text)["identities"]
    policies = {
        policy: {one["name"] for one in identities if policy in one.get("policyNames", [])}
        for one in identities if one["name"] == names.lower for policy in one.get("policyNames", [])
    }
    # Cut as text, since the file keeps each credential on one line and a rewrite would not.
    block = re.compile(rf'    \{{\n      "name": "{names.lower}",\n(?:      .*\n)*    \}}(?P<comma>,?)\n')
    if (found := block.search(text)) is None:
        if any(one["name"] == names.lower for one in identities):
            raise ScaffoldError(f"{IDENTITIES}: the `{names.lower}` identity does not open and close on lines of its own")
        return {}, []
    before = text[:found.start()]
    if not found["comma"]:
        before = before.removesuffix(",\n") + "\n"
    edits = {IDENTITIES: restore(before + text[found.end():], newline)}
    lost = {policy for policy, held_by in policies.items() if held_by == {names.lower}}

    for relative, pattern in (
        (SCRIPT, rf"^s3\.policy -put -name (?:{'|'.join(map(re.escape, sorted(lost))) or '(?!)'}) "),
        (CHECK, rf'^    "{names.lower}": \("OBJECT_STORE_'),
        (WORKFLOW, rf"^ +OBJECT_STORE_{names.upper}_(?:ACCESS|SECRET)_KEY: "),
    ):
        if not (repo_root / relative).is_file():
            continue
        text, newline = read(repo_root, relative)
        lines = text.split("\n")
        kept = [line for line in lines if not re.match(pattern, line)]
        if len(kept) < len(lines):
            edits[relative] = restore("\n".join(kept), newline)
    if (repo_root / NEEDS).is_file():
        text, newline = read(repo_root, NEEDS)
        if (left := re.sub(rf"`OBJECT_STORE_{names.upper}_(?:ACCESS|SECRET)_KEY`, ", "", text)) != text:
            edits[NEEDS] = restore(left, newline)
    files = [f"{STORE}/policies/{policy}.json" for policy in sorted(lost)]
    return edits, [relative for relative in files if (repo_root / relative).is_file()]
