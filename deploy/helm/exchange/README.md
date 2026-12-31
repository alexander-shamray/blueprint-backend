# The Exchange chart

The ERP's address is left out rather than required: with `erp.baseUrl` empty the
host exchanges nothing, and with one the chart requires `erp.seller` too
(ADR-368).

An environment's values file states, under the umbrella, as
[the charts' README](../README.md) lays the file out:

```yaml
exchange:
  erp:
    # ADR-368's connector, for a deployment that has an ERP; its key is
    # exchange-erp. The seller is the one its products are sold by.
    baseUrl: https://erp.staging.example.com/
    seller: 0199e0a0-0000-7000-8000-000000000001
```
