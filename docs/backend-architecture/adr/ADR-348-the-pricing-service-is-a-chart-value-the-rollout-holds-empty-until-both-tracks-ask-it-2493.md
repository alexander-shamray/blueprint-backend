# ADR-348 — The pricing service is a chart value the rollout holds empty until both tracks ask it (#2493), amending ADR-065, ADR-126, ADR-346 and ADR-347

**Decision.** Ordering's chart takes
[ADR-347](ADR-347-an-external-pricing-service-prices-an-order-over-a-neutral-protocol-before-its-transaction-opens-2493.md)'s
pricing service as `pricing.service.baseUrl`, empty as shipped, and its key from
the Secret `pricing.service.apiKeySecretRef` names, `ordering-pricing` by
default. An address renders `Ordering__Pricing__Mode` as `External`, the
address, the key as a Secret reference, and an egress rule to the peers
`networkPolicy.pricing.to` states, a new edge in
[ADR-065](ADR-065-every-workload-is-fenced-by-a-default-deny-networkpolicy.md)'s
table. No address renders none of the four, and Ordering prices by its built-in
rule. There is no value for the mode itself: the address is what turns the
service on.

The render refuses an address that is not `https`, one with no egress peer or
no Secret named, and one beside `pricing.delivery`, whose charges and tax
category are the built-in rule's. `pricing.tipTaxCategory` stands beside either.
It refuses the block on any other chart. The `ordering-api` descriptor holds
`pricing.service.baseUrl` empty under
[ADR-126](ADR-126-the-rollout-keeps-a-values-path-empty-while-either-track-serves-a-revision-older-than-the-one-its-descriptor-names-1059.md),
until `77b00dd878936e451adbfcfaf1909178c82597f3`, the last commit of the pull
request that added the service.

**Why.** ADR-347 left the three keys out of every chart until the service could
be named as a processor
([ADR-053](ADR-053-a-jurisdiction-is-a-value-the-deployment-is-given.md)),
its key given a Secret, its host an egress rule and its first use a hold. A hold
names a commit on `main`, and there was none yet. A mode stated beside the
address would be a second value that can disagree with it: a service with no
address, or an address nobody asks.

The hold is there because a replica from before that commit does not read the
mode. It answers the same checkout from the built-in rule, which has no charges
where a service is named, so it quotes and places the order without its delivery
charge and refuses every code. One from before
[ADR-345](ADR-345-ordering-quotes-an-order-with-the-code-that-places-it-and-refuses-one-that-costs-more-than-its-quote-2493.md)
drops the codes unread and places the order at its full price, and one from
before
[ADR-339](ADR-339-an-order-has-charges-beside-its-lines-and-each-line-states-its-share-of-a-discount-2492.md)
also adds a discounted order up without the discount.

**Consequences.** ADR-347's exception to [§15.3](../15-cicd-deployment.md) is
over. The address is stated after the rollout that brings this chart, once a
release from that commit onward is the stable track, and from then on
[ADR-127](ADR-127-a-release-does-not-roll-back-across-a-revision-its-descriptor-holds-a-value-empty-until-1060.md)
refuses a rollout to an older tag. The hold reads the code's revision and not
the chart's, as
[ADR-346](ADR-346-what-an-order-is-charged-beside-its-goods-is-a-chart-value-the-rollout-holds-empty-2493.md)
says of a charge.

An address is stated, changed or taken out by an upgrade of the installed
release's own values. The rollout does not do it: its canary takes the values
the stable release holds. While that upgrade replaces the pods, some ask the
service and some do not. A customer quoted by one and served by the other is
charged what the second says, or is refused and quoted again where that is
higher and the client sends what it showed, and a code is accepted by some pods
alone. The same holds of a delivery charge, so ADR-346 is wrong to put the
difference between a canary and the stable track.

**Amended by [ADR-352](ADR-352-a-pricing-service-holds-what-an-order-consumes-until-the-order-is-confirmed-or-cancelled-2494.md)**:
an order is reserved as it is placed, which a replica of the commit named above
does not do: it asks for a quote, which holds nothing, so a code that may be
used once can be spent twice. The hold therefore names
`1a61d9661dec9259812553bb89835c26a7e0a96e`, the last commit of that record's
pull request on `main`, and *Consequences*' "that commit" is this one.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
