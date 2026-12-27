# ADR-406 — A refund an order is owed is saved before its provider is asked (#3072), amending ADR-322, ADR-399 and ADR-403

**Decision.** The refund of what a captured payment keeps above an amended
order's total is saved by the unit that decides it, and its provider is asked by
a later unit, once the first has committed. That holds for each place that
decides one: the amendment
([ADR-322](ADR-322-payments-takes-an-amended-orders-total-at-its-revision-and-refunds-what-a-capture-keeps-above-it-2488.md)),
the capture of a whole hold, and the despatch that finds a payment captured
([ADR-403](ADR-403-a-despatch-returns-what-an-amended-orders-capture-kept-above-its-total-3005.md)).

The saved row is `Accepted`, as one the provider has taken is, and its
`AwaitsAnswer` says the provider has not answered yet. An answer, or a report
that settles the refund, clears it. The unit that asks holds the order's lock,
takes one such row, asks under the row's id for the row's amount, and records
the answer as
[ADR-258](ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)
says. It runs for each such row of the order, the newest payment's first, at the
end of a despatch, an amendment and a cancellation, whichever of them saved it.
A fault leaves the row as it is, and the message delivered again asks the same.

A provider that refuses the id as another request's does not stop the rest: the
order's other captures are taken and its other refunds asked for, and only then
does the message fail, so that it reaches the error queue. The row stays
`Accepted`, and its amount is not refunded again until a person has settled it.

`PaymentCaptured` states what a refund saved with the capture gives back. It is
published before the provider is asked, so a refund the provider then declines
is stated as well, and is one that fails later in
[ADR-399](ADR-399-a-capture-says-how-much-of-it-goes-back-at-once-and-a-sale-receipt-waits-for-it-3074-amending-adr-354.md)'s
terms.
**Why.** The refund was asked for inside the unit that saved it. Where the
provider made it and its answer was lost, the unit rolled back and nothing said
a refund had been asked for. The message delivered again was a replay only while
nothing had moved. An amendment in between returned the difference again under
its own revision's id, and another refund in between changed the amount asked
under the first id, which the provider refuses. A row saved first is counted by
whatever comes next, and fixes the amount the id stands for.

The mark is a column and not a new status because an older instance reads the
table during a rolling deployment, and cannot read a status it does not know.
Asking again for every `Accepted` refund was rejected: most have been answered,
and wait for a report. Failing the row where the provider refuses the id was
rejected too: the refusal says the provider did something under that id, and a
failed row frees its amount to be returned twice.
**Consequences.** Payments' migration adds the column, false for the rows there
are. During a rolling deployment an older instance that takes the redelivered
message finds the row and does not ask for it. The refund then stays accepted,
and the runbook for
[an overdue refund](../../runbooks/payment-refund-overdue.md) says how such a
row is told from one the provider lost.

[ADR-260](ADR-260-a-refund-accepted-and-not-settled-within-an-age-is-counted-and-alerted-on-2424-amending-adr-256-and-adr-258.md)'s
gauge counts a saved refund whether or not its provider has answered, its age
taken from the save.

Where the capture alone comes to the order's total, a refund the provider
declines at once now leaves the sale's receipt waiting for a person, as one that
fails later does. Before, the capture stated no return and the receipt was made
at once. Where the capture came to more than the total, the receipt waited
already.

The refund that ends a payment, on a cancellation or a closed supplement, is
still asked for inside its unit, and so are a refund a person asks for and a
void. Each keeps the rule it had.

**Amended by
[ADR-407](ADR-407-the-refund-that-ends-a-payment-is-saved-before-its-provider-is-asked-3129.md)**:
the refund that ends a payment, on a cancellation or a closed supplement, is no
longer asked for inside its unit. It is saved first as well, and the unit that
asks also runs at the end of a closed proposal. A refund a person asks for and a
void keep the rule they had.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
