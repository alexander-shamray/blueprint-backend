# ADR-399 — A capture says how much of it goes back at once, and a sale receipt waits for it (#3074), amending ADR-354

**Decision.** `PaymentCaptured` carries `Returning`: how much of its `Amount`
goes back at once, by a refund whose own `PaymentRefunded` follows. Payments
states it where it takes a whole hold above what the order owes and asks for the
difference back
([ADR-322](ADR-322-payments-takes-an-amended-orders-total-at-its-revision-and-refunds-what-a-capture-keeps-above-it-2488.md)).
It is absent where no refund is asked for, or where the provider declines it.
`Amount` stays what was taken.

Receipts keeps it with the capture. The other conditions of a sale receipt are
[ADR-354](ADR-354-receipts-is-a-service-of-its-own-and-a-sale-receipt-is-due-once-a-packed-orders-total-is-taken-2495.md)'s,
and its last one is replaced: the sale is due when one of these holds.

- Every stated return has its refund, and what was captured less those refunds
  is the total. Those refunds are inside the sale, and any other gets a receipt
  of its own.
- What was captured less everything refunded of it is the total, and each
  payment's refunds come to at least what it stated. All of them are inside the
  sale.

A stated return is matched by a refund of the same payment, for the same amount,
that names no lines. Where its payment arrives after the sale receipt, that
refund gets no receipt, since the sale never counted the money.
**Why.** A channel that captures only the whole of a hold can take exactly the
new total with the first payment, give part of it back, and take that part again
with a supplement
([ADR-379](ADR-379-ordering-asks-for-a-supplement-when-a-customer-accepts-a-proposal-above-the-amount-held-2491.md)).
An order of 90 may so be captured at 90, have 20 returned, and have a supplement
of 20 captured. ADR-354 found the sale due on the first capture, gave the 20 a
refund receipt, and had nothing to say of the supplement: the receipts came to
70 where 90 was kept. Nothing in the events told that capture from one that ends
the order's payments, and only Payments knows, at the capture, that part of it
is already on its way back.

Stating what was kept in `Amount` was rejected, since the refund is published as
well and every reader would count it twice. Waiting for Payments to say that the
last capture is in was rejected too: it needs a new event, and an order with one
payment would wait for it as well.
**Consequences.** Without `Returning` the rule is ADR-354's, so a message from
the release before is read as it was, and a Receipts of the release before
ignores the member. Neither service has to be deployed first. An order whose
events cross the rollout can still get the receipts it got before.

A refund the provider accepts and later fails leaves the sale waiting. Under
ADR-354 it did so where the capture came to more than the total; where the first
capture alone was the total, the wait is new. Ordering's `refund_failed` review
tells a person
([ADR-258](ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)),
and the refund they then make is the one the sale waits for. The exception is a
supplement captured after the failure was recorded: it takes only what is still
owed, so the total is kept without that refund, and the sale stays waiting.

ADR-354 names an order that had an amendment's refund and a goodwill one before
its packing arrived as one with no receipt. That sale is due now where the
capture stated the amendment's refund, and is not where the amendment came
after the capture.

Two courses are left in which the sale can still fall due on the first capture
alone. In the first, the difference is not on its way back when the capture is
published: the provider declines the refund or cannot return part of a payment,
the money was collected on delivery, or the capture is recorded from the
provider's own report, which asks for no refund. A person returns it later, and
that refund gets a receipt the supplement's capture need not balance.

The second is an amendment after the capture, as for a payment taken in one step
([ADR-387](ADR-387-a-payment-taken-in-one-step-is-its-verdict-and-its-capture-3016.md)).
That capture stated nothing, and the packing and the capture may reach Receipts
before the refund and the supplement's capture do. Closing either takes the
packing saying which payments the order has, which is Ordering's to say.

**Amended by
[ADR-403](ADR-403-a-despatch-returns-what-an-amended-orders-capture-kept-above-its-total-3005.md)**:
a capture recorded from the provider's own report need not wait for a person to
return the difference. Where the despatch is delivered again, on a channel that
holds and can return it, that delivery does; every other case still waits. The
refund still gets a receipt the supplement's capture need not balance.

**Amended by
[ADR-406](ADR-406-a-refund-an-order-is-owed-is-saved-before-its-provider-is-asked-3072.md)**:
the capture is published before the provider is asked, so it states a return
the provider then declines as well. "Or where the provider declines it" and
"the provider declines the refund" above no longer hold: that refund is one
that fails later, and the sale waits as it does for those.

**Amended by
[ADR-411](ADR-411-a-packing-names-the-supplements-paid-for-its-order-and-a-sale-receipt-waits-for-each-capture-3114.md)**:
the packing names the supplements paid for the order, and the sale waits for the
capture of each. In both courses above the sale so falls due once, on the money
kept.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
