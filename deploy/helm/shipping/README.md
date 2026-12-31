# The Shipping chart

The carrier's address and the two retention windows have no default: a third
party's address and a jurisdiction's statute are facts about one deployment, and
ADR-053 says a window is refused rather than guessed.

An environment's values file states, under the umbrella, as
[the charts' README](../README.md) lays the file out:

```yaml
shipping:
  carrier:
    # §3.2's carrier, per cluster. Compose's simulator is never a cluster's.
    baseUrl: https://carrier.staging.example.com/
  jurisdiction:
    # ADR-053: the windows are the deployment's to state, and the chart ships
    # neither, so a render without both is refused.
    addressRetention: "30.00:00:00"
    trackingRetention: "90.00:00:00"
```
