# 10. API Gateway

## 10.1 Responsibilities

The gateway is the single entry point for external clients. It handles what is
genuinely cross-cutting at the edge, and nothing else.

**It does:** routing · JWT signature and claims validation · rate limiting ·
CORS · request/response logging with correlation IDs · response compression ·
request size limits.

> **All seven are configured, and the last two each rest on a decision rather
> than a default.** Both are statements in
> `src/Gateway/Gateway.Api/Program.cs`. A size limit needs a **number**, and
> Kestrel's 30 MB is a framework default rather than anything this platform
> chose; compression needs the **HTTPS** question answered, and
> [ADR-020](adr/ADR-020-the-edge-compresses-over-tls-and-says-so.md) answers it.
>
> **The number is one mebibyte**, in `GatewayLimits.MaxRequestBodyBytes`, and
> it is a constant rather than configuration for §15.4's reason — it does not
> vary between environments. Every request this platform accepts but one is a
> JSON command, and the largest one it can construct is an order at
> `OrderLimits.MaxLines`, which is tens of kilobytes
> ([§6.4](06-cqrs.md)). A mebibyte is two orders of magnitude above that
> and two below what an upload endpoint would want, which is the shape of a
> limit chosen for a platform that has none. The one is a frame of the
> assistant's fridge scan, a picture `PhotoScanEndpoints.MaxFrameBytes` keeps
> under this ceiling rather than the ceiling being raised for it
> ([ADR-369](adr/ADR-369-a-customer-scans-their-fridge-frame-by-frame-and-no-photo-is-stored-or-enters-a-conversation-2511.md)).
>
> **It is enforced where the body is read, which is inside the forwarder.**
> Neither authentication nor authorization touches the body, so an oversized
> request that fails either is answered 401 or 403 and its size is never
> considered — the cheaper refusal, and the right way round, but it means the
> ceiling only ever applies to requests the gateway was going to proxy anyway.
>
> **And it bounds bytes read, not memory.** Kestrel and YARP stream the body
> with backpressure, so an oversized request is never resident at the edge;
> what the number caps is the bandwidth and forwarding work a single caller can
> spend. Capacity planning that reads it as a per-request allocation — and
> multiplies by concurrency — is planning against a figure the gateway does not
> have. A 413 arrives in §10.5's shape with no handler written for it, for
> the reason that section's 413 row gives — unlike the 400 and 409 rows, which
> each needed one.
>
> **The limit is the edge's, and it covers every service.** One reached
> directly inside the cluster still carries Kestrel's own default, unless a
> route of its own sets a lower one, because
> §4.2 gives the gateway no way to impose anything on a host it merely
> forwards to. That is a statement about the trust boundary rather than a gap:
> everything outside arrives here first.

**Its JWT validation checks the token, never the session.** The gateway
composes [§11.3](11-identity-authorization.md)'s `AddJwtAuthentication` as
every host does, which reads signature, issuer, audience and lifetime and
asks Keycloak nothing about the token or its session: Keycloak serves the
signing keys and is never asked whether a session still stands. A session
revoked at Keycloak is therefore not refused here before its access token
expires: a request carrying that token keeps succeeding for up to
`AuthenticationExtensions.RevocationBound`, and is refused with the 401 an
unrevoked token would meet, once §11.3's `ClockSkew` has passed beyond the
token's expiry
([ADR-033](adr/ADR-033-revocation-is-bounded-by-the-token-lifetime-and-no-denylist-exists.md)).
When the client itself observes the revocation, at its next token request,
is [§11.1](11-identity-authorization.md)'s.
A client suite that has to meet that 401 sooner shortens the token, as
[§14.1](14-local-development.md)'s override does.

**It is not the outermost edge.** TLS terminates at the cloud load balancer or
Kubernetes Ingress, which then forwards plain HTTP inside the cluster. That
matters beyond TLS: everything the gateway does per-client — rate limiting
above all — reads `RemoteIpAddress`, which is the *ingress* address until
`UseForwardedHeaders` runs ([§4.2](04-solution-structure.md)). A gateway that assumes it is the edge
rate-limits the whole world as one client.

**The scheme travels the same way, and one middleware reads it after the
fact.** `X-Forwarded-Proto` makes `Request.IsHttps` true on a connection that
carried no TLS, and response compression takes its decision at the first
*write* rather than where its `Use` call sits — so it reads the rewritten
scheme although it is registered above the middleware that rewrote it
([ADR-020](adr/ADR-020-the-edge-compresses-over-tls-and-says-so.md)).
Reasoning about what a response-side middleware "sees" from its position in
the pipeline is reasoning about the wrong moment.

**It does not:** contain business logic · aggregate responses from several
services · transform payloads · access any database · know about domain
concepts.

> **Trap — the gateway that became a service.** Response aggregation is the
> gateway's most tempting feature and the start of its decline. Aggregation
> requires knowing what the pieces mean, which is business logic, which means
> the gateway now redeploys with every service change and becomes a shared
> bottleneck owned by nobody. Put aggregation in a **BFF** — a separate,
> team-owned service behind the gateway, one per client type.

```mermaid
graph LR
    Web[Web app] --> GW[Gateway<br/>YARP]
    Mob[Mobile app] --> GW
    Ext[Partner API] --> GW

    GW --> BFFW[Web BFF]
    GW --> BFFM[Mobile BFF]
    GW --> SA[Service A]
    GW --> SB[Service B]

    BFFW --> SA
    BFFW --> SB
    BFFM --> SA
    BFFM --> SB
```

The shape of the pattern, not this platform's topology: a second BFF per client
type is what the pattern looks like at scale, and the fan-out to two services is
what [§9.7](09-messaging.md) permits. What is actually built here is one
`Web.Bff` calling two services, one per request, and a third for the request
that opens a fridge scan where a deployment turns that on
([§2.2](02-architecture-at-a-glance.md), §9.7; in the reference domain
[E.1](appendix-e-reference-domain.md#e1-2-and-3-the-service-roster-and-the-context-map)
is the roster and
[E.6.1](appendix-e-reference-domain.md#e61-the-gateway-routes) names the
calls) — the diagram is the ceiling, not the inventory. Its `Mobile BFF` box is
not a plan either: one BFF serves the web and the native shell until a
measurement says otherwise
([ADR-453](adr/ADR-453-one-bff-serves-the-web-and-the-native-shell-until-a-measured-payload-says-otherwise-3326.md)).

**Aggregation is shaped for the screen, and the screen's question is the whole
of the request.** A BFF that computes a figure the client cannot render has
aggregated nothing: it has moved the arithmetic one hop and left the client to
redo it. So a BFF request carries what the screen has rather than the subset a
resource would need: the checkout quote takes the basket's quantities, not a
set of products
([ADR-045](adr/ADR-045-the-checkout-quote-takes-quantities.md)), and returns
the order's authorisation amount beside its total, so the client says "up to"
without knowing a tolerance
([ADR-316](adr/ADR-316-the-bffs-quote-returns-the-authorisation-amount-and-a-product-may-be-published-with-a-quantity-tolerance-2487.md)).
Both lack the tax where a deployment's prices exclude it
([ADR-337](adr/ADR-337-an-order-line-keeps-the-tax-it-bears-at-a-rate-from-the-deployments-own-table-2492.md)),
and every charge beside the goods. The service that places the order quotes both
itself, and this quote stays beside its own for a release of overlap
([ADR-345](adr/ADR-345-ordering-quotes-an-order-with-the-code-that-places-it-and-refuses-one-that-costs-more-than-its-quote-2493.md)).

## 10.2 YARP configuration

The route file is the `ReverseProxy` section of
`src/Gateway/Gateway.Api/appsettings.json`. Four of its routes carry the
rules below; `catalog-write` and `catalog-own` are described after them,
`ordering-cart` has `ordering`'s shape, `ordering-visitor-cart`,
`ordering-visitor-cart-open` and `ordering-visitor-cart-terms` are public, as
described below, and so is `ordering-shared-cart`, one path and method; `privacy-erase`,
`exchange-admin` and `ordering-packing` have `inventory-admin`'s,
`payments-admin` has it for `GET` alone, so that the one write under its path
the edge forwards is `payments-refund`'s single path and method
([ADR-241](adr/ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md),
[ADR-258](adr/ADR-258-a-refund-has-its-own-identity-and-lifecycle-and-refundpayment-asks-for-one.md)),
and `payments-action`, `payments-channels`, `privacy-own` and `receipts` are
each one path and method under `authenticated`:

```json
"Routes": {
  "catalog-public": {
    "ClusterId": "catalog",
    "Match": { "Path": "/api/v1/catalog/{**catch-all}", "Methods": [ "GET" ] },
    "AuthorizationPolicy": "anonymous",
    "RateLimiterPolicy": "anonymous",
    "Transforms": [
      { "PathRemovePrefix": "/api" },
      { "RequestHeader": "X-Forwarded-Prefix", "Set": "/api" }
    ]
  },
  "ordering": {
    "ClusterId": "ordering",
    "Match": { "Path": "/api/v1/orders/{**catch-all}" },
    "AuthorizationPolicy": "authenticated",
    "RateLimiterPolicy": "authenticated",
    "Transforms": [ { "PathRemovePrefix": "/api" } ]
  },
  "inventory-admin": {
    "ClusterId": "inventory",
    "Match": { "Path": "/api/v1/inventory/{**catch-all}" },
    "AuthorizationPolicy": "inventory:admin",
    "RateLimiterPolicy": "authenticated",
    "Transforms": [ { "PathRemovePrefix": "/api" } ]
  },
  "web-bff": {
    "ClusterId": "web-bff",
    "Match": { "Path": "/bff/v1/{**catch-all}" },
    "AuthorizationPolicy": "authenticated",
    "RateLimiterPolicy": "authenticated",
    "Transforms": [ { "PathRemovePrefix": "/bff" } ]
  }
},
```

The two `"authenticated"` values on the `ordering` route are **not** the same
policy. `AuthorizationPolicy` resolves through `IAuthorizationPolicyProvider`
and `RateLimiterPolicy` through the rate limiter's own registry (§10.3); they
share a name here because both mean "a signed-in caller", and each has to be
registered separately.

**Both must be registered somewhere in the gateway's own container**, and both
are checked when YARP loads this configuration — `AuthorizationPolicy` through
`IAuthorizationPolicyProvider`, `RateLimiterPolicy` through the limiter's
options. `authenticated` comes from `AddCommonWebDefaults`
([§13.2](13-observability.md)) and the permission policies, one for each
constant of `GatewayPermissions`, from the gateway's own `Program.cs` (§4.2).

**A route a deployment adds names a permission the deployment adds.** Routes
and clusters are configuration, and so is the policy that guards one: the
`RoutePermissions` section is a list, and `AddRoutePermissions` registers one
policy for each entry, under the permission's own name. A route to a service
outside the platform is guarded without a new image
([ADR-269](adr/ADR-269-a-deployments-own-route-permissions-are-configuration-2515.md)).
The section declares a policy and a route only names one, so a misspelt route
is still refused as the callout below says. An entry that is blank, that YARP
reserves, or that another policy already holds stops the gateway too.

**`anonymous` is the exception, because YARP reserves it.** It is the proxy's
own spelling of `AllowAnonymous`, applied without a policy, so it is registered
nowhere — and once a policy has that name, YARP refuses to load a route that
names it. `default` is the other reserved value,
meaning the framework's default policy, and the same is true of it. A test
asserting that every named policy resolves has to subtract both, or it fails on
a route file that is correct.

**`catalog-public` names `anonymous`, and that is the only way to declare a
route public.** `AddCommonWebDefaults` sets a fallback authorization policy
([§11.4](11-identity-authorization.md), [ADR-030](adr/ADR-030-authorization-is-deny-by-default-in-the-building-block.md)): a route
with no `AuthorizationPolicy` key inherits the fallback, and a public path
would answer 401. The key is also what makes the decision
legible — a public path by omission and a public path by decision read
identically in a route file, and only one of them survives someone else's edit.

Note that `anonymous` appears twice on `catalog-public`, meaning two
different things: YARP's reserved `AllowAnonymous` in one key and §10.3's
per-IP window in the other. That is the two-registries point above arriving on
one route rather than across two, and it is the same point — not a second one.

**The catch-all serves a resource's one-item read as well as the listing**
([§6.5](06-cqrs.md)), under the same pair, so a deep link needs no route of
its own and is metered by §10.3's per-IP window like the page that linked to
it. The GETs it must not serve are a caller's own reads, the list and one
item ([ADR-074](adr/ADR-074-a-seller-reads-their-own-products-and-withdraws-one-and-a-withdrawal-is-final.md),
[ADR-283](adr/ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)),
which name a caller: a route matching their path, which routing ranks above
the catch-all because its prefix is longer, holds them to `authenticated`.

**A public resource's write side is a route of its own.** It matches the same
path for `POST` and `PUT` under `authenticated`, so the public GET cannot
become a public publish by widening one line. The endpoint still requires its
write permission (§11.4); the route's `authenticated` is the edge's coarser
check. The reference domain's two routes, `catalog-own` and `catalog-write`,
are in [Appendix E.6.1](appendix-e-reference-domain.md#e61-the-gateway-routes).

**A public write is two routes, so that the one that makes a row has a limit of
its own.** A caller who is nobody proves what they hold with a secret in a
header, and the edge cannot tell a good secret from a bad one. So the request
that creates is a path and method by itself, under its own limiter policy, and
the other route names the methods it takes, with that one left out. In the
reference domain these are the visitor's cart's, whose contract is
[E.6.18](appendix-e-reference-domain.md#e618-the-visitors-cart)
([ADR-350](adr/ADR-350-a-visitors-cart-is-named-by-a-secret-its-client-holds-opened-under-a-limit-of-its-own-and-merged-at-sign-in-2501.md)).
So is a public write that may try a secret of somebody else's: the visitor's
cart's discount codes come in one request, whose path and method are a third
route under a limiter of its own
([ADR-429](adr/ADR-429-what-nobodys-customer-asks-of-the-pricing-service-is-bounded-apart-3014.md)).
A public read by a secret makes no row and needs no limit of its own, so a
shared cart's is one route under `anonymous`
([ADR-355](adr/ADR-355-a-shared-cart-is-an-exchange-of-copies-behind-a-link-and-the-sender-settles-each-difference-2502.md)).
`The_public_routes_are_the_ones_named_here` in `Gateway.Api.Tests` lists every
public route with its methods and its limiter.

> **A name it cannot resolve stops the gateway.**
> `ProxyConfigManager.InitialLoadAsync` throws out of `MapReverseProxy()` with
> an `InvalidOperationException` naming the policy and the route, so the
> process does not start. A misconfigured edge fails at deployment rather than
> in production, and this is the one place in the platform where an
> unregistered policy name fails *better* than it does in a service, where
> §11.4's endpoint throws on the first request that reaches it.
>
> **An absent name is a different failure.** An unresolvable name stops the
> gateway; an absent authorization policy fails closed on the route, under the
> fallback policy above, so a misconfigured authorization policy serves nothing
> by accident. An absent rate-limit policy leaves the route unlimited, as
> below. `UnresolvablePolicyTests` in `Gateway.Api.Tests` holds both registries
> to refusing to start, one test each.

The `web-bff` route is what makes the BFF reachable, and it is easy to skip:
the BFF has an image, a chart, a Keycloak client and a CI filter without one,
and none of those fail. §10.1 calls the gateway the single entry point for
external clients — so a service behind it with no route is not deployed
privately, it is deployed unreachably. `/bff` rather than `/api`, because a
client picks one or the other: aggregated responses shaped for a screen, or the
service APIs shaped for a resource. **It matches `/bff/v1`, not the whole
namespace**: the BFF maps its anonymous health endpoints on the port its API
listens on, and a catch-all over `/bff` would publish them to every signed-in
caller, its readiness and startup probes each a database check.
`ProxiedRouteTests` holds the three health paths, and an unversioned one, to a
404 that never reaches the BFF.

**The assistant's paths are the one BFF route of their own.**
`web-bff-assistant` matches `/bff/v1/assistant/{**catch-all}` on the `web-bff`
route's policies and strip, and sends it to the single-replica release that
holds the assistant's conversations in memory
([ADR-153](adr/ADR-153-the-deployed-bff-runs-the-assistant-on-a-single-replica-release-behind-its-own-gateway-route-1451-amending-adr-151-and-adr-065.md)).
A literal segment outranks the catch-all, so it needs no `Order`, and
`AssistantRouteTests` puts each release behind a stub of its own to show which
one a path reaches. Compose runs one BFF, so there the destination is a second
name for that container ([§14.1](14-local-development.md)).

**This file ships whole, ahead of the services it routes to** — which is the
opposite of the rule [§14.1](14-local-development.md)'s Compose file follows —
and the asymmetry is in what each costs. A Compose block naming an image that
does not exist fails `up`; a route whose destination is not running fails one
path with a 502 and costs nothing at startup, nothing in CI and nothing in any
other route. It is still a 502 once the health check has marked the
destination: YARP's default policy forwards to an unhealthy one where a cluster
has no other, and `StoppedDestinationTests` holds both moments. What buys the
difference is the pair of tests over the file: "every policy resolves" and
"every strip matches" say nothing over a single route, and §11.4 names a
vacuously passing policy test as its own defect. Delivering it a route at a
time would also make each later PR re-decide the policies, which is precisely
the mistake the dual-version trap below describes.

Note the shape of the policy name. `inventory:admin` is a **permission**, not a
role, for the reason [§11.4](11-identity-authorization.md) gives — and the gateway is where role-shaped
names creep back in, because a route file feels like infrastructure rather than
authorization code.

**Every route carries a `RateLimiterPolicy`, including the admin ones.** YARP
applies no limit when the property is absent, so a route opts out of §10.1's
rate limiting by omission — and the route most likely to be forgotten is the
one added last, under pressure, to expose something internal. The
`inventory-admin` route is authenticated and narrowly authorised, which is
exactly the reasoning that justifies leaving it unlimited and exactly why that
reasoning is wrong: an authorised client with a broken retry loop is still a
flood, and this one reaches an inventory database. Assert the invariant rather
than reviewing for it — deserialise the `Routes` section in a test and require
the property on every entry.

**Every route carries an `AuthorizationPolicy` too**, the mirror invariant, and
both halves are asserted the same way —
`Every_route_names_a_rate_limiter_policy` and
`Every_route_names_an_authorization_policy` in `Gateway.Api.Tests`, one
`foreach` over the same deserialised section. The two are not the same kind of
rule, though. The rate-limiter one is a security invariant, because an omission
is an unmetered path; the authorization one is a readability rule, because an
omission fails closed (§11.4). It is worth asserting for the thing the
fallback cannot do: answer, in this file, the question the person reading it
came with.

Every cluster in the file has the same shape, the `catalog` cluster's here:

```json
"catalog": {
  "LoadBalancingPolicy": "PowerOfTwoChoices",
  "HealthCheck": {
    "Active": {
      "Enabled": true,
      "Interval": "00:00:10",
      "Timeout": "00:00:05",
      "Path": "/health/ready"
    }
  },
  "Destinations": {
    "d1": { "Address": "http://catalog-api:8080/" }
  }
},
```

`PowerOfTwoChoices` picks two destinations at random and routes to the less
loaded of the pair. It avoids both the herd behaviour of least-requests and the
blindness of round-robin, at negligible cost.

In Kubernetes, destinations are Service DNS names and the platform handles
discovery. Active health checks still matter — in a cluster with a second
destination they let YARP stop routing to a pod that is failing but not yet
failing its readiness probe — and the argument is the same for every cluster, so
every cluster carries the same check:
`Every_cluster_is_health_checked_against_readiness` in `Gateway.Api.Tests`
holds a new one to it.

**A route to a service an operator may stop can be switched off.** Setting the
route's `Metadata` entry `Suspended` to `true` makes the gateway answer
§10.5's 503 with `code` `service.suspended` and forward nothing, so a client
can tell a planned suspension from an outage. Only a cluster
[ADR-104](adr/ADR-104-an-operator-may-switch-off-notifications-shipping-and-privacy-for-a-bound-and-no-other-service.md)
marks *Yes* may carry it, and `SuspendedRouteTests` holds every route to that
rule, one way and the other ([ADR-116](adr/ADR-116-a-gateway-route-to-a-service-an-operator-may-stop-is-switched-off-in-its-configuration-and-answers-503-at-the-edge-955.md)).
On a running gateway an operator sets it in a mounted file the gateway
follows, rendered by the chart's `routeSwitch.off`, and a reload that sets it
where it may not be, or names no route, is refused with the configuration
before it kept ([ADR-119](adr/ADR-119-an-operator-switches-a-gateway-route-from-a-file-that-reloads-and-the-gateway-chart-renders-it-1022.md)).
The file contributes that entry and no other key, so whoever may write it
cannot change a route's match, policy or cluster
([ADR-187](adr/ADR-187-a-switch-file-contributes-only-its-switchs-keys-1681-amending-adr-113-and-adr-119.md)).
A reload that meets a file which does not parse keeps the entries last read, so
a suspended route stays suspended, and the gateway logs the failure at Error;
it has no `operator-switches` check to report it
([ADR-402](adr/ADR-402-a-switch-file-that-does-not-parse-keeps-the-switches-last-read-3077-amending-adr-113-adr-115-and-adr-119.md), §13.5).

### API versioning and deprecation at the edge

Versions are URL segments because path matching is trivial to route on and
unambiguous in a log line. Header-based versioning is harder to test, harder to
curl, and invisible in access logs.

**One shape, end to end**, because the alternative is arithmetic every reader
has to redo:

| | Path |
|---|---|
| Client calls | `/api/v1/orders/{id}/cancel` |
| Gateway matches | `/api/v1/orders/{**catch-all}` |
| Gateway strips | `/api` |
| Service receives | `/v1/orders/{id}/cancel` |
| Service maps | `MapGroup("/v1/orders")` (§11.4) |

The version sits **before** the resource, and the prefix the gateway strips is
`/api` for every route *under `/api`* rather than a per-service prefix.
(`web-bff` strips `/bff` because it is a second namespace, not a service under
the first — one strip per namespace is still the rule, and `/bff` has exactly
one.) Stripping `/api/orders` instead would work, but only if the external path
were
`/api/orders/v1/orders/{id}` — the service segment twice, once for the gateway
and once for the service's own group — which is the shape a per-service strip
quietly requires and nobody chooses on purpose.

During a deprecation window the gateway routes **both** versions to the same
cluster. A new version is a **new route entry**, which means it re-declares the
policies rather than inheriting them — the route above it in the file is not a
base class, and a version added by copying only the `Match` and the `Transforms`
is an unlimited copy carrying no authorization decision of its own:

```json
"ordering-v1": {
  "ClusterId": "ordering",
  "Match": { "Path": "/api/v1/orders/{**catch-all}" },
  "AuthorizationPolicy": "authenticated",
  "RateLimiterPolicy": "authenticated",
  "Transforms": [ { "PathRemovePrefix": "/api" } ]
},
"ordering-v2": {
  "ClusterId": "ordering",
  "Match": { "Path": "/api/v2/orders/{**catch-all}" },
  "AuthorizationPolicy": "authenticated",
  "RateLimiterPolicy": "authenticated",
  "Transforms": [ { "PathRemovePrefix": "/api" } ]
}
```

**Under the fallback policy that copy is a 401 one rather than a public one**,
which is a smaller defect and still a defect. The fallback (§11.4) catches the
missing `AuthorizationPolicy`, so a copy of an authenticated route is right by
accident and a copy of `catalog-public` stops serving the anonymous callers it
exists for — the same omission failing in whichever direction the original was
declared. Nothing catches the missing `RateLimiterPolicy` at all, which is what
the invariant above is asserted for.

> **Trap — mismatched prefix strips on dual-version routes.** Both routes must
> strip the *same* prefix, so the service receives `/v1/...` and `/v2/...` and
> can route internally. Stripping `/api/v1` on one route and `/api` on the
> other sends the service two different path shapes for the same endpoint. It
> works in whichever one was tested first.
>
> **The in-process API tests do not catch this.** They call the service
> directly, on `/v1/orders/...` ([§12.4](12-test-strategy.md)), so they exercise everything after
> the strip and nothing before it. Path composition is gateway configuration,
> and `Gateway.Api.Tests` is the only place it is checked. Three assertions
> carry it: every route strips exactly the namespace it matches — one strip per
> namespace, so a route under `/api` cannot remove `/api/v1` — every route's
> forwarded path is one the service behind it serves, and, over a stub
> destination on loopback, the path a service actually received is the path with
> the prefix gone. The last is the only one made against a request rather than
> against configuration.
>
> **The pair above is an example, and the shipped route file does not carry
> it.** A `/api/v2/orders` route would forward to a service that maps `/v1`
> alone, so it would fail the second assertion — correctly, since it is a
> route to nowhere until a v2 exists. What ships instead is the invariant that
> makes the pair safe the day somebody adds it.

Deprecation is signalled with standard headers rather than a changelog nobody
reads (RFC 8594 / RFC 9745):

```csharp
app
    .MapGroup("/v1")
    .AddEndpointFilter(async (ctx, next) =>
    {
        // RFC 9745's structured-field date, Unix seconds after an @: 1 July 2026, 00:00 UTC.
        ctx.HttpContext.Response.Headers["Deprecation"] = "@1782864000";
        ctx.HttpContext.Response.Headers["Sunset"] = "Thu, 31 Dec 2026 23:59:59 GMT";
        ctx.HttpContext.Response.Headers["Link"] =
            "</api/v2/orders>; rel=\"successor-version\"";
        return await next(ctx);
    });
```

Retire v1 only when telemetry confirms no traffic remains on it — not when the
Sunset date passes. The date is a commitment to clients; the metric is the
evidence.

## 10.3 Rate limiting

`src/Gateway/Gateway.Api/Program.cs` registers four policies, under the names
`GatewayRateLimiterPolicies` holds. `anonymous` is a fixed window per address
with no queue, for the routes that admit an anonymous caller; `visitor-cart` is
the same window on a smaller count of its own, for the one route on which such
a caller makes a row that is kept
([ADR-350](adr/ADR-350-a-visitors-cart-is-named-by-a-secret-its-client-holds-opened-under-a-limit-of-its-own-and-merged-at-sign-in-2501.md));
`visitor-cart-terms` is a third count, for the one on which such a caller may
try discount codes
([ADR-429](adr/ADR-429-what-nobodys-customer-asks-of-the-pricing-service-is-bounded-apart-3014.md));
`authenticated` is a token bucket per subject. Each budget is a
`GatewayRateLimitOptions` property whose default is the platform's number, and
no deployment sets the section: only the stress run's override raises them
([ADR-157](adr/ADR-157-the-gateways-budgets-and-the-workers-third-party-pacing-are-options-only-a-stress-override-raises-1488.md)).
`Budgets(context)` reads the bound options per partition, which
`ValidateOnStart` has already held to the limiter's own bounds, so a budget
the limiter would refuse stops the host at start rather than failing a
request:

```csharp
options.AddPolicy(
    GatewayRateLimiterPolicies.Authenticated,
    context => RateLimitPartition.GetTokenBucketLimiter(
        partitionKey: context.User.FindFirstValue(ClaimTypes.NameIdentifier) ??
            RateLimitPartitionKey.ForAddress(context.Connection.RemoteIpAddress),
        factory: _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = Budgets(context).AuthenticatedTokenLimit,
            TokensPerPeriod = Budgets(context).AuthenticatedTokensPerPeriod,
            ReplenishmentPeriod = TimeSpan.FromMinutes(1),
            QueueLimit = Budgets(context).AuthenticatedQueueLimit,
            AutoReplenishment = true
        }));
```

A rejection is answered by the same registration's handler:

```csharp
options.OnRejected = async (context, _) =>
{
    if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter))
    {
        context.HttpContext.Response.Headers.RetryAfter =
            RetryAfterHeader.Seconds(retryAfter).ToString(CultureInfo.InvariantCulture);
    }

    context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;

    IProblemDetailsService problems = context.HttpContext.RequestServices
        .GetRequiredService<IProblemDetailsService>();

    await problems.TryWriteAsync(new ProblemDetailsContext
    {
        HttpContext = context.HttpContext,
        ProblemDetails =
        {
            Status = StatusCodes.Status429TooManyRequests,
            Title = "Too many requests",
            Type = "https://tools.ietf.org/html/rfc6585#section-4"
        }
    });
};
```

> **The rejection goes through `IProblemDetailsService`, and writing the body
> directly is a contract violation nothing would report.** `WriteAsJsonAsync`
> serialises a `ProblemDetails` as `application/json` and runs none of §10.5's
> customisation — so the one response a client is most likely to handle
> programmatically would be the one carrying neither the right media type nor
> `correlationId`, on a platform whose stated promise is a single error shape.
> The write above takes the same path `Results.Problem` and
> `UseExceptionHandler` take, which is why a 429, a returned 422 and an
> unhandled 500 all carry the same three members. The status is set before
> the write rather than after it, because a response that has started cannot
> change its status.
>
> **`TryWriteAsync`, because a caller's `Accept` can leave no writer.** One
> that accepts only `text/event-stream` gets no problem body, and so no
> `code`, and `WriteAsync` would throw, turning the refusal into an empty
> 500. Trying keeps the 429 and the headers already set, and the BFF's own
> limiters answer the same way.
>
> `ToString(CultureInfo.InvariantCulture)` on the `Retry-After` seconds for a
> smaller reason with the same shape: a header value has one correct spelling
> whatever the server's culture, and CA1305 makes the bare `ToString()` a
> failed build under ADR-019.
>
> **`RetryAfterHeader.Seconds` rather than an expression.** `Retry-After` is
> whole seconds (RFC 9110) and the window remaining is fractional far more
> often than not, so a truncating `(int)0.8` emits `Retry-After: 0` — which
> does not merely lose precision, it reads as permission and sends a
> well-behaved client straight back into a limiter that is still refusing.
> Rounding up is the only direction that cannot advertise a time at which the
> request still fails, and the helper also clamps an already-expired lease to
> zero rather than emitting a negative a client cannot parse.
>
> **It is a type rather than a line because the rule is otherwise close to
> untestable.** This window is a minute long, so a rejection carries tens of
> seconds and the truncating form rounds identically — a 429 assertion over
> HTTP passes against either. Reaching the truncating case through HTTP means
> holding a window open for fifty-nine seconds; against the helper it is a row
> of `RetryAfterHeaderTests`' theory. **Call the helper rather than restating
> the arithmetic**: an inline ceiling here and a clamp there is the same
> one-form-two-places drift the rule at the top of `CLAUDE.md` exists for.
>
> **The BFF's assistant has a limiter of its own**, and its rejection takes
> the same `IProblemDetailsService` write with no `Retry-After`, since this
> helper is the gateway's; a `code` marks it instead, which §10.5's table
> names ([ADR-156](adr/ADR-156-the-bffs-assistant-gains-a-keyless-scripted-provider-for-development-1484-1485.md)).

The `authenticated` policy is only correct if `UseAuthentication` has already
run when the limiter middleware executes — see the pipeline in §4.2. The
address fallback exists for the genuinely anonymous request that
still matches an authenticated route, not as a safety net for pipeline order;
if the order is wrong the fallback absorbs *every* request and the policy
degrades to a second copy of `anonymous` with a larger budget.

**An address is partitioned as the client it belongs to**, by
`RateLimitPartitionKey`: an IPv4 address by itself, an IPv4-mapped IPv6 address
as that IPv4 one, and any other IPv6 address by its /64. A /64 is one
allocation, so keyed by the whole address an IPv6 client could rotate through
its prefix for a fresh window per address. A request with no peer address
shares one `unknown` bucket; a TCP connection always has a peer, so only an
in-process host reaches it.

**The v1 decision is per-replica, best-effort, and the defaults above are
written knowing it.** `System.Threading.RateLimiting` partitions in process, so
with N gateway replicas the effective limit is N × the configured value: three
replicas put back three times `AuthenticatedTokensPerPeriod` a minute for a
client unlucky enough — or determined enough — to spread requests across all
three.

That is acceptable here because these limits exist to blunt accidental
hammering and cheap abuse, and a bound that is loose by a factor of the replica
count still does that. It is **not** acceptable for anything a customer is
billed against or promised in a contract. Partner quotas, per-tenant plans and
anything with a number in a service agreement need a shared counter — a sliding
window on the **coordination** Redis ([§8.1](08-caching-redis.md), `{service}:ratelimit:`), never
the cache instance, whose `allkeys-lru` policy would evict a counter mid-window
and reset somebody's quota with no error and no log line.

Two things to settle before building that, because both are easy to discover
late: the counter's TTL must outlive the window it measures, and the limiter
needs a stated behaviour when Redis is unreachable. **Fail open** is the right
default at the edge — a rate limiter that returns 429 because its own
dependency is down converts a Redis incident into a full outage — but it is a
decision to make deliberately, not one to inherit from whichever library was
used.

## 10.4 Correlation

The gateway assigns a correlation ID to every request that lacks one — and to
every request carrying one it will not adopt, which is the same act for a
different reason — and it propagates through every service the request reaches
and onto its log lines. An ID a host mints is the request's trace ID, where it
has a trace; one a caller supplied is on no span. An event carries a correlation
of its own instead ([§9.1](09-messaging.md), [§9.4](09-messaging.md)). The ID
and the trace together are what make a production incident diagnosable.

It ships in `Common.Web` as one extension, `UseCorrelationId` in
`src/BuildingBlocks/Common.Web/CorrelationIdExtensions.cs`, called by both the
gateway and every service (§4.2), above everything that logs — a log line
written before it has no correlation ID.

**Two things sit above it, and only one of them is about correlation.**
`UseSecurityHeaders` is outermost (§10.6), and its position is a claim about
the response rather than about the log scope — it decides nothing here and
writes nothing this middleware reads.

**`UseExceptionHandler` is the one that matters, and it sits immediately
above.** That is deliberate, and it is why the ID is written onto the *request*
below rather than only into the log scope. An exception unwinding past this
middleware disposes the log scope before the handler catches it, so the scope
is gone by the time §10.5 builds the response — but `Request.Headers` is not,
which is exactly where `CustomizeProblemDetails` reads it from. The correlation
ID reaches the client on the one response where the log scope cannot carry it:

```csharp
return app.Use(async (context, next) =>
{
    string? supplied = context.Request.Headers[Header].FirstOrDefault();

    string correlationId = IsAdoptable(supplied)
        ? supplied
        : Activity.Current?.TraceId.ToString() ?? Guid.CreateVersion7().ToString();

    context.Request.Headers[Header] = correlationId;

    // From OnStarting, because UseExceptionHandler clears the response before writing its body (§10.4).
    context.Response.OnStarting(
        static state =>
        {
            (HttpResponse response, string id) = ((HttpResponse, string))state;
            response.Headers[Header] = id;

            return Task.CompletedTask;
        },
        (context.Response, correlationId));

    // Not log forging: IsAdoptable has already replaced anything off its alphabet (§10.4).
    using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId }))
        await next();
});
```

`Header` is `CorrelationIdExtensions.Header`, public so that every reader —
§10.5's problem body, `CorrelationIdHandler` below and the gateway's CORS
policy — spells the name once. The scope is `BeginScope`, the
Microsoft.Extensions.Logging primitive and not Serilog's `LogContext`:
OpenTelemetry is the whole logging stack (Appendix B) and reads scopes, and
§13.3's `LoggingBehavior` uses the same call. The callback is static, with the
response and the ID passed as state, so it captures nothing per request.

The guard is `IsAdoptable`, bounded by `MaxSuppliedLength`:

```csharp
public const int MaxSuppliedLength = 128;

private static bool IsAdoptable([NotNullWhen(true)] string? supplied)
{
    if (supplied is not { Length: > 0 and <= MaxSuppliedLength })
        return false;

    foreach (char c in supplied)
    {
        if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))
            return false;
    }

    return true;
}
```

**The bound exists because this middleware runs above `UseAuthentication`.**
[§4.2](04-solution-structure.md) puts it near the top of every pipeline, so the
value it reads is unauthenticated on every request that reaches a host — and
the value it *adopts* reaches four places: the response header, the forwarded
request below, the log scope every record for that request inherits, and
§10.5's problem body. The correlation ID is what a caller quotes and an
incident's logs are searched by, which is what turns a free choice of that value
into an attack rather than an untidiness: a value built to match everything the
on-call greps for poisons exactly the field this section exists to make
trustworthy. The bound narrows what a caller can choose to an identifier's
shape; it does not stop one reusing an ID already in use, which is accepted
below rather than claimed here. The length half is cheaper to
state — a kilobyte attached to a scope inherited by every record the request
produces, EF Core's and MassTransit's included, is one request multiplied into
collector ingest by the record count.

**The response header is written from `OnStarting`, and that is the same rule
[§10.6](#106-response-security-headers) states one middleware over.**
`UseExceptionHandler` clears the response before it writes §10.5's problem
body, so a header assigned on the way in is absent from exactly the 500 an
incident is triaged from — the response on which this section's whole promise
matters most. The *request* header stays an eager write: it is what
`CustomizeProblemDetails` reads once the log scope has been disposed, and
nothing clears it. Two channels, two lifetimes, and only one of them survives
the unwind by being written late.

> **A rule established for one header is owed to every header on the same
> response.** An error response that carries `X-Content-Type-Options` and not
> `X-Correlation-Id` is what follows from moving one of them onto `OnStarting`
> and not the other, and the test that catches it has to compose
> `UseExceptionHandler` — no test of a request that succeeds can see this.
> `The_id_is_on_the_response_that_UseExceptionHandler_writes` in
> `Common.Web.Tests` is that test.

**It is a bound on length and alphabet, and not a rescue from log splitting**,
which is not reachable. Kestrel rejects CR and LF inside a request header value
before any middleware sees it, so the injection this guard looks like a
defence against is closed one layer down. Saying so is the point: a
guard credited with a property it does not supply is the one nobody re-checks
when the layer below it changes.

**The alphabet deliberately admits more than this platform's own two fallbacks
mint.** Those are a 32-character hex trace ID and a dashed GUID; the guard
accepts ASCII letters, digits, `-` and `_` up to `MaxSuppliedLength`, a bound
generous rather than tight because both fallbacks are far shorter. Underscore
is in because an upstream edge that mints its own IDs commonly uses it, and
neither it nor the hyphen can break a log line or a query. Narrowing to exactly
a trace ID or a GUID would be tidier and would break this section's promise —
that an ID chosen by the caller's own tracing survives the hop — for nothing,
since this platform is not the only thing that mints one. In
`Common.Web.Tests`, `An_over_long_id_is_replaced` is paired with
`An_id_at_the_bound_is_kept` for the reason §12 gives about negative cases:
"too long is replaced" passes just as well against a middleware that replaces
everything.

**Reusing an ID already in use is an accepted residual.** A caller that has seen
one, in its own earlier problem body or a leaked log line, can send it back
inside the bound, and its records are then filed under that ID. Refusing it
would need the edge to know which IDs are live, and minting one for every
external caller would break the promise above. The cost is bounded by what the
ID is for: triage, never trust. Nothing authorises, deduplicates or attributes
a request by it, and the field that joins a request's spans across services is
the trace, which a caller cannot choose.

**The trace is the identifier a caller cannot choose.** The gateway reads no
`traceparent`, `tracestate` or `baggage`, so every request starts a root trace
at the edge, and that trace, not one the caller named, is what reaches every
service, outbox row and worker span
([ADR-083](adr/ADR-083-the-edge-starts-a-root-trace-and-a-callers-trace-context-stops-there.md)).
`EdgeTraceContextTests` holds all three to stopping at the edge.

### Leaving the process

**The middleware is the inbound half, and on its own it does not keep the
promise this section opens with.** It reads or mints the ID and writes it onto
the request and the response — everything a host needs to log consistently,
and nothing that crosses a process boundary.

Asynchronously nothing more is owed, because no message has a field for this ID:
an event's envelope ([§9.1](09-messaging.md)) has a `CorrelationId` of its own,
which the mapper chose, and the trace is what joins a message to the request
that staged it ([§9.4](09-messaging.md)).
Synchronously there is nothing to carry it, and the calls from one service to
another with an inbound request behind them are the BFF's hops, one per request
([§9.7](09-messaging.md), [ADR-017](adr/ADR-017-one-synchronous-hop.md),
[Appendix E.6.1](appendix-e-reference-domain.md#e61-the-gateway-routes)).
Without a header on it the callee mints an ID from its own trace, and one
incident has two of them. A call to an outside system carries no ID of a
request's, the AI assistant's status probe among them, which is cached and
shared across requests
([ADR-151](adr/ADR-151-the-web-bff-hosts-the-ai-assistant-for-signed-in-customers-1347.md)).

`CorrelationIdHandler` is the outbound half — a `DelegatingHandler` on the
outbound client, so no call site has to remember it. It is
`src/BuildingBlocks/Common.Web/CorrelationIdHandler.cs`, and it sets the header
rather than adding it, because `Add` would accumulate one value per retried
attempt into a header the callee reads with `FirstOrDefault`:

```csharp
namespace Common.Web;

public sealed class CorrelationIdHandler(IHttpContextAccessor context) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        string? correlationId = context.HttpContext?.Request
            .Headers[CorrelationIdExtensions.Header]
            .FirstOrDefault();

        // Set rather than added, because a retried attempt runs this handler again on the same request.
        if (!string.IsNullOrWhiteSpace(correlationId))
        {
            request.Headers.Remove(CorrelationIdExtensions.Header);
            request.Headers.Add(CorrelationIdExtensions.Header, correlationId);
        }

        return base.SendAsync(request, cancellationToken);
    }
}
```

> **It lives in `Common.Web` beside the middleware, and it is registered by the
> host rather than by `AddCommonWebDefaults`.** The guarantee is this section's
> and not the BFF's, so keeping the two halves side by side in `Common.Web` is
> what stops them drifting — but a `DelegatingHandler` attaches to a *named
> client*, and it has an ID to copy only when an inbound request stands behind
> the call. A client called from a consumer or a worker has none, and a client
> of an outside system carries none, as above, so no service's outbound client
> carries this handler; a host registers it on the client its own request path
> calls a peer with
> ([ADR-017](adr/ADR-017-one-synchronous-hop.md)).

> **With no inbound ID it sends no header at all, which is deliberate.** The
> callee's own middleware then mints one from the current trace — the right
> answer for a call with no request behind it, such as a background job.
> Sending an empty header instead would spend a header and buy nothing: the
> callee's guard treats every value it will not adopt as missing, `""` merely
> the shortest of them, and mints anyway.

**A notice's mail is the one message that leaves the platform, and it carries
a correlation under this section's header name.** The worker that sends it
puts the originating event's `CorrelationId` on every message it hands the
relay, under a header name held equal to `CorrelationIdExtensions.Header` by a
test, because the project that speaks SMTP does not reference `Common.Web`
([Appendix E.6.3](appendix-e-reference-domain.md#e63-notice-mail-correlation)
names it). The value is the event's business
correlation, which [§9.3](09-messaging.md) sets to the order, or to the reminder
where the notice is about none
([ADR-364](adr/ADR-364-a-customer-who-asks-is-reminded-that-something-they-buy-regularly-is-running-out-the-first-notice-about-no-order-2510.md)),
not the request's ID this section propagates: a message in a sink joins the
order behind it, and a send repeated after a crash is two messages under one
value. It is a GUID formatted by code, so no text another process wrote reaches
the header.

## 10.5 Error responses

Every service returns RFC 9457 `application/problem+json`, so clients handle one
error shape regardless of which service produced it.

It ships in `Common.Web` as one extension, `AddCommonProblemDetails` in
`src/BuildingBlocks/Common.Web/ProblemDetailsExtensions.cs`, which
`AddCommonWebDefaults` composes ([§13.2](13-observability.md)) rather than each
host calling it:

```csharp
namespace Common.Web;

public static IServiceCollection AddCommonProblemDetails(this IServiceCollection services)
{
    services.AddExceptionHandler<ValidationExceptionHandler>();

    services.AddExceptionHandler<ConcurrencyExceptionHandler>();

    services.AddExceptionHandler<ConcurrentRequestExceptionHandler>();

    services.AddExceptionHandler<CommandAlreadyCommittedExceptionHandler>();

    services.AddExceptionHandler<CommandIdReusedExceptionHandler>();

    services.AddExceptionHandler<BadHttpRequestExceptionHandler>();

    // Every environment raises a binding refusal, so the answer cannot vary with IsDevelopment (§10.5);
    // PostConfigure, since routing's own default is a Configure that may be registered after this call.
    services.PostConfigure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);

    return services.AddProblemDetails(options =>
        options.CustomizeProblemDetails = context =>
        {
            // RFC 9457 §3.1.5 makes instance a URI reference, so the path alone, escaped by PathString.
            context.ProblemDetails.Instance = context.HttpContext.Request.Path.ToUriComponent();

            // From the request, which survives an unwinding exception where the log scope does not (§10.4).
            context.ProblemDetails.Extensions["correlationId"] =
                context.HttpContext.Request.Headers[CorrelationIdExtensions.Header].FirstOrDefault();

            context.ProblemDetails.Extensions["traceId"] =
                Activity.Current?.Id ?? context.HttpContext.TraceIdentifier;
        });
}
```

The exception handlers are registered here, beside the customisation, so that
no host can take the one without the others.

| Situation | Status | Notes |
|---|---|---|
| Validation failed | 400 | `errors` extension, field-keyed |
| The request could not be read — a body that is not JSON, a field of the wrong type, no body at all, a query value that does not bind | 400 | From `BadHttpRequestException`, `code` `request.unreadable`, at the status the exception carries: 400 for every binding failure an endpoint raises, and 415 for a body sent with no `Content-Type`. **No** `errors` member: the request never reached a validator, and `errors` is what marks a validation refusal. A `pointer` member names the body's member that did not bind, in the form RFC 9457's own example uses, and is rebuilt from the endpoint's JSON contract, so a dictionary key or an undeclared member the client sent is never echoed; the `detail` is fixed, because the framework's message can quote a raw value or a header. Raised and answered alike in every environment, where the framework's default throws under Development alone and writes a bare 400 elsewhere |
| No or invalid token | 401 | |
| Authenticated but not permitted | 403 | Do not leak whether the resource exists |
| Aggregate not found | 404 | |
| Concurrency conflict, no precondition sent | 409 | From `DbUpdateConcurrencyException`, `code` `request.concurrency_conflict` |
| A request under this key is still in flight | 409 | From `ConcurrentRequestException` ([§8.5](08-caching-redis.md)), `code` `request.in_progress`. Deliberately not a status of its own: 425 is about replayed TLS early data and 503 says the service is unavailable when it is serving everyone else. This one and the row above both say *retry*, and their `detail` is what separates them |
| The command under this key has already been applied | 409 | From `CommandAlreadyCommittedException` ([§8.5](08-caching-redis.md), [ADR-037](adr/ADR-037-the-idempotency-marker-is-a-row-in-the-commands-own-transaction.md), [ADR-059](adr/ADR-059-an-entry-with-no-fingerprint-is-refused-as-already-committed.md)), `code` `command.already_committed`. A 409 that does **not** say retry, which is why the `detail` carries the whole difference: the work is durable and its result cannot be handed back — never recorded on the lost-acknowledgement path, recorded and expired on the commoner one, recorded with no fingerprint to show it is this request's on the third — so a retry meets this same refusal for as long as the entry or the marker lasts. Read the resource. 200 with an empty body is the tempting alternative and is worse — a success-shaped answer to a request whose result this service cannot produce |
| The command identifier was already used for a different request | 409 | From `CommandIdReusedException` ([§8.5](08-caching-redis.md), [ADR-057](adr/ADR-057-a-command-id-is-bound-to-the-fingerprint-of-the-command-that-claimed-it.md)), `code` `command.id_reused`. It does **not** say retry either: the key's entry holds another command's result, so this request, sent again under the same identifier, meets this refusal for as long as that entry lives. A changed request is a new request and takes a new identifier. 200 with the stored result would be a success-shaped answer to a request that was never applied |
| An installation's sequence is out of order | 409 | From the BFF's device registration (§10.10, [ADR-117](adr/ADR-117-a-devices-push-token-is-a-contact-notifications-owns-registered-through-the-bff-and-erased-with-its-subject-474.md)), `code` `device.stale_sequence`, with a `sequence` member carrying the row's. It says retry, but not as sent: the app sets its counter one past `sequence` and sends its present state again |
| An installation is held under another key | 409 | From the same registration ([ADR-225](adr/ADR-225-a-device-registration-moves-its-row-only-under-the-installations-key-2166-item-6.md)), `code` `device.installation_claimed`, with **no** `sequence` member: the refusal tells a caller without the installation's key no sequence. It does not say retry as sent: the app mints a new installation id and key and registers under them |
| `If-Match` / `If-None-Match` failed | **412** | The client *did* send a precondition and it did not hold. Distinguishing this from 409 tells the client whether retrying with a fresh ETag is the fix. From the BFF's preference write (§10.11, [ADR-120](adr/ADR-120-channel-preferences-are-a-consent-journal-notifications-keeps-per-subject-topic-and-channel-and-an-erasure-anonymises-it-474.md)), `code` `preference.precondition_failed`, with a `preference` member holding the pair as it now stands |
| Request body past the edge's ceiling | **413** | The gateway (§10.1), and the BFF for a scan's frame past `PhotoScanEndpoints.MaxFrameBytes`, which is lower. At the gateway, Kestrel's `BadHttpRequestException` is answered inside the forwarder, which sets this status and writes no body, so it never reaches `UseExceptionHandler` and `UseStatusCodePages` writes the shape. `ExceptionHandlerMiddleware` reads no status off an exception — one that escapes is the unreadable-request row's, at its own status |
| Domain rule violated | 422 | The request was well-formed but not allowed |
| Downstream dependency unavailable | 503 | With `Retry-After` where known. Never 500 — the fault is not in this service. A frame of the assistant's fridge scan that its model gave no usable answer to is this row too, `code` `PhotoScanEndpoints.FrameUnreadCode`: the client sends its next frame ([ADR-369](adr/ADR-369-a-customer-scans-their-fridge-frame-by-frame-and-no-photo-is-stored-or-enters-a-conversation-2511.md)) |
| A route an operator has switched off | 503 | The gateway only (§10.2), `code` `service.suspended`, with `Retry-After`; nothing is forwarded. Not the row above: that one is a fault and this is a decision ([ADR-116](adr/ADR-116-a-gateway-route-to-a-service-an-operator-may-stop-is-switched-off-in-its-configuration-and-answers-503-at-the-edge-955.md)) |
| A lock the request needed was not taken, because it stayed held or the wait ended as a deadlock victim | 503 | An exception thrown by the repository method that takes the lock, with `Retry-After` and a `code`. Contention inside this service, so not the row above, and 503 because the lock is taken before any work, so nothing took effect. A consumer meets the same exception and its retry stands. A request refused because its caller's own requests fill the queue for the lock is the rate-limited row's, with this row's `code` ([ADR-430](adr/ADR-430-a-customer-has-a-bounded-number-of-requests-waiting-for-their-lock-3014-amending-adr-137.md)). In the reference domain two services take such a lock, and [Appendix E.6.2](appendix-e-reference-domain.md#e62-error-catalogue-and-refusals) names each one's exception, method and `code` |
| The request outlived its host's deadline | **504** | From the request-timeout middleware every host registers ([§9.7](09-messaging.md), [ADR-066](adr/ADR-066-a-request-past-its-hosts-deadline-is-answered-504.md)), `code` `request.timed_out`. Not 503, which says nothing was done: the deadline can fall after a commit, so whether the request took effect is unknown, and a write is retried under its own command identifier rather than a new one |
| Rate limited | 429 | With `Retry-After`, but for the BFF's AI assistant, whose 429s carry none ([ADR-151](adr/ADR-151-the-web-bff-hosts-the-ai-assistant-for-signed-in-customers-1347.md)) and a `code` instead, `AssistantEndpoints.RateLimitedCode` from its limiters, `AssistantEndpoints.ConversationsFullCode` from a full conversation store, `PhotoScanEndpoints.ScansFullCode` while the host holds as many fridge scans, or takes in or reads as many frames, as it may ([ADR-369](adr/ADR-369-a-customer-scans-their-fridge-frame-by-frame-and-no-photo-is-stored-or-enters-a-conversation-2511.md), [ADR-424](adr/ADR-424-a-fridge-scans-frame-uploads-in-a-place-of-its-own-3014.md)) and `AssistantEndpoints.DailyLimitCode` from a spent daily token budget ([ADR-204](adr/ADR-204-the-bffs-assistant-caps-daily-tokens-bounds-event-streams-and-sizes-its-caller-limit-1970-1972.md)), and for the BFF's order event stream (§10.7), whose 429 carries none either and `OrderStreamPolicy.TooManyStreamsCode` ([ADR-222](adr/ADR-222-the-buyers-order-event-streams-are-bounded-per-subject-by-a-concurrency-limit-2166-item-4.md)), and for a new installation past a customer's allowance (§10.10), whose 429 carries none and `DeviceEndpoints.TooManyInstallationsCode` ([ADR-426](adr/ADR-426-a-customer-adds-a-bounded-number-of-new-installations-a-day-3014-amending-adr-117.md)). The payment notification ingress's carries neither ([ADR-245](adr/ADR-245-the-notification-ingress-charges-a-channel-for-signed-requests-alone-and-reports-a-capture-after-a-void-amending-adr-241.md)). The gateway's carries no `code`, so a client tells the BFF's refusal from the edge's by the code, never by a missing header ([ADR-156](adr/ADR-156-the-bffs-assistant-gains-a-keyless-scripted-provider-for-development-1484-1485.md)); a caller a limiter refuses that accepts no problem body gets no code to read ([§10.3](#103-rate-limiting)) |
| Unhandled | 500 | **Never** include the exception message or stack trace |

### `Error`, and why its code is a closed vocabulary

The table maps *situations* to statuses. `Error` is what a handler returns to
say which situation it is, and it is three fields rather than a string because
two of them have consumers that are not the client. A fourth, `About`, is null
unless the refusal names something, and a fifth, `Texts`, is empty unless it
turns on a value. It is
`src/BuildingBlocks/Common.Application/Error.cs`:

```csharp
namespace Common.Application;

/// <summary>A failure a handler returns rather than throws; <see cref="Type"/> selects the status (§10.5).</summary>
/// <remarks><see cref="Code"/> is a metric dimension, so its value set is closed (§10.5).</remarks>
public sealed record Error(string Code, string Description, ErrorType Type)
{
    /// <summary>What the refusal is about, where a client is to mark it; null where nothing is named.</summary>
    public ErrorIds? About { get; init; }

    /// <summary>What the refusal turns on, where a client may have words for it.</summary>
    public IReadOnlyList<ErrorText> Texts { get; init; } = [];

    public static Error NotFound(string code, string description) =>
        new(code, description, ErrorType.NotFound);

    public static Error Rule(string code, string description, ErrorIds? about = null) =>
        new(code, description, ErrorType.Rule) { About = about };

    public static Error Unavailable(string code, string description) =>
        new(code, description, ErrorType.Unavailable);
}

/// <summary>The ids a refusal is about, and the member of the problem that carries them (§10.5).</summary>
public sealed record ErrorIds(string Member, IReadOnlyList<Guid> Ids);

/// <summary>A value a refusal turns on, and the member of the problem that carries it (§10.5).</summary>
public sealed record ErrorText(string Member, string Value);

/// <summary>No Validation member: a malformed request never reaches a handler to return one (§10.5).</summary>
public enum ErrorType { NotFound, Rule, Unavailable }
```

A service's catalogue is one static class of `static readonly Error` fields,
and of factory methods where a description varies, in which every `Error` the
service returns is built. The reference domain's is excerpted, with the reason
each member is shaped as it is, in
[Appendix E.6.2](appendix-e-reference-domain.md#e62-error-catalogue-and-refusals).

**`Code` is a metric dimension, so it has to be closed.** §9.8 tags
`command.domain_rejected` with it, and a tag whose value set is unbounded is a
cardinality incident waiting for the first handler that interpolates an id into
a code. Constructing every `Error` in a static catalogue is the same discipline
`CancellationReasons` (§11.4) gets from a `FrozenDictionary`, applied where a
dictionary would be overkill: the values are `static readonly` fields, so the
set is enumerable by reflection and reviewable by reading one file.

Note what is *not* in the code: no order id, no customer id, no count. Those
belong in `Description`, which is written for a person and never tagged onto an
instrument, and ids a client is to mark may go in `About` as well. A factory
method with one code and a description that varies is the shape to copy. The
converse holds for a code that answers two states: since it cannot be split, its
description is worded to be true of both (the case is in Appendix E.6.2).

**`Type` selects the status**, in one place, so the mapping in the table above
is executed rather than remembered. It is `ResultExtensions`, in
`src/BuildingBlocks/Common.Web/ResultExtensions.cs`, and §11.4's endpoints call
it rather than each deciding:

```csharp
namespace Common.Web;

public static IResult ToHttpResult(this Result result) =>
    result.IsSuccess ? Results.NoContent() : Problem(result.Error);

/// <remarks>A value result typed as <see cref="Result"/> binds the overload above and loses its payload.</remarks>
public static IResult ToHttpResult<TValue>(this Result<TValue> result) =>
    result.IsSuccess ? Results.Ok(result.Value) : Problem(result.Error);

private static IResult Problem(Error error)
{
    Dictionary<string, object?> extensions = new() { ["code"] = error.Code };
    if (error.About is { } about)
        extensions.Add(about.Member, about.Ids);
    foreach (ErrorText text in error.Texts)
        extensions.Add(text.Member, text.Value);

    return Results.Problem(
        detail: error.Description,
        statusCode: StatusFor(error.Type),
        extensions: extensions);
}

private static int StatusFor(ErrorType type) => type switch
{
    ErrorType.NotFound => StatusCodes.Status404NotFound,
    ErrorType.Rule => StatusCodes.Status422UnprocessableEntity,
    ErrorType.Unavailable => StatusCodes.Status503ServiceUnavailable,
    _ => throw new ArgumentOutOfRangeException(nameof(type), type, "No status is mapped for this type.")
};
```

**`Description` and `Code` both cross the wire, and they go to different
readers.**
`Description` becomes `detail`, which is where a person looks. `Code` becomes an
extension member, which is where a client switches — and it is an extension
rather than the `title` because `title` already has a job: RFC 9457's status
phrase, the one vocabulary every service and every framework agrees on. A title
carrying `order.already_shipped` would make each client parse prose to find the
identifier that was sitting one field away:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.21",
  "title": "Unprocessable Entity",
  "status": 422,
  "detail": "An order that has already shipped cannot be cancelled; raise a return instead.",
  "instance": "/v1/orders/018f.../cancel",
  "code": "order.already_shipped",
  "correlationId": "018f4c2e-...",
  "traceId": "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01"
}
```

**A refusal about some of the things a request named may say which, in a member
of its own.** `About` holds the ids and the member's name, and `Problem` writes
them beside `code` as an array, so a client marks those lines without parsing
`detail`. The service names the member, since the building block knows no
domain's words, and an `Error` that names nothing adds no member
([ADR-375](adr/ADR-375-an-error-may-name-the-ids-a-refusal-is-about-which-the-problem-carries-as-a-member-the-service-names-2898.md)).
Which refusals carry one is the service's to state; the reference domain's are
in [Appendix E.4.3](appendix-e-reference-domain.md#e43-placeorder-and-where-its-prices-come-from).

**A refusal that turns on a value a client may have words for says it the same
way.** `Texts` holds each value and its member's name, and `Problem` writes each
beside `code` as a string
([ADR-385](adr/ADR-385-an-error-may-carry-named-text-which-the-problem-carries-as-members-2994-amending-adr-375.md)).

`code` comes from `Problem` above. `instance`, `correlationId` and `traceId`
come from the customisation above, which runs on this response because
`Results.Problem` writes through `IProblemDetailsService` — the same path
`UseExceptionHandler` takes, which is why an unhandled 500 and a returned 422
carry the same three fields. `instance` carries the path the service received,
`/v1/orders/...` rather than the client's `/api/v1/orders/...` (§10.2).

> **`Result<T>` derives from `Result`, so both overloads apply to it.** Only the
> identity conversion makes the generic one win, and that is enough — until a
> value result is held in a `Result`-typed local, where it takes the void
> overload and 204s its payload away. No status code can report a body the
> caller never asked for, so the test that pins overload resolution is the only
> thing standing between that and a silently empty response.

**Three of the table's rows are not reachable from here, and that is the
point.** Each belongs to a mechanism that runs before or beside a handler, and
giving `Error` a member for it would put two producers on one status:

| Status | Produced by | Why not `Error` |
|---|---|---|
| 400 | `ValidationBehavior` throwing `ValidationException` ([§6.3](06-cqrs.md)) — or, in the one host with no handler pipeline to run one, an endpoint invoking its own validator and throwing the same exception ([ADR-045](adr/ADR-045-the-checkout-quote-takes-quantities.md)); and, while the endpoint binds its parameters, the binding refusal that the status table's unreadable-request row names | The validation refusal's `errors` extension is field-keyed, and `Error` has no field. A malformed request is refused without a result, so no handler can return one |
| 401 / 403 | The authentication and authorization middleware (§11.4) | Decided before the endpoint's delegate is entered — and written with **no body at all** unless something converts them, which is what `app.UseStatusCodePages()` is for (§4.2). Registering `AddProblemDetails` is not enough: it supplies a writer that nothing on this path calls, so without the conversion the two statuses a client meets first would break the promise this section opens with |
| 409 / 412 | `DbUpdateConcurrencyException`, and §10.11's write behind its precondition filter | A different conversation with the client — retry with a fresh ETag, rather than the request was understood and refused |

That asymmetry is why `Rule` maps to 422 rather than 409: 409 is already spoken
for by the concurrency case, and a domain refusal is not a race.

The 400 row still needs an executor: an exception is not a response until
something translates it, and `UseExceptionHandler`'s fallback answers 500 — the
wrong statement about whose fault a malformed request is. Each refusal the row
names has its own, an `IExceptionHandler` in `Common.Web` that
`AddCommonProblemDetails` registers beside the customisation above.
`ValidationExceptionHandler` is the validation refusal's. It groups the failures
by field into the `errors` dictionary, writes through `IProblemDetailsService`
so the 400 carries the same `instance`, `correlationId` and `traceId` members as
every other problem response, and declines everything that is not a
`ValidationException` — a 400 for a genuine fault would blame the client for the
service's bug.

**The 409 row needs one for the same reason.** `ConcurrencyExceptionHandler`
sits beside the 400's, registered by the same call, and translates
`DbUpdateConcurrencyException` alone. It matches the derived type rather than
`DbUpdateException`: the base also covers a violated constraint, which is not
a race, and telling that client to retry invites a second identical failure.
Its `detail` names neither the entity nor the row version, both of which are
storage details ([§7.3](07-persistence.md)) — the whole content of this status
is *re-read and retry*.

**§8.5's contention is the third handler.** `IdempotencyBehavior` throws
`ConcurrentRequestException` for a duplicate arriving while the first attempt
is still running, and it reaches `UseExceptionHandler`, which answers 500
unless something translates it. That is the worst available
outcome for this particular feature: the mechanism reports itself as a server
fault, and a client treating 500 as fatal abandons an operation that was about
to succeed. `ConcurrentRequestExceptionHandler` answers 409 and its `detail`
echoes no `CommandId` — the caller sent it, so repeating it says nothing, and
it is half of a key whose other segment is the subject.

**§8.5's durable refusal is the fourth handler and the third producer of this
409, and the two ordinals are not a disagreement.** One counts what
`AddCommonProblemDetails` registers, which includes the 400's; the other counts
what answers this row. The types say the second of those and this paragraph
says the first, so a reader meeting both should check which is being counted
rather than which is wrong.
`CommandAlreadyCommittedException` is raised by [§6.3](06-cqrs.md)'s
transaction when a command's key already carries a committed marker
([ADR-037](adr/ADR-037-the-idempotency-marker-is-a-row-in-the-commands-own-transaction.md)),
and [§8.5](08-caching-redis.md)'s `IdempotencyBehavior` raises it too, for a
completed entry with no fingerprint
([ADR-059](adr/ADR-059-an-entry-with-no-fingerprint-is-refused-as-already-committed.md)).
`CommandAlreadyCommittedExceptionHandler` is registered by the same method as
the others, and **unregistered it would cost more than its neighbour**: a
500 here invites exactly the retry the exception exists to refuse, and
a client that keeps retrying meets that 500 until the marker's retention
expires — at which point the command runs a second time. The missing
registration would put the duplicate write back, one release later. It echoes
no key for its neighbour's reason: the key carries the subject segment, and no
response describes a principal.

**Every 409 carries a `code`.** `detail` is human-readable by RFC 9457's own
definition, so a client switching on it is parsing English, and the producers
of this status do not all say the same thing: some say *retry* and some the
opposite. So each names itself in the extension member §10.5 reserves for
exactly this: `request.concurrency_conflict`, `request.in_progress`,
`command.already_committed`, `command.id_reused` for
`CommandIdReusedException`
([ADR-057](adr/ADR-057-a-command-id-is-bound-to-the-fingerprint-of-the-command-that-claimed-it.md)),
`device.stale_sequence` for §10.10's out-of-order registration,
`device.installation_claimed` for one refused under a key that is not the
installation's,
`assistant.turn_running` for a turn sent while the conversation's last one
still runs ([ADR-151](adr/ADR-151-the-web-bff-hosts-the-ai-assistant-for-signed-in-customers-1347.md)),
and `assistant.frame_running` and `assistant.scan_spent` for a frame sent while
the customer's last one is arriving or being read, or after the scan's last
([ADR-369](adr/ADR-369-a-customer-scans-their-fridge-frame-by-frame-and-no-photo-is-stored-or-enters-a-conversation-2511.md)).
The `Error` path carries a `code` on the same terms, and so does the one 412,
`preference.precondition_failed`.

**The 409s from §8.5 share one status, and that is the design rather than a
shortage of statuses.** They share the statement — this request conflicts with
work already in hand — and differ in what the client should do about it, which
their `code` tells a client and their `detail` tells a person. Inventing a
status for one of them would be inventing one for a distinction HTTP does not
draw.

The 412 half of that row has one producer, §10.11's preference write:
`PreconditionFilter` reads its `If-Match` or `If-None-Match`, and the owning
service decides whether the precondition held. What separates the two is
whether the client sent a precondition, and no other route reads one, so every
other conflict is the no-precondition case the 409s answer.

## 10.6 Response security headers

`Common.Web` adds `X-Content-Type-Options: nosniff` to every response in every
host, through one extension each pipeline calls outermost
([§4.2](04-solution-structure.md)). The header set and the ones deliberately
absent are recorded in
[ADR-031](adr/ADR-031-the-service-owns-nosniff-the-ingress-owns-hsts.md).

**The service owns this, not the edge**, and that is the whole reason it lives
in a building block rather than in `Gateway.Api`. The gateway is one host
among several and is in front of none of the others from inside the cluster —
[§11.2](11-identity-authorization.md) assumes the network is hostile and makes
every service re-validate its own token for exactly that reason — so a header
set only at the edge is absent on every path that does not traverse it. Setting
it where every host composes it has no such gap, and needs no argument about
which paths those are.

**`nosniff` is the whole list, and the omissions are decisions rather than an
unfinished set.** `Strict-Transport-Security` belongs to the Ingress, the only
component in this platform that terminates TLS (§10.1,
[§15.3](15-cicd-deployment.md)): a host behind it sees plain HTTP, so it would
be asserting something it cannot observe, and a browser caches that assertion
for as long as its `max-age` says. `X-Frame-Options` and
`Content-Security-Policy` govern how a browser renders a *document*, and no
host here serves one. Their API responses are `application/json` or
`application/problem+json` and [§13.5](13-observability.md)'s probes are
`text/plain`, because `MapHealthChecks` uses the framework's default plain-text
writer. A framing or a script policy on a body no browser renders as a document
protects nothing, and both become live questions for whoever serves the
storefront [§4.1](04-solution-structure.md) plans rather than for anything here.
`nosniff` is the one that is not about rendering: it stops a browser
reclassifying a JSON response — including one whose body carries a value the
caller supplied (§10.4, §10.5) — as HTML and executing it.

**It writes from `Response.OnStarting` rather than before `next`, and that is
not a style choice.** `UseExceptionHandler` clears the response before it writes
§10.5's problem body, so a header assigned on the way in is gone from exactly
the 500 where a caller-supplied value is most likely to be reflected — the one
response the header is most worth having on. A callback registered here fires
when the response actually starts, which is after that clear. Position and
timing are two claims, and being outermost settles only the first.

It is `UseSecurityHeaders`, in
`src/BuildingBlocks/Common.Web/SecurityHeadersExtensions.cs`, and its callback
is static with the response passed as state, so it captures nothing per
request:

```csharp
namespace Common.Web;

private const string ContentTypeOptions = "X-Content-Type-Options";
private const string NoSniff = "nosniff";

public static IApplicationBuilder UseSecurityHeaders(this IApplicationBuilder app)
{
    ArgumentNullException.ThrowIfNull(app);

    // The RequestDelegate overload, which allocates nothing per request (ADR-031).
    return app.Use((HttpContext context, RequestDelegate next) =>
    {
        // From OnStarting, because UseExceptionHandler clears the response before writing its body (§10.6).
        context.Response.OnStarting(
            static state =>
            {
                HttpResponse response = (HttpResponse)state;

                // Indexer rather than Append, so the header is never sent twice.
                response.Headers[ContentTypeOptions] = NoSniff;

                return Task.CompletedTask;
            },
            context.Response);

        return next(context);
    });
}
```

Where the line goes is stated with the rest of the pipeline in §4.2:
outermost, above `UseExceptionHandler`, so nothing below it can answer without
the header.

## 10.7 A projection read and its event stream

[ADR-051](adr/ADR-051-the-buyers-order-read-is-a-projection-in-the-bff.md)
decides that a read the BFF serves is served from a projection it owns, with no
synchronous call to the service that owns the facts. In the reference domain
the contract is
[Appendix E.6.10](appendix-e-reference-domain.md#e610-the-buyers-order-read);
this section is the mechanism that contract uses.

**A BFF route needs no gateway change.** §10.2's `web-bff` route already
matches the BFF's whole `/bff/v1` API, and the service's own path repeats its
`/v1` prefix deliberately: §10.2 strips a different prefix to reach each, and
`/api` and `/bff` are the two namespaces that distinction exists to keep apart.
A feature added to the BFF is a service route, its contract and its test.
The one exception is the assistant's `/bff/v1/assistant` paths, which §10.2's
`web-bff-assistant` route sends to a release of their own ([ADR-153](adr/ADR-153-the-deployed-bff-runs-the-assistant-on-a-single-replica-release-behind-its-own-gateway-route-1451-amending-adr-151-and-adr-065.md)).

**The subject is bound from the principal and never from the request** —
§11.4's rule, which §6.5 states for a read in the words that matter here: a
customer a caller could name returns a page of somebody else's history. A row
another subject owns answers **404 rather than 403**, because 403 confirms that
the row exists. A list returns `CursorPage<T>`, save §6.5's exceptions, or
a page that opens with its two members ([ADR-312](adr/ADR-312-the-listing-names-the-query-it-corrected-and-suggests-names-for-a-prefix-2500.md));
pagination is mandatory and cursor-based by default (§6.5, ADR-016), and
`limit` is clamped server-side.

**A status a client switches on is a closed vocabulary**, for the reason §10.5
gives for `Error`'s: the set must be enumerable and stable, and an open set
makes every unknown member a rendering fault met in production.

**A projection fed by several streams ranks, and never overwrites a fact with
whatever arrived later.** Its status is the highest-ranked member it has
absorbed, not the latest, because §9.4 orders nothing between consumers: an
event arriving before one it follows is ordinary, and so is a redelivery.
Ranking is what makes both harmless. A fact its publisher revises is replaced
only by one of a higher rank the publisher mints: a revision
([ADR-324](adr/ADR-324-the-bffs-order-view-takes-an-amended-orders-total-and-lines-at-its-revision-2488.md))
or a payment attempt. A deadline that only moves later is replaced by a later
one, and a confirmation's price breakdown by the placement's
([ADR-416](adr/ADR-416-the-buyers-order-shows-until-when-its-price-is-held-and-the-new-price-put-to-them-3190.md)).
§6.6 ranks its summary's status for the same reason. Its
`UpdatedAt < @OccurredAt` guard over a price cannot be copied here: one
product's timestamps are minted in order by their publisher, while these are
minted by several hosts, and a rank is monotonic without a clock. The projection exposes its staleness
(§6.6) as `asOf`, its own clock at the last write: it says when the projection
last learned something and **not** that nothing has happened since. A write
that only keeps a fact no response returns leaves it where it was. Money is
the server's numbers, an amount and a currency; the client formats and never
computes, which is §10.1's rule against aggregating a figure the client has to
redo.

**A hint is not an authority.** A field computed from a projection that lags
the rule it hints at can read true while the command would be refused, so a
client keeps its handling of the refusal and uses the field to choose what to
offer, never to predict what will be accepted.

**A row no owner has claimed is never returned.** An event that carries an id
and no subject is attributed by joining to a row an event that does carry one
created, and §9.4 does not promise that one did. So the projection inserts on a
missing row rather than dropping the event — §6.6's own remedy — and a row with
no owner is invisible to every caller until an event supplies the subject. An
unattributable row shown to the wrong subject is the one outcome §11.4's rule
cannot absorb, and a best guess does not satisfy it.

**An event stream is a convenience over a read, never a second source.**
[ADR-108](adr/ADR-108-the-buyers-order-has-a-server-sent-event-stream-that-polls-its-row-and-ends-inside-the-deadline-475.md)
adds `text/event-stream` to the same group, matched and stripped as the read
is, with the read's subject rule: **another subject's row, and an unknown one,
answer the same 404 before any stream is opened.** The first event is the row as
it stands, so opening a stream is also a read; later ones are sent when the
row's `asOf` differs from the last one sent, and an event's `id` is that
`asOf`, so a reconnect carrying `Last-Event-ID` is sent nothing until the row
moves. A heartbeat comment serves the proxies that close a connection they see
idle, and a `retry` field has the server and not each client's default pace a
reconnect. The stream ends by itself, after a lifetime inside
`ServiceOptions.OperationTimeout` (§9.7) and so inside every layer above it,
which no gateway route or cluster sets shorter than the edge's own deadline
(`RequestTimeoutTests`), at
once on a terminal status and when the row is gone. A client that wants more
reconnects, and one that missed an event reads the read. Each open stream reads
its one row by key every poll interval and holds nothing between reads, so any
replica serves any stream: the row is shared and the stream is its own whole
state. The gateway's `authenticated` limiter (§10.3) counts each connect as a
request, which bounds how often a subject may reopen one, and the BFF's own
concurrency limit bounds how many one subject holds open at once, refusing the
next with a 429 (§10.5,
[ADR-222](adr/ADR-222-the-buyers-order-event-streams-are-bounded-per-subject-by-a-concurrency-limit-2166-item-4.md)).

## 10.8 A client-supplied file

[ADR-106](adr/ADR-106-an-s3-compatible-object-store-for-product-images-the-bff-issues-a-pre-signed-upload-url-472.md)
decides that the bytes of a client-supplied file the platform keeps go from the
client to an S3-compatible store and through no service. In the reference
domain the contract is
[Appendix E.6.11](appendix-e-reference-domain.md#e611-the-product-image-upload);
this section is the rules that make such a file safe to publish. A frame of the
fridge scan is no such file: the BFF reads it in memory and drops it with its
request
([ADR-369](adr/ADR-369-a-customer-scans-their-fridge-frame-by-frame-and-no-photo-is-stored-or-enters-a-conversation-2511.md)).

**The request names a type from a closed list and a size, and the server
chooses everything else.** A type that is a document able to carry script is
deliberately absent, and nothing argues it back in. The key is minted by the
BFF and the client never supplies a path segment. The signature covers the
method, the key, the content type and the length, so the URL cannot be reused
for a different object or a larger body, and a value outside either bound is
§10.5's validation 400. A pre-signed `PUT` cannot make the store
inspect what arrives, which is why the next rule exists.

**Attaching takes the key and never a URL.** The service that owns the
attaching record checks that the key sits under the caller's own prefix, reads
the object's first bytes and refuses one whose signature does not match its
stored type, then copies it inside the store to a destination key derived from
the source key, so a retried attach copies to the same place. The copy has a
fixed `Content-Type` and cache header, and the client's object metadata is
discarded. Trust in the key is the trust in the BFF's issue of it, and the
prefix check is what stops one subject attaching another's upload. **A key that
cannot be attached is a 422, and each refusal has its own code** — a key of the
wrong shape or prefix, a key with no object behind it, and an object that
disagrees with its type, is replaced between the read and the copy, or has no
version the copy can be held to — none of which stores anything. The copy is
conditional on the version the read saw, so bytes put again after the check
are never published.

**An upload that is never attached is expired, not swept.** The upload prefix
carries a lifecycle rule set by the deployment and stated in the chart's
values, and the published prefix has none.

**The store has two credential pairs and neither is the other's.** The BFF's
can write under the upload prefix and nothing else; the attaching service's can
read it and write the published prefix. Neither can list a bucket or delete.
Compose's local store, its credentials and the chart's store values follow
[§14.1](14-local-development.md), [§15.4](15-cicd-deployment.md) and
`docs/secrets.md`'s exception table, and the local store holds each pair to a
policy that allows the writes and reads above and nothing else. A deployed
store is run outside this repository, so holding it to the same sentence is the
deployment's to do, and `object-store.yml` checks that it has, in a deployment
that has opted in
([ADR-110](adr/ADR-110-the-deployed-object-store-is-checked-between-rollouts-985.md)):
each pair is asked to delete and to list on a daily schedule, and a store that
allows either fails the run. The BFF's pair first writes an empty object under
the upload prefix and the attaching service's reads it back, and a store that
refuses either fails the run too, since only an allowed request tells the
bucket the pairs are granted on from one that grants them nothing
([ADR-148](adr/ADR-148-the-object-store-check-writes-a-sentinel-with-the-bffs-pair-and-reads-it-back-with-catalogs-1221.md)).
The BFF's pair is then asked to write under the published prefix, and a store
that does not refuse it fails the run; the write is signed over a body it never
sends, so a store that wrongly allows it stores nothing
([ADR-215](adr/ADR-215-the-object-store-check-asks-the-bffs-pair-to-write-under-products-and-must-be-refused-2166-amending-adr-110.md)).

**The file is served by the store, or a CDN in front of it, from the published
prefix alone.** It is not served through the gateway, because the gateway would
then carry the bytes ADR-106 keeps out of every service. The fronting layer sets
`X-Content-Type-Options: nosniff` ([§10.6](#106-response-security-headers)), as
that section's reasoning requires of whoever serves content a caller supplied;
a repository can state this and cannot enforce it, so the local edge's header is
read by a test.

## 10.9 A per-subject resource

[ADR-107](adr/ADR-107-the-bff-keeps-a-customers-saved-delivery-address-and-an-erasure-deletes-it-473.md)
decides that the BFF keeps a resource of which each subject has one. In the
reference domain that is the saved delivery address, whose contract is
[Appendix E.6.12](appendix-e-reference-domain.md#e612-the-saved-delivery-address);
this section is the shape of any such resource, and of one of which a subject
keeps several
([ADR-272](adr/ADR-272-a-customer-keeps-several-saved-addresses-each-with-its-delivery-details-2504-amending-adr-107.md)).
A resource the dependent write checks and ends is not one of these, though each
subject has one: in the reference domain that is the cart, whose contract is
[E.6.17](appendix-e-reference-domain.md#e617-the-cart)
([ADR-349](adr/ADR-349-the-cart-is-a-module-inside-ordering-priced-as-the-order-is-and-named-by-its-version-2501.md)).

**The path is singular, because a subject has one resource and no id to name.**
The subject is the principal's (§11.4) and no request names one, so there is no
route to another subject's resource and no 403 to confirm that one exists. A
`PUT` replaces whatever was saved and answers with the resource as stored; a
`GET` answers it, or 404 with a code when the caller has saved none, has deleted
it, or was erased — three states a client cannot and need not tell apart; a
`DELETE` answers 204 whether or not there was one to delete. A `PUT` and a
`DELETE` repeated leave the state the first left (§8.5).

**Where a subject keeps several, the path is plural and the client mints the
id.** `PUT` and `DELETE` name one item, with the semantics above, so a save
whose reply was lost is repeated without an idempotency key. The row's key
begins with the subject, so an id is unique within one subject's items and
another's names nothing in them. The number a subject keeps is bounded by the
save, so the `GET` answers them all, unpaged by
[§6.5](06-cqrs.md)'s exception and empty where there are none, and a `PUT` under
a new id past the bound is §10.5's 422 with a code.

**A field the dependent write takes is validated by the rule that write applies
and by no more**, so a value that saves is one that write accepts. A field it
does not take is held to bounds of the resource's own. A format no value set
shares is never checked, and a value outside the rule answers §10.5's
validation 400, which names the field and never repeats the value.

**A prefill is an input to nothing.** The dependent write still carries the
value in its own request and its contract does not change, so a saved value that
has gone stale cannot redirect a write the subject did not confirm. No service
reads it.

**Retention and erasure are written beside the creation.** A row has no
window: it lasts until the subject replaces or deletes it, or an erasure request
deletes it (§11.7). The BFF's handler for `PersonalDataDeleteRequested` deletes
each of the subject's rows in the transaction that deletes their other rows and
counts it in the request's audit row, unless it was saved under that request
([ADR-135](adr/ADR-135-a-saved-address-carries-the-erasure-requests-its-customer-was-already-under-when-it-was-saved-1172-amending-adr-107.md)),
and does nothing for a copy of a request whose audit row it already holds
closed
([ADR-139](adr/ADR-139-an-erasure-check-asks-no-request-that-closed-before-its-data-left-the-owner-882.md));
the BFF was already one of the holders an erasure
request waits on
([ADR-092](adr/ADR-092-privacy-is-a-seventh-service-and-its-responder-set-is-fixed-when-a-request-is-raised.md)),
so the responder set does not change. The value is never a log attribute, a span
attribute or part of an exception's message (§13.4).

## 10.10 A write forwarded to the owning service

[ADR-117](adr/ADR-117-a-devices-push-token-is-a-contact-notifications-owns-registered-through-the-bff-and-erased-with-its-subject-474.md)
decides that a client registers a contact through the BFF and that the service
that sends to it owns the row. In the reference domain that is a device's push
token, whose contract is
[Appendix E.6.13](appendix-e-reference-domain.md#e613-the-device-registration);
this section is the forwarding.

**The subject is the caller's**, taken by the owning service from the access
token the BFF forwards, and no request names one. A write carries the client's
own counter, raised before every request, and an out-of-order write answers
§10.5's 409 with a `code` and the counter the row holds, so the client sets its
counter one past it and sends its present state again. A write the owning
service does not order against the row, such as a sign-out that names another
subject's live one, is told no counter
([ADR-121](adr/ADR-121-a-sign-out-above-a-cleared-device-row-moves-its-sequence-whoever-sends-it-and-an-invalid-token-answer-keeps-the-row-1034-474.md)).
A route that is `Convergent` ([§8.5](08-caching-redis.md)) takes no idempotency
key.

**A contact outlives the session that registered it**, so one route,
`DELETE /bff/v1/devices` in the reference domain, clears every row of the
caller's, names none and so carries no counter
([ADR-427](adr/ADR-427-a-customer-signs-every-device-out-at-once-and-a-registration-outlives-its-session-until-they-do-3014-amending-adr-117.md)).
The rows a subject may add in a day are bounded, and one past the bound answers
§10.5's 429 with a `code`
([ADR-426](adr/ADR-426-a-customer-adds-a-bounded-number-of-new-installations-a-day-3014-amending-adr-117.md)).

**The BFF refuses a malformed request before the hop**, with §10.5's 400 naming
the field and never repeating the value, and the owning service checks the same
shapes again, because the BFF is not all that can reach its method. A value that
does not bind as the type it should be is §10.5's unreadable-request 400
instead.

**One hop, under the caller's own token.** The BFF calls the owning service's
API host over gRPC ([§9.7](09-messaging.md)), with the inbound `Authorization`
header copied unchanged and no client-credentials handler, so no credential the
BFF holds can act for anybody else ([§11.5](11-identity-authorization.md)). The
callee refusing a token the BFF has already validated is a 500, as the pricing
hop's callee refusing the BFF's own is, and its unavailability is §10.5's 503. A
reply the `.proto` forbids is a 500, by §9.7's sixth rule. The cluster half is
[ADR-118](adr/ADR-118-notifications-gains-an-api-host-for-device-registration-and-preferences-and-the-push-adapters-stay-in-the-worker-474.md)'s,
where the hop is an edge
[ADR-065](adr/ADR-065-every-workload-is-fenced-by-a-default-deny-networkpolicy.md)'s
table admits.

**Retention and erasure are the owner's** (ADR-117). The value is never a log
attribute, a span attribute or part of an exception's message
([§13.4](13-observability.md)).

## 10.11 A versioned write under a precondition

[ADR-120](adr/ADR-120-channel-preferences-are-a-consent-journal-notifications-keeps-per-subject-topic-and-channel-and-an-erasure-anonymises-it-474.md)
decides that a record of a subject's own acts is a journal kept by the service
that acts on it, and that the journal is the consent record. In the reference
domain that is the notification preferences, whose contract is
[Appendix E.6.14](appendix-e-reference-domain.md#e614-the-notification-preferences);
the hop is §10.10's.

**A write carries one precondition**: `If-Match` with the entry's `version` as
a strong entity tag, or `If-None-Match: *` for an entry the read showed with
none. It answers 200 with the entry as it now stands and an `ETag` carrying its
new version, both when the owning service appends and when the request repeats
the write before it. **A write that lost a race** answers §10.5's 412 with a
`code`, a member holding the entry as it now stands and that entry's `ETag`
when it has one, so
the client shows that state and asks again, and a decision made on one device
never undoes one made on another. The route is `Convergent` (§8.5), so it takes
no idempotency key.

**The BFF refuses a malformed precondition before the hop**: none, or both; an
`If-None-Match` other than `*`; an `If-Match` that is not one strong tag holding
a version, so a
weak tag, a list and `*` are refused. The owning service decides, under the lock
its append takes, whether the precondition held.

**One hop under the caller's own token, as §10.10's.** The owning service
records the token's `azp` claim as the client each entry was written through,
and a reply its `.proto` forbids is a 500, by §9.7's sixth rule.

**What is sent is decided at the send, not at the write**: the send pass reads
the requirement, the newest entry or the default when it makes a send, and the
record of the send names the entry it was decided under. A send whose intent
committed before a withdrawal is still made, and resent under that intent until
it ends, without being decided again
([ADR-123](adr/ADR-123-a-send-is-decided-once-by-the-pass-that-commits-its-intent-and-a-resend-under-that-intent-is-not-decided-again-1041-474.md)).
Retention and erasure are ADR-120's.

---

[← §9 Messaging](09-messaging.md) · [Index](README.md) · [§11 Identity →](11-identity-authorization.md)
