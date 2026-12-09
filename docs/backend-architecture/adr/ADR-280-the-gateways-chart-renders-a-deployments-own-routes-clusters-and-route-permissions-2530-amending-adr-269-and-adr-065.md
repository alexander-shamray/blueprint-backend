# ADR-280 — The gateway's chart renders a deployment's own routes, clusters and route permissions (#2530), amending ADR-269 and ADR-065

**Decision.** The gateway's chart renders, from its values `routes`, `clusters`
and `routePermissions`, the `ReverseProxy:Routes`, `ReverseProxy:Clusters` and
`RoutePermissions` keys the gateway already reads
([§10.2](../10-api-gateway.md), [§15.4](../15-cicd-deployment.md)). All three
ship empty. An entry adds to the platform's and never changes one: an id the
image's route file holds is refused, as is a cluster id
[ADR-104](ADR-104-an-operator-may-switch-off-notifications-shipping-and-privacy-for-a-bound-and-no-other-service.md)
lets an operator stop, and a route forwards to a cluster of the deployment's
own. Every route states its path, an authorization policy and a rate limiter;
every cluster states its address and the path its health check reads. A key the
chart does not know, a policy nothing registers and a permission another policy
holds fail the render, and so does a value outside the shapes
`templates/own-routes.yaml` holds. The network policy admits each cluster's
destination by `networkPolicy.clusters`, under the cluster's id, on the terms
[ADR-065](ADR-065-every-workload-is-fenced-by-a-default-deny-networkpolicy.md)
sets for a peer the deployment states: peers required, and the port the address
dials unless one is given. This ends the exception
[ADR-269](ADR-269-a-deployments-own-route-permissions-are-configuration-2515.md)
made to [§15.3](../15-cicd-deployment.md).
**Why.** A route of a deployment's own was configuration the image accepted and
the chart could not carry, so a deployment on the chart had to patch the
rendered Deployment, and the fence then refused the destination. Configuration
merges by key and a list by index, so an entry under a platform id would change
that route's policy or methods and leave the rest, which reads as an addition
and is an edit to the platform's edge; that is why the ids are refused. Passing
YARP's whole schema through was declined: a misspelt `Methods` would publish
every method of a path in silence, and the few keys here are the ones every
shipped route is made of, with the methods some name. `networkPolicy.egressTo`
was not reused, because it names a workload of the platform's by its labels, and
a deployment's own service is in a namespace, or behind an address, the platform
does not know.
**Consequences.** The chart holds a copy of the image's route ids, cluster ids,
permissions and limiter names, since a template cannot read the image, and
`deploy/helm/smoke.sh` holds the copy to its owners; a new platform route is an
edit to both. [§10.2](../10-api-gateway.md)'s rules for the shipped file do not
all reach a deployment's entry: it strips whatever leading segments its service
wants gone, and its health check runs on YARP's own interval and timeout. A
platform release that takes an id a deployment uses refuses to render until the
deployment renames its own. Anything else YARP can match or transform waits for
a value of its own. The shapes are looser than the gateway's: a malformed route
template renders, and the new pods refuse to start on it. The chart does not
compare paths: a deployment's route takes the requests it matches more
specifically than the platform's, by its template or, on an equal one, by naming
methods where the platform's names none; where neither is more specific and
their methods overlap, the match is ambiguous and the request fails. The gateway
forwards the caller's token to whatever address a cluster names, and the chart
accepts plain HTTP there as the platform's own hops use it, so a destination
outside the cluster has to be given as `https://`. A route of the deployment's
own cannot be switched off by `routeSwitch.off`, since the gateway decides that
by the cluster's id.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
