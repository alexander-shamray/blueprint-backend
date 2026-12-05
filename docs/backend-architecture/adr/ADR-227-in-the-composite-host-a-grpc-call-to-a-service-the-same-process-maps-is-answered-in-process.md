# ADR-227 — In the composite host a gRPC call to a service the same process maps is answered in process, by that service's own class

**Decision.** The composite host
([ADR-226](ADR-226-a-composite-host-may-run-every-host-in-one-process-each-in-a-container-of-its-own.md))
adds one client interceptor to every gRPC client of every host it runs. When
a call names a method that a host in the same process maps, the interceptor
answers it there and the call never reaches a channel: it opens a scope in the
owning host's container, resolves the service class that host mapped, runs the
server interceptors that host registered, and invokes the method with a copy
of the caller's request, made through each side's own marshaller, and a call
context that carries the caller's cancellation and deadline. A call to a
method no host in the process maps, a streaming call, and every call while
`Composite:InProcessGrpc` is false go over the wire as before. Which methods
are mapped is read from each host's own endpoints once they are built, so
there is no table of hops, no
adapter a hop and no port: a service a host maps is reachable in process the
moment it is mapped, and the default form changes by one line, the
registration that says a client carries its caller. What the caller sees is
what the wire would have shown it: the reply, an
`RpcException` the service threw with its status, and any other exception as
the status gRPC gives an unhandled one. What the wire carried as a credential
is carried as a value. A call is anonymous in the owner's scope unless its
client is registered as carrying the caller
([ADR-117](ADR-117-a-devices-push-token-is-a-contact-notifications-owns-registered-through-the-bff-and-erased-with-its-subject-474.md)),
and then the owner's `ICurrentUser`, and the `HttpContext` its call context
answers with, hold the principal the calling host has already authenticated
and nothing the request supplied. The client-credentials grant
([§11.5](../11-identity-authorization.md#115-service-to-service-authentication))
has no in-process form: no token is fetched, and the grant is the composition
— the hosts the deployer chose to run together.
[ADR-017](ADR-017-one-synchronous-hop.md) still counts the call as the
request's one hop. Messaging is not touched: an event still leaves through
the outbox and arrives through the bus.
**Why.** In one process a hop's cost is all overhead: a token fetched or
forwarded, an HTTP/2 round trip on loopback and a
retry pipeline guarding against a partition that cannot happen, to reach a
dispatcher a few frames away. The first draft of this record put a port in
front of every hop and an in-process adapter behind it, and was replaced
before any of it was built. It rewrote the BFF's endpoints and its tools for
a form most deployments never run, it gave every hop two adapters to hold
equal, and it made the in-process path something a new hop had to remember —
the newest surface, covered by nothing until somebody wrote its adapter.
Answering at the client's interceptor has none of those costs: the service
class, its mapping and its validation are the ones the wire reaches, so there
is one implementation of each hop and not two, and a hop added tomorrow is in
both forms without knowing either exists. Keeping the wire and swapping the
socket for a pipe was declined because it keeps the token and the HTTP/2
framing and removes only the part that was already cheap.
**Consequences.** Nothing between the client and the service class runs on
the in-process path. The client's handlers do not: no resilience pipeline, so
[§9.7](../09-messaging.md#97-synchronous-calls)'s attempt timeout, retry and
breaker bound nothing, the caller's cancellation and the call's deadline are
the only limits, and a slow query in the owner holds the caller's request.
The server's middleware does not: `[Authorize]` on a service class, the
token's audience and expiry, `RetrySafe` and the request timeout are not
evaluated, so a policy that guards a gRPC service guards it on the wire only
and the composition root is part of the authorisation model — a reviewer has
to know that, and a deployment that needs the policy enforced between two
hosts does not run them in one process. A client that forwards the caller's
token and is not registered as carrying the caller reaches the owner
anonymous and fails there, loudly, which is the safe way round. The request
and the reply are still encoded and decoded once each way, in memory: a
caller compiles its own copy of the contract, so its message type is not the
owner's and nothing can be handed over by reference. The owner's work runs in
an execution context of its own, so the caller's correlation identifier and
log scope do not reach it and only the current activity does. An owner that
has not started, or is stopping, answers `Unavailable`, and two hosts mapping
one method stop the composite host at start-up. No
client or server span marks the hop, so a trace shows the owner's work inside
the caller's request. The owner's work runs on the caller's request and
against the owner's connection pool, so load the network used to shed arrives
undiminished. ADR-017's arithmetic about multiplied availability does not
apply in one process; the rule is kept because a hop that was free to add
here is a chain the day the hosts are separated again. The gain is small
where it is measured in calls: the platform integrates through events, and
this record shortens only the hops §9.7 lists.

**Amended by
[ADR-231](ADR-231-a-grpc-call-answered-in-process-carries-the-wires-token-and-its-owner-authenticates-and-authorises-it-amending-adr-227.md)**:
an in-process call carries the wire's token and its owner authenticates and
authorises it, so the anonymous default, the caller handed across by
registration and the absence of a client-credentials form no longer hold.
This record is otherwise unchanged.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
