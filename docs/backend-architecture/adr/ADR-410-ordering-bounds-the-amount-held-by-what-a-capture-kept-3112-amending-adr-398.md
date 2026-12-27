# ADR-410 — Ordering bounds the amount held by what a capture kept (#3112), amending ADR-398

**Decision.** `Order.RecordCapture` takes the payment's sequence and what was
kept of it, `PaymentCaptured`'s `Amount` less its `Returning`
([ADR-399](ADR-399-a-capture-says-how-much-of-it-goes-back-at-once-and-a-sale-receipt-waits-for-it-3074-amending-adr-354.md)),
and the order stores that sum for its first payment, in a nullable column. Until
its first amendment, a confirmed order then holds no more than that sum. It
holds its total where the capture was for less. From the first amendment on it
holds its total, as
[ADR-398](ADR-398-ordering-lowers-the-amount-held-to-the-total-once-a-payment-is-captured-3073-amending-adr-322-and-adr-379.md)
has it, and the sum is read no more. A capture heard of before the confirmation
counts from it. One heard of while a supplement is waited for counts from the
proposal's end where that comes without the payment; where the supplement is
paid, the order is amended and holds its total. A supplement's
capture marks the order as before, and its sum is not stored.
**Why.** An order for 100 that held 110 and was captured for 100 was judged
against the 110, so an amendment to 105 was applied without asking and left for
the 100 its payment had taken. ADR-398 left the sum out, because the amount held
is one number over every payment and bounding it seemed to need each payment's
own. It does not. A supplement joins the order only by an amendment, and an
amended order whose money was taken holds its total whatever each payment kept.
So the sum decides something only before the first amendment, when the first
payment is the only one. Keeping a sum for each payment was built and rejected:
no order came out differently by it.
Letting the amount held fall below the total was rejected too. An amendment that
takes something off, and still comes to more than was taken, would then be
refused, or put to the customer with a supplement to pay for asking for less.
**Consequences.** ADR-398's fourth case is closed: a raise above what was taken
is a proposal with a supplement, or a refusal where supplements are off. Its
other three stay. An order whose capture an earlier release consumed carries the
mark without the sum, and is judged against the whole hold until an amendment
lowers it. A supplement accepted before Ordering hears of the capture was
computed from the whole hold, so the difference between the hold and what was
kept is not asked for. A capture for less than the total leaves a difference
nobody asks for either: a later raise asks only for what it adds to the total.
Payments logs `amended_above_capture` for both once the order is amended above
what its payments keep, and logs nothing for an order never amended.
[The order review runbook](../../runbooks/order-review.md#capture_failed) says
what a person does.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
