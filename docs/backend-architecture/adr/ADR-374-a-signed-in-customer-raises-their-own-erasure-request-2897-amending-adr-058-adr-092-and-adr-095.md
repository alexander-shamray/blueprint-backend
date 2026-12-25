# ADR-374 — A signed-in customer raises their own erasure request (#2897), amending ADR-058, ADR-092 and ADR-095

**Decision.** `POST /v1/privacy/erasure-requests/mine` raises an erasure
request about whoever calls it. It asks for a signed-in caller and no
permission, binds no body and no parameter, and takes the subject from the
token through `ICurrentUser`. Its command carries no subject either, so it is a
second command beside the staff one, as [§11.4](../11-identity-authorization.md)'s
subject rule asks. Both open a request through the same code, so the holders,
the service level and the broadcast are
[ADR-092](ADR-092-privacy-is-a-seventh-service-and-its-responder-set-is-fixed-when-a-request-is-raised.md)'s,
and a subject with a request open gets that one back, whoever raised it.
The request is always about a customer: nothing in a token says its holder is a
worker, and a worker's request stays a staff act
([ADR-276](ADR-276-an-erasure-request-names-a-subject-kind-and-a-workers-holder-may-keep-records-past-it-2512-amending-adr-092.md)).
The gateway forwards that path and method as the route `privacy-own`, under
`authenticated`. Everything else under `/v1/privacy` still asks for
`privacy:erase`, the read of a request included.
**Why.** A customer does not hold `privacy:erase`, which is staff's
([Appendix E.6.5](../appendix-e-reference-domain.md#e65-permissions-and-policies)),
so a client that offers "delete my account" had to keep a staff credential in a
service of its own and pass the subject on. That credential erases anybody, and
the subject it is handed is a parameter somebody can get wrong. A subject that
only the token can name leaves nothing to check and nothing to forge.
Granting `privacy:erase` to customers was refused for the same reason: it opens
the route that names a subject. A `/mine` that also took a kind was refused,
since a customer's client has no use for it.
**Consequences.** Whoever holds a customer's token can erase that customer, and
nothing undoes it. The platform asks for no second confirmation and no recent
sign-in; the client that offers the button is where a person is asked whether
they mean it. Nobody looks at the request before the holders act, so an order
with no carrier booked yet loses its address and ships to nobody, where a
privacy officer could have waited. The answer is the request's id, which the
customer can quote but not read, so a client that wants to show progress needs a
route that does not exist yet. The account at the identity provider is not a
holder's and stays: the customer can sign in and order again. Once a request
has closed, asking again opens a new one, so
[ADR-058](ADR-058-a-write-endpoint-is-keyed-or-declares-why-a-repeat-is-harmless.md)'s
limit on `Convergent` is met by a customer and not only by an operator: a
repeat that arrives after the close erases what they did in between. It is
accepted, because a key would need a body, and a client that repeats a lost
answer does so before its customer has ordered again. The kept row of
[ADR-095](ADR-095-a-closed-erasure-request-is-kept-as-the-evidence-and-has-no-retention-window.md)
is no longer one per person erased by staff: one customer may leave several,
at a rate the gateway's limiter bounds, and the table still has no window. An
operator who switches
Privacy off
([ADR-104](ADR-104-an-operator-may-switch-off-notifications-shipping-and-privacy-for-a-bound-and-no-other-service.md))
now names two routes in the gateway's `routeSwitch.off`,
`privacy-erase` and `privacy-own`.

**Amended by [ADR-389](ADR-389-a-customer-who-asks-again-soon-after-their-erasure-request-closed-gets-that-request-back-3023-amending-adr-374.md)**:
a customer who asks again soon after a close gets the closed request back, and
what that leaves unerased is ADR-389's to say.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
