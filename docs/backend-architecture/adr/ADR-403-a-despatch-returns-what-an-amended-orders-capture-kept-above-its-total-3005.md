# ADR-403 — A despatch returns what an amended order's capture kept above its total (#3005), amending ADR-257, ADR-322 and ADR-399

**Decision.** A `ShipmentDispatched` that finds a payment `Captured` still
takes nothing, and now returns what the payment keeps above its share of an
amended order's total. The excess is what was captured less every refund that
has not failed
([ADR-258](ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)),
above the share
[ADR-372](ADR-372-an-order-may-have-several-payments-each-supplement-keyed-by-a-sequence-and-answered-by-events-of-its-own-2491.md)
gives the payment, and never more than all the order's payments keep, or are
still to take, above the total. The refund is
[ADR-322](ADR-322-payments-takes-an-amended-orders-total-at-its-revision-and-refunds-what-a-capture-keeps-above-it-2488.md)'s,
with its reason and its id at the record's revision
([ADR-325](ADR-325-an-amendments-refund-id-is-an-hmac-of-its-revision-under-a-key-each-payment-draws-2693.md)).
The same delivery does it for each captured supplement that is part of the
order, a unit each.

Nothing is returned for an order never amended, for a cancelled one, or where a
refund at that revision was already asked of the payment or of a newer one: the
amendment returns from the newest payment back, and is still on its way to this
one. Nor is it on a channel that does not state `HoldBeforeCapture`: only a hold
is captured whole for less than it, and what was collected on delivery above the
total stays a person's to return
([ADR-323](ADR-323-a-payment-collected-on-delivery-is-short-only-of-the-orders-amended-total-2691.md)).
A `CapturePayment` that finds the payment captured changes nothing, as before.
**Why.** A channel that captures only the whole of a hold has the difference
refunded in the capture's own unit. Where that unit faults after the provider
has captured, the provider's notification moves the intent to `Captured`
([ADR-257](ADR-257-a-payment-is-captured-on-despatch-and-a-capture-refused-for-good-is-a-review-amending-adr-234-adr-235-adr-241-adr-245-and-adr-248.md)),
and the despatch delivered again found it captured and stopped. The difference
stayed with the shop, and nothing said so. That delivery carries the message the
faulted unit was handling, so it finishes the unit's work: where no amendment
and no other refund came between, the refund's amount and id are the ones the
unit asked with, and a refund the provider did make is replayed and only
recorded.

Asking for the refund where the notification is applied was rejected: that unit
answers the provider and calls none
([ADR-241](ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)).
An error line there alone was rejected too, since it leaves to a person what the
redelivery can do.
**Consequences.** The return waits for a delivery. A despatch that has used up
its retries sits in the error queue, and the difference is returned when a
person sends it again. Until then nothing says that it is owed.

A capture above an amended total is returned whoever made it. One made at the
provider's console, or asked for by a `CapturePayment` naming more than the
order now owes, goes back down to the total when a despatch finds it.

A refund whose answer was lost with the faulted unit is recorded nowhere until
the redelivery. An amendment handled in between moves the revision, so the
redelivery asks under another id for the whole new difference, and the first
refund goes back as well. A hold the redelivery captures again has the same
window.

Another refund recorded in between, or a supplement applied, changes the amount
and not the id. A provider that already refunded under that id refuses the
second amount, which no retry mends. The despatch then logs the error line and
goes on, so the order's supplements are still captured. The first refund is the
provider's alone until a person acts on the line, and a supplement taken
meanwhile returns its part of a difference that refund already covered.

A channel that returns only the whole of a payment is still not asked for a part
of one, and the error line is logged on every such delivery. An order never
amended that was captured above its total keeps it, as
[ADR-387](ADR-387-a-payment-taken-in-one-step-is-its-verdict-and-its-capture-3016.md)
leaves it, for a person.

Receipts reads the late refund as ADR-399 says of one a person makes: the
capture stated nothing, so the refund can get a receipt of its own.

**Amended by
[ADR-406](ADR-406-a-refund-an-order-is-owed-is-saved-before-its-provider-is-asked-3072.md)**:
a refund whose answer was lost is on record, so an amendment, another refund or
a supplement in between counts it, and the redelivery asks for the same amount
under the same id. The two paragraphs above that open "A refund whose answer was
lost" and "Another refund recorded in between" hold no longer. Nor is the
difference "refunded in the capture's own unit": that unit saves the refund, and
a later one asks for it. A refund the provider still refuses as another keeps
its row, and the message fails once the order's other refunds and captures are
done.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
