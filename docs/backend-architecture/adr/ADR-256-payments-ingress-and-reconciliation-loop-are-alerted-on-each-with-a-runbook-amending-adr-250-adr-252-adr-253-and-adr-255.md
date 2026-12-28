# ADR-256 — Payments' ingress and reconciliation loop are alerted on, each with a runbook, amending ADR-250, ADR-252, ADR-253 and ADR-255

**Decision.** Five rules in `deploy/observability/alerts/platform-alerts.yaml`
read the counters of
[ADR-241](ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)'s
ingress and
[ADR-252](ADR-252-payments-worker-asks-a-provider-about-unreported-payments-and-may-be-switched-off-amending-adr-104-adr-235-adr-241-and-adr-250.md)'s
loop, by channel. [§13.6](../13-observability.md) owns each condition and
[§13.9](../13-observability.md) each runbook; this record owns what was
chosen between. A payment a check finds pending past
`ReconciliationMetrics.Overdue` is one alert, and that age is a bound of the
histogram's own buckets, so the rule reads it at an edge. Any check that
comes to an outcome `ReconciliationOutcomes.IsForAPerson` names is a second,
with `unreturned` beside them, the outcome of
[ADR-255](ADR-255-a-late-payments-money-is-returned-by-the-reconciliation-loop-amending-adr-241-adr-250-adr-252-and-adr-253.md)'s
late payment whose money did not all go back. A channel refusing more
notifications than it takes is a third, and a channel whose checks settle
more payments than its notifications do is a fourth. A channel whose checks
fault more often than they are answered, for the rule's `for`, is the fifth.
Every one is a ticket and none a page. `limited`, `unknown_reference` and a
request that names no configured channel are in no rule, and
`payments.provider.unavailable` has none of its own. Four of the runbooks
have a game-day script; the fourth alert's has a stated reason instead. The
alerts and runbooks ADR-250, ADR-252, ADR-255 and
[ADR-253](ADR-253-a-provider-may-be-asked-what-it-holds-under-a-start-key-amending-adr-234-adr-235-adr-241-adr-245-adr-246-and-adr-252.md)
list as owed are these.
**Why.** The loop made a lost notification survivable, and so made it
silent: a channel whose notifications stop still settles every payment,
late, and nothing was counted against a threshold. The two notification
rules watch one condition from its two ends because neither end sees all of
it. The ingress counts what it turns away and cannot count what never
reaches it; the loop counts what it had to find and cannot say why. Refusals
are compared with what the same channel took, since a refusal of a request
that is not the provider's is the ingress doing its work, and only the
provider's own being refused leaves nothing taken beside them. `limited` and
`unknown_reference` are answers the provider sends again past, so a channel
they really hold back shows as settled checks; a rule on either would page
on a burst that resolved itself. The overdue age is an hour for the reason
§13.6's saga-age row takes one: it clears the longest wait an order has for
a payment, `OrderFulfilmentSaga.PaymentTimeoutDelay` re-armed once, so a
payment still pending then belongs to an order that has stopped waiting. It
is exported as a bucket bound because a threshold between two bounds is read
as the bound below it, so an age just past that bound would fire, and the
SDK's default bounds stop short of three hours. The loop's faults get a
rule because the worker has no bus: an outage the API meets reaches an error
queue, and one the worker meets alone reached nothing. They are tickets
because the loop is itself the recovery: no one of these conditions stops an
order, and the pair that does, a channel refusing notifications while the
loop faults, raises two.
**Consequences.** The floors, and the half each ratio turns on, have no
symbol and no baseline behind them. They are starting values in the rule
file, as [§13.7](../13-observability.md)'s targets are, and a deployment
with a channel of very low or very bursty volume will tune them. A rule
built on `increase` does not see a series' first sample, so the first
refusal, fault or settled check after a restart is not counted; only the
rule where one event is the whole condition carries a branch for it. The
overdue rule sees a payment only while the loop still checks it, so
`payments-reconciliation` switched off silences it with the payment still
pending, and its runbook says so. A mismatch a notification reports is not
alerted on until the loop asks about the same payment. The missing rule
compares two hosts' counters, so it groups by channel alone and names no
host. The simulator keeps no state, so no read of a payment it left pending
answers a verdict, and the settled rule cannot be caused on Compose without
a verdict for an order no saga tracks; its runbook is the one nobody has
executed. The faulting rule's `for` is five minutes short of the half hour
its window would argue, so that its game-day script ends inside one job; a
provider outage of five minutes can therefore raise a ticket where ten was
meant. `ReconciliationMetrics.Overdue` is now two things, an alert's
threshold and a bucket bound, and a game-day case holds the rule's figure
to it.

**Amended by
[ADR-258](ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)**:
"a channel whose checks settle more payments than its notifications do" above
now also counts a check that settled a refund, since the loop counts that
`settled` too, and the second rule's `mismatch` may be a refund's money and not
a payment's.

**Amended by
[ADR-260](ADR-260-a-refund-accepted-and-not-settled-within-an-age-is-counted-and-alerted-on-2424-amending-adr-256-and-adr-258.md)**:
a sixth rule stands beside the five above, for a refund its provider accepted
and has not settled. It reads a gauge over the refunds and no check's outcome,
so a loop switched off does not silence it as it does the overdue rule.

**Amended by
[ADR-261](ADR-261-a-late-payment-is-checked-until-its-money-is-back-and-a-capture-is-counted.md)**:
`ReconciliationOutcomes.IsForAPerson` names `unreturned`, so it no longer
stands "beside them" in the second rule, and it is counted again while the money
is held. A seventh rule stands beside these, for a capture refused for good.

**Amended by
[ADR-281](ADR-281-a-payment-on-delivery-nobody-reports-on-is-counted-from-its-opening-and-alerted-on-2533-amending-adr-256-and-adr-271.md)**:
an eighth rule stands beside these, for a payment due on delivery with neither a
collection nor a refusal recorded. It reads a gauge over the payments, as the
refund's does.

**Amended by
[ADR-425](ADR-425-the-saga-waits-for-a-payment-until-the-orders-price-is-no-longer-held-3195.md)**:
the overdue age is two hours, since an order whose price is held may wait for its
payment for `PriceHoldRules.OverallLimit` before it gives up. The reason for the
age is the one given here.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
