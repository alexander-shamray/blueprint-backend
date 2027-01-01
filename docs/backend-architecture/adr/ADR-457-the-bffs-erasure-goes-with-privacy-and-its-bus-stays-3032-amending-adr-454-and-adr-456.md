# ADR-457 — The BFF's erasure goes with Privacy, and its bus stays (#3032), amending ADR-454 and ADR-456

**Decision.** What the BFF does for an erasure
([ADR-092](ADR-092-privacy-is-a-seventh-service-and-its-responder-set-is-fixed-when-a-request-is-raised.md)) is
Privacy's part of it: the queue, the two handlers, the report to Privacy's exchange and each `IErasureStep`. Those files
say `// Removed with: Privacy`, and the orders' step says `Ordering, Privacy`, since it needs both. The audit rows stay
with what reads them, a saved address's stamp and the projection's check.
[`tools/remove-service`](../../../tools/remove-service/README.md) takes out of `bff-svc`'s grant each exchange that only
the files which went sent to, beside each contract context. **The bus stays when it has no endpoint left**, which is so
once Ordering and Privacy are both gone: the host still connects as `bff-svc` and is unready without a broker. Its
releases then declare no `consume` signal and argue no exemption from one. The broker's permission gate asks for an
address, an endpoint and a context only where a service's Messaging tree is among those it read.
**Why.** Without Privacy no request ever arrives, and the queue, its grant and the contracts it names would wait for a
publisher that is not there. The bus is another matter. It is what an adopter's first consumer needs, `bff-svc` is the
account the shared suites log in as, and a host that registers a bus only when something listens would have a second
shape that nothing in this repository runs. A rule that lets the gate pass over any tree that names nothing was
rejected: one pattern that stopped matching would then pass over every service.
**Consequences.** Nothing erases the saved addresses of a platform without Privacy, which the tool's README says beside
the removal: whoever replaces Privacy deletes them, and writes the audit row if a later save is to be stamped. A broker
that ran the release before keeps `bff-privacy` until an operator deletes it. The other services' erasure handlers stay,
and go when the contract types do. `removal-build` plants a consumer left behind in the BFF, a grant on a context it
never names and one without the framework's exchanges, and each gate has to refuse its own.

**Amended by [ADR-459](ADR-459-a-removed-services-contracts-go-with-the-last-code-that-names-them-3032-amending-adr-443.md)**:
an erasure handler goes with its own service, and Privacy's contracts go with the last of the handlers.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
