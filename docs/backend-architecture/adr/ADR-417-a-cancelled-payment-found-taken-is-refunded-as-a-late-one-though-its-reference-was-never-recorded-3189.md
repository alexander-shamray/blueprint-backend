# ADR-417 — A cancelled payment found taken is refunded as a late one, though its reference was never recorded (#3189), amending ADR-235, ADR-246, ADR-253, ADR-255, ADR-261, ADR-387 and ADR-413

**Decision.** `StartPaymentHandler` sends no Start for a `Cancelled` payment that its provider reads as `captured` under
the start key. `RecordTakenAfterEndCommand` takes the order's lock, records the reference and reports the money as paid
after the cancellation, and `ReconcilePaymentHandler` returns it in the same check from that same read, under
`RefundIds.Late`, as
[ADR-255](ADR-255-a-late-payments-money-is-returned-by-the-reconciliation-loop-amending-adr-241-adr-250-adr-252-and-adr-253.md)
returns any late payment's. The checks then end or go on as
[ADR-261](ADR-261-a-late-payment-is-checked-until-its-money-is-back-and-a-capture-is-counted.md)
has it, at the last check too.

`StartPaymentCommand` answers a `StartedPayment`: one of `StartOutcomes` and, for `TakenAfterEnd`, the provider's read.
The loop counts what the return of that money came to.

A channel that does not offer the read by key is sent Start again, as
[ADR-253](ADR-253-a-provider-may-be-asked-what-it-holds-under-a-start-key-amending-adr-234-adr-235-adr-241-adr-245-adr-246-and-adr-252.md)
has it. Where the answer is `authorised` or `action_required`, the payment is read by the reference in it before
anything is voided, and one read as `captured` takes the same course.

An attempt ended for a new price takes it too. One whose end was not yet said says it when the money's return is
recorded, and raises no `PaymentReportedAfterCancellation`
([ADR-413](ADR-413-an-orders-unpaid-payment-may-be-ended-and-attempted-again-at-a-new-amount.md)).
**Why.** A repeated key is answered as it was the first time, so a payment taken since still answers `authorised`. The
unit that applied that answer voided it, and no version of the protocol defines the void of a payment already taken. A
provider that refuses one faulted every check, the last one included: the money stayed, and the checks never ended.

The money is refunded by the reconciliation loop and not by the unit that applies an answer to Start because the loop
already returns such money in part, waits for a refund that was only accepted, and never sends a refused one twice. A
second course beside it would need all three.
**Consequences.** The cancelled order's payment raises `PaymentReportedAfterCancellation`, so a person has a review to
close. A redelivered `AuthorisePayment` records the money and leaves the refund to the loop's next check, so with
`payments-reconciliation` switched off that money waits, as every late payment's does.

A payment taken in one step reads as `captured` too, so one the read by key finds taken goes back under the late id. A
Start that itself answers `captured` for a payment already cancelled, as when the cancellation came while Start was in
flight, is still refunded at once under the one-step id of
[ADR-387](ADR-387-a-payment-taken-in-one-step-is-its-verdict-and-its-capture-3016.md).
Where that one-step refund was sent and its commit was lost, the provider's read shows it, so nothing is refunded twice;
it is recorded as returned with no `Refund` row, and publishes no `PaymentRefunded`.

A channel without the read by key takes one read more for each Start of a cancelled payment that it answers
`authorised` or `action_required`. A read that faults there leaves the payment for the next check.

An ended attempt found taken before it said its end does not say it while its money is held. Where the refund is
refused, the next attempt waits until the provider shows that a person has returned the money, and the checks go on past
the grace until then, whatever a check finds. Money returned where the provider cannot show it is recorded in the row by
a person, whose statement leaves such an attempt one check owed, and that check says the end whatever the provider
answers.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
