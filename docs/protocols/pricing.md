<!-- Removed with: Ordering -->
# Being Ordering's pricing service

Ordering prices what stands beside an order's goods by a rule of its own until a
deployment names a service: `Ordering__Pricing__Mode` as `External`, with
`Ordering__Pricing__BaseUrl` and `Ordering__Pricing__ApiKey`. Its chart renders
all three from `pricing.service.baseUrl` and the Secret
`pricing.service.apiKeySecretRef` names
([ADR-348](../backend-architecture/adr/ADR-348-the-pricing-service-is-a-chart-value-the-rollout-holds-empty-until-both-tracks-ask-it-2493.md)).
The address and the key are held to
[the rules every protocol here shares](README.md#the-address-and-the-key).

**A customer waits for each answer**, at the checkout and again as the order is
placed, so a service that is slow or down stops orders rather than delaying
them. How long Ordering waits is the document's `x-caller`.

**An order being placed is reserved, and every reservation is ended**, by a
commit or a release that a worker sends and nobody waits on. The service
therefore needs no timer to free what was never bought, and one that holds
nothing still answers all three calls
([ADR-352](../backend-architecture/adr/ADR-352-a-pricing-service-holds-what-an-order-consumes-until-the-order-is-confirmed-or-cancelled-2494.md)).

**There is no conformance suite**: a connector is held to the document by nothing
here
([ADR-347](../backend-architecture/adr/ADR-347-an-external-pricing-service-prices-an-order-over-a-neutral-protocol-before-its-transaction-opens-2493.md)).

## Its version

Version 1 of the pricing protocol gained its three reservation operations in
place, though a peer without them is refused every order: no peer was deployed
to lack them
([ADR-352](../backend-architecture/adr/ADR-352-a-pricing-service-holds-what-an-order-consumes-until-the-order-is-confirmed-or-cancelled-2494.md)).
