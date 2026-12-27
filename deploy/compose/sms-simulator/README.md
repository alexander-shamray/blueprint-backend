# SMS simulator

The SMS provider, simulated: a WireMock.Net server loaded with the mappings
in `mappings/`, which the adapter's own tests and Compose's
`infrastructure.yml` both read. It serves
[the neutral SMS protocol](../../../docs/protocols/sms-provider-v1.yaml),
which is the specification; this file is what a person at the keyboard needs.

## Scripted numbers

The answer is scripted by the number's prefix, because the number is the one
field a test or a person editing a user controls. `+999` is a country code
E.164 assigns to nobody, so no scripted number is anyone's:

| Number | Answer |
|---|---|
| `+9992…` | `422`, refused |
| `+9995…` | `503` |
| `+9998…` | `202`, after `SmsHop`'s attempt timeout |
| any other | `202`, accepted |

A read of any id (`GET`, ADR-294) is answered `200`, `delivered`, whatever the
key and whether or not the id was ever sent.

The worker reads a number from the user's `phoneNumber` attribute in
Keycloak, and only while `phoneNumberVerified` is `true` and
`phoneNumberVerifiedUntil`, in epoch seconds, is ahead
([ADR-408](../../../docs/backend-architecture/adr/ADR-408-a-proved-telephone-number-lapses-unless-it-signs-in-again-3096-amending-adr-052-adr-270-adr-285-adr-303-and-adr-313.md)).
The realm export gives its demo customer all three.

Keycloak sends the telephone sign-in's codes here too
([ADR-303](../../../docs/backend-architecture/adr/ADR-303-a-customer-signs-in-by-telephone-and-a-one-time-code-through-the-platforms-own-keycloak-authenticator-2506.md)),
and accepts only `+999` numbers, so a code is read from `/__admin/requests`
below. A `+9992…` number is refused there as the worker's is, and a `+9995…`
one is asked twice and then told to try later.

It is held to the protocol by the conformance suite,
[`tests/Notifications.Conformance.Tests/`](../../../tests/Notifications.Conformance.Tests/README.md),
whose `simulator.profile.json` names the numbers it asks with and the three
rules these mappings cannot keep, each with its reason. A mapping that changes
the answer to one of those numbers is a change to that profile too.

## What it does not check

It keeps no state, so a repeated id is answered by its number again rather
than as the first request was, and it takes any key. Nothing is sent to a
handset.

The server's own view is at `http://localhost:5193/__admin/mappings` and
`/__admin/requests`. A request's body there holds the number and the text,
which are a simulator's and never a customer's.
