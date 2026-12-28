# ADR-418 — A customer is told that the price of an unpaid order changed, and by when to answer (#3191), amending ADR-120, ADR-244, ADR-270, ADR-294, ADR-336 and ADR-416

**Decision.** Notifications consumes two of Ordering's events about a held price, and owes one notice for each.

1. **A new price that waits for an answer** is `OrderPriceProposed`, under the template key `order-price-proposed`. Its
   mail gives the previous total, the new one and the instant the answer is due by.
2. **A lower price already applied** is `OrderRepriced`, under `order-price-lowered`. Only a re-pricing that nobody was
   asked about owes it: one that names no proposal, names a previous total and is below it. A price the customer agreed
   to is not told to them again.
3. **Both are always sent.** Each key is a service topic after `order-amendment-proposed`, and
   `ConsentVocabulary.IsAlwaysSent` holds for the three. So
   [ADR-336](ADR-336-a-customer-is-told-that-an-amendment-waits-for-their-answer-by-a-notice-no-preference-switches-off-2738.md)'s
   topic is no longer the only one no preference switches off.
4. **A proposal's notice ends when its answer is due.** One not sent by then ends `Undeliverable` with
   `NotificationReasons.Expired`, on every channel and on every claim, a resend's and a second provider's included. A
   push or SMS provider is told to drop the message at that instant where it comes before the give-up age, and an
   accepted text's status reads end `readAfterExpiry` past the instant its provider was told. An erasure empties the
   instant with the row's other values, so an erased proposal's text ends `Sent` at its next pass, unread. A row already
   past the give-up age ends as given up, as any other does.
5. **A time in a text names its offset**, in the deployment's zone, as `{AnswerBy}` does.
6. **A row's parameters take version 2 only where they use a member it added**, which are the previous total and the
   answer's time. Every other notice is still written as version 1.
7. **A decline is withheld beside a cancellation over a price.** The workflow's `price_declined` and `price_unanswered`
   join `payment_timeout` in
   [ADR-244](ADR-244-notifications-withholds-a-decline-beside-the-workflows-cancellation-for-a-lapsed-payment-wait-amending-adr-049.md)'s
   rule, and the cancellation notice has a phrase for each.
8. **A refund of an ended attempt's money is told as any refund is.** Notifications does not read `EndedAttempt`, which
   [ADR-416](ADR-416-the-buyers-order-shows-until-when-its-price-is-held-and-the-new-price-put-to-them-3190.md) expected
   it to once these notices existed.

**Why.** An unanswered proposal cancels the order, so a customer who is never told loses it. That makes the notice a
question about their own order, which is ADR-336's reason for sending an amendment's whatever the preferences say. The
lower price changes what they pay, and is told on the same terms.

ADR-336 gave no expiry in its text: a row held one instant, a template printed a date and no time, and the order's page
shows the end. An amendment that lapses leaves the order standing, and a price that lapses does not, so here the time is
worth a second member, a version and a placeholder. For the same reason a late notice is dropped and not sent: it would
ask for an answer to an order that has just been cancelled, beside the cancellation's own notice. `Suppressed` was
rejected as its ending, since that says a rule held the notice back, and here time ran out before it could be delivered.
Consuming the proposal's closing event to withhold the notice sooner was rejected too: it adds an event to wait for, to
save a customer who has just answered from one message.

The service does not know the customer's zone, so a bare hour could be read as the wrong one. The offset also keeps the
instant right on a host whose zone data is out of date.

Money that comes back did leave the customer's card, whichever attempt took it, so its notice is true either way.

**Consequences.** Both events arrive on `notifications-amendment-events`, which the release before already listens on. A
worker of that release moves them to its skipped messages, and ends a notice it claims under a topic it does not know as
opted out. Ordering must therefore publish neither until every replica is new, which its price hold being off gives
([ADR-026](ADR-026-consumer-capability-is-a-release-ahead-of-the-producer-that-uses-it.md)). The BFF goes before
Notifications' API, as ADR-336 says and for its reason.

A notice sent in time can still be read late, or after the customer has answered on the order's page, and it then asks
for an answer already given. The proposal's push and SMS name no time and no amount: they say that the price changed and
that the order is cancelled without an answer, and the order's page has the rest.

A customer whose contact cannot be read until the answer is due hears only that the order was cancelled. A provider's
genuine decline that lands after a cancellation over the price is withheld, as ADR-244 accepts for a lapsed wait.

A deployment's own template set needs both new notices in each of its languages and channels, and both new cancellation
phrases, or the host refuses to start.

**Amends**
[ADR-120](ADR-120-channel-preferences-are-a-consent-journal-notifications-keeps-per-subject-topic-and-channel-and-an-erasure-anonymises-it-474.md)
and
[ADR-270](ADR-270-sms-is-a-third-channel-sent-over-a-neutral-protocol-to-a-number-the-customer-cannot-edit-2505-amending-adr-052-and-adr-120.md),
under which a subject could switch off every pair but the amendment's that no deployment required, ADR-270 and
[ADR-294](ADR-294-an-sms-notice-waits-accepted-for-its-providers-delivery-status-2505-amending-adr-052-and-adr-270.md),
whose text gave up at the give-up age alone, ADR-244, whose rule named one workflow reason, ADR-336, whose topic was the
only one always sent, and ADR-416, whose consequences had Notifications read a refund's mark.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
