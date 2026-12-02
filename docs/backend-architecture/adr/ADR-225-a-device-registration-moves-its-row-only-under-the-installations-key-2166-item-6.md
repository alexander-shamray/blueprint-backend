# ADR-225 — A device registration moves its row only under the installation's key (#2166 item 6), amending ADR-117

**Decision.** An app mints a **key** when it mints its installation id: 32
random bytes, kept beside the id and sent nowhere but the body of
`PUT /bff/v1/devices/{installationId}`, as `key`, unpadded base64url. The BFF
refuses any other shape with 400 before the hop and forwards the bytes as
`devices.proto`'s `key`. Notifications keeps the key's SHA-256 in the row's
`KeyHash`, written when the row is first registered and **kept for the row's
life**: a sign-out, an erasure, a token reappearing elsewhere and
`DeviceTokenOptions.MaxPerSubject` clear the row and leave the hash, and only
a delete of the row removes it: the retention pass's, or ADR-117's on a
provider's answer that the token is unregistered.

**A registration whose key does not hash to the row's is refused before its
sequence is read.** Nothing is written, whoever the caller and whatever the
row holds, live or cleared, and the reply is `REFUSED` with a sequence of 0.
The BFF answers 409 with the `code` `device.installation_claimed` and no
`sequence` member
([§10.5](../10-api-gateway.md#105-error-responses)). An app that meets it
mints a new installation id and key and registers under them. A registration
holding the key is ordered as
[ADR-117](ADR-117-a-devices-push-token-is-a-contact-notifications-owns-registered-through-the-bff-and-erased-with-its-subject-474.md)
orders every one, so **a second subject signing in on the same installation
still moves the row**, whether or not the first subject's sign-out reached
the service. A row written before this record holds no hash: it is ordered as
ADR-117 left it, and the first registration applied to it gives it its key.
The `DELETE` is unchanged, and stays
[ADR-121](ADR-121-a-sign-out-above-a-cleared-device-row-moves-its-sequence-whoever-sends-it-and-an-invalid-token-answer-keeps-the-row-1034-474.md)'s.

This record amends ADR-117 where it calls the installation id a bearer name
for its row: the id alone now moves no row to a subject. A sign-out above a
cleared row still moves its sequence, as ADR-121 decides.
**Why.** The owner decided on 2026-12-01, on #2166, to fix the takeover in
code rather than record the id as a bearer secret: a registration refuses to
overwrite a row another live subject holds, and tells a caller that does not
own the row no sequence. The decision named the case a plain refusal breaks.
A user signs out on a device and the sign-out never arrives; the next user
signs in on the same device. Refused by subject, that device would keep
receiving the first user's pushes while showing the second: the leak
ADR-117's move exists to prevent. The service cannot tell the same device
under a new user from another device that knows the id, and only the device
can prove which it is. A secret the device minted, which nothing else ever
held, is that proof.

The id cannot be the secret, because it travels in a path: the gateway's
access log, a trace's route and a proxy's log all record a path, and none of
them records a request body, which
[§13.4](../13-observability.md) forbids the platform's logs to hold. A hash
is kept rather than the key, so that a read of the table yields nothing that
moves a row; 32 random bytes need no salt and no slow hash. The
hash outlives a sign-out because a cleared row without one would be claimed
by the first caller to name its id, and the device's next sign-in would then
be refused. The key is checked before the sequence because a sequence told to
a caller without the key is what let a mover land the next request: within
`DeviceTokenOptions.MaxSequenceStep`, any guess above the row is accepted. A
refused app starts a new installation rather than retrying, because an honest
app meets the refusal only on a row somebody else keyed: a row from before
this record that a mover reached first, or a row the retention pass or a
provider's unregistered answer deleted and a mover registered again.
Neither can be won back, and a new id is a new row.
**Consequences.** **The registration body gains a required member**, so an
app built before this record is refused with 400 until it is rebuilt. The
reference platform ships no app
([ADR-062](ADR-062-the-domain-is-a-reference-implementation.md)),
so the change is taken in `v1`. An adopter with a released app ships the key
in an app release first, or versions the route
([§10.2](../10-api-gateway.md#102-yarp-configuration)).

**A row from before this record is as open as ADR-117 left it** until its
app's next start keys it. A mover who reaches such a row first keys it to
themselves. They receive none of its pushes, since the move replaced the
token, and the app is refused once and starts a new installation. **An app
that loses its key but keeps its id** is refused and starts a new
installation, and its old row ages out in `DeviceTokenOptions.StaleAfter`,
or leaves sooner when its token reappears under the new installation. Each
of these costs the app one refused request and a new row.

The hash is kept as the installation id is kept: it is random, and it names
nobody once its row is cleared, so
[`docs/personal-data.md`](../../personal-data.md)'s row for the table is
unchanged. The key is a secret, so it is held to ADR-117's rule for the
token: never a log attribute, a span attribute, a metric label or part of a
message.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
