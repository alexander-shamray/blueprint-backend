# ADR-327 — An amended order's final total is an eighth notice, sent on OrderPacked above revision zero (#2488), amending ADR-120 and ADR-270

**Decision.** Notifications consumes `Ordering.V2.OrderPacked` on
`notifications-events` and owes one notice under the template key
`order-packed`, carrying the order's reference, the instant and the final
total with its currency, only when the event's `Revision` is above zero. An
order never amended owes nothing, since `OrderConfirmed`'s notice already
stated its total, and that notice's `Amount` stays the ordered total. The
revision is the whole test: an order amended back to what was ordered is
still told its final total, so the text states the total as final and never
claims that it changed.
The event names no customer, so the notice is recorded as a shipment's is,
against the order record an `OrderPlaced` or `OrderConfirmed` wrote. The key
is an eighth service topic of
[ADR-120](ADR-120-channel-preferences-are-a-consent-journal-notifications-keeps-per-subject-topic-and-channel-and-an-erasure-anonymises-it-474.md)'s
vocabulary, after `order-confirmed`, so it defaults on for every channel and
a subject may withdraw it like any other; its push and SMS name the order's
reference alone, as
[ADR-270](ADR-270-sms-is-a-third-channel-sent-over-a-neutral-protocol-to-a-number-the-customer-cannot-edit-2505-amending-adr-052-and-adr-120.md)
requires. The reference values require `order-packed/email`, as they require
the email of the other seven. `owed.txt` drops Notifications' line.
**Why.** An amendment moves what the customer is charged
([ADR-319](ADR-319-a-confirmed-order-is-amended-to-what-was-packed-within-its-bounds-and-the-amount-held-2488.md)),
and the confirmation they were sent states the ordered total, so without a
second notice the first word of the change is the charge itself. The
[measured-goods design](../../superpowers/specs/2026-12-04-measured-goods-and-order-amendment-design.md)
makes telling the customer the final total its sixth goal, and section 5.9
places the notice on `OrderPacked` above revision zero. It is sent on
`OrderPacked` rather than on each `OrderAmended` because the total is final
only then, so one notice is sent however many amendments came before it.
It is about the customer's own order, which is
[ADR-053](ADR-053-a-jurisdiction-is-a-value-the-deployment-is-given.md)'s
test of a service message. Making it a recipient-only notice outside the
vocabulary was rejected: a key that is not a topic defaults off, so it would
never be sent, and a subject could not see or withdraw it.
**Consequences.** The preferences read answers eight topics, so a client
that hard-coded seven shows a row it has no label for until it adds one, and
every deployment's template set needs `order-packed`'s mail, push and SMS in
each of its languages or the host refuses to start. The roll-out has an
order, as ADR-270's had: an older BFF in front of the new API meets a topic
outside its vocabulary and answers the whole preferences read 500, so the
BFF is deployed before Notifications' API; and a host on an older image
refuses at start a required pair naming a topic it does not know, so a
deployment requires `order-packed/email` only once both Notifications hosts
run this release. With the packing step
off, every order is packed at revision zero and the template is never used.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
