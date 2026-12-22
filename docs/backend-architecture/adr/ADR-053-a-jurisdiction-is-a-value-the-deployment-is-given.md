# ADR-053 — A jurisdiction is a value the deployment is given

**Decision.** This is the record
[§11.7](../11-identity-authorization.md)'s compliance row asks for, covering
personal data and card data. HIPAA and SOC 2 are untouched — no health data is
handled and no attestation is sought — and each earns its own record on the day
that changes. It is written before Shipping and Notifications put personal data
in new places and send the first messages a regulator would read. The platform
is built for the United Kingdom and Kazakhstan with a third country left unnamed
on purpose — a decision about where it runs and none about the domain, which the
READMEs still call illustrative — and four rules hold it open:

1. **No type, no template and no branch names a country.** What a jurisdiction
   varies is handed to a deployment as configuration: the languages a customer
   message must be rendered in — a **set**, because Kazakhstan's holds two — the
   time zone its dates are rendered in, and each statutory window. A service
   that reads any of them binds a single options class, validated at start as
   [§15.4](../15-cicd-deployment.md) validates `ServiceIdentityOptions`, and
   that class passes the test §15.4 sets for one because rule 2 gives the test
   deployment its own language set, zone and windows, so no member is the same
   in Compose, in the fixture and in production, which is more than that section
   asks. §15.4's sentence that `ServiceIdentityOptions` is the only options type
   in the solution, and its callout's close that `Identity:Client` is the only
   thing there that earns one, are amended by this class — the pull request that
   first binds it amends that sentence and that callout, as ADR-052 leaves its
   own list to the pull request that builds each service; whether
   `ContactOptions`, which
   [ADR-052](ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)
   owes with Notifications, is another is that record's to say, because it
   describes that class as refusing at start the way `RetentionPolicy` does — a
   registered shape rather than a binding, as the `RetentionPolicy` sentence
   below says — and only the record that owns it can say which §15.4 means. Each
   required member joins that section's inventory table on the terms it states.
   The refusal is `[Required]`, a non-empty bound on the language set, and a
   stated bound wherever else the value has one, on the bound class — so a
   missing or impossible value is §15.4's failure at start and never a clamped
   one. `RetentionPolicy` refuses rather than clamps too, by a throwing `init`
   setter on a record each service registers rather than by binding, and its
   windows are housekeeping but for the one that is
   [§8.5](../08-caching-redis.md)'s guarantee; none of `RetentionPolicy`'s
   windows is statutory, and a statutory window never joins them. A template
   missing for a required language fails the host at start, not the send at
   night. `Address` is the precedent and already argues it: it checks presence
   and the shape of an ISO 3166-1 alpha-2 code, and refuses to learn a postcode
   format or to ask `RegionInfo`.
2. **A made-up jurisdiction proves rule 1.** A test deployment's invented values
   — an address country of `ZZ`, which `Address` already constructs, its own
   language set, zone and windows — are configuration, and the suite of each
   service that binds the options passes under them with no line of code
   changed. The third country is then a values file and a template set.
3. **Personal data stays in the deployment that collected it.** Residency is met
   by **a deployment per jurisdiction** — its own databases, realm, broker and
   log store — which database-per-service and per-environment chart values
   already permit. §11.7's `TenantId` is **not** that seam: tenancy shares a
   store, and residency forbids exactly that. So no synchronous read between
   this platform's services and no integration event crosses from one deployment
   to another. A third party is the one thing outside it: every third party that
   is shown personal data — a carrier, a mail relay, and the payment provider
   below — is a chart value and never a constant, and its service's design names
   it as a processor with the country it runs in.
4. **What was said to a customer is kept as evidence, not as a copy.** A message
   template is versioned as [§9.2](../09-messaging.md) versions a contract — a
   new version beside the old — and a version is retired not when nothing sends
   it but when no record of a send still names it, which is that record's
   statutory window and not §9.2's deprecation one. The record of a send holds
   the event's id, the template's key and version, the languages it was rendered
   in, the outcome and the times, the customer's id rather than the mailbox, and
   never the body. On erasure the id is replaced as §11.7 replaces an order's,
   and the row, then holding nothing personal, lives for the statutory window;
   §11.7's erasure rule is amended with it.
   [ADR-052](ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)
   sorts a reader's waiting work by whether §11.7 deletes or keeps the record
   and puts Notifications on the deleting side; with the row kept, a
   notification's waiting work is marked terminal, as Shipping's is, and its
   contact row is still deleted. Every template is a **service message** about
   an order the customer placed; one line of promotion moves it into a class
   that needs a consent this platform records nowhere, so a template that is not
   about the customer's order is a new ADR before it is a pull request.

**Card data never arrives, and that is now a decision rather than an accident.**
`AuthorisationRequest` carries an order, a payer, an amount and a currency, and
of the provider's answer Payments records a reference or a decline code, so no
component here ever receives a card number. Whether that puts a merchant outside
PCI DSS scope is counsel's, like every cell below; a self-assessment and the
provider's attestation are owed regardless. A contract, a column or a log line
that would hold a card number, an expiry or a verification code is a new ADR
before it is a pull request. The payer that request carries is the order's
customer id, so the provider is already the third party rule 3 describes: a
chart value today, and owed the naming as a processor, with the country it runs
in, that no service's design yet gives it.

**Why.** §11.7 says of regulated data "decide before handling … not after",
and no record did. The cost of deciding late is specific here: a country
encoded in a type is found by the first customer it refuses, a template
folder missing a language is found by a regulator, and a store shared across
a border cannot be unshared by configuration.

What the two countries ask, as far as an engineer can state it. **Every cell
is a claim for counsel to confirm and none was read from this repository**;
the rules above exist so that a confirmed answer changes a value and not the
code:

| | United Kingdom | Kazakhstan |
|---|---|---|
| Where data lives | UK GDPR restricts transfers out, and Kazakhstan has no adequacy regulation | Law No. 94-V has citizens' data stored on servers in the country |
| Lawful basis | Contract covers fulfilment and the service messages about it | Consent-centred, and the record of the consent is the evidence |
| Messages | PECR: a service message needs no consent, marketing does | Consumer information is owed in Kazakh and in Russian |
| The confirmation | Confirmation on a durable medium — the email is the compliance | A fiscal receipt through a fiscal data operator |
| Records kept | VAT records, six years | Tax records, five years |
| A breach | The ICO within 72 hours | The authorised body within one business day |
| Time | Two offsets a year | One zone, and the law that made it one is recent — tzdata is data, and it moves |

Rule 4 dissolves a pull that would otherwise be argued in every review:
personal data wants a short window and evidence of a durable-medium notice
wants a long one. A row with nothing personal in it may live for the long
one.

**Consequences.** **Four things an adopter must bring are named rather than
built**: a tax model — no order, line or contract carries a rate, an
inclusive flag or a breakdown, so no VAT receipt can be rendered from what
the platform holds; a consent record — the realm ships with registration
off and its terms action disabled; a fiscal-receipt integration; and the
residency decision itself, since `deploy/helm` charts no stateful workload
and the region of every store is chosen by whoever runs it.

**`Money` is the standing counter-example.** Catalog's and Ordering's `Money.Of`
each round every currency to the same fixed exponent, right for the pound and
the tenge and wrong for a currency with none or three, and Payments names the
same exponent `PaymentAmounts.MinorUnitPlaces`, which both scales the integer
sent to the provider and refuses a command amount with more places than it — so
"open to a third country" is false at those two factories and at that constant.
A minor-unit table keyed by ISO 4217 code is owed as the one source of all
three; until it exists nothing new copies the literal.

**Erasure and retention stop at the log store.** [§13.4](../13-observability.md)
sends a customer's id to the log, and
[ADR-035](ADR-035-an-integration-event-carries-identifiers-not-personal-data.md)
already calls that identifier personal data; §11.7's erasure reaches no log, and
nothing under `deploy/observability` states a retention. A stated lifetime for
the log store is owed, and so is the procedure for a personal-data incident —
the one event here with a statutory clock on it. No alert names it and none can,
since the incident has no signal, and
[§13.9](../13-observability.md)'s gate fails a runbook no alert points at,
so the procedure is owed beside the extension's Privacy service and not under
`docs/runbooks/`.

**The realm offers no language today.** It maps a `locale` attribute and
ships with internationalisation off and no supported locale, and no
customer's token is in hand — the worker's own is a service account's — so
[ADR-052](ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)'s
contact row is the only source a message has for one. A customer with no
language is sent the deployment's whole required set in one message, never
a default that turns out to be the build agent's.

**A suite proves the seam and never the compliance.** `ZZ`, a Kazakh-script
round trip through every store and protocol a name or address crosses, and a
date rendered at the edge of a day in the deployment's zone are the tests this
record owes; none of them says a regulator is satisfied.

> **Discharged in part** by
> [ADR-067](ADR-067-a-currencys-minor-unit-is-iso-4217s-held-once.md), the
> minor-unit table, and
> [ADR-068](ADR-068-the-jurisdiction-records-log-lifetime-and-incident-procedure-are-delivered.md),
> the log lifetime and the incident procedure.

**Amended by
[ADR-120](ADR-120-channel-preferences-are-a-consent-journal-notifications-keeps-per-subject-topic-and-channel-and-an-erasure-anonymises-it-474.md)**,
Notifications' consent journal. Rule 1's list of what a jurisdiction varies
gains the topic and channel pairs a deployment requires to be sent. Rule 4's
consent "this platform records nowhere" is recorded there, for the channel a
message is sent on; a template that is not about the customer's order is
still a new ADR before it is a pull request. The consent record among the
four things an adopter must bring is the lawful basis for holding the data,
which that record does not supply.

**Amended by
[ADR-151](ADR-151-the-web-bff-hosts-the-ai-assistant-for-signed-in-customers-1347.md)**,
the Web BFF's AI assistant. Rule 3's chart value is owed for its model
provider, which `Assistant:Provider` names and the SDK's own address reaches,
for as long as no deployment turns the assistant on; #1451 gives the chart the
value before one does.

**Amended by
[ADR-153](ADR-153-the-deployed-bff-runs-the-assistant-on-a-single-replica-release-behind-its-own-gateway-route-1451-amending-adr-151-and-adr-065.md)**,
which ends ADR-151's exception: the `web-bff-assistant` release, the one
release that turns the assistant on, names its model provider by the chart
values `assistant.provider` and `assistant.baseUrl`, as rule 3 asks. This
record is otherwise unchanged.

**Amended by
[ADR-270](ADR-270-sms-is-a-third-channel-sent-over-a-neutral-protocol-to-a-number-the-customer-cannot-edit-2505-amending-adr-052-and-adr-120.md)**,
under which rule 3's chart value is owed for the SMS provider until a chart can
name one, and no deployment a chart renders has one before.

**Amended by
[ADR-285](ADR-285-an-sms-provider-is-a-chart-value-and-a-conformance-image-holds-the-connector-2505.md)**,
which ends ADR-270's exception: Notifications' chart names the SMS provider by
the chart value `sms.baseUrl`, as rule 3 asks. This record is otherwise
unchanged.

**Amended by
[ADR-297](ADR-297-the-second-sms-provider-is-a-chart-value-under-adr-126s-hold-2505-amending-adr-053-adr-065-adr-126-and-adr-296.md)**,
which ends ADR-296's exception: Notifications' chart names the second SMS
provider by the chart value `sms.fallback.baseUrl`, as rule 3 asks. This record
is otherwise unchanged.

**Amended by
[ADR-337](ADR-337-an-order-line-keeps-the-tax-it-bears-at-a-rate-from-the-deployments-own-table-2492.md)**,
under which Ordering holds the tax model. Rule 1's list of what a jurisdiction
varies gains a table of tax rates, which may be absent and then means no tax;
one with an impossible rate, or no default, is refused at start. The first of
the four things an adopter must bring is now that table's values: an order's
lines and contracts carry a rate, an inclusive flag and a breakdown.

**Amended by
[ADR-364](ADR-364-a-customer-who-asks-is-reminded-that-something-they-buy-regularly-is-running-out-the-first-notice-about-no-order-2510.md)**,
the new ADR rule 4 asks for: one template, the reminder that something is
running out, is about no order and is sent only to a customer who turned it on.
Every other template stays a service message about an order the customer
placed, and one that is neither is still a new ADR.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
