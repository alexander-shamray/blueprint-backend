# ADR-269 — A deployment's own route permissions are configuration (#2515)

**Decision.** The gateway registers one permission policy for each entry of
its `RoutePermissions` configuration section, a list of permissions. A policy
is named by the permission it requires and is built with `RequirePermission`,
as the platform's own are ([§10.2](../10-api-gateway.md),
[§11.4](../11-identity-authorization.md)). The shipped file sets no entry.
`GatewayPermissions` stays compiled in, for the routes the image ships. An
entry that is blank, that names a value YARP reserves, or that names a policy
already registered, compared without case, stops the gateway at start. So does
a route naming a policy that neither the code nor the section registers, as it
did before.
**Why.** A deployment could add a route and a cluster to a service of its own
by configuration alone, and could guard it only with `authenticated` or with a
permission of the platform's, because any other name refused the start. The
choice was a new image or a permission that means something else. Registering
whatever a route names was declined, because it would turn a misspelt policy
into one no caller can satisfy and lose the refusal that catches it.
Moving the platform's permissions into the section as well would have a
deployment's first entry replace the platform's first, because configuration
merges a list by index. A map from a policy's name to its permission was not
needed, since a policy here is named by its permission, and a name holding a
colon cannot be a configuration key. The registered-name check is there because
`AddPolicy` replaces silently: an entry `authenticated` would put every route
under that policy behind a permission nobody holds. The reserved one is there
because a policy under such a name never runs, and YARP says so only once a
route names the value, blaming the route and not the entry.
**Consequences.** The section is read once, at start, while YARP reloads the
routes: a reload that names a permission added to a running gateway is refused
and keeps the routes before it, until a restart. Nothing here checks that the
deployment's identity provider can grant a configured permission, and one it
cannot grant is a 403 for every signed-in caller; the shipped realm is compared
only with the shipped configuration. A platform release that adds a permission a
deployment already configured refuses to start until the entry is removed. The
gateway's chart does not render the section, an exception to
[§15.3](../15-cicd-deployment.md)'s rule that a key joins a chart when a host's
code reads it: it renders no route and no cluster either, and an entry without
them guards nothing. A deployment on that chart supplies all three to the
container itself. The route's check does not replace the one the service behind
it owes ([§11.2](../11-identity-authorization.md)).

**Amended by
[ADR-280](ADR-280-the-gateways-chart-renders-a-deployments-own-routes-clusters-and-route-permissions-2530-amending-adr-269-and-adr-065.md)**:
the gateway's chart renders the section, with the routes and clusters it
guards, so the exception to §15.3 above has ended.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
