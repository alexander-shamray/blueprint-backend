# The cluster run

The charts are rendered by [`deploy/helm/smoke.sh`](../../deploy/helm/README.md), which reaches no cluster. This tool
starts one, installs a service on it from the repository's own chart and images, and asks that service for something. It
is short-lived: a run removes what it made. This README owns what a pass proves and what it does not.

```bash
py -3.14 tools/cluster/cluster.py run          # start, install, ask, remove
py -3.14 tools/cluster/cluster.py run --keep   # leave a cluster that passed running
py -3.14 tools/cluster/cluster.py down         # remove a kept one
cd tools/cluster && py -3.14 -m unittest       # the suite; needs no Docker
```

It needs Docker, `helm` and `kubectl` on `PATH`, and nothing else: Kubernetes is k3s in one privileged container, whose
version is `K3S` in `cluster.py`. The container is `blueprint-cluster`, so a machine runs one at a time, and a second
run refuses rather than replacing it. The API is published on loopback, on a port Docker picks. The images a run builds
stay in Docker, so the next one builds from their layers.

With `--keep`, `artifacts/cluster/kubeconfig` reaches the cluster and `artifacts/cluster/ca.crt` is the authority its
stores' certificate is signed by:

```bash
kubectl --kubeconfig artifacts/cluster/kubeconfig get pods -A
```

## What a run does

1. Builds the service, its migrator, the broker and Keycloak from Compose's own model, under a project and a tag of its
   own, and takes SQL Server's image from the same model.
2. Makes a throwaway certificate authority and one certificate for the stores, and adds the authority to the service's
   images as the only one they trust.
3. Starts the cluster and hands it the images from this machine's Docker, so no registry is involved.
4. Starts SQL Server, RabbitMQ and Keycloak in the namespace `stores` (`stores.yaml`).
5. Installs `payments-api` in the namespace `commerce` with `helm upgrade --install`, its migration hook included, from
   `deploy/helm/payments` and `values/payments-api.yaml`, and waits for the replicas the chart's autoscaler keeps.
6. Sends three requests: one with no token is refused, one with `demo`'s token lists the payment channels, and one for
   a payment nobody opened is looked up in the database and not found.

A step that fails prints the cluster's pods, warnings and logs before the cluster is removed, and the run exits 1.

Payments, because the database, the broker and Keycloak are the only stores its chart names.

## What a pass proves, and what it does not

The API server accepts the chart's manifests under the `restricted` Pod Security posture, the migration hook runs before
the pods, and the autoscaler's minimum of replicas becomes ready. Every store is dialled over TLS, with nothing named
under `transport.plaintext` and no connection told to trust any certificate (ADR-079). k3s enforces the chart's
NetworkPolicies, so the edges the service needs are open.

It does not prove that:

- the policies refuse anything, since nothing here tries an edge they close;
- the chart's Service is reached from another pod: the requests arrive through a port-forward, which no policy judges;
- §7.1's two database logins are enough, since both Secrets hold `sa`, as on Compose;
- telemetry arrives, since no collector runs and the exporter's failure is not the service's;
- replicas spread, since there is one node.

## In CI

`.github/workflows/cluster.yml` runs it daily, and on a pull request and a push that change this tool or the chart it
installs. A change to a service's source or to a store's image waits for the daily run: it is judged by its own tests
and by the Compose smoke, and a cluster on every such pull request would cost more than it finds. A red daily run files
the issue *The cluster run is red*, or comments on the open one.
