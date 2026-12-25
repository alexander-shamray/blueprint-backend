# ADR-386 — Visible text holds no unassigned code point, and a name the search cannot spell is skipped (#3008), amending ADR-216 and ADR-306

**Decision.** `VisibleText.Holds` refuses a code point Unicode assigns to
nothing, noncharacters such as U+FFFE among them, beside the categories
[ADR-216](ADR-216-the-visible-text-rule-is-held-in-common-domain-and-an-erasure-amendments-reason-is-held-to-it-2166-amending-adr-084.md)
names. `SearchText` spells any string: U+FFFE and half a surrogate pair, the
only code units `string.Normalize` throws on, separate words as punctuation
does, in a product's name and in a search alike.
`ProductSearchIndex.Apply` logs a product whose names still cannot be spelled,
by id, and leaves it out of the index, and the rest of the read is applied and
the window [ADR-306](ADR-306-the-product-search-is-an-in-memory-index-in-each-catalog-replica-2500.md)
describes moves on.
**Why.** One product named `Milk` and U+FFFE, which a byte-order mark read the
wrong way round leaves in a pasted name, passed the name rule and then threw in
the speller. The throw failed the whole read and left its window where it was,
so every later search on every replica read the same product and answered 500,
across restarts, until the name was changed. An anonymous search for U+FFFE
failed its own request the same way. The rule alone would not do, since a name
stored before it is still read; the speller alone would leave a name no buyer
can see whole; and skipping holds the search against a fault neither foresaw.
**Consequences.** Which code points are assigned is the .NET runtime's table,
so a character from a newer Unicode version, a new emoji among them, is refused
until the runtime is raised, and two services on different runtimes could
differ. The rule is every caller's at once: an address part, a category's name,
an amendment's reason and a third party's answer are held to it too, and a
carrier or a payment provider that answers with such a character is refused as
[ADR-084](ADR-084-a-third-partys-answer-is-held-to-a-character-set-before-it-is-recorded.md)
says. A name already stored keeps its code point until its seller sends the text
again, which is then refused until it is removed. A skipped product stays in the
listing without `q` and is found by no search until its row next changes or the
replica restarts, either of which reads it again, and only the log line says so.
It leaves the index rather than keeping its last words, since those may be a
name it no longer has.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
