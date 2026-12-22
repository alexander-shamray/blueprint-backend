# ADR-065 — Every workload is fenced by a default-deny NetworkPolicy

**Decision.** The library chart renders one `NetworkPolicy` per release, and
every deployable chart includes it. It selects that release's own pods — the
workload's name and its track, as the Deployment's selector does — and denies
both directions but for the edges below. The canary release renders its own
copy with the same rules, so a canary is judged inside the fence the stable
track runs in
([ADR-022](ADR-022-the-canary-is-a-second-release-weighted-by-replicas.md)).

| Workload | Admits | Reaches |
|---|---|---|
| `gateway` | The ingress controller, on `http` | Every upstream its route file names ([§10.2](../10-api-gateway.md)), on `http` |
| `catalog-api` | The gateway on `http`; `web-bff` on `grpc` | Its stores |
| `ordering-api` | The gateway on `http`; `shipping` on `grpc` ([ADR-052](ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)) | Its stores |
| `inventory-api`, `payments-api` | The gateway on `http` | Their stores; Payments its provider |
| `web-bff` | The gateway on `http` | `catalog-api` on `grpc` ([§9.7](../09-messaging.md)); its stores |
| `shipping` | Nothing | `ordering-api` on `grpc`; its stores; the carrier |
| `notifications` | Nothing | Its stores; the identity provider's admin API; the mail relay |

Every workload also reaches DNS, the OTLP endpoint it exports to
([§13.2](../13-observability.md)), and the identity provider, because every
host validates tokens against it ([§11.2](../11-identity-authorization.md)) and
not only the ones holding a grant. "Its stores" is whichever of a database,
the two Redis instances and the broker its values enable, and nothing else.
No ingress is opened for metrics: they are pushed over OTLP, and nothing scrapes
a pod. The kubelet's probes come from the node, which a policy never blocks.

**The selector scheme.** A peer inside the namespace is named by the
`app.kubernetes.io/name` its callers already dial as a literal, with
`app.kubernetes.io/part-of: commerce`, so it matches both of that workload's
tracks; a port is named, not numbered. Everything outside the namespace is a
list of NetworkPolicy peers the deployment states in values — an `ipBlock`, or
a namespace and pod selector for something in the cluster — and a capability
that is on with no peer stated fails the render, as does a peer of every
address, because a rule with no peer admits everyone on its port. A port is
matched at the destination pod, after a Service has translated it, so a peer's
port is its pod port. It is stated for a database, Redis and the broker, whose
addresses live in Secrets; any other peer's is read from the address the host
is already given — the authority, the OTLP endpoint, the carrier's and the
provider's base URLs, `mail.port` — unless the peer states one, which wins. A
peer behind a Service that maps its port states it; the identity provider's
covers its admin API too.
**Why.** [§11.2](../11-identity-authorization.md) says to assume the network is
hostile, and that held at each listener and nowhere between them: any pod could
reach any other, and egress was whatever the cluster allowed, while two workers
now talk to the internet and three hosts hold a client credential. A policy
written as values could be argued either way — per-pod rules by IP, a single
namespace-wide allow list, a service mesh — so the shape is recorded: names
because a workload's name is already the contract its callers dial, both ends
of every edge because a policy is enforced at each, and peers required because
a plausible default is a security decision taken for a cluster nobody has
seen, as `ingress.trustedNetworks` already argues. DNS and the OTLP endpoint
are the two peers with defaults — the cluster's DNS pods and an
`observability` namespace — because each names one place and so fails closed:
in a cluster without it the rule admits nothing, and the cost is a lookup or a
trace lost, never a wider fence.
**Consequences.** A policy is enforced only where the cluster's network plugin
enforces one; elsewhere it renders, installs and changes nothing, and nothing
here can tell which. Every deployment states its peers before this chart
installs. Egress to a hostname is not expressible in the core API, so the
carrier, the relay, the payment provider and an identity provider outside the
cluster are named by the address ranges they publish, and a provider whose
addresses move breaks the call until the values follow; a plugin's own
hostname policy is the fallback, layered by the deployment and not rendered
here. A new edge is two value edits, one at each end, or the call is refused
where it is enforced. The migration Job's pods carry labels of their own, so
they are outside this fence and owed one.

> **The migration Job's fence is
> [ADR-069](ADR-069-the-migration-job-is-fenced-by-a-hook-policy-of-its-own.md)'s**:
> a second policy, a hook rendered with the Job.

**Amended by
[ADR-080](ADR-080-a-networkpolicy-peer-is-refused-wider-than-a-8-or-with-selectors-that-name-nothing.md)**,
which holds "a peer of every address" by a /8 prefix floor and a refusal of
selectors that name nothing, rather than by the two literals the chart
compared with.

**Amended by
[ADR-117](ADR-117-a-devices-push-token-is-a-contact-notifications-owns-registered-through-the-bff-and-erased-with-its-subject-474.md)**,
which adds an edge to the table: the Notifications workload that serves its
registration method admits `web-bff` on `grpc`, and `web-bff` reaches it there.

**Amended by
[ADR-118](ADR-118-notifications-gains-an-api-host-for-device-registration-and-preferences-and-the-push-adapters-stay-in-the-worker-474.md)**,
which names the workload ADR-117's edge was left waiting for:
`notifications-api` admits `web-bff` on `grpc` and reaches its stores, and
`web-bff` reaches `notifications-api` on `grpc`. `notifications` still admits
nothing.

**Amended by [ADR-124](ADR-124-the-notifications-worker-reaches-each-push-provider-an-app-names-on-the-port-its-address-dials-474.md)**,
which adds the push providers to the worker's row: `notifications` reaches each
one whose platform the deployment's apps name, by `networkPolicy.push`, on the
port its address dials.

**Amended by [ADR-153](ADR-153-the-deployed-bff-runs-the-assistant-on-a-single-replica-release-behind-its-own-gateway-route-1451-amending-adr-151-and-adr-065.md)**,
which adds a workload to the table: the single-replica `web-bff-assistant`
release admits the gateway and reaches `catalog-api` on `grpc`, its stores and
the assistant's provider, and `catalog-api` admits it.

**Amended by [ADR-154](ADR-154-the-assistant-reads-whether-a-product-is-in-stock-through-an-inventory-grpc-hop-1452.md)**,
which adds an edge to the table: `web-bff` reaches `inventory-api` on `grpc`
for the assistant's stock read, and `inventory-api` admits it on that port as
well as the gateway on `http`. ADR-153's `web-bff-assistant` takes the same
edge, as ADR-154's consequences owe it. This record is otherwise unchanged.

**Amended by [ADR-223](ADR-223-the-assistants-release-runs-under-assistantonly-holding-no-broker-account-and-no-store-pair-2166-item-14.md)**,
which narrows ADR-153's row: `web-bff-assistant`'s stores are its database
alone, since it registers no bus and so has no egress to the broker. This
record is otherwise unchanged.

**Amended by [ADR-280](ADR-280-the-gateways-chart-renders-a-deployments-own-routes-clusters-and-route-permissions-2530-amending-adr-269-and-adr-065.md)**,
which adds to the gateway's row: it also reaches the destination of each
cluster a deployment adds, by the peers `networkPolicy.clusters` states for it.

**Amended by [ADR-285](ADR-285-an-sms-provider-is-a-chart-value-and-a-conformance-image-holds-the-connector-2505.md)**,
which adds the SMS provider to the worker's row: `notifications` reaches it by
`networkPolicy.sms` while `sms.baseUrl` names one, on the port its address
dials unless one is stated.

**Amended by
[ADR-297](ADR-297-the-second-sms-provider-is-a-chart-value-under-adr-126s-hold-2505-amending-adr-053-adr-065-adr-126-and-adr-296.md)**,
which adds the second SMS provider to the worker's row: `notifications` reaches
it by `networkPolicy.smsFallback` while `sms.fallback.baseUrl` names one, on
the port its address dials unless one is stated.

**Amended by
[ADR-344](ADR-344-a-fulfilment-service-outside-the-platform-reads-an-orders-address-under-a-client-of-its-own-and-erases-its-copy-2520.md)**,
which adds an edge where a deployment has an outside address reader:
`ordering-api` admits that service's workload on `grpc` too, named in
`networkPolicy.ingressFrom`. The chart ships without one.

**Amended by
[ADR-348](ADR-348-the-pricing-service-is-a-chart-value-the-rollout-holds-empty-until-both-tracks-ask-it-2493.md)**,
which adds an edge where a deployment has a pricing service: `ordering-api`
reaches it by `networkPolicy.pricing` while `pricing.service.baseUrl` names one,
on the port its address dials unless one is stated.

**Amended by
[ADR-365](ADR-365-the-assistant-reads-what-its-customer-buys-regularly-from-ordering-under-the-token-that-started-the-turn-2510.md)**,
which adds an edge to the table: `web-bff-assistant` reaches `ordering-api` on
`grpc` for the assistant's read of what its customer buys regularly, and
`ordering-api` admits it there. The main `web-bff` release takes no such edge.

---

[Appendix A](../appendix-a-adrs.md) · [Index](../README.md)
