# The realm gate

**What §11's token obligations are, which realms are held to them, and what
this tree deliberately does not check.**

[ADR-042](../../docs/backend-architecture/adr/ADR-042-the-deployed-realm-is-checked-at-deploy-time.md)
is the decision; [§15.1](../../docs/backend-architecture/15-cicd-deployment.md)
lists this as the fifth `deploy/**` subtree CI exercises rather than deploys.
This file is that tree's operational reference, on
[`deploy/observability/README.md`](../observability/README.md)'s terms.

## The two subjects, at three moments

| | |
|---|---|
| `realm.yml`, `check` | `deploy/compose/keycloak/realm-export.json` — [§14.1](../../docs/backend-architecture/14-local-development.md)'s Compose realm, on every change to it, to `AuthenticationExtensions.cs`, to the contact worker's `GrantCheckedTokenCache.cs` or to this tree |
| `deploy.yml` | the realm a deployment is about to be rolled onto — **derived from the chart**, fetched by `read_admin.py`, and judged before the rollout changes anything |
| `realm.yml`, `deployed` | the realm every deployed release points at, **between rollouts** — the same three calls, hourly and on `workflow_dispatch`, over every workload `deploy/canary/deployables/` describes ([ADR-043](../../docs/backend-architecture/adr/ADR-043-the-deployed-realm-is-checked-between-rollouts.md)) |

**One predicate judges both subjects**, because a Keycloak realm export and the
admin API's `RealmRepresentation` are the same document — the export is that
representation serialised, and the client list a full export carries under
`clients` is what `GET /admin/realms/{realm}/clients` answers. The client
scopes, every client's and scope's scope mappings and each client's own roles
are fetched too, and regrouped under the keys an export files them by
(`clientScopes`, `scopeMappings`, `clientScopeMappings`, `roles.client`).
Each worker's effective scope, which is what its mapped roles compose as
Keycloak answers it, goes under `effectiveScope`, a key no export carries;
in the local realm the export's own role composites stand in for it
([ADR-088](../../docs/backend-architecture/adr/ADR-088-the-realm-gate-judges-a-workers-cap-expanded-and-the-audience-scopes-mappers-exactly.md)).
The user profile is the one document the two subjects hold differently: an
export carries it as a JSON string under the `UserProfileProvider` component,
and `GET /admin/realms/{realm}/users/profile` answers it as an object. `judged`
parses the first and takes the second as it is, and files both under
`userProfile`, a key no export carries, so the predicate reads one shape. The
component wins where both are present.
`read_admin.py` never interprets: a missing key stays missing and an unknown
client is written out unchanged, because only the file with a suite decides.
**And one
derivation names the deployed one at both moments**: the scheduled job derives
the realm out of each release's `identity.authority` exactly as the rollout
does, pins the origin from the same Environment variable, and the suite asserts
the three calls are there, in order, in both files.

```bash
py -3.14 -m unittest discover -s deploy/keycloak
py -3.14 deploy/keycloak/realm_check.py inputs
py -3.14 deploy/keycloak/realm_check.py check --kind local
```

## What it asserts

- `accessTokenLifespan` equals the `AccessTokenLifetime` `Common.Web` declares.
  **Read out of that declaration**, never restated —
  [ADR-040](../../docs/backend-architecture/adr/ADR-040-no-host-accepts-a-token-with-more-life-left-than-the-revocation-bound.md)
  made it the one place the number lives.
- No client carries an `access.token.lifespan` attribute disagreeing with it.
  Keycloak resolves the client attribute over the realm value, so a realm at
  300 with one client at 18000 issues five-hour tokens to that client.
- No client enables the implicit flow, which is what makes
  `accessTokenLifespanForImplicitFlow` unreachable and its silence honest.
- `web-app` carries `use.refresh.tokens` `"false"`
  ([ADR-034](../../docs/backend-architecture/adr/ADR-034-the-browser-holds-an-access-token-and-no-refresh-token.md)),
  and carries it — an absent attribute is the violation, because Keycloak's
  default is to issue refresh tokens on the standard flow.
- `web-app` enables the standard flow, without which the line above holds
  because the client mints nothing at all, and is a public client: it runs in
  a page and can keep no secret.
- `web-app` and `mobile-app` are enabled, since a disabled client keeps the
  whole shape and signs nobody in.
- **A deployed realm asks for TLS and slows password guessing**: `sslRequired`
  is `external` or `all`, and `bruteForceProtected` is on. The local export
  turns both off, for plain HTTP on localhost and its documented logins.
- `directAccessGrantsEnabled` is **off on every client in a deployed realm and
  on for `web-app` in the local one**. That is the one obligation that
  inverts, which is why `--kind` is required and has no default: §11.2
  documents the password grant as a local affordance a deployed realm turns
  off, and §14.1's documented login *is* that grant. Keycloak's built-in
  `admin-cli` keeps it on by default, so a deployed realm turns it off there
  too.
- **Every client, named or not**, so a built-in or newly added one is judged:
  no device-authorization, CIBA, token-exchange or JWT-authorization-grant
  attribute is on (`GRANT_ATTRIBUTES`); a standard-flow client's redirect URIs
  each land on Keycloak's own host or on a named host with no wildcard, a
  relative one judged as its `rootUrl` resolves it, a custom-scheme one needing
  a host only to end in a wildcard, and a web one `https` in a deployed realm; a
  public standard-flow client sets PKCE to `S256`; and no client declares `*`
  as a web origin. A client leaving `standardFlowEnabled` unset is judged as
  one with it on, because Keycloak turns it on.
  `check_every_client` is the list. Keycloak's built-in `account` client
  ships without PKCE, so a deployed realm sets `S256` on it or turns its
  standard flow off.
- **Every mapper, on any client or client scope, is of a type the shipped
  realm uses** (`MAPPER_TYPES`, `check_mapper_types`), and any other is
  refused. Keycloak has types that put a role into the token, rename one, or
  write a claim or an audience under a key the gate does not read; a deployed
  realm that needs another type adds it to the shipped export and to the
  list. `check_audience_scope` judges the `commerce-api` scope instead, more
  narrowly.
- **`web-app` and `mobile-app` each declare a browser origin.** Keycloak
  grants CORS to none by default, and a client that runs its token exchange
  from a page cannot read its own token response without one — silently,
  because the request is CORS-safelisted and nothing preflights. The entries
  are judged for shape and not for value: non-empty, no `*`, no `+` on a
  client whose redirect URIs imply no origin, and each remaining entry equal
  to the canonical origin a browser would send
  ([ADR-046](../../docs/backend-architecture/adr/ADR-046-each-client-declares-a-browser-origin-and-the-gate-asserts-the-shape.md)).
- **`mobile-app`'s own shape**, and the realm's refresh-token rotation behind
  it — cited rather than enumerated here, because
  [ADR-044](../../docs/backend-architecture/adr/ADR-044-the-native-client-holds-a-refresh-token-and-the-realm-rotates-it.md)
  argues each of them but the next and `check_mobile_client` is the list.
- **`mobile-app` holds `offline_access` on neither scope list**: an offline
  token outlives the sign-in session and its idle limit, so one taken from a
  device would stay good after the customer signs out.
- **`shipping-worker`'s own shape**, as far as a client object reaches: one
  such client, confidential, service accounts on, no interactive flow, and
  `commerce-api` a default client scope and not an optional one — cited rather
  than enumerated here, because
  [ADR-052](../../docs/backend-architecture/adr/ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)
  argues each of them and `check_worker_client` is the list. The grant itself
  is not among them: a service account's roles live on its user, which this
  gate does not read, so the token client's own check is the other half
  (ADR-052).
- **Each worker's token is capped at its grant**, in both realm kinds:
  each client `SCOPE_CAPS` names turns full scope off, maps exactly its
  ADR's roles into its own scope, holds no scope that maps a role, and
  defines no role of its own — cited rather than enumerated, because
  [ADR-077](../../docs/backend-architecture/adr/ADR-077-a-workers-token-is-capped-by-its-clients-scope-and-the-realm-gate-reads-the-cap.md)
  argues it and `check_scope_cap` is the list. An over-grant on the account
  then reaches no token, which is why the account itself can stay unread.
  For `exchange-api`, whose host does not refuse a wider token, the cap is
  the only control (ADR-368). The suite holds `SCOPE_CAPS` to every
  service-account client of the shipped export that has a scope mapping.
  The cap is judged as Keycloak expands it: the mapped roles and what they
  compose equal the grant, which for the contact worker is
  `GrantCheckedTokenCache.Grant`, **read out of the declaration** as the
  lifetime is. A deployed realm that widens what `view-users` composes fails
  (ADR-088).
- **A worker's client is owed while its host is in the tree**, and refused
  once it is not (`absent_workers`,
  [ADR-447](../../docs/backend-architecture/adr/ADR-447-the-empty-platform-loses-one-shared-artefact-at-a-time-3032-amending-adr-102.md)):
  a platform that removed the service has no use for the client's secret and
  grant, in the local realm or a deployed one. The host's project file says
  which it is, so a moved `GrantCheckedTokenCache.cs` still stops the gate.
  `web-bff` is owed the same way while `Program.ClientCredentials.cs` is there,
  since the BFF itself outlives every service
  ([ADR-455](../../docs/backend-architecture/adr/ADR-455-the-bffs-own-grant-goes-with-the-last-hop-that-presents-it-3032-amending-adr-454.md)).
- **Every other client that reads an address is held to `shipping-worker`'s
  terms**, in both realm kinds: the two bullets above and the token writers
  below. It belongs to a service outside the platform, so no list here names
  it: `address_readers` finds each client whose own scope mapping, or a client
  scope it holds, maps `orders:delivery-address`
  ([ADR-344](../../docs/backend-architecture/adr/ADR-344-a-fulfilment-service-outside-the-platform-reads-an-orders-address-under-a-client-of-its-own-and-erases-its-copy-2520.md)).
  A client of the platform's own that maps it is refused, whatever its shape.
- **The `commerce-api` scope writes exactly the audience and the claim**:
  one audience mapper and one `permission` role mapper, each naming the
  client `AuthenticationExtensions.Audience` declares, and no other mapper
  (`check_audience_scope`, ADR-088). That audience is **read out of the
  declaration**, as the lifetime is. Every client holding the scope gains
  what it writes, which is why the bullet below can leave the scope out.
- **Only the `commerce-api` scope names the audience or writes the
  `permission` claim** on each client `NAMED_CLIENTS` lists: no audience
  mapper, and no mapper whose claim is `aud` or `permission`, on the client
  itself or on any other scope it holds (`check_token_writers`, ADR-077,
  ADR-088). The `roles` scope's audience-resolve mapper still adds each client
  whose roles the token carries. On each worker the cap bounds it: for
  `notifications-worker` that is `realm-management`, an audience no service
  validates. The clients with no cap already carry the audience every service
  validates.
  `kc-admin-api`'s mapper on `notifications-worker` is of another type and
  writes the admin API's audience, which no service validates either (ADR-207).
- **`notifications-worker`'s own shape**, as far as a client object reaches:
  one such client, confidential, service accounts on, no interactive flow,
  `commerce-api` in neither scope list, `roles` in one and `kc-admin-api` a
  default, that scope carrying the admin API's audience mapper
  ([ADR-207](../../docs/backend-architecture/adr/ADR-207-the-contact-readers-client-holds-keycloaks-kc-admin-api-scope-defined-in-the-realm-from-keycloak-2682-2003-amending-adr-052.md))
  — cited rather than enumerated here, because
  [ADR-052](../../docs/backend-architecture/adr/ADR-052-a-contact-is-read-from-its-owner-by-a-worker-and-kept-in-the-readers-own-table.md)
  and [§11.5](../../docs/backend-architecture/11-identity-authorization.md)'s
  table argue them and `check_contact_client` is the list. Its grant,
  `view-users` on `realm-management`, is unread for the reason the
  `shipping-worker` bullet gives, and capped as the cap bullet says.
- **`web-bff`'s own shape**, on the address reader's terms: one such client,
  confidential, service accounts on, no interactive flow, and `commerce-api`
  a default client scope and not an optional one — §11.5's row, and
  `check_bff_client` is the list.
- **`exchange-api`'s own shape**, on the address reader's terms and only where
  a realm holds the client, since a deployment that names no ERP creates none
  ([ADR-368](../../docs/backend-architecture/adr/ADR-368-exchange-reads-an-erp-page-by-page-and-hands-each-record-to-its-owner-2499.md)):
  at most one such client, and `check_import_client` is the list.

- **Only an administrator writes `phoneNumber`, `phoneNumberVerified` or
  `phoneNumberVerifiedUntil`**
  ([ADR-270](../../docs/backend-architecture/adr/ADR-270-sms-is-a-third-channel-sent-over-a-neutral-protocol-to-a-number-the-customer-cannot-edit-2505-amending-adr-052-and-adr-120.md),
  [ADR-408](../../docs/backend-architecture/adr/ADR-408-a-proved-telephone-number-lapses-unless-it-signs-in-again-3096-amending-adr-052-adr-270-adr-285-adr-303-and-adr-313.md)),
  in both realm kinds, because Keycloak never clears the verified flag when the
  number changes, and a customer who could write the date would never lapse
  (`check_user_profile`). A declared attribute's
  `permissions.edit` is exactly `["admin"]`: an empty list is safe but gives
  the contact read no number, so it is refused too. An undeclared one is
  written through `unmanagedAttributePolicy`, and only `ENABLED` reaches a
  user; `DISABLED`, `ADMIN_VIEW`, `ADMIN_EDIT` and an absent policy pass, and
  an unknown value is refused. The local export with no profile component runs
  on Keycloak's default profile, which declares none of them and sets no
  policy, so it passes; a deployed realm with no `userProfile` is refused, since
  `read_admin.py` always writes one. The fetch needs `view-realm`, which the
  account holds already. The telephone sign-in writes all three on an account
  it makes, and the date at each sign-in, as Keycloak itself and not as the
  user, so the profile's edit permission does not reach it.
- **The telephone sign-in is an alternative of the browser flow, ahead of
  its forms**
  ([ADR-303](../../docs/backend-architecture/adr/ADR-303-a-customer-signs-in-by-telephone-and-a-one-time-code-through-the-platforms-own-keycloak-authenticator-2506.md)),
  wherever a realm holds the step: in the flow `browserFlow` names, as
  `ALTERNATIVE`, at a priority below its one `forms` subflow's
  (`check_phone_step`). A required step would put every password customer
  through the telephone, and one after the forms would never be asked for.
  The local realm must carry its flows and hold the step, since the stack
  ships the extension; a deployed realm need not, and `read_admin.py` fetches
  no flows, so the check judges a deployed realm's flows only where an export
  carries them.

## What it does not check

- **Whether a declared browser origin is the right one.** The shape is checkable
  from here and the value is not: what a packaged app's browser origin actually
  is comes out of `capacitor.config.ts` in the `blueprint-frontend`
  repository, which this one neither owns nor can read. A realm naming an
  origin the app does not send passes this gate and fails on the device. Only
  a packaged build reaching the stack establishes the two are the same, and
  that round trip belongs to the sibling repository rather than to a check
  this file could grow.
- **`ClockSkew`.** It is the other half of ADR-033's 330 and it is not a realm
  setting at all — it is `Common.Web`'s, pinned by `JwtAuthenticationTests`.
  An operator told to configure a realm `ClockSkew` would go looking for
  something that does not exist.
- **Everything else in the realm — and it does not merely decline to check
  it, it does not hold it.** What the gate judges is a projection of the keys
  `REALM_FIELDS`, `CLIENT_FIELDS` and `CLIENT_ATTRIBUTES` name, plus each
  mapper's name, type, claim and the client it names (`MAPPER_FIELDS`,
  `MAPPER_CONFIG`), each scope's name, the scope mappings' subjects and role
  names, each role's name and the role names it composes, each worker's
  effective scope, the user profile's policy and each attribute's name and
  `permissions.edit`, and the browser flow's name with each flow's alias and
  its executions' authenticator, subflow, requirement and priority. So the
  rest of a mapper's configuration, the users and their role mappings, the
  development logins and every client secret are not in the object at all.
  The profile is realm configuration and is read; the users it describes are
  not. Those belong
  to `tests/Common.Web.Tests/RealmImportTests.cs`, which is not superseded.
  The projection is also why no message here can leak a credential: there is
  none to leak.
- **A worker's service account in a deployed realm.** Reading users would
  hand this credential every profile in the realm, so the account is left
  unread and its token capped instead (ADR-077). What a mapped role composes
  is read, as the cap bullet says; what the account itself holds is not, and
  the contact worker refuses a token whose `realm-management` roles are not
  exactly the three.
- **An address reader that maps nothing.** A client whose full scope is on puts
  every role of its account in its token, and one nobody named here that holds
  `orders:delivery-address` that way alone is not found, since accounts are
  unread. Nor is one whose mapping is another role that composes it
  (ADR-344).
- **A realm with more clients than the ceiling.** The client list is read in
  one request asking for far more than any realm this platform will have, and a
  response *at* that ceiling stops the run rather than being truncated.
- **Whether the answer was filtered — directly.** Keycloak applies `max` to the
  client-model stream and then drops the representations the caller may not
  see, so a filtered list and a complete one look the same and no ceiling or
  page boundary can tell them apart. What is checked instead is the premise:
  `read_admin.py` reads the roles out of its own token and stops before asking
  unless the account holds `view-clients`, and on any role beyond the read
  roles `PERMITTED_ROLES` names, so `realm-admin` is refused as too wide. The
  token is decoded and **not verified**, which is safe because nothing is
  authorised on it — the server issued it and the server enforces the roles;
  it is read to find out whether this account could see the whole realm.
  **`view-realm` alone is not enough** and reads as though it should be:
  Keycloak defines it as a non-composite role granting nothing else, so it
  carries no client visibility. The suite asserts that against §14.1's export
  rather than restating it here. It is required beside `view-clients` all the
  same, because without it the realm is answered with its token settings left
  out
  ([ADR-078](../../docs/backend-architecture/adr/ADR-078-the-realm-check-requires-view-realm.md)).
- **A realm edited since the last scheduled run.** Between rollouts the realm
  is read on `realm.yml`'s schedule, so what bounds the window a drift is live
  in is that cadence and ADR-040's runtime guard together — nominally an hour
  of the first, and only as reliably as GitHub runs a schedule, which is best
  effort: a run can be delayed or dropped under load, without a red one. For
  the token lifetime the second gates *remaining* life rather than the issued
  one. A shorter cron is a one-line change; what would make the hour a bound
  is the monitor the next bullet names, and what the job cannot become is
  continuous — the section below says what a red run does.
- **Whether the schedule is still running.** A dropped run and the sixty-day
  suspension are the same silence at two scales: GitHub sheds or delays a
  scheduled run under load, and suspends the `schedule` trigger outright in a
  repository with no commit for sixty days, and neither leaves a red run — a
  stabilised service is exactly the repository with no commits and exactly the
  one the window is longest on. Nothing in this tree can observe its own
  absence; what closes both is a monitor outside GitHub asking whether this
  workflow ran in the last day, and that is an operating decision this file
  names rather than takes.
- **Which realm a *future* rollout will install.** The authority is read from
  the release as it stands, so a rollout that also changes `identity.authority`
  checks the realm it is leaving. Nothing here does that — `-f
  stable-values.yaml` carries the value forward — but a change that started
  moving authorities would owe this file a second look.
- **Anything about a cluster.** Neither deployed moment has ever run, because
  no dispatch of `deploy.yml` has reached a cluster and the cluster run
  ([its README](../../tools/cluster/README.md)) leaves the realm steps out, and
  the scheduled job's first command is a `helm get values` that needs the same
  missing login. What has been executed is the local half — which is exactly
  why the local half exists: a deploy-time check nothing has ever run is a
  check nobody has established is looking at anything.

## What a red scheduled run means

`realm.yml`'s `deployed` job files an issue when its judgement goes red, or
comments on the open one — titled *The deployed realm no longer holds section
11's token obligations, or could not be read*, labelled `security` and
`critical`, linking the run. It is an issue and not a runbook because
`docs/runbooks/` is one file per Prometheus alert and its gate fails on a
runbook with no alert behind it; nothing in §13.6 fires this, so the procedure
is here.

1. **Read the run log first, and decide which of the two it was.** The job
   cannot tell a drifted realm from a realm it could not read — an expired
   credential and a raised lifespan are both red — and it labels for the
   worse case on the rollout's rule that a realm nobody can see holds no
   guarantee anybody can state. Each workload is its own log group; the
   `realm-gate:` lines name the field and the client, and a `read_admin.py`
   refusal names what it could not do.
2. **A drift is corrected in the realm, never in the gate.** The obligations
   are the list above and every one of them is a setting ADR-033 or ADR-034
   rests on. Deleting or loosening the check to clear the issue converts a
   realm that was seen to be wrong into one nobody looks at, which is the
   state #157 was filed about.
3. **A credential failure is [`docs/secrets.md`](../../docs/secrets.md)'s
   rotation procedure**, and until it is done the next rollout is refused as
   well — the same credential, the same refusal.
4. **Close the issue on a green `workflow_dispatch` of `realm.yml`**, from
   `main`, and on nothing weaker. A run that goes green because the schedule
   was disabled is the sixty-day silence above, arranged by hand.

**Nothing deploys onto the drift meanwhile.** `deploy.yml` runs the same
judgement before any rollout changes anything, so what the issue tracks is the
window in which the realm is live as it stands — and the token lifetime's half
of that window is already bounded at every host by ADR-040.

**The job is opted in, and the opt-in is not the skip this repository
refuses.** `deploy.yml` runs on `workflow_dispatch` alone because a rollout on
`push` would go red on every merge for want of a cluster; an hourly job would
do that twenty-four times a day. The skip refused elsewhere reads a *runtime*
failure as absence; this guard reads a *configuration*: the repository
variable `REALM_CHECK_SCHEDULED` is set to `enabled` by whoever provisions the
`production` Environment, and until then there is no realm for the job to be
silent about. Once it is set nothing below it is optional. A repository
variable rather than an Environment one, because a job-level `if:` is
evaluated before the job enters its Environment.

## The credential

`read_admin.py` needs four values and stops naming every one that is missing,
and they arrive from two different places on purpose. **Two callers hold
them**: the rollout, once per dispatch, and the scheduled job, once an hour —
the second consumer [`docs/secrets.md`](../../docs/secrets.md) argues as a
second grant, and it is the same account with the same reads.

**Two are configured.** `KEYCLOAK_CHECK_CLIENT_ID` and
`KEYCLOAK_CHECK_CLIENT_SECRET` come from the `production` GitHub Environment;
[`docs/secrets.md`](../../docs/secrets.md) carries how the service account is
provisioned and rotated, and why it is the one credential here that reaches no
row of §15.4's table.

**Two are derived.** `KEYCLOAK_BASE_URL` (the **server root**, not the realm's
issuer URL) and `KEYCLOAK_REALM` are written into `$GITHUB_ENV` by
`realm_check.py authority` in the rollout, and exported per release inside the
scheduled job's loop, out of the `identity.authority` the release is running
with. A realm named beside the chart rather than out of it is a check that can
pass on a realm nobody is deploying to.

**And one pins where the credential may be sent.** `KEYCLOAK_TRUSTED_ORIGIN` is
a third Environment variable, and it is what keeps the derivation above from
being worse than the hole it closed: `identity.authority` lives in the cluster,
so deriving the *origin* from it would let whoever can edit a release have this
job post its client secret to a host of their choosing. The origin is pinned
here, the realm is derived there, and `authority` refuses a release whose
authority names any other origin.

A base URL that is not `https` is refused: the bearer token that fetch obtains
can read every client secret in the realm. So is a redirect — `urllib` carries
an `Authorization` header onto a redirected request, and the `https` check says
nothing about where a 302 leads.
