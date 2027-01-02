# The age of the pins moved by hand

**The claim: a version Dependabot does not move, and this repository has
listed here, is reported once a newer one is released.** Dependabot opens a
pull request for a package, an action or an image. The pins below it either
cannot read or is told to leave, so without this nobody hears that one is old.

## What it reads

Each pin in the file that owns it, and the releases its publisher lists. The
list is `PINS` in `pin_age.py`:

- **The .NET SDK** in `global.json`, against its channel's newest
  ([§4.4](../../docs/backend-architecture/04-solution-structure.md)).
- **Helm** in every workflow that states its version, against the newest of its major. A
  new major changes what a chart may render to, so it is a decision.
<!-- Removed with: Catalog, Inventory, Notifications, Ordering, Payments, Receipts, Shipping -->
- **k3s**, the cluster run's image, in `tools/cluster/cluster.py`, against the
  newest patch of its Kubernetes minor. A line that has ended is reported as
  not read.
- **Prometheus**, the cluster run's image, in `tools/cluster/rollout.py`, against the
  newest of its major.
<!-- /Removed with -->
- **`actionlint`** in `ci.yml`. How it moves is
  [its own README](../workflow-lint/README.md)'s.
- **RabbitMQ's minor** in the broker's Dockerfile, against the newest of its
  major, and **the delayed exchange plugin** beside it, against the newest
  built for the minor the broker has
  ([ADR-438](../../docs/backend-architecture/adr/ADR-438-the-broker-runs-rabbitmq-4-4-with-cloudamqps-delayed-exchange-3046.md)).
  A new broker minor waits for a plugin built for it.

A pin it cannot find, or finds twice with two versions, and a release list it
cannot read are failures of their own, so a check that read nothing never
reports the pins current.

## What it does not claim

- It finds no pin by itself. A new one that nothing updates is a row added to
  `PINS`.
- It says a release exists, not that it is safe to take.
- The versions `dependabot.yml` holds back as decisions, such as a package's
  major, are not read: each has its issue.

## How it runs

`pin-age.yml` runs it weekly and on dispatch, and files an issue for a red
run, or comments on the open one. It is no gate: a release published on a
Tuesday must not turn an open pull request red. Its suite runs in the
`pipeline-gate` job of `ci.yml`. Locally, the second line reads the network:

```bash
py -3.14 -m unittest discover -s .github/pin-age
py -3.14 .github/pin-age/pin_age.py
```
