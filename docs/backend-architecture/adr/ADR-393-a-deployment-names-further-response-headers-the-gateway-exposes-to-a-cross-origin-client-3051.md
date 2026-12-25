# ADR-393 — A deployment names further response headers the gateway exposes to a cross-origin client (#3051)

**Decision.** `Gateway.Api` reads an optional list, `Cors:ExposedHeaders`,
where CORS is enabled, and exposes each name in it beside `Retry-After` and
`CorrelationIdExtensions.Header`, which no setting removes
([§4.2](../04-solution-structure.md)). An entry that is not a header name, by
RFC 9110's token characters, or is `*`, stops the host at startup, named by its
index and never by its value; so does a single value where the list belongs. The
gateway's chart trims each entry of `cors.exposedHeaders`, refuses at render what
the host would refuse of the rest, and renders the list
([§15.4](../15-cicd-deployment.md)). In the composite host the key is set under
the gateway's own subtree, `Hosts:gateway`, which
[ADR-226](ADR-226-a-composite-host-may-run-every-host-in-one-process-each-in-a-container-of-its-own.md)
lays over the process's configuration. The list ships empty.
**Why.** [ADR-280](ADR-280-the-gateways-chart-renders-a-deployments-own-routes-clusters-and-route-permissions-2530-amending-adr-269-and-adr-065.md)
lets a deployment route its own service behind the edge, and a browser or a
WebView could send that service any request header and read none of its own in
the answer. The service cannot expose one itself: the CORS middleware writes
`Access-Control-Expose-Headers` as the response starts and replaces what is
there. Merging the service's own value at the edge was declined, since a
response from behind the gateway would then decide the edge's CORS policy.
`*` was not passed through as "every header" because the policy allows
credentials, where a browser takes it for a header of that literal name, so it
would expose nothing while reading as if it exposed all.
**Consequences.** The list is the edge's and not a route's: a name on it is
readable by every listed origin on every route, so a deployment adds one only
where each service that sends it may be read so. The guard holds the shape and
not the sense. A misspelt name starts and exposes nothing, and one a browser
never hands to a script, `Set-Cookie` among them, is accepted and stays
unreadable. The chart keeps a second copy of the character set, since a template
cannot read the host's.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
