# ADR-427 — A customer signs every device out at once, and a registration outlives its session until they do (#3014), amending ADR-058 and ADR-117

**Decision.** `DELETE /bff/v1/devices`, with no installation id and no sequence, clears every device row of the caller.
It answers 204 whether or not there was one. This adds a route to the two
[ADR-117](ADR-117-a-devices-push-token-is-a-contact-notifications-owns-registered-through-the-bff-and-erased-with-its-subject-474.md) decides.

Each row is cleared as a sign-out clears it: the installation id, its sequence and its key's hash stay for
`DeviceTokenOptions.StaleAfter` from then. The BFF calls `SignOutAll` in `devices.proto` with the caller's own token, so
the subject is the token's and the request names nothing.

**The route is `Convergent`, though a repeat that arrives after a device has registered again clears that device too.**
This amends [ADR-058](ADR-058-a-write-endpoint-is-keyed-or-declares-why-a-repeat-is-harmless.md), which keys an endpoint whose late repeat would undo a later write that matters. Here the
later write comes back by itself, at the app's next start. A key would make a customer's second press an answer from the
first one's record, and the second press has to clear.

**A registration is not bound to the session it was made in.** It lasts until one of these ends it: its app signs out,
another customer signs in on it, its token appears under another installation ([ADR-121](ADR-121-a-sign-out-above-a-cleared-device-row-moves-its-sequence-whoever-sends-it-and-an-invalid-token-answer-keeps-the-row-1034-474.md)), the customer
clears every device, an erasure, a provider's answer, a registration past the cap or the stale window.
**Why.** Somebody who held a customer's token for a few minutes could register a device of their own and go on receiving
that customer's order notices after the token expired, the session ended and the password changed. The customer could do
nothing about it: a sign-out names an installation, and only the device knows its id.

Binding each row to the session that registered it was rejected. Notifications hears nothing when a session ends, so it
would need the realm to tell it, and an app whose session merely went idle would stop getting notices its customer still
wants. Listing the devices so that a customer picks one was rejected too. A row holds no model or name to recognise a
device by, and an id shown to one session is an id told to whoever else holds one.
**Consequences.** **The customer's own devices are cleared with the stranger's**, and each registers again when its app
next starts, so notices sent before that reach none of them. **It undoes nothing for somebody still signed in as the
customer**, whose next registration is accepted. The sessions therefore end first, and a token issued before that lasts
as [ADR-033](ADR-033-revocation-is-bounded-by-the-token-lifetime-and-no-denylist-exists.md) bounds it; [`docs/personal-data-incident.md`](../../personal-data-incident.md) gives the order. A
registration sent before the call that lands after it is applied where its sequence is above the row's, as one after an
erasure is.

**A customer who cannot sign in cannot call it**, and no route lets staff do it for them. The rows of a disabled account
keep receiving notices until the stale window ends them.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
