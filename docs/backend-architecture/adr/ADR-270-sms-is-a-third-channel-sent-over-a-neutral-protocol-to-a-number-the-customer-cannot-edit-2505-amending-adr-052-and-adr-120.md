# ADR-270 — SMS is a third channel, sent over a neutral protocol to a number the customer cannot edit (#2505), amending ADR-052 and ADR-120

**Decision.** Notifications sends the seven order events by SMS as well as by
mail and push. An SMS notice is a `NotificationLog` row of its own, written
beside the mail one while the deployment names an SMS provider, and the send
worker sends it.

**The number is Keycloak's and is read with the mailbox.**
[ADR-052](ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)'s
contact read takes two user attributes more, `phoneNumber` and
`phoneNumberVerified`, the ones Keycloak's own `phone` scope maps, and only
while a provider is named. The contact is still the one that record and
[ADR-086](ADR-086-an-unverified-email-is-no-contact.md)
accept, so a customer with no verified mailbox is sent no SMS either. In it, a
number is used when the second attribute is `true` and the first is an E.164
number. Otherwise the customer has none, which ends their SMS notices
`Undeliverable` with `NotificationReasons.NoNumber` and leaves the mail alone.
**The realm's user profile lets an administrator edit the two attributes and
lets nobody else**, the customer included. `ContactRecords` holds the number
beside the mailbox, where null is a row written before anybody asked and empty
is an answer of none. While a provider is named, a row whose number is null is
not fresh for a notice on any channel, because one read serves every notice of a
customer's in a pass. During an outage of Keycloak mail and push are served that
row as before, and the SMS notice waits.

**The provider is behind a protocol of the platform's own**,
[`sms-provider-v1.yaml`](../../protocols/sms-provider-v1.yaml), on
[ADR-234](ADR-234-a-payment-provider-is-a-named-channel-behind-one-port-and-the-neutral-protocol-is-versioned-adding-to-adr-055.md)'s
terms: an adopter's connector serves it in front of a real aggregator, and a
WireMock.Net simulator serves it in Compose. It is one route,
`PUT /v1/messages/{id}`, and the id is the notice's. A provider sends at most
one message under an id, so a send whose outcome was lost is made again
under the same id and is no duplicate. The request carries the time the notice
gives up, after which the provider must not send it.

**The text names the order's reference and nothing else personal**, as a push
does: no amount and no tracking number. A lock screen shows it to whoever holds
the telephone, and every carrier on the way reads it.

**A provider is named by `Sms__BaseUrl` and `Sms__ApiKey`, both or neither.**
With one of the two the host refuses to start, and so it does for a plain HTTP
address outside Development. With neither, no SMS notice is written. The worker
also refuses to start when `Jurisdiction__Required` names an SMS pair and no
provider is named, since it would be obliged to send what it cannot.

**`sms` joins the closed vocabulary of
[ADR-120](ADR-120-channel-preferences-are-a-consent-journal-notifications-keeps-per-subject-topic-and-channel-and-an-erasure-anonymises-it-474.md)'s
channels**, and nothing else in that record changes: a service topic is on by
default, a subject can turn the pair off, a deployment can require it, and the
send names the entry it was decided under. Retention and erasure reach an SMS
notice and the number through the rows they already cover.

**What this record does not give the platform yet** is:

- A value in the chart that names a provider. A worker from before this record
  claims every row of `NotificationLog` that is not a push as mail, so a first
  release that names a provider could mail an SMS notice from the older track
  of a canary.
  [ADR-126](ADR-126-the-rollout-keeps-a-values-path-empty-while-either-track-serves-a-revision-older-than-the-one-its-descriptor-names-1059.md)'s
  hold prevents that and names a commit already on `main`, so it follows this
  one. Until then the two keys are an exception to
  [§15.3](../15-cicd-deployment.md)'s rule that a key joins a chart when its
  host's code reads it.
- The status of a delivery. `Sent` says that the provider took the message, as
  it says of the relay, and not that a handset showed it.
- A second provider to fall back to. A provider that is down makes the notice
  wait, as the relay does. Falling back needs the delivery status first: a
  notice handed to a second provider after an unknown answer from the first is
  the duplicate the id prevents within one.
- A conformance suite in [§12.7](../12-test-strategy.md)'s form, which is owed
  before a chart can name a connector. Until then the simulator is the only
  far side, and the worker's tests hold it and the document to the adapter.

**Why.** An order message has to reach a customer who reads no mail and has
installed no app, and in some of the markets the platform is configured for
SMS is the ordinary channel for it. The number is Keycloak's because the
mailbox is: a form of Notifications' own would be a second owner of one fact,
and would need a verification of its own.

The flag is read for the reason
[ADR-086](ADR-086-an-unverified-email-is-no-contact.md)
reads the mailbox's, and the profile goes further than that record does.
Keycloak clears `emailVerified` when a user changes their email. It knows
nothing of `phoneNumberVerified`, so a number its owner could edit would keep
the flag earned by the number before it, and a stolen session would redirect
the messages.

A text costs money and wakes a person, which a second copy of a mail does not,
so the protocol has an idempotency key where SMTP has none. A connector in
front of an aggregator that has no such key keeps the ids itself, which is the
one thing the protocol makes every connector hold.
**Consequences.** **No customer enters a number in the app.** An adopter who
wants that adds a flow to Keycloak that proves the number and sets both
attributes, and nothing in Notifications changes. **A realm already running
does not take the profile from the shipped export**, so its operator declares
the two attributes, administrator-edited, before a provider is named there. No
gate reads that of a running realm.

**A changed number is used until the contact row is refreshed**, as a changed
mailbox is, and a number that becomes unverified likewise.

**The preferences read answers every topic's SMS pair whether or not a provider
is named**, as it answers push with no app. **So the BFF is deployed before
Notifications' API.** An older BFF in front of the new API meets a channel
outside its vocabulary and answers the whole read 500, and a newer BFF in front
of the older API shows the two channels that API knows and has a write to an
SMS pair refused 400.

**A long text is sent in parts**, and a message in every configured language is
the longest one the platform sends. The templates are short for that reason,
and how many parts a text is cut into, and what each costs, is the
connector's and the adopter's.

**The provider is one more processor shown personal data**: it is given the
number and the text.
[ADR-053](ADR-053-a-jurisdiction-is-a-value-the-deployment-is-given.md)'s
rule 3 has each such party be a chart value, and that value is owed until the
chart can name a provider, which is before any deployment it renders shows one
anything.

**Amended by
[ADR-285](ADR-285-an-sms-provider-is-a-chart-value-and-a-conformance-image-holds-the-connector-2505.md)**:
the chart names a provider under ADR-126's hold, the realm gate reads who may
edit the two attributes of a running realm, and the protocol has its
conformance suite. Delivery status and a second provider are still owed.

**Amended by
[ADR-294](ADR-294-an-sms-notice-waits-accepted-for-its-providers-delivery-status-2505-amending-adr-052-and-adr-270.md)**:
the protocol gains a second operation on the one route, the read
`GET /v1/messages/{id}` under the same id, and an accepted text waits
`Accepted` while its status is read; `Sent` is what one ends as when no
status came. A second provider is still owed.

**Amended by
[ADR-296](ADR-296-a-text-the-first-sms-provider-reports-failed-is-handed-to-a-second-under-the-same-id-2505-amending-adr-052-adr-270-and-adr-294.md)**:
a deployment may name a second provider, and a text the first reports
failed is handed to it under the same id; a refusal ends it and a fault
still waits.

**Amended by
[ADR-303](ADR-303-a-customer-signs-in-by-telephone-and-a-one-time-code-through-the-platforms-own-keycloak-authenticator-2506.md)**:
a customer may sign in by telephone, and the platform's authenticator,
having proved the number with a code, writes both attributes on an account
it makes; the profile still lets the customer edit neither.

**Amended by
[ADR-313](ADR-313-a-proved-number-is-a-contact-alone-while-an-sms-provider-is-named-2506-amending-adr-052-adr-086-and-adr-270.md)**:
the number is no longer read only beside a proved mailbox; a proved number is
a contact alone while a provider is named, and a mail notice for a contact
with no mailbox ends `no_mailbox`.

**Amended by [ADR-327](ADR-327-an-amended-orders-final-total-is-an-eighth-notice-sent-on-orderpacked-above-revision-zero-2488.md)**:
an amended order's final total is an eighth order event sent by SMS, its
text the order's reference alone.

**Amended by [ADR-336](ADR-336-a-customer-is-told-that-an-amendment-waits-for-their-answer-by-a-notice-no-preference-switches-off-2738.md)**:
an amendment waiting for the customer's answer is an order event sent by SMS
as the others are, its text the order's reference alone, and a subject cannot
withdraw it.

**Amended by [ADR-364](ADR-364-a-customer-who-asks-is-reminded-that-something-they-buy-regularly-is-running-out-the-first-notice-about-no-order-2510.md)**:
a reminder that something is running out is sent by SMS to a customer who
turned it on, and its text names no reference, being about no order.

**Amended by
[ADR-408](ADR-408-a-proved-telephone-number-lapses-unless-it-signs-in-again-3096-amending-adr-052-adr-270-adr-285-adr-303-and-adr-313.md)**:
the contact read takes a third attribute, `phoneNumberVerifiedUntil`, and a
number whose date is absent or past is none. An administrator alone edits it,
as the other two, and a running realm declares it before its worker reads it.

**Amended by
[ADR-418](ADR-418-a-customer-is-told-that-the-price-of-an-unpaid-order-changed-3191.md)**:
the two notices about an unpaid order's changed price are always sent, and a price proposal's text gives up when its
answer is due, where that comes before the give-up age.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
