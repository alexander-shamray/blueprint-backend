# ADR-243 — In ADR-237 a host's name is its service name, and the Hosts subtree is keyed by its row, amending ADR-237

**Decision.**
[ADR-237](ADR-237-in-the-composite-host-a-span-carries-the-host-whose-work-started-it-adding-to-adr-230.md)
is read with two names kept apart. The name `SpanHost` holds, sets where a
host's work enters a context and hands the Redis instrumentation with a
host's connections is the host's service name: what `SpanHost.NameOf` returns,
the value of `service.name` its own log and meter providers export. The
`<name>` in `Hosts:<name>`, the subtree under which a host's own
`OTEL_SERVICE_NAME` is set, is another thing: the host's key in `HostTable`,
which is its Compose service's name
([ADR-226](ADR-226-a-composite-host-may-run-every-host-in-one-process-each-in-a-container-of-its-own.md)).
Nothing ADR-237 decided changes, and no code does.
**Why.** ADR-237 says "the name" for the first throughout and writes
`<name>` for the second in its last paragraph, with nothing between them to
say they differ. They do: a row's key is spelt as Compose spells a service,
and the service name is the assembly's unless configuration gives another,
so a reader who took one for the other would look for a span under the
row's key, or set a key under a subtree the host never reads. A record on
`main` is not rewritten, so the reading is recorded here.
**Consequences.** One more record to follow from ADR-237 for a distinction
its own text could have carried. Where a later record or a chapter writes of
a host's name in this form it has to say which of the two it means; the
chapters do not repeat ADR-237's sentence today, so none moves with this.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
