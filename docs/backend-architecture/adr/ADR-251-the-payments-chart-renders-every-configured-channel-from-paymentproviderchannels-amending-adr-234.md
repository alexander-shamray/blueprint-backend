# ADR-251 — The Payments chart renders every configured channel from paymentProvider.channels, amending ADR-234

**Decision.** The Payments chart renders one channel for each entry of
`paymentProvider.channels`, a map by channel name whose entries take
`baseUrl`, `apiKeySecretRef` and the optional `notificationSecretRef`,
`notificationSecretPreviousRef`, `returnUrl`, `description` and `locale`, and
`paymentProvider.defaultChannel` names the one a new intent opens on. The
flat `paymentProvider.*` keys keep rendering the one channel `default` for one
release; the flat address or a flat notification reference stated beside the
map is refused at render, and a flat key reference is ignored. This replaces
the sentence of
[ADR-234](ADR-234-a-payment-provider-is-a-named-channel-behind-one-port-and-the-neutral-protocol-is-versioned-adding-to-adr-055.md)'s
*Consequences* that the chart renders one channel, named `default`, and that a
deployment with a second sets its keys in its own overlay.
**Why.** An overlay that sets `Payments__Channels__<name>__*` by hand is a
configuration the chart neither renders nor checks, so a second channel's
address, key reference and notification secret had no row in the smoke and no
guard against a default that names nothing, which the host refuses only once
it starts (#2323). The host already reads every key
([Appendix E](../appendix-e-reference-domain.md)); the chart is the one place
that did not.
**Consequences.** The flat keys and the map are two ways to state one
thing until the flat keys go, and a deployment moving to the map must clear
the flat address its environment overlay sets, or the render is refused. A
channel name is narrowed past what the host accepts: `__` is the
configuration separator, so a name holding it, or ending in `_`, is refused at
render, and so are two names that differ only in case, which the host's
configuration reads as one. The flat keys render no `ReturnUrl`,
`Description` or `Locale`; a deployment that wants them states the map,
with a `default` entry if it wants that name. The network policy opens one
egress rule for each distinct port the  channels dial, to the one peer list
`networkPolicy.paymentProvider` states, so  two providers on one port share a
rule.

**Amended by
[ADR-271](ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md)**:
an entry of the map may state `kind: on-delivery`, and then takes
`notificationSecretRef`, which is required, `notificationSecretPreviousRef`, and
none of the other keys above. The network policy opens no port for it, and no
provider rule at all where every channel is of that kind.

**Amended by
[ADR-434](ADR-434-an-order-names-the-payment-channel-it-is-paid-through-3238.md)**:
the default channel is the one a new intent opens on where its order names
none.

**Amended by
[ADR-435](ADR-435-a-payment-channel-may-be-kept-for-its-open-payments-alone-3242.md)**:
an entry of either kind may state `offered: false`, which the chart refuses for the
default channel.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
