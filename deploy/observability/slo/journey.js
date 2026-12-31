// Removed with: Catalog, Inventory, Ordering, Payments
// The SLO run's journey over the sample shop: browse the catalogue and place
// orders, then hold §13.7's rows to what that did. slo.js drives it.
//
//     -e SLO_PRODUCT_ID=<a product with a row in ordering.ProductPrices>
//     -e SLO_CURRENCY=<the currency of that row>
//
// WHAT THE SLO CLIENT MUST BE GRANTED, because nothing in this repository
// creates it: the token needs `orders:write` (§11.4's permission claim) and a
// `sub` that parses as a GUID — `HttpContextCurrentUser.Id` calls
// `Guid.Parse` on it, and an order's owner is bound from the principal rather
// than from the request. It also needs `inventory:admin`, which refusalBefore()
// uses to read the product's stock. §14.1's Compose realm has no such client; it
// grants `orders:write` to `demo` only. A staging realm has to add one, and that
// is a deployment obligation this file states rather than assumes.
//
// SLO_PRODUCT_ID must have a row in `ordering.ProductPrices` in SLO_CURRENCY,
// or §6.6's worked case applies and every order is refused with 422. It must
// also carry stock for every order the run places, or the saga cancels each one
// as out_of_stock after the 200: refusalBefore() refuses a product short of
// it, and breachAfterSettling() fails a run in which fewer orders end confirmed
// than the floor.
import http from 'k6/http';
import { check, sleep } from 'k6';
import { Trend } from 'k6/metrics';
import { randomBytes } from 'k6/crypto';
import { CONFIRMED_FLOOR, confirmedBreach, stockShortfall } from './gate.js';

// The orders the command scenario places: its rate times its duration, which
// the stock precondition and the floor both read.
const ORDER_RATE = 3;
const ORDER_SECONDS = 180;
const ORDERS_PLACED = ORDER_RATE * ORDER_SECONDS;

// Wall-clock, split by what the request IS rather than by route, so the two
// numbers line up with §13.7's two rows.
const commandDuration = new Trend('slo_command_duration', true);
const queryDuration = new Trend('slo_query_duration', true);

// THE RATE BUDGETS, and why they are low. The run drives the public edge —
// `/api/v1/...` exists only after YARP strips the prefix — so §10.3's limiter
// is in front of every request, at GatewayRateLimitOptions' defaults:
//
//   anonymous     (catalog-public)  100 req / minute / IP,      QueueLimit 0
//   authenticated (ordering)        300 tokens / minute / sub,  QueueLimit 10
//
// An earlier draft ran 30/s and 5/s — 1,800/min and 300/min. The first is
// eighteen times the anonymous budget, so everything past the first hundred
// listings in each window is a 429; the second sits exactly ON the
// authenticated ceiling, where arrival jitter turns a slice of the writes into
// 429s and QueueLimit 10 is not a margin on 300.
//
// With `checks: ['rate==1']` that fails the run on a HEALTHY platform, and
// `http_req_failed` does not count 429 — so without the checks threshold the
// durations would look fast and it would pass instead. Both outcomes are the
// trap this file already guards against for 422, arriving through the limiter
// rather than the domain.
//
// **Do not raise these to make the run heavier**, and do not point BASE_URL at
// a service port to escape the limiter: `/api/v1/...` 404s there, and the edge
// is precisely what the client-side thresholds exist to see (§13.7). If more
// load is genuinely wanted, it is the stress run's (ADR-157), never this one:
// these numbers are sized to GatewayRateLimitOptions' defaults and move only
// in the change that moves those — which is why both are written here.
export const SCENARIOS = {
    // The anonymous product listing — §10.2's `catalog-public` route is
    // GET-only and names `anonymous`, YARP's reserved value for
    // AllowAnonymous, so this needs no token and is the cleanest read-path
    // signal available. The route used to name no policy and mean the same
    // thing; ADR-030's fallback ended that, and a route that said nothing
    // would now 401 every request this scenario makes.
    query: {
        executor: 'constant-arrival-rate',
        // 60/min against `anonymous`'s default budget of 100/min per IP,
        // fixed window, QueueLimit = 0. See THE RATE BUDGETS below.
        rate: 1,
        timeUnit: '1s',
        duration: '3m',
        preAllocatedVUs: 10,
        maxVUs: 30,
        exec: 'browseCatalog',
    },
    // Placing an order is the write path: one aggregate, the outbox row in
    // the same transaction (§6.3), and the saga started off the back of it.
    command: {
        executor: 'constant-arrival-rate',
        // 180/min against `authenticated`'s default budget of 300/min per
        // subject, token bucket, QueueLimit = 10. See below.
        rate: ORDER_RATE,
        timeUnit: '1s',
        duration: `${ORDER_SECONDS}s`,
        preAllocatedVUs: 10,
        maxVUs: 30,
        exec: 'placeOrder',
        startTime: '10s',
    },
};

export const THRESHOLDS = {
    // Generous against §13.7's 80 ms and 100 ms, for the reason at the top
    // of slo.js: these include everything k6 can see and the SLO does
    // not. A breach here is a real problem; passing here is not a pass.
    slo_query_duration: ['p(95)<400'],
    slo_command_duration: ['p(95)<600'],
};

// Recorded, never asserted: ADR-063 waits on a baseline under load for both
// overdue gauges, this run is the only load the platform has, and no rule
// pages on either yet, so there is no limit to hold them to. Each holds the
// backlog this run's orders left for the workers to book or send.
export const RECORDED = [
    {
        service: 'Shipping',
        name: 'shipping.shipments.overdue',
        query: 'max(shipping_shipments_overdue_seconds)',
    },
    {
        service: 'Notifications',
        name: 'notifications.overdue',
        query: 'max(notifications_overdue_seconds)',
    },
];

export function unconfigured() {
    return ['SLO_PRODUCT_ID', 'SLO_CURRENCY'].filter((name) => !__ENV[name]);
}

/** Why the run must not start, or null. */
export function refusalBefore(token) {
    // The saga reserves stock after the 200, so a product without enough of it
    // is a happy path the run never reaches while every check stays green.
    const stock = http.get(
        `${__ENV.BASE_URL}/api/v1/inventory/stock/${__ENV.SLO_PRODUCT_ID}`,
        { headers: { Authorization: `Bearer ${token}` } });

    if (stock.status !== 200)
        return `stock read returned ${stock.status}; the client needs inventory:admin: ${stock.body}`;

    const shortfall = stockShortfall(Number(stock.json('available')), ORDERS_PLACED);

    return shortfall === null ? null : `${shortfall}; restock it with PUT /api/v1/inventory/stock/{id}`;
}

export function browseCatalog() {
    const response = http.get(
        `${__ENV.BASE_URL}/api/v1/catalog/products?limit=20`,
        { tags: { slo: 'query' } });

    queryDuration.add(response.timings.duration);
    check(response, { 'catalog listing is 200': (r) => r.status === 200 });
}

export function placeOrder(data) {
    // THE WIRE SHAPE PlaceOrderCommand BINDS, and nothing else. It is
    // `(CommandId, Items, ShippingAddress, Currency)`; an earlier draft of this file sent
    // `lines` and no address, which binds to nothing, fails PlaceOrderValidator
    // and returns 400 before the domain runs — so the "422 storm" the check
    // below guards against would have been a 400 storm that never reached it.
    // PlaceOrderTests.PlaceAsync is the working request; read it before
    // editing this.
    const body = JSON.stringify({
        commandId: newCommandId(),
        items: [{ productId: __ENV.SLO_PRODUCT_ID, quantity: 1 }],
        shippingAddress: {
            line1: '1 Example Street',
            line2: null,
            city: 'London',
            postalCode: 'EC1A 1BB',
            country: 'GB',
        },
        currency: __ENV.SLO_CURRENCY,
    });

    const response = http.post(`${__ENV.BASE_URL}/api/v1/orders`, body, {
        headers: {
            'Content-Type': 'application/json',
            Authorization: `Bearer ${data.token}`,
        },
        tags: { slo: 'command' },
    });

    commandDuration.add(response.timings.duration);

    // 200 IS THE SUCCESS, not 201: ToHttpResult maps a successful Result<T> to
    // Results.Ok (§10.5), which is what Catalog's POST returns too, and
    // PlaceOrderTests pins it deliberately. Asserting 201 would have failed
    // every accepted order — and with slo.js's `checks: ['rate==1']`, every
    // healthy run. A gate that fails on a healthy platform is a gate that gets
    // switched off, which is the reason a §13.7 row the run cannot evaluate is
    // named rather than asserted.
    //
    // 422 is the domain refusing — §10.5 maps Error.Rule there — and it is
    // checked separately rather than folded into a status class, because a run
    // whose product has no price row returns 422 for every request and would
    // otherwise look like a clean load test with a suspiciously fast write
    // path. That is §6.6's worked case, and docs/runbooks/business-volume.md
    // is the procedure for it.
    check(response, {
        'order accepted': (r) => r.status === 200,
        'order not refused by the domain': (r) => r.status !== 422,
    });
}

/** §13.7's rows this journey's traffic can produce, over the run's own window. */
export function rows(window) {
    return [
        {
            name: 'Command p95 < 100 ms',
            // SCOPED TO THE EXACT REQUEST THIS RUN DRIVES, not to `*Command`.
            // Staging carries traffic this run did not generate, and pooling
            // every command histogram lets fast unrelated types dilute a slow
            // PlaceOrderCommand until the quantile passes — a gate reporting
            // on a population it did not create. The same applies to the query
            // row below, scoped to Catalog's listing.
            //
            // The trade is that a renamed request type turns this row into NO
            // DATA rather than a wrong number, and teardown() fails on an
            // absent series. That is the direction to fail in.
            //
            // **THIS STILL DOES NOT ISOLATE THIS RUN'S TRAFFIC, and it cannot.**
            // Scoping to one request type narrows the population; it does not
            // fence it. Anything else calling PlaceOrderCommand during the
            // window lands in the same histogram, and enough fast ambient
            // traffic dilutes a regression this run generated.
            //
            // Fencing it would need a run identifier carried into the SERVER's
            // metric, and `RequestMetrics` tags `request` and `outcome` only —
            // deliberately, because §13.3's cardinality rule rules out a
            // per-run tag. So the requirement moves to the environment instead:
            // **run this against a quiescent staging target.** It is a
            // precondition of the gate rather than something the query can
            // enforce, which is why it is written here and in the README rather
            // than left for a confusing result to teach later.
            query: `histogram_quantile(0.95, sum by (le) (rate(request_duration_seconds_bucket{service_name="Ordering.Api", request="PlaceOrderCommand"}[${window}])))`,
            limit: 0.1,
        },
        {
            name: 'Query p95 < 80 ms',
            query: `histogram_quantile(0.95, sum by (le) (rate(request_duration_seconds_bucket{service_name="Catalog.Api", request="GetProductsQuery"}[${window}])))`,
            limit: 0.08,
        },
        {
            name: 'Outbox oldest, broker lane, p99 < 5 s',
            // `max(…)` collapses to ONE series. Every replica exports the same
            // database-wide gauge, so this returns three vectors on Ordering's
            // chart — and instantQuery reads result[0], which would silently
            // ignore a breach on either of the others.
            query: `max(quantile_over_time(0.99, outbox_oldest_age_seconds{lane="Broker"}[${window}]))`,
            limit: 5,
        },
        {
            name: 'Outbox oldest, local lane, p99 < 1 s',
            query: `max(quantile_over_time(0.99, outbox_oldest_age_seconds{lane="Local"}[${window}]))`,
            limit: 1,
        },
        // Each lane again for Ordering alone, whose outbox this run's orders fill: over every service, another's
        // gauge answers for a missing one, and a row must be NO DATA where Ordering reports nothing.
        {
            name: 'Outbox oldest, broker lane, Ordering, p99 < 5 s',
            query: `max(quantile_over_time(0.99, outbox_oldest_age_seconds{service_name="Ordering.Api", lane="Broker"}[${window}]))`,
            limit: 5,
        },
        {
            name: 'Outbox oldest, local lane, Ordering, p99 < 1 s',
            query: `max(quantile_over_time(0.99, outbox_oldest_age_seconds{service_name="Ordering.Api", lane="Local"}[${window}]))`,
            limit: 1,
        },
        {
            name: 'Read-model staleness, own events, p99 < 1 s',
            // Every order this run places reaches §6.6's OrderSummaryProjection on
            // the local lane, and ProjectionInvoker records the lag once it applies.
            query: `histogram_quantile(0.99, sum by (le) (rate(projection_lag_seconds_bucket{service_name="Ordering.Api"}[${window}])))`,
            limit: 1,
        },
        {
            name: 'Event end-to-end p95 < 2 s',
            // Scoped to the two events this run's orders publish, as the request
            // rows are scoped to theirs. Each service that takes them through
            // IntegrationEventConsumer<T> records the lag at consume start.
            query: `histogram_quantile(0.95, sum by (le) (rate(messaging_delivery_lag_seconds_bucket{message=~"OrderPlaced|OrderConfirmed"}[${window}])))`,
            limit: 2,
        },
    ];
}

// Orders placed in the last seconds are still in the saga when teardown() starts,
// so the read repeats until the floor holds or the settling time is spent.
const SETTLE_ATTEMPTS = 6;
const SETTLE_SLEEP_SECONDS = 10;

export function breachAfterSettling(startedAt, instantQuery) {
    let breach = null;

    for (let attempt = 0; attempt < SETTLE_ATTEMPTS; attempt++) {
        if (attempt > 0)
            sleep(SETTLE_SLEEP_SECONDS);

        const w = `${Math.max(1, Math.ceil((Date.now() - startedAt) / 1000))}s`;
        breach = confirmedBreach(
            instantQuery(`sum(increase(orders_placed_total[${w}]))`),
            instantQuery(`sum(increase(orders_fulfilment_duration_seconds_count[${w}])) or vector(0)`),
            CONFIRMED_FLOOR);

        if (breach === null)
            return null;
    }

    return breach;
}

// A fresh id per order. `PlaceOrderCommand` is an `IIdempotentCommand` (§8.5),
// so a repeated id is one order replayed rather than a new one, and a missing
// one is a 400 from PlaceOrderValidator before the domain runs. A version-4
// UUID is built from random bytes because k6 has no built-in generator and a
// remote import would make the run depend on the network.
function newCommandId() {
    const b = new Uint8Array(randomBytes(16));
    b[6] = (b[6] & 0x0f) | 0x40;
    b[8] = (b[8] & 0x3f) | 0x80;
    const h = Array.from(b, (x) => x.toString(16).padStart(2, '0')).join('');
    return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
}
