# ADR-398 — Ordering lowers the amount held to the total once a payment is captured (#3073), amending ADR-322 and ADR-379

**Decision.** Ordering consumes `PaymentCaptured` on
`ordering-payment-captures`, a queue no earlier release listens on
([ADR-283](ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)),
and `Order.RecordCapture` marks the order, in a column of its own that is false
for every order before it. From then on each amendment that leaves a confirmed
order's total below its `HeldAmount` lowers the amount held to that total, and
so does the mark itself where an amendment came first. A later raise is
therefore above the amount held, and is a proposal with a supplement or a
refusal, as
[ADR-379](ADR-379-ordering-asks-for-a-supplement-when-a-customer-accepts-a-proposal-above-the-amount-held-2491.md)
has it. Two cases wait. Before the first amendment nothing is lowered, since
Payments refunds nothing until one. While a supplement is waited for nothing is
lowered either, since its amount was computed from the sum held then; the
proposal's end lowers it. A proposal still open when the amount is lowered is
judged as it is accepted, so it asks for a supplement if it is then above the
amount held, whatever `Ordering:Amendment:SupplementaryPayments` says. A capture
reported for an order already packed or ended changes nothing, since no
amendment follows. Payments is unchanged, and its `amended_above_capture` line
stays for the cases below, which
[the order review runbook](../../runbooks/order-review.md#capture_failed) works.
**Why.** An order captured at 100, amended to 80 and raised to 100 again was
judged against the 100 its payment had authorised, so it was applied without
asking and left for 80, the 20 having gone back under
[ADR-322](ADR-322-payments-takes-an-amended-orders-total-at-its-revision-and-refunds-what-a-capture-keeps-above-it-2488.md).
Before a capture the authorisation still covers the raise, so the amount held
must not follow the total down there, and only the capture tells the two apart.
Consuming `PaymentRefunded` instead was rejected: it says nothing of why the
money went back, and it is published only once the refund settles, so a raise
made in between would still be judged covered. Having Payments take the
difference was rejected, because a captured authorisation cannot be captured
again and a new payment needs the customer. Refusing the acceptance of a
proposal the lowering has overtaken, where supplements are off, was rejected
too: the customer was offered it, and Payments takes the command whatever
Ordering's switch says.
**Consequences.** Ordering lowers the amount on what Payments is to do, not on
what it has done. Where the refund fails, or the channel returns only the whole
amount, the customer may be asked for money still kept, and the refund's error
line or its review is what puts that before a person. Where only a supplement
was captured, a raise asks for what the first payment's hold might still have
covered. With `Ordering:Amendment:SupplementaryPayments` off, a raise that used
to be applied underpaid is refused, and yet a customer may be asked for a
supplement on a proposal the capture's report overtook. The gap is narrowed and
not closed: an amendment applied before the capture's report arrives is judged
against the old amount, an order captured before this release carries no mark,
and a replica of the earlier release amends without lowering while the two run
together. A capture for less than was held is a fourth case: the mark carries no
sum, so until an amendment lowers the amount the order is judged against the
whole hold, and a raise within it is applied above what was taken. In each
Payments still logs the line and a person collects the difference. Carrying the
captured sum was left out, because the amount held is one number over the first
payment and every supplement applied, and bounding it needs each payment's own.

**Amended by
[ADR-410](ADR-410-ordering-bounds-the-amount-held-by-what-a-capture-kept-3112-amending-adr-398.md)**:
the mark carries what was kept of the first payment. Until the first amendment
the amount held comes down to that sum, never below the total, so the fourth
case above is closed.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
