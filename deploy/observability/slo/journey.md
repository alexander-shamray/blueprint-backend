<!-- Removed with: Catalog, Inventory, Ordering, Payments -->
# The SLO run over the sample shop

`journey.js` browses the catalogue and places orders. This is what
[the SLO run](../README.md#the-slo-run) asserts over that and what it needs,
beside the blocks of *Running it locally* there.

**The run must reach the happy path, and two checks hold that.** `placeOrder`
asserts only the synchronous answer, and the stock reservation fails later, in
the saga, so a product without stock leaves every check green while every order
is cancelled `out_of_stock` ([#993](https://github.com/alexander-shamray/blueprint-backend/issues/993)).
`setup()` reads the product's stock through the gateway, which needs the
`inventory:admin` permission on the SLO client, and refuses a product with
fewer available than the run places (540). `teardown()` waits up to 50 seconds
(`SETTLE_ATTEMPTS` and `SETTLE_SLEEP_SECONDS`) for the tail of the saga, then
fails the run when fewer than 90% of the orders `orders.placed` counted ended
confirmed (`orders.fulfilment.duration`). Both decisions are `slo/gate.js`,
tested by `slo/gate.test.js`.

Event end-to-end is asserted over the two events the run's own orders publish,
`OrderPlaced` and `OrderConfirmed`, as the request rows are scoped to their
request types.

**The two overdue gauges are recorded, never asserted.** `teardown()` prints
`shipping.shipments.overdue` and `notifications.overdue` once the run has
settled, because [ADR-063](../../../docs/backend-architecture/adr/ADR-063-a-worker-that-waits-on-a-third-party-is-scaled-by-hand.md)
waits on a baseline under load for both and this run is the only load the
platform has. No rule pages on either yet, so there is no limit to fail the
run on, and an absent series or a refused read is printed rather than failed.

## What the blocks need

**Before step 2: the permissions.** `placeOrder` needs `orders:write`, and the
stock read and the restock below need `inventory:admin`:

```bash
export journey_roles='orders:write inventory:admin'
```

**Step 4: choose the product and the currency.** The scenario orders one product in
one currency, and without a matching row in `ordering.ProductPrices` every
order is a 422 (§6.6). The read names no id. It takes the first seeded
product, from the `5eed0000-` ids
[`deploy/compose/README.md`](../../compose/README.md#seeded-products)'s table
owns, that Ordering holds as available. Its price must end in none of the
pence the payment simulator scripts
([`psp-simulator/README.md`](../../compose/psp-simulator/README.md)), because
one may cancel the order or leave it waiting. The currency comes from the same row, so a
change to the seed moves both. `none` means Ordering has received no usable
product yet. The password is read inside the container, as its healthcheck
reads it, so the command carries none:

```bash
row=$(docker exec commerce-sql-1 sh -c 'SQLCMDPASSWORD="$MSSQL_SA_PASSWORD" exec "$@"' sh \
    /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -d Ordering -h -1 -W -s , \
    -Q "SET NOCOUNT ON; SELECT TOP 1 LOWER(CONVERT(char(36), ProductId)), Currency FROM ordering.ProductPrices
        WHERE IsAvailable = 1 AND CONVERT(char(36), ProductId) LIKE '5EED0000-%'
        AND CAST(ROUND(Amount * 100, 0) AS bigint) % 100 NOT BETWEEN 1 AND 9 ORDER BY CONVERT(char(36), ProductId)" \
    | tr -d '\r')
IFS=, read -r product currency <<< "$row"
echo "product: ${product:-none}, currency: ${currency:-none}"
journey=(-e "SLO_PRODUCT_ID=$product" -e "SLO_CURRENCY=$currency")
```

**Then restock the product.** The run places 540 single-unit orders and
`setup()` refuses a product with fewer available. The SLO client holds
`inventory:admin`, so its token sets an absolute count, and a repeat sets the
same one; `available` is that count less what earlier runs still reserve:

```bash
curl -fsS -X PUT "http://localhost:5000/api/v1/inventory/stock/$product" \
    -H "Authorization: Bearer $token" -H "Content-Type: application/json" -d '{"onHand": 100000}'
curl -fsS "http://localhost:5000/api/v1/inventory/stock/$product" -H "Authorization: Bearer $token"
```

**Step 5 takes three to four minutes**: about 190 seconds of load, because the
orders start ten seconds in, then up to 50 seconds of waiting for the saga's
tail.

**The product keeps its count afterwards**, and the orders a run placed, an
interrupted one's included, go on through the saga with their stock reserved;
the next run's restock sets the count again.

**A run does leave a backlog, so wait for it to clear before the next.** It
places orders faster than one `shipping-worker` books them or one
`notifications-worker` sends their notices, so both are still working through
them long after k6 exits: on one machine a run left about 45 minutes of
bookings ([#1130](https://github.com/alexander-shamray/blueprint-backend/issues/1130)),
and a second run inside that window adds to the same queue. That run starts
on a target that is not quiescent, and its recorded readings include the
first run's backlog. Wait until both gauges are back near zero:

```bash
for gauge in shipping_shipments_overdue_seconds notifications_overdue_seconds; do
  curl -fsS -G http://localhost:3000/api/datasources/proxy/uid/prometheus/api/v1/query \
    --data-urlencode "query=max($gauge)"
  echo
done
```
