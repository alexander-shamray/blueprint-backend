# The cluster run

The charts are rendered by [`deploy/helm/smoke.sh`](../../deploy/helm/README.md), which reaches no cluster. This tool
starts one, installs a service on it from the repository's own chart and images, asks that service for something, and
rolls it by the steps `.github/workflows/deploy.yml` runs. It is short-lived: a run removes what it made. This README
owns what a pass proves and what it does not.

```bash
py -3.14 tools/cluster/cluster.py run          # start, install, ask, roll, remove
py -3.14 tools/cluster/cluster.py run --keep   # leave a cluster that passed running
py -3.14 tools/cluster/cluster.py down         # remove a kept one
cd tools/cluster && py -3.14 -m unittest       # the suite; needs no Docker
```

It needs Docker, `git`, `bash`, `helm` and `kubectl` on `PATH`, and nothing else: on Windows the `bash` is the one
beside `git`, and Kubernetes is k3s in one privileged container, whose
version is `K3S` in `cluster.py`. The container is `blueprint-cluster`, so a machine runs one at a time, and a second
run refuses rather than replacing it. The API is published on loopback, on a port Docker picks. The images a run builds
stay in Docker, so the next one builds from their layers.

Helm is the major version `deploy.yml` pins, and a run refuses any other. Under Helm 4 the promotion fails: it applies
on the server, where the autoscaler's floor the rollout patched is another manager's field.

With `--keep`, `artifacts/cluster/kubeconfig` reaches the cluster and `artifacts/cluster/ca.crt` is the authority its
stores' certificate is signed by:

```bash
kubectl --kubeconfig artifacts/cluster/kubeconfig get pods -A
```

## What a run does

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
broker took has to be recorded. A pod asks the service through its Service with `demo`'s token, and the run prints how
many of those requests failed and fails itself above one in a hundred.

**The ladder dwells two minutes a rung rather than ten**, in a copy of `canary.json` the run makes: with the plan's own
dwell a run would take over an hour. The canary's p99 leaves the first minute of a window out, so here it is read over
one minute.

**The same copy raises `latencyP99FloorSeconds` to half a second**, the p99 up to which a canary is not compared with
the stable track. At the 5% rung one minute of this traffic is about 170 messages, so the slowest two set the p99, and
one stall on a busy runner can double it: a good release was rolled back at 0.172 s against 0.080 s. The slow release
reads over two seconds, so it is refused as before. `canary.json` itself keeps its floor, because a production rung is
read over nine minutes. The weights and every other threshold are the plan's.

## What a pass proves, and what it does not

The API server accepts the chart's manifests under the `restricted` Pod Security posture, the migration hook runs before
the pods, and the autoscaler's minimum of replicas becomes ready. Every store is dialled over TLS, with nothing named
under `transport.plaintext` and no connection told to trust any certificate (ADR-079). k3s enforces the chart's
NetworkPolicies, so the edges the service needs are open, the gateway's to its Service among them.

A release is promoted over an earlier one under traffic, each of the three bad ones is refused for its own reason, and
the queries the verdict rests on match the series a collector on Compose's configuration hands to Prometheus.

It does not prove that:

- the policies refuse anything, since nothing here tries an edge they close;
- §7.1's two database logins are enough, since both Secrets hold `sa`, as on Compose;
- the earlier release runs on the later one's schema, unless the last change to the service brought a migration;
- a slow leak or a rare fault is caught, which is what the plan's longer dwell is for;
- a release whose p99 is worse than the stable track's but under half a second is refused, since the floor here is
  raised;
- the `http` and `saga` signals are read, since `payments-api` declares neither;
- a deployed collector takes the track from the pod (ADR-224): here it is the one the sender reports;
- the images are signed or the realm is checked, since those steps are in `NOT_RUN`;
- replicas spread, since there is one node.

## In CI

`.github/workflows/cluster.yml` runs it daily, and on a pull request and a push that change this tool, the chart it
installs, `deploy.yml` or the canary's tree. A change to a service's source or to a store's image waits for the daily
run: it is judged by its own tests and by the Compose smoke, and a cluster on every such pull request would cost more
than it finds. A red daily run files the issue *The cluster run is red*, or comments on the open one.
