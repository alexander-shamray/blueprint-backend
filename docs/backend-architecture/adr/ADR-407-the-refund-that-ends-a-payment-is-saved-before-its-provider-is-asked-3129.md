# ADR-407 — The refund that ends a payment is saved before its provider is asked (#3129), amending ADR-406

**Decision.** The refund of what is left of a captured payment, when its order
is cancelled or the proposal that asked for the supplement closes, is saved by
the unit that ends the payment. Its provider is asked by a later unit, by the
rules
[ADR-406](ADR-406-a-refund-an-order-is-owed-is-saved-before-its-provider-is-asked-3072.md)
gives an amended order's refund: the row is `Accepted` with its `AwaitsAnswer`
set, and the row's id and amount are what the provider is asked for, however
often the message is delivered. The unit that asks now also runs at the end of a
closed proposal.

A void is still asked for inside its unit, and so is a refund a person asks for.

**Why.** The refund was asked for inside the unit that saved it. Where the
provider made it and its answer was lost, the unit rolled back and no row said
so. Its id does not change between deliveries and its amount was worked out at
each one, as what the payment's other refunds had left. A refund an operator made
before the retry therefore lowered the amount asked under the same id. The
provider refuses that, so the message failed on every delivery until it reached
the error queue, with the first refund unrecorded. A row saved first fixes the
amount, and is counted by whatever is refunded next.

A void always asks for the whole hold under one id, so asking again repeats it
whatever has come between. A person's refund states its own id and amount, and
the person who sends it again sends the same.

**Consequences.** While the answer is awaited, the saved row holds what was left
of the payment. A refund an operator asks for in that time is refused as more
than is left, where it was made before. The money is on its way back already.

A cancellation whose provider cannot be reached now leaves an accepted refund
behind, which
[ADR-260](ADR-260-a-refund-accepted-and-not-settled-within-an-age-is-counted-and-alerted-on-2424-amending-adr-256-and-adr-258.md)'s
gauge counts, where it left no row at all. The runbook for
[an overdue refund](../../runbooks/payment-refund-overdue.md) says how such a
row is finished.

A refund the provider declines is recorded and reviewed as before
([ADR-258](ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)),
by the unit that asks. The column is ADR-406's, so there is no migration. During
a rolling deployment an older instance that takes the redelivered cancellation
asks for the saved refund as well. One that takes the redelivered close of a
proposal does not, and the order's next cancellation, despatch or amendment asks.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
