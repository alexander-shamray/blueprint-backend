# ADR-389 — A customer who asks again soon after their erasure request closed gets that request back (#3023), amending ADR-374

**Decision.** This record amends
[ADR-374](ADR-374-a-signed-in-customer-raises-their-own-erasure-request-2897-amending-adr-058-adr-092-and-adr-095.md),
which let a customer open a new erasure request as soon as the last had closed.
**A call to `POST /v1/privacy/erasure-requests/mine` is answered with the
caller's last request when that one closed within
`RaiseOwnErasureRequestHandler.RepeatBound`**: the same 200 and the same id, no
new row and no broadcast. The bound is an hour from the close, and it counts a
request about a customer whoever raised it. A request still open is answered as
before, bounded or not. **An operator's request is not bounded**: the staff
route opens a new one the moment the last has closed.
**Why.** A request closes within seconds of its holders answering and the
account at the identity provider stays, so one token could open requests in a
loop as fast as they closed. Each leaves a row in every holder's audit table,
and an erasure check hashes every row its data's age admits
([ADR-139](ADR-139-an-erasure-check-asks-no-request-that-closed-before-its-data-left-the-owner-882.md)),
a placement's included, so one customer could slow every other's. The gateway's
`authenticated` limiter gives a caller one budget over every route under it
([§10.3](../10-api-gateway.md)) and is no bound on this one. A limiter on the
route was refused: it counts calls and not requests, so it would answer 429 to
a client repeating a lost answer, which `RetrySafe` says is harmless. An hour is
the strict end of the few an hour such a limiter would have allowed. A day was
refused because it holds back a customer with something new to erase for that
long. The bound is a constant and no setting, since it protects the holders and
reads no law.
**Consequences.** **A customer who orders and asks again inside the bound is
told 200 and nothing they did in between is erased.** The id is the earlier
request's, which is all that tells a client so; the customer has to ask again
once the bound has passed, or a privacy officer raises the request. That holds
too where the last request closed because an operator removed a holder from its
set. A closed row names its subject only by a hash salted with its request
([ADR-095](ADR-095-a-closed-erasure-request-is-kept-as-the-evidence-and-has-no-retention-window.md)),
so the check tries every customer's request closed within the bound, through an
index on `ClosedAt`, while it holds the caller's lock. Many accounts still
leave many rows: the bound is per subject, and what a check costs in each holder
is its own to lower.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
