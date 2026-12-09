# ADR-275 — The carrier's wire format is a neutral protocol, published with its caller's figures and a conformance image (#2516), amending ADR-129

**Decision.** What `HttpCarrierGateway` speaks is the neutral carrier
protocol, version 1, and `docs/protocols/carrier-v1.yaml` is its document. No
route, body or status moves; the document writes down what the adapter
already sends and reads. Three things a carrier's author had no one document
for are stated there: **what a booking carries**, which is two ids and a postal
address, with no name, no telephone number, no coordinates and nothing of the
parcel; **that Shipping polls**, since it has no route a carrier could call;
and, in the README beside it, **what a carrier needs outside development**: an
`https` address, a key, and a peer the chart's network policy can name.
**The document holds its caller's figures**, under `x-caller` and in its
schemas: the interval between two reads of a booking, the timeouts, the widths
and the page's bound. `CarrierProtocolDocumentTests` compares each with the
constant Shipping runs on, and each route, method and member with the adapter's.
The statuses it compares with a table of its own, since the adapter names none
in a form it can read: `HttpCarrierGatewayTests` asks the adapter those that
have a body and the 404, and `CarrierFaultTests` the 429 and the 503.
**A member the document does not name is ignored**, by both sides. This amends
[ADR-129](ADR-129-a-carrier-booking-carries-its-orders-id-beside-the-shipments-1074.md),
whose consequence had the adapter drop a field for a carrier that refuses one
it does not know: such a carrier now breaks the protocol, and its connector
removes the field.
**`tests/Shipping.Conformance.Tests` is the protocol's suite**, in the form of
[ADR-259](ADR-259-the-neutral-payment-protocols-conformance-suite-is-a-test-project-published-as-an-image.md)
and
[ADR-262](ADR-262-each-redelivery-check-is-excused-by-itself-and-the-conformance-image-carries-the-checks-alone-2426-amending-adr-259.md):
it references nothing of Shipping, runs in the unit stage on Compose's carrier
simulator started in process, has a reference carrier and its flaws as tests of
its own, and is published as the image `shipping-conformance` under a filter of
its own. Its profile names the address that selects each scenario, where the
payment suite's names an amount.
**Why.** A chart has named the carrier since Shipping had one, and an adopter
who runs the images had no contract to write a carrier against but the
adapter's source. The figures belong in that contract: a carrier sizes its rate
limit by the poll interval and its own latency by the timeout, and its author
has no checkout in which to follow a symbol's name, which is all
[the change contract](../../change-locality.md) otherwise lets a document give.
A test that compares the two is what keeps the second copy from being a claim
nobody checks. Ignoring an unnamed member is what lets the booking gain one,
coordinates for instance, without a second version, and only a check that sends
one finds the carrier that would refuse it.
**Consequences.** A constant the document quotes is moved in the document too,
and in the suite's `Figures` where a check uses it, since the image carries no
document; a test fails until each is. The figures are the shipped defaults, so a
deployment that sets `CarrierPacing` polls at another pace than the document
says, which ADR-157 has only a stress run do. The suite holds three rules the
simulator cannot keep, a reference of each booking's own, no events under a
reference never given and a refusal of an unknown key; its profile excuses
them, so in CI only the reference carrier is asked them. No check covers how
long a carrier remembers a key, or TLS: the suite takes an `http` address,
since a connector is tested before it is deployed, and Shipping refuses to
start on one outside development. The two suites copy some eighty lines of
client and reading between them rather than share a project, because a shared
one would put each image under the other's filter. A carrier that can only call
back is fronted by a connector that keeps the events and serves the read.
Whether another repository can pull the image rests on the package's
visibility, which the owner sets once `main` has pushed it.

**Amended by [ADR-290](ADR-290-shipping-reads-an-orders-delivery-details-keeps-them-with-its-address-and-hands-them-to-the-carrier-2580.md).**
A booking's address carries the order's delivery details and coordinates, as
optional members of version 1.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
