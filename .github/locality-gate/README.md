# The locality gate

**The claim: a pull request's diff sits inside the change class its body
declares, and inside the touch set it declares, and leaves no path in the
tree that the tree's own `.gitignore` excludes.**
[`docs/change-locality.md`](../../docs/change-locality.md) §3 is the rule
for the first two; this gate is §3 enforced.

## What it reads

- The pull request body's `| Class |` and `| Touch set |` rows. A body
  without exactly one of each — or with a class letter outside A–E, a
  repeated member, or prose where a path list should be — is refused, not
  judged, and the refusal names the row and never prints its content,
  because the author is not a trusted party. A row inside a fenced code
  block, by CommonMark's fences, is an example rather than the declaration,
  and is skipped as `pr-locality.sh` skips it; a line ends at a line feed
  alone, and a body holding a carriage return outside a CRLF is refused,
  since GitHub and the helper would fence different lines. A row in a fence
  that opens after a list item, block quote or HTML block is refused rather
  than skipped: GitHub ends a fence in a list item when the list ends,
  which a line reader cannot follow; a
  block quote is refused too, as a precaution. So is any row after such a
  fence holding a line less indented than its opener, the closer
  included, since that line may stand outside the container, where GitHub
  ends the list and reads the next fence line as a new opener, showing the
  rows after it as code. A row or a fence line after
  an HTML comment left open is refused as well: a `<!--` outside a fence
  with no `-->` after it on its line leaves one open, and so does a `<?`,
  a `<!` before a letter or a `<![CDATA[` with no `>` after it, since
  CommonMark passes each through as raw HTML and the HTML parser drops it
  up to the first `>`: a DOCTYPE as a token ignored in the body, and the
  rest as comments, which GitHub's sanitiser strips.
  Every opener on the line is judged, not only the last. One left open is
  never closed, since whether a later closer ends it on GitHub turns on
  block or inline context and paragraph ends, which a line reader cannot
  tell. Such an opener inside a fence opened after a list item, block
  quote or HTML block leaves one open too, since GitHub may have ended
  that fence already. Backticks are not read as code spans here, so a
  quoted opener counts too.
  Outside a fence, a row after any other HTML block start is refused, an
  element, a closing tag, a processing instruction, a CDATA section or a
  declaration opening a line; an autolink such as `<https://x>` or
  `<a@b.c>` opening one starts none, since a name holding `:` or `@` is
  no tag name. A start is never closed, as an open comment
  is not, since GitHub folds a `<details>` and drops a `<script>` past
  blank lines. A tag opened mid-line counts as a start from the next line
  on when its `>` is not on its line outside quotes, since inline raw HTML
  lets a quoted attribute value run past it, or when it is an HTML element
  neither void nor known to show what it holds, such as `<details>` or
  `<script>`, or one carrying a `hidden` or `style` attribute, a slash
  before its `>` changing nothing, and its own
  `</name>`, nested ones of its name counted, does not follow it on the
  line outside another tag's quotes and outside a comment, with no
  backtick, backslash or link destination before it that could make it
  text, since GitHub
  may keep the element open past the paragraph. Any other element shows
  what it holds, so a generic type such as `IOptions<T>` in prose passes,
  and an autolink is no tag. A row after any line holding `]:` is refused
  too, since that may be a link reference
  definition, whose label and title CommonMark lets run across lines. A
  row the row patterns do not read is refused too, judged by its label's
  skeleton, the letters and digits the page would show, folded and
  case-free: indented, without its leading pipe, with a tab beside its
  label, in another case, with punctuation, marked up as emphasis, a code
  span, a link, a tag, a comment, an escape or a character reference, in
  an autolink such as `<Class:>`, whose text the page shows, in invisible
  or look-alike letters, or in a block quote or list item, since GitHub
  may still show it as the table while the rows read are elsewhere.
  A Cyrillic or Greek letter there is read by two lists in
  `locality_gate.py`: `_CONFUSABLE` gives the one label letter it draws as,
  and `_DRAWS_AS_NONE` names those that draw as none, so a word such as
  `Файлы` that merely has a label's length is no row. Any other non-ASCII
  letter counts as a look-alike, failing closed. The payload's
  `.claude/scripts/pr-locality.sh` refuses most of the forms above the same
  way. The known cases only this gate refuses, where the helper passes a
  body CI refuses, are:
  - a row after a fence opened after a list item, block quote or HTML block
    when a line less indented than its opener sits inside it;
  - a row in a fence after a line that opens with `<` and starts no block,
    such as an autolink, a lone `<` or a comment closed on its line;
  - a decoy label spelled by a character reference or a non-ASCII letter,
    in a tag whose quoted attribute holds `>`, or beside an autolink, as in
    `| <https://x.y>Class | E |`;
  - a decoy label that ends at a pipe other than the first unescaped one, as
    in `Class \| x | E |`;
  - a mid-line hiding tag that is self-closed, or one left open whose element
    is outside the helper's list of hiding elements, such as `<form>`;
  - a mid-line tag or a `]:` mark inside a code span.
- [`classes.yml`](classes.yml), the one place the class → tree-set map
  lives. The contract's table states each class in words and cites the file.
  It is read by a parser that accepts the one shape the file's header states
  and refuses the whole map on anything else, on the licence gate's
  stdlib-only terms.
- Every changed path, both ends of a rename included, from the paginated
  files endpoint, with GitHub's `changedFiles` count beside it: the endpoint
  stops at a ceiling however it is paginated, so a shorter list is refused as
  a prefix. A path that is not a plain path refuses the run, because a
  verdict with a line withheld reads as complete. Each entry's `status`
  rides along, so a removal is not read as a path the diff leaves behind.
- The checkout's `.gitignore` files, through `git check-ignore --no-index`
  run from the working directory, which in CI is the pull request's merge
  checkout. A user's global excludes file is not read; the checkout's own
  `.git/info/exclude` still is, since git has no switch that skips it.

## What it judges

**Every changed path twice**: against the declared class's set, and against
the declared touch set. The map cannot say "one service" and the row can — a
Catalog change that also edits Ordering is inside Class A's set and outside
its own row, and only the second check sees it. A `+`-joined class is the
union of its members' sets.

**Every path the diff leaves in the tree, against the ignore rules read
case-folded** as a Windows checkout reads them, because an ignored file is one
each checkout keeps for itself. A worktree has none of its own at the fork,
so a tracked copy is what it finds; `docs/harness-boundaries.md` names the
MCP approval files as the case. A deliberate change un-ignores the path in
the same pull request, where a reviewer sees the line move.

The glob dialect and the row grammar are `.claude/scripts/pr-locality.sh`'s,
so a row reads the same in the harness and in CI. The two are separate
implementations, and they must accept and refuse the same tokens. The
helper reads its own checkout's `classes.yml` too, where CI reads the base
branch tip's, so a review round's class verdict is this gate's only while the
branch's map matches that tip's: a pull request that edits it, or a branch
behind a base whose map has since moved, is judged in CI by the base copy;
`test_pr_helpers_backend.py` runs both on one payload.

The suite is negative cases with their positive controls, plus reads of the
shipped map, so the gate has been observed looking at the file CI hands it.

## How it runs

The `gates` job in [`gates.yml`](../workflows/gates.yml) runs the
pull-request gates as steps of one job, and that file owns how the
`locality-gate` check is opened and concluded. It has no path filter and runs
on `edited`, on the closure gate's argument: half of what it judges is the
body, which is edited without a push. A pull request that declares no class or
touch set stands down only where Dependabot opened it and every commit's
author and committer are Dependabot's; the opener alone is not enough, so a
human commit on a Dependabot branch is judged. **The gate and the map that
judge are read out of the base commit**, so a pull request cannot widen its
own class. A base with no gate script has no gate to run, so the gate is not
run, and the pull request that lands the gate is not judged by it. The
workflow file is still the branch's copy, as the closure gate's is.
**The suite runs after the verdicts are fixed.** Test code can write to
`$GITHUB_ENV` or `$GITHUB_PATH` or replace a tool on the runner, and every
later step inherits that, so a suite ahead of the gate could choose its
verdict with no workflow edit. A verdict once fixed is out of a later
step's reach, and `python -I` would leave a replaced `python`, `gh` or `jq` in
place, so the order is the control. `gates.yml` fixes each verdict before any
head suite runs; the suite's `TheShippedWorkflow` reads the narrower order,
every suite after the gate step in the file, and not where the verdict is
fixed. A red suite fails a job no ruleset requires, never the `locality-gate`
check.
`docs/testing.md` has the live invocation.
