# ADR-388 — A malformed push token is its own fault, and a rejected message is not the provider's (#2998), amending ADR-117 and ADR-121

**Decision.** This record amends
[ADR-117](ADR-117-a-devices-push-token-is-a-contact-notifications-owns-registered-through-the-bff-and-erased-with-its-subject-474.md)
and
[ADR-121](ADR-121-a-sign-out-above-a-cleared-device-row-moves-its-sequence-whoever-sends-it-and-an-invalid-token-answer-keeps-the-row-1034-474.md),
which deleted a device row on an unregistered answer alone. **FCM's answer that
a token is malformed ends the delivery and deletes the row**, under ADR-117's
guard and in its transaction. It is the same guarded delete, so
[ADR-118](ADR-118-notifications-gains-an-api-host-for-device-registration-and-preferences-and-the-push-adapters-stay-in-the-worker-474.md)'s
three worker writes stay three, and the deletes that
[ADR-225](ADR-225-a-device-registration-moves-its-row-only-under-the-installations-key-2166-item-6.md)
says remove a key's hash gain this answer. FCM gives `INVALID_ARGUMENT` for a
malformed message too, so the answer is the token's only where it says so: every
field it names is `message.token`, or it names no field and its message is the
one FCM's error reference shows for a malformed token. **Any other
`INVALID_ARGUMENT`, and any request either provider refuses as such, is a
rejection.** A rejection is no failure to the provider's circuit breaker, and it
ends its delivery at `PushSendWorker.MaxRejectedAttempts` and keeps the device
row.
**Why.** A client chooses the token it registers, and the breaker is shared by
every customer of the platform. A malformed token was a rejection, counted by
the breaker and retried to the notice's give-up age, so one customer's junk
tokens, or one client that registered a placeholder, held the breaker open and
parked push for everybody. A rejection is an answer, so it says the provider is
up. The same message earns the same answer, so a day of retries sends nothing.
ADR-121 keeps a row on an invalid-token answer because a wrong sender or topic
earns it for every token. Text that is no token is none for any sender, so that
argument does not reach it. The field and the message are both asked because
reading every `INVALID_ARGUMENT` as the token's would let one defect in the
platform's own payload delete every row. Checking the token's shape at
registration was refused, since FCM publishes no grammar for it.
**Consequences.** The message is FCM's prose, and FCM may reword it. The answer
then falls back to a rejection: the breaker stays closed and the delivery ends
after a few attempts, but the row stays and each later notice repeats them. **A
payload defect now loses pushes**, which a fix deployed inside the give-up age
used to recover, and it no longer parks the platform, so
`notifications.push.unavailable` with `cause=rejected` is where it shows. The
count is of the row's attempts and not of its rejections, so a delivery that
waited out an outage may end on its first rejection. An app the deployment
names under `fcm` whose tokens are another platform's loses its rows, which
could never have been sent to.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
