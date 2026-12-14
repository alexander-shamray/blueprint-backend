# Runbook — order lines taxed at the default category

| | |
|---|---|
| Alert | `LinesTaxedByDefault`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | Any line counted in the last hour, by reason |
| Signal | `orders.lines.taxed_by_default`, from `OrderMetrics`, `src/Services/Ordering/Ordering.Application/Orders` ([§13.3](../backend-architecture/13-observability.md)) |
| Owner | The team that owns Ordering, with whoever keeps the deployment's tax table ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

Orders are being placed with lines taxed at the deployment's **default**
category, because their product did not say which one it belongs in, or named
one the deployment has no rate for. **The customer may be charged the wrong
tax.** The order went through, so nothing else reports it
([ADR-340](../backend-architecture/adr/ADR-340-a-product-names-its-tax-category-once-and-each-line-taxed-at-the-default-is-counted-and-alerted-on-2492.md)).

The alert's `reason` label says which it is, and each has its own fix:

| `reason` | What happened | Who fixes it |
|---|---|---|
| `uncategorised` | The product names no tax category | Its seller, in Catalog |
| `unrated` | The product names one the table has no rate for | Whoever keeps the table |

## What is *not* affected

- **Placing orders.** A product with no usable category is taxed at the
  default so that it can still be ordered
  ([ADR-337](../backend-architecture/adr/ADR-337-an-order-line-keeps-the-tax-it-bears-at-a-rate-from-the-deployments-own-table-2492.md)).
- **Lines whose product named a category the table knows**, in the same order
  or any other.
- **The arithmetic.** The total, the payment and the events agree with each
  other; what is in doubt is the rate.

## The lookalike: the default is the right rate

In a deployment that taxes everything at one rate, or for a product that does
belong in the default category, the customer was charged correctly and only
the product is silent about it. The count cannot tell the two apart. Ask which
category the product belongs in before calling a line wrong. The fix is the
same either way, naming the category on the product, and a product that names
the default is no longer counted. A deployment that means to leave its products
without one silences this alert for `uncategorised`, and keeps it for
`unrated`.

## Find the products

Against Ordering's database:

```sql
SELECT
    l.ProductId,
    Named = u.TaxCategory,
    TaxedAs = l.TaxCategory,
    l.TaxRate,
    Lines = COUNT(*),
    LastPlacedAt = MAX(o.PlacedAt)
FROM ordering.OrderLines l
    INNER JOIN ordering.Orders o
        ON o.Id = l.OrderId
    LEFT JOIN ordering.ProductUnits u
        ON u.ProductId = l.ProductId
WHERE o.PlacedAt >= DATEADD(day, -1, SYSDATETIMEOFFSET())
    AND l.TaxCategory IS NOT NULL
    AND (u.TaxCategory IS NULL OR u.TaxCategory <> l.TaxCategory)
GROUP BY l.ProductId, u.TaxCategory, l.TaxCategory, l.TaxRate
ORDER BY Lines DESC;
```

`Named` null is `uncategorised`, and anything else there is a category the
table lacked when the line was placed. A line whose `Named` is now in the
table was placed before its product's category arrived, or before its rate
was added. The query also shows lines an amendment added, which the count
leaves out.

## Fix it

**`uncategorised`.** Ask Catalog first whether the product has a category
there:

```sql
SELECT Id, SellerId, Name, TaxCategory
FROM catalog.Products
WHERE Id = @ProductId;
```

- **None there.** Its seller names one through the gateway, which needs the
  `catalog:write` permission and the seller's own token. A row whose `SellerId`
  is null belongs to no caller and answers 404 to all of them, so an operator
  first gives it its seller in SQL
  ([ADR-074](../backend-architecture/adr/ADR-074-a-seller-reads-their-own-products-and-withdraws-one-and-a-withdrawal-is-final.md)):

  ```http
  PUT /api/v1/catalog/products/{id}/tax-category

  { "commandId": "<a new id>", "taxCategory": "reduced" }
  ```

  Ordering takes it from the event that follows. **Check it first**: on a
  published product a category is named once, and a wrong one is put right only
  by withdrawing the product and publishing it again, which a product with an
  external identifier cannot do
  ([ADR-283](../backend-architecture/adr/ADR-283-a-product-carries-an-external-systems-identifiers-and-a-bound-one-takes-no-hand-edit-2521-amending-adr-074-and-adr-090.md)).
- **One there, and none in `ordering.ProductUnits`.** The event has not
  arrived. Work [`outbox-broker.md`](outbox-broker.md) if Catalog's outbox
  still holds it and [`error-queue.md`](error-queue.md) if Ordering refused it.
  If neither does, run Catalog's republish
  ([E.4.6](../backend-architecture/appendix-e-reference-domain.md#e46-the-price-projections-rebuild)),
  which carries the category and fills an empty one.

**`unrated`.** Compare `Named` with the categories the table holds, which are
`jurisdiction.tax.rates` in the values Ordering's release was installed with.

- **A category the deployment should tax.** Add its rate and roll Ordering.
  The rate is a fraction, so twenty per cent is `0.2`.
- **A misspelling.** The product's category is fixed, so either the table
  takes the misspelt name too, at the rate it should have had, or the product
  is withdrawn and published again. A product with an external identifier has
  only the first, as above.

## The lines already placed

**A placed line keeps its rate.** Neither fix above changes one, and the row
is not to be edited: the amount was authorised, and the event that said it has
been read by other services. Take the order ids behind the query's rows to
whoever answers for the deployment's tax, who decides whether a difference is
owed. Money goes back through the refund
[`order-review.md`](order-review.md) describes under `refund_failed`.

## How to close it

The alert clears when an hour passes with no such line, **which a quiet hour
does too**. Close it on the products and not on the alert: run the query from
*Find the products* again and see that every product it names now has, in
`ordering.ProductUnits`, a category that the table rates.
