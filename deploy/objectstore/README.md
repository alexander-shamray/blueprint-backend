# The object store check

**What §10.8's permissions are asked of a deployed store, and what this tree
deliberately does not check.**

[ADR-110](../../docs/backend-architecture/adr/ADR-110-the-deployed-object-store-is-checked-between-rollouts-985.md)
is the decision. [§10.8](../../docs/backend-architecture/10-api-gateway.md)
states that neither of the two image credential pairs can list a bucket or
delete, and that the BFF's writes under `uploads/` and nothing else; Compose's
store is held to it by `ProductImageStoreTests`, and this is the same question
put to a store this repository does not run.

```bash
py -3.14 -m unittest discover -s deploy/objectstore
py -3.14 deploy/objectstore/store_check.py check     # needs the variables below
py -3.14 deploy/objectstore/store_check.py accounts  # Compose's store, read as files
```

## What it asserts

First, the two requests the pairs are allowed
([ADR-148](../../docs/backend-architecture/adr/ADR-148-the-object-store-check-writes-a-sentinel-with-the-bffs-pair-and-reads-it-back-with-catalogs-1221.md)):

- the BFF's pair writes an empty object under `uploads/`, at a key named for
  this run, and the store answers `200`;
- Catalog's pair reads it back, and the store answers `200` with an empty body.

A bucket the pairs have no grant on refuses every probe below exactly as the
right bucket does, so only an allowed request tells the two apart: a wrong
`OBJECT_STORE_BUCKET` fails at the write. So does a bucket that does not exist
on a store that answers it `403 AccessDenied` rather than `404`, as Compose's
SeaweedFS does. The object is left for `uploads/`'s
one-day expiry, since neither pair can delete. Then, with each pair, the store
answers `403` with the code `AccessDenied` to:

- a delete of a key nothing holds under `uploads/`;
- the same under `products/`;
- a list of the bucket.

And to a write under `products/` by the BFF's pair, at a key named for this
run
([ADR-215](../../docs/backend-architecture/adr/ADR-215-the-object-store-check-asks-the-bffs-pair-to-write-under-products-and-must-be-refused-2166-amending-adr-110.md)).

A delete names an absent key so that a store which wrongly allows it removes
nothing: authorisation is decided before existence. The write sends no body
and signs a payload hash that is not the empty body's for the same reason:
authorisation is decided before the body is read, so a refusal still answers
`AccessDenied`, and a store that wrongly allows the write fails the hash
rather than storing a public object that never expires. A store that does not
verify the payload's hash would keep that empty object, on a run that is red
for it.

**Anything else fails the run**, and the reasons are the suite's cases: a `2xx`
is a permission that exists; a `403` with another code (`InvalidAccessKeyId`,
`SignatureDoesNotMatch`) is a pair the store does not know, which would read as
a refusal and pass a rotated secret; a `404` is not a refusal, and
`NoSuchBucket` names no bucket the store holds; an unreachable store and an
unset variable are not answers.

`accounts` asks no store. It reads the files Compose's is made from and holds
them to the same pairs: each account in `s3.json` is a pair `PAIRS` names, a
unit holds its access key, and each of its policies has a file and a line of
`init.txt`, with no policy left that no account names. An account that outlived
its service fails it. `ci.yml`'s `removal-build` runs it after each service is
taken out, which for every service but Catalog leaves the store as shipped
([ADR-447](../../docs/backend-architecture/adr/ADR-447-the-empty-platform-loses-one-shared-artefact-at-a-time-3032-amending-adr-102.md)).
A platform without Catalog has one pair, and its sentinel is not read back.

## What it needs

| | |
|---|---|
| Variables | `OBJECT_STORE_ENDPOINT`, `OBJECT_STORE_BUCKET`, `OBJECT_STORE_REGION`; `OBJECT_STORE_ADDRESSING` (`virtual` for a store reachable only by a virtual-hosted name, `path` when unset) |
| Secrets | `OBJECT_STORE_BFF_ACCESS_KEY`, `OBJECT_STORE_BFF_SECRET_KEY`, `OBJECT_STORE_CATALOG_ACCESS_KEY`, `OBJECT_STORE_CATALOG_SECRET_KEY`, `OBJECT_STORE_HEARTBEAT_URL` |
| Repository variable | `OBJECT_STORE_CHECK_SCHEDULED`, `enabled` |

Where they live, why the endpoint is pinned and how to rotate them are
[`docs/secrets.md`](../../docs/secrets.md)'s.

## Provisioning it

The `production` Environment must already exist and admit `main` alone. Put
every variable and secret above, bar the optional addressing one, in your
shell's environment; `apply` sets the repository variable itself, last. Then:

```bash
py -3.14 deploy/objectstore/provision.py check    # what is still missing
py -3.14 deploy/objectstore/provision.py apply    # sets it, the opt-in last
```

Create the monitor first and use its ping URL as `OBJECT_STORE_HEARTBEAT_URL`:
any service that alerts when a URL has not been requested for longer than a
grace period will do, with a period a little over a day.

## What it does not check

- **That the policy allows everything the services need.** The check makes
  the BFF's write and Catalog's read of `uploads/`, and never Catalog's write
  under `products/`, which would leave a public object that never expires. A
  deployed upload proves the rest.
- **That `uploads/` expires.** The check relies on the expiry to remove its
  sentinels and does not verify it; a store without the rule keeps one empty
  object a day.
- **Anything outside the store's own policy**, such as a CDN or a bucket ACL
  that grants a delete around it.
- **That the monitor exists.** A green run requests the heartbeat URL, so a
  schedule GitHub shed or suspended is heard as silence, but only by a
  monitor the deployment created ([ADR-114](../../docs/backend-architecture/adr/ADR-114-the-object-store-check-sends-a-heartbeat-and-is-provisioned-by-a-script-995-996.md)).

## What a red run means

A red run of the deployed check files an issue labelled `security` and
`high`, or comments on the open one ([ADR-111](../../docs/backend-architecture/adr/ADR-111-a-red-object-storeyml-run-files-a-tracker-issue-or-comments-on-the-open-one-988.md)).
The run log says which of three things it was, per credential pair:

- **The store refused the sentinel's write or its read `AccessDenied`.** Either
  `OBJECT_STORE_BUCKET` names a bucket the pairs are not granted on, or the
  policy has lost an access the services need. Correct whichever it is, then
  dispatch the workflow and close the issue on the green run.
- **The store allowed a delete, a list or the BFF's write under `products/`**,
  or answered with a code other than `AccessDenied`; an allowed write answers
  a hash mismatch, usually `400 XAmzContentSHA256Mismatch`. The policy has
  drifted from §10.8: correct it, then dispatch the workflow and close the
  issue on the green run.
- **The store could not be asked**: an unreachable endpoint, an unset variable
  or a pair the store does not know. Nothing is established either way, so
  treat it as an allowed delete or list until the run is green.
