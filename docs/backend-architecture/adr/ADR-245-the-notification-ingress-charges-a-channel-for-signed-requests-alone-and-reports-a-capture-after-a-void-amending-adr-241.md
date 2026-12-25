# ADR-245 — The notification ingress charges a channel for signed requests alone and reports a capture after a void, amending ADR-241

**Decision.**
[ADR-241](ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)'s
ingress takes two limits where it took one. Before the signature is read,
`NotificationRatePolicy` holds each sending address to a fixed window of
`NotificationIngressOptions.AddressPermitLimit`, signed or not; a request
with no peer address shares one window. After the channel's signature has
admitted a request, `NotificationBudget` holds the channel to its own
window of `NotificationIngressOptions.PermitLimit`, and a refused request
never reaches it. Either answers `429`. A name that is no configured
channel and a channel with no secret are refused after one signature has
been computed and thrown away, as a channel with a secret refuses a bad
one. A `captured` event for an `Authorised` intent whose order Payments
has recorded as cancelled is `late`: the cancellation voided that
authorisation and left the intent `Authorised`, so
`PaymentReportedAfterCancellation` is published and Ordering raises its
review. An `authorised` event for that intent stays a `repeat`. A
notification finds its intent only by a reference equal to the one held
in every character, case and trailing spaces included: the column takes
`Latin1_General_BIN2`, as the log's event id does, and the lookup compares
lengths as well.
**Why.** ADR-241 partitioned its one window by the channel and took it
before the signature, so a caller without the secret could spend a
channel's window and have the provider's signed deliveries answered `429`
until it passed; and once the window every unknown name shares was spent,
a made-up name answered `429` where a configured one answered `401`. A
window by address still bounds what reading a signature costs, and keeps
a refused caller's traffic in a window the provider's own deliveries do
not share unless both come from one address;
[ADR-065](ADR-065-every-workload-is-fenced-by-a-default-deny-networkpolicy.md)'s
fence admits only named workloads, each holding its own.
Refusing without computing a signature answered sooner, which told the same
caller which names were configured. A cancelled order's authorisation is voided
and recorded as a refund, so money a provider reports taking after the void is
the same fact a `late` event reports for a `Cancelled` intent, and ADR-241
logged it `unapplied` and told nobody. An `authorised` event names the
authorisation the void undid, so it reports no new money. A reference compared
under the database's default collation made two intents whose references
differed only by case or trailing spaces both unknown, and `=` ignores trailing
spaces under every collation, so the length is the second half of the
comparison.
**Consequences.** The window by address is the connection's peer: behind a proxy
every caller shares the proxy's, so a refused caller there can again have signed
deliveries answered `429`, though no longer by spending a channel's window. A
provider sending for several channels from one address needs
`AddressPermitLimit` to cover their sum. A refusal of a channel with two secrets
still computes one signature more than an unknown name's. A reference a provider
repeats in another case is now another payment's. ADR-241's remaining gaps
stand: a `captured` for an intent whose order is not cancelled is still
`unapplied`, and a `Cancelled` intent with no reference still answers `409`
until reconciliation exists.

**Amended by
[ADR-253](ADR-253-a-provider-may-be-asked-what-it-holds-under-a-start-key-amending-adr-234-adr-235-adr-241-adr-245-adr-246-and-adr-252.md)**:
a `Cancelled` intent with no reference is now asked about by the
reconciliation loop, and answers `409` only until a check or a redelivery
records its reference.

**Amended by
[ADR-257](ADR-257-a-payment-is-captured-on-despatch-and-a-capture-refused-for-good-is-a-review-amending-adr-234-adr-235-adr-241-adr-245-and-adr-248.md)**:
"a `captured` for an intent whose order is not cancelled is still
`unapplied`" above no longer holds for an `Authorised` intent, which it
moves to `Captured`. A `captured` for an `Authorised` intent whose order is
cancelled is `late`, as this record decided.

**Amended by
[ADR-387](ADR-387-a-payment-taken-in-one-step-is-its-verdict-and-its-capture-3016.md)**:
a `captured` for a `Pending` intent is applied or a `mismatch`, and for a
`Declined` one a `conflict`, so of the gap this record lists only an
`Unreturned` intent's `captured` is still `unapplied`.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
