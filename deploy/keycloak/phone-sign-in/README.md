# The telephone sign-in

A Keycloak authenticator of the platform's own: a customer types a number,
receives a code by SMS and is signed in, with an account made the first time.
[ADR-303](../../../docs/backend-architecture/adr/ADR-303-a-customer-signs-in-by-telephone-and-a-one-time-code-through-the-platforms-own-keycloak-authenticator-2506.md)
is the decision, and with
[ADR-421](../../../docs/backend-architecture/adr/ADR-421-a-telephone-code-signs-in-no-holder-of-a-role-and-a-number-has-a-days-allowance-of-typed-codes-3014-amending-adr-303.md)
owns every figure, option and refusal but those of a lapsed proof,
[below](#when-a-proof-lapses), and the wait for the SMS provider, which is
`Settings`' `smsTimeout`; this file is what a person building or running it
needs.

## Building it

No JDK or Maven is needed. The Dockerfile builds the JAR in a Maven image
pinned by digest, running the unit tests under `src/test/` on the way, and
copies it into `/opt/keycloak/providers/` of the Keycloak image its last
`FROM` names:

```bash
docker build deploy/keycloak/phone-sign-in
```

The build sets `pom.xml`'s `keycloak.version` from that `FROM` line, so a
Keycloak bump moves that line alone, and Dependabot's Maven entry ignores
`org.keycloak`. `PinTest` fails the build when the modules it runs with are not
that line's version, since an extension built against one Keycloak and loaded
into another fails only at its first sign-in. A Maven run outside the image
names the version itself, as `-Dkeycloak.version=<version>`. `PackagingTest`
fails the build on a JAR that lost its service entry, its templates or a
message key.

`.github/workflows/phone-sign-in.yml` runs that build on a change here, and
Compose builds the same image for its `keycloak` service
([§14.1](../../../docs/backend-architecture/14-local-development.md)).

## Asking for it

The step sits in the browser flow ahead of the password forms and shows its
page only to an authorization request that carries `sign_in=phone`. A client
offers two buttons, each an ordinary authorization request, one of them with
that parameter. On the Compose stack, open:

```text
http://localhost:8080/realms/commerce/protocol/openid-connect/auth?client_id=web-app&response_type=code&scope=openid&redirect_uri=http://localhost:5173/&code_challenge=<challenge>&code_challenge_method=S256&sign_in=phone
```

Any `+999` number is accepted there, and its code is in the SMS simulator's
journal at `http://localhost:5193/__admin/requests`
([`sms-simulator/README.md`](../../compose/sms-simulator/README.md)).
`tests/Keycloak.PhoneSignIn.Tests` drives the same pages against a container.

## When a proof lapses

A carrier gives a number a customer dropped to somebody else, so a code
proves who holds it now and not whose account it opens. Each sign-in writes
`phoneNumberVerifiedUntil`, the time in epoch seconds at which its proof
lapses, `proof-lifespan` days ahead. After it the code opens nothing: the
page sends the customer to their password or to the shop, and Notifications
sends that number no text
([ADR-408](../../../docs/backend-architecture/adr/ADR-408-a-proved-telephone-number-lapses-unless-it-signs-in-again-3096-amending-adr-052-adr-270-adr-285-adr-303-and-adr-313.md)).
An account with no date, made before the attribute was, counts from the day it
was created.

An operator settles the rest in the user's attributes, in Keycloak's admin
console:

- **The customer still holds the number**, checked by something other than a
  code sent to it: write a new `phoneNumberVerifiedUntil`, ten digits.
- **The customer gave the number up, or somebody else holds it**: remove
  `phoneNumber`, `phoneNumberVerified` and `phoneNumberVerifiedUntil`. The
  next sign-in from that number makes an account of its own.
- **The customer has a new number**: write all three, the date included.

## What it does not do

- Sign in a person who holds a role beyond the realm's defaults: they use their
  password. An adopter that gives customers a role adds it to the default role.
- Sign in from the direct-grant flow, or from any flow but a browser's.
- Let a customer change their number or give it up themselves: the user
  profile keeps that an administrator's (ADR-270), as above.
- Hand a code to a second SMS provider, or read a text's status.
- Install itself: no chart deploys Keycloak, so a deployment adds the JAR to
  its own image and names the provider options there.
