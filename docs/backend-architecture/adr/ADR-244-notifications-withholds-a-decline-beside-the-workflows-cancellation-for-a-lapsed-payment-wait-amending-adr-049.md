# ADR-244 — Notifications withholds a decline beside the workflow's cancellation for a lapsed payment wait, amending ADR-049

**Decision.** Notifications suppresses a `PaymentDeclined` notice when its own
record of the order holds the workflow's cancellation for `payment_timeout`,
as it already suppressed one for a customer who cancelled. The rule reads
`OrderCancelled`'s origin first and its reason second, and the reason only
under origin `workflow`; it still never reads `PaymentDeclined.Reason`, and a
decline still waits for its order's cancellation before either is decided.
Every other workflow cancellation sends its decline as before. This adds a
second case to the last sentence of
[ADR-049](ADR-049-a-cancellation-payments-has-recorded-declines-the-authorisation-that-follows.md)'s
consequences, which withheld a decline only from a customer who cancelled.
**Why.** Since
[ADR-235](ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)
a payment that waits on its customer ends when the saga's payment wait
lapses: Ordering cancels the order with `payment_timeout`, and Payments
answers with `PaymentDeclined(order_cancelled)`, the verdict `Compensating`
waits on. ADR-049's rule let that decline through, so a customer who simply
did not finish paying was told their payment was declined, beside a
cancellation notice that already gave the reason; a payment timeout whose
cancellation overtook `AuthorisePayment` sent the same pair before it. A
stock cancellation finishes the saga before any `AuthorisePayment` is sent
([§9.6](../09-messaging.md)), so the lapsed wait is the one workflow
cancellation besides a declined payment's that meets a decline. Keying on
the decline's own reason, `order_cancelled`, would have caught the same
case, but that reason has two authors, the provider and Payments, and
ADR-049's forbidding a branch on it is what makes the second author
tolerable; a channel reporting the code `order_cancelled` would be read as
Payments. The cancellation's reason is the workflow's own vocabulary once
the origin says the workflow stated it
([ADR-087](ADR-087-a-caller-cancels-an-order-only-as-a-customer-request.md)),
which is the order Appendix E's buyer map already reads them in, and it is on
the record Notifications already waits for, so nothing new is stored.
**Consequences.** A provider's genuine decline that lands after the lapsed
wait's cancellation is suppressed too, since the cancellation notice is the
one that explains the outcome. A workflow cancellation for any other reason,
a stock one or a code a newer publisher states, still sends a decline beside
it, so a new workflow path that cancels ahead of a decline has to be added
here. A timeout from a publisher that predates `Origin` is suppressed as the
customer's, as it was.

**Amended by
[ADR-419](ADR-419-a-customer-is-told-that-the-price-of-an-unpaid-order-changed-3191.md)**:
a decline is withheld beside a workflow cancellation for `price_declined` or `price_unanswered` too, not only beside
one for `payment_timeout`.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
