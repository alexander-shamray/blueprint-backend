<!-- Removed with: Shipping -->
# Being Shipping's carrier

A deployment names its carrier by an address and a key, `Carrier__BaseUrl` and
`Carrier__ApiKey`, which its chart takes as `carrier.baseUrl` and the Secret
`carrier.apiKeySecretRef` names. Both are held to
[the rules every protocol here shares](README.md#the-address-and-the-key), and
besides:

- **Shipping starts in no environment without a key**, and cannot tell whether the
  carrier checks it; the conformance suite can.
- **It is a peer the chart's network policy can name**: by address ranges that
  do not move, or by its pods' labels for a connector in the cluster. The chart
  takes the peers as `networkPolicy.carrier.to` and does not render without one
  ([ADR-065](../backend-architecture/adr/ADR-065-every-workload-is-fenced-by-a-default-deny-networkpolicy.md)).

A carrier that accepts two keys at once has its key rotated with no request
refused ([`docs/secrets.md`](../secrets.md)).

**Shipping polls, and a carrier never calls it.** How often, how many at once
and for how long are the document's `x-caller`, held to the constants Shipping
runs on. A carrier that only calls back needs a connector that keeps the events
it is sent and serves them to the read.

**Whatever serves the protocol is held to it by the conformance suite**,
[`tests/Shipping.Conformance.Tests/`](../../tests/Shipping.Conformance.Tests/README.md)
([ADR-275](../backend-architecture/adr/ADR-275-the-carrier-protocol-is-published-with-its-callers-figures-and-a-conformance-image-2516-amending-adr-129.md)).

## Its keys

Shipping's two, `book:{ShipmentId}` and `cancel:{ShipmentId}`, are repeated
from its table and not from a queue, so stopping the host drains nothing. A
release that changes one is made with `shipping-events`, which records every
cancellation, and `shipping-packing-events`, which records every shipment
(ADR-314), both stopped (ADR-113) and `fulfilment-worker` left
running until no shipment is pending and no cancellation is unanswered; the
endpoints start again once no pod of the old version is left.
