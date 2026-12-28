# ADR-336 — A customer is told that an amendment waits for their answer, by a notice no preference switches off (#2738), amending ADR-120, ADR-270 and ADR-335

**Decision.** Notifications consumes `Ordering.V2.OrderAmendmentProposed` on
`notifications-amendment-events`, a queue no earlier release listens on
([ADR-283](ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)),
and owes one notice for it under the template key `order-amendment-proposed`:
by mail always, and by push and SMS where the deployment sends them, as every
notice is. It carries the order's reference, the instant and the total the
order would come to; its push and SMS name the reference alone. The event
names no customer, so the notice is recorded as a shipment's is, against the
order record an `OrderPlaced` or `OrderConfirmed` wrote. The key is a service
topic of
[ADR-120](ADR-120-channel-preferences-are-a-consent-journal-notifications-keeps-per-subject-topic-and-channel-and-an-erasure-anonymises-it-474.md)'s
vocabulary, after `order-confirmed`, and the one topic no preference switches
off in any deployment: `ConsentVocabulary.IsAlwaysSent` names it, and
`RequiredPairs` holds it on every channel whatever `Jurisdiction:Required`
lists. The preferences read shows its pairs as `required`, and a write naming
one is refused with `preference.required`.
**Why.** [ADR-335](ADR-335-an-amendment-the-customer-must-agree-to-is-a-proposal-they-accept-or-decline-before-it-expires-2490-amending-adr-319.md)
puts an amendment to the customer and closes it when they have not answered in
time, and the only place they could learn of it was the order's own page. A
proposal nobody saw lapses, and the packer packs without the product the
customer would have taken. The
[measured-goods design](../../superpowers/specs/2026-12-04-measured-goods-and-order-amendment-design.md)
asks for this notice in section 5.6b, and asks that preferences cannot switch
it off, since it is a question about the customer's own order and not news of
it. That holds in every jurisdiction, so it is a property of the topic in code;
leaving each deployment to list three pairs would let one forget, and a host
refuses a required SMS pair while no provider is named. Keeping the key
outside the vocabulary was rejected for
[ADR-327](ADR-327-an-amended-orders-final-total-is-an-eighth-notice-sent-on-orderpacked-above-revision-zero-2488.md)'s
reason: the subject could not see a message they are sent. Stating the expiry
in the text was rejected: a row's stored parameters hold no second instant, a
template prints a date and not a time, and the order's page already shows when
the proposal ends.
**Consequences.** Nothing promises the notice inside the timeout. One sent
late, after the proposal was answered or had ended, is still sent, so its text
says a change was proposed and to open the order, and never that it is open
still. A customer who turned every other push off still gets this one, and a
deployment that names an SMS provider pays for a text for each proposal. The
roll-out has an order, as ADR-327's had: the BFF goes before Notifications'
API, since an older BFF answers a preferences read holding an unknown topic
with 500. A worker replica of the release before knows no such topic either,
so a channel's notice it claims during the rollout ends as opted out and is not
sent; where it claims every channel's, the order's page is what is left for
that proposal. A deployment's own template set needs the new mail, push and
SMS in each of its languages or the host refuses to start.

**Amended by
[ADR-419](ADR-419-a-customer-is-told-that-the-price-of-an-unpaid-order-changed-3191.md)**:
the amendment's topic is no longer the only one no preference switches off. The two notices about an unpaid order's
changed price join it, and a price proposal's mail states when its answer is due.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
