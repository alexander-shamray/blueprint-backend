# The Ordering chart

`price-hold.yaml` is the one template only this chart carries: the rules on how
long a price is held, which the host reads while it runs (ADR-418).

An environment's values file states, under the umbrella, as
[the charts' README](../README.md) lays the file out:

```yaml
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
```
