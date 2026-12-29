# ADR-416 — The buyer's order shows until when its price is held and the new price put to them (#3190), amending ADR-248, ADR-258, ADR-324, ADR-329, ADR-341 and ADR-413

**Decision.** Ordering's contracts say how long an unpaid order's price is held, and put a new price to its buyer once
the hold has lapsed. The BFF shows both on the order's detail and event stream, and Payments says which refund returns
an ended attempt's money.

1. **The contracts.** `OrderPlaced` carries an optional `PriceHeldUntil`, and an optional `PriceLimit`, the latest any
   wait of the unpaid order may run to, which the BFF does not read. `OrderPriceHoldExtended` moves the first,
   `OrderPriceProposed` puts a new price to the buyer and `OrderPriceProposalClosed` ends that with an open code, one of
   `PriceProposalOutcomes`. `OrderRepriced` is
   [ADR-413](ADR-413-an-orders-unpaid-payment-may-be-ended-and-attempted-again-at-a-new-amount.md)'s, and brings the
   prices of the attempt it names.
2. **What the buyer is shown.** `priceHeldUntil`, the latest deadline the BFF was told, and `priceProposal`, the one
   that is open. Both are null unless the order is `placed` with no authorisation, as `paymentAction` is. A proposal is
   open until its end arrives or the order is re-priced for the proposal's attempt, whichever is first.
3. **Two sources of one price.** A re-pricing ranks by its attempt, and an equal or lower one changes nothing. An
   amendment's total and lines stand over any re-pricing's, whichever arrived first. The authorisation amount and
   the payment action follow the highest attempt even then, since no amendment says them. The deadline has no rank but
   its own instant, as rule 2 says. This amends §10.7's rule, which knew a revision alone.
4. **A re-pricing's amounts are kept beside the placement's**, and the read lays them over its breakdown. The charge
   lines and the tax treatment stay the placement's: its breakdown stands over a confirmation's, whichever arrived
   first. Each breakdown is stored with its total, and is not shown beside another one until the re-pricing arrives.
5. **The payment action is the live attempt's.** A later attempt's replaces an earlier one's, and a re-pricing clears
   the action of any attempt before its own.
6. **A refund of an ended attempt's money says so.** `PaymentRefunded` and `PaymentRefundFailed` carry an optional
   `EndedAttempt`, read from the payment and not from the refund's reason. The BFF leaves the order as it was on such a
   refund.
7. **An order cancelled over its new price is `cancelled` to its buyer**, whether they declined it or never answered.

**Why.** An amount shown next to a payment link has to be the amount the link takes. The events that move the two travel
apart and in any order, so each column has a rule for which event wins, and none of them asks which came first.

An amendment is made to a confirmed order, so after its last re-pricing, and what it says is the later fact. It
names no authorisation amount
([ADR-329](ADR-329-the-buyers-order-detail-shows-what-was-ordered-the-unit-the-amount-to-authorise-and-when-it-was-packed-2488.md)),
so without the split in rule 3 a re-pricing that arrived after it would leave the buyer a limit they never agreed to.

The refund's reason was rejected as the mark. A one-step channel's money goes back as `one_step_unsupported` whether or
not its attempt had ended, and an operator writes the reason of a refund they ask for as free text.

A re-pricing written over the stored breakdown was rejected. It names no charge line, and it may arrive before the
placement that does.

**Consequences.** Nothing publishes the three new events yet, nor `OrderRepriced`, and `PriceHeldUntil` and
`PriceLimit` are absent until Ordering holds a price. The BFF of this release has to be on every pod before Ordering
publishes any of them: one of the release before moves them to its queue's skipped messages, and the order shows the old
price until a replay
([ADR-026](ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md)).

The charge lines shown after a re-pricing are the placement's. Where a charge itself changed they no longer add up to
`chargesTotal`, which is the re-pricing's, and a client that lists them shows the older parts beside the newer sum.

Notifications still tells a buyer about the refund of an ended attempt as it does any refund, and reads the mark once it
has notices of its own for a held price. ADR-413 says Receipts takes such a refund for the order's own payment. It does
not: it counts a refund only where a capture has the same reference (`OrderRecord.Outstanding`), and Payments publishes
no `PaymentCaptured` for a payment that ended before its money came. The refund is kept there and no receipt states it.

`priceProposal` stays until its end reaches the projection, so a client hides it at `expiresAt`.

**Amends**
[ADR-248](ADR-248-a-payment-that-waits-on-its-customer-is-published-and-the-buyers-order-detail-carries-what-it-asks.md),
whose order had one action for good,
[ADR-258](ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md),
under which the BFF kept and summed every refund,
[ADR-324](ADR-324-the-bffs-order-view-takes-an-amended-orders-total-and-lines-at-its-revision-2488.md),
under which only a higher revision replaced the total,
[ADR-329](ADR-329-the-buyers-order-detail-shows-what-was-ordered-the-unit-the-amount-to-authorise-and-when-it-was-packed-2488.md),
whose amount to authorise was fixed at the placement,
[ADR-341](ADR-341-the-buyers-order-detail-says-what-its-total-is-made-of-as-ordering-added-it-up-2492.md),
whose parts were written with the total and never apart from it, and
[ADR-413](ADR-413-an-orders-unpaid-payment-may-be-ended-and-attempted-again-at-a-new-amount.md),
whose refund of an ended attempt named no attempt.

**Amended by
[ADR-419](ADR-419-a-customer-is-told-that-the-price-of-an-unpaid-order-changed-3191.md)**:
Notifications does not read a refund's `EndedAttempt`. A refund of an ended attempt's money is told as any refund is.

**Amended by
[ADR-428](ADR-428-an-order-whose-price-changed-is-paid-anew-3196.md)**:
`PriceLimit` is the latest a hold or a proposal may run to. The saga's wait for a payment's end, and for the order's
answer to an expired price, may pass it.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
