# Secrets

**How a secret gets from a vault into a running pod, how it is rotated, and
what the places are that a new required key has to reach.**

This file is the operational half of
[§15.4](backend-architecture/15-cicd-deployment.md), exactly as
[`docs/testing.md`](testing.md) is the operational half of §12 — and it is
outside the blueprint tree on the same terms, so **§15.4 wins wherever the two
disagree.**

**The inventory is not repeated here.** Which keys exist, which are secrets,
which are conditional and which are required for one host only is §15.4's table,
and a second copy would be a second thing to reconcile. What follows is the
procedure that table implies.

## The one rule that decides the kind

**If the value contains a credential, it is a Secret.** Every connection string
in this platform does — SQL Server carries a login, RabbitMQ a user, and Redis
the per-service ACL user of [§8.1](backend-architecture/08-caching-redis.md).

A connection string in a ConfigMap is a password readable by anyone with
namespace read access. There is no "it is only staging".

**What the Kind buys is RBAC, not encryption, and the difference matters
because the wrong half is the one people remember.** A Secret is a separate
resource from a ConfigMap, so `get configmaps` and `get secrets` are separate
verbs and an ordinary read-only role grants only the first — that separation,
plus External Secrets keeping the value out of git entirely, is the reason for
the kind. A Secret's value is **base64, which is an encoding and not
encryption**, and Kubernetes stores it in etcd unencrypted unless an
`EncryptionConfiguration` is enabled on the API server.

**So encryption at rest is a cluster setting this platform depends on and does
not configure.** Confirm it is on before treating a Secret as protected
storage; §15.4 states the same thing from the specification side.

## The path a secret takes

```
External store (vault)
   ↓  ExternalSecret, reconciled by External Secrets Operator
Kubernetes Secret in the namespace
   ↓  secretKeyRef in the pod spec, rendered by the chart (§15.3)
Environment variable, double-underscore spelling
   ↓  .NET configuration binding
IConfiguration / IOptions<T>, validated at startup
```

Two consequences fall out of that chain and both have bitten:

- **The cluster never holds the source of truth.** A Secret edited by hand is
  reverted by the next reconcile, silently. Change the vault.
- **A `secretKeyRef` to a Secret that does not exist is a pod that never
  starts** — not a pod that starts without the value. §15.4 records this as the
  reason the two Redis rows are *conditional* rather than required: marking a
  key required against a solution where no host reads it does not over-supply,
  it stops the service. Since §8.5's behaviour landed the condition is met for
  Catalog and Ordering and unmet for the gateway and the BFF, so it is now a
  question a chart answers rather than one the platform answers once.

## Environment-variable spelling

.NET's double-underscore convention, so `ConnectionStrings__Ordering` binds to
`ConnectionStrings:Ordering`, and an indexed key is
`Ingress__TrustedNetworks__0`.

**Blank counts as missing, and nothing in the binding layer says so.** An
environment variable set to the empty string reaches configuration as `""`, not
null, so `GetRequiredSection` proves only that a section exists. Guard on the
bound values — this is a repository-wide lesson, not a secrets-specific one.

## Adding a required key

**A required setting is a deployment obligation**, and `ValidateOnStart` turns a
missing value into a refusal to boot. That is the right trade only if every
environment supplies it, so adding one means editing **four** places in the same
change:

| | |
|---|---|
| 1. Compose | the host's own unit under `deploy/compose/services/` (§14.1), with a working inline default |
| 2. Helm values | `deploy/helm/<chart>/values.yaml`, inside the capability block that makes the key conditional where the chart has one; the umbrella holds no values of its own, so its caller passes the same value under the subchart's name (§15.3) |
| 3. The inventory | §15.4's table — the row is what makes the obligation reviewable |
| 4. The integration-test fixture | §12.4 — and this one fails first |

**The fixture is the one people forget and the one that fails loudest.**
`WebApplicationFactory` builds the real host, so `ValidateOnStart` runs there
too: a missing key throws `OptionsValidationException` out of `InitializeAsync`
and takes down the whole suite before a single assertion runs.

It is also the one environment where the correct value is a **fake**. The
fixture must supply something that satisfies `[Required]` and is unmistakably
not a credential — a test that passes with a real secret in it is a test that
will one day be run against something real. The `.invalid` convention is the
same idea for hosts.

## Before adding an options type at all

§15.4 is blunt about this and it belongs here too, because the cheapest secret
to rotate is the one that does not exist.

**An options type needs at least one member that differs between
environments.** If every value would be the same in Compose, in the test fixture
and in production, it is not configuration — it is a constant that has been
given a deployment obligation and every place it can be forgotten.
`Identity:Client` earns its options type by holding a secret that must differ
per environment; §15.4 names the types that have earned one.

## Rotation

**A running host holds a datastore credential, or the credential of an
outbound call it makes itself** — `Identity__Client__ClientSecret`, for each
host §15.4's rows name — the BFF, which calls a peer on a request path
([§9.7](backend-architecture/09-messaging.md), ADR-017), every worker
[ADR-052](backend-architecture/adr/ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)
gives a read of its own, and Exchange where its deployment names an ERP
([ADR-368](backend-architecture/adr/ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md))
([§11.5](backend-architecture/11-identity-authorization.md)),
`Payments__Channels__default__ApiKey`, for Payments' provider behind §3.2's
anti-corruption layer, `Carrier__ApiKey`, for Shipping's carrier behind the
same, `Mail__Password`, for Notifications' relay, `Sms__ApiKey` and
`Sms__Fallback__ApiKey`, for its SMS providers (ADR-270, ADR-296),
`Fcm__PrivateKey` and `Apns__PrivateKey`, for its push providers,
`Ordering__Pricing__ApiKey`, for Ordering's pricing service where a deployment
names one (ADR-348), `Fiscal__ApiKey`, for Receipts' fiscal channel (ADR-357),
with one for each further channel it names (ADR-363), `Exchange__ApiKey`, for
the connector of the ERP a deployment names (ADR-368), and `ANTHROPIC_API_KEY`,
for the BFF's assistant release's model provider (ADR-153)
([§15.4](backend-architecture/15-cicd-deployment.md)). The push keys are the
worker's alone, and never the BFF's. Keycloak holds one of the same kind, the
telephone sign-in's `sms-api-key` provider option
([ADR-303](backend-architecture/adr/ADR-303-a-customer-signs-in-by-telephone-and-a-one-time-code-through-the-platforms-own-keycloak-authenticator-2506.md)), which no
chart here sets because none deploys Keycloak: the deployment that runs the
realm passes it from its own store, and rotates it as the SMS provider's key
below, whose party issues both.

**The realm-check subsection below is not a host's, and that is why the
sentence above names the ones that reach one.** Since ADR-042 this repository
also holds a Keycloak client secret that no pod ever reads — and a count of
what the platform holds is falsified by the next thing that holds one, where a
count of what reaches a host is a claim about a mechanism. The client-secret
test named at the foot of this file is the premise either way.

### A client secret

Keycloak supports two active secrets during a rotation; use that rather than a
flip.

1. Add the new secret in Keycloak, keeping the old one valid.
2. Update the vault entry — `web-bff-identity` for the BFF, `shipping-identity`
   for Shipping's worker, `notifications-identity` for Notifications' worker,
   `exchange-identity` for Exchange. Each chart names its own under
   `identity.clientSecretRef`, and they are never one Secret; the BFF's
   assistant release is the same host and names `web-bff-identity` too, so
   restart both of the BFF's releases (ADR-153).
3. Wait for External Secrets to reconcile, then restart the pods of the host
   whose secret this is — configuration is read at startup, so a reconciled
   Secret does not reach a running process.
4. Confirm the host is authenticating. For the BFF that is pricing calls to
   Catalog succeeding; for Shipping's worker it is shipments leaving `Pending`,
   and `shipping.address.refused` staying flat — ADR-052 counts a refused
   credential separately from an outage for exactly this moment; for
   Notifications' worker it is notifications leaving `Pending`, and
   `notifications.contact.refused` staying flat, the same separate count for the
   same moment; for Exchange it is each flow's `lastReadAt` moving in
   `GET /v1/exchange/status`. A flat count is also what a worker that has read
   nothing since its restart shows, so the rows leaving are the positive signal.
5. Retire the old secret in Keycloak.

**Step 3 is the one that gets skipped**, and skipping it produces a rotation
that appears to work until the next unrelated restart.

**What each worker's service account holds is a provisioning obligation,
because no gate reads it.** A service account's roles live on its user, which
the realm gate does not read (ADR-052), so a deployed realm is held to them
here. `shipping-worker`'s service account holds `orders:delivery-address` on
`commerce-api` and nothing else. `notifications-worker`'s holds `view-users`
on `realm-management` — Keycloak composes `query-groups` and `query-users`
into it — and nothing else. `exchange-api`'s holds `catalog:import` and
`inventory:import` on `commerce-api` and nothing else, and it can write what it
is stolen for: any seller's products and prices, and any `External` location's
figures. **What reaches the token is capped by the client,
and that the gate does read**
([ADR-077](backend-architecture/adr/ADR-077-a-workers-token-is-capped-by-its-clients-scope-and-the-realm-gate-reads-the-cap.md)):
each worker client is created with full scope off, its grant as its one scope
mapping, `offline_access` taken out of its optional scopes, and no role of its
own, so a role added to the account later is issued to nobody. The first two
also refuse a token wider than their grant at their first read, and Exchange
does not (ADR-368). A fulfilment
service outside the platform that reads addresses has a client of its own on
`shipping-worker`'s terms, and its secret is the adopter's to keep and rotate
([ADR-344](backend-architecture/adr/ADR-344-a-fulfilment-service-outside-the-platform-reads-an-orders-address-under-a-client-of-its-own-and-erases-its-copy-2520.md)).

### A database credential

The migrator and the runtime identity are **separate logins** by design
([§7.1](backend-architecture/07-persistence.md)) — the runtime one has no DDL
rights. Rotate them independently, and never merge them to simplify the
procedure: that split is the reason a compromised service cannot alter its own
schema.

The runtime identity is the higher-risk rotation because it is in use
continuously. Create the new login, grant it, update the vault, reconcile,
restart, verify readiness (`/health/ready` covers SQL —
[§13.5](backend-architecture/13-observability.md)), then drop the old login.

### A broker credential

`ConnectionStrings__RabbitMq`, and there is **one per service account
`definitions.json` declares** — each service's, and the BFF's under
[ADR-051](backend-architecture/adr/ADR-051-the-buyers-order-read-is-a-projection-in-the-bff.md)
— since
[ADR-036](backend-architecture/adr/ADR-036-the-broker-has-a-per-service-identity.md);
each chart's `values.yaml` names its own `*-rabbitmq` Secret, never a shared
one. That is the half of the rotation worth knowing first: rotating the broker
is now N rotations rather than one, and rotating *one* affects exactly one
service.

A rotation that reaches the vault and not the pod presents, for a publishing
service, as [`runbooks/outbox-broker.md`](runbooks/outbox-broker.md) — the
broker lane stalls with authentication failures in the log. The BFF has no
outbox: its `masstransit-bus` readiness check fails and `bff-order-events`
backs up. Both are worth knowing before rotating rather than during.
**The permissions are not the vault's to rotate**: they are declared in
`deploy/compose/rabbitmq/definitions.json` for the local broker, and are an
obligation on whoever provisions a deployed one.

### A Redis credential

`ConnectionStrings__RedisCache` and `ConnectionStrings__RedisCoordination`,
for each service that calls `AddRedisConnections`, and each such service has
its own: each chart's `values.yaml` names its own `<service>-redis` Secret,
never a shared one, because a connection string carries its ACL user and
[§8.1](backend-architecture/08-caching-redis.md) gives every service its own
on both instances. So rotating Redis is one rotation per service, and rotating
one affects exactly one service.

A Redis ACL user can hold two passwords at once, which is the overlap a
rotation needs: add the new password to the service's user on the instance,
update the vault, reconcile and restart as for a client secret, then remove
the old password. A rotation that reaches the vault and not the pod fails the
host's Redis readiness check and, on the coordination instance, every command
that claims an idempotency key (§8.5).

### A provider, carrier or relay credential

`Payments__Channels__default__ApiKey`, `Carrier__ApiKey`, `Fiscal__ApiKey`,
`Mail__Password`, `Sms__ApiKey`, `Sms__Fallback__ApiKey`, `Fcm__PrivateKey`,
`Apns__PrivateKey`, `Ordering__Pricing__ApiKey`, `Exchange__ApiKey` and
`ANTHROPIC_API_KEY`, each in a Secret its own chart names:
`paymentProvider.apiKeySecretRef` in Payments' (`payments-provider` by default),
`carrier.apiKeySecretRef` in Shipping's (`shipping-carrier`),
`fiscal.apiKeySecretRef` in Receipts' (`receipts-fiscal`), with one under each
of its `fiscal.channels`, `pricing.service.apiKeySecretRef` in Ordering's
(`ordering-pricing`), `erp.apiKeySecretRef` in Exchange's (`exchange-erp`),
`mail.passwordSecretRef`, `sms.apiKeySecretRef`, `sms.fallback.apiKeySecretRef`,
`fcm.privateKeySecretRef` and `apns.privateKeySecretRef` in Notifications'
(`notifications-mail`, `notifications-sms`, `notifications-sms-fallback`,
`notifications-fcm` and `notifications-apns`), and `assistant.apiKeySecretRef`
in the BFF's assistant release (`web-bff-assistant-provider`), the one release
that reads it (ADR-153). A third party issues each, so **whether two can be live
at once is that party's answer, not this repository's**, and it decides the
procedure:

- **Where the provider can issue a second key beside the first**, rotate as
  for a client secret: issue the new key, update the vault entry, wait for
  External Secrets to reconcile, restart the host's pods, confirm, then revoke
  the old key at the provider.
- **Where it holds one at a time**, as a relay with a single SMTP password
  commonly does, §15.3's order — restart before the old credential is
  revoked — cannot be met, because changing the key at the provider is the
  revocation. Change it there, update the vault, then reconcile and restart at
  once. Every call between the change and the restart is refused, and a host
  that can wait does so as in an outage: Shipping's and Notifications'
  workers back the row off, Exchange's read and its sales wait (ADR-368,
  ADR-370), and Payments' channel opens its circuit, so its
  messages are redelivered up to `ProviderChannelRedelivery.RedeliveryLimit`
  times and then fault for a person to replay (ADR-247). Ordering has nothing
  to wait with: every quote and every order is refused with a 503 until the
  restart (ADR-347). Notifications alone counts the refusal apart from an
  outage, as `cause=credential`. Keep that gap short.
- **The push keys take the first route.** A service account holds more than
  one key in Google's console, and a team holds two APNs keys in Apple's, so
  each is issued beside the old one. An APNs key comes with its own id, which
  is a chart value and not part of the Secret, so its restart is a Helm
  upgrade: update the vault, wait for External Secrets to reconcile, then
  upgrade with the new `apns.keyId`, which rolls the pods onto both at once.
  An upgrade made first signs under the new id with the old key, and APNs
  refuses every push until the pods restart again after the Secret has
  reconciled, since a pod reads its key when it starts.
- **The model provider's key takes the first route too.** A workspace holds
  more than one API key, so the new one is issued beside the old. The release
  runs one replica under `Recreate`, so its restart ends every open
  conversation (ADR-153).

Confirm the same way for both. For Payments, `payments.provider.unavailable`
stays flat while authorisations succeed; for Shipping,
`shipping.carrier.unavailable` stays flat while shipments are booked; for
Ordering, `ordering.pricing.duration` counts under `outcome=quoted` and not
under `outcome=unavailable`; for Notifications,
`notifications.mail.unavailable` with `cause=credential` stays flat while
notifications leave `Pending`; for a push key,
`notifications.push.unavailable` with `cause=credential` and the key's
`provider` stays flat while that platform's push deliveries leave `Pending`,
since a clean start checks only that the key parses; and for the model
provider, the assistant's status route answers enabled rather than
`no-credential`. A flat count is also what a host that has called nothing
since its restart shows, so the work moving is the positive signal. **After a
leak, the overlap is the leak's window**: §15.3's order keeps the old key live
until the restart, so run the two-key route's steps without pause, or take the
one-key route's outage to close it sooner.

### A payment notification secret

`Payments__Channels__default__NotificationSecret` is the secret a channel
signs its notifications with
([ADR-241](backend-architecture/adr/ADR-241-a-payment-notification-is-authenticated-by-its-channel-and-applied-once.md)),
in the Secret `paymentProvider.notificationSecretRef` names. It is the
reverse of every credential above: the provider holds it to prove itself to
this host, so a rotation is finished when the *provider* signs with the new
value, which this repository cannot observe from a restart. On a channel
collected on delivery
([ADR-271](backend-architecture/adr/ADR-271-a-payment-on-delivery-is-a-channel-that-holds-nothing.md))
it is the only credential, whoever reports the collections holds it, and a
leaked one lets its holder record money as collected.

That is why the host accepts two at once.
`Payments__Channels__default__NotificationSecretPrevious`, named by
`paymentProvider.notificationSecretPreviousRef`, is tried beside the current
one, so neither order of the two changes refuses a delivery. A deployment on
`paymentProvider.channels` states each channel's two references inside that
channel's entry, `default` included, and the steps below name the reference
in that entry; each channel rotates on its own. That map is
`payments-worker`'s too, so steps 1 and 5 change it in both releases, or the
next rollout of either is refused
([ADR-125](backend-architecture/adr/ADR-125-a-value-two-releases-are-each-given-is-held-equal-before-either-rolls-1042.md)):

1. Put the old value in the vault under the previous key, leaving the
   current one as it is, state `paymentProvider.notificationSecretPreviousRef`
   and upgrade the release. Every pod now accepts the old value under both.
2. Put the new value in the vault under the current key, wait for External
   Secrets to reconcile and restart the pods, which now accept both values.
3. Change the secret at the provider.
4. Confirm: `payments.notifications` with `outcome=refused` stays flat for
   the channel while `outcome=taken` keeps counting.
5. Remove `notificationSecretPreviousRef`, upgrade again, and delete the
   previous key from the vault.

**Step 5 is the one that gets skipped**, and a previous secret left in place
is a second, older credential that still opens the ingress. A leaked secret
is rotated in the other order: change it at the provider and in the vault at
once and state no previous one, since the point is that the old value stops
working. Deliveries signed in the gap are refused and the provider sends
them again.

### A realm-check credential

`KEYCLOAK_CHECK_CLIENT_SECRET`, and it is the first credential in this
repository that **no pod ever reads**. It belongs to a workflow rather than to a
workload, and two jobs hold it. `deploy.yml`'s rollout job authenticates with
it, fetches the realm that deployment is about to be rolled onto, and hands
the document to `deploy/keycloak/realm_check.py` before the rollout changes
anything
([ADR-042](backend-architecture/adr/ADR-042-the-deployed-realm-is-checked-at-deploy-time.md)).
`realm.yml`'s `deployed` job authenticates with the same value, hourly and on
`workflow_dispatch`, under the same `production` Environment, and makes the
same three calls over every release the canary plan names — between rollouts,
which is the moment the rollout cannot be
([ADR-043](backend-architecture/adr/ADR-043-the-deployed-realm-is-checked-between-rollouts.md)).

**It is a service account of the realm being checked, with realm-read rights and
nothing else.** Explicitly *not* a cross-realm admin account: one of those would
hold rights over realms this check has no business reading, and what the check
needs is the realm representation, its client list, and the client scopes,
scope mappings, each worker's scope as Keycloak expands it
([ADR-088](backend-architecture/adr/ADR-088-the-realm-gate-judges-a-workers-cap-expanded-and-the-audience-scopes-mappers-exactly.md))
and client roles behind them, all within the reads below.

**`view-clients` on `realm-management` is not optional, and the gate checks it
rather than assuming it.** Keycloak applies a list request's `max` to the
client-model stream and then drops the representations the caller may not see,
so an account short of that role produces a client list that is silently
incomplete and looks exactly like a complete one. `read_admin.py` reads the
roles out of its own access token and stops before asking for the client list
unless `view-clients` is among them — a credential provisioned too narrowly
fails the deploy loudly instead of passing a realm nobody saw the end of. **It
stops as well on one provisioned too widely**: any `realm-management` role
beyond `read_admin.py`'s `PERMITTED_ROLES`, the read roles, refuses the run, so
`realm-admin` is refused although it composes `view-clients`, and "nothing
else" above is checked rather than only provisioned
([ADR-076](backend-architecture/adr/ADR-076-the-realm-check-refuses-a-credential-wider-than-a-read.md)).

**`view-realm` alone is not enough, and it reads as though it should be.** It
is a *non-composite* role in Keycloak's own model — §14.1's export shows it
granting nothing else, where `view-clients` composes `query-clients` and
`realm-admin` composes both — so an account holding it has no client visibility
at all. Provisioning this credential with `view-realm` and expecting it to work
is the plausible mistake here, and the gate refuses it by name rather than
letting it through to a silently short list. **It is required all the same**,
beside `view-clients`: without it Keycloak answers the realm with its token
lifetime and refresh-token settings left out, so the account holds exactly
`view-clients` and `view-realm`, and `read_admin.py` stops on either missing
([ADR-078](backend-architecture/adr/ADR-078-the-realm-check-requires-view-realm.md)).
The token it
obtains can already see every client secret in the realm it does reach, which is
why `read_admin.py` refuses a base URL that is not `https`, and why widening the
grant costs more than widening it looks like it costs.

**Its client holds Keycloak's `kc-admin-api` as a default scope**, as
`notifications-worker` does. From Keycloak 26.8.2 the admin API refuses with
401 a token without the audience that scope writes, and the upgrade assigns it
only to Keycloak's own admin clients, so this one is assigned by hand
([ADR-207](backend-architecture/adr/ADR-207-the-contact-readers-client-holds-keycloaks-kc-admin-api-scope-defined-in-the-realm-from-keycloak-2682-2003-amending-adr-052.md)).
The scope adds an audience and no role, so the grant above is unchanged.

**The scheduled consumer is a second grant, argued here rather than assumed
to be covered by the first.** PR-36's row in
[`docs/pr-decision-log.md`](pr-decision-log.md) said that a second unattended
consumer — #176's scheduled run — would be a second grant to argue when it
arrived, and it has arrived. What it holds is the same service account, in
the same Environment, making the same reads, and it asks for no wider role:
the schedule adds a
moment, not a right. What it changes is exposure. A credential the rollout
exercised once per dispatch is now exercised twenty-four times a day from a
runner, so a leaked or over-granted one is leaked or over-granted on every
one of those hours, and a token that could once read every client secret in
the realm at a rollout can now do so at seventeen minutes past any hour.
That is why the read-only grant, and `read_admin.py`'s refusal of a
base URL that is not `https` or that answers with a redirect, matter more
under the schedule and not less — each was sized for a read that happened
rarely, and the same size now bounds a read that happens hourly. The consumer
is opted in by the repository variable `REALM_CHECK_SCHEDULED`, set to
`enabled` by whoever provisions the Environment; it is a *repository*
variable and not an Environment one because the job-level `if:` that reads
it is evaluated before the job enters `production`, so a variable scoped there
is not visible to it. Until it is set the job is skipped and this credential
has one consumer; once it is set, nothing in that job is optional.

**A credential no pod reads is a new category here, and it is why this one
reaches no row of §15.4's table.** That table is the inventory `ValidateOnStart`
enforces, and a key joins it when a *host's* code reads it — every place
above is one a service looks. Nothing binds this value, nothing
validates it at startup, and a row for it would put a key no host reads into the
inventory of keys every host must have, where the one mechanism that could
enforce it never runs. The obligation it does carry is real and sits on the
other side of the pipeline: without it the rollout refuses to start, which is
[§15.1](backend-architecture/15-cicd-deployment.md)'s checklist rather than a
pod's.

**It lives in the `production` GitHub Environment**, which is the mechanism
§15.4 already relies on to scope a deployment's secrets — two Environment
*variables*, `KEYCLOAK_CHECK_CLIENT_ID` and `KEYCLOAK_TRUSTED_ORIGIN`, and one
Environment *secret*, `KEYCLOAK_CHECK_CLIENT_SECRET`. A rotation that replaces
the client rather than its secret has the first and the last to move.

**The Environment's deployment branches are restricted to `main`, and that
restriction is the boundary — not the step in any workflow that refuses another
ref.** `deploy.yml`'s rollout, `realm.yml`'s scheduled job and
`object-store.yml`'s deployed job run whatever copy of the gate the dispatched
ref carries, with their credential in hand, so a branch could delete the
refusing step before dispatching and read the realm with a weakened predicate,
or send the secret where its own copy of the origin check permits. A workflow
cannot enforce a rule against the ref it was loaded from. GitHub's *deployment
branches* setting on the `production` Environment can — under it a dispatch from
any other ref never enters the job — and provisioning the Environment includes
setting it. The in-workflow step stays as the guard against accident and as the
sentence that tells a person who dispatched from a branch why nothing ran.

**`KEYCLOAK_TRUSTED_ORIGIN` is not a convenience, it is where this credential
may be sent.** The realm to check is *derived* from the release —
`realm_check.py authority` takes it out of the `identity.authority` that `helm
get values` answers and `-f stable-values.yaml` reinstalls — because a realm
named beside the chart rather than out of it is a check that can pass on a
realm nobody is deploying to. **Deriving the *origin* the same way would be
worse than the hole that closed**: the next step posts this client secret to
that host's token endpoint, and `identity.authority` lives in the cluster, so
an authority of `https://attacker.example/realms/x` would exfiltrate the
credential to whoever can edit a release. So the realm comes from the chart,
the origin comes from here, and the two are required to agree — a rollout onto
an identity provider this deployment does not name stops rather than
authenticating to it.

**`KEYCLOAK_BASE_URL` and `KEYCLOAK_REALM` are therefore not configured at
all.** `realm_check.py authority` writes both into `$GITHUB_ENV` once it has
checked the origin, so the value `read_admin.py` authenticates to is the one
this repository verified rather than one it was handed.

Keycloak's two-active-secrets affordance applies here exactly as it does to the
BFF's client, so the procedure is that one with no vault in it and a different
proof:

1. Add the new secret on the realm-check client, keeping the old one valid.
2. Update `KEYCLOAK_CHECK_CLIENT_SECRET` in the `production` Environment. There
   is no vault hop, no reconcile and no restart — nothing mounts this value, so
   the next workflow run reads it and no running process is holding the old one.
3. Run a rollout, or wait for the next one — or, cheaper, `workflow_dispatch`
   `realm.yml` from `main`, whose `deployed` job makes the same read and prints
   the same line. `read_admin.py` printing the realm and its client count is
   the proof, in the rollout's *Read the deployed realm* step or per release in
   the scheduled job's loop: that line is a read the admin API answers only to
   a working credential, against a realm the step before it derived from the
   chart.
4. Retire the old secret in Keycloak.

**Rotating this credential cannot break a running service**, because nothing
reads it at run time. What a botched rotation produces is a **refused
rollout** — `read_admin.py` stops rather than reporting a realm nobody read —
and, since ADR-043, a **red scheduled run**, which files an issue on the
tracker labelled `security` and `critical`, or comments on the one already
open. Both point in the correct direction for this failure. Fix the
credential; never "fix" a red deploy or a red scheduled run by deleting the
check.
Deleting it converts a rollout that could not see its own realm into one that
never looked, which is the state
[#157](https://github.com/alexander-shamray/blueprint-backend/issues/157) was
filed about — and disabling the schedule to quiet the issue is the same
conversion, arranged by hand.

### An object-store check credential

`object-store.yml`'s `deployed` job holds a second copy of both image credential
pairs ([§10.8](backend-architecture/10-api-gateway.md)): the Environment
*secrets* `OBJECT_STORE_BFF_ACCESS_KEY`, `OBJECT_STORE_BFF_SECRET_KEY`,
`OBJECT_STORE_CATALOG_ACCESS_KEY`, `OBJECT_STORE_CATALOG_SECRET_KEY` and
`OBJECT_STORE_HEARTBEAT_URL`, and the Environment *variables*
`OBJECT_STORE_ENDPOINT`, `OBJECT_STORE_BUCKET` and `OBJECT_STORE_REGION`.
They live in the `production` GitHub Environment, whose
deployment branches are restricted to `main` on the realm check's terms, and the
job is opted in by the repository variable `OBJECT_STORE_CHECK_SCHEDULED`, set
to `enabled`. Like the realm-check credential it is read by no pod and reaches
no row of §15.4's table.

**It is opted in the way the realm job is.** `OBJECT_STORE_CHECK_SCHEDULED` is
a *repository* variable and not an Environment one, because the job-level
`if:` that reads it is evaluated before the job enters `production`. Until it
is set the job is skipped; once it is set, nothing in that job is optional but
`OBJECT_STORE_ADDRESSING`, whose absence is `path`.

**The heartbeat URL is a bearer token.** `store_check.py heartbeat` requests it
after a green check so that a monitor outside GitHub can alert when the
requests stop, which is the only way a schedule GitHub shed or suspended is
heard ([ADR-114](backend-architecture/adr/ADR-114-the-object-store-check-sends-a-heartbeat-and-is-provisioned-by-a-script-995-996.md)). It is a secret, never
in a message, and `https` or loopback alone. The optional Environment variable
`OBJECT_STORE_ADDRESSING` is `virtual` for a store reachable only by a
virtual-hosted name, and `path` when unset. `py -3.12
deploy/objectstore/provision.py check` lists what the Environment lacks and
`apply` sets it from the same names in the caller's environment, the opt-in
last; it refuses an Environment that admits more than `main`.

**The endpoint is pinned here and never read from a release**, because the check
sends the pairs to it: an endpoint derived from the cluster would let whoever
can edit a release choose where a signed request goes. `store_check.py` refuses
a non-`https` endpoint, loopback aside, for the same reason.

**Rotate it with the pair it copies.** Rotating a pair in the store and not here
makes the next run red with `InvalidAccessKeyId` or `SignatureDoesNotMatch`,
which the check deliberately does not read as a refusal
([ADR-110](backend-architecture/adr/ADR-110-the-deployed-object-store-is-checked-between-rollouts-985.md)).
Fix the secret; never fix the run by deleting the check.

### A notification credential

`TELEGRAM_BOT_TOKEN` is a repository secret that only
`.github/workflows/merge-notify.yml` reads, to tell the owner's chat that a
pull request merged; the chat is `TELEGRAM_CHAT_ID`, a repository variable,
because a chat id grants nothing on its own. Both are set under the
repository's *Settings → Secrets and variables → Actions*. The token is
issued by Telegram's @BotFather, which holds one at a time, so rotation is
`/revoke` there and the new token saved over the secret; a merge in between
sends nothing.

**Nothing in the platform reads it**, so a wrong or missing token costs a
message, never a build: the workflow posts a notice and passes when either
value is unset, and a refused send fails only that workflow's run. After a
leak, revoke first: the token lets anyone post as the bot.

## Local development is a deliberate exception

§14.1's Compose file carries real-looking values, and they are **not** a defect
to be tidied away:

| | |
|---|---|
| SQL Server | `${SQL_PASSWORD:-Local_Dev_Pa55w0rd!}` |
| BFF client secret | `${BFF_CLIENT_SECRET:-local-dev-secret}` |
| Keycloak admin | `admin` / `admin` |
| RabbitMQ | one `<name>-svc` / `local-dev-<name>` per service account in `deploy/compose/rabbitmq/definitions.json`; `dead-letter-operator` ships with no password ([ADR-072](backend-architecture/adr/ADR-072-a-person-replays-dead-letters-as-a-broker-account-of-its-own.md)) |
| Redis | one `<name>-svc` / `local-dev-<name>` per platform service that calls `AddRedisConnections`, in `deploy/compose/redis/users.conf`; a service outside the platform brings its own user and password in a file its adopter mounts ([ADR-288](backend-architecture/adr/ADR-288-a-service-outside-the-platform-has-a-redis-user-of-its-own-limited-to-its-key-prefix-2571-amending-adr-278.md)) |
| Object store | one `<service>-images-svc` / `local-dev-<service>-images` per service that touches the store (the BFF and Catalog), in `deploy/compose/object-store/s3.json` ([ADR-106](backend-architecture/adr/ADR-106-an-s3-compatible-object-store-for-product-images-the-bff-issues-a-pre-signed-upload-url-472.md)) |
| Payment provider key | `local-dev-psp` |
| Payment notification secret | `local-dev-notification-secret` |
| Carrier key | `local-dev-carrier` |
| SMS provider key, Notifications' and the telephone sign-in's | `local-dev-sms` |
| Pricing service key, in the override that names one | `local-dev-pricing` |
| Shipping worker client secret | `${SHIPPING_CLIENT_SECRET:-local-dev-shipping-secret}` |
| Exchange client secret, in the override that names an ERP | `${EXCHANGE_CLIENT_SECRET:-local-dev-exchange-secret}` |
| ERP connector key, in the same override | `local-dev-erp` |
| Notifications worker client secret | `${NOTIFICATIONS_CLIENT_SECRET:-local-dev-notifications-secret}` |

These defaults are what make `docker compose up` work with no prior setup, and
**the environment variable in front of each is the seam** that keeps them out of
anything deployed. `deploy/compose/.env.example` documents the overrides.

**Not every row carries a variable in front of it, and the sentence above is
about the ones that do.** RabbitMQ's per-service credentials are imported
into the image from `deploy/compose/rabbitmq/definitions.json`, so a `${…}`
would front one half of a pair while the broker still expected the compiled-in
password (ADR-036) — rotating them locally is an edit to that file and a
`docker compose down -v`. Keycloak's `admin` / `admin` is the bootstrap admin of
a container the same command recreates, and **it is not the credential the realm
check uses**: `read_admin.py` refuses a base URL that is not `https` and has no
local subject at all, because the local realm is checked from its file rather
than through a running Keycloak. The two never meet, and a reader who has just
met the realm-check service account should not have to infer that from a
silence. The object store's pairs have no seam on the same argument: the store
reads them from `deploy/compose/object-store/s3.json`, so a variable would
front the unit's half while the store still expected the file's. The payment
provider, carrier, SMS provider and pricing service keys have no seam because
nothing checks them: each simulator ignores its key, so a variable would
override a value no local party compares. Redis's per-service users have no seam
on RabbitMQ's argument: both instances read them from
`deploy/compose/redis/users.conf`, so a variable would front the unit's half
while the server still expected the file's, and rotating one locally is an edit
to that file and the unit.

**The relay has no row, because Compose carries no relay credential at all.**
Mailpit takes unauthenticated submission and the host allows that in
Development alone, so `Mail__UserName` and `Mail__Password` are absent from
the unit rather than defaulted, and the one place a relay password is a fake
is the test fixture, for the hosts it runs as Production.

**The push providers have no row either, because Compose carries no signing
key.** The worker generates each itself in Development, and the simulator
checks no signature, so `Fcm__PrivateKey` and `Apns__PrivateKey` are absent
from the unit rather than defaulted, and the tests sign with keys they
generate.

Note how the connection strings nest —
`${CATALOG_CONNECTION:-…Password=${SQL_PASSWORD:-…}…}` — so overriding the
password alone keeps every connection string correct. That is why `.env.example`
leaves the per-service connection variables commented out: uncommenting one
freezes the password inside it and it quietly stops following.

## What must never be committed

No production connection string, key or certificate path — in a sample, in a
test, or in source.

> **There is a secret scan in CI, and what it does not do is worth knowing
> before you rely on it.** §15.1 puts "SCA + secret scan" ahead of the build
> and ahead of the path-filter fork, and argues why: neither half needs a
> build, and scanning downstream of one is scanning that a build failure skips.
> Both halves now run in the `licence-gate` job, the secret scan first
> (`.github/secret-scan/`).
>
> **It reads the working tree, not the history.** A credential committed and
> then removed is still in the object store and is still compromised, and this
> gate will not find it — which is why the rotate-then-rewrite rule below is
> the procedure rather than a formality.
>
> **It is a pattern scanner and not an oracle.** Named rules, each with its
> own tests, over key blocks, provider-token shapes and
> credential-shaped assignments. A high-entropy string that looks like nothing
> in particular passes, and so does a credential written in a shape no rule
> describes. The list of rules is the list of things it can find.
>
> **Every exception is a line under `.github/secret-scan/allowed/` naming a
> path, a rule and a fingerprint, with a reason** — never a glob and never an
> inline pragma, on the same argument `Directory.Build.props` makes about
> suppressions. That directory holds one file per tree, each declaring the
> prefix it may suppress, so an entry goes to the file covering its path. An
> entry matching nothing **fails the build**, so a suppression whose finding
> has gone is reported rather than left standing. That is why the
> local-development defaults below are enumerated there once per site:
> rotating one becomes a reconciliation those files list.
>
> **A person is no longer the only thing that writes to it**, and that is worth
> knowing before you read a block you did not add. §4.5's scaffold runs this
> scanner over the service it has just rendered and appends one entry per
> finding under its own paths (#161) — because the equivalent literals for a
> hand-built service were added by hand the day that service landed, and a
> rendered one could otherwise not be committed at all. The entries carry the
> fingerprints the scanner reported rather than any the scaffold computed: a
> digest worked out independently would be a second implementation of which
> substring each rule matches, and being wrong at it produces an entry matching
> nothing — which is the stale-entry failure above, arriving from the tool that
> exists to prevent it.
>
> **A documented control that does not exist is worse than an absent one**,
> and this callout said exactly that while there was no scanner (#119). It
> stays here in that form because the sentence is now about the gate's limits
> rather than its absence, and those are the half a reader relies on without
> checking.

`RealmImportTests.No_client_ships_a_secret_but_the_ones_whose_grants_need_one`
is the assertion, and its premise is worth restating because it has already
been falsified once: it was correct until a second caller existed, and its
name changed as the clients whose grants need a secret grew. It reads the
realm export's client secrets only, so a user's password is outside it. A rule
about who holds a credential is falsified by the next host that holds one.

If a secret is committed, rotate it first and rewrite history second. The commit
is public the moment it is pushed, and a force-push does not un-fetch it.
