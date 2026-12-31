# Helm charts

§15.3 is the specification; this file is how to run what it specifies. Where
the two disagree, the chapter wins.

A chart per deployable and an umbrella that installs them together. A service
can be rolled on its own — which is what §15.1's per-service path filters
produce — and an environment can be stood up whole.

```
common/            the library chart: every template, once
catalog/           ┐
inventory/         │ Chart.yaml + values.yaml + one-line templates that include
payments/          │ the library's. The values ARE the per-service decisions.
shipping/          │ A chart whose host registers a capability unconditionally
notifications/     │ carries one template more: the guard on it.
privacy/           │
receipts/          │
exchange/          │
web-bff/           ┘
notifications-api/ the same, with no migrate-job.yaml: the worker's chart
                   migrates the schema it reads, and is rolled first (ADR-118)
payments-worker/   the same on the payments chart's schema, a worker with no
                   Service and no broker, rolled in place because nothing
                   arrives at it for a rung to judge (ADR-250)
web-bff-assistant/ the same over web-bff's image and schema, one replica under
                   Recreate with the model provider on, rolled in place and
                   never up the canary ladder (ADR-153)
ordering/          the same, plus price-hold.yaml, the rules on how long a price
                   is held, which it reads while it runs (ADR-418)
gateway/           the same, plus templates only this chart carries:
                   edge-config.yaml, the two keys no service has (§15.3),
                   own-routes.yaml, the routes a deployment adds (ADR-280),
                   and route-switch.yaml, the routes switched off (ADR-119)
platform/          the umbrella — one dependency per service chart and no
                   values of its own
smoke.sh           renders every chart and the umbrella and asserts what
                   comes out
smoke/             what it asks of one service's charts alone, a file a
                   service; `tools/remove-service` takes the file with the
                   service, so a general case is aimed at the gateway's or
                   the BFF's chart
```

## Setup is one command per chart

`Chart.yaml`'s `file://../common` dependency resolves from disk, so this needs
no network and no chart repository:

```bash
helm dependency update deploy/helm/catalog     # and each other service chart
helm dependency update deploy/helm/platform    # after the service charts
```

Order matters: a service chart must already hold `commerce-common` in its own
`charts/` before the umbrella packages it, or the umbrella renders a subchart
whose library templates are missing. `smoke.sh` does both, in that order.

> **Editing `common/` and then rendering renders the OLD template.**
> `helm dependency update` copies the library chart into each dependant's
> `charts/` as a tarball, and `helm template` reads the tarball — so a change
> to `common/templates/` is invisible until the dependency is resolved again.
> There is no warning; the render simply succeeds with the previous version.
> `smoke.sh` re-resolves on every run and is therefore never wrong about this,
> which is exactly why an ad-hoc `helm template` can be.

`charts/` and `Chart.lock` are ignored rather than committed, and `.gitignore`
argues why.

## Rendering and installing

Every chart refuses to render without an image tag. That is the point:

```bash
$ helm template catalog deploy/helm/catalog
Error: execution error at (catalog/charts/commerce-common/templates/_helpers.tpl:…):
image.tag is required and values.yaml leaves it empty on purpose: a deploy that
cannot name its image must fail rather than roll something nobody chose (§15.3).
```

So a render always carries one:

```bash
helm template catalog deploy/helm/catalog --set-string image.tag="$SHA"

helm upgrade --install catalog-api deploy/helm/catalog \
    --namespace commerce --timeout 20m --set-string image.tag="$SHA"
```

`notifications-api` is installed at the tag the `notifications` release
already serves, because the two roll in lockstep and the rollout refuses the
worker's next tag otherwise
([ADR-122](../../docs/backend-architecture/adr/ADR-122-notifications-two-hosts-roll-in-lockstep-so-a-migrations-previous-release-is-the-one-both-hosts-run-1038.md)).
`payments-worker` is installed at the tag `payments-api` serves on the same
terms (ADR-250).
`web-bff-assistant` is installed at the tag `web-bff` serves on the same
terms, and the rollout upgrades it in place rather than through a canary
([ADR-153](../../docs/backend-architecture/adr/ADR-153-the-deployed-bff-runs-the-assistant-on-a-single-replica-release-behind-its-own-gateway-route-1451-amending-adr-151-and-adr-065.md)).

A tag can be overwritten in the registry, so a render can also pin the bytes:
`--set-string image.digest=sha256:…` and `image.migratorDigest=sha256:…` turn
each reference into `…:<tag>@sha256:…`, and anything but a sha256 digest is
refused. The rollout passes both, with `image.registry`, from the digest it
verified ([ADR-109](../../docs/backend-architecture/adr/ADR-109-images-are-pushed-to-ghcr-signed-and-attested-by-digest-on-main-and-the-rollout-verifies-them-before-helm-438.md),
[ADR-081](../../docs/backend-architecture/adr/ADR-081-a-workload-image-may-be-pinned-by-digest-and-the-rollout-pins-it-once-a-registry-exists.md)).

**`--timeout` is not tuning, and leaving it off puts a §13.6 alert outside the
window it watches.** Helm always blocks on a hook — `--wait` governs the
release's own resources, never this — so the migration Job (§7.4) gets whatever
`--timeout` allows, and the default is **5 minutes**. §13.6's
`MigrationJobFailed` has a second branch for a Job that is *stuck*: unfinished
for more than 900 seconds, plus `for: 1m`, so it needs **16 minutes** before it will
page. At the default those two never overlap. Helm gives up first, and a Job
that then succeeds at, say, eight minutes is a finished one with nothing having
fired — a failed release and no alert.

Two numbers, and the deploy is the one that moves. Pinning the alert under five
minutes instead would page on a migration that is merely slow, on a deploy that
was going to fail anyway; §13.6's threshold is deliberately "well past any
migration this platform has". So the deploy window is set to outlive it, and
**20m > 16m is the whole constraint between them** — change one and the other
has to follow. The stuck age is bounded from below as well: the migrator's
`MigratorCommandTimeout.Seconds` is sized so the Job's attempts fit under it
([ADR-184](../../docs/backend-architecture/adr/ADR-184-migrations-run-under-a-raised-command-timeout-1644-adding-to-adr-007.md)).

The umbrella takes a tag per subchart, because §15.1 builds and deploys per
service — a change under `src/Services/Catalog` rebuilds Catalog alone, and
every other subchart must keep the tag it is already running. Notifications'
two charts take one tag, because one filter builds all three of its images,
and the BFF's two take one, because they run one image (ADR-153):

```bash
helm upgrade --install platform deploy/helm/platform \
    --namespace commerce \
    --timeout 20m \
    --values environments/staging.yaml \
    --set-string catalog.image.tag="$CATALOG_SHA" \
    --set-string ordering.image.tag="$ORDERING_SHA" \
    --set-string inventory.image.tag="$INVENTORY_SHA" \
    --set-string payments.image.tag="$PAYMENTS_SHA" \
    --set-string payments-worker.image.tag="$PAYMENTS_SHA" \
    --set-string shipping.image.tag="$SHIPPING_SHA" \
    --set-string notifications.image.tag="$NOTIFICATIONS_SHA" \
    --set-string notifications-api.image.tag="$NOTIFICATIONS_SHA" \
    --set-string privacy.image.tag="$PRIVACY_SHA" \
    --set-string receipts.image.tag="$RECEIPTS_SHA" \
    --set-string exchange.image.tag="$EXCHANGE_SHA" \
    --set-string gateway.image.tag="$GATEWAY_SHA" \
    --set-string web-bff.image.tag="$BFF_SHA" \
    --set-string web-bff-assistant.image.tag="$BFF_SHA"
```

**Payments' provider address is required and is deliberately NOT on that command
line.** The chart ships no default a cluster could use — §3.2's provider is a
real third party and Compose's simulator is not one — so the render is refused
until an environment names it, and the values file is where it belongs.
Shipping's carrier address and its two retention windows are the same case for
the same reason — a third party's address and a jurisdiction's statute are facts
about one deployment, and ADR-053 says a window is refused rather than guessed.
Receipts' fiscal channel, the seller its receipts name and how long it keeps
them are the same case (ADR-357, ADR-053), and the seller's tax id is quoted
there, since YAML reads bare digits as a number; the chart refuses one.
A second fiscal channel is a name under `fiscal.channels`, with a `baseUrl` and
an `apiKeySecretRef` of its own, and `fiscal.byPaymentChannel` says which
payment channels' sales go to it (ADR-363).
Exchange's ERP is the one address left out rather than required: with
`erp.baseUrl` empty its host exchanges nothing, and with one the chart requires
`erp.seller` too (ADR-368).
Notifications' relay, sender and relay user, its push providers' ids once an app
names their platform, Keycloak's admin base, and its language set, zone and
windows are the same case: the relay and the push providers are processors the
deployment chooses, and the rest are facts about where it runs (ADR-053), and
the language set is a list, which is the other reason it belongs in a values
file rather than behind `--set-string`'s comma.

`--set-string` is the wrong door for it, and this is the hazard
`.github/workflows/deploy.yml` already spells out for the image tag: Helm
parses the value with `strvals`, where **a comma separates assignments**. A
tag survives that because `commerce.tag`'s alphabet has no comma and the
workflow validates it before Helm sees it; a URL path may legitimately carry
one, so `https://psp.example/region,blue` is not one assignment but two — and
the second is whatever follows the comma. Escaping would work and would have
to be remembered at every call site. A values file is parsed as YAML and has
no such rule.

**The values file is not optional in that command**, and leaving it out is a
render failure rather than a default: the gateway ships
`ingress.trustedNetworks: []` on purpose, so an environment has to name its own
ingress CIDRs before anything templates. That is the point — see *Defaults that
must stay absent* below — and it is why this example carries the argument
rather than an illustrative CIDR that would be wrong in every cluster but one.

```yaml
# environments/staging.yaml — not in this repository; it belongs wherever the
# environment is described, because its contents are facts about one cluster.
gateway:
  ingress:
    host: api.staging.example.com
    trustedNetworks: [ "10.42.0.0/16" ]   # the ingress controller's pod CIDRs
  networkPolicy:
    # ADR-065: the peers outside the namespace are this cluster's to state,
    # and every chart takes its own; a capability with none fails the render.
    # A port is matched at the peer's pod, so a peer behind a Service that maps
    # its port states the pod's: `identity: { port: 8443, to: [ … ] }`.
    ingressController:
      from: [ { namespaceSelector: { matchLabels: { kubernetes.io/metadata.name: ingress-nginx } } } ]
    identity:
      to: [ { ipBlock: { cidr: "203.0.113.0/28" } } ]   # the identity provider's published range
ordering:
  networkPolicy:
    identity: { to: [ { ipBlock: { cidr: "203.0.113.0/28" } } ] }
    database: { to: [ { ipBlock: { cidr: "10.60.0.0/24" } } ] }
    redis:    { to: [ { ipBlock: { cidr: "10.61.0.0/24" } } ] }
    broker:   { to: [ { namespaceSelector: { matchLabels: { kubernetes.io/metadata.name: messaging } } } ] }
    pricing:  { to: [ { ipBlock: { cidr: "198.51.100.0/28" } } ] }   # the pricing service's published range
  pricing:
    service:
      # ADR-347's pricing service, a connector serving the neutral protocol,
      # where a deployment has one; its key is ordering-pricing. The rollout
      # holds it empty while either track predates its reservations (ADR-348,
      # ADR-352).
      baseUrl: https://pricing.staging.example.com/
payments:
  paymentProvider:
    # §3.2's provider, per cluster. An absolute HTTPS address;
    # `commerce.requireUrl` says what the chart refuses.
    baseUrl: &psp https://psp.staging.example.com/
payments-worker:
  paymentProvider:
    # The same address, which the reconciliation asks (ADR-252).
    baseUrl: *psp
shipping:
  carrier:
    # §3.2's carrier, per cluster. Compose's simulator is never a cluster's.
    baseUrl: https://carrier.staging.example.com/
  jurisdiction:
    # ADR-053: the windows are the deployment's to state, and the chart ships
    # neither, so a render without both is refused.
    addressRetention: "30.00:00:00"
    trackingRetention: "90.00:00:00"
notifications:
  mail:
    # The relay this deployment submits to, a processor with a country
    # (ADR-053). Its password is the notifications-mail Secret.
    host: smtp.staging.example.com
    from: "Commerce <no-reply@staging.example.com>"
    userName: notifications
  sms:
    # ADR-270's provider, a connector serving the neutral protocol; its key
    # is notifications-sms. The rollout holds it empty while either track
    # predates SMS (ADR-126).
    baseUrl: https://sms.staging.example.com/
    fallback:
      # ADR-296's second provider, its key notifications-sms-fallback; held
      # empty while either track predates the hand-on (ADR-297).
      baseUrl: https://sms-two.staging.example.com/
  push:
    # ADR-117's apps; the BFF states the same list, so every token it
    # registers has a provider here.
    apps: &apps
      - { appId: com.example.shop, platform: fcm }
      - { appId: com.example.shop.ios, platform: apns }
  fcm:
    # Required while an app names fcm; its key is notifications-fcm.
    projectId: commerce-staging
    clientEmail: notifications@commerce-staging.iam.gserviceaccount.com
  apns:
    # Required while an app names apns; its key is notifications-apns.
    teamId: ABCDE12345
    keyId: FGHIJ67890
  contactSource:
    # Keycloak's admin base; its realm is the authority's, which the chart
    # refuses to differ.
    baseUrl: https://id.example.com/
  jurisdiction:
    # ADR-053: the deployment's to state, and the chart ships none of them.
    languages: [ "en", "kk", "ru" ]
    timeZone: Asia/Almaty
    logRetention: "2190.00:00:00"
    contactRetention: "30.00:00:00"
    orderRetention: "90.00:00:00"
    consentRetention: "2190.00:00:00"
    # ADR-120's duties, which take no preference; [] states none.
    required: &required
      - order-placed/email
      - order-confirmed/email
      - order-packed/email
      - order-cancelled/email
      - payment-declined/email
      - payment-refunded/email
      - shipment-dispatched/email
      - shipment-delivered/email
      - receipt-issued/email
notifications-api:
  jurisdiction:
    # The same list, which the API host reads to show and refuse a duty.
    required: *required
receipts:
  fiscal:
    # ADR-357's channel, a connector serving the neutral protocol; its key is
    # receipts-fiscal. Compose's simulator is never a cluster's.
    baseUrl: https://fiscal.staging.example.com/
    sellerName: "Example Shop"
    sellerTaxId: "000000000"
  jurisdiction:
    receiptRetention: "1825.00:00:00"
exchange:
  erp:
    # ADR-368's connector, for a deployment that has an ERP; its key is
    # exchange-erp. The seller is the one its products are sold by.
    baseUrl: https://erp.staging.example.com/
    seller: 0199e0a0-0000-7000-8000-000000000001
web-bff:
  push:
    # The same apps, which a registration must name (ADR-117).
    apps: *apps
web-bff-assistant:
  push:
    # The same again: the BFF's second chart runs the same host (ADR-153).
    apps: *apps
```

## The first install is by hand, once per workload

The rollout (`.github/workflows/deploy.yml`) upgrades a workload's release and
never installs it; the one release it installs is the canary,
`<workload>-canary`, which takes the installed release's values. Its first
cluster read is `helm get values` on the release named for the workload
(§15.1), because the stable track's image, ADR-122's revision checks and
ADR-125's shared values are all read from what is installed, and every later
upgrade carries that release's own overrides forward. A workload that was
never installed has none of it, so its dispatch fails at that read, after the
signature check and before anything is scaled or upgraded. A first-install
branch in the workflow would have to skip each of those checks, in a job that
holds no cluster credential yet and so could not exercise it.

So each workload is installed once by hand, into the cluster the `production`
Environment's rollout is for, as its own release named for the workload and
never through the umbrella (*Mixing the two install modes* below).
`py -3.14 deploy/canary/canary.py chart --workload <workload>` prints its
chart, and the image is pinned as the rollout pins it:

```bash
helm upgrade --install "$WORKLOAD" "deploy/helm/$CHART" \
    --namespace commerce --timeout 20m \
    --values environments/production/"$WORKLOAD".yaml \
    --set-string image.registry="$REGISTRY" \
    --set-string image.tag="$SHA" \
    --set-string image.digest="$DIGEST" \
    --set-string image.migratorDigest="$MIGRATOR_DIGEST"   # with a migrator
```

The values file is that environment's block for the chart, shaped as the
staging file above is but lifted to the top level, since a per-service release
reads no subchart key. Whatever it states becomes the release's overrides,
which every rollout after it keeps.

The order is the descriptors' `migratedBy` (`deploy/canary/deployables/`):

1. Every workload that migrates its own schema, in any order.
2. `notifications-api` after `notifications`, at the same tag: the worker's
   hook migrates its schema, and the rollout refuses it at any other revision
   (ADR-122).
3. `payments-worker` after `payments-api`, at the same tag, for the same
   reason (ADR-250). It rolls in place and climbs no rung. The channels its
   `sharesValues` names equal `payments-api`'s (ADR-125).
4. `web-bff-assistant` after `web-bff`, at the same tag: one image on one
   schema (ADR-153), which `web-bff`'s hook migrates, so the two roll in
   lockstep as §15.3's two hosts on one database do (ADR-122). The values its
   `sharesValues` names equal the main release's (ADR-125).

From then on a new image or chart is a dispatch of the rollout. A change to the
release's own values is not, since the rollout keeps the values it finds: it is
a `helm upgrade` of the installed release at the tag it runs
([ADR-348](../../docs/backend-architecture/adr/ADR-348-the-pricing-service-is-a-chart-value-the-rollout-holds-empty-until-both-tracks-ask-it-2493.md)).

## A payment channel's notifications

A channel reports what became of a payment by calling Payments, and that
call is not the gateway's: `payments-admin` forwards `GET` alone, and
`payments-refund` one other path
([ADR-241](../../docs/backend-architecture/adr/ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)).
Whatever delivers it in a deployment, a connector that speaks a real
provider's dialect or an ingress of the deployment's own, is a workload
ADR-065's fence must be told about, so Payments' `networkPolicy.ingressFrom`
gains it beside the gateway:

```yaml
payments:
  networkPolicy:
    ingressFrom:
      - { workload: gateway, port: http }
      - { workload: psp-connector, port: http }
  paymentProvider:
    notificationSecretRef: { name: payments-provider, key: notification-secret }
```

A deployment with more than one channel states `paymentProvider.channels`
instead, a map by channel name, and `paymentProvider.defaultChannel` for the
one a new intent opens on; each entry takes `baseUrl`, `apiKeySecretRef`, and
the optional `notificationSecretRef`, `notificationSecretPreviousRef`,
`returnUrl`, `description` and `locale`. The flat keys, those three texts
among them, render the one channel `default`; the flat address, a flat
notification reference or a flat text stated beside the map is refused, and
a flat key reference is ignored.
`networkPolicy.paymentProvider` opens the port each address dials. A
channel's name is the host's, but for `__` and a
`_` at either end, which the chart refuses (ADR-251).

**`payments-worker` states the same channels**, because its reconciliation
asks each payment's own channel and cannot ask one it was not given (ADR-252).
The rollout refuses either release while the two differ in `baseUrl`,
`channels`, `defaultChannel` or `apiKeySecretRef` (ADR-125), so a channel
added, changed or removed is stated in both releases' values, the
notification references inside the map included; the flat ones are the API's
alone:

```yaml
payments:
  paymentProvider: &channels
    defaultChannel: card
    channels:
      card:
        baseUrl: https://psp.example.com/
        apiKeySecretRef: { name: card-psp, key: api-key }
        notificationSecretRef: { name: card-psp, key: notification-secret }
        returnUrl: https://shop.example.com/return
        locale: en
payments-worker:
  paymentProvider: *channels
```

A release installed from a chart that shipped no `channels` or
`defaultChannel` holds neither path, which is not the empty default the
other would roll with, so the first rollout of either is refused. Stating
`channels: {}` and `defaultChannel: ""` in the other release's values, where
it is on the flat form, settles it for both.

A channel collected on delivery is `kind: on-delivery` and its
`notificationSecretRef`, which is required there, and the chart refuses an
address, a key or a presentation setting beside it. It dials nobody, so it
opens no port, and whatever reports its collections is admitted by
`networkPolicy.ingressFrom` as above
([ADR-271](../../docs/backend-architecture/adr/ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md)):

```yaml
payments:
  paymentProvider: &channels
    defaultChannel: cash
    channels:
      cash:
        kind: on-delivery
        notificationSecretRef: { name: cash-reports, key: notification-secret }
payments-worker:
  paymentProvider: *channels
```

A channel that is being retired, or that customers are not to choose, states
`offered: false` in the map and keeps everything else it states. Payments
already open on it go on; `GET /v1/payments/channels` leaves it out, and a new
payment on it is declined. The default channel cannot be one, so
`defaultChannel` is moved first or in the same change, and the chart accepts
`true` or `false` alone
([ADR-435](../../docs/backend-architecture/adr/ADR-435-a-payment-channel-may-be-kept-for-its-open-payments-alone-3242.md)).
A captured payment still needs its channel for a refund, so the entry is
removed only once nothing on it will be refunded or is still to be collected.

The secret is a reference, as the provider's key is, and
[`docs/secrets.md`](../../docs/secrets.md) has its rotation, which is the
one credential here a restart does not finish.

## What is deliberately not here

- **Secrets.** External Secrets Operator owns every `Secret` these charts name
  (§15.4); a chart that templated a connection string would put a password into
  `helm get values` and into every diff of this repository. The charts
  reference; they never create.
- **`Namespace` objects.** `--namespace` and `--create-namespace` are the
  installer's decision, and a chart that created one would fight whatever
  manages the cluster's namespaces.
- ~~**Redis connection strings.**~~ **They joined, and this entry is kept
  rather than deleted because the reason it gave is the rule.** §15.4's
  inventory requires them once a host **calls `AddRedisConnections`** — not
  once it reads a cache, which is what this line said until a review caught it:
  the helper reads both connection strings eagerly, and §8.5's store reads the
  *coordination* instance, which is not a cache. §8.5's PR made Catalog and
  Ordering the first callers of that helper, so both charts now carry
  a `redis:` block and `_helpers.tpl` renders the two `secretKeyRef`s. A
  reference to a Secret that does not exist is still a pod that never starts —
  which is why they joined with the PR whose code reads them rather than
  earlier, exactly as §14.1's Compose blocks say.
- **A hostname as a peer.** A third party is a peer by the address ranges it
  publishes, because the core API has no hostname peer; a plugin's own
  hostname policy is the deployment's to layer on top, and none is rendered
  here. Whether the cluster's network plugin enforces any of it is a
  fact about the cluster the render cannot see.
- ~~**`readOnlyRootFilesystem`.**~~ **It joined once it was tested, which is
  what this entry asked for.** Every host and migrator ran read-only in the
  Compose stack, migrated, went healthy and walked an order to delivered, so
  every container now sets it, with an `emptyDir` at `/tmp` for the runtime's
  diagnostic socket, and every pod meets Pod Security "restricted"
  ([ADR-082](../../docs/backend-architecture/adr/ADR-082-every-pod-meets-pod-security-restricted-with-a-read-only-root-filesystem.md)).
  `runAsNonRoot` asserts what the image already does: UID 1654, measured off
  the base image's own config.
- **A canary that anyone has watched split traffic.** Since PR-25 the gate
  renders the canary track of every chart and asserts what comes out — that its
  pods still carry the `app.kubernetes.io/name` the *stable* Service selects
  on, that the two Deployments select on different tracks, that the canary
  renders no Service, Ingress, HPA or PodDisruptionBudget, and that each track
  declares its own `deployment.track`. Every one of those is a claim about a
  manifest. Whether kube-proxy's spread of **connections** approximates the
  replica ratio under keep-alive or HTTP/2 is a claim about a cluster, and
  [ADR-022](../../docs/backend-architecture/adr/ADR-022-the-canary-is-a-second-release-weighted-by-replicas.md)
  records it as owed.
- **A cluster.** `smoke.sh` renders and greps; it never applies. Schema
  validation against a live API server is a deploy-time gate, but for the
  throwaway cluster `tools/cluster` installs the charts on (§15.1). These
  gaps live on that side of the line and none of them can be rendered — listed
  rather than counted, because the count was two when this was written:
  - **Mixing the two install modes.** One release owns a *resource* — Helm
    stamps `meta.helm.sh/release-name` on everything and these charts render
    fixed names, so the umbrella and a per-service release cannot both own
    `catalog-api`; whichever installs second is rejected, in either order. Not
    one release per namespace: production is several per-service releases
    sharing one, which is fine because they own disjoint objects. §15.1's
    per-service pipeline is what production uses; the umbrella stands an
    environment up whole. The conflict is an API-server error at install
    time.
  - **A whole capability override at deploy time.** The templates refuse a
    HALF override — disabling a capability whose settings are still present —
    and clearing both together is two values, which no template can tell from a
    chart that never had them. The gate closes the committed path by checking
    each chart against the code it deploys; an ad-hoc `--set` on the command
    line is outside a render-time gate's reach. A `chart:` capability block is
    the real fix and is deferred to its own change.
  - **Secret rotation does not roll pods.** `secretKeyRef` values are
    snapshotted when a container starts, and External Secrets rotating the
    underlying Secret changes no chart value — so the checksum is unchanged
    and nothing restarts. **A rotation is not complete until the consuming
    workloads have been restarted**, before the old credential is revoked.
    Closing it properly is PR-24's secrets work, and §15.3 names it as owed.

## The gate

```bash
bash deploy/helm/smoke.sh          # HELM=/path/to/helm if it is not on PATH
```

**Every deliberate defect run through it but one turned a green run red**, and
`smoke.sh`'s own refusal cases keep many of them — a renamed Service, a CPU
limit, a grace period back at the Kubernetes default, a dropped hook annotation,
a connection string moved into a ConfigMap, a second chart growing client
credentials, an `envFrom` naming a ConfigMap nothing renders, a rollout checksum
that missed the gateway's own, a Service publishing only its first port, a chart
renumbering the port its callers dial, a fifth chart the gate never looked at,
an Ingress with no backend, an Ingress with no TLS, a blank CIDR, a blank
origin, a whitespace-only authority, an origin carrying credentials, a pod
remounting the service-account token, a listener moved out from under its own
Service, a validator that checked one string and shipped another, an uppercase
host, a CIDR that is not one, a CIDR octet read as octal, a migrator pod
answering its own service's traffic, a routed service switching its own Service
off, a capability cleared by an overlay, a health route renamed in the source
that maps it, a tag that is legal for a registry and illegal for Kubernetes, in
six spellings, a tag that overruns the name it derives, an image reference
missing its registry, a canary whose pods the stable Service would never select.

**The list grows**; what does not grow is the count of defects that got past
the gate, which is one. That is the number worth reading,
and it is why the sentence below has its own paragraph.

The one is the reason this paragraph exists. "The gateway renders no
migration Job" passed against a gateway that declared `image.migrator`, because
that chart carries no migration template at all — so the assertion could not
fail, and the values comment crediting the missing key was describing a
mechanism nothing consulted. It is now an assertion about the agreement between
the two halves, and it fails from either side.

**One deliberate defect went uncaught by any render-time assertion, and the
fix was not another render check.** Restoring a plausible
`ingress.trustedNetworks` default renders perfectly well — which is exactly
why the value is dangerous — so the gate now asserts against the *values file*
that the default stays absent. A property the render cannot have is a property
the render cannot check.

**Several found defects in the charts rather than in the harness**, and each
was found by writing the assertion rather than by reading the template:
the rollout checksum hashed only the ConfigMap the library renders, so editing
`cors.origins` changed a mounted ConfigMap and left the pod template
byte-identical — a deploy that reports success and rolls nothing. The
annotation now hashes `.Values` less what §15.3 leaves out, which over-triggers
on a few keys the container never sees and is the safe direction.

CI runs the same script, path-filtered to this tree **and to every input it
reads outside it** — the routing literals, the Kestrel listeners, the probe
paths, the capability registrations, and `.gitattributes`, which pins this tree
to LF without which the anchored greps match nothing on a Linux runner.

**The paths themselves are deliberately not listed here.** `SOURCE_INPUTS` at
the top of `smoke.sh` is the one place they live, beside the reads, and the
gate asserts that both of the workflow's triggers cover every entry. Three
separate copies of that list went stale before it was done this way.
