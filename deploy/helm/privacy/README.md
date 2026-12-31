# The Privacy chart

The holders an erasure request waits for and the service level have no default:
the set decides when a request closes (ADR-092), and the service level is the
adopter's reading of the law (ADR-053). A worker's holders, and how long one may
keep a record past the request, are stated only where a worker holds one
(ADR-287).

An environment's values file states, under the umbrella, as
[the charts' README](../README.md) lays the file out:

```yaml
privacy:
  privacy:
    responders: [ "ordering", "payments" ]   # every holder this deployment runs
    completionSlo: "30.00:00:00"
```
