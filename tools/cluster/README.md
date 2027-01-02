<!-- Removed with: Catalog, Inventory, Notifications, Ordering, Payments, Receipts, Shipping -->
# The cluster run

The charts are rendered by [`deploy/helm/smoke.sh`](../../deploy/helm/README.md), which reaches no cluster. This tool
starts one, in one of two runs. `cluster.py` installs a service from the repository's own chart and images, asks it for
something, and rolls it by the steps `.github/workflows/deploy.yml` runs. `releases.py` installs every release, walks
an order through them, tries the network policies and loses the databases' server to restore it. A run is short-lived:
it removes what it made. This README owns what a pass of each proves and what it does not.

```bash
py -3.14 tools/cluster/cluster.py run          # start, install, ask, roll, remove
py -3.14 tools/cluster/releases.py             # every release: install, order, policies, restore, remove
py -3.14 tools/cluster/cluster.py run --keep   # leave a cluster that passed; releases.py takes --keep too
py -3.14 tools/cluster/cluster.py down         # remove a kept one, of either run
cd tools/cluster && py -3.14 -m unittest       # the suite; needs no Docker
```

It needs Docker, `git`, `bash`, `helm` and `kubectl` on `PATH`, and nothing else: on Windows the `bash` is the one
beside `git`, and Kubernetes is k3s in one privileged container, whose version is `K3S` in `cluster.py`. The container
is `blueprint-cluster`, so a machine runs one of either at a time, and a second run refuses rather than replacing it.
The API is published on loopback, on a port Docker picks. The images a run builds stay in Docker, so the next one
builds from their layers.

Helm is the major version `deploy.yml` pins, and a run refuses any other. Under Helm 4 the promotion fails: it applies
on the server, where the autoscaler's floor the rollout patched is another manager's field.

With `--keep`, `artifacts/cluster/kubeconfig` reaches the cluster and `artifacts/cluster/ca.crt` is the authority its
stores' certificate is signed by:

```bash
kubectl --kubeconfig artifacts/cluster/kubeconfig get pods -A
```

## What `cluster.py run` does

1. Builds the service, its migrator, the broker and Keycloak from Compose's own model, under a project and a tag of its
   own, and takes SQL Server's and the collector's images from the same model. It builds the service and its migrator a
   second time from the commit before `src/Services/Payments` last changed, which is the earlier release.
2. Makes a throwaway certificate authority and one certificate for the stores, and adds the authority to the service's
   images as the only one they trust.
3. Starts the cluster and hands it the images from this machine's Docker, so no registry is involved.
4. Starts SQL Server, RabbitMQ and Keycloak in the namespace `stores` (`stores.yaml`), and in `observability` the
   collector, on Compose's configuration, and a Prometheus (`telemetry.yaml`).
5. Installs the earlier `payments-api` in the namespace `commerce` with `helm upgrade --install`, its migration hook
   included, from that commit's own chart and `values/payments-api.yaml`, and waits for the replicas the chart's
   autoscaler keeps.
6. Sends three requests: one with no token is refused, one with `demo`'s token lists the payment channels, and one for
   a payment nobody opened is looked up in the database and not found.
7. Rolls releases over it, as below, and sends the three requests again to the one that replaced it.

A step that fails prints the cluster's pods, warnings and logs before the cluster is removed, and the run exits 1.

Payments, because the database, the broker and Keycloak are the only stores its chart names.

## The rollouts

`rollout.py` reads the scripts out of `deploy.yml`'s `rollout` job and runs them, so what climbs the ladder here is what
would climb it in production: the guards on the workload and the tag, the scale-up, the climb with its verdicts from
[`deploy/canary/`](../../deploy/canary/README.md), and the cleanup. The steps it leaves out are in `NOT_RUN`, each with
its reason, and a named step the job gains fails the suite until it is in one list or the other.

| Release | What is wrong with it | How it has to end |
|---|---|---|
| `cluster-unmigrated` | its migrator exits with an error | refused by the hook, before a pod of it starts |
| `cluster` | one write in ten of the canary's pods fails | refused on its error rate |
| `cluster` | each write of the canary's pods waits two seconds | refused on its p99 |
| `cluster` | nothing | promoted |

The two middle faults are a trigger in the database that acts on the canary's pods alone, so the same image is refused
twice and then promoted. After each rollout the tag served, the canary's absence and the autoscaler's floor are checked.

Two streams arrive all the while (`traffic.py`). `OrderPlaced` is published to the broker with Ordering's account, which
is what the canary is judged on, since `payments-api` declares the `consume` signal alone; at the end every order the
broker took has to be recorded. That wait lasts while the count of recorded orders grows, so a slow drain passes
(`STALL_SECONDS`, `DRAIN_SECONDS`), and a failure prints the count, what is left in the endpoint's queue and its error
queue, and why the first messages there were parked, as below. A pod asks the service through its Service with `demo`'s
token, and the run prints how many of those requests failed and fails itself above one in a hundred.

**SQL Server and the broker request processor time** (`stores.yaml`), because a promotion starts pods enough to fill the
node. An order whose every retry meets a stalled database is parked in the error queue (§9.8) and never recorded, which
is what production owes it and a red run here.

**A run may end with one order parked, and why is not known yet** (#3346). Nobody replays it here, so the count stays
one short and the run fails once `STALL_SECONDS` have passed. A stalled database parks orders only when it outlasts
their retries: none was parked by a stall of 80 seconds, by pods restarted or killed under traffic, or by the one write
in ten that fails. The failure prints the exception, host, time and stack of the first parked messages (`FAULTS_SHOWN`),
from the headers MassTransit writes; the pod itself may be gone by then. Put that text on the issue before the job is
run again.

**The ladder dwells five minutes a rung rather than ten**, in a copy of `canary.json` the run makes: with the plan's own
dwell a run would take over an hour. The canary's p99 leaves the first `WARM_UP_MINUTES` of a window out, so here it is
read over the three minutes after them. A shorter dwell would leave too few exports to read: the images set no export
interval, so the metrics leave once a minute, as a deployed pod's do, and `increase` reads nothing from one sample.

**The same copy raises `latencyP99FloorSeconds` to half a second**, the p99 up to which a canary is not compared with
the stable track. At the 5% rung three minutes of this traffic are about 500 messages, so the slowest five set the p99,
and a stall on a busy runner can reach that many: read over one minute, a good release was rolled back at 0.172 s
against 0.080 s. The slow release reads over two seconds, so it is refused as before. `canary.json` itself keeps its
floor, because a production rung is read for longer. The weights and every other threshold are the plan's.

## What a pass of it proves, and what it does not

The API server accepts the chart's manifests under the `restricted` Pod Security posture, the migration hook runs before
the pods, and the autoscaler's minimum of replicas becomes ready. Every store is dialled over TLS, with nothing named
under `transport.plaintext` and no connection told to trust any certificate (ADR-079). k3s enforces the chart's
NetworkPolicies, so the edges the service needs are open, the gateway's to its Service among them.

A release is promoted over an earlier one under traffic, each of the three bad ones is refused for its own reason, and
the queries the verdict rests on match the series a collector on Compose's configuration hands to Prometheus.

It does not prove that:

- the policies refuse anything, since nothing here tries an edge they close (`releases.py` does);
- §7.1's two database logins are enough, since both Secrets hold `sa`, as on Compose;
- the earlier release runs on the later one's schema, unless the last change to the service brought a migration;
- a slow leak or a rare fault is caught, which is what the plan's longer dwell is for;
- a release whose p99 is worse than the stable track's but under half a second is refused, since the floor here is
  raised;
- the `http` and `saga` signals are read, since `payments-api` declares neither;
- a deployed collector takes the track from the pod (ADR-224): here it is the one the sender reports;
- the images are signed or the realm is checked, since those steps are in `NOT_RUN`;
- replicas spread, since there is one node.

## What `releases.py` does

1. Renders every chart under `deploy/canary/deployables/` with `releases.json`'s values, builds the images they name,
   and makes every Secret they mount from what Compose gives the same variable of the same host. Compose has no mail
   password and no key for the assistant's model, so those two are made up.
2. Starts the stores `cluster.py` starts, both Redis instances, the mail sink and the simulators of the payment
   provider, the carrier, the fiscal channel and the SMS provider, each on Compose's image and files. They are dialled
   over TLS too; nginx stands in front of each simulator, which has none.
3. Installs the releases, with the migration hook where the chart has one, after the ones that run what Compose's
   `depends_on` names. That holds a first install's order ([`deploy/helm/README.md`](../../deploy/helm/README.md)), and
   starts Ordering and the BFF before Catalog, whose seeded prices are announced once.
4. Walks an order, as `deploy/compose/walk-an-order.sh` does: `demo` places it through the gateway, and the buyer's
   read has to say that the goods have left.
5. Dials past the network policies, as below.
6. Loses the databases' server and restores it, as below.

What differs from a deployment for the run's sake: the migrators Compose seeds are told to seed by their image, since
no chart can (§14.3); every image trusts the throwaway authority and no other; and each release asks for less processor
and memory than its chart states and scales to three replicas at most, since there is one node.

### The network policies

`policies.py` puts a container into one pod of every release, so the policy it is under is the release's own, and dials
every port the pods of `commerce`, `stores` and `observability` declare, and the API server. A pod no policy names does
the same from `commerce` and from `stores`. What opened is compared with what the NetworkPolicies on both ends name,
read back from the cluster: a port that opened past them fails the run, and so does an edge they name that stayed shut,
which is also what tells a refusal from a store that is down. A release with no policy on its ingress or its egress
fails it too.

Whether a policy names the right edges is `deploy/helm/smoke.sh`'s to judge. A migrator's own policy is not dialled
past, since its pod is gone by then; it reaches its database under it.

### The lost store

[ADR-064](../../docs/backend-architecture/adr/ADR-064-every-store-is-run-outside-this-repository-to-a-stated-recovery-point.md)
demands that whoever runs a service's database has rehearsed its restore. `restore.py` is that rehearsal on SQL Server,
which here holds every service's database:

1. Shipping is scaled to nothing and an order is placed, so that it waits for its parcel with a three-day timer armed;
2. every database is backed up in full, the copies leave the server, and the orders, the payments and the sagas in them
   are noted;
3. another order is placed;
4. the server's pod is deleted, and its disk with it, and the one that replaces it has to hold no database;
5. the copies are restored, and orders are placed until the platform takes one, with no release restarted by hand;
6. Shipping is scaled back.

Every order, payment and saga has to be as it was noted, and the order placed after the backup has to be gone. The
broker is not lost, so it has to hold as many of the sagas' timers as before the loss, less any shorter one that was
due meanwhile. The order that waited across the restore has to be sent then, and so has the one taken after it. The run
prints **the data lost**, which is that order and the rows fewer in each database, and **the time taken**, from the
deletion to the first order taken, split into the server, the data and the hosts.

Neither figure is a recovery point or a recovery time for a deployment. The loss is whatever was written since the last
backup, so its size is the backup's schedule, and here the databases are nearly empty and the server is a container.

### What a pass does not prove

Beside what is listed above for one service, it does not prove that:

- the broker's or Keycloak's loss can be restored, which ADR-064 demands of a deployment as well;
- a restore is consistent when one service's database goes back and the others do not, since here all go back together;
- nothing acts on the lost order afterwards: the broker still holds what was published about it after the backup;
- the object store, the ERP, the push providers, the pricing service or the assistant's model are reached, since none is
  started and nothing dials one;
- the gateway's Ingress admits anyone, since no controller runs and the order arrives by a port-forward.

## In CI

`.github/workflows/cluster.yml` runs both daily, each in a job of its own, and on a pull request and a push that change
this tool, a chart, `deploy.yml` or the canary's tree. A change to a service's source or to a store's image waits for
the daily run: it is judged by its own tests and by the Compose smoke, and a cluster on every such pull request would
cost more than it finds. A red daily run files the issue *The cluster run is red*, or comments on the open one.
