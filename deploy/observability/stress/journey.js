// Removed with: Catalog, Inventory, Ordering
// The stress run's journey over the sample shop, which stress.js drives.
//
//     -e STRESS_PRODUCTS=<ids with a row in ordering.ProductPrices, comma-separated>
//     -e STRESS_CURRENCY=<their currency>
import http from 'k6/http';
import { randomBytes } from 'k6/crypto';
import { THINK_MIN_SECONDS, maxOrders } from './steps.js';

const PRODUCTS = (__ENV.STRESS_PRODUCTS || '').split(',').map((id) => id.trim()).filter(Boolean);

// What a visit asks for, each reported apart.
export const OPERATIONS = ['listing', 'product', 'address_read', 'address_save', 'quote', 'order', 'my_orders'];

// The permission every user holds, and the one the run's service account does.
export const USER_ROLE = 'orders:write';
export const SERVICE_ROLE = 'inventory:admin';

// THE JOURNEY'S SHAPE. A quarter of sessions order, the rest browse and
// quote: a shop converts far fewer, but every order is the saga, the outbox,
// four services' consumers and the workers, so this share keeps the write path
// loaded at every step instead of only at the last.
const ORDER_SHARE = 0.25;

// At most three product pages a session, chosen from the listing just read.
const PRODUCT_VIEWS_MAX = 3;

// The shortest way to an order: the listing, the address and the quote, each
// followed by the shortest pause; a listing that failed or came back empty
// leaves no product page. maxOrders() reads it, to size the stock setup()
// checks for.
const SHORTEST_SESSION_SECONDS = 3 * THINK_MIN_SECONDS;

// Orders are spread evenly over every product STRESS_PRODUCTS names, so the
// run loads the saga and the queues rather than one stock row's lock. Naming
// a single id is the hot-row variant, which stresses Inventory's reservation.
const STOCK = 100000;

// How the summary describes the journey.
export const JOURNEY = `${ORDER_SHARE * 100}% of sessions order, over ${PRODUCTS.length} products`;

export function unconfigured() {
    const missing = __ENV.STRESS_CURRENCY ? [] : ['STRESS_CURRENCY'];
    return PRODUCTS.length === 0 ? [...missing, 'STRESS_PRODUCTS'] : missing;
}

// Each product must cover its share of every order the staircase could
// place, or the saga cancels orders out_of_stock after their 200. A product
// short of it is set to an absolute count, so a repeat sets the same one; one
// that already covers it is left as it is.
/** Restocks what is short; why the run must not start, or null. */
export function refusalBefore(token, { steps, rampSeconds, holdSeconds, warmupSeconds }) {
    const auth = { headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' } };
    const needed = Math.ceil(
        maxOrders(steps, rampSeconds, holdSeconds, SHORTEST_SESSION_SECONDS, ORDER_SHARE, warmupSeconds) /
        PRODUCTS.length);
    const available = (product) =>
        Number(http.get(`${__ENV.BASE_URL}/api/v1/inventory/stock/${product}`, auth).json('available'));

    for (const product of PRODUCTS) {
        if (available(product) >= needed)
            continue;

        // A level's top can need more than STOCK of one product.
        const put = http.put(`${__ENV.BASE_URL}/api/v1/inventory/stock/${product}`,
            JSON.stringify({ onHand: Math.max(STOCK, needed) }), auth);

        // A command with no value answers 204 (§10.5's ToHttpResult); the read below is the real check.
        if (put.status !== 204)
            return `restocking ${product} returned ${put.status}: ${put.body}`;

        const after = available(product);

        if (!(after >= needed))
            return `product ${product} has ${after} available and the staircase can order ${needed} of it`;
    }

    return null;
}

function pick(list) {
    return list[Math.floor(Math.random() * list.length)];
}

const ADDRESS = JSON.stringify({
    line1: '1 Example Street',
    line2: null,
    city: 'London',
    postalCode: 'EC1A 1BB',
    country: 'GB',
});

// One session: what a signed-in shopper does on a visit. Every request goes
// through the gateway, as the web client's do.
export function visit({ call, think, token: signIn }) {
    // The listing is anonymous, as a visitor's first page is.
    const listing = call('listing', 'GET', '/api/v1/catalog/products?limit=20', null, null, [200], 'text');
    think();

    const listed = listing.status === 200 ? (listing.json('items') || []).map((item) => item.productId) : [];
    const views = 1 + Math.floor(Math.random() * PRODUCT_VIEWS_MAX);

    for (let i = 0; i < views && listed.length > 0; i++) {
        call('product', 'GET', `/api/v1/catalog/products/${pick(listed)}`, null, null, [200]);
        think();
    }

    const token = signIn();

    // Nothing past the listing is reachable without a token; the failure is already counted.
    if (!token) {
        think();
        return;
    }

    // A first visit has no saved address, and saves one.
    const saved = call('address_read', 'GET', '/bff/v1/saved-address', null, token, [200, 404]);

    if (saved.status === 404)
        call('address_save', 'PUT', '/bff/v1/saved-address', ADDRESS, token, [200]);

    think();

    const product = pick(PRODUCTS);
    call('quote', 'POST', '/bff/v1/checkout/quote', JSON.stringify({
        currency: __ENV.STRESS_CURRENCY,
        lines: [{ productId: product, quantity: 1 }],
    }), token, [200]);
    think();

    if (Math.random() >= ORDER_SHARE)
        return;

    // PlaceOrderCommand's wire shape, as slo/journey.js's placeOrder sends it; 200 is the success.
    call('order', 'POST', '/api/v1/orders', JSON.stringify({
        commandId: uuid(),
        items: [{ productId: product, quantity: 1 }],
        shippingAddress: JSON.parse(ADDRESS),
        currency: __ENV.STRESS_CURRENCY,
    }), token, [200]);
    think();

    call('my_orders', 'GET', '/bff/v1/orders?limit=10', null, token, [200]);
    think();
}

// A version-4 UUID, as slo/journey.js builds one, so an order is
// never a replay of another.
function uuid() {
    const b = new Uint8Array(randomBytes(16));
    b[6] = (b[6] & 0x0f) | 0x40;
    b[8] = (b[8] & 0x3f) | 0x80;
    const h = Array.from(b, (x) => x.toString(16).padStart(2, '0')).join('');
    return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
}
