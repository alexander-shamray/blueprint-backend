# ADR-222 — The buyer's order event streams are bounded per subject by a concurrency limit of the BFF's own (#2166 item 4), amending ADR-108

**Decision.** The BFF's `GET /v1/orders/{id}/events` route takes a rate
limiter policy of its own, `OrderStreamPolicy`: a concurrency limit
partitioned by the caller's subject, of `OrderStreamPolicy.StreamsPerCustomer`
streams, four, with no queue. A stream holds its permit for its whole life,
the detail read before it included, and returns it when it ends by any of
[§10.7](../10-api-gateway.md)'s ends or the client's departure. The refusal
is a 429 whose `code` is `OrderStreamPolicy.TooManyStreamsCode`, with no
`Retry-After`, as the BFF's other 429s
([§10.5](../10-api-gateway.md#105-error-responses)), written by the policy's
own rejection so that it does not carry the assistant's code. The bound is a
constant rather than an option. This amends
[ADR-108](ADR-108-the-buyers-order-has-a-server-sent-event-stream-that-polls-its-row-and-ends-inside-the-deadline-475.md),
whose consequences let the gateway's per-request limiter alone bound them.
**Why.** The gateway's `authenticated` bucket ([§10.3](../10-api-gateway.md))
counts connects, not what is open: a stream lives for
`OrderEventStream.Lifetime`, inside `ServiceOptions.OperationTimeout`, and a
full bucket of `GatewayRateLimitOptions.AuthenticatedTokenLimit` lets one
subject open that many streams in one burst, and about a quarter of
`AuthenticatedTokensPerPeriod` at once on average after it is spent, each
polling its row and taking a pooled SQL connection every poll interval. ADR-108 names that pool as the ceiling on
watchers for every buyer together, so one account could spend a share of it
that no buyer watching their own orders needs.
[ADR-204](ADR-204-the-bffs-assistant-caps-daily-tokens-bounds-event-streams-and-sizes-its-caller-limit-1970-1972.md)
bounded the assistant's stream the same way for the same reason. Four is a
few tabs and devices on one order or several: a buyer watches an order while
waiting for it, and a client that wants more than four at once is not one
person's.
**Consequences.** A fifth stream is refused until one of the four ends, so a
buyer with more pages open than the bound sees a refusal on the newest, and a
client that reconnects before the server has noticed a dropped connection can
be refused for the moment it takes to notice. The refusal is a 429, not a
stream, so an `EventSource` fails the connection and does not retry it: the
stream's `retry` paces only the reconnect of a stream that opened, and a
refused one is reopened by the client's own code once a place is free, or
the page falls back on the detail read. The count is per replica,
in memory, so a subject whose streams land on two replicas may hold the bound
on each; the bound is on what one account costs one replica's pool, not a
global count. A constant takes a release to change, which suits a value no
stress run or adopter has asked to raise; one that has is an option then.
ADR-108 is otherwise unchanged and is read beside this record.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
