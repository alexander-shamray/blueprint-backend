# ADR-258 — A refund has its own identity and lifecycle, and RefundPayment asks for one, amending ADR-234, ADR-241, ADR-246, ADR-249, ADR-252, ADR-255, ADR-256 and ADR-257

**Decision.** A `Refund` has an id of its own, `RefundId`: the id its provider
is sent and the identity that makes a second call a replay. An order may have
several. A refund carries its kind, `Void` or `Refund`, its status, `Accepted`,
`Succeeded` or `Failed`, its amount, the reason it was asked for, when it was
asked for and when it settled, and why it failed. The row a cancellation's void
writes is of kind `Void`, keyed by its order's id and settled as it is written.
`Refund` is an entity of the payment's aggregate and no root of its own.

A provider's answer to a refund becomes its status in one place,
`RefundAnswers`: made at once it is `Succeeded`, declined it is `Failed` with
the provider's code, and only accepted it stays `Accepted` and its payment owes
a check. An accepted refund is settled by one rule, `RefundVerdict`, from two
sides: a `refund_succeeded` or `refund_failed` notification that names it
([ADR-241](ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)),
and the reconciliation loop
([ADR-252](ADR-252-payments-worker-asks-a-provider-about-unreported-payments-and-may-be-switched-off-amending-adr-104-adr-235-adr-241-and-adr-250.md)),
which now also claims a `Captured` or `Unreturned` intent that has an accepted
refund and settles each one the provider's read shows settled. A refund that
succeeds publishes `PaymentRefunded` once, with its own amount and, new on the
contract and optional, its `RefundId`. One that fails publishes
`PaymentRefundFailed`, which Ordering consumes on `ordering-commands` and raises
as a `refund_failed` review ([§9.6](../09-messaging.md)).

The three refunds made before this decision go through that lifecycle under the
ids they had: a cancellation's, `RefundRequest.CancellationRefundId`
([ADR-257](ADR-257-a-payment-is-captured-on-despatch-and-a-capture-refused-for-good-is-a-review-amending-adr-234-adr-235-adr-241-adr-245-and-adr-248.md));
the one-step refund's, `OneStepRefundId`
([ADR-234](ADR-234-a-payment-provider-is-a-named-channel-behind-one-port-and-the-neutral-protocol-is-versioned-adding-to-adr-055.md),
[ADR-246](ADR-246-money-taken-in-one-step-and-not-returned-is-kept-unreturned-and-the-cancellation-that-follows-declines-nothing.md));
and a late return's, `LateRefundId`
([ADR-255](ADR-255-a-late-payments-money-is-returned-by-the-reconciliation-loop-amending-adr-241-adr-250-adr-252-and-adr-253.md)).
Each now writes its row whatever its provider answers, but one: a one-step
refund for an intent already cancelled that is not made at once still faults
and rolls back, as ADR-246 has it, and writes no row.

`RefundPayment` asks for a fourth: a command on `payments-commands`, and `POST
/v1/payments/{orderId}/refunds` under `PaymentsPermissions.Admin`, which the
gateway forwards as the route `payments-refund`. The caller supplies the
refund's id, so the same refund asked again changes nothing. It refunds a
`Captured` intent, in full or in part, up to what was captured less every refund
that has not failed, and in part only where the channel's capabilities offer
`partialRefund`. A refusal is one of `RefundErrors`' codes and asks the
provider for no refund. The intent stays `Captured` however much has gone back.

`GET /v1/payments/{orderId}` lists the order's refunds in `refunds`, which
replaces the one `refund` it answered. The BFF keeps each refund once in
`bff.OrderRefunds`, and an order's refunded amount is their sum.
The simulator's console reports an accepted refund's verdict
([ADR-249](ADR-249-the-payment-simulator-calls-back-through-a-console-that-reads-its-log-and-signs-a-verdict.md)).

**Why.** ADR-257 left a cancellation's refund that the provider only accepted,
or declined, as an error line: no row said the money was owed and nothing asked
again. A row keyed by its order could be one refund and no more, and a row with
no status could say only that it was done, so neither a refund in part nor one
still on its way had anywhere to be recorded. The id is the caller's because a
provider replays its first answer for an id: a sender that retries, on either
wire, then asks for the refund it asked for before. An id this service works
out for a payment's own refund or void, the order's id or one of
`RefundRequest`'s three masks of it, is refused to a caller as in use, for
any order that has a payment: taken, it would stand in the place of the
refund a cancellation or a late return makes.

`Refund` is an entity and not a root because [§6.3](../06-cqrs.md)'s
`TransactionBehavior` refuses a unit that modifies two roots, and a refund's
settlement and its intent's move are one fact. The one-step refund that succeeds
ends the intent, and the last accepted refund that settles ends the payment's
checks; two units would leave a moment where the two rows disagree and a crash
between them a state nothing repairs.

The intent gains no `Refunded` status. It would be false of a refund in part, a
second status no older reader could read, and nothing branches on it: what is
left to refund is read from the refunds under the same lock.

The loop is widened, not doubled. It already asks with no unit open, leases a
row, backs a faulting channel off and takes a row again when a pod dies. A
failed refund is a review and not a retry, because a provider replays a refusal
for as long as the id is the same, and a new id is a new decision that a person
makes.

**Consequences.** `PaymentRefunded` is published where it was not. A one-step
refund that succeeds, and a late payment's return, now tell the customer of a
refund and mark the order refunded in the BFF, which ADR-255 chose against for
want of an identity. A message of the version before carries no `RefundId`, and
a consumer that needs one takes the order's id for it, as the BFF does.

Ordering keeps one review row for an order and a reason, so a second refund of
one order that fails while the first's row is open raises no second row; the
payment read lists both. A `refund_failed` notification carries no reason, so
the refund records `refund_failed`. A refund the endpoint asks for and the
provider declines answers `200` with the refund `Failed` and raises the review
as well, so the operator who asked is told twice.

The endpoint answers an order Payments holds no payment for as it answers one
with nothing captured, `422` with `payment.refund.nothing_captured`, and not
`404`. An `Unreturned` intent and a `Cancelled` one are refused under that code
too: where a one-step payment's refund or a late payment's refund has failed,
the money is still returned at the provider by hand, and nothing in this
repository moves an `Unreturned` intent whose refund failed. A refund made at
the provider's console is not this service's: its notifications name an id
Payments does not hold and are `unapplied`, and the endpoint, not knowing of it,
may ask for more than the provider will give and be declined.

A payment's first accepted refund owes its check at once, made on the loop's
next pass once the payment is `ReconciliationOptions.PendingAge` old, and
one accepted while an earlier refund's check is waiting shares that check;
the ones after it wait from the interval the payment's earlier checks had
reached, up to `ReconciliationOptions.MaxInterval`. The claim's
new arm is an `EXISTS` over `IX_Refunds_OrderId` for rows the check's own
index has already narrowed. A check that settles a refund counts `settled`,
so
[ADR-256](ADR-256-payments-ingress-and-reconciliation-loop-are-alerted-on-each-with-a-runbook-amending-adr-250-adr-252-adr-253-and-adr-255.md)'s
fourth rule now also counts refunds the loop had to find. One whose read shows
other money counts `mismatch`, alerts as that record's second rule does, and
stays `Accepted`. The overdue histogram records pending payments alone, so an
accepted refund that never settles is asked about for ever and alerts nobody;
that alert, and any instrument that counts refunds, is owed with the capture's.

`payments.Refunds` is reshaped in one migration: its key moves from the order to
the refund, and every row is kept. A void's row keeps its order's id; a
cancellation refund of a captured payment is re-keyed to `CancellationRefundId`,
so a redelivery finds it. The way down keeps one succeeded row an order and
deletes the rest. The version before cannot insert into the new shape, so this
is not one of [§7.4](../07-persistence.md)'s additive changes: the release that
carries it is made as
[ADR-235](ADR-235-a-payment-intent-may-be-pending-on-its-customer-and-start-is-called-between-two-units-of-work-amending-adr-049-and-adr-218.md)'s
was, with Payments' consuming endpoints stopped until no replica of the version
before is left. The column that holds when a refund was asked for is still named
`VoidedAt`; renaming it is an expand and contract of its own, and is owed. The
domain admits a refund of nothing, which a one-step payment of nothing would
make, and both wires refuse one.

The BFF's migration is additive and copies each refund already recorded; its way
down drops the table and leaves each order its sum. `refundedAt` is now the
earliest refund's instant, a later refund moves the row's `asOf`, and a refund
no longer implies a cancellation.

`payments-refund` is the first write under Payments' path that the edge
forwards; the notification ingress is still not the gateway's. A refund posted
for an order id that is no GUID is answered `404` by the edge's route
constraint, before Payments' validator. The saga is unchanged and sends no
`RefundPayment`: the money it escalates over is an authorisation, which this
command does not undo. The simulator keeps no state, so its console pins the
read of a payment to list the refund it settled.

**Amended by
[ADR-260](ADR-260-a-refund-accepted-and-not-settled-within-an-age-is-counted-and-alerted-on-2424-amending-adr-256-and-adr-258.md)**:
"alerts nobody" above no longer holds of an accepted refund that never settles,
and the alert and the instrument listed as owed for refunds are done. Nor is
every such refund "asked about for ever": a cancelled payment's checks can end
with its refund still accepted, and it is counted all the same. The capture's
alert is still owed.

**Amended by
[ADR-261](ADR-261-a-late-payment-is-checked-until-its-money-is-back-and-a-capture-is-counted.md)**:
the capture's alert is done, and so is its metric. A late payment whose refund
has failed is asked about until its money is back.

**Amended by
[ADR-271](ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md)**:
a provider's answer to a refund has a fourth case, a refund a person makes. It
is recorded as `Accepted` and its payment owes no check, so its notification
alone settles it.

**Amended by
[ADR-361](ADR-361-a-capture-and-a-refund-name-their-channel-and-a-refund-may-name-its-orders-lines-2495.md)**:
a refund may name the order lines it is for, the same id with other lines is
refused, and `PaymentRefunded` names the payment's channel.

**Amended by
[ADR-372](ADR-372-an-order-may-have-several-payments-each-supplement-keyed-by-a-sequence-and-answered-by-events-of-its-own-2491.md)**:
the ids given here by an order's id are its first payment's. A supplement's void
draws its own, its other refunds take an HMAC under its secret, and
`RefundPayment` may name the payment it returns.

**Amended by [ADR-416](ADR-416-the-buyers-order-shows-until-when-its-price-is-held-and-the-new-price-put-to-them-3190.md)**:
the BFF neither keeps nor sums a refund that names an `EndedAttempt`, so such a late payment's return does not mark the
order refunded.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
