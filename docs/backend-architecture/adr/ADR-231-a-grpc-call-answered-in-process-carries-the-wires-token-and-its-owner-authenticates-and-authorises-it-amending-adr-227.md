# ADR-231 — A gRPC call answered in process carries the wire's token, and its owner authenticates and authorises it, amending ADR-227

**Decision.** A call the composite host answers in process
([ADR-227](ADR-227-in-the-composite-host-a-grpc-call-to-a-service-the-same-process-maps-is-answered-in-process.md))
is authenticated and authorised by its owner as the same call is over the
wire, with the token the wire would have carried. The interceptor sends the
call through those handlers of its client that are marked
`OutboundCredential` and through no other:
[§11.5](../11-identity-authorization.md#115-service-to-service-authentication)'s
`ClientCredentialsHandler`, which asks the host's cached token source, and
[ADR-117](ADR-117-a-devices-push-token-is-a-contact-notifications-owns-registered-through-the-bff-and-erased-with-its-subject-474.md)'s
`CallerTokenHandler`, which copies its caller's token. The last handler of
that chain is the owner and not a connection. The owner's request carries
the `Authorization` header those handlers set, and before the owner's
interceptors and its service class run, the owning host's own authentication
and authorisation middleware run against that request and the endpoint the
host mapped: its configured scheme validates the token, and `[Authorize]`,
a policy and `[AllowAnonymous]` are evaluated by the owner's own policy
provider and handlers. A challenge and a forbid end the call with the
statuses the wire's client gives those two answers, `Unauthenticated` and
`PermissionDenied`; a credential handler that throws ends it as the wire's
client ends a call that never started; and a refusal reaches §11.5's handler
in the form it reads, so a token the owner refused is evicted by the code
that evicts it on the wire. The owner's `ICurrentUser`, and the
`HttpContext` its call context answers with, hold the principal the owner's
scheme made of that token and nothing its caller held. Three positions of
ADR-227 are replaced: that a call is anonymous unless its client is
registered as carrying its caller, that the caller's principal is handed
across, and that the client-credentials grant has no in-process form. The
registration that said a client carries its caller is removed, because what
a client sends is read from the handlers it already has. ADR-227's other
positions stand: the resilience pipeline, HTTP/2, the request timeout and
`RetrySafe` are not on the in-process path.
**Why.** ADR-227 made the composition root part of the authorisation model.
A policy on a gRPC service guarded it on the wire only, so the permission
[ADR-052](ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)
gives one service account was held, in the composite form, by every host in
the process, and a guard enforced in one deployment form and not in the
other is one a reviewer has to remember — in the form a small deployment
runs in production. Handing the caller's principal across also made the
calling host's authentication the owner's: a principal the caller built, or
a claim its scheme mapped differently, was believed without being checked,
against
[§11.2](../11-identity-authorization.md#112-token-flow)'s rule that every
host validates for itself. Running the client's own handlers, and not a
second reading of where a token comes from, keeps one implementation of the
grant and of the forwarding, so a handler changed tomorrow changes both
forms. Running the owner's own middleware, and not a reading of its
attributes, does the same for its scheme, its policies and
[ADR-040](ADR-040-no-host-accepts-a-token-with-more-life-left-than-the-revocation-bound.md)'s
bound. A cache of validated principals by token was considered and
declined: it would answer for the owner's scheme without running it — its
events, its clock, a signing key rotated out — and it would share one
mutable principal between requests, to save a signature check.
**Consequences.** A hop in the composite host depends on the identity
provider again. A host with no cached token fetches one before its first
call, a token endpoint that is down fails a hop ADR-227 would have served,
and the owner needs the provider's signing keys as it does on the wire.
Every call pays for a signature check and a policy evaluation in the owner
and for the credential handlers in the caller, on a path ADR-227 took to be
all saving; the token itself is still fetched once a lifetime, by §11.5's
cache. A deployment that ran hosts together and relied on the calls between
them being admitted without a grant now needs each calling host's service
account to hold what the owner's policy asks, as the default form always
did. What still does not run is everything else between the client and the
service class. No other handler of the client runs, so §9.7's pipeline
bounds nothing and the correlation identifier does not cross; no other
middleware of the owner runs, so the request timeout, `RetrySafe` and
anything a host puts in its pipeline beside authentication and
authorisation are not evaluated. The two middlewares are built by the
composite host over the owner's services, on the rule a `WebApplication`
follows — each runs where its services are registered — so a host that
authenticates in a middleware of its own is not reproduced, and a method
that carries authorisation metadata in a host that registers no
authorisation is refused. A scheme that reads more of a request than its
headers, a client certificate among them, has nothing to read. Only a
handler marked `OutboundCredential` runs, so a credential handler written
tomorrow and not marked sends no token in process and is refused there,
loudly, which is the safe way round. The credential handlers are built once
a client and kept for as long as its channel, where the client factory
rebuilds its own on a timer. A refusal carries the wire's status and its
detail and not the response headers the wire's client adds to a failed
call's trailers. And a suite that runs the composite host can no longer
leave the token out: `Platform.Composite.Tests` signs its own with a key
made a run and hands each host's JWT scheme that key in place of a
discovery document.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
