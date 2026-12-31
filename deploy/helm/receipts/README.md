# The Receipts chart

The fiscal channel, the seller its receipts name and how long it keeps them have
no default (ADR-357, ADR-053). The seller's tax id is quoted, since YAML reads
bare digits as a number, and the chart refuses one. A second fiscal channel is a
name under `fiscal.channels`, with a `baseUrl` and an `apiKeySecretRef` of its
own, and `fiscal.byPaymentChannel` says which payment channels' sales go to it
(ADR-363).

An environment's values file states, under the umbrella, as
[the charts' README](../README.md) lays the file out:

```yaml
receipts:
  fiscal:
    # ADR-357's channel, a connector serving the neutral protocol; its key is
    # receipts-fiscal. Compose's simulator is never a cluster's.
    baseUrl: https://fiscal.staging.example.com/
    sellerName: "Example Shop"
    sellerTaxId: "000000000"
  jurisdiction:
    receiptRetention: "1825.00:00:00"
```
