# ADR-257 — A payment is captured on despatch, and a capture refused for good is a review, amending ADR-234, ADR-235, ADR-241, ADR-245 and ADR-248

**Decision.** A `PaymentIntent` gains the status `Captured`, reached from
`Authorised` alone, with the amount taken and the instant beside it.
`CapturePaymentCommand` moves it, and two messages dispatch that command:
`ShipmentDispatched`, which Payments now consumes on `payments-events` and
answers by capturing the total its order record holds, and the bus command
`CapturePayment`, accepted on `payments-commands`, which names an amount and
a currency. The handler takes the order's lock first, as every writer of the
order does, and by what it finds:

| It finds | What is done |
|---|---|
| A `Captured` intent | Nothing: the second trigger of either kind changes nothing |
| No intent, or one that is not `Authorised` | Refused as `payment.capture.no_authorisation` |
| A capture already refused for good | Nothing, and no call |
| An order recorded as cancelled | No call; the capture is recorded as failed with `authorisation_voided` |
| A currency other than the intent's | Refused as `payment.capture.currency_mismatch` |
| An amount above the one authorised | Refused as `payment.capture.above_authorised` |
| A lower amount on a channel whose `ProviderCapabilities.PartialCapture` is unset | Refused as `payment.capture.partial_unsupported` |
| Anything else | `IPaymentProvider.CaptureAsync` under `capture:{OrderId}`, inside the unit |

A refusal is a rule failure, which `CommandConsumer` acknowledges, counts
and logs, and it makes no provider call. A capture of less than was held
releases the rest at the provider. A capture the provider makes moves the
intent and publishes `PaymentCaptured`, with the order, the reference, the
amount and the currency. One it declines leaves the intent `Authorised`,
stamps `CaptureFailedAt` and `CaptureFailureReason` once, logs an error and
publishes `PaymentCaptureFailed`, with the order and the reason. A fault is
neither: it leaves the handler, and the bus delivers the message again
under
[ADR-247](ADR-247-a-provider-channel-whose-circuit-is-open-holds-back-its-own-messages-and-no-payments-endpoint-stops.md)'s
rules.

Ordering consumes `PaymentCaptureFailed` on `ordering-commands`, beside the
saga and not through it, and raises a review under the new reason
`capture_failed`, as
[ADR-241](ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)
has it raise one for a late payment. The BFF's projection consumes
`PaymentCaptured` into two set-once columns of `bff.Orders`, and no
response returns them.

A provider's `captured` notification for an
`Authorised` intent whose order is not cancelled and whose amount is within
the one held moves the intent the same way and publishes `PaymentCaptured`
once; for a `Captured` intent it is a `repeat`, as an `authorised` one is.
More than was held is a `mismatch`. The reconciliation loop claims nothing
it did not claim before.

`OrderCancelled` finding a `Captured` intent refunds what was taken, under
`RefundRequest.CancellationRefundId`, a third deterministic id beside the
one-step refund's and the late return's. A refund the provider makes at
once writes a `Refund` row and publishes `PaymentRefunded`. One it only
accepts, or declines, writes no row and publishes nothing: an error is
logged and the message is done.

`GET /v1/payments/{orderId}` shows the amount captured and when, and a
refused capture's instant and reason.

**Why.** An authorisation is a hold, and the despatch is the moment the
goods become the customer's, so it is the latest the money can be taken
without shipping on credit and the earliest it can be taken without holding
money for goods not sent. Payments reads the event itself because the saga
ends on it: a command the saga sent would be one more message whose only
content is the event's.

`CapturePayment` exists for an adopter whose despatch is not the trigger,
or who ships part of an order and takes part of the money. The two triggers
share one handler and one key, so whichever arrives second finds `Captured`
and stops.

The call is made inside the unit and under the lock, as a cancellation's
void is, because a capture has one answer worth recording and the key makes
a retried unit a replay. A cancellation and a capture of one order
therefore run one after the other: the money is taken and then refunded, or
the authorisation is voided and the capture finds nothing held.

A decline is recorded on the intent because the key would replay it: a
second message for the order would otherwise ask the provider again and
publish a second failure for the same refusal.

The failure is an event Ordering consumes, not a command Payments sends,
for ADR-241's reason: Payments holds no address of another service's queue
and no `write` on it
([ADR-036](ADR-036-the-broker-has-a-per-service-identity.md)). It is a
review and not a cancellation because a shipment is not recalled by a
message.

`PaymentCaptured` has a consumer because
[§3.2](../03-bounded-contexts.md) closes both ways and the messaging gate
holds it to that: an event nobody binds is unroutable. The BFF's projection
is the reader that will want the fact first.

**Consequences.** A capture refused for good is not tried again by
anything. The review is the only thing that tells a person an order left
unpaid, and what they do about it is theirs:
[`docs/runbooks/order-review.md`](../../runbooks/order-review.md) has the
steps. A capture made at the provider's console afterwards is reported by
notification and moves the intent, so the read comes right; nothing
withdraws the review.

`authorisation_voided` is reported the same way though no provider refused
anything: a capture was asked for an order Payments had recorded as
cancelled. Where a despatch asked, a parcel left, Ordering raises
`cancelled_after_confirmation` for the same order by its own route, and a
person gets two rows for one fault; where `CapturePayment` asked, no parcel
need have left, and the second row is there only for an order cancelled
after it was confirmed.

The saga is unchanged and waits on no capture: an order reads shipped
whether or not its money was taken. `PaymentCaptured` reaches no customer,
since no response returns the BFF's columns and Notifications does not
consume it; `tools/bff-replay` replays it as one of
[ADR-051](ADR-051-the-buyers-order-read-is-a-projection-in-the-bff.md)'s
events, now ten, and a write moves the row's `asOf` with nothing a client
can see changed.

A refund on cancellation that the provider only accepts, or declines, is
an error line and nothing else. No row says the money is owed, no check
asks again, and `PaymentRefunded` is not published though the customer's
money is on its way or is not. The refund lifecycle owes that: a refund's
own identity and status, its settlement by `refund_succeeded` and
`refund_failed`, partial refunds, a `RefundPayment` command and an
operator's refund endpoint. None is built here. `Refund.Returned` writes
its instant to the column named `VoidedAt`, which that change renames.

A channel that takes the money in one step is handled as
[ADR-246](ADR-246-money-taken-in-one-step-and-not-returned-is-kept-unreturned-and-the-cancellation-that-follows-declines-nothing.md)
left it: refunded at once and recorded as declined, or kept `Unreturned`.
It does not become `Captured`, so
[ADR-234](ADR-234-a-payment-provider-is-a-named-channel-behind-one-port-and-the-neutral-protocol-is-versioned-adding-to-adr-055.md)'s
"until a captured payment can be refunded on cancellation" is now a
condition met and a behaviour not yet changed. A `captured` report for a
`Pending` intent is still `unapplied`.

A capture after the cancellation's void is still only reported
([ADR-245](ADR-245-the-notification-ingress-charges-a-channel-for-signed-requests-alone-and-reports-a-capture-after-a-void-amending-adr-241.md)),
and that money is still a person's
([ADR-255](ADR-255-a-late-payments-money-is-returned-by-the-reconciliation-loop-amending-adr-241-adr-250-adr-252-and-adr-253.md)).

Both triggers share the key, so a despatch's capture whose unit fails
after the provider answered, followed by a `CapturePayment` for another
amount, is the same key with another body: the provider refuses it, the
message faults, and it goes to the error queue while the despatch's
redelivery completes the capture.

`CapturePayment` is refused, not held, when it arrives before the
authorisation it captures; a sender that can outrun its own authorisation
sends it again. No instrument counts captures or their refusals: the
`Error` lines and the review are the signal, and a metric with its alert is
owed.

The version before this one cannot read `Captured`, so the release that
carries it is made as
[ADR-235](ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)'s
was, with Payments' consuming endpoints stopped until no replica of the
version before is left, and it is not rolled back while an intent holds the
status. Payments' migration adds four nullable columns, and the BFF's two
with a constraint, and neither moves a row. `payments-svc` gains the
Shipping contracts in its broker grants.

**Amended by
[ADR-258](ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)**:
"One it only accepts, or declines, writes no row and publishes nothing" and "is
an error line and nothing else" above no longer hold. A cancellation's refund is
a row whatever the provider answers: accepted, it is settled by its notification
or by the loop, and declined, it raises a `refund_failed` review. "The
reconciliation loop claims nothing it did not claim before" no longer holds
either. The refund lifecycle this record lists as owed is built, but for the
rename of `VoidedAt`, which is still owed; `Refund.Returned` is gone, and
`Refund.Requested` writes that column.

**Amended by
[ADR-261](ADR-261-a-late-payment-is-checked-until-its-money-is-back-and-a-capture-is-counted.md)**:
`CapturePaymentCommand` dispatches `TakeCaptureCommand`, whose handler is the
one the table above describes. "No instrument counts captures or their refusals"
no longer holds, and the metric and its alert are done, so the review is not
"the only thing that tells a person an order left unpaid", though it is what
stays once the alert has cleared. "A write moves the row's `asOf` with nothing a
client can see changed" no longer holds either.

**Amended by
[ADR-271](ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md)**:
`Captured` is reached from `OnDelivery` as well as from `Authorised`. The
table's second row no longer holds of an `OnDelivery` intent: a despatch finds
nothing to do there, and `CapturePayment` is refused under a code of its own.
`PaymentCaptureFailed` is also what a payment refused or collected short on
delivery publishes, and in the second case the intent is `Captured`.

**Amended by
[ADR-372](ADR-372-an-order-may-have-several-payments-each-supplement-keyed-by-a-sequence-and-answered-by-events-of-its-own-2491.md)**:
a despatch captures every payment of the order, each supplement already applied
in full and the first for the rest of the total. `CapturePayment` takes its
amount from the first payment alone, and one refused capture leaves the others
taken.

**Amended by
[ADR-387](ADR-387-a-payment-taken-in-one-step-is-its-verdict-and-its-capture-3016.md)**:
`Captured` is reached from `Pending` as well, on a channel that takes the money
in one step. "It does not become `Captured`" and "A `captured` report for a
`Pending` intent is still `unapplied`" above no longer hold.

**Amended by
[ADR-403](ADR-403-a-despatch-returns-what-an-amended-orders-capture-kept-above-its-total-3005.md)**:
a `Captured` intent is no longer always left as it is. A despatch that finds one
takes nothing, and returns what it keeps above an amended order's total.
`CapturePayment` still changes nothing there.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
