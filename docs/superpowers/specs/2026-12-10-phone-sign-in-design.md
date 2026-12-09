# Sign-in by telephone number and one-time code — design

Date: 2026-12-10. Status: written under the owner's decision of 2026-12-08
on issue #2506, which chose an extension of this repository's own, sending
through the SMS protocol of #2505, and has the executor write the design and
the code with no separate approval. Frozen at write time; where this
document and the blueprint disagree, the blueprint wins. It records no
decision in the blueprint: the pull request that builds the extension adds
the ADR and amends the chapters section 11 names.

It speaks of the SMS provider in the terms of
[ADR-270](../../backend-architecture/adr/ADR-270-sms-is-a-third-channel-sent-over-a-neutral-protocol-to-a-number-the-customer-cannot-edit-2505-amending-adr-052-and-adr-120.md),
[ADR-294](../../backend-architecture/adr/ADR-294-an-sms-notice-waits-accepted-for-its-providers-delivery-status-2505-amending-adr-052-and-adr-270.md)
and
[ADR-296](../../backend-architecture/adr/ADR-296-a-text-the-first-sms-provider-reports-failed-is-handed-to-a-second-under-the-same-id-2505-amending-adr-052-adr-270-and-adr-294.md),
and of the protocol they own,
[`sms-provider-v1.yaml`](../../protocols/sms-provider-v1.yaml).

## 1. Intent

A customer signs in with a username or an email address and a password, and
the realm lets nobody register: `registrationAllowed` is off in
`deploy/compose/keycloak/realm-export.json`, so every account is made by an
administrator. A shop whose customers order from a telephone wants the
number to be the account: type it, receive a code, type the code, and be
signed in, with an account made the first time.

Keycloak 26.8.2, the image §14.1 pins, has no sign-in by SMS. The owner
weighed two published extensions on 2026-12-08:
`cooperlyt/keycloak-phone-provider` signs in by telephone but was last
released in 2023, for Keycloak 21; `netzbegruenung/keycloak-mfa-plugins` is
kept current for 26.8 but sends a code only as a second factor, after a
password. Neither is taken; the second is a reference for the SMS step.

## 2. Goals, non-goals, anti-goals

**Goals.**

1. Sign-in by number and code in the browser flow, for any client that
   asks for it, beside the password sign-in, which is unchanged.
2. A first sign-in by a number no account holds makes the account.
3. A limit on the codes sent to one number, to one network address and to
   the whole realm in a window; a limit on the attempts at one code; and an
   expiry.
4. Sending over `sms-provider-v1`, so the simulator Compose already runs
   serves it and no provider is named anywhere in the extension.

**Non-goals.**

- Telephone sign-in from the direct-grant flow, or any flow that is not a
  browser's. A code typed into a client the platform does not render is
  the phishing path this design exists to avoid.
- The telephone as a second factor after a password.
- A customer changing their number. The user profile lets only an
  administrator edit `phoneNumber` and `phoneNumberVerified` (ADR-270), and
  this design keeps that; a self-service change is its own issue.
- Numbers written without their country code. The page takes E.164 with
  its plus sign, spaces and dashes removed; a default country for local
  forms is configuration a later issue can add.
- A themed page. The two pages use Keycloak's login theme with message keys
  of their own; a styled theme is the adopter's.
- An image of Keycloak published by the release pipeline. No chart here
  deploys Keycloak (§15.1 checks a deployed realm and installs none), so
  the extension ships as a JAR and the Dockerfile that adds it.

**Anti-goals.** Each would make the work a failure even if it ran.

- A page or an answer that tells a stranger whether a number holds an
  account.
- A code that outlives its expiry, survives its attempt limit, or signs in
  through a session other than the one it was sent for.
- A cost nobody bounded: a script that makes the realm send texts to
  numbers it chooses, at the shop's expense, as fast as it can ask.
- A number written in clear into a Keycloak event, a log line or a key of
  the store the counters live in.

## 3. Approaches

**How the extension is built.** Settled by the owner: an authenticator of
this repository's own, in Java against Keycloak's server SPI, built in this
repository and added to the Keycloak image Compose runs.

**How a customer reaches it.** Three ways were weighed.

1. *Keycloak's own selection.* Keycloak offers "Try another way" among the
   alternatives of a step, documented for second factors and for passkeys
   after a username is known. A first step that has to identify the user
   before anything is selected is not what that selection is documented
   for, so relying on it would be relying on behaviour no guide states.
2. *Replace the password form.* A page of the extension's own that offers
   both. It moves the password sign-in every existing test, the stress
   script `deploy/observability/stress/keycloak.js` and every adopter
   already drives, which goal 1 keeps.
3. *Asked for by the request* — **chosen.** The authenticator is an
   alternative ahead of the forms in the browser flow. It shows its page
   only when the authorization request carries `sign_in=phone`, and
   otherwise reports itself attempted, which hands the flow to the forms
   exactly as today. The client offers two buttons, each starting an
   ordinary authorization request. Keycloak keeps a request's further
   parameters as client notes of the authentication session, which is
   where the authenticator reads it; part 2's test is what proves that
   against the pinned image, and a failure there falls back to a client
   whose flow is overridden to the telephone one, at the cost of a second
   client per front end.

**Where the code lives.** `deploy/keycloak/phone-sign-in/`, beside the
realm gate. It is an artefact installed into Keycloak, not a project of the
.NET solution §4.1 shapes, and nothing under `src/` may reference it. Part
2 adds its entry to `docs/repo-map.md`.

## 4. The flow

The browser flow becomes:

| Execution | Requirement |
|---|---|
| Cookie | Alternative |
| Identity Provider Redirector | Alternative |
| Organization | Alternative |
| **Phone sign-in** | **Alternative** |
| forms | Alternative, unchanged |

The cookie still wins first, so a customer already signed in is not asked
for anything. A customer who signs in by telephone does not reach the
conditional one-time-password step inside the forms: they hold no password
and no authenticator application, and the code they typed is the proof.

**The number page.** One field. The page normalises what was typed by
removing spaces, dashes and parentheses, and accepts it only when it
matches the pattern the user profile already holds for `phoneNumber`,
`^\+[1-9][0-9]{6,14}$`. A number outside the configured country codes
(section 6) is refused on this page, before anything is counted or sent. A
link sends the customer to the password sign-in: the authenticator reports
itself attempted and the forms follow.

**The send.** In this order:

1. The three counters of section 5 are read; any one at its limit refuses
   with the same page and message whichever it was, so the answer says
   nothing about the number.
2. A code of six digits is drawn from `SecureRandom`. The authentication
   session keeps its hash, the number, the expiry and an attempt count of
   zero, as notes of its own; the code itself is kept nowhere.
3. One `PUT /v1/messages/{id}` goes to the provider, the id a new UUID,
   `to` the number, `text` the localised message, and `expiresAt` the
   code's expiry, so a provider holding the text past it never delivers a
   dead code.
4. The answer decides the page:

| Answer | Page |
|---|---|
| `202` | The code page |
| `422` | The number page again: this number cannot receive a code |
| `429`, `503`, any `5xx`, `408` or no answer within the timeout | One more `PUT` under the same id, which the protocol makes safe; then the number page with "try again later" |
| `401`, `403` | The number page with "try again later", and a Keycloak error event naming the provider key, never the number |

Each counter moves at step 1, before the send, so a send that failed still
counts: a provider that answers slowly must not let a script past its
limits. The extension names one provider and never reads a status: ADR-296's
handover to a second provider follows from a status read, and a sign-in
code is worth nothing by the time a read could report it failed. A customer
who receives nothing asks for another.

**The code page.** One field, a link to send another code and a link to the
password sign-in. A typed code is compared with the kept hash in constant
time. A wrong code adds one to the attempt count and shows the page again;
the attempt that reaches the limit voids the code, and the page then offers
only a new one. An expired code is voided the same way. A new code replaces
the old one in the session, with a fresh attempt count, and is counted as
any send is, after a least interval since the last.

**The user.** Only after the code matches does the authenticator look the
number up, by the `phoneNumber` attribute:

| Who holds the number | Outcome |
|---|---|
| One user, `phoneNumberVerified` true, enabled | That user is signed in |
| One user, disabled | Keycloak's own refusal for a disabled account |
| One user, `phoneNumberVerified` not true | Refused: an administrator wrote the number and nobody proved it. The page names the password sign-in. The person refused holds the number, so nothing reaches a stranger |
| More than one user | Refused, with an error event for the operator: the attribute is not unique in Keycloak and the extension will not choose |
| Nobody | An account is made (below) and signed in |

**The account made.** Its username is `phone-` and a random UUID, never the
number: a username travels in tokens as `preferred_username` and in
Keycloak's own logs. It carries `phoneNumber` and `phoneNumberVerified`
`true`, the realm's default roles, no email and no credential. A lock on the
number, held in the same store as the counters for the few seconds a
creation takes, keeps two sign-ins by one new number from making two
accounts.

The user profile today requires `email`, `firstName` and `lastName` of the
user role, which Keycloak enforces at the next sign-in with its profile
check. Part 2 drops `required` from `email` only. A customer signed up by
telephone is asked their names once, at that check, and no mailbox, which
leaves them without mail until they add one. Requiring a mailbox would make
the telephone sign-up a mail sign-up with an extra step.

## 5. Limits

Every figure is a provider configuration option of the authenticator
(section 6), with these defaults:

| Limit | Default |
|---|---|
| Code length | 6 digits |
| Code expiry | 5 minutes |
| Attempts at one code | 5 |
| Least interval between two codes in one session | 60 seconds |
| Codes to one number | 5 an hour |
| Codes asked for from one network address | 20 an hour |
| Codes the realm sends | 500 an hour |

The last two are the cost bound of the third anti-goal: the per-number limit
alone lets a script spread its sends over numbers it chooses. The realm
figure is a circuit breaker, sized for a shop's peak, that an adopter raises
with its traffic. The address is the one Keycloak reads for the request,
which is the client's only where Keycloak trusts the proxy in front of it
to forward it (its `proxy-headers` option); behind a proxy it does not
trust, every customer shares the proxy's address and its limit. Part 2's
ADR names the option.

The counters live in Keycloak's single-use object store, which the cluster
shares, each under a key that is an HMAC of the number or address with a
key the realm holds, and each expiring with its window. The store offers no
atomic increment, so concurrent sends can pass a limit by the number in
flight; the limits are a cost and abuse bound, not an exact quota, and that
slack is stated rather than locked away. The attempt count needs no store:
it lives in the authentication session, which one sign-in owns.

## 6. Configuration and the message

The provider is named the way Notifications names it: a base address and a
key, both or neither, as Keycloak provider options of the authenticator,
whose id is `phone-sign-in`:

```text
--spi-authenticator--phone-sign-in--sms-base-url=<address>
--spi-authenticator--phone-sign-in--sms-api-key=<key>
--spi-authenticator--phone-sign-in--country-codes=<codes>
```

With neither, the authenticator always reports itself attempted: the flow
holds it, and nobody can ask for it. With one of the two, or a plain HTTP
address outside `start-dev`, the factory refuses to start, so a half-named
provider is found at startup rather than at a customer's first code.
`country-codes` lists the calling codes the page accepts; empty accepts
none, so an adopter names their countries before anyone receives a code.
The figures of section 5 are options of the same form.

The key is a secret on §15.4's terms and part 2 adds its row to
`docs/secrets.md`; Compose passes the simulator's local value, which the
simulator accepts as it accepts any.

The text is one message key in the extension's message bundles, in English,
Kazakh and Russian, the languages Notifications' templates already carry:
the code, that it signs in to the shop, and that nobody from the shop will
ask for it. It is chosen by the locale Keycloak resolves for the page,
English where the realm resolves none.

## 7. Building and pinning

A Maven project under `deploy/keycloak/phone-sign-in/`, on Java 21, the
release Keycloak 26 runs on. Keycloak's own modules are `provided`, at the
version of the image §14.1 pins, and a test reads both and fails when they
differ, since an extension built against one Keycloak and loaded into
another fails only at its first sign-in. The extension depends on nothing
else at run time: HTTP is `java.net.http`, hashing and the HMAC are the
JDK's. Every version is exact, as `Directory.Packages.props` is for .NET,
and Dependabot gains the Maven ecosystem for the directory.

No JDK or Maven is needed on a developer's machine. A two-stage Dockerfile
builds the JAR in a Maven image pinned by digest and copies it into
`/opt/keycloak/providers/` of the pinned Keycloak image; Compose builds
that image in place of pulling Keycloak's. The licence gate reads only the
NuGet pins of `Directory.Packages.props` against Appendix B today; it is
taught Maven's resolved list as its first other reader, or the PR says why
a `provided`-only tree needs no row in Appendix B.

## 8. Personal data

`docs/personal-data.md` already lists the number as Keycloak's (ADR-270).
Part 2 adds two flows: the number goes to the SMS provider with every code,
as it does with every notice; and an authentication session holds it for
the minutes the sign-in lasts. Counters and locks hold only an HMAC. Events
carry the user's id once one is known, and never the number or the code.
Erasure is Keycloak's deletion of the user, which removes the attribute.

## 9. Testing

- **Unit, in the Maven build.** The number's normalisation and the
  country codes; the code's draw, hash and constant-time comparison; the
  attempt limit and the expiry; each answer of the protocol table in
  section 4 against the JDK's own HTTP server; the factory's refusals of a
  half-named provider and of plain HTTP. They run in the Dockerfile's
  build stage and in a CI job of their own, path-filtered to the directory.
- **Against Keycloak, in a container.** A test project that builds the
  image, imports the Compose realm, starts the simulator from its mappings
  and drives the two pages with an HTTP client: a new number signs up and
  receives a token whose subject is the new user; the same number signs in
  to the same subject; a sixth code in the hour is refused; a sixth wrong
  attempt voids the code; a code from one session fails in another; a
  request without `sign_in=phone` reaches the password form unchanged. The
  code is read from the simulator's request journal, which is why the
  simulator, which already keeps it, needs no change. It is an integration
  test: it never skips without Docker (CLAUDE.md).
- **The realm gate.** `realm_check.py` already judges the Compose realm
  on every change to it; part 2 adds an assertion that the browser flow's
  telephone step sits ahead of the forms and is an alternative, since a
  required one would put every password customer through it.

## 10. Size and order

1. **This design.** No code.
2. **The extension and the realm**, one PR: the Maven project and its unit
   tests, the Dockerfile, Compose's build and the simulator moved into the
   infrastructure file Keycloak starts from, the browser flow and the user
   profile in the realm export, the integration tests, the CI job, the ADR,
   and the amendments to §11.1, §14.1, Appendix E, `docs/secrets.md`,
   `docs/personal-data.md` and `docs/repo-map.md`.
3. **The contact rule.** ADR-270 sends an SMS notice only to a customer
   with a verified mailbox, so a customer signed up by telephone with none
   receives no notice at all, by SMS included. Letting a verified number
   stand as a contact on its own is a change to Notifications' contact read
   and to ADR-270, not to sign-in, and lands after part 2.

## 11. What the blueprint will say

Part 2's ADR records sections 3 to 6: the extension, its place in the
browser flow, the request parameter, the limits and the provider options.
§11.1 gains that the platform extends Keycloak in this one place, against
ADR-009's reason for not building identity: the extension holds no
password, issues no token and keeps no session, and every one of those
stays Keycloak's.
