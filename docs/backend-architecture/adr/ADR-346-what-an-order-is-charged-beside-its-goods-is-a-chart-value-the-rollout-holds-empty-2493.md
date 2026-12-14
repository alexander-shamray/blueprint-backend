# ADR-346 — What an order is charged beside its goods is a chart value the rollout holds empty (#2493), amending ADR-126 and ADR-345

**Decision.** Ordering's chart states `Ordering:Pricing` as `pricing`:
`pricing.delivery.charges` is a map of currency to an amount and an optional
`waivedAbove`, and `pricing.delivery.taxCategory` and `pricing.tipTaxCategory`
each name a category of `jurisdiction.tax.rates`. It ships with nothing stated,
which renders no key, and an order then costs its goods and the customer's tip.
The render refuses what the host would refuse at start
([ADR-345](ADR-345-ordering-quotes-an-order-with-the-code-that-places-it-and-refuses-one-that-costs-more-than-its-quote-2493.md)):
a currency that is not three upper-case letters, a charge with no amount, an
amount that is negative, and a category the table gives no rate. It refuses the
block on any other chart. It does not judge an amount against its currency's
minor unit, which the host does. The `ordering-api` descriptor holds
`pricing.delivery.charges` empty under
[ADR-126](ADR-126-the-rollout-keeps-a-values-path-empty-while-either-track-serves-a-revision-older-than-the-one-its-descriptor-names-1059.md),
until `d76fdcf2d547a225648ae6bf19f0305e3f3dd9c1`, the last commit of the pull
request that added the charges.
**Why.** ADR-345 left the keys out of every chart for the hold's sake, since a
hold names a commit on `main` and there was none yet. Only the deployment can
say what delivery costs, so until a chart took it no deployment could charge for
one. A replica from before
[ADR-339](ADR-339-an-order-has-charges-beside-its-lines-and-each-line-states-its-share-of-a-discount-2492.md)
knows no charge: it adds an order up from its lines, so the total it states of a
charged order, and the one it publishes when it amends it, leave the delivery
out. The commit named is later than that record's, since its pull request is the
first that reads the section, and a later commit only refuses more. The two
categories are not held: delivery's is read only beside a charge, and a replica
that does not know the tip's does not know the tip, which needs no configuration
to be sent. The minor units stay the host's because their table is held once
([ADR-067](ADR-067-a-currencys-minor-unit-is-iso-4217s-held-once.md)), and a
copy in a template would be the second.
**Consequences.** ADR-345's exception to [§15.3](../15-cicd-deployment.md) is
over. A delivery charge is stated in a later rollout than the release that
carries this chart, once a release from that commit onward is the stable track,
and from then on
[ADR-127](ADR-127-a-release-does-not-roll-back-across-a-revision-its-descriptor-holds-a-value-empty-until-1060.md)
refuses a rollout to an older tag. The hold reads the code's revision and not
the chart's, so it does not see a charge named in the values before this chart
renders it. Any rollout that first states a charge has a canary that charges it
beside a stable track that does not: a customer quoted by one and served by the
other is charged what the second says, or is refused and quoted again where that
is higher and the client sends what it showed. An amount the money columns hold
but the currency does not, such as 4.901 euros, renders, and the new pod then
does not start. A large round amount is quoted in a values file, or YAML prints
it with an exponent and the render refuses it. The BFF's quote still shows no
charge, so a deployment moves its clients to Ordering's quote before it states
one.

**Amended by
[ADR-348](ADR-348-the-pricing-service-is-a-chart-value-the-rollout-holds-empty-until-both-tracks-ask-it-2493.md)**:
a charge is first stated by an upgrade of the installed release's values, so
the replicas that charge it stand beside those that do not during that upgrade,
and not as a canary beside the stable track.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
