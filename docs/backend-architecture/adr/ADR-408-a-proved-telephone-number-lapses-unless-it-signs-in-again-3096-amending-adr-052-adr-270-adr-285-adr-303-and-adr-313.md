# ADR-408 — A proved telephone number lapses unless it signs in again (#3096), amending ADR-052, ADR-270, ADR-285, ADR-303 and ADR-313

**Decision.** The proof of a telephone number has an end. Each completed
telephone sign-in writes a third user attribute, `phoneNumberVerifiedUntil`,
the time in epoch seconds at which the proof lapses: the sign-in's own time
and the authenticator's `proof-lifespan` option, in days, 90 as shipped. A
code for an account whose proof has lapsed signs nobody in: the page sends
the customer to their password or to the shop, Keycloak records the event
`phone_number_proof_lapsed`, and nothing is renewed. An account with no date
counts from the day it was made, and a date that is no number has lapsed.
**Notifications reads the same date**: a number whose date is absent,
malformed or past is none, so it is sent no text, and a customer with no
proved mailbox beside it is `NoSuchCustomer`. The realm's user profile lets an
administrator alone edit the attribute, as
[ADR-270](ADR-270-sms-is-a-third-channel-sent-over-a-neutral-protocol-to-a-number-the-customer-cannot-edit-2505-amending-adr-052-and-adr-120.md)
has it for the other two, and the realm gate of
[ADR-285](ADR-285-an-sms-provider-is-a-chart-value-and-a-conformance-image-holds-the-connector-2505.md)
holds the three together. **A
number is given up, changed or proved again through an operator**, who has
checked the customer some other way, as
[the authenticator's README](../../../deploy/keycloak/phone-sign-in/README.md)
says.
**Why.** A carrier gives a dropped number to somebody else. A code proves who
holds the number now, and
[ADR-303](ADR-303-a-customer-signs-in-by-telephone-and-a-one-time-code-through-the-platforms-own-keycloak-authenticator-2506.md)
took it as proof of being the customer who proved it before, so the next
holder opened that customer's addresses, orders and erasure request, and
received their texts. A customer who keeps signing in keeps showing that the
number is still theirs, so only a long silence is suspect. Ninety days is a
balance and not a carrier's figure: a shorter one locks out people who order
once a season, and a longer one lets more reissued numbers through, so an
adopter sets it below the time its own carriers hold a dropped number back.
The attribute holds the end and not the time of the proof because two programs
read it: the lifespan is then configured in one place, and Notifications needs
only a clock. Showing a signed-in session nothing until an operator had looked
was refused, since every service would have to know of a half-trusted token.
Letting the customer remove the number themselves was refused too: an account
made by telephone has no other way in, and would be lost with it.
**Consequences.** A number given up soon after its last sign-in and reissued
inside the lifespan still opens the old account; nothing the platform holds
tells the two people apart, and that risk stays. A customer who signed up by
telephone and stays away past the lifespan cannot return without an operator.
A customer who signs in by password or has a second factor never moves the
date, so their texts stop at its end and their mail goes on. A changed
lifespan reaches an account that holds a date at its next telephone sign-in,
not before, and one with no date at once. A contact already stored is used
until it is refreshed, as ADR-270 says of a changed number. **An account made
before this record has no date**: it can sign in by telephone until the
lifespan has passed since it was made, however
lately it signed in, and is sent no text until that sign-in or an operator
writes one. **A realm already running does not take the profile from the
shipped export**, so its operator declares the attribute,
administrator-edited, before the new worker reads it.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
