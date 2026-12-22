# ADR-364 — A customer who asks is reminded that something they buy regularly is running out, the first notice about no order (#2510), amending ADR-026, ADR-053, ADR-120, ADR-137, ADR-270 and ADR-353

**Decision.** A customer who turned the topic on is told, by mail, push or SMS,
that something they buy regularly is running out. It is the first notice that
is about no order, and the first class of topic beside the service topics of
[ADR-120](ADR-120-channel-preferences-are-a-consent-journal-notifications-keeps-per-subject-topic-and-channel-and-an-erasure-anonymises-it-474.md):
`ConsentVocabulary.ReminderTopics`, holding `running-out`. A pair of that class
is off until its customer turns it on, and no deployment may list it in
`Jurisdiction:Required`, since a duty would send what nobody asked for.

Ordering decides when. `ordering.RunningOutReminders` holds a row for each
customer with a profile
([ADR-353](ADR-353-ordering-derives-what-a-customer-buys-regularly-from-their-own-orders-and-they-may-switch-it-off-2510.md)):
when the first product starts to run out, and which purchases they have been
reminded of or let lapse. Each derivation of the profile sets the time again,
and `RunningOutReminderService` finds the rows that are due and has each
customer reminded in a transaction of its own, under the lock of
[ADR-137](ADR-137-a-placement-and-an-erasure-for-one-customer-take-one-application-lock-and-run-one-after-the-other-1191-amending-adr-099.md).
A purchase is reminded of once: the product is due again when it is next
bought. Everything due in one pass is one reminder, and a product that lapsed
first is passed over in silence. Switching the profile off, an erasure and the
window delete the row as they delete the profile.

`RunningOutReminder` is an aggregate, so its event leaves by the outbox and the
mapper's allow-list ([§9.3](../09-messaging.md)) as an order's does.
`Ordering.V2.RegularPurchasesRunningOut` names the reminder, the customer and
the erasure requests they were under, and no product.

Notifications consumes it on `notifications-reminder-events`, a queue no
earlier release listens on
([ADR-283](ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)).
The intake asks the consent journal first, and where the customer has no
channel on it records nothing. The send asks again, so a withdrawal between the
two is honoured. The reminder's id stands where an order's does: an
`OrderRecords` row under it names the customer, so the erasure, the retention
and the send pass treat it as they treat an order's notice. The text names no
product, no date and no reference, a push carries the topic alone for the
client's deep link, and the mail says how to turn the reminder off.
**Why.** [The design](../../superpowers/specs/2026-12-15-regular-purchases-design.md)
asks for it in section 4, and
[ADR-053](ADR-053-a-jurisdiction-is-a-value-the-deployment-is-given.md)
asks for a decision before anything but a service message is sent. The estimate
is worth little to a customer who has to open the shop to see it, and it is
advertising to one who did not ask, so the default is what separates the two.

The time is kept in Ordering because the profile is there and nobody else needs
it. Reading every profile at each pass was rejected: it reads the whole table
to find the few that are due. Keeping the marks on `ordering.RegularPurchases`
was rejected, since a derivation replaces those rows whole. Asking
Notifications who opted in was rejected: the preference is its fact, and a
synchronous call to it would tie Ordering's pass to another service. So
Ordering raises the event for every customer who is due one, and most are
dropped on arrival.

The event names no product because it does not need to. What a person eats or
takes for an illness can be read from the list, and neither a broker's queue,
a mailbox nor a lock screen is the place for it. The list is read by its owner
over [E.6.20](../appendix-e-reference-domain.md#e620-what-a-customer-buys-regularly)'s
route.

A table of its own for the reminder in Notifications was rejected: it would
need its own erasure, retention and check in the send pass, each a copy of the
order record's.
**Consequences.** `OrderRecords` and a notice's `OrderId` now hold an id that
may be no order's. `TemplateKeys.NamesOrder` tells the two apart, and a reader
who joins either to Ordering's orders finds nothing for a reminder.

The design asks for a link to the list. No service is told the storefront's
address, so the mail and the SMS name the list in words and only a push opens
it. A key for that address is its own decision.

The reminder goes when the pass finds it, at any hour of the customer's day:
nothing here knows their hours. A pass that was down for days reminds late, and
not at all of what has lapsed by then. A customer who opts in after a reminder
was raised hears of the next purchase and not of that one.

Switching the profile off forgets what was reminded of, so switching it on
again may remind once more of the same purchase. A customer from before this
release has no row until their profile is next derived. A changed
`RegularPurchaseOptions.RunningOutAhead` reaches a customer the same way, or
at their next pass.

The event and its first consumer land in one release, against
[ADR-026](ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md)'s
order. What Ordering raises before the new queue is declared is dropped by the
broker and its purchase stays marked, and that loses nobody a reminder: a
customer can turn the topic on only at Notifications' new API, so none had. The
roll-out therefore has an order: the BFF and Notifications' worker go before
Notifications' API, the worker because it declares the queue, and the BFF since
an older one answers a preferences read holding an unknown topic with 500, as
[ADR-336](ADR-336-a-customer-is-told-that-an-amendment-waits-for-their-answer-by-a-notice-no-preference-switches-off-2738.md)
found. Ordering may go at any point. A worker replica of the release before
knows no such template, so a reminder it claims fails there and is tried again
until a new replica takes it. An old Ordering replica that
switches a profile off or erases a customer leaves the reminder's row: the next
pass that finds it due finds no profile and deletes it, and the window deletes
the rest. A deployment's own template set needs the new mail, push and SMS in
each of its languages or the host refuses to start.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
