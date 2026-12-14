# ADR-343 — A fulfilment service outside the platform reads an order's address from Ordering under a realm client of its own, and erases its copy as a responder (#2520), amending ADR-052, ADR-065, ADR-077 and ADR-088

**Decision.** A service outside the platform that plans a delivery when an
order is confirmed takes `OrderConfirmed` on the broker account
[ADR-278](ADR-278-a-service-outside-the-platform-has-an-account-whose-grant-says-what-it-consumes-and-publishes-2522.md)
gives it, and then reads the address by the call Shipping makes,
`DeliveryAddresses.Get` on Ordering's HTTP/2 port. The reply already carries the
coordinates and the other delivery details
([ADR-290](ADR-290-shipping-reads-an-orders-delivery-details-keeps-them-with-its-address-and-hands-them-to-the-carrier-2580.md)),
and the read answers from the order's placement until it is cancelled or its
customer erased, so the call itself does not change. No event carries an address
([ADR-035](ADR-035-an-integration-event-carries-identifiers-not-personal-data.md)).
The caller is a realm client of its own, on `shipping-worker`'s terms:
confidential, service accounts alone, `commerce-api` a default scope, the role
`orders:delivery-address` on its account, and full scope off with that role its
one scope mapping. `deploy/compose/keycloak/outside-address-reader.sh` creates
one. `realm_check.py` finds each such client by the role its scope maps,
whatever its name, and in both realm kinds holds it to those terms but the role
on its account, which it does not read; a client of the platform's own that maps
the role is refused. Ordering's `networkPolicy.ingressFrom` names the caller's
workload. Where
[ADR-052](ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)
gives this permission to Shipping's client alone,
[ADR-065](ADR-065-every-workload-is-fenced-by-a-default-deny-networkpolicy.md)
admits Shipping alone on Ordering's `grpc` port,
[ADR-077](ADR-077-a-workers-token-is-capped-by-its-clients-scope-and-the-realm-gate-reads-the-cap.md)
caps two named workers, and
[ADR-088](ADR-088-the-realm-gate-judges-a-workers-cap-expanded-and-the-audience-scopes-mappers-exactly.md)
judges the mappers of five clients, read: and each outside address reader.
**The copy.** What the service keeps is its own holding, so it is a customer's
responder
([ADR-273](ADR-273-a-responder-outside-the-platform-is-an-account-of-its-own-on-the-grant-one-answer-takes-2518-amending-adr-036.md))
before it makes its first read. It stores the reply's `customer_id` beside the
address, and the `ErasedUnder` and `OccurredAt` of the order's event. On a
request it deletes that customer's addresses, but for an order whose
`ErasedUnder` lists the request
([ADR-099](ADR-099-an-order-carries-the-erasure-requests-its-customer-was-already-under-when-it-was-placed.md)).
After it saves an address it asks its own record of requests whether the
customer is erased, and deletes the address if so
([ADR-097](ADR-097-a-holder-that-writes-from-a-feed-asks-its-own-erasure-rows-after-it-writes.md),
[ADR-139](ADR-139-an-erasure-check-asks-no-request-that-closed-before-its-data-left-the-owner-882.md)).
`NotFound` ends the work and deletes the copy, and a delivery that is over
starts the service's own retention window.
**Why.** A carrier's booking comes after packing, and a stock location and a
route are chosen before it. The address on `OrderConfirmed` would have served
the caller with no second call, and would have put it in every queue and outbox
row, where no erasure reaches. A route at the gateway would have put every
order's address behind a public edge for a caller that runs beside the platform.
Sharing Shipping's client would have made one stolen secret two services' and
its rotation an outage for both. A client named in the gate's own list would
have had each adopter edit a file of the platform's, and an unnamed one went
unjudged until now.
**Consequences.** Each outside reader is one more secret that reads every
order's address. Its cap is exact, so a service that also imports stock holds a
second client for that. The gate does not see a client whose full scope is on
and that maps nothing, or one that maps another role composed of this one: its
account's roles are unread, as a worker's are, so a grant given by hand either
way passes. Nor does anything check that a service
with the client is also named in `Privacy:Responders`, or that it deletes what
it says it deleted; a reader left out of the set keeps an address past an
erasure and no request says so. `delivery_addresses.proto` now has readers this
repository cannot build, so a field is added and never renumbered, removed or
given another meaning, and a change that cannot keep to that is a new package
version beside this one. The port admits a workload in the platform's own
namespace only, and a service that runs elsewhere is not served by this.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
