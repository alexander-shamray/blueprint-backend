# Runbook — a sale the ERP refused

| | |
|---|---|
| Alert | `ExchangeDocumentRefused`, in `deploy/observability/alerts/platform-alerts.yaml` |
| Condition | At least one document, or a status of one, is refused and nobody has resent or closed it |
| Signal | `exchange.export.refused`, from `ExchangeMetrics`, `src/Services/Exchange/Exchange.Infrastructure/Observability` ([§13.6](../backend-architecture/13-observability.md)) |
| Owner | The team that owns Exchange, with whoever runs the ERP's connector ([§13.8](../backend-architecture/13-observability.md)) |

## What it means

**The ERP's books are wrong about a sale, and nothing will send it again.** The
connector answered that it will not post the document, or Exchange knew no
identifier to send a product by; or the ERP has the sale and refused its
delivery or its cancellation
([ADR-370](../backend-architecture/adr/ADR-370-exchange-sends-each-packed-sale-to-the-erp-in-its-locations-lane-and-settles-what-the-figures-count-2499.md)).
The goods of a refused document stay committed in Inventory until a person acts.
Those of a refused status do not wait for one.

## What is *not* affected

- **The customer's order.** It is packed, paid for and on its way.
- **The location's later sales.** A refusal is an answer, so the lane goes on.

## What was refused, and why

Under `exchange:admin`, the oldest first:

```bash
printf 'Authorization: Bearer %s' "$STAFF_TOKEN" |
  curl -H @- "$GATEWAY/api/v1/exchange/documents"
```

Or against Exchange's database:

```sql
SELECT
    d.DocumentId,
    d.OrderId,
    l.Code,
    d.Number,
    d.State,
    d.NextStatus,
    d.RefusalReason,
    d.RefusalMessage,
    d.WrittenAt
FROM exchange.SaleDocuments d
INNER JOIN exchange.SaleLanes l
    ON l.LocationId = d.LocationId
WHERE d.RefusalReason IS NOT NULL
    AND d.State IN (N'Refused', N'Accepted')
ORDER BY d.WrittenAt;
```

| `RefusalReason` | What it is | What mends it |
|---|---|---|
| `exchange.product_unknown` | A product of the order has no identifier of the ERP's, so nothing was sent | Give the product one: create it at the ERP and let the products be read |
| `unknown-product`, `unknown-batch` | The ERP does not know what it was sent | The ERP's own records, or the connector's map |
| `unknown-location` | The ERP does not know the location's code | The code, on whichever side it is wrong |
| `exchange.number_taken` | The ERP holds another document under this number | Compare the two there. It follows a database put back to an earlier day |
| `unknown-document`, `out-of-order` | A status of a sale the ERP does not have, or one it will not take after another | The ERP's own record of the sale |
| `other` | The connector's message says what | Whoever runs the connector |

One reason on every document since some hour is a change at the ERP or in the
connector. Mend that before settling any, or a resend ends as the first did.

## Resend it, or close it

**`accepted` in the answer decides**, which is `State` in the table.

**`accepted` is `false`: the ERP does not have the sale.** Do one of the two:

- **Resend it**, once the cause is mended. It goes as a new document under the
  location's next number, its products named as they are now:

  ```bash
  printf 'Authorization: Bearer %s' "$STAFF_TOKEN" |
    curl -X POST -H @- \
      "$GATEWAY/api/v1/exchange/documents/$DOCUMENT_ID/resend"
  ```

- **Close it**, only after the sale was posted at the ERP by hand:

  ```bash
  printf 'Authorization: Bearer %s' "$STAFF_TOKEN" |
    curl -X POST -H @- \
      "$GATEWAY/api/v1/exchange/documents/$DOCUMENT_ID/close"
  ```

**Never close one to quiet the alert.** Closing says that the ERP counts the
sale, so Inventory lets go of its goods at the next figures. If nobody posted
it, the ERP still counts those goods as there, and they are sold twice. Nothing
here can tell.

**`accepted` is `true`: the ERP has the sale and refused what became of it**, a
delivery or a cancellation. It cannot be resent. Put the sale right at the ERP
by hand, for a cancellation above all, since its goods are back on the shelf,
and then close it.

An order cancelled while its document stands refused needs nothing: the document
is closed by the cancellation.

## Closing it

The alert clears when no document is refused. Close it when the list above is
empty, and when a resent document has been answered: it is refused again under a
new number, or it is gone from `unsent` in
`GET $GATEWAY/api/v1/exchange/status`. **It can go quiet with a refusal
standing** where no pod is up to read the table, the read fails, which logs
*"Exchange gauge"*, or the release no longer names an ERP.
