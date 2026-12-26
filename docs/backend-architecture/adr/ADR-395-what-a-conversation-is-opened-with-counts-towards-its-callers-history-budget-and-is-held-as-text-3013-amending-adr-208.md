# ADR-395 — What a conversation is opened with counts towards its caller's history budget and is held as text, and its client tools are bounded together (#3013), amending ADR-208

**Decision.** `AssistantLimits.CallerHistoryChars` counts, from the open, the
characters of what a conversation is opened with and keeps for its life: each
client tool's name, title, description and serialised input schema, the
catalogue's texts and the serialised host options, which a turn's replace in
the count as in the conversation. The core holds each client schema and the
host options as serialised text, and parses a schema for the provider round
that reads it and the options for the server tool call that does. An open
makes room as a turn does: past the history budget it forgets the caller's
least recently used idle conversations, and a conversation at the budget
alone leaves the others. The BFF's open route bounds one conversation's client
tools together, by `AssistantEndpoints.MaxClientToolsLength`, beside its limit
on each. It judges a client's JSON on a parse it drops, never by walking the
request's own node, and refuses a name sent twice or an unpaired surrogate as
it does a line break.
**Why.**
[ADR-208](ADR-208-the-assistant-core-bounds-each-callers-held-history-by-characters-giving-adr-205s-4gi-a-bound-to-hold-1980.md)
gave the `web-bff-assistant` release a bound by counting what a caller holds,
and left out what the open request brings. The route's own check read every
member of a schema, which builds a node for each, and the session kept those
nodes: a body inside every limit held up to 6.6 MiB. Fifty-eight accounts
opening conversations and starting no turn, which spends no token, reached the
3 GiB heap, and a replica that runs out of memory takes every customer's
conversations and the day's spend counts with it. Not walking the node was not
enough alone, since its unread form still holds several times its text. Naming
tools the host describes, and taking no schema from a client, would hold
nothing, and was declined: the storefront's tools would then be released with
the BFF, and the core serves hosts whose clients differ.
**Consequences.** At the new bound a conversation opened with the costliest
schema and options measured, in process on 2026-12-26, 54 to 72 KB, where the
walked nodes held 1.2 to 2.0 MB; a test opens that shape and refuses a
return to it. The release's total stays arithmetic and not a measurement. A
round parses every client schema again, and a running turn holds that parse
until its round ends. An open can forget an idle conversation that would have
lasted until the caller's next turn. It is never refused for the budget, so
opens made while the caller's other conversations run a turn may pass it, by
what the open route admits for each of `AssistantLimits.MaxConversations`,
until the next open or turn. A client whose tools come to more than
`MaxClientToolsLength` together is now a 400 where it was admitted. ADR-208 is
otherwise unchanged and is read beside this record.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
