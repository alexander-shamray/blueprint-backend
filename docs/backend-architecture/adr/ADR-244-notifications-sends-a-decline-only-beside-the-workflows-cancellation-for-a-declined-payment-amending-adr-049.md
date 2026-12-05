# ADR-244 — Notifications sends a decline only beside the workflow's cancellation for a declined payment, amending ADR-049

**Decision.** Notifications sends a `PaymentDeclined` notice only when its
own record of the order holds the cancellation the decline caused: origin
`workflow` and reason `payment_declined`. Every other cancellation suppresses
the decline: one a caller made, one with no origin or a third, as before, and
now the workflow's for any other reason, `payment_timeout` the one that
meets a decline today. The rule reads `OrderCancelled`'s origin first
and its reason second, and still never reads `PaymentDeclined.Reason`; a
decline still waits for its order's cancellation before either is decided.
This narrows the last sentence of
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
([§9.6](../09-messaging.md)), so it meets no decline. A decline tells the
customer something only where it is why the order was cancelled. Keying on
the decline's own reason, `order_cancelled`, would say the same thing, but
that reason has two authors, the provider and Payments, and ADR-049's
forbidding a branch on it is what makes the second author tolerable; a
channel reporting the code `order_cancelled` would be read as Payments. The
cancellation's reason is the workflow's own vocabulary once the origin says
the workflow stated it
([ADR-087](ADR-087-a-caller-cancels-an-order-only-as-a-customer-request.md)),
which is the order Appendix E's buyer map already reads them in, and it is on
the record Notifications already waits for, so nothing new is stored.
**Consequences.** A provider's genuine decline that lands after the workflow
cancelled the order for another reason is suppressed too, since the
cancellation notice is the one that explains the outcome. An `OrderCancelled`
recorded with a workflow origin and a reason this rule does not know, as a
newer publisher could send, suppresses the decline: the reading that claims
least. A workflow cancellation from a publisher that predates `Origin` still
loses its decline, as it did. And the rule now reads two fields of Ordering's
event where it read one, so a new `CancelReasons` code the workflow states for
a declined payment has to be added here as well as to the buyer map.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
