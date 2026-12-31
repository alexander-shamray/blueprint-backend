// The k6 SLO run of §13.7 and §15.1 — the first real gate after the staging
// deploy.
//
// IT IS NOT A SMOKE TEST, and §15.1 declines to have one for the reason §12.1
// gives: a gate nobody has defined is a gate that gets configured to pass. This
// stage is named for what it asserts. It is also NOT a capacity test — it
// catches the regression where a query loses its index and goes from 40 ms to
// 4 s, which no unit test will find.
//
//   # CLIENT_SECRET comes from the runner's MASKED environment and never from
//   # `-e`: a `-e CLIENT_SECRET=…` puts the real value in k6's process
//   # arguments, and CI logs the command line. k6 exposes system environment
//   # variables through __ENV by default, so inheriting it needs no flag.
//   export CLIENT_SECRET="$SLO_RUN_CLIENT_SECRET"
//
//   k6 run \
//     -e BASE_URL=https://staging.example.com \
//     -e PROM_URL=http://prometheus.observability:9090 \
//     -e TOKEN_URL=https://id.staging.example.com/realms/commerce/protocol/openid-connect/token \
//     -e CLIENT_ID=slo-run \
//     <-e the variables journey.js asks for> \
//     deploy/observability/slo/slo.js
//
// THE RUN IS TWO FILES. This one is the same on any platform: the token, the
// client's thresholds and Prometheus's verdict. journey.js is what the
// platform's own users do, with when that has settled and the rows §13.7 holds
// it to.
//
// TWO INSTRUMENTS, DELIBERATELY. k6 measures wall-clock at the client, which
// includes the edge, TLS and the network; §13.7's command and query rows read
// `request.duration`, which is dispatcher entry to result. k6's number is
// therefore strictly LARGER than the thing the SLO is about, so the thresholds
// below are a coarse guard and Prometheus adjudicates in teardown(). Asserting
// only k6's would fail a healthy service on a slow link; asserting only
// Prometheus's would let a broken edge through with perfect handler timings.
import http from 'k6/http';
import { fail } from 'k6';
import {
    RECORDED,
    SCENARIOS,
    THRESHOLDS,
    breachAfterSettling,
    refusalBefore,
    rows,
    unconfigured,
} from './journey.js';
import { rowBreach } from './verdict.js';

// k6 looks for each scenario's `exec` among this module's own exports.
export * from './journey.js';

const BASE_URL = __ENV.BASE_URL;
const PROM_URL = __ENV.PROM_URL;
const TOKEN_URL = __ENV.TOKEN_URL;
const CLIENT_ID = __ENV.CLIENT_ID;
const CLIENT_SECRET = __ENV.CLIENT_SECRET;

export const options = {
    // teardown() waits for the journey to settle and then reads Prometheus, longer than k6's default allows.
    teardownTimeout: '3m',
    scenarios: SCENARIOS,
    thresholds: {
        ...THRESHOLDS,
        // Not the availability SLO — see teardown().
        http_req_failed: ['rate<0.01'],
        // WITHOUT THIS, EVERY check() OF THE JOURNEY IS DECORATION. k6 does not
        // fail the run on a failed check unless a threshold names the `checks` metric —
        // it prints a red line in the summary and exits 0. So a write path
        // returning 422 for every request would leave the command scenario
        // "fast", satisfy the duration thresholds, and pass. That is exactly
        // the trap journey.js's placeOrder describes.
        checks: ['rate==1'],
    },
};

export function setup() {
    // Fail fast and loudly on missing configuration. A run that quietly skips
    // the command scenario because it has no credentials reports a pass for a
    // gate that did not execute, which is the failure mode §15.1's whole
    // "no smoke stage" argument is about.
    // An unset k6 env var is `""`, not undefined, so a journey names its own
    // in unconfigured(): without it every request is refused, a configuration
    // failure wearing the costume of a load result.
    const missing = [
        'BASE_URL',
        'PROM_URL',
        'TOKEN_URL',
        'CLIENT_ID',
        'CLIENT_SECRET',
    ].filter((name) => !__ENV[name]).concat(unconfigured());

    if (missing.length > 0)
        fail(`SLO run is not configured: missing ${missing.join(', ')}`);

    const response = http.post(TOKEN_URL, {
        grant_type: 'client_credentials',
        client_id: CLIENT_ID,
        client_secret: CLIENT_SECRET,
    });

    if (response.status !== 200)
        fail(`token endpoint returned ${response.status}: ${response.body}`);

    const token = response.json('access_token');

    const refusal = refusalBefore(token);

    if (refusal !== null)
        fail(`SLO run is not configured: ${refusal}`);

    return { token, startedAt: Date.now() };
}

export function teardown(data) {
    // Settle first, so the window below ends where the rows are read and keeps
    // the run's earliest traffic.
    const outcome = breachAfterSettling(data.startedAt, instantQuery);

    // The authoritative half. Every row below names the instrument §13.7 says
    // it reads; a row whose signal does not exist is NOT asserted here and is
    // listed at the bottom instead, because an SLO nobody can compute is worse
    // than an absence somebody has written down.
    // SECONDS, AND ROUNDED UP. `Math.round` over minutes under-covers whenever
    // the run rounds down: this one lasts about 190 seconds — a 180-second
    // query scenario plus the command's ten-second offset — which rounds to
    // `3m` and silently drops the query scenario's first ten seconds. An early
    // server-side regression escapes the authoritative check entirely.
    //
    // A window slightly longer than the run is harmless: it can only pull in
    // quiet time before traffic started.
    const window = `${Math.max(1, Math.ceil((Date.now() - data.startedAt) / 1000))}s`;

    // What the journey set going must have ended well: its own checks see only
    // the answers it was given.
    const breaches = outcome === null ? [] : [outcome];

    for (const row of rows(window)) {
        const breach = rowBreach(row, instantQuery(row.query));

        if (breach !== null)
            breaches.push(breach);
    }

    // ONE OF §13.7's SEVEN ROWS IS NOT EVALUATED HERE, and it is named rather
    // than quietly dropped: availability is a MONTHLY objective a three-minute
    // run cannot compute, and `http_req_failed` above bounds the error rate
    // DURING the run, a much weaker claim. Asserting it would fail this gate on
    // a healthy platform, which is how a gate gets switched off.
    console.log('SLO run: not evaluated — availability (monthly).');

    // Recorded, never asserted. An absent series or a refused read is printed,
    // never failed. Read after settling, each holds what the run left undone.
    const recorded = RECORDED.map(({ name, query }) => {
        const { status, value } = readQuery(query);

        if (status !== 200)
            return `${name} unavailable (Prometheus returned ${status})`;

        return `${name} ${value === null ? 'no series' : `${value.toFixed(1)} s`}`;
    });

    if (recorded.length > 0)
        console.log(`SLO run: recorded, not asserted — ${recorded.join(', ')}.`);

    if (breaches.length > 0)
        fail(`SLO run failed:\n  ${breaches.join('\n  ')}`);
}

function instantQuery(query) {
    const { status, value } = readQuery(query);

    if (status !== 200)
        fail(`Prometheus returned ${status} for: ${query}`);

    return value;
}

// The read without the verdict, for the rows teardown() records and never
// asserts: a refused query there is printed, so it can neither fail the run nor
// stand in for its breach list.
function readQuery(query) {
    const response = http.get(`${PROM_URL}/api/v1/query?query=${encodeURIComponent(query)}`);

    if (response.status !== 200)
        return { status: response.status, value: null };

    const result = response.json('data.result');

    if (!result || result.length === 0)
        return { status: 200, value: null };

    const value = Number(result[0].value[1]);

    return { status: 200, value: Number.isNaN(value) ? null : value };
}
