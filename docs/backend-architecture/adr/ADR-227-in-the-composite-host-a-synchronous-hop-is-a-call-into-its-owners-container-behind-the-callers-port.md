# ADR-227 — In the composite host a synchronous hop is a call into its owner's container, behind the caller's port

**Decision.** Every synchronous hop between two hosts
([§9.7](../09-messaging.md#97-synchronous-calls)) is consumed through a port
its caller owns, in the caller's own types, as `IDeliveryAddressSource`
already is for Shipping; no endpoint, tool or worker takes a generated gRPC
client. The gRPC adapter behind that port is the default and is unchanged:
its address, its resilience pipeline and its credential are what §9.7 and
[§11.5](../11-identity-authorization.md#115-service-to-service-authentication)
say. The composite host
([ADR-226](ADR-226-a-composite-host-may-run-every-host-in-one-process-each-in-a-container-of-its-own.md))
registers a second adapter in its place, for a hop whose owner runs in the
same process and for no other. That adapter opens a scope in the owner's
container and sends, through the owner's `IDispatcher`, the query or command
the owner's gRPC service class sends; the mapping between the wire's message
and that request lives in one member both callers use, so the two paths cannot
answer differently. It lives in the composite host's project, the only one
that references both sides, so no service gains a reference to another. What
the wire carried as a credential the adapter carries as a value: under the
client-credentials grant the composition is the grant — the adapter is handed
to the caller §11.5 names and to nobody else — and under
[ADR-117](ADR-117-a-devices-push-token-is-a-contact-notifications-owns-registered-through-the-bff-and-erased-with-its-subject-474.md)
the owner's scope is given an `ICurrentUser` built from the principal the BFF
has already authenticated, so the subject is still the buyer's and never a
value the request supplied. Each outcome the gRPC adapter can return, the
in-process one returns for the same cause: a `ValidationException` is the
caller's error, an absent value is the port's absent, and a fault of the
owner's store is the port's unavailable, with
[ADR-052](ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)'s
table read as before. [ADR-017](ADR-017-one-synchronous-hop.md) still counts
the call as the request's one hop. Messaging is not touched: an event still
leaves through the outbox and arrives through the bus.
**Why.** In one process a hop's cost is all overhead: a token fetched or
forwarded, a message serialised twice, an HTTP/2 round trip on loopback and a
retry pipeline guarding against a partition that cannot happen, to reach a
dispatcher a few frames away. Keeping the wire and swapping the socket for a
pipe was the smaller change and was declined, because it keeps the
serialisation and the token and removes only the part that was already cheap.
Calling the owner's handler directly, without its dispatcher, was declined
because the pipeline is where validation, the transaction and idempotency
live. The port is what makes the swap a registration: a caller that names
`PricingClient` can only be given gRPC.
**Consequences.** The default form pays for the option in code, though not at
run time: the BFF's endpoints and `CustomerReadTools` are rewritten to ports
whether or not anyone ever runs the composite host, and each hop now has two
adapters that must be held equal. That is one suite a hop, written against the
port and run over both adapters; without it the in-process path is the newest
surface no gate looks at. `[Authorize]` on the service class, the token's
audience and expiry, and `RetrySafe` are not evaluated on the in-process path,
so a policy added to a gRPC service is silently absent there unless the shared
member carries it — the composition root is now part of the authorisation
model, and a reviewer has to know that. The hop's budget in §9.7 no longer
bounds the call: there is no attempt timeout, no retry and no breaker, the
caller's cancellation token is the only limit, and a slow query in the owner
holds the caller's request for as long as its own request timeout allows. The
owner's work runs on the caller's request and against the owner's connection
pool, so load the network used to shed arrives undiminished. ADR-017's
arithmetic about multiplied availability does not apply in one process; the
rule is kept because a hop that was free to add here is a chain the day the
hosts are separated again. The gain is small where it is measured in calls:
the platform integrates through events, and this record shortens only the
hops §9.7 lists.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
