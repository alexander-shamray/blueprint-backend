# ADR-303 — A customer signs in by telephone and a one-time code through the platform's own Keycloak authenticator (#2506), amending ADR-270

**Decision.** The realm's browser flow holds an authenticator of the
platform's own, `phone-sign-in`, built from `deploy/keycloak/phone-sign-in/`
into the Keycloak image Compose runs. It is an alternative after
Organization and ahead of the forms, and it shows its page only when the
authorization request carries `sign_in=phone`, which Keycloak keeps as a
client note of the authentication session; on any other request it reports
itself attempted and the forms follow unchanged. The customer types a number
in E.164 under one of the deployment's calling codes, and a code of six
digits drawn from `SecureRandom` goes to the SMS provider over
[`sms-provider-v1.yaml`](../../protocols/sms-provider-v1.yaml): one
`PUT /v1/messages/{id}` under a new id, repeated once under the same id on
no answer, a `408`, a `429` or a `5xx`, and never handed to a second
provider. The authentication session keeps the number, a salted hash of the
code, its expiry and an attempt count; the code itself is kept nowhere. A
code matched in constant time signs in the one enabled user whose
`phoneNumber` it is and whose `phoneNumberVerified` is `true`, makes an
account named `phone-` and a random UUID, carrying the two attributes, when
nobody holds the number, and refuses more than one holder, an unverified
one, or one with any credential beside a password, since a code by SMS must
not stand in for the authenticator application or passkey they chose.
**The limits** are five attempts at a code, five minutes before it expires,
a minute between two codes in one session, and five codes an hour to one
number, twenty asked for from one network address and five hundred for the
realm. The three hourly counters move before the send, in Keycloak's
single-use object store, each under an HMAC of its value with the realm's
active `HS512` key, so no number is a key there, and a lock under an HMAC of
the number keeps two sign-ins by one new number from making two accounts.
Each attempt at a code takes one of its five slots there, put only if
absent, so requests racing on one session compare no more codes than that.
**The provider is named by the options `sms-base-url` and `sms-api-key` of
the authenticator, both or neither**, as
[ADR-270](ADR-270-sms-is-a-third-channel-sent-over-a-neutral-protocol-to-a-number-the-customer-cannot-edit-2505-amending-adr-052-and-adr-120.md)
names Notifications' pair: with neither nobody can ask for the step, and
with one of the two, or a plain HTTP address outside `start-dev`, Keycloak
refuses to start. `country-codes` lists the calling codes the page accepts,
empty accepting none, and every figure above but the hour is an option of
the same form. The user profile no longer requires `email`. This amends
ADR-270, whose profile let an administrator alone write the two attributes:
the authenticator writes them on the account it makes, after the code has
proved the number, and the customer still edits neither.
[ADR-009](ADR-009-keycloak-not-a-hand-built-identity-service.md) stands: the
platform extends Keycloak in this one place, and Keycloak stays the provider.
**Why.** Keycloak 26.8.2 has no sign-in by SMS, and on 2026-12-08 the owner
took neither published extension, one last released for Keycloak 21 and the
other a second factor after a password. ADR-009's reason still holds, since
the authenticator holds no password, issues no token and keeps no session:
each of those stays Keycloak's. The request parameter keeps the password
sign-in every test, the stress script and every adopter already drives,
where a page of the authenticator's own offering both would move it, and
Keycloak's "Try another way" is documented for a step after the user is
known, not for the first one. A limit per number alone lets a script spread
its sends over numbers it chooses at the shop's expense, so the address and
realm figures bound the cost; the realm figure is a circuit breaker an
adopter raises with its traffic. A sign-in code is worth nothing by the time
a status read could report it failed, so the second provider of
[ADR-296](ADR-296-a-text-the-first-sms-provider-reports-failed-is-handed-to-a-second-under-the-same-id-2505-amending-adr-052-adr-270-and-adr-294.md)
does not apply; a customer who receives nothing asks for another.
**Consequences.** The platform keeps Java code against Keycloak's server
SPI, private modules included, which may change in any release: the image
and the Maven build pin one version, a test in the build fails when they
differ, and Dependabot moves Keycloak only through the image. The store has
no atomic increment, so concurrent sends pass an hourly limit by the number
in flight; those limits bound cost and abuse and are no exact quota. A
customer whose account has a second factor never signs in by telephone. The
address limit is the client's only where Keycloak's `proxy-headers` option
trusts the proxy in front of it: behind one it does not trust, every customer
shares the proxy's address and its twenty. A customer signed up by
telephone has no mailbox, and ADR-270 sends an SMS notice only to a customer
with a verified one, so they receive no notice until that contact rule
changes. Compose builds Keycloak instead of pulling it, so
[ADR-134](ADR-134-each-image-has-a-main-tag-that-names-its-newest-signed-build-and-compose-names-the-image-beside-its-build-1111-adding-to-adr-109.md)'s
consumer builds it beside the broker, and its Dockerfile keeps Keycloak's
tag, as
[ADR-221](ADR-221-every-images-base-is-pinned-to-its-index-digest-beside-its-tag-2166-item-7.md)'s
two outside `src/` do, since nothing it builds is published. CI builds it
from the `keycloak` tag of Compose's registry layer cache, which
`compose.yml`'s `layer-cache` job writes from `main` alone
([ADR-307](ADR-307-the-compose-layer-cache-is-pruned-of-its-untagged-versions-2638-amending-adr-199-and-adr-200.md)),
so a runner fetches Maven's artefacts only when a change to the POM or the
Dockerfile misses it (#2629), and still needs no JDK. The integration shards
hold `packages: read` to read it, a read grant
[ADR-197](ADR-197-write-grants-leave-the-jobs-that-run-a-pull-requests-code-1789-amending-adr-109-and-adr-149.md)'s
rule on write grants does not refuse. A suite or
§14.2's AppHost that starts the stock image still imports the realm, and
its browser flow fails on the missing step, which no suite drives and the
AppHost states as a gap. No chart deploys Keycloak, so an
adopter adds the JAR to their own image, and the realm gate requires the
step of the Compose realm alone.

**Amended by
[ADR-313](ADR-313-a-proved-number-is-a-contact-alone-while-an-sms-provider-is-named-2506-amending-adr-052-adr-086-and-adr-270.md)**:
while an SMS provider is named, a customer signed up by telephone is a contact
by their proved number, and receives texts and push notices; their mail ends
`no_mailbox`.

**Note, 2026-12-10.** A send to the number whose code is unvoided and still
inside its lifespan, refused by the hourly counters or not accepted by the
provider, no longer clears that code: the code page returns with the error,
and the earlier code can still be typed. Any other send those refuse ends on
the number page as before, and a send inside the minute between two codes is
unchanged. The owner decided it on #2617.

**Note, 2026-12-25.** *Consequences*' sentence that concurrent sends pass an
hourly limit by the number in flight no longer holds, and it understated the
excess: the store's `put` waits for the request's transaction, so every send
begun before the first one's provider call returned read the same count. Each
counter is now a set of slots, one a send, each put only if absent as an
attempt at a code is, so a burst takes no more than the limit (#3001). The
hour is the clock's own rather than one begun by the first send, since the
store cannot open a window atomically: a burst astride it can take one hour's
limit and then the next's. A send that loses a counter's last slot to another
in flight leaves the slots it took before spent for that hour; the realm's is
taken last, so a lost race never spends one of those.

**Note, 2026-12-27.** "One network address" is one client's. An IPv6 client
is counted by its /64, since it holds the whole of one and could take a new
address for each request until the realm's figure stopped everybody, and an
IPv4-mapped address is counted as the IPv4 address it maps, as
[§10.3](../10-api-gateway.md)'s per-address limits count both (#3097). A
client holding a wider prefix still has the figure once for each /64 in it,
and customers behind one /64 share it, as those behind one IPv4 address do.

**Amended by
[ADR-408](ADR-408-a-proved-telephone-number-lapses-unless-it-signs-in-again-3096-amending-adr-052-adr-270-adr-285-adr-303-and-adr-313.md)**:
a proof of the number lapses, 90 days after the last telephone sign-in as
shipped. A code for an account whose proof has lapsed signs nobody in, and the
authenticator writes `phoneNumberVerifiedUntil` beside the two attributes.

**Amended by
[ADR-421](ADR-421-a-telephone-code-signs-in-no-holder-of-a-role-and-a-number-has-a-days-allowance-of-typed-codes-3014-amending-adr-303.md)**:
a holder of any role beyond the realm's defaults is refused as a holder of a
second factor is; a number has twenty typed codes a day beside each code's five;
and a browser that signed in with the number before has its own allowance of both
that number's sends and its typed codes.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
