# ADR-218 — A provider call inside the lock is bounded against the connection pool (#2211), amending ADR-049

**Decision.** Payments' events and commands endpoints, whose handlers call
the payment provider inside [§6.3](../06-cqrs.md)'s transaction, each run at
most `ProviderEndpointConcurrency` messages at once and prefetch no more; the
privacy endpoint runs at most `PrivacyEndpointConcurrency`. Both are
constants in Payments' messaging registration, and `EndpointConcurrencyTests`
reads the limits from the bus the registration builds and holds their sum to
half the pool `payments-api`'s Compose connection string gives it. The
provider call stays inside the consume, as
[ADR-070](ADR-070-payments-calls-its-provider-inside-its-consumers.md)
granted, and inside the transaction and the order's lock, as
[ADR-049](ADR-049-a-cancellation-payments-has-recorded-declines-the-authorisation-that-follows.md)
placed it. It is the one exception to §6.3's rule that nothing inside a
command's transaction calls another service, and this bound is what the
exception costs. This amends ADR-049, whose consequences named the row wait
alone.
**Why.** ADR-049 serialises an authorisation and a cancellation on the lock
on Payments' record of the order, and the lock lasts as long as the
transaction, so a provider call that takes `ProviderHop.TotalRequestTimeout`
holds a pooled connection and an open transaction for that long as well as
the row — the cost §6.3 names. Nothing bounded how many such calls one
replica holds: MassTransit's default prefetch grows with the host's cores, so
on a large host the three endpoints could take more messages than the pool has
connections, and a provider that is slow but answers never trips
`ProviderKillSwitch`, which counts only an unavailable provider. The other
answer is to release the transaction across the call: commit a pending
intent under the lock, call the provider outside it, and record the verdict
in a second transaction. That changes how a cancellation arriving
mid-authorisation is serialised, which is ADR-049's decision rather than this
defect's, so it is rejected here.
**Consequences.** One replica's provider throughput is the limit over the
provider's latency, per endpoint, and raising the limit is a change to a
constant that the test weighs against the pool. The test reads the pool from
Compose alone: a deployment whose connection string sets a smaller
`Max Pool Size` is not caught, and the chart's secret is the operator's. The
half left to the outbox dispatcher, the API and the health checks is a share
stated in the test, not a measurement of what they use. A cancellation still
waits behind a slow provider on the row, as ADR-049 says; this record bounds
the connections that wait costs, not the wait.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
