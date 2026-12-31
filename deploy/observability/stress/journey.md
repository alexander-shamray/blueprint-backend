<!-- Removed with: Catalog, Inventory, Ordering -->
# The stress run over the sample shop

What [the stress run](../README.md#the-stress-run)'s users do in the sample
shop, and what `journey.js` needs, beside the blocks of *Running it* there.

**The journey.** Each iteration is one visit: the anonymous product listing,
up to `PRODUCT_VIEWS_MAX` product pages, the saved address (saved on a first
visit), a checkout quote, and in an `ORDER_SHARE` of visits an order followed
by *my orders* through the BFF. Each is a constant at the top of
`journey.js`, with the reason for its value.
Orders are spread evenly over every product `STRESS_PRODUCTS` names, which
loads the saga and the queues; naming a single id there is the hot-row
variant, which loads Inventory's reservation of that one row instead. No
product in the default run is hotter than the rest.

**The users** hold `orders:write`. The client's service account holds
`inventory:admin`, and `refusalBefore()` uses it to restock a product that
cannot cover its share of every order the staircase could place, the warm-up's
included.

**Step 2: choose the products.** Every seeded product Ordering holds as available,
in the first one's currency, whose price ends in none of the pence the payment
simulator scripts, as the SLO run chooses its one. The query is
`stress/products.sql`, which `stress/remote/stack.ps1` reads too:

```bash
rows=$(docker exec commerce-sql-1 sh -c 'SQLCMDPASSWORD="$MSSQL_SA_PASSWORD" exec "$@"' sh \
    /opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -C -h -1 -W -s , \
    -Q "$(cat deploy/observability/stress/products.sql)" \
    | tr -d '\r')
currency=$(echo "$rows" | head -1 | cut -d, -f2)
products=$(echo "$rows" | grep ",$currency\$" | cut -d, -f1 | paste -sd, -)
echo "currency: ${currency:-none}, products: ${products:-none}"
journey=(-e "STRESS_PRODUCTS=$products" -e "STRESS_CURRENCY=$currency")
```

**What a run leaves.** The orders stay, owned by the users, and go on through the
saga, and their bookings and notices are still draining when k6 exits. Wait
until both overdue gauges are near zero before the next run:

```bash
for gauge in shipping_shipments_overdue_seconds notifications_overdue_seconds; do
  curl -fsS -G http://localhost:3000/api/datasources/proxy/uid/prometheus/api/v1/query \
    --data-urlencode "query=max($gauge)"
  echo
done
```
