# ADR-260 — A refund accepted and not settled within an age is counted and alerted on (#2424), amending ADR-256 and ADR-258

**Decision.** Payments' worker publishes `payments.refunds.overdue`, an
observable gauge on `ReconciliationMetrics`' meter: how many refunds are still
`Accepted` `ReconciliationOptions.RefundOverdueAge` after they were asked for.
It is one number with no label, zero where there are none. It is read from
`payments.Refunds` alone, by the filtered index `IX_Refunds_Accepted`, and
neither the payment's status nor whether a check is owed for it enters the
count. A sixth rule beside
[ADR-256](ADR-256-payments-ingress-and-reconciliation-loop-are-alerted-on-each-with-a-runbook-amending-adr-250-adr-252-adr-253-and-adr-255.md)'s
five, `PaymentRefundOverdue`, is true while the gauge is above zero, with no
`for`, and is a ticket. [§13.6](../13-observability.md) owns its condition and
[§13.9](../13-observability.md) its runbook, which has a game-day script.
**Why.** [ADR-258](ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)
settles an accepted refund by a notification or by the reconciliation loop, and
bounds neither: where the provider never says what came of it, each check
counts `pending`, or `returning` for a late payment's refund, which no rule
reads, and the customer's money is owed with nobody told. A refund that fails
is a review and one that disagrees counts `mismatch`; only the silent one had
no signal. The age is a gauge over the table and not a second histogram
recorded by a check, because the histogram ADR-256's first rule reads goes
quiet when the loop is switched off, and because a refund's checks can end with
its row still accepted, as when the provider no longer knows a cancelled
payment past its grace. The loop will never settle such a refund, so it is the
last one a signal may miss. It is configured where
`ReconciliationMetrics.Overdue` is a constant, because that age is the
platform's own, set past the longest wait an order has for a payment, and this
one is a provider's and its banks'. The default is five days: a refund may wait
out a weekend with a public holiday beside it, and no measurement is behind the
figure. There is no channel on the gauge because a channel with no overdue
refund would have to be told from a read that failed, and the runbook's query
names each refund's channel. It is a ticket because nothing an operator does in
the first hour returns the money sooner.
**Consequences.** The count says how many and never which, so a second overdue
refund raises no second alert while the first stands. Raising the age silences
the alert and returns nobody's money. Nothing in this repository ends an
accepted refund by hand: one the provider has lost stays `Accepted`, its amount
stays outside what may be refunded, and the alert stands until the provider
reports it failed. Every replica of the worker reads the same table, so the
rule takes the highest reading and not the sum; with the worker down, or its
read failing, the gauge is absent and the rule is quiet, and the failed read is
an error line. The query runs once in each export, on a connection bounded as
the outbox gauges' is. The migration adds one index and changes no row. A
capture still has no metric and no alert, which
[ADR-257](ADR-257-a-payment-is-captured-on-despatch-and-a-capture-refused-for-good-is-a-review-amending-adr-234-adr-235-adr-241-adr-245-and-adr-248.md)
lists as owed.

**Amended by
[ADR-261](ADR-261-a-late-payment-is-checked-until-its-money-is-back-and-a-capture-is-counted.md)**:
"A capture still has no metric and no alert" above no longer holds.

**Amended by
[ADR-406](ADR-406-a-refund-an-order-is-owed-is-saved-before-its-provider-is-asked-3072.md)**:
the age of a refund that is saved before its provider is asked is counted from
the save, not from when it was asked for.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
