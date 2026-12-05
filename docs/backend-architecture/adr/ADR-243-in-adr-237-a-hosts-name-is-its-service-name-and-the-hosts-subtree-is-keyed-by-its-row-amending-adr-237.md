# ADR-243 — In ADR-237 a host's name is its service name, and the Hosts subtree is keyed by its row, amending ADR-237

**Decision.**
[ADR-237](ADR-237-in-the-composite-host-a-span-carries-the-host-whose-work-started-it-adding-to-adr-230.md)
is read with two names kept apart. The name `SpanHost` holds, sets where a
host's work enters a context and stamps on a span is the host's service
name: what `SpanHost.NameOf` returns, the value of `service.name` its own log
and meter providers export. The other is the host's key in `HostTable`, the
name its Compose unit gives it ([§14.1](../14-local-development.md)), and
ADR-237 means that one in two places: the `<name>` of `Hosts:<name>`, the
subtree under which a host's own `OTEL_SERVICE_NAME` is set, and "that
host's name" under which `ProcessTelemetry` hands a host's Redis connections
to the instrumentation. The connections are registered under the key, and
what a command's span is stamped with is still the service name, which
`SpanHost.Enrich` reads from the host. Nothing ADR-237 decided changes, and
no code does.
**Why.** ADR-237 writes "the name" and "that host's name" for both, with
nothing to say they differ. They do: a row's key is spelt as Compose spells
a service, and the service name is the assembly's unless configuration gives
another, so a reader who took one for the other would look for a span under
the row's key, or set a key under a subtree the host never reads. A record
on `main` is not rewritten, so the reading is recorded here.
**Consequences.** One more record to follow from ADR-237 for a distinction
its own text could have carried. Where a later record or a chapter writes of
a host's name in this form it has to say which of the two it means; the
chapters do not repeat ADR-237's sentences today, so none moves with this.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
