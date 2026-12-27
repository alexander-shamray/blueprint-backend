# ADR-322 — Payments takes an amended order's total at its revision, and refunds what a capture keeps above it (#2488), amending ADR-258 and ADR-319

**Decision.** Payments consumes `Ordering.V2.OrderAmended` on
`payments-events`, beside `OrderPlaced`, and `RecordOrderAmendedCommand`
replaces the total on its record of the order under the order's lock, the
lock a capture and a cancellation take. The record keeps the revision in
`PaymentOrders.Revision`, and an amendment at a revision the record has
reached or passed is acknowledged and changes nothing. One that arrives
before its placement writes the row with the total, the currency and the
revision, and the placement then fills its own columns and keeps the amended
total. Neither the record's authorisation amount nor the amount the payment
was opened for moves; a record placed before the authorisation amount was
kept, which reads its total in its place
([ADR-315](ADR-315-an-order-carries-the-amount-to-authorise-and-the-amount-held-beside-its-total-and-payments-holds-the-bound-2487-amending-adr-282.md)),
has the total it is losing written there first. Before the capture nothing
else happens, and the capture on despatch takes the record's total, now the
amended one
([ADR-257](ADR-257-a-payment-is-captured-on-despatch-and-a-capture-refused-for-good-is-a-review-amending-adr-234-adr-235-adr-241-adr-245-and-adr-248.md)).
A channel that holds and captures only the whole, which was opened for the
placed total, has the whole captured and the difference refunded at once as
the amendment's refund below, at the record's revision; an amount a caller
of `CapturePayment` asks for below the hold is still refused there.
After it, the new total is compared with what the capture still keeps, what
was captured less every refund that has not failed
([ADR-258](ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)).
A lower total is refunded for the difference, with the reason
`order_amended`, under `RefundRequest.AmendmentRefundId`: the order's id
under a fourth mask with the revision folded into its last four bytes, so
each revision has an id of its own and a retried unit replays it. The refund
goes through ADR-258's lifecycle and publishes `PaymentRefunded` when it
succeeds and `PaymentRefundFailed` when it fails. A channel that returns
only the whole amount is not asked, and that is logged as an error naming
the order, as is the refused refund. A higher total is logged as an error
naming the order and the code `amended_above_capture`, and nothing is taken
or published. A cancelled
order's record takes the total and returns nothing more, since the
cancellation returned what was taken. This amends
[ADR-319](ADR-319-a-confirmed-order-is-amended-to-what-was-packed-within-its-bounds-and-the-amount-held-2488.md)'s
consequence for the payment: a despatch now captures the amended total, and
`owed.txt` drops Payments' line. It amends ADR-258's reserved ids: the
amendment's id is not among those `RefundRequest.OrdersReserving` gives,
since the revision cannot be read back from it, so `RefundPayment` refuses
an id `RefundRequest.IsAmendmentRefundOf` its own order, at any revision,
and an amendment's refund whose id another order's refund already holds
asks nobody and is logged as an error.
**Why.** The packing step makes an amendment after capture exceptional, as
`OrderAmended` would have to be delayed past booking and collection
([the measured-goods design](../../superpowers/specs/2026-12-04-measured-goods-and-order-amendment-design.md),
section 5.7), but the order of two deliveries is not guaranteed
([§9.4](../09-messaging.md)), so the case is handled rather than assumed
away. The revision is kept for the reason ADR-319 numbers amendments: a stale
amendment applied after a later one would undo it, which the inbox cannot
see. What the capture still keeps, rather than what it took, is the measure,
so an operator's refund is not returned twice. The design asks for a higher
total to flag the order for review. A review is Ordering's, raised by the
saga's `FlagOrderForReview` or from an event Payments publishes and Ordering
consumes ([§9.6](../09-messaging.md)), and no capture or refund failed here,
so neither of the existing events fits. A new event of Payments', as
`PaymentReportedAfterCancellation` is
([ADR-241](ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)),
and sending `FlagOrderForReview` from Payments were both rejected: either
needs a contract or a sender's role and a grant on `ordering-commands`, and
a review reason of its own in Ordering, for a case the packing step makes
nearly unreachable. The error line is what a person sees, as with a refund
the channel cannot make in part. Capturing the whole hold on a channel that
takes no part, rather than refusing the despatch's capture, keeps the money
the customer owes collected; the refund returns the rest on the same unit.
**Consequences.** A higher amended total after capture is money not
collected until a person acts on the log line. A payment due on delivery is
still compared with the amount it was opened for, so a lower amended total
collected on delivery reads as collected short. An operator refunding
another order under an amendment's id, which no caller has reason to do,
leaves that amendment's difference unreturned until a person acts on the
log line. The revision column is nullable, so a row older than it reads as
never amended.

**Amended by
[ADR-323](ADR-323-a-payment-collected-on-delivery-is-short-only-of-the-orders-amended-total-2691.md)**:
"A payment due on delivery is still compared with the amount it was opened
for, so a lower amended total collected on delivery reads as collected short"
above no longer holds. A collection on delivery is compared with the record's
total, within that amount.

**Amended by
[ADR-325](ADR-325-an-amendments-refund-id-is-an-hmac-of-its-revision-under-a-key-each-payment-draws-2693.md)**:
"under `RefundRequest.AmendmentRefundId`: the order's id under a fourth mask
with the revision folded into its last four bytes", the refusal of an id
`RefundRequest.IsAmendmentRefundOf` its own order, and the consequence of an
operator refunding another order under an amendment's id no longer hold. The
id is an HMAC of the revision under a key each payment draws, which no caller
can compute, so `RefundPayment` reserves no amendment's id.

**Amended by
[ADR-372](ADR-372-an-order-may-have-several-payments-each-supplement-keyed-by-a-sequence-and-answered-by-events-of-its-own-2491.md)**:
what an amendment takes off is measured against every payment of the order
together, and is refunded from the newest payment back, each part in a unit of
its own. A payment captured by a despatch takes its share of the total and not
the whole of it. An amendment at the revision the record has reached is run
again, to finish the refunds a fault left; one it has passed leaves the total
alone, and still makes the supplement it names part of the order.

**Amended by
[ADR-398](ADR-398-ordering-lowers-the-amount-held-to-the-total-once-a-payment-is-captured-3073-amending-adr-322-and-adr-379.md)**:
the case is not left to the log line alone. Once Ordering has heard of a
capture, the amount it holds follows an amendment's total down, so a later raise
above that is not applied unpaid: it asks the customer for the difference, or is
refused where the deployment asks for no supplements. "A higher amended total
after capture is money not collected until a person acts on the log line" holds
only for the cases ADR-398 leaves, a capture for less than was held among them,
and
[the order review runbook](../../runbooks/order-review.md#capture_failed) says
what that person does.

**Amended by
[ADR-403](ADR-403-a-despatch-returns-what-an-amended-orders-capture-kept-above-its-total-3005.md)**:
the difference is not refunded only on the capture's own unit. Where that unit
faulted and the provider's report recorded the capture, the despatch delivered
again asks for it, under the same id while the order's revision has not moved.

**Amended by
[ADR-406](ADR-406-a-refund-an-order-is-owed-is-saved-before-its-provider-is-asked-3072.md)**:
the difference is saved as a refund by the unit that decides it and asked for
by one after, so a refund whose answer was lost is counted by whatever comes
next. "The refund returns the rest on the same unit" no longer holds.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
