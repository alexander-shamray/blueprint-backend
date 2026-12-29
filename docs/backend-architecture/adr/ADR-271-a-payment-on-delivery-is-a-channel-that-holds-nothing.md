# ADR-271 — A payment on delivery is a channel that holds nothing, and is captured when its collection is reported (#2517), amending ADR-234, ADR-241, ADR-251, ADR-257 and ADR-258

**Decision.** A payment channel may be of the kind `on-delivery`, stated as
`Payments:Channels:<name>:Kind`. Such a channel has no provider: no address,
credential or presentation setting, each of which refuses the host's start, and
a notification secret, which is required there alone. A channel with a provider
states no kind, and any other value refuses the start.

Its adapter, `OnDeliveryProvider`, dials nobody. It answers a start with
`StartResult.OnDelivery` and the order's id as the reference, and the intent
takes a new status, `OnDelivery`, from `Pending`. `PaymentAuthorised` is
published with the new optional member `OnDelivery` set, so the order goes
ahead as on any channel. The BFF's projection keeps no authorised amount for
it.

The money is recorded when the channel reports it, through
[ADR-241](ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)'s
signed ingress and nothing else. A despatch takes nothing from an `OnDelivery`
intent, and `CapturePayment` is refused as
`payment.capture.collected_on_delivery`. By what is reported:

| Report | The intent | Published | Outcome |
|---|---|---|---|
| `captured` for the whole amount | `Captured` | `PaymentCaptured` | `applied` |
| `captured` for less | `Captured`, for what was collected | `PaymentCaptured`, and `PaymentCaptureFailed` with `collected_short` | `applied` |
| `captured` for more, for another currency, or for nothing where something was due | Unchanged | Nothing | `mismatch` |
| `declined`, the first time | Unchanged, with the refusal recorded | `PaymentCaptureFailed`, with the report's reason or `refused_on_delivery` | `applied` |
| `declined` again, or for a cancelled order | Unchanged | Nothing | `repeat` |
| `captured` for a cancelled order | `Captured`, for what was collected | `PaymentCaptured` and `PaymentReportedAfterCancellation` | `late` |
| `authorised` | Unchanged | Nothing | `conflict` |

A second `captured` report is a `repeat`, whatever its amount. Ordering raises
its existing `capture_failed` and `payment_after_cancellation` reviews from
those events, and no payment on delivery moves an order: a shipped one stays
shipped. A cancellation that finds an `OnDelivery` intent voids and refunds
nothing, and publishes nothing.

A refund is made by a person. The adapter answers `RefundResult.AwaitingReport`,
which records the refund as `Accepted` and owes no check, and the channel's
`refund_succeeded` or `refund_failed` report settles it.

The receipt follows from what is captured. A sale receipt is due when the order
is packed and the captured sum less refunds equals its total
([the receipts design](../../superpowers/specs/2026-12-04-order-amounts-and-receipts-design.md),
section 6.2), so for a packed order a payment collected in full makes it due
when it is reported. One refused or collected short makes none due, nor does
money collected for a cancelled order, which is no sale. The design is
[`2026-12-08-payment-on-delivery-design.md`](../../superpowers/specs/2026-12-08-payment-on-delivery-design.md),
section 7.

**Why.** The owner reopened payment on delivery, which the payments design had
named a non-goal, because an adopter that delivers with its own staff needs it.
A connector that approves every start was the way to get it before, and it
makes the platform state a hold nobody has and a capture on the day the parcel
left. A kind of channel keeps one intent, one lock, one notification log and one
refund lifecycle for an order however it is paid.

The order goes ahead on `PaymentAuthorised` and not on a new event because the
saga asks one thing, whether it may, and a second event with the same answer
would be a second transition in every state that has the first. The member says
what differs, for the one consumer that shows an amount.

The report is the capture because a delivery is not a payment:
`ShipmentDelivered` says where the parcel is. The reference is the order's id
because whoever delivers the order has it, and an id minted here would have to
be carried out to them first.

A short collection is both events because either alone loses a fact: the money
taken, which a refund is measured against, or the money missing, which a person
has to pursue. A second report does not add to the first because a sender that
repeats itself under a new event id would then be money. A refusal leaves the
intent open because a courier returns.

The adapter faults on a capture, a void and a read by reference, which no
payment of its own asks for; a read by a start's key answers that nothing is
held. A name that changed kind under its open payments would otherwise have
a provider's hold recorded as released, which the provider still has.

**Consequences.** A channel's name keeps its kind while a payment opened on it
is open; a deployment that moves to payment on delivery adds a channel and moves
the default.

The version before cannot read `OnDelivery`. A channel of this kind is
configured once no replica of that version is left, and the release is not
rolled back while an intent holds the status. A BFF of the version before
ignores the member and records the amount as authorised. There is no migration.

Nothing counts or alerts on a payment whose collection is never reported. It
stays `OnDelivery` for good, and its channel stays one `ChannelCoverageCheck`
warns about when it is not configured, a cancelled order's included. No check
asks about such a channel, so a report its ingress refused is recorded only if
it is sent again, and no alert sees a channel that has stopped reporting.

Once a payment is collected, the buyer's order detail carries a `payment` whose
members are all null until a refund, as it does for any capture with no
authorisation recorded.

`payments.captures` counts none of these endings, since no capture is asked for,
so `PaymentNotCaptured` does not fire for a refusal at the door. The review is
the only record of one, and no loaded rule reads the reviews yet
([§13.6](../13-observability.md)). `payments.refunds.overdue`
([ADR-260](ADR-260-a-refund-accepted-and-not-settled-within-an-age-is-counted-and-alerted-on-2424-amending-adr-256-and-adr-258.md))
does count a refund nobody reported made, and only a report ends it.

An order cancelled after it was confirmed raises `cancelled_after_confirmation`,
and one cancelled while its payment is being opened can raise
`payment_authorised_during_compensation`, with nothing held in either case,
because the saga does not read the member. The steps for both read the intent,
which says so.

The platform records what its channel reports. Whoever holds the notification
secret says what was collected, as a provider does, and no reading of the
collector's own books checks it.

The customer still does not choose how to pay: the channel is
`Payments:DefaultChannel`
([ADR-234](ADR-234-a-payment-provider-is-a-named-channel-behind-one-port-and-the-neutral-protocol-is-versioned-adding-to-adr-055.md)).

**Amended by
[ADR-281](ADR-281-a-payment-on-delivery-nobody-reports-on-is-counted-from-its-opening-and-alerted-on-2533-amending-adr-256-and-adr-271.md)**:
"Nothing counts or alerts on a payment whose collection is never reported" and
"no alert sees a channel that has stopped reporting" above no longer hold. Such
a payment is counted once it is an age past its opening, unless a refusal was
reported or its order was cancelled, and that is also when a silent channel is
seen.

**Amended by
[ADR-323](ADR-323-a-payment-collected-on-delivery-is-short-only-of-the-orders-amended-total-2691.md)**:
"the whole amount" in the table above is what is due: the order record's
amended total, within the amount the payment was opened for. A collection
below it is the one captured with `collected_short`, and one above it, within
that amount, is captured, `applied` and logged for a person.

**Amended by
[ADR-354](ADR-354-receipts-is-a-service-of-its-own-and-a-sale-receipt-is-due-once-a-packed-orders-total-is-taken-2495.md)**:
a sale receipt is due when what was captured is the order's total, whatever was
refunded since, as well as when the refunds bring a larger sum down to it. Read
as the second alone, the rule in the Decision above loses the receipt of an
order whose refund is delivered before its packing.

**Amended by
[ADR-372](ADR-372-an-order-may-have-several-payments-each-supplement-keyed-by-a-sequence-and-answered-by-events-of-its-own-2491.md)**:
the order's id is the reference of its first payment. A supplement due on
delivery has its sequence after it, and what is due of each is that payment's
share of the total.

**Amended by
[ADR-434](ADR-434-an-order-names-the-payment-channel-it-is-paid-through-3238.md)**:
"The customer still does not choose how to pay" above no longer holds. An order
may name its channel, one of this kind included, and the default is for an
order that names none.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
